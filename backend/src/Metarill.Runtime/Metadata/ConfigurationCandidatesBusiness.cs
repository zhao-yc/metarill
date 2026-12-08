using System.Data.Common;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

/// <summary>直调和原按钮共用固定重试提示，底层异常由宿主记录。</summary>
public sealed class ClearPageControlDetailStorageException : Exception
{
    internal ClearPageControlDetailStorageException(DbException error)
        : base("页面字段控件明细清空失败，请稍后重试", error) { }
}

public sealed record ConfigurationCandidateOption(string Id, string Name, string Value, string Text)
{
    /// <summary>仅字典表候选附带物理表名，让原选择器提交同一条记录的表 ID 和名称。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TableName { get; init; }
}
public sealed record ListOptionDetailField(string Value, string Text);
public sealed record ListOptionDetailFields(bool Supported, IReadOnlyList<ListOptionDetailField> Fields)
{
    public IReadOnlyList<ListOptionDetailField> DisplayFields { get; init; } = [];

    /// <summary>仅页面编辑器读取已核对字典的继承值。空字符串表示该目标无可继承的辅助字段。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InheritedOptionDetailField { get; init; }

    /// <summary>复杂名称仍按已发布投影校验，不用普通字典选项限制原有配置入口。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepDisplayFieldInput { get; init; }
}

/// <summary>仅供管理员控件编辑器继承字段配置；明细保持原值，不附带其它实体或页级 SQL。</summary>
public sealed record ConfigurationControlMetadata(string ControlKind, string ColumnName, string ColumnType, string Name, string ControlDetail)
{
    /// <summary>旧单选、多选在明细缺目标页时使用的字段关联，沿用字符串 ID。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LinkConfigPageId { get; init; }
}

/// <summary>控件配置候选和字段引用只读取真实管理员当前项目；清空明细复用平台事务准备规则。</summary>
public sealed class ConfigurationCandidatesBusiness(SqlRowStore store, MetadataRepository metadata, MetadataRegistry registry,
    HttpRuntimeAuthorization authorization, ConfigurationMutationGuard preparation)
{
    /// <summary>恢复原首页表/页聚焦搜索，身份沿用平台配置工作台，客户端只能提交关键词。</summary>
    public async Task<object> SearchAsync(JsonElement request,CancellationToken token=default)
    {
        MetadataWorkbenchRules.Object(request,"keyword");var actor=RequireAdministrator();string? keyword=null;
        if(request.TryGetProperty("keyword",out var value))
            keyword=value.ValueKind switch{JsonValueKind.Null=>null,JsonValueKind.String=>value.GetString(),_=>throw new ArgumentException("关键词必须是字符串。")};
        var project=MetadataWorkbenchRules.ParseId(actor.ProjectId);
        var tables=await store.SearchConfigurationAsync("config_table",project,keyword,token);
        var pages=await store.SearchConfigurationAsync("config_page",project,keyword,token);
        var filters=Project(actor);
        var adminIds=tables.Concat(pages).Select(row=>SqlRowStore.Id(row,"yz_admin_type_id")).Where(id=>id>0).Distinct().ToArray();
        var tableIds=pages.Select(row=>SqlRowStore.Id(row,"config_table_id")).Where(id=>id>0).Distinct().ToArray();
        var admins=(await store.ReadProjectedByIdsAsync("yz_admin_type",["id","name"],adminIds,filters,token)).ToDictionary(row=>SqlRowStore.Id(row));
        var parents=(await store.ReadProjectedByIdsAsync("config_table",["id","name","table_name"],tableIds,filters,token)).ToDictionary(row=>SqlRowStore.Id(row));
        return new{configTables=tables.Select(row=>SearchRow(row,false,admins,parents)).ToArray(),configPages=pages.Select(row=>SearchRow(row,true,admins,parents)).ToArray()};
    }
    /// <summary>基础设施列恢复原驼峰字段；整数ID沿用宿主字符串长整数合同，页面类型显示遵循原固定目录。</summary>
    private Dictionary<string,object?> SearchRow(Dictionary<string,object?> row,bool page,IReadOnlyDictionary<long,Dictionary<string,object?>> admins,IReadOnlyDictionary<long,Dictionary<string,object?>> parents)
    {
        string Camel(string name)=>string.Concat(name.Split('_').Select((part,index)=>index==0?part:part.Length==0?"":char.ToUpperInvariant(part[0])+part[1..]));
        var result=row.ToDictionary(pair=>Camel(pair.Key),pair=>pair.Value,StringComparer.Ordinal);
        // 单表优化后名称可能不是物理列；只从同项目活动目标定向读取，不把旧缓存空值当作完整原响应。
        result["yzAdminTypeName"]=admins.TryGetValue(SqlRowStore.Id(row,"yz_admin_type_id"),out var admin)?SqlRowStore.Text(admin,"name"):null;
        if(page)
        {
            var parent=parents.GetValueOrDefault(SqlRowStore.Id(row,"config_table_id"));
            result["configTableName"]=parent is null?null:SqlRowStore.Text(parent,"name");
            result["configTableTableName"]=parent is null?null:SqlRowStore.Text(parent,"table_name");
        }
        if(page)result["typeShow"]=PageTypeShow(row.GetValueOrDefault("type"));
        return result;
    }

    private IReadOnlyDictionary<int,string>? pageTypeNames;
    /// <summary>同一服务调用只解析一次发布的页面类型常量，保持生成VO的label|value、不裁剪标签与未知值回显。</summary>
    private string? PageTypeShow(object? value)
    {
        if(value is null)return null;
        pageTypeNames??=registry.Platform.ConfigColumns.Single(column=>column.ConfigTableId==registry.Platform.ConfigTables.Single(table=>table.TableName=="config_page").Id&&column.ColumnName=="type")
            .ControlDetail.Split(',',StringSplitOptions.RemoveEmptyEntries).Select(item=>item.Split('|',2))
            .Where(parts=>(parts.Length==2?parts[1]:parts[0]).Length>0)
            .ToDictionary(parts=>int.Parse(parts.Length==2?parts[1]:parts[0],CultureInfo.InvariantCulture),parts=>parts[0]);
        var text=Convert.ToString(value,CultureInfo.InvariantCulture);
        return int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var key)&&pageTypeNames.TryGetValue(key,out var label)?label:text;
    }

    /// <summary>字典候选仅查当前项目的活动表。保留原选择器字段并提供用于保存的物理表名。</summary>
    public async Task<IReadOnlyList<ConfigurationCandidateOption>> TablesAsync(JsonElement request, CancellationToken token = default)
    {
        MetadataWorkbenchRules.Object(request);
        var actor = RequireAdministrator();
        var rows = await store.ReadProjectedAsync("config_table", ["id", "name", "table_name"], Project(actor), token);
        return rows.OrderByDescending(row => SqlRowStore.Id(row))
            .Select(row => Option(row) with { TableName = SqlRowStore.Text(row, "table_name") }).ToArray();
    }

    /// <summary>原表字段与页面字段共用候选，未保存的列也只能查询管理员当前项目的目标表。</summary>
    public Task<ListOptionDetailFields> OptionDetailFieldsAsync(JsonElement request, CancellationToken token = default)
    {
        MetadataWorkbenchRules.Object(request, "configColumnId", "tableId", "table", "pageControlDetail", "columnForm");
        var columnForm = request.TryGetProperty("columnForm", out var form) && form.ValueKind == JsonValueKind.True;
        if (form.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException("表字段编辑标志必须为布尔值。");
        var hasSource = request.TryGetProperty("configColumnId", out var id);
        var sourceId = columnForm && (!hasSource || id.ValueKind == JsonValueKind.String && id.GetString() == "")
            ? (long?)null : MetadataWorkbenchRules.Id(request, "configColumnId");
        var actor = RequireAdministrator();
        var overlay = new Dictionary<string, string>();
        foreach (var key in new[] { "tableId", "table" })
        {
            if (!request.TryGetProperty(key, out var value)) continue;
            if (value.ValueKind != JsonValueKind.String) throw new ArgumentException("下拉目标必须使用字符串 ID 或表名。");
            if (value.GetString() is { Length: > 0 } text) overlay.Add(key, text);
        }
        if (request.TryGetProperty("pageControlDetail", out var detail))
        {
            if (detail.ValueKind != JsonValueKind.String) throw new ArgumentException("下拉列表页级明细必须使用 JSON 字符串。");
            if (ConfigurationListRules.ReadPageOverride(detail.GetString()) is { } pageId) overlay.Add("pageId", pageId);
        }

        return store.Session.InReadSnapshotAsync(async () =>
        {
            var filters = Project(actor);
            var source = new ColumnMetadata { ControlKind = "List" };
            if (sourceId is { } existingId)
            {
                filters["id"] = existingId;
                var row = (await store.ReadAsync("config_column", filters, token)).SingleOrDefault();
                if (row is null) return new ListOptionDetailFields(false, []);
                var savedList = SqlRowStore.Text(row, "control_kind") == "List";
                if (!savedList && !columnForm) return new ListOptionDetailFields(false, []);
                filters["id"] = SqlRowStore.Id(row, "config_table_id");
                if ((await store.ReadProjectedAsync("config_table", ["id"], filters, token)).Count != 1)
                    throw new UnauthorizedAccessException("字段或所属配置不存在或不属于当前项目。");
                // 改控件类型时不把另一种控件的旧明细当作下拉定义。
                if (savedList) source = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            }
            else if (overlay.Count == 0) return new ListOptionDetailFields(false, []);

            if (ConfigurationListRules.ReadDefinition(source, JsonSerializer.Serialize(overlay)) is not { } definition)
                return new ListOptionDetailFields(false, []);
            var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
            var target = await ConfigurationListRules.ResolveTargetAsync(store, project, source, definition, token, locking: false);
            filters.Remove("id");
            filters["config_table_id"] = MetadataWorkbenchRules.ParseId(target.Id);
            var columns = (await store.ReadAsync("config_column", filters, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
            var storage = MetadataStoragePolicy.Compile(target, columns);
            var selectable = columns.Where(column => ListOptionDetailDefinition.IsSelectable(target, column, storage))
                .OrderBy(column => column.SortNo).ThenBy(column => MetadataWorkbenchRules.ParseId(column.Id)).ToArray();
            var result = new ListOptionDetailFields(true, selectable
                .Select(column => new ListOptionDetailField(column.ColumnName, ListOptionDetailDefinition.Label(column))).ToArray());
            if (!columnForm)
            {
                var inherited = await ConfigurationListRules.OptionDetailForTargetAsync(store, project, definition, target, token, locking: false);
                return result with { InheritedOptionDetailField = inherited ?? "" };
            }

            // 原主显示选择器把主键放在首位。存在固定字典页时，只推荐该页已开放的字段。
            var display = selectable.AsEnumerable();
            if (definition.PageId.Length > 0)
            {
                var pageFilters = Project(actor);
                pageFilters["config_page_id"] = MetadataWorkbenchRules.ParseId(definition.PageId);
                var published = await store.ReadAsync("config_page_column", pageFilters, token);
                var visible = published.Select(MetadataRepository.DecodeRow<PageColumnMetadata>)
                    .Where(field => field.IsVisibleInGrid() || field.IsVisibleInEdit())
                    .Select(field => field.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
                display = display.Where(column => column.ColumnName == "id" || visible.Contains(column.Id));
            }

            return result with
            {
                DisplayFields = display.OrderBy(column => column.ColumnName == "id" ? 0 : 1)
                    .Select(column => new ListOptionDetailField(column.ColumnName,
                        column.ColumnName == "id" ? "id" : ListOptionDetailDefinition.Label(column))).ToArray(),
                KeepDisplayFieldInput = columns.Any(column =>
                    storage.Kind(column) is MetadataFieldStorage.Join or MetadataFieldStorage.RelationDisplay ||
                    column.ControlKind == "CascadeTree" ||
                    column.Extra.GetValueOrDefault("isJoinColumn").ToString() is ("1" or "True" or "true")) ||
                    storage.PhysicalColumns.Count > columns.Count(storage.IsPhysical)
            };
        }, token);
    }

    /// <summary>单选默认type=1，多选明确type=2；两者只返回当前项目有效父表下的页面及原四字段。</summary>
    public async Task<IReadOnlyList<ConfigurationCandidateOption>> PagesAsync(JsonElement request, CancellationToken token = default)
    {
        MetadataWorkbenchRules.Object(request, "controlKind"); var actor = RequireAdministrator();
        var kind = request.TryGetProperty("controlKind", out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : throw new InvalidOperationException("选择页控件类型必须是明确字符串。")
            : "SelectPage";
        var pageType = SelectionControlDetail.TargetPageType(kind) ?? throw new InvalidOperationException("仅支持单选或多选择页候选。");
        var tables = (await store.ReadProjectedAsync("config_table", ["id"], Project(actor), token)).Select(row => SqlRowStore.Id(row)).ToHashSet();
        return (await store.ReadProjectedAsync("config_page", ["id","name","type","config_table_id"], Project(actor), token)).Where(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("type")) == pageType && tables.Contains(SqlRowStore.Id(row, "config_table_id")))
            .OrderBy(row => SqlRowStore.Text(row, "name"), StringComparer.Ordinal).ThenByDescending(row => SqlRowStore.Id(row)).Select(Option).ToArray();
    }

    /// <summary>从真实字段推导父表并验证同项目有效归属；控件明细只读返回，不解析或执行。</summary>
    public Task<ConfigurationControlMetadata> ControlMetadataAsync(JsonElement request, CancellationToken token = default)
    {
        MetadataWorkbenchRules.Object(request, "id"); var id = MetadataWorkbenchRules.Id(request, "id"); var actor = RequireAdministrator();
        return store.Session.InTransactionAsync(async () =>
        {
            var filters = Project(actor); filters["id"] = id;
            var column = (await store.ReadProjectedAsync("config_column", ["config_table_id","control_kind","column_name","column_type","name","control_detail","link_config_page_id"], filters, token)).SingleOrDefault()
                ?? throw new UnauthorizedAccessException("字段或所属配置不存在或不属于当前项目。");
            filters["id"] = SqlRowStore.Id(column, "config_table_id");
            if ((await store.ReadProjectedAsync("config_table", ["id"], filters, token)).Count != 1)
                throw new UnauthorizedAccessException("字段或所属配置不存在或不属于当前项目。");
            // 保持包括 whereSql/orderBy 在内的原明细，避免继承编辑后丢失已保存条件；此接口不执行任何配置。
            var kind = SqlRowStore.Text(column, "control_kind");
            var linked = SqlRowStore.Text(column, "link_config_page_id");
            return new ConfigurationControlMetadata(kind, SqlRowStore.Text(column, "column_name"),
                SqlRowStore.Text(column, "column_type"), SqlRowStore.Text(column, "name"), SqlRowStore.Text(column, "control_detail"))
            {
                LinkConfigPageId = SelectionControlDetail.TargetPageType(kind) is not null &&
                    long.TryParse(linked, NumberStyles.None, CultureInfo.InvariantCulture, out var pageId) && pageId > 0 ? linked : null
            };
        }, token);
    }

    /// <summary>只读事务固定一代项目元数据；返回精确结构映射定位，不返回原配置文本。</summary>
    public Task<ConfigurationColumnReferences> ReferencesAsync(JsonElement request, CancellationToken token = default)
    {
        MetadataWorkbenchRules.Object(request, "id");
        if (MetadataWorkbenchRules.MissingId(request, "id"))
        {
            _ = authorization.RequireIdentity();
            throw new BusinessRuleException("字段ID不能为空");
        }
        var actor = RequireAdministrator(fieldWorkbench: true);
        var id = MetadataWorkbenchRules.Id(request, "id").ToString(CultureInfo.InvariantCulture);
        return store.Session.InReadSnapshotAsync(async () => ConfigurationReferenceRules.Build(await metadata.LoadProjectAsync(actor.ProjectId, token), id), token);
    }

    /// <summary>清空只改变本字段的页面覆盖；所有归属先校验，任何失败均不提交部分清空。</summary>
    public Task<string> ClearPageControlDetailAsync(JsonElement request, CancellationToken token = default)
    {
        MetadataWorkbenchRules.Object(request, "id");
        if (MetadataWorkbenchRules.MissingId(request, "id")) throw new BusinessRuleException(MissingClearColumnId);
        return ClearPageControlDetailAsync(MetadataWorkbenchRules.Id(request, "id"), token);
    }

    internal const string MissingClearColumnId = "字段ID不能为空";

    /// <summary>平台原按钮已解析真实字段 ID，直调和按钮进入同一个配置事务。</summary>
    internal async Task<string> ClearPageControlDetailAsync(long id, CancellationToken token)
    {
        var actor = RequireAdministrator();
        try
        {
            return await store.Session.InTransactionAsync(async () =>
            {
                var definition = registry.Platform.ConfigTables.Single(table => table.TableName == "config_page_column");
                var page = registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == definition.Id);
                await preparation.BeforeMutationAsync(new(page.Id, definition.TableName, RecordMutationOperation.Update, actor, store.Session.CurrentTransaction!), token);
                var column = await Owned("config_column", id, actor, token, "字段配置不存在");
                var tableId = SqlRowStore.Id(column, "config_table_id");
                if (tableId <= 0) throw new BusinessRuleException("字段所属表不能为空");
                await Owned("config_table", tableId, actor, token, "字段所属表不存在或缺少项目归属");
                // 保留跨项目异常引用用于完整校验，发现冲突时回滚整个批次。
                var fields = await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?> { ["config_column_id"] = id }, token);
                foreach (var field in fields)
                {
                    if (SqlRowStore.Text(field, "yz_project_id") != actor.ProjectId) throw new UnauthorizedAccessException("页面字段项目归属不一致。");
                    var owner = await Owned("config_page", SqlRowStore.Id(field, "config_page_id"), actor, token);
                    if (SqlRowStore.Id(owner, "config_table_id") != tableId) throw new InvalidOperationException("页面字段与所属字段不在同一配置表。");
                }
                // 整批比较清空后的覆盖。共享名称副本可同时恢复一组页面的表级配置。
                var cleared = fields.Where(field => !string.IsNullOrWhiteSpace(SqlRowStore.Text(field, "control_detail")))
                    .ToDictionary(field => SqlRowStore.Text(field, "id"), field => (PageColumnMetadata?)MetadataRepository.DecodeRow<PageColumnMetadata>(
                        new Dictionary<string, object?>(field) { ["control_detail"] = "" }), StringComparer.Ordinal);
                await ConfigurationJoinRules.RequirePageFieldChangesAsync(store, MetadataWorkbenchRules.ParseId(actor.ProjectId), cleared, token);
                foreach (var field in fields.OrderBy(row => SqlRowStore.Id(row)))
                {
                    var fieldId = SqlRowStore.Id(field);
                    if (await store.UpdateAsync("config_page_column", fieldId, new Dictionary<string, object?>
                        { ["control_detail"] = "", ["update_time"] = BusinessCalendar.Now, ["update_manager_id"] = actor.AccountId, ["update_manager_real_name"] = actor.AccountName, ["update_user_name"] = actor.AccountName }, token) != 1)
                        throw new BusinessRuleException("页面字段控件明细清空失败：" + fieldId.ToString(CultureInfo.InvariantCulture));
                }
                return "清空成功，共处理 " + fields.Count.ToString(CultureInfo.InvariantCulture) + " 条页面字段";
            }, token);
        }
        catch (DbException error) when (!token.IsCancellationRequested && DatabaseSession.WasRolledBackBeforeCommit(error))
        {
            // 只有确定已回滚才提示重试，两个原直调地址及中央按钮共用回执。
            throw new ClearPageControlDetailStorageException(error);
        }
    }

    /// <summary>配置工作台仅允许真实网页登录管理员，不能将设备或项目选择当作授权。</summary>
    private RuntimeActor RequireAdministrator(bool fieldWorkbench = false)
    {
        var identity = authorization.RequireIdentity();
        if (fieldWorkbench && (identity.GrantId is not null || !identity.Actor.IsAdministrator))
            throw new FieldWorkbenchAccessException();
        if (identity.GrantId is not null) throw new UnauthorizedAccessException("控件配置需要网页登录管理员身份。");
        var actor = authorization.RequireAdministrator(); MetadataWorkbenchRules.ParseId(actor.ProjectId); return actor;
    }

    /// <summary>每个读取只使用认证项目；客户端请求没有项目筛选参数。</summary>
    private static Dictionary<string, object?> Project(RuntimeActor actor) => new() { ["yz_project_id"] = MetadataWorkbenchRules.ParseId(actor.ProjectId) };
    /// <summary>候选不暴露表结构、控件明细、SQL 或连接环境。</summary>
    private static ConfigurationCandidateOption Option(Dictionary<string, object?> row)
    { var id = SqlRowStore.Text(row, "id"); var name = SqlRowStore.Text(row, "name"); return new(id, name, id, name); }
    /// <summary>项目锁之后才读取对象当前行，所有父级都必须属于真实项目。</summary>
    private async Task<Dictionary<string, object?>> Owned(string table, long id, RuntimeActor actor, CancellationToken token,
        string? unavailable = null) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = MetadataWorkbenchRules.ParseId(actor.ProjectId) }, token)).SingleOrDefault()
        ?? throw (unavailable is null ? new UnauthorizedAccessException("字段或所属配置不存在或不属于当前项目。")
            : new BusinessRuleException(unavailable));
}
