using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Agent;

/// <summary>Agent只消费宿主固定发布的资源和身份范围，不能借客户端项目参数扩大签发域。</summary>
public interface IAgentHostResources : ISecurityResourceRegistry
{
    AgentHostCatalog AgentCatalog { get; }
}

/// <summary>能力目录实际使用的最小只读快照，不暴露可变元数据或数据库连接。</summary>
public sealed record AgentPublishedPage(string ProjectId, string Id, string Name, string TableName,
    bool RequiresParent, IReadOnlyList<string> RequiredCreateFields)
{
    public string TableId { get; init; } = "";
    public bool IsFunctionTable { get; init; }
    public bool CanUpdate { get; init; }
    public string ReadOnlyCondition { get; init; } = "";
    public bool HasOwnedActionSource { get; init; }
    internal IReadOnlyDictionary<string,string>? RecordNames {get;init;}
    internal IReadOnlySet<string> RecordJsonColumns { get; init; } = FrozenSet<string>.Empty;
    internal IReadOnlySet<string> RecordMonthColumns { get; init; } = FrozenSet<string>.Empty;
    internal IReadOnlyDictionary<string, bool> RecordArrayColumns { get; init; } = FrozenDictionary<string, bool>.Empty;
    internal IReadOnlyDictionary<string,string> RecordConstantDisplays { get; init; } = FrozenDictionary<string,string>.Empty;
    internal IReadOnlyDictionary<string,GeneratedRuleAliasAttribute> RecordRelationAliases { get; init; } =
        FrozenDictionary<string,GeneratedRuleAliasAttribute>.Empty;
    internal IReadOnlySet<string> UnpublishedRelationAliases { get; init; } = FrozenSet<string>.Empty;
    internal IReadOnlySet<string> ButtonJsonColumns { get; init; } = FrozenSet<string>.Empty;
    internal IReadOnlySet<string> ButtonArrayColumns { get; init; } = FrozenSet<string>.Empty;
    internal IReadOnlyDictionary<string,bool> RecordCalendarFields { get; init; } = FrozenDictionary<string,bool>.Empty;
    internal IReadOnlyDictionary<string,bool> RecordTimeFields { get; init; } = FrozenDictionary<string,bool>.Empty;

    /// <summary>显示名是页级可读的标量，原实体属性继续通过既有绑定解析。</summary>
    internal bool BindsReadOnlyField(string field)
    {
        var root=field.Split('.')[0];
        if(RecordRelationAliases.TryGetValue(root,out var relation))
            return root==field||relation.IsArray&&field==root+".length";
        return RecordConstantDisplays.ContainsKey(root) ? root==field : RecordNames?.ContainsKey(root)==true;
    }
}

/// <summary>按钮路径、确认与可见规则来自发布快照，不能被调用方元数据或请求覆盖。</summary>
public sealed record AgentPublishedButton(string Id, AgentPublishedPage Page, string Path, bool ConfirmationRequired,
    string ConfirmationMessage, string Visibility)
{
    internal string Name { get; init; } = "";
    internal ButtonInputDialog? InputDialog { get; init; }
    internal ButtonVisibilityRule? Rule {get;init;}
    internal IReadOnlySet<string> JsonRuleFields { get; init; } = FrozenSet<string>.Empty;
    internal ReadOnlyConditionRule? ReadOnlyRule {get;init;}
    internal IReadOnlyDictionary<string,string> RecordNames {get;init;} = FrozenDictionary<string,string>.Empty;
}

/// <summary>平台保持原平台身份规则；独立应用只允许自身发布后台，不产生平台管理员身份。</summary>
public sealed class AgentHostCatalog
{
    private readonly FrozenDictionary<string, AgentPublishedPage> pages;
    private readonly FrozenSet<string> adminTypes;
    private readonly FrozenDictionary<string, AgentPublishedButton> buttons;
    private readonly bool platform;
    public string PendingProjectId { get; }
    public string ApprovalPermissionMessage => platform ? "批准Agent授权需要平台管理员权限。" : "批准Agent授权需要当前应用后台的超级角色。";

    /// <summary>只冻结已验证的发布页、必填规则和签发后台，不保存调用者可变对象。</summary>
    private AgentHostCatalog(MetadataCatalog issuer, IReadOnlyList<MetadataCatalog> catalogs, bool platform, Assembly? generatedAssembly)
    {
        foreach (var catalog in catalogs) MetadataValidation.Validate(catalog);
        if (!long.TryParse(issuer.YzProjectId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new InvalidOperationException("Agent签发项目必须为已发布的有效ID。");
        PendingProjectId = issuer.YzProjectId; this.platform = platform;
        adminTypes = issuer.YzAdminTypes.Where(admin => admin.YzProjectId == issuer.YzProjectId).Select(admin => admin.Id).ToFrozenSet(StringComparer.Ordinal);
        var generatedAliases=generatedAssembly?.GetCustomAttributes<GeneratedRuleAliasAttribute>().ToArray()??[];
        var relationAliases=generatedAliases
            .ToLookup(alias=>(alias.ProjectId,alias.TableId,alias.PageId));
        var tableAliases=generatedAliases.ToLookup(alias=>(alias.ProjectId,alias.TableId));
        var definitions = catalogs.SelectMany(catalog => catalog.ConfigPages.Select(page =>
        {
            var table = catalog.ConfigTables.Single(table => table.Id == page.ConfigTableId);
            var fields = catalog.ConfigPageColumns.Where(field => field.ConfigPageId == page.Id).ToArray();
            var visibleFieldIds = fields.Where(IsVisibleRecordField).Select(field => field.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
            var tableColumns = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id &&
                !ExactDataManageValues.IsSensitiveField(column.ColumnName)).ToArray();
            var visibleColumns=tableColumns.Where(column=>visibleFieldIds.Contains(column.Id)||column.ColumnName=="id").ToArray();
            var visibleNames=visibleColumns.SelectMany(column=>RecordFieldNames(column.ColumnName)).ToHashSet(StringComparer.Ordinal);
            var constantDisplays = visibleColumns.Where(column => table.IsFunctionTable != 1 && column.IsVirtualColumn == 0 &&
                    (column.ControlKind is "ConstList" or "ConstDownList"))
                .GroupBy(column=>GeneratedRecordJsonName(column.ColumnName)+"Show",StringComparer.Ordinal)
                .Where(group=>!visibleNames.Contains(group.Key)&&group.Count()==1)
                .ToFrozenDictionary(group=>group.Key,group=>group.Single().ColumnName,StringComparer.Ordinal);
            var arrayColumns = tableColumns.Where(column => column.IsVirtualColumn == 0 &&
                ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind))
                .ToFrozenDictionary(column => column.ColumnName, column => ArrayFieldControl.IsLegacyMedia(column.ControlKind), StringComparer.Ordinal);
            var jsonColumns = tableColumns.Where(column =>
                column.LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase) &&
                column.ControlKind is not ("FileLibrary" or "MultiCheckBoxDatabase" or "MultiSelectPage")).ToArray();
            // 功能表的按钮读取当前表单。虚拟字段可用，只有列表勾选的字段不会进入表单绑定。
            var functionForm = table.IsFunctionTable == 1;
            var buttonFieldIds = functionForm
                ? fields.Where(field => field.IsVisibleInEdit()).Select(field => field.ConfigColumnId).ToHashSet(StringComparer.Ordinal)
                : visibleFieldIds;
            var buttonColumns = tableColumns.Where(column => buttonFieldIds.Contains(column.Id) &&
                (functionForm ? !MetadataNames.IsSystemColumn(column.ColumnName) : column.IsVirtualColumn == 0)).ToArray();
            var buttonArrays = buttonColumns.Where(column => ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind))
                .Select(column => column.ColumnName).ToFrozenSet(StringComparer.Ordinal);
            var required = fields.Where(DeclaresRequiredInput)
                .Select(field => (Field: field, Column: catalog.ConfigColumns.Single(column => column.Id == field.ConfigColumnId)))
                .Where(entry => RequiresCreateInput(entry.Field, entry.Column))
                .Select(entry => GeneratedRecordJsonName(entry.Column.ColumnName))
                .Distinct(StringComparer.Ordinal).ToArray();
            var recordNames=CompileRecordNames(catalog,table,visibleFieldIds,out var implicitAliases);
            var pageAliases=relationAliases[(catalog.YzProjectId,table.Id,page.Id)]
                .ToFrozenDictionary(binding=>binding.Alias,StringComparer.Ordinal);
            var unavailableAliases=tableAliases[(catalog.YzProjectId,table.Id)]
                .SelectMany(binding=>RecordFieldNames(binding.Storage).Append(binding.Alias)).Concat(implicitAliases)
                .Where(alias=>!pageAliases.ContainsKey(alias)&&recordNames?.ContainsKey(alias)!=true).ToFrozenSet(StringComparer.Ordinal);
            return new AgentPublishedPage(catalog.YzProjectId, page.Id, page.Name, table.TableName,
                RequiresParent(page.WhereSql,table,catalog), Array.AsReadOnly(required))
            {
                TableId = table.Id, IsFunctionTable = functionForm, RecordNames=recordNames,
                RecordJsonColumns = jsonColumns.Select(column => column.ColumnName).ToFrozenSet(StringComparer.Ordinal),
                RecordMonthColumns = tableColumns.Where(column => column.ControlKind is "month" or "Month")
                    .Select(column => column.ColumnName).ToFrozenSet(StringComparer.Ordinal),
                RecordArrayColumns = arrayColumns,
                ButtonArrayColumns = buttonArrays,
                RecordConstantDisplays = constantDisplays,
                RecordRelationAliases = pageAliases,
                UnpublishedRelationAliases = unavailableAliases,
                RecordCalendarFields = CompileRuleFieldModes(visibleColumns,recordNames,pageAliases,
                    column=>CalendarColumnDefault.RuleDateOnly(column.LogicalType,column.ControlKind),
                    relation=>relation.CalendarType switch{"date"=>true,"datetime"=>false,_=>null}),
                RecordTimeFields = CompileRuleFieldModes(visibleColumns,recordNames,pageAliases,
                    column=>ClockTimeValue.RuleIsClock(column.LogicalType,column.ControlKind),
                    relation=>relation.TimeType switch{"clock"=>true,"duration"=>false,_=>null}),
                ButtonJsonColumns = buttonColumns.Where(column => column.LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase) &&
                        !buttonArrays.Contains(column.ColumnName))
                    .Select(column => column.ColumnName).ToFrozenSet(StringComparer.Ordinal),
                CanUpdate = PageUpdatePolicy.CanUpdate(page),
                ReadOnlyCondition = page.Extra.GetValueOrDefault("readOnlyCondition").ToString(),
                HasOwnedActionSource = table.YzProjectId == catalog.YzProjectId && page.YzProjectId == catalog.YzProjectId
            };
        })).ToArray();
        if (definitions.Select(page => page.Id).Distinct(StringComparer.Ordinal).Count() != definitions.Length)
            throw new InvalidOperationException("Agent发布目录存在重复页面ID。");
        pages = definitions.ToFrozenDictionary(page => page.Id, StringComparer.Ordinal);
        // 无效/重复业务声明只从业务目录排除，不影响既有标准页面目录。
        var published = catalogs.SelectMany(catalog => catalog.ConfigButtons.Select(button => PublishButton(catalog, button)))
            .OfType<AgentPublishedButton>().ToArray();
        var duplicateIds = catalogs.SelectMany(catalog => catalog.ConfigButtons).Where(button => button.ValueKind == JsonValueKind.Object)
            .Select(button => Text(button, "id")).GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() != 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        buttons = published.Where(button => !duplicateIds.Contains(button.Id)).ToFrozenDictionary(button => button.Id, StringComparer.Ordinal);
    }

    /// <summary>仅平台宿主使用；各项目页面仍按实际账号当前权限过滤。</summary>
    public static AgentHostCatalog ForPlatform(MetadataCatalog platform, MetadataCatalog demo) => ForPlatform(platform,demo,null);
    /// <summary>只从宿主编译的生成程序集登记按页发布的自动名称。</summary>
    public static AgentHostCatalog ForPlatform(MetadataCatalog platform,MetadataCatalog demo,Assembly? generatedAssembly) =>
        new(platform,[platform,demo],true,generatedAssembly);
    /// <summary>由完整包的已核编译目录构造；不接受外部目录补充后台、页面或平台身份标志。</summary>
    public static AgentHostCatalog ForApplication(MetadataCatalog application) => ForApplication(application,null);
    /// <summary>独立应用的规则绑定来自同一生成程序集。</summary>
    public static AgentHostCatalog ForApplication(MetadataCatalog application,Assembly? generatedAssembly) =>
        new(application,[application],false,generatedAssembly);
    /// <summary>固定页面ID只能命中一份发布快照；未知页面不进入能力目录。</summary>
    public AgentPublishedPage? FindPage(string id) => pages.GetValueOrDefault(id);
    /// <summary>只返回固定且唯一的业务按钮，未知或归属冲突不自动猜测。</summary>
    public AgentPublishedButton? FindButton(string id) => buttons.GetValueOrDefault(id);
    /// <summary>原业务按钮路径必须是本应用绝对路径，确认不能由动作声明反向修改。</summary>
    private AgentPublishedButton? PublishButton(MetadataCatalog catalog, JsonElement button)
    {
        if (button.ValueKind != JsonValueKind.Object || Text(button, "actionType") != "1") return null;
        ButtonInputAction? input;
        try { input = ButtonInputAction.Parse(button); }
        catch (ArgumentException) { return null; }
        var id = Text(button, "id"); var page = FindPage(Text(button, "configPageId")); var path = input?.Path ?? Text(button, "sql");
        if (input is not null && page is { IsFunctionTable: true }) return null;
        if (string.IsNullOrWhiteSpace(id) || page is null || !page.HasOwnedActionSource || page.ProjectId != catalog.YzProjectId
            || Text(button, "yzProjectId") is var project && project.Length != 0 && project != page.ProjectId
            || Text(button, "configTableId") is var table && table.Length != 0 && table != page.TableId || !IsApplicationPath(path)) return null;
        var visibility = Text(button, "visibleScheme");
        // 可写按钮沿原Java受限语法发布；不支持的条件仍拒绝，普通按钮不额外套页面只读规则。
        if (visibility is not ("Normal" or "AlwaysVisible" or "VisibleWhenWritable")
            || visibility == "VisibleWhenWritable" && !page.CanUpdate) return null;
        ButtonVisibilityRule rule;ReadOnlyConditionRule? readOnly=null;
        try
        {
            rule=ButtonVisibilityRule.Compile(Text(button,"visibleRuleJson"),page.RecordCalendarFields,page.RecordTimeFields);
            if(visibility=="VisibleWhenWritable"&&!page.IsFunctionTable)readOnly=ReadOnlyConditionRule.Compile(page.ReadOnlyCondition);
        }
        catch(ArgumentException){return null;}
        var names=page.RecordNames;if(names is null)return null;
        if(readOnly is not null&&readOnly.Fields.Any(field=>!page.BindsReadOnlyField(field)))return null;
        // 已知常量的隐藏标签不得被当成空值，从而意外命中按钮判空规则。
        var unavailableDisplays = catalog.ConfigColumns.Where(column => column.ConfigTableId == page.TableId &&
                column.ControlKind is "ConstList" or "ConstDownList")
            .Select(column => GeneratedRecordJsonName(column.ColumnName)+"Show")
            .Where(field => !names.ContainsKey(field) && !page.RecordConstantDisplays.ContainsKey(field)).ToHashSet(StringComparer.Ordinal);
        if(rule.Fields.Any(field=>unavailableDisplays.Contains(field)||page.UnpublishedRelationAliases.Contains(field.Split('.')[0])))return null;
        // 按钮的数组及 JSON 路径仅绑定当前页按用途发布的字段。
        var jsonFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in rule.Fields.Where(value => value.Contains('.')))
        {
            if (ButtonVisibilityRule.ArrayLengthRoot(field) is { } arrayRoot &&
                (page.RecordRelationAliases.GetValueOrDefault(arrayRoot)?.IsArray == true ||
                 names.TryGetValue(arrayRoot, out var arrayColumn) && page.ButtonArrayColumns.Contains(arrayColumn)))
                continue;
            var root = ButtonVisibilityRule.JsonPathRoot(field);
            if (root is null || !names.TryGetValue(root, out var physical) || !page.ButtonJsonColumns.Contains(physical))
                return null;
            jsonFields.Add(root);
        }
        return new(id, page, path, Text(button, "isNeedConfirm") == "1" || Text(button, "isNeedConfirm").Equals("true", StringComparison.OrdinalIgnoreCase), Text(button, "confirmMsg"), visibility)
        {
            Rule=rule, ReadOnlyRule=readOnly, RecordNames=names.ToFrozenDictionary(StringComparer.Ordinal),
            Name = Text(button, "name"), InputDialog = input?.Dialog,
            JsonRuleFields=jsonFields.ToFrozenSet(StringComparer.Ordinal)
        };
    }
    /// <summary>日期和 TIME 仅使用当前页可读列或经过生成证明的关系名称绑定。</summary>
    private static IReadOnlyDictionary<string,bool> CompileRuleFieldModes(IReadOnlyList<ColumnMetadata> visible,
        IReadOnlyDictionary<string,string>? names,IReadOnlyDictionary<string,GeneratedRuleAliasAttribute> relations,
        Func<ColumnMetadata,bool?> columnMode,Func<GeneratedRuleAliasAttribute,bool?> relationMode)
    {
        var columns=visible.Select(column=>(column.ColumnName,Mode:columnMode(column)))
            .Where(column=>column.Mode.HasValue).ToDictionary(column=>column.ColumnName,column=>column.Mode!.Value,StringComparer.Ordinal);
        var fields=new Dictionary<string,bool>(StringComparer.Ordinal);
        if(names is not null)
            foreach(var (alias,column) in names)
                if(columns.TryGetValue(column,out var mode))fields.Add(alias,mode);
        foreach(var (alias,relation) in relations)
        {
            if(relation.IsTextDisplay)fields.Remove(alias);
            else if(relationMode(relation) is {} mode)fields[alias]=mode;
        }
        return fields.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>使用发布条件的变量节点识别父范围，文字和 LIKE 模式中的拼写保持字面值。</summary>
    private static bool RequiresParent(string whereSql,TableMetadata table,MetadataCatalog catalog)
    {
        if(!whereSql.Contains("@parent",StringComparison.OrdinalIgnoreCase))return false;
        try
        {
            var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
            var condition=FixedConditionPlan.Compile(whereSql,columns.Select(column=>column.ColumnName));
            return condition.Variables.Any(variable=>variable.StartsWith("parent",StringComparison.OrdinalIgnoreCase));
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // 旧定义无法证明时保留既有父门禁，不凭解析失败取消范围。
            return true;
        }
    }

    /// <summary>沿用生成表单的原编辑开关优先级，只读字段不能成为创建参数。</summary>
    private static bool DeclaresRequiredInput(PageColumnMetadata field)
    {
        var inEdit = field.Extra.TryGetValue("isInEdit", out var edit) ? Enabled(edit) : field.IsEdit == 1;
        return inEdit && !Enabled(field.Extra.GetValueOrDefault("isReadOnly")) &&
            field.HasRequiredFlag();

    }

    /// <summary>与生成列表和详情一致，原显式开关优先于旧标志。</summary>
    private static bool IsVisibleRecordField(PageColumnMetadata field) =>
        (field.Extra.TryGetValue("isInGrid", out var grid) ? Enabled(grid) : field.IsShow == 1) ||
        (field.Extra.TryGetValue("isInEdit", out var edit) ? Enabled(edit) : field.IsEdit == 1);

    private static bool Enabled(JsonElement value) => value.ValueKind == JsonValueKind.True || value.ToString() == "1";

    /// <summary>Agent 仅预要求无默认、无初始值的固定必填字段，条件必填由实际生成服务判断。</summary>
    private static bool RequiresCreateInput(PageColumnMetadata field, ColumnMetadata column)
    {
        if (column.DefaultValue.Length != 0) return false;
        var initial = field.Extra.GetValueOrDefault("initValue");
        if (initial.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ||
            initial.ValueKind == JsonValueKind.String && !JavaWhitespace.IsBlank(initial.GetString())) return false;
        var visible = column.Extra.GetValueOrDefault("visibleCondition");
        try { return ButtonVisibilityRule.Compile(visible.ToString()).Fields.Count == 0; }
        catch (ArgumentException) { return true; }
    }

    /// <summary>页面和按钮共用冻结的物理/JSON别名，只按真实元数据声明绑定，不读客户端字段定义。</summary>
    private static IReadOnlyDictionary<string,string>? CompileRecordNames(MetadataCatalog catalog,TableMetadata table,
        IReadOnlySet<string> visibleFields,out string[] implicitAliases)
    {
        implicitAliases=[];
        var names=new Dictionary<string,string>(StringComparer.Ordinal){["id"]="id"};
        IReadOnlyList<ColumnMetadata> columns;
        try{columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id)).ToArray();}
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException){return null;}
        // 与生成实体使用同一隐式关系列展开；国家等逻辑祖先不能因未显式配置而从规则目录消失。
        // 未作为普通字段开放的自树叶名与自动多值缓存，都只通过当前页的生成证明绑定。
        var implicitFields=columns.Where(column=>IsAutomaticNameCache(column)||!visibleFields.Contains(column.Id)&&
            CascadeTreeStorageColumns.IsSelfTreeNameField(table,columns,column.ColumnName)).ToHashSet();
        implicitAliases=implicitFields.SelectMany(column=>RecordFieldNames(column.ColumnName)).ToArray();
        foreach(var column in columns.Where(column=>!implicitFields.Contains(column)))
            foreach(var name in RecordFieldNames(column.ColumnName))
            {if(names.TryGetValue(name,out var previous)&&previous!=column.ColumnName)return null;names[name]=column.ColumnName;}
        return names.ToFrozenDictionary(StringComparer.Ordinal);
    }
    /// <summary>常量显示别名不能覆盖本页已发布的实体字段名。</summary>
    private static string[] RecordFieldNames(string column) => [column, JsonName(column), GeneratedRecordJsonName(column), MetadataNames.OriginalRuleFieldName(column)];
    /// <summary>自动缓存列由生成页面单独发布。</summary>
    private static bool IsAutomaticNameCache(ColumnMetadata column) =>
        column.Id.StartsWith(MultiNameStorageColumns.ReservedIdPrefix,StringComparison.Ordinal);
    /// <summary>按钮字段同时兼容原命名与生成器Pascal/Camel规则；最终属性按真实Column.Name绑定。</summary>
    private static string GeneratedRecordJsonName(string name)
    {
        var value=string.Concat(name.Split('_',StringSplitOptions.RemoveEmptyEntries).Select(part=>char.ToUpperInvariant(part[0])+part[1..]));
        return value.Length==0?"":char.ToLowerInvariant(value[0])+value[1..];
    }
    /// <summary>严格匹配本应用路径，不接收外链、查询片段或向上路径。</summary>
    internal static bool IsApplicationPath(string path) => path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal)
        && !path.Contains('\\') && !path.Contains('?') && !path.Contains('#') && !path.Contains("..", StringComparison.Ordinal) && !path.Any(char.IsControl);
    /// <summary>兼容原按钮字符串/数字配置，缺失与null保留为空。</summary>
    private static string Text(JsonElement value, string name) => value.TryGetProperty(name, out var field) && field.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? field.ToString() : "";
    /// <summary>身份域来自实际账号/后台/项目链；迁出签发域后旧授权不能再换取凭据。</summary>
    public bool IsEligibleRealm(PrincipalRoleRealm realm) => platform ? realm.IsPlatformRealm
        : OwnsIssuerRealm(realm.ProjectId,realm.AdminTypeId);
    /// <summary>只匹配固定签发项目与发布后台，不把该匹配结果当作平台管理员身份。</summary>
    public bool OwnsIssuerRealm(string projectId,string adminTypeId)=>projectId==PendingProjectId&&adminTypes.Contains(adminTypeId);
    /// <summary>人工批准同时要求真实签发域与当前超级角色，不从工作区或客户端选项推断。</summary>
    public bool CanApprove(PrincipalRoleRealm realm) => platform ? realm.IsPlatformAdministrator : IsEligibleRealm(realm) && realm.IsSuper;
    /// <summary>沿用现有原字段JSON命名规则，冻结后的元数据变化不能修改已签发目录。</summary>
    private static string JsonName(string name) => Regex.Replace(name, "_([a-z])", match => match.Groups[1].Value.ToUpperInvariant());
}
