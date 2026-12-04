using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>保存时校验原只读表达式，保护已经由当前页公开的直接字段引用。</summary>
internal static class ConfigurationPageReadOnlyRules
{
    /// <summary>沿用实际生成器的受限语法。页面草稿可先保存规则，再按原流程挂载字段。</summary>
    internal static void RequireDefinition(string definition)
    {
        if (string.IsNullOrWhiteSpace(definition)) return;
        try { _ = ReadOnlyConditionRule.Compile(definition); }
        catch (ArgumentException)
        {
            throw new BusinessRuleException("页面只读条件格式无效，请核对字段、常量和比较表达式。");
        }
    }

    /// <summary>只在当前页失去可读字段时检查。系统主键无页面字段映射时也可读。</summary>
    internal static async Task RequireUnusedMappingAsync(SqlRowStore store, long project, long pageId, long columnId,
        CancellationToken token)
    {
        var page = (await store.ReadForUpdateAsync("config_page",
            new Dictionary<string, object?> { ["id"] = pageId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (page is null || string.IsNullOrWhiteSpace(SqlRowStore.Text(page, "read_only_condition"))) return;
        var column = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["id"] = columnId, ["config_table_id"] = SqlRowStore.Id(page, "config_table_id"), ["yz_project_id"] = project }, token))
            .SingleOrDefault();
        if (column is not null) RequireUnusedMapping(page, column);
    }

    /// <summary>工作台已锁定整页，直接复用其页面与字段快照。</summary>
    internal static void RequireUnusedMapping(IReadOnlyDictionary<string, object?> page,
        IReadOnlyDictionary<string, object?> column) => RequireUnusedMapping(page, new ConditionField(column));

    internal static void RequireUnusedMapping(IReadOnlyDictionary<string, object?> page, ConditionField field)
    {
        if (UsesField(page, field)) throw InUse(page, field);
    }

    internal static bool UsesField(IReadOnlyDictionary<string, object?> page, ConditionField field) =>
        field.Name != "id" && Fields(page).Any(field.Matches);

    /// <summary>比较表字段的前后形状，保护已发布的页面只读条件及原行按钮规则。</summary>
    internal static async Task RequireRetainedColumnAsync(SqlRowStore store, long project, long tableId, long columnId,
        IReadOnlyDictionary<string, object?> before, IReadOnlyDictionary<string, object?>? after, CancellationToken token)
    {
        var previous = new ConditionField(before);
        var next = after is null ? (ConditionField?)null : new ConditionField(after);
        if (next == previous) return;
        var published = (await store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_column_id"] = columnId, ["yz_project_id"] = project }, token))
            .Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping))
            .Select(mapping => SqlRowStore.Id(mapping, "config_page_id")).ToHashSet();
        if (published.Count == 0 && previous.Name != "id") return;
        var pages = (await store.ReadForUpdateAsync("config_page",
            new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
            .Where(page => previous.Name == "id" || published.Contains(SqlRowStore.Id(page))).ToArray();
        var used = pages.FirstOrDefault(page => Fields(page).Any(path => previous.Matches(path) &&
            (next is null || !next.Value.Matches(path) || previous.SupportsPath(path) && !next.Value.SupportsPath(path))));
        if (used is not null) throw InUse(used, previous);
        var buttons = await ConfigurationButtonVisibilityRules.ReadAsync(store, project, pages.Select(page => SqlRowStore.Id(page)), token);
        foreach (var page in pages)
            if (ConfigurationButtonVisibilityRules.FindUse(buttons[SqlRowStore.Id(page)], previous, next) is { } button)
                throw ConfigurationButtonVisibilityRules.InUse(button, previous);
    }

    /// <summary>历史非法条件由页面改写或生成入口提示，不能阻碍无关字段维护。</summary>
    private static IReadOnlyList<string> Fields(IReadOnlyDictionary<string, object?> page)
    {
        var definition = SqlRowStore.Text(page, "read_only_condition");
        if (string.IsNullOrWhiteSpace(definition)) return [];
        try { return ReadOnlyConditionRule.Compile(definition).Fields; }
        catch (ArgumentException) { return []; }
    }

    private static BusinessRuleException InUse(IReadOnlyDictionary<string, object?> page, ConditionField field) =>
        new($"页面 {SqlRowStore.Text(page, "id")} 的只读条件正在使用字段 {field.Name}，请先调整条件。");

    internal readonly record struct ConditionField(string Name, string Control, string LogicalType)
    {
        internal ConditionField(IReadOnlyDictionary<string, object?> values) : this(SqlRowStore.Text(values, "column_name"),
            SqlRowStore.Text(values, "control_kind"), SqlRowStore.Text(values, "logical_type")) { }

        /// <summary>沿原规则的物理名、驼峰名和常量回显字段名认定实际配置引用。</summary>
        internal bool Matches(string path)
        {
            if (Name.AsSpan().Trim('_').IsEmpty) return false;
            var root = path.Split('.', 2)[0];
            var camel = MetadataNames.Camel(Name);
            return root == Name || root == camel || root == MetadataNames.OriginalRuleFieldName(Name) ||
                path == camel + "Show" && Control is "ConstList" or "ConstDownList";
        }

        /// <summary>只检查生成器要求的 JSON 对象属性和原数组 length 形状，其余引用仍可作为标量使用。</summary>
        internal bool SupportsPath(string path)
        {
            var split = path.IndexOf('.');
            if (split < 0) return true;
            return ArrayFieldControl.UsesJsonArray(LogicalType, Control) ? path[(split + 1)..] == "length" :
                LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase);
        }
    }
}
