using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

internal enum ReadProjectionPurpose { List, Detail, Selection }
internal enum ReadProjectionOutputKind { Physical, ConstantShow, CatalogName, RoleNames, RoleAdminName, CredentialEcho, CascadeDisplayText, NonRedundantValue, CascadeGraphName }
internal sealed record ReadProjectionOutput(string JsonName, string Property, ColumnModel Source, ReadProjectionOutputKind Kind, string? ControlDetail = null);
internal sealed record ReadProjectionDependency(string ColumnId, IReadOnlyList<string> Reasons);
internal sealed record ReadProjectionGap(string ColumnId, string Reason);
internal sealed record ReadProjectionPlan(ReadProjectionPurpose Purpose, IReadOnlyList<ColumnModel> PhysicalColumns,
    IReadOnlyList<ReadProjectionOutput> OutputFields, IReadOnlyList<ReadProjectionDependency> Dependencies, IReadOnlyList<ReadProjectionGap> Gaps,
    NonRedundantReadPlan? FixedRead, IReadOnlyList<ColumnModel> GraphInputs)
{
    public bool CanCompile => Gaps.Count == 0;
}
internal sealed record PageReadProjections(ReadProjectionPlan List, ReadProjectionPlan Detail, ReadProjectionPlan Selection);

/// <summary>按原界面用途编译固定读取依赖，复用已发布的非冗余 SQL 编译器；尚不改变现有接口或写入合同。</summary>
internal static class ReadProjectionCompilation
{
    /// <summary>列表、详情和选择确认独立规划；查询范围列不是响应授权，不自动加入输出。</summary>
    internal static PageReadProjections ForPage(GenerationModel model, TableModel table, PageModel page)
    {
        if (!model.Tables.Any(candidate => ReferenceEquals(candidate, table)) || !table.Pages.Any(candidate => ReferenceEquals(candidate, page)))
            throw new ArgumentException("用途投影必须属于同一生成模型的真实表和页面。");
        NonRedundantPagePlan? published = null;
        string? rejection = null;
        if (NonRedundantReadCompilation.Requires(model, table))
        {
            try { published = NonRedundantReadCompilation.ForPage(model, table, page); }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JsonException)
            { rejection = error.Message; }
        }
        var list = new Builder(model, table, page, ReadProjectionPurpose.List, published, rejection);
        var detail = new Builder(model, table, page, ReadProjectionPurpose.Detail, published, rejection);
        var selection = new Builder(model, table, page, ReadProjectionPurpose.Selection, published, rejection);
        list.Base(page.ListColumns); detail.Base(page.DetailColumns); selection.Base(page.ListColumns); selection.FixedSelectionNames();
        list.Buttons(false); detail.Buttons(true); selection.Buttons(false);
        detail.DetailConditions();
        selection.InboundSelections();
        return new(list.Finish(), detail.Finish(), selection.Finish());
    }

    /// <summary>显示规则只读取本页已开放的 JSON 对象，不能借点路径读取隐藏字段、数组或凭据。</summary>
    internal static ColumnModel? VisibilityJsonRoot(PageModel page, string path)
    {
        var name = ButtonVisibilityRule.JsonPathRoot(path);
        if (name is null) return null;
        var column = OriginalVisibilityCompilation.ResolveField(page, name);
        return column is not null && column.Source.LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase) &&
            !column.IsJsonArray && !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(column.Source.ColumnName) ? column : null;
    }

    /// <summary>按稳定字段ID收集去重依赖，未知来源只留缺口，不能扩成全表或全Readable。</summary>
    private sealed class Builder(GenerationModel model, TableModel table, PageModel page, ReadProjectionPurpose purpose,
        NonRedundantPagePlan? published, string? rejection)
    {
        private readonly Dictionary<string, ColumnModel> physical = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ReadProjectionOutput> output = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> dependencies = new(StringComparer.Ordinal);
        private readonly List<ReadProjectionGap> gaps = [];
        private readonly HashSet<string> expanded = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ColumnModel> graphInputs = new(StringComparer.Ordinal);
        private IReadOnlyList<CrossTableWriteModel>? crossPlans;
        private IReadOnlyList<CascadeTreeReadModel>? treePlans;

        /// <summary>基础列来自用途专属集合，主键始终保留；缺失或拒绝的发布合同仍是明确缺口。</summary>
        internal void Base(IReadOnlyList<ColumnModel> columns)
        {
            if (rejection is not null) Gap("", "已发布的非冗余读取合同无法编译：" + rejection);
            Add(table.Columns.Single(column => column.IsId), "记录标识、原导航和控件上下文", false);
            foreach (var column in columns.Where(column => !column.IsLayoutOnly))
                Add(column, purpose == ReadProjectionPurpose.Detail ? "详情字段" : "列表字段");
            foreach (var settings in model.Catalog.ConfigPageColumns.Where(field => field.ConfigPageId == page.Source.Id))
            {
                var source = model.Catalog.ConfigColumns.Single(column => column.Id == settings.ConfigColumnId);
                var key = purpose == ReadProjectionPurpose.Detail ? "isInEdit" : "isInGrid";
                var enabled = settings.Extra.ContainsKey(key) ? GenerationModel.Enabled(settings.Extra, key) : purpose == ReadProjectionPurpose.Detail ? settings.IsEdit == 1 : settings.IsShow == 1;
                if (enabled && source.IsVirtualColumn != 0) Gap(source.Id, "虚拟字段需要明确读取计划，不能作为物理列选择。");
            }
        }

        /// <summary>type=2仍回读原公共VO；固定名称只补本页Readable中已证明字段，不借其它页扩大读取。</summary>
        internal void FixedSelectionNames()
        {
            if (!SelectionPageRenderer.Enabled(page)) return;
            if (FixedRoleCheckboxCompilation.ForPage(model,table,page) is {} role) Add(role.Source,"原选择回执的固定角色名称");
            if (FixedRoleAdminNameCompilation.ForPage(model,table,page) is {} admin) Add(admin.Source,"原选择回执的固定后台名称");
        }

        /// <summary>联接输出必须与原非冗余响应的存储名和 JSON 属性同时匹配。</summary>
        private bool IsPublishedOutput(ColumnModel column) => published?.Outputs.Any(field =>
            field.Storage == column.Source.ColumnName && field.JsonName == column.JsonName) == true;

        /// <summary>物理属性和派生展示字段分别登记，未知或隐藏来源保持显式缺口。</summary>
        private void Add(ColumnModel column, string reason, bool expand = true)
        {
            if (!table.Columns.Any(candidate => candidate.Source.Id == column.Source.Id) || !page.Readable.Any(candidate => candidate.Source.Id == column.Source.Id))
            { Gap(column.Source.Id, "读取依赖不属于本页已声明可读字段：" + column.JsonName); return; }
            if (published is not null && AddNonRedundantCascade(column, reason))
                return;
            if (table.Source.IsRongyu == 0 && !NonRedundantReadCompilation.Physical(model, table, column))
            {
                if (column.Source.IsVirtualColumn != 0 || column.IsJsonArray && !column.IsManagedMultiNames || !IsPublishedOutput(column))
                { Gap(column.Source.Id, "非冗余字段缺少已发布的标量读取合同：" + column.JsonName); return; }
                Reason(column.Source.Id, reason);
                Output(new(column.JsonName, column.Property, column, ReadProjectionOutputKind.NonRedundantValue));
                // 派生常量仍需原值和标签。其它非文本控件要独立证明其实体和名称依赖。
                if (Kind(column) is "ConstList" or "ConstDownList")
                    Constant(column);
                else if (Kind(column) is not ("" or "Text" or "TextArea"))
                    Gap(column.Source.Id, "派生控件用途依赖尚未证明：" + Kind(column));
                return;
            }
            var physicalMultiName = column.IsManagedMultiNames && table.Source.IsRongyu == 1 &&
                NonRedundantReadCompilation.Physical(model, table, column);
            if (column.Source.IsVirtualColumn != 0 ||
                GenerationModel.Enabled(column.Source.Extra, "isJoinColumn") && !column.IsManagedCascadeName &&
                !physicalMultiName && !PhysicalSingleName(column))
            { Gap(column.Source.Id, "联接或虚拟字段缺少固定读取计划：" + column.JsonName); return; }
            if(Kind(column)=="CascadeTree")
            {
                if (table.Source.IsRongyu == 0)
                { Gap(column.Source.Id, "非冗余级联需单独证明隐藏级 ID 与派生名称。"); return; }
                if(CrossTableWriteCompilation.Resolve(model,table,page,column).Definition is{} cross)
                {
                    try{_ = CrossTableDisplayRenderer.ForPage(model,table,page);}
                    catch(InvalidOperationException error){Gap(column.Source.Id,error.Message);return;}
                    physical.TryAdd(column.Source.Id,column);Reason(column.Source.Id,reason);Output(new(column.JsonName,column.Property,column,ReadProjectionOutputKind.Physical));
                    foreach(var level in cross.Levels)
                    {
                        var label=level.Name;if(!page.Readable.Any(candidate=>candidate.Source.Id==label.Source.Id)){Gap(label.Source.Id,"跨表显示名称不属于当前页读取合同。");return;}
                        physical.TryAdd(label.Source.Id,label);Reason(label.Source.Id,"原跨表已存层级名称："+column.JsonName);Output(new(label.JsonName,label.Property,label,ReadProjectionOutputKind.Physical));
                    }
                    if(purpose!=ReadProjectionPurpose.List)foreach(var level in cross.Levels)
                    {
                        var id=level.Id;if(!page.Readable.Any(candidate=>candidate.Source.Id==id.Source.Id)){Gap(id.Source.Id,"跨表控件级ID不属于当前页读取合同。");return;}
                        physical.TryAdd(id.Source.Id,id);Reason(id.Source.Id,"原跨表详情与选择确认的隐式级ID："+column.JsonName);Output(new(id.JsonName,id.Property,id,ReadProjectionOutputKind.Physical));
                    }
                    Output(new(column.JsonName+"DisplayText",column.Property+"DisplayText",column,ReadProjectionOutputKind.CascadeDisplayText));return;
                }
                var resolved=CascadeTreeReadCompilation.Resolve(model,table,page,column);var name=CascadeTreeViewRenderer.Name(table,column);
                if(column.Source.ControlKind!="CascadeTree"||resolved.Definition is null||name is null||column.Type is not("string?" or "long?" or "int?"))
                {Gap(column.Source.Id,resolved.Reason??"级联隐式名称缺少固定物理读取合同。");return;}
                // 用途IR复用实际VO别名检查，不能把会被正式生成拒绝的图标成可编译。
                try{_ = CascadeTreeViewRenderer.ForPage(model,table,page);}
                catch(InvalidOperationException error){Gap(column.Source.Id,error.Message);return;}
                // 原级联控件明确依赖此名称，只有同前缀托管列可绕过独立页面字段要求。
                physical.TryAdd(column.Source.Id,column);physical.TryAdd(name.Source.Id,name);
                Reason(column.Source.Id,reason);Reason(name.Source.Id,"原级联叶子隐式名称："+column.JsonName);
                Output(new(column.JsonName,column.Property,column,ReadProjectionOutputKind.Physical));
                Output(new(name.JsonName,name.Property,name,ReadProjectionOutputKind.Physical));
                Output(new(column.JsonName+"DisplayText",column.Property+"DisplayText",column,ReadProjectionOutputKind.CascadeDisplayText));
                return;
            }
            FixedCustomControlReadContract? custom = null;
            if (Kind(column) == "CustomControl")
            {
                if (purpose != ReadProjectionPurpose.Detail &&
                    (purpose != ReadProjectionPurpose.List || !FixedCustomControlReadCompilation.IsProjectThemeColor(table, page, column)))
                { Gap(column.Source.Id, "控件读取依赖尚未证明：CustomControl列表覆盖"); return; }
                var fixedRead = FixedCustomControlReadCompilation.Resolve(model, table, page, column);
                if (fixedRead.Contract is null) { Gap(column.Source.Id, fixedRead.Reason!); return; }
                custom = fixedRead.Contract;
            }
            FixedRoleCheckboxModel? fixedRole = null;
            DatabaseCheckboxModel? checkbox = null;
            if (Kind(column) == "MultiCheckBoxDatabase")
            {
                if (DatabaseCheckboxCompilation.Generic(table, column))
                {
                    var resolved = DatabaseCheckboxCompilation.Resolve(model, table, page, column);
                    if (resolved.Definition is null) { Gap(column.Source.Id, resolved.Reason!); return; }
                    checkbox = resolved.Definition;
                }
                else
                {
                    var role = FixedRoleCheckboxCompilation.Resolve(model,table,page,column);
                    if (role.Definition is null) { Gap(column.Source.Id,role.Reason!); return; }
                    fixedRole = role.Definition;
                }
            }
            if (Kind(column) is "Title" or "Tab" ||
                purpose == ReadProjectionPurpose.Detail && Kind(column) is not ("" or "Text" or "date_time" or "date" or "month" or "Month" or "time" or
                    "ConstList" or "ConstDownList" or "CheckBox" or "List" or "TextArea" or "FileLibrary" or "IntenetImage" or
                    "Base64Image" or "Image" or "MultiImage" or "Upload" or "Video" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "RTF" or "CustomControl"))
            { Gap(column.Source.Id, "控件读取依赖尚未证明：" + Kind(column)); return; }
            if (ManagerCredentialCompilation.IsCredential(table,column))
            {
                if (!ManagerCredentialCompilation.IsOriginal(table,page)) Gap(column.Source.Id,"额外账号页凭据用途尚未证明。");
                else if (purpose == ReadProjectionPurpose.Detail) Output(new(column.JsonName,column.Property,column,ReadProjectionOutputKind.CredentialEcho));
                return;
            }
            physical.TryAdd(column.Source.Id, column);
            Reason(column.Source.Id, reason);
            Output(new(column.JsonName, column.Property, column, ReadProjectionOutputKind.Physical));
            if (fixedRole is not null)
            {
                Output(new(FixedRoleCheckboxModel.Alias,"YzRoleNames",column,ReadProjectionOutputKind.RoleNames));
                Reason(column.Source.Id,"角色名称由真实后台所属当前项目的固定ID/name查询按原顺序计算，不写物理列");
                return;
            }
            var roleAdmin=FixedRoleAdminNameCompilation.Resolve(model,table,page,column);
            if(roleAdmin.Declared)
            {
                if(roleAdmin.Definition is null){Gap(column.Source.Id,roleAdmin.Reason!);return;}
                Output(new(FixedRoleAdminNameModel.Alias,FixedRoleAdminNameModel.Property,column,ReadProjectionOutputKind.RoleAdminName));
                Reason(column.Source.Id,"原后台名称由当前项目未删除后台的固定ID/name串行批量计算，不写物理列");
                return;
            }
            if (!expand || !expanded.Add(column.Source.Id)) return;
            if (checkbox is not null)
            {
                Checkbox(column, checkbox);
                return;
            }
            if (custom is not null)
            {
                Reason(column.Source.Id, "固定控件读取：" + custom.Tag);
                foreach (var dependency in custom.Columns.Where(item => item.Source.Id != column.Source.Id))
                    Add(dependency, "固定控件依赖：" + custom.Tag + "/" + column.JsonName, false);
                return;
            }
            var kind = Kind(column);
            var fixedCatalog = FixedOptionCatalogCompilation.Resolve(model, page, column);
            if (fixedCatalog.Declared)
            {
                if (fixedCatalog.Definition is not { } catalog) { Gap(column.Source.Id, fixedCatalog.Reason!); return; }
                if (kind != "List") { Gap(column.Source.Id, "固定目录控件覆盖不匹配。"); return; }
                Output(new(catalog.JsonName, catalog.Property, column, ReadProjectionOutputKind.CatalogName));
                Reason(column.Source.Id, "名称仅由固定C#模板目录及本用途版本ID计算");
                return;
            }
            if (kind=="List"&&SelectionDisplayFieldCompilation.SharedCascadeDisplay(table,column) is{} shared)
            {
                Auxiliary(column,shared);
                return;
            }
            // 原列表的后缀展示分支先于常量分支；页覆盖只影响显示/筛选，不创建详情选择弹层。
            if (purpose != ReadProjectionPurpose.Detail &&
                (column.Source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) || column.Source.ColumnName.EndsWith("_id", StringComparison.Ordinal) && kind.Length > 0) && kind != "FileLibrary")
            {
                Auxiliary(column,SelectionDisplayFieldCompilation.AutomaticSingle(model,table,page,column)??
                    SelectionDisplayFieldCompilation.Resolve(table,column));
                return;
            }
            if (kind is "ConstList" or "ConstDownList") Constant(column);
            else if (kind == "List")
            {
                if (purpose == ReadProjectionPurpose.Detail)
                {
                    try
                    {
                        var probe = page with { Readable = page.Readable.Where(candidate => candidate.Source.Id == column.Source.Id).ToArray(), Writable = page.Writable.Where(candidate => candidate.Source.Id == column.Source.Id).ToArray() };
                        var relation = RelationCompilation.ForPage(model, probe).SingleOrDefault(candidate => candidate.SourceColumn.Source.Id == column.Source.Id);
                        if (relation is null) { Gap(column.Source.Id, "关联目标未形成固定读取合同。"); return; }
                        var context = ControlRenderer.RelationContext(page, relation, false);
                        TargetParent(column, context);
                        var display = new OriginalDetailContext(model, table, page, []).DisplayField(column, relation.NameColumn.Source.ColumnName);
                        Auxiliary(column, table.Columns.SingleOrDefault(candidate => candidate.JsonName == display) ?? column);
                    }
                    catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { Gap(column.Source.Id, "关联读取依赖无法编译：" + error.Message); }
                }
                else Auxiliary(column, SelectionDisplayFieldCompilation.Resolve(table, column));
            }
            else if (kind is "SelectPage" or "MultiSelectPage" && purpose == ReadProjectionPurpose.Detail) Selection(column);
        }

        /// <summary>非冗余跨表字段来自逻辑层位，自树名称由已发布祖先图装饰。</summary>
        private bool AddNonRedundantCascade(ColumnModel column, string reason)
        {
            try
            {
                var crosses = crossPlans ??= CrossTableWriteCompilation.ForService(model, table, page);
                var cross = crosses.FirstOrDefault(plan => plan.Read.Source.Source.Id == column.Source.Id)
                    ?? crosses.FirstOrDefault(plan => plan.Levels.Any(level =>
                        level.Id.Source.Id == column.Source.Id || level.Name.Source.Id == column.Source.Id));
                if (cross is not null)
                {
                    AddPublishedCascadeValue(column, reason);
                    if (cross.Read.Source.Source.Id != column.Source.Id)
                    {
                        if (SelectionDisplayFieldCompilation.SharedCascadeDisplay(table,column) is {} shared)
                            Add(shared, "共用级联下拉的逻辑名称：" + column.JsonName, false);
                        return true;
                    }

                    CrossTableDisplayRenderer.RequireDisplayAlias(table,cross);
                    foreach (var level in cross.Levels)
                    {
                        AddPublishedCascadeValue(level.Name, "跨表逻辑层名称：" + column.JsonName);
                        if (purpose != ReadProjectionPurpose.List)
                            AddPublishedCascadeValue(level.Id, "跨表详情与选择的逻辑级 ID：" + column.JsonName);
                    }
                    Output(new(column.JsonName + "DisplayText", column.Property + "DisplayText", column, ReadProjectionOutputKind.CascadeDisplayText));
                    return true;
                }
                if (column.Source.ControlKind != "CascadeTree" && !column.IsManagedCascadeName)
                    return false;

                var tree = (treePlans ??= CascadeTreeViewRenderer.ForPage(model, table, page))
                    .FirstOrDefault(plan => plan.Source.Source.Id == column.Source.Id ||
                        CascadeTreeViewRenderer.Name(table, plan.Source)?.Source.Id == column.Source.Id);
                if (tree is null || CascadeTreeViewRenderer.Name(table, tree.Source) is not { } name ||
                    !IsPublishedOutput(name) || !published!.ReadOutputs.Contains(tree.Source.Source.ColumnName, StringComparer.Ordinal))
                {
                    Gap(column.Source.Id, "非冗余级联未形成已发布的读取合同：" + column.JsonName);
                    return true;
                }
                var source = tree.Source;
                graphInputs.TryAdd(source.Source.Id, source);
                Reason(source.Source.Id, "自树名称与显示路径使用的固定图输入：" + name.JsonName);
                Reason(name.Source.Id, "自树叶子名称由原固定图补齐：" + source.JsonName);
                Output(new(name.JsonName, name.Property, name, ReadProjectionOutputKind.CascadeGraphName));
                if (source.Source.Id != column.Source.Id)
                {
                    Reason(name.Source.Id, reason);
                    return true;
                }

                physical.TryAdd(source.Source.Id, source);
                Reason(source.Source.Id, reason);
                Output(new(source.JsonName, source.Property, source, ReadProjectionOutputKind.Physical));
                Output(new(source.JsonName + "DisplayText", source.Property + "DisplayText", source, ReadProjectionOutputKind.CascadeDisplayText));
            }
            catch (Exception error) when (error is InvalidOperationException or JsonException or NotSupportedException)
            {
                Gap(column.Source.Id, "非冗余级联用途依赖无法编译：" + error.Message);
            }
            return true;
        }

        /// <summary>跨表实际值必须属于已发布的逻辑行，原稀疏槽不能直接冒充返回值。</summary>
        private void AddPublishedCascadeValue(ColumnModel column, string reason)
        {
            if (!IsPublishedOutput(column))
            {
                Gap(column.Source.Id, "跨表逻辑字段不属于原读取合同：" + column.JsonName);
                return;
            }
            Reason(column.Source.Id, reason);
            Output(new(column.JsonName, column.Property, column, ReadProjectionOutputKind.NonRedundantValue));
        }

        /// <summary>常量展示依赖原值，展示名不能覆盖另一已开放字段。</summary>
        private void Constant(ColumnModel column)
        {
            if (page.Readable.Any(candidate => candidate.Source.Id != column.Source.Id && candidate.JsonName.Equals(column.JsonName + "Show", StringComparison.OrdinalIgnoreCase)))
                Gap(column.Source.Id, "常量展示名与已声明字段冲突：" + column.JsonName + "Show");
            else Output(new(column.JsonName + "Show", column.Property + "Show", column, ReadProjectionOutputKind.ConstantShow, Detail(column)));
            Reason(column.Source.Id, "常量Show仅由本用途原值派生");
        }

        /// <summary>原详情按表控件分支，列表才取页级非空覆盖；两种用途不能互相推断。</summary>
        private string Kind(ColumnModel column) =>
            purpose != ReadProjectionPurpose.Detail && Settings(column) is { } settings &&
            OriginalDetailContext.Text(settings.Extra, "controlKind") is { Length: > 0 } kind
                ? kind
                : column.Source.ControlKind;

        /// <summary>投影记录与原控件共用页级明细，空白覆盖沿用表字段。</summary>
        private string Detail(ColumnModel column) => OriginalDetailContext.ControlDetail(column, Settings(column), Kind(column));

        /// <summary>仅取当前页的精确字段映射，避免读取其他页面的明细。</summary>
        private PageColumnMetadata? Settings(ColumnModel column) =>
            model.Catalog.ConfigPageColumns.SingleOrDefault(field => field.ConfigPageId == page.Source.Id && field.ConfigColumnId == column.Source.Id);

        /// <summary>原复选只读名称沿用发布列；详情联动的实体依赖逐项接受本页可读校验。</summary>
        private void Checkbox(ColumnModel source, DatabaseCheckboxModel checkbox)
        {
            if(checkbox.Names is null)
            {
                Auxiliary(source,source);
                if (purpose == ReadProjectionPurpose.Detail && DatabaseCheckboxCompilation.LiveDetailForm(source, checkbox) is { } idForms)
                    foreach (var field in idForms)
                        Add(field.Column, "原复选联动表单：" + source.JsonName, false);
                return;
            }
            var display = purpose == ReadProjectionPurpose.Detail
                ? OriginalDetailContext.DisplayField(model, table, page, source)
                : checkbox.Names.JsonName;
            if (display == checkbox.Names.JsonName && published is not null &&
                !model.Catalog.ConfigColumns.Any(column => column.ConfigTableId == table.Source.Id && column.ColumnName == checkbox.Names.Source.ColumnName) &&
                IsPublishedOutput(checkbox.Names))
            {
                Reason(checkbox.Names.Source.Id, "原非冗余复选已发布的隐式名称：" + source.JsonName);
                Output(new(checkbox.Names.JsonName, checkbox.Names.Property, checkbox.Names, ReadProjectionOutputKind.NonRedundantValue));
            }
            else if (display == checkbox.Names.JsonName &&
                MultiNameStorageCompilation.IsImplicit(model, checkbox.Names) &&
                MultiNameStorageCompilation.ImplicitNames(model, table, page).Any(name => name.Source.Id == checkbox.Names.Source.Id))
            {
                var cache = checkbox.Names;
                physical.TryAdd(cache.Source.Id, cache);
                Reason(cache.Source.Id, "原复选已发布的隐式名称：" + source.JsonName);
                Output(new(cache.JsonName, cache.Property, cache, ReadProjectionOutputKind.Physical));
            }
            else
            {
                var auxiliary = table.Columns.SingleOrDefault(item => item.JsonName == display);
                if (auxiliary is null)
                    Gap(source.Source.Id, "原复选名称未形成已发布的显示字段：" + display);
                else
                    Auxiliary(source, auxiliary);
            }
            if (purpose == ReadProjectionPurpose.Detail && DatabaseCheckboxCompilation.LiveDetailForm(source, checkbox) is { } forms)
                foreach (var field in forms)
                    Add(field.Column, "原复选联动表单：" + source.JsonName, false);
        }

        /// <summary>缺辅助名时沿原UI保留ID；存在但未开放或无法证明的列不会偷偷暴露。</summary>
        private void Auxiliary(ColumnModel source, ColumnModel auxiliary)
        {
            if (auxiliary.Source.Id == source.Source.Id) { Reason(source.Source.Id, "原UI明确使用ID回退，不伪造辅助名称"); return; }
            if(table.Source.IsRongyu==0&&IsPublishedOutput(auxiliary)&&
                !table.Columns.Any(column=>column.Source.Id==auxiliary.Source.Id)&&
                page.Readable.Any(column=>column.Source.Id==source.Source.Id))
            {
                Reason(auxiliary.Source.Id,"原辅助名称已由本页固定读取计划发布："+source.JsonName);
                Output(new(auxiliary.JsonName,auxiliary.Property,auxiliary,ReadProjectionOutputKind.NonRedundantValue));
                return;
            }
            Add(auxiliary, "关系显示辅助名称：" + source.JsonName, false);
        }

        /// <summary>识别本页普通单值关系真正存入物理列的名称，避免把其当作实时联接或任意别名。</summary>
        private bool PhysicalSingleName(ColumnModel cache)
        {
            if (table.Source.IsRongyu != 1 || cache.Type != "string?" || cache.IsJsonArray ||
                !NonRedundantReadCompilation.Physical(model, table, cache))
                return false;

            var path = RelationStorageColumns.ReadJoinPath(cache.Source).Split('.');
            if (path.Length != 2 || path.Any(string.IsNullOrWhiteSpace)) return false;
            var source = table.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(path[0] + "_id", StringComparison.OrdinalIgnoreCase))
                ?? table.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(path[0], StringComparison.OrdinalIgnoreCase));
            if (source is null || source.Source.ControlKind is not ("List" or "SelectPage") ||
                !page.Readable.Any(column => column.Source.Id == source.Source.Id) ||
                !SelectionDisplayFieldCompilation.NameField(table, source).Equals(path[1],
                    SelectionControlDetail.DisplayComparison(source.Source.ControlKind)) ||
                SelectionDisplayFieldCompilation.Resolve(table, source).Source.Id != cache.Source.Id ||
                !NonRedundantReadCompilation.Physical(model, table, source) ||
                GenerationModel.Enabled(source.Source.Extra, "isJoinColumn"))
                return false;

            try
            {
                var target = ForeignValidationRenderer.Target(model, source);
                var name = target?.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(path[1],
                    SelectionControlDetail.DisplayComparison(source.Source.ControlKind)));
                return target is not null && name is not null &&
                    !ManagerCredentialCompilation.IsCredential(target, name) &&
                    !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(name.Source.ColumnName) &&
                    NonRedundantSelectionCompilation.IsDisplay(source, cache, name) &&
                    NonRedundantReadCompilation.Physical(model, target, name);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
            {
                // 无法证明目标字段时保留原联接缺口。
                return false;
            }
        }

        /// <summary>独立目标父只接受现有编译器证明的唯一可读标量外键，同父由props提供。</summary>
        private void TargetParent(ColumnModel source, RelationUiContext context)
        {
            if (context.UnresolvedTarget) { Gap(source.Source.Id, "关系目标父没有唯一可读声明外键。"); return; }
            if (context.TargetParentField is not {} field) return;
            var parent = page.Readable.Single(candidate => candidate.JsonName == field);
            if (parent.IsJsonArray || parent.Type is not ("string?" or "long?" or "long" or "int?")) { Gap(source.Source.Id, "目标父外键不是已支持的标量标识。"); return; }
            Add(parent, "独立目标父上下文：" + source.JsonName, false);
        }

        /// <summary>先与实际详情弹层共用目标校验，再证明该用途的名称和父范围。</summary>
        private void Selection(ColumnModel source)
        {
            try
            {
                var settings = model.Catalog.ConfigPageColumns.SingleOrDefault(field =>
                    field.ConfigPageId == page.Source.Id && field.ConfigColumnId == source.Source.Id);
                var (definition, target, targetPage, name) = SelectionControlDefinition.ResolveTarget(model, source, settings);
                if(table.Source.IsRongyu==0&&source.Source.ControlKind=="SelectPage"&&
                    !definition.NameField.Equals(SelectionControlDefinition.Resolve(source,null).NameField,
                        SelectionControlDetail.DisplayComparison(source.Source.ControlKind)))
                {
                    var selection=NonRedundantSelectionCompilation.Resolve(model,table,page,source);
                    var relation=RelationCompilation.ForPage(model,page,scopeSourceId:source.Source.Id).Single();
                    TargetParent(source,ControlRenderer.RelationContext(page,relation,false));
                    Auxiliary(source,selection.DisplayOverride!);
                    return;
                }
                if(source.Source.ControlKind=="SelectPage"&&target.Source.IsRongyu==0&&FixedPageConditionCompilation.HasLogicalFields(targetPage))
                {
                    // 原确认页由固定R0计划返回名称；冗余消费者只提交外键并读取其原显示缓存。
                    _=NonRedundantSelectionCompilation.Resolve(model,table,page,source);
                    Auxiliary(source,SelectionDisplayFieldCompilation.Resolve(table,source));
                    return;
                }
                if (name.IsJsonArray || GenerationModel.Enabled(name.Source.Extra, "isJoinColumn"))
                { Gap(source.Source.Id, "选择目标名称不在精确目标页可读投影内。"); return; }
                if (!target.IsGlobal && !target.Columns.Any(candidate => candidate.Source.ColumnName == "yz_project_id"))
                { Gap(source.Source.Id, "选择目标没有声明项目归属。"); return; }
                if (target.Source.IsRongyu != 1 || name.Type != "string?" && !name.IsId)
                { Gap(source.Source.Id, "选择目标名称类型或非冗余读取计划尚未证明。"); return; }
                if (source.Source.ControlKind == "MultiSelectPage")
                {
                    var multi = MultiSelectCompilation.Resolve(model, table, page, source);
                    if (multi.Definition is not {} known) { Gap(source.Source.Id, multi.Reason ?? "多选读取合同尚未证明。"); return; }
                    if (known.Names is {} names) Auxiliary(source, names); else Auxiliary(source, source);
                    if (purpose == ReadProjectionPurpose.Detail && known.TargetParentField is {} field) Add(page.Readable.Single(candidate => candidate.JsonName == field), "多选独立目标父上下文：" + source.JsonName, false);
                }
                else
                {
                    if (!FixedPageQueryCompilation.TryProveSelection(model.Catalog,FixedPageQueryCompilation.For(target, targetPage), definition, out var reason))
                    { Gap(source.Source.Id, reason!); return; }
                    if (purpose == ReadProjectionPurpose.Detail)
                    {
                        var parents = Parents(targetPage);
                        if (parents.Any(parent => !parent.Columns.Any(column => column.Source.ColumnName == "yz_project_id")))
                        { Gap(source.Source.Id, "选择目标父未声明项目归属。"); return; }
                        var relation = new RelationModel(source, target, targetPage, name, "", [], Parents(page), parents);
                        TargetParent(source, ControlRenderer.RelationContext(page, relation, false));
                        var display = new OriginalDetailContext(model, table, page, []).DisplayField(source, name.Source.ColumnName);
                        Auxiliary(source, name.IsId ? source : table.Columns.SingleOrDefault(candidate => candidate.JsonName == display) ?? source);
                    }
                    else Auxiliary(source, SelectionDisplayFieldCompilation.Resolve(table, source));
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { Gap(source.Source.Id, "选择读取依赖无法编译：" + error.Message); }
        }

        /// <summary>只从已编译等值范围寻找实际父表，不接受客户端父表/列名。</summary>
        private IReadOnlyList<TableModel> Parents(PageModel targetPage) => targetPage.Scopes.Where(scope => scope.Source == "parent").Select(scope =>
            model.Tables.Single(candidate => string.IsNullOrWhiteSpace(scope.Column.Source.LinkConfigTableId) ? candidate.Source.TableName + "_id" == scope.Column.Source.ColumnName : candidate.Source.Id == scope.Column.Source.LinkConfigTableId)).DistinctBy(candidate => candidate.Source.Id).ToArray();

        /// <summary>选择确认另加固定入站名称字段，绝不能借同表另一页的可读投影扩大当前页。</summary>
        internal void InboundSelections()
        {
            foreach (var sourceTable in model.Tables)
            foreach (var sourcePage in sourceTable.Pages)
            // 只有原详情实际生成的选择按钮会发起确认；列表页级覆盖只显示/筛选名称文本。
            foreach (var source in sourcePage.DetailColumns.Where(column => column.Source.ControlKind is "SelectPage" or "MultiSelectPage"))
            {
                var settings = model.Catalog.ConfigPageColumns.SingleOrDefault(field =>
                    field.ConfigPageId == sourcePage.Source.Id && field.ConfigColumnId == source.Source.Id);
                try
                {
                    if (SelectionControlDefinition.Resolve(source, settings).PageId != page.Source.Id) continue;
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { continue; /* 无法确定目标的配置由来源用途计划报告，不猜其目标。 */ }
                try
                {
                    var (definition, _, _, name) = SelectionControlDefinition.ResolveTarget(model, source, settings);
                    if (name.IsJsonArray || name.Type != "string?" && !name.IsId)
                    { Gap(source.Source.Id, "固定入站名称未在当前目标页开放：" + sourcePage.Source.Id + "/" + source.JsonName); continue; }
                    if (table.Source.IsRongyu != 1 || !table.IsGlobal && !table.Columns.Any(column => column.Source.ColumnName == "yz_project_id"))
                    { Gap(source.Source.Id, "固定入站选择目标的项目或读取计划尚未证明。"); continue; }
                    if (source.Source.ControlKind == "MultiSelectPage")
                    {
                        var multi = MultiSelectCompilation.Resolve(model, sourceTable, sourcePage, source);
                        if (multi.Definition is null) { Gap(source.Source.Id, multi.Reason ?? "固定入站多选合同尚未证明。"); continue; }
                    }
                    else if (!FixedPageQueryCompilation.TryProveSelection(model.Catalog,FixedPageQueryCompilation.For(table, page), definition, out var reason))
                    { Gap(source.Source.Id, reason!); continue; }
                    Add(name, "固定入站选择确认名称：" + sourcePage.Source.Id + "/" + source.Source.Id, false);
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
                {
                    Gap(source.Source.Id, "固定入站选择的当前目标页无法编译：" + error.Message);
                }
            }
        }

        /// <summary>只读与字段可见条件只影响详情；它们不会把详情其它列带入List。</summary>
        internal void DetailConditions()
        {
            try
            {
                if (PageReadOnlyCompilation.Compile(page,name=>OriginalVisibilityCompilation.ImplicitDetailName(model,table,page,name),
                    functionForm:table.Source.IsFunctionTable==1) is {} condition)
                    foreach(var column in condition.Dependencies)
                        if(condition.ImplicitColumns.Contains(column.Source.Id))AddRuleAlias(column,"页面及主子只读条件");
                        else Add(column,"页面及主子只读条件",condition.ConstantDisplays.Contains(column.JsonName+"Show"));
            }
            catch (InvalidOperationException error) { Gap("", error.Message); }
            foreach (var column in page.DetailColumns)
                if (column.Source.Extra.TryGetValue("visibleCondition", out var rule))
                    Rule(rule, "详情可见条件：" + column.JsonName, column.Source.Id, allowArrayLength: true);
        }

        /// <summary>自动名称已由实际页面证明，只登记其回显，实时名称不计为物理列。</summary>
        private void AddRuleAlias(ColumnModel column,string reason)
        {
            if(column.IsManagedCascadeName&&published is not null&&AddNonRedundantCascade(column,reason))return;
            Reason(column.Source.Id,reason);
            var cached=table.Source.IsRongyu==1;
            if(cached)physical.TryAdd(column.Source.Id,column);
            Output(new(column.JsonName,column.Property,column,cached?ReadProjectionOutputKind.Physical:ReadProjectionOutputKind.NonRedundantValue));
        }

        /// <summary>列表顶部按钮不按行判断；只有原Grid/Edit按钮实际使用的规则参与字段依赖。</summary>
        internal void Buttons(bool detail)
        {
            foreach (var button in model.Catalog.ConfigButtons.Where(button => button.ValueKind == JsonValueKind.Object))
            {
                try
                {
                    if (Text(button, "configPageId") != page.Source.Id) continue;
                    var place = Text(button, "place");
                    if (detail ? place is not ("Edit" or "EditAndGrid") : place != "EditAndGrid") continue;
                    var scheme = Text(button, "visibleScheme", "Normal");
                    if (scheme is not ("Normal" or "AlwaysVisible" or "VisibleWhenWritable")) continue;
                    if (button.TryGetProperty("visibleRuleJson", out var rule))
                        Rule(rule, "按钮可见条件：" + Text(button, "id"), "", allowArrayLength: table.Source.IsFunctionTable == 0);
                }
                catch (InvalidOperationException error) { Gap("", "按钮固定归属或显示配置无法编译：" + error.Message); }
            }
        }

        /// <summary>仅收集原JSON规则明确读取的field；value/valueList始终是常量，不递归猜列。</summary>
        private void Rule(JsonElement value, string reason, string owner, bool allowArrayLength = false)
        {
            if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())) return;
            try
            {
                using var parsed = value.ValueKind == JsonValueKind.String ? JsonDocument.Parse(value.GetString()!) : JsonDocument.Parse(value.GetRawText());
                var nodes = 0;
                Group(parsed.RootElement, 0);
                void Group(JsonElement group, int depth)
                {
                    if (++nodes > 1024 || depth > 32) throw new InvalidOperationException("条件嵌套超过编译边界。");
                    Object(group, ["logic", "conditions", "groups"]);
                    if (group.TryGetProperty("logic", out var logic) && (logic.ValueKind != JsonValueKind.String || logic.GetString()?.ToUpperInvariant() is not ("AND" or "OR"))) throw new InvalidOperationException("条件逻辑必须是AND或OR。");
                    if (group.TryGetProperty("conditions", out var conditions))
                    {
                        if (conditions.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("conditions必须为数组。");
                        foreach (var condition in conditions.EnumerateArray())
                        {
                            Object(condition, ["field", "operator", "value", "valueList"]);
                            var op = Text(condition, "operator", "eq");
                            if (op is not ("eq" or "ne" or "in" or "notIn" or "gt" or "gte" or "lt" or "lte" or "isBlank" or "isNotBlank")) throw new InvalidOperationException("条件操作符尚未支持。");
                            if (!condition.TryGetProperty("field", out var field) || field.ValueKind == JsonValueKind.Null) continue;
                            if (field.ValueKind != JsonValueKind.String) throw new InvalidOperationException("条件字段必须为字符串。");
                            var key = field.GetString()!;
                            if (string.IsNullOrWhiteSpace(key)) continue;
                            if (key.Contains('.'))
                            {
                                if (allowArrayLength && OriginalVisibilityCompilation.ResolveArrayLengthField(page, key,
                                    name => OriginalVisibilityCompilation.ImplicitDetailName(model, table, page, name)) is { } array)
                                {
                                    if (page.Readable.Any(column => column.Source.Id == array.Source.Id)) Add(array, reason, false);
                                    else AddRuleAlias(array, reason);
                                    continue;
                                }
                                var root = VisibilityJsonRoot(page, key);
                                if (root is null) throw new InvalidOperationException(allowArrayLength
                                    ? "规则点路径必须绑定本页可读的 JSON 对象或数组长度：" + key
                                    : "JSON点路径必须绑定本页可读的 JSON 对象：" + key);
                                Add(root, reason, false);
                                continue;
                            }
                            var column = OriginalVisibilityCompilation.ResolveField(page, key);
                            if (column is not null) { Add(column, reason, false); continue; }
                            var constant = page.Readable.SingleOrDefault(column => column.JsonName + "Show" == key && Kind(column) is "ConstList" or "ConstDownList");
                            if (constant is not null) { Add(constant, reason); continue; }
                            if (OriginalVisibilityCompilation.ImplicitDetailName(model,table,page,key) is {} relation)
                            { AddRuleAlias(relation,reason); continue; }
                            throw new InvalidOperationException("条件字段不在当前页可读投影：" + key);
                        }
                    }
                    if (group.TryGetProperty("groups", out var groups))
                    {
                        if (groups.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("groups必须为数组。");
                        foreach (var child in groups.EnumerateArray()) Group(child, depth + 1);
                    }
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { Gap(owner, reason + "无法编译：" + error.Message); }
        }

        /// <summary>未知结构和重复键必须明确报告，不能依赖宽松JSON归一化隐藏读依赖。</summary>
        private static void Object(JsonElement value, string[] keys)
        {
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any(field => !keys.Contains(field.Name, StringComparer.Ordinal)) || value.EnumerateObject().Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != value.EnumerateObject().Count())
                throw new InvalidOperationException("条件必须是无重复键且结构已支持的JSON对象。");
        }
        /// <summary>固定配置只接受原标量，复杂值必须成为显式缺口。</summary>
        private static string Text(JsonElement value, string key, string fallback = "") => value.TryGetProperty(key, out var item) && item.ValueKind != JsonValueKind.Null ? item.ValueKind == JsonValueKind.String ? item.GetString()! : item.ValueKind == JsonValueKind.Number ? item.GetRawText() : throw new InvalidOperationException("固定规则属性必须为标量：" + key) : fallback;
        /// <summary>输出别名不能覆盖另一稳定字段或另一派生来源。</summary>
        private void Output(ReadProjectionOutput field)
        {
            if (output.TryGetValue(field.JsonName, out var previous) && (previous.Source.Source.Id != field.Source.Source.Id || previous.Kind != field.Kind)) Gap(field.Source.Source.Id, "用途输出名冲突：" + field.JsonName);
            else output.TryAdd(field.JsonName, field);
        }
        /// <summary>每个实际物理依赖保留全部用途理由，供后续生成器审计。</summary>
        private void Reason(string id, string reason)
        {
            if (!dependencies.TryGetValue(id, out var reasons)) dependencies[id] = reasons = new(StringComparer.Ordinal);
            reasons.Add(reason);
        }
        /// <summary>未知能力保留字段位置与原因，不能回退为全表读取。</summary>
        private void Gap(string id, string reason) => gaps.Add(new(id, reason));

        /// <summary>计划仅输出已证明的固定列；有Gap的计划不能视为可生成SQL。</summary>
        internal ReadProjectionPlan Finish()
        {
            var fields = output.Values.OrderBy(field => field.Source.IsId ? 0 : 1).ThenBy(field => field.Source.Source.Id, StringComparer.Ordinal).ThenBy(field => field.Kind).ToArray();
            NonRedundantReadPlan? read = null;
            if (published is not null && gaps.Count == 0)
            {
                var outputs = fields.Where(field => field.Kind != ReadProjectionOutputKind.CascadeGraphName)
                    .Select(field => field.Source.Source.ColumnName)
                    .Concat(graphInputs.Values.Select(field => field.Source.ColumnName))
                    .Distinct(StringComparer.Ordinal).ToArray();
                try
                {
                    // 筛选、排序、固定父范围继续沿用原发布依赖，不能把这些依赖公开成响应属性。
                    var projectBusinessRows=NonRedundantReadCompilation.GlobalExactProjectBusinessPage(table,page);
                    read = GlobalCrossTableTarget.DeclaresExactPage(table.Source,page.Source)
                        ? NonRedundantReads.CompileGlobalExactSingleCandidate(model.Catalog,table.Source.Id,page.Source.Id,
                            outputs,published.Dependencies,published.SingleTargets,NonRedundantCrossTableCompilation.Bindings(model,table,page),null,
                            projectBusinessRows,multiTargets:projectBusinessRows?published.MultiTargets:null)
                        : purpose != ReadProjectionPurpose.Detail && NonRedundantReadCompilation.GlobalSelectionPage(table, page)
                        ? NonRedundantReads.CompileGlobalCandidate(model.Catalog, table.Source.Id, page.Source.Id, outputs, published.Dependencies)
                        : NonRedundantReadCompilation.HasSelfTreePageName(model,table,page)
                        ? NonRedundantReadCompilation.CompilePage(model,table,outputs,published.Dependencies,
                            NonRedundantCrossTableCompilation.Bindings(model,table,page),published.SingleTargets,published.MultiTargets,page)
                        : NonRedundantReads.CompileWithCrossTables(model.Catalog, table.Source.Id, outputs,
                            NonRedundantCrossTableCompilation.Bindings(model, table, page), published.Dependencies, deferCascadeNames: true);
                }
                catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JsonException)
                { Gap("", "非冗余用途 SQL 无法编译：" + error.Message); }
            }
            return new(purpose, physical.Values.OrderBy(column => column.IsId ? 0 : 1).ThenBy(column => column.Source.Id, StringComparer.Ordinal).ToArray(), fields,
                dependencies.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => new ReadProjectionDependency(item.Key, item.Value.Order(StringComparer.Ordinal).ToArray())).ToArray(),
                gaps.Distinct().OrderBy(gap => gap.ColumnId, StringComparer.Ordinal).ThenBy(gap => gap.Reason, StringComparer.Ordinal).ToArray(), read,
                graphInputs.Values.OrderBy(field => field.Source.Id, StringComparer.Ordinal).ToArray());
        }
    }
}
