using System.Text;
using System.Text.Json;

namespace Metarill.Generation;

/// <summary>保持原级联两个POST地址，只生成固定目标、参数化查询及最小三列投影。</summary>
internal static class CascadeTreeReadRenderer
{
    /// <summary>配置文本只能作为转义后的C#字面量进入生成物。</summary>
    private static string Literal(string text)=>JsonSerializer.Serialize(text);
    /// <summary>按来源页和字段稳定ID生成原接口地址。</summary>
    internal static string Controller(GenerationModel model,TableModel table,PageModel page)
    {
        var result=new StringBuilder();
        foreach(var plan in CascadeTreeReadCompilation.ForPage(model,table,page))
        {
            var suffix=page.Source.Id+"_"+plan.Source.Source.Id;
            result.AppendLine("    /// <summary>原自关联树候选协议，来源与固定目标页均需list权限。</summary>")
                .AppendLine($"    [HttpPost(\"cascadeTreeOptions{plan.Source.Source.Id}\")]")
                .AppendLine($"    public async Task<R<IReadOnlyList<Metarill.Core.Cascades.CascadeTreeOption>>> CascadeOptions{plan.Source.Source.Id}([FromBody] CascadeTreeOptionsRequest request,CancellationToken cancellationToken) => R<IReadOnlyList<Metarill.Core.Cascades.CascadeTreeOption>>.Success(await service.CascadeOptions{suffix}Async(request,Actor(\"list\"),cancellationToken));")
                .AppendLine("    /// <summary>原路径回读协议，断链、越权和循环整体拒绝。</summary>")
                .AppendLine($"    [HttpPost(\"cascadeTreePath{plan.Source.Source.Id}\")]")
                .AppendLine($"    public async Task<R<Metarill.Core.Cascades.CascadeTreePath>> CascadePath{plan.Source.Source.Id}([FromBody] CascadeTreePathRequest request,CancellationToken cancellationToken) => R<Metarill.Core.Cascades.CascadeTreePath>.Success(await service.CascadePath{suffix}Async(request,Actor(\"list\"),cancellationToken));");
        }
        return result.Append(CrossTableReadRenderer.Controller(model,table,page)).ToString();
    }
    /// <summary>节点键和名称可用同一列，生成投影只初始化一次，文本树另需实际行主键作游标。</summary>
    internal static string NodeProjection(CascadeTreeReadModel plan, bool includeRowId = false)
    {
        var properties = new[] { plan.Key.Property, plan.Name.Property, plan.Parent.Property };
        var fields = (includeRowId ? properties.Prepend("Id") : properties)
            .Distinct(StringComparer.Ordinal).Select(property => $"{property}=row.{property}");
        return $"row=>new {plan.Target.EntityType}{{{string.Join(",", fields)}}}";
    }

    /// <summary>编译固定范围与最小投影，完整候选和分批子层标记使用同一读快照。</summary>
    internal static string Service(GenerationModel model,TableModel table,PageModel page)
    {
        var result=new StringBuilder();
        foreach(var plan in CascadeTreeReadCompilation.ForService(model,table,page))
        {
            var suffix=page.Source.Id+"_"+plan.Source.Source.Id;var target=plan.Target;var parent=plan.Parent;var name=plan.Name;var sameRow=target.Source.Id==table.Source.Id;
            string NodeParent(string expression)=>parent.Type=="string?"?expression:expression+"?.ToString(CultureInfo.InvariantCulture)";
            var key=plan.Key.Property;
            var nodeId=plan.Key.IsId?"row.Id":$"row.{key}!.Value";
            var projection=NodeProjection(plan);
            var label=MultiSelectExcelRenderer.LabelText(name,"row."+name.Property);
            var ordering=string.Join("",plan.Order.Select(item=>$".{(item.Descending?"OrderByDescending":"OrderBy")}(row=>row.{item.Column.Property})"));
            var scope=$"CascadeScope{suffix}(actor,requireSourceList,requireTargetList)";
            var lookup=plan.Int32Key?$"var query={scope};if(id>int.MaxValue)return null;query=query.Where(row=>row.{key}==(int)id);":
                $"var query={scope}.Where(row=>row.{key}==id);";
            if(!plan.ScopedCondition)result.Append(FixedPageConditionCompilation.Declaration(plan.TargetPage,"CascadeCondition"+suffix));
            result.AppendLine("    /// <summary>固定候选范围使用真实身份，普通调用与路径每一跳共用权限和SQL条件。</summary>")
                .AppendLine($"    private ISelect<{target.EntityType}> CascadeScope{suffix}(RuntimeActor actor,bool requireSourceList=true,bool requireTargetList=true{(sameRow?",bool structureOnly=false":"")})")
                .AppendLine("    {").AppendLine("        ValidateActor(actor);")
                .AppendLine($"        if(relationAuthorization is null || relationAuthorization.RequireActor()!=actor)throw new UnauthorizedAccessException(\"级联读取要求当前真实授权身份。\"); if(requireSourceList)relationAuthorization.RequirePagePermission({Literal(page.Source.Id)},\"list\");if(requireTargetList)relationAuthorization.RequirePagePermission({Literal(plan.TargetPage.Source.Id)},\"list\");")
                .AppendLine($"        var query=session.Select<{target.EntityType}>();");
            if(FixedPageQueryCompilation.SoftDeleteColumn(target) is{} deleted)result.AppendLine($"        query=query.Where(row=>row.{deleted.Property}==null);");
            var scopes=plan.TargetPage.Scopes.ToList();var project=target.Columns.SingleOrDefault(column=>column.Source.ColumnName=="yz_project_id");
            if(!target.IsGlobal&&project is not null&&!scopes.Any(scope=>scope.Column.Source.Id==project.Source.Id))scopes.Add((project,"project"));
            foreach(var (column,_) in scopes)result.AppendLine($"        query=query.Where(row=>row.{column.Property}=={(column.Type=="string?"?"actor.ProjectId":"long.Parse(actor.ProjectId,CultureInfo.InvariantCulture)")});");
            if(sameRow&&plan.TargetPage.Condition is not null)result.AppendLine("        if(!structureOnly)");
            if(plan.ScopedCondition)
                result.AppendLine($"        query=NonRedundantCrossTableScopeSql.ApplyCandidate(query,session,DerivedCascadePlan{suffix}.BindAccount(actor),{Literal("cascade_"+suffix)},actor.ProjectId);");
            else result.Append(FixedPageConditionCompilation.Apply(plan.TargetPage,"CascadeCondition"+suffix,"cascade_"+suffix));
            result.AppendLine("        return query;").AppendLine("    }");
            if(sameRow&&!plan.TextKey)result.Append(CascadeTreeTopologyRenderer.Service(table,page,plan));
            if(plan.UsesFixedRead)
            {
                if(sameRow&&plan.TextKey)result.Append(TextCascadeTreeRenderer.Topology(page,plan));
                result.Append(DerivedCascadeNamesRenderer.Reader(model,table,page,plan));
            }
            else if(plan.TextKey)result.Append(TextCascadeTreeRenderer.Service(table,page,plan));
            else
            result.AppendLine("    /// <summary>只投影树结构必需三列，候选有界且不加载整表。</summary>")
                .AppendLine($"    private Metarill.Core.Cascades.SelfTreeReader CascadeReader{suffix}(RuntimeActor actor,bool locking=false,bool requireSourceList=true,bool requireTargetList=true) => new(")
                .AppendLine($"        async (id,ct)=>{{{lookup}if(locking)query=query.ForUpdate();var row=await query.FirstAsync({projection},ct);return row is null?null:new Metarill.Core.Cascades.CascadeTreeNode({nodeId},{label},{NodeParent("row."+parent.Property)});}},")
                .AppendLine($"        async (parentId,_,ct)=>{{var query=CascadeScope{suffix}(actor);var parentKey={plan.BindNumericParent("parentId")};query=parentId is null?query.Where(row=>row.{parent.Property}==null{(parent.Type=="string?"?$"||row.{parent.Property}==\"\"":"")}):query.Where(row=>row.{parent.Property}==parentKey);var rows=await query{ordering}.ToListAsync({projection},ct);return rows.Select(row=>new Metarill.Core.Cascades.CascadeTreeNode({nodeId},{label},{NodeParent("row."+parent.Property)})).ToArray();}},")
                .AppendLine($"        async (ids,ct)=>{{{NumericParentProbe(plan,suffix)}}},")
                .AppendLine($"        {Literal(plan.Joiner)});");
            result
                .AppendLine("    /// <summary>同一读取事务内回读根链及候选，保留原组件请求合同。</summary>")
                .AppendLine($"    public Task<IReadOnlyList<Metarill.Core.Cascades.CascadeTreeOption>> CascadeOptions{suffix}Async(CascadeTreeOptionsRequest request,RuntimeActor actor,CancellationToken cancellationToken)=>{GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync(async()=>{{var parent=request.Parse{(plan.TextKey?"Text":"")}Parent();_=CascadeScope{suffix}(actor);return await CascadeReader{suffix}(actor).OptionsAsync(parent,cancellationToken);}},cancellationToken);")
                .AppendLine("    /// <summary>空路径也执行来源和目标权限检查。</summary>")
                .AppendLine($"    public Task<Metarill.Core.Cascades.CascadeTreePath> CascadePath{suffix}Async(CascadeTreePathRequest request,RuntimeActor actor,CancellationToken cancellationToken)=>session.InTransactionAsync(async()=>")
                .AppendLine("    {")
                .AppendLine($"        var leaf=request.Parse{(plan.TextKey?"Text":"")}Leaf();")
                .AppendLine($"        _=CascadeScope{suffix}(actor);")
                .AppendLine($"        var path=await CascadeReader{suffix}(actor).PathAsync(leaf,cancellationToken);")
                .AppendLine("        // 只在原路径接口将缺失名称转为空文本，内部缓存继续使用真实列值。")
                .AppendLine("        return path with { Path=path.Path.Select(node=>node.Name is null ? node with { Name=string.Empty } : node).ToArray() };")
                .AppendLine("    },cancellationToken);");
        }
        return result.Append(CrossTableReadRenderer.Service(model,table,page)).ToString();
    }

    /// <summary>物理和派生名称候选均在实际父列探测下一层，返回原 64 位图接口集合。</summary>
    internal static string NumericParentProbe(CascadeTreeReadModel plan,string suffix)
    {
        var parent=plan.Parent;
        var predicate=parent.Type=="string?"?$"keys.Contains(row.{parent.Property}!)":
            $"row.{parent.Property}!=null&&keys.Contains(row.{parent.Property}.Value)";
        var value=parent.Type switch
        {
            "string?" => "text=>long.Parse(text!,CultureInfo.InvariantCulture)",
            "int?" => "value=>(long)value!.Value",
            _ => "value=>value!.Value"
        };
        return $"var keys={plan.BindNumericParents("ids")};var rows=await CascadeScope{suffix}(actor).Where(row=>{predicate}).Distinct().ToListAsync(row=>row.{parent.Property},ct);return rows.Select({value}).ToHashSet();";
    }
}
