using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Relations;

namespace Metarill.Generation;

internal sealed record CascadeTreeReadModel(ColumnModel Source,TableModel Target,PageModel TargetPage,ColumnModel Key,ColumnModel Name,ColumnModel Parent,string Joiner,IReadOnlyList<(ColumnModel Column,bool Descending)> Order,bool Exact,bool DerivedName=false,bool DerivedOrder=false,ColumnModel? TableNameColumn=null)
{
    internal bool PageNameOverride=>TableNameColumn is not null;
    internal bool ScopedCondition=>FixedPageConditionCompilation.HasLogicalFields(TargetPage);
    internal bool UsesProjectCrossCondition=>Target.IsGlobal&&FixedPageConditionCompilation.HasCrossFields(TargetPage)&&
        TargetPage.Scopes.Any(scope=>scope.Source=="project");
    internal bool UsesFixedRead=>DerivedName||ScopedCondition||DerivedOrder;
    internal bool TextKey=>Key.Source.LogicalType=="string";
    internal bool Int32Key=>Key.Type=="int?";

    /// <summary>按发布节点的实际类型解析原字符串父参数，文本业务键保留原值。</summary>
    internal string ParseParent(string value)=>TextKey
        ?$"global::Metarill.Core.Cascades.TextSelfTreeReader.RequireParentKey({value})"
        :$"global::Metarill.Data.Queries.NumericSelfTreeParentPlan.ParseKey({value},{(Int32Key?"true":"false")})";

    /// <summary>来源仍用长整数协议，实际节点列以物理类型绑定。调用处先检查取值范围。</summary>
    internal string BindNumericKey(string value)=>Int32Key?$"(int){value}":value;

    /// <summary>普通图和固定 SQL 批读共用同一节点键范围，两者保持数据库参数类型对应物理列。</summary>
    internal string Int32Keys=>"ids.Where(id=>id is >=1 and <=int.MaxValue).Select(id=>(int)id).ToArray()";

    /// <summary>单父值已经通过上一级节点校验，按实际父列类型绑定并保留空根。</summary>
    internal string BindNumericParent(string value) => Parent.Type switch
    {
        "string?" => value+"?.ToString(CultureInfo.InvariantCulture)",
        "int?" => value+" is null?(int?)null:checked((int)"+value+".Value)",
        _ => value
    };

    /// <summary>当前层探测及子树遍历只接收已验证节点，批量参数沿实际父列类型。</summary>
    internal string BindNumericParents(string values) => Parent.Type switch
    {
        "string?" => values+".Select(id=>id.ToString(CultureInfo.InvariantCulture)).ToArray()",
        "int?" => values+".Select(id=>checked((int)id)).ToArray()",
        _ => values+".ToArray()"
    };
}
internal sealed record CascadeTreeReadResult(CascadeTreeReadModel? Definition,string? Reason);

/// <summary>将原自关联级联定义编译为固定实体和可读页面；未覆盖场景保留完整能力门禁。</summary>
internal static class CascadeTreeReadCompilation
{
    /// <summary>候选接口只来自本页实际声明的级联字段，避免生成未开放入口。</summary>
    internal static IReadOnlyList<CascadeTreeReadModel> ForPage(GenerationModel model,TableModel table,PageModel page)=>(table.Source.IsFunctionTable==1?page.DetailColumns:page.Readable.Concat(page.Searchable)).DistinctBy(column=>column.Source.Id).Where(column=>column.Source.ControlKind=="CascadeTree")
        .Select(column=>Resolve(model,table,page,column).Definition).OfType<CascadeTreeReadModel>().ToArray();

    /// <summary>服务隐藏关联也需要固定读取计划，仅用于最终写入校验，不新增公开端点。</summary>
    internal static IReadOnlyList<CascadeTreeReadModel> ForService(GenerationModel model,TableModel table,PageModel page)=>table.Source.IsFunctionTable==1?ForPage(model,table,page):table.Columns.Where(column=>column.Source.ControlKind=="CascadeTree").Select(column=>Resolve(model,table,page,column).Definition).OfType<CascadeTreeReadModel>().ToArray();

    /// <summary>页面展示、排序和筛选可以覆盖，缓存与维护仍沿同一棵实树。</summary>
    internal static bool KeepsStoredTree(GenerationModel model,PageModel page,ColumnModel source)=>
        CascadeTreeStorageColumns.KeepsDefinition(source.Source.ControlDetail,PageDetail(model,page,source));

    private static string? PageDetail(GenerationModel model,PageModel page,ColumnModel source)=>
        model.Catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Source.Id&&
            field.ConfigColumnId==source.Source.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();

    /// <summary>独立自树选值担任父范围时，沿用实际业务节点键和发布目标页。</summary>
    internal static CascadeTreeReadModel? SourceParent(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(column.Type is not("int?" or "long?" or "string?")||column.Source.ControlKind!="CascadeTree"||
            NonRedundantCrossTableSubset.Declared(column)||table.Source.IsView!=0||
            table.Source.IsFunctionTable!=0||!NonRedundantReadCompilation.Physical(model,table,column)||
            GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")||
            CascadeTreeStorageColumns.BusinessNodeReference(column.Source.ControlDetail) is not {} binding||
            binding.Table==table.Source.TableName||!KeepsStoredTree(model,page,column))
            return null;
        // 显式全局字典的页级项目与实际树父范围都通过发布证明时，向原入口交付业务节点键。
        if(table.IsGlobal&&(MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(
            model.Catalog,table.Source,page.Source,checkbox:false,allowExact:true)??
            MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(model.Catalog,table.Source,page.Source,
                businessSource:true))?.HasTarget(column.Source.Id)!=true)
            return null;
        var tree=Resolve(model,table,page,column).Definition;
        // Resolve 已按全局字典的真实发布页校验共享或项目范围，父校验继续复用该读取计划。
        if(tree is null||column.Source.LinkConfigTableId.Length>0&&column.Source.LinkConfigTableId!=tree.Target.Source.Id)
            return null;
        var supported=tree.TextKey?column.Type=="string?":
            tree.Key.Type is ("int?" or "long?")&&(column.Type!="int?"||tree.Int32Key);
        return supported?tree:null;
    }

    /// <summary>共用父参数的原关系控件要求两端物理范围绑定同一发布树、节点键及祖先路径。</summary>
    internal static CascadeTreeReadModel? CommonFixedSourceParent(GenerationModel model,TableModel source,PageModel sourcePage,
        TableModel target,PageModel targetPage,bool singleChoice=false,bool checkbox=false)
    {
        // 全局来源与字典分别用实际发布页核对项目和树父；来源证明由 SourceParent 逐字段完成。
        if(source.IsGlobal&&!target.IsGlobal)return null;
        var parent = target.IsGlobal
            ? singleChoice
                ? GlobalCrossTableTarget.DeclaresExactSingle(target.Source,targetPage.Source)
                    ? GlobalCrossTableTarget.ExactSingleParent(model.Catalog,target.Source,targetPage.Source)
                    : MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(model.Catalog,target.Source,targetPage.Source)
                : MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(model.Catalog,target.Source,targetPage.Source,checkbox,allowExact:true)
            : singleChoice
                ? MultiTargetParentScope.CompileProjectSelfTreeSinglePage(model.Catalog,target.Source,targetPage.Source)
                : MultiTargetParentScope.CompileProjectSelfTreeMultiPage(model.Catalog,target.Source,targetPage.Source);
        if(parent is not {SelfTreeBusinessParent:true})return null;
        var sourcePaths=sourcePage.Scopes.Where(scope=>scope.Source=="parent")
            .Select(scope=>SourceParent(model,source,sourcePage,scope.Column)).ToArray();
        if(sourcePaths.FirstOrDefault() is not {} primary)return null;
        var targetPaths=targetPage.Scopes.Where(scope=>scope.Source=="parent")
            .Select(scope=>SourceParent(model,target,targetPage,scope.Column));
        return sourcePaths.Concat(targetPaths).All(tree=>tree is not null&&
            tree.TargetPage.Source.Id==primary.TargetPage.Source.Id&&tree.Key.Source.Id==primary.Key.Source.Id&&
            tree.Parent.Source.Id==primary.Parent.Source.Id)?primary:null;
    }

    /// <summary>只有已发布的文本业务键使用原值比较，字符串存储的整数键沿用规范 ID。</summary>
    internal static bool IsTextSourceParent(GenerationModel model,TableModel table,PageModel page,ColumnModel column)=>
        column.Type=="string?"&&SourceParent(model,table,page,column) is {TextKey:true};

    /// <summary>目标页必须唯一且明确可读；模糊范围不能退化为表级宽查询。</summary>
    internal static CascadeTreeReadResult Resolve(GenerationModel model,TableModel table,PageModel page,ColumnModel source,bool usePageDetail=true)
    {
        CascadeTreeReadResult Gap(string text)=>new(null,"CascadeTree候选/路径尚未支持："+text);
        try
        {
            var overlay=usePageDetail?PageDetail(model,page,source):null;
            using var doc=JsonDocument.Parse(string.IsNullOrWhiteSpace(overlay)?source.Source.ControlDetail:overlay);
            ValidateObject(doc.RootElement);var root=doc.RootElement;
            if(CascadeSourceMode.Read(root)!="selfTree")return Gap("跨表级联仍待接线。");
            if(!root.TryGetProperty("selfTree",out var tree))return Gap("缺少selfTree定义。");ValidateObject(tree);
            if(new[]{"whereSql","sql","where","pageId"}.Any(key=>root.TryGetProperty(key,out _)||tree.TryGetProperty(key,out _)))return Gap("额外查询范围或目标页映射尚未接线，不能忽略后回退宽查询。");
            // 来源父范围由标准Scope/ValidateParents及导入Core约束；候选只查询独立固定目标树。
            if(table.Source.IsRongyu is not(0 or 1))return Gap("来源存储模式未知。");
            var target=model.Tables.SingleOrDefault(candidate=>candidate.Source.TableName==Text(tree,"table"));
            if(target is null || target.Source.IsFunctionTable==1 || target.Source.IsRongyu is not(0 or 1) || ManagerCredentialCompilation.IsTable(target) || TrustedSecurityServiceCompilation.Applies(model,target))return Gap("目标必须是已声明的普通实体表。");
            if(Text(tree,"rootMode","blank")!="blank")return Gap("只支持blank根模式。");
            var keyName=CascadeTreeStorageColumns.NormalizePrimaryField(Text(tree,"idField","id"));
            var key=target.Columns.SingleOrDefault(column=>string.Equals(column.Source.ColumnName,keyName,StringComparison.OrdinalIgnoreCase));
            if(key is null)return Gap("节点键未在目标表声明。");
            if(key.IsId&&!string.IsNullOrWhiteSpace(overlay)&&
                CascadeTreeStorageColumns.DeclaresAlternateNodeKey(source.Source,table.Source.IsFunctionTable==1))
                return Gap("页级配置不能替换表级业务节点键。");
            if(!key.IsId)
            {
                using var baseline=JsonDocument.Parse(source.Source.ControlDetail);
                if(!baseline.RootElement.TryGetProperty("selfTree",out var savedTree)||!string.Equals(Text(savedTree,"idField","id"),keyName,StringComparison.OrdinalIgnoreCase)||
                    Text(savedTree,"table")!=target.Source.TableName)
                    return Gap("页级业务键及目标须与表级声明一致。");
                _=CascadeTreeStorageColumns.ResolveNodeKey(model.Catalog,target.Source,keyName);
            }
            if(Text(tree,"filterMatchMode","selfAndDescendants") is not("exact" or "selfAndDescendants"))return Gap("未知筛选模式。");
            if(table.Source.IsFunctionTable==1)
            {
                if(source.Type is not("string?" or "long?" or "int?") ||
                    !source.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal) || source.IsSystem ||
                    GenerationModel.Enabled(source.Source.Extra,"isJoinColumn") ||
                    source.Source.LinkConfigTableId.Length>0&&source.Source.LinkConfigTableId!=target.Source.Id)
                    return Gap("功能表叶字段须为已声明的目标字符串或整数 ID。");
                // INT 表单参数只承接实际 INT 节点键，避免把实体主键或文本业务键缩窄。
                if(source.Type=="int?"&&key.Type!="int?")
                    return Gap("功能表 INT 叶字段必须引用 INT 节点键。");
            }
            var name=target.Columns.SingleOrDefault(column=>string.Equals(column.Source.ColumnName,CascadeTreeStorageColumns.NormalizePrimaryField(Text(tree,"nameField","name")),StringComparison.OrdinalIgnoreCase));
            var parent=target.Columns.SingleOrDefault(column=>string.Equals(column.Source.ColumnName,Text(tree,"parentField"),StringComparison.OrdinalIgnoreCase));
            bool Physical(ColumnModel column)=>NonRedundantReadCompilation.Physical(model,target,column)&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")&&!column.IsJsonArray&&!ManagerCredentialCompilation.IsCredential(target,column);
            if(name is null || parent is null || name.Source.Id==parent.Source.Id || name.IsJsonArray ||
                name.Source.LogicalType!="string"&&!MultiValueLabel.IsTyped(name.Source.LogicalType)||!Physical(parent)||parent.IsSystem)
                return Gap("名称和父字段必须为已声明的非凭据标量。");
            if(!CascadeTreeStorageColumns.CanStoreParentKey(parent.Source,key.Source))
                return Gap("自树父字段类型必须容纳已发布的节点键。");
            if(table.Source.IsFunctionTable==0&&source.Type=="int?"&&
                (key.Type!="int?"||table.Source.IsView!=0||!NonRedundantReadCompilation.Physical(model,table,source)||
                    GenerationModel.Enabled(source.Source.Extra,"isJoinColumn")))
                return Gap("实体 INT 自树控件必须是物理列并引用实际 INT 节点键。");
            var derived=!NonRedundantReadCompilation.Physical(model,target,name);
            var storedName=!derived&&!Physical(name)&&SelfTreeCache.IsPublishedStoredName(model.Catalog,target.Source,name.Source);
            if(!derived&&!storedName&&!Physical(name))return Gap("物理Join名称仍需独立缓存证明。");
            if(!string.IsNullOrWhiteSpace(parent.Source.LinkConfigTableId)&&parent.Source.LinkConfigTableId!=target.Source.Id)return Gap("父字段未指向自身。");
            if(table.IsGlobal&&table.Source.IsRongyu==0)
            {
                Metarill.Core.Metadata.GlobalDerivedRelationSource.RequireTable(model.Catalog,table.Source);
                // 全局共享来源没有行项目列时，所存叶ID也必须来自全局目标。
                if(!NonRedundantReadCompilation.HasGlobalRowProject(table)&&!target.IsGlobal)
                    return Gap("无行项目列的全局来源要求全局目标树。");
            }
            if(table.IsGlobal&&table.Source.IsRongyu==1)
            {
                Metarill.Core.Metadata.GlobalCachedRelationSource.RequireSelfTree(model.Catalog,table.Source);
                if(!target.IsGlobal&&FixedPageQueryCompilation.GlobalSelfTreeProject(table) is null)
                    return Gap("没有行项目列的全局R1来源要求显式全局目标树。");
            }
            if(!target.IsGlobal&&!target.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"))return Gap("目标缺少项目归属或明确全局声明。");
            // 下拉的辅助投影可以进入响应，但已存联接列作为树名称时仍须由同一页面显式开放。
            var publishedNames=storedName?model.Catalog.ConfigPageColumns.Where(column=>column.ConfigColumnId==name.Source.Id&&
                (column.IsVisibleInGrid()||column.IsVisibleInEdit())).Select(column=>column.ConfigPageId).ToHashSet(StringComparer.Ordinal):null;
            // 只替换名称时沿用表级发布页。其他页即使展示相同简称，也不能改变树的候选范围。
            string? boundPageId=null;
            ColumnModel? tableNameColumn=null;
            if(table.Source is {IsRongyu:0,IsFunctionTable:0}&&
                !CascadeTreeStorageColumns.KeepsDefinition(source.Source.ControlDetail,overlay)&&
                CascadeTreeStorageColumns.KeepsDefinition(source.Source.ControlDetail,overlay,allowPageName:true))
            {
                var baseline=Resolve(model,table,page,source,usePageDetail:false).Definition;
                if(baseline is null)return Gap("页级名称缺少表级发布字典。");
                boundPageId=CrossTableStorageColumns.DictionaryNameOverridePage(model.Catalog,target.Source,
                    baseline.Name.Source,name.Source,parent.Source.ColumnName)?.Id;
                if(boundPageId is null||boundPageId!=baseline.TargetPage.Source.Id)
                    return Gap("页级名称须由同一张发布字典页开放。");
                tableNameColumn=baseline.Name;
            }
            var candidates=target.Pages.Where(candidate=>(boundPageId is null||candidate.Source.Id==boundPageId)&&
                !candidate.Scopes.Any(scope=>scope.Source=="parent")&&!ExactDataManageCompilation.Declared(candidate)&&
                candidate.Readable.Any(column=>column.Source.Id==name.Source.Id)&&candidate.Readable.Any(column=>column.Source.Id==parent.Source.Id)&&
                (publishedNames is null||publishedNames.Contains(candidate.Source.Id))).ToArray();
            if(candidates.Length!=1)return Gap("目标缺少唯一、无父参数的可读页面。");
            var targetPage=candidates[0];
            var scoped=FixedPageConditionCompilation.HasLogicalFields(targetPage);
            if(target.IsGlobal)
            {
                // 目标全局资格不改变来源记录的实际行归属。
                if(table.IsGlobal&&targetPage.Scopes.Any(scope=>scope.Source=="project")&&
                    !table.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"&&column.Type is "string?" or "long?"&&
                        GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.ForTable(model.Catalog,table.Source),table.Source,column.Source)))
                    return Gap("限定项目的树需要来源表保留真实行项目归属。");
                if(scoped)Metarill.Core.Metadata.GlobalCrossTableTarget.RequireScopedSelfTreeName(model.Catalog,target.Source,targetPage.Source,name.Source);
                else Metarill.Core.Metadata.GlobalCrossTableTarget.RequireSelfTreeName(model.Catalog,target.Source,targetPage.Source,name.Source);
            }
            var conditionFields=targetPage.Condition?.Syntax.Fields.Select(field=>target.Columns.Single(column=>column.Source.ColumnName==field))??[];
            if(target.Source.IsRongyu==0&&(targetPage.Scopes.Any(scope=>!Physical(scope.Column))||
                conditionFields.Any(column=>!Physical(column)&&targetPage.Condition?.CrossFields.Contains(column.Source.ColumnName)!=true&&
                    targetPage.Condition?.SelfTreeFields.Contains(column.Source.ColumnName)!=true&&
                    targetPage.Condition?.JoinedFields.Contains(column.Source.ColumnName)!=true)))
                return Gap("目标范围必须由已证明的物理列、级联路径或固定单值联接执行。");
            var ordering=GenerationModel.ValidateOrderBy(Text(tree,"orderBy",name.Source.ColumnName+" asc"),target.Columns,caseInsensitiveColumns:true).ToList();
            // 已落库的单值副本直接排序，只有非物理联接需要额外的固定读取计划。
            var joinedOrder = ordering.Select(item => item.Column).Where(column => !Physical(column) &&
                !((derived || storedName) && column.Source.Id == name.Source.Id) &&
                !SelfTreeCache.IsPublishedStoredName(model.Catalog, target.Source, column.Source)).ToArray();
            if (joinedOrder.Any(column => !CascadeTargetOrderCompilation.CanUseJoin(model, target, targetPage, column)))
                return Gap("排序字段须为物理标量或目标页已开放的固定单值联接。");
            if(!ordering.Any(item=>item.Column.IsId))ordering.Add((target.Columns.Single(column=>column.IsId),false));
            var joiner=CascadeDisplayJoiner.Read(root);if(joiner.Length>32)return Gap("路径分隔符过长。");
            var plan=new CascadeTreeReadModel(source,target,candidates[0],key,name,parent,joiner,ordering,Text(tree,"filterMatchMode","selfAndDescendants")=="exact",derived,joinedOrder.Length>0,TableNameColumn:tableNameColumn);
            if(!key.IsId&&key==parent)
                return Gap("业务节点键必须与父字段分别声明。");
            if(plan.TextKey&&(source.Type!="string?"||parent.Type!="string?"))return Gap("文本业务节点键要求文本来源列和真实文本父键。");
            if(plan.UsesFixedRead)DerivedCascadeNamesCompilation.Require(model,table,plan);return new(plan,null);
        }
        catch(Exception error)when(error is JsonException or InvalidOperationException or ArgumentException or NotSupportedException){return Gap("定义无法安全编译："+error.Message);}
    }
    /// <summary>重复键和非对象不得被JSON最后值覆盖规则静默接受。</summary>
    private static void ValidateObject(JsonElement value)
    {
        if(value.ValueKind!=JsonValueKind.Object||value.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.Ordinal).Count()!=value.EnumerateObject().Count())throw new InvalidOperationException("级联配置必须为无重复键对象。");
    }
    /// <summary>只解释已知文本配置，空文本继承原默认值。</summary>
    private static string Text(JsonElement value,string key,string fallback="")=>!value.TryGetProperty(key,out var field)||field.ValueKind==JsonValueKind.Null?fallback:field.ValueKind==JsonValueKind.String?string.IsNullOrWhiteSpace(field.GetString())?fallback:field.GetString()!:throw new InvalidOperationException("级联配置字段必须为文本："+key);
}
