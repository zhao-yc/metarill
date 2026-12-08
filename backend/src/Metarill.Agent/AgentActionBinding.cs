using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Metarill.Runtime.Agent;

/// <summary>显式动作只绑定MVC真实DTO与生成器发布的实体读取入口，拒绝任意回调或客户端范围。</summary>
internal sealed record AgentActionBinding(AgentPublishedButton Button, Type BodyType, AgentActionBinding.IdentifierBinding? Record,
    AgentActionBinding.IdentifierBinding? Parent,
    GeneratedPageAccessAttribute? Access, MethodInfo? Reader)
{
    internal sealed record IdentifierBinding(string Name, string Source, Type ValueType, PropertyInfo? Property = null);

    /// <summary>只收录唯一POST、严格对象请求和同路径按钮；不按方法名猜测业务能力。</summary>
    public static IndexedCapability? Compile(ControllerActionDescriptor action, AgentHostCatalog catalog,
        IReadOnlyList<ControllerActionDescriptor> registered)
    {
        var declaration = action.MethodInfo.GetCustomAttribute<AgentActionAttribute>();
        if (declaration is null || !ValidId(declaration.Id) || string.IsNullOrWhiteSpace(declaration.Name)) return null;
        var methods = action.ActionConstraints?.OfType<HttpMethodActionConstraint>().SelectMany(value => value.HttpMethods).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var route = action.AttributeRouteInfo?.Template ?? "";
        if (methods.Length != 1 || methods[0] != "POST" || !route.TrimStart('/').StartsWith("api/", StringComparison.Ordinal)) return null;
        var path = "/" + route.TrimStart('/')[4..]; var button = catalog.FindButton(declaration.ButtonId);
        // 弹窗使用已发布的 Web 准备和提交协议，普通 Agent 声明不能绕过字段与预览检查。
        if (button is null || button.InputDialog is not null || !AgentHostCatalog.IsApplicationPath(path) || button.Path != path) return null;
        var parameters = action.Parameters.OfType<ControllerParameterDescriptor>()
            .Where(parameter => parameter.ParameterType != typeof(CancellationToken) && parameter.BindingInfo?.BindingSource != BindingSource.Services).ToArray();
        var bodies = parameters.Where(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Body).ToArray();
        if (bodies.Length != 1 || !TypedRequest(bodies[0].ParameterType)) return null;
        var body = bodies[0]; var schema = AgentJsonSchema.Create(body.ParameterType);
        var bindings = new List<IdentifierBinding>();
        foreach (var property in body.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetMethod is null || property.SetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0
                || property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition == JsonIgnoreCondition.Always) continue;
            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            bindings.Add(new(name, "body", property.PropertyType, property));
        }
        var published = new List<AgentCapabilityParameter> { new(body.Name, "body", true, schema) };
        foreach (var parameter in parameters.Where(parameter => parameter != body))
        {
            var source = parameter.BindingInfo?.BindingSource;
            var kind = source == BindingSource.Path ? "path" : source == BindingSource.Query ? "query" : null;
            if (kind is null || !ScalarIdentifier(parameter.ParameterType)) return null;
            var name = parameter.BindingInfo?.BinderModelName ?? parameter.Name;
            bindings.Add(new(name, kind, parameter.ParameterType));
            published.Add(new(name, kind, kind == "path" || name == "parentId" && button.Page.RequiresParent, AgentJsonSchema.Create(parameter.ParameterType)));
        }
        var record = bindings.Where(binding => binding.Name == declaration.RecordIdField).ToArray();
        var parent = bindings.Where(binding => binding.Name == "parentId").ToArray();
        if (record.Length > 1 || parent.Length > 1 || !button.Page.IsFunctionTable && (record.Length != 1 || string.IsNullOrWhiteSpace(declaration.RecordIdField))
            || button.Page.RequiresParent && parent.Length != 1) return null;
        if (record.Any(binding => !ScalarIdentifier(binding.ValueType))
            || parent.Any(binding => !ScalarIdentifier(binding.ValueType))) return null;
        if(!TryRecordAccess(button,registered,out var access,out var reader))return null;
        var recordSource = record.SingleOrDefault(); var parentSource = parent.SingleOrDefault();
        var required = schema.GetValueOrDefault("required") is IEnumerable<string> existing ? existing.ToList() : [];
        if (!button.Page.IsFunctionTable && recordSource?.Source == "body") required.Add(declaration.RecordIdField);
        if (button.Page.RequiresParent && parentSource?.Source == "body") required.Add("parentId");
        if (required.Count > 0) schema["required"] = required.Distinct(StringComparer.Ordinal).ToArray();
        var binding = new AgentActionBinding(button, body.ParameterType, recordSource, parentSource, access, reader);
        var descriptor = new AgentCapability("action:" + declaration.Id, declaration.Name, declaration.Description, "action", path, "POST",
            button.Page.Id, button.Id, button.ConfirmationRequired, button.ConfirmationMessage, published.AsReadOnly(), schema,
            AgentJsonSchema.Create(ReturnType(action.MethodInfo.ReturnType)));
        return new(descriptor, action, button.Page.ProjectId, "button") { BusinessAction = binding };
    }

    /// <summary>Web原按钮与Agent共享真实生成Service归属证明，不按类名选择任意服务。</summary>
    internal static bool TryRecordAccess(AgentPublishedButton button,IReadOnlyList<ControllerActionDescriptor> registered,out GeneratedPageAccessAttribute? access,out MethodInfo? reader)
    {
        access=null;reader=null;
        if (!button.Page.IsFunctionTable)
        {
            var sources = registered.Select(value => value.ControllerTypeInfo.AsType()).Distinct()
                .Where(type => type.Namespace?.Contains(".Generated.Controllers", StringComparison.Ordinal) == true)
                .Select(type => (Type: type, Access: type.GetCustomAttribute<GeneratedPageAccessAttribute>()))
                .Where(value => value.Access?.PageId == button.Page.Id).ToArray();
            if (sources.Length != 1) return false;
            var source = sources[0]; var selected = source.Access!; access=selected;
            if (selected.TableId != button.Page.TableId || selected.ServiceType.Assembly != source.Type.Assembly || selected.EntityType.Assembly != source.Type.Assembly
                || source.Type.GetConstructors().Length != 1 || source.Type.GetConstructors()[0].GetParameters().Count(parameter => parameter.ParameterType == selected.ServiceType) != 1
                || selected.ReadMethod != "ReadButtonRecord" + button.Page.Id + "Async") return false;
            reader = selected.ServiceType.GetMethod(selected.ReadMethod, BindingFlags.Public | BindingFlags.Instance, [typeof(long), typeof(string), typeof(string), typeof(RuntimeActor), typeof(CancellationToken)]);
            if (reader is null || reader.ReturnType != typeof(Task<>).MakeGenericType(selected.EntityType)) return false;
        }
        return true;
    }

    /// <summary>使用宿主MVC相同JSON配置绑定实际DTO，再从当前请求及生成记录入口证明范围。</summary>
    public async Task ValidateAsync(HttpContext context, ReadOnlyMemory<byte> body, IRuntimeAuthorization authorization)
    {
        if (!context.Request.HasJsonContentType()) throw InvalidRequest();
        var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        object value;
        try { value = JsonSerializer.Deserialize(body.Span, BodyType, options) ?? throw InvalidRequest(); }
        catch (JsonException) { throw InvalidRequest(); }
        var parent = ReadValue(context, value, Parent, options);
        // JSON DTO 保留文本父键原值。其他绑定仍拒绝 MVC 可能转换为空的参数。
        if (Button.Page.RequiresParent &&
            (JavaWhitespace.IsBlank(parent) || Parent?.Source != "body" && string.IsNullOrWhiteSpace(parent)))
            throw InvalidRequest();
        if (Button.Page.IsFunctionTable) return;
        var raw = ReadValue(context, value, Record, options, recordId: true);
        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) throw InvalidRequest();
        if (!await ValidateRecordIfPresentAsync(Button, Access!, Reader!, id, parent, context, authorization))
            throw new UnauthorizedAccessException("业务记录不存在或无权访问。");
    }
    /// <summary>使用当前请求的真实生成 Service。父或子范围无匹配时返回 false，真实查询故障继续传播。</summary>
    internal static async Task<bool> ValidateRecordIfPresentAsync(AgentPublishedButton button, GeneratedPageAccessAttribute access,
        MethodInfo reader, long id, string? parent, HttpContext context, IRuntimeAuthorization authorization)
    {
        // 每次解析当前scope内真实Service；不能随意选第一个注册项或把bool回调视为记录证明。
        var services = context.RequestServices.GetServices(access.ServiceType).ToArray();
        if (services.Length != 1 || services[0] is null) throw new InvalidOperationException("业务动作要求唯一的已发布生成Service。");
        Task task;
        try { task = (Task)reader.Invoke(services[0], [id, parent, button.Id, authorization.RequireActor(), context.RequestAborted])!; }
        catch (TargetInvocationException error) when (error.InnerException is RecordParentScopeException)
        { return false; }
        catch (TargetInvocationException error) when (error.InnerException is UnauthorizedAccessException or SecurityException)
        { throw new UnauthorizedAccessException("业务记录未授权。"); }
        try { await task; }
        catch (RecordParentScopeException) { return false; }
        catch (SecurityException) { throw new UnauthorizedAccessException("业务记录未授权。"); }
        var record=task.GetType().GetProperty("Result")?.GetValue(task);
        if (record is null) return false;
        var options=context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        AgentButtonVisibility.Require(button,record,access.EntityType,options);
        return true;
    }
    /// <summary>拒绝多值/冲突来源，DTO使用实际JSON绑定名，不能校验一条记录后执行另一条。</summary>
    private static string? ReadValue(HttpContext context, object body, IdentifierBinding? binding,
        JsonSerializerOptions options, bool recordId = false)
    {
        if (binding is null) return null;
        var (name, source, declaredType, property) = binding;
        object? value = null;
        if (source == "body")
        {
            if (property is null || options.GetTypeInfo(body.GetType()).Properties.Count(field => field.Name == name && field.AttributeProvider is PropertyInfo info && info == property && field.Set is not null) != 1) throw InvalidRequest();
            return property.GetValue(body) is { } bound ? Convert.ToString(bound, CultureInfo.InvariantCulture) : null;
        }
        if (source == "path") value = context.Request.RouteValues.GetValueOrDefault(name);
        else if (source == "query")
        {
            var values = context.Request.Query[name]; if (values.Count > 1) throw InvalidRequest(); value = values.Count == 1 ? values[0] : null;
        }
        if (value is null) return null;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        var nullable = Nullable.GetUnderlyingType(declaredType);
        var type = nullable ?? declaredType;
        if (type == typeof(string)) return text;
        if (nullable is not null && string.IsNullOrWhiteSpace(text)) return null;
        if (recordId && !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _)) throw InvalidRequest();
        // MVC 对查询和路径整数使用不变区域性的类型转换器。范围校验消费转换后的值，保留实际位宽。
        try
        {
            return Convert.ToString(TypeDescriptor.GetConverter(type).ConvertFrom(null, CultureInfo.InvariantCulture, text), CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            throw InvalidRequest();
        }
    }
    /// <summary>记录与父标识只接受现有整数/字符串协议，不把复杂对象转成标识。</summary>
    private static bool ScalarIdentifier(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var actual && (actual == typeof(string) || actual == typeof(long) || actual == typeof(int));
    /// <summary>明确严格对象DTO才有稳定schema；Entity、字典和原始正文不能作为业务声明。</summary>
    private static bool TypedRequest(Type type) => type.IsClass && !type.IsAbstract && type != typeof(string) && !type.IsArray
        && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type) && type != typeof(object)
        && !(type.Namespace?.Contains(".Entities", StringComparison.Ordinal) ?? false)
        && type.GetCustomAttribute<JsonUnmappedMemberHandlingAttribute>()?.UnmappedMemberHandling == JsonUnmappedMemberHandling.Disallow;
    /// <summary>稳定能力标识不含路径、控制符或任意扩展文本。</summary>
    private static bool ValidId(string id) => id.Length is > 0 and <= 180 && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');
    /// <summary>异步返回按实际响应类型描述，不公开Task内部成员。</summary>
    private static Type ReturnType(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>) ? type.GetGenericArguments()[0] : type;
    /// <summary>所有输入绑定拒绝均发生在台账与业务执行前。</summary>
    private static AgentTaskException InvalidRequest() => new("YZP_INVALID_ACTION_REQUEST", "业务动作请求缺少有效记录、父上下文或严格JSON参数。", 400, "not_applied", "fix_request");
}
