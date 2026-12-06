using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
namespace Metarill.Data.Relations;

/// <summary>生成器只提供已证明关系的稳定字段ID，不提供SQL、物理名或请求可改写的计划。</summary>
public sealed record RelationCacheDefinition(string SourceTableId,string ForeignColumnId,string TargetTableId,string ValueColumnId,string CacheColumnId,bool Multiple)
{
    /// <summary>级联缓存必须绑定来源控制列，普通关系维持原六参数构造和JSON形状。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CrossTableColumnId{get;init;}
    /// <summary>重复表按稳定层标识区分角色，不按表名合并。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CrossTableLevelKey{get;init;}
    /// <summary>显式联接的级联普通字段保留原标量类型，通过统一维护计划刷新。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CrossTableScalarProjection{get;init;}
    /// <summary>只为全局跨表层固定已发布目标页，普通关系JSON形状保持。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CrossTablePageId{get;init;}
    /// <summary>账号过滤级联由按来源行匹配的维护计划处理，同一缓存不能进入逐账号传播器。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CrossTableAccountPageId { get; init; }
    /// <summary>固定递归候选页由混合维护计划按来源物理行重新求值。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CrossTableRecursivePageId { get; init; }
    /// <summary>单值名称副本按实际来源行与目标固定自树条件重算。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ScopedSinglePageId { get; init; }
    /// <summary>普通复选的多份物理名称使用同一声明目标页及其常量条件。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CheckboxTargetPageId { get; init; }
    /// <summary>当目标依赖来源行的父键时，改名和回填使用混合队列。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CheckboxSourceParentId { get; init; }
    /// <summary>自树全局叶子缓存只读取生成时选定的目标页。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SelfTreePageId{get;init;}
    /// <summary>共享缓存去重后仍保留当前控制列全部全局层的冻结目标页，不从另一控件推断范围。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string,string>? CrossTableGlobalPages{get;init;}

}
internal sealed record RelationTable(string Name,string ProjectType,bool Deleted);
internal sealed record RelationCache(RelationTable Source,string Foreign,string ForeignType,RelationTable Target,string Value,string ValueType,string Cache,bool Multiple,int MaximumItems)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MySqlPublishedRelationCondition? PublishedCondition{get;init;}
    /// <summary>级联标量名称按原协议保存文本，普通单值业务缓存保留原类型。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TextScalar{get;init;}
    /// <summary>反查消费者时使用的目标键，主键关系留空。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetKey{get;init;}
    /// <summary>文本业务键与规范整数键使用不同的值绑定与集合比较。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TextTargetKey{get;init;}
    /// <summary>全局层的显式项目列参与传播依赖，目标离开项目时清除旧名称。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PublishedTargetProject{get;init;}

    /// <summary>名称、实际业务键和筛选副本都可能改变下游结果，须同时进入循环校验。</summary>
    internal IEnumerable<string> DependencyFields()
    {
        yield return Value;
        if(TargetKey is not null)yield return TargetKey;
        if(PublishedTargetProject)yield return "yz_project_id";
        if(PublishedCondition is not null)
            foreach(var field in PublishedCondition.Fields)yield return field;
    }
}

/// <summary>编译后只保留不可变标识符／类型与依赖，不再保存外部可变元数据。</summary>
public sealed class RelationMutationPlan
{
    internal IReadOnlyList<RelationCache> Bindings{get;}

    /// <summary>返回名称副本传播必须保留的真实级联条件页，由原层位重新核对。</summary>
    public static string? PublishedStoredCrossPageId(MetadataCatalog catalog,RelationCacheDefinition definition)
    {
        if(definition.CrossTableColumnId is null)return null;
        var target=catalog.ConfigTables.Single(table=>table.Id==definition.TargetTableId);
        var value=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id))
            .SingleOrDefault(column=>column.Id==definition.ValueColumnId);
        return value is null?null:(CrossTableCacheProof.StoredConditionPage(catalog,target,value,definition)??
            CrossTableCacheProof.FixedConditionPage(catalog,target,value,definition))?.Id;
    }
    public string Fingerprint{get;}
    private RelationMutationPlan(string project,RelationCache[] bindings){Bindings=Array.AsReadOnly(bindings);Fingerprint=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{schemaVersion=1,project,provider="mysql",bindings}))));}
    /// <summary>同项目物理ID、项目归属、非虚拟缓存及准确路径必须在执行前完整证明。</summary>
    public static RelationMutationPlan Compile(MetadataCatalog catalog,IReadOnlyList<RelationCacheDefinition> definitions)
    {
        MetadataValidation.Validate(catalog);if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("该方言尚未完成关系传播验收。");
        var tables=catalog.ConfigTables.ToDictionary(table=>table.Id,StringComparer.Ordinal);var columns=tables.Values.ToDictionary(table=>table.Id,table=>RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id)).ToDictionary(column=>column.Id,StringComparer.Ordinal),StringComparer.Ordinal);var result=new List<RelationCache>();
        RelationTable Table(string id,bool globalTarget=false,bool rowProjectSource=false)
        {
            var table=tables[id];if(table.IsFunctionTable!=0||table.IsView!=0||!globalTarget&&!rowProjectSource&&GlobalCrossTableTarget.Declared(table)||table.YzProjectId.Length>0&&table.YzProjectId!=catalog.YzProjectId)throw new InvalidOperationException("传播表必须是同一发布项目的普通实体表。");
            var plan=MetadataStoragePolicy.ForTable(catalog,table);var key=columns[id].Values.SingleOrDefault(column=>column.ColumnName=="id");var project=columns[id].Values.SingleOrDefault(column=>column.ColumnName=="yz_project_id");
            if(key is null||key.LogicalType!="int64"||key.IsDbNotNull!=1||!plan.IsPhysical(key)||Enabled(key)||!globalTarget&&project is null||project is not null&&(project.LogicalType is not("int64" or "string")||!plan.IsPhysical(project)||Enabled(project)))throw new InvalidOperationException("传播表缺少真实主键或项目归属。");
            var deleted=columns[id].Values.SingleOrDefault(column=>column.ColumnName=="delete_no");if(deleted is not null&&(!plan.IsPhysical(deleted)||Enabled(deleted)||deleted.LogicalType!="datetime"||deleted.IsDbNotNull!=0))throw new InvalidOperationException("传播软删除定义不明确。");return new(table.TableName,globalTarget?"":project!.LogicalType,deleted is not null);
        }
        foreach(var definition in definitions.Distinct())
        {
            if(definition.CrossTableScalarProjection||definition.CrossTableAccountPageId is not null||definition.CrossTableRecursivePageId is not null||definition.ScopedSinglePageId is not null||
                definition.CheckboxSourceParentId is not null||
                SelfTreeCache.UsesWholePath(catalog,catalog.ConfigTables.Single(table=>table.Id==definition.SourceTableId),definition.SelfTreePageId,definition.ValueColumnId))
                throw new InvalidOperationException("账号或递归条件的跨表缓存必须使用统一维护计划。");
            if(!tables.TryGetValue(definition.SourceTableId,out var source)||!tables.TryGetValue(definition.TargetTableId,out var target))throw new InvalidOperationException("传播关系引用了未发布的表。");
            var foreign=columns[source.Id].GetValueOrDefault(definition.ForeignColumnId);var value=columns[target.Id].GetValueOrDefault(definition.ValueColumnId);var cache=columns[source.Id].GetValueOrDefault(definition.CacheColumnId);
            if(foreign is null||value is null||cache is null||foreign.Id==cache.Id||source.IsRongyu!=1)throw new InvalidOperationException("传播缓存必须属于冗余消费者的独立字段。");
            if(!definition.Multiple&&definition.CrossTableColumnId is null&&ProjectScopedSingleRelationTarget.Resolve(catalog,source,foreign,target) is not null)
                throw new InvalidOperationException("项目内固定单值名称必须使用统一维护计划。");
            if(definition.Multiple&&NonRedundantReads.HasScopedMultiPage(catalog,target,foreign))
                throw new InvalidOperationException("带逻辑目标页的多值名称必须使用统一维护计划。");
            var storage=MetadataStoragePolicy.ForTable(catalog,source);var targetStorage=MetadataStoragePolicy.ForTable(catalog,target);
            if(!storage.IsPhysical(foreign)||Enabled(foreign)||!storage.IsPhysical(cache)||cache.IsVirtualColumn!=0||!targetStorage.IsPhysical(value)||value.IsVirtualColumn!=0)throw new InvalidOperationException("传播只写已声明物理缓存，关系ID与目标值不能虚构。");
            var typedCache=definition.Multiple&&GlobalPhysicalRelationValue.IsPublishedTypedCache(catalog,targetStorage,target,value);
            var projectStoredLabel=definition.Multiple&&foreign.ControlKind=="MultiCheckBoxDatabase"&&MultiValueLabel.IsTyped(value.LogicalType)&&
                definition.CheckboxTargetPageId is {} storedPage&&catalog.ConfigPages.SingleOrDefault(page=>page.Id==storedPage) is {} storedDictionary&&
                ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog,target,storedDictionary,value);
            var scalarLabel=definition.Multiple&&(typedCache||projectStoredLabel||MultiNameStorageColumns.IsPhysicalScalarLabel(source,foreign,target,value,targetStorage)||
                foreign.ControlKind=="MultiSelectPage"&&MultiValueLabel.IsTyped(value.LogicalType)&&
                MySqlNonRedundantReadCompiler.MultiTargetNamePage(catalog,target,foreign) is {} storedMultiPage&&
                ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog,target,storedMultiPage,value)||
                foreign.ControlKind=="MultiSelectPage"&&GlobalCrossTableTarget.Declared(target)&&MultiValueLabel.IsTyped(value.LogicalType)&&
                GlobalMultipleRelationTarget.IsPublishedPhysicalMultiScalar(catalog,target,value,
                    GlobalMultipleRelationTarget.RequireCachedName(catalog,source,foreign,target,value).Page));
            if(value.ControlKind is "FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase"||foreign.LogicalType is not("string" or "int64" or "int32"))
                throw new InvalidOperationException("传播缓存与目标值类型不一致。");
            if(target.TableName=="yz_manager"&&value.ColumnName is "password" or "salt" or "old_password")throw new InvalidOperationException("账号凭据不能成为名称传播值。");
            var suffix=definition.Multiple?"_ids":"_id";if(!foreign.ColumnName.EndsWith(suffix,StringComparison.Ordinal)||definition.Multiple&&(foreign.LogicalType!="string"||value.LogicalType!="string"&&!scalarLabel||foreign.ControlKind is not("MultiSelectPage" or "MultiCheckBoxDatabase")))throw new InvalidOperationException("传播外键形状与声明不一致。");
            if(foreign.LinkConfigTableId.Length>0&&foreign.LinkConfigTableId!=target.Id)throw new InvalidOperationException("传播外键目标与发布关系不一致。");
            var stem=foreign.ColumnName[..^suffix.Length];
            var expected=definition.Multiple?MultiNameStorageColumns.CacheColumn(foreign,value.ColumnName):stem+"_"+value.ColumnName;
            var comparison=definition.Multiple?SelectionControlDetail.DisplayComparison(foreign.ControlKind):StringComparison.Ordinal;
            var cross=CrossTableCacheProof.Require(catalog,source,foreign,target,value,cache,definition,definitions);
            var selfTree=SelfTreeCache.Require(catalog,source,foreign,target,value,cache,definition,cross);
            if(foreign.LogicalType=="int32"&&!selfTree&&!cross)
                throw new InvalidOperationException("INT 传播外键必须是已证明的级联选值列。");
            if(value.LogicalType is not("string" or "int64" or "int32" or "decimal" or "bool" or "date" or "datetime" or "time")&&
                !scalarLabel&&!((selfTree||cross||foreign.ControlKind is "List" or "SelectPage")&&MultiValueLabel.IsTyped(value.LogicalType)))
                throw new InvalidOperationException("传播缓存与目标值类型不一致。");
            if(cache.LogicalType!=(definition.Multiple||selfTree||cross?"string":value.LogicalType))
                throw new InvalidOperationException("传播缓存与目标值类型不一致。");
            if((!cross&&!selfTree&&!cache.ColumnName.Equals(expected,comparison))||cache.ControlKind is not("" or "TextArea")||cache.LinkConfigTableId.Length>0||cache.Extra.GetValueOrDefault("joinTable").ToString().Length>0||cache.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length>0)throw new InvalidOperationException("传播字段不是同一关系的名称辅助列。");
            // 自树的路径及真实末端已经在 SelfTreeCache.Require 校验，继续沿同一证明。
            if(Enabled(cache)&&!selfTree)
            {
                var path = cache.Extra.GetValueOrDefault("columnFullName").ToString();
                var matches = !definition.Multiple && !cross
                    ? RelationStorageColumns.MatchesSingleJoinPath(cache, foreign.ColumnName, value.ColumnName)
                    : path.Equals(stem+"."+value.ColumnName, comparison) ||
                        path.Equals(foreign.ColumnName+"."+value.ColumnName, comparison);
                if(!matches)
                    throw new InvalidOperationException("传播缓存的联接路径不一致。");
            }
            foreach(var field in new[]{foreign,value,cache})if(field.YzProjectId.Length>0&&field.YzProjectId!=catalog.YzProjectId)throw new InvalidOperationException("传播字段超出发布项目。");
            var global=GlobalCrossTableTarget.Declared(target);
            // 全局来源的跨表副本仍按物理行项目传播，须先证明其所有发布页都限定当前项目。
            var rowProjectSource=cross&&CrossTableCacheProof.UsesProjectBoundSource(catalog,source,definition);
            var storedCrossPage=cross?CrossTableCacheProof.StoredConditionPage(catalog,target,value,definition):null;
            var projectBoundTarget=false;
            MySqlPublishedRelationCondition? publishedCondition=null;
            if(!global&&definition.CheckboxTargetPageId is {} checkboxPage)
            {
                if(!definition.Multiple)throw new InvalidOperationException("复选固定目标页必须绑定多值缓存。");
                var page=MySqlPublishedRelationCondition.RequireProjectCheckboxPage(catalog,source,foreign,target,checkboxPage);
                if(DatabaseCheckboxDefinition.Parse(foreign.ControlDetail).AdditionalPhysicalFormConditions(catalog,target,page) is not null)
                    throw new InvalidOperationException("复选表单名称必须使用统一维护计划。");
                publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,page,projectParent:true);
            }
            if(global)
            {
                if(definition.CheckboxTargetPageId is {} globalCheckboxPage)
                {
                    if(!definition.Multiple||cross||selfTree)throw new InvalidOperationException("全局复选固定页必须绑定普通多值缓存。");
                    var page=MySqlPublishedRelationCondition.RequireSharedCheckboxCachePage(catalog,source,foreign,target,value,globalCheckboxPage);
                    rowProjectSource=GlobalCrossTableTarget.Declared(source)&&
                        GlobalMultipleRelationTarget.RequireCached(catalog,source,foreign,target).UsesStoredStaticPage;
                    publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,page);
                }
                else if(cross||selfTree)
                {
                    // 级联缓存和维护共用同一全局叶子／层的发布条件，避免目标改名时读到页面外记录。
                    var pageId=definition.SelfTreePageId??(rowProjectSource||target.IsRongyu==0||MultiValueLabel.IsTyped(value.LogicalType)
                        ?definition.CrossTablePageId:null);
                    if(pageId is not null&&storedCrossPage is null)
                    {
                        var page=catalog.ConfigPages.Single(page=>page.Id==pageId);
                        projectBoundTarget=cross&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,page,allowListPage:true);
                        publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,page,storedProject:projectBoundTarget);
                    }
                }
                else
                {
                    PageMetadata page;
                    if(definition.Multiple)
                    {
                        var proof=GlobalMultipleRelationTarget.RequireCachedName(catalog,source,foreign,target,value);
                        page=proof.Page;
                        // 字典可按已发布条件跨项目读取，名称传播仍仅锁定并更新当前业务项目的来源行。
                        rowProjectSource=proof.UsesStoredStaticPage;
                    }
                    else
                    {
                        var proof=GlobalSingleRelationTarget.RequireCached(catalog,source,foreign,target);
                        if(proof.RequiresScopedCache)
                            throw new InvalidOperationException("受页面或控件范围限定的副本必须使用统一名称维护计划。");
                        page=proof.Page;
                    }
                    // 全局多值用同一发布范围读取名称，已存筛选列变化也要重算实际消费者。
                    if(definition.Multiple||
                        target.IsRongyu==0&&columns[target.Id].Values.Any(column=>column.ColumnName=="yz_project_id"))
                        publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,page,
                            allowStoredConditionCaches:definition.Multiple);
                }
                // 跨表先证明完整控制列/层/目标页；三种关系统一使用同一受管全局名称资格。
                var published=GlobalPhysicalRelationValue.IsPublishedScalar(catalog,targetStorage,target,value);
                if(!published)throw new NotSupportedException("全局缓存终点必须为非凭据物理标量或已证明的全局单值名称缓存。");
            }
            var targetKey=selfTree?SelfTreeCache.AlternateKey(catalog,target,foreign):cross?CrossTableCacheProof.AlternateKey(catalog,target,definition):null;
            if(!global&&targetKey is not null&&definition.SelfTreePageId is {} treePage)
                publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,catalog.ConfigPages.Single(page=>page.Id==treePage),projectParent:true);
            if(storedCrossPage is not null)
            {
                projectBoundTarget=global&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,storedCrossPage,allowListPage:true);
                publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,storedCrossPage,projectParent:!global,
                    storedProject:projectBoundTarget,allowStoredConditionCaches:true);
            }
            else if(cross)
            {
                // 普通主键的层也要监听实际候选条件变化，业务键和共用下拉仍须有已发布目标页。
                var page=CrossTableCacheProof.FixedConditionPage(catalog,target,value,definition);
                if(page is null&&(targetKey is not null||foreign.ControlKind=="List"))
                    page=CrossTableCacheProof.NamePage(catalog,target,value,definition).Page;
                if(page is not null)
                {
                    projectBoundTarget=global&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,page,allowListPage:true);
                    publishedCondition=MySqlPublishedRelationCondition.Compile(catalog,target,page,projectParent:!global,storedProject:projectBoundTarget);
                }
            }
            result.Add(new(Table(source.Id,rowProjectSource:rowProjectSource),foreign.ColumnName,foreign.LogicalType,
                Table(target.Id,globalTarget:global&&!projectBoundTarget,rowProjectSource:projectBoundTarget),value.ColumnName,
                value.LogicalType,cache.ColumnName,definition.Multiple,foreign.ControlKind=="MultiSelectPage"?200:5000)
            {PublishedCondition=publishedCondition,PublishedTargetProject=projectBoundTarget,
                TextScalar=(selfTree||cross)&&MultiValueLabel.IsTyped(value.LogicalType),TargetKey=targetKey?.ColumnName,TextTargetKey=targetKey?.LogicalType=="string"});
        }
        var sorted=result.Distinct().OrderBy(binding=>binding.Source.Name,StringComparer.Ordinal).ThenBy(binding=>binding.Cache,StringComparer.Ordinal).ToArray();if(sorted.GroupBy(binding=>(binding.Source.Name,binding.Foreign)).Any(group=>group.Select(binding=>(binding.Target,binding.TargetKey,binding.PublishedCondition?.Definition)).Distinct().Count()!=1))throw new InvalidOperationException("同一外键不能绑定不同传播目标。");if(sorted.GroupBy(binding=>(binding.Source.Name,binding.Cache)).Any(group=>group.Count()!=1))throw new InvalidOperationException("同一缓存存在多个传播定义。");
        // 拒绝字段级循环；普通自关联的物理名称不是派生列，不属于此循环。
        var byCache=sorted.ToDictionary(binding=>binding.Source.Name+"."+binding.Cache,StringComparer.Ordinal);var active=new HashSet<string>(StringComparer.Ordinal);var visited=new HashSet<string>(StringComparer.Ordinal);
        void Visit(string key)
        {
            if(visited.Contains(key))return;
            if(!active.Add(key))throw new InvalidOperationException("传播派生字段存在循环依赖。");
            var binding=byCache[key];
            foreach(var field in binding.DependencyFields())
            {
                var dependency=binding.Target.Name+"."+field;
                if(byCache.ContainsKey(dependency))Visit(dependency);
            }
            active.Remove(key);
            visited.Add(key);
        }
        foreach(var key in byCache.Keys)Visit(key);return new(catalog.YzProjectId,sorted);
    }

    /// <summary>沿既有1/true标志，不能把普通文本当作受管联接。</summary>
    private static bool Enabled(ColumnMetadata column)=>column.Extra.TryGetValue("isJoinColumn",out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
}
