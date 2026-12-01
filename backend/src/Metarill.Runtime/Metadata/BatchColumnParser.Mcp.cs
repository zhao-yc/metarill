using System.Globalization;
using System.Text.Json;

namespace Metarill.Runtime.Metadata;

internal static partial class BatchColumnParser
{
    private static readonly string[] McpTextFields =
        ("width defaultValue queryDefaultValue initValue matchType align visibleCondition columnConstrain saveOption " +
         "displayOption trimOption description developerRemarks filterControlKind").Split(' ');
    private static readonly HashSet<string> McpFlags =
        ["isAutoPostBack", "isAutoPostBackQuery", "isHideSelectGrid", "isJoinColumn", "isAutoUpdate", "isSort", "isVirtualColumn", "isDbNotNull"];
    private static readonly HashSet<string> McpIntegerFields = ["sortNo", "colSpan", "mobileListPageColSpan", ..McpFlags];
    private static readonly HashSet<string> McpTextOptions = ["controlWidth", "isCopy", ..McpTextFields];

    /// <summary>解析旧工具的字段配置数组，逐行保留显式选项；项目、ID 和审计值由服务端控制。</summary>
    internal static List<BatchColumnPreviewRow> ParseMcp(long defaultTableId, string columnsJson)
    {
        if (string.IsNullOrWhiteSpace(columnsJson) || columnsJson.Length > 1024 * 1024)
            throw new ArgumentException("字段配置须为非空且不超过1MB的JSON数组。");
        try
        {
            using var document = JsonDocument.Parse(columnsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() is 0 or >500)
                throw new ArgumentException("一次需创建1至500个字段。");
            return document.RootElement.EnumerateArray().Select((item, index) => ReadMcpRow(defaultTableId, item, index + 1)).ToList();
        }
        catch (JsonException)
        {
            throw new ArgumentException("字段配置不是合法JSON数组。");
        }
    }

    /// <summary>类型与重复项按真实所属表校验，复用工作台的字段定义规则。</summary>
    internal static void ValidateMcpRows(IReadOnlyList<BatchColumnPreviewRow> rows, bool hasPhysicalSchema)
    {
        foreach (var row in rows)
            Validate(row, hasPhysicalSchema);
        MarkDuplicates(rows);
    }

    /// <summary>旧批量接口允许逐行指定所属表，数字 ID 直接按 Int64 读取以保留精度。</summary>
    private static BatchColumnPreviewRow ReadMcpRow(long defaultTableId, JsonElement item, int rowNumber)
    {
        var isObject = item.ValueKind == JsonValueKind.Object;
        var hasTable = isObject && item.TryGetProperty("configTableId", out _);
        var tableId = hasTable ? ReadMcpId(item.GetProperty("configTableId"), defaultTableId) : defaultTableId;
        var row = new BatchColumnPreviewRow
        {
            ConfigTableId = tableId?.ToString(CultureInfo.InvariantCulture) ?? "",
            RowNumber = rowNumber
        };
        if (!isObject)
        {
            Error(row, "column", "REQUIRED", "每个数组条目必须是字段配置对象");
            return row;
        }

        if (tableId is null) Error(row, "configTableId", "INVALID_FORMAT", "表配置 ID 必须是有效的整数标识");
        ReadJsonRow(row, item);
        // Java 的 varbinary 与当前方言的 binary 使用同一物理存储和长度规则。
        if (row.ColumnType == "varbinary") row.ColumnType = "binary";
        var options = McpTextFields.ToDictionary(MetadataRegistry.Snake, _ => (object?)"");
        options["sort_no"] = 0;
        options["is_copy"] = "0";
        foreach (var flag in McpFlags) options[MetadataRegistry.Snake(flag)] = 0;
        row.McpOptions = options;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                Error(row, property.Name, "UNSUPPORTED_FIELD", "字段配置参数重复");
                continue;
            }
            ReadMcpOption(row, property, options);
        }
        return row;
    }

    /// <summary>仅映射原工具公开的配置参数，null 保持新增默认值。</summary>
    private static void ReadMcpOption(BatchColumnPreviewRow row, JsonProperty property, Dictionary<string, object?> options)
    {
        var (name, value) = (property.Name, property.Value);
        var isNull = value.ValueKind == JsonValueKind.Null;
        if (name == "configTableId") return;
        if (JsonFields.Contains(name))
        {
            if (!isNull && value.ValueKind != JsonValueKind.String && !(name == "controlDetail" && value.ValueKind == JsonValueKind.Object))
                Error(row, name, "INVALID_FORMAT", "配置参数须为文本；控件明细也可使用JSON对象");
            return;
        }
        if (McpTextOptions.Contains(name))
        {
            if (isNull) return;
            if (value.ValueKind != JsonValueKind.String)
            {
                Error(row, name, "INVALID_FORMAT", "配置参数须为文本");
                return;
            }
            var text = value.GetString()!;
            if (name == "isCopy" && string.IsNullOrWhiteSpace(text)) return;
            options[MetadataRegistry.Snake(name)] = name == "controlWidth"
                ? (string.IsNullOrWhiteSpace(text) ? null : text.Trim()) : text;
            return;
        }
        if (McpIntegerFields.Contains(name))
        {
            if (isNull) return;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) ||
                McpFlags.Contains(name) && number is not (0 or 1))
            {
                Error(row, name, "INVALID_FORMAT", "配置参数须为整数；开关值为0或1");
                return;
            }
            options[MetadataRegistry.Snake(name)] = number;
            return;
        }
        if (name is "linkConfigTableId" or "linkConfigPageId")
        {
            var id = ReadMcpId(value);
            if (id is null) Error(row, name, "INVALID_FORMAT", "关联 ID 必须是有效的整数标识");
            else if (id > 0)
            {
                if (name == "linkConfigTableId") row.LinkTableId = id;
                else options["link_config_page_id"] = id;
            }
            return;
        }
        Error(row, name, "UNSUPPORTED_FIELD", "不支持的批量配置参数");
    }

    /// <summary>缺省值按旧 DTO 处理，显式零、负数或带小数的 ID 拒绝。</summary>
    private static long? ReadMcpId(JsonElement value, long fallback = 0)
    {
        if (value.ValueKind == JsonValueKind.Null) return fallback;
        long id;
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()!;
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0 ? id : null;
        }
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out id) && id > 0 ? id : null;
    }
}
