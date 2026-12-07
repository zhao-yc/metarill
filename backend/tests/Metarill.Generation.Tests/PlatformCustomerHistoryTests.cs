using System.Reflection;
using System.Text.Json;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
using Metarill.Data;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class PlatformCustomerHistoryTests
{
    private const string Customer = "2071000000000001005";
    private const string Payments = "2116392805189423104";
    private const string Scope = "Fixture.PlatformCustomer";

    /// <summary>编译实际生成程序集，核对原路径、项目和真实父范围；底层连接工厂禁止实库连接。</summary>
    [Fact]
    public async Task Published_customer_and_payments_share_the_legacy_routes_and_bound_scope()
    {
        // 回款现已通过原页面关联客户、合同及银行流水。编译完整目录，保留关系及传播计划。
        var catalog = FixedConfigurationAdminNameTests.Catalog();

        var root = Path.Combine(Path.GetTempPath(), "metarill-platform-customer-history");
        var directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), Scope);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var orm = new FreeSqlBuilder().UseConnectionFactory(DataType.MySql,
                () => throw new InvalidOperationException("离线试验禁止连接 MySQL。")).UseAutoSyncStructure(false).Build();
            using var session = new DatabaseSession(new()
                { Provider = "mysql", ExpectedDatabase = "offline", ConnectionString = "Server=offline;Database=offline;User ID=unused" }, orm);
            var authorization = new FixtureAuthorization(new RuntimeActor(1, "离线客户账目", false, catalog.YzProjectId, "1"));
            var services = new ServiceCollection();
            services.AddSingleton(session);
            services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(952));
            services.AddSingleton<IRuntimeAuthorization>(authorization);
            var registration = assembly.GetType(Scope + ".Generated.GeneratedRegistration", true)!;
            registration.GetMethod("AddGeneratedServices")!.Invoke(null, [services, null]);
            using var provider = services.BuildServiceProvider();
            var customer = assembly.GetType(Scope + ".Generated.Controllers.ProjectCustomerPage" + Customer + "Controller", true)!;
            var payment = assembly.GetType(Scope + ".Generated.Controllers.ProjectPaymentRecordPage" + Payments + "Controller", true)!;
            Assert.Contains("project_customer/" + Customer, Route(customer));
            Assert.Contains("project_payment_record/" + Payments, Route(payment));
            Assert.Contains(customer.GetMethods(), method => Http(method) == "add");
            Assert.Contains(customer.GetMethods(), method => Http(method) == "update");
            Assert.Contains(customer.GetMethods(), method => method.Name == "Delete" &&
                method.CustomAttributes.Any(attribute => attribute.AttributeType.Name == "HttpDeleteAttribute"));
            var paymentActions = payment.GetMethods().Select(Http).OfType<string>().ToArray();
            Assert.Equal(new[] { "count", "detail/{id}", "page" }, paymentActions
                .Where(path => !path.StartsWith("findNameId", StringComparison.Ordinal)).Order());
            Assert.DoesNotContain(payment.GetMethods(), method => method.CustomAttributes.Any(attribute =>
                attribute.AttributeType.Name is "HttpDeleteAttribute" or "HttpPutAttribute" or "HttpPatchAttribute"));

            var serviceType = assembly.GetType(Scope + ".Generated.Services.ProjectPaymentRecordService", true)!;
            var service = provider.GetRequiredService(serviceType);
            var scope = serviceType.GetMethod("Scope" + Payments, BindingFlags.NonPublic | BindingFlags.Instance)!;
            const string id = "9007199254740993";
            var query = scope.Invoke(service, [authorization.Actor, id])!;
            var sql = Assert.IsType<string>(query.GetType().GetMethod("ToSql", [typeof(string)])!.Invoke(query, ["*"]));
            Assert.Contains("EXISTS", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("`project_customer`", sql);
            Assert.Contains("`project_customer_id`", sql);
            Assert.Contains("`delete_no`", sql);
            Assert.Contains(" = ", sql);
            var invalid = Assert.Throws<TargetInvocationException>(() => scope.Invoke(service, [authorization.Actor, "09007199254740993"]));
            Assert.IsType<ArgumentException>(invalid.InnerException);
            var foreignProject = authorization.Actor with { ProjectId = "999" };
            var denied = Assert.Throws<TargetInvocationException>(() => scope.Invoke(service, [foreignProject, id]));
            Assert.IsType<UnauthorizedAccessException>(denied.InnerException);

            // 项目、合同和银行账户的原子页各自验证真实父表及文本外键。
            foreach (var (name, page, parent, foreign) in new[]
            {
                ("ProjectContract", "2071000000000001001", "yz_project", "yz_project_id"),
                ("ProjectPaymentPlan", "2071000000000001002", "project_contract", "project_contract_id"),
                ("BankTransaction", "2096806070709260288", "bank_account", "bank_account_id"),
                ("ProjectPaymentRecord", "2097212944302608384", "bank_transaction", "bank_transaction_id"),
                ("ProjectMonitorRecord", "2060723920222425088", "project_monitor_target", "project_monitor_target_id")
            })
            {
                var childType = assembly.GetType($"{Scope}.Generated.Services.{name}Service", true)!;
                var child = provider.GetRequiredService(childType);
                var childScope = childType.GetMethod("Scope" + page, BindingFlags.NonPublic | BindingFlags.Instance)!;
                var childQuery = childScope.Invoke(child, [authorization.Actor, id])!;
                var childSql = Assert.IsType<string>(childQuery.GetType().GetMethod("ToSql", [typeof(string)])!.Invoke(childQuery, ["*"]));
                Assert.Contains("EXISTS", childSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"`{parent}`", childSql);
                Assert.Contains($"`{foreign}`", childSql);
                Assert.Contains("`delete_no`", childSql);
            }

            var source = await File.ReadAllTextAsync(Path.Combine(directory, "generated", "Services", "ProjectPaymentRecordService.g.cs"));
            var list = source[source.IndexOf("Page" + Payments + "Async", StringComparison.Ordinal)..
                source.IndexOf("Count" + Payments + "Async", StringComparison.Ordinal)];
            Assert.DoesNotContain("PaymentVoucher = entity.PaymentVoucher", list);
            Assert.Contains("ProjectContractName = entity.ProjectContractName", list);
            Assert.Contains("BankTransactionTransactionNo = entity.BankTransactionTransactionNo", list);
            Assert.Contains("PaymentVoucher = entity.PaymentVoucher", source);
            Assert.Contains("SumAsync(entity=>entity.PaymentAmount", source);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, root); }
    }

    private static string Route(Type type) =>
        type.CustomAttributes.Single(attribute => attribute.AttributeType.Name == "RouteAttribute").ConstructorArguments[0].Value as string ?? "";

    private static string? Http(MethodInfo method) => method.CustomAttributes.SingleOrDefault(attribute =>
        attribute.AttributeType.Name is "HttpGetAttribute" or "HttpPostAttribute")?.ConstructorArguments[0].Value as string;

    private sealed class FixtureAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        internal RuntimeActor Actor => actor;
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation) => throw new UnauthorizedAccessException();
    }
}
