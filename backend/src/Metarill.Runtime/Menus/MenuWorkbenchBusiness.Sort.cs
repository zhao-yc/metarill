using System.Globalization;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Menus;

public sealed record MenuSortRow(string Id, string Name, string? ParentName, int? SortNo);
public sealed record MenuSortChange(string? Id, [property: JsonRequired] int? PreviousSortNo, string? SortNo);
public sealed record MenuSortEntry(string Type, string Path, bool RefreshChildrenOnReturn);
public sealed record MenuSortResult(string ProjectId, string AdminTypeId);

public sealed partial class MenuWorkbenchBusiness
{
    private static readonly string[] SortColumns = ["id", "yz_admin_type_id", "parent_menu_id", "name", "kind", "sort_no"];

    /// <summary>原入口只用一级菜单标识，工作台还传入已选项目与后台以保持当前编辑范围。</summary>
    public async Task<MenuSortEntry> OpenMenuSortAsync(string id, string? projectId, string? adminTypeId, CancellationToken token)
    {
        var (project, admin) = AuthorizeMenuSort(projectId, adminTypeId);
        var rootId = ParseMenuId(id);
        var branch = await ReadMenuSortAsync(project, admin, rootId, false, token);
        var scope = projectId is null ? "" : $"&project_id={FormatId(project)}&admin_type_id={FormatId(branch.AdminTypeId)}";
        return new("path", $"/pages/custom/config_columns_sort?first_menu_id={FormatId(rootId)}{scope}", true);
    }

    /// <summary>沿用原页面的组内全量清单，显示子目录名称和真实可空排序号。</summary>
    public async Task<IReadOnlyList<MenuSortRow>> ListMenuSortAsync(string id, string? projectId, string? adminTypeId, CancellationToken token)
    {
        var (project, admin) = AuthorizeMenuSort(projectId, adminTypeId);
        var branch = await ReadMenuSortAsync(project, admin, ParseMenuId(id), false, token);
        return branch.Rows;
    }

    /// <summary>与现有菜单写入共用项目串行锁。所有旧值均须匹配，同一事务只更新排序及审计列。</summary>
    public Task<MenuSortResult> SaveMenuSortAsync(string id, string? projectId, string? adminTypeId,
        IReadOnlyList<MenuSortChange?> changes, CancellationToken token)
    {
        var (project, admin) = AuthorizeMenuSort(projectId, adminTypeId);
        var account = authorization.RequireActor().AccountId;
        var root = ParseMenuId(id);
        if (changes.Count > 5000) throw new BusinessRuleException("菜单排序数量超过上限。");
        var edits = new Dictionary<string, (int? Previous, int Next)>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (string.IsNullOrWhiteSpace(change?.Id)) throw new BusinessRuleException("提交的菜单标识缺失或重复");
            var key = FormatId(ParseMenuId(change.Id));
            if (!int.TryParse(change.SortNo, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var sort))
                throw new BusinessRuleException("排序号须为有效整数");
            if (!edits.TryAdd(key, (change.PreviousSortNo, sort)))
                throw new BusinessRuleException("提交的菜单标识缺失或重复");
        }

        return WithMenuProjectGateAsync(FormatId(project), () => store.Session.InTransactionAsync(async () =>
        {
            await LockMenuProjectAsync(project, token);
            var branch = await ReadMenuSortAsync(project, admin, root, true, token);
            var current = branch.Rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
            foreach (var (key, edit) in edits)
                if (!current.TryGetValue(key, out var row) || row.SortNo != edit.Previous)
                    throw new BusinessRuleException("菜单或排序号已变化，请重新打开菜单排序");

            var now = BusinessCalendar.Now;
            foreach (var (key, edit) in edits.Where(pair => pair.Value.Previous != pair.Value.Next))
                if (await store.UpdateAsync("config_menu", ParseMenuId(key), new Dictionary<string, object?>
                    { ["sort_no"] = edit.Next, ["update_time"] = now, ["update_manager_id"] = account }, token) != 1)
                    throw new BusinessRuleException("保存菜单排序失败，请重试");
            return new MenuSortResult(FormatId(project), FormatId(branch.AdminTypeId));
        }, token), token);
    }

    /// <summary>旧入口沿用已认证项目，工作台显式范围仅供 Web 平台管理员使用。</summary>
    private (long Project, long? Admin) AuthorizeMenuSort(string? projectId, string? adminTypeId)
    {
        var actor = authorization.RequireAdministrator();
        if (authorization.RequireIdentity().GrantId is not null) throw MappedMenuUnavailable();
        if ((projectId is null) != (adminTypeId is null))
            throw new BusinessRuleException("请同时指定项目和后台类型。");
        return (ParseMenuId(projectId ?? actor.ProjectId), adminTypeId is null ? null : ParseMenuId(adminTypeId));
    }

    /// <summary>从同一批菜单记录识别根和后代。排序允许组内目录下的菜单，排除其它后台及已删除行。</summary>
    private async Task<(long AdminTypeId, MenuSortRow[] Rows)> ReadMenuSortAsync(long project, long? admin, long root, bool current, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        if (admin is not null) scope["yz_admin_type_id"] = admin.Value;
        var rows = current
            ? await store.ReadProjectedForUpdateAsync("config_menu", SortColumns, scope, token)
            : await store.ReadProjectedAsync("config_menu", SortColumns, scope, token);
        var parent = rows.SingleOrDefault(row => SqlRowStore.Id(row) == root && SqlRowStore.Id(row, "parent_menu_id") == 0 && SqlRowStore.Text(row, "kind") == "DIRECTORY")
            ?? throw new BusinessRuleException("当前项目下未找到该一级菜单");
        var adminId = SqlRowStore.Id(parent, "yz_admin_type_id");
        var admins = await store.ReadProjectedAsync("yz_admin_type", ["id"], new Dictionary<string, object?>
            { ["id"] = adminId, ["yz_project_id"] = project }, token);
        if (admins.Count != 1) throw new BusinessRuleException("一级菜单归属已变化，请重新打开菜单排序");

        var byParent = rows.Where(row => SqlRowStore.Id(row, "yz_admin_type_id") == adminId)
            .ToLookup(row => SqlRowStore.Id(row, "parent_menu_id"));
        var pending = new Queue<(long Id, string? Name)>();
        var branch = new List<(long Id, MenuSortRow Row)>();
        pending.Enqueue((root, null));
        while (pending.TryDequeue(out var item))
        {
            foreach (var row in byParent[item.Id])
            {
                var child = SqlRowStore.Id(row);
                var name = SqlRowStore.Text(row, "name");
                var sort = row.GetValueOrDefault("sort_no") is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : (int?)null;
                branch.Add((child, new(FormatId(child), name, item.Name, sort)));
                if (SqlRowStore.Text(row, "kind") == "DIRECTORY") pending.Enqueue((child, name));
            }
        }
        return (adminId, branch.OrderBy(item => item.Row.SortNo).ThenBy(item => item.Id).Select(item => item.Row).ToArray());
    }

    private static string FormatId(long id) => id.ToString(CultureInfo.InvariantCulture);
}
