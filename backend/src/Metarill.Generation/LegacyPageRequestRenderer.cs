using System.Text.Json;

namespace Metarill.Generation;

/// <summary>仅 HTTP 原页面完整回传经过固定白名单，内部 DTO 与 Service 不放宽。</summary>
internal static class LegacyPageRequestRenderer
{
    /// <summary>仅发布期证明为文本业务键的父字段按原字节校验。</summary>
    private static string[] TextParentFields(GenerationModel model,TableModel table,PageModel page) =>
        page.Scopes.Where(scope=>scope.Source=="parent"&&
            CrossTableReadCompilation.IsTextParent(model,table,page,scope.Column))
            .Select(scope=>scope.Column.JsonName).ToArray();

    /// <summary>只有控制器会恢复原始查询值的页面，才向 Agent 声明支持原始文本父键。</summary>
    internal static bool PreservesTextParentKey(GenerationModel model, TableModel table, PageModel page) =>
        TextParentFields(model, table, page).Length != 0;

    /// <summary>ASP.NET Core 会把纯空格查询值绑定为 null，文本父键保留原查询值交由原范围校验。</summary>
    internal static string TextParentFallback(GenerationModel model,TableModel table,PageModel page) =>
        PreservesTextParentKey(model, table, page) ? "        parentId ??= HttpContext?.Request.Query[\"parentId\"].FirstOrDefault();\n" : "";

    /// <summary>把本页可写、可回显与父范围编译为常量，不从请求接收字段定义。</summary>
    internal static string Controller(GenerationModel model, TableModel table, PageModel page)
    {
        string Array(IEnumerable<string> fields) => "[" + string.Join(", ", fields.Distinct(StringComparer.Ordinal).Select(value => JsonSerializer.Serialize(value))) + "]";
        var echo = page.Readable.Select(column => column.JsonName).Concat(FixedOptionCatalogCompilation.ForPage(model, page).Where(item => page.Readable.Contains(item.Source)).Select(item => item.JsonName)).Concat(page.Readable.Where(column => column.Source.ControlKind is "ConstList" or "ConstDownList").Select(column => column.JsonName + "Show"));
        if(NonRedundantReadCompilation.Requires(model,table))echo=echo.Concat(NonRedundantReadCompilation.ForPage(model,table,page).Outputs.Select(output=>output.JsonName));
        if (FixedRoleCheckboxCompilation.ForPage(model,table,page) is not null) echo = echo.Append(FixedRoleCheckboxModel.Alias);
        if (FixedRoleAdminNameCompilation.ForPage(model,table,page) is not null) echo = echo.Append(FixedRoleAdminNameModel.Alias);
        if (CustomPageMenuDisplayRenderer.Applies(table,page)) echo = echo.Append(CustomPageMenuDisplayRenderer.Alias);
        if (CustomButtonPageDisplayRenderer.Applies(table,page)) echo = echo.Append(CustomButtonPageDisplayRenderer.Alias);
        echo=echo.Concat(CascadeTreeViewRenderer.ForPage(model,table,page).Where(plan=>page.Readable.Any(column=>column.Source.Id==plan.Source.Source.Id)).Select(plan=>plan.Source.JsonName+"DisplayText"));
        echo=echo.Concat(MultiNameStorageCompilation.ImplicitNames(model,table,page).Select(name=>name.JsonName));
        echo=echo.Concat(CascadeTreeViewRenderer.ImplicitNames(model,table,page).Select(name=>name.JsonName));
        echo=echo.Concat(CrossTableDisplayRenderer.ForPage(model,table,page).Select(plan=>plan.Read.Source.JsonName+"DisplayText"));
        var project = table.Columns.SingleOrDefault(column => column.Source.ColumnName == "yz_project_id");
        var textParents=TextParentFields(model,table,page);
        var textArgument=textParents.Length==0?"":", "+Array(textParents);
        return $$"""
    private static readonly LegacyPageWriteContract LegacyWrite = new({{Array(ManagerCredentialCompilation.Writable(table,page).Select(column => column.JsonName))}}, {{Array(echo)}}, {{Array(page.Scopes.Where(scope => scope.Source == "parent").Select(scope => scope.Column.JsonName))}}, {{(project is null ? "null" : JsonSerializer.Serialize(project.JsonName))}}{{textArgument}});
    /// <summary>先核验真实身份，再剥离只读回显；使用宿主原 JSON 设置保留日期、ID 与 Optional 语义。</summary>
    private T LegacyRequest<T>(System.Text.Json.JsonElement entity, LegacyPageWriteOperation operation, RuntimeActor actor, string? parentId)
    {
        {{(ManagerCredentialCompilation.IsOriginal(table,page) ? "entity = ManagerCredentialValue.NormalizeLegacy(entity, operation);\n        " : "")}}var payload = LegacyWrite.Normalize(entity, operation, actor.ProjectId, parentId);
        var options = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>(HttpContext.RequestServices).Value.JsonSerializerOptions;
        return System.Text.Json.JsonSerializer.Deserialize<T>(payload, options) ?? throw new ArgumentException("请求不能为空。");
    }

""";
    }

    /// <summary>旧路由和响应不变，只在 HTTP 边界转成既有严格请求类型。</summary>
    internal static string Mutation(PageModel page, string method, string textParentFallback, IEnumerable<string>? serverSuppliedFields = null)
    {
        var create = method == "Add";
        var delete = method == "Delete";
        var permission = create ? "create" : delete ? "delete" : "update";
        var operation = create ? "Create" : delete ? "Delete" : "Update";
        var request = page.Name + (create ? "CreateRequest" : delete ? "RecordRequest" : "UpdateRequest");
        var result = delete ? "string" : page.Name + "Vo";
        var call = delete
            ? $"        return await service.Delete{page.Source.Id}Async(request.Id, parentId, actor, cancellationToken) ? R<string>.Success(\"删除成功\") : R<string>.Error(\"删除失败\");"
            : WriteReply(result, $"service.{(create ? "Create" : "Update")}{page.Source.Id}Async(request, parentId, actor, cancellationToken)");
        var supplied = string.Join(", ", (serverSuppliedFields ?? []).Distinct(StringComparer.Ordinal)
            .Select(field => JsonSerializer.Serialize(field)));
        var scope = supplied.Length == 0 ? "" : ", ServerSuppliedFields = new string[] { " + supplied + " }";
        return $$"""
    [LegacyPageWriteRequest(typeof({{request}}){{scope}})]
    public async Task<R<{{result}}>> {{method}}([FromBody] System.Text.Json.JsonElement entity, [FromQuery] string? parentId, CancellationToken cancellationToken)
    {
        var actor = Actor("{{permission}}");
{{textParentFallback}}        var request = LegacyRequest<{{request}}>(entity, LegacyPageWriteOperation.{{operation}}, actor, parentId);
{{call}}
    }

""";
    }

    /// <summary>只在原页面入口还原标准写入失败提示，导入和其他调用方继续处理原执行失败。</summary>
    internal static string WriteReply(string result, string serviceCall) => $$"""
        try
        {
            return R<{{result}}>.Success(await {{serviceCall}});
        }
        catch (RecordWriteRejectedException error)
        {
            return R<{{result}}>.Error(error.Message);
        }
""";
}
