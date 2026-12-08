using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
namespace Metarill.Generation;

/// <summary>详情只读条件的静态表达式及最小字段依赖；不把原元数据文本直接插入Vue脚本。</summary>
internal sealed partial record PageReadOnlyCompilation(string JavaScript,IReadOnlyList<ColumnModel> Dependencies,bool UsesObjectPaths,bool UsesBooleanOptions,bool UsesArrayLengths,bool UsesLogicalOperands,bool GuardsEvaluation,
    IReadOnlySet<string> ConstantDisplays,IReadOnlySet<string> ImplicitColumns)
{
    /// <summary>业务页用实际发布的简称类型求值，字段依赖仍保留原列归属。</summary>
    internal static PageReadOnlyCompilation? Compile(GenerationModel model, TableModel table, PageModel page) =>
        Compile(page, name => OriginalVisibilityCompilation.ImplicitDetailName(model, table, page, name),
            table.Source.IsFunctionTable == 1, fields => OriginalVisibilityCompilation.RuleTextDisplayColumns(model, table, page, fields));

    /// <summary>只绑定本页真实可读字段。JSON 对象路径与已声明数组的长度分别解析。</summary>
    internal static PageReadOnlyCompilation? Compile(PageModel page,Func<string,ColumnModel?>? implicitName=null,bool functionForm=false,
        Func<IEnumerable<ColumnModel>, IReadOnlySet<string>>? textDisplayColumns = null)
    {
        if(!page.Source.Extra.TryGetValue("readOnlyCondition",out var value)||value.ValueKind==JsonValueKind.Null)return null;
        if(value.ValueKind!=JsonValueKind.String)throw new InvalidOperationException("页面只读条件必须为字符串："+page.Source.Id);
        var source=value.GetString();if(string.IsNullOrWhiteSpace(source))return null;
        ReadOnlyConditionRule rule;
        try{rule=ReadOnlyConditionRule.Compile(source);}catch(ArgumentException error){throw new InvalidOperationException("页面只读条件不是已支持的受限表达式："+page.Source.Id,error);}
        var columns=new Dictionary<string,ColumnModel>(StringComparer.Ordinal);
        var displays=new HashSet<string>(StringComparer.Ordinal);
        var implicitColumns=new HashSet<string>(StringComparer.Ordinal);
        foreach(var field in rule.Fields)
        {
            var root=field.Split('.')[0];if(columns.ContainsKey(root))continue;
            var column=OriginalVisibilityCompilation.ResolveField(page,root);
            if(column is null&&field==root&&OriginalVisibilityCompilation.ResolveConstantDisplayField(page,root) is {} constant)
            {
                column=constant;
                displays.Add(root);
            }
            if(column is null&&implicitName?.Invoke(root) is {} relation)
            {
                column=relation;
                implicitColumns.Add(relation.Source.Id);
            }
            columns[root]=column??throw new InvalidOperationException($"只读条件必须引用本页唯一真实可读字段：{page.Source.Id}/{field}");
        }
        var textDisplays = textDisplayColumns?.Invoke(columns.Values);
        bool UsesTypedValue(string field) => !field.Contains('.') && !displays.Contains(field) &&
            textDisplays?.Contains(columns[field].Source.ColumnName) != true;
        bool UsesBooleanWireFormat(string field) => UsesTypedValue(field) && BackendRenderer.UsesBooleanOptionWireFormat(columns[field]);
        var paths = rule.Fields.Where(field => field.Contains('.')).Select((field,index) =>
        {
            var parts = field.Split('.');
            var column = columns[parts[0]];
            var arrayLength = column.IsJsonArray && parts.Length == 2 && parts[1] == "length" &&
                (!functionForm || !column.IsManagedMultiNames || implicitName?.Invoke(parts[0])?.Source.Id == column.Source.Id);
            if (displays.Contains(parts[0]) || !arrayLength && (column.IsJsonArray || !column.Source.LogicalType.Equals("json",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("只读条件的点路径必须引用 JSON 对象属性或已声明数组的 length："+page.Source.Id);
            var unselectedIsEmpty = functionForm && column.IsManagedMultiNames && arrayLength;
            return (Field:field, Local:"path"+index, Column:column, Keys:parts[1..], ArrayLength:arrayLength,
                UnselectedIsEmpty:unselectedIsEmpty);
        }).ToArray();
        var booleans = rule.Fields.Where(UsesBooleanWireFormat)
            .Select((field, index) => (Field: field, Local: "booleanOption" + index)).ToArray();
        var temporals=rule.Fields.Where(UsesTypedValue)
            .Select(field=>(Field:field,Clock:OriginalVisibilityCompilation.TimeIsClock(columns[field]),
                DateOnly:OriginalVisibilityCompilation.CalendarDateOnly(columns[field])))
            .Where(field=>field.Clock.HasValue||field.DateOnly.HasValue)
            .Select((field,index)=>(field.Field,field.Clock,field.DateOnly,Local:(field.Clock.HasValue?"timeField":"dateField")+index))
            .ToArray();
        var temporalBindings=temporals.ToDictionary(field=>field.Field,field=>field.Local,StringComparer.Ordinal);
        string BindField(string field)
        {
            if(field.Contains('.'))return paths.Single(path=>path.Field==field).Local;
            if(displays.Contains(field))return EntityAccess(field);
            if (UsesBooleanWireFormat(field))
                return booleans.Single(option => option.Field == field).Local;
            return EntityAccess(columns[field].JsonName);
        }
        bool IsInt64(string field) => UsesTypedValue(field) && columns[field].Type is ("long" or "long?");
        // JSON 叶值可能是高精度数字或文本，公共读取保留实际类型后交给精确比较器。
        bool IsObjectPath(string field) => paths.Any(path => path.Field == field && !path.ArrayLength);
        bool IsExactField(string field) => field.Contains('.') ||
            UsesTypedValue(field) && columns[field].Type is ("long" or "long?" or "decimal?");
        // 普通数值保持原回显类型，比较时使用与服务端相同的十进制转换。
        bool IsNativeNumberField(string field) => UsesTypedValue(field) && columns[field].Type is ("int?" or "double?");
        var numbers = rule.UsesNumericLiterals || rule.Fields.Any(field => IsExactField(field) || IsNativeNumberField(field));
        var typedRuntime=temporals.Length>0?"yzp.readOnlyValues":"yzp.readOnlyNumbers";
        var usesLogicalOperands = false;
        var usesScalarComparisons = false;
        var javascript = rule.ToJavaScript(BindField, field =>
        {
            if (temporalBindings.TryGetValue(field, out var temporal)) return temporal;
            if (IsObjectPath(field)) return BindField(field);
            return IsExactField(field) ? $"{typedRuntime}.from({BindField(field)}{(IsInt64(field) ? ",true" : "")})" : null;
        }, typedRuntime, IsNativeNumberField, (left, right, whenTruthy) =>
        {
            usesLogicalOperands = true;
            return $"this.originalReadOnlyLogical({left},() => ({right}),{(whenTruthy ? "true" : "false")})";
        }, (operation, left, right) =>
        {
            // 两个操作数只生成一次，避免嵌套条件重复展开。新建表单继续使用原 JS 比较。
            usesScalarComparisons = true;
            return $"((leftValue,rightValue) => this.id ? yzp.readOnlyNumbers.compare({JsonSerializer.Serialize(operation)},leftValue,rightValue) : leftValue {operation} rightValue)({left},{right})";
        });
        if(paths.Length>0)
        {
            // 已保存记录缺少条件值时维持只读；新增仍能输入对象，显式 null 保留原比较语义。
            var parameters=string.Join(",",paths.Select(path=>path.Local));
            var missing=string.Join(" || ",paths.Select(path=>path.Local+" === undefined"));
            var bindings=paths.Select(path => path.ArrayLength
                ? "this.originalReadOnlyArrayLength("+JsonSerializer.Serialize(path.Column.JsonName)+(path.UnselectedIsEmpty?",true":"")+")"
                : "this.originalReadOnlyPath("+JsonSerializer.Serialize(path.Column.JsonName)+","+JsonSerializer.Serialize(path.Keys)+")");
            javascript="(("+parameters+") => (Boolean(this.id) && ("+missing+")) || ("+javascript+"))("+string.Join(",",bindings)+")";
        }
        if (booleans.Length > 0)
        {
            // 按底层布尔类型比较。先读取全部依赖，使无效回显不能被短路分支忽略。
            var parameters = string.Join(",", booleans.Select(option => option.Local));
            var bindings = booleans.Select(option => "this.originalReadOnlyBoolean(" + EntityAccess(columns[option.Field].JsonName) + ")");
            javascript = "((" + parameters + ") => (" + javascript + "))(" + string.Join(",", bindings) + ")";
        }
        if(temporals.Length>0)
        {
            // 在条件求值前验证已保存记录的日期和时间。新增页尚未填写的字段按空值参与判断。
            var parameters=string.Join(",",temporals.Select(field=>field.Local));
            var bindings=temporals.Select(field=>
            {
                var access=BindField(field.Field);
                var valueExpression=$"this.id ? {access} : ({access} ?? null)";
                return field.Clock is {} clock
                    ? $"{typedRuntime}.time({valueExpression},{(clock?"true":"false")})"
                    : $"{typedRuntime}.{(field.DateOnly==false?"dateTime":"date")}({valueExpression})";
            });
            javascript="(("+parameters+") => ("+javascript+"))("+string.Join(",",bindings)+")";
        }
        var guardsEvaluation = numbers || booleans.Length > 0 || temporals.Length > 0 || usesLogicalOperands || usesScalarComparisons;
        if (guardsEvaluation) javascript = "this.originalCheckedReadOnly(() => (" + javascript + "))";
        var scalarEchoes = rule.Fields.Where(field => !field.Contains('.'))
            .Select(field => displays.Contains(field) ? field : columns[field].JsonName)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (scalarEchoes.Length > 0)
        {
            // 已保存记录的条件依赖须完整回显，包括短路分支。显式 null 仍按原表达式计算。
            // 先读取字段值，Vue 才能在缺少的字段补齐后重新求值。
            var missing = JsonSerializer.Serialize(scalarEchoes) +
                ".some(field => this.entity[field] === undefined || !Object.prototype.hasOwnProperty.call(this.entity, field))";
            javascript = "((Boolean(this.id) && ("+missing+")) || ("+javascript+"))";
        }
        return new(javascript,Array.AsReadOnly(columns.Values.Distinct().ToArray()),paths.Any(path=>!path.ArrayLength),booleans.Length>0,paths.Any(path=>path.ArrayLength),usesLogicalOperands,guardsEvaluation,displays,implicitColumns);
    }

    private static string EntityAccess(string name) =>
        PlainProperty().IsMatch(name) ? "this.entity." + name : "this.entity[" + JsonSerializer.Serialize(name) + "]";
    /// <summary>已有普通字段继续保持原点号访问；其它合法JSON属性采用固定转义括号，不能生成脚本语法。</summary>
    [GeneratedRegex("^[A-Za-z_$][A-Za-z0-9_$]*$",RegexOptions.CultureInvariant)]private static partial Regex PlainProperty();
}
