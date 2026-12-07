using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>只给固定商务原表传递结算需要的列。银行来源及派生列由服务端明确写回。</summary>
    private static (string[] Snapshot, string[] Derived) PlatformLedgerFields(TableModel table, string projectId)
    {
        if (projectId != "1608097412978577409" || table.Source.YzProjectId != projectId ||
            !table.Pages.Any(page => page.Source.IsNew == 1 || page.Source.IsDelete == 1 || page.Source.IsCopy == 1 || PageUpdatePolicy.CanUpdate(page.Source))) return ([], []);

        return table.Source switch
        {
            { Id: "2071000000000000004", TableName: "project_payment_record" } =>
                (["bank_transaction_id", "payment_amount", "bank_transaction_transaction_no"],
                 ["bank_transaction_id", "bank_transaction_transaction_no"]),
            { Id: "2096805771093348352", TableName: "bank_transaction" } =>
                (["bank_account_id", "transaction_time", "debit_amount", "credit_amount", "balance", "direction", "bank_account_name",
                  "import_fingerprint", "source_file", "source_sheet", "source_row", "transaction_order"],
                 ["bank_account_id", "debit_amount", "credit_amount", "direction", "bank_account_name",
                  "import_fingerprint", "source_file", "source_sheet", "source_row", "transaction_order"]),
            { Id: "2096805747525554176", TableName: "bank_account" } =>
                (["name", "bank_name", "account_no", "currency", "latest_balance", "latest_transaction_time"],
                 ["name", "bank_name", "account_no", "currency", "latest_balance", "latest_transaction_time"]),
            _ => ([], [])
        };
    }

    private static string BuildLedgerSetter(TableModel table, IReadOnlyList<string> derived)
    {
        var columns = derived.Select(name => table.Columns.Single(column => column.Source.ColumnName == name)).ToArray();
        var cases = string.Join("\n", columns.Select(column =>
            $"            case {Literal(column.Source.ColumnName)}: entity.{column.Property} = ({column.Type})value{(column.Type.EndsWith('?')?"":"!")}; break;"));
        return $$"""

    /// <summary>原商务事务只能写回已编译的规范值，更新时将变化列加入明确写入集合。</summary>
    private static void SetLedgerValue({{table.EntityType}} entity, ISet<string> submitted, string name, object? value)
    {
        switch (name)
        {
{{cases}}
            default: throw new InvalidOperationException("该列未登记为商务派生写入列。");
        }
        submitted.Add(name);
    }
""" + "\n";
    }
}
