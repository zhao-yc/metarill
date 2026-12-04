using System.Text.Json;
using System.Text.Json.Nodes;

namespace Metarill.Core.Metadata;

/// <summary>按原级联运行时解析来源模式，保留配置原文。</summary>
public static class CascadeSourceMode
{
    /// <summary>原缺省模式为跨表。显式旧标记在仅配置自树时回退为自树。</summary>
    public static string Read(JsonElement definition)
    {
        if (!definition.TryGetProperty("sourceMode", out var value))
            return "crossTable";
        var mode = value.GetString();
        if (mode is "selfTree" or "crossTable")
            return mode;

        var emptyLevels = !definition.TryGetProperty("levels", out var levels) ||
            levels.ValueKind == JsonValueKind.Null ||
            levels.ValueKind == JsonValueKind.Array && levels.GetArrayLength() == 0;
        var hasSelfTree = definition.TryGetProperty("selfTree", out var tree) &&
            tree.ValueKind == JsonValueKind.Object && tree.TryGetProperty("table", out var table) &&
            table.ValueKind == JsonValueKind.String && !JavaWhitespace.IsBlank(table.GetString());
        return emptyLevels && hasSelfTree ? "selfTree" : "crossTable";
    }

    /// <summary>可写配置副本和只读定义使用同一个原模式判断。</summary>
    public static string Read(JsonObject definition)
    {
        if (!definition.TryGetPropertyValue("sourceMode", out var value))
            return "crossTable";
        return value is JsonValue node && node.TryGetValue<string>(out var mode) &&
            mode is "selfTree" or "crossTable" ? mode : Read(JsonSerializer.SerializeToElement(definition));
    }
}
