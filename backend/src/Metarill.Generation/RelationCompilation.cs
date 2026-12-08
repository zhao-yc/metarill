using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Metarill.Generation;

internal sealed record RelationModel(ColumnModel SourceColumn, TableModel Target, PageModel TargetPage, ColumnModel NameColumn, string Endpoint,
    IReadOnlyList<(ColumnModel Column, string Source)> Scopes, IReadOnlyList<TableModel> SourceParents, IReadOnlyList<TableModel> TargetParents,
    FixedParentRelationResult? ParentBinding = null, IReadOnlyList<(ColumnModel Column, bool Descending)>? OptionsOrder = null,
    RelationConditionModel? Conditions = null, ColumnModel? FixedSourceParent = null, MultiTargetParentScope? FixedParent = null, bool LogicalSourceParent = false)
{
    internal ListOptionDetailProjection? OptionDetail { get; init; }
    internal bool ListPageOverride { get; init; }
    internal bool SelectionPageOverride { get; init; }
    internal bool ScopedStoredSingle { get; init; }
    // 全局固定页要求当前读锁，但不进入项目内冗余下拉的名称投影路径。
    internal bool FixedGlobalSelection { get; init; }
    internal bool CompoundProjectSource { get; init; }
    internal bool CompoundStoredBusinessSource { get; init; }
    internal bool CompoundProjectTarget { get; init; }
    internal bool CanonicalProjectParent { get; init; }
    internal IReadOnlyList<ColumnModel> IndependentOrder { get; init; } = [];
    internal RelationConditionModel? ImportCondition { get; init; }
    internal bool ExcelOnly { get; init; }
    internal bool StoredNameWrite { get; init; }
    internal bool CompoundGlobalSource { get; init; }
    internal bool FunctionForm { get; init; }
    internal ColumnModel? FunctionParentBusinessKey { get; init; }
    internal bool UsesFunctionTextParent => FunctionParentBusinessKey is { Type: "string?" };
    internal bool UsesFunctionInt32Parent => FunctionParentBusinessKey is { Type: "int?" };
    internal string? ControlParentPageId { get; init; }
    /// <summary>功能表的物理父字段共用规范主键，文本键按精确值比较。</summary>
    internal bool CanonicalFunctionParent=>FunctionForm&&FixedParent is {Logical:false} parent&&
        (ControlParentPageId is not null||parent.AdditionalTargets.Count>0||!parent.Global&&parent.Target.LogicalType=="string");
    internal bool ExcelTargetExact { get; init; }
    internal ColumnModel? SharedTextParent { get; init; }
    internal bool SharedInt32CrossParent { get; init; }
    internal CascadeTreeReadModel? SharedSelfTreeParent { get; init; }
    /// <summary>文本存储按实际业务键比较，整数业务键的字符串存储仍使用规范数值。</summary>
    internal bool UsesSharedTreeStringParent(ColumnModel column)=>SharedSelfTreeParent is not null&&column.Type=="string?"&&
        TargetPage.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column==column);
    internal bool MixedStoredTextParent=>SharedTextParent is not null&&LogicalSourceParent&&Target.Source.IsRongyu==1;
    /// <summary>冗余字典的已证实父字段在普通查询和固定名称导出中都按原文本比较。</summary>
    internal bool UsesStoredTextParent(ColumnModel column)=>Target.Source.IsRongyu==1&&
        (SharedTextParent==column||MixedStoredTextParent&&column.Type=="string?"&&
            TargetPage.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==column.Source.Id));
    internal string ExcelScopeArgument => ExcelTargetExact ? ", excelScope: true" : "";
    /// <summary>原 V8 路由按来源字段去掉 Id/Ids 后缀，不能用目标表名替代业务别名。</summary>
    public string LegacyEndpoint
    {
        get
        {
            var name = SourceColumn.Property;
            if (name.EndsWith("Ids", StringComparison.Ordinal)) name = name[..^3];
            else if (name.EndsWith("Id", StringComparison.Ordinal)) name = name[..^2];
            var id = CustomButtonPageDisplayRenderer.LegacyColumnId(SourceColumn, Target);
            return "findNameId" + name + id;
        }
    }
}

/// <summary>关系选项只能编译已声明表、名称列和目标页面，禁止直接解释外部 SQL。</summary>
internal static class RelationCompilation
{
    /// <summary>独立筛选下拉可读取候选；记录可读、可写及筛选字段依然分别由原页面声明。</summary>
    internal static IEnumerable<ColumnModel> CandidateColumns(GenerationModel model, PageModel page) =>
        page.Readable.Concat(page.Writable)
            .Concat(page.Searchable.Where(column=>column.Source.ControlKind=="List" &&
                (!ControlRenderer.HasCheckboxArrayFilter(column)||ControlRenderer.UsesScalarCheckboxFilter(column)) &&
                SelectionNameFilterCompilation.EffectiveFilterKind(model,page,column)=="List"))
            .DistinctBy(column=>column.Source.Id);

    /// <summary>把字段与页面覆盖合并后编译一次，三种候选入口共用同一范围。</summary>
    public static IReadOnlyList<RelationModel> ForPage(GenerationModel model, PageModel page, bool forService = false,
        string? scopeSourceId = null, bool forExcel = false)
    {
        var relations = new List<RelationModel>();
        // Java V8 在项目含非冗余实体时使用固定候选计划，纯冗余项目沿用旧实体查询。
        var fixedCandidateQuery = ProjectScopedSingleRelationTarget.UsesFixedListCandidates(model.Catalog);
        var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
        var functionForm = owner.Source.IsFunctionTable == 1;
        // 普通冗余单选的弹窗直达目标页，Excel 仅生成私有名称范围，不增加候选路由。
        var imported = forExcel && ImportRenderer.Enabled(page) && ImportRenderer.Mode(page) != "custom" ? ImportRenderer.Columns(page) : [];
        bool ExcelSelection(ColumnModel column) => forExcel && owner.Source.IsRongyu == 1 && !column.IsSystem &&
            column.Source.ControlKind == "SelectPage" && (imported.Contains(column) || ExportRenderer.IncludesColumn(page, column));
        bool StoredNameWrite(ColumnModel column) => (forService || forExcel) &&
            NonRedundantSelectionCompilation.StoredOverrideBinding(model, owner, page, column) is not null;
        // 系统项目上下文保留既有List等接线，新缓存能力不额外追加隐藏候选或授权依赖。
        var candidates = forService && !functionForm ? owner.Columns.Where(column=>FixedParentRelationCompilation.HasDeclaration(model,page,column)||owner.Source.IsRongyu==0&&column.Source.ControlKind=="SelectPage"||!column.IsSystem&&(DerivedRelationNamesCompilation.DeclaredSource(model,column)||FixedListTarget(model,page,column)||FixedSelectionTarget(model,page,column,includeExact:true)||(column.Source.ControlKind is "List" or "SelectPage")&&ForeignValidationRenderer.Target(model,column)?.IsGlobal==true)||ExcelSelection(column)||StoredNameWrite(column)) : CandidateColumns(model,page);
        if (scopeSourceId is not null) candidates = owner.Columns.Where(column => column.Source.Id == scopeSourceId);
        foreach (var source in candidates)
        {
            // 复制表原候选跨已选项目，固定管理员入口按两边项目分别验证，普通列表关系继续限定当前项目。
            if (PlatformTableCopy.IsForm(owner.Source, page.Source) && PlatformTableCopy.IsFormOption(source.Source.Id)) continue;
            // 功能表单选直达实际目标页，各处无需为无实体表单生成持久外键的校验或额外候选入口。
            if(functionForm&&source.Source.ControlKind=="SelectPage")continue;
            var standard = source.Source.ControlKind == "List" || source.Source.ControlKind == "SelectPage" &&
                (owner.Source.IsRongyu == 0 || !source.IsSystem && (ForeignValidationRenderer.Target(model,source)?.IsGlobal == true ||
                    DerivedRelationNamesCompilation.DeclaredSource(model,source) || FixedSelectionTarget(model,page,source,includeExact:forService)));
            var excelSelection = ExcelSelection(source);
            var storedNameWrite = StoredNameWrite(source);
            var excelOnly = !standard && excelSelection;
            if ((!standard && !excelOnly && !storedNameWrite) || FixedOptionCatalogCompilation.Resolve(model, page, source).Declared) continue;
            var field = model.Catalog.ConfigPageColumns.SingleOrDefault(candidate => candidate.ConfigPageId == page.Source.Id && candidate.ConfigColumnId == source.Source.Id);
            var root = Definition(source.Source.ControlDetail);
            var overlay = Definition(field?.Extra.GetValueOrDefault("controlDetail").ToString() ?? "");
            // 仅编译已知映射键，原元数据和未知合法键保持原样；页面非空配置覆盖字段定义。
            string Mapped(string key, string fallback = "") => MappedValue(root, overlay, key, fallback);
            var tableId = Mapped("tableId", source.Source.LinkConfigTableId); var tableName = Mapped("table");
            // 非冗余单选的弹层、导入/导出与辅助接口必须使用同一已证明目标页。
            var selection=source.Source.ControlKind=="SelectPage"?NonRedundantSelectionCompilation.Resolve(model,owner,page,source):null;
            var target = selection?.Target ?? model.Tables.SingleOrDefault(t => !string.IsNullOrEmpty(tableId) ? t.Source.Id == tableId : t.Source.TableName == tableName);
            var functionPageId = functionForm ? Mapped("pageId", source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString()) : "";
            if (functionPageId.Length > 0)
            {
                var published = model.Tables.SingleOrDefault(table => table.Pages.Any(candidate => candidate.Source.Id == functionPageId));
                if (published is null || target is not null && target != published ||
                    tableId.Length > 0 && tableId != published.Source.Id ||
                    tableName.Length > 0 && tableName != published.Source.TableName ||
                    source.Source.LinkConfigTableId.Length > 0 && source.Source.LinkConfigTableId != published.Source.Id ||
                    source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString() is { Length: > 0 } linked && linked != functionPageId)
                    throw new InvalidOperationException("功能表下拉的已发布目标页与声明目标表或页面不一致。");
                target = published;
            }
            else if (source.Source.ControlKind == "List" && tableId.Length == 0 && tableName.Length == 0)
            {
                // 显式全局页可证明实体；纯冗余仍沿旧实体查询，固定范围由实际发布页核验。
                var linkedTarget = ForeignValidationRenderer.Target(model, source);
                if (Mapped("pageId").Length == 0 ||
                    linkedTarget is not null && (UsesProjectListPage(model,linkedTarget,page,source) ||
                        linkedTarget.IsGlobal))
                    target = linkedTarget;
            }
            if (target is null) continue; // 保留尚未移植的外部关系配置，能力清单明确列出未接入字段。
            if (target.Source.IsFunctionTable == 1)
                throw new InvalidOperationException("功能表没有可读取的候选记录：" + target.Source.TableName);
            if (!target.IsGlobal && !target.Columns.Any(column => column.Source.ColumnName == "yz_project_id"))
                throw new InvalidOperationException("关联目标未声明项目归属或明确的全局范围：" + target.Source.TableName);
            var displayField = SelectionControlDetail.NormalizeNameField(Mapped("nameField", "name"));
            var name = selection?.Name ?? target.Columns.SingleOrDefault(c =>
                c.Source.ColumnName.Equals(displayField, SelectionControlDetail.DisplayComparison(source.Source.ControlKind)));
            if (name is null) continue;
            var typedName = DerivedRelationNamesCompilation.IsTypedName(model, owner, target, name);
            // 原整数下拉可展示真实主键。显示、候选和写入都沿外键已声明的实体及实际发布页。
            var listId = name.IsId && !functionForm && source.Source.ControlKind == "List" &&
                source.Type == "long?" && source.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal) &&
                !owner.IsGlobal && name.Type == "long" &&
                NonRedundantReadCompilation.Physical(model,owner,source) && NonRedundantReadCompilation.Physical(model,target,name) &&
                ForeignValidationRenderer.Target(model,source)?.Source.Id == target.Source.Id &&
                (tableName.Length == 0 || tableName == target.Source.TableName);
            if (name.Type != "string?" && !typedName && selection?.Name.IsId!=true && !listId) continue;
            if (ManagerCredentialCompilation.IsCredential(target,name)) throw new InvalidOperationException("账号凭据不能作为关系名称、候选或导出读取列。");
            var targetPage = selection?.TargetPage ?? (functionPageId.Length > 0
                ? target.Pages.Single(candidate => candidate.Source.Id == functionPageId)
                : ListTargetPage(model, target, page, source));
            if (functionForm && target.IsGlobal && functionPageId.Length == 0)
                throw new InvalidOperationException("功能表下拉的全局目标需要显式发布页面。");
            var globalListPageScope = false;
            var globalFixedSelection = false;
            var globalSelectionPageOverride = false;
            if(!functionForm&&target.IsGlobal&&(owner.Source.IsRongyu==0||!source.IsSystem))
            {
                var global=GlobalTargetForPage(model,owner,page,source,target);
                targetPage=target.Pages.Single(candidate=>candidate.Source.Id==global.Page.Id);
                globalListPageScope=global.UsesListPageScope;
                globalFixedSelection=global.FixedSelectionPage||global.ScopedPhysicalSelectionParent;
                globalSelectionPageOverride=global.UsesSelectionPageScope;
                if(name.Source.Id!=global.Name.Id&&!listId&&selection?.Name.IsId!=true)
                    throw new InvalidOperationException("全局关系页级名称覆盖与固定显示来源不一致。");
            }
            if(owner.IsGlobal&&!target.IsGlobal&&GlobalCachedSourceCompilation.ForModel(model)
                .SingleOrDefault(binding=>binding.Source.Source.Id==owner.Source.Id&&binding.Foreign.Source.Id==source.Source.Id) is {} parent)
            {
                targetPage=target.Pages.Single(candidate=>candidate.Source.Id==parent.Page.Source.Id);
                if(name.Source.Id!=parent.Name.Source.Id)throw new InvalidOperationException("普通父关系页级名称与发布来源不一致。");
            }
            if (targetPage is null) continue;
            var projectListPage = !functionForm && UsesProjectListPage(model,target,page,source);
            var listPageOverride = globalListPageScope || projectListPage && overlay.ContainsKey("pageId");
            if (listId && !target.IsGlobal && Mapped("pageId") is {Length:>0} declaredPage && declaredPage != targetPage.Source.Id)
                throw new InvalidOperationException("主键下拉的目标页声明与写入关系不一致。");
            if (!targetPage.Readable.Any(column => column.Source.Id == name.Source.Id)) throw new InvalidOperationException("关联名称列未在目标页开放读取。");
            // 原单选的附加条件已经逐项证明属于目标页，逻辑父和固定条件由同一页面计划执行。
            var sharedTree = functionForm?null:CascadeTreeReadCompilation.CommonFixedSourceParent(model,owner,page,target,targetPage,singleChoice:true);
            var fixedParent = functionForm
                ? FunctionTableSelectionCompilation.PublishedParent(model, target, targetPage, source.Source.ControlKind)
                : sharedTree is null?DerivedRelationNamesCompilation.SingleParent(model,target,targetPage)??
                    PhysicalTargetForLogicalSource(model,owner,page,target,targetPage):null;
            // 全局树的业务键必须来自共用的已发布树路径，不能进入通用全局主键校验。
            if(fixedParent is {Global:true,SelfTreeBusinessParent:true})
                throw new NotSupportedException("原单选的来源与字典必须共用同一全局自树父路径。");
            var where = source.Source.ControlKind == "List"
                ? ProjectScopedSingleRelationTarget.ListWhereSql(model.Catalog,page.Source,source.Source)
                : selection is not null && (excelOnly || selection.ImportCondition is not null ||
                    fixedParent is { Logical:true } or { AdditionalTargets.Count:>0 } ||
                    FixedPageConditionCompilation.HasLogicalFields(targetPage)) ? "" : selection?.Definition.WhereSql ?? Mapped("whereSql");
            // 共用下拉的重复条款已由字典页执行，候选、保存和 Excel 只应用一次同一范围。
            if(!string.IsNullOrWhiteSpace(where)&&SelectionDisplayFieldCompilation.UsesSharedCascadeDictionary(
                model,owner,source,target,targetPage,name))where="";
            // 附加联接沿实际字典页解析；共用文本父键时仍需证明来源和目标的业务键。
            var textParent=source.Source.ControlKind=="List"&&target.Source.IsRongyu==0&&!string.IsNullOrWhiteSpace(where)
                ?SharedRedundantParentCompilation.CommonTextParent(model,owner,page,target,targetPage,
                    allowSparseTarget:true,allowCompoundSource:true)??
                    NonRedundantCrossParentCompilation.CommonTextParent(model,owner,page,target,targetPage,allowCompoundSource:true)
                :null;
            var globalList=source.Source.ControlKind=="List"&&!functionForm&&target.IsGlobal&&target.Source.IsRongyu==0;
            var (scopes, conditions) = RelationConditionsCompilation.Compile(model,owner,page,target,where,
                allowLogicalList:selection is null,allowLogicalListJoin:textParent is not null||
                    projectListPage&&target.Source.IsRongyu==0||globalList);
            var redundantControlUpper=!functionForm&&source.Source.ControlKind=="List"&&fixedParent is null&&
                scopes.Any(scope=>scope.Source=="parent")&&
                SharedRedundantParentCompilation.HasListUpper(model,owner,page,source,targetPage);
            string? controlParentPageId=null;
            if(functionForm&&source.Source.ControlKind=="List")
            {
                var fields = scopes.Where(scope => scope.Source == "parent").Select(scope => scope.Column.Source).ToArray();
                var controlParent = NonRedundantReads.ResolveFunctionListControlParent(model.Catalog, target.Source,
                    targetPage.Source, fixedParent, fields);
                fixedParent = controlParent.Scope;
                controlParentPageId = controlParent.ParentPage?.Id;
            }
            else if(redundantControlUpper||source.Source.ControlKind=="List"&&fixedParent is null&&target.IsGlobal&&
                owner.Source.IsRongyu==0&&
                scopes.Any(scope=>scope.Source=="parent"&&ForeignValidationRenderer.Target(model,scope.Column)?.IsGlobal==true)&&
                ((!owner.IsGlobal||NonRedundantReadCompilation.GlobalExactProjectBusinessPage(owner,page))&&
                    page.Scopes.Where(scope=>scope.Source=="parent").ToArray() is [var sourceScope]&&sourceScope.Column==source&&
                    !target.Columns.Any(field=>field.Source.ColumnName=="yz_project_id")||
                    page.Scopes.Count(scope=>scope.Source=="parent")>1&&
                    SharedGlobalParentCompilation.ForColumn(model,owner,page,source).Any(path=>path.HasControlUpper)))
            {
                // 同父混合页由实际项目和级联层证明上级，仅独立单父入口沿用原精确页资格。
                var fields=scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column.Source.Id).ToArray();
                var controlParent=NonRedundantReads.ResolveControlGlobalParent(model.Catalog,target.Source.Id,targetPage.Source.Id,fields);
                fixedParent=controlParent.Scope;
                controlParentPageId=controlParent.Page.Id;
            }
            if(globalList&&conditions is {JoinedFields.Count:>0}&&
                !conditions.JoinedFields.SetEquals(GlobalCrossTableTarget.ListJoinedConditionFields(model.Catalog,
                    target.Source,targetPage.Source,conditions.JoinedFields)))
                throw new NotSupportedException("全局下拉的联接条件必须属于实际发布字典页。");
            if ((conditions is not null||FixedPageConditionCompilation.HasLogicalFields(targetPage))&&
                !functionForm && ForeignValidationRenderer.Target(model,source)?.Source.Id!=target.Source.Id)
                throw new InvalidOperationException("固定条件的候选必须与外键及显示来源的目标一致。");
            var sourceParents = page.Scopes.Where(scope => scope.Source == "parent").Select(scope => Parent(model, scope.Column, owner, page)).DistinctBy(parent => parent.Source.Id).ToArray();
            var accountParent=SharedRedundantParentCompilation.HasAccountPath(model,target,targetPage);
            var exactGlobalDictionary=GlobalCrossTableTarget.HasExactSingleProjectScope(model.Catalog,target.Source,targetPage.Source);
            var globalSparseSingleSource=exactGlobalDictionary&&owner.IsGlobal&&owner.Source.IsRongyu==0;
            var globalStoredSingleSource=exactGlobalDictionary&&owner.IsGlobal&&
                GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,owner.Source);
            var storedInt32Target=owner.Source.IsRongyu is (0 or 1)&&target.Source.IsRongyu==1&&
                (!owner.IsGlobal||globalSparseSingleSource||globalStoredSingleSource)&&
                (!target.IsGlobal||exactGlobalDictionary&&fixedParent?.StoredCrossInt32Key is not null)&&
                NonRedundantCrossParentCompilation.UsesInt32Parent(model,target,targetPage);
            var targetParents = targetPage.Scopes.Concat(scopes).Where(scope => scope.Source == "parent")
                .Select(scope => fixedParent?.HasTarget(scope.Column.Source.Id)==true
                    ?model.Tables.Single(table=>table.Source.Id==fixedParent.Parent.Id)
                    :accountParent||sharedTree is not null||storedInt32Target
                        ?Parent(model,scope.Column,target,targetPage):Parent(model,scope.Column))
                .DistinctBy(parent => parent.Source.Id).ToArray();
            var binding = FixedParentRelationCompilation.Resolve(model, page, source, sourceParents, targetParents, targetPage.Scopes.Concat(scopes).ToArray());
            if(sharedTree is not null&&(binding.Declared||
                scopes.Any(scope=>scope.Source=="parent"&&!targetPage.Scopes.Contains(scope))||
                ForeignValidationRenderer.Target(model,source)?.Source.Id!=target.Source.Id))
                throw new NotSupportedException("关联必须引用实际发布字典及同一自树父业务键。");
            ColumnModel? sharedTextParent=null;
            // 即使实体相同，文本业务键也不能隐式代入关系目标的主键父范围。
            if(sharedTree is null&&targetParents.Any(parent=>sourceParents.Any(sourceParent=>sourceParent.Source.Id==parent.Source.Id))&&
                CrossTableReadCompilation.TextSourceParent(model,owner,page) is not null)
            {
                sharedTextParent=textParent??SharedRedundantParentCompilation.CommonTextParent(model,owner,page,target,targetPage,
                    allowSparseTarget:true,allowCompoundSource:true,allowGlobalExactTarget:exactGlobalDictionary,
                    allowGlobalStoredSingleSource:globalStoredSingleSource)??
                    NonRedundantCrossParentCompilation.CommonTextParent(model,owner,page,target,targetPage,
                        allowStoredTarget:true,allowGlobalTarget:exactGlobalDictionary,allowCompoundSource:true,
                        allowGlobalSingleSource:globalSparseSingleSource);
                // 非冗余字典的联接名称交由实际发布页的固定投影证明，父键仍使用两页共同的文本业务键。
                var nameStorage=MetadataStoragePolicy.ForTable(model.Catalog,target.Source).Kind(name.Source);
                if(sharedTextParent is null||binding.Declared||scopes.Any(scope=>scope.Source=="parent"&&scope.Column!=sharedTextParent&&
                    !(owner.Source.IsRongyu==0&&target.Source.IsRongyu==1&&targetPage.Scopes.Contains(scope)))||
                    nameStorage!=MetadataFieldStorage.Physical&&(target.Source.IsRongyu!=0||nameStorage!=MetadataFieldStorage.Join)||
                    name.Type!="string?"&&!typedName||
                    target.Source.IsRongyu!=0&&(FixedPageConditionCompilation.HasLogicalFields(targetPage)||
                        ExactDataManageCompilation.Declared(targetPage)&&
                        !ProjectScopedSingleRelationTarget.HasPhysicalSingleExact(model.Catalog,target.Source,targetPage.Source,source.Source.ControlKind)&&
                        !(exactGlobalDictionary&&GlobalCrossTableTarget.HasExactStoredTextParent(model.Catalog,target.Source,targetPage.Source))))
                    throw new NotSupportedException("关联目标与来源共用实体时，必须证明其父键也使用同一文本业务键。");
                if(target.Source.IsRongyu==1)
                {
                    // 全局精确字典的回显和维护必须随包保留实际发布父字段。
                    if(!exactGlobalDictionary)fixedParent=null;
                }
                // 非冗余字典的页条件、控件逻辑条件和精确匹配字段沿同一个已发布父计划验证。
                else if(fixedParent is not {Logical:true}||!fixedParent.HasTarget(sharedTextParent.Source.Id,logicalOnly:true))
                    throw new NotSupportedException("关联目标的文本父键必须沿目标页实际级联路径读取。");
                if(target.Source.IsRongyu==1)
                {
                    // 页面和控件共用已维护的物理副本，凭据别名和无效路径不能参与候选。
                    var conditionFields=(targetPage.Condition?.Syntax.Fields??[]).Concat(conditions?.Syntax.Fields??[])
                        .Concat(selection?.ImportCondition?.Syntax.Fields??[]).Distinct(StringComparer.Ordinal);
                    foreach(var conditionField in conditionFields)
                    {
                        var column=target.Columns.Single(member=>member.Source.ColumnName==conditionField);
                        if(GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")&&
                            !ProjectScopedSingleRelationTarget.IsStoredConditionCache(model.Catalog,target.Source,column.Source))
                            throw new NotSupportedException("冗余字典的附加联接条件需要同类型的非凭据标量副本。");
                    }
                }
            }
            IReadOnlyList<(ColumnModel Column, bool Descending)>? ordering = null;
            ColumnModel[] independentOrder = [];
            var usesFixedListOrder = fixedCandidateQuery && source.Source.ControlKind == "List";
            // 固定计划逐键合并。页面显式留空时回到目标页，不重新采用表级字段排序。
            var orderBy = usesFixedListOrder ? Text(overlay.ContainsKey("orderBy") ? overlay : root, "orderBy") :
                selection?.Definition.OrderBy ?? Mapped("orderBy");
            if (usesFixedListOrder && string.IsNullOrWhiteSpace(orderBy))
            {
                var linkedPage = Text(overlay.ContainsKey("pageId") ? overlay : root, "pageId");
                if (string.IsNullOrWhiteSpace(linkedPage))
                    linkedPage = source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
                // 自动寻找的目标页供权限和名称使用，只有原声明绑定的实际页面才能提供默认排序。
                if (linkedPage == targetPage.Source.Id)
                    orderBy = targetPage.Source.OrderBy;
            }
            // 单选弹层和辅助回读采用同一目标排序，包括稳定的主键次序。
            if (typedName && selection is not null)
                ordering = FixedPageQueryCompilation.For(target, targetPage).DefaultOrder;
            else if (!string.IsNullOrWhiteSpace(orderBy) && (binding.Binding is not null || source.Source.ControlKind == "List"))
            {
                try
                {
                    var order = GenerationModel.ValidateOrderBy(orderBy, target.Columns,
                        caseInsensitiveColumns: source.Source.ControlKind == "List").ToList();
                    var joined = order.Select(item => item.Column).Where(column =>
                        !NonRedundantReadCompilation.Physical(model, target, column) &&
                        !(target.Source.IsRongyu == 0 && column.Source.Id == name.Source.Id)).DistinctBy(column => column.Source.Id).ToArray();
                    if (order.Any(item => item.Column.IsJsonArray || item.Column.Source.ControlKind is "Title" or "Tab" ||
                            ManagerCredentialCompilation.IsCredential(target, item.Column)) ||
                        joined.Length > 0 && (source.Source.ControlKind != "List" || binding.Declared ||
                            joined.Any(column => !CascadeTargetOrderCompilation.CanUseJoin(model, target, targetPage, column))))
                        throw new InvalidOperationException("候选排序须引用物理标量、当前显示名或目标页开放的固定单值联接。");
                    independentOrder = joined;

                    // 原排序不含主键时补稳定次序，避免同值候选在两页之间换位。
                    if (!order.Any(item => item.Column.IsId))
                        order.Add((target.Columns.Single(column => column.IsId), false));
                    ordering = order;
                }
                catch (InvalidOperationException) when (binding.Binding is not null)
                {
                    binding = new(true, null, "固定归属候选排序不能安全编译。");
                }
            }
            var scopedStoredList=target.Source.IsRongyu==1&&
                (globalListPageScope||projectListPage&&
                    ProjectScopedSingleRelationTarget.ListPageId(model.Catalog,page.Source,source.Source)==targetPage.Source.Id)&&
                (HasStoredListRange(targetPage)||conditions is not null||scopes.Any(scope=>scope.Source=="parent"));
            var selectionParent=selection is null?null:
                ProjectScopedSingleRelationTarget.PhysicalSelectionParent(model.Catalog,target.Source,targetPage.Source);
            var storedSelectionParent=target.Source.IsRongyu==1?selectionParent:null;
            // 业务读取按已发布单选页过滤已保存的名称，单选及 Excel 仍各自校验目标精确权限。
            var scopedStoredSelection=storedSelectionParent is not null||
                selection is not null&&owner.Source.IsRongyu==0&&!owner.IsGlobal&&!target.IsGlobal&&
                target.Source.IsRongyu==1&&targetPage.Condition is not null&&
                (!ExactDataManageCompilation.Declared(targetPage)||
                    ProjectScopedSingleRelationTarget.HasPhysicalSingleExact(model.Catalog,target.Source,targetPage.Source,"SelectPage"));
            var sourceKeys=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column)
                .DistinctBy(column=>column.Source.Id).ToArray();
            var projectParentScope=sharedTree is null&&sharedTextParent is null&&!functionForm&&!binding.Declared&&!owner.IsGlobal&&!target.IsGlobal&&
                (selectionParent is not null||scopedStoredList||source.Source.ControlKind=="List"&&target.Source.IsRongyu==0);
            var sameParentTable=sourceParents is [var sourceParent]&&targetParents is [var targetParent]&&
                sourceParent.Source.Id==targetParent.Source.Id;
            // 替代业务键不能仅凭父表相同就沿用同一个父参数。
            var sharedInt32CrossParent=sameParentTable&&owner.Source.IsRongyu is (0 or 1)&&
                (!owner.IsGlobal||globalStoredSingleSource||globalSparseSingleSource)&&(!target.IsGlobal||exactGlobalDictionary)&&
                target.Source.IsRongyu is (0 or 1)&&
                (storedInt32Target||NonRedundantCrossParentCompilation.UsesInt32Parent(model,owner,page)||
                    target.Source.IsRongyu==0&&NonRedundantCrossParentCompilation.UsesInt32Parent(model,target,targetPage));
            var storedInt32Parent=sharedInt32CrossParent&&storedInt32Target;
            if(sharedInt32CrossParent&&(binding.Declared||
                !storedInt32Parent&&fixedParent is not {Logical:true,Global:false}||
                scopes.Any(scope=>scope.Source=="parent"&&(storedInt32Parent?!targetPage.Scopes.Contains(scope):
                    fixedParent?.HasTarget(scope.Column.Source.Id,logicalOnly:true)!=true))||
                !NonRedundantCrossParentCompilation.SharesInt32Parent(model,owner,page,target,targetPage,
                    allowGlobalSingleSource:globalStoredSingleSource||globalSparseSingleSource)))
                throw new NotSupportedException("原单值关联的来源和目标必须共用同一发布的跨表 INT 父键。");
            // 稀疏槽虽占物理列，页面父键仍沿级联读取。只有普通物理外键才能进入复合物理父级证明。
            var compoundSource=projectParentScope&&!sharedInt32CrossParent&&sameParentTable&&sourceKeys.Length>1&&
                sourceKeys.All(column=>NonRedundantReadCompilation.Physical(model,owner,column)&&
                    !NonRedundantCrossParentCompilation.Managed(model,owner,page,column));
            var targetKeys=targetPage.Scopes.Concat(scopes).Where(scope=>scope.Source=="parent")
                .Select(scope=>scope.Column).DistinctBy(column=>column.Source.Id).Take(2).ToArray();
            // 目标复合范围及一对一的文本父键都使用实际发布字段，同父关系不依赖字符串隐式等值。
            var compoundTarget=projectParentScope&&!storedInt32Parent&&targetParents.Length==1&&targetKeys.Length>1;
            var singleTextParent=projectParentScope&&!storedInt32Parent&&sameParentTable&&sourceKeys is [var singleSource]&&targetKeys is [var singleTarget]&&
                (singleSource.Type=="string?"||singleTarget.Type=="string?")&&
                NonRedundantReadCompilation.Physical(model,owner,singleSource)&&NonRedundantReadCompilation.Physical(model,target,singleTarget);
            var publishedParent=selectionParent;
            if(publishedParent is null&&(compoundSource||compoundTarget||singleTextParent))
            {
                var fields=target.Columns.Select(column=>column.Source.ColumnName);
                var targetTerms=FixedConditionPlan.Compile(targetPage.Source.WhereSql,fields).Terms;
                var controlTerms=FixedConditionPlan.Compile(where,fields).Terms;
                publishedParent=MultiTargetParentScope.CompileListPage(model.Catalog,target.Source,targetTerms.Concat(controlTerms));
            }
            var compoundProjectSource=compoundSource?publishedParent?.SingleSource(model.Catalog,owner.Source,source.Source,page.Source):null;
            if(compoundSource&&compoundProjectSource is not {AdditionalColumns.Count:>0})
                throw new InvalidOperationException("原单值关联缺少已发布的来源复合物理父键。");
            var canonicalProjectParent=singleTextParent&&publishedParent is {Logical:false,Global:false}&&
                publishedParent.SingleSource(model.Catalog,owner.Source,source.Source,page.Source).Column.Id==sourceKeys[0].Source.Id;
            var parentProof=sharedTree is not null?MultiTargetParentScope.CompileProjectSelfTreeSinglePage(model.Catalog,target.Source,targetPage.Source):
                sharedTextParent is null?fixedParent??storedSelectionParent:fixedParent;
            // 同父下拉条件允许由当前页配置，只从该页认领实际开放的上级来源键。
            var mixedControlUpper=controlParentPageId is not null&&page.Scopes.Count(scope=>scope.Source=="parent")>1;
            var sourceBinding=compoundProjectSource??(parentProof is null||functionForm?null:
                redundantControlUpper?parentProof.IndependentStoredListUpper(model.Catalog,owner.Source,source.Source,page.Source):
                sharedTree is not null||owner.Source.IsRongyu==0&&(mixedControlUpper||globalListPageScope||!owner.IsGlobal&&!target.IsGlobal)
                    ?parentProof.SingleSource(model.Catalog,owner.Source,source.Source,page.Source)
                    :parentProof.SingleSource(model.Catalog,owner.Source,source.Source));
            if(fixedParent is {Global:true}&&sourceBinding is {AdditionalColumns.Count:>0})
                NonRedundantReads.RequireCompoundGlobalSourceParent(model.Catalog,target.Source.Id,targetPage.Source.Id,sourceBinding);
            if (functionForm && targetParents.Length > 1)
                throw new InvalidOperationException("功能表下拉必须绑定唯一目标父范围。");
            var mixedStoredTextParent=sharedTextParent is not null&&owner.Source.IsRongyu==0&&target.Source.IsRongyu==1;
            ColumnModel? functionParentBusinessKey = null;
            if (functionForm && source.Source.ControlKind == "List" && targetParents is [var functionParent] &&
                fixedParent is { } functionScope &&
                (functionScope.StoredCrossInt32Key ?? functionScope.LogicalAlternateKey(model.Catalog, target.Source)) is { } publishedKey)
            {
                // 单个表单值只能绑定同一个发布键，物理副本和稀疏层位均须逐一核对。
                if (functionScope.Logical && !functionScope.HasSameLogicalKey(model.Catalog, target.Source) ||
                    targetPage.Scopes.Concat(scopes).Any(scope => scope.Source == "parent" &&
                        !functionScope.HasTarget(scope.Column.Source.Id, logicalOnly: functionScope.Logical)))
                    throw new InvalidOperationException("功能表 List 的父级范围必须共用同一个已发布业务键。");
                functionParentBusinessKey = functionParent.Columns.Single(column => column.Source.Id == publishedKey.Id);
            }
            // 仅目标实际发布 INT 业务键时，允许原功能表使用 INT 表单字段作为父值。
            var fixedSourceParent = functionForm && targetParents.Length == 1
                ? FunctionTableSelectionCompilation.ResolveParentField(page, source, targetParents[0].Source,
                    allowInt32: functionParentBusinessKey is { Type: "int?" })
                : mixedStoredTextParent||storedInt32Parent ? sourceKeys.MinBy(column=>column.Source.Id,StringComparer.Ordinal)
                : sourceBinding is null ? null : owner.Columns.Single(column => column.Source.Id == sourceBinding.Column.Id);
            var relation=new RelationModel(source,target,targetPage,name,"findNameId"+target.Name+source.Source.Id,scopes,sourceParents,targetParents,binding,ordering,conditions,
                fixedSourceParent,fixedParent,mixedStoredTextParent||storedInt32Parent&&owner.Source.IsRongyu==0||sourceBinding?.LogicalPages.Count>0)
            {
                OptionDetail = !forExcel && source.Source.ControlKind == "List"
                    ? ListOptionDetailProjection.Resolve(model, owner, page, source, target, field?.Extra.GetValueOrDefault("controlDetail").ToString())
                    : null,
                ListPageOverride = listPageOverride,
                SelectionPageOverride = globalSelectionPageOverride,
                ScopedStoredSingle = storedInt32Parent||exactGlobalDictionary&&sharedTextParent is not null&&target.Source.IsRongyu==1||
                    sharedTextParent is null&&(scopedStoredList||scopedStoredSelection||
                    sharedTree is not null&&target.Source.IsRongyu==1),
                SharedTextParent = sharedTextParent,
                SharedInt32CrossParent = sharedInt32CrossParent,
                SharedSelfTreeParent = sharedTree,
                FixedGlobalSelection = globalFixedSelection,
                CompoundProjectSource = compoundProjectSource is not null,
                CompoundStoredBusinessSource = owner.Source.IsRongyu==1&&(sharedTextParent is not null||sharedInt32CrossParent)&&
                    (sourceBinding is {AdditionalColumns.Count:>0}||storedInt32Parent&&sourceKeys.Length>1),
                CompoundProjectTarget = compoundTarget&&publishedParent is {Logical:false,Global:false,AdditionalTargets.Count:>0},
                CanonicalProjectParent = canonicalProjectParent||storedInt32Parent&&targetKeys.Any(column=>column.Type=="string?"),
                IndependentOrder = independentOrder,
                FunctionForm = functionForm,
                FunctionParentBusinessKey = functionParentBusinessKey,
                ControlParentPageId = controlParentPageId,
                ImportCondition = selection?.ImportCondition,
                ExcelOnly = excelOnly,
                StoredNameWrite = storedNameWrite,
                CompoundGlobalSource = fixedParent is {Global:true}&&sourceBinding is {AdditionalColumns.Count:>0},
                ExcelTargetExact = (excelSelection || storedNameWrite) && ExactDataManageCompilation.Declared(targetPage)
            };
            // 中间页的目标绑定只复用关系定义；外层计划随后编译完整的名称，避免孙级名称校验反复进入同一页。
            if (scopeSourceId is null && relation.IndependentOrder.Count > 0)
                DerivedRelationNamesCompilation.RequireCandidateOrder(model, relation);
            if(scopeSourceId is null&&(DerivedRelationNamesCompilation.UsesFixedRead(model,relation)||relation.IndependentOrder.Count>0))
                _=DerivedRelationNamesCompilation.Require(model,owner,page,relation);
            relations.Add(relation);
        }
        return relations;
    }

    /// <summary>读取原下拉的有效名称配置，无需重新编译候选条件。</summary>
    internal static string ListNameField(GenerationModel model, PageModel page, ColumnModel source)
    {
        var field = model.Catalog.ConfigPageColumns.SingleOrDefault(item =>
            item.ConfigPageId == page.Source.Id && item.ConfigColumnId == source.Source.Id);
        return SelectionControlDetail.NormalizeNameField(MappedValue(Definition(source.Source.ControlDetail),
            Definition(field?.Extra.GetValueOrDefault("controlDetail").ToString() ?? ""), "nameField", "name"));
    }

    /// <summary>同一关联的列表和详情从原外键展示主键，名称页继续使用表级辅助属性。</summary>
    internal static bool ListDisplaysId(GenerationModel model, PageModel page, ColumnModel source)
    {
        return source.Source.ControlKind == "List" && source.Type == "long?" && ListIdSetting(model,page,source) &&
            ForPage(model,page,scopeSourceId:source.Source.Id).SingleOrDefault()?.NameColumn.IsId == true;
    }

    /// <summary>列表和服务范围采用相同覆盖键，空页配置继续继承字段。</summary>
    private static bool ListIdSetting(GenerationModel model,PageModel page,ColumnModel source)
    {
        return ListNameField(model, page, source) == "id";
    }

    /// <summary>同一业务父表允许中间页从级联取得父键，目标页使用该表的真实物理外键。</summary>
    private static MultiTargetParentScope? PhysicalTargetForLogicalSource(GenerationModel model,TableModel owner,PageModel sourcePage,
        TableModel target,PageModel targetPage)
    {
        if(owner.IsGlobal||target.IsGlobal||owner.Source.IsRongyu!=0||target.Source.IsRongyu!=0||
            targetPage.Scopes.Count(scope=>scope.Source=="parent")!=1)return null;
        var sourceParents=sourcePage.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column).ToArray();
        if(!sourceParents.Any(column=>NonRedundantCrossParentCompilation.Find(model,owner,sourcePage,column) is not null))
            return null;
        var condition=FixedConditionPlan.Compile(targetPage.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName));
        var parent=MultiTargetParentScope.Compile(model.Catalog,target.Source,condition);
        return parent is {Logical:false,Global:false}&&
            sourceParents.All(column=>Parent(model,column,owner,sourcePage).Source.Id==parent.Parent.Id)?parent:null;
    }

    /// <summary>候选按实际来源页解析；维护仍直接使用全表唯一的名称副本证明。</summary>
    internal static GlobalSingleRelationPlan GlobalTargetForPage(GenerationModel model,TableModel owner,PageModel page,
        ColumnModel source,TableModel target)
    {
        var sharedCascade=target.Source.IsRongyu==1&&SelectionDisplayFieldCompilation.SharedCascadeDisplay(owner,source) is not null;
        if(owner.Source.IsRongyu==1)
            return GlobalSingleRelationTarget.RequireCachedForPage(model.Catalog,owner.Source,source.Source,target.Source,page.Source,sharedCascade);
        return GlobalSingleRelationTarget.RequireRealtimeForPage(model.Catalog,owner.Source,source.Source,target.Source,page.Source,sharedCascade);
    }

    /// <summary>有账号或逻辑范围的下拉即使隐藏，也须复核默认值和最终持久化值。</summary>
    private static bool FixedListTarget(GenerationModel model,PageModel page,ColumnModel source)
    {
        if(source.Source.ControlKind!="List"||ForeignValidationRenderer.Target(model,source) is not {} target)return false;
        // 已声明的非冗余目标页即使在隐藏入口也必须可解析，不能把失效绑定当作无范围。
        if (ListTargetPage(model,target,page,source,requireExplicit:UsesProjectListPage(model,target,page,source)) is not {} targetPage)
            return false;
        if(HasFixedTargetScope(target,targetPage)||DerivedRelationNamesCompilation.UsesExactSingleTarget(target,targetPage)||ListIdSetting(model,page,source))return true;
        var effective=ProjectScopedSingleRelationTarget.ListWhereSql(model.Catalog,page.Source,source.Source);
        var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
        return CascadeTreeReadCompilation.CommonFixedSourceParent(model,owner,page,target,targetPage,singleChoice:true) is not null||
            SharedRedundantParentCompilation.CommonTextParent(model,owner,page,target,targetPage) is not null||
            CrossTableStorageColumns.DeclaresStoredInt32Parent(model.Catalog,target.Source,targetPage.Source)||
            target.Source.IsRongyu==1&&NonRedundantCrossParentCompilation.CommonTextParent(model,owner,page,target,targetPage,allowStoredTarget:true) is not null||
            target.Source.IsRongyu==1 && UsesProjectListPage(model,target,page,source) &&
                ProjectScopedSingleRelationTarget.ListPageId(model.Catalog,page.Source,source.Source)==targetPage.Source.Id &&
                (HasStoredListRange(targetPage) || !string.IsNullOrWhiteSpace(effective)) ||
            RelationConditionsCompilation.HasLogicalListFields(target,effective)||
            target.Source.IsRongyu==0&&HasJoinedListCondition(model,target,targetPage,effective);
    }

    /// <summary>隐藏下拉也登记实际发布字典的联接条件，确保默认和保存使用同一过滤。</summary>
    private static bool HasJoinedListCondition(GenerationModel model,TableModel target,PageModel page,string definition)
    {
        var fields=FixedConditionPlan.Compile(definition,target.Columns.Select(column=>column.Source.ColumnName)).Fields;
        return (target.IsGlobal?GlobalCrossTableTarget.ListJoinedConditionFields(model.Catalog,target.Source,page.Source,fields):
            ProjectScopedSingleRelationTarget.JoinedConditionFields(model.Catalog,target.Source,page.Source,fields)).Count>0;
    }

    /// <summary>隐藏的单选必须沿实际固定目标页复核默认和提交值。</summary>
    private static bool FixedSelectionTarget(GenerationModel model,PageModel page,ColumnModel source,bool includeExact)
    {
        if(source.Source.ControlKind!="SelectPage"||ForeignValidationRenderer.Target(model,source) is not {} target)return false;
        var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
        // 只有内部保存和选档需要追加精确权限专用的范围。普通弹窗仍直接打开实际单选页。
        bool HasScope(PageModel candidate)=>includeExact&&DerivedRelationNamesCompilation.UsesExactSingleTarget(target,candidate)||
            target.Source.IsRongyu==0&&(HasFixedTargetScope(target,candidate)||
                NonRedundantReadCompilation.SelfTreeExactColumn(target,candidate) is not null)||
            target.Source.IsRongyu==1&&(ProjectScopedSingleRelationTarget.PhysicalSelectionParent(model.Catalog,target.Source,candidate.Source) is not null||
                SharedRedundantParentCompilation.CommonTextParent(model,owner,page,target,candidate) is not null||
                CrossTableStorageColumns.DeclaresStoredInt32Parent(model.Catalog,target.Source,candidate.Source));
        if(!target.Pages.Any(HasScope))return false;
        var field=model.Catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==source.Source.Id);
        var definition=SelectionControlDefinition.Resolve(source,field);
        return target.Pages.Any(candidate=>candidate.Source.Id==definition.PageId&&HasScope(candidate));
    }

    /// <summary>目标页固定条件或父范围用于候选和内部最终值校验，包括原本隐藏的外键。</summary>
    internal static bool HasFixedTargetScope(TableModel target,PageModel targetPage)=>
        FixedPageConditionCompilation.HasLogicalFields(targetPage)||FixedPageConditionCompilation.HasAccountVariables(targetPage)||
        NonRedundantReadCompilation.GlobalSingleParentPage(target,targetPage)||HasProjectTargetScope(target,targetPage);

    /// <summary>项目内 R0 目标的额外固定范围也用于保护手写规则提交的外键与父键。</summary>
    internal static bool HasProjectTargetScope(TableModel target,PageModel targetPage)=>
        !target.IsGlobal&&target.Source.IsRongyu==0&&
        (targetPage.Condition is not null||targetPage.Scopes.Any(scope=>scope.Source=="parent"));

    /// <summary>主键下拉的目标发布页存在父范围时，写前复核及钩子使用同一条件。</summary>
    internal static bool HasFixedListIdParent(RelationModel relation) =>
        relation.SourceColumn.Source.ControlKind == "List" && relation.NameColumn.IsId && relation.TargetParents.Count > 0;

    /// <summary>运行时和私有写校验使用同一个原绑定页或原后台的无父目标页。</summary>
    internal static PageModel? ListTargetPage(GenerationModel model,TableModel target,PageModel page,ColumnModel source,
        bool requireExplicit=true)
    {
        var projectListPage = UsesProjectListPage(model,target,page,source);
        var explicitPage = projectListPage
            ? ProjectScopedSingleRelationTarget.ListPageId(model.Catalog,page.Source,source.Source)
            : source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        if (projectListPage && explicitPage.Length>0 &&
            ForeignValidationRenderer.Target(model,source)?.Source.Id!=target.Source.Id)
            throw new InvalidOperationException("下拉目标页必须使用原外键关联的同一实体。");
        return !string.IsNullOrWhiteSpace(explicitPage)
            ?target.Pages.SingleOrDefault(candidate=>candidate.Source.Id==explicitPage)
                ??(requireExplicit?throw new InvalidOperationException("关联目标页不存在或不属于目标表。"):null)
            :target.Pages.FirstOrDefault(candidate=>candidate.Source.YzAdminTypeId==page.Source.YzAdminTypeId&&!candidate.Scopes.Any(scope=>scope.Source=="parent"))
                ??target.Pages.FirstOrDefault(candidate=>!candidate.Scopes.Any(scope=>scope.Source=="parent"));
    }

    /// <summary>固定冗余字典可使用页面常量、账号和父参数，原纯冗余项目不进入此范围。</summary>
    private static bool HasStoredListRange(PageModel page) =>
        page.Condition is not null || page.Scopes.Any(scope=>scope.Source=="parent");

    /// <summary>项目内固定下拉采用已发布页面，系统固定归属和全局关系沿原专用入口。</summary>
    private static bool UsesProjectListPage(GenerationModel model,TableModel target,PageModel page,ColumnModel source) =>
        source.Source.ControlKind=="List" && !target.IsGlobal && target.Source.IsView==0 && target.Source.IsFunctionTable==0 &&
        (target.Source.IsRongyu==0 || target.Source.IsRongyu==1 && ProjectScopedSingleRelationTarget.UsesFixedListCandidates(model.Catalog)) &&
        !FixedParentRelationCompilation.HasDeclaration(model, page, source) &&
        model.Tables.Any(owner=>owner.Source.Id==page.Source.ConfigTableId && owner.Source.IsFunctionTable==0 &&
            (!owner.IsGlobal||NonRedundantReads.PublishedProjectTreeIntermediate(model.Catalog,owner.Source,page.Source,source.Source,target.Source) is not null));

    /// <summary>父范围必须引用真实已声明的表与项目键，不能按请求选择父定义。</summary>
    private static TableModel Parent(GenerationModel model, ColumnModel column, TableModel? owner=null, PageModel? page=null)
    {
        if(owner is not null&&page is not null&&CascadeTreeReadCompilation.SourceParent(model,owner,page,column) is {} tree)
            return tree.Target;
        // 隐式跨表父位沿已证明读取链解析，不能靠列名前缀猜目标表。
        var cross=owner is not null&&page is not null?NonRedundantCrossParentCompilation.Find(model,owner,page,column):null;
        var redundant=owner is not null&&page is not null?SharedRedundantParentCompilation.ForColumn(model,owner,page,column).FirstOrDefault():null;
        var parent = redundant?.Level.Target ?? (cross is{} path?path.Read.Levels[path.Index].Target:PhysicalParent(model,column))
            ?? throw new InvalidOperationException("关联父范围缺少明确目标表：" + column.Source.ColumnName);
        if(parent.IsGlobal&&owner is not null&&page is not null&&GlobalCachedParentCompilation.ForColumn(model,owner,page,column)?.Target.Source.Id==parent.Source.Id)return parent;
        if(parent.IsGlobal&&(redundant is not null||cross is not null))return parent;
        if(parent.IsGlobal&&owner is not null&&page is not null&&MultiGlobalParentCompilation.PhysicalScopeTarget(model,owner,page) is not null)return parent;
        if(parent.IsGlobal&&owner is not null&&page is not null&&SharedGlobalParentCompilation.ForColumn(model,owner,page,column).Count>0)return parent;
        if (!parent.Columns.Any(candidate => candidate.Source.ColumnName == "yz_project_id")) throw new InvalidOperationException("关联父表未声明项目归属。");
        return parent;
    }

    /// <summary>物理父表的页级声明优先于列名前缀约定，生成关系与业务入口使用相同的解析规则。</summary>
    internal static TableModel? PhysicalParent(GenerationModel model,ColumnModel column)
    {
        var declared=MultiTargetParentScope.DeclaredPhysicalParent(model.Catalog,column.Source);
        return declared is not null
            ?model.Tables.SingleOrDefault(table=>table.Source.Id==declared.Id)
            :string.IsNullOrWhiteSpace(column.Source.LinkConfigTableId)
                ?model.Tables.SingleOrDefault(table=>table.Source.TableName+"_id"==column.Source.ColumnName)
                :null;
    }

    /// <summary>只接受对象，重复键不得导致不同入口采用不同配置解释。</summary>
    private static JsonObject Definition(string text)
    {
        if (JavaWhitespace.IsBlank(text)) return new();
        using var parsed = JsonDocument.Parse(text);
        if (parsed.RootElement.ValueKind != JsonValueKind.Object || parsed.RootElement.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != parsed.RootElement.EnumerateObject().Count())
            throw new InvalidOperationException("关联控件明细必须为无重复键的对象。");
        return JsonNode.Parse(text)!.AsObject();
    }
    /// <summary>控件和候选使用同一套非空页级覆盖规则。</summary>
    private static string MappedValue(JsonObject original, JsonObject overlay, string key, string fallback)
    {
        var value = Text(overlay, key);
        if (string.IsNullOrWhiteSpace(value)) value = Text(original, key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    /// <summary>映射键只接受标量字符串/数字，不把复杂对象转成 SQL。</summary>
    private static string Text(JsonObject source, string key) => source[key] is null ? "" : source[key]!.GetValueKind() is JsonValueKind.String or JsonValueKind.Number
        ? source[key]!.ToString() : throw new InvalidOperationException("关联控件映射字段类型无效。");
}
