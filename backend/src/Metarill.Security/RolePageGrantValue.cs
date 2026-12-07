using System.Text.Json;

namespace Metarill.Runtime.Security;

/// <summary>普通页继续用动作数组；接管页可保留显式子页决定或原父级授权的动作来源。</summary>
internal sealed record RolePageGrantValue(string[] Actions, bool ChildOverride = false, string[]? ChildSourceActions = null)
{
    private const string SchemaPrefix = "metarill.yzp-page.";
    private const string Schema = SchemaPrefix + "v1";
    private const string CanonicalPrefix = "{\"schema\":\"" + SchemaPrefix;
    private static readonly RolePageGrantValue DeniedOverride = new([], ChildOverride: true);
    private static readonly RolePageGrantValue Empty = new([]);
    private static readonly HashSet<string> AllowedActions =
        ["is_query", "is_new", "is_update", "is_delete", "is_export", "is_copy", "is_import", "is_all"];

    internal bool IsImported => ChildOverride || ChildSourceActions is not null;

    internal static bool IsScopedPageRow(string project, string realmProject, string menu, string button) =>
        (project is "" or "0" || project == realmProject) && (menu is "" or "0") && (button is "" or "0");

    /// <summary>识别接管格式后，损坏或重复的规则按显式空授权处理，避免恢复父级继承。</summary>
    internal static RolePageGrantValue Read(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                return ReadActions(root) is { } ordinary ? new(ordinary) : Empty;
            if (root.ValueKind != JsonValueKind.Object) return Empty;
            var properties = root.EnumerateObject().ToArray();
            if (!properties.Any(property => property.NameEquals("schema") && property.Value.ValueKind == JsonValueKind.String &&
                property.Value.GetString()!.StartsWith(SchemaPrefix, StringComparison.Ordinal))) return Empty;
            if (properties.Length != 3 || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != 3 ||
                root.GetProperty("schema").GetString() != Schema ||
                !root.TryGetProperty("actions", out var rawActions) || ReadActions(rawActions) is not { } actions ||
                actions.Any(action => !AllowedActions.Contains(action))) return DeniedOverride;
            if (root.TryGetProperty("childOverride", out var explicitChild) && explicitChild.ValueKind == JsonValueKind.True)
                return new(actions, ChildOverride: true);
            if (root.TryGetProperty("childSourceActions", out var rawSources) && ReadActions(rawSources) is { } sources &&
                sources.All(action => actions.Contains(action, StringComparer.Ordinal))) return new(actions, ChildSourceActions: sources);
            return DeniedOverride;
        }
        catch (JsonException)
        {
            // 迁移与工作台都用此规范前缀；截断或未知版本的接管记录继续覆盖继承。
            return value.StartsWith(CanonicalPrefix, StringComparison.Ordinal) ? DeniedOverride : Empty;
        }
    }

    internal static RolePageGrantValue Merge(RolePageGrantValue previous, RolePageGrantValue next, bool unionOrdinary)
    {
        if (previous.IsImported) return next.IsImported ? DeniedOverride : previous;
        if (next.IsImported || !unionOrdinary) return next;
        return new(previous.Actions.Union(next.Actions, StringComparer.Ordinal).ToArray());
    }

    /// <summary>原工作台更新动作时保留撤权语义与仍存在的旧来源，新勾选的普通动作可作父级授权。</summary>
    internal RolePageGrantValue WithActions(string[] actions)
    {
        if (ChildSourceActions is not { } sourceActions) return this with { Actions = actions };
        var sources = actions.Where(action => sourceActions.Contains(action, StringComparer.Ordinal) ||
            !Actions.Contains(action, StringComparer.Ordinal)).ToArray();
        return new(actions, ChildSourceActions: sources);
    }

    internal string Encode() => ChildOverride
        ? JsonSerializer.Serialize(new { schema = Schema, actions = Actions, childOverride = true })
        : ChildSourceActions is { } sources
            ? JsonSerializer.Serialize(new { schema = Schema, actions = Actions, childSourceActions = sources })
            : JsonSerializer.Serialize(Actions);

    private static string[]? ReadActions(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) return null;
        var actions = value.EnumerateArray().ToArray();
        return actions.All(action => action.ValueKind == JsonValueKind.String)
            ? actions.Select(action => action.GetString()!).ToArray() : null;
    }
}
