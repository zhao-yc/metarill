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

    /// <summary>按表定义的一级分隔符定位实际列，跳过其它列名、注释和括号里的同形文字。</summary>
    internal static string? ColumnDefinition(string ddl, string column, string? sqlMode)
    {
        var name = "`" + column.Replace("`", "``", StringComparison.Ordinal) + "`";
        var start = -1;
        var depth = 0;
        var escapes = !NoBackslashEscapes(sqlMode);
        var ansiQuotes = sqlMode?.Split(',').Contains("ANSI_QUOTES", StringComparer.Ordinal) == true;
        for (var index = 0; index < ddl.Length; index++)
        {
            var character = ddl[index];
            if (character is '\'' or '"' or '`')
            {
                index = EndOfQuotedToken(ddl, index, escapes && (character == '\'' || character == '"' && !ansiQuotes));
                continue;
            }
            if (depth == 1 && character is ',' or ')')
            {
                var definition = ddl.AsSpan(start, index - start).Trim();
                if (definition.StartsWith(name, StringComparison.Ordinal) &&
                    definition.Length > name.Length && char.IsWhiteSpace(definition[name.Length]))
                    return definition[name.Length..].TrimStart().ToString();
                if (character == ')') return null;
                start = index + 1;
            }
            else if (character == '(')
            {
                if (depth == 0) start = index + 1;
                depth++;
            }
            else if (character == ')') depth--;
        }
        return null;
    }

    /// <summary>从用于核验的 CREATE 定义中移除指定列，保留引号内正文和其它一级定义。</summary>
    internal static string WithoutColumns(string ddl, IReadOnlySet<string> columns, bool noBackslashEscapes)
    {
        var remaining = new HashSet<string>(columns.Select(column => "`" + column.Replace("`", "``", StringComparison.Ordinal) + "`"),
            StringComparer.Ordinal);
        var entries = new List<string>();
        var depth = 0;
        var body = -1;
        var start = -1;
        for (var index = 0; index < ddl.Length; index++)
        {
            var character = ddl[index];
            if (character is '\'' or '"' or '`')
            {
                index = EndOfQuotedToken(ddl, index, !noBackslashEscapes && character != '`');
                continue;
            }
            if (depth == 1 && character is ',' or ')')
            {
                var definition = ddl[start..index].Trim();
                var nameEnd = definition.StartsWith('`') ? EndOfQuotedToken(definition, 0, false) : -1;
                if (nameEnd < 0 || nameEnd >= definition.Length || !remaining.Remove(definition[..(nameEnd + 1)]))
                    entries.Add(definition);
                if (character == ')')
                {
                    if (remaining.Count != 0) break;
                    return ddl[..(body + 1)] + string.Join(",\n", entries) + ddl[index..];
                }
                start = index + 1;
            }
            else if (character == '(')
            {
                if (depth == 0) { body = index; start = index + 1; }
                depth++;
            }
            else if (character == ')') depth--;
        }
        throw new InvalidOperationException("无法从原表定义中核验指定变更列。");
    }

    /// <summary>字面量可含闭括号和伪表选项。双写定界符及会话允许的反斜杠转义都属于正文。</summary>
    internal static int EndOfQuotedToken(string ddl, int start, bool backslashEscapes)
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
