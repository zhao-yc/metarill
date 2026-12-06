namespace Metarill.Core.Contracts;

/// <summary>生成器固定普通Agent记录写入的原记录入口；页面/实体/Service不可由请求指定。</summary>
[AttributeUsage(AttributeTargets.Class,Inherited=false)]
public sealed class GeneratedAgentWriteAccessAttribute(string projectId,string pageId,string tableId,Type entityType,Type serviceType,string readMethod):Attribute
{
    public string ProjectId {get;}=projectId;
    public string PageId {get;}=pageId;
    public string TableId {get;}=tableId;
    public Type EntityType {get;}=entityType;
    public Type ServiceType {get;}=serviceType;
    public string ReadMethod {get;}=readMethod;

    /// <summary>生成控制器从查询中恢复文本父键原值，预检也可以使用该原值校验范围。</summary>
    public bool PreservesTextParentKey { get; set; }
}
