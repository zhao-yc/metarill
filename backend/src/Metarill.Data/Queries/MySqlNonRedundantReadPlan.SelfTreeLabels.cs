using System.Globalization;
using Metarill.Core.Cascades;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Relations;

namespace Metarill.Data.Queries;

/// <summary>独立自树的整数业务节点及固定可见范围，用于实际来源父级。</summary>
public record NumericSelfTreeParentPlan(TableMetadata Target,ColumnMetadata Key,ColumnMetadata Parent,
    NonRedundantReadPlan Read,FixedConditionSqlPlan? Condition)
{
    /// <summary>页面保持字符串父参数，在读取前拒绝非规范键和越界值。</summary>
    public static long ParseKey(string? value,bool narrow)
    {
        if(!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0||
            narrow&&id>int.MaxValue||value!=id.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("自树父范围要求符合节点位宽的规范正整数。",nameof(value));
        return id;
    }

    /// <summary>附件按实际已存节点逐层读取，在调用方的快照或写事务内复核范围。</summary>
    public async Task<bool> ExistsAsync(DatabaseSession session,long id,RuntimeActor actor,bool locking,CancellationToken token)
    {
        var narrow=Key.LogicalType=="int32";
        if(id<1||narrow&&id>int.MaxValue)return false;
        var plan=Read.BindAccount(actor);
        var condition=Condition?.BindAccount(actor);
        var reader=new NonRedundantReader(session);
        var path=await SelfTreeReader.TryExistingPathAsync(id,FindAsync,token);
        return path is not null;

        async Task<CascadeTreeNode?> FindAsync(long node,CancellationToken cancellation)
        {
            if(narrow&&node>int.MaxValue)return null;
            object key=narrow?(object)(int)node:node;
            FixedReadFilter[] filters=[new(Key.ColumnName,FixedReadComparison.Equal,key)];
            var rows=locking
                ?await reader.CurrentRowsAsync(plan,filters,[],2,cancellation,actor.ProjectId,condition)
                :await reader.RowsAsync(plan,filters,[],2,cancellation,actor.ProjectId,condition);
            return rows.Count==1?new(NonRedundantReads.Value<long>(rows[0],Key.ColumnName),null,
                Convert.ToString(rows[0][Parent.ColumnName],CultureInfo.InvariantCulture)):null;
        }
    }
}

/// <summary>保留旧生成服务使用的 INT 父键入口。</summary>
public sealed record Int32SelfTreeParentPlan(TableMetadata Target,ColumnMetadata Key,ColumnMetadata Parent,
    NonRedundantReadPlan Read,FixedConditionSqlPlan? Condition):NumericSelfTreeParentPlan(Target,Key,Parent,Read,Condition)
{
    /// <summary>旧版生成服务继续以 32 位规范整数解析父键。</summary>
    public static int ParseKey(string? value)=>(int)NumericSelfTreeParentPlan.ParseKey(value,narrow:true);
}

/// <summary>文件读取和写入按实际文本节点及祖先字节匹配，复用字典发布范围。</summary>
public sealed record TextSelfTreeParentPlan(TableMetadata Target,ColumnMetadata Key,ColumnMetadata Parent,
    NonRedundantReadPlan Read,FixedConditionSqlPlan? Condition)
{
    /// <summary>当前读锁定实际祖先，普通读取沿调用方的原快照。</summary>
    public async Task<bool> ExistsAsync(DatabaseSession session,string key,RuntimeActor actor,bool locking,CancellationToken token)
    {
        var plan=Read.BindAccount(actor);
        var condition=Condition?.BindAccount(actor);
        var reader=new NonRedundantReader(session);
        return await TextSelfTreeReader.TryExistingPathAsync(key,FindAsync,token) is not null;

        async Task<IReadOnlyList<TextCascadeTreeNode>> FindAsync(IReadOnlyList<string> keys,CancellationToken cancellation)
        {
            FixedReadFilter[] filters=[FixedReadFilter.ForTextTree(Key.ColumnName,keys)];
            var rows=locking
                ?await reader.CurrentRowsAsync(plan,filters,[],keys.Count+1,cancellation,actor.ProjectId,condition)
                :await reader.RowsAsync(plan,filters,[],keys.Count+1,cancellation,actor.ProjectId,condition);
            return rows.Select(row=>new TextCascadeTreeNode(
                NonRedundantReads.Value<string>(row,Key.ColumnName)!,NonRedundantReads.Value<long>(row,"id"),
                null,NonRedundantReads.Value<string>(row,Parent.ColumnName))).ToArray();
        }
    }
}

public static partial class MySqlNonRedundantReadCompiler
{
    private sealed record SelfTreeLabelProof(TableMetadata Target,ColumnMetadata Key,ColumnMetadata Name,ColumnMetadata Parent,
        PageMetadata Page,FixedConditionSqlPlan? Condition,bool Scoped,bool SelfTreeScoped,bool GlobalProjectScope,ColumnMetadata? TableNameColumn=null);

    /// <summary>保留旧版文件运行时的 INT 编译入口。</summary>
    public static Int32SelfTreeParentPlan? CompileInt32SelfTreeParent(MetadataCatalog catalog,TableMetadata source,
        PageMetadata page,ColumnMetadata control)=>
        control.LogicalType=="int32"&&CompileNumericSelfTreeParent(catalog,source,page,control) is {} plan
            ?new(plan.Target,plan.Key,plan.Parent,plan.Read,plan.Condition):null;

    /// <summary>文件父范围选择实际发布的业务节点，只承接独立树的整数业务键。</summary>
    public static NumericSelfTreeParentPlan? CompileNumericSelfTreeParent(MetadataCatalog catalog,TableMetadata source,
        PageMetadata page,ColumnMetadata control)=>
        CompileIndependentTreeParent(catalog,source,page,control,textKey:false) is {} plan
            ?new(plan.Tree.Target,plan.Tree.Key,plan.Tree.Parent,plan.Read,plan.Condition):null;

    /// <summary>文件父范围沿用独立自树的实际文本键和目标页。</summary>
    public static TextSelfTreeParentPlan? CompileTextSelfTreeParent(MetadataCatalog catalog,TableMetadata source,
        PageMetadata page,ColumnMetadata control)=>
        CompileIndependentTreeParent(catalog,source,page,control,textKey:true) is {} plan
            ?new(plan.Tree.Target,plan.Tree.Key,plan.Tree.Parent,plan.Read,plan.Condition):null;

    private static (SelfTreeLabelProof Tree,NonRedundantReadPlan Read,FixedConditionSqlPlan? Condition)?
        CompileIndependentTreeParent(MetadataCatalog catalog,TableMetadata source,PageMetadata page,ColumnMetadata control,bool textKey)
    {
        if((textKey?control.LogicalType!="string":control.LogicalType is not("int32" or "int64" or "string"))||
            !IsSelfTreeControl(control))return null;
        var declaredGlobal=GlobalCrossTableTarget.Declared(source);
        var projectDictionary=declaredGlobal&&(MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,source,page)??
            MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,source,page,
                businessSource:true))?.HasTarget(control.Id)==true;
        if(control.LogicalType!="int32")
        {
            if(declaredGlobal&&!projectDictionary||
                CascadeTreeStorageColumns.BusinessNodeReference(control.ControlDetail) is not {} node||node.Table==source.TableName)
                return null;
            var target=catalog.ConfigTables.SingleOrDefault(table=>table.TableName==node.Table);
            if(target is null||!catalog.ConfigColumns.Any(column=>column.ConfigTableId==target.Id&&
                string.Equals(column.ColumnName,node.Key,StringComparison.OrdinalIgnoreCase)&&
                    (textKey?column.LogicalType=="string":column.LogicalType is "int32" or "int64")))
                return null;
        }
        var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==control.Id)
            ?.Extra.GetValueOrDefault("controlDetail").ToString();
        if(source.IsRongyu is not(0 or 1)||source.IsView!=0||source.IsFunctionTable!=0||
            page.ConfigTableId!=source.Id||declaredGlobal&&!projectDictionary||
            !IsPhysicalTreeKey(source,MetadataStoragePolicy.ForTable(catalog,source),control,allowIndependentInt32:true)||
            !CascadeTreeStorageColumns.KeepsDefinition(control.ControlDetail,overlay))
            throw new NotSupportedException("独立自树父范围缺少正式的物理选值列或固定拓扑。");
        var tree=SelfTreeLabel(catalog,control);
        if((textKey?tree.Key.LogicalType!="string":tree.Key.LogicalType is not("int32" or "int64"))||
            control.LogicalType=="int32"&&tree.Key.LogicalType!="int32"||tree.Target.Id==source.Id)
            throw new NotSupportedException("独立自树父范围须引用物理类型匹配的已发布业务节点。");
        // 项目内字典继续使用真实行项目。全局字典由实际发布页决定是否限制项目。
        string[] outputs=["id",tree.Key.ColumnName,tree.Parent.ColumnName];
        if(tree.Scoped)
            return (tree,NonRedundantReads.CompileSelfTreePageCandidate(catalog,tree.Target.Id,tree.Page.Id,outputs,[]),null);
        if(GlobalCrossTableTarget.Declared(tree.Target))
            return (tree,NonRedundantReads.CompileGlobalCandidate(catalog,tree.Target.Id,tree.Page.Id,outputs),null);
        var dependencies=tree.Condition?.Fields.ToArray()??[];
        var read=tree.Target.IsRongyu==1
            ?NonRedundantReads.CompilePhysicalRelation(catalog,tree.Target.Id,outputs,dependencies)
            :NonRedundantReads.Compile(catalog,tree.Target.Id,outputs,dependencies);
        return (tree,read,tree.Condition);
    }

    /// <summary>只将原控件的叶子名称标为逻辑来源，完整路径显示文本仍由原前端合同输出。</summary>
    private static bool IsSelfTreeLabel(ColumnMetadata control,string field)=>
        control.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
        field.Equals(control.ColumnName[..^3]+"_name",StringComparison.OrdinalIgnoreCase)&&
        IsSelfTreeControl(control);

    /// <summary>识别实际自树控件，普通联接随后复核已发布的节点页。</summary>
    private static bool IsSelfTreeControl(ColumnMetadata control)=>
        control.ControlKind=="CascadeTree"&&CascadeSourceMode.Read(Definition(control))=="selfTree";

    /// <summary>发布预检与实际 SQL 使用相同外键优先级，先匹配层前缀，再匹配完整字段名。</summary>
    private static ColumnMetadata? TreeJoinForeign(IReadOnlyList<ColumnMetadata> fields,string segment)=>
        fields.SingleOrDefault(column=>column.ColumnName.Equals(segment+"_id",StringComparison.OrdinalIgnoreCase))??
        fields.SingleOrDefault(column=>column.ColumnName.Equals(segment,StringComparison.OrdinalIgnoreCase));

    /// <summary>全局业务表只沿明确声明的树控件和已发布中间页联接，按真实行归属证明项目范围。</summary>
    internal static bool IsPublishedGlobalTreeJoin(MetadataCatalog catalog,TableMetadata source,ColumnMetadata value,
        bool includeDisplay=true,string? companionPath=null)
    {
        if(!GlobalCrossTableTarget.Declared(source)||value.ConfigTableId!=source.Id||value.IsVirtualColumn!=0||
            ExactDataManageValues.IsSensitiveField(value.ColumnName))return false;
        var joined=CrossFlag(value,"isJoinColumn");
        if(companionPath is not null)companionPath=JavaWhitespace.TrimToEmpty(companionPath);
        // 回填可使用实际 ID 联接的名称列。独立联接继续证明自己声明的路径。
        if(!joined&&(companionPath is null||!IsGlobalTreeDisplayCompanion(catalog,source,value,companionPath)))return false;
        var path=(joined?RelationStorageColumns.ReadJoinPath(value):companionPath!).Split('.');
        if(path.Length is not(2 or 3)||path.Any(segment=>!MetadataValidation.IsIdentifier(segment)))return false;
        var sourceColumns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id).ToArray();
        var foreign=TreeJoinForeign(sourceColumns,path[0]);
        if(foreign is null)return false;
        if(foreign.ControlKind is "List" or "SelectPage")return IsPublishedGlobalTreeIntermediateJoin(catalog,source,foreign,path,value,includeDisplay);
        if(path.Length!=2||!IsSelfTreeControl(foreign))return false;
        var sourceStorage=MetadataStoragePolicy.ForTable(catalog,source);
        if(!IsPhysicalTreeKey(source,sourceStorage,foreign))return false;
        var proof=SelfTreeLabel(catalog,foreign);
        var targetGlobal=GlobalCrossTableTarget.Declared(proof.Target);
        var targetStorage=MetadataStoragePolicy.ForTable(catalog,proof.Target);
        if((proof.GlobalProjectScope||!targetGlobal)&&!HasPhysicalTreeProject(sourceStorage,source))
            throw new NotSupportedException("限定项目的树需要来源表保留真实行项目归属。");
        if(!targetGlobal&&!HasPhysicalTreeProject(targetStorage,proof.Target))
            throw new NotSupportedException("项目内自树需要节点表保留真实项目归属。");
        var terminal=catalog.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId==proof.Target.Id&&
            column.ColumnName.Equals(path[1],StringComparison.OrdinalIgnoreCase));
        return terminal is not null&&IsOrdinaryJoinedScalar(targetStorage,proof.Target,terminal,value);
    }

    /// <summary>同名业务控件不能被当成缓存。只有唯一、已发布的主 ID 联接可以声明这条回填路径。</summary>
    private static bool IsGlobalTreeDisplayCompanion(MetadataCatalog catalog,TableMetadata source,ColumnMetadata value,string path)
    {
        if(!CrossTableStorageColumns.IsPlainAuxiliary(value)||MetadataStoragePolicy.IsRelationColumn(value)||
            !MetadataStoragePolicy.ForTable(catalog,source).IsPhysical(value))return false;
        var last=path.LastIndexOf('.');
        if(last<0)return false;
        var parent=path[..last];
        var owner=catalog.ConfigColumns.SingleOrDefault(candidate=>candidate.ConfigTableId==source.Id&&
            candidate.IsVirtualColumn==0&&CrossFlag(candidate,"isJoinColumn")&&
            candidate.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
            value.ColumnName.StartsWith(candidate.ColumnName[..^2],StringComparison.Ordinal)&&
            IsSameJoinRole(candidate));
        return owner is not null&&IsPublishedGlobalTreeJoin(catalog,source,owner,includeDisplay:false);

        bool IsSameJoinRole(ColumnMetadata candidate)
        {
            var declared=RelationStorageColumns.ReadJoinPath(candidate);
            var split=declared.LastIndexOf('.');
            return split==last&&declared[..split].Equals(parent,StringComparison.OrdinalIgnoreCase)&&
                MetadataStoragePolicy.Auxiliary(candidate)==value.ColumnName;
        }
    }

    /// <summary>预检联接的字段和行归属。实际来源页绑定及中间字段可见性由联接时再次证明。</summary>
    private static bool IsPublishedGlobalTreeIntermediateJoin(MetadataCatalog catalog,TableMetadata source,
        ColumnMetadata foreign,string[] path,ColumnMetadata output,bool includeDisplay)
    {
        if(!foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal))return false;
        var intermediate=GlobalSingleRelationTarget.ResolveTarget(catalog,foreign);
        if(intermediate.IsRongyu is not(0 or 1))return false;
        var fields=catalog.ConfigColumns.Where(column=>column.ConfigTableId==intermediate.Id).ToArray();
        var control=path.Length==2?fields.SingleOrDefault(column=>IsSelfTreeLabel(column,path[1])):
            TreeJoinForeign(fields,path[1]);
        if(control is null||!IsSelfTreeControl(control))
            return includeDisplay&&path.Length==2&&IsProjectTreeIntermediateDisplay(catalog,source,foreign,intermediate,path[1],output);
        var intermediateStorage=MetadataStoragePolicy.ForTable(catalog,intermediate);
        if(!IsPhysicalTreeKey(intermediate,intermediateStorage,control))return false;
        var tree=SelfTreeLabel(catalog,control);
        if((!GlobalCrossTableTarget.Declared(intermediate)||tree.GlobalProjectScope||!GlobalCrossTableTarget.Declared(tree.Target))&&
            (!HasPhysicalTreeProject(MetadataStoragePolicy.ForTable(catalog,source),source)||
                !HasPhysicalTreeProject(intermediateStorage,intermediate)))
            throw new NotSupportedException("限定项目的树要求全局业务行和中间行保留真实项目归属。");
        if(path.Length==2)
        {
            var label=fields.SingleOrDefault(column=>column.ColumnName.Equals(path[1],StringComparison.OrdinalIgnoreCase));
            if(output.LogicalType!="string"||label is not {LogicalType:"string",IsVirtualColumn:0}||
                intermediateStorage.IsPhysical(label)!=(intermediate.IsRongyu==1))return false;
            if(intermediate.IsRongyu==1)RequireStoredTreeLabel(catalog,intermediate,control,label,tree.Page.Id);
            return true;
        }
        var terminal=catalog.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId==tree.Target.Id&&
            column.ColumnName.Equals(path[2],StringComparison.OrdinalIgnoreCase));
        return terminal is not null&&IsOrdinaryJoinedScalar(MetadataStoragePolicy.ForTable(catalog,tree.Target),tree.Target,terminal,output);
    }

    /// <summary>同一已证明树联接的原单值名称随实际中间页读取，不能开放其它中间字段。</summary>
    internal static bool IsProjectTreeIntermediateDisplay(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,
        TableMetadata intermediate,string? display=null,ColumnMetadata? output=null)
    {
        if(!GlobalCrossTableTarget.Declared(source)||GlobalCrossTableTarget.Declared(intermediate)||
            foreign.ControlKind is not("List" or "SelectPage")||!foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal))return false;
        var stem=foreign.ColumnName[..^3];
        var declaredDisplay=Value(Definition(foreign),"nameField") is {Length:>0} name?name:"name";
        display??=declaredDisplay;
        if(!display.Equals(declaredDisplay,StringComparison.OrdinalIgnoreCase)||output is not null&&
            (!output.ColumnName.Equals(stem+"_"+declaredDisplay,StringComparison.OrdinalIgnoreCase)||output.LogicalType!="string"))return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,intermediate);
        if(!storage.PhysicalColumns.Any(column=>column.ColumnName.Equals(declaredDisplay,StringComparison.OrdinalIgnoreCase)&&column.LogicalType=="string"&&
            GlobalPhysicalRelationValue.IsScalar(storage,intermediate,column)))return false;
        var sourceFields=catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id).ToArray();
        return sourceFields.Any(column=>
        {
            var path=RelationStorageColumns.ReadJoinPath(column);
            var separator=path.IndexOf('.');
            return separator>0&&TreeJoinForeign(sourceFields,path[..separator])?.Id==foreign.Id&&
                IsPublishedGlobalTreeJoin(catalog,source,column,includeDisplay:false);
        });
    }

    /// <summary>冗余叶名必须指向已发布树定义实际维护的物理副本。</summary>
    private static void RequireStoredTreeLabel(MetadataCatalog catalog,TableMetadata table,ColumnMetadata control,
        ColumnMetadata label,string pageId)
    {
        var proof=SelfTreeCache.Compile(catalog,table.Id,control.Id,pageId);
        if(proof.CacheColumnId!=label.Id)throw new NotSupportedException("中间表的叶名不是已发布自树的实际副本。");
    }

    /// <summary>项目归属必须来自真实物理列，虚拟字段或联接副本不能用于范围判定。</summary>
    private static bool HasPhysicalTreeProject(MetadataStoragePlan storage,TableMetadata table)=>
        storage.PhysicalColumns.Any(column=>column.ColumnName=="yz_project_id"&&column.LogicalType is "int64" or "string"&&
            GlobalPhysicalRelationValue.IsScalar(storage,table,column));

    /// <summary>沿级联联接保持终点的原标量类型，并使用全局关系的物理值边界。</summary>
    private static bool IsOrdinaryJoinedScalar(MetadataStoragePlan storage,TableMetadata table,ColumnMetadata terminal,ColumnMetadata output)=>
        terminal.LogicalType==output.LogicalType&&!ExactDataManageValues.IsSensitiveField(output.ColumnName)&&
        !(table.TableName=="yz_manager"&&terminal.ColumnName=="salt")&&
        GlobalPhysicalRelationValue.IsScalar(storage,table,terminal);


    /// <summary>读取原自树配置、物理父键及唯一可读页。维持非凭据叶名和固定范围约束。</summary>
    private static SelfTreeLabelProof SelfTreeLabel(MetadataCatalog catalog,ColumnMetadata control,PageMetadata? sourcePage=null)
    {
        var definition=Definition(control);
        var tree=definition.GetProperty("selfTree");
        if(tree.ValueKind!=System.Text.Json.JsonValueKind.Object||
            tree.EnumerateObject().Select(pair=>pair.Name).Distinct(StringComparer.Ordinal).Count()!=tree.EnumerateObject().Count()||
            new[]{"whereSql","where","sql","pageId"}.Any(key=>definition.TryGetProperty(key,out _)||tree.TryGetProperty(key,out _))||
            Value(tree,"rootMode") is not("" or "blank")||
            Value(tree,"filterMatchMode") is not("" or "exact" or "selfAndDescendants"))
            throw new NotSupportedException("多值名称的自树定义不属于原固定根、主键和范围。");
        var target=catalog.ConfigTables.Single(table=>table.TableName==Value(tree,"table"));
        if(target.YzProjectId.Length>0&&target.YzProjectId!=catalog.YzProjectId||target.IsRongyu is not(0 or 1)||
            target.IsView!=0||target.IsFunctionTable!=0||control.LinkConfigTableId.Length>0&&control.LinkConfigTableId!=target.Id)
            throw new NotSupportedException("多值名称的自树目标不属于当前已发布实体。");
        var members=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var keyName=CascadeTreeStorageColumns.NormalizePrimaryField(Value(tree,"idField") is {Length:>0} declaredKey?declaredKey:"id");
        var key=keyName=="id"?members.Single(column=>column.ColumnName=="id"):
            CascadeTreeStorageColumns.ResolveNodeKey(catalog,target,keyName).Key;
        var parent=members.Single(column=>string.Equals(column.ColumnName,Value(tree,"parentField"),StringComparison.OrdinalIgnoreCase));
        if(control.LogicalType=="int32"&&key.LogicalType!="int32")
            throw new NotSupportedException("INT 自树控件必须绑定实际 INT 节点键。");
        var name=members.Single(column=>string.Equals(column.ColumnName,CascadeTreeStorageColumns.NormalizePrimaryField(Value(tree,"nameField") is {Length:>0} field?field:"name"),StringComparison.OrdinalIgnoreCase));
        // 查询仅采用同一字典页、同一物理拓扑的页级简称。关系持久化和名称副本继续使用表级定义。
        string? boundPageId=null;
        ColumnMetadata? tableNameColumn=null;
        if(sourcePage?.ConfigTableId==control.ConfigTableId&&
            catalog.ConfigTables.Any(table=>table.Id==control.ConfigTableId&&table is {IsRongyu:0,IsFunctionTable:0}))
        {
            var overlay=catalog.ConfigPageColumns.SingleOrDefault(column=>column.ConfigPageId==sourcePage.Id&&
                column.ConfigColumnId==control.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
            if(!CascadeTreeStorageColumns.KeepsDefinition(control.ControlDetail,overlay))
            {
                if(!CascadeTreeStorageColumns.KeepsDefinition(control.ControlDetail,overlay,allowPageName:true))
                    throw new NotSupportedException("自树页级名称不能替换节点键、父字段或候选范围。");
                using var pageDefinition=System.Text.Json.JsonDocument.Parse(overlay!);
                var label=Value(pageDefinition.RootElement.GetProperty("selfTree"),"nameField");
                var labelField=CascadeTreeStorageColumns.NormalizePrimaryField(string.IsNullOrWhiteSpace(label)?"name":label);
                var replacement=members.Single(column=>column.ColumnName.Equals(labelField,StringComparison.OrdinalIgnoreCase));
                boundPageId=CrossTableStorageColumns.DictionaryNameOverridePage(catalog,target,name,replacement,parent.ColumnName)?.Id
                    ??throw new NotSupportedException("自树页级名称须由同一张发布字典页开放。");
                tableNameColumn=name;
                name=replacement;
            }
        }
        if(parent.ColumnName is "id" or "yz_project_id" or "insert_manager_id" or "update_manager_id" or "insert_user_id" or "update_user_id"||
            !CascadeTreeStorageColumns.CanStoreParentKey(parent,key)||!GlobalPhysicalRelationValue.IsScalar(storage,target,parent)&&!IsSelfTreeParent(target,storage,parent)||
            parent.LinkConfigTableId.Length>0&&parent.LinkConfigTableId!=target.Id||
            name.Id==parent.Id||name.LogicalType!="string"&&!MultiValueLabel.IsTyped(name.LogicalType)||
            name.IsVirtualColumn!=0||ExactDataManageValues.IsSensitiveField(name.ColumnName)||
            (storage.IsPhysical(name)?!GlobalPhysicalRelationValue.IsScalar(storage,target,name)&&
                !SelfTreeCache.IsPublishedStoredName(catalog,target,name):
                storage.Kind(name)!=MetadataFieldStorage.Join||target.IsRongyu!=0))
            throw new NotSupportedException("多值名称的自树父键或标量叶名无效。");
        var (page,condition)=CascadeLabelPage(catalog,target,name.ColumnName,parent.ColumnName,allowSelfTree:true,
            implicitPrimaryLabel:true,boundPageId:boundPageId);
        var fields=FixedConditionPlan.Compile(page.WhereSql,members.Select(column=>column.ColumnName)).Fields;
        var selfTreeScoped=fields.Any(field=>CascadeTreeStorageColumns.IsLogicalNameField(target,members,field));
        // 联接归入每一层的固定节点读计划，使不可见祖先失效并保留字典反查。
        var scoped=selfTreeScoped||fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(target,members,field))||
            PublishedCascadeJoinedFields(catalog,target,page).Count>0;
        if(GlobalCrossTableTarget.Declared(target))
        {
            if(scoped)GlobalCrossTableTarget.RequireScopedSelfTreeName(catalog,target,page,name);
            else GlobalCrossTableTarget.RequireSelfTreeName(catalog,target,page,name);
        }
        else if(!members.Any(column=>column.ColumnName=="yz_project_id"&&storage.IsPhysical(column)))
            throw new NotSupportedException("自树节点缺少真实项目范围。");
        if(keyName!="id")
        {
            var source=catalog.ConfigTables.Single(table=>table.Id==control.ConfigTableId);
            if(source.IsRongyu is not(0 or 1)||key.Id==parent.Id)
                throw new NotSupportedException("业务节点键要求普通实体，且与父字段分别声明。");
            if(GlobalCrossTableTarget.Declared(source)&&!GlobalCrossTableTarget.Declared(target))
            {
                var sourceStorage=MetadataStoragePolicy.ForTable(catalog,source);
                if(!sourceStorage.PhysicalColumns.Any(column=>column.ColumnName=="yz_project_id"&&
                    column.LogicalType is "string" or "int64"&&GlobalPhysicalRelationValue.IsScalar(sourceStorage,source,column)))
                    throw new NotSupportedException("无行项目列的全局来源要求全局目标树。");
            }
            if(key.LogicalType=="string"&&(control.LogicalType!="string"||parent.LogicalType!="string"))
                throw new NotSupportedException("文本自树的来源和父键都必须是物理文本列。");
        }
        return new(target,key,name,parent,page,condition,scoped,selfTreeScoped,
            GlobalCrossTableTarget.Declared(target)&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,page,allowListPage:true),tableNameColumn);
    }

    /// <summary>同表父字段也可以承载原树控件，只有真实物理自关联键允许同时作为拓扑列。</summary>
    private static bool IsSelfTreeParent(TableMetadata table,MetadataStoragePlan storage,ColumnMetadata column)
    {
        if(column.ControlKind!="CascadeTree"||!IsPhysicalTreeKey(table,storage,column))return false;
        var definition=Definition(column);
        return CascadeSourceMode.Read(definition)=="selfTree"&&definition.TryGetProperty("selfTree",out var settings)&&
            Value(settings,"table")==table.TableName&&string.Equals(Value(settings,"parentField"),column.ColumnName,StringComparison.OrdinalIgnoreCase)&&
            (column.LinkConfigTableId.Length==0||column.LinkConfigTableId==table.Id);
    }

    private static bool IsPhysicalTreeKey(TableMetadata table,MetadataStoragePlan storage,ColumnMetadata column,
        bool allowIndependentInt32=false)=>
        column.ConfigTableId==table.Id&&column.IsVirtualColumn==0&&storage.IsPhysical(column)&&!CrossFlag(column,"isJoinColumn")&&
        (column.LogicalType is "string" or "int64"||column.LogicalType=="int32"&&
            (allowIndependentInt32?CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is not null:
                CascadeTreeStorageColumns.DirectParentBusinessKey(column.ControlDetail,column.ColumnName,table.TableName) is not null))&&
        column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
        !ExactDataManageValues.IsSensitiveField(column.ColumnName);

    // 固定SQL模板标识内层节点读取；外层锁不会传递到递归路径和子查询。
    private const string NestedReadLockMarker=" /*metarill:nested-current*/";

    /// <summary>写事务的当前读同时锁定实际参与判定的叶和祖先，普通快照保留原读取语义。</summary>
    internal static string LockNestedReads(string sql)=>sql.Replace(NestedReadLockMarker," FOR SHARE",StringComparison.Ordinal);

    private sealed partial class Builder
    {
        private int selfTreeLabelCount;
        private readonly Dictionary<string,PageMetadata> publishedTreeIntermediatePages=new(StringComparer.Ordinal);

        /// <summary>受管中间层只使用实际绑定的单值页面和该页开放的树字段。</summary>
        private bool RequirePublishedTreeIntermediate(TableMetadata table,string alias,ColumnMetadata column,bool provedGlobalSource=false)
        {
            var global=GlobalCrossTableTarget.Declared(table);
            if(!global&&!publishedTreeIntermediatePages.ContainsKey(alias))return false;
            if((GlobalCrossTableTarget.Declared(root)&&!provedGlobalSource)||(refreshFields is null&&!IsGlobalBusinessJoinRead())||
                !publishedTreeIntermediatePages.TryGetValue(alias,out var page)||page.ConfigTableId!=table.Id||
                !catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==column.Id&&
                    (field.IsVisibleInGrid()||field.IsVisibleInEdit())))
                throw new NotSupportedException("中间表的自树联接须使用实际发布页开放的树字段。");
            if(provedGlobalSource&&!HasPhysicalTreeProject(storage[root.Id],root)&&
                FixedConditionPlan.Compile(page.WhereSql,columns[table.Id].Keys).Terms.Any(GlobalMultipleRelationTarget.IsProjectScope))
                throw new NotSupportedException("按项目发布的中间页需要全局业务行保留真实项目归属。");
            if(global)scopedGlobalCrossTarget=true;
            cascadeLabelPages.Add(page.Id);
            return global||provedGlobalSource;
        }

        /// <summary>为冗余联接识别实际使用的中间树外键或逻辑叶名，两段条件都随来源行回填。</summary>
        private bool UsesTreeIntermediate(TableMetadata table,string[] path)=>path.Length==2
            ?columns[table.Id].Values.Any(control=>IsSelfTreeLabel(control,path[^1]))
            :path.Length==3&&JoinForeign(table,path[1]) is {} tree&&IsSelfTreeControl(tree);

        /// <summary>先检查中间页和实际树范围，再读取中间表的物理叶名，保留该副本的传播依赖。</summary>
        private (string Sql,string Type) StoredIntermediateTreeLabel(TableMetadata table,string alias,ColumnMetadata control,
            ColumnMetadata label,CascadeCacheOwner? cacheOwner,bool provedGlobalSource)
        {
            var global=RequirePublishedTreeIntermediate(table,alias,label,provedGlobalSource);
            var page=SelfTreeLabel(catalog,control).Page;
            RequireStoredTreeLabel(catalog,table,control,label,page.Id);
            var owner=cacheOwner??(refreshFields is null?null:new CascadeCacheOwner(root,rootAlias,GlobalSingleSource:provedGlobalSource));
            var key=SelfTreeLabelExpression(table,alias,control,null,conditionOwner:owner,globalTreeJoin:global);
            Use(table,label);Touch(alias,label.ColumnName);
            origin=new(table.TableName,label.ColumnName);physicalOriginAlias=alias;
            cascadeLabelOutputs.Add(output);
            return ("CASE WHEN "+key+" IS NOT NULL THEN "+alias+"."+Q(label.ColumnName)+" END","string");
        }

        private bool BindPublishedTreeCacheOwner{get;init;}
        internal bool PublishedSelfTreeProjectScope{get;init;}
        internal IReadOnlySet<string> SelfTreeCandidateFields{get;init;}=new HashSet<string>(StringComparer.Ordinal);
        internal PageMetadata? SelfTreeSourcePage{get;init;}
        internal HashSet<(string TableId,string ControlId)> ActiveSelfTreeScopes{get;init;}=[];

        /// <summary>内层项目树只继承实际树字典页的已验证项目范围，其他候选层位仍用自己的发布证明。</summary>
        private bool HasPublishedTreeRowProject(TableMetadata table,PageMetadata? page)=>
            PublishedSelfTreeProjectScope&&MultiCandidateProjectScoped&&table.Id==root.Id&&page is not null&&
            (SelectedMultiPage??MultiCandidatePage)?.Id==page.Id;

        /// <summary>只开放实际发布树的选择键和逻辑叶名。全局共享行不能依赖调用方的项目私有树。</summary>
        private bool PublishedGlobalSelfTreeField(ColumnMetadata column,bool scopeTreeKey)
        {
            var rootStorage=storage[root.Id];
            // 多值反查仅验证实际发布页声明的显示名，继续要求整条树路径可见。
            var scopedLabel=SelectedMultiPage is not null&&(column.ColumnName==cascadeLabelField||
                MultiImportFields.Contains(column.ColumnName))&&column.ControlKind!="CascadeTree";
            if(matching&&!scopedLabel&&!scopeTreeKey)return false;
            if(!deferCascadeNames&&!scopedLabel&&!scopeTreeKey)
                return IsSelfTreeParent(root,rootStorage,column)&&SelfTreeLabel(catalog,column).Target.Id==root.Id;
            var control=column.ControlKind=="CascadeTree"?column:
                column.ColumnName.EndsWith("_name",StringComparison.Ordinal)?
                    columns[root.Id].GetValueOrDefault(column.ColumnName[..^5]+"_id"):null;
            // 普通回显已按来源行项目查询；仍须用实际发布页证明独立 INT 树业务键。
            var publishedTreeParent=control is not null&&(MultiCandidateProjectScoped&&(SelectedMultiPage??MultiCandidatePage) is not null&&
                MultiCandidateParent is {SelfTreeBusinessParent:true} parent&&parent.HasTarget(control.Id)||
                !GlobalCrossCandidate&&HasGlobalRowProject(root)&&catalog.ConfigPages.Where(page=>page.ConfigTableId==root.Id)
                    .Any(page=>MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(
                        catalog,root,page,checkbox:true,allowExact:true)?.HasTarget(control.Id)==true));
            if(control is not {ControlKind:"CascadeTree"}||CascadeSourceMode.Read(Definition(control))!="selfTree"||
                !IsPhysicalTreeKey(root,rootStorage,control,allowIndependentInt32:publishedTreeParent)||column.IsVirtualColumn!=0||
                column.Id!=control.Id&&(column.LogicalType!="string"||rootStorage.IsPhysical(column)||ExactDataManageValues.IsSensitiveField(column.ColumnName)))
                return false;
            var proof=SelfTreeLabel(catalog,control);
            // 业务行读取已在根查询内固定项目，可以复用该项目的树。共享候选只能使用显式全局树。
            var projectBound=ExactProjectBusinessRows||ExactProjectSelectionRows&&MultiCandidateProjectScoped||
                HasPublishedTreeRowProject(root,SelectedMultiPage??MultiCandidatePage);
            if((!HasGlobalRowProject(root)||GlobalCrossCandidate&&!projectBound)&&
                !GlobalCrossTableTarget.Declared(proof.Target))
                throw new NotSupportedException("全局共享候选要求显式全局的内部目标树。");
            ValidateTarget(proof.Target);
            cascadeLabelPages.Add(proof.Page.Id);
            return true;
        }

        /// <summary>检查完整可见祖先链，按用途返回实际叶名或用来继续联接的节点键。</summary>
        private string SelfTreeLabelExpression(TableMetadata table,string owner,ColumnMetadata control,ColumnMetadata? column,
            string? publishedPageId=null,CascadeCacheOwner? conditionOwner=null,bool joinedLeaf=false,bool globalTreeJoin=false)
        {
            if(!storage[table.Id].IsPhysical(control)||control.LogicalType is not("int64" or "string" or "int32"))
                throw new NotSupportedException("自树多值名称要求物理选择位。");
            var keyOnly=column is null;
            var sourcePage=!keyOnly&&!joinedLeaf&&publishedPageId is null&&owner==rootAlias
                ?SelfTreeSourcePage:null;
            var proof=SelfTreeLabel(catalog,control,sourcePage);
            if ((joinedLeaf||keyOnly) && !globalTreeJoin && (GlobalCrossTableTarget.Declared(root) || GlobalCrossTableTarget.Declared(table)))
                throw new NotSupportedException("普通联接的自树层位要求业务来源和中间表属于当前项目。");
            var recordOrigin = !keyOnly&&(publishedPageId is not null || joinedLeaf);
            var alternate=proof.Key.ColumnName!="id";
            var derivedBusinessKey=alternate&&!storage[proof.Target.Id].IsPhysical(proof.Name);
            if(publishedPageId is not null&&(publishedPageId!=proof.Page.Id||
                !SelfTreeCache.UsesWholePath(catalog,table,publishedPageId,proof.Name.Id)&&!derivedBusinessKey))
                throw new InvalidOperationException("自树缓存与实际固定目标页不一致。");
            ValidateTarget(proof.Target);
            cascadeLabelPages.Add(proof.Page.Id);
            if(column is not null&&RelationStorageColumns.ReadJoinPath(column).Length>0&&
                !RelationStorageColumns.MatchesSingleJoinPath(column,control.ColumnName,(proof.TableNameColumn??proof.Name).ColumnName))
                throw new NotSupportedException("自树名称的已声明来源路径与原控件不符。");
            var global=GlobalCrossTableTarget.Declared(proof.Target);
            var projectScoped=!global||proof.GlobalProjectScope;
            // 全局联接沿已发布目录绑定项目身份，适用于直接联接项目内私有树。
            if((global||globalTreeJoin&&projectScoped)&&(joinedLeaf||keyOnly))scopedGlobalCrossTarget=true;
            // 全局业务行只有在实际属于当前项目时，才可解读该项目的私有树节点。
            var sourceProjectScope="";
            if((proof.GlobalProjectScope||globalTreeJoin&&projectScoped)&&GlobalCrossTableTarget.Declared(table))
            {
                var project=Column(table,"yz_project_id");
                if(project.LogicalType is not("int64" or "string")||!GlobalPhysicalRelationValue.IsScalar(storage[table.Id],table,project))
                    throw new NotSupportedException("限定项目的树需要来源表保留真实行项目归属。");
                sourceProjectScope=Scope(table,owner);
            }
            var prefix=aliasPrefix+"tree"+selfTreeLabelCount+++"_";
            var seed=prefix+"leaf";
            var ancestor=prefix+"ancestor";
            var walk=prefix+"walk";
            var targetTable=Q(proof.Target.TableName);
            var nodeKey=Q(proof.Key.ColumnName);
            var source=owner+"."+Q(control.ColumnName);
            var leafKey=ComparableKey(source);
            var max=SelfTreeReader.MaximumDepth.ToString(CultureInfo.InvariantCulture);
            var display=prefix+"display";
            // 名称副本的目标账号条件从来源行取值。普通候选仍绑定请求的真实身份。
            var cacheOwner=conditionOwner??cascadeCacheOwner??(trackReverse&&(proof.Scoped||publishedPageId is not null)
                ?new CascadeCacheOwner(table,owner,publishedPageId is not null&&GlobalCrossTableTarget.Declared(table)):null);
            MySqlNonRedundantReadPlan? fixedTarget=null;
            if(proof.Scoped)
            {
                var fields=keyOnly?["id"]:new[]{"id",proof.Name.ColumnName};
                // 候选和维护都拒绝同一树控件再次进入递归条件。
                var key=(table.Id,control.Id);
                if(!ActiveSelfTreeScopes.Add(key))throw new NotSupportedException("自树候选条件存在循环依赖。");
                try
                {
                    if(cacheOwner is {} cached)
                    {
                        // 维护使用保存行的归属，不能借发起账号覆盖其它行的名称。
                        fixedTarget=new Builder(catalog,proof.Target.Id,rootAlias:display,aliasPrefix:prefix+"s_",
                            deferCascadeNames:proof.SelfTreeScoped,trackReverse:trackReverse,multiLabel:true,cascadeLabelField:"id",cascadeCacheOwner:cached)
                        {
                            SelectedMultiPage=proof.Page,ActiveSelfTreeScopes=ActiveSelfTreeScopes,
                            CrossNameSourcePage=proof.Page,GlobalCrossCandidate=global,CrossAliasPrefix=prefix+"sx",
                            PublishedSelfTreeProjectScope=proof.GlobalProjectScope
                        }.Compile(fields,[]);
                        TrackNameOwner(fixedTarget,cached);
                    }
                    else fixedTarget=CompileCrossPageCandidate(catalog,proof.Target.Id,proof.Page.Id,
                        fields,[],rootAlias:display,aliasPrefix:prefix+"s_",activeSelfTreeScopes:ActiveSelfTreeScopes,selfTreeCandidate:true);
                }
                finally{ActiveSelfTreeScopes.Remove(key);}
                fixedTarget.CopyParametersTo(crossConstants);
                foreach(var reference in fixedTarget.PhysicalReferences)
                    references.TryAdd((reference.Table,reference.Column.Name),reference);
                if(recordOrigin)
                {
                    if(!fixedTarget.Origins.TryGetValue(proof.Name.ColumnName,out var valueOrigin)||
                        ExactDataManageValues.IsSensitiveField(valueOrigin.Column))
                        throw new NotSupportedException("自树缓存名称缺少固定非凭据单值来源。");
                    origin=valueOrigin;
                }
                cascadeLabelPages.UnionWith(fixedTarget.CascadeLabelPages);
                if(fixedTarget.RequiresPublishedProjectIdentity)scopedGlobalCrossTarget=true;
            }

            var cte=WalkCte(NodeScope(seed),NodeScope(ancestor));
            var reachesRoot="("+cte+"SELECT 1 FROM "+walk+
                " WHERE "+TextCascadeTreeSql.IsBlankOrNull("CAST("+walk+".parent_key AS CHAR)")+" LIMIT 1) IS NOT NULL";

            var nodeName=keyOnly?"":fixedTarget?.Expression(proof.Name.ColumnName)??display+"."+Q(proof.Name.ColumnName);
            var nodeFrom=fixedTarget?.From??" FROM "+targetTable+" "+display;
            if(recordOrigin&&fixedTarget is null&&storage[proof.Target.Id].IsPhysical(proof.Name))
                origin=new(proof.Target.TableName,proof.Name.ColumnName);
            if(!keyOnly&&fixedTarget is null&&!storage[proof.Target.Id].IsPhysical(proof.Name))
            {
                var nestedPage=global&&HasGlobalRowProject(proof.Target)?proof.Page:null;
                var nested=new Builder(catalog,proof.Target.Id,matching:!global,rootAlias:display,aliasPrefix:prefix+"label_",
                    trackReverse:trackReverse,candidatePage:nestedPage,multiLabel:!proof.GlobalProjectScope,
                    globalCandidate:global&&proof.Target.IsRongyu==0&&nestedPage is not null,
                    cascadeCacheOwner:cacheOwner)
                {
                    // 反查联接名称时也用来源行归属，避免维护计划保留请求账号参数。
                    CrossNameSourcePage=proof.Page,BindPublishedTreeCacheOwner=cacheOwner is not null
                }.Compile([proof.Name.ColumnName],[]);
                if(!nested.Origins.TryGetValue(proof.Name.ColumnName,out var terminal)||
                    ExactDataManageValues.IsSensitiveField(terminal.Column)||nested.MultiProjections.Count>0||nested.Crosses.Count>0||
                    nested.Types[proof.Name.ColumnName]!=proof.Name.LogicalType)
                    throw new NotSupportedException("自树叶名必须落到固定非凭据单值终点。");
                nodeName=nested.Expression(proof.Name.ColumnName);
                nodeFrom=nested.From;
                if(recordOrigin)origin=terminal;
                nested.CopyParametersTo(crossConstants);
                if(cacheOwner is {} cached)TrackNameOwner(nested,cached);
                cascadeLabelPages.UnionWith(nested.CascadeLabelPages);
                if(nested.RequiresPublishedProjectIdentity)scopedGlobalCrossTarget=true;
                if(trackReverse)
                {
                    foreach(var reference in nested.PhysicalReferences)references.TryAdd((reference.Table,reference.Column.Name),reference);
                    foreach(var entry in nested.Reverse)
                    {
                        var predicate="((SELECT 1"+entry.From+" WHERE BINARY CAST("+display+"."+nodeKey+" AS CHAR)=BINARY "+leafKey+
                            WithScope(nested.Scope)+" AND "+entry.TargetPredicate+" LIMIT 1) IS NOT NULL)";
                        AddReverse(entry.TargetTable,predicate,entry.Outputs.Values.SelectMany(fields=>fields),entry.NodeKey);
                    }
                }
            }
            if(trackReverse)
            {
                Use(table,control);
                Touch(owner,control.ColumnName);
                Use(proof.Target,Column(proof.Target,"id"));
                if(alternate)Use(proof.Target,proof.Key);
                Use(proof.Target,proof.Parent);
                if(!keyOnly&&storage[proof.Target.Id].IsPhysical(proof.Name))Use(proof.Target,proof.Name);
                // 失效节点不能截断反向路径；名称重算再执行各层实际可见性。
                var reverseCte=!alternate&&fixedTarget is null&&publishedPageId is null&&conditionOwner is null?cte:WalkCte(
                    Scope(proof.Target,seed,projectScoped:projectScoped,includeDeleted:true),
                    Scope(proof.Target,ancestor,projectScoped:projectScoped,includeDeleted:true));
                if(fixedTarget is not null)
                    foreach(var reverse in fixedTarget.Reverse)
                    {
                        var probe="EXISTS (SELECT 1"+reverse.From+" WHERE "+display+".`id`="+walk+".node_id AND "+reverse.TargetPredicate+")";
                        AddReverse(reverse.TargetTable,"("+reverseCte+"SELECT 1 FROM "+walk+" WHERE "+probe+" LIMIT 1) IS NOT NULL",
                            reverse.Outputs.Values.SelectMany(fields=>fields),reverse.NodeKey);
                    }
                var predicate="("+MatchesEventKey(leafKey)+" OR ("+reverseCte+"SELECT 1 FROM "+walk+
                    " WHERE "+walk+".node_id=@target_id OR "+MatchesEventKey(ComparableKey(walk+".parent_key"))+" LIMIT 1) IS NOT NULL)";
                var fields=new List<string>{proof.Parent.ColumnName,proof.Key.ColumnName,"id","yz_project_id","delete_no"};
                if(!keyOnly)fields.Add(proof.Name.ColumnName);
                var eventKey=alternate?new MySqlReverseNodeKey(proof.Key.ColumnName,proof.Key.LogicalType,
                    projectScoped?Column(proof.Target,"yz_project_id").LogicalType:""):null;
                // 逻辑叶名的选择键不在页面条件文本内，也必须在换选时触发传播。
                AddReverse(proof.Target.TableName,predicate,fields.Concat(ConditionFields()).Concat(fixedTarget?.SourceDependencies??[]),eventKey);
                if(global)publishedArrayIdentity=true;
            }
            if(keyOnly)
            {
                // 整数键沿原自树规范恢复，文本业务键保留实际字节。
                var value=control.LogicalType=="string"?leafKey:source;
                return BindPublishedRelationKey(("CASE WHEN "+reachesRoot+" THEN "+value+" END",control.LogicalType),
                    new(proof.Target.TableName,proof.Key.ColumnName)).Sql;
            }
            var label=MySqlMultiValueLabel.Text(nodeName,proof.Name.LogicalType);
            var empty=publishedPageId is not null&&control.LogicalType=="string"?" WHEN BINARY "+source+"=BINARY '' THEN ''":"";
            // 业务键可仅在项目内唯一，名称回读必须与已通过校验的节点使用同一项目范围。
            var displayScope=projectScoped?WithScope(Scope(proof.Target,display)):"";
            return "CASE"+empty+" WHEN "+reachesRoot+" THEN (SELECT "+label+nodeFrom+
                " WHERE BINARY CAST("+display+"."+nodeKey+" AS CHAR)=BINARY "+leafKey+displayScope+" LIMIT 1"+NestedReadLockMarker+") END";

            // 同一拓扑用于实际可见读取和失效后的反向定位。
            string WalkCte(string seedScope,string ancestorScope)=>
                "WITH RECURSIVE "+walk+"(node_id,parent_key,depth,seen) AS ((SELECT "+seed+".`id`,"+
                seed+"."+Q(proof.Parent.ColumnName)+",1,JSON_ARRAY(CAST("+seed+"."+nodeKey+" AS CHAR)) FROM "+targetTable+" "+seed+
                " WHERE BINARY CAST("+seed+"."+nodeKey+" AS CHAR)=BINARY "+leafKey+WithScope(seedScope)+NestedReadLockMarker+
                ") UNION ALL (SELECT "+ancestor+".`id`,"+ancestor+"."+Q(proof.Parent.ColumnName)+","+walk+".depth+1,"+
                "JSON_ARRAY_APPEND("+walk+".seen,'$',CAST("+ancestor+"."+nodeKey+" AS CHAR)) FROM "+walk+" JOIN "+targetTable+" "+ancestor+
                " ON BINARY CAST("+ancestor+"."+nodeKey+" AS CHAR)=BINARY "+ComparableKey(walk+".parent_key")+
                " WHERE "+walk+".depth<"+max+" AND NOT JSON_CONTAINS("+walk+".seen,JSON_QUOTE(CAST("+ancestor+"."+nodeKey+" AS CHAR)))"+
                WithScope(ancestorScope)+NestedReadLockMarker+")) ";

            // 不修剪业务键或做数字转换。纯空白仅用于原根节点表示。
            string ComparableKey(string expression)=>proof.Key.LogicalType=="string"
                ?"(CASE WHEN "+TextCascadeTreeSql.HasTextKey(expression)+" THEN "+expression+" END)"
                :PositiveText("CAST("+expression+" AS CHAR)");

            // 删除和改键后，旧父键可能已经断链，按事件新旧业务键同时定位。
            string MatchesEventKey(string expression)=>alternate
                ?"BINARY "+expression+" IN (BINARY @target_node_current,BINARY @target_node_previous)"
                :"BINARY "+expression+"=BINARY @target_text";

            string NodeScope(string alias)
            {
                // 候选仅在本节点命中时通过，根、叶和每个祖先都执行同页逻辑条件。
                if(fixedTarget is not null)
                    return "EXISTS (SELECT 1"+fixedTarget.From+" WHERE "+fixedTarget.Expression("id")+"="+alias+".`id`"+
                        WithScope(fixedTarget.Scope)+WithScope(sourceProjectScope)+NestedReadLockMarker+")";
                var scope=Scope(proof.Target,alias,projectScoped:projectScoped)+WithScope(sourceProjectScope);
                if(proof.Condition is null)return scope;
                var condition=CascadeLabelCondition(proof.Target,proof.Page,proof.Condition,alias,"mt_"+alias,cacheOwner,
                    globalProjectScope:proof.GlobalProjectScope);
                return scope.Length==0?condition:scope+" AND "+condition;
            }

            IReadOnlySet<string> ConditionFields()=>FixedConditionPlan.Compile(proof.Page.WhereSql,
                columns[proof.Target.Id].Keys).Fields.ToHashSet(StringComparer.Ordinal);

            // 字典账号条件读到的来源字段也属于反查依赖，来源归属变化后应重算副本。
            void TrackNameOwner(MySqlNonRedundantReadPlan plan,CascadeCacheOwner row)
            {
                foreach(var field in plan.CascadeCacheOwnerFields)
                {
                    Use(row.Table,Column(row.Table,field));
                    Touch(row.Alias,field);
                }
                cascadeCacheOwnerFields.UnionWith(plan.CascadeCacheOwnerFields);
            }

            void AddReverse(string target,string predicate,IEnumerable<string> fields,MySqlReverseNodeKey? eventKey=null)
            {
                var dependencies=new Dictionary<string,IReadOnlySet<string>>(StringComparer.Ordinal)
                    {{output,fields.ToHashSet(StringComparer.Ordinal)}};
                customReverse.Add(new(target," FROM "+Q(root.TableName)+" "+rootAlias+string.Concat(joins),predicate,"predicate",dependencies){NodeKey=eventKey});
            }

            static string WithScope(string scope)=>scope.Length==0?"":" AND "+scope;
        }
    }
}
