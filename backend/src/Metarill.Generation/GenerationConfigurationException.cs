using System.Globalization;

namespace Metarill.Generation;

/// <summary>生成前可由配置者修复的确定错误，消息只来自固定的配置规则。</summary>
public sealed class GenerationConfigurationException : InvalidOperationException
{
    internal GenerationConfigurationException(string message, GenerationCheckboxFilterIssue? issue) : base(message) =>
        CheckboxFilterIssue = issue;

    public GenerationCheckboxFilterIssue? CheckboxFilterIssue { get; }
}

/// <summary>助手只传有界的原配置标识，提示名称由服务端按冻结元数据重建。</summary>
public sealed record GenerationCheckboxFilterIssue(string ConfigPageId, string ConfigColumnId, IReadOnlyList<string> MissingColumnIds)
{
    public const string ErrorCode = "checkbox_filter_configuration";

    /// <summary>仅接受原配置的十进制长 ID。自动派生的非持久标识仍可在本机诊断中定位。</summary>
    public bool HasValidIds() => IsConfigId(ConfigPageId) && IsConfigId(ConfigColumnId) &&
        MissingColumnIds is { Count: > 0 and <= 16 } && MissingColumnIds.All(IsConfigId) &&
        !MissingColumnIds.Contains(ConfigColumnId, StringComparer.Ordinal) &&
        MissingColumnIds.Distinct(StringComparer.Ordinal).Count() == MissingColumnIds.Count;

    private static bool IsConfigId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 &&
        value == number.ToString(CultureInfo.InvariantCulture);
}
