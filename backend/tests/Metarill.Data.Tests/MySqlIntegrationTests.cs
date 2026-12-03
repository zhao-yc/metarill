using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using FreeSql.DataAnnotations;
using Xunit;

namespace Metarill.Data.Tests;

/// <summary>只有显式提供专用测试配置才运行，普通 CI 必须报告跳过而不能冒充真实数据库验收。</summary>
public sealed class MySqlIntegrationFactAttribute : FactAttribute
{
    public MySqlIntegrationFactAttribute()
    {
        var path = Environment.GetEnvironmentVariable("METARILL_TEST_SETTINGS");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) Skip = "未提供 METARILL_TEST_SETTINGS 专用 MySQL 配置。";
    }
}

public sealed class MySqlIntegrationTests
{
    /// <summary>受管草案保留每类 BLOB 的字节容量和默认值，真实扩宽不转换原数据。</summary>
    [MySqlIntegrationFact]
    public async Task Schema_imports_and_widens_bounded_blob_types()
    {
        using var session = new DatabaseSession(ReadOptions());
        var service = new SchemaService(session);
        var table = "mt_test_blob_width_" + Guid.NewGuid().ToString("N")[..12];
        var quoted = session.Provider.QuoteIdentifier(table);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE {quoted} (id BIGINT NOT NULL PRIMARY KEY,
                thumbnail TINYBLOB NULL DEFAULT (X''), raw_data BLOB NULL DEFAULT (X'00FF007F'),
                payload MEDIUMBLOB NULL) ENGINE=InnoDB
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            var tiny = Enumerable.Repeat((byte)255, 255).ToArray();
            var blob = Enumerable.Repeat((byte)128, 65_535).ToArray();
            var medium = Enumerable.Range(0, 69_000).Select(value => (byte)(value % 256)).ToArray();
            command.CommandText = $"INSERT INTO {quoted} (id,thumbnail,raw_data,payload) VALUES (1,@tiny,@blob,@medium),(2,NULL,NULL,NULL)";
            foreach (var (key, value) in new[] { ("@tiny", tiny), ("@blob", blob), ("@medium", medium) })
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = key;
                parameter.DbType = System.Data.DbType.Binary;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            Assert.Equal(2, await command.ExecuteNonQueryAsync());
            command.Parameters.Clear();

            var source = await service.InspectForImportAsync([table]);
            var draft = SchemaImportDraftCompiler.Compile(source, "100");
            Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join(" | ", draft.Issues.Select(issue => issue.Message)));
            var catalog = draft.LogicalMetadata;
            var thumbnail = Assert.Single(catalog.ConfigColumns, column => column.ColumnName == "thumbnail");
            var raw = Assert.Single(catalog.ConfigColumns, column => column.ColumnName == "raw_data");
            var payload = Assert.Single(catalog.ConfigColumns, column => column.ColumnName == "payload");
            Assert.Equal("tinyblob", thumbnail.ColumnLength);
            Assert.Equal("blob", raw.ColumnLength);
            Assert.Equal("mediumblob", payload.ColumnLength);
            Assert.Equal(BinaryFieldValue.EmptyDefault, thumbnail.DefaultValue);
            Assert.Equal("AP8Afw==", raw.DefaultValue);
            Assert.Empty(payload.DefaultValue);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);

            thumbnail.ColumnLength = "blob";
            raw.ColumnLength = "mediumblob";
            payload.ColumnLength = "";
            var plan = await service.PreviewAsync(catalog);
            Assert.Equal(3, plan.Changes.Count);
            Assert.All(plan.Changes, change => Assert.Equal("widenColumn", change.Kind));
            Assert.True((await service.ApplyAsync(plan)).Succeeded);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);

            command.CommandText = $"INSERT INTO {quoted} (id) VALUES (3)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            command.CommandText = $"SELECT thumbnail,raw_data,payload FROM {quoted} ORDER BY id";
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(tiny, reader.GetFieldValue<byte[]>(0));
                Assert.Equal(blob, reader.GetFieldValue<byte[]>(1));
                Assert.Equal(medium, reader.GetFieldValue<byte[]>(2));
                Assert.True(await reader.ReadAsync());
                Assert.True(reader.IsDBNull(0) && reader.IsDBNull(1) && reader.IsDBNull(2));
                Assert.True(await reader.ReadAsync());
                Assert.Empty(reader.GetFieldValue<byte[]>(0));
                Assert.Equal(new byte[] { 0, 255, 0, 127 }, reader.GetFieldValue<byte[]>(1));
                Assert.True(reader.IsDBNull(2));
                Assert.False(await reader.ReadAsync());
            }
            thumbnail.ColumnLength = "tinyblob";
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    /// <summary>对既有两种文本列反查、扩宽并核对原数据和省略字段默认值。</summary>
    [MySqlIntegrationFact]
    public async Task Schema_imports_and_widens_tinytext_and_mediumtext()
    {
        using var session = new DatabaseSession(ReadOptions());
        var service = new SchemaService(session);
        var table = "mt_test_text_width_" + Guid.NewGuid().ToString("N")[..12];
        var quoted = session.Provider.QuoteIdentifier(table);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE {quoted} (id BIGINT NOT NULL PRIMARY KEY,
                title TINYTEXT NULL DEFAULT (''), body MEDIUMTEXT NOT NULL DEFAULT ('默认正文'))
                ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            command.CommandText = $"""
                INSERT INTO {quoted} (id, title, body)
                VALUES (1, CONCAT(REPEAT('😀', 63), 'abc'), REPEAT('猫', 23000))
                """;
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            var source = await service.InspectForImportAsync([table]);
            var draft = SchemaImportDraftCompiler.Compile(source, "100");
            Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join(" | ", draft.Issues.Select(issue => issue.Message)));
            var catalog = draft.LogicalMetadata;
            var title = Assert.Single(catalog.ConfigColumns, column => column.ColumnName == "title");
            var body = Assert.Single(catalog.ConfigColumns, column => column.ColumnName == "body");
            Assert.Equal("tinytext", title.ColumnLength);
            Assert.Equal(1, title.IsEmptyStringDefault);
            Assert.Equal("mediumtext", body.ColumnLength);
            Assert.Equal("默认正文", body.DefaultValue);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);

            title.ColumnLength = "text";
            body.ColumnLength = "longtext";
            var plan = await service.PreviewAsync(catalog);
            Assert.Equal(2, plan.Changes.Count);
            Assert.All(plan.Changes, change => Assert.Equal("widenColumn", change.Kind));
            Assert.True((await service.ApplyAsync(plan)).Succeeded);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);

            command.CommandText = $"INSERT INTO {quoted} (id) VALUES (2)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            command.CommandText = $"SELECT title, body, OCTET_LENGTH(title), OCTET_LENGTH(body) FROM {quoted} ORDER BY id";
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(string.Concat(Enumerable.Repeat("😀", 63)) + "abc", reader.GetString(0));
                Assert.Equal(new string('猫', 23_000), reader.GetString(1));
                Assert.Equal(255L, reader.GetInt64(2));
                Assert.Equal(69_000L, reader.GetInt64(3));
                Assert.True(await reader.ReadAsync());
                Assert.Equal("", reader.GetString(0));
                Assert.Equal("默认正文", reader.GetString(1));
                Assert.False(await reader.ReadAsync());
            }
            title.ColumnLength = "tinytext";
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    /// <summary>真实扩宽小数和时间精度后，已有边界值、反查精度及省略列的默认值均可准确读回。</summary>
    [MySqlIntegrationFact]
    public async Task Schema_widens_decimal_and_time_precision_without_changing_existing_values()
    {
        using var session = new DatabaseSession(ReadOptions());
        var service = new SchemaService(session);
        var table = "mt_test_precision_" + Guid.NewGuid().ToString("N")[..12];
        var quoted = session.Provider.QuoteIdentifier(table);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE {quoted} (id BIGINT NOT NULL PRIMARY KEY,
              amount DECIMAL(8,2) NULL DEFAULT -123.45,
              duration TIME(2) NULL DEFAULT '-12:34:56.25',
              booked_at DATETIME(2) NULL DEFAULT '2020-02-29 01:02:03.45')
              ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            command.CommandText = $"""
                INSERT INTO {quoted} (id, amount, duration, booked_at)
                VALUES (1, 999999.99, '-838:59:59', '2024-02-29 23:59:59.99')
                """;
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            var amount = new ColumnMetadata { Id = "amount", ConfigTableId = "table", ColumnName = "amount",
                LogicalType = "decimal", Precision = 10, Scale = 4, DefaultValue = "-123.45" };
            var duration = new ColumnMetadata { Id = "duration", ConfigTableId = "table", ColumnName = "duration",
                LogicalType = "time", ColumnType = "time(6)", DefaultValue = "-12:34:56.25" };
            var catalog = new MetadataCatalog
            {
                YzProjectId = "100",
                ConfigTables = [new() { Id = "table", TableName = table }],
                ConfigColumns = [
                    new() { Id = "id", ConfigTableId = "table", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                    amount, duration,
                    new() { Id = "booked_at", ConfigTableId = "table", ColumnName = "booked_at",
                        LogicalType = "datetime", ColumnType = "datetime(6)", DefaultValue = "2020-02-29 01:02:03.45" }]
            };
            var plan = await service.PreviewAsync(catalog);
            Assert.Equal(3, plan.Changes.Count);
            Assert.All(plan.Changes, change => Assert.Equal("widenColumn", change.Kind));
            Assert.True((await service.ApplyAsync(plan)).Succeeded);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);
            var actual = Assert.Single((await service.InspectAsync(catalog)).Tables);
            Assert.Equal("decimal(10,4)", Assert.Single(actual.Columns, column => column.Name == "amount").StoreType);
            Assert.Equal("time(6)", Assert.Single(actual.Columns, column => column.Name == "duration").StoreType);
            Assert.Equal("datetime(6)", Assert.Single(actual.Columns, column => column.Name == "booked_at").StoreType);

            command.CommandText = $"INSERT INTO {quoted} (id) VALUES (2)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            command.CommandText = $"""
                SELECT CAST(amount AS CHAR), CAST(duration AS CHAR), DATE_FORMAT(booked_at, '%Y-%m-%d %H:%i:%s.%f')
                FROM {quoted} ORDER BY id
                """;
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal("999999.9900", reader.GetString(0));
                Assert.Equal("-838:59:59.000000", reader.GetString(1));
                Assert.Equal("2024-02-29 23:59:59.990000", reader.GetString(2));
                Assert.True(await reader.ReadAsync());
                Assert.Equal("-123.4500", reader.GetString(0));
                Assert.Equal("-12:34:56.250000", reader.GetString(1));
                Assert.Equal("2020-02-29 01:02:03.450000", reader.GetString(2));
                Assert.False(await reader.ReadAsync());
            }
            amount.Precision = 9;
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
            amount.Precision = 10;
            duration.ColumnType = "time(3)";
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    /// <summary>已有混合大小写列和索引能直接预览，并沿原拼写执行原定向改列。</summary>
    [MySqlIntegrationFact]
    public async Task Schema_sync_keeps_physical_case_of_existing_columns_and_indexes()
    {
        using var session = new DatabaseSession(ReadOptions());
        var service = new SchemaService(session);
        var table = "mt_test_case_" + Guid.NewGuid().ToString("N")[..12];
        var quoted = session.Provider.QuoteIdentifier(table);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE {quoted} (ID BIGINT NOT NULL PRIMARY KEY,
              State_Code INT NULL, Display_Name VARCHAR(40) NULL,
              INDEX Ix_State (State_Code DESC, Display_Name ASC))
              ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            command.CommandText = $"INSERT INTO {quoted} (id, state_code, display_name) VALUES (1,5,'现有记录')";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            var name = new ColumnMetadata { Id = "name", ConfigTableId = "table", ColumnName = "display_name",
                LogicalType = "string", ColumnLength = "40" };
            var normalIndex = JsonSerializer.SerializeToElement(new
                { id = "idx", indexName = "ix_state", configTableId = "table", isUnique = 0 });
            var catalog = new MetadataCatalog
            {
                YzProjectId = "100",
                ConfigTables = [new() { Id = "table", TableName = table }],
                ConfigColumns = [
                    new() { Id = "id", ConfigTableId = "table", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                    new() { Id = "state", ConfigTableId = "table", ColumnName = "state_code", LogicalType = "int32" }, name],
                ConfigIndexes = [normalIndex],
                ConfigIndexColumns = [
                    JsonSerializer.SerializeToElement(new { configIndexId = "idx", configColumnId = "state", sortNo = 10, sortDirection = "DESC" }),
                    JsonSerializer.SerializeToElement(new { configIndexId = "idx", configColumnId = "name", sortNo = 20, sortDirection = "ASC" })]
            };
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);
            catalog.ConfigIndexes[0] = JsonSerializer.SerializeToElement(new
                { id = "idx", indexName = "ix_state", configTableId = "table", isUnique = 1 });
            var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
            Assert.Contains("已存在但结构不同", conflict.Message);
            catalog.ConfigIndexes[0] = normalIndex;

            name.ColumnLength = "64";
            var scope = new SchemaOperationScope(catalog.YzProjectId, 1, 1, SchemaOperationKind.ModifyColumn, name.Id);
            var scoped = await service.PreviewOperationAsync(scope, catalog);
            Assert.Equal("Display_Name", Assert.Single(scoped.Plan.Changes).Column);
            Assert.True((await service.ApplyOperationAsync(scope, catalog, scoped.Plan.Id, scoped.Confirmation)).Succeeded);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);
            var actual = Assert.Single((await service.InspectAsync(catalog)).Tables);
            Assert.Equal("varchar(64)", Assert.Single(actual.Columns, column => column.Name == "Display_Name").StoreType);
            Assert.Contains(actual.Columns, column => column is { Name: "ID", PrimaryKey: true });
            var index = Assert.Single(actual.Indexes!);
            Assert.Equal("Ix_State", index.Name);
            Assert.Equal(new[] { "State_Code", "Display_Name" }, index.Columns);
            Assert.Equal(new[] { "DESC", "ASC" }, index.Directions);
            command.CommandText = $"SELECT display_name FROM {quoted} WHERE id=1";
            Assert.Equal("现有记录", await command.ExecuteScalarAsync());
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    /// <summary>从独占样本读取原列属性，真实执行两种改列入口并核对数据与排序语义。</summary>
    [MySqlIntegrationFact]
    public async Task Schema_modify_keeps_live_column_attributes()
    {
        using var session = new DatabaseSession(ReadOptions());
        var service = new SchemaService(session);
        var table = "mt_test_attrs_" + Guid.NewGuid().ToString("N")[..12];
        var quoted = session.Provider.QuoteIdentifier(table);
        const string comment = "原注释 '甲'，路径 C:\\files\\";
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @@SESSION.sql_mode";
        var mode = Assert.IsType<string>(await command.ExecuteScalarAsync());
        var noBackslashEscapes = mode.Split(',').Contains("NO_BACKSLASH_ESCAPES", StringComparer.Ordinal);
        var commentSql = comment.Replace("'", "''", StringComparison.Ordinal);
        if (!noBackslashEscapes) commentSql = commentSql.Replace("\\", "\\\\", StringComparison.Ordinal);
        command.CommandText = $"""
            CREATE TABLE {quoted} (id BIGINT NOT NULL PRIMARY KEY,
              value VARCHAR(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL DEFAULT '初始' COMMENT '{commentSql}')
              ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            command.CommandText = $"INSERT INTO {quoted} (id, value) VALUES (1,'Alpha中文')";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            var field = new ColumnMetadata { Id = "text", ConfigTableId = "table", ColumnName = "value",
                LogicalType = "string", ColumnLength = "96", DefaultValue = "初始" };
            var catalog = new MetadataCatalog
            {
                YzProjectId = "100",
                ConfigTables = [new() { Id = "table", TableName = table }],
                ConfigColumns = [new() { Id = "id", ConfigTableId = "table", ColumnName = "id",
                    LogicalType = "int64", IsDbNotNull = 1 }, field]
            };

            var plan = await service.PreviewAsync(catalog);
            Assert.Contains("CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", Assert.Single(plan.Changes).Sql);
            Assert.True((await service.ApplyAsync(plan)).Succeeded);
            await VerifyColumnAsync(96);

            field.ColumnLength = "128";
            var scope = new SchemaOperationScope(catalog.YzProjectId, 1, 1, SchemaOperationKind.ModifyColumn, field.Id);
            var scoped = await service.PreviewOperationAsync(scope, catalog);
            Assert.Contains("COMMENT", Assert.Single(scoped.Plan.Changes).Sql);
            Assert.True((await service.ApplyOperationAsync(scope, catalog, scoped.Plan.Id, scoped.Confirmation)).Succeeded);
            await VerifyColumnAsync(128);
            Assert.Empty((await service.PreviewAsync(catalog)).Changes);
            command.CommandText = $"SELECT value FROM {quoted} WHERE id=1";
            Assert.Equal("Alpha中文", await command.ExecuteScalarAsync());
            command.CommandText = $"SELECT COUNT(*) FROM {quoted} WHERE value='alpha中文'";
            Assert.Equal(0L, await command.ExecuteScalarAsync());
        }
        finally { await DropTemporaryAsync(session, table); }

        async Task VerifyColumnAsync(long length)
        {
            command.CommandText = "SELECT CHARACTER_MAXIMUM_LENGTH, CHARACTER_SET_NAME, COLLATION_NAME, COLUMN_COMMENT, COLUMN_DEFAULT " +
                "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME='value'";
            command.Parameters.Clear();
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@table";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(length, reader.GetInt64(0));
            Assert.Equal("utf8mb4", reader.GetString(1));
            Assert.Equal("utf8mb4_bin", reader.GetString(2));
            Assert.Equal(comment, reader.GetString(3));
            Assert.Equal("初始", reader.GetString(4));
        }
    }

    /// <summary>真实序列变化不使计划过期，但默认值、列注释和表注释不得被归一成相同文本。</summary>
    [MySqlIntegrationFact]
    public async Task Schema_snapshot_preserves_counter_text_and_ignores_only_the_sequence_position()
    {
        using var session = new DatabaseSession(ReadOptions());
        var service = new SchemaService(session);
        var table = "mt_test_counter_" + Guid.NewGuid().ToString("N");
        var quoted = session.Provider.QuoteIdentifier(table);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE {quoted} (id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
              note VARCHAR(96) DEFAULT '默认值 AUTO_INCREMENT=25' COMMENT '字段注释 AUTO_INCREMENT=31',
              path_hint VARCHAR(96) DEFAULT 'C:\\files\\')
              ENGINE=InnoDB AUTO_INCREMENT=11 COMMENT='表注释 AUTO_INCREMENT=39'
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            var first = (await service.InspectForImportAsync([table])).Snapshot;
            var actual = Assert.Single(first.Schema.Tables);
            var ddl = Assert.IsType<string>(actual.SnapshotDefinition);
            Assert.Contains("DEFAULT '默认值 AUTO_INCREMENT=25'", ddl);
            Assert.Contains("字段注释 AUTO_INCREMENT=31", ddl);
            Assert.Contains("表注释 AUTO_INCREMENT=39", ddl);
            Assert.DoesNotContain("ENGINE=InnoDB AUTO_INCREMENT=", ddl);
            Assert.True(Assert.Single(actual.Columns, column => column.Name == "id").Generated);

            command.CommandText = $"INSERT INTO {quoted} () VALUES ()";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            command.CommandText = $"SELECT id FROM {quoted}";
            Assert.Equal(11L, await command.ExecuteScalarAsync());
            var advanced = (await service.InspectForImportAsync([table])).Snapshot;
            Assert.Equal(first.Fingerprint, advanced.Fingerprint);

            command.CommandText = $"ALTER TABLE {quoted} COMMENT='表注释 AUTO_INCREMENT=40'";
            await command.ExecuteNonQueryAsync();
            var changed = (await service.InspectForImportAsync([table])).Snapshot;
            Assert.Contains("表注释 AUTO_INCREMENT=40", Assert.Single(changed.Schema.Tables).SnapshotDefinition);
            Assert.NotEqual(first.Fingerprint, changed.Fingerprint);
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    [MySqlIntegrationFact]
    public async Task Preview_apply_indexes_crud_and_transaction_rollback_are_real()
    {
        var options = ReadOptions();
        using var session = new DatabaseSession(options);
        var schema = new SchemaService(session);
        var table = "mt_test_schema_" + Guid.NewGuid().ToString("N")[..12];
        var catalog = Catalog(table);
        try
        {
            var preview = await schema.PreviewAsync(catalog);
            Assert.Single(preview.Changes);
            Assert.Empty((await schema.InspectAsync(catalog)).Tables);
            var result = await schema.ApplyAsync(preview);
            Assert.True(result.Succeeded);
            Assert.Equal(1, result.AppliedStatements);
            await Assert.ThrowsAsync<InvalidOperationException>(() => schema.ApplyAsync(preview));
            Assert.Empty((await schema.PreviewAsync(catalog)).Changes);
            var actual = Assert.Single((await schema.InspectAsync(catalog)).Tables);
            Assert.Contains(actual.Indexes!, index => index.Name == "ix_name" && index.Unique);

            await session.InTransactionAsync(async () =>
            {
                await session.Insert<TestRow>().AsTable(table).AppendData(new TestRow { Id = 9007199254740993, Name = "中文'参数;--" }).ExecuteAffrowsAsync();
                await session.InTransactionAsync(async () =>
                {
                    Assert.Same(session.CurrentTransaction, session.CurrentTransaction);
                    await session.Update<TestRow>().AsTable(table).Set(r => r.Name, "已提交").Where(r => r.Id == 9007199254740993).ExecuteAffrowsAsync();
                    return 0;
                });
                return 0;
            });
            Assert.Equal("已提交", (await session.Select<TestRow>().AsTable((_, _) => table).Where(r => r.Id == 9007199254740993).FirstAsync()).Name);

            await Assert.ThrowsAsync<InvalidOperationException>(() => session.InTransactionAsync<int>(async () =>
            {
                await session.Insert<TestRow>().AsTable(table).AppendData(new TestRow { Id = 2, Name = "应回滚" }).ExecuteAffrowsAsync();
                throw new InvalidOperationException("验证完整回滚");
            }));
            Assert.Equal(1, await session.Select<TestRow>().AsTable((_, _) => table).CountAsync());
            var missingRequired = Catalog(table);
            missingRequired.ConfigColumns.Add(new() { Id = "required", ConfigTableId = "table", ColumnName = "required_value", LogicalType = "string", IsDbNotNull = 1 });
            await Assert.ThrowsAsync<InvalidOperationException>(() => schema.PreviewAsync(missingRequired));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            System.Data.Common.DbTransaction? firstTransaction = null;
            var first = session.InTransactionAsync(async () =>
            {
                firstTransaction = session.CurrentTransaction;
                entered.SetResult();
                await release.Task;
                await session.Insert<TestRow>().AsTable(table).AppendData(new TestRow { Id = 3, Name = "并发一" }).ExecuteAffrowsAsync();
                return 0;
            });
            await entered.Task;
            var second = session.InTransactionAsync(async () =>
            {
                Assert.NotSame(firstTransaction, session.CurrentTransaction);
                await session.Insert<TestRow>().AsTable(table).AppendData(new TestRow { Id = 4, Name = "并发二" }).ExecuteAffrowsAsync();
                return 0;
            });
            try { await second; }
            finally { release.TrySetResult(); }
            await first;
            Assert.Equal(3, await session.Select<TestRow>().AsTable((_, _) => table).CountAsync());
            Assert.Contains(schema.History, h => h.Succeeded);
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    [MySqlIntegrationFact]
    public async Task Drift_and_tampered_sql_are_rejected_before_execution()
    {
        using var session = new DatabaseSession(ReadOptions());
        var schema = new SchemaService(session);
        var table = "mt_test_drift_" + Guid.NewGuid().ToString("N")[..12];
        var catalog = Catalog(table);
        try
        {
            var preview = await schema.PreviewAsync(catalog);
            var tampered = preview with { Changes = [new("createTable", table, null, "DROP TABLE yz_manager")] };
            await Assert.ThrowsAsync<InvalidOperationException>(() => schema.ApplyAsync(tampered));
            Assert.Empty((await schema.InspectAsync(catalog)).Tables);
            await schema.ApplyAsync(await schema.PreviewAsync(catalog));
            preview = await schema.PreviewAsync(catalog);
            await using (var connection = session.Provider.CreateConnection(session.Options))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"ALTER TABLE {session.Provider.QuoteIdentifier(table)} ADD COLUMN drift_value int NULL";
                await command.ExecuteNonQueryAsync();
            }
            var error = await Assert.ThrowsAsync<SchemaApplyException>(() => schema.ApplyAsync(preview));
            Assert.Equal(0, error.Result.AppliedStatements);
            Assert.False(error.Result.Succeeded);
        }
        finally { await DropTemporaryAsync(session, table); }
    }

    /// <summary>真实 MySQL 区分两种零字节默认、显式 NULL 和没有默认，并能通过结构草案还原。</summary>
    [MySqlIntegrationFact]
    public async Task Empty_binary_defaults_apply_and_reverse_on_real_mysql()
    {
        var options = ReadOptions();
        using var session = new DatabaseSession(options);
        var schema = new SchemaService(session);
        var table = "mt_test_binary_default_" + Guid.NewGuid().ToString("N")[..12];
        var catalog = new MetadataCatalog
        {
            ConfigTables = [new() { Id = "table", TableName = table }],
            ConfigColumns = [
                new() { Id = "id", ConfigTableId = "table", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                new() { Id = "v", ConfigTableId = "table", ColumnName = "value_var", LogicalType = "binary", ColumnType = "blob", ColumnLength = "4", DefaultValue = BinaryFieldValue.EmptyDefault },
                new() { Id = "b", ConfigTableId = "table", ColumnName = "value_blob", LogicalType = "binary", ColumnType = "blob", DefaultValue = BinaryFieldValue.EmptyDefault },
                new() { Id = "n", ConfigTableId = "table", ColumnName = "no_default", LogicalType = "binary", ColumnType = "blob", ColumnLength = "4" }
            ]
        };
        var created = false;
        try
        {
            Assert.Empty((await schema.InspectAsync(catalog)).Tables);
            var preview = await schema.PreviewAsync(catalog);
            var ddl = Assert.Single(preview.Changes).Sql;
            Assert.Contains("`value_var` varbinary(4) NULL DEFAULT X''", ddl);
            Assert.Contains("`value_blob` longblob NULL DEFAULT (X'')", ddl);
            try
            {
                var result = await schema.ApplyAsync(preview);
                created = result.AppliedStatements == 1;
                Assert.True(result.Succeeded);
            }
            catch (SchemaApplyException error)
            {
                created = error.Result.AppliedStatements == 1;
                throw;
            }

            Assert.Empty((await schema.PreviewAsync(catalog)).Changes);
            var inspection = await schema.InspectForImportAsync([table]);
            Assert.Empty(inspection.Issues);
            var draft = SchemaImportDraftCompiler.Compile(inspection, "123");
            Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join("；", draft.Issues));
            Assert.Equal(BinaryFieldValue.EmptyDefault, draft.LogicalMetadata.ConfigColumns.Single(column => column.ColumnName == "value_var").DefaultValue);
            Assert.Equal(BinaryFieldValue.EmptyDefault, draft.LogicalMetadata.ConfigColumns.Single(column => column.ColumnName == "value_blob").DefaultValue);
            Assert.Empty(draft.LogicalMetadata.ConfigColumns.Single(column => column.ColumnName == "no_default").DefaultValue);
            Assert.Empty((await schema.PreviewAsync(draft.LogicalMetadata)).Changes);

            // 直接省略物理列取得服务端默认，再用显式 NULL 验证三种状态。
            await using var connection = session.Provider.CreateConnection(options);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            var quoted = session.Provider.QuoteIdentifier(table);
            command.CommandText = $"INSERT INTO {quoted} (id) VALUES (1)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            command.CommandText = $"INSERT INTO {quoted} (id,value_var,value_blob) VALUES (2,NULL,NULL)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
            command.CommandText = $"SELECT value_var,value_blob,no_default FROM {quoted} ORDER BY id";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Empty(reader.GetFieldValue<byte[]>(0));
            Assert.Empty(reader.GetFieldValue<byte[]>(1));
            Assert.True(reader.IsDBNull(2));
            Assert.True(await reader.ReadAsync());
            Assert.True(reader.IsDBNull(0) && reader.IsDBNull(1) && reader.IsDBNull(2));
            Assert.False(await reader.ReadAsync());
        }
        finally
        {
            if (created) await DropTemporaryAsync(session, table);
        }
        Assert.Empty((await schema.InspectAsync(catalog)).Tables);
    }

    private static MetadataCatalog Catalog(string name) => new()
    {
        ConfigTables = [new() { Id = "table", TableName = name }],
        ConfigColumns = [
            new() { Id = "id", ConfigTableId = "table", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "name", ConfigTableId = "table", ColumnName = "name", LogicalType = "string", ColumnLength = "100" },
            new() { Id = "delete", ConfigTableId = "table", ColumnName = "delete_no", LogicalType = "datetime" },
            new() { Id = "payload", ConfigTableId = "table", ColumnName = "payload", LogicalType = "json" },
            new() { Id = "amount", ConfigTableId = "table", ColumnName = "amount", LogicalType = "decimal" },
            new() { Id = "enabled", ConfigTableId = "table", ColumnName = "enabled", LogicalType = "bool" }
        ],
        ConfigIndexes = [JsonSerializer.SerializeToElement(new { id = "index", indexName = "ix_name", configTableId = "table", isUnique = 1 })],
        ConfigIndexColumns = [JsonSerializer.SerializeToElement(new { configIndexId = "index", configColumnId = "name", sortNo = 0 })]
    };

    private static DatabaseOptions ReadOptions()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("METARILL_TEST_SETTINGS")!));
        var options = settings.RootElement.GetProperty("Metarill").GetProperty("Database").Deserialize<DatabaseOptions>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        if (options.ExpectedDatabase is not "metarill_test" and not "metarill_business_test") throw new InvalidOperationException("真实集成测试只允许指定隔离测试库。");
        return options;
    }

    private static async Task DropTemporaryAsync(DatabaseSession session, string table)
    {
        if (!table.StartsWith("mt_test_", StringComparison.Ordinal)) throw new InvalidOperationException("只能清理当前测试临时表。");
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE IF EXISTS " + session.Provider.QuoteIdentifier(table);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestRow
    {
        [Column(Name = "id", IsPrimary = true)] public long Id { get; set; }
        [Column(Name = "name")] public string? Name { get; set; }
        [Column(Name = "delete_no")] public DateTime? DeleteNo { get; set; }
    }
}
