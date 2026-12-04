using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class CustomPageImportTests
{
    /// <summary>原导入和复制按钮使用各自权限，复制保留原确认、提交和列表回执。</summary>
    [Fact]
    public async Task Original_transfer_buttons_use_separate_actions_and_copy_posts()
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigPages[0].IsCopy = 1;
        catalog.ConfigPages[0].IsImport = 1;
        var boundary = Path.Combine(Path.GetTempPath(), "mtb");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, directory, "Example.GuardContract");
            var list = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-list-101.vue"));
            var detail = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-detail-101.vue"));
            Assert.Contains("$yzp.hasPagePermission(page_sn, 'is_import')", list);
            Assert.Contains(",false,true,current);},", list);
            Assert.Contains("yzp.hasPagePermission(this.page_sn,'is_copy')", detail);
            Assert.Equal(1, detail.Split("copyEntity() {", StringSplitOptions.None).Length - 1);
            Assert.Contains("确定要复制吗？", detail);
            Assert.Contains("/admin/auto/customer/101", detail);
            Assert.Contains("+'/copy/'+", detail);
            Assert.Contains("method:deleting?'DELETE':'POST'", detail);
            Assert.Contains("this.emitDetailChange(operation)", detail);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>实际生成控制器把原工作簿内容交给手写处理，覆盖授权、批次提交与失败回滚。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Original_custom_import_runs_the_handwritten_business_in_one_transaction(int storageMode)
    {
        const string rootNamespace = "Example.GuardContract";
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigTables[0].IsRongyu = storageMode;
        foreach (var column in catalog.ConfigColumns.Where(column => column.LogicalType == "id"))
            column.LogicalType = "int64";
        catalog.ConfigTables.Add(new() { Id = "2", TableName = "mt_import_parent", IsRongyu = storageMode });
        catalog.ConfigColumns.Add(new() { Id = "21", ConfigTableId = "2", ColumnName = "id", LogicalType = "int64" });
        catalog.ConfigColumns.Add(new() { Id = "22", ConfigTableId = "2", ColumnName = "yz_project_id", LogicalType = "int64" });
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "mt_import_parent_id", LogicalType = "int64",
            LinkConfigTableId = "2"
        });
        var page = catalog.ConfigPages[0];
        page.IsImport = 1;
        page.IsNew = 0;
        page.WhereSql += " AND mt_import_parent_id=@parent_id";
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement("custom");
        catalog.ConfigPages.Add(new() { Id = "102", Name = "待接入", ConfigTableId = "1", WhereSql = "yz_project_id=@current_yz_project_id", IsImport = 1,
            Extra = new() { ["importMethod"] = JsonSerializer.SerializeToElement("custom") } });
        var boundary = Path.Combine(Path.GetTempPath(), "mci");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var output = Path.Combine(directory, "generated");
        try
        {
            var generator = new CSharpGenerator();
            generator.Generate(catalog, output, rootNamespace);
            var list = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("chooseImportFile(function(importData,writeBody)", list);
            Assert.Contains("data:writeBody ? writeBody(parentId) : {parentId,requestJson:importData}", list);
            Assert.Contains("yzp.importSuccessAction(res,that,current);}});},[],[],[],true,false,current);", list);
            var manual = Path.Combine(output, "Services/CustomerService.cs");
            await File.WriteAllTextAsync(manual, Handler);
            generator.Generate(catalog, output, rootNamespace);
            Assert.Equal(Handler, await File.ReadAllTextAsync(manual));
            var source = await File.ReadAllTextAsync(Path.Combine(output, "Services/CustomerService.g.cs"));
            Assert.DoesNotContain("ParseImport101Async", source);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var authorization = new ImportAuthorization(run.Actor);
            var service = run.Service([]);
            var controller = Activator.CreateInstance(assembly.GetType(rootNamespace + ".Generated.Controllers.CustomerPage101Controller", true)!, service, authorization)!;
            var method = controller.GetType().GetMethod("Import")!;
            var route = Assert.Single(method.GetCustomAttributes(typeof(HttpPostAttribute), false));
            Assert.Equal("importDatas101", ((HttpPostAttribute)route).Template);
            var request = run.Request(RecordMutationOperation.Import,
                """{"parentId":"1","requestJson":[{"自定义列":"内容","业务编号":9007199254740993,"测算金额":12345678901234567890.12345678,"回滚":false}]}""");
            Task<R<object?>> Invoke(object? payload) => (Task<R<object?>>)method.Invoke(controller, [payload, CancellationToken.None])!;

            authorization.CanImport = false;
            var denied = await Assert.ThrowsAsync<System.Reflection.TargetInvocationException>(async () => await Invoke(request));
            Assert.IsType<UnauthorizedAccessException>(denied.InnerException);
            Assert.Empty(run.Trace);
            authorization.CanImport = true;

            var missingParent = run.Request(RecordMutationOperation.Import, """{"requestJson":[{"自定义列":"内容","回滚":false}]}""");
            await Assert.ThrowsAnyAsync<ArgumentException>(() => Invoke(missingParent));
            Assert.DoesNotContain("write:Insert", run.Trace);
            run.Trace.Clear();

            var success = await Invoke(request);
            Assert.Equal(200, success.Code);
            Assert.Equal("内容/1", success.Data);
            Assert.Equal(run.Actor.AccountId, success.Map["actor"]);
            Assert.Equal(9007199254740993L, success.Map["order"]);
            Assert.Equal(12345678901234567890.12345678m, success.Map["amount"]);
            Assert.Contains("write:Insert", run.Trace);
            Assert.Contains("commit", run.Trace);
            Assert.DoesNotContain("rollback", run.Trace);

            run.Trace.Clear();
            var failure = await Invoke(run.Request(RecordMutationOperation.Import, """{"parentId":"1","requestJson":[{"自定义列":"内容","回滚":true}]}"""));
            Assert.Equal(422, failure.Code);
            Assert.Equal("业务不接收本批", failure.Msg);
            Assert.Equal(1, failure.Map["count"]);
            Assert.Contains("write:Insert", run.Trace);
            Assert.Contains("rollback", run.Trace);
            Assert.DoesNotContain("commit", run.Trace);

            run.Trace.Clear();
            var dto = assembly.GetType(rootNamespace + ".Generated.DTOs.CustomerPage102ImportRequest", true)!;
            var unconfigured = JsonSerializer.Deserialize("""{"requestJson":[]}""", dto, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var unavailable = await (Task<R<object?>>)service.GetType().GetMethod("Import102Async")!.Invoke(service, [unconfigured, run.Actor, CancellationToken.None])!;
            Assert.Equal(500, unavailable.Code);
            Assert.Contains("定制导入", unavailable.Msg);
            Assert.Empty(run.Trace);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    private sealed class ImportAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public bool CanImport { get; set; }
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation)
        {
            if (pageId != "101" || operation != "import" || !CanImport) throw new UnauthorizedAccessException();
        }
    }

    private const string Handler = """
using Example.GuardContract.Generated.DTOs;
using Example.GuardContract.Generated.Entities;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
namespace Example.GuardContract.Generated.Services;
public partial class CustomerService
{
    partial void ResolveCustomImport101(ref Func<CustomerPage101ImportRequest, RuntimeActor, CancellationToken, Task<R<object?>>>? handler)
        => handler = ImportCustomerAsync;

    private async Task<R<object?>> ImportCustomerAsync(CustomerPage101ImportRequest request, RuntimeActor actor, CancellationToken token)
    {
        var row = request.RequestJson[0];
        var value = row.GetProperty("自定义列").GetString();
        await mapper.InsertAsync(new Customer { Id = 123, Name = value, YzProjectId = long.Parse(actor.ProjectId),
            MtImportParentId = long.Parse(request.ParentId!) }, token);
        if (row.GetProperty("回滚").GetBoolean())
            return new(422, "业务不接收本批", null, new() { ["count"] = 1 });
        return new(200, null, value + "/" + request.ParentId, new()
        {
            ["actor"] = actor.AccountId,
            ["order"] = row.GetProperty("业务编号").GetInt64(),
            ["amount"] = row.GetProperty("测算金额").GetDecimal()
        });
    }
}
""";
}
