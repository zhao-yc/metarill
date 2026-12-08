using Metarill.Core.Metadata;
using Metarill.Core.Contracts;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

[assembly: InternalsVisibleTo("Metarill.Metadata.Tests")]
[assembly: InternalsVisibleTo("Metarill.Cli")]
namespace Metarill.Runtime.Metadata;

/// <summary>仅布局参数前检可创建；尚未打开数据库事务，执行后错误不得借此声明安全重试。</summary>
public sealed class MetadataLayoutInputException:InvalidOperationException
{
    internal MetadataLayoutInputException(Exception error):base(error.Message,error){}
}

public sealed class MetadataRevisionConflictException() : InvalidOperationException("版本冲突：页面或字段配置已变化，请刷新后重试。");

/// <summary>只标记详情布局的存储异常，网页可返回固定提示，宿主仍保留原异常链。</summary>
public sealed class DetailLayoutStorageException : Exception
{
    internal DetailLayoutStorageException(DbException error) : base("详情布局读写失败，请稍后重试", error) { }
}
/// <summary>字段工作台用原业务回执区分权限拒绝与当前项目中未找到字段，保护真实归属。</summary>
public sealed class FieldWorkbenchAccessException(bool fieldMissing = false) : UnauthorizedAccessException("无权查看或维护当前表的字段配置")
{
    public bool FieldMissing { get; } = fieldMissing;
}
public sealed record MetadataRowsSnapshot(IReadOnlyList<Dictionary<string, object?>> Rows, string Revision);
public sealed record DetailLayoutGroup(string Key, string Name);
public sealed record DetailLayoutDefinition(int Version, string Mode, IReadOnlyList<DetailLayoutGroup> Groups);
internal sealed record DetailLayoutSave(long PageId, string Revision, DetailLayoutDefinition Layout, IReadOnlyDictionary<long, string> Fields);
internal sealed record MetadataPatch(long Id, IReadOnlyDictionary<string, object?> Values);

/// <summary>协调平台元数据聚合写入；锁、版本校验与所有字段更新在同一数据库事务内完成。</summary>
public sealed partial class MetadataWorkbenchBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization, MetadataRegistry registry, IIdGenerator ids, ConfigurationMutationObserver configurationMutations)
{
    private sealed record PageScope(Dictionary<string, object?> Project, Dictionary<string, object?> Page,
        Dictionary<string, object?> Table, List<Dictionary<string, object?>> Columns, List<Dictionary<string, object?>> Fields);
    private sealed record TableScope(Dictionary<string, object?> Project, Dictionary<string, object?> Table, List<Dictionary<string, object?>> Columns);

    /// <summary>布局、字段和版本从同一只读快照取值。</summary>
    public Task<object> DetailLayoutSnapshotAsync(JsonElement request, CancellationToken cancellationToken = default)
    {
        var pageId=ParseLayoutInput(()=>{MetadataWorkbenchRules.Object(request,"pageId");return MetadataWorkbenchRules.Id(request,"pageId");});
        return ReadDetailLayoutAsync(pageId, cancellationToken);
    }

    /// <summary>原布局按钮跳转前使用与编辑器一致的聚合校验，快照本身由编辑器重新读取。</summary>
    internal Task ValidateDetailLayoutOpenAsync(long pageId, CancellationToken cancellationToken) =>
        ReadDetailLayoutAsync(pageId, cancellationToken);

    private Task<object> ReadDetailLayoutAsync(long pageId, CancellationToken token)
    {
        RequireDetailLayoutAccess(writing: false);
        return RunDetailLayoutStorageAsync(() => store.Session.InReadSnapshotAsync(async () =>
            BuildLayoutSnapshot(await ReadPageScopeAsync(pageId, token, locking: false, pageUnavailable: MissingLayoutPage)),
            token), writing: false, token: token);
    }

    /// <summary>保存显式布局和完整字段归属，缺失字段、跨页字段或版本冲突均整体拒绝。</summary>
    public Task<object> SaveDetailLayoutAsync(JsonElement request, CancellationToken cancellationToken = default)
    {
        var input=ParseLayoutInput(()=>MetadataWorkbenchRules.LayoutSave(request));
        var actor = RequireDetailLayoutAccess(writing: true);
        return RunDetailLayoutStorageAsync(() => store.Session.InTransactionAsync(async () =>
        {
            var scope = await ReadPageScopeAsync(input.PageId, cancellationToken, pageUnavailable: MissingLayoutPage);
            RequireRevision(input.Revision, PageRevision(scope));
            var currentIds = scope.Fields.Select(row => SqlRowStore.Id(row)).ToHashSet();
            if (!currentIds.SetEquals(input.Fields.Keys)) throw new InvalidOperationException("布局字段必须完整且属于当前页面，请刷新后重试。");
            foreach (var field in scope.Fields)
                if(await store.UpdateAsync("config_page_column",SqlRowStore.Id(field),Audit(new(){["detail_group_key"]=input.Fields[SqlRowStore.Id(field)]},actor),cancellationToken)!=1)
                    throw new InvalidOperationException("详情布局字段已变化，请刷新后重试。");
            if(await store.UpdateAsync("config_page",input.PageId,Audit(new(){["detail_layout"]=JsonSerializer.Serialize(input.Layout,JsonDefaults.Options)},actor),cancellationToken)!=1)
                throw new InvalidOperationException("详情布局页面已变化，请刷新后重试。");
            return BuildLayoutSnapshot(await ReadPageScopeAsync(input.PageId, cancellationToken, pageUnavailable: MissingLayoutPage));
        }, cancellationToken), writing: true, token: cancellationToken);
    }

    /// <summary>已登录的网页账号使用布局读写专属提示，管理员判定仍基于宿主建立的身份。</summary>
    internal RuntimeActor RequireDetailLayoutAccess(bool writing)
    {
        var identity = authorization.RequireIdentity();
        if (identity.GrantId is null && !identity.Actor.IsAdministrator)
            throw new BusinessRuleException(writing
                ? "详情布局需要页面与页面字段配置的更新权限" : "详情布局需要页面与页面字段配置的查询权限");
        return authorization.RequireAdministrator();
    }

    private static BusinessRuleException MissingLayoutPage() => new("配置页面不存在或已删除");

    /// <summary>读取可直接提示重试，写入仅在确认提交前已回滚时给出同样的提示。</summary>
    private static async Task<object> RunDetailLayoutStorageAsync(Func<Task<object>> execute, bool writing, CancellationToken token)
    {
        try { return await execute(); }
        catch (DbException error) when (!token.IsCancellationRequested && (!writing || DatabaseSession.WasRolledBackBeforeCommit(error)))
        { throw new DetailLayoutStorageException(error); }
    }

    /// <summary>只包装纯输入解析，数据库操作和提交异常不能被重新分类为参数前检失败。</summary>
    private static T ParseLayoutInput<T>(Func<T> parse)
    {
        try{return parse();}
        catch(Exception error) when(error is InvalidOperationException or ArgumentException or System.Text.Json.JsonException or FormatException or OverflowException)
        {throw new MetadataLayoutInputException(error);}
    }

    /// <summary>沿用原字段工作台的显示字段与标志名，响应另带用于并发校验的版本。</summary>
    public Task<MetadataRowsSnapshot> PageFieldsAsync(string pageId, CancellationToken cancellationToken = default) => InMetadataTransactionAsync(async () =>
    {
        var scope = await ReadPageScopeAsync(MetadataWorkbenchRules.ParseId(pageId), cancellationToken);
        return new MetadataRowsSnapshot(FieldRows(scope), PageRevision(scope));
    }, cancellationToken);

    /// <summary>批量只写声明的标志与布局组；先验证所有原记录，再执行任何更新。</summary>
    public Task<MetadataRowsSnapshot> SavePageFieldsAsync(JsonElement request, string? revision, CancellationToken cancellationToken = default)
    {
        var patches = MetadataWorkbenchRules.PageFieldPatches(request);
        MetadataWorkbenchRules.Revision(revision);
        return InMetadataTransactionAsync(async () =>
        {
            await LockProjectAsync(cancellationToken);
            var first = await FindOwnedRowAsync("config_page_column", patches[0].Id, true, cancellationToken);
            var pageId = SqlRowStore.Id(first, "config_page_id");
            var scope = await ReadPageScopeAsync(pageId, cancellationToken);
            RequireRevision(revision, PageRevision(scope));
            var fields = scope.Fields.ToDictionary(row => SqlRowStore.Id(row));
            var changes = patches.ToDictionary(patch => patch.Id, patch => patch.Values);
            var editMappings = scope.Fields
                .Where(field => ConfigurationFieldVisibilityRules.Edits(field, changes.GetValueOrDefault(SqlRowStore.Id(field))))
                .ToArray();
            var editColumns = editMappings.Select(field => SqlRowStore.Id(field, "config_column_id")).ToHashSet();
            var functionForm = ConfigurationPageDefaults.IsFunctionTable(scope.Table);
            var activeConditions = scope.Columns.Where(row => editColumns.Contains(SqlRowStore.Id(row))).ToArray();
            var groups = ReadLayout(scope.Page).Groups.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            var actor = authorization.RequireAdministrator();
            var publishing = new HashSet<long>();
            var hiding = new HashSet<long>();
            foreach (var patch in patches)
            {
                if (!fields.TryGetValue(patch.Id, out var field)) throw new InvalidOperationException("不能跨页面或项目批量修改字段。");
                if (patch.Values.TryGetValue("detail_group_key", out var key) && key is string text && text.Length > 0 && !groups.Contains(text)) throw new InvalidOperationException("字段引用了不存在的布局标签。");
                var wasVisible = ConfigurationSelectionRules.PublishesDisplay(field);
                var willBeVisible = ConfigurationSelectionRules.PublishesDisplay(field, patch.Values);
                var column = SqlRowStore.Id(field, "config_column_id");
                // 批量工作台绕过逐行观察器。在写入前验证本次启用的筛选及其历史默认值。
                if (!functionForm && patch.Values.TryGetValue("is_in_filter", out var filter) && Equals(filter, 1))
                {
                    var mapping = MetadataRepository.DecodeRow<PageColumnMetadata>(field);
                    if (!mapping.IsListFilterEnabled())
                    {
                        mapping.Extra["isInFilter"] = JsonSerializer.SerializeToElement(1);
                        var definition = MetadataRepository.DecodeRow<ColumnMetadata>(
                            scope.Columns.Single(row => SqlRowStore.Id(row) == column));
                        MetadataFilterDefault.Validate(definition, mapping);
                    }
                }
                // 启用原详情时，批量入口与逐行保存使用同一默认值规则。
                if (patch.Values.TryGetValue("is_in_edit", out var edit) && Equals(edit, 1))
                {
                    var mapping = MetadataRepository.DecodeRow<PageColumnMetadata>(field);
                    if (!mapping.IsVisibleInEdit())
                    {
                        mapping.Extra["isInEdit"] = JsonSerializer.SerializeToElement(1);
                        await ConfigurationFormDefaultRules.RequireAsync(store,
                            MetadataRepository.DecodeRow<TableMetadata>(scope.Table),
                            MetadataRepository.DecodeRow<PageMetadata>(scope.Page),
                            MetadataRepository.DecodeRow<ColumnMetadata>(scope.Columns.Single(row => SqlRowStore.Id(row) == column)),
                            mapping, cancellationToken);
                    }
                }
                if (wasVisible && !willBeVisible) hiding.Add(column);
                if (!wasVisible && willBeVisible) publishing.Add(column);
            }
            var projectId = SqlRowStore.Id(scope.Project);
            if (functionForm)
                await ConfigurationFunctionFormRules.RequireRetainedInputsAsync(store, projectId, scope.Page, scope.Table,
                    scope.Columns, scope.Fields.Where(field => ConfigurationFieldVisibilityRules.Edits(field)), editMappings, cancellationToken);
            var buttons = (await ConfigurationButtonVisibilityRules.ReadAsync(store, projectId,
                hiding.Count == 0 ? [] : [pageId], cancellationToken))[pageId];
            var retained = await ConfigurationCascadeRules.RequireRetainedCrossTablePageDisplayAsync(store, projectId,
                pageId, hiding, publishing, cancellationToken, buttons, editColumns);
            foreach (var column in hiding)
            {
                var dependency = scope.Columns.Single(row => SqlRowStore.Id(row) == column);
                if (!retained.Contains(column))
                {
                    if (!functionForm)
                    {
                        ConfigurationPageReadOnlyRules.RequireUnusedMapping(scope.Page, dependency);
                        ConfigurationFieldVisibilityRules.RequireUnusedMapping(scope.Page, dependency, activeConditions);
                        ConfigurationButtonVisibilityRules.RequireUnused(buttons, new(dependency));
                    }
                    await ConfigurationSelectionRules.RequireUnusedPageDisplayAsync(store, projectId, pageId, column, cancellationToken);
                }
                if (!functionForm)
                    await ConfigurationFieldVisibilityRules.RequireRetainedImplicitNameAsync(store,
                        projectId, scope.Page, scope.Table, dependency, scope.Columns, activeConditions, buttons, cancellationToken);
            }
            await ConfigurationCascadeRules.RequireUniqueDictionaryProjectionAsync(store, SqlRowStore.Id(scope.Project), pageId,
                publishing, cancellationToken, hiding);
            // 工作台按整批保存后的可读映射复核级联联接，避免成功隐藏其它页面仍在读取的字典副列。
            if (scope.Columns.Any(column => hiding.Contains(SqlRowStore.Id(column)) &&
                MetadataWorkbenchRules.StoredFlag(column.GetValueOrDefault("is_join_column")) == 1))
            {
                var replacements = patches.ToDictionary(patch => patch.Id.ToString(CultureInfo.InvariantCulture), patch =>
                {
                    var row = new Dictionary<string, object?>(fields[patch.Id]);
                    foreach (var (key, value) in patch.Values) row[key] = value;
                    return (PageColumnMetadata?)MetadataRepository.DecodeRow<PageColumnMetadata>(row);
                }, StringComparer.Ordinal);
                await ConfigurationJoinRules.RequirePageFieldChangesAsync(store, projectId, replacements, cancellationToken);
            }
            foreach (var patch in patches)
            {
                var field = fields[patch.Id];
                // 原工作台提交整页。等值标志保留原存储与审计，显式写入的空串或 0 仍区别于已存 null。
                var unchanged = patch.Values.All(pair => field.GetValueOrDefault(pair.Key) is { } value &&
                    (pair.Value is int flag ? MetadataWorkbenchRules.StoredFlag(value) == flag : Equals(value, pair.Value)));
                if (unchanged) continue;

                var values = Audit(patch.Values.ToDictionary(pair => pair.Key, pair => pair.Value), actor);
                if (await store.UpdateAsync("config_page_column", patch.Id, values, cancellationToken) != 1)
                    throw new MetadataRevisionConflictException();
            }
            var next = await ReadPageScopeAsync(pageId, cancellationToken);
            return new MetadataRowsSnapshot(FieldRows(next), PageRevision(next));
        }, cancellationToken);
    }

    /// <summary>列排序只读取当前项目表下的字段，不执行客户端传入的表名或 SQL。</summary>
    public Task<MetadataRowsSnapshot> ColumnOrderAsync(string tableId, CancellationToken cancellationToken = default) => InMetadataTransactionAsync(async () =>
    {
        var scope = await ReadTableScopeAsync(MetadataWorkbenchRules.ParseId(tableId), cancellationToken);
        return new MetadataRowsSnapshot(ColumnRows(scope), TableRevision(scope));
    }, cancellationToken);

    /// <summary>按原列排序协议生成规范序号，在当前表版本与事务内同步页面字段缓存。</summary>
    public Task<MetadataRowsSnapshot> SaveColumnOrderAsync(JsonElement request, string? revision, CancellationToken cancellationToken = default)
    {
        var patches = MetadataWorkbenchRules.ColumnOrderPatches(request);
        MetadataWorkbenchRules.Revision(revision);
        return InMetadataTransactionAsync(async () =>
        {
            await LockProjectAsync(cancellationToken);
            var tableId = await ReadSortFieldTableAsync(patches[0].Id, cancellationToken);
            var scope = await ReadTableScopeAsync(tableId, cancellationToken);
            RequireRevision(revision, TableRevision(scope));
            var ids = scope.Columns.Select(row => SqlRowStore.Id(row)).ToHashSet();
            if (patches.FirstOrDefault(patch => !ids.Contains(patch.Id)) is { } invalid)
            {
                // 仅在当前项目区分失效字段与同项目其他表的字段，归属校验通过前不写入。
                await ReadSortFieldTableAsync(invalid.Id, cancellationToken);
                throw new InvalidOperationException("只能排序同一表的字段");
            }
            var actor = authorization.RequireAdministrator();
            var projectId = SqlRowStore.Id(scope.Project);
            // OrderBy 是稳定排序，同号保持工作台提交顺序。数据库只保存规范序号。
            var ordered = patches.OrderBy(patch => (int)patch.Values["sort_no"]!).ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                var id = ordered[index].Id;
                var values = Audit(new() { ["sort_no"] = checked((index + 1) * 10) }, actor);
                if (await store.UpdateAsync("config_column", id, values, cancellationToken) != 1)
                    throw new InvalidOperationException($"字段排序保存失败：{id}");
                await configurationMutations.SynchronizeColumnOrderDerivedAsync(id, projectId, cancellationToken);
            }
            var next = await ReadTableScopeAsync(tableId, cancellationToken);
            return new MetadataRowsSnapshot(ColumnRows(next), TableRevision(next));
        }, cancellationToken);
    }

    /// <summary>按当前项目读取排序字段，逻辑删除及跨项目记录与缺失记录共用原回执。</summary>
    private async Task<long> ReadSortFieldTableAsync(long fieldId, CancellationToken token)
    {
        var field = await FindOwnedRowAsync("config_column", fieldId, true, token,
            () => new InvalidOperationException(FormattableString.Invariant($"排序字段不存在：{fieldId}")));
        var tableId = SqlRowStore.Id(field, "config_table_id");
        if (tableId <= 0) throw new InvalidOperationException("排序字段缺少所属表");
        return tableId;
    }

    /// <summary>在打开数据库事务前拒绝非管理员入口。
    /// </summary>
    private Task<T> InMetadataTransactionAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    { authorization.RequireAdministrator(); return store.Session.InTransactionAsync(operation, cancellationToken); }

    /// <summary>每条聚合先锁当前项目行，锁定身份来自服务端认证上下文。</summary>
    private Task<Dictionary<string, object?>> LockProjectAsync(CancellationToken cancellationToken, Func<Exception>? unavailable = null) =>
        ReadProjectAsync(true, cancellationToken, unavailable);

    private async Task<Dictionary<string, object?>> ReadProjectAsync(bool locking, CancellationToken token, Func<Exception>? unavailable = null)
    {
        var actor = authorization.RequireAdministrator();
        var filters = new Dictionary<string, object?> { ["id"] = MetadataWorkbenchRules.ParseId(actor.ProjectId) };
        var rows = locking ? await store.ReadForUpdateAsync("yz_project", filters, token) : await store.ReadAsync("yz_project", filters, token);
        return rows.SingleOrDefault() ?? throw (unavailable?.Invoke() ?? new UnauthorizedAccessException("当前项目不存在。"));
    }
    /// <summary>按项目归属读取真实原记录，不能用客户端关联标识替换所有权。</summary>
    private async Task<Dictionary<string, object?>> FindOwnedRowAsync(string table, long id, bool locking, CancellationToken cancellationToken,
        Func<Exception>? unavailable = null)
    {
        var actor = authorization.RequireAdministrator();
        var filters = new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = MetadataWorkbenchRules.ParseId(actor.ProjectId) };
        var rows = locking ? await store.ReadForUpdateAsync(table, filters, cancellationToken) : await store.ReadAsync(table, filters, cancellationToken);
        return rows.SingleOrDefault() ?? throw (unavailable?.Invoke() ?? new InvalidOperationException("记录不存在或不属于当前项目。"));
    }
    /// <summary>页面、物理表、页面字段和原列共用归属校验，按调用方指定的事务方式读取。</summary>
    private async Task<PageScope> ReadPageScopeAsync(long pageId, CancellationToken token, bool locking = true,
        Func<Exception>? pageUnavailable = null)
    {
        var project = await ReadProjectAsync(locking, token);
        var page = await FindOwnedRowAsync("config_page", pageId, locking, token, pageUnavailable);
        var table = await FindOwnedRowAsync("config_table", SqlRowStore.Id(page, "config_table_id"), locking, token);
        var columns = await ReadChildrenAsync("config_column", "config_table_id", SqlRowStore.Id(table));
        var fields = await ReadChildrenAsync("config_page_column", "config_page_id", pageId);
        var projectId = authorization.RequireActor().ProjectId;
        var ownedColumns = columns.Where(row => SqlRowStore.Text(row, "yz_project_id") == projectId).Select(row => SqlRowStore.Id(row)).ToHashSet();
        if (fields.Any(row => SqlRowStore.Text(row, "yz_project_id") != projectId || !ownedColumns.Contains(SqlRowStore.Id(row, "config_column_id"))))
            throw new InvalidOperationException("页面字段的表或项目引用不一致。");
        return new(project, page, table, columns, fields);

        Task<List<Dictionary<string, object?>>> ReadChildrenAsync(string childTable, string key, long id)
        {
            var filter = new Dictionary<string, object?> { [key] = id };
            return locking ? store.ReadForUpdateAsync(childTable, filter, token) : store.ReadAsync(childTable, filter, token);
        }
    }
    /// <summary>锁定排序聚合并拒绝混入归属不一致的元数据。</summary>
    private async Task<TableScope> ReadTableScopeAsync(long tableId, CancellationToken cancellationToken, Func<Exception>? unavailable = null)
    {
        var project = await LockProjectAsync(cancellationToken, unavailable);
        var table = await FindOwnedRowAsync("config_table", tableId, true, cancellationToken, unavailable);
        var columns = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?> { ["config_table_id"] = tableId }, cancellationToken);
        if (columns.Any(row => SqlRowStore.Text(row, "yz_project_id") != authorization.RequireActor().ProjectId)) throw new InvalidOperationException("表字段的项目引用不一致。");
        return new(project, table, columns);
    }
    /// <summary>审计信息始终来自服务端身份，不接受客户端覆盖。</summary>
    private static Dictionary<string, object?> Audit(Dictionary<string, object?> values, RuntimeActor actor)
    { values["update_time"] = BusinessCalendar.Now; values["update_manager_id"] = actor.AccountId; return values; }
    /// <summary>显式版本不一致时阻断本次写入。</summary>
    private static void RequireRevision(string? supplied, string actual)
    { MetadataWorkbenchRules.Revision(supplied); if (!string.Equals(supplied, actual, StringComparison.Ordinal)) throw new MetadataRevisionConflictException(); }
    /// <summary>页面版本覆盖布局、字段及其原列定义。</summary>
    private static string PageRevision(PageScope scope) => Hash(new[] { scope.Page, scope.Table }.Concat(scope.Columns.OrderBy(row => SqlRowStore.Id(row))).Concat(scope.Fields.OrderBy(row => SqlRowStore.Id(row))));
    /// <summary>表排序版本覆盖该表全部活动列。</summary>
    private static string TableRevision(TableScope scope) => Hash(new[] { scope.Table }.Concat(scope.Columns.OrderBy(row => SqlRowStore.Id(row))));
    /// <summary>哈希包含原始记录，键和记录顺序固定，不依赖进程内状态。</summary>
    private static string Hash(IEnumerable<Dictionary<string, object?>> rows) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows.Select(row => row.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value)), JsonDefaults.Options)))).ToLowerInvariant();
    /// <summary>未配置布局沿用常显；已持久化的错误布局必须显式报错。</summary>
    private static DetailLayoutDefinition ReadLayout(Dictionary<string, object?> page)
    {
        var raw = SqlRowStore.Text(page, "detail_layout");
        if (string.IsNullOrWhiteSpace(raw)) return new(1, "none", []);
        try
        {
            using var document = JsonDocument.Parse(raw);
            return MetadataWorkbenchRules.Layout(document.RootElement);
        }
        catch (JsonException) { throw new BusinessRuleException("详情布局 JSON 格式无效"); }
    }
    /// <summary>详情布局只返回设计元数据，不读取业务表数据。</summary>
    private static object BuildLayoutSnapshot(PageScope scope)
    {
        // 原布局使用页面字段名称，排序取真实表字段。空排序先于有值，业务标识始终以字符串回传。
        var columns = scope.Columns.ToDictionary(row => SqlRowStore.Id(row));
        var fields = scope.Fields.Select(field =>
        {
            var column = columns[SqlRowStore.Id(field, "config_column_id")];
            return new
            {
                pageColumnId = SqlRowStore.Text(field, "id"),
                columnId = SqlRowStore.Text(column, "id"),
                name = field.GetValueOrDefault("name") as string,
                columnName = SqlRowStore.Text(column, "column_name"),
                sortNo = ColumnSortNo(column),
                isInEdit = MetadataWorkbenchRules.StoredFlag(field.GetValueOrDefault("is_in_edit")),
                detailGroupKey = SqlRowStore.Text(field, "detail_group_key")
            };
        }).OrderBy(field => field.sortNo).ThenBy(field => field.pageColumnId, StringComparer.Ordinal).ToArray();
        return new
        {
            pageId=SqlRowStore.Text(scope.Page,"id"),pageName=SqlRowStore.Text(scope.Page,"name"),revision=PageRevision(scope),detailLayout=ReadLayout(scope.Page),
            fields
        };
    }
    /// <summary>只投影工作台展示所需属性，字段顺序跟随原列排序。</summary>
    private static IReadOnlyList<Dictionary<string, object?>> FieldRows(PageScope scope)
    {
        var columns = scope.Columns.ToDictionary(row => SqlRowStore.Id(row));
        return scope.Fields.OrderBy(row => ColumnSortNo(columns[SqlRowStore.Id(row, "config_column_id")]))
            .ThenBy(row => SqlRowStore.Id(row)).Select(row =>
            {
                var column = columns[SqlRowStore.Id(row, "config_column_id")];
                var result = new Dictionary<string, object?>
                {
                    ["id"] = SqlRowStore.Text(row, "id"),
                    ["configColumnName"] = SqlRowStore.Text(column, "name"),
                    ["configColumnColumnName"] = SqlRowStore.Text(column, "column_name"),
                    ["sortNo"] = ColumnSortNo(column),
                    ["detailGroupKey"] = SqlRowStore.Text(row, "detail_group_key")
                };
                foreach (var (alias, physical) in MetadataWorkbenchRules.PageFlags) result[alias] = MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault(physical));
                return result;
            }).ToArray();
    }

    /// <summary>排序工作台不暴露连接或系统配置。</summary>
    private static IReadOnlyList<Dictionary<string, object?>> ColumnRows(TableScope scope) =>
        scope.Columns.OrderBy(row => ColumnSortNo(row)).ThenBy(row => SqlRowStore.Id(row)).Select(row => new Dictionary<string, object?>
        {
            ["id"] = SqlRowStore.Text(row, "id"),
            ["name"] = SqlRowStore.Text(row, "name"),
            ["columnName"] = SqlRowStore.Text(row, "column_name"),
            ["sortNo"] = ColumnSortNo(row)
        }).ToArray();

    /// <summary>保留 MySQL 升序的空值优先规则和原空排序号回显。</summary>
    private static int? ColumnSortNo(IReadOnlyDictionary<string, object?> column) =>
        column.GetValueOrDefault("sort_no") is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : null;
}

/// <summary>显式解析工作台白名单；null、缺失与不合法类型不作隐式默认或脚本求值。</summary>
internal static class MetadataWorkbenchRules
{
    internal static readonly IReadOnlyDictionary<string, string> PageFlags = new Dictionary<string, string>(StringComparer.Ordinal)
    { ["isInGrid"]="is_in_grid", ["isInEdit"]="is_in_edit", ["isMust"]="is_must", ["isReadOnly"]="is_read_only", ["isInFilter"]="is_in_filter", ["isImportant"]="is_important", ["isPrint"]="is_print" };
    /// <summary>对象只允许明确键名，重复键不能覆盖校验值。</summary>
    internal static void Object(JsonElement value, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("请求必须是对象。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject()) if (!seen.Add(property.Name) || !allowed.Contains(property.Name, StringComparer.Ordinal)) throw new InvalidOperationException("请求包含重复或不允许的字段：" + property.Name);
    }
    /// <summary>标识只接受正整数，禁止表达式或科学记数。</summary>
    internal static long ParseId(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : throw new InvalidOperationException("标识必须为有效正整数。");
    /// <summary>工具入参中的无效标识属于明确拒绝，按参数错误返回。</summary>
    internal static long ParseToolId(string? value)
    {
        try { return ParseId(value); }
        catch (InvalidOperationException error) { throw new ArgumentException(error.Message, error); }
    }
    /// <summary>读取显式提交的字符串或数字标识。</summary>
    internal static long Id(JsonElement row, string field) => row.TryGetProperty(field, out var value) && value.ValueKind is JsonValueKind.Number or JsonValueKind.String ? ParseId(value.ToString()) : throw new InvalidOperationException("缺少有效标识：" + field);
    /// <summary>原字段工作台把缺省、显式空值和空白输入视为未选择标识。</summary>
    internal static bool MissingId(JsonElement row, string field) =>
        !row.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null ||
        value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString());
    /// <summary>缺失和null不能隐式变成空字符串。</summary>
    internal static string Text(JsonElement row, string field) => row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidOperationException("缺少字符串字段或显式null不被允许：" + field);
    /// <summary>版本必须来自服务端快照的确定性哈希。</summary>
    internal static void Revision(string? value) { if (value is null || value.Length!=64 || !Regex.IsMatch(value, "^[a-f0-9]{64}$")) throw new InvalidOperationException("缺少有效版本，请先读取快照。"); }
    /// <summary>统一数据库标志的数字、布尔和空值表示。</summary>
    internal static int StoredFlag(object? value) => value is null ? 0 : value is bool flag ? (flag ? 1 : 0) : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    /// <summary>只接受版本1布局、唯一标签标识与有效名称。</summary>
    internal static DetailLayoutDefinition Layout(JsonElement value)
    {
        var layout=DetailLayoutConfiguration.Parse(value);
        return new(layout.Version,layout.Mode,layout.Groups.Select(group=>new DetailLayoutGroup(group.Key,group.Name)).ToArray());
    }
    /// <summary>完整解析保存聚合，字段只能引用本次定义中的标签。</summary>
    internal static DetailLayoutSave LayoutSave(JsonElement request)
    {
        Object(request, "pageId", "revision", "detailLayout", "fields");
        var id = Id(request, "pageId"); var revision = Text(request, "revision"); Revision(revision);
        if (!request.TryGetProperty("detailLayout", out var layout)) throw new InvalidOperationException("缺少布局定义。");
        var definition = Layout(layout); var keys = definition.Groups.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        if (!request.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("缺少完整的布局字段集合。");
        var result = new Dictionary<long, string>();
        foreach (var field in fields.EnumerateArray())
        {
            Object(field, "pageColumnId", "detailGroupKey"); var fieldId = Id(field, "pageColumnId"); var key = Text(field, "detailGroupKey");
            if (key.Length > 0 && !keys.Contains(key)) throw new InvalidOperationException("字段引用了不存在的布局标签。");
            if (!result.TryAdd(fieldId, key)) throw new InvalidOperationException("布局字段标识不能重复。");
        }
        return new(id, revision, definition, result);
    }
    /// <summary>字段排序只接受 ID 和整数顺序，按原工作台区分整批和单项输入问题。</summary>
    internal static IReadOnlyList<MetadataPatch> ColumnOrderPatches(JsonElement request)
    {
        if (request.ValueKind == JsonValueKind.Null || request.ValueKind == JsonValueKind.Array && request.GetArrayLength() == 0)
            throw new InvalidOperationException("字段排序列表不能为空");
        if (request.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("批量修改必须是非空数组。");
        var result = new List<MetadataPatch>();
        var ids = new HashSet<long>();
        const string requiredFields = "每个排序字段必须提供 ID 和排序号";
        foreach (var row in request.EnumerateArray())
        {
            if (row.ValueKind == JsonValueKind.Null) throw new InvalidOperationException(requiredFields);
            Object(row, "id", "sortNo");
            if (MissingId(row, "id") || !row.TryGetProperty("sortNo", out var value) || value.ValueKind == JsonValueKind.Null)
                throw new InvalidOperationException(requiredFields);
            var id = Id(row, "id");
            if (!ids.Add(id)) throw new InvalidOperationException(FormattableString.Invariant($"字段排序 ID 重复：{id}"));
            if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) ||
                !int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sort))
                throw new InvalidOperationException("排序必须是有效32位整数，不能省略或清空。");
            result.Add(new(id, new Dictionary<string, object?> { ["sort_no"] = sort }));
        }
        return result;
    }

    /// <summary>页面字段批量按固定标志白名单构造独立补丁，不修改原始请求对象。</summary>
    internal static IReadOnlyList<MetadataPatch> PageFieldPatches(JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Array || request.GetArrayLength() == 0) throw new InvalidOperationException("批量修改必须是非空数组。");
        var result = new List<MetadataPatch>(); var ids = new HashSet<long>();
        foreach (var row in request.EnumerateArray())
        {
            Object(row, ["id", "detailGroupKey", .. PageFlags.Keys]);
            var id = Id(row, "id"); if (!ids.Add(id)) throw new InvalidOperationException("批量标识不能重复。");
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in row.EnumerateObject())
            {
                if (property.Name == "id") continue;
                if (property.Name == "detailGroupKey") { values["detail_group_key"] = Text(row, property.Name); continue; }
                var text = property.Value.ValueKind == JsonValueKind.True ? "1" : property.Value.ValueKind == JsonValueKind.False ? "0" : property.Value.ToString();
                if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.String or JsonValueKind.Number) || text is not ("0" or "1")) throw new InvalidOperationException("字段标志只接受0或1，不能清空：" + property.Name);
                values[PageFlags[property.Name]] = int.Parse(text, CultureInfo.InvariantCulture);
            }
            result.Add(new(id, values));
        }
        return result;
    }
}
