using Metarill.Core.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Core.Persistence;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

public sealed record IndexColumnOption(string ConfigColumnId, string ColumnName, string Label, bool SystemColumn);
public sealed record IndexWorkbenchColumn(string Id, string ConfigColumnId, string ColumnName, int SortNo, string SortDirection);
public sealed record IndexWorkbenchIndex(string Id, string IndexName, string IndexType, int IsEnabled, IReadOnlyList<IndexWorkbenchColumn> Columns);
public sealed record IndexWorkbenchSnapshot(string ConfigTableId, string ConfigTableName, string TableName, IReadOnlyList<IndexColumnOption> ColumnOptions, IReadOnlyList<IndexWorkbenchIndex> Indexes, string Revision);

/// <summary>沿用索引工作台完整列表协议；只原子维护托管元数据，绝不执行业务库DDL。</summary>
public sealed partial class IndexWorkbenchBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization, IIdGenerator ids)
{
    private sealed record Scope(Dictionary<string, object?> Project, Dictionary<string, object?> Table, List<Dictionary<string, object?>> Columns,
        List<Dictionary<string, object?>> Indexes, List<Dictionary<string, object?>> IndexColumns, IReadOnlyList<Dictionary<string,object?>> PhysicalIndexColumns)
    {
        public IEnumerable<Dictionary<string, object?>> IndexableColumns => PhysicalIndexColumns.Where(SupportsFullColumnIndex);
    }

    /// <summary>读取也使用项目到表的固定聚合锁，版本和完整列表来自同一代记录。</summary>
    public Task<IndexWorkbenchSnapshot> SnapshotAsync(JsonElement request, CancellationToken cancellationToken = default,
        bool reportMissingRecords = false)
    {
        var tableId = IndexWorkbenchRules.TableId(request, "configTableId");
        RequireAdministrator();
        return store.Session.InTransactionAsync(async () => Snapshot(await ReadScopeAsync(tableId, cancellationToken, reportMissingRecords)), cancellationToken);
    }

    /// <summary>先完整校验所有索引及其字段再写入；任何一项失败均保留整个原聚合。</summary>
    public Task<IndexWorkbenchSnapshot> SaveAsync(JsonElement request, string? revision = null,
        CancellationToken cancellationToken = default, bool reportMissingRecords = false)
    {
        var input = IndexWorkbenchRules.Parse(request, revision); var actor = RequireAdministrator();
        return store.Session.InTransactionAsync(async () =>
        {
            var scope = await ReadScopeAsync(input.TableId, cancellationToken, reportMissingRecords);
            if (input.Revision != Revision(scope)) throw new MetadataRevisionConflictException();
            await ApplyLockedAsync(scope, input.Indexes, replaceAll: true, actor, cancellationToken);
            var updated = await ReadLockedScopeAsync(input.TableId, scope.Project, cancellationToken);
            await RequireRetainedNodeIndexesAsync(scope, cancellationToken, updated);
            return Snapshot(updated);
        }, cancellationToken);
    }

    /// <summary>网页登录入口和 MCP 共用单项删除，在项目锁内注销真实索引及其从属字段。</summary>
    public Task<long> DeleteIndexAsync(string? indexId, CancellationToken token, bool reportMissingRecords = false)
    {
        var actor = RequireAdministrator();
        if (string.IsNullOrWhiteSpace(indexId)) throw new ArgumentException("索引配置ID不能为空");
        var id = MetadataWorkbenchRules.ParseToolId(indexId);
        return store.Session.InTransactionAsync(async () =>
        {
            var project = await LockProjectAsync(actor, token);
            var rows = await store.ReadProjectedAsync("config_index", ["config_table_id"],
                new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = SqlRowStore.Id(project) }, token);
            var row = rows.SingleOrDefault() ??
                throw UnavailableIndex(id, reportMissingRecords, "索引不存在或不属于当前项目。");
            var scope = await ReadLockedScopeAsync(SqlRowStore.Id(row, "config_table_id"), project, token, reportMissingRecords);
            RequireManagedTarget(scope, id, reportMissingRecords);
            foreach (var column in scope.IndexColumns.Where(column => SqlRowStore.Id(column, "config_index_id") == id))
                await MarkDeletedAsync("config_index_column", SqlRowStore.Id(column), actor, token);
            await MarkDeletedAsync("config_index", id, actor, token);
            await RequireRetainedNodeIndexesAsync(scope, token);
            return id;
        }, token);
    }

    /// <summary>用项目锁下的索引最终状态复核业务键，同批替换唯一索引时按最终集合判断。</summary>
    private async Task RequireRetainedNodeIndexesAsync(Scope previous, CancellationToken token, Scope? updated = null)
    {
        if (!previous.Indexes.Any(index => Flag(index, "is_unique"))) return;
        var table = MetadataRepository.DecodeRow<TableMetadata>(previous.Table);
        updated ??= await ReadLockedScopeAsync(SqlRowStore.Id(previous.Table), previous.Project, token);
        await ConfigurationCascadeRules.RequireRetainedNodeIndexesAsync(store, SqlRowStore.Id(previous.Project), table,
            Catalog(previous), Catalog(updated), token);

        MetadataCatalog Catalog(Scope scope) => new()
        {
            YzProjectId = table.YzProjectId,
            ConfigTables = [table],
            ConfigColumns = scope.Columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToList(),
            ConfigIndexes = scope.Indexes.Select(MetadataRepository.DecodeRow<JsonElement>).ToList(),
            ConfigIndexColumns = scope.IndexColumns.Select(MetadataRepository.DecodeRow<JsonElement>).ToList()
        };
    }

    /// <summary>实际目标必须在锁住的当前表内且属于业务托管索引。</summary>
    private static void RequireManagedTarget(Scope scope, long id, bool reportMissingRecords = false)
    {
        var target = scope.Indexes.SingleOrDefault(row => SqlRowStore.Id(row) == id)
            ?? throw UnavailableIndex(id, reportMissingRecords, "索引不存在或不属于当前配置表。");
        if (!IsManaged(target)) throw new BusinessRuleException("只能修改或删除业务托管索引。");
    }

    /// <summary>原网页只回显已校验的请求 ID，不跨项目探查索引是否存在。</summary>
    private static Exception UnavailableIndex(long id, bool reportMissingRecords, string denied) => reportMissingRecords
        ? new BusinessRuleException($"索引配置不存在：{id.ToString(CultureInfo.InvariantCulture)}")
        : new UnauthorizedAccessException(denied);

    /// <summary>锁后校验并应用索引。全量工作台与原单索引工具共用物理列、名称和序号规则。</summary>
    private async Task<IReadOnlyList<long>> ApplyLockedAsync(Scope scope, IReadOnlyList<IndexWorkbenchRules.Index> indexes,
        bool replaceAll, RuntimeActor actor, CancellationToken cancellationToken)
    {
        var existing = scope.Indexes.Where(IsManaged).ToDictionary(row => SqlRowStore.Id(row));
        var targetIds = indexes.Where(index => index.Id.HasValue).Select(index => index.Id!.Value).ToHashSet();
        var names = scope.Indexes.Where(row => !IsManaged(row) || (!replaceAll && !targetIds.Contains(SqlRowStore.Id(row))))
            .Select(row => SqlRowStore.Text(row, "index_name")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = scope.PhysicalIndexColumns.ToDictionary(row => SqlRowStore.Id(row));
        var byName = columns.Values.ToDictionary(row => SqlRowStore.Text(row, "column_name"), StringComparer.OrdinalIgnoreCase);
        var childRows = scope.IndexColumns.ToDictionary(row => SqlRowStore.Id(row));
        var usedIndexes = new HashSet<long>(); var usedChildren = new HashSet<long>();
        var normalized = new List<(IndexWorkbenchRules.Index Index, List<(IndexWorkbenchRules.Column Input, Dictionary<string, object?> Physical)> Columns)>();
        var proposed = new List<(long? Id, IndexSchema Definition)>();
        foreach (var index in indexes)
        {
            if (!names.Add(index.Name)) throw Reject("同一表内索引名不能重复（不区分大小写）。");
            if (index.Id is { } indexId && (!existing.ContainsKey(indexId) || !usedIndexes.Add(indexId))) throw Reject("索引ID重复或不属于当前表的托管索引。");
            var currentColumns = new List<(IndexWorkbenchRules.Column, Dictionary<string, object?>)>(); var physicalIds = new HashSet<long>();
            foreach (var column in index.Columns)
            {
                if (column.Id is { } childId && (!usedChildren.Add(childId) || index.Id is null || !childRows.TryGetValue(childId, out var child) || SqlRowStore.Id(child, "config_index_id") != index.Id))
                    throw Reject("索引字段ID重复或不属于当前索引，不能跨索引移动。");
                Dictionary<string, object?>? physical;
                if (column.ColumnId is { } columnId)
                {
                    if (!columns.TryGetValue(columnId, out physical)) throw Reject("索引只能引用当前表的合法物理字段。");
                    if (column.Name.Length > 0 && !SqlRowStore.Text(physical!, "column_name").Equals(column.Name, StringComparison.OrdinalIgnoreCase)) throw Reject("物理列名与配置字段ID不一致。");
                }
                else if (!byName.TryGetValue(column.Name, out physical)) throw Reject("系统列也必须在元数据中显式声明，不能凭名称构造物理列。");
                // 已有配置可关闭后修复。任何启用的索引都必须能声明为 MySQL 普通全列索引。
                if (index.Enabled == 1 && !SupportsFullColumnIndex(physical!))
                    throw Reject($"字段 {SqlRowStore.Text(physical!, "column_name")} 的存储类型不能直接用于普通全列索引。");
                if (!physicalIds.Add(SqlRowStore.Id(physical!))) throw Reject("同一索引不能重复引用字段。");
                currentColumns.Add((column, physical!));
            }
            normalized.Add((index, currentColumns));
            if (index.Enabled == 1)
            {
                proposed.Add((index.Id, new IndexSchema(index.Name, index.Type == "UNIQUE",
                    currentColumns.Select(part => SqlRowStore.Text(part.Item2, "column_name")).ToArray())
                {
                    Directions = index.Columns.Select(column => column.Direction).ToArray()
                }));
            }
        }
        if (FindNewDuplicate(scope, columns, proposed, usedIndexes, replaceAll) is { } conflict)
            throw Reject($"启用索引 {conflict.Proposed} 与 {conflict.Existing} 定义重复。");

        var savedIds = new List<long>(normalized.Count);
        foreach (var (index, references) in normalized)
        {
            var id = index.Id ?? ids.NextId();
            savedIds.Add(id);
            var values = new Dictionary<string, object?> { ["index_name"] = index.Name, ["index_type"] = index.Type, ["is_unique"] = index.Type == "UNIQUE" ? 1 : 0,
                ["is_enabled"] = index.Enabled, ["config_table_id"] = SqlRowStore.Id(scope.Table), ["config_table_name"] = SqlRowStore.Text(scope.Table, "name"),
                ["yz_project_id"] = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture), ["yz_project_name"] = SqlRowStore.Text(scope.Project, "name") };
            if (index.Id is null)
            {
                values["id"] = id;
                Created(values, actor);
                await store.InsertAsync("config_index", Audit(values, actor), cancellationToken);
            }
            else await UpdateChangedRowAsync("config_index", existing[id], values, actor, cancellationToken);
            foreach (var (column, physical) in references)
            {
                var childId = column.Id ?? ids.NextId();
                var child = new Dictionary<string, object?> { ["config_index_id"] = id, ["config_index_index_name"] = index.Name, ["config_column_id"] = SqlRowStore.Id(physical),
                    ["config_column_name"] = SqlRowStore.Text(physical, "name"), ["column_name"] = SqlRowStore.Text(physical, "column_name"), ["sort_no"] = column.SortNo, ["sort_direction"] = column.Direction,
                    ["yz_project_id"] = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture), ["yz_project_name"] = SqlRowStore.Text(scope.Project, "name") };
                if (column.Id is null)
                {
                    child["id"] = childId;
                    Created(child, actor);
                    await store.InsertAsync("config_index_column", Audit(child, actor), cancellationToken);
                }
                else await UpdateChangedRowAsync("config_index_column", childRows[childId], child, actor, cancellationToken);
            }
        }
        // 工作台替换完整托管列表，单索引工具仅替换目标索引的字段。两者都保留平台基础索引。
        foreach (var row in scope.IndexColumns.Where(row => !usedChildren.Contains(SqlRowStore.Id(row))))
        {
            var ownerId = SqlRowStore.Id(row, "config_index_id");
            var retainedIndex = usedIndexes.Contains(ownerId);
            if (!(replaceAll ? existing.ContainsKey(ownerId) : retainedIndex)) continue;
            await MarkDeletedAsync("config_index_column", SqlRowStore.Id(row), actor, cancellationToken,
                removedIndexId: retainedIndex ? null : ownerId);
        }
        if (replaceAll)
        {
            foreach (var indexId in existing.Keys.Where(id => !usedIndexes.Contains(id)))
                await MarkDeletedAsync("config_index", indexId, actor, cancellationToken, removedIndexId: indexId);
        }
        return savedIds;

        InvalidOperationException Reject(string message) =>
            replaceAll ? new InvalidOperationException(message) : new BusinessRuleException(message);
    }

    /// <summary>在项目锁内比较最终启用的物理定义，允许保留同一条历史定义及关闭重复项。</summary>
    private static (string Proposed, string Existing)? FindNewDuplicate(Scope scope,
        IReadOnlyDictionary<long, Dictionary<string, object?>> columns, IReadOnlyList<(long? Id, IndexSchema Definition)> proposed,
        IReadOnlySet<long> supplied, bool replaceAll)
    {
        if (proposed.Count == 0) return null;
        var parts = scope.IndexColumns.ToLookup(row => SqlRowStore.Id(row, "config_index_id"));
        var previous = new Dictionary<long, IndexSchema>();
        var retained = new List<IndexSchema>();
        foreach (var row in scope.Indexes.Where(row => Flag(row, "is_enabled")))
        {
            var id = SqlRowStore.Id(row);
            var members = parts[id].OrderBy(part => SqlRowStore.Id(part, "sort_no")).ToArray();
            var fields = members.Select(member => columns.GetValueOrDefault(SqlRowStore.Id(member, "config_column_id"))).ToArray();
            var directions = members.Select(member =>
            {
                var direction = SqlRowStore.Text(member, "sort_direction");
                return direction.Length == 0 ? "ASC" : direction.ToUpperInvariant();
            }).ToArray();
            // 遗留未能还原的定义留给原字段校验及修复入口。
            if (members.Length == 0 || fields.Any(field => field is null) ||
                directions.Any(direction => direction is not ("ASC" or "DESC"))) continue;
            var definition = new IndexSchema(SqlRowStore.Text(row, "index_name"), Flag(row, "is_unique"),
                fields.Select(field => SqlRowStore.Text(field!, "column_name")).ToArray()) { Directions = directions };
            previous.Add(id, definition);
            if (!IsManaged(row) || !replaceAll && !supplied.Contains(id)) retained.Add(definition);
        }

        var final = retained.Concat(proposed.Select(item => item.Definition)).OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
        foreach (var (id, definition) in proposed)
        {
            if (id is { } oldId && previous.TryGetValue(oldId, out var old) && definition.HasSameDefinition(old)) continue;
            var duplicate = final.FirstOrDefault(item => !ReferenceEquals(item, definition) && definition.HasSameDefinition(item));
            if (duplicate is not null) return (definition.Name, duplicate.Name);
        }
        return null;
    }

    /// <summary>无变化时保留审计和版本；有变化时必须写中锁定行，否则整个索引保存回滚。</summary>
    private async Task UpdateChangedRowAsync(string table, IReadOnlyDictionary<string, object?> current,
        Dictionary<string, object?> values, RuntimeActor actor, CancellationToken token)
    {
        if (ConfigurationMaterializedValues.Same(current, values)) return;
        RecordWriteRejectedException.RequireOne(await store.UpdateAsync(table, SqlRowStore.Id(current), Audit(values, actor), token),
            RecordMutationOperation.Update);
    }

    /// <summary>逻辑删除必须命中一行。全量草稿移除整个索引时，零行回执使用锁定的索引标识。</summary>
    private async Task MarkDeletedAsync(string table, long id, RuntimeActor actor, CancellationToken token, long? removedIndexId = null)
    {
        var affected = await store.UpdateAsync(table, id, Audit(new() { ["delete_no"] = BusinessCalendar.Now }, actor), token);
        if (affected == 0 && removedIndexId is { } indexId)
            throw new BusinessRuleException($"索引配置删除失败：{indexId.ToString(CultureInfo.InvariantCulture)}");
        RecordWriteRejectedException.RequireOne(affected, RecordMutationOperation.Delete);
    }

    /// <summary>只接受真实认证上下文中的当前项目管理员；Agent不能借内部调用绕过能力白名单。</summary>
    private RuntimeActor RequireAdministrator()
    { var identity = authorization.RequireIdentity(); if (identity.GrantId is not null) throw new UnauthorizedAccessException("索引设计需要网页登录管理员身份。"); return authorization.RequireAdministrator(); }
    /// <summary>项目锁必须早于索引与配置表的对象锁。</summary>
    private async Task<Dictionary<string, object?>> LockProjectAsync(RuntimeActor actor, CancellationToken token)
    {
        var projectId = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
        return (await store.ReadForUpdateAsync("yz_project", new Dictionary<string, object?> { ["id"] = projectId }, token))
            .SingleOrDefault() ?? throw new UnauthorizedAccessException("当前项目不存在。");
    }

    private async Task<Scope> ReadScopeAsync(long tableId, CancellationToken token, bool reportMissingRecords) =>
        await ReadLockedScopeAsync(tableId, await LockProjectAsync(RequireAdministrator(), token), token, reportMissingRecords);

    /// <summary>项目之后按表、原字段、索引及索引字段加锁，并检查全部实际归属。</summary>
    private async Task<Scope> ReadLockedScopeAsync(long tableId, Dictionary<string, object?> project,
        CancellationToken cancellationToken, bool reportMissingRecords = false)
    {
        var projectId = SqlRowStore.Id(project);
        var table = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["id"] = tableId, ["yz_project_id"] = projectId }, cancellationToken)).SingleOrDefault();
        if (table is null)
        {
            if (reportMissingRecords) throw new BusinessRuleException("配置表不存在");
            throw new UnauthorizedAccessException("配置表不存在或不属于当前项目。");
        }
        if (Flag(table, "is_view") || Flag(table, "is_function_table")) throw new InvalidOperationException("视图或功能表不能配置实体索引。");
        Metarill.Core.Metadata.MetadataValidation.RequireIdentifier(SqlRowStore.Text(table, "table_name"));
        var columns = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?> { ["config_table_id"] = tableId }, cancellationToken);
        var indexes = await store.ReadForUpdateAsync("config_index", new Dictionary<string, object?> { ["config_table_id"] = tableId }, cancellationToken);
        var children = new List<Dictionary<string, object?>>();
        foreach (var index in indexes.OrderBy(row => SqlRowStore.Id(row))) children.AddRange(await store.ReadForUpdateAsync("config_index_column", new Dictionary<string, object?> { ["config_index_id"] = SqlRowStore.Id(index) }, cancellationToken));
        if (columns.Concat(indexes).Concat(children).Any(row => SqlRowStore.Id(row, "yz_project_id") != projectId)) throw new InvalidOperationException("索引聚合包含项目归属不一致的记录。");
        foreach (var column in columns) Metarill.Core.Metadata.MetadataValidation.RequireIdentifier(SqlRowStore.Text(column, "column_name"));
        if (columns.GroupBy(row => SqlRowStore.Text(row, "column_name"), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)) throw new InvalidOperationException("同表物理列名重复，请先修复元数据。");
        return new(project, table, columns, indexes, children, CompilePhysicalIndexColumns(table,columns));
    }
    /// <summary>候选只来自显式物理列；虚拟、联接和布局控件不属于可持久化本表字段。</summary>
    private static bool IsPhysical(Dictionary<string, object?> row) => !Flag(row, "is_virtual_column") && !Flag(row, "is_join_column") && SqlRowStore.Text(row, "control_kind") is not ("Title" or "Tab");
    /// <summary>候选与保存共用完整表的存储计划；同时保留原索引禁止联接/布局的稳定列限制。</summary>
    internal static IReadOnlyList<Dictionary<string,object?>> CompileIndexableColumns(Dictionary<string,object?> table,IReadOnlyList<Dictionary<string,object?>> rows)
        => CompilePhysicalIndexColumns(table, rows).Where(SupportsFullColumnIndex).ToArray();

    private static Dictionary<string,object?>[] CompilePhysicalIndexColumns(Dictionary<string,object?> table,
        IReadOnlyList<Dictionary<string,object?>> rows)
    {
        var definition=MetadataRepository.DecodeRow<TableMetadata>(table);var columns=rows.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();var storage=MetadataStoragePolicy.Compile(definition,columns);var physical=storage.PhysicalColumns.Select(column=>column.Id).ToHashSet(StringComparer.Ordinal);
        return rows.Where(row => IsPhysical(row) && physical.Contains(SqlRowStore.Text(row, "id"))).ToArray();
    }

    private static bool SupportsFullColumnIndex(Dictionary<string, object?> row) =>
        MySqlSchemaPlanner.SupportsFullColumnIndex(MetadataRepository.DecodeRow<ColumnMetadata>(row));
    private static bool IsManaged(Dictionary<string, object?> row) => IndexWorkbenchRules.Managed(SqlRowStore.Text(row, "index_name"));
    private static bool Flag(IReadOnlyDictionary<string, object?> row, string field) => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault(field)) != 0;
    /// <summary>响应投影保持原UI形状，系统列同样提供真实ID避免DDL引用悬空。</summary>
    private static IndexWorkbenchSnapshot Snapshot(Scope scope)
    {
        var options = scope.IndexableColumns.OrderBy(row => Convert.ToInt32(row.GetValueOrDefault("sort_no") ?? 0, CultureInfo.InvariantCulture)).ThenBy(row => SqlRowStore.Id(row))
            .Select(row => new IndexColumnOption(SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "column_name"), SqlRowStore.Text(row, "name") + "（" + SqlRowStore.Text(row, "column_name") + "）", IndexWorkbenchRules.SystemColumn(SqlRowStore.Text(row, "column_name")))).ToArray();
        var indexes = scope.Indexes.Where(IsManaged).OrderBy(row => SqlRowStore.Text(row, "index_name"), StringComparer.Ordinal).ThenBy(row => SqlRowStore.Id(row))
            .Select(row => new IndexWorkbenchIndex(SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "index_name"), SqlRowStore.Text(row, "index_type"), Convert.ToInt32(row["is_enabled"], CultureInfo.InvariantCulture),
                scope.IndexColumns.Where(child => SqlRowStore.Id(child, "config_index_id") == SqlRowStore.Id(row)).OrderBy(child => Convert.ToInt32(child["sort_no"], CultureInfo.InvariantCulture)).ThenBy(child => SqlRowStore.Id(child))
                .Select(child => new IndexWorkbenchColumn(SqlRowStore.Text(child, "id"), SqlRowStore.Text(child, "config_column_id"), SqlRowStore.Text(child, "column_name"), Convert.ToInt32(child["sort_no"], CultureInfo.InvariantCulture), SqlRowStore.Text(child, "sort_direction"))).ToArray())).ToArray();
        return new(SqlRowStore.Text(scope.Table, "id"), SqlRowStore.Text(scope.Table, "name"), SqlRowStore.Text(scope.Table, "table_name"), options, indexes, Revision(scope));
    }
    /// <summary>列定义与所有索引（含非托管）都影响版本，防止旧页面覆盖其他编辑器的更新。</summary>
    private static string Revision(Scope scope) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { scope.Project, scope.Table }.Concat(scope.Columns.OrderBy(row => SqlRowStore.Id(row))).Concat(scope.Indexes.OrderBy(row => SqlRowStore.Id(row))).Concat(scope.IndexColumns.OrderBy(row => SqlRowStore.Id(row)))
        .Select(row => row.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value)), JsonDefaults.Options))).ToLowerInvariant();
    /// <summary>审计值由服务器身份生成，不接受客户端提交账号、项目或时间。</summary>
    private static Dictionary<string, object?> Audit(Dictionary<string, object?> values, RuntimeActor actor)
    { values["update_time"] = BusinessCalendar.Now; values["update_manager_id"] = actor.AccountId; values["update_user_name"] = actor.AccountName; values["update_manager_real_name"] = actor.AccountName; return values; }
    /// <summary>新节点补齐服务器创建人和创建时间。</summary>
    private static void Created(Dictionary<string, object?> values, RuntimeActor actor)
    { values["insert_time"] = BusinessCalendar.Now; values["insert_manager_id"] = actor.AccountId; values["insert_user_name"] = actor.AccountName; values["insert_manager_real_name"] = actor.AccountName; }
}
