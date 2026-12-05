using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
namespace Metarill.Core.Cascades;

/// <summary>沿原Excel完整路径格式反查叶子；不把数字名称误当ID，不猜重复路径。</summary>
public static class CascadeTreeExcelPath
{
    /// <summary>不能无损表示的名称拒绝导出，避免重新导入时指向另一个节点。</summary>
    public static string Format(CascadeTreePath? path,string joiner)
    {
        if(string.IsNullOrEmpty(joiner)||path is null||path.Path.Count is 0 or >SelfTreeReader.MaximumDepth)throw new InvalidOperationException("级联路径无效，不能导出为可反查的完整路径。");
        if(path.Path.Any(node=>string.IsNullOrWhiteSpace(node.Name)||node.Name!=node.Name.Trim()||node.Name.Contains(joiner,StringComparison.Ordinal)))throw new InvalidOperationException("级联名称包含空白或路径分隔符，不能安全导出，请调整名称或分隔符。");
        var names = path.Path.Select(node => node.Name).ToArray();
        var text = string.Join(joiner, names);
        if (!text.Split(joiner, StringSplitOptions.None).SequenceEqual(names) || HasAmbiguousSplit(text, joiner, names))
            throw new InvalidOperationException("自树导出路径不能唯一还原原节点。");
        return text;
    }
    /// <summary>导出前逐条复用原路径解析，避免同父重名或数据库排序规则使单元格还原到别的节点。</summary>
    public static async Task<IReadOnlyDictionary<TKey,string>> FormatVerifiedAsync<TKey>(
        IReadOnlyDictionary<TKey,CascadeTreePath?> paths,string joiner,
        Func<string,CancellationToken,Task<string>> restore,CancellationToken cancellationToken=default) where TKey:notnull
    {
        var cells=new Dictionary<TKey,string>();
        var resolved=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var (key,path) in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text=Format(path,joiner);
            if(!resolved.TryGetValue(text,out var actual))
            {
                try { actual=await restore(text,cancellationToken); }
                catch(PageImportException error)when(error.IsInputError)
                {
                    throw new InvalidOperationException("自树导出路径不能唯一还原原节点。",error);
                }
                resolved.Add(text,actual);
            }
            if(!string.Equals(actual,Convert.ToString(key,CultureInfo.InvariantCulture),StringComparison.Ordinal))
                throw new InvalidOperationException("自树导出路径不能唯一还原原节点。");
            cells.Add(key,text);
        }
        return cells;
    }

    /// <summary>原分隔规则按完整分隔符切割、去首尾空白/空段，每一层都要求唯一可见候选。</summary>
    public static async Task<long> ResolveAsync(string text,string joiner,Func<string,long?,CancellationToken,Task<IReadOnlyList<CascadeTreeNode>>> find,CancellationToken cancellationToken=default)
    {
        var parts=Split(text,joiner);
        long? parent=null;var visited=new HashSet<long>();
        foreach(var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();var rows=await find(part,parent,cancellationToken);
            if(rows.Count!=1||rows[0].Id<=0||!visited.Add(rows[0].Id))throw PageImportException.Input(PageImportError.Relation);
            parent=rows[0].Id;
        }
        return parent!.Value;
    }

    /// <summary>文本节点键与名称分开处理，逐级复核返回的父键和业务键。</summary>
    public static async Task<string> ResolveTextAsync(string text,string joiner,
        Func<string,string?,CancellationToken,Task<IReadOnlyList<TextCascadeTreeNode>>> find,CancellationToken cancellationToken=default)
    {
        string? parent=null;
        var visited=new HashSet<string>(StringComparer.Ordinal);
        foreach(var part in Split(text,joiner))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows=await find(part,parent,cancellationToken);
            if(rows.Count!=1)throw PageImportException.Input(PageImportError.Relation);
            var node=rows[0];
            var actualParent=JavaWhitespace.IsBlank(node.ParentKey)?null:node.ParentKey;
            if(actualParent!=parent||node.Cursor<=0||JavaWhitespace.IsBlank(node.Key)||!visited.Add(node.Key))
                throw PageImportException.Input(PageImportError.Relation);
            parent=node.Key;
        }
        return parent!;
    }

    private static string[] Split(string text,string joiner)
    {
        if(string.IsNullOrEmpty(joiner))throw new InvalidOperationException("级联分隔符未配置。");
        var parts=text.Split(joiner,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(parts.Length is 0 or >SelfTreeReader.MaximumDepth || HasAmbiguousSplit(text, joiner, parts))
            throw PageImportException.Input(PageImportError.Relation);
        return parts;
    }

    /// <summary>按原规则修剪并忽略空段，仅当重叠分隔能得到另一条有效名称链时拒绝。</summary>
    private static bool HasAmbiguousSplit(string text, string joiner, IReadOnlyList<string?> expected)
    {
        if (!CrossTableExcelPath.HasOverlappingSeparators(text, joiner)) return false;

        // 同一位置只需记住深度和前缀是否相同，避免枚举全部重复分法。
        var pending = new Stack<(int Start, int Depth, bool Matches)>();
        var visited = new HashSet<(int Start, int Depth, bool Matches)>();
        pending.Push((0, 0, true));
        while (pending.TryPop(out var state))
        {
            if (!visited.Add(state)) continue;
            var (start, depth, matches) = state;
            var first = text.IndexOf(joiner, start, StringComparison.Ordinal);
            if (first < 0)
            {
                var last = AppendPart(text.Length);
                if (last.Depth is > 0 and <= SelfTreeReader.MaximumDepth && (!last.Matches || last.Depth != expected.Count))
                    return true;
                continue;
            }

            // 越过首处分隔符的末端会把完整分隔符留在名称里，只枚举与其重叠的切点。
            for (var cut = first; cut >= 0 && cut - first < joiner.Length;
                cut = text.IndexOf(joiner, cut + 1, StringComparison.Ordinal))
            {
                var next = AppendPart(cut);
                if (next.Depth <= SelfTreeReader.MaximumDepth)
                    pending.Push((cut + joiner.Length, next.Depth, next.Matches));
            }

            (int Depth, bool Matches) AppendPart(int end)
            {
                var part = text.AsSpan(start, end - start).Trim();
                if (part.IsEmpty) return (depth, matches);
                return (depth + 1, matches && depth < expected.Count && part.SequenceEqual(expected[depth].AsSpan()));
            }
        }
        return false;
    }
}
