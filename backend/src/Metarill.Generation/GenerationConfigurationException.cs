namespace Metarill.Generation;

/// <summary>生成前可由配置者修复的确定错误，消息只来自固定的配置规则。</summary>
public sealed class GenerationConfigurationException : InvalidOperationException
{
    internal GenerationConfigurationException(string message) : base(message) { }
}
