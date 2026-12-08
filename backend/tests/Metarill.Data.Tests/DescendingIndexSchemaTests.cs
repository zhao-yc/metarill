using System.Data;
using System.Data.Common;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;
namespace Metarill.Data.Tests;

/// <summary>真实结构服务配合只记录命令的离线连接；不把模拟反查当作MySQL已执行DDL。</summary>
public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>混合方向按字段排序绑定，创建／增索引SQL一致；改旧索引方向仍要求独立迁移。</summary>
    [Fact]
    public void Mixed_directions_survive_compile_sql_diff_and_reverse_draft()
    {
        var desired=MySqlSchemaPlanner.Compile(Catalog(),"direction_offline");var table=Assert.Single(desired.Tables);var index=Assert.Single(table.Indexes!);
        Assert.Equal(new[]{"value","id"},index.Columns);Assert.Equal(new[]{"DESC","ASC"},index.Directions);
        Assert.Contains("INDEX `yzp_idx_value` (`value` DESC, `id`)",Assert.Single(MySqlSchemaPlanner.Compare(new(desired.Database,[]),desired)).Sql);
        var noIndex=desired with{Tables=[table with{Indexes=[]}]};Assert.Contains("ADD INDEX `yzp_idx_value` (`value` DESC, `id`)",Assert.Single(MySqlSchemaPlanner.Compare(noIndex,desired)).Sql);
        Assert.Empty(MySqlSchemaPlanner.Compare(desired,desired));Assert.Empty(MySqlSchemaPlanner.Compare(desired,noIndex));
        var ascending=desired with{Tables=[table with{Indexes=[index with{Directions=null}]}]};Assert.Throws<InvalidOperationException>(()=>MySqlSchemaPlanner.Compare(ascending,desired));
        Assert.NotEqual(MySqlSchemaPlanner.Fingerprint(desired),MySqlSchemaPlanner.Fingerprint(ascending));
        var draft=SchemaImportDraftCompiler.Compile(new(new("mysql",desired,"source"),[]),"123");Assert.True(draft.ColumnsAndIndexesRepresentable,string.Join(";",draft.Issues));
        Assert.Equal(new[]{"DESC","ASC"},draft.LogicalMetadata.ConfigIndexColumns.Select(column=>column.GetProperty("sortDirection").GetString()));
        var roundtrip=MySqlSchemaPlanner.Compile(draft.LogicalMetadata,desired.Database);Assert.Empty(MySqlSchemaPlanner.Compare(desired,roundtrip));Assert.Empty(MySqlSchemaPlanner.Compare(roundtrip,desired));
    }
    /// <summary>省略和显式ASC必须保留旧JSON／指纹；未知或错位方向不能生成SQL或被摘要掩盖。</summary>
    [Fact]
    public void Ascending_legacy_shape_is_stable_and_invalid_direction_lists_fail_closed()
    {
        var index=new IndexSchema("yzp_idx_value",false,["value","id"]);Assert.Equal("{\"Name\":\"yzp_idx_value\",\"Unique\":false,\"Columns\":[\"value\",\"id\"]}",JsonSerializer.Serialize(index));
        DatabaseSchema Wrap(IndexSchema value)=>new("db",[new("record",[new("id","bigint",false,true),new("value","varchar(64)",true)],Indexes:[value])]);
        var original=Wrap(index);var explicitAsc=Wrap(index with{Directions=["ASC","asc"]});Assert.Equal(MySqlSchemaPlanner.Fingerprint(original),MySqlSchemaPlanner.Fingerprint(explicitAsc));Assert.Empty(MySqlSchemaPlanner.Compare(original,explicitAsc));
        foreach(var directions in new IReadOnlyList<string>[]{["DESC"],["ASC","DESC","ASC"],["ASC","DESC;DROP TABLE x"],["ASC",""]})
        {
            var invalid=Wrap(index with{Directions=directions});Assert.Throws<InvalidOperationException>(()=>MySqlSchemaPlanner.Compare(new("db",[]),invalid));Assert.Throws<InvalidOperationException>(()=>MySqlSchemaPlanner.Fingerprint(invalid));
            var draft=SchemaImportDraftCompiler.Compile(new(new("mysql",invalid,"source"),[]),"123");Assert.Contains(draft.Issues,issue=>issue.Code=="INDEX_UNREPRESENTABLE");
        }
    }
    /// <summary>读取真实服务的SHOW INDEX结果列，不能用SHOW CREATE字符串猜测ASC／DESC。</summary>
    [Fact]
    public async Task Snapshot_reads_each_collation_and_preview_detects_direction_conflict()
    {
        var provider=new RecordingProvider{TableExists=true,Directions=["D","A"]};using var session=Session(provider);var service=new SchemaService(session);
        var snapshot=await service.InspectAsync(Catalog());Assert.Equal(new[]{"DESC","ASC"},Assert.Single(snapshot.Tables[0].Indexes!).Directions);Assert.Empty(MySqlSchemaPlanner.Compare(snapshot,MySqlSchemaPlanner.Compile(Catalog(),"direction_offline")));
        provider.Directions=["A","A"];await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PreviewAsync(Catalog()));Assert.Equal(0,provider.Ddl);
        provider.Directions=["?","A"];await Assert.ThrowsAsync<NotSupportedException>(()=>service.InspectAsync(Catalog()));Assert.Equal(0,provider.Ddl);Assert.True(provider.FactoryCommands>0);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
    }
    /// <summary>接管反查在读取表前约束库与实例，以现有结构服务产生可校验的快照。</summary>
    [Fact]
    public async Task Named_snapshot_checks_server_before_reading_tables_and_issues_no_ddl()
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaService(session).InspectNamedTablesSnapshotAsync(["record"]));
        var wrongServer = new SchemaService(session, expectedServerUuid: "wrong-instance");
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrongServer.InspectNamedTablesSnapshotAsync(["record"]));
        Assert.Equal(0, provider.IndexReads);

        var service = new SchemaService(session, expectedServerUuid: provider.Uuid);
        await Assert.ThrowsAsync<ArgumentException>(() => service.InspectNamedTablesSnapshotAsync(["record", "RECORD"]));
        var snapshot = await service.InspectNamedTablesSnapshotAsync(["record"]);
        Assert.Equal("mysql", snapshot.Provider);
        Assert.Equal("direction_offline", snapshot.Schema.Database);
        Assert.Equal("record", Assert.Single(snapshot.Schema.Tables).Name);
        Assert.Equal(MySqlSchemaPlanner.Fingerprint(snapshot.Schema), snapshot.Fingerprint);

        provider.TableExists = false;
        Assert.Empty((await service.InspectNamedTablesSnapshotAsync(["record"])).Schema.Tables);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.Locks);
    }

    /// <summary>已存在的物理索引换名后仍是等价定义，原结构服务在预览阶段拒绝追加。</summary>
    [Fact]
    public async Task Preview_rejects_duplicate_definition_from_physical_snapshot()
    {
        var provider = new RecordingProvider { TableExists = true, Directions = ["D", "A"] };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        Assert.Empty((await service.PreviewAsync(catalog)).Changes);
        catalog.ConfigIndexes[0] = JsonSerializer.SerializeToElement(new
        {
            id = "index", configTableId = "table", indexName = "yzp_idx_new_name", isUnique = 0
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        Assert.Contains("yzp_idx_new_name", error.Message);
        Assert.Contains("yzp_idx_value", error.Message);
        Assert.Empty(service.History);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>两种建表入口使用目标实例限制，允许准确达到总长度上限的普通索引。</summary>
    [Theory]
    [InlineData(false, 8192, "DYNAMIC", "382", null)]
    [InlineData(false, 8192, "DYNAMIC", "383", "1536")]
    [InlineData(true, 4096, "DYNAMIC", "191", "768")]
    [InlineData(true, 16384, "COMPACT", "192", "767")]
    [InlineData(true, 16384, "REDUNDANT", "191", null)]
    public async Task New_table_preview_uses_target_innodb_limits(bool scoped, int pageSize, string defaultRowFormat,
        string length, string? expectedLimit)
    {
        var provider = new RecordingProvider { PageSize = pageSize, DefaultRowFormat = defaultRowFormat };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog("ASC");
        catalog.ConfigColumns.Single(column => column.Id == "value").ColumnLength = length;
        var scope = new SchemaOperationScope(catalog.YzProjectId, 1, 1, SchemaOperationKind.CreateTable, "table");
        Task<SchemaChangePlan> Preview() => scoped ? ScopedPreview() : service.PreviewAsync(catalog);
        async Task<SchemaChangePlan> ScopedPreview() => (await service.PreviewOperationAsync(scope, catalog)).Plan;

        if (expectedLimit is null)
            Assert.Equal("createTable", Assert.Single((await Preview()).Changes).Kind);
        else
        {
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(Preview);
            Assert.Contains("record.yzp_idx_value", error.Message);
            Assert.Contains(expectedLimit, error.Message);
        }
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>新表默认行格式改变时，空库的公开快照相同，待确认计划也不能执行。</summary>
    [Fact]
    public async Task Changed_default_row_format_rejects_new_table_apply_before_ddl()
    {
        var provider = new RecordingProvider();
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog("ASC");
        catalog.ConfigColumns.Single(column => column.Id == "value").ColumnLength = "192";
        var plan = await service.PreviewAsync(catalog);
        Assert.Equal("createTable", Assert.Single(plan.Changes).Kind);
        provider.DefaultRowFormat = "COMPACT";

        var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyAsync(plan));
        Assert.Contains("索引键长相关的物理结构", error.InnerException!.Message);
        Assert.Equal(0, error.Result.AppliedStatements);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>字段扩宽后与 BIGINT 同用一个旧复合索引时，真实预览须先核算完整键长。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Existing_utf8_index_is_checked_before_widening(bool scoped)
    {
        var provider = new RecordingProvider { TableExists = true, ValueStoreType = "varchar(700)" };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "value").ColumnLength = "768";

        var scope = new SchemaOperationScope(catalog.YzProjectId, 1, 1, SchemaOperationKind.ModifyColumn, "value");
        var error = scoped
            ? (InvalidOperationException)await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope, catalog))
            : await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        Assert.Contains("record.yzp_idx_value", error.Message);
        Assert.Contains("3080", error.Message);
        Assert.Contains("3072", error.Message);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>新增完整索引使用库中列的字符宽度。8 KiB 页各列未超限时仍须检查整键。</summary>
    [Theory]
    [InlineData(4, 16384, "Dynamic", 766, true)]
    [InlineData(1, 16384, "Dynamic", 1000, true)]
    [InlineData(4, 8192, "Dynamic", 382, true)]
    [InlineData(4, 8192, "Dynamic", 383, false)]
    [InlineData(4, 16384, "Compact", 192, false)]
    public async Task Existing_table_add_index_uses_physical_charset_and_key_limits(int width, int pageSize,
        string rowFormat, int size, bool allowed)
    {
        var provider = new RecordingProvider
        {
            TableExists = true, IncludeValueIndex = false, ValueStoreType = $"varchar({size})",
            ValueCharacterWidth = width, PageSize = pageSize, RowFormat = rowFormat
        };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog("ASC");
        catalog.ConfigColumns.Single(column => column.Id == "value").ColumnLength = size.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (allowed)
            Assert.Equal("addIndex", Assert.Single((await service.PreviewAsync(catalog)).Changes).Kind);
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
            Assert.Contains("record.yzp_idx_value", error.Message);
            Assert.Contains(rowFormat == "Compact" ? "767" : "1536", error.Message);
        }
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>同次增列和建索引要先应用表默认字符集，再核对计划中的新列长度。</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(4, false)]
    public async Task Adding_an_index_and_its_column_uses_the_table_default_charset(int width, bool allowed)
    {
        var provider = new RecordingProvider
        {
            TableExists = true, IncludeValueIndex = false, DefaultCharacterWidth = width,
            ValueCharacterWidth = width == 4 ? 1 : 4
        };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog("ASC");
        catalog.ConfigColumns.Add(new() { Id = "new_text", ConfigTableId = "table",
            ColumnName = "new_text", LogicalType = "string", ColumnLength = "769" });
        catalog.ConfigIndexColumns[1] = JsonSerializer.SerializeToElement(new
            { configIndexId = "index", configColumnId = "new_text", sortNo = 10, sortDirection = "ASC" });

        if (allowed)
            Assert.Equal(["addColumn", "addIndex"], (await service.PreviewAsync(catalog)).Changes.Select(change => change.Kind));
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
            Assert.Contains("new_text", error.Message);
            Assert.Contains("3076", error.Message);
        }
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>行格式的反查结果漂移时，即使公开快照摘要相同，也须废弃原预览。</summary>
    [Fact]
    public async Task Changed_private_index_layout_aborts_apply_before_ddl()
    {
        var provider = new RecordingProvider { TableExists = true, IncludeValueIndex = false, ValueStoreType = "varchar(200)" };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog("ASC");
        catalog.ConfigColumns.Single(column => column.Id == "value").ColumnLength = "200";

        var plan = await service.PreviewAsync(catalog);
        Assert.Equal("addIndex", Assert.Single(plan.Changes).Kind);
        provider.RowFormat = "Compact";
        var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyAsync(plan));
        Assert.Contains("索引键长相关的物理结构", error.InnerException!.Message);
        Assert.Equal(0, error.Result.AppliedStatements);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>同名索引只有物理语义一致时才允许零差异，未声明索引继续由数据库管理员维护。</summary>
    [Theory]
    [InlineData(10, "BTREE", "YES")]
    [InlineData(null, "BTREE", "NO")]
    [InlineData(null, "FULLTEXT", "YES")]
    public async Task Preview_rejects_same_named_index_with_different_physical_features(int? prefix, string type, string visibility)
    {
        var provider = new RecordingProvider
        {
            TableExists = true,
            PrefixLength = prefix,
            IndexType = type,
            IndexVisibility = visibility,
            SingleIndexColumn = true,
            Directions = [type == "FULLTEXT" ? null : "A"],
        };
        using var session = Session(provider);
        var service = new SchemaService(session);

        var catalog = Catalog("ASC");
        catalog.ConfigIndexColumns.RemoveAt(0);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        Assert.Contains("索引 record.yzp_idx_value 已存在但结构不同", error.Message);
        Assert.Equal(0, provider.Ddl);

        catalog.ConfigIndexes.Clear();
        catalog.ConfigIndexColumns.Clear();
        Assert.Empty((await service.PreviewAsync(catalog)).Changes);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>旧服务器返回的结果集省略可见性列，完整普通索引保持零差异。</summary>
    [Fact]
    public async Task Legacy_snapshot_without_visibility_column_preserves_ascending_indexes()
    {
        var provider = new RecordingProvider { TableExists = true, Version = "5.7.44", Directions = ["A", "A"], HasVisibilityColumn = false };
        using var session = Session(provider);
        Assert.Empty((await new SchemaService(session).PreviewAsync(Catalog("ASC"))).Changes);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>执行真实特征查询：普通DESC可表示，但主键方向、前缀、隐藏和非BTREE仍保留阻断。</summary>
    [Fact]
    public async Task Desc_secondary_indexes_do_not_unblock_unrepresented_import_features()
    {
        var provider=new RecordingProvider();await using var connection=provider.CreateConnection(new());await connection.OpenAsync();await using var transaction=await connection.BeginTransactionAsync();var issues=new List<SchemaImportIssue>();
        using var session=Session(provider);var service=new SchemaService(session);
        var inspect=typeof(SchemaService).GetMethod("ReadImportFeaturesAsync",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);Assert.NotNull(inspect);
        await (Task)inspect.Invoke(service,[connection,transaction,"record",issues,CancellationToken.None])!;Assert.Equal(1,provider.FactoryCommands);
        Assert.DoesNotContain(issues,issue=>issue.Member=="yzp_idx_desc");Assert.Equal(new[]{"PRIMARY","prefix","hidden","hash","unknown"},issues.Select(issue=>issue.Member));Assert.All(issues,issue=>Assert.Equal("INDEX_FEATURE_UNSUPPORTED",issue.Code));Assert.Equal(0,provider.Ddl);Assert.True(provider.FactoryCommands>0);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
    }
    /// <summary>旧版、未知版本及MariaDB不能因语法可接受就宣称拥有MySQL物理降序。</summary>
    [Theory]
    [InlineData("5.7.44")][InlineData("8.0.0")][InlineData("8.0.10")][InlineData("8.0broken")][InlineData("10.11.8-MariaDB")][InlineData("8.0.43-MariaDB")][InlineData("unknown")]
    public async Task Unsupported_server_is_rejected_before_previewing_executable_desc_ddl(string version)
    {
        var provider=new RecordingProvider{Version=version};using var session=Session(provider);await Assert.ThrowsAsync<NotSupportedException>(()=>new SchemaService(session).PreviewAsync(Catalog()));Assert.Equal(0,provider.Ddl);Assert.Equal(0,provider.IndexReads);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
    }
    /// <summary>支持的正式版本及标准发行后缀可预览；不能因版本字符串后缀误拒绝正常MySQL。</summary>
    [Theory]
    [InlineData("8.0.11")][InlineData("8.0.43-log")][InlineData("8.4.2")][InlineData("9.0.1")]
    public async Task Supported_server_can_preview_without_executing_ddl(string version)
    {
        var provider=new RecordingProvider{Version=version};using var session=Session(provider);Assert.Single((await new SchemaService(session).PreviewAsync(Catalog())).Changes);Assert.Equal(0,provider.Ddl);Assert.True(provider.FactoryCommands>0);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
    }
    /// <summary>即使SHOW CREATE文本没有变化，逐列方向改变也必须使已预览结构失效。</summary>
    [Fact]
    public async Task Direction_drift_after_preview_aborts_apply_before_any_ddl()
    {
        var provider=new RecordingProvider{TableExists=true};using var session=Session(provider);var service=new SchemaService(session);var plan=await service.PreviewAsync(Catalog());Assert.Empty(plan.Changes);
        provider.Directions=["A","A"];var error=await Assert.ThrowsAsync<SchemaApplyException>(()=>service.ApplyAsync(plan));Assert.Contains("结构在预览后发生变化",error.InnerException!.Message);Assert.Equal(0,error.Result.AppliedStatements);Assert.Equal(0,provider.Ddl);Assert.True(provider.FactoryCommands>0);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
    }
    /// <summary>预览时支持不代表执行时仍支持；重新连接后在结构锁和DDL之前拒绝版本变化。</summary>
    [Fact]
    public async Task Apply_rechecks_new_connection_version_and_records_zero_applied_statements()
    {
        var provider=new RecordingProvider();using var session=Session(provider);var service=new SchemaService(session);var plan=await service.PreviewAsync(Catalog());Assert.Single(plan.Changes);
        provider.Version="5.7.44";var error=await Assert.ThrowsAsync<SchemaApplyException>(()=>service.ApplyAsync(plan));Assert.IsType<NotSupportedException>(error.InnerException);Assert.Equal(0,error.Result.AppliedStatements);Assert.Equal(0,provider.Ddl);Assert.Equal(0,provider.Locks);Assert.False(Assert.Single(service.History).Succeeded);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ApplyAsync(plan));
    }
    /// <summary>原ASC模型仍可在原有服务器范围预览，不为新能力增加无关握手限制。</summary>
    [Fact]
    public async Task Existing_ascending_catalog_does_not_require_desc_server_capability()
    {
        var provider=new RecordingProvider{Version="5.7.44"};using var session=Session(provider);Assert.Single((await new SchemaService(session).PreviewAsync(Catalog("ASC"))).Changes);Assert.Equal(0,provider.Ddl);Assert.True(provider.FactoryCommands>0);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
    }
    /// <summary>维护方显式绑定的UUID必须在实际预览连接核对，不能只由调用方另开连接预检。</summary>
    [Fact]
    public async Task Explicit_instance_binding_rejects_preview_before_any_schema_lock_or_ddl()
    {
        var provider=new RecordingProvider();using var session=Session(provider);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new SchemaService(session,expectedServerUuid:"approved-instance").PreviewAsync(Catalog()));Assert.Equal(0,provider.Ddl);Assert.Equal(0,provider.Locks);
    }
    /// <summary>正确绑定保持原预览结果；后续实际连接UUID改变时在结构锁/DDL之前停止。</summary>
    [Fact]
    public async Task Explicit_instance_binding_rechecks_every_apply_connection()
    {
        var provider=new RecordingProvider();using var session=Session(provider);var schema=new SchemaService(session,expectedServerUuid:"offline-instance");var plan=await schema.PreviewAsync(Catalog());Assert.Single(plan.Changes);
        provider.Uuid="other-instance";var error=await Assert.ThrowsAsync<SchemaApplyException>(()=>schema.ApplyAsync(plan));Assert.Contains("调用方审查范围",error.InnerException!.Message);Assert.Equal(0,error.Result.AppliedStatements);Assert.Equal(0,provider.Ddl);Assert.Equal(0,provider.Locks);
    }
    /// <summary>夹具只注入数据库协议，不替换SchemaService、规划器或反向编译器。</summary>
    private static DatabaseSession Session(RecordingProvider provider)=>new(new(){Provider="mysql",ConnectionString="Server=127.0.0.1;Port=1;Database=direction_offline;User ID=unused;Password=unused",ExpectedDatabase="direction_offline"},null,provider);
    /// <summary>原工作台排序与数组次序刻意不同，确保方向与实际索引字段绑定。</summary>
    private static MetadataCatalog Catalog(string first="DESC")=>new()
    {
        YzProjectId="123",ConfigTables=[new(){Id="table",TableName="record"}],ConfigColumns=[new(){Id="id",ConfigTableId="table",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="value",ConfigTableId="table",ColumnName="value",LogicalType="string",ColumnLength="64"}],
        ConfigIndexes=[JsonSerializer.SerializeToElement(new{id="index",configTableId="table",indexName="yzp_idx_value",isUnique=0})],
        ConfigIndexColumns=[JsonSerializer.SerializeToElement(new{configIndexId="index",configColumnId="id",sortNo=20,sortDirection="ASC"}),JsonSerializer.SerializeToElement(new{configIndexId="index",configColumnId="value",sortNo=10,sortDirection=first})]
    };
    /// <summary>实际调用反查MDL事务入口；观察开关均保留原成功、异常、取消和回滚失败优先级。</summary>
    [Theory]
    [InlineData(false,"success")][InlineData(true,"success")]
    [InlineData(false,"callback")][InlineData(true,"callback")]
    [InlineData(false,"cancel")][InlineData(true,"cancel")]
    [InlineData(false,"begin")][InlineData(true,"begin")]
    [InlineData(false,"commit")][InlineData(true,"commit")]
    [InlineData(false,"rollback")][InlineData(true,"rollback")]
    public async Task Import_inspection_transaction_preserves_original_outcomes_with_observation(bool observed,string mode)
    {
        using var cancellation=new CancellationTokenSource();var primary=mode=="cancel"?(Exception)new OperationCanceledException(cancellation.Token):new InvalidOperationException("原反查异常");var rollback=new NotSupportedException("原回滚异常");
        var provider=new RecordingProvider{TableExists=true,ObserveCommands=observed,BeginFailure=mode=="begin"?primary:null,CommitFailure=mode=="commit"?primary:null,RollbackFailure=mode=="rollback"?rollback:null};
        using var session=Session(provider);var service=new SchemaService(session);using var trace=observed?DatabaseCommandObservation.Begin(Enumerable.Repeat((byte)19,32).ToArray()):null;var callbacks=0;
        var failure=await Record.ExceptionAsync(()=>service.WithImportInspectionAsync<int>(["record"],(inspection,token)=>
        {
            callbacks++;Assert.Single(inspection.Snapshot.Schema.Tables);Assert.Null(session.CurrentTransaction);Assert.Equal(cancellation.Token,token);
            if(mode=="cancel")cancellation.Cancel();
            if(mode is "callback" or "cancel" or "rollback")throw primary;
            return Task.FromResult(17);
        },cancellation.Token));trace?.Dispose();
        Assert.Equal(mode=="begin"?0:1,callbacks);Assert.Equal(1,provider.Begins);Assert.Equal(IsolationLevel.ReadCommitted,provider.BeginLevel);Assert.Equal(mode is "success" or "commit"?1:0,provider.Commits);Assert.Equal(mode is "callback" or "cancel" or "commit" or "rollback"?1:0,provider.Rollbacks);
        if(mode=="success")Assert.Null(failure);else Assert.Same(mode=="rollback"?rollback:primary,failure);
        Assert.False(provider.RollbackToken.CanBeCanceled);Assert.Equal(provider.CreatedCommands,provider.FactoryCommands);
        if(trace is null)return;
        var snapshot=trace.Snapshot();Assert.NotEmpty(snapshot.Commands);Assert.All(snapshot.Commands,entry=>Assert.True(entry.Succeeded));
        var expected=mode switch{"begin"=>new[]{DatabaseTransactionOperation.Begin},"success"=>new[]{DatabaseTransactionOperation.Begin,DatabaseTransactionOperation.Commit},"commit"=>new[]{DatabaseTransactionOperation.Begin,DatabaseTransactionOperation.Commit,DatabaseTransactionOperation.Rollback},_=>new[]{DatabaseTransactionOperation.Begin,DatabaseTransactionOperation.Rollback}};
        Assert.Equal(expected,snapshot.Transactions.Select(entry=>entry.Operation));if(mode!="begin")Assert.All(snapshot.Transactions,entry=>Assert.Equal("ReadCommitted",entry.Isolation));Assert.Equal(mode!="rollback",snapshot.InternallyConsistent);
        if(mode=="rollback")Assert.Contains(DatabaseObservationProblem.UnresolvedTransaction,snapshot.Problems);
        var inTransaction=snapshot.Commands.Where(entry=>entry.Transaction is not null).ToArray();
        if(mode=="begin")Assert.Empty(inTransaction);else{Assert.NotEmpty(inTransaction);Assert.Single(inTransaction.Select(entry=>entry.Transaction).Distinct());Assert.All(inTransaction,entry=>Assert.Equal(snapshot.Transactions[0].Transaction,entry.Transaction));}
        Assert.All(snapshot.Transactions.Where(entry=>!entry.Succeeded),entry=>Assert.Equal((mode=="rollback"?rollback:primary).GetType().FullName,entry.ErrorType));
    }
    /// <summary>提交、回滚或启动失败时，同一个异常对象也不能继承先前的回滚结论。</summary>
    [Theory]
    [InlineData("begin")]
    [InlineData("commit")]
    [InlineData("rollback")]
    public async Task Business_transaction_only_marks_confirmed_rollback_before_commit(string phase)
    {
        var failure = new InvalidOperationException("数据库失败");
        var provider = new RecordingProvider();
        using var session = Session(provider);
        var actionFailure = await Record.ExceptionAsync(() => session.InTransactionAsync<int>(() => throw failure));
        Assert.Same(failure, actionFailure);
        Assert.True(DatabaseSession.WasRolledBackBeforeCommit(failure));

        provider.BeginFailure = phase == "begin" ? failure : null;
        provider.CommitFailure = phase == "commit" ? failure : null;
        provider.RollbackFailure = phase == "rollback" ? failure : null;
        var laterFailure = await Record.ExceptionAsync(() => session.InTransactionAsync(() =>
            phase == "rollback" ? throw new InvalidOperationException("先前写入失败") : Task.FromResult(1)));
        Assert.Same(failure, laterFailure);
        Assert.False(DatabaseSession.WasRolledBackBeforeCommit(failure));
    }

    /// <summary>反查使用数据库返回的物理名，而不是请求中的大小写别名。</summary>
    [Theory]
    [InlineData(0,"Record","Record")]
    [InlineData(1,"ReCoRd","record")]
    [InlineData(2,"record","ReCoRd")]
    public async Task Import_snapshot_uses_physical_name_reported_under_the_verified_mysql_mode(int caseMode,string requested,string physical)
    {
        var provider=new RecordingProvider{TableExists=true,CaseMode=caseMode,PhysicalName=physical};
        using var session=Session(provider);
        var inspection=await new SchemaService(session).InspectForImportAsync([requested]);
        Assert.Equal(caseMode==0,inspection.CaseSensitiveNames);
        Assert.Equal(physical,Assert.Single(inspection.Snapshot.Schema.Tables).Name);
        Assert.All(inspection.Issues,issue=>Assert.Equal(physical,issue.Table));
        Assert.Equal(1,provider.Commits);Assert.Equal(0,provider.Rollbacks);
    }

    /// <summary>反查保留审计默认的语义，普通字段、不同精度和 ON UPDATE 仍受保护。</summary>
    [Theory]
    [InlineData("INSERT_TIME", "datetime", "now()", "DEFAULT_GENERATED", "CURRENT_TIMESTAMP")]
    [InlineData("Update_Time", "datetime(6)", "now(6)", "DEFAULT_GENERATED", "CURRENT_TIMESTAMP(6)")]
    [InlineData("CREATED_AT", "datetime(6)", "now(6)", "DEFAULT_GENERATED", null)]
    [InlineData("DELETE_NO", "datetime(6)", "now(6)", "DEFAULT_GENERATED", null)]
    [InlineData("Insert_Time", "datetime(3)", "now(6)", "DEFAULT_GENERATED", null)]
    [InlineData("Update_Time", "datetime(6)", "now(6)", "DEFAULT_GENERATED on update CURRENT_TIMESTAMP(6)", null)]
    public async Task Snapshot_preserves_mixed_case_audit_defaults(string name, string type, string rawDefault, string extra, string? expected)
    {
        var provider = new RecordingProvider { TableExists = true, AdditionalColumn = (name, type, rawDefault, extra) };
        using var session = Session(provider);
        var snapshot = await new SchemaService(session).InspectSnapshotAsync(Catalog());
        var table = Assert.Single(snapshot.Schema.Tables);
        var column = Assert.Single(table.Columns, column => column.Name == name);
        var draft = SchemaImportDraftCompiler.Compile(new(snapshot, []), "123");
        Assert.Equal(0, provider.Ddl);

        if (expected is null)
        {
            Assert.True(column.Generated);
            Assert.Contains(draft.Issues, issue => issue.Member == name && issue.Code == "COLUMN_UNREPRESENTABLE");
            return;
        }

        Assert.False(column.Generated);
        Assert.Equal(expected, column.DefaultSql);
        Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join("、", draft.Issues.Select(issue => issue.Message)));
        var stored = Assert.Single(draft.LogicalMetadata.ConfigColumns, column => column.Name == name);
        Assert.Equal(name.ToLowerInvariant(), stored.ColumnName);
        Assert.Equal(expected, stored.DefaultValue);
        var desired = MySqlSchemaPlanner.Compile(draft.LogicalMetadata, snapshot.Schema.Database);
        var alias = snapshot.Schema with
        {
            Tables = [table with { Columns = table.Columns.Select(column => column.Name == name ? column with { DefaultSql = rawDefault } : column).ToArray() }]
        };
        Assert.Equal(snapshot.Fingerprint, MySqlSchemaPlanner.Fingerprint(alias));
        Assert.Empty(MySqlSchemaPlanner.Compare(alias, desired));
        Assert.Empty(MySqlSchemaPlanner.Compare(desired, alias));
    }

    /// <summary>视图只从目录读取投影；实体审核按同一对象名拒绝且不执行源 SQL。</summary>
    [Fact]
    public async Task Import_preview_reads_view_columns_without_probing_rows_and_prepare_rejects_it()
    {
        var provider = new RecordingProvider { ViewExists = true, CaseMode = 2, PhysicalName = "Customer_View" };
        using var session = Session(provider);
        var service = new SchemaService(session);

        var inspection = await service.WithImportPreviewAsync(["customer_view"],
            (value, _) => Task.FromResult(value));
        var view = Assert.Single(inspection.Snapshot.Schema.Tables);
        Assert.Equal("Customer_View", view.Name);
        Assert.Equal(view.Name, Assert.Single(inspection.Views));
        Assert.Equal(["id", "caption"], view.Columns.Select(column => column.Name));
        Assert.Null(view.SnapshotDefinition);
        Assert.Null(view.Indexes);
        Assert.Equal(1, provider.ViewReads);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InspectForImportAsync(["customer_view"]));
        Assert.Equal(1, provider.ViewReads);
        Assert.Equal(0, provider.TableProbeReads);
        Assert.Equal(0, provider.IndexReads);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(1, provider.Commits);
        Assert.Equal(1, provider.Rollbacks);
    }

    private sealed class RecordingProvider:IDatabaseProvider
    {
        internal string Uuid {get;set;}="offline-instance";
        internal int CaseMode;internal string PhysicalName="record";
        internal string Version="8.0.43";internal bool TableExists;internal string?[] Directions=["D","A"];internal int Ddl,IndexReads,Locks,FactoryCommands,CreatedCommands,Begins,Commits,Rollbacks;internal bool ObserveCommands;internal Exception? BeginFailure,CommitFailure,RollbackFailure;internal CancellationToken RollbackToken;internal IsolationLevel BeginLevel;
        internal bool ViewExists;
        internal int ViewReads, TableProbeReads;
        internal bool SingleIndexColumn;
        internal bool IncludeValueIndex = true;
        internal int ValueCharacterWidth = 4, DefaultCharacterWidth = 4, PageSize = 16384;
        internal string RowFormat = "Dynamic";
        internal string DefaultRowFormat = "DYNAMIC";
        internal bool ExtraColumnExists;
        internal (string Name, string Type, string DefaultSql, string Extra)? AdditionalColumn;
        internal string ValueStoreType = "varchar(64)";
        internal Action<string>? ApplyDdl;
        internal string? CreateDefinition;
        internal int ForeignKeyChecks = 1;
        internal bool ForeignKeyDependency, ViewDependency;
        internal int DropDependencyReads;
        internal readonly List<string> DropColumnsChecked = [];
        internal readonly Dictionary<string, string> RelatedColumns = new(StringComparer.Ordinal);
        internal string? ForeignKeyColumn;
        internal uint? PointReference;
        internal bool OmitPointReference;
        internal int PointReferenceReads;
        internal bool HasVisibilityColumn = true;
        internal int? PrefixLength;
        internal string IndexType = "BTREE";
        internal string IndexVisibility = "YES";
        internal string SqlMode = "";
        internal Func<string, DbParameterCollection, DbDataReader?>? ReadSchema;
        internal Func<string, DbParameterCollection, object?>? SchemaScalar;
        internal Func<string, DbParameterCollection, int?>? SchemaWrite;
        public string Name=>"mysql";public DatabaseCapabilities Capabilities=>new("mysql",true,false);public void Validate(DatabaseOptions options){}
        public string QuoteIdentifier(string identifier)=>MySqlSchemaPlanner.Quote(identifier);public string ParameterPlaceholder(string name)=>"@"+name;
        public IFreeSql CreateOrm(DatabaseOptions options)=>new MySqlDatabaseProvider().CreateOrm(options);public DbConnection CreateConnection(DatabaseOptions options)=>new Connection(this);
        /// <summary>原物理创建和适配器入口分别计数，漏接工厂不能被原结果断言掩盖。</summary>
        public DbCommand CreateCommand(DbConnection connection){FactoryCommands++;var command=connection.CreateCommand();return ObserveCommands?new MySqlFloatingCommand(command):command;}
    }
    private sealed class Connection(RecordingProvider provider):DbConnection
    {
        private ConnectionState state;[System.Diagnostics.CodeAnalysis.AllowNull]public override string ConnectionString{get;set;}="";public override string Database=>"direction_offline";public override string DataSource=>"offline";public override string ServerVersion=>provider.Version;public override ConnectionState State=>state;
        public override void Open()=>state=ConnectionState.Open;public override void Close()=>state=ConnectionState.Closed;public override void ChangeDatabase(string databaseName)=>throw new NotSupportedException();protected override DbTransaction BeginDbTransaction(IsolationLevel level){provider.Begins++;provider.BeginLevel=level;if(provider.BeginFailure is not null)throw provider.BeginFailure;return new Transaction(this,provider,level);}protected override DbCommand CreateDbCommand(){provider.CreatedCommands++;return new Command(this,provider);}
    }
    private sealed class Transaction(DbConnection connection,RecordingProvider provider,IsolationLevel level):DbTransaction
    {
        public override IsolationLevel IsolationLevel=>level;protected override DbConnection DbConnection=>connection;public override void Commit(){provider.Commits++;if(provider.CommitFailure is not null)throw provider.CommitFailure;}public override void Rollback(){provider.Rollbacks++;if(provider.RollbackFailure is not null)throw provider.RollbackFailure;}
        /// <summary>记录原回滚令牌，取消的检查不能抢在真正回滚前面。</summary>
        public override Task RollbackAsync(CancellationToken token){provider.RollbackToken=token;Rollback();return Task.CompletedTask;}
    }
    private sealed class Command(DbConnection connection,RecordingProvider provider):DbCommand
    {
        private readonly DbCommand parameters=new MySqlConnector.MySqlCommand();[System.Diagnostics.CodeAnalysis.AllowNull]public override string CommandText{get;set;}="";public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}=CommandType.Text;public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}protected override DbConnection? DbConnection{get;set;}=connection;protected override DbTransaction? DbTransaction{get;set;}protected override DbParameterCollection DbParameterCollection=>parameters.Parameters;
        public override void Cancel(){}public override void Prepare(){}protected override DbParameter CreateDbParameter()=>parameters.CreateParameter();public override int ExecuteNonQuery()
        {
            if (provider.SchemaWrite?.Invoke(CommandText, DbParameterCollection) is int written) return written;
            provider.Ddl++;
            var apply = provider.ApplyDdl ?? throw new InvalidOperationException("离线测试不可执行DDL。");
            apply(CommandText);
            return 0;
        }
        public override object? ExecuteScalar()
        {
            if (provider.SchemaScalar?.Invoke(CommandText, DbParameterCollection) is { } observed) return observed;
            if(CommandText=="SELECT @@lower_case_table_names")return provider.CaseMode;if(CommandText=="SELECT DATABASE()")return "direction_offline";if(CommandText=="SELECT @@server_uuid")return provider.Uuid;
            if (CommandText == "SELECT @@SESSION.foreign_key_checks") return provider.ForeignKeyChecks;
            if (CommandText == "SELECT @@SESSION.sql_mode") return provider.SqlMode;
            if (CommandText.Contains("information_schema.KEY_COLUMN_USAGE", StringComparison.Ordinal))
            {
                Assert.Equal(provider.PhysicalName, DbParameterCollection["@table"].Value);
                string? column = null;
                if (CommandText.Contains("@column", StringComparison.Ordinal))
                {
                    column = Assert.IsType<string>(DbParameterCollection["@column"].Value);
                    provider.DropColumnsChecked.Add(column);
                }
                provider.DropDependencyReads++;
                return provider.ForeignKeyDependency || (column is not null && column == provider.ForeignKeyColumn) ? 1 : 0;
            }
            if (CommandText.Contains("information_schema.VIEW_TABLE_USAGE", StringComparison.Ordinal))
            {
                Assert.Equal(provider.PhysicalName, DbParameterCollection["@table"].Value);
                provider.DropDependencyReads++;
                return provider.ViewDependency ? 1 : 0;
            }
            if(CommandText.StartsWith("SELECT TABLE_TYPE",StringComparison.Ordinal))return provider.ViewExists ? "VIEW" : provider.TableExists ? "BASE TABLE" : null;if(CommandText.StartsWith("SELECT ENGINE",StringComparison.Ordinal))return "InnoDB";
            if(CommandText.Contains("GET_LOCK",StringComparison.Ordinal)){provider.Locks++;return 1;}if(CommandText.Contains("RELEASE_LOCK",StringComparison.Ordinal))return 1;throw new InvalidOperationException("未声明离线SQL。");
        }
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            if (provider.ReadSchema?.Invoke(CommandText, DbParameterCollection) is { } supplied) return supplied;
            var table=new DataTable();void Columns(params string[] names){foreach(var name in names)table.Columns.Add(name,typeof(object));}
            if(CommandText.StartsWith("SELECT 1 FROM ",StringComparison.Ordinal))
            {
                provider.TableProbeReads++;
                Assert.EndsWith(" LIMIT 0",CommandText);
                Columns("constant");
            }
            else if (CommandText.StartsWith("SELECT t.TABLE_TYPE,t.ENGINE", StringComparison.Ordinal))
            {
                Assert.Equal(provider.PhysicalName, DbParameterCollection["@table"].Value);
                Columns("table_type", "engine", "row_format", "maxlen", "page_size");
                if (provider.ViewExists) table.Rows.Add("VIEW", DBNull.Value, DBNull.Value, DBNull.Value, provider.PageSize);
                else if (provider.TableExists)
                    table.Rows.Add("BASE TABLE", "InnoDB", provider.RowFormat, provider.DefaultCharacterWidth, provider.PageSize);
            }
            else if (CommandText == "SELECT @@GLOBAL.innodb_page_size,@@GLOBAL.innodb_default_row_format")
            {
                Columns("page_size", "row_format");
                table.Rows.Add(provider.PageSize, provider.DefaultRowFormat);
            }
            else if(CommandText.StartsWith("SELECT objects.TABLE_TYPE", StringComparison.Ordinal))
            {
                provider.ViewReads++;
                Assert.NotNull(DbTransaction);
                Assert.Equal("customer_view", DbParameterCollection["@view"].Value);
                Columns("kind", "name", "type", "nullable", "physical");
                table.Rows.Add("VIEW", "id", "bigint", "NO", provider.PhysicalName);
                table.Rows.Add("VIEW", "caption", "varchar(64)", "YES", provider.PhysicalName);
            }
            else if(CommandText.StartsWith("SELECT TABLE_NAME,COUNT(*) FROM information_schema.COLUMNS",StringComparison.Ordinal))
            {
                Assert.NotNull(DbTransaction);Assert.Single(DbParameterCollection.Cast<DbParameter>());
                Columns("name","count");table.Rows.Add(provider.PhysicalName,2L);
            }
            else if (CommandText.StartsWith("SELECT COLUMN_NAME,SRS_ID", StringComparison.Ordinal))
            {
                Assert.Equal(provider.PhysicalName, DbParameterCollection["@table"].Value);
                Assert.EndsWith("AND DATA_TYPE='point'", CommandText);
                provider.PointReferenceReads++;
                Columns("column", "srs");
                if (!provider.OmitPointReference)
                    foreach (var (name, type) in provider.RelatedColumns.Where(item => item.Value == "point"))
                        table.Rows.Add(name, (object?)provider.PointReference ?? DBNull.Value);
            }
            else if (CommandText.StartsWith("SELECT COLUMN_NAME", StringComparison.Ordinal))
            {
                // 保持真实反查列顺序。已有文本列的字节宽度可与表默认值不同。
                Columns("name", "type", "nullable", "key", "default", "extra", "logical", "charset", "collation", "comment", "maxlen");
                void AddColumn(string name, string type, string nullable, string key = "", string? defaultSql = null, string extra = "") =>
                    table.Rows.Add(name, type, nullable, key, (object?)defaultSql ?? DBNull.Value, extra, type.Split('(')[0], DBNull.Value, DBNull.Value, "",
                        type.StartsWith("varchar(", StringComparison.Ordinal) ? (object)provider.ValueCharacterWidth : DBNull.Value);
                AddColumn("id", "bigint", "NO", "PRI");
                AddColumn("value", provider.ValueStoreType, "YES");
                if (provider.ExtraColumnExists) AddColumn("caption", "varchar(24)", "YES");
                if (provider.AdditionalColumn is { } column)
                    AddColumn(column.Name, column.Type, "YES", defaultSql: column.DefaultSql, extra: column.Extra);
                foreach (var (name, type) in provider.RelatedColumns)
                    AddColumn(name, type, "YES");
            }
            else if (CommandText.StartsWith("SHOW INDEX FROM ", StringComparison.Ordinal))
            {
                provider.IndexReads++;
                Assert.Equal($"SHOW INDEX FROM `{provider.PhysicalName}`", CommandText);
                Columns("Key_name", "Non_unique", "Seq_in_index", "Column_name", "Collation", "Sub_part", "Index_type");
                if (provider.HasVisibilityColumn) Columns("Visible");
                void AddIndexPart(string name, int number, string column, string? direction, int? prefix, string type, string visibility)
                {
                    object[] fields = [name, name == "PRIMARY" ? 0 : 1, number, column, (object?)direction ?? DBNull.Value, (object?)prefix ?? DBNull.Value, type];
                    table.Rows.Add(provider.HasVisibilityColumn ? [.. fields, visibility] : fields);
                }
                // 按反序返回成员，验证序号而非驱动行序决定复合索引字段顺序。
                AddIndexPart("PRIMARY", 1, "id", "A", null, "BTREE", "YES");
                if (provider.IncludeValueIndex)
                {
                    if (!provider.SingleIndexColumn) AddIndexPart("yzp_idx_value", 2, "id", provider.Directions[1], null, "BTREE", "YES");
                    AddIndexPart("yzp_idx_value", 1, "value", provider.Directions[0], provider.PrefixLength, provider.IndexType, provider.IndexVisibility);
                }
            }
            else if(CommandText.StartsWith("SELECT INDEX_NAME,SUB_PART",StringComparison.Ordinal))
            {
                Columns("name","prefix","direction","type","visible");table.Rows.Add("yzp_idx_desc",DBNull.Value,"D","BTREE","YES");table.Rows.Add("PRIMARY",DBNull.Value,"D","BTREE","YES");table.Rows.Add("prefix",10,"D","BTREE","YES");table.Rows.Add("hidden",DBNull.Value,"D","BTREE","NO");table.Rows.Add("hash",DBNull.Value,DBNull.Value,"HASH","YES");table.Rows.Add("unknown",DBNull.Value,"Q","BTREE","YES");
            }
            else if(CommandText.StartsWith("SELECT CONSTRAINT_NAME",StringComparison.Ordinal)){Columns("name","type");}
            else if(CommandText.StartsWith("SHOW CREATE",StringComparison.Ordinal)){Columns("name","ddl");table.Rows.Add(provider.PhysicalName,provider.CreateDefinition??$"CREATE TABLE {provider.PhysicalName} (id bigint, value varchar(64))");}
            else throw new InvalidOperationException("未声明离线反查SQL。");
            return table.CreateDataReader();
        }
        protected override void Dispose(bool disposing){if(disposing)parameters.Dispose();base.Dispose(disposing);}
    }
}
