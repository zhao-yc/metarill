using System.Text.Json;
using System.Data.Common;
using Metarill.Data;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed partial class MetadataRepository
{
    /// <summary>普通工作台目录读取也必须核对仓储Session，不能在事务外借错库仓储返回目录。</summary>
    internal void RequireSecuritySession(DatabaseSession session)
    {
        if(!ReferenceEquals(store.Session,session))throw new InvalidOperationException("角色目录仓储必须使用同一Session。");
    }

    /// <summary>窄适配也核对仓储实际Session，防止宿主误把另库/另事务仓储注册给安全Reader。</summary>
    internal void RequireSecurityTransaction(DatabaseSession session,DbTransaction transaction)
    {
        if(!ReferenceEquals(store.Session,session)||!ReferenceEquals(store.Session.CurrentTransaction,transaction)||transaction.Connection is null)
            throw new InvalidOperationException("安全元数据仓储必须使用同一当前连接及事务。");
    }

    /// <summary>只在已预锁项目/后台的当前事务读取安全目录；补取继承所需配置后只向共享认证投影窄关系，不读取连接或整项目配置。</summary>
    internal async Task<MetadataCatalog> LoadRealmForUpdateAsync(long projectId,long adminId,CancellationToken token)
    {
        if(store.Session.CurrentTransaction is null)throw new InvalidOperationException("安全目录当前读必须加入写入事务。");
        var catalogs=new[]{registry.Platform,registry.Demo}.Where(catalog=>catalog.YzProjectId==projectId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var tableIds=catalogs.SelectMany(catalog=>catalog.ConfigTables).Select(table=>long.Parse(table.Id,System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToArray();
        var project=new Dictionary<string,object?>{{"yz_project_id",projectId}};
        var realm=new Dictionary<string,object?>{{"yz_project_id",projectId},{"yz_admin_type_id",adminId}};
        var tables=await store.ReadForUpdateByIdsAsync("config_table","id",tableIds,project,token);
        var pages=await store.ReadForUpdateAsync("config_page",realm,token);
        var customPages=await store.ReadForUpdateAsync("config_custom_page",realm,token);
        // 只锁已发布选择列及当前后台页的引用，不从任意新字段授予继承。
        var selectionIds=catalogs.SelectMany(catalog=>catalog.ConfigColumns).Where(column=>column.ControlKind is "SelectPage" or "MultiSelectPage").Select(column=>long.Parse(column.Id,System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToArray();
        var columns=await store.ReadForUpdateByIdsAsync("config_column","id",selectionIds,project,token);
        var menus=await store.ReadForUpdateAsync("config_menu",realm,token);
        if(pages.Count+customPages.Count>1000||menus.Count>1000)throw new InvalidOperationException("安全目录超过1000项，请拆分后台配置后重试。");
        var pageIds=pages.Select(row=>SqlRowStore.Id(row)).Distinct().ToArray();
        var fields=await store.ReadForUpdateByIdsAsync("config_page_column","config_page_id",pageIds,project,token);
        var children=await store.ReadForUpdateByIdsAsync("config_child","parent_config_page_id",pageIds,project,token);
        if(fields.Count>50000||children.Count>10000)throw new InvalidOperationException("安全继承目录超过容量，请缩小后台配置后重试。");
        var buttons=await store.ReadForUpdateByIdsAsync("config_button","config_page_id",pageIds,project,token);
        var customIds=customPages.Select(row=>SqlRowStore.Id(row)).Distinct().ToArray();
        buttons.AddRange(await store.ReadForUpdateByIdsAsync("config_button","config_custom_page_id",customIds,project,token));
        if(buttons.Count>5000)throw new InvalidOperationException("安全按钮目录超过5000项，请缩小后台配置后重试。");
        return new(){YzProjectId=projectId.ToString(System.Globalization.CultureInfo.InvariantCulture),ConfigTables=tables.Select(DecodeRow<TableMetadata>).ToList(),
            ConfigPages=pages.Select(DecodeRow<PageMetadata>).ToList(),ConfigCustomPages=customPages.Select(DecodeRow<CustomPageMetadata>).ToList(),
            ConfigColumns=columns.Select(DecodeRow<ColumnMetadata>).ToList(),ConfigPageColumns=fields.Select(DecodeRow<PageColumnMetadata>).ToList(),ConfigChildren=children.Select(DecodeRow<JsonElement>).ToList(),ConfigMenus=menus.Select(DecodeRow<MenuMetadata>).ToList(),ConfigButtons=buttons.Select(DecodeRow<JsonElement>).ToList()};
    }

    /// <summary>同后台页面已锁读，工作台补齐该项目内实际引用的表。原认证投影已创建，仍按已发布资源鉴权。</summary>
    internal async Task LoadMissingRoleTablesForUpdateAsync(MetadataCatalog catalog, CancellationToken token)
    {
        var known = catalog.ConfigTables.Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
        var missing = catalog.ConfigPages.Select(page => page.ConfigTableId).Distinct(StringComparer.Ordinal)
            .Where(id => !known.Contains(id))
            .Select(id => long.Parse(id, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (missing.Length == 0) return;

        var project = long.Parse(catalog.YzProjectId, System.Globalization.CultureInfo.InvariantCulture);
        var tables = await store.ReadForUpdateByIdsAsync("config_table", "id", missing,
            new Dictionary<string, object?> { ["yz_project_id"] = project }, token);
        if (tables.Count != missing.Length)
            throw new InvalidOperationException("YZP_CONFLICT：角色目录包含已删除或不属于当前项目的表，请重新读取。");
        catalog.ConfigTables.AddRange(tables.Select(DecodeRow<TableMetadata>));
    }

    /// <summary>当前读与普通元数据加载使用相同物理别名和页面开关解释，避免授权分叉。</summary>
    internal static T DecodeRow<T>(Dictionary<string,object?> row)
    {
            var clean=row.Where(p=>p.Value is not null).ToDictionary(p=>MetadataRegistry.Camel(p.Key),p=>p.Value);
            var record=JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(clean,JsonDefaults.Options),JsonDefaults.Options)!;
            // 物理配置沿用UI别名，加载时同步Core规范，避免显示开关与生成行为分离。
            if(record is PageMetadata page)
            {
                // SQL NULL 是旧页面明确的关闭值，不能沿用缺少设置时的新页面默认值。
                if (row.TryGetValue("is_new", out var create) && create is null) page.IsNew = 0;
                if (row.TryGetValue("is_delete", out var delete) && delete is null) page.IsDelete = 0;
                if (row.TryGetValue("is_edit", out var listDetail) && listDetail is null) page.Extra["isEdit"] = JsonSerializer.SerializeToElement(0);
                if (row.TryGetValue("is_search", out var search) && search is null) page.Extra["isSearch"] = JsonSerializer.SerializeToElement(0);
                page.IsSave=MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_update")??row.GetValueOrDefault("is_save"))==1?1:0;
            }
            if(record is PageColumnMetadata field)
            {
                if(row.TryGetValue("is_in_edit",out var edit))field.IsEdit=MetadataWorkbenchRules.StoredFlag(edit);
                if(row.TryGetValue("is_in_grid",out var show))field.IsShow=MetadataWorkbenchRules.StoredFlag(show);
                if(row.TryGetValue("is_must",out var required))field.IsRequired=MetadataWorkbenchRules.StoredFlag(required);
                foreach(var(alias,physical)in MetadataWorkbenchRules.PageFlags)
                    if(row.TryGetValue(physical,out var value))field.Extra[alias]=JsonSerializer.SerializeToElement(MetadataWorkbenchRules.StoredFlag(value));
            }
            return record;
    }
}
