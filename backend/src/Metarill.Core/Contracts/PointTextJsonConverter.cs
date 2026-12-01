using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metarill.Core.Contracts;

/// <summary>仅对生成的点字段启用，普通文本与其他字段转换照常。</summary>
public sealed class PointTextJsonConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type == typeof(string) || type == typeof(Optional<string?>);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => type == typeof(string)
        ? new TextConverter()
        : type == typeof(Optional<string?>) ? new OptionalConverter() : throw new NotSupportedException();

    /// <summary>保留 JSON 的字符串边界，数字和数组不能当作坐标字段。</summary>
    private static string? ReadValue(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.Null => null,
        JsonTokenType.String => PointFieldValue.ParseText(reader.GetString()),
        _ => throw new JsonException("坐标只接受 POINT 文本或 null。")
    };

    private sealed class TextConverter : JsonConverter<string?>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => ReadValue(ref reader);

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) =>
            writer.WriteStringValue(PointFieldValue.ParseText(value));
    }

    private sealed class OptionalConverter : JsonConverter<Optional<string?>>
    {
        public override bool HandleNull => true;

        /// <summary>字段缺省保留为 Optional 默认值，显式空值记录为本次提交。</summary>
        public override Optional<string?> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(ReadValue(ref reader));

        public override void Write(Utf8JsonWriter writer, Optional<string?> value, JsonSerializerOptions options) =>
            writer.WriteStringValue(PointFieldValue.ParseText(value.Value));
    }
}
