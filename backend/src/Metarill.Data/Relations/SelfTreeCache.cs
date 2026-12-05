using System.Collections.Frozen;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
namespace Metarill.Data.Relations;

/// <summary>R1自树只缓存真实叶子名称；固定控制定义同时约束传播及维护，路径展示仍由原树读取器完成。</summary>
public static class SelfTreeCache
{
    /// <summary>编译普通自树的固定缓存定义，维持原三参数入口。</summary>
    public static RelationCacheDefinition Compile(MetadataCatalog catalog,string sourceTableId,string controlId)
        =>Compile(catalog,sourceTableId,controlId,null);

    /// <summary>实际自树页含级联或已发布的联表条件时，整条路径参与传播。</summary>
    public static bool HasScopedPage(MetadataCatalog catalog,string? pageId)=>HasScopedPage(catalog,pageId,onlySelfTree:false);

    /// <summary>按实际刷新表达式证明递归字典的依赖页，供配置写入保护已经发布的计划。</summary>
    public static IReadOnlySet<string> CompileNestedConditionPages(MetadataCatalog catalog,RelationCacheDefinition proof)
    {
        if(!HasScopedPage(catalog,proof.SelfTreePageId))return FrozenSet<string>.Empty;
        var source=catalog.ConfigTables.Single(table=>table.Id==proof.SourceTableId);
        var columns=RelationStorageColumns.Expand(source,catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id));
        var field=columns.Single(column=>column.Id==proof.CacheColumnId);
        return MySqlNonRedundantReadCompiler.CompileRefresh(catalog,source.Id,[field.ColumnName],[proof]).CascadeLabelPages;
    }

    /// <summary>自树已开放实际字典后，核对直接范围及用于回填的内层账号归属。</summary>
    public static (string PageId, bool ProjectScope)? FindPublishedCacheOwnershipConflict(
        MetadataCatalog catalog, TableMetadata source, ColumnMetadata control) =>
        AccountScopedCrossCache.FindSourceOwnershipFailure(() =>
        {
            using var json = JsonDocument.Parse(control.ControlDetail);
            var tree = json.RootElement.GetProperty("selfTree");
            var target = catalog.ConfigTables.Single(table => table.TableName == Text(tree, "table", ""));
            var page = MySqlNonRedundantReadCompiler.CascadeLabelPage(catalog, target,
                CascadeTreeStorageColumns.NormalizePrimaryField(Text(tree, "nameField", "name")), Text(tree, "parentField", ""), allowSelfTree: true).Page;
            var proof = Compile(catalog, source.Id, control.Id, page.Id);
            _ = CompileNestedConditionPages(catalog, proof);
        });

    /// <summary>单独识别新式叶名条件，以便发布时验证整链 SQL 与所有账属列。</summary>
    internal static bool HasSelfTreeScopedPage(MetadataCatalog catalog,string? pageId)=>HasScopedPage(catalog,pageId,onlySelfTree:true);

    private static bool HasScopedPage(MetadataCatalog catalog,string? pageId,bool onlySelfTree)
    {
        if(pageId is null)return false;
        var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==pageId)??throw Invalid();
        var table=catalog.ConfigTables.Single(item=>item.Id==page.ConfigTableId);
        if(!onlySelfTree&&MySqlNonRedundantReadCompiler.PublishedCascadeJoinedFields(catalog,table,page).Count>0)return true;
        var fields=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        return FixedConditionPlan.Compile(page.WhereSql,fields.Select(column=>column.ColumnName)).Fields
            .Any(field=>CascadeTreeStorageColumns.IsLogicalNameField(table,fields,field)||
                !onlySelfTree&&CrossTableStorageColumns.IsLogicalPathField(table,fields,field));
    }

    /// <summary>已发布的物理名称副本可以限定每个节点的可见性。</summary>
    public static bool HasStoredScope(MetadataCatalog catalog,string? pageId)
    {
        if(pageId is null)return false;
        var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==pageId)??throw Invalid();
        var target=catalog.ConfigTables.Single(item=>item.Id==page.ConfigTableId);
        return GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,page).Count>0;
    }

    /// <summary>全局来源和固定路径范围都要逐层检查祖先。</summary>
    public static bool UsesWholePath(MetadataCatalog catalog,TableMetadata source,string? pageId)=>
        UsesWholePath(catalog,source,pageId,null);

    /// <summary>已发布树页的节点范围也适用于维护，叶子和祖先共用候选条件。</summary>
    public static bool UsesWholePath(MetadataCatalog catalog,TableMetadata source,string? pageId,string? valueColumnId)=>
        pageId is not null&&(GlobalCrossTableTarget.Declared(source)||HasScopedPage(catalog,pageId)||HasStoredScope(catalog,pageId)||
            HasPublishedTreeNodeScope(catalog,pageId,valueColumnId)||
            valueColumnId is not null&&catalog.ConfigPages.SingleOrDefault(page=>page.Id==pageId) is {} published&&
            catalog.ConfigColumns.SingleOrDefault(column=>column.Id==valueColumnId&&column.ConfigTableId==published.ConfigTableId) is {} value&&
            UsesStoredNameScope(catalog,
                catalog.ConfigTables.Single(table=>table.Id==published.ConfigTableId),value,pageId));

    /// <summary>实际开放树名称的字典页按固定节点条件检查祖先，项目归属由各自的发布范围处理。</summary>
    public static bool HasPublishedTreeNodeScope(MetadataCatalog catalog,string? pageId,string? valueColumnId)
    {
        if (pageId is null || valueColumnId is null ||
            catalog.ConfigPages.SingleOrDefault(page => page.Id == pageId) is not { } page)
            return false;
        // 生成业务页始终返回真实主键。主键显示也必须继承当前字典的祖先范围。
        var usesPrimary = catalog.ConfigColumns.Any(column => column.Id == valueColumnId &&
            column.ConfigTableId == page.ConfigTableId && column.ColumnName == "id" && column.LogicalType == "int64");
        if (!usesPrimary && !catalog.ConfigPageColumns.Any(field => field.ConfigPageId == pageId &&
            field.ConfigColumnId == valueColumnId && (field.IsVisibleInGrid() || field.IsVisibleInEdit())))
            return false;
        var target=catalog.ConfigTables.Single(table=>table.Id==page.ConfigTableId);
        var fields=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        return FixedConditionPlan.Compile(page.WhereSql,fields.Select(column=>column.ColumnName)).Terms
            .Any(term=>GlobalCrossTableTarget.Declared(target)||!GlobalMultipleRelationTarget.IsProjectScope(term));
    }

    /// <summary>自树可读同项目或全局字典已存的单值名称，两种目录各自校验真实上游。</summary>
    public static bool IsPublishedStoredName(MetadataCatalog catalog,TableMetadata target,ColumnMetadata name)=>
        GlobalCrossTableTarget.Declared(target)
            ?GlobalPhysicalRelationValue.IsPublishedStoredCache(catalog,MetadataStoragePolicy.ForTable(catalog,target),target,name)
            :ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog,target,name);

    /// <summary>实际开放名称的自树按发布条件检查祖先，既有内部标量副本保留叶级维护。</summary>
    internal static bool UsesStoredNameScope(MetadataCatalog catalog,TableMetadata target,ColumnMetadata name,string? pageId)
    {
        if(!IsPublishedStoredName(catalog,target,name))return false;
        if(!GlobalCrossTableTarget.Declared(target)||name.LogicalType=="string")return true;
        var published=catalog.ConfigPages.SingleOrDefault(page=>page.Id==pageId&&page.ConfigTableId==target.Id);
        if(published is null)return false;
        var condition=FixedConditionPlan.Compile(published.WhereSql,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id)
            .Select(column=>column.ColumnName));
        return condition.Variables.Any(AccountConditionVariables.IsSupported)||condition.Terms.Count>0&&
            catalog.ConfigPageColumns.Any(column=>column.ConfigPageId==published.Id&&column.ConfigColumnId==name.Id&&
                (column.IsVisibleInGrid()||column.IsVisibleInEdit()));
    }

    /// <summary>核对已发布页和物理归属；维护从来源行确定目标范围。</summary>
    public static RelationCacheDefinition Compile(MetadataCatalog catalog,string sourceTableId,string controlId,string? publishedPageId)
    {
        var source=catalog.ConfigTables.Single(t=>t.Id==sourceTableId);var sourceColumns=RelationStorageColumns.Expand(source,catalog.ConfigColumns.Where(c=>c.ConfigTableId==source.Id));var foreign=sourceColumns.Single(c=>c.Id==controlId);var sourceStorage=MetadataStoragePolicy.ForTable(catalog,source);
        if(source.IsRongyu!=1||source.IsView!=0||source.IsFunctionTable!=0||foreign.ControlKind!="CascadeTree"||foreign.LogicalType is not("string" or "int64" or "int32")||!Scalar(sourceStorage,foreign)||!foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal))throw Invalid();
        using var json=JsonDocument.Parse(foreign.ControlDetail);var root=json.RootElement;Object(root);if(CascadeSourceMode.Read(root)!="selfTree"||!root.TryGetProperty("selfTree",out var tree))throw Invalid();Object(tree);
        if(Extra(root)||Extra(tree)||Text(tree,"rootMode","blank")!="blank"||Text(tree,"filterMatchMode","selfAndDescendants") is not("exact" or "selfAndDescendants"))throw Invalid();
        var target=catalog.ConfigTables.Single(t=>t.TableName==Text(tree,"table",""));if(target.IsRongyu is not(0 or 1)||target.IsView!=0||target.IsFunctionTable!=0||foreign.LinkConfigTableId.Length>0&&foreign.LinkConfigTableId!=target.Id)throw Invalid();
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(c=>c.ConfigTableId==target.Id));var storage=MetadataStoragePolicy.ForTable(catalog,target);var value=columns.Single(c=>string.Equals(c.ColumnName,CascadeTreeStorageColumns.NormalizePrimaryField(Text(tree,"nameField","name")),StringComparison.OrdinalIgnoreCase));var parent=columns.Single(c=>string.Equals(c.ColumnName,Text(tree,"parentField",""),StringComparison.OrdinalIgnoreCase));
        var derived=!storage.IsPhysical(value);
        var storedName=IsPublishedStoredName(catalog,target,value);
        if(value.Id==parent.Id||value.LogicalType!="string"&&!MultiValueLabel.IsTyped(value.LogicalType)||
            (!derived&&!storedName&&!Scalar(storage,value))||derived&&(target.IsRongyu!=0||value.IsVirtualColumn!=0||storage.Kind(value)!=MetadataFieldStorage.Join)||
            !Scalar(storage,parent)||parent.ColumnName is "id" or "yz_project_id" or "insert_manager_id" or "update_manager_id"||
            parent.LinkConfigTableId.Length>0&&parent.LinkConfigTableId!=target.Id)throw Invalid();
        // 派生叶子须由同一匹配编译器证明，缓存一律使用原名称文本。
        var global=GlobalCrossTableTarget.Declared(target);
        var globalSource=GlobalCrossTableTarget.Declared(source);
        if(globalSource)
        {
            GlobalCachedRelationSource.RequireSelfTree(catalog,source);
            // 普通目标只供处于相同发布项目的真实项目行使用，共享来源不能保存项目私有叶子。
            if(!global&&(!sourceColumns.Any(column=>column.ColumnName=="yz_project_id")||
                target.YzProjectId!=catalog.YzProjectId||
                !columns.Any(column=>column.ColumnName=="yz_project_id"&&column.LogicalType is "int64" or "string"&&
                    GlobalPhysicalRelationValue.IsScalar(storage,target,column))))throw Invalid();
        }
        var scoped=HasScopedPage(catalog,publishedPageId);
        var stored=HasStoredScope(catalog,publishedPageId);
        var storedNameScope=storedName&&UsesStoredNameScope(catalog,target,value,publishedPageId);
        var nodeScope=HasPublishedTreeNodeScope(catalog,publishedPageId,value.Id);
        var keyName=CascadeTreeStorageColumns.NormalizePrimaryField(Text(tree,"idField","id"));
        var key=keyName=="id"?null:CascadeTreeStorageColumns.ResolveNodeKey(catalog,target,keyName).Key;
        // 同表缓存与实际拓扑共用 INT 父列，不能把普通关联或宽键当作此列的输入。
        if(foreign.LogicalType=="int32"&&(source.Id!=target.Id||foreign.Id!=parent.Id||key?.LogicalType!="int32"))throw Invalid();
        if(!CascadeTreeStorageColumns.CanStoreParentKey(parent,key))throw Invalid();
        if(key is not null)
        {
            if(key.Id==parent.Id)throw Invalid();
            if(key.LogicalType=="string"&&foreign.LogicalType!="string")throw Invalid();
            // 已开放的节点条件由下方真实发布页校验，业务键不重复走仅支持常量的旧叶级证明。
            if(publishedPageId is not null&&!derived&&!scoped&&!stored&&!nodeScope)
            {
                var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==publishedPageId&&item.ConfigTableId==target.Id)??throw Invalid();
                _=MySqlPublishedRelationCondition.Compile(catalog,target,page,projectParent:!global);
            }
        }
        if(global||scoped||stored||storedNameScope||globalSource||nodeScope||derived&&publishedPageId is not null)
        {
            var page=catalog.ConfigPages.SingleOrDefault(p=>p.Id==publishedPageId&&p.ConfigTableId==target.Id)??throw Invalid();
            if(source.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||
                !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))throw Invalid();
            var globalProject=global&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,page,allowListPage:true);
            // 按项目发布的树要求名称副本也有明确的来源行项目，不能绑定给跨项目共用的物理行。
            if(globalProject&&!sourceColumns.Any(column=>column.ColumnName=="yz_project_id"&&column.LogicalType is "int64" or "string"&&
                GlobalPhysicalRelationValue.IsScalar(sourceStorage,source,column)))
                throw new NotSupportedException("限定项目的树需要来源表保留真实行项目归属。",
                    new AccountScopedCrossCache.SourceOwnershipFailure(page.Id,projectScope:true));
            if(scoped||stored||storedNameScope||globalSource||nodeScope||derived&&!global)
            {
                var selected=MySqlNonRedundantReadCompiler.CascadeLabelPage(catalog,target,value.ColumnName,parent.ColumnName,allowSelfTree:true,implicitPrimaryLabel:true);
                if(selected.Page.Id!=page.Id)throw Invalid();
                // 维护不能用发起者的账号代替记录所属账号，物理范围也要验证来源行归属。
                if(!scoped&&(stored||storedNameScope||globalSource||nodeScope)&&selected.Condition?.Variables.Count>0)
                    _=AccountScopedCrossCache.Compile(catalog,source,target,page,globalTreeSource:globalSource,
                        globalMultiProject:globalProject,allowStoredPageCaches:stored);
            }
            if(scoped)
            {
                var conditionFields=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName)).Fields;
                var treeNames=MySqlNonRedundantReadCompiler.SelfTreeConditionFields(catalog,target,page,columns,conditionFields);
                _=AccountScopedCrossCache.CompileRecursive(catalog,source,target,page,globalTreeSource:globalSource,selfTreeFields:treeNames,
                    joinedFields:MySqlNonRedundantReadCompiler.PublishedCascadeJoinedFields(catalog,target,page),globalMultiProject:globalProject);
                if(global)GlobalCrossTableTarget.RequireScopedSelfTreeName(catalog,target,page,value);
            }
            else if(global)GlobalCrossTableTarget.RequireSelfTreeName(catalog,target,page,value);
        }
        else if(publishedPageId is not null&&keyName=="id")throw Invalid();
        if(!global&&derived)
        {
            var labelType=publishedPageId is null
                ?NonRedundantReads.CompileMatch(catalog,target.Id,value.ColumnName).OutputTypes[value.ColumnName]
                :NonRedundantReads.CompilePublishedScalarMatch(catalog,target.Id,publishedPageId,value.ColumnName).OutputTypes[value.ColumnName];
            if(labelType!=value.LogicalType)throw Invalid();
        }
        var name=foreign.ColumnName[..^3]+"_name";var cache=sourceColumns.Single(c=>c.ColumnName==name);if(cache.Id==foreign.Id||cache.LogicalType!="string"||cache.IsVirtualColumn!=0||!sourceStorage.IsPhysical(cache)||cache.ControlKind is not("" or "TextArea")||cache.LinkConfigTableId.Length>0||cache.Extra.GetValueOrDefault("joinTable").ToString().Length>0||cache.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length>0)throw Invalid();
        if(Enabled(cache)){var path=cache.Extra.GetValueOrDefault("columnFullName").ToString();if(path.Length>0&&path!=foreign.ColumnName[..^3]+"."+value.ColumnName&&path!=foreign.ColumnName+"."+value.ColumnName)throw Invalid();}
        return new(source.Id,foreign.Id,target.Id,value.Id,cache.Id,false){SelfTreePageId=publishedPageId};
    }
    /// <summary>普通关系不变；只有明确selfTree声明可以采用固定_name而非目标字段后缀。</summary>
    internal static bool Require(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,TableMetadata target,ColumnMetadata value,ColumnMetadata cache,RelationCacheDefinition definition,bool cross)
    {
        if(cross||definition.Multiple||foreign.ControlKind!="CascadeTree")
        {
            if(definition.SelfTreePageId is not null)throw Invalid();
            return false;
        }
        using var json=JsonDocument.Parse(foreign.ControlDetail);Object(json.RootElement);
        if(CascadeSourceMode.Read(json.RootElement)!="selfTree")
        {
            if(definition.SelfTreePageId is not null)throw Invalid();
            return false;
        }
        var proof=Compile(catalog,source.Id,foreign.Id,definition.SelfTreePageId);
        if(proof.TargetTableId!=target.Id||proof.ValueColumnId!=value.Id||proof.CacheColumnId!=cache.Id)throw Invalid();
        return true;
    }
    /// <summary>已证明的自树缓存读取与传播共用同一业务键；旧主键关系使用默认键。</summary>
    internal static ColumnMetadata? AlternateKey(MetadataCatalog catalog,TableMetadata target,ColumnMetadata foreign)
    {
        using var json=JsonDocument.Parse(foreign.ControlDetail);
        var name=CascadeTreeStorageColumns.NormalizePrimaryField(Text(json.RootElement.GetProperty("selfTree"),"idField","id"));
        return name=="id"?null:CascadeTreeStorageColumns.ResolveNodeKey(catalog,target,name).Key;
    }

    /// <summary>结构、ID及名称必须物理且非凭据；数组和联接不充当树拓扑。</summary>
    private static bool Scalar(MetadataStoragePlan storage,ColumnMetadata column)=>storage.IsPhysical(column)&&column.IsVirtualColumn==0&&!Enabled(column)&&!ExactDataManageValues.IsSensitiveField(column.ColumnName)&&column.ControlKind is not("FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "MultiList" or "CheckBoxList");
    /// <summary>固定定义保留排序与外观配置，不忽略附加查询或在线页映射。</summary>
    private static bool Extra(JsonElement value)=>new[]{"whereSql","where","sql","pageId"}.Any(k=>value.TryGetProperty(k,out _));
    /// <summary>重复键不能由JSON后值覆盖改变目标或字段。</summary>
    private static void Object(JsonElement value){if(value.ValueKind!=JsonValueKind.Object||value.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()!=value.EnumerateObject().Count())throw Invalid();}
    /// <summary>只读取文本，拒绝把数值或对象隐式解释为标识符。</summary>
    private static string Text(JsonElement value,string key,string fallback)=>!value.TryGetProperty(key,out var item)||item.ValueKind==JsonValueKind.Null?fallback:item.ValueKind==JsonValueKind.String?string.IsNullOrWhiteSpace(item.GetString())?fallback:item.GetString()!:throw Invalid();
    /// <summary>联接标记沿既有true／1合同。</summary>
    private static bool Enabled(ColumnMetadata column)=>column.Extra.TryGetValue("isJoinColumn",out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
    /// <summary>不将未知定义降级为普通外键。</summary>
    private static NotSupportedException Invalid()=>new("自树叶子名称缓存尚未取得固定物理字段证明。");
}
