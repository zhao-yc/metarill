using System.Linq.Expressions;
using System.Reflection;
using FreeSql;
using FreeSql.DataAnnotations;
using Metarill.Core.Metadata;
using MySqlConnector;

namespace Metarill.Data.Queries;

/// <summary>固定映射字符串及名称数组的参数化谓词；不接受客户端表名、列名或SQL。</summary>
public static class JsonArrayNameQuery
{
    /// <summary>以强类型直接属性保留ORM别名和既有范围，关键词仅按字面子串参数化。</summary>
    public static ISelect<T> ApplyJsonArrayAnyLike<T>(DatabaseSession session, ISelect<T> query, Expression<Func<T, string?>> storageColumn, string keyword) where T : class
        => ApplyNameLike(session, query, storageColumn, keyword, true);

    /// <summary>数据库复选原单ID筛选按数组成员精确相等，不把序列化JSON当子串搜索。</summary>
    public static ISelect<T> ApplyJsonArrayHasId<T>(DatabaseSession session,ISelect<T> query,Expression<Func<T,string?>> storageColumn,long id) where T:class
    {
        if(id<=0)throw new ArgumentException("复选筛选ID必须为正整数。",nameof(id));
        return ApplyIdMember(session,query,storageColumn,nameof(DatabaseFunctions.HasId),id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>原显式复选匹配任一精确 ID，全部选择值只占一个 JSON 参数。</summary>
    public static ISelect<T> ApplyJsonArrayHasAnyId<T>(DatabaseSession session,ISelect<T> query,Expression<Func<T,string?>> storageColumn,
        IReadOnlyList<long> ids) where T:class
    {
        ArgumentNullException.ThrowIfNull(ids);
        if(ids.Count==0||ids.Count>Metarill.Core.Contracts.DatabaseCheckboxValue.MaximumItems||ids.Any(id=>id<=0))
            throw new ArgumentException("复选筛选ID数组必须包含有界的正整数。",nameof(ids));
        var selected=System.Text.Json.JsonSerializer.Serialize(ids.Select(id=>id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return ApplyIdMember(session,query,storageColumn,nameof(DatabaseFunctions.HasAnyId),selected);
    }

    /// <summary>单值和数组成员共用同一ORM直接物理列证明。</summary>
    private static ISelect<T> ApplyIdMember<T>(DatabaseSession session,ISelect<T> query,Expression<Func<T,string?>> storageColumn,
        string method,string value) where T:class
    {
        ArgumentNullException.ThrowIfNull(session);ArgumentNullException.ThrowIfNull(query);ArgumentNullException.ThrowIfNull(storageColumn);
        if(!string.Equals(session.Provider.Name,"mysql",StringComparison.OrdinalIgnoreCase)||session.Orm.Ado.DataType!=DataType.MySql)throw new NotSupportedException("当前数据库尚未实现复选成员筛选。");
        if(storageColumn.Body is not MemberExpression{Expression:ParameterExpression parameter,Member:PropertyInfo property}||parameter!=storageColumn.Parameters[0]||property.PropertyType!=typeof(string)||property.GetMethod is not{IsStatic:false,IsPublic:true})throw new ArgumentException("复选存储列必须是已映射直接字符串属性。",nameof(storageColumn));
        var table=session.Orm.CodeFirst.GetTableByEntity(typeof(T));
        if(table is null||!table.ColumnsByCs.TryGetValue(property.Name,out var mapped)||mapped.Attribute.IsIgnore)throw new ArgumentException("复选存储列没有实体映射。",nameof(storageColumn));
        MetadataValidation.RequireIdentifier(mapped.Attribute.Name);
        var call=Expression.Call(typeof(DatabaseFunctions).GetMethod(method)!,storageColumn.Body,Expression.Constant(value));
        return query.Where(Expression.Lambda<Func<T,bool>>(call,storageColumn.Parameters));
    }

    /// <summary>对已校验的物理数组做二进制 ID 比较。多选参数仅绑定一个 JSON 数组。</summary>
    internal static string ArrayMemberSql(string array, string parameter, bool matchAny = false)
    {
        const string members = "'$[*]' COLUMNS(member_id VARCHAR(32) PATH '$' NULL ON ERROR)";
        var comparison = matchAny
            ? $" IN (SELECT CAST(selected_ids.member_id AS BINARY) FROM JSON_TABLE({parameter}, {members}) selected_ids)"
            : $"=CAST({parameter} AS BINARY)";
        return $"((SELECT 1 FROM JSON_TABLE({array}, {members}) checkbox_ids WHERE CAST(checkbox_ids.member_id AS BINARY){comparison} LIMIT 1) IS NOT NULL)";
    }

    /// <summary>名称字面搜索与原文本模式共用固定映射边界，模式只能由服务端方法决定。</summary>
    internal static ISelect<T> ApplyNameLike<T, TValue>(DatabaseSession session, ISelect<T> query, Expression<Func<T, TValue>> storageColumn, string keyword, bool jsonArray, bool preservePattern = false, string? labelType = null) where T : class
    {
        if(jsonArray&&preservePattern)throw new ArgumentException("数组名称不接受普通文本模式。",nameof(preservePattern));
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(storageColumn);
        ArgumentNullException.ThrowIfNull(keyword);
        if (preservePattern?StringNameQuery.IsPatternBlank(keyword):string.IsNullOrWhiteSpace(keyword)) throw new ArgumentException("名称关键词不能为空白。", nameof(keyword));
        if (!string.Equals(session.Provider.Name, "mysql", StringComparison.OrdinalIgnoreCase) || session.Orm.Ado.DataType != DataType.MySql)
            throw new NotSupportedException("当前数据库尚未实现名称字面筛选。");
        var storageType = typeof(TValue);
        var integerLike = storageType == typeof(int?) ? nameof(DatabaseFunctions.Integer32Like) :
            storageType == typeof(long?) ? nameof(DatabaseFunctions.Integer64Like) : null;
        var idPattern = storageType == typeof(long) && preservePattern;
        var typedStorage = labelType switch
        {
            "bool" => typeof(bool?),
            "decimal" => typeof(decimal?),
            "double" => typeof(double?),
            "date" or "datetime" => typeof(DateTime?),
            "time" => typeof(TimeSpan?),
            _ => null
        };
        if (labelType is not null && (typedStorage != storageType || jsonArray || preservePattern) ||
            labelType is null && storageType != typeof(string) && !idPattern && (integerLike is null || jsonArray || preservePattern))
            throw new ArgumentException("名称类型须与已映射的标量属性一致。", nameof(storageColumn));
        // 列必须来自实体映射，避免方法或导航借用源表别名。
        if (storageColumn.Body is not MemberExpression { Expression: ParameterExpression parameter, Member: PropertyInfo property } ||
            parameter != storageColumn.Parameters[0] || property.PropertyType != storageType || property.GetMethod is not { IsStatic: false, IsPublic: true })
            throw new ArgumentException("名称存储列必须是已映射实体的直接属性。", nameof(storageColumn));
        var table = session.Orm.CodeFirst.GetTableByEntity(typeof(T));
        if (table is null || !table.ColumnsByCs.TryGetValue(property.Name, out var mapped) || mapped.Attribute.IsIgnore)
            throw new ArgumentException("名称存储列没有实体映射。", nameof(storageColumn));
        MetadataValidation.RequireIdentifier(mapped.Attribute.Name);
        var pattern = preservePattern?"%"+keyword+"%":"%" + keyword.Replace("!", "!!", StringComparison.Ordinal).Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal) + "%";
        var function = idPattern ? nameof(DatabaseFunctions.IdPatternLike)
            : integerLike ?? (preservePattern ? nameof(DatabaseFunctions.ScalarPatternLike) :
                jsonArray ? nameof(DatabaseFunctions.AnyLike) : nameof(DatabaseFunctions.ScalarLike));
        var call = labelType is null
            ? Expression.Call(typeof(DatabaseFunctions).GetMethod(function)!, storageColumn.Body, Expression.Constant(pattern))
            : Expression.Call(typeof(DatabaseFunctions).GetMethod(nameof(DatabaseFunctions.TypedLike))!.MakeGenericMethod(storageType),
                storageColumn.Body, Expression.Constant(labelType), Expression.Constant(pattern));
        return query.Where(Expression.Lambda<Func<T, bool>>(call, storageColumn.Parameters));
    }

    /// <summary>通过FreeSql公开解析合同取得真实列与别名，方言只拼固定结构且所有值独立绑定。</summary>
    [ExpressionCall]
    private static class DatabaseFunctions
    {
        private static readonly ThreadLocal<ExpressionCallContext> context = new();

        /// <summary>JSON字符串及精确整数成员共用十进制文本比较，异常历史结构不匹配。</summary>
        public static bool HasId(string? document,[RawValue] string id)
        {
            var call=context.Value??throw new InvalidOperationException("JSON成员谓词只能用于数据库表达式。");
            if(call.DataType!=DataType.MySql)throw new NotSupportedException("当前数据库尚未实现复选成员筛选。");
            var column=call.ParsedContent[nameof(document)];var name="mt_json_id_"+Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name,MySqlDbType.VarChar){Value=id});
            var array=$"CASE WHEN JSON_VALID({column})=1 THEN CASE WHEN JSON_TYPE({column})='ARRAY' AND JSON_DEPTH({column})<=2 THEN {column} ELSE '[]' END ELSE '[]' END";
            // 与非冗余计划共用有界标量形式，避免WHERE EXISTS对不同来源数组产生漏判。
            call.Result=$"((SELECT 1 FROM JSON_TABLE({array},'$[*]' COLUMNS(member_id VARCHAR(32) PATH '$' NULL ON ERROR)) checkbox_ids WHERE CAST(checkbox_ids.member_id AS BINARY)=CAST(@{name} AS BINARY) LIMIT 1) IS NOT NULL)";
            return false;
        }

        /// <summary>显式复选复用固定读取的二进制数组成员比较。</summary>
        public static bool HasAnyId(string? document,[RawValue] string selected)
        {
            var call=context.Value??throw new InvalidOperationException("JSON成员谓词只能用于数据库表达式。");
            if(call.DataType!=DataType.MySql)throw new NotSupportedException("当前数据库尚未实现复选成员筛选。");
            var column=call.ParsedContent[nameof(document)];var name="mt_json_ids_"+Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name,MySqlDbType.LongText){Value=selected});
            var array=$"CASE WHEN JSON_VALID({column})=1 THEN CASE WHEN JSON_TYPE({column})='ARRAY' AND JSON_DEPTH({column})<=2 THEN {column} ELSE '[]' END ELSE '[]' END";
            call.Result=ArrayMemberSql(array,"@"+name,matchAny:true);
            return false;
        }

        /// <summary>原普通文本使用数据库LIKE默认模式，保留%/_与会话反斜杠规则，不拼接输入文本。</summary>
        public static bool ScalarPatternLike(string? document, [RawValue] string pattern) => ApplyScalarPattern(pattern);

        /// <summary>MySQL 的 BIGINT LIKE 自行以十进制文本比较，参数保持原文本模式。</summary>
        public static bool IdPatternLike(long document, [RawValue] string pattern) => ApplyScalarPattern(pattern);

        private static bool ApplyScalarPattern(string pattern)
        {
            var call=context.Value??throw new InvalidOperationException("文本模式只能用于数据库表达式。");
            if(call.DataType!=DataType.MySql)throw new NotSupportedException("当前数据库尚未实现原文本模式筛选。");
            var column=call.ParsedContent["document"];var name="mt_text_pattern_"+Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name,MySqlDbType.LongText){Value=pattern});
            call.Result=$"({column} LIKE @{name})";return false;
        }

        /// <summary>标量名称必须用列LIKE保留其真实比较规则，不能以INSTR/Contains代替旧LIKE的重音语义。</summary>
        public static bool ScalarLike(string? document, [RawValue] string pattern)
        {
            var call = context.Value ?? throw new InvalidOperationException("名称谓词只能用于数据库表达式。");
            if (call.DataType != DataType.MySql) throw new NotSupportedException("当前数据库尚未实现名称字面筛选。");
            var column = call.ParsedContent[nameof(document)];
            var name = "mt_scalar_name_" + Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name, MySqlDbType.LongText) { Value = pattern });
            call.Result = $"({column} LIKE @{name} ESCAPE '!')";
            return false;
        }

        /// <summary>保留 int32 缓存映射，将关键词作为独立参数绑定。</summary>
        public static bool Integer32Like(int? document, [RawValue] string pattern) => IntegerLike(pattern);

        /// <summary>保留 int64 缓存映射，十进制文本比较避免高位编号失真。</summary>
        public static bool Integer64Like(long? document, [RawValue] string pattern) => IntegerLike(pattern);

        /// <summary>只转换数据库列，关键词沿相同的字面转义规则绑定。</summary>
        private static bool IntegerLike(string pattern)
        {
            var call = context.Value ?? throw new InvalidOperationException("整数名称谓词只能用于数据库表达式。");
            if (call.DataType != DataType.MySql) throw new NotSupportedException("当前数据库尚未实现整数名称筛选。");
            var column = call.ParsedContent["document"];
            var name = "mt_integer_name_" + Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name, MySqlDbType.LongText) { Value = pattern });
            call.Result = $"(CAST({column} AS CHAR) LIKE @{name} ESCAPE '!')";
            return false;
        }

        /// <summary>缓存名称沿格式化规则搜索，使用 ORM 的实际列别名和独立关键词参数。</summary>
        public static bool TypedLike<TValue>(TValue document, [RawValue] string kind, [RawValue] string pattern)
        {
            var call = context.Value ?? throw new InvalidOperationException("名称谓词只能用于数据库表达式。");
            if (call.DataType != DataType.MySql) throw new NotSupportedException("当前数据库尚未实现名称字面筛选。");
            var column = call.ParsedContent[nameof(document)];
            var name = "mt_typed_name_" + Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name, MySqlDbType.LongText) { Value = pattern });
            call.Result = $"({MySqlMultiValueLabel.Text(column,kind)} LIKE @{name} ESCAPE '!')";
            return false;
        }

        /// <summary>仅在ORM解析中执行；非法、非数组、嵌套非空结构按异常历史数据整行不匹配。</summary>
        public static bool AnyLike(string? document, [RawValue] string pattern)
        {
            var call = context.Value ?? throw new InvalidOperationException("JSON名称数组谓词只能用于数据库表达式。");
            if (call.DataType != DataType.MySql) throw new NotSupportedException("当前数据库尚未实现名称字面筛选。");
            var column = call.ParsedContent[nameof(document)];
            // 每次解析独立命名，与既有筛选、多个名称谓词及Count/Page重用互不覆盖。
            var name = "mt_json_name_" + Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name, MySqlDbType.LongText) { Value = pattern });
            var array = $"CASE WHEN JSON_VALID({column}) = 1 THEN CASE WHEN JSON_TYPE({column}) = 'ARRAY' AND JSON_DEPTH({column}) <= 2 THEN {column} ELSE '[]' END ELSE '[]' END";
            // 用固定物理列的零长度片段使模式继承实际列collation；不读运行时元数据，不猜默认排序规则。
            call.Result = $"(JSON_SEARCH({array}, 'one', CONCAT(LEFT({column}, 0), @{name}), '!', '$[*]') IS NOT NULL)";
            return false;
        }
    }
}
