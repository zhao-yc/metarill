using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Api.Mcp;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Platform.Generated.Mappers;
using Metarill.Platform.Generated.Services;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using MySqlConnector;
using Xunit;

namespace Metarill.Api.Tests;

/// <summary>用实际平台物理元数据和只读驱动夹具执行配置工具，记录投影、项目参数与快照。</summary>
public sealed partial class ConfigurationMetadataMcpTests
{
    private const long Project = 9007199254740993L;
    private const long Table = 9007199254741001L;
    private const long Column = 9007199254741011L;
    private const long Page = 9007199254741021L;
    private const long Field = 9007199254741031L;
    private const long Admin = 9007199254741041L;
    private const long Custom = 9007199254741051L;
    private const long Button = 9007199254741061L;
    private const long Index = 9007199254741071L;
    private const long Menu = 9007199254741081L;
    private static readonly NullLogger<ConfigurationMetadataMcpTools> Logger = NullLogger<ConfigurationMetadataMcpTools>.Instance;

    [Fact]
    public async Task Original_configuration_tools_read_scoped_records_and_keep_legacy_json_shape()
    {
        using var fixture = new ReadFixture();
        var (provider, context, identity, auth, reader) = (fixture.Provider, fixture.Context, fixture.Identity, fixture.Authorization, fixture.Reader);
        var logger = Logger;
        var token = CancellationToken.None;

        var tables = Success(await ConfigurationMetadataMcpTools.ListTables(Id(Project), reader, auth, logger, token));
        Assert.Equal(1, tables.GetProperty("count").GetInt32());
        Assert.Equal(Id(Table), Assert.Single(tables.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        var table = Success(await ConfigurationMetadataMcpTools.GetTable(Id(Table), reader, auth, logger, token));
        Assert.Equal("合成项目", table.GetProperty("yzProjectName").GetString());
        Assert.False(table.TryGetProperty("connString", out _));

        var columns = Success(await ConfigurationMetadataMcpTools.ListColumns(Id(Table), reader, auth, logger, token));
        Assert.Equal(new[] { Id(Column + 1), Id(Column) }, columns.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        var column = Success(await ConfigurationMetadataMcpTools.GetColumn(Id(Column), reader, auth, logger, token));
        Assert.Equal("合成表", column.GetProperty("configTableName").GetString());
        Assert.Equal("List", column.GetProperty("controlKind").GetString());

        var pages = Success(await ConfigurationMetadataMcpTools.ListPages(Id(Table), reader, auth, logger, token));
        Assert.Equal(2, pages.GetProperty("count").GetInt32());
        var page = Success(await ConfigurationMetadataMcpTools.GetPage(Id(Page), reader, auth, logger, token));
        Assert.Equal("23", page.GetProperty("pageSize").GetString());
        Assert.Equal("enabled=1", page.GetProperty("whereSql").GetString());

        var fields = Success(await ConfigurationMetadataMcpTools.ListPageColumns(Id(Page), reader, auth, logger, token));
        Assert.Equal(Id(Field), Assert.Single(fields.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        var field = Success(await ConfigurationMetadataMcpTools.GetPageColumn(Id(Field), reader, auth, logger, token));
        Assert.Equal(Id(Column), field.GetProperty("configColumnId").GetString());
        Assert.Equal("合成页面", field.GetProperty("configPageName").GetString());
        Assert.Equal("合成字段", field.GetProperty("configColumnName").GetString());
        Assert.Equal("owner_id", field.GetProperty("configColumnColumnName").GetString());

        Forbidden(await ConfigurationMetadataMcpTools.GetTable(Id(Table + 1), reader, auth, logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetTable(Id(Table + 2), reader, auth, logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetPageColumn(Id(Field + 1), reader, auth, logger, token));
        var before = provider.Reads;
        Forbidden(await ConfigurationMetadataMcpTools.ListTables(Id(Project + 1), reader, auth, logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.GetTable("1e3", reader, auth, logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.GetColumnReferences("1e3", null!, auth, logger, token));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { GrantId = 5 };
        Forbidden(await ConfigurationMetadataMcpTools.ListTables(Id(Project), reader, auth, logger, token));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Actor = identity.Actor with { IsAdministrator = false } };
        Forbidden(await ConfigurationMetadataMcpTools.GetPage(Id(Page), reader, auth, logger, token));
        Assert.Equal(before, provider.Reads);
    }

    /// <summary>通过原 MCP 回执读取有效候选定位，保留长字符串 ID 及字段路径。</summary>
    [Fact]
    public async Task Original_column_reference_tool_reports_checkbox_target_and_page_override()
    {
        using var fixture = new ReadFixture();
        fixture.Provider.UseColumnReferenceRows();
        var reply = await ConfigurationMetadataMcpTools.GetColumnReferences(Id(Column), fixture.Candidates,
            fixture.Authorization, Logger, CancellationToken.None);
        var data = Success(reply);
        Assert.Equal(Id(Column), data.GetProperty("columnId").GetString());
        var controls = data.GetProperty("controls").EnumerateArray().ToArray();
        Assert.Equal(6, controls.Length);
        Assert.All(controls, control => Assert.Equal(Id(Column + 1), control.GetProperty("columnId").GetString()));
        foreach (var path in new[] { "nameField", "whereSql", "orderBy" })
        {
            var matches = controls.Where(control => control.GetProperty("referencePath").GetString() == path).ToArray();
            Assert.Equal(new[] { "column", "pageColumn" }, matches.Select(control => control.GetProperty("sourceType").GetString()));
            Assert.Equal(Id(Field), matches[1].GetProperty("pageColumnId").GetString());
        }
        Assert.DoesNotContain("PRIVATE_FIXTURE_CONDITION", data.GetRawText());

        var formInput = Success(await ConfigurationMetadataMcpTools.GetColumnReferences(Id(Column + 2), fixture.Candidates,
            fixture.Authorization, Logger, CancellationToken.None));
        var inputControls = formInput.GetProperty("controls").EnumerateArray().ToArray();
        Assert.Equal(2, inputControls.Length);
        Assert.All(inputControls, control => Assert.Equal("whereSql.formParameters", control.GetProperty("referencePath").GetString()));
        Assert.Equal(Id(Field), inputControls[1].GetProperty("pageColumnId").GetString());
        Assert.DoesNotContain("PRIVATE_FIXTURE_CONDITION", formInput.GetRawText());
    }

    /// <summary>结构工具识别网页登录会话和完整确认参数，非法请求不读取元数据或建立目标连接。</summary>
    [Fact]
    public async Task Scoped_database_tools_reject_invalid_confirmations_and_non_web_identities_before_resolving_database()
    {
        using var fixture = new ReadFixture();
        var (auth, context, identity) = (fixture.Authorization, fixture.Context, fixture.Identity);
        var token = CancellationToken.None;
        var before = fixture.Provider.Reads;
        var plan = Guid.NewGuid().ToString("N");
        var confirmation = new string('A', 64);
        Error("YZP_INVALID_ARGUMENT",
            await ConfigurationMetadataMcpTools.DbCreateTable("1e3", null!, null!, auth, Logger, token));
        Error("YZP_VALIDATION_FAILED",
            await ConfigurationMetadataMcpTools.DbAddColumn(Id(Column), null!, null!, auth, Logger, token, planId: plan));
        Error("YZP_VALIDATION_FAILED",
            await ConfigurationMetadataMcpTools.DbModifyColumn(Id(Column), null!, null!, auth, Logger, token, confirmed: true));
        Error("YZP_VALIDATION_FAILED",
            await ConfigurationMetadataMcpTools.DbCreateTable(Id(Table), null!, null!, auth, Logger, token, plan, "wrong", true));

        Error("YZP_VALIDATION_FAILED",
            await ConfigurationMetadataMcpTools.DbDeleteTable(Id(Table), null!, null!, auth, Logger, token, planId: plan, confirmation: confirmation));
        Error("YZP_VALIDATION_FAILED",
            await ConfigurationMetadataMcpTools.DbDropColumn(Id(Column), null!, null!, auth, Logger, token, confirmed: true));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { GrantId = 5 };
        Forbidden(await ConfigurationMetadataMcpTools.DbDeleteTable(Id(Table), null!, null!, auth, Logger, token, plan, confirmation, true));
        Forbidden(await ConfigurationMetadataMcpTools.DbAddColumn(Id(Column), null!, null!, auth, Logger, token, plan, confirmation, true));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Actor = identity.Actor with { IsAdministrator = false } };
        Forbidden(await ConfigurationMetadataMcpTools.DbModifyColumn(Id(Column), null!, null!, auth, Logger, token, plan, confirmation, true));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { SessionId = 0 };
        Error("YZP_UNAUTHENTICATED",
            await ConfigurationMetadataMcpTools.DbCreateTable(Id(Table), null!, null!, auth, Logger, token, plan, confirmation, true));
        Assert.Equal(before, fixture.Provider.Reads);
    }

    [Fact]
    public async Task Original_structure_tools_preserve_menu_ancestry_ordered_indexes_and_safe_project_reads()
    {
        using var fixture = new ReadFixture();
        var (auth, reader, menus) = (fixture.Authorization, fixture.Reader, fixture.Menus);
        var token = CancellationToken.None;
        var projects = Success(await ConfigurationMetadataMcpTools.ListProjects(reader, auth, Logger, token));
        Assert.Equal(2, projects.GetProperty("count").GetInt32());
        var project = Success(await ConfigurationMetadataMcpTools.GetProject(Id(Project), reader, auth, Logger, token));
        Assert.Equal(TemplateVersionCatalog.CurrentName, project.GetProperty("yzYzpVersionName").GetString());
        Assert.Equal(TemplateVersionCatalog.CurrentId, project.GetProperty("yzYzpVersionId").GetString());
        Assert.False(project.TryGetProperty("dbPassword", out _));
        Forbidden(await ConfigurationMetadataMcpTools.GetProject(Id(Project + 2), reader, auth, Logger, token));

        var admins = Success(await ConfigurationMetadataMcpTools.ListAdminTypes(Id(Project), reader, auth, Logger, token));
        Assert.Equal(Id(Admin), One(admins).GetProperty("id").GetString());
        var admin = Success(await ConfigurationMetadataMcpTools.GetAdminType(Id(Admin), reader, auth, Logger, token));
        Assert.False(admin.TryGetProperty("password", out _));
        Forbidden(await ConfigurationMetadataMcpTools.GetAdminType(Id(Admin + 1), reader, auth, Logger, token));

        var pages = Success(await ConfigurationMetadataMcpTools.ListCustomPages(Id(Project), reader, auth, Logger, token));
        Assert.Equal(Id(Custom), One(pages).GetProperty("id").GetString());
        var page = Success(await ConfigurationMetadataMcpTools.GetCustomPage(Id(Custom), reader, auth, Logger, token));
        Assert.Equal("pages/custom/demo", page.GetProperty("pagePath").GetString());

        var buttons = Success(await ConfigurationMetadataMcpTools.ListButtons(Id(Page), reader, auth, Logger, token));
        Assert.Equal(Id(Button), One(buttons).GetProperty("id").GetString());
        var button = Success(await ConfigurationMetadataMcpTools.GetButton(Id(Button), reader, auth, Logger, token));
        Assert.Equal(Id(Table), button.GetProperty("configTableId").GetString());
        Assert.Equal("合成页面", button.GetProperty("configPageName").GetString());
        var customButton = Success(await ConfigurationMetadataMcpTools.GetButton(Id(Button + 1), reader, auth, Logger, token));
        Assert.Equal(Id(Custom), customButton.GetProperty("configCustomPageId").GetString());
        Assert.Equal("合成自定义页", customButton.GetProperty("configCustomPageName").GetString());
        Assert.Equal(JsonValueKind.Null, customButton.GetProperty("configPageId").ValueKind);
        Forbidden(await ConfigurationMetadataMcpTools.GetButton(Id(Button + 2), reader, auth, Logger, token));
        var tableButton = Success(await ConfigurationMetadataMcpTools.GetButton(Id(Button + 3), reader, auth, Logger, token));
        Assert.Equal(Id(Table), tableButton.GetProperty("configTableId").GetString());
        Assert.Equal("合成表", tableButton.GetProperty("configTableName").GetString());
        var children = Success(await ConfigurationMetadataMcpTools.ListChildRelations(Id(Page), reader, auth, Logger, token));
        Assert.Equal("合成子页", One(children).GetProperty("childConfigPageName").GetString());

        var indexes = Success(await ConfigurationMetadataMcpTools.ListTableIndexes(Id(Table), reader, auth, Logger, token));
        Assert.Equal(Id(Index), One(indexes).GetProperty("id").GetString());
        var index = Success(await ConfigurationMetadataMcpTools.GetIndexConfig(Id(Index), reader, auth, Logger, token));
        Assert.Equal(new[] { "DESC", "ASC" }, index.GetProperty("columns").EnumerateArray().Select(field => field.GetProperty("sortDirection").GetString()));

        var roots = Success(await ConfigurationMetadataMcpTools.ListFirstMenus(Id(Project), menus, auth, Logger, token));
        Assert.Equal(Id(Menu), One(roots).GetProperty("id").GetString());
        var root = Success(await ConfigurationMetadataMcpTools.GetFirstMenu(Id(Menu), menus, auth, Logger, token));
        Assert.Equal("合成后台", root.GetProperty("yzAdminTypeName").GetString());
        var descendants = Success(await ConfigurationMetadataMcpTools.ListSecondMenus(Id(Menu), menus, auth, Logger, token));
        Assert.Equal(new[] { Id(Menu + 1), Id(Menu + 2), Id(Menu + 3) },
            descendants.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        var leaf = Success(await ConfigurationMetadataMcpTools.GetSecondMenu(Id(Menu + 2), menus, auth, Logger, token));
        Assert.Equal(Id(Menu), leaf.GetProperty("configFirstMenuId").GetString());
        Assert.Equal(Id(Menu + 1), leaf.GetProperty("parentMenuId").GetString());
        Assert.Equal(Id(Page), leaf.GetProperty("configPageId").GetString());
        Forbidden(await ConfigurationMetadataMcpTools.GetFirstMenu(Id(Menu + 2), menus, auth, Logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetSecondMenu(Id(Menu + 4), menus, auth, Logger, token));
    }

    private static JsonElement One(JsonElement list) => Assert.Single(list.GetProperty("items").EnumerateArray());

    [Fact]
    public async Task Original_table_write_tools_enter_the_actual_generated_transaction_with_scoped_requests()
    {
        using var fixture = new ReadFixture();
        var auth = fixture.Authorization;
        var probe = new TableWriteProbe();
        var service = fixture.TableService(probe);
        var token = CancellationToken.None;

        Forbidden(await ConfigurationMetadataMcpTools.CreateTableConfig(Id(Project + 1), "合成表", "fixture_table", service, auth, Logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.CreateTableConfig(Id(Project), "合成表", "invalid name", service, auth, Logger, token));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateTableConfig(Id(Project), "合成表", "fixture_table",
            service, auth, Logger, token, firstMenuId: Id(Menu)));
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity with { GrantId = 5 };
        Forbidden(await ConfigurationMetadataMcpTools.DeleteTableConfig(Id(Table), service, auth, Logger, token));
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity with { SessionId = 0 };
        Error("YZP_UNAUTHENTICATED", await ConfigurationMetadataMcpTools.UpdateTableConfig(Id(Table), service, auth, Logger, token, name: "改名"));
        Assert.Empty(probe.Preparations);
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity;

        // 使用生成服务本身进行参数绑定和首次保存归一化，在首次物理写入前由夹具停止。
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateTableConfig(Id(Project), "合成表", "fixture_table", service, auth, Logger, token));
        var creation = Assert.Single(probe.Writes);
        Assert.Equal("fixture_table", creation.ScopeValues["table_name"]);
        Assert.Equal(Project, creation.ScopeValues["yz_project_id"]);
        Assert.Equal(1, creation.ScopeValues["is_rongyu"]);
        Assert.DoesNotContain("is_rongyu", creation.SubmittedFields);

        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateTableConfig(Id(Project), "合成表", "fixture_sparse",
            service, auth, Logger, token, isRongyu: 0));
        var sparse = probe.Writes[1];
        Assert.Equal(0, sparse.ScopeValues["is_rongyu"]);
        Assert.Contains("is_rongyu", sparse.SubmittedFields);

        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateTableConfig(Id(Table), service, auth, Logger, token, name: "改名"));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.DeleteTableConfig(Id(Table), service, auth, Logger, token));
        Assert.Equal(new[] { RecordMutationOperation.Create, RecordMutationOperation.Create, RecordMutationOperation.Update, RecordMutationOperation.Delete },
            probe.Preparations.Select(item => item.Operation));
        Assert.Equal(Table, probe.Preparations[2].TargetId);
        Assert.Equal(Table, probe.Preparations[3].TargetId);
        Assert.All(probe.Preparations, item =>
        {
            Assert.Equal("6191083005411328", item.PageId);
            Assert.Equal("config_table", item.TableName);
            Assert.Equal(fixture.Identity.Actor, item.Actor);
        });
        probe.ForceUnknown = true;
        var unknown = await ConfigurationMetadataMcpTools.UpdateTableConfig(Id(Table), service, auth, Logger, token, name: "改名");
        Error("YZP_RESULT_UNKNOWN", unknown);
        var content = Assert.Single(unknown.Content.OfType<TextContentBlock>()).Text;
        var error = JsonSerializer.Deserialize<JsonElement>(content).GetProperty("error");
        Assert.Equal("unknown", error.GetProperty("outcome").GetString());
        Assert.Equal("read_back_before_retry", error.GetProperty("recovery").GetString());
        Assert.DoesNotContain("fixture-internal-write-message", content);
        Assert.Equal(0, fixture.Provider.Reads);
    }

    /// <summary>三项原工具传入已认证项目及真实配置 ID，工具拒绝不能到达生成服务的事务。</summary>
    [Fact]
    public async Task Original_admin_type_tools_use_generated_security_mutation_with_current_project()
    {
        using var fixture = new ReadFixture();
        var auth = fixture.Authorization;
        var probe = new TableWriteProbe(stopBeforeCreate: true);
        var service = fixture.AdminTypeService(probe);
        var token = CancellationToken.None;

        Forbidden(await ConfigurationMetadataMcpTools.CreateAdminType(Id(Project + 1), "业务后台", service, auth, Logger, token));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateAdminType(Id(Project), " ", service, auth, Logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.UpdateAdminType("1e3", service, auth, Logger, token));
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity with { GrantId = 5 };
        Forbidden(await ConfigurationMetadataMcpTools.DeleteAdminType(Id(Admin), service, auth, Logger, token));
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity with { SessionId = 0 };
        Error("YZP_UNAUTHENTICATED", await ConfigurationMetadataMcpTools.CreateAdminType(Id(Project), "业务后台", service, auth, Logger, token));
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity with { Actor = fixture.Identity.Actor with { IsAdministrator = false } };
        Forbidden(await ConfigurationMetadataMcpTools.UpdateAdminType(Id(Admin), service, auth, Logger, token, name: "更新"));
        Assert.Empty(probe.Preparations);
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity;

        const string fixturePassword = "fixture-admin-init-only";
        var created = await ConfigurationMetadataMcpTools.CreateAdminType(Id(Project), "业务后台", service, auth, Logger, token,
            userName: "fixture-user", password: fixturePassword, exactDataManageMatchField: "dealer_id");
        Error("YZP_VALIDATION_FAILED", created);
        Assert.DoesNotContain(fixturePassword, Assert.Single(created.Content.OfType<TextContentBlock>()).Text);
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateAdminType(Id(Admin), service, auth, Logger, token,
            exactDataManageMatchField: ""));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.DeleteAdminType(Id(Admin), service, auth, Logger, token));

        Assert.Collection(probe.Preparations,
            item => { Assert.Equal(RecordMutationOperation.Create, item.Operation); Assert.Null(item.TargetId); },
            item => { Assert.Equal(RecordMutationOperation.Update, item.Operation); Assert.Equal(Admin, item.TargetId); },
            item => { Assert.Equal(RecordMutationOperation.Delete, item.Operation); Assert.Equal(Admin, item.TargetId); });
        Assert.All(probe.Preparations, item =>
        {
            Assert.Equal("1696799309006348290", item.PageId);
            Assert.Equal("yz_admin_type", item.TableName);
            Assert.Equal(fixture.Identity.Actor, item.Actor);
            Assert.Equal(Project, item.ScopeValues["yz_project_id"]);
        });
        Assert.Empty(probe.Writes);
        Assert.Equal(0, fixture.Provider.Reads);
    }

    /// <summary>检验生成服务的真实准备及合并输入，夹具按目标在读取或写入数据库前终止。</summary>
    private sealed class TableWriteProbe(bool stopBeforeCreate = false) : IRecordMutationGuard
    {
        public List<RecordMutationPreparation> Preparations { get; } = [];
        public List<RecordMutationValidation> Writes { get; } = [];
        public bool ForceUnknown { get; set; }

        public Task BeforeMutationAsync(RecordMutationPreparation preparation, CancellationToken token = default)
        {
            Assert.NotNull(preparation.Transaction);
            Preparations.Add(preparation);
            if (ForceUnknown) throw new InvalidOperationException("fixture-internal-write-message");
            if (stopBeforeCreate || preparation.Operation != RecordMutationOperation.Create)
                throw new BusinessRuleException("测试已观察目标标识。");
            return Task.CompletedTask;
        }

        public Task BeforeWriteAsync(RecordMutationValidation validation, CancellationToken token = default)
        {
            Assert.Same(Preparations[^1].Transaction, validation.Transaction);
            Writes.Add(validation);
            throw new BusinessRuleException("测试已观察提交字段。");
        }
    }

    private static JsonElement Success(CallToolResult reply)
    {
        var text = Assert.Single(reply.Content.OfType<TextContentBlock>()).Text;
        Assert.False(reply.IsError == true, text);
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.True(body.GetProperty("ok").GetBoolean());
        return body.GetProperty("data");
    }

    private static void Forbidden(CallToolResult reply) => Error("YZP_FORBIDDEN", reply);

    private static void Error(string code, CallToolResult reply)
    {
        Assert.True(reply.IsError);
        var body = JsonSerializer.Deserialize<JsonElement>(Assert.Single(reply.Content.OfType<TextContentBlock>()).Text);
        Assert.Equal(code, body.GetProperty("error").GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("data", out _));
    }

    private static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed class ReadFixture : IDisposable
    {
        private readonly DatabaseSession session;
        public ReadProvider Provider { get; } = new();
        public DefaultHttpContext Context { get; } = new();
        public AuthenticatedIdentity Identity { get; } = new(new(1, "合成管理员", true, Id(Project), "9"), new HashSet<string>(), 2, null);
        public HttpRuntimeAuthorization Authorization { get; }
        public ConfigurationMetadataReader Reader { get; }
        public ConfigurationCandidatesBusiness Candidates { get; }
        public MenuWorkbenchBusiness Menus { get; }

        public ReadFixture()
        {
            var registry = Registry();
            session = new(new() { ExpectedDatabase = "offline" }, null, Provider);
            var store = new SqlRowStore(session, registry.Platform);
            Context.Items[typeof(AuthenticatedIdentity)] = Identity;
            Authorization = new(new HttpContextAccessor { HttpContext = Context }, registry);
            Reader = new(store, Authorization);
            var metadata = new MetadataRepository(store, registry);
            Menus = new(store, metadata, Authorization, new SnowflakeIdGenerator(1));
            Candidates = new(store, metadata, registry, Authorization, null!);
        }

        public void Dispose() => session.Dispose();

        public ConfigTableService TableService(IRecordMutationGuard guard) =>
            new(session, new ConfigTableMapper(session), new SnowflakeIdGenerator(1), [], [guard], Authorization);

        public YzAdminTypeService AdminTypeService(IRecordMutationGuard guard) =>
            new(session, new YzAdminTypeMapper(session), new SnowflakeIdGenerator(1), [], [guard], Authorization);
    }

    /// <summary>沿测试当前仓库查找平台源目录，确保投影字段实际存在。</summary>
    private static MetadataRegistry Registry([CallerFilePath] string sourceFile = "")
    {
        foreach (var path in new[] { Path.GetDirectoryName(sourceFile)!, Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            {
                var metadata = Path.Combine(directory.FullName, "backend", "metadata");
                if (File.Exists(Path.Combine(metadata, "platform.json")))
                    return new(Path.Combine(metadata, "platform.json"), Path.Combine(metadata, "demo.json"));
            }
        throw new DirectoryNotFoundException("未找到 Metarill 平台元数据。");
    }

    private sealed class ReadProvider : IDatabaseProvider
    {
        private bool readsReferenceCatalog;
        private readonly Dictionary<string, Dictionary<string, object?>[]> rows = new()
        {
            ["yz_project"] = [Row(Project, Project, ("name", "合成项目"), ("yz_yzp_version_id", TemplateVersionCatalog.CurrentValue),
                ("db_password", "合成数据库凭据")), Row(Project + 1, Project, ("name", "另一个可选项目")),
                Row(Project + 2, Project, ("delete_no", "删除"))],
            ["config_table"] = [Row(Table, Project, ("name", "合成表"), ("table_name", "fixture_table"), ("is_function_table", 0), ("conn_string", "合成凭据")),
                Row(Table + 1, Project + 1, ("name", "异项目")), Row(Table + 2, Project, ("delete_no", "删除")),
                Row(Table + 3, Project + 1)],
            ["config_column"] = [Row(Column, Project, ("config_table_id", Table), ("name", "合成字段"), ("column_name", "owner_id"),
                ("control_kind", "List"), ("sort_no", 2)), Row(Column + 1, Project, ("config_table_id", Table), ("sort_no", -1)),
                Row(Column + 2, Project + 1, ("config_table_id", Table + 3))],
            ["config_page"] = [Row(Page, Project, ("config_table_id", Table), ("name", "合成页面"), ("page_size", 23),
                ("where_sql", "enabled=1"), ("yz_admin_type_id", Admin)),
                Row(Page + 1, Project, ("config_table_id", Table), ("name", "合成子页"), ("yz_admin_type_id", Admin))],
            ["config_page_column"] = [Row(Field, Project, ("config_page_id", Page), ("config_column_id", Column)),
                Row(Field + 1, Project, ("config_page_id", Page), ("config_column_id", Column + 2))],
            ["yz_admin_type"] = [Row(Admin, Project, ("name", "合成后台"), ("password", "合成初始化密码")),
                Row(Admin + 1, Project + 1, ("name", "异项目后台"))],
            ["config_custom_page"] = [Row(Custom, Project, ("name", "合成自定义页"), ("page_path", "pages/custom/demo"), ("yz_admin_type_id", Admin))],
            ["config_button"] = [
                Row(Button, Project, ("name", "合成按钮"), ("config_page_id", Page), ("config_table_id", Table + 1)),
                Row(Button + 1, Project, ("name", "自定义按钮"), ("config_custom_page_id", Custom)),
                Row(Button + 2, Project, ("name", "错误双归属"), ("config_page_id", Page), ("config_custom_page_id", Custom)),
                Row(Button + 3, Project, ("name", "历史表级按钮"), ("config_table_id", Table))
            ],
            ["config_child"] = [Row(Page + 5, Project, ("parent_config_page_id", Page), ("child_config_page_id", Page + 1), ("sort_no", 10))],
            ["config_index"] = [Row(Index, Project, ("config_table_id", Table), ("index_name", "idx_fixture"))],
            ["config_index_column"] = [Row(Index + 2, Project, ("config_index_id", Index), ("config_column_id", Column),
                ("column_name", "owner_id"), ("sort_no", 2), ("sort_direction", "ASC")),
                Row(Index + 3, Project, ("config_index_id", Index), ("config_column_id", Column + 1), ("sort_no", 1), ("sort_direction", "DESC"))],
            ["yz_role_permission"] = [],
            ["config_menu"] = [Row(Menu, Project, ("yz_admin_type_id", Admin), ("name", "根"), ("kind", "DIRECTORY")),
                Row(Menu + 1, Project, ("yz_admin_type_id", Admin), ("name", "中间分组"), ("kind", "DIRECTORY"), ("parent_menu_id", Menu), ("sort_no", 1)),
                Row(Menu + 2, Project, ("yz_admin_type_id", Admin), ("name", "标准页"), ("kind", "GENERATED_PAGE"),
                    ("parent_menu_id", Menu + 1), ("config_page_id", Page), ("sort_no", 2)),
                Row(Menu + 3, Project, ("yz_admin_type_id", Admin), ("name", "自定义页"), ("kind", "CUSTOM_PAGE"),
                    ("parent_menu_id", Menu), ("config_custom_page_id", Custom), ("sort_no", 3),
                    ("navigate_url", "/pages/custom/old_demo")),
                Row(Menu + 4, Project + 1, ("yz_admin_type_id", Admin + 1), ("kind", "DIRECTORY"))]
        };

        public int Reads { get; private set; }
        public bool EnableMenuWrites { get; set; }
        public List<(long Id, Dictionary<string, object?> Fields)> MenuWrites { get; } = [];
        public void AddAdmin(long id) => rows["yz_admin_type"] = [..rows["yz_admin_type"], Row(id, Project, ("name", "另一后台"))];
        public void AddMenuGrant(long menu) => rows["yz_role_permission"] = [Row(99, Project, ("config_menu_id", menu))];
        public void AddCustomPage(long id, string path) => rows["config_custom_page"] =
            [..rows["config_custom_page"], Row(id, Project, ("name", "未绑定自定义页"), ("page_path", path), ("yz_admin_type_id", Admin))];

        /// <summary>最小同项目快照供真实字段引用回执读取。</summary>
        public void UseColumnReferenceRows()
        {
            readsReferenceCatalog = true;
            rows["yz_project"] = [Row(Project, Project, ("name", "字段引用项目"))];
            rows["yz_admin_type"] = [Row(Admin, Project, ("name", "字段引用后台"))];
            rows["config_table"] = [Row(Table, Project, ("table_name", "reference_target")), Row(Table + 1, Project, ("table_name", "reference_source"))];
            rows["config_column"] = [Row(Column, Project, ("config_table_id", Table), ("column_name", "name"), ("logical_type", "string")),
                Row(Column + 1, Project, ("config_table_id", Table + 1), ("column_name", "reference_target_ids"), ("logical_type", "string"),
                    ("control_kind", "MultiCheckBoxDatabase"), ("control_detail", """{"table":"reference_target","whereSql":"name=@formParameters.referenceFilter AND name<>'PRIVATE_FIXTURE_CONDITION'","orderBy":"name ASC"}""")),
                Row(Column + 2, Project, ("config_table_id", Table + 1), ("column_name", "reference_filter"), ("logical_type", "string"))];
            rows["config_page"] = [Row(Page, Project, ("config_table_id", Table + 1), ("yz_admin_type_id", Admin))];
            rows["config_page_column"] = [Row(Field, Project, ("config_page_id", Page), ("config_column_id", Column + 1), ("control_detail", """{"nameField":"name"}"""))];
            foreach (var table in new[] { "config_menu", "config_custom_page", "config_button", "config_child", "config_index", "config_index_column" })
                rows[table] = [];
        }
        public string BuildSelectForUpdate(string sql) => sql + " FOR UPDATE";
        public string Name => "mysql";
        public DatabaseCapabilities Capabilities => new("mysql", true, false);
        public string QuoteIdentifier(string identifier) => "`" + identifier + "`";
        public string ParameterPlaceholder(string name) => "@" + name;
        public void Validate(DatabaseOptions options) { }
        public IFreeSql CreateOrm(DatabaseOptions options) => throw new NotSupportedException();
        public DbConnection CreateConnection(DatabaseOptions options) => new ReadConnection(this);
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection, CancellationToken token = default) =>
            connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

        private static Dictionary<string, object?> Row(long id, long project, params (string Key, object? Value)[] values)
        {
            var row = new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project };
            foreach (var (key, value) in values) row.Add(key, value);
            return row;
        }

        /// <summary>只解释产品发出的固定且参数化的 SELECT，确保每次读取都在项目范围及快照内。</summary>
        public DbDataReader Execute(string sql, DbParameterCollection parameters, DbTransaction? transaction)
        {
            Reads++;
            var locking = sql.EndsWith(" FOR UPDATE", StringComparison.Ordinal);
            if (locking) sql = sql[..^" FOR UPDATE".Length];
            var shape = Regex.Match(sql, @"\ASELECT (.+) FROM `([a-z_]+)` WHERE (.+)\z");
            Assert.True(shape.Success, sql);
            var fields = shape.Groups[1].Value.Split(',').Select(value => value.Trim('`')).ToArray();
            // 字段引用使用项目元数据快照。其余原发现工具继续验证实际 SQL 投影。
            if (!readsReferenceCatalog)
                Assert.DoesNotContain(fields, field => field is "conn_string" or "mysql_conn_str" or "db_url" or "db_username" or "db_password" or "password");
            var table = shape.Groups[2].Value;
            if (locking)
            {
                Assert.True(EnableMenuWrites);
                var menuTransaction = Assert.IsType<ReadTransaction>(transaction);
                Assert.Contains(table, new[] { "yz_project", "yz_role_permission", "config_custom_page" });
                Assert.Equal(["id"], fields);
                if (table == "yz_project") menuTransaction.MenuProjectLocked = true;
                else Assert.True(menuTransaction.MenuProjectLocked);
            }
            else if (!EnableMenuWrites && (table != "yz_project" || transaction is not null))
                Assert.Equal(IsolationLevel.RepeatableRead, transaction?.IsolationLevel);
            var filters = shape.Groups[3].Value.Split(" AND ");
            Assert.Contains("`delete_no` IS NULL", filters);
            var where = new Dictionary<string, object?>();
            foreach (var filter in filters.Where(value => value != "`delete_no` IS NULL"))
            {
                var equality = Regex.Match(filter, @"\A`([a-z_]+)`=(@p\d+)\z");
                Assert.True(equality.Success, filter);
                where.Add(equality.Groups[1].Value, parameters[equality.Groups[2].Value].Value);
            }
            if (table is not ("yz_project" or "yz_role_permission")) Assert.Equal(Project, where["yz_project_id"]);
            if (locking && table == "config_custom_page")
                Assert.Equal(["config_first_menu_id", "yz_project_id"], where.Keys.Order(StringComparer.Ordinal));
            var data = new DataTable();
            foreach (var field in fields) data.Columns.Add(field, typeof(object));
            foreach (var row in rows[table].Where(row => row.GetValueOrDefault("delete_no") is null &&
                where.All(pair => Equals(row.GetValueOrDefault(pair.Key), pair.Value))))
                data.Rows.Add(fields.Select(field => row.GetValueOrDefault(field) ?? DBNull.Value).ToArray());
            return data.CreateDataReader();
        }

        /// <summary>只接受产品生成的参数化菜单写入，检查与积累的项目锁使用同一事务。</summary>
        public int ExecuteMenuWrite(string sql, DbParameterCollection parameters, DbTransaction? transaction)
        {
            Assert.True(EnableMenuWrites);
            Assert.True(Assert.IsType<ReadTransaction>(transaction).MenuProjectLocked);
            var insert = Regex.Match(sql, @"\AINSERT INTO `config_menu` \(([^)]+)\) VALUES \(([^)]+)\)\z");
            var update = Regex.Match(sql, @"\AUPDATE `config_menu` SET (.+) WHERE `id`=@record_id\z");
            object? Value(string part) => parameters[part].Value is DBNull ? null : parameters[part].Value;
            Dictionary<string, object?> fields;
            long id;
            if (insert.Success)
            {
                fields = insert.Groups[1].Value.Split(',').Zip(insert.Groups[2].Value.Split(','))
                    .ToDictionary(pair => pair.First.Trim('`'), pair => Value(pair.Second));
                id = Assert.IsType<long>(fields["id"]);
                rows["config_menu"] = [..rows["config_menu"], new Dictionary<string, object?>(fields)];
            }
            else
            {
                Assert.True(update.Success, sql);
                fields = update.Groups[1].Value.Split(',').Select(term => term.Split('='))
                    .ToDictionary(pair => pair[0].Trim('`'), pair => Value(pair[1]));
                id = Assert.IsType<long>(Value("@record_id"));
                var target = Assert.Single(rows["config_menu"], row => Equals(row["id"], id) && Equals(row["yz_project_id"], Project));
                foreach (var pair in fields) target[pair.Key] = pair.Value;
            }
            MenuWrites.Add((id, fields));
            return 1;
        }
    }

    private sealed class ReadConnection(ReadProvider provider) : DbConnection
    {
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "offline";
        public override string DataSource => "offline";
        public override string ServerVersion => "8.4";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Open() { }
        public override void Close() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel level) => new ReadTransaction(this, level);
        protected override DbCommand CreateDbCommand() => new ReadCommand(this, provider);
    }

    private sealed class ReadTransaction(ReadConnection connection, IsolationLevel level) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public bool MenuProjectLocked { get; set; }
        public override IsolationLevel IsolationLevel => level;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private sealed class ReadCommand(ReadConnection connection, ReadProvider provider) : DbCommand
    {
        private readonly MySqlCommand parameters = new();
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => parameters.Parameters;
        protected override DbParameter CreateDbParameter() => new MySqlParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => provider.Execute(CommandText, Parameters, Transaction);
        public override void Cancel() { }
        public override void Prepare() { }
        public override int ExecuteNonQuery() => provider.ExecuteMenuWrite(CommandText, Parameters, Transaction);
        public override object ExecuteScalar() => throw new NotSupportedException();
    }
}
