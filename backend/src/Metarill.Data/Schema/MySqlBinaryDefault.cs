using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using System.Text.RegularExpressions;
namespace Metarill.Data.Schema;

/// <summary>逻辑Base64只编译为MySQL十六进制常量；未知表达式不解除结构保护。</summary>
internal static class MySqlBinaryDefault
{
    /// <summary>BLOB必须使用表达式括号；VARBINARY使用字面量，不依赖连接字符集或SQL转义模式。</summary>
    internal static string? Compile(ColumnMetadata column,string storeType)
    {
        var bytes=BinaryFieldValue.DefaultBytes(column.DefaultValue,column.ColumnLength);if(bytes is null)return null;
        var literal="X'"+Convert.ToHexString(bytes)+"'";
        return BinaryFieldValue.BlobCapacity(storeType).HasValue ? "(" + literal + ")" : literal;
    }
    /// <summary>仅接受服务端明确十六进制常量及一层括号，不执行函数、字符转换或客户端SQL。</summary>
    internal static bool TryNormalize(string? raw,out string? sql)
    {
        sql=null;if(raw is null)return false;var text=raw.Trim();
        if(text.StartsWith('(')&&text.EndsWith(')'))text=text[1..^1].Trim();
        string hex;
        if(text.StartsWith("0x",StringComparison.Ordinal))hex=text[2..];
        else if(text.Length>=3&&text[0] is 'x' or 'X'&&text[1]=='\''&&text[^1]=='\'')hex=text[2..^1];
        else return false;
        if(hex.Length%2!=0||hex.Any(value=>!char.IsAsciiHexDigit(value)))return false;
        sql="X'"+hex.ToUpperInvariant()+"'";return true;
    }
    /// <summary>MySQL 的 VARBINARY 默认快照可能在零字节处截断，改从同一次反查的建表文本核对明确常量。</summary>
    internal static bool TryReadCreateDefault(string ddl, string column, string storeType, out string? sql, string? sqlMode = null)
    {
        sql = null;
        if (!Supports(storeType)) return false;
        var definition = MySqlTableDefinition.ColumnDefinition(ddl, column, sqlMode);
        if (definition is null) return false;
        const string hex = "(?:0x[0-9a-f]*|x'[0-9a-f]*')";
        // SHOW CREATE 可将 VARBINARY 的字面量 X'' 写作 ''，BLOB 默认值使用括号表达式。
        var accepted = BinaryFieldValue.BlobCapacity(storeType).HasValue
            ? @"\(" + hex + @"\)"
            : hex + @"|\(" + hex + @"\)|''";
        var pattern = @"\A" + Regex.Escape(storeType) +
            @"\s+(?:(?:NOT\s+)?NULL\s+)?DEFAULT\s+(?<value>" +
            accepted + @")(?=\s*(?:\z|COMMENT\s))";
        var match = Regex.Match(definition, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        var value = match.Groups["value"].Value;
        return TryNormalize(value == "''" ? "X''" : value, out sql);
    }

    /// <summary>反查只还原已归一字节，不将SQL文字误作为Base64默认内容。</summary>
    internal static byte[] Read(string raw)
    {
        if(!TryNormalize(raw,out var sql))throw new NotSupportedException("二进制默认值不是已证明的十六进制常量。");
        return Convert.FromHexString(sql![2..^1]);
    }
    /// <summary>仅为已开放的可变长二进制物理类型归一；固定长BINARY填零语义仍不支持。</summary>
    internal static bool Supports(string type) => BinaryFieldValue.BlobCapacity(type).HasValue ||
        type.StartsWith("varbinary(", StringComparison.Ordinal) && type.EndsWith(')');
}
