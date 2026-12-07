using System.Linq.Expressions;
using FreeSql;

namespace Metarill.Data.Queries;

/// <summary>固定标量字符串LIKE；原文本模式和已确认的名称字面搜索分别调用。</summary>
public static class StringNameQuery
{
    /// <summary>普通文本沿用原Java StringUtils.isBlank的UTF-16空白集合；不把NBSP／NEL等当作可省略输入。</summary>
    public static bool IsPatternBlank(string? value)
    {
        if(value is null)return true;
        foreach(var character in value)
            if(character is not(>='\u0009' and <='\u000d' or >='\u001c' and <='\u0020' or '\u1680' or >='\u2000' and <='\u2006' or >='\u2008' and <='\u200a' or '\u2028' or '\u2029' or '\u205f' or '\u3000'))return false;
        return true;
    }

    /// <summary>原普通文本筛选保留LIKE通配、反斜杠及列排序规则；关键词只绑定参数，不作为SQL。</summary>
    public static ISelect<T> ApplyPattern<T>(DatabaseSession session,ISelect<T> query,Expression<Func<T,string?>> storageColumn,string keyword) where T:class
        => JsonArrayNameQuery.ApplyNameLike(session,query,storageColumn,keyword,false,true);

    /// <summary>仅在原编号文本输入框启用。库内仍保存 BIGINT，按 MySQL 的原 LIKE 规则比较。</summary>
    public static ISelect<T> ApplyIdPattern<T>(DatabaseSession session, ISelect<T> query, Expression<Func<T, long>> storageColumn, string keyword) where T : class
        => JsonArrayNameQuery.ApplyNameLike(session, query, storageColumn, keyword, false, preservePattern: true);

    /// <summary>固定映射列直接参与LIKE，继承实际列排序规则，关键词与数组名称使用相同参数化转义。</summary>
    public static ISelect<T> ApplyLike<T>(DatabaseSession session, ISelect<T> query, Expression<Func<T, string?>> storageColumn, string keyword) where T : class
        => JsonArrayNameQuery.ApplyNameLike(session, query, storageColumn, keyword, false);

    /// <summary>整数名称缓存按十进制文本匹配字面关键词，保持原整数属性和查询别名。</summary>
    public static ISelect<T> ApplyIntegerLike<T, TInteger>(DatabaseSession session, ISelect<T> query,
        Expression<Func<T, TInteger?>> storageColumn, string keyword) where T : class where TInteger : struct
        => JsonArrayNameQuery.ApplyNameLike(session, query, storageColumn, keyword, false);

    /// <summary>按已声明的日期、数值或布尔格式匹配物理名称缓存。</summary>
    public static ISelect<T> ApplyTypedLike<T, TValue>(DatabaseSession session, ISelect<T> query,
        Expression<Func<T, TValue>> storageColumn, string logicalType, string keyword) where T : class
        => JsonArrayNameQuery.ApplyNameLike(session, query, storageColumn, keyword, false, labelType:logicalType);
}
