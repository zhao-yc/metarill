using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>从实际生成 Controller 验证详情钩子的读取范围和输出，数据库传输使用现有离线替身。</summary>
public sealed class BeforePageReturnHookTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Original_detail_hook_projects_authorized_data_without_persisting_it(int storage)
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigTables[0].IsRongyu = storage;
        var page = Assert.Single(catalog.ConfigPages);
        page.Extra["isBeforeGet"] = JsonSerializer.SerializeToElement(1);
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "13");
        catalog.ConfigColumns.Add(new() { Id = "16", ConfigTableId = "1", ColumnName = "status", LogicalType = "int32",
            ControlKind = "ConstDownList", ControlDetail = "待处理|1,已处理|2" });
        catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = "101", ConfigColumnId = "16" });
        if (storage == 0)
        {
            // 非冗余表有实际派生字段，确保经过固定 SQL 路径。
            catalog.ConfigColumns.Single(column => column.ColumnName == "id").LogicalType = "int64";
            catalog.ConfigColumns.Single(column => column.ColumnName == "yz_project_id").LogicalType = "int64";
            catalog.ConfigTables.Add(new() { Id = "2", TableName = "department" });
            catalog.ConfigColumns.AddRange([
                new() { Id = "21", ConfigTableId = "2", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                new() { Id = "22", ConfigTableId = "2", ColumnName = "name", LogicalType = "string" },
                new() { Id = "23", ConfigTableId = "2", ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "17", ConfigTableId = "1", ColumnName = "department_id", LogicalType = "int64",
                    ControlKind = "List", LinkConfigTableId = "2", ControlDetail = """{"tableId":"2","table":"department","nameField":"name"}""" },
                new() { Id = "18", ConfigTableId = "1", ColumnName = "department_name", LogicalType = "string",
                    Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("department.name") } }
            ]);
            catalog.ConfigPages.Add(new() { Id = "202", ConfigTableId = "2" });
            catalog.ConfigPageColumns.Add(new() { Id = "222", ConfigPageId = "202", ConfigColumnId = "22" });
            catalog.ConfigPageColumns.Add(new() { Id = "118", ConfigPageId = "101", ConfigColumnId = "18" });
        }
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-page-return-hook");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var output = Path.Combine(directory, "generated");
        try
        {
            var generator = new CSharpGenerator();
            generator.Generate(catalog, output, "Example.PageReturnHook");
            var servicePath = Path.Combine(output, "Services", "CustomerService.g.cs");
            var source = await File.ReadAllTextAsync(servicePath);
            Assert.Contains("BeforePageReturn101(", source);
            if (storage == 0) Assert.Contains("if (!currentRead && rows.Count > 0)", source);
            var manual = Path.Combine(output, "Services", "CustomerService.DetailExtension.cs");
            await File.WriteAllTextAsync(manual, """
using Metarill.Core.Security;
using Example.PageReturnHook.Generated.Entities;
namespace Example.PageReturnHook.Generated.Services;
public partial class CustomerService
{
    partial void BeforePageReturn(string pageId, RuntimeActor actor, string? parentId, Customer entity)
    {
        if (parentId == "reject") entity.Id = 1000;
        entity.Name = pageId + ":" + actor.AccountId + ":" + parentId + ":" + entity.Name;
        entity.Status = 2;
        entity.Remark = "隐藏字段不进入响应";
    }
}
""");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var entityType = assembly.GetType("Example.PageReturnHook.Generated.Entities.Customer", true)!;
            var entity = Activator.CreateInstance(entityType)!;
            entityType.GetProperty("Id")!.SetValue(entity, 7L);
            entityType.GetProperty("Name")!.SetValue(entity, "原名称");
            entityType.GetProperty("Status")!.SetValue(entity, 1);
            entityType.GetProperty("YzProjectId")!.SetValue(entity, 100L);
            using var orm = new StatisticsMemoryProvider { Rows = [entity] };
            var ado = new TrustedSecurityMemoryProvider { Name = "mysql", QueryRows = DetailRows };
            using var session = new DatabaseSession(new DatabaseOptions { Provider = "mysql", ExpectedDatabase = "offline" },
                null, storage == 0 ? ado : orm);
            var mapperType = assembly.GetType("Example.PageReturnHook.Generated.Mappers.CustomerMapper", true)!;
            var serviceType = assembly.GetType("Example.PageReturnHook.Generated.Services.CustomerService", true)!;
            var service = Activator.CreateInstance(serviceType, session, Activator.CreateInstance(mapperType, session), null,
                Array.Empty<IRecordMutationObserver>(), null)!;
            var controllerType = assembly.GetTypes().Single(type => type.Name.EndsWith("101Controller", StringComparison.Ordinal));
            var authorization = new DetailAuthorization();
            var controller = Activator.CreateInstance(controllerType, service, authorization)!;
            var detail = controllerType.GetMethod("Detail")!;

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Read(7, "context"));
            Assert.Empty(orm.Calls);
            Assert.Empty(ado.Commands);
            authorization.Allow = true;
            Assert.Equal(500, (await Read(9, "context")).GetProperty("code").GetInt32());
            var result = await Read(7, "context");
            var data = result.GetProperty("data");
            Assert.Equal(200, result.GetProperty("code").GetInt32());
            Assert.Equal(7, data.GetProperty("id").GetInt64());
            Assert.Equal("101:19:context:原名称", data.GetProperty("name").GetString());
            Assert.Equal(2, data.GetProperty("status").GetInt32());
            Assert.Equal("已处理", data.GetProperty("statusShow").GetString());
            if (storage == 0) Assert.Equal("原部门", data.GetProperty("departmentName").GetString());
            Assert.False(data.TryGetProperty("remark", out _));
            Assert.Contains("范围", (await Assert.ThrowsAsync<InvalidOperationException>(() => Read(7, "reject"))).Message);
            Assert.Equal("原名称", entityType.GetProperty("Name")!.GetValue(entity));
            Assert.Equal(1, entityType.GetProperty("Status")!.GetValue(entity));
            Assert.Empty(ado.WriteTransactions);

            page.Extra.Remove("isBeforeGet");
            var original = await File.ReadAllTextAsync(manual);
            generator.Generate(catalog, output, "Example.PageReturnHook");
            Assert.Equal(original, await File.ReadAllTextAsync(manual));
            source = await File.ReadAllTextAsync(servicePath);
            Assert.Contains("partial void BeforePageReturn(", source);
            Assert.DoesNotContain("BeforePageReturn101(", source);

            /// <summary>调用实际生成的原详情方法，保留统一响应。</summary>
            async Task<JsonElement> Read(long id, string parentId)
            {
                var task = (Task)detail.Invoke(controller, [id, parentId, CancellationToken.None])!;
                await task;
                return JsonSerializer.SerializeToElement(task.GetType().GetProperty("Result")!.GetValue(task),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>核对实际固定 SQL 的窄投影、行项目和主键参数，按请求返回同一条合成记录。</summary>
    private static DataTable DetailRows(string sql, DbParameterCollection parameters)
    {
        Assert.StartsWith("SELECT ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(" AS `id`", sql);
        Assert.Contains(" AS `status`", sql);
        Assert.Contains(" AS `department_name`", sql);
        Assert.DoesNotContain(" AS `remark`", sql);
        var values = parameters.Cast<DbParameter>().Select(item => Convert.ToString(item.Value, CultureInfo.InvariantCulture)).ToArray();
        Assert.Contains("100", values);
        var rows = new DataTable();
        rows.Columns.Add("id", typeof(long));
        rows.Columns.Add("name", typeof(string));
        rows.Columns.Add("status", typeof(int));
        rows.Columns.Add("department_name", typeof(string));
        if (values.Contains("7", StringComparer.Ordinal)) rows.Rows.Add(7L, "原名称", 1, "原部门");
        else Assert.Contains("9", values);
        return rows;
    }

    private sealed class DetailAuthorization : IRuntimeAuthorization
    {
        internal bool Allow { get; set; }
        public RuntimeActor RequireActor() => new(19, "普通账号", false, "100", "3");

        /// <summary>先核对授权，再允许实际执行生成详情的读路径。</summary>
        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal(("101", "detail"), (pageId, operation));
            if (!Allow) throw new UnauthorizedAccessException();
        }
    }
}
