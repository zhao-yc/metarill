using System.Runtime.CompilerServices;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class PlatformCommerceAuthorizationTests
{
    [Fact]
    public void PublishedBusinessPagesUseOrdinaryPermissionsWithinActualRealm()
    {
        var registry = Load();
        const string customerId = "2071000000000001005", paymentsId = "2116392805189423104", configId = "6191083005411328";
        const string contracts = "2064211306860253185", transactions = "2096805771277705217", bankPayments = "2097212944302608384";
        var customer = registry.Platform.ConfigPages.Single(page => page.Id == customerId);
        var account = new RuntimeActor(17, "商务账号", false, customer.YzProjectId, customer.YzAdminTypeId);
        var identity = new AuthenticatedIdentity(account, new HashSet<string>
        {
            customerId + ":is_query", customerId + ":is_update", paymentsId + ":is_query", configId + ":is_all",
            contracts + ":is_update", transactions + ":is_query", bankPayments + ":is_new"
        }, 1, null) { PrincipalProjectId = account.ProjectId, PrincipalAdminTypeId = account.AdminTypeId };
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        var authorization = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = context }, registry);

        authorization.RequirePagePermission(customerId, "list");
        authorization.RequirePagePermission(customerId, "update");
        authorization.RequirePagePermission(paymentsId, "detail");
        authorization.RequirePagePermission(contracts, "update");
        authorization.RequirePagePermission(transactions, "list");
        authorization.RequirePagePermission(bankPayments, "create");
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(transactions, "create"));
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(paymentsId, "update"));
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(configId, "list"));

        context.Items[typeof(AuthenticatedIdentity)] = identity with { PrincipalAdminTypeId = "42" };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(customerId, "list"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Actor = account with { ProjectId = "42" } };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(customerId, "list"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Permissions = new HashSet<string> { customerId + ":is_query" } };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(paymentsId, "detail"));
    }

    [Fact]
    public void PublishedVersionHistoryUsesItsOwnOriginalRoleGrants()
    {
        var registry = Load();
        const string pageId = TemplateVersionCatalog.LegacyHistoryPageId;
        var page = registry.Platform.ConfigPages.Single(entry => entry.Id == pageId);
        var actor = new RuntimeActor(17, "版本记录账号", false, page.YzProjectId, page.YzAdminTypeId);
        var identity = new AuthenticatedIdentity(actor, new HashSet<string> { pageId + ":is_query", pageId + ":is_update" }, 1, null)
        { PrincipalProjectId = actor.ProjectId, PrincipalAdminTypeId = actor.AdminTypeId };
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        var authorization = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = context }, registry);

        authorization.RequirePagePermission(pageId, "detail");
        authorization.RequirePagePermission(pageId, "update");
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(pageId, "create"));
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(pageId, "delete"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { PrincipalAdminTypeId = "42" };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(pageId, "list"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Actor = actor with { ProjectId = "42" } };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(pageId, "list"));
    }

    [Fact]
    public void Monitor_check_and_readonly_history_use_original_published_grants()
    {
        var registry = Load();
        var target = registry.Platform.ConfigPages.Single(page => page.Id == LegacyProjectMonitoring.TargetPageId);
        var button = registry.AgentCatalog.FindButton(LegacyProjectMonitoring.CheckButtonId);
        Assert.NotNull(button);
        Assert.Equal(target.Id, button.Page.Id);
        Assert.Equal(LegacyProjectMonitoring.CheckPath, button.Path);
        var actor = new RuntimeActor(19, "监控操作员", false, target.YzProjectId, target.YzAdminTypeId);
        var identity = new AuthenticatedIdentity(actor, new HashSet<string> { LegacyProjectMonitoring.ChildPageId + ":is_query" }, 1, null)
        { PrincipalProjectId = actor.ProjectId, PrincipalAdminTypeId = actor.AdminTypeId, ButtonIds = new HashSet<string> { button.Id } };
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        var authorization = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = context }, registry);

        authorization.RequireButtonPermission(target.Id, button.Id);
        authorization.RequirePagePermission(LegacyProjectMonitoring.ChildPageId, "list");
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(target.Id, "detail"));
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(LegacyProjectMonitoring.ChildPageId, "update"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { PrincipalAdminTypeId = "42" };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequireButtonPermission(target.Id, button.Id));
    }

    /// <summary>直接使用当前发布目录，避免测试夹具放宽表或后台的归属。</summary>
    private static MetadataRegistry Load([CallerFilePath] string testSource = "")
    {
        var metadata = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testSource)!, "../../metadata"));
        return new(Path.Combine(metadata, "platform.json"), Path.Combine(metadata, "demo.json"));
    }
}
