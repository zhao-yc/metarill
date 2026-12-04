using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>使用真实元数据反例，不能把任意可编译页面范围当作可传递的安全归属值。</summary>
public sealed class GeneratedMutationGuardScopeTests
{
    [Theory]
    [InlineData("password", "string")]
    [InlineData("db_password", "string")]
    [InlineData("pwd", "string")]
    [InlineData("token", "string")]
    [InlineData("name", "int64")]
    [InlineData("description", "string")]
    [InlineData("owner_id", "string")]
    [InlineData("access_token", "int64")]
    public async Task Unproven_or_sensitive_parent_scope_keeps_original_query_without_exposing_values(string column, string logicalType)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-guard-scope"); var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(Catalog(column, logicalType), directory, "Example.Scope");
            var source = await File.ReadAllTextAsync(Path.Combine(directory, "Services/CustomerService.g.cs"));
            var property = string.Concat(column.Split('_').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
            Assert.Contains("query = query.Where(entity => entity." + property + " == ", source);
            Assert.DoesNotContain("[\"" + column + "\"]", source.Split("MutationScopeValues(global::Example.Scope.Generated.Entities.Customer entity)")[1].Split("private static readonly")[0]);
            Assert.DoesNotContain(source.Split('\n'), line => line.Contains("mutationScopeValues[\"" + column + "\"]", StringComparison.Ordinal));
            Assert.Contains("parent1.ForUpdate().Limit(1).ToListAsync(entity => entity.Id, cancellationToken)", source);

        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    [Fact]
    public async Task Stable_parent_id_and_fixed_project_scope_keep_sql_and_compile_the_actual_generated_batch()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-guard-scope"); var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(Catalog("owner_id", "int64"), Path.Combine(directory, "generated"), "Example.Scope");
            var source = await File.ReadAllTextAsync(Path.Combine(directory, "generated/Services/CustomerService.g.cs"));
            Assert.Contains("query = query.Where(entity => entity.OwnerId == long.Parse(parentId, CultureInfo.InvariantCulture));", source);
            Assert.Contains("[\"owner_id\"] = entity.OwnerId", source);
            Assert.Contains("mutationScopeValues[\"owner_id\"] = long.Parse(parentId, CultureInfo.InvariantCulture)", source);
            Assert.Contains("[\"yz_project_id\"] = entity.YzProjectId", source);
            Assert.Contains("parent1.ForUpdate().Limit(1).ToListAsync(entity => entity.Id, cancellationToken)", source);
            var import = source.Split("public Task<string> Import101Async")[1].Split("var rowNumber")[0];
            Assert.Contains("mutationScopeValues[\"owner_id\"] = long.Parse(request.ParentId, CultureInfo.InvariantCulture)", import);
            Assert.True(import.IndexOf("PrepareMutationAsync", StringComparison.Ordinal) < import.IndexOf("ValidateParents101Async", StringComparison.Ordinal));
            await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    [Fact]
    public async Task Actual_generated_service_does_not_publish_password_parent_values_to_either_guard_phase()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-guard-scope"); var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(Catalog("pwd", "string"), Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly) { ParentId = "1" }; var guard = new ScopeGuard();
            await run.Invoke(run.Service([guard]), RecordMutationOperation.Create, run.Request(RecordMutationOperation.Create, "{\"name\":\"合法原页面\",\"pwd\":\"客户端秘密不传递\"}"));
            var preparation = Assert.Single(guard.Preparations); var validation = Assert.Single(guard.Validations);
            Assert.False(preparation.ScopeValues.ContainsKey("pwd")); Assert.False(validation.ScopeValues.ContainsKey("pwd"));
            Assert.False(validation.OriginalScopeValues.ContainsKey("pwd"));
            Assert.Equal(100L, preparation.ScopeValues["yz_project_id"]); Assert.Equal(100L, validation.ScopeValues["yz_project_id"]);
            Assert.Contains("pwd", validation.SubmittedFields); // 只传提交键名，不传其值。
            Assert.Contains("write:Insert", run.Trace); Assert.Equal("commit", run.Trace[^1]);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>标准新增、修改、复制和两种导入在手写规则后仍须保留请求指定的物理父级。</summary>
    [Theory]
    [InlineData("int64", "OnlyNew")]
    [InlineData("string", "OverWriteByFirstColumn")]
    public async Task Ordinary_child_writes_recheck_fixed_parent_after_handwritten_rules(string parentType, string importMode)
    {
        const long parentId = 9007199254740993L;
        const string parent = "9007199254740993";
        var catalog = Catalog("owner_id", parentType);
        var page = catalog.ConfigPages.Single();
        page.IsNew = 1;
        page.IsSave = 1;
        page.IsCopy = 1;
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement(importMode);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-ordinary-parent-write");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            await File.WriteAllTextAsync(Path.Combine(directory, "generated", "Services", "ParentRuleProbe.cs"), $$"""
                using Metarill.Core.Security;
                using Example.GuardContract.Generated.Entities;
                namespace Example.GuardContract.Generated.Services;
                public partial class CustomerService
                {
                    /// <summary>模拟手写规则修改已确定的子页父外键。</summary>
                    partial void BeforeSave(Customer entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
                    {
                        if (entity.Remark != "改父") return;
                        entity.OwnerId = {{(parentType == "string" ? "\"9007199254740994\"" : "9007199254740994L")}};
                        submittedFields.Add("owner_id");
                    }
                }
                """);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            foreach (var operation in new [] {
                RecordMutationOperation.Create, RecordMutationOperation.Update,
                RecordMutationOperation.Copy, RecordMutationOperation.Import })
            {
                using var run = new GeneratedMutationGuardRun(assembly) { ParentId = parent, FilterSeededLists = true };
                var service = run.Service([]);
                object owner = parentType == "string" ? parent : parentId;
                var changeCopy = false;
                run.SeedRow = row =>
                {
                    var type = row.GetType();
                    if (type.Name != "Customer") return;
                    type.GetProperty("Id")!.SetValue(row, 1L);
                    type.GetProperty("YzProjectId")!.SetValue(row, 100L);
                    type.GetProperty("OwnerId")!.SetValue(row, owner);
                    type.GetProperty("Name")!.SetValue(row, "原名称");
                    if (changeCopy) type.GetProperty("Remark")!.SetValue(row, "改父");
                };
                var request = Request("正常");
                await run.Invoke(service, operation, request);
                var written = run.LastWrittenEntity;
                Assert.NotNull(written);
                Assert.Equal(owner, written.GetType().GetProperty("OwnerId")!.GetValue(written));
                Assert.Equal("commit", run.Trace[^1]);
                var writes = run.Trace.Count(entry => entry.StartsWith("write:", StringComparison.Ordinal));

                changeCopy = operation == RecordMutationOperation.Copy;
                var denied = await Record.ExceptionAsync(() => run.Invoke(service, operation, Request("改父")));
                var failure = operation == RecordMutationOperation.Import
                    ? Assert.IsType<PageImportException>(denied).InnerException
                    : denied;
                Assert.Equal("不能修改页面归属字段。", Assert.IsType<InvalidOperationException>(failure).Message);
                Assert.Equal(writes, run.Trace.Count(entry => entry.StartsWith("write:", StringComparison.Ordinal)));
                Assert.Equal("rollback", run.Trace[^1]);

                object? Request(string remark) => run.Request(operation, operation == RecordMutationOperation.Import
                    ? JsonSerializer.Serialize(new { parentId = parent, requestJson = new[] {
                        new Dictionary<string, string> { ["名称"] = "原名称", ["备注"] = remark } } })
                    : JsonSerializer.Serialize(new { id = "1", name = "原名称", remark }));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>生成写入按页面实际声明的项目归属复核，普通全局页仍允许其原有的全局写入。</summary>
    [Theory]
    [InlineData(false, true, "OnlyNew")]
    [InlineData(true, true, "OverWriteByFirstColumn")]
    [InlineData(true, false, "OnlyNew")]
    public async Task Generated_writes_keep_the_projects_actual_page_scope(bool global, bool scoped, string importMode)
    {
        var catalog = GeneratorTests.Catalog();
        foreach (var column in catalog.ConfigColumns.Where(column => column.LogicalType == "id"))
            column.LogicalType = "int64";
        if (global)
            catalog.ConfigTables.Single().Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        var page = catalog.ConfigPages.Single();
        if (!scoped) page.WhereSql = "";
        page.IsNew = 1;
        page.IsSave = 1;
        page.IsCopy = 1;
        page.IsDelete = 1;
        page.IsImport = 1;
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement(importMode);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-project-write-scope");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, "Example.GuardContract");
            await File.WriteAllTextAsync(Path.Combine(generated, "Services", "ProjectWriteScopeProbe.cs"), """
                using Metarill.Core.Security;
                using Example.GuardContract.Generated.Entities;
                namespace Example.GuardContract.Generated.Services;
                public partial class CustomerService
                {
                    /// <summary>模拟手写保存规则改写记录的项目归属。</summary>
                    partial void BeforeSave(Customer entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
                    {
                        if (entity.Remark != "改项目") return;
                        entity.YzProjectId = 101L;
                        submittedFields.Add("yz_project_id");
                    }

                    /// <summary>模拟删除回调使用了与原记录不同的项目。</summary>
                    partial void BeforeDelete(Customer entity, RuntimeActor actor)
                    {
                        if (entity.Remark == "改项目") entity.YzProjectId = 101L;
                    }
                }
                """);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            foreach (var operation in new [] {
                RecordMutationOperation.Create, RecordMutationOperation.Update, RecordMutationOperation.Copy,
                RecordMutationOperation.Delete, RecordMutationOperation.Import })
            {
                using var run = new GeneratedMutationGuardRun(assembly) { FilterSeededLists = true };
                var service = run.Service([]);
                var changeSeed = false;
                run.SeedRow = row =>
                {
                    var type = row.GetType();
                    type.GetProperty("Id")!.SetValue(row, 1L);
                    type.GetProperty("YzProjectId")!.SetValue(row, 100L);
                    type.GetProperty("Name")!.SetValue(row, "原名称");
                    if (changeSeed) type.GetProperty("Remark")!.SetValue(row, "改项目");
                };
                await run.Invoke(service, operation, Request("正常"));
                Assert.Equal("commit", run.Trace[^1]);
                var writes = run.Trace.Count(entry => entry.StartsWith("write:", StringComparison.Ordinal));

                changeSeed = operation is RecordMutationOperation.Copy or RecordMutationOperation.Delete;
                var failure = await Record.ExceptionAsync(() => run.Invoke(service, operation, Request("改项目")));
                if (scoped)
                {
                    if (operation == RecordMutationOperation.Import)
                        failure = Assert.IsType<PageImportException>(failure).InnerException;
                    Assert.Equal("不能修改来源记录项目归属。", Assert.IsType<InvalidOperationException>(failure).Message);
                    Assert.Equal(writes, run.Trace.Count(entry => entry.StartsWith("write:", StringComparison.Ordinal)));
                    Assert.Equal("rollback", run.Trace[^1]);
                }
                else
                {
                    Assert.Null(failure);
                    Assert.Equal(writes + 1, run.Trace.Count(entry => entry.StartsWith("write:", StringComparison.Ordinal)));
                    Assert.Equal("commit", run.Trace[^1]);
                }

                object? Request(string remark) => run.Request(operation, operation == RecordMutationOperation.Import
                    ? JsonSerializer.Serialize(new { requestJson = new[] {
                        new Dictionary<string, string> { ["名称"] = "原名称", ["备注"] = remark } } })
                    : JsonSerializer.Serialize(new { id = "1", name = "原名称", remark }));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>软删和物理删除都在文件准备及通知前保留锁定记录的父级和账号范围。</summary>
    [Theory]
    [InlineData(true, "string")]
    [InlineData(false, "int64")]
    public async Task Delete_keeps_the_page_parent_and_account_before_file_notifications(bool softDelete, string parentType)
    {
        const long storeId = 9007199254740995L;
        const string parent = "9007199254740993";
        var catalog = Catalog("owner_id", parentType);
        if (!softDelete) catalog.ConfigColumns.RemoveAll(column => column.ColumnName == "delete_no");
        catalog.ConfigColumns.AddRange([
            new() { Id = "9001", ConfigTableId = "1", ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "9002", ConfigTableId = "1", ColumnName = "attachments", Name = "附件",
                LogicalType = "string", ColumnLength = "max", ControlKind = "FileLibrary",
                ControlDetail = """{"accessMode":"PROTECTED","maxCount":3}""" }
        ]);
        catalog.ConfigPageColumns.Add(new() { Id = "1019002", ConfigPageId = "101", ConfigColumnId = "9002", IsShow = 1, IsEdit = 1 });
        var page = catalog.ConfigPages.Single();
        page.IsDelete = 1;
        page.WhereSql += " AND store_id=@current_store_id";
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-delete-page-scope");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, "Example.GuardContract");
            await File.WriteAllTextAsync(Path.Combine(generated, "Services", "DeleteScopeProbe.cs"), $$"""
                using Metarill.Core.Security;
                using Example.GuardContract.Generated.Entities;
                namespace Example.GuardContract.Generated.Services;
                public partial class CustomerService
                {
                    /// <summary>模拟删除规则改写当前行的受管归属。</summary>
                    partial void BeforeDelete(Customer entity, RuntimeActor actor)
                    {
                        if (entity.Remark == "改父")
                            entity.OwnerId = {{(parentType == "string" ? "\"9007199254740994\"" : "9007199254740994L")}};
                        if (entity.Remark == "改门店") entity.StoreId = 9007199254740996L;
                    }
                }
                """);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly) { ParentId = parent };
            run.Actor = run.Actor with { StoreId = storeId };
            var guard = new ScopeGuard();
            var observer = new DeleteScopeObserver(run);
            var service = run.Service([guard], [observer]);
            object owner = parentType == "string" ? parent : 9007199254740993L;
            var hint = "正常";
            run.SeedRow = row =>
            {
                var type = row.GetType();
                type.GetProperty("OwnerId")!.SetValue(row, owner);
                type.GetProperty("StoreId")!.SetValue(row, storeId);
                type.GetProperty("Remark")!.SetValue(row, hint);
            };
            Task<object?> Delete() => run.Invoke(service, RecordMutationOperation.Delete, null);

            Assert.Equal(true, await Delete());
            var notification = Assert.Single(observer.Committing);
            Assert.Equal(owner, notification.SubmittedFields["owner_id"]);
            Assert.Equal(storeId, notification.SubmittedFields["store_id"]);
            Assert.Equal("commit", run.Trace[^1]);
            var rejected = new List<Exception?>();
            foreach (var mutation in new[] { "改父", "改门店" })
            {
                hint = mutation;
                rejected.Add(await Record.ExceptionAsync(Delete));
            }
            Assert.Collection(rejected,
                failure => Assert.Equal("不能修改页面归属字段。", Assert.IsType<InvalidOperationException>(failure).Message),
                failure => Assert.Equal("记录不属于当前账号的数据范围。", Assert.IsType<UnauthorizedAccessException>(failure).Message));
            Assert.Single(guard.Validations);
            Assert.Single(observer.Committing);
            Assert.Equal(softDelete ? 0 : 1, observer.Preparing.Count);
            Assert.Equal(softDelete ? "write:Update" : "write:Delete",
                Assert.Single(run.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal)));
            Assert.Equal(2, run.Trace.Count(entry => entry == "rollback"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>区分物理删除前的文件准备与软删、物理删除共用的事务内通知。</summary>
    private sealed class DeleteScopeObserver(GeneratedMutationGuardRun run) : IRecordMutationObserver
    {
        internal List<RecordMutationContext> Preparing { get; } = [];
        internal List<RecordMutationContext> Committing { get; } = [];

        public Task BeforePhysicalDeleteAsync(RecordMutationContext context, CancellationToken cancellationToken = default)
        {
            Assert.Same(run.Session.CurrentTransaction, context.Transaction);
            Assert.True(context.IsDelete);
            Preparing.Add(context);
            return Task.CompletedTask;
        }

        public Task BeforeCommitAsync(RecordMutationContext context, CancellationToken cancellationToken = default)
        {
            Assert.Same(run.Session.CurrentTransaction, context.Transaction);
            Assert.True(context.IsDelete);
            Committing.Add(context);
            return Task.CompletedTask;
        }
    }

    /// <summary>只捕获真实生成服务传递的上下文，不替代任何权限决定。</summary>
    private sealed class ScopeGuard : IRecordMutationGuard
    {
        public List<RecordMutationPreparation> Preparations { get; } = []; public List<RecordMutationValidation> Validations { get; } = [];
        public Task BeforeMutationAsync(RecordMutationPreparation preparation, CancellationToken token = default) { Preparations.Add(preparation); return Task.CompletedTask; }
        public Task BeforeWriteAsync(RecordMutationValidation validation, CancellationToken token = default) { Validations.Add(validation); return Task.CompletedTask; }
    }

    /// <summary>显式合法外键和已发布父表使旧parent编译真实可达，反例不是缺少父定义造成的假失败。</summary>
    internal static MetadataCatalog Catalog(string columnName, string logicalType)
    {
        var catalog = GeneratorTests.Catalog();
        foreach (var column in catalog.ConfigColumns.Where(column => column.LogicalType == "id")) column.LogicalType = "int64";
        catalog.ConfigTables.Add(new() { Id = "2", TableName = "owner" });
        catalog.ConfigColumns.Add(new() { Id = "21", ConfigTableId = "2", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 });
        catalog.ConfigColumns.Add(new() { Id = "22", ConfigTableId = "2", ColumnName = "yz_project_id", LogicalType = "int64" });
        var scope = catalog.ConfigColumns.SingleOrDefault(column => column.ColumnName == columnName && column.ConfigTableId == "1");
        if (scope is null)
        {
            scope = new() { Id = "16", ConfigTableId = "1", ColumnName = columnName, LogicalType = logicalType };
            catalog.ConfigColumns.Add(scope);
            catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = "101", ConfigColumnId = "16", IsEdit = 1, IsShow = 1 });
        }
        scope.LogicalType = logicalType; scope.LinkConfigTableId = "2";
        catalog.ConfigPages.Single().IsImport = 1;
        catalog.ConfigPages.Single().WhereSql += " AND " + columnName + "=@parent_id";
        return catalog;
    }
}
