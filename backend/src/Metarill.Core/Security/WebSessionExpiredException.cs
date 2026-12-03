namespace Metarill.Core.Security;

/// <summary>网页登录会话已不存在或过期，宿主可根据入口协议触发原重登。</summary>
public sealed class WebSessionExpiredException() : UnauthorizedAccessException("登录超时") { }
