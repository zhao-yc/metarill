using Metarill.Core.Contracts;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed partial class MetadataRepository(SqlRowStore store, MetadataRegistry registry)
{
    /// <summary>种子只补缺失记录，重复初始化不能覆盖用户已经编辑的元数据。</summary>
    public async Task SeedAsync(MetadataCatalog catalog,CancellationToken cancellationToken=default)
    {
        await store.Session.InTransactionAsync(async () =>
        {
            await SeedRows("config_table",catalog.ConfigTables,cancellationToken);
            await SeedRows("config_column",catalog.ConfigColumns,cancellationToken);
            await SeedRows("config_page",catalog.ConfigPages,cancellationToken,catalog);
            await SeedRows("config_page_column",catalog.ConfigPageColumns,cancellationToken);
            await SeedRows("yz_admin_type",catalog.YzAdminTypes,cancellationToken);
            await SeedRows("config_menu",catalog.ConfigMenus,cancellationToken);
            await SeedRows("config_custom_page",catalog.ConfigCustomPages,cancellationToken);
            await SeedRows("config_button",catalog.ConfigButtons,cancellationToken);
            await SeedRows("config_child",catalog.ConfigChildren,cancellationToken);
            await SeedRows("config_index",catalog.ConfigIndexes,cancellationToken);
            await SeedRows("config_index_column",catalog.ConfigIndexColumns,cancellationToken);
            return true;
        },cancellationToken);
    }
    private async Task SeedRows<T>(string table,IEnumerable<T> records,CancellationToken cancellationToken,MetadataCatalog? pageCatalog=null)
    {
        // 窄种子不触碰空集合对应的其它配置表，避免无关读取和范围扩大。
        var pending=records.ToArray();if(pending.Length==0)return;
        var existing=(await store.ReadIncludingDeletedAsync(table,cancellationToken:cancellationToken)).Select(r=>SqlRowStore.Id(r)).ToHashSet();
        foreach(var record in pending)
        {
            var json=JsonSerializer.SerializeToElement(record,JsonDefaults.Options);
            if(!json.TryGetProperty("id",out var idValue)||!long.TryParse(idValue.ToString(),out var id))throw new InvalidOperationException("种子记录缺少合法标识。");
            if(existing.Contains(id))continue;
            var values=BuildSeedValues(table,record,json,registry.Platform,pageCatalog);
            values.TryAdd("insert_time",BusinessCalendar.Now);values.TryAdd("update_time",BusinessCalendar.Now);
            await store.InsertAsync(table,values,cancellationToken);
        }
    }

    /// <summary>初始化与显式接管共用原页面开关及字段默认。执行时由各自事务写入审计时间。</summary>
    internal static Dictionary<string,object?> BuildSeedValues<T>(string table,T record,JsonElement json,MetadataCatalog platform,MetadataCatalog? pageCatalog=null)
    {
        var values=json.EnumerateObject().ToDictionary(p=>MetadataRegistry.Snake(p.Name),p=>(object?)p.Value.Clone());
        if(record is ColumnMetadata)ConfigurationColumnDefaults.FillLayout(values);
        if(record is PageMetadata page)SetPageSeedFlags(page,values,pageCatalog??platform);
        if(record is PageColumnMetadata field)SetPageColumnSeedFlags(field,values);
        var physical=platform.ConfigTables.Single(t=>t.TableName==table);
        foreach(var required in platform.ConfigColumns.Where(c=>c.ConfigTableId==physical.Id&&c.IsDbNotNull==1&&!values.ContainsKey(c.ColumnName)))
            if(required.LogicalType is "int32" or "int64" or "decimal")values[required.ColumnName]=0;
            else if(required.LogicalType=="bool")values[required.ColumnName]=false;
        return values;
    }
    /// <summary>物化原列表入口、筛选和修改开关，使种子读回与生成配置一致。</summary>
    internal static void SetPageSeedFlags(PageMetadata page, Dictionary<string,object?> values, MetadataCatalog catalog)
    {
        values["is_edit"] = page.AllowsListDetail() ? 1 : 0;
        values["is_search"] = page.AllowsListSearch(catalog.HasListFilterFields(page.Id)) ? 1 : 0;
        values["is_update"] = PageUpdatePolicy.CanUpdate(page) ? 1 : 0;
    }

    /// <summary>显式种子入口将生成器采用的页面字段开关写入原物理列，避免读回时丢失发布配置。</summary>
    internal static void SetPageColumnSeedFlags(PageColumnMetadata field, Dictionary<string,object?> values)
    {
        values["is_in_edit"] = field.IsVisibleInEdit() ? 1 : 0;
        values["is_in_grid"] = field.IsVisibleInGrid() ? 1 : 0;
        values["is_must"] = field.HasRequiredFlag() ? 1 : 0;
    }
    public Task<MetadataCatalog> LoadProjectAsync(string projectId,CancellationToken cancellationToken=default) => LoadProjectCoreAsync(projectId,false,cancellationToken);
    /// <summary>角色目录与事务内锁读使用同一原始配置，显示用的后台和路由兼容值不参与授权版本。</summary>
    internal Task<MetadataCatalog> LoadProjectForRolePermissionsAsync(string projectId,CancellationToken token) =>
        LoadProjectCoreAsync(projectId,false,token,applyNavigationCompatibility:false);
    /// <summary>导入的版本复核使用锁后当前读，不继承安全锁发现阶段可能已建立的旧RR快照。</summary>
    internal Task<MetadataCatalog> LoadProjectForImportAsync(string projectId,CancellationToken cancellationToken=default)
    {
        if(store.Session.CurrentTransaction is null)throw new InvalidOperationException("导入元数据当前读必须加入配置事务。");
        return LoadProjectCoreAsync(projectId,true,cancellationToken);
    }
    /// <summary>普通读取保持原行为，配置导入按相同目录投影使用当前锁读。</summary>
    private async Task<MetadataCatalog> LoadProjectCoreAsync(string projectId,bool current,CancellationToken cancellationToken,bool applyNavigationCompatibility=true)
    {
        if(!long.TryParse(projectId,out var project))throw new InvalidOperationException("项目标识无效。");
        var filters=new Dictionary<string,object?>{{"yz_project_id",project}};
        async Task<List<Dictionary<string,object?>>> Rows(string table,IReadOnlyDictionary<string,object?> selected)=>current?await store.ReadForUpdateAsync(table,selected,cancellationToken):await store.ReadAsync(table,selected,cancellationToken);
        async Task<List<T>> Read<T>(string table)=> (await Rows(table,filters)).Select(DecodeRow<T>).ToList();
        // 项目名与主色必须来自同一项目的实际记录，不能把业务项目统一生成为默认名称/平台主题。
        var projectRow=(await Rows("yz_project",new Dictionary<string,object?>{{"id",project}})).SingleOrDefault();
        TemplateVersionCatalog.ValidateStoredProjectVersion(projectRow?.GetValueOrDefault("yz_yzp_version_id"));
        var projectName=projectRow is null?"":SqlRowStore.Text(projectRow,"name");
        var primaryColor=projectRow is null?"":SqlRowStore.Text(projectRow,"primary_color");
        var result=new MetadataCatalog
        {
            YzProjectId=projectId,YzProjectName=string.IsNullOrWhiteSpace(projectName)?projectId==registry.Platform.YzProjectId?"Metarill":"业务项目":projectName,
            PrimaryColor=string.IsNullOrWhiteSpace(primaryColor)?"#0ab3ad":primaryColor,
            ConfigTables=await Read<TableMetadata>("config_table"),ConfigColumns=await Read<ColumnMetadata>("config_column"),
            ConfigPages=await Read<PageMetadata>("config_page"),ConfigPageColumns=await Read<PageColumnMetadata>("config_page_column"),
            YzAdminTypes=await Read<AdminTypeMetadata>("yz_admin_type"),ConfigMenus=await Read<MenuMetadata>("config_menu"),
            ConfigCustomPages=await Read<CustomPageMetadata>("config_custom_page"),
            ConfigButtons=await Read<JsonElement>("config_button"),ConfigChildren=await Read<JsonElement>("config_child"),
            ConfigIndexes=await Read<JsonElement>("config_index"),ConfigIndexColumns=await Read<JsonElement>("config_index_column")
        };
        // 旧导航保留无动作页面的显示兜底，明确开放动作的页面必须有一个实际后台。
        if(applyNavigationCompatibility)
        {
            foreach(var custom in result.ConfigCustomPages)if(string.IsNullOrEmpty(custom.YzAdminTypeId)&&CustomPagePermissionPolicy.Actions(custom).Length==0)custom.YzAdminTypeId=result.YzAdminTypes.FirstOrDefault()?.Id??"";
            ResolveCustomMenuRoutes(result);
        }
        MetadataValidation.Validate(result);
        return result;
    }

    /// <summary>从同项目实际页面登记还原菜单兼容路由，旧数据库缓存不能覆盖当前注册路径。</summary>
    internal static void ResolveCustomMenuRoutes(MetadataCatalog catalog)
    {
        var pages = catalog.ConfigCustomPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        foreach (var menu in catalog.ConfigMenus)
        {
            if (menu.Kind != "CUSTOM_PAGE" || !string.IsNullOrEmpty(menu.ConfigPageId) ||
                menu.YzProjectId != catalog.YzProjectId || string.IsNullOrEmpty(menu.YzAdminTypeId) ||
                menu.ConfigCustomPageId is not { Length: > 0 } pageId || !pages.TryGetValue(pageId, out var page) ||
                page.YzProjectId != menu.YzProjectId || page.YzAdminTypeId != menu.YzAdminTypeId ||
                !MetadataValidation.IsCustomPagePath(page.PagePath))
                continue;
            menu.NavigateUrl = menu.ResolveTargetRoute("/" + page.PagePath.TrimStart('/'));
        }
    }
}
