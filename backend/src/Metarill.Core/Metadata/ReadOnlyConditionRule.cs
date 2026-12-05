using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>发布时编译原Java受限只读条件；只读已装载记录，不执行JavaScript、方法或赋值。</summary>
public sealed partial class ReadOnlyConditionRule
{
    private static readonly string[] CalendarTickFormats = ["yyyy-MM-dd'T'HH:mm:ss.fffffff", "yyyy-MM-dd HH:mm:ss.fffffff"];
    private readonly Node root;
    private ReadOnlyConditionRule(Node root,IEnumerable<string> fields){this.root=root;Fields=Array.AsReadOnly(fields.Distinct(StringComparer.Ordinal).ToArray());}
    public IReadOnlyList<string> Fields {get;}

    /// <summary>数值词元可与文本或布尔值比较。生成页面按原十进制规则解释这些操作数。</summary>
    public bool UsesNumericLiterals => ContainsNumericLiteral(root, exactOnly: false);

    /// <summary>确认是否有无法通过 JavaScript Number 无损往返的数值字面量。</summary>
    public bool RequiresExactNumericLiterals => ContainsNumericLiteral(root, exactOnly: true);

    private static bool ContainsNumericLiteral(Node node, bool exactOnly) => node switch
    {
        Literal literal => literal.NumberText is not null && (!exactOnly || literal.RequiresExactNumber),
        Not not => ContainsNumericLiteral(not.Value, exactOnly),
        Binary binary => ContainsNumericLiteral(binary.Left, exactOnly) || ContainsNumericLiteral(binary.Right, exactOnly),
        _ => false
    };
    /// <summary>完整消费语法并收集固定字段；即使布尔分支将短路，也不能藏入脚本或反射属性。</summary>
    public static ReadOnlyConditionRule Compile(string? source)
    {
        if(source is null||JavaWhitespace.IsBlank(source))return new(new Literal(false),[]);
        if(source.Length>4096)throw Invalid();
        var parser=new Parser(source);var expression=parser.Or();if(parser.Current.Kind!="end")throw Invalid();
        return new(expression,parser.Fields);
    }
    /// <summary>每次使用服务端原记录重新求值；字段缺失、对象转换及非有限值均拒绝，不默认成可写。</summary>
    public bool IsReadOnly(IReadOnlyDictionary<string,object?> record)=>Truth(root.Evaluate(record));

    /// <summary>预先验证已发布的日历及时间字段，缺失或无效的已存值不能因逻辑短路变成可写。</summary>
    public bool IsReadOnly(IReadOnlyDictionary<string,object?> record,IReadOnlyDictionary<string,bool> timeFields,
        IReadOnlyDictionary<string,bool>? calendarFields=null)
    {
        Dictionary<string,object?>? typed=null;
        foreach(var field in Fields)
        {
            var isTime=timeFields.TryGetValue(field,out var clock);
            var dateOnly=false;
            var isCalendar=calendarFields?.TryGetValue(field,out dateOnly)==true;
            if(!isTime&&!isCalendar)continue;
            if(!record.TryGetValue(field,out var value))throw Invalid();
            var raw=Unwrap(value);
            if(raw is null or "")continue;
            if(raw is not string text)throw Invalid();
            object operand;
            if(isTime&&ClockTimeValue.RuleNanoseconds(text,clock) is {} nanos)
                operand=new TimeOperand(text,clock,nanos);
            else if(isCalendar&&TryCalendar(text,dateOnly,out var calendar))
                operand=new CalendarOperand(text,calendar,dateOnly);
            else if(isCalendar&&!dateOnly&&HasCalendarOffset(text))
                continue;
            else
                throw Invalid();
            (typed??=new(record,StringComparer.Ordinal))[field]=operand;
        }
        return IsReadOnly(typed??record);
    }
    /// <summary>只把已编译语法树输出为静态JS表达式；字段由生成器固定绑定，不重新执行或拼入原条件文本。</summary>
    public string ToJavaScript(Func<string,string> bindField) => ToJavaScript(bindField,_=>false,(_,_,_)=>throw Invalid());

    /// <summary>已知底层为整数的字段在 Web 上可能是字符串；这类比较保留字面量精度并交给生成的比较器。</summary>
    public string ToJavaScript(Func<string,string> bindField,Func<string,bool> isIntegerField,Func<string,string,string,string> renderIntegerComparison) =>
        ToJavaScript(bindField,isIntegerField,_=>false,bindField,renderIntegerComparison);

    /// <summary>高精度数值和普通数值字段相比较时，使用原十进制字面量和明确的字段绑定。</summary>
    public string ToJavaScript(Func<string,string> bindField,Func<string,bool> isExactField,Func<string,bool> isNativeNumberField,
        Func<string,string> bindNumberField,Func<string,string,string,string> renderNumberComparison)
    {
        ArgumentNullException.ThrowIfNull(bindField);
        return Render(root);
        string Render(Node node)=>node switch
        {
            Literal {NumberText:{} number}=>JavaScriptNumber(number),
            Literal literal=>JsonSerializer.Serialize(literal.Value),
            Field field=>bindField(field.Name),
            Not not=>"(!"+Render(not.Value)+")",
            Binary binary when binary.Operation is not("&&" or "||")&&
                (ExactField(binary.Left)&&NumericOperand(binary.Right)||ExactField(binary.Right)&&NumericOperand(binary.Left))
                =>renderNumberComparison(binary.Operation,ExactOperand(binary.Left),ExactOperand(binary.Right)),
            Binary binary=>"("+Render(binary.Left)+" "+binary.Operation+" "+Render(binary.Right)+")",
            _=>throw Invalid()
        };

        bool ExactField(Node node)=>node is Field field&&isExactField(field.Name);
        bool NumericOperand(Node node)=>node is Literal {NumberText:not null}||
            node is Field field&&(isExactField(field.Name)||isNativeNumberField(field.Name));
        string ExactOperand(Node node)=>node switch
        {
            Literal {NumberText:{} number}=>JsonSerializer.Serialize(JavaScriptNumber(number)),
            Field field=>bindNumberField(field.Name),
            _=>throw Invalid()
        };
    }

    /// <summary>保留已绑定的精确数值、日期和时间类型，并返回逻辑表达式选中的实际操作数。</summary>
    public string ToJavaScript(Func<string,string> bindField, Func<string,string?> bindExactField, string numberRuntime) =>
        ToJavaScript(bindField, bindExactField, numberRuntime, null);

    /// <summary>同时识别普通数值列时，比较使用十进制转换，普通字段继续使用原回显。</summary>
    public string ToJavaScript(Func<string,string> bindField, Func<string,string?> bindExactField, string numberRuntime,
        Func<string,bool>? isNativeNumberField) =>
        ToJavaScript(bindField, bindExactField, numberRuntime, isNativeNumberField, null);

    /// <summary>详情生成器可以绑定同一逻辑表达式的已存记录和新建表单求值方式。</summary>
    public string ToJavaScript(Func<string,string> bindField, Func<string,string?> bindExactField, string numberRuntime,
        Func<string,bool>? isNativeNumberField, Func<string,string,bool,string>? renderLogical) =>
        ToJavaScript(bindField, bindExactField, numberRuntime, isNativeNumberField, renderLogical, null);

    /// <summary>详情也可绑定未声明精确类型的比较，使已存记录执行原服务端的标量转换。</summary>
    public string ToJavaScript(Func<string,string> bindField, Func<string,string?> bindExactField, string numberRuntime,
        Func<string,bool>? isNativeNumberField, Func<string,string,bool,string>? renderLogical,
        Func<string,string,string,string>? renderScalarComparison)
    {
        var expression = Render(root);
        return UsesTypedOperand(root) ? $"{numberRuntime}.truth({expression})" : expression;

        bool UsesTypedOperand(Node node, bool keepLiteral = false) => node switch
        {
            Field field => bindExactField(field.Name) is not null ||
                keepLiteral && isNativeNumberField?.Invoke(field.Name) == true,
            Literal { NumberText: not null } literal => keepLiteral || literal.RequiresExactNumber,
            Binary { Operation: "&&" or "||" } logical =>
                UsesTypedOperand(logical.Left, keepLiteral) || UsesTypedOperand(logical.Right, keepLiteral),
            _ => false
        };

        string Render(Node node, bool keepLiteral = false)
        {
            switch (node)
            {
                case Literal { NumberText: { } number } literal:
                    var token = JavaScriptNumber(number);
                    return keepLiteral || literal.RequiresExactNumber
                        ? $"{numberRuntime}.from({JsonSerializer.Serialize(token)})" : token;
                case Literal literal:
                    return JsonSerializer.Serialize(literal.Value);
                case Field field:
                    return bindExactField(field.Name) ?? bindField(field.Name);
                case Not not:
                    var operand = Render(not.Value);
                    return UsesTypedOperand(not.Value) ? $"(!{numberRuntime}.truth({operand}))" : $"(!{operand})";
                case Binary { Operation: "&&" or "||" } logical:
                    var left = Render(logical.Left, keepLiteral);
                    var right = Render(logical.Right, keepLiteral);
                    var whenTruthy = logical.Operation == "&&";
                    if (renderLogical is not null) return renderLogical(left, right, whenTruthy);
                    if (UsesTypedOperand(logical.Left, keepLiteral))
                    {
                        // 未绑定详情求值方式时继续沿用现有公共编译合同。
                        return $"{numberRuntime}.choose({left},() => ({right}),{(whenTruthy ? "true" : "false")})";
                    }
                    return $"({left} {logical.Operation} {right})";
                case Binary comparison when UsesTypedOperand(comparison.Left, isNativeNumberField is not null) ||
                    UsesTypedOperand(comparison.Right, isNativeNumberField is not null):
                    return $"{numberRuntime}.compare({JsonSerializer.Serialize(comparison.Operation)},{Render(comparison.Left, true)},{Render(comparison.Right, true)})";
                case Binary comparison:
                    var leftValue = Render(comparison.Left);
                    var rightValue = Render(comparison.Right);
                    return renderScalarComparison?.Invoke(comparison.Operation, leftValue, rightValue) ??
                        $"({leftValue} {comparison.Operation} {rightValue})";
                default:
                    throw Invalid();
            }
        }
    }

    /// <summary>普通十进制令牌归一为JS模块合法数字，去除旧式八进制前导零并映射Unicode十进制数字。</summary>
    private static string JavaScriptNumber(string source)
    {
        var text=new string(source.Select(c=>char.IsDigit(c)?(char)('0'+(int)char.GetNumericValue(c)):c).ToArray());
        var negative=text.StartsWith('-');if(negative)text=text[1..];var dot=text.IndexOf('.');var integer=dot<0?text:text[..dot];
        integer=integer.TrimStart('0');if(integer.Length==0)integer="0";
        var fraction=dot<0?"":"."+(dot+1==text.Length?"0":text[(dot+1)..]);return (negative?"-":"")+integer+fraction;
    }
    private abstract record Node{internal abstract object? Evaluate(IReadOnlyDictionary<string,object?> row);}
    private sealed record Literal(object? Value,string? NumberText=null):Node
    {
        /// <summary>超过 Number 精度或范围的词元通过字符串传给精确比较器。</summary>
        internal bool RequiresExactNumber =>
            NumberText is { } text && Value is JavaDecimalNumber exact &&
            (!ExactNumericValue.TryDouble(JavaScriptNumber(text), out var parsed) ||
                !JavaDecimalNumber.Try(ExactNumericValue.FormatDouble(parsed), out var roundTrip) ||
                exact.CompareTo(roundTrip) != 0);

        internal override object? Evaluate(IReadOnlyDictionary<string,object?> row)=>Value;
    }
    private sealed record TimeOperand(string Text,bool Clock,long Nanoseconds);
    private sealed record CalendarOperand(string Text,DateTime Value,bool DateOnly);
    private sealed record Field(string Name):Node
    {
        internal override object? Evaluate(IReadOnlyDictionary<string,object?> row)
        {
            object? value=row;
            var path = Name.Split('.');
            for (var index = 0; index < path.Length; index++)
            {
                var part = path[index];
                value=Unwrap(value);
                if(value is IReadOnlyDictionary<string,object?> fields){if(!fields.TryGetValue(part,out value))throw Invalid();}
                else if(value is IDictionary dictionary){if(!dictionary.Contains(part))throw Invalid();value=dictionary[part];}
                else if(value is JsonElement json&&json.ValueKind==JsonValueKind.Object){if(!json.TryGetProperty(part,out var child))throw Invalid();value=child;}
                // 已装载数组只开放末段 length，包含 JSON 对象里的子数组。
                else if (index == path.Length - 1 && part == "length" &&
                    value is JsonElement { ValueKind: JsonValueKind.Array } array) value = array.GetArrayLength();
                else throw Invalid();
            }
            return Unwrap(value);
        }
    }
    private sealed record Not(Node Value):Node{internal override object? Evaluate(IReadOnlyDictionary<string,object?> row)=>!Truth(Value.Evaluate(row));}
    private sealed record Binary(string Operation,Node Left,Node Right):Node
    {
        internal override object? Evaluate(IReadOnlyDictionary<string,object?> row)
        {
            // 原Java两侧都求值并保留&&/||选中的操作数；不能用短路跳过缺失字段。
            var left=Left.Evaluate(row);var right=Right.Evaluate(row);
            return Operation switch
            {
                "||"=>Truth(left)?left:right,"&&"=>Truth(left)?right:left,
                "=="=>Equal(left,right,false),"!="=>!Equal(left,right,false),
                "==="=>Equal(left,right,true),"!=="=>!Equal(left,right,true),
                ">"=>Compare(left,right)>0,">="=>Compare(left,right)>=0,"<"=>Compare(left,right)<0,"<="=>Compare(left,right)<=0,
                _=>throw Invalid()
            };
        }
    }
    /// <summary>TIME 以详情接口的文本参与比较；JSON 数值保留十进制，路径只读取明确字典或 JSON。</summary>
    private static object? Unwrap(object? value)
    {
        if (value is TimeSpan time) return Metarill.Core.Contracts.SqlTimeValue.Format(time);
        return value is not JsonElement json ? value : json.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => json.GetString(),
            JsonValueKind.Number => ParseNumber(json.GetRawText()),
            JsonValueKind.Object or JsonValueKind.Array => json,
            _ => throw Invalid()
        };
    }
    /// <summary>仅识别Java Number对应的标量，不对任意对象执行字符串或数值转换。</summary>
    private static bool IsNumber(object value)=>value is JavaDecimalNumber or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or BigInteger;
    /// <summary>空对象/数组为真，非空字符串不因文字等于false或空白就变成假。</summary>
    private static bool Truth(object? value)=>value switch{null=>false,bool flag=>flag,string text=>text.Length!=0,_ when IsNumber(value)=>Numeric(value).Sign!=0,_=>true};
    /// <summary>严格比较不隐式转换字符串/布尔，宽松比较沿原Java标量数值转换，其他对象比较拒绝。</summary>
    private static bool Equal(object? left,object? right,bool strict)
    {
        if(TemporalComparison(left,right) is {} order)return order==0;
        left=TemporalText(left);
        right=TemporalText(right);
        if(left is null||right is null)return left is null&&right is null;
        if(IsNumber(left)&&IsNumber(right))return Numeric(left).CompareTo(Numeric(right))==0;
        if(left is string a&&right is string b)return a==b;
        if(left is bool x&&right is bool y)return x==y;
        if(strict)return false;
        if(left is bool||right is bool||IsNumber(left)||IsNumber(right))return Numeric(left).CompareTo(Numeric(right))==0;
        throw Invalid();
    }
    /// <summary>已发布的日期或时间字段按对应日历值比较，其余类型沿原比较语义。</summary>
    private static int Compare(object? left,object? right)
    {
        if(TemporalComparison(left,right) is {} order)return order;
        left=TemporalText(left);
        right=TemporalText(right);
        return left is string a&&right is string b?string.CompareOrdinal(a,b):Numeric(left).CompareTo(Numeric(right));
    }

    private static object? TemporalText(object? value)=>value switch
    {
        TimeOperand time=>time.Text,
        CalendarOperand calendar=>calendar.Text,
        _=>value
    };

    /// <summary>配置文本继承对应日历字段的类型，两个已发布字段分别保留自己的日期或时分秒精度。</summary>
    private static int? TemporalComparison(object? left,object? right)
    {
        if(left is CalendarOperand a)
        {
            if(right is CalendarOperand b)return a.Value.CompareTo(b.Value);
            if(right is string text&&TryCalendar(text,a.DateOnly,out var rightDate))
                return a.Value.CompareTo(rightDate);
        }
        if(right is CalendarOperand c&&left is string other&&TryCalendar(other,c.DateOnly,out var leftDate))
            return leftDate.CompareTo(c.Value);
        return TimeComparison(left,right);
    }

    /// <summary>时间戳按响应文本已有的精度解释，兼容独立宿主标准 JSON 的第七位小数秒，不经过时区转换。</summary>
    private static bool TryCalendar(string text,bool dateOnly,out DateTime value)
    {
        if(!CalendarColumnDefault.TryParse(text,dateOnly:false,out value)&&
            (dateOnly||!DateTime.TryParseExact(text,CalendarTickFormats,CultureInfo.InvariantCulture,DateTimeStyles.None,out value)))
            return false;
        if(dateOnly)value=value.Date;
        return true;
    }

    /// <summary>独立宿主可序列化明确偏移的 ISO 日期。此类值继续按原文本判断，避免隐式转换时区。</summary>
    private static bool HasCalendarOffset(string text)
    {
        if(text.Length<20||text[10]!='T')return false;
        var suffix=CalendarOffsetSuffix().Match(text);
        return suffix.Success&&suffix.Index>=19&&TryCalendar(text[..suffix.Index],dateOnly:false,out _);
    }

    [GeneratedRegex(@"(?:Z|[+-](?:(?:0[0-9]|1[0-3]):[0-5][0-9]|14:00))\z", RegexOptions.CultureInvariant)]
    private static partial Regex CalendarOffsetSuffix();

    /// <summary>两实际时间字段分别按各自声明类型比较，普通字符串操作数继承对应时间字段类型。</summary>
    private static int? TimeComparison(object? left,object? right)
    {
        var a=left as TimeOperand;var b=right as TimeOperand;
        if(a is not null&&b is not null)return a.Nanoseconds.CompareTo(b.Nanoseconds);
        if(a is not null&&right is string text&&ClockTimeValue.RuleNanoseconds(text,a.Clock) is {} rightNanos)
            return a.Nanoseconds.CompareTo(rightNanos);
        if(b is not null&&left is string other&&ClockTimeValue.RuleNanoseconds(other,b.Clock) is {} leftNanos)
            return leftNanos.CompareTo(b.Nanoseconds);
        return null;
    }
    /// <summary>Java trim仅去掉U+0020及以下字符；无效值拒绝，不能悄悄变成0。</summary>
    private static JavaDecimalNumber Numeric(object? value)
    {
        if(value is JavaDecimalNumber number)return number;
        if(value is null)return ParseNumber("0");if(value is bool flag)return ParseNumber(flag?"1":"0");
        if(value is not string&&!IsNumber(value))throw Invalid();
        if(value is double invalid&&!double.IsFinite(invalid))throw Invalid();
        var text=value is string raw?raw:value is double real?Metarill.Core.Contracts.ExactNumericValue.FormatDouble(real):((IFormattable)value).ToString(value is float?"R":null,CultureInfo.InvariantCulture);
        var first=0;var last=text.Length;while(first<last&&text[first]<=' ')first++;while(last>first&&text[last-1]<=' ')last--;
        return ParseNumber(first==last?"0":text[first..last]);
    }
    private static bool IdentifierStart(char c)=>char.IsLetter(c)||char.GetUnicodeCategory(c) is UnicodeCategory.LetterNumber or UnicodeCategory.CurrencySymbol or UnicodeCategory.ConnectorPunctuation;
    private static bool IdentifierPart(char c)=>IdentifierStart(c)||char.IsDigit(c)||char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format||c is <= '\u0008' or >= '\u000e' and <= '\u001b' or >= '\u007f' and <= '\u009f';
    private static ArgumentException Invalid()=>new("页面只读条件无法可靠解释，未执行业务。");
    private sealed record Token(string Kind,string Text,object? Value=null);
    /// <summary>递归下降保持原优先级、32层/512令牌限制与受限字符串转义。</summary>
    private sealed class Parser
    {
        private readonly string source;private int index,tokens,depth;
        internal Token Current{get;private set;}=new("end","");
        internal List<string> Fields{get;}=[];
        internal Parser(string source){this.source=source;Next();}
        internal Node Or(){var result=And();while(Accept("||"))result=new Binary("||",result,And());return result;}
        private Node And(){var result=Comparison();while(Accept("&&"))result=new Binary("&&",result,Comparison());return result;}
        private Node Comparison(){var left=Unary();var operation=Current.Kind;if(operation is not("==" or "===" or "!=" or "!==" or ">" or ">=" or "<" or "<="))return left;Next();return new Binary(operation,left,Unary());}
        /// <summary>否定及括号按原32层上限展开，字段前缀与禁止路径在发布时固定。</summary>
        private Node Unary()
        {
            if(++depth>32)throw Invalid();
            try
            {
                if(Accept("!"))return new Not(Unary());
                if(Accept("(")){var value=Or();if(!Accept(")"))throw Invalid();return value;}
                var token=Current;if(Accept("literal"))return new Literal(token.Value,token.Value is JavaDecimalNumber?token.Text:null);
                if(Accept("field"))
                {
                    var name=token.Text.StartsWith("this.entity.",StringComparison.Ordinal)?token.Text[12..]:token.Text.StartsWith("entity.",StringComparison.Ordinal)?token.Text[7..]:token.Text;
                    if(name.Split('.').Any(part=>part.Length==0||part is "class" or "getClass" or "constructor" or "prototype" or "__proto__" or "undefined" or "NaN" or "Infinity"))throw Invalid();
                    Fields.Add(name);return new Field(name);
                }
                throw Invalid();
            }
            finally{depth--;}
        }
        private bool Accept(string kind){if(Current.Kind!=kind)return false;Next();return true;}
        /// <summary>令牌只允许字段、普通十进制字面量和固定运算符；不支持指数数值字面量或调用。</summary>
        private void Next()
        {
            if(++tokens>512)throw Invalid();while(index<source.Length&&JavaWhitespace.IsWhitespace(source[index]))index++;
            if(index==source.Length){Current=new("end","");return;}
            var start=source[index];if(start is '\'' or '"'){Current=new("literal","",ReadString(start));return;}
            foreach(var operation in new[]{"===","!==","==","!=",">=","<=","&&","||","!",">","<","(",")"})
                if(source.AsSpan(index).StartsWith(operation,StringComparison.Ordinal)){index+=operation.Length;Current=new(operation,operation);return;}
            if(char.IsDigit(start)||start=='-'&&index+1<source.Length&&char.IsDigit(source[index+1]))
            {
                var begin=index++;while(index<source.Length&&(char.IsDigit(source[index])||source[index]=='.'))index++;
                var number=source[begin..index];Current=new("literal",number,ParseNumber(number));return;
            }
            if(IdentifierStart(start))
            {
                var begin=index++;while(index<source.Length&&(IdentifierPart(source[index])||source[index]=='.'))index++;
                var word=source[begin..index];Current=word switch{"true"=>new("literal",word,true),"false"=>new("literal",word,false),"null"=>new("literal",word),_=>new("field",word)};return;
            }
            throw Invalid();
        }
        /// <summary>仅还原原实现允许的常见转义，不解释模板或Unicode脚本转义。</summary>
        private string ReadString(char quote)
        {
            index++;var result=new StringBuilder();while(index<source.Length)
            {
                var c=source[index++];if(c==quote)return result.ToString();if(c!='\\'){result.Append(c);continue;}
                if(index>=source.Length)throw Invalid();result.Append(source[index++] switch{'\\'=>'\\','\''=>'\'','"'=>'"','n'=>'\n','r'=>'\r','t'=>'\t',_=>throw Invalid()});
            }
            throw Invalid();
        }
    }
    /// <summary>只读条件的单值数值转换有界，超限明确拒绝；不影响显示规则既有文字回退语义。</summary>
    private static JavaDecimalNumber ParseNumber(string text)
    {if(text.Length>65536||!JavaDecimalNumber.Try(text,out var number))throw Invalid();return number;}
}
