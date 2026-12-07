using System.Runtime.CompilerServices;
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
        var customer = registry.Platform.ConfigPages.Single(page => page.Id == customerId);
        var account = new RuntimeActor(17, "商务账号", false, customer.YzProjectId, customer.YzAdminTypeId);
        var identity = new AuthenticatedIdentity(account, new HashSet<string>
        {
            customerId + ":is_query", customerId + ":is_update", paymentsId + ":is_query", configId + ":is_all"
        }, 1, null) { PrincipalProjectId = account.ProjectId, PrincipalAdminTypeId = account.AdminTypeId };
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        var authorization = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = context }, registry);

        authorization.RequirePagePermission(customerId, "list");
        authorization.RequirePagePermission(customerId, "update");
        authorization.RequirePagePermission(paymentsId, "detail");
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(paymentsId, "update"));
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(configId, "list"));

        context.Items[typeof(AuthenticatedIdentity)] = identity with { PrincipalAdminTypeId = "42" };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(customerId, "list"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Actor = account with { ProjectId = "42" } };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(customerId, "list"));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Permissions = new HashSet<string> { customerId + ":is_query" } };
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(paymentsId, "detail"));
    }

    /// <summary>直接使用当前发布目录，避免测试夹具放宽表或后台的归属。</summary>
    private static MetadataRegistry Load([CallerFilePath] string testSource = "")
    {
        var metadata = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testSource)!, "../../metadata"));
        return new(Path.Combine(metadata, "platform.json"), Path.Combine(metadata, "demo.json"));
    }
}
