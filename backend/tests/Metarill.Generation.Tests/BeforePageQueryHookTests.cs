using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>使用实际生成的分页入口，核对服务器钩子与页面授权范围。</summary>
public sealed class BeforePageQueryHookTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Original_page_query_hook_uses_one_authorized_request(int storage)
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigTables[0].IsRongyu = storage;
        var page = Assert.Single(catalog.ConfigPages);
        page.Extra["isBeforeQuery"] = JsonSerializer.SerializeToElement(1);
        page.Extra["isSum"] = JsonSerializer.SerializeToElement(1);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-page-query-hook");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var output = Path.Combine(directory, "generated");
        try
        {
            var generator = new CSharpGenerator();
            generator.Generate(catalog, output, "Example.PageQueryHook");
            var controllerPath = Assert.Single(Directory.GetFiles(Path.Combine(output, "Controllers"), "*101Controller.g.cs"));
            var controller = await File.ReadAllTextAsync(controllerPath);
            Assert.Contains("request=service.PreparePageQuery101(request,actor);", controller);
            Assert.Contains("service.PagePrepared101Async(request,actor,cancellationToken)", controller);
            Assert.Contains("service.Statistics101Async(request,actor,page,cancellationToken)", controller);
            Assert.Contains("service.Count101Async(request, Actor(\"count\")", controller);
            var manualPath = Path.Combine(output, "Services", "CustomerService.QueryExtension.cs");
            await File.WriteAllTextAsync(manualPath, """
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
namespace Example.PageQueryHook.Generated.Services;
public partial class CustomerService
{
    partial void BeforePageQuery(string pageId, RuntimeActor actor, PageRequest request)
    {
        if (request.PageNo == 17) throw new InvalidOperationException("已调用原列表查询钩子");
        if (request.PageNo == 18) request.ParentId = "另一个父级";
        request.Filters["name"] = JsonSerializer.SerializeToElement(pageId + ":" + actor.AccountId);
        request.PageSize = 5;
        request.OrderBy!.Order = "ascending";
        request.SelectedIds.Add("4");
    }
}
""");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType("Example.PageQueryHook.Generated.Services.CustomerService", true)!;
            var constructor = Assert.Single(type.GetConstructors());
            var service = constructor.Invoke(constructor.GetParameters().Select(item =>
                item.Name == "observers" ? (object)Array.Empty<IRecordMutationObserver>() : null).ToArray());
            var prepare = type.GetMethod("PreparePageQuery101", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var actor = new RuntimeActor(9, "普通账号", false, "100", "3");
            var request = new PageRequest { ParentId = "8", OrderBy = new() { Column = "name", Order = "descending" }, SelectedIds = ["3"] };
            var prepared = Assert.IsType<PageRequest>(prepare.Invoke(service, [request, actor]));
            Assert.Equal("101:9", prepared.Filters["name"].GetString());
            Assert.Equal(5, prepared.PageSize);
            Assert.Equal(new[] { "3", "4" }, prepared.SelectedIds);
            Assert.Empty(request.Filters);
            Assert.Equal("descending", request.OrderBy.Order);
            Assert.Equal(new[] { "3" }, request.SelectedIds);
            request.PageNo = 18;
            Assert.Contains("父范围", Assert.IsType<InvalidOperationException>(
                Assert.Throws<TargetInvocationException>(() => prepare.Invoke(service, [request, actor])).InnerException).Message);
            request.PageNo = 17;
            var pageMethod = type.GetMethod("Page101Async")!;
            Assert.Equal("已调用原列表查询钩子", Assert.IsType<InvalidOperationException>(
                Assert.Throws<TargetInvocationException>(() => pageMethod.Invoke(service, [request, actor, CancellationToken.None])).InnerException).Message);
            var controllerType = assembly.GetTypes().Single(item => item.Name.EndsWith("101Controller", StringComparison.Ordinal));
            var endpoint = controllerType.GetMethod("Page")!;
            var auth = new PageAuthorization(actor);
            var instance = Activator.CreateInstance(controllerType, service, auth)!;
            Task Query() => (Task)endpoint.Invoke(instance, [request, CancellationToken.None])!;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(Query);
            auth.Allow = true;
            Assert.Equal("已调用原列表查询钩子", (await Assert.ThrowsAsync<InvalidOperationException>(Query)).Message);
            Assert.Equal(2, auth.Checks);

            // 取消选项后重复生成仍允许保留手写实现，标准分页不调用此钩子。
            page.Extra["isBeforeQuery"] = JsonSerializer.SerializeToElement(0);
            var before = await File.ReadAllTextAsync(manualPath);
            generator.Generate(catalog, output, "Example.PageQueryHook");
            Assert.Equal(before, await File.ReadAllTextAsync(manualPath));
            Assert.DoesNotContain("PreparePageQuery101", await File.ReadAllTextAsync(controllerPath));
            var source = await File.ReadAllTextAsync(Path.Combine(output, "Services", "CustomerService.g.cs"));
            Assert.Contains("partial void BeforePageQuery(", source);
            Assert.DoesNotContain("PreparePageQuery101", source);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    private sealed class PageAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        internal bool Allow { get; set; }
        internal int Checks { get; private set; }

        public RuntimeActor RequireActor() => actor;

        /// <summary>验证生成 Controller 在运行自定义逻辑之前要求原页面查询权限。</summary>
        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal(("101", "list"), (pageId, operation));
            Checks++;
            if (!Allow) throw new UnauthorizedAccessException();
        }
    }
}
