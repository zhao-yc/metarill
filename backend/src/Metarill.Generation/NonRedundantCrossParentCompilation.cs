using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>稀疏跨表的父范围来自唯一固定链；读范围、锁、存储复核使用同一窄计划。</summary>
internal static class NonRedundantCrossParentCompilation
{
    /// <summary>仅查固定读取定义，避免写计划证明父表时递归调用自身。</summary>
    internal static (CrossTableReadModel Read,int Index)? Find(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(table.Source.IsRongyu!=0)return null;
        var levels=CrossTableReadCompilation.ForService(model,table,page).SelectMany(read=>read.Levels.Select((level,index)=>(Read:read,Index:index,Name:level.Prefix+"_id"))).Where(level=>level.Name==column.Source.ColumnName).ToArray();
        if(levels.Length>1)
        {
            // 只接受已完成整组证明的固定逻辑位；共享上级始终指向同一真实父表。
            var group=SharedCrossTableCompilation.ForSource(model,table,page,levels[0].Read.Source.Source.Id);if(group is null||levels.Any(level=>!group.Plans.Any(plan=>plan.Read.Source.Source.Id==level.Read.Source.Source.Id)))throw new InvalidOperationException("跨表父范围不能使用未证明的共享存储层位。");
        }
        return levels.Length==0?null:(levels[0].Read,levels[0].Index);
    }
    /// <summary>物理守卫提示不能把隐式逻辑祖先当成已经持久化的外键。</summary>
    internal static bool IsSlot(GenerationModel model,TableModel table,ColumnModel column)=>table.Source.IsRongyu==0&&table.Pages.Any(page=>Find(model,table,page,column) is not null);
    /// <summary>普通父外键继续原范围；本助手只接通被固定跨表链管理的父ID。</summary>
    internal static bool Managed(GenerationModel model,TableModel table,PageModel page,ColumnModel column)=>page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==column.Source.Id)&&Find(model,table,page,column) is not null;
    /// <summary>存在逻辑父范围才增加私有参数，不改变普通生成源码。</summary>
    internal static bool Enabled(GenerationModel model,TableModel table,PageModel page)=>page.Scopes.Any(scope=>scope.Source=="parent"&&Find(model,table,page,scope.Column) is not null);
    /// <summary>已发布父层决定输入键协议，文本原字节用于读写及源实体比较。</summary>
    internal static bool IsText(GenerationModel model,TableModel table,PageModel page,ColumnModel column)=>
        Managed(model,table,page,column)&&Find(model,table,page,column) is {} path&&path.Read.Levels[path.Index].TextKey;

    /// <summary>确定来源的页面参数是否使用跨表 INT 业务键，即使实体列的存储类型较宽。</summary>
    internal static bool UsesInt32Parent(GenerationModel model,TableModel table,PageModel page)=>
        page.Scopes.Any(scope=>scope.Source=="parent"&&Int32Path(model,table,page,scope.Column) is not null);

    /// <summary>取实际发布的稀疏层位或已持久化的冗余祖先槽。</summary>
    private static SharedRedundantParentPath? Int32Path(GenerationModel model,TableModel table,PageModel page,ColumnModel field)
    {
        var path=table.Source.IsRongyu==1
            ?SharedRedundantParentCompilation.ForColumn(model,table,page,field).SingleOrDefault()
            :Find(model,table,page,field) is {} sparse?new SharedRedundantParentPath(sparse.Read,sparse.Index):null;
        return path is {Level.Int32Key:true}?path:null;
    }

    /// <summary>普通冗余字典接受项目内发布页及明确绑定物理项目的全局精确页。</summary>
    internal static MultiTargetParentScope? StoredInt32Dictionary(GenerationModel model,TableModel target,PageModel page)=>
        target.IsGlobal
            ?GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,page.Source)
                ?GlobalCrossTableTarget.StoredCascadeInt32Parent(model.Catalog,target.Source,page.Source,allowExact:true):null
            :Metarill.Data.Queries.NonRedundantReads.CompileProjectStoredInt32Parent(model.Catalog,target.Source,page.Source);

    /// <summary>全局非冗余字典的 INT 路径只在显式项目和精确权限均已发布时可用。</summary>
    internal static bool IsGlobalSparseInt32Dictionary(GenerationModel model,TableModel target,PageModel page)=>
        target.IsGlobal&&target.Source.IsRongyu==0&&
        GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,page.Source)&&UsesInt32Parent(model,target,page);

    /// <summary>全局非冗余业务页必须按真实项目列限定来源记录，才可共用字典业务父键。</summary>
    internal static bool HasProjectBoundGlobalSource(GenerationModel model,TableModel table,PageModel page)=>
        NonRedundantReadCompilation.HasGlobalRowProject(table)&&
        page.Source.Extra.GetValueOrDefault("type").ToString() is ("" or "0")&&
        GlobalCrossTableTarget.HasExplicitPageProjectScope(model.Catalog,table.Source,page.Source);

    /// <summary>精确全局字典仍须证明实际项目。冗余来源只有全部发布页都限定项目时才支持同父名称副本。</summary>
    private static bool AllowsGlobalSingleSource(GenerationModel model,TableModel source,PageModel sourcePage,
        TableModel target,PageModel targetPage)=>
        GlobalCrossTableTarget.HasExactSingleProjectScope(model.Catalog,target.Source,targetPage.Source)&&
        (HasProjectBoundGlobalSource(model,source,sourcePage)||target.Source.IsRongyu==0&&
            GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,source.Source));

    /// <summary>同表不同业务键或发布路径不能共用页面父参数。</summary>
    internal static bool SharesInt32Parent(GenerationModel model,TableModel source,PageModel sourcePage,
        TableModel target,PageModel targetPage,bool allowGlobalSingleSource=false)
    {
        if(source.IsGlobal&&!(allowGlobalSingleSource&&AllowsGlobalSingleSource(model,source,sourcePage,target,targetPage))||
            target.IsGlobal&&!IsGlobalSparseInt32Dictionary(model,target,targetPage)&&
            StoredInt32Dictionary(model,target,targetPage) is null)return false;
        var sourceIdentity=Identity(source,sourcePage);
        return sourceIdentity is not null&&sourceIdentity==Identity(target,targetPage);

        string? Identity(TableModel table,PageModel page)
        {
            if(table.Source.IsRongyu is not (0 or 1)||table.Source.YzProjectId!=model.Catalog.YzProjectId||
                page.Source.YzProjectId!=model.Catalog.YzProjectId)return null;
            var fields=page.Scopes.Where(scope=>scope.Source=="parent")
                .Select(scope=>scope.Column).DistinctBy(column=>column.Source.Id);
            var paths=fields.Select(column=>Int32Path(model,table,page,column)).ToArray();
            if(paths.Length==0||paths.Any(path=>path is null))return null;
            var identities=paths.Select(path=>SharedRedundantParentCompilation.Identity(path!))
                .Distinct(StringComparer.Ordinal).ToArray();
            return identities is [var identity]?identity:null;
        }
    }

    /// <summary>验证稀疏来源与目标共用同一发布祖先路径及文本键，目标可以物理保存父键。</summary>
    internal static ColumnModel? CommonTextParent(GenerationModel model,TableModel source,PageModel sourcePage,
        TableModel target,PageModel targetPage,bool allowStoredTarget=false,bool allowGlobalTarget=false,
        bool allowCompoundSource=false,bool allowGlobalSingleSource=false)
    {
        // 全局冗余精确字典可与稀疏来源共用文本业务键，项目范围由实际发布页证明。
        var globalScope=allowGlobalTarget&&(target.Source.IsRongyu==0
            ?SelectionPageRenderer.Enabled(targetPage)||GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,targetPage.Source)
            :GlobalCrossTableTarget.HasExactStoredTextParent(model.Catalog,target.Source,targetPage.Source));
        if(source.Source.IsRongyu!=0||target.Source.IsRongyu!=0&&(!allowStoredTarget||target.Source.IsRongyu!=1)||
            source.IsGlobal&&!(allowGlobalSingleSource&&AllowsGlobalSingleSource(model,source,sourcePage,target,targetPage))||
            target.IsGlobal&&!globalScope||
            source.Source.YzProjectId!=model.Catalog.YzProjectId||target.Source.YzProjectId!=model.Catalog.YzProjectId||
            sourcePage.Source.YzProjectId!=model.Catalog.YzProjectId||targetPage.Source.YzProjectId!=model.Catalog.YzProjectId)
            return null;
        var sourceFields=sourcePage.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column)
            .DistinctBy(column=>column.Source.Id).ToArray();
        if(sourceFields.Length==0||sourceFields.Length>1&&!allowCompoundSource)
            return null;
        // 每条来源逻辑路径都须使用相同的发布父页、层次和文本业务键。
        var paths=sourceFields.Select(column=>column.Type=="string?"&&Find(model,source,sourcePage,column) is {} path
            ?new SharedRedundantParentPath(path.Read,path.Index):null).ToArray();
        if(paths.Any(path=>path is not {Level.TextKey:true})||
            paths.Select(path=>SharedRedundantParentCompilation.Identity(path!)).Distinct(StringComparer.Ordinal).Count()!=1)
            return null;
        return SharedTextTarget(model,target,targetPage,paths[0]!,allowCompoundStoredTarget:true);
    }

    /// <summary>逐层比对真实发布页、父边和文本键。多个目标必须都能使用来源的同一父参数。</summary>
    internal static ColumnModel? SharedTextTarget(GenerationModel model,TableModel target,PageModel page,SharedRedundantParentPath source,
        bool allowCompoundStoredTarget=false)
    {
        var fields=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column)
            .DistinctBy(column=>column.Source.Id).OrderBy(column=>column.Source.Id,StringComparer.Ordinal).ToArray();
        if(fields.Length==0||target.Source.IsRongyu==1&&fields.Length!=1&&!allowCompoundStoredTarget)return null;
        var identity=SharedRedundantParentCompilation.Identity(source);
        foreach(var field in fields)
        {
            if(field.Type!="string?")return null;
            var path=target.Source.IsRongyu==1
                ?SharedRedundantParentCompilation.ForColumn(model,target,page,field).SingleOrDefault()
                :Find(model,target,page,field) is {} sparse?new SharedRedundantParentPath(sparse.Read,sparse.Index):null;
            if(path is not {Level.TextKey:true}||SharedRedundantParentCompilation.Identity(path)!=identity)return null;
        }
        return fields[0];
    }

    /// <summary>混合链使用逐层键接口，即使当前选用的是整数父层。</summary>
    internal static string PathSuffix(CrossTableReadModel read,int index,string key)=>
        read.HasTextKeys ? $".PathByKeyAsync({index},{key}{(read.Levels[index].TextKey?"":".ToString(CultureInfo.InvariantCulture)")},cancellationToken)" :
            $".PathAsync({index},{key},cancellationToken)";

    /// <summary>在原写入事务锁定来源页发布的共同业务祖先，沿实际键格式读取。</summary>
    internal static string ValidateSharedParent(GenerationModel model,TableModel table,PageModel page,string argument)
    {
        var paths=page.Scopes.Where(scope=>scope.Source=="parent")
            .Select(scope=>Find(model,table,page,scope.Column)??throw new InvalidOperationException("共同业务父键缺少来源级联路径。"))
            .DistinctBy(path=>(path.Read.Source.Source.Id,path.Index));
        var text=CrossTableReadCompilation.TextSourceParent(model,table,page) is not null;
        var key=text?"targetParentId":"sharedParentKey";
        // 路径读取使用真实键类型，目标过滤仍接收原接口的规范字符串参数。
        var parse=$"        var {key}=LogicalParentId{page.Source.Id}({argument});\n";
        if(!text)parse+="        var targetParentId=sharedParentKey.ToString(CultureInfo.InvariantCulture);\n";
        return parse+string.Join("\n",paths.Select(path=>
            $"        await CrossReader{page.Source.Id}_{path.Read.Source.Source.Id}(actor,true,false){PathSuffix(path.Read,path.Index,key)};"));
    }

    /// <summary>跨表导出需要验证独立物理父记录仍存在且同项目。纯逻辑父继续由路径 SQL 限定。</summary>
    internal static bool ChecksPhysicalParentOnExport(GenerationModel model,TableModel table,PageModel page)=>
        table.Source.IsRongyu==0&&page.Scopes.Any(scope=>scope.Source=="parent"&&!Managed(model,table,page,scope.Column))&&
        CrossTableWriteCompilation.ForService(model,table,page).Count>0;

    /// <summary>同父关系的重验既看物理父字段，也看各逻辑路径的实际存储层位。</summary>
    internal static IReadOnlyList<ColumnModel> Dependencies(GenerationModel model,TableModel table,PageModel page,
        IReadOnlyList<ColumnModel> scopes)
    {
        var paths=scopes.Select(column=>Find(model,table,page,column)).OfType<(CrossTableReadModel Read,int Index)>()
            .Select(path=>path.Read.Source.Source.Id).ToHashSet(StringComparer.Ordinal);
        if(paths.Count==0)return scopes;
        return scopes.Concat(CrossTableWriteCompilation.ForService(model,table,page)
            .Where(plan=>paths.Contains(plan.Read.Source.Source.Id)).SelectMany(plan=>plan.Levels.Select(level=>level.Id)))
            .DistinctBy(column=>column.Source.Id).ToArray();
    }

    /// <summary>原写事务明确选当前锁读，不能沿用默认快照。</summary>
    internal static string LockArgument(GenerationModel model,TableModel table,PageModel page)=>Enabled(model,table,page)||FixedPageConditionCompilation.HasLogicalFields(page)||
        SharedRedundantParentCompilation.HasAccountPath(model,table,page)?",locking:true":"";
    /// <summary>关系写校验使用业务入口确定的来源页范围，写后仍以当前读复核实际稀疏路径。</summary>
    internal static bool UsesRelationParent(GenerationModel model,TableModel table,PageModel page)=>
        Enabled(model,table,page)&&table.Columns.Any(column=>column.Source.ControlKind is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase");
    internal static string RelationParentArgument(GenerationModel model,TableModel table,PageModel page)=>
        UsesRelationParent(model,table,page)?", logicalRelationParentId: parentId":"";

    /// <summary>路径归一化前不先锁祖先；空批次在末尾单独验证真实父记录。</summary>
    internal static string ParentArgument(GenerationModel model,TableModel table,PageModel page)=>Enabled(model,table,page)?",includeManaged:false":"";
    /// <summary>关系省略时保持原始物理空位；真正提交的关系必须在归一化后满足原父范围。</summary>
    internal static string SubmittedCondition(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(!Managed(model,table,page,column))return "";var definition=Find(model,table,page,column)!.Value;
        var plan=CrossTableWriteCompilation.ForService(model,table,page).Single(plan=>plan.Read.Source.Source.Id==definition.Read.Source.Source.Id);
        return "("+CrossTableWriteRenderer.Trigger(plan,"false")+")&&";
    }
    /// <summary>写后或删除前复核一次真实来源及逻辑父链，不能用归一化临时实体替代实际数据库。</summary>
    internal static string VerifyCall(GenerationModel model,TableModel table,PageModel page)=>Enabled(model,table,page)?$"        await VerifyLogicalParent{page.Source.Id}Async(entity,actor,parentId,cancellationToken);\n":"";
    /// <summary>固定只编译父层位，其他显示关系不增加锁；全部类型与条件由原完整模型冻结。</summary>
    internal static string Service(GenerationModel model,TableModel table,PageModel page)
    {
        if(!Enabled(model,table,page))return "";
        var parents=page.Scopes.Where(scope=>scope.Source=="parent"&&Managed(model,table,page,scope.Column)).Select(scope=>scope.Column).ToArray();var suffix=page.Source.Id;
        var textParent=parents.Any(column=>IsText(model,table,page,column));
        // 父参数也须能进入实际发布的节点键，即使旧来源槽使用 BIGINT 或字符串。
        var numericType = parents.Any(column => column.Type == "int?" ||
            Find(model, table, page, column) is { } path && path.Read.Levels[path.Index].Int32Key) ? "int" : "long";
        var fields=CrossTableWriteCompilation.ForService(model,table,page).SelectMany(plan=>plan.Levels.Select(level=>level.Id)).Concat(page.Scopes.Select(scope=>scope.Column)).DistinctBy(column=>column.Source.Id).ToArray();
        var result=new StringBuilder().AppendLine("    /// <summary>逻辑父范围只编译id及实际父层位，不锁无关显示路径。</summary>")
            .AppendLine($"    private static readonly NonRedundantReadPlan LogicalParentPlan{suffix}=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.CompileCross({Literal(table.Source.Id)},new string[]{{\"id\"}},new string[]{{{string.Join(",",parents.Select(column=>Literal(column.Source.ColumnName)))}}}{NonRedundantCrossTableCompilation.BindingArgument(model,table,page)});")
            .AppendLine("    /// <summary>父ID保持原字符串接口，禁止宽松数值转换改变当前范围。</summary>")
            .AppendLine($"    private static {(textParent?"string":"long")} LogicalParentId{suffix}(string? parentId)")
            .AppendLine("    {").AppendLine(textParent
                ?"        if(global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(parentId))throw new ArgumentException(\"当前页面要求非空文本parentId。\");return parentId;"
                :$"        if(!{numericType}.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var key)||key<=0||parentId!=key.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前页面要求规范正整数parentId。\");return key;").AppendLine("    }")
            .AppendLine("    /// <summary>来源及目标完整路径同项目且可见，写用途加入原事务的当前锁读。</summary>")
            .AppendLine($"    private ISelect<{table.EntityType}> LogicalParentScope{suffix}(ISelect<{table.EntityType}> query,RuntimeActor actor,string? parentId,bool locking)")
            .AppendLine("    {").AppendLine($"        _=LogicalParentId{suffix}(parentId);");
        foreach(var column in parents)
        {
            var value=column.Type switch
            {
                "string?"=>"parentId!",
                "int?"=>"int.Parse(parentId!,NumberStyles.None,CultureInfo.InvariantCulture)",
                _=>"long.Parse(parentId!,NumberStyles.None,CultureInfo.InvariantCulture)"
            };
            result.AppendLine($"        query=NonRedundantCrossTableScopeSql.Apply(query,session,{NonRedundantCrossTableCompilation.BoundPlan(model,table,page,"LogicalParentPlan"+suffix)},{Literal(column.Source.ColumnName)},{Literal("mt_parent_"+Array.IndexOf(parents,column))},{value},actor.ProjectId,locking);");
        }
        result.AppendLine("        return query;").AppendLine("    }")
            .AppendLine("    /// <summary>保留物理实体与字段存在性；钩子／数据库改写父链或稀疏位时在通知前拒绝整笔提交。</summary>")
            .AppendLine($"    private async Task VerifyLogicalParent{suffix}Async({table.EntityType} entity,RuntimeActor actor,string? parentId,CancellationToken cancellationToken)")
            .AppendLine("    {")
            .AppendLine("        // 来源账号和逻辑父链在同一次当前读中核验，允许本次保存改变列表筛选字段。")
            .AppendLine("        var query = mapper.Query();")
            .Append(BackendRenderer.ApplyAccountIdentity(table,page))
            .AppendLine($"        var stored=await LogicalParentScope{suffix}(query,actor,parentId,true).Where(row=>row.Id==entity.Id).ForUpdate().FirstAsync(row=>new {table.EntityType}{{{string.Join(",",fields.Select(column=>column.Property+"=row."+column.Property))}}},cancellationToken);")
            .AppendLine($"        if(stored is null||{string.Join("||",fields.Select(column=>"stored."+column.Property+"!=entity."+column.Property))})throw new InvalidOperationException(\"跨表逻辑父归属或实际稀疏存储发生变化，未提交。\");").AppendLine("    }");
        return result.ToString();
    }
    /// <summary>元数据只作字面量，不允许改变生成源码结构。</summary>
    private static string Literal(string value)=>JsonSerializer.Serialize(value);
}
