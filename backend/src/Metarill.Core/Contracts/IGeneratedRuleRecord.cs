namespace Metarill.Core.Contracts;

/// <summary>实际生成记录的派生规则装载证明；客户端正文无法写入，缺字段与已装载null明确区分。</summary>
public interface IGeneratedRuleRecord
{
    /// <summary>此字段的规则值必须由固定逻辑读取证明；缺失时禁止回退到物理实体属性。</summary>
    bool RequiresLoadedRuleValue(string physicalColumn);
    /// <summary>仅返回固定数据库读取实际装载的派生值，不使用未装载属性的默认值。</summary>
    bool TryGetLoadedRuleValue(string physicalColumn,out object? value);
}

/// <summary>实际生成实体对记录规则公开的静态标签映射，不向 JSON 或 ORM 添加属性。</summary>
public interface IGeneratedRuleDisplay
{
    /// <summary>把同一记录的可信原值按生成 VO 的选项转换为规则标签。旧产物没有声明时明确失败。</summary>
    bool TryFormatRuleDisplay(string physicalColumn, object? value, out string? display);
}

/// <summary>生成器按应用、表和页面登记实际规则引用的自动关系回显绑定。</summary>
[AttributeUsage(AttributeTargets.Assembly,AllowMultiple=true)]
public sealed class GeneratedRuleAliasAttribute(string projectId,string tableId,string pageId,string alias,string storage,bool isArray,bool snapshot):Attribute
{
    public string ProjectId {get;}=projectId;
    public string TableId {get;}=tableId;
    public string PageId {get;}=pageId;
    public string Alias {get;}=alias;
    public string Storage {get;}=storage;
    public bool IsArray {get;}=isArray;
    public bool Snapshot {get;}=snapshot;
    /// <summary>仅由已发布的自动关系输出声明日历类型，旧生成程序集沿用无类型默认值。</summary>
    public string? CalendarType {get;set;}
    /// <summary>自动关系回显的 TIME 类型来自实际生成的目标字段。</summary>
    public string? TimeType {get;set;}
    /// <summary>本页发布的简称为文本，优先于同名表级字段的日期或时间类型。</summary>
    public bool IsTextDisplay {get;set;}
}
