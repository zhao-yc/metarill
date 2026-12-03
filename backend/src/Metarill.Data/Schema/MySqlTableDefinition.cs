namespace Metarill.Data.Schema;

/// <summary>只归一 InnoDB 建表快照中的当前自增计数，保留真实结构及字面量。</summary>
internal static class MySqlTableDefinition
{
    internal const string AutoIncrementOption = " AUTO_INCREMENT=";

    /// <summary>先定位 SHOW CREATE 的表定义闭括号，再识别服务端输出的引擎和计数选项。</summary>
    internal static string WithoutAutoIncrementCounter(string ddl, string? sqlMode)
    {
        const string engine = " ENGINE=InnoDB";
        var modes = sqlMode?.Split(',') ?? [];
        var backslashEscapes = !NoBackslashEscapes(sqlMode);
        var ansiQuotes = modes.Contains("ANSI_QUOTES", StringComparer.Ordinal);
        var depth = 0;
        for (var index = 0; index < ddl.Length; index++)
        {
            var value = ddl[index];
            if (value is '\'' or '"' or '`')
            {
                index = EndOfQuotedToken(ddl, index, backslashEscapes && (value == '\'' || (value == '"' && !ansiQuotes)));
                continue;
            }
            if (value == '(') depth++;
            if (value != ')') continue;
            if (depth == 0) return ddl;
            if (--depth != 0) continue;
            var options = ddl.AsSpan(index + 1);
            if (!options.StartsWith(engine + AutoIncrementOption, StringComparison.OrdinalIgnoreCase)) return ddl;
            var start = index + 1 + engine.Length;
            var afterOption = start + AutoIncrementOption.Length;
            var end = afterOption;
            while (end < ddl.Length && char.IsAsciiDigit(ddl[end])) end++;
            if (end == afterOption || end < ddl.Length && !char.IsWhiteSpace(ddl[end])) return ddl;
            return ddl.Remove(start, end - start);
        }
        return ddl;
    }

    internal static bool NoBackslashEscapes(string? sqlMode) =>
        sqlMode?.Split(',').Contains("NO_BACKSLASH_ESCAPES", StringComparer.Ordinal) == true;

    /// <summary>字面量可含闭括号和伪表选项。双写定界符及会话允许的反斜杠转义都属于正文。</summary>
    private static int EndOfQuotedToken(string ddl, int start, bool backslashEscapes)
    {
        var quote = ddl[start];
        for (var index = start + 1; index < ddl.Length; index++)
        {
            if (backslashEscapes && ddl[index] == '\\') { index++; continue; }
            if (ddl[index] != quote) continue;
            if (index + 1 == ddl.Length || ddl[index + 1] != quote) return index;
            index++;
        }
        return ddl.Length;
    }
}
