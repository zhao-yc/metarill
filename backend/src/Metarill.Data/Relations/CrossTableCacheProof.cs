using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
namespace Metarill.Data.Relations;

/// <summary>级联固定名称缓存使用控制列及层标识证明，不能把任意标量副本冒充普通名称辅助列。</summary>
internal static class CrossTableCacheProof
{
    /// <summary>限定行项目的来源可以使用物理值或R0单值联接；实际发布页和终点由 Require 继续校验。</summary>
    internal static bool UsesProjectBoundSource(MetadataCatalog catalog,TableMetadata source,RelationCacheDefinition binding)
    {
        if(binding.Multiple||binding.SourceTableId!=source.Id||binding.CrossTableColumnId is null||
            !GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,source)||
            catalog.ConfigTables.SingleOrDefault(table=>table.Id==binding.TargetTableId) is not {} target)
            return false;

        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        return storage.PhysicalColumns.Any(column=>column.Id==binding.ValueColumnId)||
            target.IsRongyu==0&&catalog.ConfigColumns.SingleOrDefault(column=>
                column.Id==binding.ValueColumnId&&column.ConfigTableId==target.Id) is {} value&&
            storage.Kind(value)==MetadataFieldStorage.Join;
    }

    /// <summary>递归缓存绑定和原跨表读取相同的唯一可读目标页，不能替换为同表其它页。</summary>
    internal static (PageMetadata Page,FixedConditionSqlPlan Condition,IReadOnlySet<string> SelfTreeFields,IReadOnlySet<string> JoinedFields)
        RequireRecursivePage(MetadataCatalog catalog,TableMetadata target,ColumnMetadata name,
        RelationCacheDefinition definition)
    {
        if(target.IsRongyu!=0||definition.CrossTableRecursivePageId is not { } id)
            throw new InvalidOperationException("递归名称缓存缺少已发布的非冗余候选页。");
        var (page,condition)=NamePage(catalog,target,name,definition);
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var treeNames=MySqlNonRedundantReadCompiler.PublishedSelfTreeConditionFields(catalog,target,page,columns);
        var joined=MySqlNonRedundantReadCompiler.PublishedCascadeJoinedFields(catalog,target,page);
        var scope=CrossTableParentCondition.Compile(catalog,target,page,MetadataStoragePolicy.ForTable(catalog,target),
            allowLogical:true,multiParent:null,selfTreeFields:treeNames,joinedFields:joined);
        if(page.Id!=id||scope is not {Allowed:true,HasLogical:true}||condition is null||
            GlobalCrossTableTarget.Declared(target)&&definition.CrossTablePageId!=id)
            throw new InvalidOperationException("递归名称缓存与已发布候选页的完整逻辑范围不一致。");
        return(page,condition,treeNames,joined);
    }

    /// <summary>按固定控制列、目标层位和公开名称重新找到实际候选页，不读取调用方传入的页。</summary>
    internal static (PageMetadata Page,FixedConditionSqlPlan? Condition) NamePage(MetadataCatalog catalog,
        TableMetadata target,ColumnMetadata name,RelationCacheDefinition definition)
        =>MySqlNonRedundantReadCompiler.CascadeLabelPage(catalog,target,ScopeName(catalog,target,name,definition).ColumnName,
            ParentField(catalog,definition),allowSelfTree:true,implicitPrimaryLabel:true);

    /// <summary>普通标量复用层级的显示名来证明实际页，不能借标量另选同表页面。</summary>
    private static ColumnMetadata ScopeName(MetadataCatalog catalog,TableMetadata target,ColumnMetadata value,RelationCacheDefinition definition)
    {
        if(!definition.CrossTableScalarProjection)return value;
        var control=catalog.ConfigColumns.Single(column=>column.Id==definition.CrossTableColumnId&&column.ConfigTableId==definition.SourceTableId);
        using var document=JsonDocument.Parse(control.ControlDetail);
        var level=document.RootElement.GetProperty("levels").EnumerateArray().Single(item=>
            Text(item,"key",Text(item,"table",""))==definition.CrossTableLevelKey&&Text(item,"table","")==target.TableName);
        var name=CascadeTreeStorageColumns.NormalizePrimaryField(Text(level,"nameField","name"));
        return RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id))
            .Single(column=>string.Equals(column.ColumnName,name,StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>用同一已发布层声明确定实际字典页所需的父字段。</summary>
    private static string ParentField(MetadataCatalog catalog, RelationCacheDefinition definition)
    {
        var source=catalog.ConfigColumns.Single(column=>column.Id==definition.CrossTableColumnId&&column.ConfigTableId==definition.SourceTableId);
        using var json=JsonDocument.Parse(source.ControlDetail);
        var levels=json.RootElement.GetProperty("levels").EnumerateArray().ToArray();
        var index=Array.FindIndex(levels,level=>Text(level,"key",Text(level,"table",""))==definition.CrossTableLevelKey);
        if(index<0)throw new InvalidOperationException("名称缓存缺少固定跨表层位。");
        return index==0?"":Text(levels[index],"parentField","");
    }

    /// <summary>物理名称和实时联接名称都沿实际层位筛选。账号和递归条件由各自计划处理。</summary>
    internal static PageMetadata? FixedConditionPage(MetadataCatalog catalog, TableMetadata target, ColumnMetadata value,
        RelationCacheDefinition definition)
    {
        if (definition.CrossTableColumnId is null || definition.CrossTableAccountPageId is not null ||
            definition.CrossTableRecursivePageId is not null ||
            !catalog.ConfigPages.Any(page => page.ConfigTableId == target.Id && !string.IsNullOrWhiteSpace(page.WhereSql))) return null;

        var storage = MetadataStoragePolicy.ForTable(catalog, target);
        if (!storage.IsPhysical(value) && (target.IsRongyu != 0 || storage.Kind(value) != MetadataFieldStorage.Join))
            return null;
        var pageId = definition.CrossTablePageId ?? definition.CrossTableGlobalPages?.GetValueOrDefault(definition.CrossTableLevelKey!);
        var published = GlobalCrossTableTarget.Declared(target)
            ? catalog.ConfigPages.SingleOrDefault(page => page.Id == pageId && page.ConfigTableId == target.Id)
            : CrossTableStorageColumns.DictionaryListPage(catalog,target,ScopeName(catalog,target,value,definition),ParentField(catalog,definition));
        if (published is null || string.IsNullOrWhiteSpace(published.WhereSql) ||
            GlobalPhysicalRelationValue.StoredPageConditionFields(catalog, target, published).Count > 0) return null;
        return published;
    }

    /// <summary>冻结实际层位的名称副本及筛选条件。旧普通物理名称仍允许不含业务页。</summary>
    internal static PageMetadata? StoredConditionPage(MetadataCatalog catalog,TableMetadata target,ColumnMetadata value,
        RelationCacheDefinition definition)
    {
        if(definition.CrossTableColumnId is null||target.IsRongyu!=1)return null;
        if(GlobalCrossTableTarget.Declared(target))
        {
            var pageId=definition.CrossTablePageId??definition.CrossTableGlobalPages?.GetValueOrDefault(definition.CrossTableLevelKey!);
            var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==pageId&&item.ConfigTableId==target.Id);
            if(page is null||GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,page).Count==0)return null;
            if(NamePage(catalog,target,value,definition).Page.Id!=page.Id)
                throw new InvalidOperationException("全局冗余筛选必须绑定该层实际候选页。");
            return page;
        }
        var storedLabel=ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog,target,ScopeName(catalog,target,value,definition));
        if(!storedLabel&&!catalog.ConfigPages.Any(page=>page.ConfigTableId==target.Id&&
            GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,page).Count>0))return null;
        var published=NamePage(catalog,target,value,definition).Page;
        return storedLabel||GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,published).Count>0?published:null;
    }

    /// <summary>完整检查固定链，返回所选层是否为物理字符串名称缓存；不读取业务库或接受SQL。</summary>
    internal static bool Require(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,TableMetadata target,ColumnMetadata value,ColumnMetadata cache,RelationCacheDefinition definition,IReadOnlyList<RelationCacheDefinition> definitions)
    {
        if(definition.CrossTableColumnId is null&&definition.CrossTableLevelKey is null){if(definition.CrossTableScalarProjection||definition.CrossTablePageId is not null||definition.CrossTableGlobalPages is not null||definition.CrossTableAccountPageId is not null||definition.CrossTableRecursivePageId is not null)throw new InvalidOperationException("目标页不能脱离完整跨表控制列及层位。");return false;}
        if(definition.Multiple||string.IsNullOrWhiteSpace(definition.CrossTableColumnId)||JavaWhitespace.IsBlank(definition.CrossTableLevelKey))throw new InvalidOperationException("跨表名称缓存缺少完整控制列及层标识。");
        var control=catalog.ConfigColumns.SingleOrDefault(x=>x.ConfigTableId==source.Id&&x.Id==definition.CrossTableColumnId);if(control is null||control.ControlKind!="CascadeTree"||control.IsVirtualColumn!=0||control.LogicalType is not("string" or "int64" or "int32")||Enabled(control)||!MetadataStoragePolicy.ForTable(catalog,source).IsPhysical(control))throw new InvalidOperationException("跨表名称缓存控制列不是来源的真实级联ID。");
        using var json=JsonDocument.Parse(control.ControlDetail);var root=json.RootElement;Object(root);if(CascadeSourceMode.Read(root)!="crossTable"||Extra(root)||!root.TryGetProperty("levels",out var levels)||levels.ValueKind!=JsonValueKind.Array||levels.GetArrayLength()<2)throw new InvalidOperationException("跨表名称缓存必须使用完整固定层级。");
        var globalKeys=new HashSet<string>(StringComparer.Ordinal);if(definition.CrossTableGlobalPages is{} declaredPages&&(declaredPages.Count==0||declaredPages.Any(pair=>JavaWhitespace.IsBlank(pair.Key)||string.IsNullOrWhiteSpace(pair.Value))))throw new InvalidOperationException("共享全局层页映射不能为空或含空标识。");
        var keys=new HashSet<string>(StringComparer.Ordinal);var prefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var found=false;var last="";TableMetadata? previous=null;
        ColumnMetadata? previousKey=null;
        foreach(var level in levels.EnumerateArray())
        {
            Object(level);if(Extra(level))throw new InvalidOperationException("跨表名称缓存不接受额外查询范围。");var tableName=Text(level,"table","");var prefix=Text(level,"columnPrefix",tableName);var key=Text(level,"key",tableName);var field=CascadeTreeStorageColumns.NormalizePrimaryField(Text(level,"nameField","name"));MetadataValidation.RequireIdentifier(tableName);MetadataValidation.RequireIdentifier(prefix);MetadataValidation.RequireIdentifier(field);if(!keys.Add(key)||!prefixes.Add(prefix)||prefix is "yz_project" or "insert_manager" or "update_manager" or "insert_user" or "update_user")throw new InvalidOperationException("跨表名称缓存层标识或前缀重复。");
            var node=catalog.ConfigTables.SingleOrDefault(x=>x.TableName==tableName&&(x.YzProjectId.Length==0||x.YzProjectId==catalog.YzProjectId))
                ??throw new InvalidOperationException("跨表名称缓存目标不属于发布项目。");
            var alternate=CrossTableStorageColumns.AlternateLevelKey(catalog,node,level);
            var storage=MetadataStoragePolicy.ForTable(catalog,node);
            var columns=RelationStorageColumns.Expand(node,catalog.ConfigColumns.Where(x=>x.ConfigTableId==node.Id));
            var name=columns.SingleOrDefault(x=>string.Equals(x.ColumnName,field,StringComparison.OrdinalIgnoreCase));
            var global=GlobalCrossTableTarget.Declared(node);
            // 全局名称资格由本层实际发布页证明，避免对同一条联接提前执行无页面的证明。
            if(node.IsRongyu is not(0 or 1)||node.IsFunctionTable!=0||node.IsView!=0||name is null||
                (name.LogicalType!="string"&&!MultiValueLabel.IsTyped(name.LogicalType))||name.IsVirtualColumn!=0||
                ExactDataManageValues.IsSensitiveField(name.ColumnName)||
                name.ControlKind is "FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList")
                throw new InvalidOperationException("跨表名称缓存终点必须为已证明的单值标量。");
            if(storage.IsPhysical(name)&&Enabled(name)&&!global&&
                (!ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog,node,name)||
                    CrossTableStorageColumns.DictionaryListPage(catalog,node,name,previous is null?"":Text(level,"parentField","")) is null))
                throw new InvalidOperationException("项目内跨表联接名称要求唯一发布页及已存标量副本。");
            if(!storage.IsPhysical(name))
            {
                if(node.IsRongyu!=0||storage.Kind(name)!=MetadataFieldStorage.Join)throw new InvalidOperationException("跨表派生名称只能来自R0固定单值路径。");
                if(!global)
                {
                    // 缓存沿当前层位的实际候选页解析字典。旧无页面模型保留原物理联接证明。
                    var read=catalog.ConfigPages.Any(page=>page.ConfigTableId==node.Id)
                        ?NonRedundantReads.CompilePublishedScalarMatch(catalog,node.Id,
                            NamePage(catalog,node,name,definition with{CrossTableLevelKey=key}).Page.Id,name.ColumnName)
                        :NonRedundantReads.CompileMatch(catalog,node.Id,name.ColumnName);
                    if(read.OutputTypes[name.ColumnName]!=name.LogicalType)
                        throw new InvalidOperationException("跨表派生名称必须落到同类型的非凭据终点。");
                }
            }
            if(global)
            {
                // 每个全局层必须由同一控制列的精确缓存定义绑定唯一页；不能通过另一来源或请求补页。
                var globalSource=GlobalCrossTableTarget.Declared(source);
                if(source.YzProjectId!=catalog.YzProjectId||
                    globalSource&&!GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,source))
                    throw new InvalidOperationException("全局跨表缓存来源必须具备明确发布的行项目归属。");
                globalKeys.Add(key);var candidates=definitions.Where(item=>item.SourceTableId==source.Id&&item.CrossTableColumnId==control.Id&&item.CrossTableLevelKey==key&&item.TargetTableId==node.Id&&item.ValueColumnId==name.Id).Select(item=>item.CrossTablePageId);
                // 当前定义携带完整控制列证明；直接层绑定与映射冲突时仍拒绝，不能以后值覆盖。
                if(definition.CrossTableGlobalPages?.TryGetValue(key,out var mapped)==true)candidates=candidates.Append(mapped);var pages=candidates.Where(value=>value is not null).Distinct(StringComparer.Ordinal).ToArray();
                if(pages.Length!=1||string.IsNullOrWhiteSpace(pages[0]))throw new InvalidOperationException("全局跨表缓存缺少唯一冻结目标页。");
                var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==pages[0])??throw new InvalidOperationException("全局跨表缓存目标页未发布。");
                var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
                var treeNames=MySqlNonRedundantReadCompiler.SelfTreeConditionFields(catalog,node,page,columns,syntax.Fields);
                var logical=treeNames.Count>0||syntax.Fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(node,columns,field))||
                    GlobalCrossTableTarget.PageJoinedConditionFields(catalog,node,page).Count>0;
                // 普通和递归条件各自绑定实际候选页，递归缓存由统一维护入口重新证明来源账号。
                if(logical)
                {
                    if(treeNames.Count>0)GlobalCrossTableTarget.RequireScopedSelfTreeName(catalog,node,page,name);
                    else GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,node,page,name,projectBoundLevel:true);
                    if(key==definition.CrossTableLevelKey&&definition.CrossTableRecursivePageId!=page.Id)
                        throw new InvalidOperationException("全局递归名称缓存必须绑定该层的逐行回填计划。");
                }
                else
                {
                    GlobalCrossTableTarget.RequireCrossTableName(catalog,node,page,name,allowAccount:true,projectBoundLevel:true);
                    var account=syntax.Variables.Any(AccountConditionVariables.IsSupported);
                    if(globalSource&&account)_=AccountScopedCrossCache.CompileForCrossLevel(catalog,source,node,page);
                    if(key==definition.CrossTableLevelKey&&account&&definition.CrossTableAccountPageId!=page.Id)
                        throw new InvalidOperationException("全局账号名称缓存必须绑定该层的逐行回填计划。");
                }
            }
            else if(key==definition.CrossTableLevelKey&&definition.CrossTablePageId is not null)throw new InvalidOperationException("普通跨表层不能冒用全局目标页证明。");
            if(previous is not null)
            {
                var parent=columns.SingleOrDefault(x=>string.Equals(x.ColumnName,Text(level,"parentField",""),StringComparison.OrdinalIgnoreCase));
                if(parent is null||parent.ColumnName is "id" or "yz_project_id" or "insert_manager_id" or "update_manager_id" or "insert_user_id" or "update_user_id"||
                    parent.ControlKind is "FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList"||
                    !CascadeTreeStorageColumns.CanStoreParentKey(parent,previousKey)||!storage.IsPhysical(parent)||Enabled(parent)||
                    parent.LinkConfigTableId.Length>0&&parent.LinkConfigTableId!=previous.Id)
                    throw new InvalidOperationException("跨表名称缓存父键不是已声明物理关系。");
            }
            if(key==definition.CrossTableLevelKey)
            {
                var sharedList=alternate is null&&foreign.ControlKind=="List"&&
                    NonRedundantReads.MatchesCrossTableDictionaryList(catalog,source,foreign,node,NamePage(catalog,node,name,definition).Page,name);
                var cacheMatches=definition.CrossTableScalarProjection
                    ?MatchesScalarProjection(catalog,cache,value,node,storage,prefix,definition)
                    :cache.ColumnName==prefix+"_name"&&value.Id==name.Id;
                if(alternate?.LogicalType=="string"&&foreign.LogicalType!="string"||
                    foreign.LogicalType=="int32"&&alternate?.LogicalType!="int32"||
                    foreign.Id!=control.Id&&!CrossTableStorageColumns.IsPlainAuxiliary(foreign)&&!sharedList||
                    foreign.ColumnName!=prefix+"_id"||target.Id!=node.Id||!cacheMatches)
                    throw new InvalidOperationException("跨表名称缓存字段与固定层声明不一致。");
                found=true;
            }
            previous=node;previousKey=alternate;last=prefix;
        }
        if(definition.CrossTableGlobalPages is{} complete&&!globalKeys.SetEquals(complete.Keys))throw new InvalidOperationException("共享全局层页映射必须完整且仅含当前控制列的全局层。");
        if(!found||control.ColumnName!=last+"_id"||control.LogicalType=="int32"&&previousKey?.LogicalType!="int32")throw new InvalidOperationException("跨表名称缓存层位或末级列不匹配。");return true;
    }

    /// <summary>物理副本的显式路径须和当前层位、字段类型一致，可以按范围变化清空。</summary>
    private static bool MatchesScalarProjection(MetadataCatalog catalog,ColumnMetadata cache,ColumnMetadata value,TableMetadata target,
        MetadataStoragePlan storage,string prefix,RelationCacheDefinition definition)
    {
        var path=RelationStorageColumns.ReadJoinPath(cache).Split('.');
        return Enabled(cache)&&!cache.ColumnName.Equals(prefix+"_name",StringComparison.OrdinalIgnoreCase)&&cache.IsDbNotNull==0&&cache.LogicalType==value.LogicalType&&
            (value.LogicalType=="string"||MultiValueLabel.IsTyped(value.LogicalType))&&
            path is [var role,var field]&&CrossTableStorageColumns.MatchesJoinLayer(role,prefix)&&
            string.Equals(field,value.ColumnName,StringComparison.OrdinalIgnoreCase)&&
            !(target.TableName=="yz_manager"&&value.ColumnName=="salt")&&
            (GlobalPhysicalRelationValue.IsScalar(storage,target,value)||
                (target.IsRongyu==1
                    ? CrossTableStorageColumns.IsPublishedStoredProjection(catalog,target,storage,
                        NamePage(catalog,target,value,definition).Page,value)
                    : NonRedundantReads.PublishedCrossDerivedProjection(catalog,target,
                        NamePage(catalog,target,value,definition).Page,value) is not null));
    }

    /// <summary>传播键取自已发布控制列和指定层位，目标表、字段和唯一约束均来自元数据。</summary>
    internal static ColumnMetadata? AlternateKey(MetadataCatalog catalog, TableMetadata target, RelationCacheDefinition definition)
    {
        if (definition.CrossTableColumnId is null)
            return null;
        var control = catalog.ConfigColumns.Single(column => column.Id==definition.CrossTableColumnId &&
            column.ConfigTableId==definition.SourceTableId);
        using var document = JsonDocument.Parse(control.ControlDetail);
        var level = document.RootElement.GetProperty("levels").EnumerateArray()
            .Single(item => Text(item,"key",Text(item,"table",""))==definition.CrossTableLevelKey &&
                Text(item,"table","")==target.TableName);
        return CrossTableStorageColumns.AlternateLevelKey(catalog,target,level);
    }

    /// <summary>重复JSON键不可依赖后值覆盖。</summary>
    private static void Object(JsonElement value){if(value.ValueKind!=JsonValueKind.Object||value.EnumerateObject().Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=value.EnumerateObject().Count())throw new InvalidOperationException("跨表名称缓存定义必须是无重复键对象。");}
    /// <summary>固定查询以外的范围必须独立证明，不静默忽略。</summary>
    private static bool Extra(JsonElement value)=>new[]{"whereSql","where","sql","pageId","filterMatchMode"}.Any(x=>value.TryGetProperty(x,out _));
    /// <summary>结构文本不接受数值或对象转换。</summary>
    private static string Text(JsonElement value,string key,string fallback)=>!value.TryGetProperty(key,out var item)||item.ValueKind==JsonValueKind.Null?fallback:item.ValueKind==JsonValueKind.String?JavaWhitespace.IsBlank(item.GetString())?fallback:item.GetString()!:throw new InvalidOperationException("跨表名称缓存配置必须为文本。");
    /// <summary>只识别现有明确联接标记。</summary>
    private static bool Enabled(ColumnMetadata column)=>column.Extra.TryGetValue("isJoinColumn",out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
}
