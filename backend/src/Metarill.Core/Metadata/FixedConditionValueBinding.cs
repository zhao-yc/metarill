using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>条件字面量与运行时标量使用同一逻辑类型转换，供元数据范围校验和数据库参数绑定复用。</summary>
public static class FixedConditionValueBinding
{
    private sealed record NumberText(string Text);

    /// <summary>按已解析的字面量种类生成可绑定的精确值。变量须由调用者提供实际上下文。</summary>
    public static object? BindLiteral(FixedConditionValue value,string type)=>Bind(value.Kind switch
    {
        FixedConditionValueKind.String=>value.Text,
        FixedConditionValueKind.Number=>new NumberText(value.Text),
        FixedConditionValueKind.Boolean=>value.Text=="true",
        FixedConditionValueKind.Null=>null,
        _=>throw Invalid()
    },type);

    /// <summary>比较已绑定的实际值。双精度保留位型，时间保留时区类型。</summary>
    public static bool SameValue(object? left,object? right)=>(left,right) switch
    {
        (double a,double b)=>BitConverter.DoubleToInt64Bits(a)==BitConverter.DoubleToInt64Bits(b),
        (DateTime a,DateTime b)=>a.ToBinary()==b.ToBinary(),
        _=>object.Equals(left,right)
    };

    /// <summary>变量只接受单个可表示值，JSON对象/数组和浮点ID不能隐式转换或展开成更宽范围。</summary>
    public static object? Bind(object? value,string type)
    {
        var culture=CultureInfo.InvariantCulture;
        if(value is JsonElement json)value=json.ValueKind switch
        {JsonValueKind.Null=>null,JsonValueKind.String=>json.GetString(),JsonValueKind.Number=>new NumberText(json.GetRawText()),JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw Invalid()};
        if(value is null)return null;
        if(value is NumberText numericLiteral)
        {
            if(type=="string")throw Invalid();
            if(type is "int64" or "int32" or "bool")value=ExactNumericValue.TryInt64(numericLiteral.Text,out var integer)?integer:throw Invalid();
            else if(type=="double")value=ExactNumericValue.TryDouble(numericLiteral.Text,out var real)?real:throw Invalid();
            else if(type=="decimal")value=ExactNumericValue.TryDecimal(numericLiteral.Text,out var exact)?exact:throw Invalid();
            else throw Invalid();
        }
        if(type=="string")return value is string text?text:throw Invalid();
        if(type is "int64" or "int32")
        {
            decimal integerNumber=value switch{int integer=>integer,long wide=>wide,decimal exact=>exact,bool flag=>flag?1:0,string text when long.TryParse(text,NumberStyles.Integer,culture,out var integer)=>integer,_=>throw Invalid()};
            if(decimal.Truncate(integerNumber)!=integerNumber||integerNumber<long.MinValue||integerNumber>long.MaxValue||type=="int32"&&(integerNumber<int.MinValue||integerNumber>int.MaxValue))throw Invalid();
            return type=="int32"?(object)(int)integerNumber:(long)integerNumber;
        }
        if(type=="decimal")return value switch{int integer=>(decimal)integer,long wide=>(decimal)wide,decimal exact=>exact,string text when ExactNumericValue.TryDecimal(text,out var exact)=>exact,_=>throw Invalid()};
        if(type=="double")
        {
            var realNumber=value switch{int integer=>(double)integer,long wide=>(double)wide,decimal exact=>(double)exact,double real=>real,float real=>real,string text when ExactNumericValue.TryDouble(text,out var real)=>real,_=>throw Invalid()};
            return double.IsFinite(realNumber)?realNumber:throw Invalid();
        }
        if(type=="bool")return value switch{bool flag=>flag,int integer when integer is 0 or 1=>integer==1,long wide when wide is 0 or 1=>wide==1,decimal exact when exact is 0m or 1m=>exact==1m,string text when text is "0" or "1"=>text=="1",string text when bool.TryParse(text,out var flag)=>flag,_=>throw Invalid()};
        if(type is "date" or "datetime")return value switch{DateTime date=>date,string text when DateTime.TryParse(text,culture,DateTimeStyles.RoundtripKind,out var date)=>date,_=>throw Invalid()};
        if(type=="time")
        {
            try{return value switch{TimeSpan time=>time,string text=>SqlTimeValue.ParseText(text)??throw Invalid(),_=>throw Invalid()};}
            catch(JsonException){throw Invalid();}
        }
        throw Invalid();
    }
    /// <summary>逻辑类型不带数据库品牌，方言名称和占位符由实际适配器承担。</summary>
    public static string NormalizeType(string value)=>value.ToLowerInvariant() switch
    {"id" or "long" or "bigint" or "int64"=>"int64","integer" or "int" or "int32"=>"int32","boolean" or "bool"=>"bool","money" or "number" or "decimal"=>"decimal","double"=>"double","date"=>"date","datetime" or "timestamp"=>"datetime","time"=>"time","string" or "text" or "varchar"=>"string",_=>throw Invalid()};
    /// <summary>拒绝信息不回显账号、表单值或含字面量的原配置。</summary>
    private static ArgumentException Invalid()=>new("固定条件的值或逻辑类型不符合已发布字段定义。");
}
