namespace Metarill.Core.Contracts;

/// <summary>已验证的页面父范围查询没有可用记录，宿主可区分拒绝访问与内部查询故障。</summary>
public sealed class RecordParentScopeException(string message) : InvalidOperationException(message);
