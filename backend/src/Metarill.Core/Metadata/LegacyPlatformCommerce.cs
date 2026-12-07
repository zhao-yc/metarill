namespace Metarill.Core.Metadata;

/// <summary>旧商务表在平台库共用物理记录，权限与业务父键仍由固定原页面声明。</summary>
public static class LegacyPlatformCommerce
{
    public const string Project = "1608097412978577409";

    public static bool IsTable(TableMetadata table) => table.YzProjectId == Project && table switch
    {
        { Id: "2071000000000000001", TableName: "project_contract" } or
        { Id: "2071000000000000002", TableName: "project_payment_plan" } or
        { Id: "2071000000000000003", TableName: "project_invoice_record" } or
        { Id: "2071000000000000004", TableName: "project_payment_record" } or
        { Id: "2071000000000000005", TableName: "project_customer" } or
        { Id: "2096805747525554176", TableName: "bank_account" } or
        { Id: "2096805771093348352", TableName: "bank_transaction" } => true,
        _ => false
    };

    public static bool IsPage(TableMetadata table, PageMetadata page) => IsTable(table) && page.YzProjectId == Project &&
        page.ConfigTableId == table.Id && (table.TableName, page.Id) switch
    {
        ("project_contract", "2064211306860253185" or "2071000000000001001") or
        ("project_payment_plan", "2071000000000001002") or
        ("project_invoice_record", "2071000000000001003") or
        ("project_payment_record", "2064229779845943298" or "2071000000000001004" or "2097212944302608384" or "2116392805189423104") or
        ("project_customer", "2071000000000001005") or
        ("bank_account", "2096805747772825601") or
        ("bank_transaction", "2096805771277705217" or "2096806070709260288" or "2097212842947252224") => true,
        _ => false
    };

    /// <summary>合同的项目关联是业务外键，表示项目详情里的父记录，归属仍由平台身份证明。</summary>
    public static bool IsContractProjectParent(TableMetadata table, PageMetadata? page, string field) =>
        table.TableName == "project_contract" && page is { Id: "2071000000000001001" } && IsPage(table, page) && field == "yz_project_id";

    public static bool HasContractProjectReference(TableMetadata table) => IsTable(table) && table.TableName == "project_contract";

    public static bool IsContractProjectColumn(ColumnMetadata column) => column.YzProjectId == Project &&
        column.ConfigTableId == "2071000000000000001" && column.ColumnName is "yz_project_id" or "yz_project_name";

    /// <summary>原回款单选将银行表的整数主键存为文本，目标仍须通过正收入的实际发布页证明。</summary>
    public static bool IsBankReceiptSelector(TableMetadata table, ColumnMetadata column) => IsTable(table) &&
        table.TableName == "project_payment_record" && column.ConfigTableId == table.Id &&
        column is { Id: "2097212924853620736", ColumnName: "bank_transaction_id", LogicalType: "string", ControlKind: "SelectPage" };
}
