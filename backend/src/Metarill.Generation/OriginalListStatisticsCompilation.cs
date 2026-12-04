using System.Text;
using System.Text.Json;

namespace Metarill.Generation;

internal sealed record ListStatistic(ColumnModel Column,int Kind,string SqlValue);

/// <summary>将原列表统计声明编译为固定强类型查询，不在运行时解释字段或拉取全部实体。</summary>
internal static class OriginalListStatisticsCompilation
{
    /// <summary>只消费页面实际列表字段及其原sumKind，隐藏字段不因统计额外读出。</summary>
    internal static IReadOnlyList<ListStatistic>? ForPage(GenerationModel model,TableModel table,PageModel page)
    {
        if(!Enabled(page))return null;
        var result=new List<ListStatistic>();
        foreach(var column in page.ListColumns)
        {
            var field=model.Catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==column.Source.Id);
            var kind=field.Extra.TryGetValue("sumKind",out var value)&&int.TryParse(value.ToString(),out var parsed)?parsed:0;
            if(kind is not (1 or 2 or 3))continue;
            var type=column.Type.TrimEnd('?');
            if(!table.Columns.Any(item=>item.Source.Id==column.Source.Id)||column.IsManagedMultiNames||column.Source.IsVirtualColumn!=0||
                type is not ("decimal" or "int" or "long" or "double"))
                throw new InvalidOperationException("列表统计字段必须是已支持的固定数值读取："+column.Source.ColumnName);
            // 启用翻转复用已有SQL显示表达式，不能把DTO显示值与物理值按不同口径统计。
            result.Add(new(column,kind,ManagerCredentialCompilation.Order(table,page,column)));
        }
        return result;
    }

    /// <summary>MySQL 列表记录、总数和实际配置的统计共用同一视图；已有级联或父范围继续使用原快照。</summary>
    internal static bool Snapshot(GenerationModel model,TableModel table,PageModel page)=>
        CascadeTreeQueryCompilation.Snapshot(model,table,page)||
        Enabled(page)&&(BackendRenderer.HasPublishedPhysicalReadParent(model,table,page)||
            model.Catalog.DatabaseProvider=="mysql"&&ForPage(model,table,page) is {Count:>0});

    /// <summary>控制器经生成服务使用业务库会话，分页和聚合的内层读取加入同一快照。</summary>
    internal static string SnapshotService(GenerationModel model,TableModel table,PageModel page)=>Snapshot(model,table,page)?$$"""
    /// <summary>用当前生成项目的业务数据库会话读取分页和页脚。</summary>
    internal Task<T> InPageReadSnapshot{{page.Source.Id}}Async<T>(RuntimeActor actor,Func<Task<T>> read,CancellationToken cancellationToken)
    {
        ValidateActor(actor);
        return session.InReadSnapshotAsync(read,cancellationToken);
    }

""":"";

    /// <summary>统计总量使用未分页的同一固定筛选和身份范围；本页统计只折叠已返回的VO。</summary>
    internal static string Service(GenerationModel model,TableModel table,PageModel page)
    {
        if(NonRedundantReadCompilation.Requires(model,table))return BackendRenderer.NonRedundantStatistics(model,table,page);
        var definitions=ForPage(model,table,page);if(definitions is null)return "";
        var suffix=page.Source.Id;
        var checkParent=definitions.Count>0&&(SelectionPageRenderer.HasParentScope(page)||
            BackendRenderer.HasPublishedPhysicalReadParent(model,table,page));
        var snapshot=checkParent||CascadeTreeQueryCompilation.Snapshot(model,table,page);
        var source=new StringBuilder().AppendLine("    /// <summary>沿原列表统计口径复用页范围和筛选，聚合不继承分页或排序。</summary>")
            .AppendLine($"    internal {(snapshot?"Task":"async Task")}<Dictionary<string,object?>> Statistics{suffix}Async(PageRequest request,RuntimeActor actor,PageResult<{page.Name}Vo> page,CancellationToken cancellationToken){(snapshot?$" => {GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync<Dictionary<string,object?>>(async () =>":"")}")
            .AppendLine("    {").AppendLine("        var statistics=new Dictionary<string,object?>(StringComparer.Ordinal);");
        if(checkParent)source.AppendLine("        "+BackendRenderer.RedundantReadParentCheck(page,true,"request.ParentId"));
        if(definitions.Count==0)source.AppendLine("        await Task.CompletedTask;");
        foreach(var definition in definitions)
        {
            var column=definition.Column;var key=JsonSerializer.Serialize(column.JsonName);
            var local="stat"+column.Property;
            if(definition.Kind==1)
            {
                if(column.Type.TrimEnd('?')=="double")
                {
                    // MySQL原生double SUM溢出可能静默返回零，必须沿固定列使用有界整数分桶。
                    source.AppendLine($"        var {local}Total=await global::Metarill.Data.Queries.FloatingStatistics.SumAsync(session,{(CascadeTreeQueryCompilation.Async(page)?CascadeTreeQueryCompilation.Call(page):$"Query{suffix}(request,actor)")},{JsonSerializer.Serialize(column.Source.ColumnName)},cancellationToken);")
                        .AppendLine($"        statistics[{key}]=new{{currentPage=LegacyStatisticsMath.SumDouble(page.Records.Select(row=>(double?)row.{column.Property})),total=LegacyStatisticsMath.DoubleSumResult({local}Total)??0d}};");
                    continue;
                }
                var current=column.Type.EndsWith('?')?"(decimal)(row."+column.Property+" ?? 0)":"(decimal)row."+column.Property;
                source.AppendLine($"        var {local}Total=await {(CascadeTreeQueryCompilation.Async(page)?CascadeTreeQueryCompilation.Call(page):$"Query{suffix}(request,actor)")}.SumAsync(entity=>{definition.SqlValue},cancellationToken);")
                    .AppendLine($"        statistics[{key}]=new{{currentPage=page.Records.Sum(row=>{current}),total={local}Total}};");
            }
            else
            {
                var physical="("+definition.SqlValue+") == 2";
                var display="row."+column.Property+" == 2";
                source.AppendLine($"        var {local}=new Dictionary<string,object?>();")
                    .AppendLine($"        if(page.Records.Count>0){local}[\"currentPage\"]=LegacyStatisticsMath.Percentage(page.Records.LongCount(row=>{display}),page.Records.Count);")
                    .AppendLine("        if(page.Total>0)").AppendLine("        {")
                    .AppendLine($"            var matches=await {(CascadeTreeQueryCompilation.Async(page)?CascadeTreeQueryCompilation.Call(page):$"Query{suffix}(request,actor)")}.Where(entity=>{physical}).CountAsync(cancellationToken);")
                    .AppendLine($"            {local}[\"total\"]=LegacyStatisticsMath.Percentage(matches,page.Total);")
                    .AppendLine("        }").AppendLine($"        statistics[{key}]={local};");
            }
        }
        return source.AppendLine("        return statistics;").AppendLine(snapshot?"    }, cancellationToken);":"    }").ToString();
    }

    /// <summary>原分页仍返回 R 和 PageResult，附加的统计及精确选择标签均从当前授权页生成。</summary>
    internal static string Controller(PageModel page,bool snapshot=false,IReadOnlyList<ColumnModel>? selectionLabels=null)
    {
        var suffix=page.Source.Id;
        var prepare=BackendRenderer.UsesBeforePageQuery(page)?$"        request=service.PreparePageQuery{suffix}(request,actor);\n":"";
        var pageMethod=BackendRenderer.PageQueryMethod(page);
        var hasStatistics=Enabled(page);
        var statistics=hasStatistics?$"        response.Map[\"statistics\"]=await service.Statistics{suffix}Async(request,actor,page,cancellationToken);":"";
        var labels=selectionLabels is {Count:>0}?"        response.Map[\"selectionLabels\"]=SelectionLabels(page.Records);":"";
        var labelMethod=selectionLabels is {Count:>0}?SelectionLabels(page,selectionLabels):"";
        if(snapshot)return $$"""
    /// <summary>原分页与统计共享生成项目业务库的读取快照，授权先于读取。</summary>
    public {{(hasStatistics?"async ":"")}}Task<R<PageResult<{{page.Name}}Vo>>> Page([FromBody] PageRequest request,CancellationToken cancellationToken)
    {
        var actor=Actor("list");
{{prepare}}        return {{(hasStatistics?"await ":"")}}service.InPageReadSnapshot{{suffix}}Async(actor,async()=>
        {
            var page=await service.{{pageMethod}}(request,actor,cancellationToken);var response=R<PageResult<{{page.Name}}Vo>>.Success(page);
{{(statistics.Length>0?"    "+statistics:"")}}
{{(labels.Length>0?"    "+labels+"\n":"")}}            return response;
        },cancellationToken);
    }

"""+labelMethod;
        if(statistics.Length==0&&labels.Length==0)return $"    public async Task<R<PageResult<{page.Name}Vo>>> Page([FromBody] PageRequest request, CancellationToken cancellationToken) => R<PageResult<{page.Name}Vo>>.Success(await service.Page{suffix}Async(request, Actor(\"list\"), cancellationToken));\n";
        return $$"""
    public async Task<R<PageResult<{{page.Name}}Vo>>> Page([FromBody] PageRequest request,CancellationToken cancellationToken)
    {
        var actor=Actor("list");{{(prepare.Length==0?"":"\n"+prepare+"        ")}}var page=await service.{{pageMethod}}(request,actor,cancellationToken);
        var response=R<PageResult<{{page.Name}}Vo>>.Success(page);
{{statistics}}
{{(labels.Length>0?labels+"\n":"")}}        return response;
    }

"""+labelMethod;
    }

    /// <summary>沿用原标量名称格式，从已经授权的记录生成精确文本，不增查字典或改变行类型。</summary>
    private static string SelectionLabels(PageModel page,IReadOnlyList<ColumnModel> labels)
    {
        var fields=string.Join(",\n",labels.Select(column=>"            ["+JsonSerializer.Serialize(column.JsonName)+"] = "+
            MultiSelectExcelRenderer.LabelText(column,"row."+column.Property)));
        return $$"""
    /// <summary>只返回本页候选已发布的精确显示文本。</summary>
    private static Dictionary<string,Dictionary<string,string?>> SelectionLabels(IReadOnlyList<{{page.Name}}Vo> records) =>
        records.ToDictionary(row=>row.Id.ToString(global::System.Globalization.CultureInfo.InvariantCulture),row=>new Dictionary<string,string?>
        {
{{fields}}
        });

""";
    }
    /// <summary>与原前端isSum开关一致，未启用页面不增加查询或响应字段。</summary>
    private static bool Enabled(PageModel page)=>GenerationModel.Enabled(page.Source.Extra,"isSum");
}
