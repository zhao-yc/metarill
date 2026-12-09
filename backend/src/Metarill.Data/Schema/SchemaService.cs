using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using MySqlConnector;

namespace Metarill.Data.Schema;

/// <summary>显式结构变更入口。预览令牌绑定当前实例、连接目标和结构快照，SQL 不由 HTTP 调用者决定。</summary>
public sealed partial class SchemaService(DatabaseSession session, ISchemaChangeJournal? journal = null, string? expectedServerUuid = null,
    Func<CancellationToken, Task<DatabaseTargetIdentity>>? protectedDropTableTarget = null)
{
    private sealed record ProjectPreviewScope(string ProjectId, string? TableId);

    private sealed record PendingPlan(SchemaChangePlan Plan, DatabaseSchema Desired, string Identity, string Signature,
        DateTimeOffset ExpiresAt, SchemaOperationScope? Operation, DatabaseSchema Before, string? CutoverPlatformFingerprint = null,
        IReadOnlyList<YzpCutoverReferenceReview>? CutoverReferences = null, ProjectPreviewScope? ProjectScope = null)
    {
        public bool LegacyCutover => CutoverPlatformFingerprint is not null;
    }
    private readonly ConcurrentDictionary<string, PendingPlan> _pending = new();
    private readonly ConcurrentQueue<SchemaApplyResult> _history = new();
    public IReadOnlyList<SchemaApplyResult> History => _history.ToArray();

    /// <summary>读取实际库并编译差异，只展示计划，绝不执行 DDL。</summary>
    public Task<SchemaChangePlan> PreviewAsync(MetadataCatalog catalog, CancellationToken cancellationToken = default) =>
        PreviewCoreAsync(catalog, null, cancellationToken);

    /// <summary>网页计划保存原项目和可选表配置标识，确认时才能重读完全相同的配置范围。</summary>
    public Task<SchemaChangePlan> PreviewProjectAsync(MetadataCatalog catalog, string? tableId, CancellationToken cancellationToken = default) =>
        PreviewCoreAsync(catalog, new(catalog.YzProjectId, tableId), cancellationToken);

    private async Task<SchemaChangePlan> PreviewCoreAsync(MetadataCatalog catalog, ProjectPreviewScope? projectScope, CancellationToken cancellationToken)
    {
        EnsureMySql();
        var desired = MySqlSchemaPlanner.Compile(catalog, session.Options.ExpectedDatabase);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync(cancellationToken);
        var identity = await ValidateTargetAsync(connection, cancellationToken);
        RequireIndexDirectionSupport(connection,desired);
        var current = await ReadSchemaAsync(connection, desired.Tables.Select(t => t.Name).ToArray(), cancellationToken);
        return RegisterPlan(current, desired, MySqlSchemaPlanner.Compare(current, desired), identity, projectScope: projectScope).Plan;
    }

    /// <summary>全库预览和定向预览共用不可变计划存储及过期策略。</summary>
    private PendingPlan RegisterPlan(DatabaseSchema current, DatabaseSchema desired, IReadOnlyList<SchemaChange> changes,
        string identity, SchemaOperationScope? operation = null, string? cutoverPlatformFingerprint = null,
        IReadOnlyList<YzpCutoverReferenceReview>? cutoverReferences = null, ProjectPreviewScope? projectScope = null)
    {
        var plan = new SchemaChangePlan(Guid.NewGuid().ToString("N"), "mysql", desired.Database,
            MySqlSchemaPlanner.Fingerprint(current), MySqlSchemaPlanner.Fingerprint(desired), changes);
        // 存储不可变序列化副本，调用者修改 Changes 集合不能影响待执行指令。
        var copy = JsonSerializer.Deserialize<SchemaChangePlan>(JsonSerializer.Serialize(plan))!;
        foreach (var expired in _pending.Where(x => x.Value.ExpiresAt <= DateTimeOffset.UtcNow).Select(x => x.Key)) _pending.TryRemove(expired, out _);
        if (_pending.Count >= 1000) throw new InvalidOperationException("未执行计划过多，请稍后重新预览。");
        var pending = new PendingPlan(copy, desired, identity, Sign(copy), DateTimeOffset.UtcNow.AddMinutes(30), operation, current,
            cutoverPlatformFingerprint, cutoverReferences, projectScope);
        _pending[plan.Id] = pending;
        // 返回单独副本，已注册计划的SQL不会因调用者持有的集合而变化。
        return pending with { Plan = plan };
    }

    /// <summary>只执行本实例预览过且未变更的计划。MySQL DDL 隐式提交，失败记录已生效数量。</summary>
    public async Task<SchemaApplyResult> ApplyAsync(SchemaChangePlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureMySql();
        if (!_pending.TryGetValue(plan.Id, out var pending) || pending.Operation is not null || pending.LegacyCutover || pending.ProjectScope is not null)
            throw new InvalidOperationException("计划不存在、已使用或属于独立操作，请通过原入口重新预览。");
        return await ApplyPendingAsync(pending, cancellationToken, Sign(plan));
    }

    /// <summary>消费网页原计划后按服务端保存的配置范围再次编译，配置变化时在开启目标连接前停止。</summary>
    public Task<SchemaApplyResult> ApplyProjectAsync(string projectId, SchemaChangePlan plan,
        Func<string?, CancellationToken, Task<MetadataCatalog>> loadCatalog, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(loadCatalog);
        EnsureMySql();
        if (!_pending.TryGetValue(plan.Id, out var pending) || pending.ProjectScope is not { } scope || scope.ProjectId != projectId)
            throw new InvalidOperationException("结构计划不属于当前项目预览，请重新预览。");

        return ApplyPendingAsync(pending, cancellationToken, Sign(plan), async token =>
        {
            var catalog = await loadCatalog(scope.TableId, token);
            if (catalog.YzProjectId != scope.ProjectId ||
                MySqlSchemaPlanner.Fingerprint(MySqlSchemaPlanner.Compile(catalog, pending.Plan.Database)) != pending.Plan.DesiredFingerprint)
                throw new InvalidOperationException("配置结构在预览后发生变化，必须重新预览。");
        });
    }

    /// <summary>已核验归属和内容的计划只领取一次，所有入口共用实际执行和历史记录。</summary>
    private async Task<SchemaApplyResult> ApplyPendingAsync(PendingPlan pending, CancellationToken cancellationToken,
        string? submittedSignature = null, Func<CancellationToken, Task>? verifyConfiguration = null)
    {
        var plan = pending.Plan;
        if (!_pending.TryRemove(new KeyValuePair<string, PendingPlan>(plan.Id, pending)))
            throw new InvalidOperationException("计划已使用，请重新预览。");
        if (pending.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidOperationException("计划已过期，请重新预览。");
        if (submittedSignature is not null && pending.Signature != submittedSignature)
            throw new InvalidOperationException("预览计划被修改，必须重新预览。");
        if (session.CurrentTransaction is not null) throw new InvalidOperationException("结构变更不能加入业务事务。");
        if (verifyConfiguration is not null) await verifyConfiguration(cancellationToken);
        var started = DateTimeOffset.UtcNow;
        var applied = 0;
        await using var connection = session.Provider.CreateConnection(session.Options);
        var locked = false;
        try
        {
            await connection.OpenAsync(cancellationToken);
            if (await ValidateTargetAsync(connection, cancellationToken) != pending.Identity) throw new InvalidOperationException("数据库服务器身份发生变化。");
            RequireIndexDirectionSupport(connection,pending.Desired);
            locked = Convert.ToInt32(await ScalarAsync(connection, "SELECT GET_LOCK(@name, 10)", cancellationToken,
                ("@name", LockName())), CultureInfo.InvariantCulture) == 1;
            if (!locked) throw new InvalidOperationException("其他结构任务正在执行，未取得数据库结构锁。");
            var names = pending.LegacyCutover ? YzpCutoverSchema.TableNames : pending.Desired.Tables.Select(t => t.Name).ToArray();
            var snapshot = await ReadSchemaAsync(connection, names, cancellationToken, requireExactNames: pending.LegacyCutover);
            if (MySqlSchemaPlanner.Fingerprint(snapshot) != pending.Plan.BeforeFingerprint) throw new InvalidOperationException("结构在预览后发生变化，必须重新预览。");
            var isDrop = pending.Operation is { Kind: SchemaOperationKind.DropTable or SchemaOperationKind.DropColumn };
            // 索引布局用于 DDL 预检，公开快照格式保持兼容。执行前另行核对该证据。
            if (!isDrop && plan.Changes.Count > 0 && !SameIndexSizing(pending.Before, snapshot))
                throw new InvalidOperationException("索引键长相关的物理结构在预览后发生变化，必须重新预览。");
            // 在执行连接核对已审核 SQL 的注释转义，避免连接间 SQL 模式变化改变其含义。
            if (pending.Before.NoBackslashEscapes != snapshot.NoBackslashEscapes)
            {
                var currentChanges = pending.Operation is { } operation
                    ? CompareOperation(operation.Kind, snapshot, pending.Desired)
                    : MySqlSchemaPlanner.Compare(snapshot, pending.Desired);
                if (!currentChanges.Select(change => change.Sql).SequenceEqual(plan.Changes.Select(change => change.Sql), StringComparer.Ordinal))
                    throw new InvalidOperationException("当前 MySQL 会话转义模式与预览不一致，请重新预览。");
            }
            if (isDrop)
                await ValidateDropAsync(connection, pending.Identity, pending.Operation!.Kind, pending.Desired.Tables.Single(),
                    plan.Changes.SingleOrDefault(), cancellationToken);
            if (pending.CutoverReferences is { Count: > 0 })
                await ApplyCutoverReferencesAsync(connection, pending, () => applied++, cancellationToken);
            foreach (var change in pending.Plan.Changes)
            {
                if (pending.LegacyCutover && YzpCutoverSchema.IsReferenceStep(change)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                await using var command = session.Provider.CreateCommand(connection);
                command.CommandText = change.Sql;
                await command.ExecuteNonQueryAsync(cancellationToken);
                applied++;
            }
            var actual = await ReadSchemaAsync(connection, names, cancellationToken, requireExactNames: pending.LegacyCutover);
            if (isDrop)
                VerifyDrop(pending, actual);
            else if (MySqlSchemaPlanner.Compare(actual, pending.Desired).Count != 0)
                throw new InvalidOperationException("DDL 执行后的结构与预期不符。");
            if (plan.Changes.Count > 0 && !isDrop) VerifyRetainedColumnAttributes(pending.Before, actual, pending.CutoverReferences);
            if (pending.LegacyCutover) YzpCutoverSchema.VerifyExistingTables(pending.Before, actual, plan.Changes);
            if (pending.Operation is { Kind: SchemaOperationKind.AddColumn or SchemaOperationKind.ModifyColumn })
                VerifyOutsideColumns(pending.Before, actual, pending.Desired.Tables.Single().Columns.Select(column => column.Name));
            var result = new SchemaApplyResult(plan.Id, plan.Database, started, DateTimeOffset.UtcNow, true, applied, null);
            await RecordAsync(pending.Plan, result);
            return result;
        }
        catch (Exception exception)
        {
            // 只记录异常类型和安全说明，连接异常不得将凭据写入历史或客户端。
            var result = new SchemaApplyResult(plan.Id, plan.Database, started, DateTimeOffset.UtcNow, false, applied, exception.GetType().Name);
            try { await RecordAsync(pending.Plan, result); }
            catch (Exception journalError) { exception = new AggregateException("结构执行或审计记录失败。", exception, journalError); }
            throw new SchemaApplyException(result, exception);
        }
        finally
        {
            if (locked && connection.State == System.Data.ConnectionState.Open)
            {
                try { await ScalarAsync(connection, "SELECT RELEASE_LOCK(@name)", CancellationToken.None, ("@name", LockName())); }
                catch { /* 关闭连接也会释放会话锁，避免覆盖原始执行异常。 */ }
            }
        }
    }

    /// <summary>反查仅涉及已验证的受管辖表；完整 SHOW CREATE 快照额外覆盖索引、外键和存储属性。</summary>
    public async Task<DatabaseSchema> InspectAsync(MetadataCatalog catalog, CancellationToken cancellationToken = default)
    {
        EnsureMySql();
        var desired = MySqlSchemaPlanner.Compile(catalog, session.Options.ExpectedDatabase);
        return await ReadInspectedTablesAsync(desired.Tables.Select(t => t.Name).ToArray(), cancellationToken);
    }

    /// <summary>按调用方提供的小清单只读反查，包括未登记的旧表。调用者须固定目标实例。</summary>
    public async Task<SchemaInspectionSnapshot> InspectNamedTablesSnapshotAsync(IReadOnlyList<string> names, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (string.IsNullOrWhiteSpace(expectedServerUuid)) throw new InvalidOperationException("指定表的反查必须绑定 MySQL 服务器 UUID。");
        if (names.Count is < 1 or > 16 || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
            throw new ArgumentException("指定表的反查要求 1 至 16 个不重复的表名。");
        foreach (var name in names) MetadataValidation.RequireIdentifier(name);
        return await ReadNamedTablesSnapshotAsync(names, token);
    }

    /// <summary>旧 YZP 接管固定采集全部受管表，用同一连接核对实例并生成统一结构摘要。</summary>
    public Task<SchemaInspectionSnapshot> CaptureYzpCutoverSchemaAsync(CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(expectedServerUuid)) throw new InvalidOperationException("接管结构采集必须绑定 MySQL 服务器 UUID。");
        return ReadNamedTablesSnapshotAsync(YzpCutoverSchema.TableNames, token);
    }

    /// <summary>使用精确表名读取实际结构，尚未创建的表留给结构计划处理。</summary>
    private async Task<SchemaInspectionSnapshot> ReadNamedTablesSnapshotAsync(IReadOnlyList<string> names, CancellationToken token)
    {
        EnsureMySql();
        var schema = await ReadInspectedTablesAsync(names, token, requireExactNames: true);
        return new(session.Provider.Name, schema, MySqlSchemaPlanner.Fingerprint(schema));
    }

    private async Task<DatabaseSchema> ReadInspectedTablesAsync(IReadOnlyList<string> tables, CancellationToken token, bool requireExactNames = false)
    {
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync(token);
        await ValidateTargetAsync(connection, token);
        return await ReadSchemaAsync(connection, tables, token, requireExactNames: requireExactNames);
    }

    /// <summary>结构快照指纹由适配层计算，HTTP/MCP不需要判断数据库品牌或拼接SQL。</summary>
    public async Task<SchemaInspectionSnapshot> InspectSnapshotAsync(MetadataCatalog catalog, CancellationToken token = default)
    {
        var schema = await InspectAsync(catalog, token);
        return new(session.Provider.Name, schema, MySqlSchemaPlanner.Fingerprint(schema));
    }

    /// <summary>保留有界运行历史，并通过宿主注入的持久化审计写入完整结果。</summary>
    private async Task RecordAsync(SchemaChangePlan plan, SchemaApplyResult result)
    {
        _history.Enqueue(result);
        while (_history.Count > 1000) _history.TryDequeue(out _);
        if (journal is not null) await journal.AppendAsync(new SchemaAuditEntry(plan, result), CancellationToken.None);
    }

    private void EnsureMySql()
    {
        if (session.Provider.Name != "mysql") throw new NotSupportedException("当前结构服务只实现了 MySQL，其他数据库必须使用对应适配器。");
        session.Provider.Validate(session.Options);
    }

    private async Task<string> ValidateTargetAsync(DbConnection connection, CancellationToken token)
    {
        var database = Convert.ToString(await ScalarAsync(connection, "SELECT DATABASE()", token), CultureInfo.InvariantCulture);
        if (database != session.Options.ExpectedDatabase) throw new InvalidOperationException("实际连接数据库与预期不一致。");
        var uuid = Convert.ToString(await ScalarAsync(connection, "SELECT @@server_uuid", token), CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(uuid)) throw new InvalidOperationException("无法确认 MySQL 服务器身份。");
        // 维护等显式绑定实例的调用方在每条实际连接核对UUID；普通调用继续原预览/执行身份绑定。
        if(expectedServerUuid is not null&&!string.Equals(uuid,expectedServerUuid,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("MySQL服务器身份与调用方审查范围不符。");
        return uuid + ":" + database;
    }

    private async Task<DatabaseSchema> ReadSchemaAsync(DbConnection connection, IReadOnlyList<string> managedTables, CancellationToken token, DbTransaction? transaction = null, bool requireExactNames = false)
    {
        var tables = new List<TableSchema>();
        string? sqlMode = requireExactNames
            ? Convert.ToString(await ScalarInTransactionAsync(connection, transaction, "SELECT @@SESSION.sql_mode", token), CultureInfo.InvariantCulture)
            : null;
        foreach (var name in managedTables.OrderBy(n => n, StringComparer.Ordinal))
        {
            MetadataValidation.RequireIdentifier(name);
            var layout = await ReadTableIndexLayoutAsync(connection, transaction, name, token);
            if (layout is null) continue;
            var columns = new List<ColumnSchema>();
            var binaryDefaults = new HashSet<string>(StringComparer.Ordinal);
            var hasAutoIncrement = false;
            var textDefaults = new HashSet<string>(StringComparer.Ordinal);
            await using (var command = session.Provider.CreateCommand(connection))
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT COLUMN_NAME,COLUMN_TYPE,IS_NULLABLE,COLUMN_KEY,COLUMN_DEFAULT,EXTRA,DATA_TYPE," +
                    "c.CHARACTER_SET_NAME,COLLATION_NAME,COLUMN_COMMENT,cs.MAXLEN FROM information_schema.COLUMNS c " +
                    "LEFT JOIN information_schema.CHARACTER_SETS cs ON cs.CHARACTER_SET_NAME=c.CHARACTER_SET_NAME " +
                    "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table ORDER BY ORDINAL_POSITION";
                AddParameters(command, [("@table", name)]);
                await using var reader = await command.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    var columnName = reader.GetString(0);
                    var type = NormalizeType(reader.GetString(1));
                    var isText = StringColumnShape.TextCapacity(type).HasValue;
                    var logicalString = isText || reader.GetString(6) is "varchar" or "char";
                    var rawDefault = reader.IsDBNull(4) ? null : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture);
                    var defaultSql = rawDefault is null ? null : logicalString ? MySqlTextDefault.Format(rawDefault) : rawDefault;
                    var extra=reader.GetString(5);var generated=!string.IsNullOrWhiteSpace(extra);
                    hasAutoIncrement |= extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase);
                    // DEFAULT_GENERATED 同时用于表达式默认值，只有可无损还原的文本常量允许受管修改。
                    if (isText && rawDefault is not null && extra.Equals("DEFAULT_GENERATED", StringComparison.Ordinal))
                        textDefaults.Add(columnName);
                    // 按 MySQL 列名规则识别审计字段，只有固定默认且没有额外行为的列才解除保护。
                    if (extra == "DEFAULT_GENERATED" &&
                        MySqlSchemaPlanner.TryAuditTimestampDefault(columnName.ToLowerInvariant(), type, rawDefault, out var auditDefault))
                    {
                        defaultSql = auditDefault;
                        generated = false;
                    }
                    // 二进制默认先保留候选，必须再用 SHOW CREATE 核对，避免 COLUMN_DEFAULT 截断零字节。
                    if (MySqlBinaryDefault.Supports(type) && rawDefault is not null && extra is "" or "DEFAULT_GENERATED")
                        binaryDefaults.Add(columnName);
                    var characterSet = reader.IsDBNull(7) ? null : reader.GetString(7);
                    var collation = reader.IsDBNull(8) ? null : reader.GetString(8);
                    var comment = reader.GetString(9);
                    columns.Add(new ColumnSchema(columnName, type, reader.GetString(2) == "YES", reader.GetString(3) == "PRI", defaultSql,generated)
                    {
                        MySqlAttributes = characterSet is null && collation is null && comment.Length == 0
                            ? null : new(characterSet, collation, comment),
                        MySqlCharacterWidth = reader.IsDBNull(10) ? null : Convert.ToInt32(reader.GetValue(10), CultureInfo.InvariantCulture)
                    });
                }
            }
            if (columns.Any(column => column.StoreType == "point"))
                await ReadPointReferencesAsync(connection, transaction, name, columns, token);
            var indexes = await ReadIndexesAsync(connection, transaction, name, token);
            string ddl;
            await using (var ddlCommand = session.Provider.CreateCommand(connection))
            {
                ddlCommand.Transaction = transaction;
                ddlCommand.CommandText = "SHOW CREATE TABLE " + MySqlSchemaPlanner.Quote(name);
                await using var ddlReader = await ddlCommand.ExecuteReaderAsync(token);
                if (!await ddlReader.ReadAsync(token)) throw new InvalidOperationException("结构反查期间表发生变化。");
                if (requireExactNames && ddlReader.GetString(0) != name)
                    throw new InvalidOperationException($"物理表 {name} 的大小写与指定名称不一致。");
                ddl = ddlReader.GetString(1);
            }
            // 原表选项的当前序列值与结构无关，文本内容仍须留在快照和指纹中。
            var hasCounter = hasAutoIncrement && ddl.Contains(MySqlTableDefinition.AutoIncrementOption, StringComparison.Ordinal);
            if (sqlMode is null && ((hasCounter || textDefaults.Count > 0 || binaryDefaults.Count > 0) && ddl.Contains('\\') ||
                columns.Any(column => column.MySqlAttributes?.Comment.IndexOfAny(['\\', '\0', '\u001a']) >= 0)))
            {
                var value = await ScalarInTransactionAsync(connection, transaction, "SELECT @@SESSION.sql_mode", token);
                sqlMode = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }
            if (hasCounter) ddl = MySqlTableDefinition.WithoutAutoIncrementCounter(ddl, sqlMode);
            for (var index = 0; index < columns.Count; index++)
            {
                var column = columns[index];
                if (textDefaults.Contains(column.Name) &&
                    MySqlTextDefault.TryReadCreateDefault(ddl, column.Name, column.StoreType, sqlMode, out var textDefault))
                    columns[index] = column with { DefaultSql = textDefault, Generated = false };
                if (!binaryDefaults.Contains(column.Name)) continue;
                columns[index] = MySqlBinaryDefault.TryReadCreateDefault(ddl, column.Name, column.StoreType, out var binaryDefault, sqlMode)
                    ? column with { DefaultSql = binaryDefault, Generated = false }
                    : column with { Generated = true };
            }
            tables.Add(new TableSchema(name, columns, ddl, indexes) { MySqlIndexLayout = layout });
        }
        return new DatabaseSchema(session.Options.ExpectedDatabase, tables)
        {
            NoBackslashEscapes = MySqlTableDefinition.NoBackslashEscapes(sqlMode),
            NewTableIndexLayout = tables.Count < managedTables.Count
                ? await ReadNewTableIndexLayoutAsync(connection, transaction, token) : null
        };
    }

    /// <summary>显式建表沿用实例默认行格式，空库无法从表定义获取该值。</summary>
    private async Task<MySqlIndexLayout> ReadNewTableIndexLayoutAsync(DbConnection connection, DbTransaction? transaction,
        CancellationToken token)
    {
        await using var command = session.Provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = "SELECT @@GLOBAL.innodb_page_size,@@GLOBAL.innodb_default_row_format";
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw new InvalidOperationException("无法核对目标实例的新表索引键长限制。");
        return new(null, Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), reader.GetString(1));
    }

    /// <summary>在同一反查连接读取表归属、默认字符集宽度以及决定键长的 InnoDB 参数。</summary>
    private async Task<MySqlIndexLayout?> ReadTableIndexLayoutAsync(DbConnection connection, DbTransaction? transaction,
        string table, CancellationToken token)
    {
        await using var command = session.Provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = "SELECT t.TABLE_TYPE,t.ENGINE,t.ROW_FORMAT,cs.MAXLEN,@@innodb_page_size " +
            "FROM information_schema.TABLES t " +
            "LEFT JOIN information_schema.COLLATIONS co ON co.COLLATION_NAME=t.TABLE_COLLATION " +
            "LEFT JOIN information_schema.CHARACTER_SETS cs ON cs.CHARACTER_SET_NAME=co.CHARACTER_SET_NAME " +
            "WHERE t.TABLE_SCHEMA=DATABASE() AND t.TABLE_NAME=@table";
        AddParameters(command, [("@table", table)]);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != "BASE TABLE") throw new InvalidOperationException("实体表名称被视图占用，禁止覆盖。");
        if (reader.IsDBNull(1) || !string.Equals(reader.GetString(1), "InnoDB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("受管辖表必须使用 InnoDB，以保证业务事务。");
        return new(reader.IsDBNull(3) ? null : Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture), reader.IsDBNull(2) ? "" : reader.GetString(2));
    }

    /// <summary>公开结构指纹之外，执行者还须使用预览时确认的私有索引字节信息。</summary>
    private static bool SameIndexSizing(DatabaseSchema before, DatabaseSchema after) =>
        before.NewTableIndexLayout == after.NewTableIndexLayout &&
        before.Tables.Select(table => table.MySqlIndexLayout).SequenceEqual(after.Tables.Select(table => table.MySqlIndexLayout)) &&
        before.Tables.SelectMany(table => table.Columns.Select(column => column.MySqlCharacterWidth))
            .SequenceEqual(after.Tables.SelectMany(table => table.Columns.Select(column => column.MySqlCharacterWidth)));

    /// <summary>改列后重新读取原物理属性，防止类型核验通过却丢失列注释或排序语义。</summary>
    private static void VerifyRetainedColumnAttributes(DatabaseSchema before, DatabaseSchema after,
        IReadOnlyList<YzpCutoverReferenceReview>? convertedReferences)
    {
        var converted = convertedReferences?.Select(reference => (reference.Table, reference.Column)).ToHashSet();
        foreach (var original in before.Tables)
        {
            var current = after.Tables.SingleOrDefault(table => table.Name == original.Name);
            if (current is null) continue;
            var columns = current.Columns.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
            if (original.Columns.Any(column => columns.TryGetValue(column.Name, out var found) &&
                (converted?.Contains((original.Name, column.Name)) == true
                    ? (!YzpCutoverSchema.IsColumnOption(original.Name, column.Name) &&
                        (found.MySqlAttributes?.CharacterSet is not null || found.MySqlAttributes?.Collation is not null)) ||
                        (found.MySqlAttributes?.Comment ?? "") != (column.MySqlAttributes?.Comment ?? "")
                    : found.MySqlAttributes != column.MySqlAttributes)))
                throw new InvalidOperationException("核验发现原列的字符集、排序规则或注释发生变化。");
        }
    }

    /// <summary>只为含 POINT 的表读取空间约束，保留未指定与显式 SRID 0 的区别。</summary>
    private async Task ReadPointReferencesAsync(DbConnection connection, DbTransaction? transaction, string table,
        List<ColumnSchema> columns, CancellationToken token)
    {
        var remaining = columns.Select((column, index) => (column, index))
            .Where(item => item.column.StoreType == "point").ToDictionary(item => item.column.Name, item => item.index, StringComparer.Ordinal);
        await using var command = session.Provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = "SELECT COLUMN_NAME,SRS_ID FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND DATA_TYPE='point'";
        AddParameters(command, [("@table", table)]);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            if (!remaining.Remove(reader.GetString(0), out var index))
                throw new InvalidOperationException("读取空间约束期间 POINT 列定义已变化。");
            if (!reader.IsDBNull(1))
                columns[index] = columns[index] with { SpatialReferenceId = Convert.ToUInt32(reader.GetValue(1), CultureInfo.InvariantCulture) };
        }
        if (remaining.Count != 0)
            throw new InvalidOperationException("读取空间约束期间 POINT 列定义已变化。");
    }

    /// <summary>反查索引的物理属性。旧 MySQL 的 SHOW INDEX 没有可见性列，此时索引均可见。</summary>
    private async Task<IReadOnlyList<IndexSchema>> ReadIndexesAsync(DbConnection connection, DbTransaction? transaction, string table, CancellationToken token)
    {
        await using var command = session.Provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = "SHOW INDEX FROM " + MySqlSchemaPlanner.Quote(table);
        await using var reader = await command.ExecuteReaderAsync(token);
        var name = reader.GetOrdinal("Key_name");
        var nonUnique = reader.GetOrdinal("Non_unique");
        var position = reader.GetOrdinal("Seq_in_index");
        var column = reader.GetOrdinal("Column_name");
        var direction = reader.GetOrdinal("Collation");
        var prefix = reader.GetOrdinal("Sub_part");
        var type = reader.GetOrdinal("Index_type");
        var visible = Enumerable.Range(0, reader.FieldCount)
            .FirstOrDefault(index => string.Equals(reader.GetName(index), "Visible", StringComparison.OrdinalIgnoreCase), -1);
        var rows = new List<(string Name, bool Unique, int Position, string Column, string Direction, bool Unsupported)>();
        while (await reader.ReadAsync(token))
        {
            var indexName = reader.GetString(name);
            if (indexName == "PRIMARY") continue;
            var expression = reader.IsDBNull(column);
            var physicalDirection = reader.IsDBNull(direction) ? "ASC" : reader.GetString(direction) switch
            {
                "A" => "ASC",
                "D" => "DESC",
                _ => throw new NotSupportedException("结构反查遇到未知索引方向。"),
            };
            var unsupported = expression || !reader.IsDBNull(prefix) || reader.GetString(type) != "BTREE" ||
                (visible >= 0 && reader.GetString(visible) != "YES");
            rows.Add((indexName, Convert.ToInt32(reader.GetValue(nonUnique), CultureInfo.InvariantCulture) == 0,
                Convert.ToInt32(reader.GetValue(position), CultureInfo.InvariantCulture),
                expression ? "<expression>" : reader.GetString(column), physicalDirection, unsupported));
        }

        return rows.GroupBy(row => row.Name, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var parts = group.OrderBy(row => row.Position).ToArray();
                return IndexDirectionRules.Normalize(new IndexSchema(group.Key, parts[0].Unique, parts.Select(row => row.Column).ToArray())
                {
                    Directions = parts.Select(row => row.Direction).ToArray(),
                    HasUnsupportedPhysicalFeatures = parts.Any(row => row.Unsupported),
                });
            }).ToArray();
    }

    private static string NormalizeType(string type)
    {
        var result = type.ToLowerInvariant();
        if (Regex.IsMatch(result, @"^int(?:\(\d+\))?$")) return "int";
        if (Regex.IsMatch(result, @"^bigint(?:\(\d+\))?$")) return "bigint";
        return result;
    }

    private string LockName() => "metarill:schema:" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(session.Options.ExpectedDatabase)))[..32];
    private static string Sign(SchemaChangePlan plan) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan)));
    private async Task<object?> ScalarAsync(DbConnection connection, string sql, CancellationToken token, params (string, object)[] parameters)
        => await ScalarInTransactionAsync(connection, null, sql, token, parameters);
    /// <summary>反向检查的元信息查询加入已持有MDL的只读流程，其他调用保持原无事务行为。</summary>
    private async Task<object?> ScalarInTransactionAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken token, params (string, object)[] parameters)
    {
        await using var command = session.Provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);
        return await command.ExecuteScalarAsync(token);
    }
    private static void AddParameters(DbCommand command, (string Name, object Value)[] parameters)
    {
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
