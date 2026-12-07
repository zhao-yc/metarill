using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>原客户付款子页读取已保存的名称副本及父记录，不公开合同或银行的编辑入口。</summary>
internal static class PlatformCustomerHistory
{
    private const string PlatformProject = "1608097412978577409";
    private const string CustomerTable = "2071000000000000005";
    private const string CustomerPage = "2071000000000001005";
    private const string PaymentTable = "2071000000000000004";
    private const string PaymentPage = "2116392805189423104";

    internal static bool IsPlatformTable(TableModel table) =>
        table.Source.YzProjectId == PlatformProject && table.IsGlobal &&
        table.Source is { Id: CustomerTable, TableName: "project_customer" } or
            { Id: PaymentTable, TableName: "project_payment_record" };

    private static bool IsPaymentHistory(TableMetadata table, PageMetadata page) =>
        table is { Id: PaymentTable, TableName: "project_payment_record", YzProjectId: PlatformProject } &&
        page is { Id: PaymentPage, IsNew: 0, IsSave: 0, IsDelete: 0 };

    /// <summary>名称副列进入原 VO，保持现有列表和详情的 JSON 键，也不新增可写字段。</summary>
    internal static bool IsStoredPaymentLabel(TableMetadata table, PageMetadata page, ColumnModel column) =>
        IsPaymentHistory(table, page) && column is { Type: "string?" } &&
        column.Source is { Id: "2300000000000150001", ColumnName: "project_contract_name" } or
            { Id: "2300000000000150002", ColumnName: "project_customer_name" } or
            { Id: "2300000000000150003", ColumnName: "bank_transaction_transaction_no" };

    /// <summary>原付款子页只展示已保存的名称，合同、客户及银行控件在该页原本均为只读。</summary>
    internal static string? StoredLabel(TableModel table, PageModel page, ColumnModel column)
    {
        if (!IsPaymentHistory(table.Source, page.Source)) return null;
        var name = column.Source.Id switch
        {
            "2071000000000013001" => "projectContractName",
            "2071000000000013005" => "projectCustomerName",
            "2097212924853620736" => "bankTransactionTransactionNo",
            _ => null
        };
        return page.Readable.Any(field => field.JsonName == name &&
            IsStoredPaymentLabel(table.Source, page.Source, field)) ? name : null;
    }

    /// <summary>原客户不按项目分库分区，限定同一平台发布目录并验证真实未删除的父记录。</summary>
    internal static bool IsPaymentParent(GenerationModel model, TableModel table, PageModel page, ColumnModel foreign, TableModel parent) =>
        model.Catalog.YzProjectId == PlatformProject && IsPaymentHistory(table.Source, page.Source) && table.IsGlobal &&
        parent.Source.Id == CustomerTable && IsPlatformTable(parent) &&
        foreign.Source.Id == "2071000000000013005" && foreign.Type == "string?";

    /// <summary>分页、计数、统计和详情用同一个 EXISTS 验证父记录，与子范围在同一 SQL 中执行。</summary>
    internal static string ParentScope(TableModel parent) => CustomerId() + $$"""
        query = query.Where(record => session.Orm.Select<{{parent.EntityType}}>()
            .Where(customer => customer.Id == customerId && customer.DeleteNo == null).Any());
""" + "\n";

    internal static string ParentCheck(TableModel parent) => CustomerId() + $$"""
        var customerExists = await session.Select<{{parent.EntityType}}>().Where(entity => entity.Id == customerId && entity.DeleteNo == null)
            .Limit(1).ToListAsync(entity => entity.Id, cancellationToken);
        if (customerExists.Count == 0) throw new UnauthorizedAccessException("客户不存在或已删除。");
""" + "\n";

    private static string CustomerId() => """
        if (!long.TryParse(parentId, NumberStyles.None, CultureInfo.InvariantCulture, out var customerId) ||
            customerId <= 0 || parentId != customerId.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("客户付款记录要求有效客户 ID。");
""" + "\n";

    /// <summary>列表只取原表格列及对应的历史名称；付款凭证和备注只在详情读取。</summary>
    internal static bool AllowsListColumn(TableModel table, PageModel page, ColumnModel column) =>
        !IsPlatformTable(table) || page.Source.Id is not (CustomerPage or PaymentPage) ||
        column.IsId || page.ListColumns.Contains(column) ||
        IsPaymentHistory(table.Source, page.Source) && column.JsonName is "projectContractName" or "bankTransactionTransactionNo";
}
