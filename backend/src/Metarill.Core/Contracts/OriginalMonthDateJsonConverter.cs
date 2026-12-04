using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metarill.Core.Contracts;

/// <summary>原日期和年月字段按日期回显，读取继续使用宿主已有的日期合同。</summary>
public sealed class OriginalMonthDateJsonConverter : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? null : JsonSerializer.Deserialize<DateTime>(ref reader, options);

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value is DateTime date ? CalendarColumnDefault.Format(date,dateOnly:true) : null);
}
