using System.Reflection;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class PlatformLedgerGenerationTests
{
    private const string Platform = "1608097412978577409";
    private const string Namespace = "Fixture.PlatformLedger";

    [Fact]
    public async Task WritableLedgerServicesCompileWithNarrowTypedDerivedFields()
    {
        var catalog = new MetadataCatalog { YzProjectId = Platform };
        AddTable(catalog, "2071000000000000004", "project_payment_record", "2064229779845943298", [
            ("bank_transaction_id", "string"), ("payment_amount", "decimal"), ("bank_transaction_transaction_no", "string")]);
        AddTable(catalog, "2096805771093348352", "bank_transaction", "2096805771277705217", [
            ("bank_account_id", "string"), ("transaction_time", "datetime"), ("debit_amount", "decimal"), ("credit_amount", "decimal"),
            ("balance", "decimal"), ("direction", "int32"), ("bank_account_name", "string"), ("import_fingerprint", "string"),
            ("source_file", "string"), ("source_sheet", "string"), ("source_row", "int32"), ("transaction_order", "int32")]);
        AddTable(catalog, "2096805747525554176", "bank_account", "2096805747772825601", [
            ("name", "string"), ("bank_name", "string"), ("account_no", "string"), ("currency", "string"),
            ("latest_balance", "decimal"), ("latest_transaction_time", "datetime")]);
        AddTable(catalog, "300", "other_record", "301", [("bank_transaction_id", "string")]);

        var root = Path.Combine(Path.GetTempPath(), "metarill-platform-ledger-generation");
        var directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, Namespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            AssertDerived(assembly, "ProjectPaymentRecord", "bank_transaction_id", "BankTransactionId", "9007199254740993");
            AssertDerived(assembly, "BankTransaction", "direction", "Direction", 1);
            AssertDerived(assembly, "BankAccount", "latest_balance", "LatestBalance", 75.25m);
            Assert.Null(assembly.GetType(Namespace + ".Generated.Services.OtherRecordService", true)!.GetMethod("SetLedgerValue", BindingFlags.Static | BindingFlags.NonPublic));

            var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services", "ProjectPaymentRecordService.g.cs"));
            Assert.Contains("SetDerivedValue = (name, value) => SetLedgerValue(entity, submitted, name, value)", service);
            Assert.Contains("[\"payment_amount\"] = entity.PaymentAmount", service);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, root); }
    }

    /// <summary>验证真实生成程序集的明确写列集合能记录派生值，又拒绝任意列。</summary>
    private static void AssertDerived(Assembly assembly, string entityName, string column, string property, object value)
    {
        var entity = Activator.CreateInstance(assembly.GetType(Namespace + ".Generated.Entities." + entityName, true)!)!;
        var service = assembly.GetType(Namespace + ".Generated.Services." + entityName + "Service", true)!;
        var setter = service.GetMethod("SetLedgerValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        var fields = new HashSet<string>();
        setter.Invoke(null, [entity, fields, column, value]);
        Assert.Equal(value, entity.GetType().GetProperty(property)!.GetValue(entity));
        Assert.Equal(new[] { column }, fields);
        var error = Assert.Throws<TargetInvocationException>(() => setter.Invoke(null, [entity, fields, "delete_no", null]));
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Equal(new[] { column }, fields);
    }

    /// <summary>构建最小可写契约，保留原商务表、页面和字段标识规则。</summary>
    private static void AddTable(MetadataCatalog catalog, string table, string name, string page, (string Name, string Type)[] fields)
    {
        catalog.ConfigTables.Add(new() { Id = table, YzProjectId = Platform, TableName = name });
        catalog.ConfigPages.Add(new() { Id = page, YzProjectId = Platform, ConfigTableId = table, IsNew = 1 });
        foreach (var (column, type) in fields.Prepend(("id", "id")).Append(("delete_no", "datetime")))
        {
            var id = (catalog.ConfigColumns.Count + 10).ToString();
            catalog.ConfigColumns.Add(new() { Id = id, YzProjectId = Platform, ConfigTableId = table, ColumnName = column, LogicalType = type });
            if (column != "delete_no") catalog.ConfigPageColumns.Add(new() { Id = id, YzProjectId = Platform, ConfigPageId = page, ConfigColumnId = id });
        }
    }
}
