using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class IndexWorkbenchHttpTests
{
    private const string SnapshotRoute = "/api/admin/custom/config_table/index_config";
    private const string SaveRoute = "/api/admin/custom/config_table/save_indexes";
    private const string DeleteRoute = "/api/admin/custom/config_table/delete_index";
    private const string OpenRoute = "/api/admin/custom/config_table/config_indexes";
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const string OpenButton = "2076978804953321472";
    private const long Table = 9007199254744100;
    private const long Index = 9007199254744101;
    private const long FirstField = 9007199254744102;
    private const long SecondField = 9007199254744103;
    private const long FirstColumn = 9007199254744104;
    private const long SecondColumn = 9007199254744105;
    private static readonly DateTime OldAudit = new(2020, 1, 2);

    /// <summary>从原直调或中央按钮打开索引工作台时，保留来源提示和正常导航。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Opening_workbench_preserves_original_source_messages_and_path(bool central) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var leases = new List<PlatformWebRealmTestHost.OfflineButtonLease>();
            fixture.Provider.AcquireLease = _ =>
            {
                var lease = new PlatformWebRealmTestHost.OfflineButtonLease();
                leases.Add(lease);
                return lease;
            };
            fixture.Add("config_button", ("id", long.Parse(OpenButton)), ("config_page_id", 6191083005411328L),
                ("action_type", 1), ("sql", OpenRoute[4..]), ("yz_project_id", long.Parse(fixture.PlatformProject)));
            const string deleted = "9007199254744106";
            const string foreign = "9007199254744108";
            fixture.Add("config_table", ("id", long.Parse(deleted)), ("yz_project_id", long.Parse(fixture.PlatformProject)),
                ("delete_no", OldAudit));
            fixture.Add("config_table", ("id", long.Parse(foreign)), ("yz_project_id", 9007199254744109L));

            Task<JsonElement> Open(string id) => central
                ? Post(client, fixture.Token, Execute, new { buttonId = OpenButton, entityId = id })
                : Post(client, fixture.Token, OpenRoute + "?id=" + Uri.EscapeDataString(id), null);

            async Task CheckFailure(string id, string message)
            {
                var result = await Open(id);
                Assert.Equal(500, result.GetProperty("code").GetInt32());
                Assert.Equal(message, result.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, result.GetProperty("data").ValueKind);
            }

            await CheckFailure("", "配置表ID不能为空");
            await CheckFailure(" ", "配置表ID不能为空");
            await CheckFailure(deleted, "配置表不存在");
            await CheckFailure("9007199254744107", "配置表不存在");
            await CheckFailure(foreign, "无权执行此操作。");
            var navigation = Data(await Open(Table.ToString()));
            Assert.Equal("path", navigation.GetProperty("type").GetString());
            Assert.Equal("/pages/custom/config_indexes?config_table_id=" + Table, navigation.GetProperty("path").GetString());
            Assert.Equal(2, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
            Assert.DoesNotContain(fixture.Provider.Commands, sql =>
                sql.StartsWith("INSERT INTO ", StringComparison.Ordinal) || sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>原索引工作台三个动作均把无正文或空标识作为页面业务错误。</summary>
    [Theory]
    [InlineData(SnapshotRoute, "configTableId", "配置表ID不能为空")]
    [InlineData(SaveRoute, "configTableId", "配置表ID不能为空")]
    [InlineData(DeleteRoute, "indexId", "索引配置ID不能为空")]
    public Task Missing_id_returns_original_message(string route, string field, string message) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var invalid = new object?[]
            {
                null,
                new { },
                new Dictionary<string, object?> { [field] = null },
                new Dictionary<string, object?> { [field] = " " }
            };
            foreach (var body in invalid)
            {
                var response = await Post(client, fixture.Token, route, body);
                Assert.Equal(500, response.GetProperty("code").GetInt32());
                Assert.Equal(message, response.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
            }
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE `config_index", StringComparison.Ordinal));
        });

    /// <summary>原读取与保存只按当前项目查表。不存在、逻辑删除与其他项目均按失效表提示。</summary>
    [Theory]
    [InlineData(SnapshotRoute)]
    [InlineData(SaveRoute)]
    public Task Unavailable_table_returns_original_message_without_writing(string route) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            const long missing = Table + 20, deleted = Table + 21, foreign = Table + 22;
            fixture.Add("config_table", ("id", deleted), ("yz_project_id", long.Parse(fixture.PlatformProject)),
                ("table_name", "deleted_index_table"), ("delete_no", OldAudit));
            fixture.Add("config_table", ("id", foreign), ("yz_project_id", long.Parse(fixture.DemoProject)),
                ("table_name", "foreign_index_table"));
            var revision = await ReadVersion(client, fixture.Token);
            fixture.Provider.Commands.Clear();

            foreach (var id in new[] { missing, deleted, foreign })
            {
                var body = route == SnapshotRoute
                    ? (object)new { configTableId = id.ToString() }
                    : new { configTableId = id.ToString(), revision, indexes = Array.Empty<object>() };
                var failed = await Post(client, fixture.Token, route, body);
                AssertFailure(failed, "配置表不存在");
            }

            Assert.DoesNotContain(fixture.Provider.Commands, IsMutation);
            Assert.Equal(revision, await ReadVersion(client, fixture.Token));
        });

    /// <summary>删除只查看当前项目的索引。索引失效回显请求标识，所属表失效时提示配置表不存在。</summary>
    [Fact]
    public Task Unavailable_index_or_its_table_returns_original_delete_message() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            const long missing = Index + 20, deleted = Index + 21, foreign = Index + 22, orphan = Index + 23;
            var project = long.Parse(fixture.PlatformProject);
            fixture.Add("config_index", ("id", deleted), ("config_table_id", Table), ("yz_project_id", project),
                ("delete_no", OldAudit));
            var otherProject = long.Parse(fixture.DemoProject);
            const long foreignTable = Table + 31;
            fixture.Add("config_table", ("id", foreignTable), ("yz_project_id", otherProject), ("table_name", "other_index_table"));
            fixture.Add("config_index", ("id", foreign), ("config_table_id", foreignTable), ("yz_project_id", otherProject));
            fixture.Add("config_index", ("id", orphan), ("config_table_id", Table + 30), ("yz_project_id", project));
            var revision = await ReadVersion(client, fixture.Token);
            fixture.Provider.Commands.Clear();

            foreach (var id in new[] { missing, deleted, foreign })
            {
                var failed = await Post(client, fixture.Token, DeleteRoute, new { indexId = id.ToString() });
                AssertFailure(failed, $"索引配置不存在：{id}");
            }
            AssertFailure(await Post(client, fixture.Token, DeleteRoute, new { indexId = orphan.ToString() }), "配置表不存在");
            Assert.DoesNotContain(fixture.Provider.Commands, IsMutation);
            Assert.Equal(revision, await ReadVersion(client, fixture.Token));
        });

    /// <summary>只有通过原管理员校验的请求才会得到目标对象失效提示。</summary>
    [Fact]
    public Task Index_workbench_keeps_the_permission_response_for_non_administrators() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            const string permission = "无权执行此操作。";
            var missing = (Table + 30).ToString();
            AssertFailure(await Post(client, fixture.Token, SnapshotRoute, new { configTableId = missing }), permission);
            AssertFailure(await Post(client, fixture.Token, SaveRoute,
                new { configTableId = missing, revision = new string('a', 64), indexes = Array.Empty<object>() }), permission);
            AssertFailure(await Post(client, fixture.Token, DeleteRoute, new { indexId = missing }), permission);
            Assert.DoesNotContain(fixture.Provider.Commands, IsMutation);
        }, super: false);

    private static bool IsMutation(string sql) =>
        sql.StartsWith("UPDATE ", StringComparison.Ordinal) || sql.StartsWith("INSERT ", StringComparison.Ordinal);

    private static void AssertFailure(JsonElement failed, string message)
    {
        Assert.Equal(500, failed.GetProperty("code").GetInt32());
        Assert.Equal(message, failed.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("data").ValueKind);
    }

    /// <summary>索引定义或末笔字段写入未命中时，Web 回报失败，先前写入、审计及版本一并恢复。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Updating_existing_index_requires_every_changed_row_to_be_written(bool failLastField) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var version = await ReadVersion(client, fixture.Token);
            var updatedFields = 0;
            object? firstDirectionBeforeFailure = null;
            fixture.Provider.ReturnsZeroWithoutWriting = sql =>
            {
                if (!failLastField) return sql.StartsWith("UPDATE `config_index` ", StringComparison.Ordinal);
                if (!sql.StartsWith("UPDATE `config_index_column` ", StringComparison.Ordinal) || ++updatedFields != 2)
                    return false;
                firstDirectionBeforeFailure = fixture.Row("config_index_column", FirstField)["sort_direction"];
                return true;
            };
            var failed = await Post(client, fixture.Token, SaveRoute, Payload(version, changed: true));
            Assert.Equal(409, failed.GetProperty("code").GetInt32());
            Assert.Contains("重新读取", failed.GetProperty("msg").GetString());
            Assert.Equal(JsonValueKind.Null, failed.GetProperty("data").ValueKind);
            if (failLastField)
            {
                Assert.Equal(2, updatedFields);
                Assert.Equal("DESC", firstDirectionBeforeFailure);
            }
            Assert.Equal("yzp_idx_original", fixture.Row("config_index", Index)["index_name"]);
            Assert.Equal(OldAudit, fixture.Row("config_index", Index)["update_time"]);
            foreach (var id in new[] { FirstField, SecondField })
            {
                var row = fixture.Row("config_index_column", id);
                Assert.Equal("ASC", row["sort_direction"]);
                Assert.Equal("yzp_idx_original", row["config_index_index_name"]);
                Assert.Equal(OldAudit, row["update_time"]);
            }
            Assert.Equal(version, await ReadVersion(client, fixture.Token));
            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var success = Data(await Post(client, fixture.Token, SaveRoute, Payload(version, changed: true)));
            Assert.NotEqual(version, success.GetProperty("revision").GetString());
            var index = Assert.Single(success.GetProperty("indexes").EnumerateArray());
            Assert.Equal("yzp_idx_changed", index.GetProperty("indexName").GetString());
            Assert.All(index.GetProperty("columns").EnumerateArray(), column => Assert.Equal("DESC", column.GetProperty("sortDirection").GetString()));
        });

    /// <summary>删除失败沿用原索引提示，并回滚已注销的字段与审计值。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Delete_index_write_rejection_returns_original_message_and_rolls_back(bool failIndexRow) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var version = await ReadVersion(client, fixture.Token);
            var childWrites = 0;
            fixture.Provider.ReturnsZeroWithoutWriting = sql =>
            {
                if (sql.StartsWith("UPDATE `config_index_column` ", StringComparison.Ordinal))
                    return ++childWrites == 2 && !failIndexRow;
                return failIndexRow && sql.StartsWith("UPDATE `config_index` ", StringComparison.Ordinal);
            };
            var request = new { indexId = Index.ToString() };
            var failed = await Post(client, fixture.Token, DeleteRoute, request);
            Assert.Equal(500, failed.GetProperty("code").GetInt32());
            Assert.Equal($"索引配置删除失败：{Index}", failed.GetProperty("msg").GetString());
            Assert.Equal(JsonValueKind.Null, failed.GetProperty("data").ValueKind);
            Assert.Equal(2, childWrites);
            foreach (var (table, id) in new[] { ("config_index", Index), ("config_index_column", FirstField), ("config_index_column", SecondField) })
            {
                var row = fixture.Row(table, id);
                Assert.Null(row.GetValueOrDefault("delete_no"));
                Assert.Equal(OldAudit, row["update_time"]);
            }
            Assert.Equal(version, await ReadVersion(client, fixture.Token));

            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var success = await Post(client, fixture.Token, DeleteRoute, request);
            Assert.Equal(200, success.GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, success.GetProperty("data").ValueKind);
            Assert.NotNull(fixture.Row("config_index", Index)["delete_no"]);
            Assert.NotNull(fixture.Row("config_index_column", FirstField)["delete_no"]);
            Assert.NotNull(fixture.Row("config_index_column", SecondField)["delete_no"]);
            Assert.NotEqual(version, await ReadVersion(client, fixture.Token));
        });

    /// <summary>完整草稿移除旧索引时，两处零行失败都应指出旧索引并回滚已新增的替代索引。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Saving_replacement_index_reports_removed_index_and_rolls_back(bool failIndexRow) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var version = await ReadVersion(client, fixture.Token);
            var initialRows = JsonSerializer.Serialize(fixture.Provider.Rows["config_index"]);
            var initialFields = JsonSerializer.Serialize(fixture.Provider.Rows["config_index_column"]);
            var childWrites = 0;
            var replacementWasWritten = false;
            fixture.Provider.ReturnsZeroWithoutWriting = sql =>
            {
                if (sql.StartsWith("UPDATE `config_index_column` ", StringComparison.Ordinal))
                {
                    childWrites++;
                    replacementWasWritten |= fixture.Provider.Rows["config_index"].Count == 2;
                    return childWrites == 2 && !failIndexRow;
                }
                return failIndexRow && sql.StartsWith("UPDATE `config_index` ", StringComparison.Ordinal);
            };
            var request = new
            {
                configTableId = Table.ToString(), revision = version,
                indexes = new[]
                {
                    new { indexName = "yzp_idx_replacement", indexType = "NORMAL", isEnabled = 1,
                        columns = new[]
                        {
                            new { configColumnId = SecondColumn.ToString(), columnName = "sort_no", sortNo = 10, sortDirection = "DESC" }
                        } }
                }
            };
            var failed = await Post(client, fixture.Token, SaveRoute, request);
            Assert.Equal(500, failed.GetProperty("code").GetInt32());
            Assert.Equal($"索引配置删除失败：{Index}", failed.GetProperty("msg").GetString());
            Assert.Equal(JsonValueKind.Null, failed.GetProperty("data").ValueKind);
            Assert.True(replacementWasWritten);
            Assert.Equal(2, childWrites);
            Assert.Equal(initialRows, JsonSerializer.Serialize(fixture.Provider.Rows["config_index"]));
            Assert.Equal(initialFields, JsonSerializer.Serialize(fixture.Provider.Rows["config_index_column"]));
            Assert.Equal(version, await ReadVersion(client, fixture.Token));

            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var success = Data(await Post(client, fixture.Token, SaveRoute, request));
            var replacement = Assert.Single(success.GetProperty("indexes").EnumerateArray());
            Assert.Equal("yzp_idx_replacement", replacement.GetProperty("indexName").GetString());
            Assert.NotEqual(version, success.GetProperty("revision").GetString());
            Assert.NotNull(fixture.Row("config_index", Index)["delete_no"]);
            Assert.NotNull(fixture.Row("config_index_column", FirstField)["delete_no"]);
            Assert.NotNull(fixture.Row("config_index_column", SecondField)["delete_no"]);
        });

    /// <summary>遗漏或清空 JSON 属性应按原页面提示失败，只有显式空索引列表才能清除配置。</summary>
    [Fact]
    public Task Missing_index_collections_return_original_messages_and_explicit_empty_is_allowed() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var tableId = Table.ToString();
            var revision = await ReadVersion(client, fixture.Token);
            const string indexName = "yzp_idx_original";
            const string indexesMessage = "索引列表不能为空；如需清空请明确传入空数组";
            const string fieldsMessage = "索引字段列表不能为空：" + indexName;
            var invalid = new (object Body, string Message)[]
            {
                (new { configTableId = tableId, revision }, indexesMessage),
                (new { configTableId = tableId, revision, indexes = (object?)null }, indexesMessage),
                (new { configTableId = tableId, revision, indexes = new[] {
                    new { indexName, indexType = "NORMAL", isEnabled = 1 } } }, fieldsMessage),
                (new { configTableId = tableId, revision, indexes = new[] {
                    new { indexName, indexType = "NORMAL", isEnabled = 1, columns = (object?)null } } }, fieldsMessage)
            };

            fixture.Provider.Commands.Clear();
            foreach (var (body, message) in invalid)
            {
                var failed = await Post(client, fixture.Token, SaveRoute, body);
                Assert.Equal(500, failed.GetProperty("code").GetInt32());
                Assert.Equal(message, failed.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, failed.GetProperty("data").ValueKind);
            }
            Assert.DoesNotContain(fixture.Provider.Commands, sql =>
                sql.StartsWith("UPDATE ", StringComparison.Ordinal) || sql.StartsWith("INSERT ", StringComparison.Ordinal));
            Assert.Equal(revision, await ReadVersion(client, fixture.Token));

            var cleared = Data(await Post(client, fixture.Token, SaveRoute,
                new { configTableId = tableId, revision, indexes = Array.Empty<object>() }));
            Assert.Empty(cleared.GetProperty("indexes").EnumerateArray());
            Assert.NotEqual(revision, cleared.GetProperty("revision").GetString());
        });

    /// <summary>读取异常只返回原工作台可展示的查询重试提示，恢复读取仍拿到相同版本。</summary>
    [Fact]
    public Task Index_snapshot_returns_operation_message_for_storage_failure() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var revision = await ReadVersion(client, fixture.Token);
            fixture.Provider.BeforeRead = sql =>
            {
                if (sql.Contains("FROM `config_index_column`", StringComparison.Ordinal))
                    throw new IndexStorageFailure();
            };

            var failed = await Post(client, fixture.Token, SnapshotRoute, new { configTableId = Table.ToString() });
            AssertStorageFailure(failed, "索引配置读取失败，请稍后重试");

            fixture.Provider.BeforeRead = null;
            Assert.Equal(revision, await ReadVersion(client, fixture.Token));
            Assert.DoesNotContain(fixture.Provider.Commands, sql =>
                sql.StartsWith("UPDATE ", StringComparison.Ordinal) || sql.StartsWith("INSERT ", StringComparison.Ordinal));
        });

    /// <summary>第二笔索引成员写入失败时，整批恢复并允许原版本和原请求重试。</summary>
    [Theory]
    [InlineData(SaveRoute, "索引配置保存失败，请稍后重试")]
    [InlineData(DeleteRoute, "索引配置删除失败，请稍后重试")]
    public Task Index_mutation_returns_operation_message_after_storage_rollback(string route, string message) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var revision = await ReadVersion(client, fixture.Token);
            var originalIndex = JsonSerializer.Serialize(fixture.Provider.Rows["config_index"]);
            var originalFields = JsonSerializer.Serialize(fixture.Provider.Rows["config_index_column"]);
            var saving = route == SaveRoute;
            object body = saving ? Payload(revision, changed: true) : new { indexId = Index.ToString() };
            var writes = 0;
            var firstWasWritten = false;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (!sql.StartsWith("UPDATE `config_index_column`", StringComparison.Ordinal) ||
                    ++writes != 2)
                    return;
                var fields = fixture.Provider.Rows["config_index_column"];
                firstWasWritten = saving
                    ? fields.Any(row => Equals(row.GetValueOrDefault("sort_direction"), "DESC"))
                    : fields.Any(row => row.GetValueOrDefault("delete_no") is not null);
                throw new IndexStorageFailure();
            };

            var failed = await Post(client, fixture.Token, route, body);
            AssertStorageFailure(failed, message);
            Assert.Equal(2, writes);
            Assert.True(firstWasWritten);
            Assert.Equal(originalIndex, JsonSerializer.Serialize(fixture.Provider.Rows["config_index"]));
            Assert.Equal(originalFields, JsonSerializer.Serialize(fixture.Provider.Rows["config_index_column"]));
            Assert.Equal(revision, await ReadVersion(client, fixture.Token));

            fixture.Provider.BeforeWrite = null;
            var commitAttempts = 0;
            fixture.Provider.BeforeCommit = () =>
            {
                Assert.NotEqual(originalFields, JsonSerializer.Serialize(fixture.Provider.Rows["config_index_column"]));
                commitAttempts++;
                throw new IndexStorageFailure();
            };
            AssertStorageFailure(await Post(client, fixture.Token, route, body), "操作失败，请查看服务端日志。");
            Assert.Equal(1, commitAttempts);
            fixture.Provider.BeforeCommit = null;
            Assert.Equal(revision, await ReadVersion(client, fixture.Token));

            var retried = await Post(client, fixture.Token, route, body);
            Assert.Equal(200, retried.GetProperty("code").GetInt32());
            Assert.NotEqual(revision, await ReadVersion(client, fixture.Token));
        });

    private static void AssertStorageFailure(JsonElement failed, string message)
    {
        AssertFailure(failed, message);
        Assert.DoesNotContain(IndexStorageFailure.Diagnostic, failed.GetRawText());
    }

    private sealed class IndexStorageFailure() : DbException(Diagnostic)
    {
        internal const string Diagnostic = "索引工作台离线驱动诊断";
    }

    /// <summary>用户保存全量同值表单时保留物理字段、原审计及原版本，无需数据库报告等值更新。</summary>
    [Fact]
    public Task Unchanged_index_form_does_not_update_audit_or_version() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var version = await ReadVersion(client, fixture.Token);
            fixture.Provider.Commands.Clear();
            var saved = Data(await Post(client, fixture.Token, SaveRoute, Payload(version, changed: false)));
            Assert.Equal(version, saved.GetProperty("revision").GetString());
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
            Assert.Equal(OldAudit, fixture.Row("config_index_column", FirstField)["update_time"]);
        });

    /// <summary>合成两个物理索引字段及规范化后的完整元数据，使用真实长标识调用工作台。</summary>
    private static void Seed(PrincipalRealmFixture fixture)
    {
        var project = long.Parse(fixture.PlatformProject);
        fixture.Add("config_table", ("id", Table), ("yz_project_id", project), ("name", "索引表"), ("table_name", "index_save_fixture"), ("is_rongyu", 1));
        fixture.Add("config_index", ("id", Index), ("config_table_id", Table), ("config_table_name", "索引表"),
            ("yz_project_id", project), ("yz_project_name", "平台"), ("index_name", "yzp_idx_original"), ("index_type", "NORMAL"),
            ("is_unique", 0), ("is_enabled", 1), ("update_time", OldAudit));
        foreach (var (id, name, label, type, part, sort) in new[]
        {
            (FirstColumn, "id", "标识", "int64", FirstField, 10),
            (SecondColumn, "sort_no", "序号", "int32", SecondField, 20)
        })
        {
            fixture.Add("config_column", ("id", id), ("config_table_id", Table), ("yz_project_id", project),
                ("column_name", name), ("name", label), ("column_type", type), ("logical_type", type));
            fixture.Add("config_index_column", ("id", part), ("config_index_id", Index), ("config_column_id", id),
                ("config_index_index_name", "yzp_idx_original"), ("config_column_name", label),
                ("yz_project_id", project), ("yz_project_name", "平台"), ("column_name", name),
                ("sort_no", sort), ("sort_direction", "ASC"), ("update_time", OldAudit));
        }
    }

    private static object Payload(string revision, bool changed) => new
    {
        configTableId = Table.ToString(), revision,
        indexes = new[]
        {
            new { id = Index.ToString(), indexName = changed ? "yzp_idx_changed" : "yzp_idx_original", indexType = "NORMAL", isEnabled = 1,
                columns = new[]
                {
                    new { id = FirstField.ToString(), configColumnId = FirstColumn.ToString(), columnName = "id", sortNo = 10, sortDirection = changed ? "DESC" : "ASC" },
                    new { id = SecondField.ToString(), configColumnId = SecondColumn.ToString(), columnName = "sort_no", sortNo = 20, sortDirection = changed ? "DESC" : "ASC" }
                } }
        }
    };

    private static async Task<string> ReadVersion(HttpClient client, string token) =>
        Data(await Post(client, token, SnapshotRoute, new { configTableId = Table.ToString() })).GetProperty("revision").GetString()!;

    private static JsonElement Data(JsonElement response)
    {
        Assert.Equal(200, response.GetProperty("code").GetInt32());
        return response.GetProperty("data");
    }

    private static async Task<JsonElement> Post(HttpClient client, string token, string route, object? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
