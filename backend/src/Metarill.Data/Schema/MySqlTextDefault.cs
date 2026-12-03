using System.Text;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
namespace Metarill.Data.Schema;

/// <summary>编译与还原 MySQL 文本默认常量，字节敏感值不依赖会话的反斜杠模式。</summary>
internal static class MySqlTextDefault
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Utf8Conversion = new(@"\Aconvert\(\s*(?<literal>0x[0-9a-f]+|x'[0-9a-f]*')\s+using\s+utf8mb4\s*\)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>按当前逻辑类型映射限定可反向导入的物理文本列。</summary>
    internal static bool Supports(string type) => StringColumnShape.TextCapacity(type).HasValue ||
        type.StartsWith("varchar(", StringComparison.Ordinal) && type.EndsWith(')');

    /// <summary>长文本默认按 MySQL 表达式形式保留确定的 UTF-8 转换。</summary>
    internal static string Format(string value, bool longText = false)
    {
        if (value.Any(character => character == '\\' || char.IsControl(character)))
        {
            var hex = "X'" + Convert.ToHexString(Utf8.GetBytes(value)) + "'";
            return longText ? "(CONVERT(" + hex + " USING utf8mb4))" : "_utf8mb4 " + hex;
        }
        var quoted = "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        return longText ? "(" + quoted + ")" : quoted;
    }

    /// <summary>COLUMN_DEFAULT 的表达式可能误解码。只从 SHOW CREATE 的实际列定义还原已支持的常量。</summary>
    internal static bool TryReadCreateDefault(string ddl, string column, string type, string? sqlMode, out string? sql)
    {
        sql = null;
        var definition = MySqlTableDefinition.ColumnDefinition(ddl, column, sqlMode);
        if (definition is null) return false;
        var prefix = Regex.Match(definition, @"\A" + Regex.Escape(type) +
            @"\s+(?:CHARACTER SET\s+\w+\s+)?(?:COLLATE\s+\w+\s+)?(?:(?:NOT\s+)?NULL\s+)?DEFAULT\s*(?=\()",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!prefix.Success) return false;
        var noBackslash = MySqlTableDefinition.NoBackslashEscapes(sqlMode);
        var expression = definition[prefix.Length..];
        var depth = 0;
        for (var index = 0; index < expression.Length; index++)
        {
            if (expression[index] == '\'')
                index = MySqlTableDefinition.EndOfQuotedToken(expression, index, !noBackslash);
            else if (expression[index] == '(')
                depth++;
            else if (expression[index] == ')' && --depth == 0)
            {
                if (!TryRead(expression[..(index + 1)], out var value, noBackslash)) return false;
                sql = Format(value, longText: true);
                return true;
            }
        }
        return false;
    }

    /// <summary>读取受支持的字符字面量和固定字节转换，拒绝任意函数、未知转义和无效 UTF-8。</summary>
    internal static bool TryRead(string? raw, out string value, bool noBackslash = false)
    {
        value="";
        if(raw is null)return false;
        var text=raw.Trim();
        var conversion=Utf8Conversion.Match(text);
        if(!conversion.Success&&text.StartsWith('(')&&text.EndsWith(')'))
        {
            text=text[1..^1].Trim();
            conversion=Utf8Conversion.Match(text);
        }
        if(conversion.Success)return TryReadHex(conversion.Groups["literal"].Value,out value);
        if(text.StartsWith("_utf8mb4",StringComparison.OrdinalIgnoreCase))
        {
            text=text[8..].TrimStart();
            if(TryReadHex(text,out value))return true;
        }
        // MySQL 8.4的COLUMN_DEFAULT会用反斜杠标记表达式字面量的边界；只消除此一对固定边界。
        var escapedExpression=text.Length>=4&&text[0]==(char)92&&text[1]==(char)39&&text[^2]==(char)92&&text[^1]==(char)39;
        if(escapedExpression)text=text[1..^2]+"'";
        if(text.Length<2||text[0]!=(char)39||text[^1]!=(char)39)return false;
        var result=new StringBuilder();
        for(var index=1;index<text.Length-1;index++)
        {
            var character=text[index];
            if(character==(char)39){if(index+1>=text.Length-1||text[index+1]!=(char)39)return false;index++;}
            else if(character==(char)92&&!noBackslash)
            {
                if(++index>=text.Length-1)return false;
                if(escapedExpression&&text[index]==(char)92)
                {
                    // COLUMN_DEFAULT 再转义一次字面量：旧的反斜杠写成四次，控制转义写成两次。
                    if(index+2<text.Length-1&&text[index+1]=='\\'&&text[index+2]=='\\')index+=2;
                    else if(index+1<text.Length-1&&text[index+1] is 'n' or 'r' or 't' or 'b' or '0' or 'Z')index++;
                    else return false;
                }
                character=text[index] switch{(char)39=>(char)39,'"'=>'"','\\'=>'\\','n'=>'\n','r'=>'\r','t'=>'\t','b'=>'\b','0'=>'\0','Z'=>(char)26,_=>(char)0};
                if(character==(char)0&&text[index]!='0')return false;
            }
            result.Append(character);
        }
        value=result.ToString();
        return true;
    }

    /// <summary>十六进制值必须完整解码成 UTF-8，不用替代字符悄悄修复坏字节。</summary>
    private static bool TryReadHex(string literal, out string value)
    {
        value="";
        if(!MySqlBinaryDefault.TryNormalize(literal,out var normalized))return false;
        try
        {
            value=Utf8.GetString(Convert.FromHexString(normalized![2..^1]));
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }
}
