using System.Text;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>对外描述沿用新增服务实际写入的物理父级和账号归属字段。</summary>
    private static IEnumerable<string> CreateScopeJsonNames(TableModel table, PageModel page) =>
        page.Scopes.Where(scope => scope.Source == "parent").Select(scope => scope.Column.JsonName)
            .Concat(CreateAccountScopeFields(table, page).Select(scope => scope.Column.JsonName))
            .Intersect(ManagerCredentialCompilation.Writable(table, page).Select(column => column.JsonName), StringComparer.Ordinal);

    /// <summary>新增时补齐省略的所属字段，显式输入和手写钩子仍须通过同一个账号范围。</summary>
    private static string AccountScopeDefaults(TableModel table,PageModel page)
    {
        var result=new StringBuilder();
        foreach(var (column,value) in CreateAccountScopeFields(table,page))
            result.AppendLine($"        if (!submitted.Contains({Literal(column.Source.ColumnName)})) entity.{column.Property} = {value};");
        return result.ToString();
    }

    /// <summary>提交前的最终实体必须仍归属当前账号，防止客户端或写入钩子迁出当前页面的账号范围。</summary>
    private static string AccountScopeCheck(TableModel table,PageModel page)
    {
        var result=new StringBuilder();
        foreach(var (column,value) in AccountScopeFields(table,page))
            result.AppendLine($"        if (entity.{column.Property} != {value}) throw new UnauthorizedAccessException(\"记录不属于当前账号的数据范围。\");");
        return result.ToString();
    }

    /// <summary>主键由发号器产生，不使用账号归属覆盖。</summary>
    internal static IEnumerable<(ColumnModel Column, string Value)> CreateAccountScopeFields(TableModel table, PageModel page) =>
        AccountScopeFields(table, page).Where(scope => !scope.Column.IsId);

    /// <summary>写后重新读取实际行时，继续使用认证账号限定物理归属。</summary>
    internal static string ApplyAccountIdentity(TableModel table, PageModel page, string indent = "        ")
    {
        var result = new StringBuilder();
        var accountIndex = 0;
        foreach (var (column, value) in AccountScopeFields(table, page))
        {
            var variable = "accountScope" + accountIndex++;
            result.AppendLine($"{indent}var {variable} = {value};");
            result.AppendLine($"{indent}query = query.Where(entity => entity.{column.Property} == {variable});");
        }
        return result.ToString();
    }

    /// <summary>页面条件在生成时已经验证物理列和变量；这里沿用字符串或整数的固定转换。</summary>
    internal static IEnumerable<(ColumnModel Column,string Value)> AccountScopeFields(TableModel table,PageModel page)
    {
        if(!FixedPageConditionCompilation.HasAccountVariables(page))yield break;
        foreach(var term in page.Condition!.Syntax.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)))
        {
            var column=table.Columns.Single(column=>column.Source.ColumnName==term.Field);
            var value="global::Metarill.Core.Security.AccountConditionVariables.Require(actor, "+Literal(term.Values[0].Text)+")";
            yield return (column,ScopeValue(column,value));
        }
    }
}
