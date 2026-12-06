using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>执行真实生成方法；明确离线ORM和事务代理仅验证错误分类，不冒充MySQL回滚验收。</summary>
public sealed class PageImportErrorTests
{
    [Fact]
    public void Fixed_messages_preserve_location_and_never_copy_inner_messages()
    {
        var inner = new JsonException("虚构内部SQL/路径/连接信息");
        var input = PageImportException.Input(PageImportError.Number, columnName: "金额", inner: inner).AtRow(2);
        Assert.Equal("第2行，列「金额」：应填写有效数字。", input.Message); Assert.Same(inner, input.InnerException);
        Assert.Same(input, input.AtRow(3)); Assert.Equal(2, input.RowNumber);
        var ambiguous = PageImportException.Input(PageImportError.AmbiguousOverwrite, columnName: "名称", inner: inner).AtRow(3);
        Assert.Equal("第3行，列「名称」：当前父范围内有多个同名匹配，请先消除重名后再导入。", ambiguous.Message);
        var changed = PageImportException.Input(PageImportError.OverwriteKeyChanged, columnName: "关联对象").AtRow(4);
        Assert.Equal("第4行，列「关联对象」：首列与原记录的联动条件不一致，请核对首列和联动字段。", changed.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => input.AtRow(0)); Assert.Throws<ArgumentOutOfRangeException>(() => input.AtRow(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageImportException.Input(PageImportError.Number, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageImportException.Input((PageImportError)999));
        foreach (var code in new[] { PageImportError.UnknownHeader, PageImportError.DuplicateHeader })
        { var error = PageImportException.Input(code, 2, "原始未知标题不准回显"); Assert.Null(error.ColumnName); Assert.DoesNotContain("原始未知", error.Message); }
        var execution = PageImportException.Execution(2, inner); Assert.False(execution.IsInputError); Assert.Same(inner, execution.InnerException);
        Assert.Equal("导入第2行执行失败。", execution.Message); Assert.Throws<InvalidOperationException>(() => execution.AtRow(3));
    }

    [Fact]
    public async Task Actual_generated_import_identifies_second_data_row_and_fixed_chinese_column_without_a_database()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-import-errors"); var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(Catalog(), Path.Combine(directory, "generated"), "Example.ImportErrors");
            // 手写partial仅在本临时夹具制造规则/权限/取消失败；不改生成标准产物。
            await File.WriteAllTextAsync(Path.Combine(directory, "generated/Services/CustomerService.cs"), """
using Metarill.Core.Security;
namespace Example.ImportErrors.Generated.Services;
public partial class CustomerService
{
    partial void BeforeSave(Example.ImportErrors.Generated.Entities.Customer entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
    {
        // 第一行比后续行长，检验复用缓冲不会串入长 ID、空值或上一行字段。
        if (entity.Name == "第一行含中文、🌏与引号\"" && (entity.Sequence != 9007199254740993L || entity.Quantity != 7))
            throw new InvalidOperationException("首行字节或长编号不一致");
        if (entity.Name == "空" && (!submittedFields.Contains("quantity") || entity.Quantity is not null))
            throw new InvalidOperationException("显式空值丢失");
        if (entity.Name == "省" && (submittedFields.Contains("quantity") || submittedFields.Contains("sequence") || entity.Sequence is not null))
            throw new InvalidOperationException("省略字段被上一行污染");
        if (entity.Name == "业务拒绝") throw new Metarill.Core.Contracts.BusinessRuleException("合同金额不能小于零");
        if (entity.Name == "内部失败") throw new InvalidOperationException("虚构SQL SELECT private; E:/fixture/private; Server=fixture;Password=synthetic;");
        if (entity.Name == "身份失败") throw new UnauthorizedAccessException("身份夹具");
        if (entity.Name == "权限失败") throw new System.Security.SecurityException("权限夹具");
        if (entity.Name == "取消失败") throw new OperationCanceledException("取消夹具");
    }
}
""");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var probe = new OfflineOrm(readInsertedDecimal: true); using var session = new DatabaseSession(new(), probe.Orm, probe);
            var serviceType = assembly.GetType("Example.ImportErrors.Generated.Services.CustomerService", true)!;
            var mapper = Activator.CreateInstance(assembly.GetType("Example.ImportErrors.Generated.Mappers.CustomerMapper", true)!, session);
            var service = Activator.CreateInstance(serviceType, session, mapper, new SnowflakeIdGenerator(866), Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>())!;
            var requestType = assembly.GetType("Example.ImportErrors.Generated.DTOs.CustomerPage101ImportRequest", true)!;
            var method = serviceType.GetMethod("Import101Async")!; var actor = new RuntimeActor(1, "离线导入", true, "100", "1");
            Task Call(string json) => (Task)method.Invoke(service, [JsonSerializer.Deserialize(json, requestType, new JsonSerializerOptions(JsonSerializerDefaults.Web)), actor, CancellationToken.None])!;
            foreach (var (cell, column, code) in new[]
            {
                ("\"金额\":\"不是数字\"", "金额", PageImportError.Number), ("\"金额\":1e1000", "金额", PageImportError.Number),
                ("\"数量\":2147483648", "数量", PageImportError.Number), ("\"长编号\":\"9223372036854775808\"", "长编号", PageImportError.Number),
                ("\"启用\":2", "启用", PageImportError.Boolean), ("\"日期\":\"不是日期\"", "日期", PageImportError.DateTime),
                ("\"附件\":{}", "附件", PageImportError.Array), ("\"状态\":\"不存在的选项\"", "状态", PageImportError.Constant)
            })
            {
                var inserts = probe.Inserts; var rolls = probe.Rollbacks;
                var error = await Assert.ThrowsAsync<PageImportException>(() => Call("{\"requestJson\":[{\"名称\":\"合法首行\",\"金额\":12.34},{\"名称\":\"坏次行\"," + cell + "}]}"));
                Assert.True(error.IsInputError); Assert.Equal(2, error.RowNumber); Assert.Equal(column, error.ColumnName); Assert.Equal(code, error.Code);
                Assert.Equal(inserts + 1, probe.Inserts); Assert.Equal(rolls + 1, probe.Rollbacks); Assert.DoesNotContain("不是数字", error.Message);
            }
            foreach (var (row, code) in new[] { ("{\"名称\":\"x\",\"未知原值SQL\":123}", PageImportError.UnknownHeader), ("{\"名称\":\"x\",\"名称\":\"y\"}", PageImportError.DuplicateHeader), ("[]", PageImportError.RowObject) })
            {
                var error = await Assert.ThrowsAsync<PageImportException>(() => Call("{\"requestJson\":[{\"名称\":\"首行\"}," + row + "]}"));
                Assert.True(error.IsInputError); Assert.Equal(2, error.RowNumber); Assert.Equal(code, error.Code); Assert.Null(error.ColumnName); Assert.DoesNotContain("SQL", error.Message);
            }
            var shape = await Assert.ThrowsAsync<PageImportException>(() => Call("{\"requestJson\":{}}")); Assert.Equal(PageImportError.RowsArray, shape.Code); Assert.Null(shape.RowNumber);
            // 次行缺少必填列时，保留列名和行号，并回滚先前已进入同一事务的写入。
            var requiredInserts=probe.Inserts;
            var requiredCommits=probe.Commits;
            var requiredRollbacks=probe.Rollbacks;
            var required=await Assert.ThrowsAsync<PageImportException>(()=>Call(
                """{"requestJson":[{"名称":"合法首行"},{"数量":7}]}"""));
            Assert.True(required.IsInputError);
            Assert.Equal(PageImportError.Required,required.Code);
            Assert.Equal(2,required.RowNumber);
            Assert.Equal("名称",required.ColumnName);
            Assert.Equal("第2行，列「名称」：不能为空。",required.Message);
            Assert.Equal(requiredInserts+1,probe.Inserts);
            Assert.Equal(requiredCommits,probe.Commits);
            Assert.Equal(requiredRollbacks+1,probe.Rollbacks);

            var createRequest=assembly.GetType("Example.ImportErrors.Generated.DTOs.CustomerPage101CreateRequest",true)!;
            var missing=JsonSerializer.Deserialize("{}",createRequest,new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var create=serviceType.GetMethod("Create101Async")!;
            var saveRequired=await Assert.ThrowsAsync<BusinessRuleException>(()=>
                (Task)create.Invoke(service,[missing,null,actor,CancellationToken.None])!);
            Assert.Equal("名称不能为空。",saveRequired.Message);
            Assert.Equal("名称",saveRequired.RequiredFieldName);
            Assert.Equal(requiredInserts+1,probe.Inserts);
            Assert.Equal(requiredRollbacks+2,probe.Rollbacks);
            await Call("{\"requestJson\":[{\"名称\":\"合法字符串\",\"金额\":\"12.30\",\"数量\":\"7\",\"长编号\":\"9007199254740993\",\"启用\":1,\"附件\":[],\"状态\":\"启用\"},{\"名称\":\"清空\",\"金额\":null,\"数量\":\"\",\"长编号\":null}]}" );
            await Call("""{"requestJson":[{"名称":"第一行含中文、🌏与引号\"","数量":"7","长编号":"9007199254740993"},{"名称":"空","数量":null},{"名称":"省"}]}""");
            var execution = await Assert.ThrowsAsync<PageImportException>(() => Call("{\"requestJson\":[{\"名称\":\"首行\"},{\"名称\":\"内部失败\"}]}"));
            Assert.False(execution.IsInputError); Assert.Equal(2, execution.RowNumber); Assert.IsType<InvalidOperationException>(execution.InnerException); Assert.DoesNotContain("SELECT", execution.Message);
            // 标准页面的零行提示不能改变 Excel 的行级错误合同。
            probe.InsertAffectedRows.Enqueue(1);
            probe.InsertAffectedRows.Enqueue(0);
            var zeroWriteRollbacks = probe.Rollbacks;
            var zeroWriteCommits = probe.Commits;
            var zeroWrite = await Assert.ThrowsAsync<PageImportException>(() => Call("""{"requestJson":[{"名称":"首行"},{"名称":"次行"}]}"""));
            Assert.False(zeroWrite.IsInputError);
            Assert.Equal(2, zeroWrite.RowNumber);
            Assert.Equal("导入第2行执行失败。", zeroWrite.Message);
            Assert.IsType<RecordWriteRejectedException>(zeroWrite.InnerException);
            Assert.Equal(zeroWriteRollbacks + 1, probe.Rollbacks);
            Assert.Equal(zeroWriteCommits, probe.Commits);
            // 明确业务规则须原样穿过行级包装；首行写入后末行拒绝仍触发同一事务回滚。
            var businessInserts = probe.Inserts; var businessRollbacks = probe.Rollbacks; var businessCommits = probe.Commits;
            var business = await Assert.ThrowsAsync<BusinessRuleException>(() => Call("{\"requestJson\":[{\"名称\":\"首行\"},{\"名称\":\"业务拒绝\"}]}"));
            Assert.Equal("合同金额不能小于零", business.Message); Assert.Equal(businessInserts + 1, probe.Inserts);
            Assert.Equal(businessRollbacks + 1, probe.Rollbacks); Assert.Equal(businessCommits, probe.Commits);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("{\"requestJson\":[{\"名称\":\"身份失败\"}]}"));
            await Assert.ThrowsAsync<System.Security.SecurityException>(() => Call("{\"requestJson\":[{\"名称\":\"权限失败\"}]}"));
            await Assert.ThrowsAsync<OperationCanceledException>(() => Call("{\"requestJson\":[{\"名称\":\"取消失败\"}]}"));
            foreach (var matches in new[] { 0, 2 })
            {
                probe.Matches = matches;
                var relation = await Assert.ThrowsAsync<PageImportException>(() => Call("{\"requestJson\":[{\"名称\":\"首行\"},{\"名称\":\"关系失败\",\"类别\":\"无匹配或重名\"}]}"));
                Assert.True(relation.IsInputError, relation.InnerException?.GetType().FullName); Assert.Equal(PageImportError.Relation, relation.Code); Assert.Equal(2, relation.RowNumber); Assert.Equal("类别", relation.ColumnName);
            }
            foreach (var failure in new Exception[] { new FormatException("SYNTHETIC-DRIVER-CONVERSION"), new JsonException("SYNTHETIC-DRIVER-JSON"), new IOException("SYNTHETIC-DRIVER-PATH") })
            {
                probe.ReadFailure = failure;
                var relation = await Assert.ThrowsAsync<PageImportException>(() => Call("{\"requestJson\":[{\"名称\":\"首行\"},{\"名称\":\"内部关系错误\",\"类别\":\"固定名称\"}]}"));
                Assert.False(relation.IsInputError); Assert.Equal(2, relation.RowNumber); Assert.Same(failure, relation.InnerException); Assert.DoesNotContain("SYNTHETIC", relation.Message);
            }
            probe.ReadFailure = new UnauthorizedAccessException("目标授权夹具");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("{\"requestJson\":[{\"名称\":\"关系身份\",\"类别\":\"固定名称\"}]}"));
            probe.ReadFailure = null;
            Assert.Equal(0, probe.Commands); Assert.True(probe.Commits > 0);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>普通页的首列无法唯一匹配时，返还可修正的行列提示并回滚整份工作簿。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Actual_overwrite_import_reports_missing_and_ambiguous_match_columns(int storageMode)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "mtoe");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        const string ns = "Example.OverwriteImportErrors";
        try
        {
            var catalog = GeneratorTests.Catalog();
            catalog.ConfigTables[0].IsRongyu = storageMode;
            foreach (var column in catalog.ConfigColumns.Where(column => column.LogicalType == "id"))
                column.LogicalType = "int64";
            catalog.ConfigColumns.Single(column => column.ColumnName == "name").SortNo = -10;
            catalog.ConfigPages[0].IsImport = 1;
            catalog.ConfigPages[0].Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);

            var probe = new OfflineOrm();
            using var session = new DatabaseSession(new(), probe.Orm, probe);
            var mapper = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Mappers.CustomerMapper", true)!, session);
            var type = assembly.GetType(ns + ".Generated.Services.CustomerService", true)!;
            var service = Activator.CreateInstance(type, session, mapper, new SnowflakeIdGenerator(866),
                Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>())!;
            var authorization = new PageAuthorization(new RuntimeActor(1, "离线覆盖导入", true, catalog.YzProjectId, "1"));
            var controllerType = assembly.GetType(ns + ".Generated.Controllers.CustomerPage101Controller", true)!;
            var controller = Activator.CreateInstance(controllerType, service, authorization)!;
            var method = controllerType.GetMethod("Import")!;
            var requestType = method.GetParameters()[0].ParameterType;
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

            Task Import(string row) => (Task)method.Invoke(controller,
                [JsonSerializer.Deserialize("{\"requestJson\":[{\"名称\":\"合法首行\"}," + row + "]}", requestType, jsonOptions), CancellationToken.None])!;

            foreach (var (row, matches, code) in new[]
            {
                ("""{"备注":"未提供首列"}""", 0, PageImportError.MissingOverwriteKey),
                ("""{"名称":null}""", 0, PageImportError.MissingOverwriteKey),
                ("""{"名称":"重名样本"}""", 2, PageImportError.AmbiguousPageOverwrite)
            })
            {
                var writes = probe.Inserts;
                var rollbacks = probe.Rollbacks;
                probe.QueuedMatchCounts.Enqueue(0);
                if (matches == 2) probe.QueuedMatchCounts.Enqueue(matches);
                var error = await Assert.ThrowsAsync<PageImportException>(() => Import(row));
                Assert.True(error.IsInputError);
                Assert.Equal((code, (int?)2, "名称"), (error.Code, error.RowNumber, error.ColumnName));
                Assert.StartsWith("第2行，列「名称」：", error.Message);
                Assert.DoesNotContain("重名样本", error.Message);
                Assert.Equal(writes + 1, probe.Inserts);
                Assert.Equal(rollbacks + 1, probe.Rollbacks);
                Assert.Empty(probe.QueuedMatchCounts);
                Assert.Equal(0, probe.Commits);
                Assert.Equal(0, probe.Updates);
            }

            // 同一匹配读取的驱动失败仍走内部错误；响应不披露存储异常正文。
            var driverFailure = new IOException("SYNTHETIC-MATCH-DRIVER-DETAIL");
            probe.ReadFailure = driverFailure;
            var execution = await Assert.ThrowsAsync<PageImportException>(() => Import("""{"名称":"次行"}"""));
            Assert.False(execution.IsInputError);
            Assert.Equal(1, execution.RowNumber);
            Assert.Same(driverFailure, execution.InnerException);
            Assert.DoesNotContain("SYNTHETIC", execution.Message);
            Assert.Equal(4, probe.Rollbacks);
            Assert.Equal(new[] { "import", "import", "import", "import" }, authorization.Operations);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>用真实生成的页面动作核对原响应和事务，并让内部失败继续交给宿主。</summary>
    [Fact]
    public async Task Actual_generated_page_write_actions_preserve_original_zero_row_replies()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-record-write-errors");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        const string ns = "Example.RecordWriteReplies";
        try
        {
            var catalog = GeneratorTests.Catalog();
            catalog.ConfigPages[0].IsCopy = 1;
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var probe = new OfflineOrm { FoundRecord = true, AffectedRows = 0 };
            using var session = new DatabaseSession(new(), probe.Orm, probe);
            var mapper = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Mappers.CustomerMapper", true)!, session);
            var service = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Services.CustomerService", true)!, session,
                mapper, new SnowflakeIdGenerator(866), Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>())!;
            var authorization = new PageAuthorization(new RuntimeActor(1, "离线页面写入", true, catalog.YzProjectId, "1"));
            var type = assembly.GetType(ns + ".Generated.Controllers.CustomerPage101Controller", true)!;
            var controller = (ControllerBase)Activator.CreateInstance(type, service, authorization)!;
            using var services = new ServiceCollection().AddOptions().BuildServiceProvider();
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
            const long id = 9007199254740993L;
            using var create = JsonDocument.Parse("""{"name":"测试新增"}""");
            using var update = JsonDocument.Parse("""{"id":"9007199254740993","name":"测试修改"}""");

            Task Call(string operation, object argument) => (Task)type.GetMethod(operation)!
                .Invoke(controller, [argument, null, CancellationToken.None])!;
            foreach (var (method, argument, message) in new (string, object, string)[]
            {
                ("Add", create.RootElement, "新增失败"), ("Update", update.RootElement, "修改失败"), ("Copy", id, "复制失败")
            })
            {
                var call = Call(method, argument);
                await call;
                var response = JsonSerializer.SerializeToElement(call.GetType().GetProperty("Result")!.GetValue(call),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
                Assert.Equal(500, response.GetProperty("code").GetInt32());
                Assert.Equal(message, response.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
                Assert.Empty(response.GetProperty("map").EnumerateObject());
            }
            Assert.Equal(new[] { "create", "update", "copy" }, authorization.Operations);
            Assert.Equal(2, probe.Inserts);
            Assert.Equal(1, probe.Updates);
            Assert.Equal(3, probe.Rollbacks);
            Assert.Equal(0, probe.Commits);

            probe.AffectedRows = 2;
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("Add", create.RootElement));
            var driverFailure = new IOException("离线驱动故障");
            probe.WriteFailure = driverFailure;
            Assert.Same(driverFailure, await Assert.ThrowsAsync<IOException>(() => Call("Update", update.RootElement)));
            Assert.Equal(5, probe.Rollbacks);
            Assert.Equal(0, probe.Commits);
            Assert.Equal(0, probe.Commands);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>分别走普通当前读和固定条件页的窄回执，验证三种写入后的空结果在同一事务被拒绝。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_nonredundant_page_write_rolls_back_on_missing_readback(bool fixedCondition)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-record-write-errors");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        const string ns = "Example.MissingWriteReceipt";
        try
        {
            var catalog = GeneratorTests.Catalog();
            catalog.ConfigTables[0].IsRongyu = 0;
            foreach (var idColumn in catalog.ConfigColumns.Where(column => column.LogicalType == "id"))
                idColumn.LogicalType = "int64";
            catalog.ConfigColumns.AddRange([
                new() { Id = "16", ConfigTableId = "1", ColumnName = "insert_manager_id", LogicalType = "int64" },
                new() { Id = "17", ConfigTableId = "1", ColumnName = "insert_manager_real_name", LogicalType = "string" }
            ]);
            var page = catalog.ConfigPages[0];
            page.IsCopy = 1;
            page.IsImport = 1;
            if (fixedCondition) page.WhereSql += " AND name <> '其它记录'";
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var probe = new OfflineOrm { FoundRecord = true };
            var transport = new DerivedRuleRecordGenerationTests.Transport(new Dictionary<string, string>()) { HasRow = false };
            using var session = new DatabaseSession(new(), probe.Orm, transport);
            var mapper = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Mappers.CustomerMapper", true)!, session);
            var serviceType = assembly.GetType(ns + ".Generated.Services.CustomerService", true)!;
            Assert.Equal(fixedCondition, serviceType.GetMethod("MutationResult101Async", BindingFlags.NonPublic | BindingFlags.Instance) is not null);
            var service = Activator.CreateInstance(serviceType, session, mapper, new SnowflakeIdGenerator(866),
                Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>())!;
            var actor = new RuntimeActor(1, "离线写入回执", true, catalog.YzProjectId, "1");
            var type = assembly.GetType(ns + ".Generated.Controllers.CustomerPage101Controller", true)!;
            var controller = (ControllerBase)Activator.CreateInstance(type, service, new PageAuthorization(actor))!;
            using var services = new ServiceCollection().AddOptions().BuildServiceProvider();
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
            const long id = 9007199254740993L;
            using var create = JsonDocument.Parse("""{"name":"测试新增"}""");
            using var update = JsonDocument.Parse("""{"id":"9007199254740993","name":"测试修改"}""");
            Task Call(string method, object argument) => (Task)type.GetMethod(method)!
                .Invoke(controller, [argument, null, CancellationToken.None])!;

            foreach (var (method, argument) in new (string, object)[] { ("Add", create.RootElement), ("Update", update.RootElement), ("Copy", id) })
            {
                var call = Call(method, argument);
                await call;
                var response = JsonSerializer.SerializeToElement(call.GetType().GetProperty("Result")!.GetValue(call),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
                Assert.Equal(500, response.GetProperty("code").GetInt32());
                Assert.Equal("保存后记录读取失败", response.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
                Assert.Empty(response.GetProperty("map").EnumerateObject());
            }
            Assert.Equal(2, probe.Inserts);
            Assert.Equal(1, probe.Updates);
            Assert.Equal(3, transport.Rollbacks);
            Assert.Equal(0, transport.Commits);
            Assert.Equal(3, transport.Commands.Count);
            Assert.All(transport.Commands, read =>
            {
                Assert.EndsWith(" FOR SHARE", read.Sql);
                Assert.Contains("`yz_project_id`", read.Sql);
                Assert.Contains("`id`", read.Sql);
            });

            if (!fixedCondition)
            {
                // 同一回读缺失只在原 Web 写入口展示，Excel 继续返回行级执行错误。
                var requestType = assembly.GetType(ns + ".Generated.DTOs.CustomerPage101ImportRequest", true)!;
                var request = JsonSerializer.Deserialize("""{"requestJson":[{"名称":"测试导入"}]}""",
                    requestType, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                var failure = await Assert.ThrowsAsync<PageImportException>(() => (Task)serviceType.GetMethod("Import101Async")!
                    .Invoke(service, [request, actor, CancellationToken.None])!);
                Assert.False(failure.IsInputError);
                Assert.Equal("导入第1行执行失败。", failure.Message);
                Assert.IsType<RecordWriteRejectedException>(failure.InnerException);
            }

            var rolls = transport.Rollbacks;
            var unexpected = new IOException("离线回读失败");
            transport.OnRootRead = () => throw unexpected;
            Assert.Same(unexpected, await Assert.ThrowsAsync<IOException>(() => Call("Add", create.RootElement)));
            Assert.Equal(rolls + 1, transport.Rollbacks);
            Assert.Equal(0, transport.Commits);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    private sealed class PageAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        internal List<string> Operations { get; } = [];
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal("101", pageId);
            Operations.Add(operation);
        }
    }

    /// <summary>原修改、删除和复制的空记录统一走显式业务拒绝，读取故障继续送入内部错误边界。</summary>
    [Fact]
    public async Task Actual_generated_mutations_report_unavailable_record_as_a_business_failure()
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-record-write-errors");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        const string ns="Example.RecordWriteErrors";
        try
        {
            var catalog=GeneratorTests.Catalog();
            catalog.ConfigPages[0].IsDelete=1;
            catalog.ConfigPages[0].IsCopy=1;
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var probe=new OfflineOrm();
            using var session=new DatabaseSession(new(),probe.Orm,probe);
            var type=assembly.GetType(ns+".Generated.Services.CustomerService",true)!;
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.CustomerMapper",true)!,session);
            var service=Activator.CreateInstance(type,session,mapper,new SnowflakeIdGenerator(866),
                Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>())!;
            const long id=9007199254740993L;
            var actor=new RuntimeActor(1,"离线记录范围",true,catalog.YzProjectId,"1");
            var updateRequest=assembly.GetType(ns+".Generated.DTOs.CustomerPage101UpdateRequest",true)!;
            var update=JsonSerializer.Deserialize("""{"id":"9007199254740993","name":"测试修改"}""",updateRequest,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Task Call(string operation,object? argument)=>(Task)type.GetMethod(operation+"101Async")!
                .Invoke(service,[argument,null,actor,CancellationToken.None])!;

            foreach(var (operation,argument) in new (string,object?)[]{("Update",update),("Delete",id),("Copy",id)})
            {
                var failure=await Assert.ThrowsAsync<BusinessRuleException>(()=>Call(operation,argument));
                Assert.Equal("数据不存在或无权限",failure.Message);
            }
            Assert.Equal(3,probe.LockedReads);
            Assert.Equal(3,probe.Rollbacks);
            Assert.Equal(0,probe.Commits);
            Assert.Equal(0,probe.Inserts);

            var unexpected=new InvalidOperationException("离线读取内部故障");
            probe.ReadFailure=unexpected;
            Assert.Same(unexpected,await Assert.ThrowsAsync<InvalidOperationException>(()=>Call("Update",update)));
            Assert.Equal(4,probe.Rollbacks);
            Assert.Equal(0,probe.Commands);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>逻辑和物理删除零行都应回滚，包括业务层已开启的外层事务。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Actual_generated_delete_rolls_back_zero_rows_and_preserves_original_reply(bool softDelete)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-record-write-errors");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        const string ns = "Example.RecordDeleteReplies";
        const long id = 9007199254740993L;
        try
        {
            var catalog = GeneratorTests.Catalog();
            catalog.ConfigPages[0].IsDelete = 1;
            if (!softDelete) catalog.ConfigColumns.RemoveAll(column => column.ColumnName == "delete_no");
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var probe = new OfflineOrm { FoundRecord = true, AffectedRows = 0 };
            using var session = new DatabaseSession(new(), probe.Orm, probe);
            var mapper = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Mappers.CustomerMapper", true)!, session);
            var serviceType = assembly.GetType(ns + ".Generated.Services.CustomerService", true)!;
            var effects = new DeletionEffects(session, probe);
            var service = Activator.CreateInstance(serviceType, session, mapper, new SnowflakeIdGenerator(866),
                new IRecordMutationObserver[] { effects }, new IRecordMutationGuard[] { effects })!;
            var actor = new RuntimeActor(1, "离线删除", true, catalog.YzProjectId, "1");
            var authorization = new PageAuthorization(actor);
            var controllerType = assembly.GetType(ns + ".Generated.Controllers.CustomerPage101Controller", true)!;
            var controller = (ControllerBase)Activator.CreateInstance(controllerType, service, authorization)!;
            using var services = new ServiceCollection().AddOptions().BuildServiceProvider();
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
            using var request = JsonDocument.Parse("""{"id":"9007199254740993"}""");
            var deleteEndpoint = controllerType.GetMethod("Delete")!;
            Task<R<string>> DeletePageAsync() => (Task<R<string>>)deleteEndpoint
                .Invoke(controller, [request.RootElement, null, CancellationToken.None])!;

            var rejected = await DeletePageAsync();
            Assert.Equal(500, rejected.Code);
            Assert.Equal("删除失败", rejected.Msg);
            Assert.Null(rejected.Data);
            Assert.Empty(rejected.Map);
            Assert.Equal(new[] { "delete" }, authorization.Operations);
            Assert.Equal(1, probe.Rollbacks);
            Assert.Equal(0, probe.Commits);
            Assert.Equal(1, effects.RolledBackPreparations);
            Assert.Equal(0, effects.Notifications);
            Assert.Equal(softDelete ? 1 : 0, probe.Updates);
            Assert.Equal(softDelete ? 0 : 1, probe.Deletes);

            var innerReturnedFalse = false;
            var outerError = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InTransactionAsync(async () =>
            {
                var deleteService = (Task<bool>)serviceType.GetMethod("Delete101Async")!
                    .Invoke(service, [id, null, actor, CancellationToken.None])!;
                innerReturnedFalse = !await deleteService;
                return true;
            }));
            Assert.True(innerReturnedFalse);
            Assert.Contains("仅回滚", outerError.Message);
            Assert.Equal(2, probe.Rollbacks);
            Assert.Equal(0, probe.Commits);
            Assert.Equal(2, effects.RolledBackPreparations);
            Assert.Equal(0, effects.Notifications);

            probe.AffectedRows = 2;
            var invalidCount = await Assert.ThrowsAsync<InvalidOperationException>(DeletePageAsync);
            Assert.Contains("实际影响行数为 2", invalidCount.Message);
            probe.WriteFailure = new IOException("离线驱动故障");
            Assert.Same(probe.WriteFailure, await Assert.ThrowsAsync<IOException>(DeletePageAsync));
            Assert.Equal(4, probe.Rollbacks);
            Assert.Equal(0, probe.Commits);
            Assert.Equal(4, effects.RolledBackPreparations);
            Assert.Equal(0, effects.Notifications);

            probe.WriteFailure = null;
            probe.AffectedRows = 1;
            var deleted = await DeletePageAsync();
            Assert.Equal(200, deleted.Code);
            Assert.Equal("删除成功", deleted.Data);
            Assert.Equal(1, effects.Notifications);
            Assert.Equal(1, probe.Commits);
            Assert.Equal(4, probe.Rollbacks);
            Assert.Equal(4, effects.RolledBackPreparations);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>通过真实会话的事务回调观察删除准备和成功通知。</summary>
    private sealed class DeletionEffects(DatabaseSession session, OfflineOrm probe) : IRecordMutationObserver, IRecordMutationGuard
    {
        internal int Notifications, RolledBackPreparations;

        public Task BeforeMutationAsync(RecordMutationPreparation preparation, CancellationToken cancellationToken = default)
        {
            Assert.Equal(RecordMutationOperation.Delete, preparation.Operation);
            Assert.Same(session.CurrentTransaction, preparation.Transaction);
            session.AfterConfirmedRollback(() =>
            {
                RolledBackPreparations++;
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }

        public Task BeforeCommitAsync(RecordMutationContext context, CancellationToken cancellationToken = default)
        {
            Assert.Same(session.CurrentTransaction, context.Transaction);
            Assert.Equal(0, probe.Commits);
            Notifications++;
            return Task.CompletedTask;
        }
    }

    /// <summary>固定元数据不包含数据库、任意SQL或客户端可选择目标；长数字按原字符串协议解析。</summary>
    internal static MetadataCatalog Catalog()
    {
        var catalog = GeneratorTests.Catalog(); catalog.ConfigPages[0].IsImport = 1;
        foreach (var (id, name, label, type, kind, detail) in new[] { ("21", "amount", "金额", "decimal", "", ""), ("22", "quantity", "数量", "int32", "", ""), ("23", "sequence", "长编号", "int64", "", ""), ("24", "enabled", "启用", "bool", "CheckBox", ""), ("25", "business_date", "日期", "datetime", "date", ""), ("26", "attachments", "附件", "string", "FileLibrary", "{}"), ("27", "status", "状态", "int32", "ConstList", "启用|1,停用|0") })
        { catalog.ConfigColumns.Add(new() { Id = id, ConfigTableId = "1", ColumnName = name, Name = label, LogicalType = type, ControlKind = kind, ControlDetail = detail }); catalog.ConfigPageColumns.Add(new() { Id = "1" + id, ConfigPageId = "101", ConfigColumnId = id, IsEdit = 1, IsShow = 1 }); }
        catalog.ConfigTables.Add(new() { Id = "2", TableName = "category", Name = "类别" });
        catalog.ConfigColumns.AddRange([new() { Id = "31", ConfigTableId = "2", ColumnName = "id", LogicalType = "int64" }, new() { Id = "32", ConfigTableId = "2", ColumnName = "name", LogicalType = "string", Name = "类别名称" }, new() { Id = "33", ConfigTableId = "2", ColumnName = "yz_project_id", LogicalType = "int64" }, new() { Id = "34", ConfigTableId = "2", ColumnName = "delete_no", LogicalType = "datetime" }, new() { Id = "28", ConfigTableId = "1", ColumnName = "category_id", LogicalType = "int64", Name = "类别", ControlKind = "List", LinkConfigTableId = "2", ControlDetail = "{\"tableId\":\"2\"}" }]);
        catalog.ConfigPages.Add(new() { Id = "201", ConfigTableId = "2", WhereSql = "yz_project_id=@current_yz_project_id" });
        catalog.ConfigPageColumns.AddRange([new() { Id = "128", ConfigPageId = "101", ConfigColumnId = "28", IsEdit = 1 }, new() { Id = "232", ConfigPageId = "201", ConfigColumnId = "32", IsShow = 1 }]);
        return catalog;
    }

    /// <summary>只返回固定写入计数，不执行SQL；事务/命令计数明确区分模拟与真实数据库行为。</summary>
    private sealed class OfflineOrm(bool readInsertedDecimal = false) : IDatabaseProvider
    {
        // 导入名称精确查询使用真实方言格式，连接和执行仍由离线夹具拦截。
        private readonly MySqlDatabaseProvider? importDialect = readInsertedDecimal ? new() : null;
        private object? lastInsertedRow;
        internal int Inserts, Updates, Deletes, Commits, Rollbacks, Commands, Matches, LockedReads;
        internal int AffectedRows = 1;
        internal bool FoundRecord;
        internal Exception? ReadFailure, WriteFailure;
        internal Queue<int> InsertAffectedRows { get; } = new();
        internal Queue<int> QueuedMatchCounts { get; } = new();
        internal IFreeSql Orm => ProxyFor<IFreeSql>((method, _) => method.Name switch
        {
            "Insert" => Write(method.ReturnType, RecordMutationOperation.Create),
            "Update" => Write(method.ReturnType, RecordMutationOperation.Update),
            "Delete" => Write(method.ReturnType, RecordMutationOperation.Delete),
            "Select" => Select(method.ReturnType, method.GetGenericArguments()[0]),
            _ => throw new NotSupportedException("离线ORM未开放" + method.Name)
        });
        private object Select(Type type, Type entity)
        {
            object? query = null;
            var locking=false;
            var insertReadFilters = new List<Delegate>();
            query = ProxyFor(type, (method, arguments) =>
            {
                if (readInsertedDecimal && method.Name == "Where" &&
                    arguments?.OfType<LambdaExpression>().SingleOrDefault() is { } filter)
                    insertReadFilters.Add(filter.Compile());
                if(method.Name=="ForUpdate")locking=true;
                if(method.Name=="FirstAsync")
                {
                    if(locking)LockedReads++;
                    // 普通冗余页在插入后按实际主键回读 decimal，只执行生成查询的谓词和投影。
                    if (readInsertedDecimal && arguments?.OfType<LambdaExpression>().SingleOrDefault() is { } projection)
                    {
                        var projected = lastInsertedRow is { } inserted && inserted.GetType() == entity &&
                            insertReadFilters.Count > 0 && insertReadFilters.All(filter => filter.DynamicInvoke(inserted) is true)
                            ? projection.Compile().DynamicInvoke(inserted) : null;
                        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(projection.ReturnType).Invoke(null, [projected]);
                    }
                    if(ReadFailure is not null)throw ReadFailure;
                    var row = FoundRecord ? Activator.CreateInstance(entity) : null;
                    if (row is not null)
                    {
                        entity.GetProperty("Id")!.SetValue(row, 9007199254740993L);
                        entity.GetProperty("Name")!.SetValue(row, "原记录");
                        entity.GetProperty("YzProjectId")!.SetValue(row, 100L);
                    }
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(entity).Invoke(null,[row]);
                }
                if (method.Name == "ToListAsync")
                {
                    if (ReadFailure is not null) throw ReadFailure;
                    // 执行生成查询的投影，返回驱动入口约定的结果类型。
                    var projection = arguments?.OfType<LambdaExpression>().SingleOrDefault()?.Compile();
                    var listType = method.ReturnType.GenericTypeArguments.Single();
                    var list = (System.Collections.IList)Activator.CreateInstance(listType)!;
                    var matches = QueuedMatchCounts.TryDequeue(out var queued) ? queued : Matches;
                    for (var index = 0; index < matches; index++)
                    {
                        var row = Activator.CreateInstance(entity)!;
                        entity.GetProperty("Id")!.SetValue(row, (long)index + 1);
                        list.Add(projection is null ? row : projection.DynamicInvoke(row));
                    }
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(listType).Invoke(null, [list]);
                }
                return query;
            });
            return query;
        }
        private object Write(Type type, RecordMutationOperation operation)
        {
            object? command = null;
            object? inserted = null;
            command = ProxyFor(type, (method, arguments) =>
            {
                if (readInsertedDecimal && operation == RecordMutationOperation.Create && method.Name == "AppendData")
                    inserted = arguments!.Single();
                if (method.Name != "ExecuteAffrowsAsync") return command;
                switch (operation)
                {
                    case RecordMutationOperation.Create: Inserts++; break;
                    case RecordMutationOperation.Update: Updates++; break;
                    case RecordMutationOperation.Delete: Deletes++; break;
                }
                if (WriteFailure is not null) throw WriteFailure;
                var affected = operation == RecordMutationOperation.Create && InsertAffectedRows.TryDequeue(out var rows) ? rows : AffectedRows;
                if (readInsertedDecimal && operation == RecordMutationOperation.Create && affected == 1)
                    lastInsertedRow = inserted;
                return Task.FromResult(affected);
            });
            return command;
        }
        public string Name => importDialect?.Name ?? "offline";
        public DatabaseCapabilities Capabilities => new("offline", false, false); public void Validate(DatabaseOptions _) { }
        public IFreeSql CreateOrm(DatabaseOptions _) => throw new NotSupportedException(); public DbConnection CreateConnection(DatabaseOptions _) => new Connection(this);
        public string QuoteIdentifier(string identifier) => importDialect?.QuoteIdentifier(identifier) ?? throw new NotSupportedException();
        public string ParameterPlaceholder(string name) => importDialect?.ParameterPlaceholder(name) ?? throw new NotSupportedException();
        private static T ProxyFor<T>(Func<MethodInfo, object?[]?, object?> action) where T : class => (T)ProxyFor(typeof(T), action);
        private static object ProxyFor(Type type, Func<MethodInfo, object?[]?, object?> action) { var proxy = DispatchProxy.Create(type, typeof(CallProxy)); ((CallProxy)proxy).Action = action; return proxy; }
        private sealed class Connection(OfflineOrm owner) : DbConnection
        {
            private ConnectionState state; [System.Diagnostics.CodeAnalysis.AllowNull] public override string ConnectionString { get; set; } = ""; public override string Database => "offline"; public override string DataSource => "offline"; public override string ServerVersion => "offline"; public override ConnectionState State => state;
            public override void ChangeDatabase(string _) => throw new NotSupportedException(); public override void Open() => state = ConnectionState.Open; public override void Close() => state = ConnectionState.Closed;
            protected override DbTransaction BeginDbTransaction(IsolationLevel _) => new Transaction(this, owner);
            protected override DbCommand CreateDbCommand() { owner.Commands++; throw new InvalidOperationException("离线测试不允许数据库命令。"); }
        }
        private sealed class Transaction(Connection connection, OfflineOrm owner) : DbTransaction
        { public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted; protected override DbConnection DbConnection => connection; public override void Commit() => owner.Commits++; public override void Rollback() => owner.Rollbacks++; }
    }
    public class CallProxy : DispatchProxy { internal Func<MethodInfo, object?[]?, object?> Action = null!; protected override object? Invoke(MethodInfo? method, object?[]? args) => Action(method!, args); }
}
