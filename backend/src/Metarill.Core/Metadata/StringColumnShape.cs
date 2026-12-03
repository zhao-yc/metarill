using System.Globalization;
using System.Text;

namespace Metarill.Core.Metadata;

/// <summary>首版受管文本列的容量规则，供 MySQL 结构编译和固定初始值检查共用。</summary>
public readonly record struct StringColumnShape(int? CharacterLimit, int? ByteLimit)
{
    public const int MaximumVariableLength = 16000;

    /// <summary>VARCHAR 声明字符数，TEXT 家族声明 utf8mb4 字节容量。</summary>
    public static StringColumnShape FromLength(string? length)
    {
        if (TextCapacity(length) is long capacity)
            return new(null, capacity <= int.MaxValue ? (int)capacity : null);
        if (string.Equals(length, "max", StringComparison.OrdinalIgnoreCase)) return new(null, null);
        if (string.IsNullOrWhiteSpace(length)) return new(255, null);
        if (!int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            size is < 1 or > MaximumVariableLength)
            throw new InvalidOperationException("字段长度无效或超出首期支持范围。");
        return new(size, null);
    }

    /// <summary>物理容量按字节比较，LONGTEXT 容量超过 C# 单个字符串的长度范围。</summary>
    public static long? TextCapacity(string? type) => type?.ToLowerInvariant() switch
    {
        "tinytext" => 255,
        "text" => 65_535,
        "mediumtext" => 16_777_215,
        "longtext" => 4_294_967_295,
        _ => null
    };

    /// <summary>扩展 Unicode 字符算一个字符。TEXT 用实际编码字节数判断。</summary>
    public bool CanStore(string value)
    {
        if (CharacterLimit is int characters)
            return value.Length <= characters || value.EnumerateRunes().Count() <= characters;
        return ByteLimit is not int bytes || Encoding.UTF8.GetByteCount(value) <= bytes;
    }
}
