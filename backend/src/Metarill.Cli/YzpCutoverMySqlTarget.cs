using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using MySqlConnector;
using static Metarill.Cli.YzpCutoverFileObjects;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

/// <summary>目标事务只写入已审查的配置、角色授权、旧元数据回填和显式选择的项目模板版本。</summary>
internal sealed partial class YzpCutoverMySqlTarget(YzpCutoverWritePlan plan, DbConnection connection,
    DbTransaction transaction, MySqlDatabaseProvider provider, SchemaService schemas, string settingsPath, bool lockRows) : ITargetTransaction
{
    private static readonly string[] TargetTables = ["config_custom_page", YzpCutoverSchema.MenuTable, "config_page", "config_table",
        YzpCutoverSchema.AccountTable, YzpCutoverSchema.RoleTable, YzpCutoverSchema.RolePermissionTable];
    private static readonly string[] LegacyMetadataTables = ["config_column", "config_page_column", "config_index", "config_index_column"];
    private static readonly string[] PermissionTargets = ["config_menu_id", "config_page_id", "config_button_id"];
    private const string SecurityCatalogResource = "Metarill.Cli.CutoverSecurityCatalog.json";
    private const string PlatformCatalogResource = "Metarill.Cli.CutoverPlatformCatalog.json";
    private const string FileCatalogResource = "Metarill.Cli.CutoverFileCatalog.json";
    internal static IReadOnlyList<(string Field, string Sql)> LegacyMetadataChecks { get; } = Array.AsReadOnly<(string, string)>(
    [
        ("config_column.logical_type",
            "SELECT c.id " + ColumnJoin + ColumnScope +
            "AND (c.`logical_type` IS NULL OR TRIM(c.`logical_type`) = '') LIMIT 1"),
        ("config_column.yz_project_id",
            "SELECT c.id " + ColumnJoin + ColumnScope +
            "AND (c.yz_project_id IS NULL OR CAST(c.yz_project_id AS BINARY) <> CAST(@p0 AS BINARY)) LIMIT 1"),
        ("config_column.precision/scale",
            "SELECT c.id " + ColumnJoin + ColumnScope +
            "AND c.`logical_type` = 'decimal' AND (c.`precision` IS NULL OR c.`scale` IS NULL) LIMIT 1"),
        ("config_page_column.yz_project_id",
            "SELECT f.id " + PageFieldScope +
            "AND (f.yz_project_id IS NULL OR CAST(f.yz_project_id AS BINARY) <> CAST(@p0 AS BINARY)) LIMIT 1"),
        ("config_index.is_unique",
            "SELECT i.id " + IndexScope +
            "AND (i.`is_unique` IS NULL OR i.`is_unique` NOT IN (0, 1)) LIMIT 1"),
        ("config_index.yz_project_id",
            "SELECT i.id " + IndexScope +
            "AND (i.yz_project_id IS NULL OR CAST(i.yz_project_id AS BINARY) <> CAST(@p0 AS BINARY)) LIMIT 1"),
        ("config_index_column.yz_project_id",
            "SELECT f.id " + IndexFieldScope +
            "AND (f.yz_project_id IS NULL OR CAST(f.yz_project_id AS BINARY) <> CAST(@p0 AS BINARY) " +
            "OR NOT EXISTS(SELECT 1 FROM config_column c WHERE CAST(c.id AS BINARY) = CAST(f.config_column_id AS BINARY) " +
            "AND CAST(c.config_table_id AS BINARY) = CAST(t.id AS BINARY) AND c.delete_no IS NULL)) LIMIT 1"),
    ]);
    private readonly SnowflakeIdGenerator ids = new();
    private bool verifiedTables;
    private IReadOnlyList<string>? unavailableRuntimeTables;
    private bool checkingLegacyAttachments;
    private string LockClause => lockRows ? " FOR UPDATE" : "";

    public async Task<State> ReadAsync(CancellationToken token)
    {
        if (!verifiedTables)
        {
            var tables = TargetTables.Concat(plan.WorkbenchSeeds.Select(row => row.Table))
                .Concat(plan.CustomPickerBindings.Select(binding => binding.Target.Table))
                .Concat(YzpCutoverFileRelations.Tables.Select(shape => shape.Table));
            if (plan.SwitchTemplateVersion || plan.LegacyColumnTypes is not null) tables = tables.Concat(LegacyMetadataTables);
            if (plan.SwitchTemplateVersion) tables = tables.Append("yz_project");
            var lockedTables = tables.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            foreach (var table in lockedTables)
                await RequireWritableTableAsync(table, token);
            if (plan.SwitchTemplateVersion) unavailableRuntimeTables = await VerifyTemplateStructureAsync(lockedTables, token);
            else await schemas.VerifyYzpCutoverFoundationsAsync(transaction, new(connection.Database, [PublishedMenuSchema()]), token);
            await RequireWorkbenchColumnsAsync(token);
            if (plan.CustomPickerBindings.Count != 0) await RequireCustomPickerStorageAsync(token);
            verifiedTables = true;
        }

        var workbench = plan.MenuWorkbench;
        if (workbench is not null) await RequireMenuWorkbenchAsync(workbench, token);
        var liveSource = await YzpCutoverDataCommand.ReadSnapshotAsync(connection, transaction, provider, plan.Policy, upgraded: true, lockRows, token);
        if (workbench is not null) OmitInstalledWorkbenchFromLegacySnapshot(liveSource, plan.Source, workbench);
        if (plan.CopyPickerBindings.Count != 0)
        {
            await RequireCopyPickerFamiliesAsync(token);
            RestorePickerSnapshotProjection(liveSource, plan.Source, plan.CopyPickerBindings[0].Target);
        }
        if (plan.CustomPickerBindings.Count != 0) await RequireCustomPickerFamiliesAsync(token);
        if (plan.TemplatePickerBindings.Count != 0) await RequireTemplatePickerAsync(token);
        RestorePageActionSnapshotProjection(liveSource, plan);
        RestoreFieldSnapshotProjection(liveSource, plan.Source,
            plan.CopyPickerBindings.Concat(plan.CustomPickerBindings).Concat(plan.TemplatePickerBindings),
            plan.WorkbenchSeeds.Concat(plan.CustomPickerSeeds));
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(liveSource, YzpCutoverDataCommand.Json), plan.Source))
            throw new InvalidOperationException("原菜单、配置或授权快照与目标库当前数据不一致，请重新采集并转换。");
        var template = plan.SwitchTemplateVersion ? await ReadProjectTemplateAsync(token) : null;
        if (template?.LegacyVersionName?.Trim() == "v8")
        {
            if (plan.LegacyColumnTypes is null) await RequireLegacyMetadataReadyAsync(token);
            checkingLegacyAttachments = true;
        }
        var attachments = checkingLegacyAttachments ? await RequireLegacyFileObjectsReadyAsync(token) : null;
        var metadata = plan.LegacyColumnTypes is not null ? await ReadLegacyMetadataAsync(token) : null;
        var found = new Dictionary<(string, long), Dictionary<string, object?>>();
        var projections = plan.WorkbenchSeeds.Concat(plan.CustomPickerSeeds).Concat(plan.Menus).Concat(plan.Owners)
            .Concat(plan.CopyPickerBindings.Concat(plan.CustomPickerBindings).Concat(plan.TemplatePickerBindings).Select(binding => binding.Target))
            .GroupBy(row => (row.Table, row.Id));
        foreach (var group in projections)
        {
            var (table, id) = group.Key;
            var expected = group.SelectMany(row => row.Values).ToDictionary();
            var fields = expected.Keys.Append("delete_no").ToArray();
            await using var command = Command($"SELECT {Columns(fields)} FROM {Q(table)} WHERE id = @p0 " +
                "AND CAST(id AS BINARY) = CAST(@p0 AS BINARY)" + LockClause, Text(id));
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) continue;
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var index = 0; index < fields.Length; index++)
                values.Add(fields[index], reader.IsDBNull(index) ? null : Normalize(reader.GetValue(index), expected.GetValueOrDefault(fields[index])));
            if (await reader.ReadAsync(token)) throw new InvalidOperationException("目标配置标识重复。");
            found.Add((table, id), values);
        }
        return new(found, await ReadGrantsAsync(token), template, metadata, await ReadRealmProjectsAsync(token),
            await ReadLegacyFileRelationsAsync(token), attachments, unavailableRuntimeTables);
    }

    /// <summary>在目标事务内持有已核验表的元数据锁，并确认接管所需的单列主键。</summary>
    private async Task RequireWritableTableAsync(string table, CancellationToken token)
    {
        await YzpCutoverDataCommand.RequireSnapshotTableAsync(table, connection, transaction, provider, token);
        await using var primary = Command("SELECT COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE " +
            "WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = @p0 AND CONSTRAINT_NAME = 'PRIMARY'", table);
        await using var reader = await primary.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token) || reader.GetString(0) != "id" || await reader.ReadAsync(token))
            throw new InvalidOperationException($"目标表 {table} 需要单列 id 主键。");
    }

    /// <summary>补齐固定结构清单的元数据锁，在同一事务确认基础表及原结构计划已经就绪。</summary>
    private async Task<IReadOnlyList<string>> VerifyTemplateStructureAsync(IReadOnlyList<string> lockedTables, CancellationToken token)
    {
        var expected = TemplateSwitchSchema(plan.Project, connection.Database);
        var unavailable = new List<string>();
        var foundationNames = expected.Tables.Select(item => item.Name).ToArray();
        foreach (var table in foundationNames.Except(lockedTables, StringComparer.Ordinal))
        {
            try
            {
                await RequireWritableTableAsync(table, token);
            }
            catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
            {
                unavailable.Add(table);
            }
        }
        if (unavailable.Count != 0) return unavailable;
        foreach (var table in YzpCutoverSchema.TableNames.Except(lockedTables, StringComparer.Ordinal)
            .Except(foundationNames, StringComparer.Ordinal))
        {
            try { await YzpCutoverDataCommand.RequireSnapshotTableAsync(table, connection, transaction, provider, token); }
            catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.NoSuchTable)
            { throw new InvalidOperationException($"结构清单缺少表 {table}，请先完成结构接管。"); }
        }
        await schemas.VerifyYzpCutoverFoundationsAsync(transaction, expected, token, PublishedPhysicalModel());
        return unavailable;
    }

    /// <summary>切换所需结构来自随包模型，项目目录不能改写这些定义。</summary>
    internal static DatabaseSchema TemplateSwitchSchema(string project, string database)
    {
        var security = ReadPublishedCatalog(SecurityCatalogResource);
        var securityTables = MySqlSchemaPlanner.Compile(security, database).Tables;
        var account = securityTables.Single(table => table.Name == YzpCutoverSchema.AccountTable);
        var role = securityTables.Single(table => table.Name == YzpCutoverSchema.RoleTable);
        var rolePermission = securityTables.Single(table => table.Name == YzpCutoverSchema.RolePermissionTable);
        var webSession = securityTables.Single(table => table.Name == YzpCutoverSchema.WebSessionTable);
        var loginAudit = securityTables.Single(table => table.Name == YzpCutoverSchema.LoginAuditTable);
        var agent = MySqlSchemaPlanner.Compile(AgentFoundationCatalog.ForApplication(new MetadataCatalog { YzProjectId = project }), database);
        return agent with { Tables = [PublishedMenuSchema(), account, role, rolePermission, webSession, .. agent.Tables, loginAudit] };
    }

    /// <summary>菜单迁移和模板切换共用同一份平台菜单列及索引定义。</summary>
    private static TableSchema PublishedMenuSchema()
    {
        var platform = ReadPublishedCatalog(PlatformCatalogResource);
        var menu = platform.ConfigTables.Single(table => table.TableName == YzpCutoverSchema.MenuTable);
        return MySqlSchemaPlanner.CompileTable(platform, menu);
    }

    /// <summary>与原结构接管一样按平台、文件、安全及 Agent 目录合成物理定义。</summary>
    internal static MetadataCatalog PublishedPhysicalModel()
    {
        var platform = ReadPublishedCatalog(PlatformCatalogResource);
        var models = new ProjectPhysicalModels(ReadPublishedCatalog(FileCatalogResource), ReadPublishedCatalog(SecurityCatalogResource), platform);
        return models.Compose(platform);
    }

    private static MetadataCatalog ReadPublishedCatalog(string resource)
    {
        using var stream = typeof(YzpCutoverMySqlTarget).Assembly.GetManifestResourceStream(resource) ??
            throw new InvalidOperationException("当前 CLI 缺少旧库接管所需的随包发布模型。");
        return JsonSerializer.Deserialize<MetadataCatalog>(stream, YzpCutoverDataCommand.Json) ??
            throw new InvalidOperationException("当前 CLI 的随包发布模型为空。");
    }

    /// <summary>仅把本次已生效的页面开关回放为审核快照值，实际字段仍单独回读以核验写入。</summary>
    internal static void RestorePageActionSnapshotProjection(Dictionary<string, object> snapshot, YzpCutoverWritePlan plan)
    {
        var oldPages = LegacyPages(plan.Source);
        var pages = plan.Owners.Where(row => row.Table == "config_page").ToDictionary(row => Text(row.Id));
        foreach (var page in (List<Dictionary<string, object?>>)snapshot["configPages"])
        {
            if (page["id"] is not string id || !pages.TryGetValue(id, out var owner)) continue;
            foreach (var (column, key) in LegacyPageActionFlags)
                if (owner.Values.TryGetValue(column, out var expected) && Equals(page.GetValueOrDefault(key), expected))
                    page[key] = LegacyPageActionValue(oldPages[id], key);
        }
    }

    /// <summary>按账号或角色的有效后台确认项目，只读取接管所需的标识列。</summary>
    private async Task<IReadOnlyList<RealmRow>> ReadRealmProjectsAsync(CancellationToken token)
    {
        var rows = new List<RealmRow>();
        foreach (var table in new[] { "yz_manager", "yz_role" })
        {
            await using var command = Command(
                $"SELECT r.id, a.id, r.yz_project_id FROM {Q(table)} r JOIN yz_admin_type a " +
                "ON CAST(r.yz_admin_type_id AS BINARY) = CAST(a.id AS BINARY) " +
                "WHERE r.delete_no IS NULL AND a.delete_no IS NULL AND CAST(a.yz_project_id AS BINARY) = CAST(@p0 AS BINARY) " +
                "ORDER BY r.id" + LockClause, plan.Project);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                rows.Add(new(table, Text(ReadId(reader, 0)), Text(ReadId(reader, 1)), ReadText(reader, 2)));
        }
        return rows;
    }

    /// <summary>旧项目切换模板前确认新增列已回填，避免字段变成文本、页面字段漏读或索引丢失唯一性。</summary>
    private async Task RequireLegacyMetadataReadyAsync(CancellationToken token)
    {
        foreach (var (field, sql) in LegacyMetadataChecks)
        {
            await using var command = Command(sql + LockClause, Id(plan.Project));
            if (await command.ExecuteScalarAsync(token) is not null)
                throw new InvalidOperationException($"原项目 {field} 仍有需要回填的配置，未切换 C# 模板版本。");
        }
    }

    /// <summary>种子预览前明确报告缺失的物理列，未升级的旧表不会进入写入阶段。</summary>
    private async Task RequireWorkbenchColumnsAsync(CancellationToken token)
    {
        foreach (var table in plan.WorkbenchSeeds.Concat(plan.CustomPickerSeeds).GroupBy(row => row.Table))
        {
            await using var command = Command("SELECT COLUMN_NAME FROM information_schema.COLUMNS " +
                "WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = @p0", table.Key);
            await using var reader = await command.ExecuteReaderAsync(token);
            var columns = new HashSet<string>(StringComparer.Ordinal);
            while (await reader.ReadAsync(token)) columns.Add(reader.GetString(0));
            var required = table.SelectMany(row => row.Values.Keys).Concat(["insert_time", "update_time", "delete_no"]);
            var missing = required.Where(column => !columns.Contains(column)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (missing.Length != 0)
                throw new InvalidOperationException($"目标表 {table.Key} 缺少工作台种子列 {string.Join("、", missing)}。");
        }
    }

    /// <summary>单表和页面种子单独逐字段核验。其余新记录、原行和授权继续与旧快照复核。</summary>
    internal static void OmitInstalledWorkbenchFromLegacySnapshot(Dictionary<string, object> live, JsonElement source,
        MenuWorkbenchReplacement workbench)
    {
        Omit("configTables", workbench.TableId);
        Omit("configPages", workbench.PageId);

        void Omit(string key, string id)
        {
            if (source.GetProperty(key).EnumerateArray().Any(row => row.GetProperty("id").GetString() == id)) return;
            var rows = (List<Dictionary<string, object?>>)live[key];
            rows.RemoveAll(row => Equals(row["id"], id));
        }
    }

    /// <summary>核对工作台的专属配置范围，拒绝重复目录或已分配旧页面与新工作台并存。</summary>
    private async Task RequireMenuWorkbenchAsync(MenuWorkbenchReplacement workbench, CancellationToken token)
    {
        await using (var table = Command("SELECT `id` FROM `config_table` WHERE `id` <> @p0 " +
            "AND `yz_project_id` = @p1 AND `table_name` = 'config_menu' AND `delete_no` IS NULL" + LockClause,
            Id(workbench.TableId), Id(plan.Project)))
            if (await table.ExecuteScalarAsync(token) is not null)
                throw new InvalidOperationException("目标项目已通过其他标识配置单表菜单，需先核对。");
        await RequiredWorkbenchFamilyAsync("config_column", "config_table_id", Id(workbench.TableId), token);
        await RequiredWorkbenchFamilyAsync("config_page_column", "config_page_id", Id(workbench.PageId), token);
        await RequiredWorkbenchFamilyAsync("config_index", "config_table_id", Id(workbench.TableId), token);
        foreach (var index in plan.WorkbenchSeeds.Where(row => row.Table == "config_index"))
            await RequiredWorkbenchFamilyAsync("config_index_column", "config_index_id", index.Id, token);
        await using (var menus = Command("SELECT `id` FROM `config_menu` WHERE `id` IN (@p0, @p1) AND `delete_no` IS NULL" + LockClause,
            Id(workbench.LegacyMenuIds[0]), Id(workbench.LegacyMenuIds[1])))
            if (await menus.ExecuteScalarAsync(token) is not null)
                throw new InvalidOperationException("目标库已存在旧的菜单管理导航，需先核对使用范围。");
        foreach (var id in workbench.LegacyPageIds)
        {
            await using var oldPage = Command("SELECT `id` FROM `config_page` WHERE `id` = @p0 " +
                "AND `yz_admin_type_id` IS NOT NULL AND `delete_no` IS NULL" + LockClause, Id(id));
            if (await oldPage.ExecuteScalarAsync(token) is not null)
                throw new InvalidOperationException("目标库的旧菜单管理页仍归属有效后台，需先核对现有用途。");
        }
    }

    /// <summary>工作台自身的字段和索引需属于本次发布的已知标识，已有其它配置时拒绝自动补种子。</summary>
    private async Task RequiredWorkbenchFamilyAsync(string table, string foreign, long parent, CancellationToken token)
    {
        var allowed = plan.WorkbenchSeeds.Where(row => row.Table == table &&
            Equals(row.Values.GetValueOrDefault(foreign), parent)).Select(row => row.Id).ToHashSet();
        await using var command = Command($"SELECT `id` FROM {Q(table)} WHERE {Q(foreign)} = @p0 AND `delete_no` IS NULL" + LockClause, parent);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            if (!allowed.Contains(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)))
                throw new InvalidOperationException($"菜单工作台包含发布范围外的配置 {table}，需先核对。");
    }

    /// <summary>项目与旧版本记录在同一事务中核对。将标识作为十进制文本读出，保留高位精度。</summary>
    private async Task<ProjectTemplate> ReadProjectTemplateAsync(CancellationToken token)
    {
        await using var project = Command("SELECT CAST(`yz_yzp_version_id` AS CHAR) FROM `yz_project` " +
            "WHERE `id` = @p0 AND `delete_no` IS NULL" + LockClause, Id(plan.Project));
        var value = Convert.ToString(await project.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) ?? "";
        if (value == TemplateVersionCatalog.CurrentId || value == "")
            return new(value, null);
        _ = Id(value);
        await YzpCutoverDataCommand.RequireSnapshotTableAsync("yz_yzp_version", connection, transaction, provider, token);
        await using var version = Command("SELECT `name` FROM `yz_yzp_version` WHERE `id` = @p0 " +
            "AND CAST(`id` AS BINARY) = CAST(@p0 AS BINARY) AND `delete_no` IS NULL" + LockClause, value);
        await using var reader = await version.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return new(value, null);
        var name = reader.IsDBNull(0) ? null : reader.GetString(0);
        if (await reader.ReadAsync(token)) throw new InvalidOperationException("原模板版本标识重复。");
        return new(value, name);
    }

    private async Task<IReadOnlyList<FoundGrant>> ReadGrantsAsync(CancellationToken token)
    {
        var found = new List<FoundGrant>();
        var filters = string.Join(" OR ", PermissionTargets.Select(field => Q(field) + " IS NOT NULL"));
        var fields = Columns([.. PermissionTargets, "permission_values", "config_second_menu_id", "yz_project_id", "delete_no"]);
        foreach (var role in plan.Roles)
        {
            await using var command = Command($"SELECT {fields} FROM `yz_role_permission` WHERE `yz_role_id` = @p0 " +
                $"AND CAST(yz_role_id AS BINARY) = CAST(@p0 AS BINARY) AND ({filters})" + LockClause, role);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var references = Enumerable.Range(0, PermissionTargets.Length).Where(index => !reader.IsDBNull(index)).ToArray();
                if (references.Length != 1) throw new InvalidOperationException($"角色 {role} 的已有授权引用多个资源。");
                var index = references[0];
                string Value(int ordinal) => reader.IsDBNull(ordinal) ? "" :
                    Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? "";
                found.Add(new(new(role, PermissionTargets[index], Id(Value(index)), Value(3)), Value(4), Value(5), !reader.IsDBNull(6)));
            }
        }
        return found;
    }

    public async Task WriteAsync(Pending changes, CancellationToken token)
    {
        var seedTime = BusinessCalendar.Now;
        foreach (var row in changes.WorkbenchSeeds.Concat(changes.CustomPickerSeeds))
            await InsertAsync(row.Table, row.Id, new Dictionary<string, object?>(row.Values)
                { ["insert_time"] = seedTime, ["update_time"] = seedTime }, token);
        foreach (var row in changes.Menus)
            await InsertAsync(row.Table, row.Id, row.Values, token);
        foreach (var assignment in changes.Owners)
        {
            var row = assignment.Row;
            var fields = assignment.From.Keys.ToArray();
            var set = string.Join(", ", fields.Select((field, index) => Q(field) + " = @p" + index));
            if (row.Table == "config_page" && LegacyPageActionFlags.Any(flag => fields.Contains(flag.Column)) ||
                row.Table == "config_table" && fields.Contains("scope_kind"))
                set += ", `update_time` = `update_time`";
            await using var command = Command($"UPDATE {Q(row.Table)} SET {set} WHERE `id` = @p{fields.Length} AND `delete_no` IS NULL",
                [.. fields.Select(field => row.Values[field]), Text(row.Id)]);
            await RequireOneAsync(command, token);
        }
        foreach (var grant in changes.Grants)
        {
            // 旧 Java 仅把空菜单键的权限行认作独立授权文档。0 不指向旧菜单，旧授权保持可读。
            var row = new Dictionary<string, object?>
            {
                ["yz_role_id"] = grant.Role, ["yz_project_id"] = Id(plan.Project), [grant.Column] = grant.Resource,
                ["permission_values"] = grant.Document, ["config_second_menu_id"] = "0",
            };
            await InsertAsync("yz_role_permission", ids.NextId(), row, token);
        }
        foreach (var backfill in changes.MetadataBackfills)
            await WriteBackfillAsync(backfill, token, preserveUpdateTime: true);
        foreach (var backfill in changes.FileRelationBackfills)
            await WriteBackfillAsync(backfill, token, preserveUpdateTime: true);
        foreach (var backfill in changes.RealmProjectBackfills)
        {
            // 再次限定原后台和缺失值，显式保留账号或角色的业务更新时间。
            await using var command = Command($"UPDATE {Q(backfill.Table)} SET yz_project_id = @p0, update_time = update_time " +
                "WHERE id = @p1 AND CAST(yz_admin_type_id AS BINARY) = CAST(@p2 AS BINARY) " +
                "AND yz_project_id IS NULL AND delete_no IS NULL", Id(backfill.ProjectId!), Id(backfill.Id), backfill.AdminTypeId);
            await RequireOneAsync(command, token);
        }
        foreach (var binding in changes.CopyPickerRebindings.Concat(changes.CustomPickerRebindings))
            await WriteBackfillAsync(binding, token);
        foreach (var binding in changes.TemplatePickerRebindings)
            await WriteBackfillAsync(binding, token, preserveUpdateTime: true);
        if (changes.ProjectVersion is { } template)
        {
            // 只赋值模板列，旧值用二进制文本比较，避免长标识被转成浮点数。
            await using var command = Command("UPDATE `yz_project` SET `yz_yzp_version_id` = @p0 " +
                "WHERE `id` = @p1 AND `delete_no` IS NULL AND CAST(`yz_yzp_version_id` AS BINARY) = CAST(@p2 AS BINARY)",
                template.Row.Values["yz_yzp_version_id"], template.Row.Id, template.From["yz_yzp_version_id"]);
            await RequireOneAsync(command, token);
        }
    }

    public Task CommitAsync(CancellationToken token) => transaction.CommitAsync(token);

    /// <summary>版本下拉只允许原项目页的一列和一个活动页字段，写入前和回读时都核对。</summary>
    private async Task RequireTemplatePickerAsync(CancellationToken token)
    {
        await RequirePickerFamilyAsync("项目模板版本", "SELECT id FROM config_column " +
            "WHERE CAST(config_table_id AS BINARY) = CAST(@p0 AS BINARY) AND BINARY column_name = @p1 AND delete_no IS NULL",
            [Id(TemplateVersionCatalog.VersionColumnId)], optional: false, token, TemplateVersionCatalog.ProjectTableId, "yz_yzp_version_id");
        await RequirePickerFamilyAsync("项目模板版本", "SELECT id FROM config_page_column " +
            "WHERE CAST(config_page_id AS BINARY) = CAST(@p0 AS BINARY) AND CAST(config_column_id AS BINARY) = CAST(@p1 AS BINARY) AND delete_no IS NULL",
            [Id(ProjectVersionFieldId)], optional: false, token, ProjectVersionPageId, TemplateVersionCatalog.VersionColumnId);
    }

    private async Task InsertAsync(string table, long id, IReadOnlyDictionary<string, object?> values, CancellationToken token)
    {
        string[] fields = ["id", .. values.Keys];
        var arguments = string.Join(", ", fields.Select((_, index) => "@p" + index));
        await using var command = Command($"INSERT INTO {Q(table)} ({Columns(fields)}) VALUES ({arguments})", [id, .. values.Values]);
        await RequireOneAsync(command, token);
    }

    private static async Task RequireOneAsync(DbCommand command, CancellationToken token)
    {
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidOperationException("单条接管数据写入未确认影响一行。");
    }

    private DbCommand Command(string sql, params object?[] arguments)
    {
        var command = provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = sql;
        for (var index = 0; index < arguments.Length; index++)
        {
            var param = command.CreateParameter();
            param.ParameterName = "@p" + index;
            param.Value = arguments[index] ?? DBNull.Value;
            command.Parameters.Add(param);
        }
        return command;
    }

    private string Columns(IEnumerable<string> columns) => string.Join(", ", columns.Select(Q));
    private string Q(string column) => provider.QuoteIdentifier(column);
    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static object? Normalize(object value, object? expected) => expected switch
    {
        long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        int => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        bool => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
        string => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => value,
    };
}
