using Metarill.Core.Contracts;
using Metarill.Runtime.Security;
using Metarill.Generation;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Metadata;

namespace Metarill.Api.GenerationAssistant;

/// <summary>网页与 MCP 共用项目授权、助手绑定复核、快照及任务回执。</summary>
public sealed class GenerationAssistantProjectRequests(GenerationAssistantQueue queue, MetadataRepository metadata,
    MetadataRegistry registry, AgentOAuthService oauth)
{
    /// <summary>已认证当前项目的固定动作只入队，实际预览和应用仍走本机助手。</summary>
    public async Task<AssistantTaskView> EnqueueAsync(AuthenticatedIdentity identity, string requestId, string bindingId,
        string action, CancellationToken token, string? configPageId = null, IReadOnlyList<string>? uniappPaths = null)
    {
        var owner = Owner(identity);
        AgentTaskStore.ValidateRequestId(requestId);
        AgentTaskStore.ValidateRequestId(bindingId);
        if (owner.ProjectId == registry.Platform.YzProjectId)
            throw new BusinessRuleException("平台BackendOnly不能通过业务工程助手入口应用，请使用平台专用自举流程。未写入源码。");
        await oauth.RequireApprovedGrantAsync(queue.RequireBinding(owner, bindingId), identity, token);
        var catalog = await metadata.LoadProjectAsync(owner.ProjectId, token);
        if (configPageId is not null && !catalog.ConfigPages.Any(page => page.Id == configPageId))
            throw new UnauthorizedAccessException("指定页面不属于当前项目。");
        var snapshot = LocalGenerationUpdater.CreateRequest(catalog, action, configPageId: configPageId, uniappPaths: uniappPaths);
        return queue.Enqueue(owner, requestId, bindingId, snapshot);
    }

    /// <summary>只展示当前账号与项目内仍获批准的绑定，使调用方可明确选择本机工程。</summary>
    public async Task<AssistantBindingView[]> BindingsAsync(AuthenticatedIdentity identity, CancellationToken token)
    {
        var owner = Owner(identity);
        var result = new List<AssistantBindingView>();
        foreach (var binding in queue.Bindings(owner))
        {
            try
            {
                await oauth.RequireApprovedGrantAsync(queue.RequireBinding(owner, binding.BindingId), identity, token);
                result.Add(binding);
            }
            catch (UnauthorizedAccessException) { /* 已撤权的绑定从可选项排除。 */ }
        }
        return result.ToArray();
    }

    /// <summary>只允许在本账号当前项目查原任务，无回执时不另行入队。</summary>
    public AssistantTaskView Status(AuthenticatedIdentity identity, string requestId) => queue.Get(Owner(identity), requestId);

    /// <summary>网页按表确认只登记当前项目的固定页清单；原编号重放不读取新配置。</summary>
    public async Task<AssistantTableGenerationView> EnqueueTableAsync(AuthenticatedIdentity identity, string requestId,
        string bindingId, string tableId, CancellationToken token)
    {
        var owner = Owner(identity);
        AgentTaskStore.ValidateRequestId(requestId);
        AgentTaskStore.ValidateRequestId(bindingId);
        if (queue.FindTable(owner, requestId, bindingId, tableId) is { } original) return original;
        if (owner.ProjectId == registry.Platform.YzProjectId)
            throw new BusinessRuleException("平台BackendOnly不能通过业务工程助手入口应用，请使用平台专用自举流程。未写入源码。");
        await oauth.RequireApprovedGrantAsync(queue.RequireBinding(owner, bindingId), identity, token);
        var catalog = await metadata.LoadProjectAsync(owner.ProjectId, token);
        return queue.EnqueueTable(owner, requestId, bindingId, tableId, catalog);
    }

    /// <summary>按表状态只回读当前项目的原点击记录和逐页应用结果。</summary>
    public AssistantTableGenerationView TableStatus(AuthenticatedIdentity identity, string requestId) =>
        queue.FindTable(Owner(identity), requestId) ?? throw new InvalidOperationException("原按表生成任务不存在，请核对原编号。");

    private static AssistantOwner Owner(AuthenticatedIdentity identity)
    {
        if (identity.SessionId <= 0 || identity.GrantId is not null || !identity.Actor.IsAdministrator)
            throw new UnauthorizedAccessException("需要真实网页登录管理员。");
        return new(identity.Actor.AccountId, identity.Actor.ProjectId);
    }
}
