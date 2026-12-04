using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

public enum FixedConditionComparison { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual, Like, In, IsNull, IsNotNull, NotLike, NotIn, Between, NotBetween }
public enum FixedConditionValueKind { String, Number, Boolean, Null, Variable }

/// <summary>只由条件编译器构造的值节点；变量与字面量分离，不保存可执行SQL。</summary>
public sealed class FixedConditionValue
{
    /// <summary>节点只由编译器创建，避免运行时重写操作数形状。</summary>
    internal FixedConditionValue(FixedConditionValueKind kind,string text){Kind=kind;Text=text;}
    public FixedConditionValueKind Kind {get;}
    [JsonIgnore] public string Text {get;}
}

/// <summary>字段已绑定发布目录中的规范名称，操作符和操作数不可由请求替换。</summary>
public sealed class FixedConditionTerm
{
    /// <summary>复制操作数集合，输入列表变化不能影响发布计划。</summary>
    internal FixedConditionTerm(string field,FixedConditionComparison comparison,IEnumerable<FixedConditionValue> values)
    {Field=field;Comparison=comparison;Values=Array.AsReadOnly(values.ToArray());}
    public string Field {get;}
    public FixedConditionComparison Comparison {get;}
    [JsonIgnore] public IReadOnlyList<FixedConditionValue> Values {get;}
    /// <summary>将已解析节点恢复为规范元数据定义；生成器和发布运行时共用，不作为可执行SQL。
    /// 字符串标点只保留为字面量，数据库执行仍须经类型计划和参数绑定。</summary>
    public string ToDefinition()
    {
        var operation=Comparison switch{FixedConditionComparison.Equal=>"=",FixedConditionComparison.NotEqual=>"<>",FixedConditionComparison.Greater=>">",FixedConditionComparison.GreaterOrEqual=>">=",FixedConditionComparison.Less=>"<",FixedConditionComparison.LessOrEqual=>"<=",FixedConditionComparison.Like=>" LIKE ",FixedConditionComparison.In=>" IN ",FixedConditionComparison.NotLike=>" NOT LIKE ",FixedConditionComparison.NotIn=>" NOT IN ",FixedConditionComparison.Between=>" BETWEEN ",FixedConditionComparison.NotBetween=>" NOT BETWEEN ",FixedConditionComparison.IsNull=>" IS NULL",FixedConditionComparison.IsNotNull=>" IS NOT NULL",_=>throw new ArgumentException("固定条件节点无法格式化。")};
        string Value(FixedConditionValue value)=>value.Kind switch{FixedConditionValueKind.String=>"'"+value.Text.Replace("'","''",StringComparison.Ordinal)+"'",FixedConditionValueKind.Number=>value.Text,FixedConditionValueKind.Boolean=>value.Text,FixedConditionValueKind.Null=>"NULL",FixedConditionValueKind.Variable=>"@"+value.Text,_=>throw new ArgumentException("固定条件节点无法格式化。")};
        var operand=Comparison switch
        {
            FixedConditionComparison.IsNull or FixedConditionComparison.IsNotNull=>"",
            FixedConditionComparison.In or FixedConditionComparison.NotIn=>"("+string.Join(",",Values.Select(Value))+")",
            FixedConditionComparison.Between or FixedConditionComparison.NotBetween=>string.Join(" AND ",Values.Select(Value)),
            _=>Value(Values.Single())
        };
        return Field+operation+operand;
    }
}

/// <summary>原V8结构化候选条件的固定AND计划；在生成/发布时解析，普通请求不解释配置SQL。</summary>
public sealed class FixedConditionPlan
{
    /// <summary>冻结条件并提取所需字段和变量，便于宿主只读取窄上下文。</summary>
    private FixedConditionPlan(IEnumerable<FixedConditionTerm> terms)
    {
        Terms=Array.AsReadOnly(terms.ToArray());
        Variables=VariableNames(Terms);
        Fields=Array.AsReadOnly(Terms.Select(term=>term.Field).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
    public IReadOnlyList<FixedConditionTerm> Terms {get;}
    public IReadOnlyList<string> Variables {get;}
    public IReadOnlyList<string> Fields {get;}

    /// <summary>固定 AND 条件需双向覆盖。比较保留字段、操作和变量身份，字面量按实际绑定值核对。</summary>
    internal bool HasEquivalentTerms(FixedConditionPlan other,IReadOnlyDictionary<string,string> logicalTypes)
    {
        return CoveredBy(Terms,other.Terms)&&CoveredBy(other.Terms,Terms);

        bool CoveredBy(IReadOnlyList<FixedConditionTerm> requested,IReadOnlyList<FixedConditionTerm> available)=>
            requested.All(term=>available.Any(candidate=>SameTerm(term,candidate)));

        bool SameTerm(FixedConditionTerm left,FixedConditionTerm right)=>
            left.Field==right.Field&&left.Comparison==right.Comparison&&left.Values.Count==right.Values.Count&&
            left.Values.Zip(right.Values,(a,b)=>SameOperand(left.Field,a,b)).All(equal=>equal);

        bool SameOperand(string field,FixedConditionValue left,FixedConditionValue right)
        {
            if(left.Kind==FixedConditionValueKind.Variable||right.Kind==FixedConditionValueKind.Variable)
                return left.Kind==right.Kind&&left.Text==right.Text;
            var type=FixedConditionValueBinding.NormalizeType(logicalTypes[field]);
            return FixedConditionValueBinding.SameValue(FixedConditionValueBinding.BindLiteral(left,type),
                FixedConditionValueBinding.BindLiteral(right,type));
        }
    }

    /// <summary>仅接收已发布字段白名单；未知字段、任意表达式、语句和缺失值都在生成前拒绝。</summary>
    public static FixedConditionPlan Compile(string? definition,IEnumerable<string> allowedFields)
    {
        ArgumentNullException.ThrowIfNull(allowedFields);
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var field in allowedFields){MetadataValidation.RequireIdentifier(field);if(!fields.TryAdd(field,field))throw new ArgumentException("固定条件字段白名单重复。");}
        return new(ParseTerms(definition, fields));
    }

    /// <summary>仅为配置引用检查提取语法变量。结果没有字段绑定，不能用于执行查询。</summary>
    public static IReadOnlyList<string> ReadVariableReferences(string definition) => VariableNames(ParseTerms(definition, null));

    /// <summary>按原语法仅替换变量节点，保留空格、操作符及字符串字面量。</summary>
    public static string RewriteVariableReferences(string definition, Func<string, string> rewrite)
    {
        var changes = new List<(int Start, int Length, string Value)>();
        _ = ParseTerms(definition, null, (start, variable) =>
        {
            var replacement = rewrite(variable);
            if (replacement != variable) changes.Add((start, variable.Length, replacement));
        });
        if (changes.Count == 0) return definition;
        var result = new StringBuilder(definition);
        for (var index = changes.Count - 1; index >= 0; index--)
        {
            var (start, length, value) = changes[index];
            result.Remove(start, length).Insert(start, value);
        }
        if (result.Length > MaximumLength) throw new InvalidOperationException("替换变量后的固定条件定义过长。");
        return result.ToString();
    }

    private const int MaximumLength = 32768;

    /// <summary>引用扫描和发布编译共享同一语法及长度限制。</summary>
    private static IReadOnlyList<FixedConditionTerm> ParseTerms(string? definition, IReadOnlyDictionary<string,string>? fields,
        Action<int, string>? onVariable = null)
    {
        var text=definition??"";if(text.Length>MaximumLength)throw new ArgumentException("固定条件定义过长。");
        return new Parser(text,fields,onVariable).Parse();
    }

    /// <summary>仅收集实际变量节点，字符串中同名文字不形成引用。</summary>
    private static IReadOnlyList<string> VariableNames(IEnumerable<FixedConditionTerm> terms) =>
        Array.AsReadOnly(terms.SelectMany(term=>term.Values).Where(value=>value.Kind==FixedConditionValueKind.Variable)
            .Select(value=>value.Text).Distinct(StringComparer.Ordinal).ToArray());

    /// <summary>按词法边界读取，字符串中的AND和逗号不参与拆分；括号只分组AND，不执行其它语法。</summary>
    private sealed class Parser(string text,IReadOnlyDictionary<string,string>? fields,Action<int,string>? onVariable)
    {
        private int position;
        private readonly List<FixedConditionTerm> terms=[];
        /// <summary>整个定义必须完整消费，禁止未知尾部被忽略。</summary>
        internal IReadOnlyList<FixedConditionTerm> Parse()
        {
            Space();if(position==text.Length)return terms.AsReadOnly();
            Group(0);Space();if(position!=text.Length)throw Invalid();return terms.AsReadOnly();
        }
        /// <summary>嵌套及项数有界，未知连接词不能被当作可忽略尾部。</summary>
        private void Group(int depth)
        {
            if(depth>16)throw Invalid();Atom(depth);
            while(Word("AND"))Atom(depth);
        }
        /// <summary>只接受单字段比较或AND分组，字段名统一绑定至已发布白名单。</summary>
        private void Atom(int depth)
        {
            Space();if(Take('(')){Group(depth+1);Require(')');return;}
            if(terms.Count>=128)throw Invalid();var name=Identifier();
            var field=name;
            if(fields is not null&&!fields.TryGetValue(name,out field))throw new ArgumentException("固定条件引用了未发布字段。");
            FixedConditionComparison comparison;
            if(Word("IS")){var not=Word("NOT");if(!Word("NULL"))throw Invalid();comparison=not?FixedConditionComparison.IsNotNull:FixedConditionComparison.IsNull;terms.Add(new(field,comparison,[]));return;}
            var negated=Word("NOT");
            if(Word("LIKE"))comparison=negated?FixedConditionComparison.NotLike:FixedConditionComparison.Like;
            else if(Word("IN"))comparison=negated?FixedConditionComparison.NotIn:FixedConditionComparison.In;
            else if(Word("BETWEEN"))comparison=negated?FixedConditionComparison.NotBetween:FixedConditionComparison.Between;
            else
            {
                if(negated)throw Invalid();
                Space();if(Take('='))comparison=FixedConditionComparison.Equal;
                else if(Take('!')){if(!Adjacent('='))throw Invalid();comparison=FixedConditionComparison.NotEqual;}
                else if(Take('<'))comparison=Adjacent('=')?FixedConditionComparison.LessOrEqual:Adjacent('>')?FixedConditionComparison.NotEqual:FixedConditionComparison.Less;
                else if(Take('>'))comparison=Adjacent('=')?FixedConditionComparison.GreaterOrEqual:FixedConditionComparison.Greater;
                else throw Invalid();
            }
            var values=new List<FixedConditionValue>();
            if(comparison is FixedConditionComparison.In or FixedConditionComparison.NotIn)
            {
                Require('(');values.Add(Value());while(Take(',')){if(values.Count>=1024)throw Invalid();values.Add(Value());}Require(')');
            }
            else
            {
                values.Add(Value());
                // BETWEEN 内部的 AND 属于两个操作数，不是页面条件的分隔符。
                if(comparison is FixedConditionComparison.Between or FixedConditionComparison.NotBetween)
                {
                    if(!Word("AND"))throw Invalid();
                    values.Add(Value());
                }
            }
            terms.Add(new(field,comparison,values));
        }
        /// <summary>SQL字符串只解释成对单引号；反斜杠保持字符，不依赖数据库会话转义模式。</summary>
        private FixedConditionValue Value()
        {
            Space();if(position==text.Length)throw Invalid();
            if(Take('\''))
            {
                var value=new StringBuilder();
                while(position<text.Length)
                {
                    var current=text[position++];if(current!='\''){value.Append(current);continue;}
                    if(position<text.Length&&text[position]=='\''){position++;value.Append('\'');continue;}
                    return new(FixedConditionValueKind.String,value.ToString());
                }
                throw Invalid();
            }
            if(Take('@'))
            {
                var start=position;PlainIdentifier();while(position<text.Length&&text[position]=='.'){position++;PlainIdentifier();}
                var variable=text[start..position];onVariable?.Invoke(start,variable);
                // 发布时统一身份变量，引用扫描仍保留原文名称及位置。
                return new(FixedConditionValueKind.Variable,fields is null?variable:AccountConditionVariables.NormalizeName(variable));
            }
            if(Word("NULL"))return new(FixedConditionValueKind.Null,"");
            if(Word("TRUE"))return new(FixedConditionValueKind.Boolean,"true");
            if(Word("FALSE"))return new(FixedConditionValueKind.Boolean,"false");
            var begin=position;if(position<text.Length&&text[position] is '+' or '-')position++;
            var digits=position;while(position<text.Length&&char.IsAsciiDigit(text[position]))position++;
            if(position==digits)throw Invalid();
            if(position<text.Length&&text[position]=='.'){position++;var fraction=position;while(position<text.Length&&char.IsAsciiDigit(text[position]))position++;if(position==fraction)throw Invalid();}
            if(position<text.Length&&text[position] is 'e' or 'E')
            {position++;if(position<text.Length&&text[position] is '+' or '-')position++;var exponent=position;while(position<text.Length&&char.IsAsciiDigit(text[position]))position++;if(position==exponent)throw Invalid();}
            return new(FixedConditionValueKind.Number,text[begin..position]);
        }
        /// <summary>单段反引号或普通标识符映射至字段白名单，不能接受表别名、函数或属性访问。</summary>
        private string Identifier()
        {
            Space();if(!Take('`')){var start=position;PlainIdentifier();return text[start..position];}
            var begin=position;PlainIdentifier();var result=text[begin..position];if(position==text.Length||text[position]!='`')throw Invalid();position++;return result;
        }
        /// <summary>变量路径每段与字段都使用ASCII标识符，不允许索引或代码。</summary>
        private void PlainIdentifier()
        {
            if(position==text.Length||!(char.IsAsciiLetter(text[position])||text[position]=='_'))throw Invalid();position++;
            while(position<text.Length&&(char.IsAsciiLetterOrDigit(text[position])||text[position]=='_'))position++;
        }
        /// <summary>关键字必须为完整词；不吞掉未知标识或把AND前缀当连接词。</summary>
        private bool Word(string word)
        {
            var before=position;Space();if(position==before&&position>0&&(char.IsAsciiLetterOrDigit(text[position-1])||text[position-1]=='_'))return false;
            if(position+word.Length>text.Length||!text.AsSpan(position,word.Length).Equals(word,StringComparison.OrdinalIgnoreCase))return false;
            var end=position+word.Length;if(end<text.Length&&(char.IsAsciiLetterOrDigit(text[end])||text[end]=='_'))return false;
            position=end;return true;
        }
        /// <summary>只跳过语法空白，不进入字符串内部。</summary>
        private void Space(){while(position<text.Length&&char.IsWhiteSpace(text[position]))position++;}
        /// <summary>读取允许前置空白的语法标点。</summary>
        private bool Take(char value){Space();if(position==text.Length||text[position]!=value)return false;position++;return true;}
        /// <summary>复合操作符必须相邻，不能把无效输入悄悄改成另一语法。</summary>
        private bool Adjacent(char value){if(position==text.Length||text[position]!=value)return false;position++;return true;}
        /// <summary>必需的括号或标点缺失时终止整个编译。</summary>
        private void Require(char value){if(!Take(value))throw Invalid();}
        /// <summary>错误只含位置，不回显配置中的字面量或未来绑定的账号值。</summary>
        private ArgumentException Invalid()=>new("固定条件在第"+(position+1).ToString(CultureInfo.InvariantCulture)+"字符无法解析。");
    }
}
