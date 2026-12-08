using System.Security;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Agent.Tests;

public sealed partial class AgentBusinessActionTests
{
    /// <summary>原弹窗正文中的有效文本父键按原值交给父范围读取与业务处理器。</summary>
    [Theory]
    [InlineData("\u00A0")]
    [InlineData("\u2007")]
    [InlineData("\u202F")]
    [InlineData(" 001-A & ")]
    public async Task Input_dialog_preserves_original_text_parent_key(string parentId)
    {
        using var fixture = new Fixture("dialog-parent");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, [handler]);
        var context = fixture.Context("Preview");
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993", ParentId: parentId);

        var prepared = Assert.IsType<OkObjectResult>(await executor.PrepareInputAsync(request, context));
        Assert.Equal(200, Assert.IsType<R<object>>(prepared.Value).Code);
        Assert.Equal(parentId, fixture.Reader.Parent);
        Assert.Equal(1, handler.PreviewCalls);

        var executed = Assert.IsType<OkObjectResult>(await executor.ExecuteAsync(request with
        {
            Values = JsonSerializer.SerializeToElement(new { memo = "甲" }), PreviewToken = "v1"
        }, context));
        Assert.Equal(200, Assert.IsType<R<object>>(executed.Value).Code);
        Assert.Equal(parentId, fixture.Reader.Parent);
        Assert.Equal(parentId, handler.Request!.ParentId);
        Assert.Equal(2, fixture.Reader.Calls);
        Assert.Equal(1, fixture.Guard.Released);
    }

    /// <summary>原 Java 判空的父键在准备与提交时均不能进入记录读取和业务处理。</summary>
    [Theory]
    [InlineData("\u001C")]
    [InlineData(" \t")]
    public async Task Input_dialog_rejects_blank_original_text_parent_key(string parentId)
    {
        using var fixture = new Fixture("dialog-parent");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, [handler]);
        var context = fixture.Context("Preview");
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993", ParentId: parentId);

        var prepared = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.PrepareInputAsync(request, context));
        var executed = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request with
        {
            Values = JsonSerializer.SerializeToElement(new { memo = "甲" }), PreviewToken = "v1"
        }, context));
        Assert.Equal("按钮的父记录标识与当前页面范围不一致", prepared.Message);
        Assert.Equal(prepared.Message, executed.Message);
        Assert.Equal(0, fixture.Reader.Calls);
        Assert.Equal(0, handler.PreviewCalls);
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);
    }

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
    public async Task Ordinary_child_button_checks_the_query_parent_before_running_the_handler()
    {
        using var fixture = new Fixture("parent");
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, []);
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993");
        var context = fixture.Context("Preview");
        foreach (var query in new[] { "", "?parentId=", "?parentId=%20", "?parentId=901&parentId=902", "?parentId=901&other=1" })
        {
            context.Request.QueryString = new QueryString(query);
            await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, context));
        }
        context.Request.QueryString = QueryString.Create("parentId", "9007199254740997");
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request with { ParentId = "901" }, context));
        Assert.Equal(0, fixture.Reader.Calls);

        fixture.Reader.Visible = false;
        var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, context));
        Assert.Equal("当前记录不存在或无权限", rejected.Message);
        Assert.Equal("9007199254740997", fixture.Reader.Parent);
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);

        fixture.Reader.Visible = true;
        context.Request.QueryString = QueryString.Create("parentId", " 栋 A+/&% ");
        await executor.ExecuteAsync(request, context);
        Assert.Equal(" 栋 A+/&% ", fixture.Reader.Parent);
        Assert.Equal(fixture.Reader.Parent, handler.Request!.ParentId);
        Assert.Equal("9007199254740993", handler.Request.EntityId);
        Assert.Equal(1, handler.ExecuteCalls);
        Assert.Equal(1, fixture.Guard.Calls);
        Assert.Equal(0, fixture.Authorization.PageChecks);
    }

    /// <summary>原普通子页按钮和输入弹窗对父字典无结果使用同一个记录范围提示。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Web_child_button_uses_original_scope_message_for_missing_parent(bool dialog, bool faultedTask)
    {
        using var fixture = new Fixture(dialog ? "dialog-parent" : "parent");
        fixture.Authorization.AllowPage = true;
        fixture.Reader.ReadFailure = new RecordParentScopeException("原发布父字典不可读");
        fixture.Reader.FaultedTask = faultedTask;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, [handler]);
        var context = fixture.Context("Preview");
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993", ParentId: dialog ? "901" : null);
        if (!dialog) context.Request.QueryString = QueryString.Create("parentId", "901");
        Task Invoke() => dialog ? executor.PrepareInputAsync(request, context) : executor.ExecuteAsync(request, context);

        var denial = await Assert.ThrowsAsync<BusinessRuleException>(Invoke);
        Assert.Equal("当前记录不存在或无权限", denial.Message);
        Assert.Equal("901", fixture.Reader.Parent);

        var otherError = new InvalidOperationException("原查询失败");
        fixture.Reader.ReadFailure = otherError;
        fixture.Reader.FaultedTask = true;
        Assert.Same(otherError, await Assert.ThrowsAsync<InvalidOperationException>(Invoke));
        Assert.Equal(0, handler.PreviewCalls);
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);
    }

    [Fact]
    public async Task Parent_queries_cannot_change_root_and_dialog_request_contracts()
    {
        using var root = new Fixture();
        var rootHandler = new InputHandler();
        var rootExecutor = InputExecutor(root, rootHandler, []);
        var context = root.Context("Preview");
        context.Request.QueryString = QueryString.Create("parentId", "901");
        await Assert.ThrowsAsync<BusinessRuleException>(() => rootExecutor.ExecuteAsync(new("31", "7"), context));
        Assert.Equal(0, root.Reader.Calls);
        Assert.Equal(0, rootHandler.ExecuteCalls);

        using var dialog = new Fixture("dialog-parent");
        var handler = new InputHandler();
        var executor = InputExecutor(dialog, handler, [handler]);
        var dialogContext = dialog.Context("Preview");
        dialogContext.Request.QueryString = QueryString.Create("parentId", "901");
        var request = new OriginalBusinessButtonRequest("31", "7", ParentId: "901");
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.PrepareInputAsync(request, dialogContext));
        await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, dialogContext));
        Assert.Equal(0, dialog.Reader.Calls);
        Assert.Equal(0, handler.ExecuteCalls);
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


    /// <summary>原弹窗混合字段使用已发布选项，校验失败不进入手写业务。</summary>
    [Fact]
    public async Task Mixed_input_dialog_dispatches_only_published_text_and_choices()
    {
        var fields = JsonSerializer.Deserialize<JsonElement[]>("""
            [{"key":"flags","label":"项目","type":"checkbox","options":[{"label":"甲","value":"A"},{"label":"乙","value":"B"}]},
             {"key":"memo","label":"说明","type":"textarea","maxLength":2},
             {"key":"optional","label":"补充","type":"checkbox","required":false,"options":[{"label":"丙","value":"C"}]}]
            """)!;
        using var fixture = new Fixture("dialog-parent", dialogFields: fields);
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, [handler]);
        var context = fixture.Context("Preview");
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993", ParentId: "901");

        var result = Assert.IsType<OkObjectResult>(await executor.PrepareInputAsync(request, context));
        var prepared = JsonSerializer.SerializeToElement(result.Value, JsonDefaults.Options).GetProperty("data");
        var published = prepared.GetProperty("dialog").GetProperty("fields");
        Assert.Equal(new[] { "flags", "memo", "optional" }, published.EnumerateArray().Select(field => field.GetProperty("key").GetString()));
        Assert.Equal("A", published[0].GetProperty("options")[0].GetProperty("value").GetString());
        Assert.False(published[1].TryGetProperty("options", out _));

        foreach (var (json, message) in new[]
        {
            ("""{"memo":"甲"}""", "请选择项目"),
            ("""{"flags":null,"memo":"甲"}""", "项目须为选项数组"),
            ("""{"flags":[7],"memo":"甲"}""", "项目包含未配置的选项值"),
            ("""{"flags":["a"],"memo":"甲"}""", "项目包含未配置的选项值"),
            ("""{"flags":["A","A"],"memo":"甲"}""", "项目包含重复的选项值"),
            ("""{"flags":["A"],"flags":["B"],"memo":"甲"}""", "请通过输入弹窗提交已配置的字段"),
            ("""{"flags":["A"],"memo":"甲","extra":true}""", "请通过输入弹窗提交已配置的字段"),
            ("""{"flags":["A"],"memo":"甲乙丙"}""", "说明最多 2 字"),
            ("""{"flags":["A"],"memo":"甲"}""", "请先预览并确认操作")
        })
        {
            using var values = JsonDocument.Parse(json);
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request with { Values = values.RootElement }, context));
            Assert.Equal(message, error.Message);
        }
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);

        using var valid = JsonDocument.Parse("""{"flags":["B","A"],"memo":" 甲😀 "}""");
        var reply = Assert.IsType<OkObjectResult>(await executor.ExecuteAsync(
            request with { Values = valid.RootElement, PreviewToken = "v1" }, context));
        Assert.Equal(200, Assert.IsType<R<object>>(reply.Value).Code);
        var received = handler.Request!.Values!.Value;
        Assert.Equal(new[] { "B", "A" }, received.GetProperty("flags").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("甲😀", received.GetProperty("memo").GetString());
        Assert.Empty(received.GetProperty("optional").EnumerateArray());
        Assert.Equal("901", handler.Request.ParentId);
        Assert.Equal(1, fixture.Guard.Released);
    }

    /// <summary>先按原字段协议提示输入错误，字段合法后才提示用户重新预览。</summary>
    [Theory]
    [InlineData("{}", "请填写说明")]
    [InlineData("""{"memo":7}""", "说明须为文本")]
    [InlineData("""{"memo":"甲乙丙"}""", "说明最多 2 字")]
    [InlineData("""{"unknown":"甲"}""", "请通过输入弹窗提交已配置的字段")]
    [InlineData("""{"memo":"甲"}""", "请先预览并确认操作")]
    public async Task Input_dialog_validates_fields_before_requiring_preview_token(string values, string message)
    {
        using var fixture = new Fixture("dialog-parent");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, [handler]);
        using var body = JsonDocument.Parse(values);
        var request = new OriginalBusinessButtonRequest("31", "7", ParentId: "901", Values: body.RootElement);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, fixture.Context("Preview")));
        Assert.Equal(message, error.Message);
        Assert.Equal(0, fixture.Guard.Calls);
        Assert.Equal(0, handler.ExecuteCalls);
    }

    /// <summary>原空白值才使用默认确认文案，原文存在时保持逐字符一致。</summary>
    [Theory]
    [InlineData("\u001c\u3000", "您确定原输入吗？")]
    [InlineData("\u00a0\u2007\u202f", "\u00a0\u2007\u202f")]
    [InlineData(" 请确认 ", " 请确认 ")]
    public async Task Input_dialog_confirmation_uses_java_blank_check(string confirmation, string expected)
    {
        using var fixture = new Fixture("dialog-direct", dialogConfirmation: confirmation);
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, []);

        var result = Assert.IsType<OkObjectResult>(await executor.PrepareInputAsync(
            new OriginalBusinessButtonRequest("31", "7"), fixture.Context("Preview")));
        var data = JsonSerializer.SerializeToElement(result.Value, JsonDefaults.Options).GetProperty("data");
        Assert.Equal(expected, data.GetProperty("confirmMsg").GetString());
    }

    /// <summary>通过原按钮执行器验证首尾空白和码点长度，确保传给业务处理器的文本符合原 Java 提交合同。</summary>
    [Theory]
    [InlineData("\u00a0甲", "\u00a0甲", null)]
    [InlineData("\u2007\u202f", "\u2007\u202f", null)]
    [InlineData("\u001c甲😀\u001f", "甲😀", null)]
    [InlineData("\u3000甲😀\t", "甲😀", null)]
    [InlineData("\t\u001d ", null, "请填写说明")]
    [InlineData("\u0085甲😀", null, "说明最多 2 字")]
    public async Task Input_dialog_preserves_java_whitespace_and_codepoint_contract(string input, string? expected, string? message)
    {
        using var fixture = new Fixture("dialog-direct");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, []);
        var request = new OriginalBusinessButtonRequest("31", "7", Values: JsonSerializer.SerializeToElement(new { memo = input }));
        var context = fixture.Context("Preview");

        if (message is not null)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, context));
            Assert.Equal(message, error.Message);
            Assert.Equal(0, handler.ExecuteCalls);
            Assert.Equal(0, fixture.Guard.Calls);
            return;
        }

        var result = Assert.IsType<OkObjectResult>(await executor.ExecuteAsync(request, context));
        Assert.Equal(200, Assert.IsType<R<object>>(result.Value).Code);
        Assert.Equal(expected, handler.Request!.Values!.Value.GetProperty("memo").GetString());
        Assert.Equal(1, fixture.Guard.Released);
    }

    /// <summary>预览令牌只按原空白规则判断是否存在，非空值完整交给手写业务验证。</summary>
    [Theory]
    [InlineData("\u00a0", false)]
    [InlineData("\u0085\u202f", false)]
    [InlineData("\u001e\t\u3000", true)]
    public async Task Original_preview_token_uses_java_blank_check_and_preserves_value(string token, bool blank)
    {
        using var fixture = new Fixture("dialog-parent");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler { Token = token };
        var executor = InputExecutor(fixture, handler, [handler]);
        var request = new OriginalBusinessButtonRequest("31", "7", ParentId: "901");
        var submitted = request with { Values = JsonSerializer.SerializeToElement(new { memo = "甲" }), PreviewToken = token };
        var context = fixture.Context("Preview");

        if (blank)
        {
            var prepareError = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.PrepareInputAsync(request, context));
            Assert.Equal("按钮预览内容无效", prepareError.Message);
            var submitError = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(submitted, context));
            Assert.Equal("请先预览并确认操作", submitError.Message);
            Assert.Equal(0, handler.ExecuteCalls);
            Assert.Equal(0, fixture.Guard.Calls);
            return;
        }

        var prepared = Assert.IsType<OkObjectResult>(await executor.PrepareInputAsync(request, context));
        var data = JsonSerializer.SerializeToElement(prepared.Value, JsonDefaults.Options).GetProperty("data");
        Assert.Equal(token, data.GetProperty("previewToken").GetString());
        var executed = Assert.IsType<OkObjectResult>(await executor.ExecuteAsync(submitted, context));
        Assert.Equal(200, Assert.IsType<R<object>>(executed.Value).Code);
        Assert.Equal(token, handler.Request!.PreviewToken);
        Assert.Equal(1, fixture.Guard.Released);
    }

    /// <summary>发布弹窗时以原规则处理标题、标签、占位文字和路径字段。</summary>
    [Fact]
    public void Input_dialog_configuration_keeps_java_text_whitespace_contract()
    {
        var definition = JsonSerializer.Serialize(new
        {
            path = "\u001c/admin/custom/example/save\u001f",
            inputDialog = new
            {
                title = "\u00a0合同说明\u202f",
                fields = new[] { new { key = "memo", type = "textarea", label = "\u2007说明\u2007", placeholder = "\u001c\u3000" } }
            }
        });

        var action = ButtonInputAction.Parse(definition, "原按钮", "Edit", apiAction: true, "NotSave", batch: false)!;

        Assert.Equal("/admin/custom/example/save", action.Path);
        Assert.Equal("\u00a0合同说明\u202f", action.Dialog.Title);
        var field = Assert.Single(action.Dialog.Fields);
        Assert.Equal("\u2007说明\u2007", field.Label);
        Assert.Null(field.Placeholder);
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

    /// <summary>已授权的原普通按钮遇到失效记录时返回业务提示，拒绝授权的分支仍由原权限守卫处理。</summary>
    [Fact]
    public async Task Ordinary_button_unavailable_record_returns_original_business_error()
    {
        using var fixture = new Fixture();
        fixture.Reader.Visible = false;
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, []);
        var request = new OriginalBusinessButtonRequest("31", "9007199254740993");
        var context = fixture.Context("Preview");

        fixture.Authorization.AllowButton = false;
        await Assert.ThrowsAsync<SecurityException>(() => executor.ExecuteAsync(request, context));
        Assert.Equal(0, fixture.Reader.Calls);
        fixture.Authorization.AllowButton = true;

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, context));
        Assert.Equal("当前记录不存在或已删除", error.Message);
        Assert.Equal(9007199254740993L, fixture.Reader.Id);
        Assert.Equal(1, fixture.Reader.Calls);

        fixture.Reader.Deny = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => executor.ExecuteAsync(request, context));
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);
    }

    /// <summary>记录按钮缺少 ID 时恢复原业务提示且不查询记录，非空非法 ID 继续校验。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task Ordinary_button_missing_record_id_returns_original_business_error(string? id)
    {
        using var fixture = new Fixture();
        var handler = new InputHandler();
        var executor = InputExecutor(fixture, handler, []);
        var request = new OriginalBusinessButtonRequest("31", id);
        var context = fixture.Context("Preview");

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => executor.ExecuteAsync(request, context));
        Assert.Equal("当前记录ID不能为空", error.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => executor.ExecuteAsync(request with { EntityId = "1e2" }, context));
        Assert.Equal(0, fixture.Reader.Calls);
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);
    }

    /// <summary>原中央入口对空成功响应给出业务失败，并保留有效业务回执和授权状态。</summary>
    [Theory]
    [InlineData("no-content", true)]
    [InlineData("ordinary-no-content", true)]
    [InlineData("empty-status", true)]
    [InlineData("empty-result", true)]
    [InlineData("empty-object", true)]
    [InlineData("empty-json", true)]
    [InlineData("blank-content", true)]
    [InlineData("blank-object", true)]
    [InlineData("business-error", false)]
    [InlineData("unauthorized", false)]
    public async Task Original_button_returns_business_error_when_handler_has_no_reply(string kind, bool empty)
    {
        var hasDialog = kind != "ordinary-no-content";
        using var fixture = new Fixture(hasDialog ? "dialog-direct" : "");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler
        {
            Reply = kind switch
            {
                "no-content" or "ordinary-no-content" => new NoContentResult(),
                "empty-status" => new StatusCodeResult(202),
                "empty-result" => new EmptyResult(),
                "empty-object" => new OkObjectResult(null),
                "empty-json" => new JsonResult(null),
                "blank-content" => new ContentResult { Content = "  " },
                "blank-object" => new OkObjectResult("  "),
                "business-error" => new OkObjectResult(R<object>.Error("原业务拒绝")),
                _ => new UnauthorizedResult()
            }
        };
        var request = new OriginalBusinessButtonRequest("31", "7",
            Values: hasDialog ? JsonSerializer.SerializeToElement(new { memo = "甲" }) : null);

        var result = await InputExecutor(fixture, handler, []).ExecuteAsync(request, fixture.Context("Preview"));

        if (empty)
            AssertEmptyButtonReply(result);
        else
            Assert.Same(handler.Reply, result);
        Assert.Equal(1, handler.ExecuteCalls);
        Assert.Equal(1, fixture.Guard.Released);
    }

    /// <summary>原预览没有返回业务对象时，也返回相同回执且不进入执行租约。</summary>
    [Fact]
    public async Task Input_dialog_returns_original_error_when_preview_has_no_reply()
    {
        using var fixture = new Fixture("dialog-parent");
        fixture.Authorization.AllowPage = true;
        var handler = new InputHandler { ReturnEmptyPreview = true };
        var request = new OriginalBusinessButtonRequest("31", "7", ParentId: "901");

        var result = await InputExecutor(fixture, handler, [handler]).PrepareInputAsync(request, fixture.Context("Preview"));

        AssertEmptyButtonReply(result);
        Assert.Equal(1, handler.PreviewCalls);
        Assert.Equal(0, handler.ExecuteCalls);
        Assert.Equal(0, fixture.Guard.Calls);
    }

    /// <summary>空回执保持 HTTP 200 和原页面统一业务失败对象。</summary>
    private static void AssertEmptyButtonReply(IActionResult result)
    {
        var response = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(200, response.StatusCode);
        var reply = Assert.IsType<R<object>>(response.Value);
        Assert.Equal(500, reply.Code);
        Assert.Equal("按钮执行失败：返回内容为空", reply.Msg);
        Assert.Null(reply.Data);
        Assert.Empty(reply.Map);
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
        internal IActionResult? Reply;
        internal bool ReturnEmptyPreview;
        internal string Token = "v1";

        public Task<R<JsonElement?>> PreviewAsync(OriginalBusinessButtonRequest request, CancellationToken cancellationToken)
        {
            PreviewCalls++;
            if (ReturnEmptyPreview) return Task.FromResult<R<JsonElement?>>(null!);
            return Task.FromResult(R<JsonElement?>.Success(JsonSerializer.SerializeToElement(new { lines = new[] { "预览" }, previewToken = Token })));
        }

        public Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request, CancellationToken cancellationToken)
        {
            ExecuteCalls++;
            Request = request;
            return Task.FromResult(Reply ?? new OkObjectResult((request.PreviewToken is null || request.PreviewToken == Token)
                ? R<object>.Success() : R<object>.Error("预览状态已变化")));
        }
    }
}
