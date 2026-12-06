using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Generation;

/// <summary>仅描述实际可证明的名称存储匹配；JSON数组必须由已交付数据库方言按元素匹配。</summary>
internal enum SelectionNameFilterKind { ScalarLike, IntegerLike, JsonArrayAnyLike, JoinedScalarLike, JoinedIntegerLike, JoinedJsonArrayAnyLike, TypedLike, JoinedTypedLike }
internal sealed record SelectionNameFilterBinding(ColumnModel Source,ColumnModel StorageColumn,string FilterKey,SelectionNameFilterKind Kind);
internal sealed record SelectionNameFilterGap(ColumnModel Source,string FilterKey,string Reason);
internal sealed record SelectionNameFilterPlan(IReadOnlyList<SelectionNameFilterBinding> Bindings,IReadOnlyList<SelectionNameFilterGap> Gaps)
{
    /// <summary>接入Query时仅替换相同键的普通case，不能移除其他源ID筛选。</summary>
    internal IReadOnlySet<string> ConsumedKeys=>Bindings.Select(binding=>binding.FilterKey).ToHashSet(StringComparer.Ordinal);
}

/// <summary>原选择控件名称筛选的固定元数据编译；不接收请求表名/列名/SQL，不连接数据库。</summary>
internal static class SelectionNameFilterCompilation
{
    /// <summary>冗余物理/数组名称与已证明的非冗余单值联接共用原键；缺口保留供完整包门禁判断。</summary>
    internal static SelectionNameFilterPlan ForPage(GenerationModel model,TableModel table,PageModel page)
    {
        if(page.Source.ConfigTableId!=table.Source.Id||!model.Tables.Any(candidate=>candidate.Source.Id==table.Source.Id&&candidate.Pages.Any(candidatePage=>candidatePage.Source.Id==page.Source.Id)))throw new ArgumentException("名称筛选页面不属于当前生成表。");
        var bindings=new Dictionary<string,SelectionNameFilterBinding>(StringComparer.Ordinal);var gaps=new List<SelectionNameFilterGap>();var ambiguous=new HashSet<string>(StringComparer.Ordinal);
        foreach(var source in page.Searchable.Where(column=>UsesNameInput(model,page,column)))
        {
            var storage=SelectionDisplayFieldCompilation.Resolve(table,source);var key=storage.JsonName;
            void Gap(string reason)=>gaps.Add(new(source,key,"选择页名称筛选尚未支持："+reason));
            void AddBinding(SelectionNameFilterKind bindingKind)
            {
                if(ambiguous.Contains(key)){Gap("多个来源控件声明了同一个名称筛选键。");return;}
                if(bindings.Remove(key,out var previous)){gaps.Add(new(previous.Source,key,"选择页名称筛选尚未支持：多个来源控件声明了同一个名称筛选键。"));Gap("多个来源控件声明了同一个名称筛选键。");ambiguous.Add(key);return;}
                bindings.Add(key,new(source,storage,key,bindingKind));
            }
            var effectiveKind=EffectiveFilterKind(model,page,source);
            var listNameInput=IsListTextOverlay(page,source,effectiveKind);
            if(effectiveKind!=source.Source.ControlKind&&!listNameInput){Gap("页级controlKind改变了名称筛选的存储种类，尚未建立完整证明。");continue;}
            if(table.Source.IsRongyu is not(0 or 1)){Gap("未识别的存储模式不能建立名称谓词。");continue;}
            try
            {
                if(listNameInput)
                {
                    var list=ListNameBinding(model,table,page,source,storage);
                    storage=list.StorageColumn;
                    key=list.FilterKey;
                    AddBinding(list.Kind);
                    continue;
                }
                var settings=model.Catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==source.Source.Id);
                var definition=SelectionControlDefinition.Resolve(source,settings);var baseline=SelectionControlDefinition.Resolve(source,null);
                var comparison=SelectionControlDetail.DisplayComparison(source.Source.ControlKind);
                var changedName=!definition.NameField.Equals(baseline.NameField,comparison);
                var multiple=source.Source.ControlKind=="MultiSelectPage";
                var filterOnly=!page.Readable.Any(column=>column.Source.Id==source.Source.Id);
                MultiSelectModel? multi=null;
                if(multiple)
                {
                    var resolved=MultiSelectCompilation.Resolve(model,table,page,source,forService:filterOnly);
                    multi=resolved.Definition;
                    if(multi is null)
                    {Gap(resolved.Reason??"多选名称未绑定同一关系。");continue;}
                    // 冗余多页可以有各自已证明的缓存列；名称筛选复用原列表的实际显示属性。
                    storage=multi.Names??source;
                    key=storage.JsonName;
                }
                var target=model.Tables.SingleOrDefault(candidate=>candidate.Pages.Any(candidatePage=>candidatePage.Source.Id==definition.PageId));
                var targetPage=target?.Pages.Single(candidatePage=>candidatePage.Source.Id==definition.PageId);
                if(target is null||targetPage is null||!string.IsNullOrWhiteSpace(source.Source.LinkConfigTableId)&&source.Source.LinkConfigTableId!=target.Source.Id){Gap("目标页不存在或不属于声明目标表。");continue;}
                if(!target.IsGlobal&&!target.Columns.Any(column=>column.Source.ColumnName=="yz_project_id")){Gap("目标没有明确项目归属或全局声明。");continue;}
                var name=target.Columns.SingleOrDefault(column=>column.Source.ColumnName.Equals(definition.NameField,comparison));
                // 多选筛选沿用实际弹窗字典已证明的存储列，标量显示格式由同一名称计划处理。
                var storedMultiName=multi is {HasProjectStoredLabel:true}&&
                    multi.TargetPage.Source.Id==targetPage.Source.Id&&multi.Name.Source.Id==name?.Source.Id;
                if(name is null||name.Type!="string?"&&
                    !(source.Source.ControlKind=="SelectPage"&&DerivedRelationNamesCompilation.IsTypedName(model,table,target,name))&&
                    !storedMultiName&&
                    !MultiSelectCompilation.SupportsTypedLabel(model,table,source,target,name)||
                    !targetPage.Readable.Any(column=>column.Source.Id==name.Source.Id)){Gap("目标名称字段不是已开放读取的受支持标量。");continue;}
                var overrideSelection=changedName&&source.Source.ControlKind=="SelectPage"
                    ?NonRedundantSelectionCompilation.Resolve(model,table,page,source):null;
                var automatic=changedName?null:SelectionDisplayFieldCompilation.AutomaticSingle(table,source,name);
                if((overrideSelection?.DisplayOverride??automatic) is {} display){storage=display;key=storage.JsonName;}
                if(storage.Source.Id==source.Source.Id){Gap("没有独立名称列，ID筛选必须使用独立合同。");continue;}
                var typedStorage=source.Source.ControlKind=="SelectPage"&&DerivedRelationNamesCompilation.IsTypedLabel(storage);
                var integerStorage=typedStorage&&storage.Source.LogicalType is "int32" or "int64";
                var implicitNames=automatic is not null||overrideSelection is not null&&!table.Columns.Any(column=>column.Source.Id==storage.Source.Id)||
                    storage.IsManagedMultiNames&&
                    (table.Source.IsRongyu==0&&source.Source.ControlKind=="MultiSelectPage"||
                     table.Source.IsRongyu==1&&MultiNameStorageCompilation.IsImplicit(model,storage));
                var readable=page.Readable.Any(column=>column.Source.Id==storage.Source.Id)||
                    implicitNames&&page.Readable.Any(column=>column.Source.Id==source.Source.Id);
                var joinedCache=table.Source.IsRongyu==1&&GenerationModel.Enabled(storage.Source.Extra,"isJoinColumn")&&
                    !storage.IsManagedMultiNames&&!typedStorage;
                // 本地冗余字典同样可用。名称副本须与写入及维护共用真实目标页的证明。
                var scopedCache=joinedCache&&source.Source.ControlKind=="SelectPage"&&
                    NonRedundantReadCompilation.Physical(model,table,storage)&&
                    (overrideSelection?.DisplayOverride?.Source.Id==storage.Source.Id||
                        NonRedundantSelectionCompilation.IsDisplay(source,storage,name)&&
                        HasPublishedCacheTarget(model,table,source,target,targetPage,name));
                // 原列表允许单选仅作为筛选项。普通文本副本可查询，但不得借筛选配置加入返回投影。
                var ordinaryStoredFilter = filterOnly && !multiple && !changedName && source.Type == "long?" &&
                    table.Source.YzProjectId == model.Catalog.YzProjectId &&
                    NonRedundantReadCompilation.Physical(model, table, source) &&
                    NonRedundantSelectionCompilation.UsesOrdinaryStoredName(model, table, source, storage, target, name);
                if (ordinaryStoredFilter)
                    _ = SelectionControlDefinition.ResolveTarget(model, source, settings);
                // 名称须由固定联接、已证明的副本或原普通物理名称列提供。
                var provenFilterOnly=filterOnly&&(table.Source.IsRongyu==0||multiple||scopedCache||typedStorage||ordinaryStoredFilter||
                    overrideSelection?.DisplayOverride?.Source.Id==storage.Source.Id);
                if(filterOnly&&(ExactDataManageValues.IsSensitiveField(name.Source.ColumnName)||
                    ExactDataManageValues.IsSensitiveField(storage.Source.ColumnName)||
                    ManagerCredentialCompilation.IsCredential(target,name)||ManagerCredentialCompilation.IsCredential(table,storage)))
                {Gap("名称筛选不可引用敏感字段。");continue;}
                if(storage.Type!="string?"&&!typedStorage||storage.Source.IsVirtualColumn!=0||
                    (!readable&&!provenFilterOnly)||joinedCache&&!scopedCache)
                {Gap("辅助名称必须在本页开放读取，或由仅筛选的关系证明。");continue;}
                SelectionNameFilterKind kind;
                if(table.Source.IsRongyu==0)
                {
                    if(multiple)
                    {
                        // 前面已按实际业务页证明名称路径及范围，直接使用元素谓词。
                        kind=SelectionNameFilterKind.JoinedJsonArrayAnyLike;
                    }
                    else
                    {
                        var selection = overrideSelection??NonRedundantSelectionCompilation.Resolve(model, table, page, source);
                        if (selection.DisplayOverride?.Source.Id!=storage.Source.Id&&!NonRedundantSelectionCompilation.IsDisplay(source, storage, selection.Name))
                        { Gap("非冗余名称列没有绑定同一单值外键和目标名称。"); continue; }
                        var field=storage.Source.ColumnName;
                        // 同一稳定名称键必须使用实际业务页的联接表达式，不能按表级名称验证。
                        var read=NonRedundantReadCompilation.CompilePage(model,table,[field],[],[],
                            NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,[field]),[]);
                        var expectedType=selection.DisplayOverride is not null?"string":
                            DerivedRelationNamesCompilation.NameType(selection.Name);
                        if (read.OutputTypes[storage.Source.ColumnName] != expectedType)
                        { Gap("非冗余名称筛选路径的终点类型与辅助列不一致。"); continue; }
                        kind = expectedType=="string" ? SelectionNameFilterKind.JoinedScalarLike :
                            integerStorage ? SelectionNameFilterKind.JoinedIntegerLike :
                            typedStorage ? SelectionNameFilterKind.JoinedTypedLike : SelectionNameFilterKind.JoinedScalarLike;
                    }
                }
                else if(multiple)
                    kind=SelectionNameFilterKind.JsonArrayAnyLike;
                else if (typedStorage)
                {
                    var selection = NonRedundantSelectionCompilation.Resolve(model, table, page, source);
                    // 页级简称改变选中回执，已证明的物理副本仍使用表级名称。
                    if (!NonRedundantReadCompilation.Physical(model, table, storage) ||
                        selection.DisplayOverride?.Source.Id!=storage.Source.Id&&
                        !NonRedundantSelectionCompilation.IsDisplay(source, storage, selection.Name))
                    { Gap("标量名称筛选需要同一选择关系的物理缓存。"); continue; }
                    kind = integerStorage ? SelectionNameFilterKind.IntegerLike : SelectionNameFilterKind.TypedLike;
                }
                else
                {
                    if(storage.IsJsonArray||SelectionPageRenderer.Enabled(targetPage)){Gap("单选名称不是标量，或目标页面实际为多选。");continue;}
                    if(overrideSelection is null&&scopedCache)
                        _=NonRedundantSelectionCompilation.Resolve(model,table,page,source);
                    else if(overrideSelection is null&&!FixedPageQueryCompilation.TryProveSelection(model.Catalog,FixedPageQueryCompilation.For(target,targetPage),definition,out var reason))
                    {
                        if (string.IsNullOrWhiteSpace(definition.WhereSql)) { Gap(reason!); continue; }
                        // 原列表按物理名称筛选。合法的独立条件只收紧 Excel 反查，仍须由同一单选编译器证明。
                        _=NonRedundantSelectionCompilation.Resolve(model,table,page,source);
                    }
                    kind=SelectionNameFilterKind.ScalarLike;
                }
                AddBinding(kind);
            }
            catch(Exception error)when(error is JsonException or InvalidOperationException or ArgumentException or NotSupportedException){Gap("配置无法安全编译："+error.Message);}
        }
        // 同一HTTP键不能同时代表另一字段筛选或缺口来源；移出绑定后固定拒绝，避免覆盖普通case或依顺序选中。
        foreach(var binding in bindings.Values.ToArray())
        {
            var reason=page.Searchable.Any(column=>column.JsonName==binding.FilterKey)
                ? "名称筛选键与页面已开放的字段筛选冲突。"
                : gaps.Any(gap=>gap.FilterKey==binding.FilterKey) ? "同名名称筛选键存在无法编译的来源。" : null;
            if(reason is null)continue;
            bindings.Remove(binding.FilterKey);gaps.Add(new(binding.Source,binding.FilterKey,"选择页名称筛选尚未支持："+reason));
        }
        return new(bindings.Values.ToArray(),gaps.ToArray());
    }

    /// <summary>原表字段为 List 时，列表的名称文本框沿用真正下拉关系的目标、显示值和固定条件。</summary>
    private static SelectionNameFilterBinding ListNameBinding(GenerationModel model,TableModel table,PageModel page,
        ColumnModel source,ColumnModel storage)
    {
        var relation=RelationCompilation.ForPage(model,page,scopeSourceId:source.Source.Id).SingleOrDefault();
        if(relation is null||relation.ParentBinding is {Declared:true,Binding:null}||
            ForeignValidationRenderer.Target(model,source)!=relation.Target||
            !NonRedundantReadCompilation.Physical(model,table,source))
            throw new InvalidOperationException("原下拉缺少已绑定的外键和目标页。");

        var target=relation.Target;
        var name=relation.NameColumn;
        var changedName=!name.Source.ColumnName.Equals(SelectionDisplayFieldCompilation.NameField(table,source),
            StringComparison.OrdinalIgnoreCase);
        if(name.IsId||name.IsJsonArray||!relation.TargetPage.Readable.Contains(name)||
            name.Type!="string?"&&!DerivedRelationNamesCompilation.IsTypedName(model,table,target,name)||
            ExactDataManageValues.IsSensitiveField(name.Source.ColumnName)||ManagerCredentialCompilation.IsCredential(target,name))
            throw new InvalidOperationException("原下拉名称须来自实际目标页开放的安全标量字段。");

        if(!changedName)storage=SelectionDisplayFieldCompilation.AutomaticSingle(table,source,name)??storage;
        var displayOverride=changedName&&table.Source.IsRongyu==0
            ? NonRedundantReadCompilation.PageSingleDisplayOverride(model,table,source,target,name) : null;
        storage=displayOverride??storage;
        if(storage.Source.Id==source.Source.Id||ExactDataManageValues.IsSensitiveField(storage.Source.ColumnName)||
            ManagerCredentialCompilation.IsCredential(table,storage))
            throw new InvalidOperationException("原下拉缺少独立的安全名称列。");

        if(table.Source.IsRongyu==1)
        {
            // 原冗余详情回读的是已存表级值。页级选项简称也必须经过同一个写入及副本证明。
            if(changedName)
                storage=NonRedundantSelectionCompilation.StoredListNameOverride(model,table,page,source,target,name)?.Storage
                    ??throw new InvalidOperationException("原下拉简称缺少表级物理名称的存储证明。");
            else if(!(table.Source.YzProjectId==model.Catalog.YzProjectId&&
                NonRedundantSelectionCompilation.UsesOrdinaryStoredName(model,table,source,storage,target,name))&&
                !NonRedundantSelectionCompilation.UsesManagedStoredName(model,table,source,storage,target,name,relation.TargetPage))
                throw new InvalidOperationException("原下拉名称缺少同一关系的物理存储证明。");
            // 使用实际物理副本的类型，页级简称的类型不改变列表原名称。
            var storedKind=storage.Source.LogicalType is "int32" or "int64" ? SelectionNameFilterKind.IntegerLike :
                DerivedRelationNamesCompilation.IsTypedLabel(storage) ? SelectionNameFilterKind.TypedLike : SelectionNameFilterKind.ScalarLike;
            return new(source,storage,storage.JsonName,storedKind);
        }

        if(displayOverride is null&&(changedName||!NonRedundantSelectionCompilation.IsDisplay(source,storage,name)))
            throw new InvalidOperationException("原下拉名称列没有绑定同一外键和目标名称。");
        var field=storage.Source.ColumnName;
        var targets=NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,[field]);
        if((NonRedundantReadCompilation.UsesProjectSingleRead(relation)||
            NonRedundantReadCompilation.UsesPageBoundGlobalSingle(relation)||relation.FixedParent is not null)&&
            !targets.Any(scope=>scope.ColumnId==source.Source.Id&&scope.PageId==relation.TargetPage.Source.Id))
            throw new InvalidOperationException("原下拉名称联接缺少实际字典页的固定范围。");
        var read=NonRedundantReadCompilation.CompilePage(model,table,[field],[],[],targets,[]);
        read.RequireScalarLabelOrigin(field);
        var type=read.OutputTypes[field];
        if(type!=(displayOverride is null?DerivedRelationNamesCompilation.NameType(name):"string"))
            throw new InvalidOperationException("原下拉名称联接的类型与辅助列不一致。");
        var kind=type=="string"?SelectionNameFilterKind.JoinedScalarLike:
            type is "int32" or "int64"?SelectionNameFilterKind.JoinedIntegerLike:
            SelectionNameFilterKind.JoinedTypedLike;
        return new(source,storage,storage.JsonName,kind);
    }

    /// <summary>名称筛选复用副本传播的固定目标证明，不能从同表其它页面借用名称。</summary>
    private static bool HasPublishedCacheTarget(GenerationModel model,TableModel table,ColumnModel source,
        TableModel target,PageModel targetPage,ColumnModel name)
    {
        if(target.IsGlobal)
        {
            var binding=GlobalSingleRelationTarget.RequireCached(model.Catalog,table.Source,source.Source,target.Source);
            return binding.RequiresScopedCache&&(target.Source.IsRongyu==0||binding.ScopedAccount||
                binding.FixedSelectionPage||binding.ScopedPhysicalSelectionParent)&&
                binding.Page.Id==targetPage.Source.Id&&binding.Name.Id==name.Source.Id;
        }
        var project=ProjectScopedSingleRelationTarget.Resolve(model.Catalog,table.Source,source.Source,target.Source);
        return project is {} bindingTarget&&bindingTarget.Page.Id==targetPage.Source.Id&&bindingTarget.Name.Id==name.Source.Id;
    }

    /// <summary>与原ListFilters的控件覆盖优先级相同，空配置继承来源；不修改元数据或详情控件。</summary>
    internal static string EffectiveFilterKind(GenerationModel model,PageModel page,ColumnModel column)
    {
        var field=model.Catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==column.Source.Id);
        return EffectiveFilterKind(column,field);
    }

    /// <summary>原列表的级联类型取自表字段。详情的控件覆盖不替换级联筛选协议。</summary>
    internal static string EffectiveFilterKind(ColumnModel column,PageColumnMetadata field)
    {
        if(column.Source.ControlKind=="CascadeTree")return column.Source.ControlKind;
        return field.Extra.TryGetValue("controlKind",out var value)&&value.ValueKind!=JsonValueKind.Null&&value.ToString().Length>0?value.ToString():column.Source.ControlKind;
    }
    /// <summary>原多选复选筛选优先使用源ID键，即使基础控件为选择页也不提交名称键。</summary>
    internal static bool UsesNameInput(GenerationModel model,PageModel page,ColumnModel column)
        => !ControlRenderer.HasCheckboxArrayFilter(column)&&
            EffectiveFilterKind(model,page,column) is ("SelectPage" or "MultiSelectPage")&&
            !UsesMultiIdTextInput(model,page,column)&&!NonRedundantSelectionCompilation.DisplaysId(model,page,column)&&
            !UsesListIdTextInput(model,page,column);

    /// <summary>原 List 的文本筛选覆盖只改变查询控件，详情没有改用另一个关系编辑器。</summary>
    internal static bool IsListTextOverlay(PageModel page,ColumnModel column,string effectiveKind) =>
        column.Source.ControlKind=="List"&&effectiveKind=="SelectPage"&&!page.DetailColumns.Contains(column);

    /// <summary>原下拉显示主键时，页面文本框继续用已绑定的源 ID 筛选，不注册名称键。</summary>
    internal static bool UsesListIdTextInput(GenerationModel model,PageModel page,ColumnModel column)
    {
        if(column.Source.ControlKind!="List"||!IsListTextOverlay(page,column,EffectiveFilterKind(model,page,column)))return false;
        try { return RelationCompilation.ListDisplaysId(model,page,column); }
        catch(Exception error)when(error is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // 无效目标仍应进入名称筛选诊断，不能因此开放普通 ID 分支。
            return false;
        }
    }

    /// <summary>原纯 ID 显示页的文本框提交物理 ID 数组键，由普通原文筛选合同处理。</summary>
    internal static bool UsesMultiIdTextInput(GenerationModel model,PageModel page,ColumnModel column)
    {
        if(column.Source.ControlKind!="MultiSelectPage"||ControlRenderer.HasCheckboxArrayFilter(column)||
            EffectiveFilterKind(model,page,column)!="MultiSelectPage")
            return false;
        var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
        // 仅筛选的 ID 关系采用同一目标证明，无需把来源 ID 加入记录投影。
        var filterOnly=!page.Readable.Any(field=>field.Source.Id==column.Source.Id);
        return MultiSelectCompilation.Resolve(model,owner,page,column,forService:filterOnly).Definition?.Name.IsId==true;
    }
    /// <summary>选择页覆盖为原文本筛选时沿用已存在的源ID合同，不开放新的名称入口。</summary>
    internal static bool UsesSourceTextOverride(GenerationModel model,PageModel page,ColumnModel column)
        => !ControlRenderer.HasCheckboxArrayFilter(column)&&column.Source.ControlKind is "SelectPage" or "MultiSelectPage" && EffectiveFilterKind(model,page,column) is "Text" or "TextArea" or "RTF";

    /// <summary>提供Query switch接线入口；JSON未提供真实方言分支时明确拒绝，绝不降级为序列化文本LIKE。</summary>
    internal static string RenderCases(SelectionNameFilterPlan plan,Func<SelectionNameFilterBinding,string>? renderJsonPredicate=null)
    {
        if(plan.Gaps.Count!=0)throw new InvalidOperationException(string.Join("；",plan.Gaps.Select(gap=>gap.Source.Source.ColumnName+":"+gap.Reason)));
        var result=new System.Text.StringBuilder();
        foreach(var binding in plan.Bindings)
        {
            if(binding.Kind is SelectionNameFilterKind.JoinedScalarLike or SelectionNameFilterKind.JoinedIntegerLike or SelectionNameFilterKind.JoinedTypedLike or SelectionNameFilterKind.JoinedJsonArrayAnyLike)throw new InvalidOperationException("非冗余名称谓词必须使用固定读取计划，不能查询忽略持久化的实体列。");
            var predicate = binding.Kind switch
            {
                SelectionNameFilterKind.ScalarLike => $"query = Metarill.Data.Queries.StringNameQuery.ApplyLike(session, query, entity => entity.{binding.StorageColumn.Property}, value);",
                SelectionNameFilterKind.IntegerLike => $"query = Metarill.Data.Queries.StringNameQuery.ApplyIntegerLike(session, query, entity => entity.{binding.StorageColumn.Property}, value);",
                SelectionNameFilterKind.TypedLike => $"query = Metarill.Data.Queries.StringNameQuery.ApplyTypedLike(session, query, entity => entity.{binding.StorageColumn.Property}, {JsonSerializer.Serialize(binding.StorageColumn.Source.LogicalType)}, value);",
                _ => renderJsonPredicate?.Invoke(binding) ?? throw new InvalidOperationException("JSON数组名称筛选尚未提供数据库方言实现。")
            };
            if(string.IsNullOrWhiteSpace(predicate))throw new InvalidOperationException("名称筛选生成分支不能为空。");
            result.AppendLine("case "+JsonSerializer.Serialize(binding.FilterKey)+": {")
                .AppendLine("if (filter.Value.ValueKind == JsonValueKind.Null || filter.Value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(filter.Value.GetString())) break;")
                .AppendLine("if (filter.Value.ValueKind != JsonValueKind.String) throw new ArgumentException(\"名称筛选只接受文本。\");")
                .AppendLine("var value = filter.Value.GetString()!;").AppendLine(predicate).AppendLine("break; }");
        }
        return result.ToString();
    }
}
