using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
namespace Metarill.Generation;

internal sealed record SharedGlobalParentPath(CrossTableReadModel Read,int Index,bool Shared,
    ColumnModel? ControlSource=null,FixedPageCondition? ControlCondition=null,bool HasControlUpper=false)
{
    internal CrossTableLevelModel Level=>Read.Levels[Index];
}
/// <summary>共享R0全局父范围先完成纯读取／存储证明，不能递归借用尚未发布的写入组。</summary>
internal static class SharedGlobalParentCompilation
{
    private static readonly ConditionalWeakTable<GenerationModel,ConcurrentDictionary<(string,string),IReadOnlyList<(CrossTableReadModel Read,bool Shared)>>> Cache=new();
    /// <summary>只接通当前来源父字段，物理外键须与实际发布的逻辑父证明一致。</summary>
    internal static IReadOnlyList<SharedGlobalParentPath> ForColumn(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(table.Source.IsRongyu!=0||!page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==column.Source.Id))return [];
        // 独立自树已绑定实际业务节点，其父范围无需借用跨表路径或下拉控件。
        if(CascadeTreeReadCompilation.SourceParent(model,table,page,column) is not null)return [];
        var reads=CrossTableReadCompilation.ForService(model,table,page);var logical=reads.SelectMany(read=>read.Levels.Select((level,index)=>(read,level,index))).Where(item=>item.level.Prefix+"_id"==column.Source.ColumnName).ToArray();
        // 旧下拉可只声明实际字典页。物理全局父仍要求明确的发布关系。
        var declared=logical.Length==0?MultiTargetParentScope.DeclaredPhysicalParent(model.Catalog,column.Source):null;
        var target=logical.Length>0?logical[0].level.Target:model.Tables.SingleOrDefault(candidate=>candidate.Source.Id==declared?.Id);
        if(target is null||!target.IsGlobal)return [];
        if (table.Source.YzProjectId != model.Catalog.YzProjectId)
            throw new NotSupportedException("全局父范围要求同一发布项目。");
        if (table.IsGlobal && logical.Length == 0 &&
            !GlobalCrossTableTarget.HasExplicitPageProjectScope(model.Catalog, table.Source, page.Source))
            throw new NotSupportedException("全局来源的物理下拉父级要求实际来源页使用当前项目限定业务行。");
        var proven=Cache.GetValue(model,_=>new()).GetOrAdd((table.Source.Id,page.Source.Id),_=>Prove(model,table,page,reads));
        var paths=proven.SelectMany(item=>item.Read.Levels.Select((level,index)=>new SharedGlobalParentPath(item.Read,index,item.Shared))).Where(path=>path.Level.Target.Source.Id==target.Source.Id);
        if(logical.Length>0)paths=paths.Where(path=>path.Level.Prefix+"_id"==column.Source.ColumnName);
        else
        {
            // 混合物理父键须与实际逻辑父共用发布页和名称，额外筛选随物理下拉的计划执行。
            CrossTableParentCondition.RequireListControlOverlay(model.Catalog, page.Source, column.Source);
            var single=RelationCompilation.GlobalTargetForPage(model,table,page,column,target);
            var control = CrossTableParentCondition.CompileListControl(model.Catalog, table.Source, page.Source,
                column.Source, target.Source, single.Page);
            paths = paths.Where(path => path.Level.AlternateKey is null && path.Level.Page.Source.Id == single.Page.Id &&
                path.Level.Name.Source.Id == single.Name.Id && SharesPageParent(path));

            bool SharesPageParent(SharedGlobalParentPath path)
            {
                var declaredOnPage = page.Scopes.Any(scope => scope.Source == "parent" &&
                    scope.Column.Source.ColumnName == path.Level.Prefix + "_id");
                // 全局来源必须在本页实际绑定共同层，不能拿其它共享分支的候选资格代替来源父范围。
                return table.IsGlobal ? path.Shared && declaredOnPage : path.Shared || declaredOnPage;
            }
            if (control is { } filter)
            {
                if (filter.UpperRecord is not null)
                    paths = paths.Select(path => path with { ControlSource = column, HasControlUpper = true });
                // 父级预检只有父键。来源依赖由原下拉候选、写入及附件各自按实际来源值执行。
                var terms = filter.Syntax.Terms.Where(term => !term.Values.Any(value =>
                    value.Kind == FixedConditionValueKind.Variable && filter.Forms.ContainsKey(value.Text))).ToArray();
                if (terms.Length > 0)
                {
                    var definition = string.Join(" AND ", terms.Select(FixedPageConditionCompilation.Term));
                    var condition = new FixedPageCondition(definition, FixedConditionPlan.Compile(definition, filter.Types.Keys), filter.Types);
                    paths = paths.Select(path => path with { ControlSource = column, ControlCondition = condition });
                }
            }
        }
        var result=paths.DistinctBy(Identity,StringComparer.Ordinal).ToArray();
        if(result.Length!=1)throw new NotSupportedException("全局共享父字段缺少唯一已证明层位，不能猜测重复目标角色。");
        var published=result[0].Level;
        // 物理父键已与共享路径的页和名称匹配，校验时保留该路径的账号及固定条件。
        NonRedundantCrossTargetsCompilation.RequireGlobal(model,target,published.Page,published.Name);
        return result;
    }
    /// <summary>候选来源父表去重后仍收齐原字段的层位证明；目标候选自身的父表不借用本入口。</summary>
    internal static IReadOnlyList<SharedGlobalParentPath> ForTable(GenerationModel model,TableModel table,PageModel page,TableModel target)=>page.Scopes.Where(scope=>scope.Source=="parent").SelectMany(scope=>ForColumn(model,table,page,scope.Column)).Where(path=>path.Level.Target.Source.Id==target.Source.Id).DistinctBy(Identity,StringComparer.Ordinal).ToArray();

    /// <summary>同一父表的物理下拉按各自发布的路径与条件认领。</summary>
    internal static IEnumerable<SharedGlobalParentPath> PhysicalPaths(GenerationModel model,TableModel table,PageModel page,TableModel target)
    {
        if (!target.IsGlobal) return [];
        return page.Scopes.Where(scope => scope.Source == "parent" &&
                scope.Column.Source is { ControlKind: "List" } field &&
                !NonRedundantCrossParentCompilation.Managed(model,table,page,scope.Column) &&
                MultiTargetParentScope.DeclaredPhysicalParent(model.Catalog,field)?.Id == target.Source.Id)
            .SelectMany(scope => ForColumn(model,table,page,scope.Column));
    }

    /// <summary>记录入口只能复核实际共用父路径的下拉条件，依赖来源表单的条件留给关系候选及写入。</summary>
    internal static bool HasPhysicalControlConditions(GenerationModel model, TableModel table, PageModel page)
    {
        if (table.Source.IsRongyu != 0) return false;
        var logicalTargets = page.Scopes.Where(scope => scope.Source == "parent")
            .Select(scope => NonRedundantCrossParentCompilation.Find(model, table, page, scope.Column))
            .OfType<(CrossTableReadModel Read, int Index)>()
            .Select(path => path.Read.Levels[path.Index].Target)
            .Where(target => target.IsGlobal)
            .DistinctBy(target => target.Source.Id);
        return logicalTargets.Any(target => PhysicalPaths(model, table, page, target)
            .Any(path => path.ControlCondition is not null));
    }

    /// <summary>共享同伴和独立全局R0路径均在数据适配器中验证。</summary>
    private static IReadOnlyList<(CrossTableReadModel Read,bool Shared)> Prove(GenerationModel model,TableModel table,PageModel page,IReadOnlyList<CrossTableReadModel> reads)
    {
        var result=new List<(CrossTableReadModel Read,bool Shared)>();var seen=new HashSet<string>(StringComparer.Ordinal);
        var declared=model.Catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Source.Id).ToArray();
        var groups=SharedCrossTableSparseSelection.CompileAll(table.Source,declared);
        foreach(var read in reads)
        {
            if(seen.Contains(read.Source.Source.Id))continue;
            var group=groups.SingleOrDefault(candidate=>candidate.Branches.Any(branch=>branch.SourceColumnId==read.Source.Source.Id));
            var shared=group is not null;
            if(!shared&&!read.Levels.Any(level=>level.Target.IsGlobal))continue;
            var peers=group is null?[read]:group.Branches.Select(branch=>reads.SingleOrDefault(peer=>peer.Source.Source.Id==branch.SourceColumnId)??throw new InvalidOperationException("全局父范围的共享同伴读取定义缺失。")).ToArray();
            var slots=group?.Slots??CrossTableSparseSelection.Compile(table.Source,read.Source.Source.Id,declared).Slots;
            foreach(var peer in peers)
            {
                if (!CrossTableFrontendProof.KeepsStorageDefinition(model, page, peer.Source))
                    throw new NotSupportedException("全局共享父范围不能使用变动页覆盖。");

            }
            var scopes=peers.Select(peer=>new NonRedundantCrossTableScope(peer.Source.Source.Id,peer.Levels.Select(level=>new NonRedundantCrossTableTargetScope(level.Page.Source.Id,level.Page.Condition is{} condition?FixedConditionSqlPlan.Compile(condition.Syntax,condition.Types):null)).ToArray())).ToArray();_=NonRedundantReads.CompileWithCrossTables(model.Catalog,table.Source.Id,["id"],scopes,slots.Select(slot=>slot.ColumnName).ToArray());result.AddRange(peers.Select(peer=>(peer,shared)));seen.UnionWith(peers.Select(peer=>peer.Source.Source.Id));
        }
        return result;
    }
    /// <summary>比较完整实际祖先范围，不把同一目标表的不同角色合成一个父身份。</summary>
    private static string Identity(SharedGlobalParentPath path)=>JsonSerializer.Serialize(new
    {
        control = path.ControlSource?.Source.Id,
        levels = path.Read.Levels.Take(path.Index+1).Select(level=>new{target=level.Target.Source.Id,page=level.Page.Source.Id,name=level.Name.Source.Id,parent=level.Parent?.Source.Id,condition=level.Page.Source.WhereSql,key=level.AlternateKey?.Source.Id})
    });
    /// <summary>新全局父入口按原字符串ID规范解析，普通页面不增加此方法。</summary>
    internal static string KeyService(GenerationModel model,TableModel table,PageModel page)=>KeyService(page,
        page.Scopes.Where(scope=>scope.Source=="parent").SelectMany(scope=>ForColumn(model,table,page,scope.Column)).ToArray());

    /// <summary>多值页已有父计划时仍须声明实际物理下拉的附加条件。</summary>
    internal static string KeyService(PageModel page,IReadOnlyList<SharedGlobalParentPath> paths)
    {
        if (paths.Count == 0) return "";
        var declarations = paths.Where(path => path.ControlCondition is not null).DistinctBy(path => path.ControlSource!.Source.Id)
            .Select(path => $"    private static readonly FixedConditionSqlPlan {ControlName(path, page)}={FixedPageConditionCompilation.ConditionExpression(path.ControlCondition)};\n");
        return $"    /// <summary>父ID不接受前导零、符号或空白，不把客户端上下文当授权。</summary>\n    private static long SharedGlobalParentKey{page.Source.Id}(string? value){{if(!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0||value!=id.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前页面要求规范正整数parentId。\");return id;}}\n"+
            string.Concat(declarations);
    }
    /// <summary>写操作加入原事务当前读；候选来源父只读，不获取写锁或借用目标候选权限。</summary>
    internal static string Call(SharedGlobalParentPath path,PageModel page,string parentId,string locking,bool recordScope=false)
    {
        var key = $"SharedGlobalParentKey{page.Source.Id}({parentId})";
        var suffix = $"{page.Source.Id}_{path.Read.Source.Source.Id}";
        var reader = $"CrossReader{suffix}(actor,{locking},false)";
        var readPath = recordScope
            ? RequiredRecordPath(reader,path.Index,$"{key}.ToString(CultureInfo.InvariantCulture)",locking)
            : $"        await {reader}.PathAsync({path.Index},{key},cancellationToken);\n";
        return readPath + ControlCall(path,page,parentId,locking,recordScope);
    }

    /// <summary>只把实际无父记录的结果翻译为范围拒绝，数据库和配置异常照常返回。</summary>
    internal static string RequiredRecordPath(string reader,int index,string key,string locking)
    {
        var failure = BackendRenderer.ParentScopeFailure("\"跨表级联节点不存在、已删除或不在当前可读范围。\"",locking);
        return $"        if(await {reader}.TryExistingPathByKeyAsync({index},{key},cancellationToken) is null) throw {failure};\n";
    }

    /// <summary>在已验证逻辑父层后，用现有条件计划复核物理下拉。调用方沿用当前读或普通读。</summary>
    internal static string ControlCall(SharedGlobalParentPath path,PageModel page,string parentId,string locking,bool recordScope=false)
    {
        if (path.ControlCondition is null) return "";
        var key = $"SharedGlobalParentKey{page.Source.Id}({parentId})";
        var suffix = $"{page.Source.Id}_{path.Read.Source.Source.Id}";
        var name = ControlName(path, page);
        const string writeFailure = "new UnauthorizedAccessException(\"父记录不在当前下拉条件范围。\")";
        const string readFailure = "new global::Metarill.Core.Contracts.RecordParentScopeException(\"父记录不在当前下拉条件范围。\")";
        var failure = recordScope ? $"{locking} ? {writeFailure} : {readFailure}" : writeFailure;
        return $$"""
            {
                var parentKey = {{key}};
                var parentQuery = CrossScope{{suffix}}_{{path.Index}}(actor,false).Where(row=>row.Id==parentKey);
                parentQuery = {{name}}.BindAccount(actor).ApplyConstants(parentQuery,session,"{{name}}");
                if ((await ({{locking}}?parentQuery.ForUpdate():parentQuery).Limit(1).ToListAsync(row=>row.Id,cancellationToken)).Count != 1)
                    throw {{failure}};
            }
        """ + "\n";
    }

    private static string ControlName(SharedGlobalParentPath path,PageModel page) =>
        $"SharedGlobalParentCondition{page.Source.Id}_{path.ControlSource!.Source.Id}";
}
