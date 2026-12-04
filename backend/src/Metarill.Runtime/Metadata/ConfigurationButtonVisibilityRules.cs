using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;
using ConditionField = Metarill.Runtime.Metadata.ConfigurationPageReadOnlyRules.ConditionField;

namespace Metarill.Runtime.Metadata;

/// <summary>锁读实际使用记录的原按钮规则，供页面字段和表字段配置共用。</summary>
internal static class ConfigurationButtonVisibilityRules
{
    internal sealed record Definition(long PageId, string Name, IReadOnlyList<string> Fields);

    /// <summary>只检查原列表行和详情会求值的按钮；已隐藏或正在修订的历史规则可继续调整。</summary>
    internal static async Task<ILookup<long, Definition>> ReadAsync(SqlRowStore store, long project,
        IEnumerable<long> pages, CancellationToken token)
    {
        var rules = new List<Definition>();
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        foreach (var ids in pages.Chunk(1000))
        {
            var buttons = await store.ReadForUpdateByIdsAsync("config_button", "config_page_id", ids, scope, token);
            rules.AddRange(buttons.Select(ActiveRule).OfType<Definition>());
        }
        return rules.ToLookup(rule => rule.PageId);
    }

    /// <summary>按生成的物理名、旧驼峰名和实际路径形状查找失去的字段。</summary>
    internal static Definition? FindUse(IEnumerable<Definition> rules, ConditionField before, ConditionField? after = null)
    {
        if (before.Name == "id") return null;
        return rules.FirstOrDefault(rule => rule.Fields.Any(path => before.Matches(path) && Supports(before, path) &&
            (after is null || !after.Value.Matches(path) || !Supports(after.Value, path))));
    }

    internal static void RequireUnused(IEnumerable<Definition> rules, ConditionField field)
    {
        if (FindUse(rules, field) is { } button) throw InUse(button, field);
    }

    internal static BusinessRuleException InUse(Definition button, ConditionField field) =>
        new($"页面 {button.PageId} 的按钮 {button.Name} 的显示条件正在使用字段 {field.Name}，请先调整条件。");

    /// <summary>原按钮可依赖发布的标量、数组值及 JSON 对象子路径。</summary>
    private static bool Supports(ConditionField field, string path) =>
        !path.Contains('.') || !ArrayFieldControl.UsesJsonArray(field.LogicalType, field.Control) && field.SupportsPath(path);

    private static Definition? ActiveRule(Dictionary<string, object?> row)
    {
        if (SqlRowStore.Text(row, "place") is not ("Edit" or "EditAndGrid") ||
            SqlRowStore.Text(row, "visible_scheme") is not ("" or "Normal" or "AlwaysVisible" or "VisibleWhenWritable"))
            return null;
        var definition = SqlRowStore.Text(row, "visible_rule_json");
        if (string.IsNullOrWhiteSpace(definition)) return null;
        try
        {
            var fields = ButtonVisibilityRule.Compile(definition).Fields;
            if (fields.Count == 0) return null;
            var name = SqlRowStore.Text(row, "name");
            return new(SqlRowStore.Id(row, "config_page_id"), name.Length == 0 ? SqlRowStore.Text(row, "id") : name, fields);
        }
        catch (ArgumentException) { return null; }
    }
}
