using System.Data.Common;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Compatibility;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Metarill.Api.Controllers;

/// <summary>原复制表的表单、菜单单选和直调入口共用平台管理员业务。</summary>
[ApiController, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LegacyCopyTableController(CompatibilityButtonBusiness buttons, ConfigurationActionsBusiness actions) : ControllerBase
{
    [HttpPost("/api" + PlatformTableCopy.LegacyRoute), RequestSizeLimit(16384)]
    public Task<R<object>> Copy([FromBody] JsonElement form, CancellationToken token) =>
        ExecuteAsync(HttpContext, buttons, form, token);

    internal static async Task<R<object>> ExecuteAsync(HttpContext context, CompatibilityButtonBusiness buttons,
        JsonElement? form, CancellationToken token)
    {
        AgentRequestAuthentication.RequireWeb(context);
        if (form is not { ValueKind: JsonValueKind.Object } entity)
            throw new ArgumentException("请选择源项目、源表、目标项目和目标菜单。");
        string Required(string field)
        {
            var values = entity.EnumerateObject().Where(item => item.NameEquals(field)).Take(2).ToArray();
            if (values.Length != 1 || values[0].Value.ValueKind != JsonValueKind.String)
                throw new ArgumentException("复制表缺少明确的选择标识。");
            return CompatibilityButtonPolicy.RequireId(values[0].Value.GetString()!);
        }
        var request = new ConfigurationCopyTableRequest(Required("fromYzProjectId"), Required("fromConfigTableId"),
            Required("toYzProjectId"), Required("toConfigFirstMenuId"));
        try
        {
            await buttons.CopyTableAsync(request, token);
            return R<object>.Success();
        }
        catch (Exception error) when (!token.IsCancellationRequested && DatabaseSession.WasRolledBackBeforeCommit(error) &&
            (error is DbException or RecordWriteRejectedException { Operation: RecordMutationOperation.Create }))
        {
            // 确认提交前已回滚才提示重试，避免把未确认的复制结果当成失败重做。
            context.RequestServices.GetRequiredService<ILogger<LegacyCopyTableController>>()
                .LogError(error, "复制表写入失败，追踪标识 {TraceId}", context.TraceIdentifier);
            return R<object>.Error("复制表失败，请稍后重试");
        }
    }

    [HttpPost("/api/admin/auto/copy_table/" + PlatformTableCopy.PageId + "/findNameIdFromYzProject" + PlatformTableCopy.FromProjectFieldId)]
    [HttpPost("/api/admin/auto/copy_table/" + PlatformTableCopy.PageId + "/findNameIdToYzProject" + PlatformTableCopy.ToProjectFieldId)]
    public Task<R<IReadOnlyList<ConfigurationTableCopyOption>>> Projects(CancellationToken token) => Options("projects", null, token);

    [HttpPost("/api/admin/custom/copy_table/menu_project_options")]
    public Task<R<IReadOnlyList<ConfigurationTableCopyOption>>> MenuProjects([FromBody] PageRequest request, CancellationToken token) =>
        Options("project", request.ParentId, token);

    [HttpPost("/api/admin/custom/copy_table/menu_admin_options")]
    public Task<R<IReadOnlyList<ConfigurationTableCopyOption>>> MenuAdmins([FromBody] PageRequest request, CancellationToken token) =>
        Options("admins", request.ParentId, token);

    [HttpPost("/api/admin/auto/copy_table/" + PlatformTableCopy.PageId + "/findNameIdFromConfigTable" + PlatformTableCopy.FromTableFieldId)]
    public Task<R<IReadOnlyList<ConfigurationTableCopyOption>>> Tables([FromBody] PageRequest request, CancellationToken token)
    {
        var project = request.FormParameters is { ValueKind: JsonValueKind.Object } form &&
            form.TryGetProperty("copyTable", out var values) && values.ValueKind == JsonValueKind.Object
            ? Filter(values, "fromYzProjectId") : null;
        return Options("tables", project, token);
    }

    /// <summary>原菜单弹层按表单目标项目和有效后台读取分页，客户端的筛选只可缩小此范围。</summary>
    [HttpPost("/api/admin/custom/copy_table/menu_options")]
    public async Task<R<PageResult<ConfigurationTableCopyOption>>> Menus([FromBody] PageRequest request, CancellationToken token)
    {
        var options = (await Options("menus", request.ParentId, token)).Data!;
        var name = request.Filters.TryGetValue("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
            ? nameValue.GetString() : null;
        var project = request.Filters.TryGetValue("yzProjectId", out var projectValue) && projectValue.ValueKind == JsonValueKind.String
            ? projectValue.GetString() : null;
        var admin = request.Filters.TryGetValue("yzAdminTypeId", out var adminValue) && adminValue.ValueKind == JsonValueKind.String
            ? adminValue.GetString() : null;
        var selected = options.Where(row => (string.IsNullOrEmpty(name) || row.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(project) || row.YzProjectId == project)
            && (string.IsNullOrEmpty(admin) || row.YzAdminTypeId == admin)).ToArray();
        var page = Math.Clamp(request.PageNo, PageRequest.MinimumPageNo, PageRequest.SelectionMaximumPageNo);
        var size = Math.Clamp(request.PageSize, 1, PageRequest.MaximumPageSize);
        return R<PageResult<ConfigurationTableCopyOption>>.Success(new(selected.Skip((page - 1) * size).Take(size).ToArray(),
            selected.Length, (selected.Length + size - 1) / size, page, size));
    }

    private async Task<R<IReadOnlyList<ConfigurationTableCopyOption>>> Options(string kind, string? project, CancellationToken token)
    {
        AgentRequestAuthentication.RequireWeb(HttpContext);
        return R<IReadOnlyList<ConfigurationTableCopyOption>>.Success(await actions.CopyTableOptionsAsync(kind, project, token));
    }

    private static string? Filter(JsonElement value, string key) =>
        value.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;
}
