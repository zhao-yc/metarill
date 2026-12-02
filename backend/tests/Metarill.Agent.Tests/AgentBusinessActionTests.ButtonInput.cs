using System.Security;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Agent.Tests;

public sealed partial class AgentBusinessActionTests
{
    /// <summary>按原父范围准备和提交，旧预览版本交给真实手写业务验证。</summary>
    [Fact]
    public async Task Input_dialog_uses_real_page_button_and_record_authorization_before_dispatch()
    {
        using var fixture = new Fixture("dialog-parent");
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, [handler]);
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993", ParentId: "901");
        var context = fixture.Context("Preview");

        Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.preview"));
        await Assert.ThrowsAsync<SecurityException>(() => executor.PrepareInputAsync(request, context));
        Assert.Equal(0, fixture.Reader.Calls);
        fixture.Authorization.AllowPage = true;
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.PrepareInputAsync(request with { ParentId = null }, context));
        fixture.Reader.Deny = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => executor.PrepareInputAsync(request, context));
        Assert.Equal(0, handler.PreviewCalls);
        fixture.Reader.Deny = false;

        var prepared = Assert.IsType<OkObjectResult>(await executor.PrepareInputAsync(request, context));
        var preparedData = JsonSerializer.SerializeToElement(prepared.Value, JsonDefaults.Options).GetProperty("data");
        Assert.Equal("您确定原输入吗？", preparedData.GetProperty("confirmMsg").GetString());
        Assert.Equal("v1", preparedData.GetProperty("previewToken").GetString());
        Assert.Equal("说明", preparedData.GetProperty("dialog").GetProperty("fields")[0].GetProperty("label").GetString());
        Assert.Equal(9007199254740993L, fixture.Reader.Id);
        Assert.Equal("901", fixture.Reader.Parent);
        Assert.Equal(0, fixture.Guard.Calls);

        var input = request with { Values = JsonSerializer.SerializeToElement(new { memo = " 甲😀 " }) };
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(input, context));
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(input with
        {
            Values = JsonSerializer.SerializeToElement(new { memo = "甲乙丙" }), PreviewToken = "v1"
        }, context));
        fixture.Authorization.AllowButton = false;
        await Assert.ThrowsAsync<SecurityException>(() => executor.ExecuteAsync(input with { PreviewToken = "v1" }, context));
        Assert.Equal(0, fixture.Guard.Calls);

        fixture.Authorization.AllowButton = true;
        var stale = Assert.IsType<OkObjectResult>(await executor.ExecuteAsync(input with { PreviewToken = "old" }, context));
        Assert.Equal(500, Assert.IsType<R<object>>(stale.Value).Code);
        var executed = Assert.IsType<OkObjectResult>(await executor.ExecuteAsync(input with { PreviewToken = "v1" }, context));
        Assert.Equal(200, Assert.IsType<R<object>>(executed.Value).Code);
        Assert.Equal("甲😀", handler.Request!.Values!.Value.GetProperty("memo").GetString());
        Assert.Equal("901", handler.Request.ParentId);
        Assert.Null(handler.Request.Entity);
        Assert.Equal(2, fixture.Guard.Released);
    }

    [Fact]
    public async Task Input_dialog_with_no_preview_uses_only_prepared_fields()
    {
        using var fixture = new Fixture("dialog-direct");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, []);
        var request = new OriginalBusinessButtonRequest("31", "7");
        var context = fixture.Context("Preview");
        var result = Assert.IsType<OkObjectResult>(await executor.PrepareInputAsync(request, context));
        var fields = JsonSerializer.SerializeToElement(result.Value, JsonDefaults.Options).GetProperty("data");
        Assert.False(fields.TryGetProperty("previewToken", out _));
        Assert.Equal(0, handler.PreviewCalls);
        using var duplicate = JsonDocument.Parse("""{"memo":"甲","memo":"乙"}""");
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request with { Values = duplicate.RootElement }, context));
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request with { ParentId = "901" }, context));
        Assert.Equal(0, handler.ExecuteCalls);
        await executor.ExecuteAsync(request with { Values = JsonSerializer.SerializeToElement(new { memo = "甲" }) }, context);
        Assert.Equal(1, handler.ExecuteCalls);
    }

    /// <summary>已登录且有动作权限时，页面内查询无记录应返回原业务提示，并且不开始业务执行。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Input_dialog_unavailable_record_returns_original_business_error(bool withParent, bool execute)
    {
        using var fixture = new Fixture(withParent ? "dialog-parent" : "dialog-direct");
        fixture.Authorization.AllowPage = true;
        fixture.Reader.Visible = false;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, withParent ? [handler] : []);
        var context = fixture.Context("Preview");
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993", ParentId: withParent ? "901" : null);
        if (execute)
            request = request with
            {
                Values = JsonSerializer.SerializeToElement(new { memo = "甲" }),
                PreviewToken = withParent ? "v1" : null
            };

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => execute
            ? executor.ExecuteAsync(request, context)
            : executor.PrepareInputAsync(request, context));

        Assert.Equal("当前记录不存在或无权限", error.Message);
        Assert.Equal(9007199254740993L, fixture.Reader.Id);
        Assert.Equal(request.ParentId, fixture.Reader.Parent);
        Assert.Equal(1, fixture.Reader.Calls);
        Assert.Equal(0, handler.PreviewCalls);
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);
    }

    private static OriginalBusinessButtonExecutor InputExecutor(Fixture fixture, InputHandler handler, IOriginalBusinessButtonPreviewHandler[] previews) =>
        new(fixture.Resources, fixture.Authorization, fixture.Services,
            fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(), [handler], fixture.Guard, previews);

    private sealed class InputHandler : IOriginalBusinessButtonHandler, IOriginalBusinessButtonPreviewHandler
    {
        public string ButtonId => "31";
        public string Path => "/admin/custom/agent-fixture/preview";
        string IOriginalBusinessButtonPreviewHandler.Path => "/admin/custom/agent-fixture/prepare";
        internal int PreviewCalls, ExecuteCalls;
        internal OriginalBusinessButtonRequest? Request;

        public Task<R<JsonElement?>> PreviewAsync(OriginalBusinessButtonRequest request, CancellationToken cancellationToken)
        {
            PreviewCalls++;
            return Task.FromResult(R<JsonElement?>.Success(JsonSerializer.SerializeToElement(new { lines = new[] { "预览" }, previewToken = "v1" })));
        }

        public Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request, CancellationToken cancellationToken)
        {
            ExecuteCalls++;
            Request = request;
            return Task.FromResult<IActionResult>(new OkObjectResult(request.PreviewToken is null or "v1"
                ? R<object>.Success() : R<object>.Error("预览状态已变化")));
        }
    }
}
