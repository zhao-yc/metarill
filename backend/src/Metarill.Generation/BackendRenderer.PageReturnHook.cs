using System.Text;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>原“详情页查询前”设置在已授权读出记录后、响应投影前执行。</summary>
    private static bool UsesBeforePageReturn(PageModel page) => GenerationModel.Enabled(page.Source.Extra, "isBeforeGet");

    /// <summary>用同表强类型实体承载手写显示规则。稀疏读只装载本页输出，回填到本次响应使用的副本。</summary>
    private static string BeforePageReturnService(GenerationModel model, TableModel table, PageModel page)
    {
        if (!UsesBeforePageReturn(page)) return "";
        var id = page.Source.Id;
        var exact = ExactDataManageCompilation.MatchColumn(table, page);
        var protectedColumns = table.Columns.Where(column => column.IsSystem || column == exact ||
            page.Scopes.Any(scope => scope.Column == column)).ToArray();
        var result = new StringBuilder()
            .AppendLine("    /// <summary>详情扩展可调整本页回显，已查询的记录身份和范围不得被替换。</summary>")
            .AppendLine($"    private void BeforePageReturn{id}({table.EntityType} entity, RuntimeActor actor, string? parentId)")
            .AppendLine("    {");
        foreach (var column in protectedColumns)
            result.AppendLine($"        var original{column.Property} = entity.{column.Property};");
        result.AppendLine($"        BeforePageReturn({Literal(id)}, actor, parentId, entity);");
        if (protectedColumns.Length > 0)
        {
            var mismatch = string.Join(" || ", protectedColumns.Select(column =>
                $"!object.Equals(original{column.Property}, entity.{column.Property})"));
            result.AppendLine($"        if ({mismatch})")
                .AppendLine("            throw new InvalidOperationException(\"详情返回钩子不能更改记录身份或范围。\");");
        }
        result.AppendLine("    }");
        if (!NonRedundantReadCompilation.Requires(model, table)) return result.ToString();

        var plan = NonRedundantReadCompilation.ForPage(model, table, page);
        var textLabels = NonRedundantReadCompilation.TextLabelOverrides(table, plan.SingleTargets);
        // 页级文本简称保留在响应投影中，类型不同的辅助列不装入手写实体。
        var outputs = plan.Outputs.Where(output => !textLabels.Contains(output.Storage)).Select(output => output.Storage)
            .ToHashSet(StringComparer.Ordinal);
        var columns = table.Columns.Where(column => outputs.Contains(column.Source.ColumnName) &&
            !ManagerCredentialCompilation.IsCredential(table, column)).ToArray();
        result.AppendLine("    /// <summary>从固定读取的已发布输出装载实体，隐藏依赖及权限参数留在原读取结果。</summary>")
            .AppendLine($"    private IReadOnlyDictionary<string, object?> PrepareDetailRow{id}(IReadOnlyDictionary<string, object?> row, RuntimeActor actor, string? parentId)")
            .AppendLine("    {")
            .AppendLine($"        var entity = new {table.EntityType}")
            .AppendLine("        {");
        foreach (var column in columns)
            result.AppendLine($"            {column.Property} = NonRedundantReads.Value<{column.Type}>(row, {Literal(column.Source.ColumnName)}),");
        result.AppendLine("        };")
            .AppendLine($"        BeforePageReturn{id}(entity, actor, parentId);")
            .AppendLine("        return new Dictionary<string, object?>(row, StringComparer.Ordinal)")
            .AppendLine("        {");
        foreach (var column in columns)
            result.AppendLine($"            [{Literal(column.Source.ColumnName)}] = entity.{column.Property},");
        return result.AppendLine("        };").AppendLine("    }").ToString();
    }
}
