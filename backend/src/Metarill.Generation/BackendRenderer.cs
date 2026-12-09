using System.Globalization;
using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>生成固定类型访问与页级白名单，运行时不解释元数据。</summary>
internal static partial class BackendRenderer
{
    /// <summary>两种存储从同一页面声明决定普通LIKE；保持精确匹配及名称数组的既有分支。</summary>
    private static bool TextPatternColumn(GenerationModel model,PageModel page,ColumnModel column)
    {
        if (column.Type != "string?" || ControlRenderer.UsesScalarCheckboxFilter(column) ||
            ControlRenderer.UsesMultiIdCheckboxFilter(column)) return false;
        var field=model.Catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==column.Source.Id);
        var match=field.Extra.TryGetValue("searchType",out var item)?item.ToString():field.Extra.TryGetValue("matchType",out item)?item.ToString():"";
        return match=="like"||match.Length==0&&column.Source.ControlKind is not("List" or "ConstList" or "ConstDownList" or "SelectPage");
    }

    /// <summary>原配置页和自定义页的编号输入框使用文本 LIKE，主键仍保留为 BIGINT。</summary>
    private static bool UsesOriginalIdPattern(TableModel table, PageModel page, ColumnModel column) =>
        CustomPageMenuDisplayRenderer.UsesIdPattern(table, page, column) ||
        (table.Source is { Id: FixedRoleAdminNameCompilation.ConfigurationPageTable, TableName: "config_page", IsRongyu: 1 } &&
         page.Source.Id is (FixedRoleAdminNameCompilation.ConfigurationRootPage or FixedRoleAdminNameCompilation.ConfigurationChildPage or FixedRoleAdminNameCompilation.ConfigurationSelectionPage) &&
         column.IsId && column.Type == "long");

    // 两种存储共用原日期文本解析，保留带空格的日期时间及精确时间点。
    private const string CheckboxDateValues =
        "filter.Value.EnumerateArray().Select(item => (DateTime?)DateTime.Parse(item.GetString()!, CultureInfo.InvariantCulture))";

    /// <summary>按实际筛选控件接收原布尔 0/1 编码，保留直接绑定复选字段的旧筛选合同。</summary>
    private static bool CheckboxFilterBoolean(GenerationModel model, PageModel page, ColumnModel column) =>
        column.Type == "bool?" && (UsesBooleanOptionWireFormat(column) || ControlRenderer.HasCheckboxArrayFilter(column) ||
            SelectionNameFilterCompilation.EffectiveFilterKind(model, page, column) is "CheckBox" or "ConstList" or "ConstDownList");

    /// <summary>生成安全的 C# 字面量。</summary>
    private static string Literal(string value) => JsonSerializer.Serialize(value);
    /// <summary>汇总整个生成批次的强类型后端文件。</summary>
    public static IEnumerable<PlannedFile> Render(GenerationModel model) =>
        RenderFiles(model).Select(file => file with { Content = RuntimeTypeBinding.BindEntities(model,file.Content) });
    /// <summary>所有调用入口共用同一类型绑定，完整包校验不得与实际导出产生字节差异。</summary>
    private static IEnumerable<PlannedFile> RenderFiles(GenerationModel model)
    {
        foreach (var table in model.Tables)
        {
            if (table.Source.IsFunctionTable == 1)
            {
                foreach (var file in FunctionTableFiles(model, table)) yield return file;
                continue;
            }
            yield return new($"Entities/{table.Name}.g.cs", Entity(model, table));
            yield return new($"Mappers/{table.Name}Mapper.g.cs", Mapper(model, table));
            yield return new($"Services/{table.Name}Service.g.cs", Service(model, table));
            yield return new($"Services/{table.Name}Service.cs", HandwrittenService(model, table), true);
            foreach (var page in table.Pages)
            {
                yield return new($"DTOs/{page.Name}Requests.g.cs", Dto(model, table, page));
                yield return new($"VOs/{page.Name}Vo.g.cs", Vo(model, table, page));
                yield return new($"Controllers/{page.Name}Controller.g.cs", Controller(model, table, page));
            }
        }
        foreach(var file in TrustedSecurityWorkbenchRenderer.Render(model))yield return file;
        yield return new("GeneratedRegistration.g.cs", Registration(model)); yield return new("VOs/GeneratedOption.g.cs", CSharpGenerator.Header + $"namespace {model.Namespace}.Generated.VOs;\npublic sealed record GeneratedOption(long Id, string? Name, long Value, string? Text)\n{{\n    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]\n    public string? OptionDetail {{ get; init; }}\n}}\n");
    }
    /// <summary>根据物理字段生成持久化实体。</summary>
    private static string Entity(GenerationModel model, TableModel table)
    {
        var displays = RuleRecordDisplays(model, table);
        var hasRuleRecord = RuleRecordEntity(model, table);
        var contracts = new List<string>();
        if (hasRuleRecord) contracts.Add("global::Metarill.Core.Contracts.IGeneratedRuleRecord");
        if (displays.Length > 0) contracts.Add("global::Metarill.Core.Contracts.IGeneratedRuleDisplay");
        var interfaces = contracts.Count == 0 ? "" : " : " + string.Join(", ", contracts);
        var result = new StringBuilder(CSharpGenerator.Header).AppendLine("using FreeSql.DataAnnotations;").AppendLine("using System.Text.Json.Serialization;")
            .Append(displays.Length == 0 ? "" : "using System.Globalization;" + Environment.NewLine)
            .AppendLine($"namespace {model.Namespace}.Generated.Entities;").AppendLine($"[global::FreeSql.DataAnnotations.TableAttribute(Name = {Literal(table.Source.TableName)})]")
            .AppendLine($"public partial class {table.Name}{interfaces}").AppendLine("{");
        foreach (var column in table.Columns)
        {
            if(NonRedundantReadCompilation.Requires(model,table)&&!NonRedundantReadCompilation.Physical(model,table,column))result.AppendLine($"    [global::FreeSql.DataAnnotations.ColumnAttribute(Name = {Literal(column.Source.ColumnName)}, IsIgnore = true)]");
            else
            {
                var sql = column.IsPoint ? ", RewriteSql = global::Metarill.Data.MySqlPointSql.WriteTemplate, RereadSql = global::Metarill.Data.MySqlPointSql.ReadTemplate" : "";
                result.AppendLine($"    [global::FreeSql.DataAnnotations.ColumnAttribute(Name = {Literal(column.Source.ColumnName)}, IsPrimary = {column.IsId.ToString().ToLowerInvariant()}, IsIdentity = false, IsNullable = {(column.Source.IsDbNotNull == 0 && !column.IsId).ToString().ToLowerInvariant()}{sql})]");
            }
            if(column.Type=="TimeSpan?")result.AppendLine($"    [global::System.Text.Json.Serialization.JsonConverterAttribute(typeof({TimeFieldCompilation.Converter(column)}))]");
            if(column.IsPoint)result.AppendLine("    [global::System.Text.Json.Serialization.JsonConverterAttribute(typeof(global::Metarill.Core.Contracts.PointTextJsonConverter))]");
            // DATE 实体只保留日历日期，手写规则赋值、保存和回应沿用同一值。
            var accessors = column.IsDateColumn
                ? "{ get; set => field = value?.Date; }"
                : "{ get; set; }";
            result.AppendLine($"    [global::System.Text.Json.Serialization.JsonPropertyNameAttribute({Literal(column.JsonName)})]")
                .AppendLine($"    public {(column.Type is "DateTime?" or "TimeSpan?" ? "global::System."+column.Type : column.Type)} {column.Property} {accessors}");
        }
        if (hasRuleRecord) result.Append(RuleRecordEntityState(model,table));
        if (displays.Length > 0) result.Append(RuleRecordDisplayConversion(displays));
        result.Append(AfterWriteSnapshot(table));
        return result.AppendLine("}").ToString();
    }
    /// <summary>生成只接受页面可写字段的请求。</summary>
    private static string Dto(GenerationModel model, TableModel table, PageModel page)
    {
        var result = new StringBuilder(CSharpGenerator.Header).AppendLine("using System.Text.Json;").AppendLine("using System.Text.Json.Serialization;").AppendLine("using Metarill.Core.Contracts;")
            .AppendLine($"namespace {model.Namespace}.Generated.DTOs;");
        foreach (var kind in new[] { "Create", "Update" })
        {
            result.AppendLine("[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]").AppendLine($"public sealed partial class {page.Name}{kind}Request").AppendLine("{");
            if (kind == "Update") result.AppendLine("    public long Id { get; set; }");
            foreach (var column in ManagerCredentialCompilation.Writable(table,page))
            {
                result.AppendLine($"    [JsonPropertyName({Literal(column.JsonName)})]");
                if (UsesBooleanOptionWireFormat(column)) result.AppendLine("    [JsonConverter(typeof(CheckboxBooleanJsonConverter))]");
                if(column.Type=="TimeSpan?")result.AppendLine($"    [JsonConverter(typeof({TimeFieldCompilation.Converter(column)}))]");
                if(column.IsPoint)result.AppendLine("    [JsonConverter(typeof(PointTextJsonConverter))]");
                result.AppendLine($"    public Optional<{column.BoundaryType}> {column.Property} {{ get; set; }}");
            }
            result.AppendLine("}");
        }
        result.AppendLine("[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]").AppendLine($"public sealed partial class {page.Name}RecordRequest {{ public long Id {{ get; set; }} }}");
        return result.Append(ImportRenderer.Dto(page)).ToString();
    }
    /// <summary>生成页面可读投影、数组控件及原前端使用的常量展示字段。</summary>
    /// <summary>原配置页面以文本接收每页条数，保留表单长度校验和整数持久化。</summary>
    private static bool UsesOriginalConfigurationPageSizeText(GenerationModel model, TableModel table, PageModel page, ColumnModel column) =>
        model.Catalog.YzProjectId == "1608097412978577409"
        && table.Source is { Id: FixedRoleAdminNameCompilation.ConfigurationPageTable, TableName: "config_page" }
        && page.Source.Id is FixedRoleAdminNameCompilation.ConfigurationRootPage or FixedRoleAdminNameCompilation.ConfigurationChildPage or FixedRoleAdminNameCompilation.ConfigurationSelectionPage
        && column.Source is { Id: "1671100304635035650", ColumnName: "page_size" } && column.BoundaryType == "int?";

    private static string Vo(GenerationModel model, TableModel table, PageModel page)
    {
        if(NonRedundantReadCompilation.Requires(model,table))return NonRedundantVo(model,table,page);
        var role = FixedRoleCheckboxCompilation.ForPage(model,table,page);
        var roleAdmin = FixedRoleAdminNameCompilation.ForPage(model,table,page);
        var credentials = ManagerCredentialCompilation.IsOriginal(table,page);
        var catalogs = FixedOptionCatalogCompilation.ForPage(model, page).Where(item => page.Readable.Contains(item.Source)).ToArray();
        var constants = page.Readable.Where(column => column.Source.ControlKind is "ConstList" or "ConstDownList").ToArray();
        // 展示别名不能覆盖真实业务字段；在写文件前拒绝整个生成批次。
        foreach (var column in constants)
            if (page.Readable.Any(candidate => candidate.Property.Equals(column.Property + "Show", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("常量展示字段与页面字段重名：" + column.JsonName + "Show");
        var result = new StringBuilder(CSharpGenerator.Header).Append(constants.Length == 0 ? "" : "using System.Globalization;\n").AppendLine("using System.Text.Json;").AppendLine("using System.Text.Json.Serialization;").AppendLine($"using {model.Namespace}.Generated.Entities;")
            .AppendLine($"namespace {model.Namespace}.Generated.VOs;").AppendLine($"public sealed partial class {page.Name}Vo").AppendLine("{");
        foreach (var column in page.Readable)
        {
            if (ManagerCredentialCompilation.IsCredential(table,column)) result.AppendLine("    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]");
            result.AppendLine($"    [JsonPropertyName({Literal(column.JsonName)})]");
            if (UsesOriginalConfigurationPageSizeText(model, table, page, column) ||
                column.Type == "int?" && column.Source.ControlKind == "CascadeTree")
                result.AppendLine("    [JsonNumberHandling(JsonNumberHandling.WriteAsString)]");
            if (UsesBooleanOptionWireFormat(column)) result.AppendLine("    [JsonConverter(typeof(Metarill.Core.Contracts.CheckboxBooleanJsonConverter))]");
            if (column.UsesOriginalDateText) result.AppendLine("    [JsonConverter(typeof(Metarill.Core.Contracts.OriginalMonthDateJsonConverter))]");
            if(column.Type=="TimeSpan?")result.AppendLine($"    [JsonConverter(typeof({TimeFieldCompilation.Converter(column)}))]");
            if(column.IsPoint)result.AppendLine("    [JsonConverter(typeof(global::Metarill.Core.Contracts.PointTextJsonConverter))]");
            result.AppendLine($"    public {column.BoundaryType} {column.Property} {{ get; init; }}");
        }
        foreach(var name in MultiNameStorageCompilation.ImplicitNames(model,table,page))
            result.AppendLine($"    [JsonPropertyName({Literal(name.JsonName)})] public JsonElement? {name.Property} {{ get; init; }}");
        foreach(var name in CascadeTreeViewRenderer.ImplicitNames(model,table,page))
            result.AppendLine($"    [JsonPropertyName({Literal(name.JsonName)})] public string? {name.Property} {{ get; init; }}");
        result.Append(CascadeTreeViewRenderer.Vo(model,table,page));
        if (CustomPageMenuDisplayRenderer.Applies(table, page))
            result.AppendLine("    [JsonPropertyName(\"configFirstMenuName\")] public string? ConfigFirstMenuName { get; set; }");
        if (CustomButtonPageDisplayRenderer.Applies(table, page))
            result.AppendLine("    [JsonPropertyName(\"configCustomPageName\")] public string? ConfigCustomPageName { get; set; }");
        foreach (var catalog in catalogs)
            result.AppendLine($"    [JsonPropertyName({Literal(catalog.JsonName)})]").AppendLine($"    public string? {catalog.Property} {{ get; init; }}");
        if (role is not null) result.AppendLine("    [JsonPropertyName(\"yzRoleNames\")] public JsonElement? YzRoleNames { get; init; }")
            .AppendLine($"    public static {page.Name}Vo FromEntity({table.EntityType} entity) => FromEntity(entity,null);");
        if (roleAdmin is not null) result.AppendLine("    [JsonPropertyName(\"yzAdminTypeName\")] public string? YzAdminTypeName { get; init; }")
            .AppendLine($"    public static {page.Name}Vo FromEntity({table.EntityType} entity) => FromEntity(entity,null);");
        if (credentials && role is not null) result.AppendLine($"    public static {page.Name}Vo FromEntity({table.EntityType} entity,JsonElement? roleNames) => FromEntity(entity,roleNames,true);");
        foreach (var column in constants)
            result.AppendLine($"    [JsonPropertyName({Literal(column.JsonName + "Show")})]").AppendLine($"    public string? {column.Property}Show {{ get; init; }}");
        result.AppendLine("    /// <summary>只投影本页声明可读字段；展示别名不参与写入。</summary>").AppendLine($"    public static {page.Name}Vo FromEntity({table.EntityType} entity{(role is not null ? ",JsonElement? roleNames" : roleAdmin is not null ? ",string? roleAdminName" : "")}{(credentials ? ",bool includeCredentials = true" : "")}) => new()").AppendLine("    {");
        foreach (var column in page.Readable) result.AppendLine(ManagerCredentialCompilation.Output(table,page,column) is {} credential ? $"        {column.Property} = {credential}," : role?.Source.Source.Id==column.Source.Id ? $"        {column.Property} = Metarill.Core.Contracts.RoleCheckboxValue.ProjectIds(entity.{column.Property})," : DatabaseCheckboxCompilation.Generic(table,column) ? $"        {column.Property} = Metarill.Core.Contracts.DatabaseCheckboxValue.ProjectIds(entity.{column.Property})," : column.IsJsonArray && column.IsLegacyMedia ? $"        {column.Property} = Metarill.Core.Contracts.LegacyMediaValue.Project(entity.{column.Property})," : column.IsJsonArray ? $"        {column.Property} = string.IsNullOrWhiteSpace(entity.{column.Property}) ? null : JsonSerializer.Deserialize<JsonElement>(entity.{column.Property})," : $"        {column.Property} = entity.{column.Property},");
        foreach(var name in MultiNameStorageCompilation.ImplicitNames(model,table,page))result.AppendLine($"        {name.Property} = string.IsNullOrWhiteSpace(entity.{name.Property}) ? null : JsonSerializer.Deserialize<JsonElement>(entity.{name.Property}),");
        foreach(var name in CascadeTreeViewRenderer.ImplicitNames(model,table,page))result.AppendLine($"        {name.Property} = entity.{name.Property},");
        if (role is not null) result.AppendLine("        YzRoleNames = roleNames,");
        if (roleAdmin is not null) result.AppendLine("        YzAdminTypeName = roleAdminName,");
        foreach (var catalog in catalogs) result.AppendLine($"        {catalog.Property} = Metarill.Core.Metadata.TemplateVersionCatalog.DisplayName(entity.{catalog.Source.Property}),");
        foreach (var column in constants) result.AppendLine($"        {column.Property}Show = {ConstantDisplayExpression(column, "entity." + column.Property)},");
        return result.AppendLine("    };").AppendLine("}").ToString();
    }
    /// <summary>原复选和常量选择的布尔字段使用数字 0／1 协议。</summary>
    internal static bool UsesBooleanOptionWireFormat(ColumnModel column) =>
        column.IsBooleanConstant || column.Type == "bool?" && column.Source.ControlKind == "CheckBox";
    /// <summary>详情条件与响应标签共用字段原始选项，空配置片段不产生标签。</summary>
    internal static IEnumerable<(string Text, string Raw)> ConstantDisplayChoices(ColumnModel column) =>
        column.Source.ControlDetail.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token.Split('|', 2)).Select(parts => (parts[0], parts.Length == 2 ? parts[1] : parts[0]));

    /// <summary>把常量标签预编译为类型匹配的 switch，未知值保留原文、空值保持为空。</summary>
    internal static string ConstantDisplayExpression(ColumnModel column, string valueExpression)
    {
        var choices = new List<(string Pattern, string Text)>();
        foreach (var (text, raw) in ConstantDisplayChoices(column))
        {
            // 数字控件的空选项表示未选中，不用提示文字替代空数据。
            if (raw.Length == 0 && column.Type != "string?") continue;
            var number = ConstantNumberText(column, raw);
            var pattern = column.Type switch
            {
                "string?" => Literal(raw),
                "int?" => number!,
                "long" or "long?" => number + "L",
                "decimal?" => number + "M",
                "bool?" => number == "1" ? "true" : "false",
                "double?" => number + "D",
                _ => throw new InvalidOperationException("常量控件不支持该字段类型：" + column.Source.ColumnName)
            };
            if (!choices.Any(choice => choice.Pattern == pattern)) choices.Add((pattern, text));
        }
        var arms = choices.Select(choice => choice.Pattern + " => " + Literal(choice.Text)).ToList();
        if (column.Type != "long") arms.Insert(0, "null => null");
        if (column.Type != "bool?" || choices.Count < 2)
            arms.Add("var raw => Convert.ToString(raw, CultureInfo.InvariantCulture)");
        return valueExpression + " switch { " + string.Join(", ", arms) + " }";
    }

    /// <summary>页面标签和 Excel 导入共用精确的数值常量文本。长整数不经过浮点转换。</summary>
    internal static string? ConstantNumberText(ColumnModel column, string raw)
    {
        if (raw.Length == 0) return null;
        return column.Type switch
        {
            "int?" => int.Parse(raw, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "long" or "long?" => long.Parse(raw, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "decimal?" => decimal.Parse(raw, System.Globalization.CultureInfo.InvariantCulture).ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            "bool?" => ReadBooleanConstant(column, raw) ? "1" : "0",
            "double?" => Metarill.Core.Contracts.ExactNumericValue.FormatDouble(ReadDoubleConstant(column, raw)),
            _ => null
        };
    }
    /// <summary>配置可用布尔字面值或原控件的 0／1。请求继续由 DTO 的严格转换器验证。</summary>
    internal static bool ReadBooleanConstant(ColumnModel column, string value) =>
        MetadataFormDefault.ReadBoolean(column.Source.ColumnName, value);

    /// <summary>生成实体默认值时确认目标位宽，并按固定文化转换为 C# 字面量。</summary>
    private static string ReadIntegerDefault(ColumnModel column, string value) =>
        MetadataFormDefault.ReadInteger(column.Source.ColumnName, value, int32: column.Type == "int?")
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>常量映射使用可精确往返的有限双精度值，生成代码和原表单使用同一个数值。</summary>
    internal static double ReadDoubleConstant(ColumnModel column, string value)
    {
        if (!Metarill.Core.Contracts.ExactNumericValue.TryDouble(value, out var result))
            throw new InvalidOperationException("双精度常量必须为有效有限值：" + column.Source.ColumnName);
        return result == 0 ? 0 : result;
    }

    /// <summary>生成加入当前事务的强类型数据库操作。</summary>
    private static string Mapper(GenerationModel model, TableModel table)
    {
        var deleted = FixedPageQueryCompilation.SoftDeleteColumn(table);
        var filter = deleted is null ? "" : $".Where(entity => entity.{deleted.Property} == null)";
        var query = $"public ISelect<{table.EntityType}> Query() => session.Select<{table.EntityType}>(){filter};";
        if (table.Source.IsView == 1)
            return CSharpGenerator.Header + $$"""
using FreeSql;
using Metarill.Data;
namespace {{model.Namespace}}.Generated.Mappers;

/// <summary>复用已存在的数据库视图，生成入口只提供查询。</summary>
public sealed partial class {{table.Name}}Mapper(DatabaseSession session)
{
    {{query}}
}

""";
        return CSharpGenerator.Header + $$"""
using FreeSql;
using Metarill.Data;
using {{model.Namespace}}.Generated.Entities;
namespace {{model.Namespace}}.Generated.Mappers;

/// <summary>固定类型持久化，当前事务由 DatabaseSession 自动附加。</summary>
public sealed partial class {{table.Name}}Mapper(DatabaseSession session)
{
    /// <summary>创建仅包含未删除记录的查询起点。</summary>
    {{query}}
    /// <summary>插入当前服务已验证的记录。</summary>
    public Task<int> InsertAsync({{table.EntityType}} entity, CancellationToken cancellationToken) => session.Insert<{{table.EntityType}}>().AppendData(entity).ExecuteAffrowsAsync(cancellationToken);
    /// <summary>仅更新服务列出的提交字段，禁止实体全量覆盖。</summary>
    public Task<int> UpdateAsync({{table.EntityType}} entity, string[] columns, CancellationToken cancellationToken) =>
        session.Update<{{table.EntityType}}>().SetSource(entity).UpdateColumns(columns).Where(row => row.Id == entity.Id).ExecuteAffrowsAsync(cancellationToken);
    /// <summary>读回本事务已授权并成功写入的主键，供变更订阅获取持久化快照。</summary>
    internal Task<{{table.EntityType}}> ReadMutationResultAsync(long id, CancellationToken cancellationToken) =>
        session.Select<{{table.EntityType}}>().Where(entity => entity.Id == id).FirstAsync(cancellationToken);
    /// <summary>未声明逻辑删除字段的表执行物理删除。</summary>
    public Task<int> DeleteAsync(long id, CancellationToken cancellationToken) => session.Delete<{{table.EntityType}}>().Where(entity => entity.Id == id).ExecuteAffrowsAsync(cancellationToken);
}

""";
    }
    /// <summary>生成单对象生命周期与按页面隔离的规则。</summary>
    private static string Service(GenerationModel model, TableModel table)
    {
        var hasMulti = RequiresRelationAuthorization(model, table);
        var trustedSecurity=TrustedSecurityServiceCompilation.Applies(model,table);
        var result = new StringBuilder(CSharpGenerator.Header).AppendLine("using System.Globalization;").AppendLine("using System.Text.Json;").AppendLine("using FreeSql;")
            .AppendLine("using Metarill.Core.Contracts;").AppendLine("using Metarill.Core.Security;").AppendLine("using Metarill.Core.Persistence;") .AppendLine("using Metarill.Data;").Append(NonRedundantReadCompilation.Requires(model,table)||table.Pages.Any(page=>CascadeTreeReadCompilation.ForService(model,table,page).Any(plan=>plan.UsesFixedRead||plan.TextKey)||MultiSelectCompilation.ForService(model,table,page).Any(multi=>DerivedMultiNamesCompilation.UsesFixedRead(model,multi)||ImportRenderer.Enabled(page)&&multi.ImportCondition?.HasLogicalFields==true)||DatabaseCheckboxCompilation.ForService(model,table,page).Any(checkbox=>checkbox.DerivedName||checkbox.CandidateOrderTargets is not null))||table.Pages.Any(page=>RelationCompilation.ForPage(model,page).Concat(RelationCompilation.ForPage(model,page,true,forExcel:true)).Any(relation=>ImportRenderer.Enabled(page)&&SingleSelectionExcelRenderer.RequiresFixedRead(relation)||DerivedRelationNamesCompilation.UsesFixedRead(model,relation)||DerivedRelationNamesCompilation.UsesLogicalPage(relation)||relation.IndependentOrder.Count>0))||table.Pages.Any(page=>CrossTableReadCompilation.ForService(model,table,page).Any(plan=>plan.Levels.Any(level=>level.Target.Source.IsRongyu==0)))?"using Metarill.Data.Queries;\n":"").Append(trustedSecurity ? "using Metarill.Runtime.Security;\n" : "")
            .AppendLine($"using {model.Namespace}.Generated.Entities;").AppendLine(model.Tables.Any(candidate => candidate.Pages.Count != 0) ? $"using {model.Namespace}.Generated.DTOs;" : "")
            .AppendLine($"using {model.Namespace}.Generated.VOs;").AppendLine($"using {model.Namespace}.Generated.Mappers;")
            .AppendLine($"namespace {model.Namespace}.Generated.Services;").AppendLine($"public partial class {table.Name}Service").AppendLine("{").AppendLine("    private readonly DatabaseSession session;").AppendLine($"    private readonly {table.Name}Mapper mapper;").AppendLine("    private readonly IIdGenerator ids;").AppendLine("    private readonly IEnumerable<IRecordMutationObserver> observers;").AppendLine("    private readonly IEnumerable<IRecordMutationGuard> guards;").AppendLine(hasMulti ? "    private readonly IRuntimeAuthorization? relationAuthorization;" : "").AppendLine("    /// <summary>注入当前事务、类型持久化及可选的写入准备守卫。</summary>").AppendLine($"    public {table.Name}Service(DatabaseSession session, {table.Name}Mapper mapper, IIdGenerator ids, IEnumerable<IRecordMutationObserver> observers, IEnumerable<IRecordMutationGuard>? guards = null{(hasMulti ? ", IRuntimeAuthorization? relationAuthorization = null" : "")}) {{ this.session = session; this.mapper = mapper; this.ids = ids; this.observers = observers.ToArray(); {TrustedSecurityServiceCompilation.GuardsAssignment(model,table)} {(hasMulti ? "this.relationAuthorization = relationAuthorization;" : "")} }}")
            .AppendLine("    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();")
            .AppendLine("    /// <summary>查询筛选值沿用字符串 ID 协议。</summary>")
            .AppendLine("    private static JsonSerializerOptions CreateJsonOptions() { var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); options.Converters.Add(new StringLongJsonConverter());"+(table.Columns.Any(column=>column.Type=="double?")?" options.Converters.Add(new global::Metarill.Core.Contracts.FiniteDoubleJsonConverter());":"")+(table.Columns.Any(column=>column.Type=="decimal?")?" options.Converters.Add(new global::Metarill.Core.Contracts.ExactDecimalJsonConverter());":"")+(table.Columns.Any(column=>column.Type=="TimeSpan?")?" options.Converters.Add(new global::Metarill.Core.Contracts.SqlTimeJsonConverter());":"")+" return options; }")
            .AppendLine("    /// <summary>服务层再次检查身份来源，不能用客户端项目选择代替真实身份。</summary>")
            .AppendLine("    private static void ValidateActor(RuntimeActor actor) { if (actor.AccountId <= 0 || string.IsNullOrWhiteSpace(actor.ProjectId)) throw new UnauthorizedAccessException(\"登录身份无效。\");"+(GlobalCachedSourceCompilation.BindsActor(model,table)?$" if(actor.ProjectId!={Literal(model.Catalog.YzProjectId)})throw new UnauthorizedAccessException(\"当前身份不属于已发布全局来源目录。\");":"")+" }")
            .Append(GlobalCachedSourceCompilation.ReadSessionDeclaration(model))
            .AppendLine("    /// <summary>所有单对象写入共用手写校验和归一化钩子。</summary>")
            .AppendLine($"    {(trustedSecurity ? "private " : "")}partial void BeforeSave({table.EntityType} entity, RuntimeActor actor, bool creating, ISet<string> submittedFields);")
            .AppendLine("    /// <summary>删除前规则在当前事务内执行。</summary>")
            .AppendLine($"    {(trustedSecurity ? "private " : "")}partial void BeforeDelete({table.EntityType} entity, RuntimeActor actor);");
        if (table.Source.IsView == 0)
            result.AppendLine("    internal RecordChangePublisher? RecordChanges { get; init; }")
                .Append(RecordChangeSnapshot(model, table));
        result.AppendLine("    /// <summary>页面启用列表查询前规则时调用。关闭选项后仍兼容已存在的手写 partial。</summary>")
            .AppendLine("    partial void BeforePageQuery(string pageId, RuntimeActor actor, PageRequest request);")
            .AppendLine("    /// <summary>普通详情读取成功后调用，可为本页调整返回值。</summary>")
            .AppendLine($"    partial void BeforePageReturn(string pageId, RuntimeActor actor, string? parentId, {table.EntityType} entity);")
            .Append(AfterWriteDeclarations(model,table));
        foreach (var page in table.Pages)
        {
            result.Append(BeforePageQueryService(page));
            result.Append(BeforePageReturnService(model,table,page));
            result.Append(RequiredVisibilityDeclarations(model,table,page));
            result.Append(ForeignValidationRenderer.Render(model, table, page)); result.Append(GlobalCachedParentCompilation.Service(model,table,page)); result.Append(ParentValidation(model, table, page)); result.Append(SharedRedundantParentCompilation.Service(model,table,page)); result.Append(Query(model, table, page)); result.Append(BusinessRecordAccess(model,table,page)); result.Append(AgentRecordAccess(model,table,page)); result.Append(RuleRecordAccess(model,table,page)); result.Append(OriginalListStatisticsCompilation.SnapshotService(model,table,page)); result.Append(OriginalListStatisticsCompilation.Service(model, table, page)); result.Append(Relations(model, page)); result.Append(SelectionPageRenderer.Service(model, page)); result.Append(MultiSelectFieldRenderer.Service(model, table, page)); result.Append(DatabaseCheckboxRenderer.Service(model,table,page));
            result.Append(CascadeTreeReadRenderer.Service(model,table,page));
            result.Append(CascadeTreeWriteRenderer.Service(model,table,page));
            result.Append(CascadeTreeViewRenderer.Service(model,table,page));
            result.Append(CustomPageMenuDisplayRenderer.Service(model, table, page));
            result.Append(CustomButtonPageDisplayRenderer.Service(model, table, page));
            result.Append(FixedRoleCheckboxRenderer.Service(model,table,page));
            result.Append(FixedRoleAdminNameRenderer.Service(model,table,page));
            if(BusinessRecordButtons(model,page).Count>0)result.Append(FixedRoleAdminNameRenderer.ButtonService(model,table,page));
            result.Append(BoundRelationValidationRenderer.Service(model, table, page)); result.Append(ExportRenderer.Service(model, table, page)); result.Append(ImportRenderer.Service(model, table, page)); result.Append(CascadeTreeExcelRenderer.Readers(model,table,page)); result.Append(CrossTableExcelRenderer.Helpers(model,table,page));
            // 只读视图可以保留记录页与手写动作授权，生成 Service 不提供写入入口。
            if (table.Source.IsView == 0) { result.Append(Mutations(model, table, page)); result.Append(Copy(model, table, page)); }
        }
        result.Append(TimeFieldCompilation.PersistedValues(model,table));
        result.Append(PersistedDecimals(model, table));
        result.Append(TrustedSecurityProjectOptionsRenderer.Service(model,table));
        result.Append(Preparation(model, table)); result.Append(Observer(model, table)); return result.AppendLine("}").ToString();
    }
    /// <summary>新增父键必须对应真实存在且属于当前项目的父记录。</summary>
    private static string ParentValidation(GenerationModel model, TableModel table, PageModel page)
    {
        var sharedRedundant=SharedRedundantParentCompilation.Enabled(model,table,page);
        var selfTreeParents=page.Scopes.Where(scope=>scope.Source=="parent")
            .Select(scope=>CascadeTreeReadCompilation.SourceParent(model,table,page,scope.Column))
            .OfType<CascadeTreeReadModel>().ToDictionary(plan=>plan.Source.Source.Id,StringComparer.Ordinal);
        // 已发布的级联父在下方逐条验证，避免额外生成按表主键解释的全局父计划。
        var allParentsUseTextCascades=sharedRedundant&&page.Scopes.Where(scope=>scope.Source=="parent")
            .All(scope=>SharedRedundantParentCompilation.IsText(model,table,page,scope.Column));
        var multiGlobal=allParentsUseTextCascades?null:MultiGlobalParentCompilation.PhysicalScopeTarget(model,table,page);
        var exactListParent=multiGlobal is not null&&MultiGlobalParentCompilation.HasExactListParent(model,multiGlobal);
        var buttonParent=page.Scopes.Any(scope=>scope.Source=="parent")&&BusinessRecordButtons(model,page).Count>0;
        var projectSelectionParent=ProjectScopedSingleRelationTarget.PhysicalSelectionParent(model.Catalog,table.Source,page.Source);
        var mixedControlParent=SharedGlobalParentCompilation.HasPhysicalControlConditions(model,table,page);
        var supportsReadOnlyParent=selfTreeParents.Count>0||multiGlobal is not null||projectSelectionParent is not null||FixedPageQueryCompilation.HasStoredGlobalSelectionParent(model.Catalog,table,page)||
            GlobalCachedParentCompilation.ForSelfTree(model,table,page) is not null||GlobalCachedParentCompilation.HasFixedReadParent(model,table,page)||sharedRedundant||
            NonRedundantCrossParentCompilation.ChecksPhysicalParentOnExport(model,table,page)||buttonParent||AgentCopyParent(model,table,page)||mixedControlParent;
        var locking=supportsReadOnlyParent?"locking":"true";
        var multiPlan="PageMultiGlobalParent"+page.Source.Id;
        // 多值固定父计划验证真实发布页，混合同父的物理下拉仍有自己的附加条件。
        var numericParent=CrossTableReadCompilation.TextSourceParent(model,table,page) is null;
        var compoundPhysical=multiGlobal is not null&&!table.IsGlobal&&numericParent&&
            MultiGlobalParentCompilation.LogicalCompoundTarget(model,table,page) is {} compound&&
            compound.LogicalAlternateKey(model.Catalog,table.Source) is null
            ? SharedGlobalParentCompilation.PhysicalPaths(model,table,page,
                model.Tables.Single(target=>target.Source.Id==compound.Parent.Id)).ToArray()
            : [];
        var result = new StringBuilder()
            .Append(multiGlobal is null?SharedGlobalParentCompilation.KeyService(model,table,page):
                MultiGlobalParentCompilation.PageDeclaration(model,multiGlobal,multiPlan,exactListParent)+
                SharedGlobalParentCompilation.KeyService(page,compoundPhysical))
            .AppendLine("    /// <summary>绑定父记录前验证真实归属，不能把客户端 parentId 当作授权。</summary>")
            .AppendLine($"    private async Task ValidateParents{page.Source.Id}Async(string? parentId, RuntimeActor actor, CancellationToken cancellationToken{(NonRedundantCrossParentCompilation.Enabled(model,table,page)?",bool includeManaged=true":"")}{(supportsReadOnlyParent?", bool locking=true":"")})")
            .AppendLine("    {");
        // 文本级联父由下方固定路径验证，普通物理父保留原整数协议。
        if(numericParent&&UsesPublishedPhysicalMultiSource(model,table,page))
            result.AppendLine("        if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var fixedSourceParentKey)||fixedSourceParentKey<=0||parentId!=fixedSourceParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前多选页要求已发布的来源父键使用规范正整数。\");");
        else if(numericParent&&UsesPublishedPhysicalSingleSource(model,table,page))
            result.AppendLine("        if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var fixedSourceParentKey)||fixedSourceParentKey<=0||parentId!=fixedSourceParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前单值关联来源页要求规范正整数父键。\");");
        else if(numericParent&&UsesPublishedPhysicalCheckboxSource(model,table,page))
            result.AppendLine("        if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var fixedSourceParentKey)||fixedSourceParentKey<=0||parentId!=fixedSourceParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前数据库复选来源页要求规范正整数父键。\");");
        else if(numericParent&&buttonParent&&UsesFixedTextParent(model,table,page))
            result.AppendLine("        if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var buttonParentKey)||buttonParentKey<=0||parentId!=buttonParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前业务按钮页要求规范正整数父键。\");");
        if(sharedRedundant)result.AppendLine("        ValidateActor(actor);").AppendLine($"        _=SharedR1ParentKey{page.Source.Id}(parentId);");
        else if(multiGlobal is not null)result.AppendLine("        ValidateActor(actor);");
        if(projectSelectionParent is not null)
        {
            result.AppendLine("        ValidateActor(actor);");
            if(numericParent)
                result.AppendLine("        if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var selectionParentKey)||selectionParentKey<=0||parentId!=selectionParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前单选页要求规范正整数parentId。\");");
        }
        result.Append(SharedRedundantParentCompilation.RequireListParent(model,table,page,locking));
        var checkedGlobalParent=false;
        var number = 0;
        foreach (var (column, source) in page.Scopes.Where(scope => scope.Source == "parent"))
        {
            if(selfTreeParents.TryGetValue(column.Source.Id,out var tree))
            {
                result.Append(SelfTreeParentCheck(page,tree,locking));
                continue;
            }
            var redundantParents=SharedRedundantParentCompilation.ForColumn(model,table,page,column);if(redundantParents.Count>0){foreach(var redundantParent in redundantParents)result.Append(SharedRedundantParentCompilation.Call(redundantParent,page,locking));continue;}
            if(NonRedundantCrossParentCompilation.Managed(model,table,page,column))
            {
                var path=NonRedundantCrossParentCompilation.Find(model,table,page,column)!.Value;
                var parsedKey=$"LogicalParentId{page.Source.Id}(parentId)";
                var reader=$"CrossReader{page.Source.Id}_{path.Read.Source.Source.Id}(actor,{locking},false)";
                if(mixedControlParent)
                {
                    var key=parsedKey+(path.Read.Levels[path.Index].TextKey?"":".ToString(CultureInfo.InvariantCulture)");
                    result.AppendLine($"        _={parsedKey};if(includeManaged) {{")
                        .Append(SharedGlobalParentCompilation.RequiredRecordPath(reader,path.Index,key,locking)).AppendLine("        }");
                }
                else
                {
                    var key=path.Read.HasTextKeys?parsedKey:"long.Parse(parentId!,NumberStyles.None,CultureInfo.InvariantCulture)";
                    result.AppendLine($"        _={parsedKey};if(includeManaged)await {reader}{NonRedundantCrossParentCompilation.PathSuffix(path.Read,path.Index,key)};");
                }
                continue;
            }
            if(multiGlobal is not null)
            {
                if(checkedGlobalParent)continue;
                checkedGlobalParent=true;
                result.AppendLine("        if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var multiParentKey)||multiParentKey<=0||parentId!=multiParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前页面要求规范正整数parentId。\");")
                    .AppendLine(MultiGlobalParentCompilation.Check(multiPlan,"multiParentKey",locking,exactListParent));
                foreach (var physical in compoundPhysical)
                    result.Append(SharedGlobalParentCompilation.ControlCall(physical,page,"parentId",locking,mixedControlParent));
                continue;
            }
            if(GlobalCachedParentCompilation.ForColumn(model,table,page,column) is{} directGlobalParent){result.Append(GlobalCachedParentCompilation.Call(directGlobalParent,page,"parentId",locking));continue;}
            var globalParents=SharedGlobalParentCompilation.ForColumn(model,table,page,column);if(globalParents.Count>0){foreach(var globalParent in globalParents)result.Append(SharedGlobalParentCompilation.Call(globalParent,page,"parentId",locking,mixedControlParent));continue;}
            if (projectSelectionParent?.HasTarget(column.Source.Id)==true&&column.Source.Id!=projectSelectionParent.Target.Id) continue;
            var parent = CrossTableWriteCompilation.ParentTarget(model,table,page,column) ?? RelationCompilation.PhysicalParent(model,column)
                ?? throw new InvalidOperationException("父范围字段缺少明确的目标表：" + column.Source.ColumnName);
            if (PlatformCustomerHistory.IsPaymentParent(model, table, page, column, parent))
            {
                result.Append(PlatformCustomerHistory.ParentCheck(parent));
                continue;
            }
            if (LegacyPlatformParent.Allows(model, table, page, column, parent))
            {
                result.Append(LegacyPlatformParent.WriteCheck(parent,locking));
                continue;
            }
            var project = parent.Columns.SingleOrDefault(candidate => candidate.Source.ColumnName == "yz_project_id");
            result.AppendLine("        if (string.IsNullOrWhiteSpace(parentId)) throw new ArgumentException(\"当前页面要求 parentId。\");");
            if (project is null) result.AppendLine("        throw new InvalidOperationException(\"父表未声明项目归属，当前页面需要明确的父记录访问规则。\");");
            else
            {
                number++;
                var key=projectSelectionParent?.Target.Id==column.Source.Id?"selectionParentKey":"long.Parse(parentId, CultureInfo.InvariantCulture)";
                result.AppendLine($"        var parent{number} = session.Select<{parent.EntityType}>().Where(entity => entity.Id == {key}).Where(entity => entity.{project.Property} == {ScopeValue(project, "actor.ProjectId")});");
                if (parent.Columns.Any(candidate => candidate.Source.ColumnName == "delete_no")) result.AppendLine($"        parent{number} = parent{number}.Where(entity => entity.DeleteNo == null);");
                // 只投影父ID。写入持有当前读锁，导出复用同一快照。
                if(supportsReadOnlyParent)
                    result.AppendLine($"        if (locking) parent{number} = parent{number}.ForUpdate();");
                var failure=ParentScopeFailure("\"父记录不存在或不属于当前项目。\"",locking);
                result.AppendLine($"        if ((await parent{number}{(supportsReadOnlyParent?"":".ForUpdate()")}.Limit(1).ToListAsync(entity => entity.Id, cancellationToken)).Count != 1) throw {failure};");
            }
        }
        if (!page.Scopes.Any(scope => scope.Source == "parent")) result.AppendLine("        await Task.CompletedTask;");
        return result.AppendLine("    }").ToString();
    }
    /// <summary>业务和关联候选共用来源树的发布范围及全部祖先校验。</summary>
    private static string SelfTreeParentCheck(PageModel page,CascadeTreeReadModel tree,string locking)
    {
        var suffix=page.Source.Id+"_"+tree.Source.Source.Id;
        var failure=ParentScopeFailure("\"自树父记录不存在、已删除或不在当前发布范围。\"",locking);
        return $"        if(await CascadeReader{suffix}(actor,{locking},false,false).TryExistingPathAsync({tree.ParseParent("parentId")},cancellationToken) is null)throw {failure};\n";
    }

    /// <summary>真实发布的本页物理父字段既决定实时名称，也必须留在写入范围中。</summary>
    private static bool UsesPublishedPhysicalMultiSource(GenerationModel model,TableModel table,PageModel page)=>
        page.Scopes.Any(scope=>scope.Source=="parent")&&
        MultiSelectCompilation.ForService(model,table,page).Any(definition=>definition.PublishedPhysicalSource);

    /// <summary>复合来源范围和已发布同父关系中的文本父字段均按物理父键精确限定。</summary>
    private static bool UsesPublishedPhysicalSingleSource(GenerationModel model,TableModel table,PageModel page)
    {
        var parents=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column).Take(2).ToArray();
        var text=parents is [var parent]&&parent.Type=="string?"&&NonRedundantReadCompilation.Physical(model,table,parent);
        return (parents.Length>1||text)&&RelationCompilation.ForPage(model,page,true).Any(relation=>
            relation.CompoundProjectSource||text&&(relation.CompoundProjectTarget||relation.CanonicalProjectParent)&&
                ControlRenderer.RelationContext(page,relation,false).SameParent);
    }

    /// <summary>已证明同父的物理复选来源页与账号字典共用规范父键。</summary>
    private static bool UsesPublishedPhysicalCheckboxSource(GenerationModel model,TableModel table,PageModel page)=>
        table.Source.IsFunctionTable==0&&
        page.Scopes.Any(scope=>scope.Source=="parent")&&
        DatabaseCheckboxCompilation.ForService(model,table,page).Any(definition=>
            definition is { LogicalSourceParent:false, FormParentField:null, GlobalParent:false }&&
            definition.SourceParents is [{ IsGlobal:false }]&&
            (definition.CompoundPhysicalSource||definition.SourceScopeColumns.Any(column=>column.Type=="string?")&&
                (definition.HasProjectStoredScope||definition.Scopes.Any(scope=>scope.Source=="parent"))));

    /// <summary>已发布的文本父键按规范 ID 二进制比较。</summary>
    private static bool UsesFixedTextParent(GenerationModel model,TableModel table,PageModel page)=>
        page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Type=="string?")&&
        (page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Type=="string?"&&
                CascadeTreeReadCompilation.SourceParent(model,table,page,scope.Column) is {TextKey:false})||
            Metarill.Data.Queries.NonRedundantReads.IsProjectFixedMultiSelectTarget(model.Catalog,table.Source,page.Source)||
            FixedPageConditionCompilation.HasStoredGlobalMultiParentScope(table,page)||
            UsesPublishedPhysicalMultiSource(model,table,page)||UsesPublishedPhysicalSingleSource(model,table,page)||
            UsesPublishedPhysicalCheckboxSource(model,table,page)||FixedPageQueryCompilation.HasStoredGlobalSelectionParent(model.Catalog,table,page)||
            ProjectScopedSingleRelationTarget.PhysicalSelectionParent(model.Catalog,table.Source,page.Source) is not null);

    /// <summary>物理父页的列表、计数及汇总使用同一已发布父范围。</summary>
    internal static bool HasPublishedPhysicalReadParent(GenerationModel model,TableModel table,PageModel page)=>
        page.Scopes.Any(scope=>scope.Source=="parent"&&CascadeTreeReadCompilation.SourceParent(model,table,page,scope.Column) is not null)||
        MultiGlobalParentCompilation.PhysicalScopeTarget(model,table,page) is not null||
        ProjectScopedSingleRelationTarget.PhysicalSelectionParent(model.Catalog,table.Source,page.Source) is not null||
        FixedPageQueryCompilation.HasStoredGlobalSelectionParent(model.Catalog,table,page)||
        GlobalCachedParentCompilation.ForSelfTree(model,table,page) is not null||
        GlobalCachedParentCompilation.HasFixedReadParent(model,table,page)||
        SharedGlobalParentCompilation.HasPhysicalControlConditions(model,table,page)||
        SharedRedundantParentCompilation.HasListParentScope(model,table,page)||
        page.Scopes.Any(scope=>scope.Source=="parent"&&
            SharedRedundantParentCompilation.ForColumn(model,table,page,scope.Column).Count>0);

    /// <summary>冗余页先验证真实父记录，选择页复用自己的已选范围入口。</summary>
    internal static string RedundantReadParentCheck(PageModel page,bool physicalParent,string key)
    {
        var suffix=page.Source.Id;
        return SelectionPageRenderer.Enabled(page)
            ?$"await ValidateSelectionParents{suffix}Async({key}, actor, cancellationToken);"
            :physicalParent?$"await ValidateParents{suffix}Async({key}, actor, cancellationToken, locking:false);":"";
    }

    /// <summary>标准查询与写后归属核验共用实际项目及父键约束。</summary>
    internal static string PhysicalPageIdentity(GenerationModel model,TableModel table,PageModel page,
        FixedPageQueryPlan fixedQuery,bool selectionRows=false)
    {
        var result=new StringBuilder();
        var fixedTextParent=UsesFixedTextParent(model,table,page);
        foreach(var (column,source) in fixedQuery.IdentityScopes)
        {
            if(source=="project")result.AppendLine($"        {(selectionRows?"if (!candidateRows) ":"")}query = query.Where(entity => entity.{column.Property} == {ScopeValue(column, "actor.ProjectId")});");
            else if(RelationCompilation.PhysicalParent(model,column) is { } legacyParent && LegacyPlatformParent.Allows(model,table,page,column,legacyParent))
                result.Append(LegacyPlatformParent.ReadScope(legacyParent))
                    .AppendLine($"        query = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,{Literal(column.Source.ColumnName)},parentId!);");
            else if(SharedRedundantParentCompilation.IsText(model,table,page,column)||
                CascadeTreeReadCompilation.IsTextSourceParent(model,table,page,column))
                result.AppendLine($"        query = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,{Literal(column.Source.ColumnName)},parentId!,businessKey:true);");
            else if(fixedTextParent&&column.Type=="string?")
            {
                if (RelationCompilation.PhysicalParent(model, column) is { } parent &&
                    PlatformCustomerHistory.IsPaymentParent(model, table, page, column, parent))
                    result.Append(PlatformCustomerHistory.ParentScope(parent));
                result.AppendLine($"        query = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,{Literal(column.Source.ColumnName)},parentId!);");
            }
            else result.AppendLine("        if (string.IsNullOrWhiteSpace(parentId)) throw new ArgumentException(\"当前页面要求 parentId。\");")
                .AppendLine($"        query = query.Where(entity => entity.{column.Property} == {ScopeValue(column, "parentId")});");
        }
        return result.ToString();
    }

    private static string Query(GenerationModel model, TableModel table, PageModel page)
    {
        if(NonRedundantReadCompilation.Requires(model,table))return NonRedundantQuery(model,table,page);
        var suffix = page.Source.Id;
        var fixedQuery = FixedPageQueryCompilation.For(table, page);
        var selectionRows = FixedPageQueryCompilation.UsesStoredGlobalSelectionRows(model.Catalog, table, page);
        var storedGlobalParent = FixedPageQueryCompilation.HasStoredGlobalSelectionParent(model.Catalog,table,page);
        if (selectionRows&&!storedGlobalParent) GlobalCrossTableTarget.RequireAccountCandidate(model.Catalog, table.Source, page.Source);
        var physicalParent=HasPublishedPhysicalReadParent(model,table,page);
        var snapshot=physicalParent||CascadeTreeQueryCompilation.Snapshot(model,table,page);
        string ParentCheck(string key)=>RedundantReadParentCheck(page,physicalParent,key);
        var names = SelectionNameFilterCompilation.ForPage(model, table, page);

        var accountParent=SharedRedundantParentCompilation.HasAccountPath(model,table,page);
        var result = new StringBuilder().Append(FixedPageConditionCompilation.Declaration(page,"PageCondition"+suffix))
            .Append(SharedRedundantParentCompilation.AccountDeclaration(model,table,page,"AccountParentScope"+suffix))
            .AppendLine($"    /// <summary>固定页面范围先进入 SQL，再执行明细、数量或分页查询。</summary>")
            .AppendLine($"    private ISelect<{table.EntityType}> Scope{suffix}(RuntimeActor actor, string? parentId{ExactDataManageCompilation.Parameter(page,"detail")}{(accountParent?", bool locking=false":"")}{(selectionRows?", bool candidateRows=false":"")})").AppendLine("    {")
            .AppendLine("        ValidateActor(actor);").AppendLine("        var query = mapper.Query();");
        result.Append(PhysicalPageIdentity(model,table,page,fixedQuery,selectionRows))
            .Append(FixedPageConditionCompilation.Apply(page,"PageCondition"+suffix,"page_"+suffix))
            .Append(SharedRedundantParentCompilation.ApplyAccountScope(model,table,page,"AccountParentScope"+suffix,"r1_page","locking"))
            .Append(ExactDataManageCompilation.Query(model,table,page));
        if (ManagerCredentialCompilation.Unsupported(table,page)) result.AppendLine("        ManagerCredentialValue.RequirePublishedPage(false);");
        result.AppendLine("        return query;").AppendLine("    }")
            .AppendLine("    /// <summary>请求筛选只接受本页开放键；所有值通过表达式参数绑定。</summary>")
            .AppendLine($"    private {(CascadeTreeQueryCompilation.Async(page)?$"async Task<ISelect<{table.EntityType}>>":$"ISelect<{table.EntityType}>")} Query{suffix}(PageRequest request, RuntimeActor actor{(CascadeTreeQueryCompilation.Async(page)?", CancellationToken cancellationToken":"")}{ExactDataManageCompilation.Parameter(page,"list")}{(selectionRows?", bool candidateRows=true":"")})").AppendLine("    {")
            .AppendLine("        ArgumentNullException.ThrowIfNull(request);")
            .AppendLine($"        var query = Scope{suffix}(actor, request.ParentId{ExactDataManageCompilation.Argument(page,"authorizationOperation")}{(selectionRows?", candidateRows: candidateRows":"")});")
            .AppendLine("        foreach (var filter in request.Filters ?? throw new ArgumentException(\"filters 不能为空。\"))")
            .AppendLine("        {").AppendLine("            switch (filter.Key)").AppendLine("            {");
        // 成功名称谓词与缺口拒绝共用固定键集合，不能落入普通JSON文本LIKE，也不能重复生成switch case。
        result.Append(SelectionNameFilterCompilation.RenderCases(new(names.Bindings, []), binding =>
            $"query = Metarill.Data.Queries.JsonArrayNameQuery.ApplyJsonArrayAnyLike(session, query, entity => entity.{binding.StorageColumn.Property}, value);"));
        result.Append(FixedRoleAdminNameRenderer.FilterCases(model,table,page));
        foreach (var gap in names.Gaps.GroupBy(gap => gap.FilterKey, StringComparer.Ordinal))
            result.AppendLine($"                case {Literal(gap.Key)}:")
                .AppendLine("                    if (filter.Value.ValueKind == JsonValueKind.Null || filter.Value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(filter.Value.GetString())) break;")
                .AppendLine($"                    throw new ArgumentException({Literal(string.Join("；", gap.Select(item => item.Reason).Distinct(StringComparer.Ordinal)))});");
        foreach (var column in RequestFilterColumns(page, names))
        {
            var like=TextPatternColumn(model,page,column);
            var idPattern = UsesOriginalIdPattern(table, page, column);
            var blankCheck=idPattern||like&&!column.IsManagedMultiNames&&!column.IsJsonArray?"Metarill.Data.Queries.StringNameQuery.IsPatternBlank":"string.IsNullOrWhiteSpace";
            result.AppendLine($"                case {Literal(column.JsonName)}:").AppendLine("                {")
                .AppendLine($"                    if (filter.Value.ValueKind == JsonValueKind.Null || (filter.Value.ValueKind == JsonValueKind.String && {blankCheck}(filter.Value.GetString())) || (filter.Value.ValueKind == JsonValueKind.Array && filter.Value.GetArrayLength() == 0)) break;");
            var checkbox=DatabaseCheckboxCompilation.Generic(table,column)?DatabaseCheckboxCompilation.Resolve(model,table,page,column).Definition:null;
            var multiIdCheckbox=ControlRenderer.UsesMultiIdCheckboxFilter(column);
            // 已发布的原列表复选按精确数组成员查询，使用和候选加载相同的能力判断。
            if (idPattern)
                result.AppendLine("                    if (filter.Value.ValueKind != JsonValueKind.String) throw new ArgumentException(\"编号筛选须使用文本。\");")
                    .AppendLine("                    query = Metarill.Data.Queries.StringNameQuery.ApplyIdPattern(session, query, entity => entity.Id, filter.Value.GetString()!);");
            else if(multiIdCheckbox&&(checkbox?.SupportsRedundantArrayFilter==true||
                MultiSelectCompilation.CheckboxFilterOptions(model,table,page,column) is not null))
                result.AppendLine("                    var selectedIds=DatabaseCheckboxValue.ReadSelected(filter.Value);")
                    .AppendLine($"                    if(selectedIds.Length>0)query=Metarill.Data.Queries.JsonArrayNameQuery.ApplyJsonArrayHasAnyId(session,query,entity=>entity.{column.Property},selectedIds);");
            else if(checkbox is not null&&!multiIdCheckbox)result.AppendLine($"                    query=Metarill.Data.Queries.JsonArrayNameQuery.ApplyJsonArrayHasId(session,query,entity=>entity.{column.Property},DatabaseCheckboxValue.ReadId(filter.Value));");
            else if(column.IsManagedMultiNames&&DatabaseCheckboxCompilation.ForService(model,table,page).Any(def=>def.Names?.Source.Id==column.Source.Id))result.AppendLine("                    if(filter.Value.ValueKind!=JsonValueKind.String)throw new ArgumentException(\"复选名称筛选只接受文本。\");").AppendLine($"                    query=Metarill.Data.Queries.JsonArrayNameQuery.ApplyJsonArrayAnyLike(session,query,entity=>entity.{column.Property},filter.Value.GetString()!);");
            else if(column.Source.ControlKind=="CascadeTree")result.Append(CascadeTreeViewRenderer.Filter(model,table,page,column));
            else if (ManagerCredentialCompilation.IsCredential(table,column))
            { result.AppendLine("                    ManagerCredentialValue.RequirePublishedPage(false);"); }
            else if (ManagerCredentialCompilation.IsEnabled(table,page,column))
            {
                result.AppendLine("                    if (filter.Value.ValueKind == JsonValueKind.Array) { var values = filter.Value.EnumerateArray().Select(ManagerCredentialValue.Filter).ToArray(); query = query.Where(entity => values.Contains(entity.IsDisabled)); break; }")
                    .AppendLine("                    var value = ManagerCredentialValue.Filter(filter.Value); query = query.Where(entity => entity.IsDisabled == value);");
            }
            else if(column.IsPoint)
            {
                result.AppendLine($"                    if (filter.Value.ValueKind == JsonValueKind.Array) {{ query = global::Metarill.Data.MySqlPointSql.WhereEqual(query, entity => entity.{column.Property}, filter.Value.EnumerateArray().Select(PointFieldValue.Parse).ToArray()); break; }}");
                result.AppendLine(like
                    ? $"                    query = global::Metarill.Data.MySqlPointSql.WhereLike(query, entity => entity.{column.Property}, filter.Value.GetString()!);"
                    : $"                    query = global::Metarill.Data.MySqlPointSql.WhereEqual(query, entity => entity.{column.Property}, PointFieldValue.Parse(filter.Value));");
            }
            else if(column.Type=="TimeSpan?")
            {
                result.AppendLine("                    if(filter.Value.ValueKind==JsonValueKind.Array) {")
                    .AppendLine($"                        var values=filter.Value.EnumerateArray().Select({TimeFieldCompilation.Value(column)}.Parse).ToArray();")
                    .AppendLine($"                        query=query.Where(entity=>values.Contains(entity.{column.Property}));break;}}")
                    .AppendLine($"                    var value={TimeFieldCompilation.Value(column)}.Parse(filter.Value);")
                    .AppendLine($"                    query=query.Where(entity=>entity.{column.Property}==value);");
            }
            else if (column.Type == "DateTime?")
            {
                result.AppendLine("                    if (filter.Value.ValueKind == JsonValueKind.Array)").AppendLine("                    {");
                if (ControlRenderer.UsesScalarCheckboxFilter(column))
                    result.AppendLine($"                        var selected = {CheckboxDateValues}.ToArray();")
                        .AppendLine($"                        query = query.Where(entity => selected.Contains(entity.{column.Property}));");
                else
                    result.AppendLine("                        var range = PageDateRange.Parse(filter.Value); var start = range.Start; var end = range.End;")
                        .AppendLine("                        // 原Date/月范围的日期终点覆盖整天；带时分秒的午夜仍是精确时刻。")
                        .AppendLine($"                        query = range.EndExclusive ? query.Where(entity => entity.{column.Property} >= start && entity.{column.Property} < end) : query.Where(entity => entity.{column.Property} >= start && entity.{column.Property} <= end);");
                result.AppendLine("                        break;")
                    .AppendLine("                    }")
                    .AppendLine("                    var value = DateTime.Parse(filter.Value.GetString()!, CultureInfo.InvariantCulture);")
                    .AppendLine($"                    query = query.Where(entity => entity.{column.Property} == value);");
            }
            else
            {
                result.AppendLine("                    if (filter.Value.ValueKind == JsonValueKind.Array)").AppendLine("                    {")
                    .AppendLine(CheckboxFilterBoolean(model, page, column) ? "                        var values = filter.Value.EnumerateArray().Select(CheckboxBooleanJsonConverter.Parse).ToArray();" : $"                        var values = JsonSerializer.Deserialize<{column.Type}[]>(filter.Value.GetRawText(), JsonOptions)!;")
                    .AppendLine($"                        query = query.Where(entity => values.Contains(entity.{column.Property}));")
                    .AppendLine("                        break;").AppendLine("                    }")
                    .AppendLine(CheckboxFilterBoolean(model, page, column) ? "                    var value = CheckboxBooleanJsonConverter.Parse(filter.Value);" : $"                    var value = JsonSerializer.Deserialize<{column.Type}>(filter.Value.GetRawText(), JsonOptions);");
                // 已管理的名称数组也可能直接开放为原文本筛选；按JSON成员查询，兼容中文转义并保留原范围。
                if(like&&table.Source.IsRongyu==1&&column.IsManagedMultiNames)result.AppendLine($"                    if (!string.IsNullOrWhiteSpace(value)) {{ query = Metarill.Data.Queries.JsonArrayNameQuery.ApplyJsonArrayAnyLike(session, query, entity => entity.{column.Property}, value); break; }}");
                result.AppendLine(like ? $"                    query = Metarill.Data.Queries.StringNameQuery.ApplyPattern(session,query,entity => entity.{column.Property},value!);" : $"                    query = query.Where(entity => entity.{column.Property} == value);");
            }
            result.AppendLine("                    break;").AppendLine("                }");
        }        result.AppendLine("                default: throw new ArgumentException(\"页面未开放该筛选字段：\" + filter.Key);").AppendLine("            }").AppendLine("        }")
            .AppendLine("        if (request.SelectedIds is null) throw new ArgumentException(\"selectedIds 不能为空。\");")
            .AppendLine(SelectionPageRenderer.Enabled(page) ? $"        if (request.SelectedIds.Count > {RelationOptionsSelectedRequest.MaximumItems} || request.PageNo > {PageRequest.SelectionMaximumPageNo}) throw new ArgumentException(\"多选页最多{RelationOptionsSelectedRequest.MaximumItems}个已选项，页码最多{PageRequest.SelectionMaximumPageNo}。\");" : "")
            .AppendLine("        if (request.SelectedIds.Count > 0)").AppendLine("        {").AppendLine("            var selected = request.SelectedIds.Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToArray();")
            .AppendLine("            query = query.Where(entity => selected.Contains(entity.Id));").AppendLine("        }").AppendLine("        return query;").AppendLine("    }")
            .AppendLine("    /// <summary>排序只能引用已生成的开放列，方向不能成为 SQL 片段。</summary>")
            .AppendLine($"    private static ISelect<{table.EntityType}> Order{suffix}(ISelect<{table.EntityType}> query, PageRequest request)").AppendLine("    {")
            .AppendLine("        if (request.OrderBy is not null && !string.IsNullOrWhiteSpace(request.OrderBy.Order))").AppendLine("        {")
            .AppendLine("            var descending = request.OrderBy.Order switch { \"descending\" => true, \"ascending\" => false, _ => throw new ArgumentException(\"排序方向无效。\") };")
            .AppendLine("            return (request.OrderBy.Column ?? request.OrderBy.Field) switch").AppendLine("            {");
        string OrderClauses(IEnumerable<(ColumnModel Column, bool Descending)> order) =>
            string.Concat(order.Select(item => $".{(item.Descending ? "OrderByDescending" : "OrderBy")}(entity => {ManagerCredentialCompilation.Order(table,page,item.Column)})"));
        foreach (var column in RequestSortColumns(table, page))
        {
            var fallback = OrderClauses(FixedPageQueryCompilation.AfterRequestedOrder(fixedQuery, column));
            var field = ManagerCredentialCompilation.Order(table, page, column);
            result.AppendLine($"                {Literal(column.JsonName)} => descending ? query.OrderByDescending(entity => {field}){fallback} : query.OrderBy(entity => {field}){fallback},");
        }
        result.AppendLine("                _ => throw new ArgumentException(\"页面未开放该排序字段。\")").AppendLine("            };").AppendLine("        }");
        result.AppendLine("        return query" + OrderClauses(fixedQuery.DefaultOrder) + ";")
            .AppendLine("    }").AppendLine("    /// <summary>分页与统计使用同一条已受限查询。</summary>")
            .AppendLine($"    {(UsesBeforePageQuery(page)?"internal":"public")} {(snapshot?"Task":"async Task")}<PageResult<{page.Name}Vo>> {PageQueryMethod(page)}(PageRequest request, RuntimeActor actor, CancellationToken cancellationToken){(snapshot?$" => {GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync<PageResult<{page.Name}Vo>>(async () =>":"")}").AppendLine("    {")
            .AppendLine($"        if (request.PageNo < {PageRequest.MinimumPageNo} || request.PageSize < 0 || request.PageSize > {PageRequest.MaximumPageSize}) throw new ArgumentException(\"分页参数无效，每页最多 {PageRequest.MaximumPageSize} 条。\");")
            .AppendLine($"        var unpaged = request.PageSize == 0 && {(page.Source.PageSize == 0).ToString().ToLowerInvariant()};")
            .AppendLine("        if (request.PageSize == 0 && (!unpaged || request.PageNo != 1)) throw new ArgumentException(\"仅已配置不分页的页面允许 pageSize=0，且页码必须为1。\");")
            .AppendLine(("        "+ParentCheck("request.ParentId")).TrimEnd())
            .AppendLine($"        var query = {CascadeTreeQueryCompilation.Call(page)};").AppendLine("        var total = await query.CountAsync(cancellationToken);")
            .AppendLine($"        var ordered = Order{suffix}(query, request);")
            .AppendLine($"        var entities = await (unpaged ? ordered : ordered.Page(request.PageNo, request.PageSize)).ToListAsync({PublishedReadProjectionCompilation.Expression(model, table, page, list: true)}, cancellationToken);")
            .AppendLine($"        return new({ProjectResults(model,table,page,"entities","list")}, total, unpaged ? 0 : (total + request.PageSize - 1) / request.PageSize, request.PageNo, request.PageSize);")
            .AppendLine(snapshot?"    }, cancellationToken);":"    }").AppendLine("    /// <summary>数量查询复用相同的数据范围和筛选白名单。</summary>")
            .AppendLine(snapshot?$"    public Task<long> Count{suffix}Async(PageRequest request,RuntimeActor actor,CancellationToken cancellationToken)=>{GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync(async()=>{{{ParentCheck("request.ParentId")}return await {CascadeTreeQueryCompilation.Call(page)}.CountAsync(cancellationToken);}},cancellationToken);":SelectionPageRenderer.Enabled(page)
                ? $"    public async Task<long> Count{suffix}Async(PageRequest request, RuntimeActor actor, CancellationToken cancellationToken) {{ await ValidateSelectionParents{suffix}Async(request.ParentId, actor, cancellationToken); return await {CascadeTreeQueryCompilation.Call(page)}.CountAsync(cancellationToken); }}"
                : CascadeTreeQueryCompilation.Async(page)?$"    public async Task<long> Count{suffix}Async(PageRequest request, RuntimeActor actor, CancellationToken cancellationToken) => await {CascadeTreeQueryCompilation.Call(page)}.CountAsync(cancellationToken);":$"    public Task<long> Count{suffix}Async(PageRequest request, RuntimeActor actor, CancellationToken cancellationToken) => Query{suffix}(request, actor).CountAsync(cancellationToken);")
            .AppendLine("    /// <summary>明细读不到时保持数据不存在或无权限的统一语义。</summary>")
            .AppendLine($"    public {(snapshot?"Task":"async Task")}<{page.Name}Vo?> Detail{suffix}Async(long id, string? parentId, RuntimeActor actor, CancellationToken cancellationToken){(snapshot?$" => {GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync<{page.Name}Vo?>(async () =>":"")}").AppendLine("    {")
            .AppendLine(physicalParent||SelectionPageRenderer.HasParentScope(page)?"        "+ParentCheck("parentId"):"")
            .AppendLine($"        var entity = await Scope{suffix}(actor, parentId).Where(row => row.Id == id).ToOneAsync({PublishedReadProjectionCompilation.Expression(model, table, page)}, cancellationToken);")
            .AppendLine(UsesBeforePageReturn(page)
                ? $"        if (entity is null) return null;\n        BeforePageReturn{suffix}(entity, actor, parentId);\n        return {RoleResult(model,table,page,"detail")};"
                : $"        return entity is null ? null : {RoleResult(model,table,page,"detail")};").AppendLine(snapshot?"    }, cancellationToken);":"    }");
        return result.ToString();
    }
    /// <summary>生成新增、部分更新和逻辑删除事务。</summary>
    private static string Mutations(GenerationModel model, TableModel table, PageModel page)
    {
        var suffix = page.Source.Id;
        var result = new StringBuilder();
        var hiddenImportSlots=CrossTableExcelRenderer.HiddenImportSlots(model,table,page);
        var hiddenImportParameter=hiddenImportSlots.Count==0?"":", IReadOnlyDictionary<string,JsonElement>? crossImportValues=null";
        var importFiles = ImportRenderer.IsStandard(page) && HasPhysicalFileColumns(model, table);
        var operationAwareImport = ImportRenderer.IsStandard(page) && (HasPhysicalFileColumns(model,table)||ExactDataManageCompilation.Declared(page)||ImportRenderer.RelationOperationAware(model,table,page));
        string WriteOperation(string operation) => operationAwareImport
            ? $"authorizationOperation == RecordMutationOperation.Import ? \"import\" : {Literal(operation)}"
            : Literal(operation);
        var initializedImportColumn = ImportRenderer.InitializedOverwriteKey(model, table, page)?.Column;
        var importInitialKeyParameter = initializedImportColumn is null ? "" : $", Optional<{initializedImportColumn.Type}> importInitialKey = default";
        var mergeParent=GlobalCachedParentCompilation.ForAppendRecheck(model,table,page);
        var checkedParent=MultiGlobalParentCompilation.PhysicalScopeTarget(model,table,page) is not null||
            GlobalCachedParentCompilation.ForSelfTree(model,table,page) is not null||
            SharedGlobalParentCompilation.HasPhysicalControlConditions(model,table,page)||
            SharedRedundantParentCompilation.HasListParentScope(model,table,page);
        var batchInsert=mergeParent is not null&&GlobalCachedParentCompilation.CanBatchAppendInsert(model,table,page);
        var deferParent=batchInsert&&GlobalCachedParentCompilation.CanDeferAppendCandidate(model,table,page);
        if (page.Source.IsNew == 1 || ImportRenderer.IsStandard(page))
        {
            if(mergeParent is not null)
                result.AppendLine($"    // 未实现的可选 partial 在编译时消失；存在手写规则时保持两次原校验。")
                    .AppendLine($"    private static readonly bool HasBeforeSave{suffix} = typeof({table.Name}Service).GetMethod(\"BeforeSave\", global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.NonPublic, null, new[] {{ typeof({table.EntityType}), typeof(RuntimeActor), typeof(bool), typeof(ISet<string>) }}, null) is not null;");
            result.AppendLine("    /// <summary>新增使用页级白名单及真实身份补齐系统字段。</summary>")
                .AppendLine(mergeParent is null?MutationEntry(table,page,"Create",operationAwareImport,hiddenImportParameter,importInitialKeyParameter):
                    $"    public Task<{page.Name}Vo> Create{suffix}Async({page.Name}CreateRequest request, string? parentId, RuntimeActor actor, CancellationToken cancellationToken) => Create{suffix}WithParentRecheckAsync(request, parentId, actor, null, cancellationToken);\n"+
                    $"    private Task<{page.Name}Vo> Create{suffix}WithParentRecheckAsync({page.Name}CreateRequest request, string? parentId, RuntimeActor actor, Metarill.Data.Queries.MySqlExactParentCandidate.ImportRecheck? parentRecheck, CancellationToken cancellationToken{(deferParent?PackedAppendRenderer.CreateArguments(table):"")}) => session.InTransactionAsync(async () =>")
                .AppendLine("    {").AppendLine("        ArgumentNullException.ThrowIfNull(request);")
                .Append(ExactDataManageCompilation.MutationAuthorization(page,WriteOperation("create")))
                .Append(PrepareCall(model, table, page, "Create", "null", "request"))
                .AppendLine(deferParent?DeferredParentStart(table,page,mergeParent!):mergeParent is null
                    ?$"        await ValidateParents{suffix}Async(parentId, actor, cancellationToken{NonRedundantCrossParentCompilation.ParentArgument(model,table,page)});"
                    :$"        var mergedCandidate = parentRecheck is not null && long.TryParse(parentId, NumberStyles.None, CultureInfo.InvariantCulture, out var recheckKey) && recheckKey > 0 && parentId == recheckKey.ToString(CultureInfo.InvariantCulture) ? await Metarill.Data.Queries.MySqlExactParentCandidate.TryRecheckAsync(session, {Literal(mergeParent.Target.Source.TableName)}, recheckKey, {(mergeParent.Target.Columns.Any(column=>column.Source.ColumnName=="delete_no")?"true":"false")}, OptionsPageCondition{suffix}_{mergeParent.SourceColumn.Source.Id}, parentRecheck, cancellationToken) : null;\n"+
                     $"        if (mergedCandidate is null) await ValidateParents{suffix}Async(parentId, actor, cancellationToken);")
                .Append(deferParent?$"        {table.EntityType} entity;\n        HashSet<string> submitted;\n        try\n        {{\n":"");
            var entityBodyStart=result.Length-1;
            result.AppendLine($"        {(deferParent?"":"var ")}entity = new {table.EntityType} {{ Id = ids.NextId() }};")
                .AppendLine($"        {(deferParent?"":"var ")}submitted = new HashSet<string>(StringComparer.Ordinal);");
            foreach (var column in table.Columns.Where(column => !column.IsSystem && !page.Writable.Contains(column) && HasColumnDefault(column))) result.AppendLine($"        entity.{column.Property} = {DefaultExpression(column)};");
            foreach (var column in ManagerCredentialCompilation.Writable(table,page))
            {
                var multi = column.Source.ControlKind == "MultiSelectPage" && MultiSelectCompilation.Resolve(model, table, page, column).Definition is not null;
                var role = column.Source.ControlKind=="MultiCheckBoxDatabase" && FixedRoleCheckboxCompilation.Resolve(model,table,page,column).Definition is not null;
                var databaseCheckbox=DatabaseCheckboxCompilation.Generic(table,column)&&DatabaseCheckboxCompilation.Resolve(model,table,page,column).Definition is not null;
                if (column.IsJsonArray && !multi && !role) result.AppendLine($"        if (request.{column.Property}.IsSpecified && request.{column.Property}.Value is {{ }} array{column.Property} && array{column.Property}.ValueKind != JsonValueKind.Array) throw new ArgumentException(\"数组控件只接受数组或 null。\");");
                result.AppendLine($"        if (request.{column.Property}.IsSpecified) {{ entity.{column.Property} = {(role ? $"RoleCheckboxValue.ReadWrite(request.{column.Property}.Value)" : databaseCheckbox ? $"DatabaseCheckboxValue.ReadWrite(request.{column.Property}.Value)" : multi ? MultiSelectFieldRenderer.Assignment(page, column) : column.IsJsonArray ? $"request.{column.Property}.Value?.GetRawText()" : ManagerCredentialCompilation.Assignment(table,page,column,$"request.{column.Property}.Value"))}; submitted.Add({Literal(column.Source.ColumnName)}); }}");
                if (HasColumnDefault(column))
                    result.AppendLine($"        else entity.{column.Property} = {DefaultExpression(column)};");
            }
            result.Append(CrossTableExcelRenderer.AssignHiddenImportSlots(page,hiddenImportSlots))
                .Append(PageInitialization(model,table,page,initializedImportColumn)).Append(Audit(table, true));
            foreach (var (column, source) in page.Scopes.Where(x => x.Source == "parent"))
            {
                var textParent=CrossTableReadCompilation.IsTextParent(model,table,page,column);
                result.AppendLine($"        if ({CrossTableWriteRenderer.BlankCheck(textParent)}(parentId)) throw new ArgumentException(\"当前页面要求 parentId。\");")
                    .AppendLine($"        entity.{column.Property} = {(textParent?"parentId!":ScopeValue(column, "parentId"))};");
            }
            result.Append(AccountScopeDefaults(table,page));
            var validateRelations=$"await ValidateRelations{page.Source.Id}Async(entity, actor, true, submitted, cancellationToken{(ImportRenderer.RelationOperationAware(model,table,page)?", authorizationOperation":"")}{SharedCrossTableSparseRenderer.Argument(model,table,page)}{(GlobalCachedParentCompilation.HasCombinedCandidate(model,table,page)?", lockedParentId: parentId":"")}{(mergeParent is not null?", parentRecheck: parentRecheck, mergedCandidate: mergedCandidate":"")}{NonRedundantCrossParentCompilation.RelationParentArgument(model,table,page)}";
            result.Append(SharedCrossTableSparseRenderer.Capture(model,table,page)).Append(TrustedSecurityServiceCompilation.RequirePrepared(model,table,"true","false")).AppendLine("        BeforeSave(entity, actor, true, submitted);").AppendLine("        BeforeSave(entity, null, actor, true, submitted);").Append(ManagerCredentialCompilation.DigestCall(table,true)).Append(BoundRelationValidationRenderer.Call(model, table, page, true, true)).AppendLine("        "+validateRelations+(deferParent?", deferParentCandidate: deferredParent is not null":"")+");").Append(BoundRelationValidationRenderer.Call(model, table, page, true, false)).Append(RequiredValidation(model, table, page, false))
                .Append(CrossTableWriteRenderer.ScopeCheck(model,table,page)).Append(NonRedundantCrossTableCompilation.PackCall(model,table,page)).Append(AccountScopeCheck(table,page)).Append(KeepPageProject(table,page)).Append(KeepPhysicalPageParents(model,table,page)).Append(WriteCall(page, "Create", "null"));
            if(deferParent)result.Replace("\n        ","\n            ",entityBodyStart,result.Length-entityBodyStart);
            result.Append(deferParent?"""
        }
        catch (Exception error) when (deferredParent is not null && error is not OperationCanceledException)
        {
            // 本地规则拒绝时，先处理缓冲的前序行，再复核本行父候选。
            if (flushEarlierRows is not null) await flushEarlierRows();
            if (await CheckParentCandidateAsync() is { } status)
                Metarill.Data.Queries.MySqlExactParentCandidate.RequireCandidate(status);
            throw;
        }
"""+"\n":"")
                .Append(deferParent?PackedAppendRenderer.CreateBuffer(page):"");
            var persistBodyStart=result.Length-1;
            result.Append(batchInsert?$"        var insertedCache = parentRecheck is null ? null : await new Metarill.Data.Relations.ProjectRelationMutationPropagator(session).TryInsertScalarSourceAsync(global::{model.Namespace}.Generated.GeneratedRelationMaintenance.Catalog, {Literal(table.Source.TableName)}, entity.Id, actor.ProjectId, entity, cancellationToken{(deferParent?", deferredParent":"")});\n":"")
                .Append(deferParent?$"        if (deferredParent is not null && insertedCache is null)\n        {{\n            mergedCandidate = await CheckParentCandidateAsync();\n            {validateRelations});\n        }}\n":"")
                .AppendLine("        "+(batchInsert?"if (insertedCache is null) ":"")+"RecordWriteRejectedException.RequireOne(await mapper.InsertAsync(entity, cancellationToken), RecordMutationOperation.Create);").Append(TimeFieldCompilation.AfterWrite(model,table))
                .Append(PersistedDecimalRefreshCall(model, table))
                .Append(CrossTableWriteRenderer.After(model,table,page,true,ImportRenderer.RelationOperationAware(model,table,page),WriteOperation("create")))
                .Append(CascadeTreeWriteRenderer.After(model,table,page,true,ImportRenderer.RelationOperationAware(model,table,page)))
                .Append(NonRedundantCrossParentCompilation.VerifyCall(model,table,page)).Append(SharedRedundantParentCompilation.VerifyCall(model,table,page)).Append(RequiredReceiptValidation(model,table,page,"create")).AppendLine($"        await Notify{table.Name}Async({Literal(page.Source.Id)}, entity, actor, submitted, false, true, cancellationToken{(importFiles?", authorizationOperation":"")}{(batchInsert?", insertedCache: insertedCache":"")});").AppendLine($"        return {RoleResult(model,table,page,"create")};");
            if(deferParent)result.Replace("\n        ","\n            ",persistBodyStart,result.Length-persistBodyStart).AppendLine("        }");
            result.AppendLine("    }, cancellationToken);");
        }
        var buttonUpdate=BusinessRecordButtons(model,page).Count>0;
        var standardUpdate=Metarill.Core.Metadata.PageUpdatePolicy.CanUpdate(page.Source)||(ImportRenderer.Enabled(page)&&ImportRenderer.Mode(page)=="OverWriteByFirstColumn");
        if (standardUpdate||buttonUpdate)
        {
            result.AppendLine("    /// <summary>按存在性更新指定字段，省略不修改，显式 null 清空。</summary>")
                .AppendLine(buttonUpdate?BusinessUpdateEntry(table,page,standardUpdate,hiddenImportParameter):MutationEntry(table,page,"Update",operationAwareImport,hiddenImportParameter))
                .AppendLine("    {").AppendLine("        ArgumentNullException.ThrowIfNull(request);")
                .Append(buttonUpdate?$"        if(businessButtonId is not null){{if(authorizationOperation is not(null or RecordMutationOperation.Update))throw new UnauthorizedAccessException(\"业务按钮不能冒充导入或其它来源。\");RequireButtonRecordAccess{suffix}(request.Id,businessButtonId,actor);}}\n":"")
                .Append(PrepareCall(model, table, page, "Update", "request.Id", "request",businessButton:buttonUpdate?"businessButtonId":null))
                .Append(buttonUpdate?$"        if(businessButtonId is not null)await RequireButtonCurrent{suffix}Async(request.Id,businessButtonId,actor,cancellationToken);\n":"")
                .Append(checkedParent?$"        await ValidateParents{suffix}Async(parentId,actor,cancellationToken);\n":
                    buttonUpdate && page.Scopes.Any(scope => scope.Source == "parent")
                        ? $"        if(businessButtonId is not null)await ValidateParents{suffix}Async(parentId,actor,cancellationToken);\n":"")
                .AppendLine($"        var entity = await {(buttonUpdate?$"(businessButtonId is null ? Scope{suffix}(actor, parentId{ExactDataManageCompilation.Argument(page,WriteOperation("update"))}{NonRedundantCrossParentCompilation.LockArgument(model,table,page)}).Where(row => row.Id == request.Id).ForUpdate() : ButtonRecordQuery{suffix}(request.Id,parentId,businessButtonId,actor,true))":$"Scope{suffix}(actor, parentId{ExactDataManageCompilation.Argument(page,WriteOperation("update"))}{NonRedundantCrossParentCompilation.LockArgument(model,table,page)}).Where(row => row.Id == request.Id).ForUpdate()")}.FirstAsync(cancellationToken) ?? throw new BusinessRuleException(\"数据不存在或无权限\");")
                .AppendLine("        var originalScopeValues = MutationScopeValues(entity);")
                .AppendLine($"        var changeBefore = RecordChanges?.HasSubscribers<{table.EntityType}>(RecordMutationOperation.Update) == true ? CopyForRecordChange(entity) : null;")
                .Append(CapturePreviousRelationKeys(model,table))
                .Append(SharedCrossTableRenderer.Capture(model,table,page))
                .Append(NonRedundantCrossTableCompilation.HydrateCall(model,table,page,operationAwareImport||buttonUpdate))
                .AppendLine("        var originalEntity = HasSaveHooksWithOriginal ? entity.CopyForAfterWrite() : null;")
                .Append(CrossTableWriteRenderer.CaptureAncestors(model,table,page))
                .Append(RelationConditionsCompilation.CaptureMutation(model,table,page))
                .Append(PlatformColumnTypeCompatibilityCompilation.Capture(model, table, page))
                .Append(CaptureRequiredVisibilityValues(model,table,page))
                .AppendLine("        var submitted = new HashSet<string>(StringComparer.Ordinal);");
            foreach (var column in ManagerCredentialCompilation.Writable(table,page))
            {
                var multi = column.Source.ControlKind == "MultiSelectPage" && MultiSelectCompilation.Resolve(model, table, page, column).Definition is not null;
                var role = column.Source.ControlKind=="MultiCheckBoxDatabase" && FixedRoleCheckboxCompilation.Resolve(model,table,page,column).Definition is not null;
                var databaseCheckbox=DatabaseCheckboxCompilation.Generic(table,column)&&DatabaseCheckboxCompilation.Resolve(model,table,page,column).Definition is not null;
                if (column.IsJsonArray && !multi && !role) result.AppendLine($"        if (request.{column.Property}.IsSpecified && request.{column.Property}.Value is {{ }} array{column.Property} && array{column.Property}.ValueKind != JsonValueKind.Array) throw new ArgumentException(\"数组控件只接受数组或 null。\");");
                result.AppendLine($"        if (request.{column.Property}.IsSpecified) {{ entity.{column.Property} = {(role ? $"RoleCheckboxValue.ReadWrite(request.{column.Property}.Value)" : databaseCheckbox ? $"DatabaseCheckboxValue.ReadWrite(request.{column.Property}.Value)" : multi ? MultiSelectFieldRenderer.Assignment(page, column) : column.IsJsonArray ? $"request.{column.Property}.Value?.GetRawText()" : ManagerCredentialCompilation.Assignment(table,page,column,$"request.{column.Property}.Value"))}; submitted.Add({Literal(column.Source.ColumnName)}); }}");
            }
            result.Append(CrossTableExcelRenderer.AssignHiddenImportSlots(page,hiddenImportSlots))
                .Append(Audit(table, false)).Append(TrustedSecurityServiceCompilation.RequirePrepared(model,table,"false","false")).AppendLine("        BeforeSave(entity, actor, false, submitted);")
                .AppendLine("        BeforeSave(entity, originalEntity?.CopyForAfterWrite(), actor, false, submitted);")
                .AppendLine("        if (entity.Id != request.Id) throw new InvalidOperationException(\"保存钩子不能修改当前记录的主键。\");")
                .Append(CrossTableWriteRenderer.ApplyAncestorChanges(model,table,page,operationAwareImport||buttonUpdate))
                .Append(NonRedundantCrossTableCompilation.RequireReplacementAfterHook(model,table,page))
                .Append(RelationConditionsCompilation.ValidateMutation(model,table,page)).Append(ManagerCredentialCompilation.DigestCall(table,false)).Append(BoundRelationValidationRenderer.Call(model, table, page, false, true)).AppendLine($"        await ValidateRelations{page.Source.Id}Async(entity, actor, false, submitted, cancellationToken{(ImportRenderer.RelationOperationAware(model,table,page)?", authorizationOperation":"")}{SharedCrossTableRenderer.Argument(model,table,page)}{NonRedundantCrossParentCompilation.RelationParentArgument(model,table,page)});").Append(BoundRelationValidationRenderer.Call(model, table, page, false, false)).Append(RequiredValidation(model, table, page, true));
            foreach (var (column, source) in page.Scopes.Where(x => x.Source == "parent"))
                result.AppendLine($"        if ({NonRedundantCrossParentCompilation.SubmittedCondition(model,table,page,column)}entity.{column.Property} != {(CrossTableReadCompilation.IsTextParent(model,table,page,column)?"parentId!":ScopeValue(column, "parentId!"))}) throw new InvalidOperationException(\"不能修改页面归属字段。\");");
            result.Append(CrossTableWriteRenderer.ScopeCheck(model,table,page)).Append(NonRedundantCrossTableCompilation.PackCall(model,table,page)).Append(buttonUpdate?$"        if(businessButtonId is not null)RequireButtonRecordAccess{suffix}(request.Id,businessButtonId,actor);\n":"").Append(AccountScopeCheck(table,page)).Append(KeepPageProject(table,page)).Append(WriteCall(page, "Update", "originalScopeValues",businessButton:buttonUpdate?"businessButtonId":null)).Append(buttonUpdate?$"        if(businessButtonId is not null)await RequireButtonCurrent{suffix}Async(request.Id,businessButtonId,actor,cancellationToken);\n":"").AppendLine("        if (submitted.Count > 0) RecordWriteRejectedException.RequireOne(await mapper.UpdateAsync(entity, submitted.ToArray(), cancellationToken), RecordMutationOperation.Update);").Append(TimeFieldCompilation.AfterWrite(model,table,true))
                .Append(PersistedDecimalRefreshCall(model, table, updating: true))
                .Append(CrossTableWriteRenderer.After(model,table,page,false,ImportRenderer.RelationOperationAware(model,table,page),WriteOperation("update"),buttonUpdate?"businessButtonId":null))
                .Append(CascadeTreeWriteRenderer.After(model,table,page,false,ImportRenderer.RelationOperationAware(model,table,page)))
                .Append(NonRedundantCrossParentCompilation.VerifyCall(model,table,page)).Append(SharedRedundantParentCompilation.VerifyCall(model,table,page)).Append(RequiredReceiptValidation(model,table,page,"update")).AppendLine($"        await Notify{table.Name}Async({Literal(page.Source.Id)}, entity, actor, submitted, false, false, cancellationToken{(importFiles?", authorizationOperation":"")}{(buttonUpdate?(HasPhysicalFileColumns(model,table)&&!importFiles?", null":"")+", businessButtonId":"")}{PreviousRelationKeysArgument(model,table)}{RequiredPropagationArgument(model,table,page)}, originalEntity: originalEntity, changeBefore: changeBefore);").AppendLine($"        return {RoleResult(model,table,page,"update")};").AppendLine("    }, cancellationToken);");
        }
        if (page.Source.IsDelete == 1)
        {
            var deleteIdentity = DeletePageIdentity(model, table, page);
            result.AppendLine($$"""
    /// <summary>在事务处理零行失败后返回原删除结果。</summary>
    public async Task<bool> Delete{{suffix}}Async(long id, string? parentId, RuntimeActor actor, CancellationToken cancellationToken)
    {
        try
        {
            return await Delete{{suffix}}InTransactionAsync(id, parentId, actor, cancellationToken);
        }
        catch (RecordWriteRejectedException error) when (error.Operation == RecordMutationOperation.Delete)
        {
            return false;
        }
    }

""")
                .AppendLine("    /// <summary>校验数据范围，删除和成功通知共用事务。</summary>")
                .AppendLine($"    private Task<bool> Delete{suffix}InTransactionAsync(long id, string? parentId, RuntimeActor actor, CancellationToken cancellationToken) => session.InTransactionAsync(async () =>")
                .AppendLine("    {").Append(PrepareCall(model, table, page, "Delete", "id", null))
                .Append(checkedParent?$"        await ValidateParents{suffix}Async(parentId,actor,cancellationToken);\n":"")
                .AppendLine($"        var entity = await Scope{suffix}(actor, parentId{ExactDataManageCompilation.Argument(page,"\"delete\"")}{NonRedundantCrossParentCompilation.LockArgument(model,table,page)}).Where(row => row.Id == id).ForUpdate().FirstAsync(cancellationToken) ?? throw new BusinessRuleException(\"数据不存在或无权限\");")
                .AppendLine("        var originalScopeValues = MutationScopeValues(entity);")
                .AppendLine($"        var changeBefore = RecordChanges?.HasSubscribers<{table.EntityType}>(RecordMutationOperation.Delete) == true ? CopyForRecordChange(entity) : null;")
                .Append(CapturePreviousRelationKeys(model,table))
                .Append(deleteIdentity.Capture)
                .Append(TrustedSecurityServiceCompilation.RequirePrepared(model,table,"false","true")).AppendLine("        BeforeDelete(entity, actor);")
                .AppendLine("        if (entity.Id != id) throw new InvalidOperationException(\"删除钩子不能修改当前记录的主键。\");")
                .Append(BoundRelationValidationRenderer.Call(model, table, page, true, true))
                .Append(BoundRelationValidationRenderer.Call(model, table, page, true, false))
                .Append(KeepPageProject(table,page)).Append(deleteIdentity.Verify).Append(WriteCall(page, "Delete", "originalScopeValues", "new HashSet<string>(StringComparer.Ordinal)" )).Append(NonRedundantCrossParentCompilation.VerifyCall(model,table,page)).Append(SharedRedundantParentCompilation.VerifyCall(model,table,page,afterWrite:false));
            if (table.Columns.Any(x => x.Source.ColumnName == "delete_no"))
                result.AppendLine("        entity.DeleteNo = BusinessCalendar.Now;")
                    .AppendLine("        RecordWriteRejectedException.RequireOne(await mapper.UpdateAsync(entity, [\"delete_no\"], cancellationToken), RecordMutationOperation.Delete);");
            else
            {
                if(HasPhysicalFileColumns(model,table))result.AppendLine($"        var deletionContext=new RecordMutationContext({Literal(page.Source.Id)},{Literal(table.Source.TableName)},entity.Id,{ProjectExpression(table)},new Dictionary<string,object?>(),true,session.CurrentTransaction!);")
                    .AppendLine("        foreach(var observer in observers)await observer.BeforePhysicalDeleteAsync(deletionContext,cancellationToken);");
                result.AppendLine("        RecordWriteRejectedException.RequireOne(await mapper.DeleteAsync(id, cancellationToken), RecordMutationOperation.Delete);");
            }
            result.AppendLine($"        await Notify{table.Name}Async({Literal(page.Source.Id)}, entity, actor, new HashSet<string>(), true, true, cancellationToken{PreviousRelationKeysArgument(model,table)}, changeBefore: changeBefore);")
                .AppendLine("        return true;");
            result.AppendLine("    }, cancellationToken);");
        }
        return result.ToString();
    }
    /// <summary>复制完整业务值，重建主键和审计，不复制子表。</summary>
    private static string Copy(GenerationModel model, TableModel table, PageModel page)
    {
        if (page.Source.IsCopy != 1) return "";
        var result = new StringBuilder().AppendLine("    /// <summary>复制受限记录，创建规则和文件引用仍处于同一事务。</summary>")
            .AppendLine($"    public Task<{page.Name}Vo> Copy{page.Source.Id}Async(long id, string? parentId, RuntimeActor actor, CancellationToken cancellationToken) => session.InTransactionAsync(async () =>")
            .AppendLine("    {")
            .Append(PrepareCall(model, table, page, "Copy", "id", null))
            .AppendLine($"        await ValidateParents{page.Source.Id}Async(parentId, actor, cancellationToken{NonRedundantCrossParentCompilation.ParentArgument(model,table,page)});")
            .AppendLine($"        var source = await Scope{page.Source.Id}(actor, parentId{ExactDataManageCompilation.Argument(page,"\"copy\"")}{NonRedundantCrossParentCompilation.LockArgument(model,table,page)}).Where(row => row.Id == id).ForUpdate().FirstAsync(cancellationToken) ?? throw new BusinessRuleException(\"数据不存在或无权限\");")
            .AppendLine("        var originalScopeValues = MutationScopeValues(source);")
            .Append(NonRedundantCrossTableCompilation.ValidateCopy(model,table,page))
            .AppendLine($"        var entity = new {table.EntityType} {{ Id = ids.NextId() }};")
            .AppendLine("        var submitted = new HashSet<string>(StringComparer.Ordinal);");
        // 已证明的缓存由同事务通知重算；复制只保留关系ID，不把旧缓存当作新业务输入。
        var managedCopyCaches=MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns.GetValueOrDefault(table.Source.TableName,[]).ToHashSet(StringComparer.Ordinal);
        foreach (var column in table.Columns.Where(column => !column.IsSystem&&!managedCopyCaches.Contains(column.Source.ColumnName)&&(!NonRedundantReadCompilation.Requires(model,table)||NonRedundantReadCompilation.Physical(model,table,column))))
            result.AppendLine($"        entity.{column.Property} = source.{column.Property}; submitted.Add({Literal(column.Source.ColumnName)});");
        result.Append(Audit(table, true)).Append(SharedCrossTableSparseRenderer.Capture(model,table,page)).AppendLine("        BeforeSave(entity, actor, true, submitted);").AppendLine("        BeforeSave(entity, null, actor, true, submitted);").Append(BoundRelationValidationRenderer.Call(model, table, page, true, true)).AppendLine($"        await ValidateRelations{page.Source.Id}Async(entity, actor, true, submitted, cancellationToken{SharedCrossTableSparseRenderer.Argument(model,table,page)}{NonRedundantCrossParentCompilation.RelationParentArgument(model,table,page)});").Append(BoundRelationValidationRenderer.Call(model, table, page, true, false))
            .Append(RequiredValidation(model, table, page, false))
            .Append(CrossTableWriteRenderer.ScopeCheck(model,table,page)).Append(NonRedundantCrossTableCompilation.PackCall(model,table,page)).Append(AccountScopeCheck(table,page)).Append(KeepPageProject(table,page)).Append(KeepPhysicalPageParents(model,table,page)).Append(WriteCall(page, "Copy", "originalScopeValues"))
            .AppendLine("        RecordWriteRejectedException.RequireOne(await mapper.InsertAsync(entity, cancellationToken), RecordMutationOperation.Copy);").Append(TimeFieldCompilation.AfterWrite(model,table))
            .Append(PersistedDecimalRefreshCall(model, table))
            .Append(CrossTableWriteRenderer.After(model,table,page,true,writeOperation:Literal("copy")))
            .Append(CascadeTreeWriteRenderer.After(model,table,page,true))
            .Append(NonRedundantCrossParentCompilation.VerifyCall(model,table,page)).Append(SharedRedundantParentCompilation.VerifyCall(model,table,page)).Append(RequiredReceiptValidation(model,table,page,"copy")).AppendLine($"        await Notify{table.Name}Async({Literal(page.Source.Id)}, entity, actor, submitted, false, true, cancellationToken{(HasPhysicalFileColumns(model,table)?", RecordMutationOperation.Copy":"")});")
            .AppendLine($"        return {RoleResult(model,table,page,"copy")};").AppendLine("    }, cancellationToken);");
        return result.ToString();
    }
    /// <summary>写入沿用页面查询的项目约束，手写钩子之后复核已授权的行归属。</summary>
    private static string KeepPageProject(TableModel table, PageModel page) =>
        FixedPageQueryCompilation.For(table, page).IdentityScopes.SingleOrDefault(scope => scope.Source == "project").Column is {} project
            ?$"        if(entity.{project.Property}!={ScopeValue(project,"actor.ProjectId")})throw new InvalidOperationException(\"不能修改来源记录项目归属。\");\n"
            :"";

    /// <summary>手写规则处理后复核页面物理父键，逻辑级联父级沿用归一化及实际存储校验。</summary>
    private static string KeepPhysicalPageParents(GenerationModel model, TableModel table, PageModel page)
    {
        var result = new StringBuilder();
        foreach (var (column, _) in page.Scopes.Where(scope => scope.Source == "parent"))
        {
            if (NonRedundantCrossParentCompilation.Managed(model, table, page, column)) continue;
            var parent = CrossTableReadCompilation.IsTextParent(model, table, page, column)
                ? "parentId!" : ScopeValue(column, "parentId!");
            result.AppendLine($"        if(entity.{column.Property}!={parent})throw new InvalidOperationException(\"不能修改页面归属字段。\");");
        }
        return result.ToString();
    }

    /// <summary>删除以已锁定的归属值为准，避免手写规则把不同父级或账号传给守卫和观察者。</summary>
    private static (string Capture, string Verify) DeletePageIdentity(GenerationModel model, TableModel table, PageModel page)
    {
        var parents = page.Scopes.Where(scope => scope.Source == "parent" &&
            !NonRedundantCrossParentCompilation.Managed(model, table, page, scope.Column));
        var checks = parents.Select(scope => (scope.Column, Error: "InvalidOperationException(\"不能修改页面归属字段。\")"))
            .Concat(AccountScopeFields(table, page).Select(scope =>
                (scope.Column, Error: "UnauthorizedAccessException(\"记录不属于当前账号的数据范围。\")")))
            .DistinctBy(scope => scope.Column.Source.Id);
        var capture = new StringBuilder();
        var verify = new StringBuilder();
        foreach (var (column, error) in checks)
        {
            var original = "originalDelete" + column.Property;
            capture.AppendLine($"        var {original} = entity.{column.Property};");
            verify.AppendLine($"        if (entity.{column.Property} != {original}) throw new {error};");
        }
        return (capture.ToString(), verify.ToString());
    }

    /// <summary>只有真实物理文件列需要保留导入/复制的原授权动作。</summary>
    internal static bool HasPhysicalFileColumns(GenerationModel model, TableModel table) => table.Columns.Any(column =>
        column.Source.ControlKind == "FileLibrary" && MetadataStoragePolicy.ForTable(model.Catalog, table.Source).IsPhysical(column.Source));

    /// <summary>导入来源和已用于锁定匹配的首列初始值只通过私有入口传递，公开签名保持原样。</summary>
    private static string MutationEntry(TableModel table, PageModel page, string action, bool importFiles,
        string hiddenImportParameter, string importInitialKeyParameter = "")
    {
        var signature = $"    public Task<{page.Name}Vo> {action}{page.Source.Id}Async({page.Name}{action}Request request, string? parentId, RuntimeActor actor, CancellationToken cancellationToken)";
        if(!importFiles && importInitialKeyParameter.Length==0)return signature+" => session.InTransactionAsync(async () =>";
        return signature+$" => {action}{page.Source.Id}CoreAsync(request, parentId, actor, {(importFiles?"null, ":"")}cancellationToken);\n"
            +"    /// <summary>真实对象写入及观察者共用同一事务，原入口操作仅由生成代码传入。</summary>\n"
            +$"    private Task<{page.Name}Vo> {action}{page.Source.Id}CoreAsync({page.Name}{action}Request request, string? parentId, RuntimeActor actor, {(importFiles?"RecordMutationOperation? authorizationOperation, ":"")}CancellationToken cancellationToken{hiddenImportParameter}{importInitialKeyParameter}) => session.InTransactionAsync(async () =>";
    }

    /// <summary>观察者在数据库事务内执行，异常会让本次对象写入一同回滚。</summary>
    /// <summary>已证明的普通追加只推迟父候选数据库读取，原首行和宿主规则继续按原顺序执行。</summary>
    private static string DeferredParentStart(TableModel table,PageModel page,RelationModel relation)
    {
        const string candidate="Metarill.Data.Queries.MySqlExactParentCandidate";
        var suffix=page.Source.Id;
        var scopeArguments=$"session, {Literal(relation.Target.Source.TableName)}, recheckKey, {(relation.Target.Columns.Any(column=>column.Source.ColumnName=="delete_no")?"true":"false")}";
        var arguments=$"{scopeArguments}, OptionsPageCondition{suffix}_{relation.SourceColumn.Source.Id}, parentRecheck";
        return $$"""
        long recheckKey = 0;
        var canRecheck = parentRecheck is not null && long.TryParse(parentId, NumberStyles.None, CultureInfo.InvariantCulture, out recheckKey) && recheckKey > 0 && parentId == recheckKey.ToString(CultureInfo.InvariantCulture);
        var canDeferParent = canRecheck && !guards.Any(guard => guard.RequiresWriteValidation({{Literal(table.Source.TableName)}}));
        var deferredParent = canDeferParent ? {{candidate}}.PlanBatch({{arguments}}) : null;
        async Task<int?> CheckParentCandidateAsync()
        {
            var result = canRecheck ? await {{candidate}}.TryRecheckAsync({{arguments}}, cancellationToken) : null;
            // 导入入口已持有原父锁，首行之前无写入。只省去重复锁读，首行固定候选仍按原位置查询。
            var reuseParent = reuseInitialParentLock && canDeferParent && {{candidate}}.CanReuseInitialImportLock(session);
            if (result is null && !reuseParent && !{{candidate}}.HoldsSharedImportParent({{scopeArguments}}, parentRecheck))
                await ValidateParents{{suffix}}Async(parentId, actor, cancellationToken);
            return result;
        }
        if (deferredParent is null && flushEarlierRows is not null) await flushEarlierRows();
        var mergedCandidate = deferredParent is null ? await CheckParentCandidateAsync() : null;
""";
    }

    /// <summary>仅更新和删除已有记录需要写前业务键。复制沿新记录处理，不通知原记录的旧键。</summary>
    private static string CapturePreviousRelationKeys(GenerationModel model,TableModel table)
    {
        var keys=RelationPropagationRenderer.PreviousKeys(model,table);
        if(keys.Count==0)return "";
        var values=string.Join(", ",keys.Select(column=>$"[{Literal(column.Source.ColumnName)}] = entity.{column.Property}"));
        return $"        var previousRelationKeys = new Dictionary<string, object?>(StringComparer.Ordinal) {{ {values} }};\n";
    }

    private static string PreviousRelationKeysArgument(GenerationModel model,TableModel table)=>
        RelationPropagationRenderer.PreviousKeys(model,table).Count==0?"":", previousRelationKeys: previousRelationKeys";

    private static string Observer(GenerationModel model, TableModel table)
    {
        var business=table.Pages.Any(page=>BusinessRecordButtons(model,page).Count>0);
        var batchInsert=table.Pages.Any(page=>GlobalCachedParentCompilation.CanBatchAppendInsert(model,table,page));
        var requiredPropagation=RequiredPropagationValidation(model,table);
        var sourceProperties=new List<string>();if(HasPhysicalFileColumns(model,table))sourceProperties.Add("AuthorizationOperation = authorizationOperation");if(business)sourceProperties.Add("BusinessButtonId = businessButtonId");
        var result = new StringBuilder().AppendLine("    /// <summary>文件引用和平台元数据联动加入本次实际事务。</summary>")
            .AppendLine($"    private async Task Notify{table.Name}Async(string pageId, {table.EntityType} entity, RuntimeActor actor, ISet<string> submitted, bool deleting, bool allFields, CancellationToken cancellationToken{(HasPhysicalFileColumns(model,table)?", RecordMutationOperation? authorizationOperation = null":"")}{(business?", string? businessButtonId = null":"")}{(batchInsert?", IReadOnlyDictionary<string,object?>? insertedCache = null":"")}{(RelationPropagationRenderer.PreviousKeys(model,table).Count>0?", IReadOnlyDictionary<string,object?>? previousRelationKeys = null":"")}{(requiredPropagation.Length>0?", IReadOnlyDictionary<string,object?>? originalRequiredValues = null":"")}, {table.EntityType}? originalEntity = null{(table.Source.IsView == 0 ? $", {table.EntityType}? changeBefore = null" : "")})")
            .AppendLine("    {").Append(RelationPropagationRenderer.Notify(model,table,ProjectExpression(table),batchInsert)).Append(requiredPropagation).AppendLine("        var values = new Dictionary<string, object?>").AppendLine("        {");
        foreach (var column in table.Columns.Where(column => !column.IsLayoutOnly))
            result.AppendLine($"            [{Literal(column.Source.ColumnName)}] = entity.{column.Property},");
        result.AppendLine("        };")
            .AppendLine("        if (!allFields) values = values.Where(item => item.Key == \"id\" || submitted.Contains(item.Key)).ToDictionary(item => item.Key, item => item.Value);")
            .AppendLine("        var transaction = session.CurrentTransaction ?? throw new InvalidOperationException(\"写入观察者要求当前事务。\");")
            .Append(AfterWriteCalls(table))
            .AppendLine($"        var context = new RecordMutationContext(pageId, {Literal(table.Source.TableName)}, entity.Id, {ProjectExpression(table)}, values, deleting, transaction, IsCreate: allFields && !deleting){(sourceProperties.Count==0?"":" { "+string.Join(", ",sourceProperties)+" }")};")
            .AppendLine("        foreach (var observer in observers) await observer.BeforeCommitAsync(context, cancellationToken);")
            .Append(RecordChangeDispatch(table))
            .AppendLine("    }");
        return result.ToString();
    }
    /// <summary>普通冗余页以写入实体生成回执，只定向读回可能经数据库小数位处理的物理字段。</summary>
    private static IEnumerable<ColumnModel> PersistedDecimalColumns(GenerationModel model, TableModel table) =>
        table.Source.IsView == 0 && table.Source.IsRongyu == 1
            ? table.Columns.Where(column => column.Type == "decimal?" && NonRedundantReadCompilation.Physical(model, table, column))
            : [];

    /// <summary>同一事务定向投影已写记录，避免保存回执和写后钩子继续使用数据库舍入前的值。</summary>
    private static string PersistedDecimals(GenerationModel model, TableModel table)
    {
        var columns = PersistedDecimalColumns(model, table).ToArray();
        if (columns.Length == 0) return "";
        var projection = string.Join(", ", columns.Select(column => $"{column.Property} = row.{column.Property}"));
        var assignments = string.Join("\n", columns.Select(column => $"        entity.{column.Property} = stored.{column.Property};"));
        return $$"""
    /// <summary>回读实际列值，确保返回和写后通知遵循数据库列精度。</summary>
    private async Task RefreshPersistedDecimalsAsync({{table.EntityType}} entity, CancellationToken cancellationToken)
    {
        var stored = await mapper.Query().Where(row => row.Id == entity.Id)
            .FirstAsync(row => new {{table.EntityType}} { {{projection}} }, cancellationToken)
            ?? throw RecordWriteRejectedException.MissingReadBack();
{{assignments}}
    }

""";
    }

    /// <summary>更新实际发出写入后才回读，保持空请求和字段存在性的原逻辑。</summary>
    private static string PersistedDecimalRefreshCall(GenerationModel model, TableModel table, bool updating = false) =>
        PersistedDecimalColumns(model, table).Any()
            ? "        " + (updating ? "if (submitted.Count > 0) " : "") + "await RefreshPersistedDecimalsAsync(entity, cancellationToken);\n"
            : "";

    /// <summary>读取实体真实项目归属，缺省时使用当前身份。</summary>
    private static string ProjectExpression(TableModel table) => !LegacyPlatformCommerce.IsTable(table.Source) && table.Columns.Any(c => c.Source.ColumnName == "yz_project_id") ? "Convert.ToString(entity.YzProjectId, CultureInfo.InvariantCulture) ?? string.Empty" : "actor.ProjectId";
    /// <summary>由真实身份补齐管理员审计字段，旧 App 用户列由其自身的写入链维护。</summary>
    private static string Audit(TableModel table, bool creating)
    {
        var result = new StringBuilder();
        var assignments = new Dictionary<string, string>
        {
            ["update_time"] = "BusinessCalendar.Now", ["update_manager_id"] = "actor.AccountId", ["update_manager_name"] = "actor.AccountName", ["update_manager_real_name"] = "actor.AccountRealName"
        };
        if (creating)
        {
            assignments["insert_time"] = "BusinessCalendar.Now"; assignments["insert_manager_id"] = "actor.AccountId"; assignments["insert_manager_name"] = "actor.AccountName"; assignments["insert_manager_real_name"] = "actor.AccountRealName";
            var project = table.Columns.SingleOrDefault(c => c.Source.ColumnName == "yz_project_id");
            if (project is not null && !LegacyPlatformCommerce.HasContractProjectReference(table.Source))
                assignments["yz_project_id"] = ScopeValue(project, "actor.ProjectId");
        }
        foreach (var column in table.Columns.Where(c => assignments.ContainsKey(c.Source.ColumnName)))
        {
            var expression = assignments[column.Source.ColumnName];
            if (column.Type == "string?" && column.Source.ColumnName.EndsWith("_manager_id", StringComparison.Ordinal)) expression += ".ToString(CultureInfo.InvariantCulture)";
            result.AppendLine($"        entity.{column.Property} = {expression};");
            if (!creating) result.AppendLine($"        submitted.Add({Literal(column.Source.ColumnName)});");
        }
        return result.ToString();
    }
    /// <summary>生成数据库和页面必填校验。</summary>
    private static string RequiredValidation(GenerationModel model, TableModel table, PageModel page, bool updating)
    {
        var result = new StringBuilder();
        // 手写钩子可能绕过 DTO。先规范化再检查物理与页面必填，空白坐标视为清空。
        foreach (var column in table.Columns.Where(column => column.IsPoint && NonRedundantReadCompilation.Physical(model,table,column)))
        {
            var value = $"entity.{column.Property}";
            result.AppendLine($"        {value} = global::Metarill.Core.Contracts.PointFieldValue.ForSave({value},{Literal(RequiredFieldName(column))});");
        }
        foreach (var column in page.Writable)
        {
            // 页面必填只来自原显式可写字段；表单隐式级ID不能重新开放只读字段的必填规则。
            var required=IsPageRequired(model,page,column);
            if(!required&&column.Source.IsDbNotNull!=1)continue;
            // 数据库NOT NULL只拒绝null；原页面必填另拒绝空白文本或空多选。
            var condition=required ? RequiredMissing(model,table,page,column,$"entity.{column.Property}") : $"entity.{column.Property} is null";
            var visibility=required ? RequiredVisibility(model,table,page,column) : null;
            if(visibility is { UsesReceipt:true } or { UsesPropagation:true }||required&&UsesRequiredCrossReceipt(model,table,page,column))
            {
                // 依赖非冗余投影的页面规则延迟到写后，物理 NOT NULL 仍在写前检查。
                if(column.Source.IsDbNotNull!=1)continue;
                condition=$"entity.{column.Property} is null";
            }
            else if(visibility is not null)
            {
                var storedValues=updating&&visibility.PreparedFields.Count>0 ? ", originalRequiredValues, submitted" : "";
                condition=$"{visibility.Name}(entity{storedValues}) && ({condition})";
                if(column.Source.IsDbNotNull==1)condition=$"entity.{column.Property} is null || ({condition})";
            }
            var compatibility = updating ? PlatformColumnTypeCompatibilityCompilation.Exception(model, table, page, column) : "";
            if (compatibility.Length != 0) condition = $"({condition}) && !({compatibility})";
            var fieldName=RequiredFieldName(column);
            result.AppendLine($"        if ({condition}) throw BusinessRuleException.RequiredField({Literal(fieldName)});");
        }
        // 手写规则同样按实际字节长度校验，不能依赖数据库截断或只检查Base64字符。
        foreach(var column in table.Columns.Where(column=>column.Type=="byte[]?"&&NonRedundantReadCompilation.Physical(model,table,column)))
        {
            var maximum=global::Metarill.Core.Contracts.BinaryFieldValue.MaximumLength(column.Source.ColumnLength);
            result.AppendLine($"        global::Metarill.Core.Contracts.BinaryFieldValue.Validate(entity.{column.Property},{(maximum?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"null")});");
        }
        // JSON入口之外，手写钩子及服务端直接调用同样不能把非有限浮点交给数据库。
        foreach(var column in table.Columns.Where(column=>column.Type=="double?"&&NonRedundantReadCompilation.Physical(model,table,column)))
            result.AppendLine($"        if (entity.{column.Property} is {{ }} number{column.Property} && !double.IsFinite(number{column.Property})) throw new ArgumentException({Literal(column.Source.Name+"必须是有效有限浮点数。")});");
        // 手写钩子必须遵守控件合同，原生TIME范围统一交给数据库适配器。
        foreach(var column in table.Columns.Where(column=>column.Type=="TimeSpan?"&&NonRedundantReadCompilation.Physical(model,table,column)))
        {
            if(TimeFieldCompilation.IsClock(column))result.AppendLine($"        if(entity.{column.Property} is {{ }} clock{column.Property} && !global::Metarill.Core.Contracts.ClockTimeValue.IsClock(clock{column.Property}))throw new ArgumentException({Literal(column.Source.Name+"必须是有效日内时刻。")});");
            result.AppendLine($"        if(entity.{column.Property} is {{ }} time{column.Property})session.Provider.ValidateTimeValue(time{column.Property});");
        }
        // 原后台初始化用户名/密码沿用页面物理长度；只校验本次提交值，省略字段不触及旧配置。
        if(table.Source.Id=="1696799308939239425"&&table.Source.TableName=="yz_admin_type"&&page.Source.Id=="1696799309006348290")
            foreach(var column in page.Writable.Where(column=>column.Type=="string?"&&
                (column.Source.Id=="1696799603022864386"&&column.Source.ColumnName=="user_name"||column.Source.Id=="1696799603148693506"&&column.Source.ColumnName=="password")))
                if(int.TryParse(column.Source.ColumnLength,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var limit)&&limit>0)
                    result.AppendLine($"        if ({(updating?$"submitted.Contains({Literal(column.Source.ColumnName)}) && ":"")}entity.{column.Property} is {{ Length: > {limit} }}) throw new ArgumentException({Literal(column.Source.Name+"长度不能超过"+limit+"个字符。")});");
        return result.ToString();
    }
    /// <summary>文本标量保留显式空串和纯空白默认值，旧配置的空白值继续表示缺省。</summary>
    internal static bool HasColumnDefault(ColumnModel column) =>
        !column.IsJsonArray && column.Source.LogicalType.Equals("string", StringComparison.OrdinalIgnoreCase)
            ? column.Source.IsEmptyStringDefault==1||column.Source.DefaultValue.Length!=0
            : !string.IsNullOrWhiteSpace(column.Source.DefaultValue);

    /// <summary>把固定默认值转为安全的类型表达式。</summary>
    internal static string DefaultExpression(ColumnModel column)=>DefaultExpression(column,column.Source.DefaultValue);

    /// <summary>页面初始值和字段默认值共用物理标量转换，保持原请求格式。</summary>
    private static string DefaultExpression(ColumnModel column,string raw)
    {
        if (column.Type == "string?") return Literal(raw);
        // 元数据允许原 0／1 和布尔字面量，省略请求字段时直接写入相应的可空布尔值。
        if (column.Type == "bool?") return raw.Trim() == "null" ? "null" : ReadBooleanConstant(column, raw) ? "true" : "false";
        // 每次创建重新分配默认字节，不能共享可变数组；SQL形式仍只由数据库适配器生成。
        if(column.Type=="byte[]?")return "global::System.Convert.FromBase64String("+Literal(Convert.ToBase64String(global::Metarill.Core.Contracts.BinaryFieldValue.DefaultBytes(raw,column.Source.ColumnLength)!))+")";
        try
        {
            if (column.Type is "long" or "long?" or "int?")
            {
                var text = raw.Trim();
                // 兼容旧的带引号整数默认值，输出前统一为可反序列化的精确数字。
                if (text != "null")
                    raw = ReadIntegerDefault(column, text.StartsWith('"') ? JsonSerializer.Deserialize<string>(text)! : raw);
            }
            if(column.Type=="TimeSpan?")
            {
                var clock=MetadataTemporalLiteral.Time(column.Source,raw);
                return $"{TimeFieldCompilation.Value(column)}.ParseText({Literal(clock)})";
            }
            if(column.Type=="double?")
            {
                if(!Metarill.Core.Contracts.ExactNumericValue.TryDouble(raw,out var floating))throw new InvalidOperationException("浮点默认值必须是有效有限值，不能溢出或下溢为零："+column.Source.ColumnName);
                raw=floating==0?"0":global::Metarill.Core.Contracts.ExactNumericValue.FormatDouble(floating);
            }
            if (column.Type == "decimal?")
            {
                if (!Metarill.Core.Contracts.ExactNumericValue.TryDecimal(raw, out var number))
                    throw new InvalidOperationException("小数默认值必须能被精确表示：" + column.Source.ColumnName);
                raw = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            if (column.Type is "DateTime?")
            {
                // 普通日历默认兼容原空格输入；生成 DTO 所用的 JSON 时间格式必须保留微秒。
                var dateOnly = column.Source.LogicalType.Equals("date", StringComparison.OrdinalIgnoreCase);
                if (global::Metarill.Core.Contracts.CalendarColumnDefault.TryParse(raw, dateOnly, out var calendar))
                    raw = global::Metarill.Core.Contracts.CalendarColumnDefault.Format(calendar, dateOnly);
                raw = Literal(raw);
            }
            using var parsed = JsonDocument.Parse(raw);
            return $"JsonSerializer.Deserialize<{column.Type}>({Literal(raw)}, JsonOptions)";
        }
        catch (JsonException) { throw new InvalidOperationException("字段默认值不能转换为逻辑类型：" + column.Source.ColumnName); }
    }
    /// <summary>范围身份按整数主键规范化；字符串存储不能保留前导零而与父记录校验分离。</summary>
    private static string ScopeValue(ColumnModel column, string value) => column.Type switch
    {
        "string?" => $"long.Parse({value}, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)",
        "long?" or "long" => $"long.Parse({value}, CultureInfo.InvariantCulture)",
        "int?" => $"int.Parse({value}, CultureInfo.InvariantCulture)",
        _ => throw new InvalidOperationException("查询范围字段必须为整型或字符串。")
    };
    /// <summary>列表、导出与能力描述沿用同一个显式排序白名单。</summary>
    private static IEnumerable<ColumnModel> RequestSortColumns(TableModel table, PageModel page) =>
        page.Sortable.Where(column => !ManagerCredentialCompilation.IsCredential(table, column));

    /// <summary>生成兼容原路由的 HTTP 权限边界。</summary>
    private static string Controller(GenerationModel model, TableModel table, PageModel page)
    {
        var suffix = page.Source.Id;
        var result = new StringBuilder(CSharpGenerator.Header).AppendLine("using Microsoft.AspNetCore.Mvc;").AppendLine("using Metarill.Core.Contracts;").AppendLine("using Metarill.Core.Security;")
            .AppendLine(model.Tables.Any(candidate => candidate.Pages.Count != 0) ? $"using {model.Namespace}.Generated.DTOs;" : "").AppendLine($"using {model.Namespace}.Generated.VOs;").AppendLine($"using {model.Namespace}.Generated.Services;")
            .AppendLine($"namespace {model.Namespace}.Generated.Controllers;").AppendLine("[ApiController]")
            .Append(AgentRecordAccessAttribute(model,table,page))
            .Append(BusinessRecordButtons(model,page).Count==0 ? "" : $"[GeneratedPageAccess({Literal(suffix)}, {Literal(table.Source.Id)}, typeof(global::{model.Namespace}.Generated.Entities.{table.Name}), typeof({table.Name}Service), nameof({table.Name}Service.ReadButtonRecord{suffix}Async))]"+Environment.NewLine)
            .AppendLine($"[GeneratedPageOrder({string.Join(", ", RequestSortColumns(table, page).Select(column => Literal(column.JsonName)))})]")
            .AppendLine(PageFiltersAttribute(model, table, page))
            .AppendLine($"[GeneratedPagePagination({(page.Source.PageSize == 0).ToString().ToLowerInvariant()}, {SelectionPageRenderer.Enabled(page).ToString().ToLowerInvariant()})]")
            .AppendLine($"[Route({Literal("api/admin/auto/" + table.Source.TableName + "/" + suffix)})]")
            .AppendLine($"public sealed partial class {page.Name}Controller({table.Name}Service service, IRuntimeAuthorization authorization) : ControllerBase").AppendLine("{")
            .AppendLine("    /// <summary>HTTP 边界先检查页面操作权限，再传递真实身份。</summary>")
            .AppendLine($"    private RuntimeActor Actor(string operation) {{ authorization.RequirePagePermission({Literal(suffix)}, operation); return authorization.RequireActor(); }}")
            .Append(LegacyPageRequestRenderer.Controller(model, table, page))
            .AppendLine("    /// <summary>兼容现有页面明细路由。</summary>").AppendLine("    [HttpGet(\"detail/{id}\")]")
            .AppendLine($"    public async Task<R<{page.Name}Vo>> Detail(long id, [FromQuery] string? parentId, CancellationToken cancellationToken)").AppendLine("    {")
            .Append(LegacyPageRequestRenderer.TextParentFallback(model,table,page))
            .AppendLine($"        var record = await service.Detail{suffix}Async(id, parentId, Actor(\"detail\"), cancellationToken);")
            .AppendLine($"        return record is null ? R<{page.Name}Vo>.Error(\"数据不存在或无权限。\") : R<{page.Name}Vo>.Success(record);").AppendLine("    }")
            .AppendLine("    /// <summary>兼容现有分页响应与分页路由。</summary>").AppendLine("    [HttpPost(\"page\")]")
            .Append(OriginalListStatisticsCompilation.Controller(page,OriginalListStatisticsCompilation.Snapshot(model,table,page),
                NonRedundantSelectionCompilation.ScalarReceiptFields(model,table,page)))
            .AppendLine("    /// <summary>数量接口沿用相同页面范围。</summary>").AppendLine("    [HttpPost(\"count\")]")
            .AppendLine($"    public async Task<R<long>> Count([FromBody] PageRequest request, CancellationToken cancellationToken) => R<long>.Success(await service.Count{suffix}Async(request, Actor(\"count\"), cancellationToken));");
        if (page.Source.IsNew == 1)
            result.AppendLine("    /// <summary>新增仅接受本页生成 DTO。</summary>").AppendLine("    [HttpPost(\"add\")]")
                .Append(LegacyPageRequestRenderer.Mutation(page, "Add", LegacyPageRequestRenderer.TextParentFallback(model,table,page), CreateScopeJsonNames(table, page)));
        if (Metarill.Core.Metadata.PageUpdatePolicy.CanUpdate(page.Source))
            result.AppendLine("    /// <summary>更新保留省略字段与显式 null 的区别。</summary>").AppendLine("    [HttpPost(\"update\")]")
                .Append(LegacyPageRequestRenderer.Mutation(page, "Update", LegacyPageRequestRenderer.TextParentFallback(model,table,page)));
        if (page.Source.IsDelete == 1)
            result.AppendLine("    /// <summary>兼容原 DELETE 请求体及逻辑删除流程。</summary>").AppendLine("    [HttpDelete]")
                .Append(LegacyPageRequestRenderer.Mutation(page, "Delete", LegacyPageRequestRenderer.TextParentFallback(model,table,page)));
        if (page.Source.IsCopy == 1)
            result.AppendLine("    /// <summary>兼容 V8 POST 复制路由，并单独检查复制权限。</summary>").AppendLine("    [HttpPost(\"copy/{id}\")]")
                .AppendLine($"    public async Task<R<{page.Name}Vo>> Copy(long id, [FromQuery] string? parentId, CancellationToken cancellationToken)").AppendLine("    {")
                .AppendLine("        var actor = Actor(\"copy\");")
                .Append(LegacyPageRequestRenderer.TextParentFallback(model,table,page))
                .AppendLine(LegacyPageRequestRenderer.WriteReply(page.Name + "Vo", $"service.Copy{suffix}Async(id, parentId, actor, cancellationToken)"))
                .AppendLine("    }");
        result.Append(SelectionPageRenderer.Controller(model,table,page));
        result.Append(CascadeTreeReadRenderer.Controller(model,table,page));
        result.Append(FixedRoleCheckboxRenderer.Controller(model,table,page)); result.Append(DatabaseCheckboxRenderer.Controller(model,table,page));
        AppendCandidateActions(result, model, table, page);
        result.Append(TrustedSecurityProjectOptionsRenderer.Controller(model,table,page));
        result.Append(ImportRenderer.Controller(page)); result.Append(ExportRenderer.Controller(model, page));
        return result.AppendLine("}").ToString();
    }
    /// <summary>普通页和功能表均从同一份已发布候选描述生成 HTTP 入口。</summary>
    private static void AppendCandidateActions(StringBuilder result, GenerationModel model, TableModel table, PageModel page)
    {
        foreach (var catalog in FixedOptionCatalogCompilation.ForPage(model, page))
            result.AppendLine("    /// <summary>原下拉只读取固定C#模板目录，表单上下文不参与授权或查询。</summary>")
                .AppendLine($"    [HttpPost({Literal(catalog.Endpoint)})] [RequestSizeLimit(16384)]")
                .AppendLine($"    public R<IReadOnlyList<Metarill.Core.Metadata.TemplateVersionOption>> {catalog.Endpoint}([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] System.Text.Json.JsonElement? request) {{ Actor(\"list\"); if (Request.Query.Count != 0) throw new ArgumentException(\"版本候选不接受query参数。\"); return R<IReadOnlyList<Metarill.Core.Metadata.TemplateVersionOption>>.Success(Metarill.Core.Metadata.TemplateVersionCatalog.ReadOptions(request)); }}");
        foreach (var relation in RelationCompilation.ForPage(model, page))
        {
            var managerAdminOption = IsTrustedManagerAdminOption(model, table, page, relation);
            var directoryFilter = CustomPageMenuDisplayRenderer.UsesDirectoryFilter(table, page, relation);
            var optionDetail = relation.OptionDetail is null ? "" : ", request.IncludeOptionDetail";
            var targetGate = managerAdminOption ? "" : $"authorization.RequirePagePermission({Literal(relation.TargetPage.Source.Id)}, \"list\"); ";
            result.AppendLine(managerAdminOption ? "    /// <summary>原账号页可读取本项目的后台候选，不授予后台配置页权限。</summary>" : "    /// <summary>关系选项同时验证来源页和目标页读取权限。</summary>")
                .AppendLine($"    [HttpPost({Literal(relation.Endpoint)})]" + (directoryFilter || relation.LegacyEndpoint == relation.Endpoint ? "" : $" [HttpPost({Literal(relation.LegacyEndpoint)})]"))
                .AppendLine($"    public async Task<R<IReadOnlyList<GeneratedOption>>> {relation.Endpoint}([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RelationOptionsLegacyRequest? request, CancellationToken cancellationToken) {{ var actor = Actor(\"list\"); {targetGate}request ??= new(); var selected = request.ToSelectedRequest(); return R<IReadOnlyList<GeneratedOption>>.Success(selected is null ? await service.Options{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request.ToPageRequest(), actor, cancellationToken, request.TargetParentId{optionDetail}) : await service.OptionsSelected{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(selected, actor, cancellationToken{optionDetail})); }}")
                .AppendLine(managerAdminOption ? "    /// <summary>后台候选按本项目范围、关键词和固定顺序分页。</summary>" : "    /// <summary>关系关键词分页始终采用已编译目标、固定排序和双方页面权限。</summary>")
                .AppendLine($"    [HttpPost({Literal(relation.Endpoint + "/page")})]" + (relation.LegacyEndpoint == relation.Endpoint ? "" : $" [HttpPost({Literal(relation.LegacyEndpoint + "/page")})]"))
                .AppendLine($"    public async Task<R<PageResult<GeneratedOption>>> {relation.Endpoint}Page([FromBody] RelationOptionsPageRequest request, CancellationToken cancellationToken) {{ var actor = Actor(\"list\"); {targetGate}return R<PageResult<GeneratedOption>>.Success(await service.OptionsPage{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request, actor, cancellationToken)); }}")
                .AppendLine("    /// <summary>已选项回读复用候选完整范围，任何非法项整体拒绝。</summary>")
                .AppendLine($"    [HttpPost({Literal(relation.Endpoint + "/selected")})]" + (relation.LegacyEndpoint == relation.Endpoint ? "" : $" [HttpPost({Literal(relation.LegacyEndpoint + "/selected")})]"))
                .AppendLine($"    public async Task<R<IReadOnlyList<GeneratedOption>>> {relation.Endpoint}Selected([FromBody] RelationOptionsSelectedRequest request, CancellationToken cancellationToken) {{ var actor = Actor(\"list\"); {targetGate}return R<IReadOnlyList<GeneratedOption>>.Success(await service.OptionsSelected{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request, actor, cancellationToken)); }}");
            if (directoryFilter)
            {
                var suffix = page.Source.Id + "_" + relation.SourceColumn.Source.Id;
                var filterEndpoint = CustomPageMenuDisplayRenderer.DirectoryFilterEndpoint(relation);
                result.AppendLine("    /// <summary>原列表旧数组按项目查询顶层目录，原详情的表单请求仍走同后台范围。</summary>")
                    .AppendLine($"    [HttpPost({Literal(relation.LegacyEndpoint)})]")
                    .AppendLine($$"""
    public async Task<R<IReadOnlyList<GeneratedOption>>> {{relation.LegacyEndpoint}}([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RelationOptionsLegacyRequest? request, CancellationToken cancellationToken)
    {
        if (request?.FormParameters is not null) return await {{relation.Endpoint}}(request, cancellationToken);
        var actor = Actor("list");
        {{targetGate.TrimEnd()}}
        request ??= new();
        var selected = request.ToSelectedRequest();
        return R<IReadOnlyList<GeneratedOption>>.Success(selected is null
            ? await service.Options{{suffix}}Async(request.ToPageRequest(), actor, cancellationToken, request.TargetParentId, request.IncludeOptionDetail, directoryFilter: true)
            : await service.OptionsSelected{{suffix}}Async(selected, actor, cancellationToken, request.IncludeOptionDetail, directoryFilter: true));
    }
""")
                    .AppendLine("    /// <summary>原一级菜单列表跨后台筛选，仅返回本项目活动顶层目录。</summary>")
                    .AppendLine($"    [HttpPost({Literal(filterEndpoint + "/page")})]")
                    .AppendLine($$"""    public async Task<R<PageResult<GeneratedOption>>> {{filterEndpoint}}Page([FromBody] RelationOptionsPageRequest request, CancellationToken cancellationToken) { var actor = Actor("list"); {{targetGate}}return R<PageResult<GeneratedOption>>.Success(await service.OptionsPage{{suffix}}Async(request, actor, cancellationToken, directoryFilter: true)); }""")
                    .AppendLine($"    [HttpPost({Literal(filterEndpoint + "/selected")})]")
                    .AppendLine($$"""    public async Task<R<IReadOnlyList<GeneratedOption>>> {{filterEndpoint}}Selected([FromBody] RelationOptionsSelectedRequest request, CancellationToken cancellationToken) { var actor = Actor("list"); {{targetGate}}return R<IReadOnlyList<GeneratedOption>>.Success(await service.OptionsSelected{{suffix}}Async(request, actor, cancellationToken, directoryFilter: true)); }""");
            }
        }
    }

    /// <summary>可信管理包的账号后台下拉属于账号页，只投影本项目的后台标识与名称。其它关系仍检查双方页面。</summary>
    private static bool IsTrustedManagerAdminOption(GenerationModel model, TableModel table, PageModel page, RelationModel relation) =>
        page.Source.Id == "6031906822946816" && table.Source.Id == "6031906809708544"
        && relation.SourceColumn.Source is { Id: "1679698329655750657", ColumnName: "yz_admin_type_id" }
        && relation.Target.Source is { Id: "1696799308939239425", TableName: "yz_admin_type" }
        && relation.TargetPage.Source.Id == "1696799309006348290" && relation.NameColumn.Source.ColumnName == "name"
        && relation.SourceParents.Count == 0 && relation.TargetParents.Count == 0 && relation.ParentBinding?.Declared != true
        && TrustedSecurityServiceCompilation.Applies(model, table);

    /// <summary>数组、分页和已选回读共用目标、真实父记录和固定范围，不生成通用查询网关。</summary>
    private static string Relations(GenerationModel model, PageModel page)
    {
        var visibleRelations = RelationCompilation.ForPage(model, page);
        var result = new StringBuilder();
        var owner = model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId);
        var relations = owner.Source.IsFunctionTable == 1 ? visibleRelations.ToArray() : RelationCompilation.ForPage(model, page, forExcel: true)
            .Concat(RelationCompilation.ForPage(model, page, true, forExcel: true)).DistinctBy(relation => relation.SourceColumn.Source.Id).ToArray();
        if (relations.Length == 0) return "";
        // 来源父验证单独复用，使空导出也不会跳过真实父记录校验。
        var sourceParents = relations[0].SourceParents;
        var textSourceParent=CrossTableReadCompilation.TextSourceParent(model,owner,page) is not null;
        result.AppendLine("    /// <summary>候选及导出共同核对来源父真实归属，空结果也不能绕过父范围。</summary>")
            .AppendLine($"    private async Task ValidateOptionsSourceParents{page.Source.Id}Async(string? parentId, RuntimeActor actor, CancellationToken cancellationToken)")
            .AppendLine("    {").AppendLine("        ValidateActor(actor);");
        if (sourceParents.Count > 0&&!textSourceParent) AppendNumericSourceParent();
        for (var index = 0; index < sourceParents.Count; index++) Parent(sourceParents[index], "sourceParentKey", "sourceParent" + index,sourceContext:true);
        if (sourceParents.Count == 0) result.AppendLine("        await Task.CompletedTask;");
        result.AppendLine("    }");
        void AppendNumericSourceParent()=>result.AppendLine("        if (!long.TryParse(parentId, NumberStyles.None, CultureInfo.InvariantCulture, out var sourceParentKey) || sourceParentKey <= 0) throw new ArgumentException(\"关联来源页要求有效 parentId。\");");
        /// <summary>候选按固定父定义无锁验证；常量关系写入使用同事务当前读锁。</summary>
        void Parent(TableModel parent, string key, string variable, bool current = false,bool sourceContext=false, ColumnModel? businessKey=null)
        {
            var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
            if(sourceContext)
            {
                var trees=page.Scopes.Where(scope=>scope.Source=="parent")
                    .Select(scope=>CascadeTreeReadCompilation.SourceParent(model,owner,page,scope.Column))
                    .OfType<CascadeTreeReadModel>().Where(tree=>tree.Target==parent).ToArray();
                if(trees.Length>0)
                {
                    foreach(var tree in trees)result.Append(SelfTreeParentCheck(page,tree,current?"locking":"false"));
                    return;
                }
                result.Append(SharedRedundantParentCompilation.RequireListParent(model,owner,page,current?"locking":"false",parent));
                var paths=page.Scopes.Where(scope=>scope.Source=="parent")
                    .Select(scope=>NonRedundantCrossParentCompilation.Find(model,owner,page,scope.Column))
                    .Where(path=>path is {} bound&&bound.Read.Levels[bound.Index].Target.Source.Id==parent.Source.Id)
                    .Select(path=>path!.Value).DistinctBy(path=>(path.Read.Source.Source.Id,path.Index)).ToArray();
                // 同一父 ID 在不同路径上可有不同发布条件，必须全部成立。
                foreach(var path in paths)
                    result.AppendLine($"        await CrossReader{page.Source.Id}_{path.Read.Source.Source.Id}(actor,{(current?"locking":"false")},false){NonRedundantCrossParentCompilation.PathSuffix(path.Read,path.Index,$"LogicalParentId{page.Source.Id}(parentId)")};");
                if (paths.Length > 0)
                {
                    var readLock = current ? "locking" : "false";
                    foreach (var physical in SharedGlobalParentCompilation.PhysicalPaths(model, owner, page, parent))
                    {
                        // 只有同一条路径的同一层位可以复用前面的校验，独立角色仍检查完整祖先。
                        var checkedPath = paths.Any(path => path.Read.Source.Source.Id == physical.Read.Source.Source.Id &&
                            path.Index == physical.Index);
                        result.Append(checkedPath
                            ? SharedGlobalParentCompilation.ControlCall(physical, page, "parentId", readLock)
                            : SharedGlobalParentCompilation.Call(physical, page, "parentId", readLock));
                    }
                    return;
                }
            }
            // 文本级联使用实际发布的业务列，通用全局物理父检查只接受整数主键。
            if(sourceContext&&!textSourceParent&&parent.IsGlobal&&MultiGlobalParentCompilation.PhysicalScopeTarget(model,owner,page) is {} physicalSource)
            {
                result.AppendLine(MultiGlobalParentCompilation.Check("PageMultiGlobalParent"+page.Source.Id,key,current?"locking":"false",
                    MultiGlobalParentCompilation.HasExactListParent(model,physicalSource)));
                return;
            }
            var globalParents=sourceContext?SharedGlobalParentCompilation.ForTable(model,owner,page,parent):[];if(globalParents.Count>0){foreach(var globalParent in globalParents)result.Append(SharedGlobalParentCompilation.Call(globalParent,page,"parentId",current?"locking":"false"));return;}
            var redundantParents=sourceContext?SharedRedundantParentCompilation.ForTable(model,owner,page,parent):[];if(redundantParents.Count>0){foreach(var redundantParent in redundantParents)result.Append(SharedRedundantParentCompilation.Call(redundantParent,page,current?"locking":"false"));return;}
            var directGlobalParents=sourceContext?GlobalCachedParentCompilation.ForTable(model,owner,page,parent):[];if(directGlobalParents.Count>0){foreach(var direct in directGlobalParents)result.Append(GlobalCachedParentCompilation.Call(direct,page,"parentId",current?"locking":"false"));return;}
            if(sourceContext&&textSourceParent)
                throw new InvalidOperationException("关联来源缺少匹配文本父业务键的固定路径。");
            var project = parent.Columns.Single(column => column.Source.ColumnName == "yz_project_id");
            var ownerScope = $"entity.{project.Property} == {ScopeValue(project, "actor.ProjectId")}";
            if (businessKey is { Type: "string?" })
            {
                // 文本业务键保留字节，认证项目和软删除范围仍直接约束父记录。
                result.AppendLine($"        var {variable} = session.Select<{parent.EntityType}>().Where(entity => {ownerScope});")
                    .AppendLine($"        {variable} = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent({variable},session,{Literal(businessKey.Source.ColumnName)},{key},businessKey:true);");
            }
            else
                result.AppendLine($"        var {variable} = session.Select<{parent.EntityType}>().Where(entity => entity.{businessKey?.Property ?? "Id"} == {key} && {ownerScope});");
            if (parent.Columns.Any(column => column.Source.ColumnName == "delete_no")) result.AppendLine($"        {variable} = {variable}.Where(entity => entity.DeleteNo == null);");
            if (current)
                result.AppendLine($"        if (locking) {{ if ((await {variable}.ForUpdate().Limit(1).ToListAsync(entity => new {{ entity.Id }}, cancellationToken)).Count != 1) throw new InvalidOperationException(\"关联父记录不存在、已删除或不属于当前项目。\"); }}")
                    .AppendLine($"        else if (!await {variable}.AnyAsync(cancellationToken)) throw new InvalidOperationException(\"关联父记录不存在、已删除或不属于当前项目。\");");
            else
                result.AppendLine($"        if (!await {variable}.AnyAsync(cancellationToken)) throw new InvalidOperationException(\"关联父记录不存在、已删除或不属于当前项目。\");");
        }
        foreach (var binding in relations)
        {
            var visible = visibleRelations.SingleOrDefault(candidate => candidate.SourceColumn.Source.Id == binding.SourceColumn.Source.Id);
            // 写入和工作簿保留已编译的原范围，只有公开候选增加详情辅助投影。
            var relation = visible?.OptionDetail is { } detail ? binding with { OptionDetail = detail } : binding;
            var suffix = page.Source.Id + "_" + relation.SourceColumn.Source.Id;
            var functionStoredParent=relation.FunctionForm&&relation.FixedParent?.StoredCrossInt32Key is not null;
            var accountParents=SharedRedundantParentCompilation.AccountPlans(model,relation.Target,relation.TargetPage,
                includeInt32Paths:functionStoredParent);
            if(functionStoredParent&&accountParents.Count==0)
                throw new InvalidOperationException("功能表下拉缺少已发布的冗余 INT 父路径。");
            var fixedGlobalParent=relation.FixedParent is {Global:true,StoredCrossInt32Key:null} globalParent?globalParent:null;
            var targetParentPlan="OptionsGlobalParent"+suffix;
            if(fixedGlobalParent is not null)
                result.Append(MultiGlobalParentCompilation.Declaration(model,relation,targetParentPlan));
            string? logicalPlan=null;
            if(DerivedRelationNamesCompilation.UsesLogicalPage(relation))
            {
                if(DerivedRelationNamesCompilation.UsesFixedRead(model,relation))
                    logicalPlan=$"DerivedOptionsPlan{suffix}.BindAccount(actor)";
                else
                {
                    var crossDisplay=DerivedRelationNamesCompilation.CrossDisplayName(relation);
                    _=DerivedRelationNamesCompilation.CompileLogicalPage(model,relation.Target,relation.TargetPage,["id"],[],relation.Conditions,crossDisplay:crossDisplay);
                    var planStart=DerivedRelationNamesCompilation.LogicalPagePlanStart(model,relation.Target,relation.TargetPage,relation.Conditions,crossDisplay:crossDisplay);
                    result.AppendLine($"    private static readonly Metarill.Data.Queries.NonRedundantReadPlan OptionsMembership{suffix}=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.{planStart},new string[]{{\"id\"}}, Array.Empty<string>());");
                    logicalPlan=$"OptionsMembership{suffix}.BindAccount(actor)";
                }
            }
            var ormExcelExact = relation.ExcelTargetExact && !DerivedRelationNamesCompilation.UsesFixedRead(model,relation);
            var fixedWriteExact = !relation.FunctionForm && DerivedRelationNamesCompilation.UsesFixedRead(model,relation) &&
                ExactDataManageCompilation.Declared(relation.TargetPage) &&
                (logicalPlan is not null || DerivedRelationNamesCompilation.UsesExactSingle(relation));
            var lockScope=fixedWriteExact||textSourceParent||relation.SharedSelfTreeParent is not null||relation.ScopedStoredSingle||relation.StoredNameWrite||relation.FixedGlobalSelection||relation.CompoundProjectSource||relation.CompoundProjectTarget||
                relation.CanonicalProjectParent||relation.LogicalSourceParent||
                relation.Conditions is not null||logicalPlan is not null||
                relation.Target.Source.IsRongyu==0&&FixedPageConditionCompilation.HasAccountVariables(relation.TargetPage);
            var directoryFilter = visible is not null && CustomPageMenuDisplayRenderer.UsesDirectoryFilter(owner, page, relation);
            var directorySignature = directoryFilter ? ", bool directoryFilter = false" : "";
            var optionArguments = directoryFilter
                ? $", formValues: directoryFilter ? null : {RelationConditionsCompilation.ReadExpression(page, relation, suffix)}, directoryFilter: directoryFilter"
                : RelationConditionsCompilation.ReadArgument(page,relation,suffix);
            result.Append(RelationConditionsCompilation.Declaration(relation, suffix)).Append(RelationConditionsCompilation.Reader(page,relation,suffix));
            result.Append(FixedPageConditionCompilation.Declaration(relation.TargetPage,"OptionsPageCondition"+suffix))
                .Append(SharedRedundantParentCompilation.AccountDeclaration(model,relation.Target,relation.TargetPage,"OptionsAccountParentScope"+suffix,
                    includeInt32Paths:functionStoredParent));
            result.AppendLine("    /// <summary>真实父记录校验为只读，不在候选查询中获取写锁。</summary>")
                .AppendLine($"    private async Task<ISelect<{relation.Target.EntityType}>> OptionsScope{suffix}Async(string? parentId, string? targetParentId, RuntimeActor actor, CancellationToken cancellationToken, bool locking = false, bool requireSourceList = true{RelationConditionsCompilation.Signature(relation)}{(ormExcelExact ? ", bool excelScope = false" : "")}{directorySignature})")
                .AppendLine("    {");
            if (IsTrustedManagerAdminOption(model, model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId), page, relation))
                result.AppendLine("        // 候选服务直接调用也必须使用真实账号页权限；写入校验仍走既有协调器。")
                    .AppendLine("        if (relationAuthorization is null || relationAuthorization.RequireActor() != actor) throw new UnauthorizedAccessException(\"后台候选要求真实当前身份。\");")
                    .AppendLine($"        if (requireSourceList) relationAuthorization.RequirePagePermission({Literal(page.Source.Id)}, \"list\");");
            if (relation.ParentBinding?.Declared == true)
            {
                if (relation.ParentBinding.Binding is null) result.AppendLine($"        RejectBound{page.Source.Id}({Literal(relation.ParentBinding.Reason!)});");
                else result.AppendLine($"        targetParentId = (await ResolveBound{suffix}Async(parentId, targetParentId, actor, locking, requireSourceList, cancellationToken)).ToString(CultureInfo.InvariantCulture);");
            }
            else if (lockScope && relation.SourceParents.Count > 0)
            {
                // 常量关系的写入必须读取真实父当前值；普通候选仍复用无锁验证，不改变旧项目产物。
                result.AppendLine($"        if (!locking) await ValidateOptionsSourceParents{page.Source.Id}Async(parentId, actor, cancellationToken);")
                    .AppendLine("        else").AppendLine("        {").AppendLine("        ValidateActor(actor);");
                if(!textSourceParent)AppendNumericSourceParent();
                for (var index = 0; index < relation.SourceParents.Count; index++) Parent(relation.SourceParents[index], "sourceParentKey", "sourceParent" + index, true,true);
                result.AppendLine("        }");
            }
            else result.AppendLine($"        await ValidateOptionsSourceParents{page.Source.Id}Async(parentId, actor, cancellationToken);");
            var sameParent = ControlRenderer.RelationContext(page,relation,false).SameParent;
            var targetParentScopes=relation.TargetPage.Scopes.Concat(relation.Scopes).Where(scope=>scope.Source=="parent"&&
                relation.FixedParent?.HasTarget(scope.Column.Source.Id,logicalOnly:true)!=true)
                .DistinctBy(scope=>scope.Column.Source.Id).ToArray();
            // 目标复合父键本身就要求规范 ID，独立表单和仅单列的来源也使用相同的比较。
            var canonicalParent=relation.CompoundProjectSource||relation.CompoundProjectTarget||relation.CanonicalProjectParent||
                relation.CanonicalFunctionParent||relation.ControlParentPageId is not null||relation.FunctionParentBusinessKey is {Type:"int?" or "long?"}||
                relation.ScopedStoredSingle&&!relation.Target.IsGlobal&&targetParentScopes.Length>1||
                relation.FixedGlobalSelection&&targetParentScopes.Any(scope=>scope.Column.Type=="string?");
            if(relation.SharedTextParent is not null||relation.SharedSelfTreeParent is not null||relation.SharedInt32CrossParent)
            {
                // 来源已经验证完整路径。目标复用同一节点键，显式参数只能确认该键。
                var conflict=relation.SharedInt32CrossParent?"关联目标父必须与来源跨表 INT 业务键一致。":
                    relation.SharedSelfTreeParent is null?"关联目标父必须与来源文本业务键一致。":"关联目标父必须与来源自树业务键一致。";
                result.AppendLine($"        if(targetParentId is not null&&!string.Equals(targetParentId,parentId,StringComparison.Ordinal))throw new ArgumentException({Literal(conflict)});")
                    .AppendLine("        targetParentId=parentId;");
            }
            else if (relation.TargetParents.Count > 0)
            {
                if (relation.LogicalSourceParent||sameParent&&
                    (canonicalParent||relation.FixedGlobalSelection||relation.FixedParent is {AdditionalTargets.Count:>0}||
                        !relation.Target.IsGlobal&&fixedGlobalParent is not null))
                {
                    var conflict=relation.LogicalSourceParent?"关联目标父必须与来源页的逻辑父一致。":"关联目标父必须与来源页的父记录一致。";
                    result.AppendLine($"        if(targetParentId is not null&&targetParentId!=parentId)throw new ArgumentException({Literal(conflict)});");
                }
                if (sameParent) result.AppendLine("        targetParentId ??= parentId; // 元数据证明同父时兼容原 parentId。");
                if (relation.UsesFunctionTextParent)
                    result.AppendLine("        if (global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(targetParentId)) throw new ArgumentException(\"关联目标范围要求非空文本业务键。\");");
                else
                {
                    // 同一个窄键同时用于父记录校验和候选，溢出在访问数据库前拒绝。
                    var targetParentType = relation.UsesFunctionInt32Parent ? "int" : "long";
                    result.AppendLine($"        if (!{targetParentType}.TryParse(targetParentId, NumberStyles.None, CultureInfo.InvariantCulture, out var targetParentKey) || targetParentKey <= 0) throw new ArgumentException({Literal("关联目标范围要求有效 targetParentId，请使用 " + relation.Endpoint + "/page 分页合同。")});");
                    if(canonicalParent)
                        result.AppendLine("        if(targetParentId!=targetParentKey.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"关联目标范围要求规范正整数 targetParentId。\");");
                }
                if (relation.ParentBinding?.Binding is null)
                {
                    if(accountParents.Count>0)
                    {
                        result.AppendLine("        if (targetParentId!=targetParentKey.ToString(CultureInfo.InvariantCulture)) throw new ArgumentException(\"关联目标范围要求规范正整数 targetParentId。\");")
                            .AppendLine($"        await global::Metarill.Data.Queries.RedundantSharedParentScopeSql.RequireParentAsync(session,OptionsAccountParentScope{suffix},targetParentKey,actor,locking,cancellationToken);");
                    }
                    for(var index=0;index<relation.TargetParents.Count;index++)
                    {
                        var parent=relation.TargetParents[index];
                        if(fixedGlobalParent?.Parent.Id==parent.Source.Id)
                        {
                            if (relation.FunctionParentBusinessKey is {} businessKey)
                                result.AppendLine(MultiGlobalParentCompilation.CheckBusinessKey(targetParentPlan,businessKey,
                                    relation.UsesFunctionTextParent?"targetParentId!":"targetParentKey","locking",
                                    valueIsInt32: relation.UsesFunctionInt32Parent));
                            else
                                result.AppendLine("        if (targetParentId!=targetParentKey.ToString(CultureInfo.InvariantCulture)) throw new ArgumentException(\"关联目标范围要求规范正整数 targetParentId。\");")
                                    .AppendLine(MultiGlobalParentCompilation.Check(targetParentPlan,"targetParentKey","locking"));
                        }
                        else if(!accountParents.Any(path=>path.Levels[^1].TableId==parent.Source.Id))
                            Parent(parent,relation.UsesFunctionTextParent?"targetParentId!":"targetParentKey",
                                "targetParent"+index,lockScope,businessKey:relation.FunctionParentBusinessKey);
                    }
                }
            }
            else result.AppendLine("        if (targetParentId is not null) throw new ArgumentException(\"当前关联不使用 targetParentId。\");");
            if (relation.SourceParents.Count == 0 && relation.TargetParents.Count == 0) result.AppendLine("        await Task.CompletedTask;");
            result.AppendLine($"        var query = session.Select<{relation.Target.EntityType}>();");
            if (relation.Target.Columns.Any(c => c.Source.ColumnName == "delete_no")) result.AppendLine("        query = query.Where(entity => entity.DeleteNo == null);");
            var project = relation.Target.Columns.SingleOrDefault(c => c.Source.ColumnName == "yz_project_id");
            if (project is not null && (!relation.Target.IsGlobal || relation.TargetPage.Scopes.Concat(relation.Scopes).Any(scope => scope.Source == "project"))) result.AppendLine($"        query = query.Where(entity => entity.{project.Property} == {ScopeValue(project, "actor.ProjectId")});");
            foreach (var (column, _) in targetParentScopes)
            {
                // 与名称联接使用同一种规范十进制比较，字符串父键不能因数据库排序规则而跨范围。
                if(relation.SharedTextParent==column||relation.UsesStoredTextParent(column)||relation.UsesSharedTreeStringParent(column))
                    result.AppendLine($"        query = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,{Literal(column.Source.ColumnName)},targetParentId!{(relation.SharedSelfTreeParent is null or {TextKey:true}?",businessKey:true":"")});");
                else if(canonicalParent&&column.Type=="string?")
                    result.AppendLine($"        query = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,{Literal(column.Source.ColumnName)},targetParentId!);");
                else
                    result.AppendLine($"        query = query.Where(entity => entity.{column.Property} == {ScopeValue(column, "targetParentId!")});");
            }
            // 固定候选包含已发布逻辑父层位，附加搜索继续复用同一相关查询。
            if((relation.Target.IsGlobal||DerivedRelationNamesCompilation.EmbedsParentScope(relation))&&logicalPlan is not null)
            {
                if(relation.Conditions?.HasLogicalFields!=true)
                {
                    var bindsParent=relation.FixedParent is not null;
                    result.AppendLine($"        query=NonRedundantCrossTableScopeSql.ApplyCandidate(query,session,{logicalPlan},\"options_page_{suffix}\",actor.ProjectId,locking{(bindsParent?",targetParentId":"")});");
                }
            }
            else result.Append(FixedPageConditionCompilation.Apply(relation.TargetPage,"OptionsPageCondition"+suffix,"options_page_"+suffix,logicalPlan,"locking"));
            result.Append(SharedRedundantParentCompilation.ApplyAccountScope(model,relation.Target,relation.TargetPage,"OptionsAccountParentScope"+suffix,"r1_options","locking"));
            if (directoryFilter)
                result.AppendLine("        // 列表独立于详情后台；项目、活动状态及页面权限仍由公共范围限制。")
                    .AppendLine("        if (directoryFilter) query = query.Where(entity => entity.Kind == \"DIRECTORY\" && entity.ParentMenuId == null);")
                    .AppendLine("        else")
                    .AppendLine("        {");
            var fixedConditions = RelationConditionsCompilation.Apply(relation,suffix,logicalPlan);
            if (directoryFilter)
            {
                foreach (var line in fixedConditions.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    result.Append("    ").AppendLine(line);
                result.AppendLine("        }");
            }
            else result.Append(fixedConditions);
            if (ormExcelExact || fixedWriteExact)
            {
                // 写前复核使用目标页固定权限计划，避免钩子更改关联后只检查固定条件。
                var targetPlan = $"global::{model.Namespace}.Generated.Services.{relation.Target.Name}Service.ExactReadPlan{relation.TargetPage.Source.Id}";
                var exact = ExactDataManageCompilation.Query(model, relation.Target, relation.TargetPage,
                    operation: Literal("list"), prefix: "targetExact", locking: "locking", planReference: targetPlan);
                result.AppendLine($"        if ({(fixedWriteExact ? "locking" : "excelScope")})").AppendLine("        {");
                foreach (var line in exact.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    result.Append("    ").AppendLine(line);
                result.AppendLine("        }");
            }
            if (relation.ParentBinding?.Binding?.SourceParent.Source.Id == "2076977530983813120")
            {
                foreach (var flag in relation.Target.Columns.Where(column => column.Source.ColumnName is "is_virtual_column" or "is_join_column"))
                    result.AppendLine($"        query = query.Where(entity => entity.{flag.Property} == null || entity.{flag.Property} != {(flag.Type == "bool?" ? "true" : "1")});");
                var kind = relation.Target.Columns.Single(column => column.Source.ColumnName == "control_kind");
                result.AppendLine($"        query = query.Where(entity => entity.{kind.Property} == null || entity.{kind.Property} != \"Title\" && entity.{kind.Property} != \"Tab\");");
            }
            if (relation.ParentBinding?.Binding is not null)
                result.AppendLine("        // 读取以同句相关范围防换表；写入已持有源父和归属当前读锁，不混入旧一致性快照。")
                    .AppendLine($"        if (!locking) query = ApplyBoundScope{suffix}(query, long.Parse(parentId!, NumberStyles.None, CultureInfo.InvariantCulture), actor);");
            if(DerivedRelationNamesCompilation.UsesFixedRead(model,relation)||relation.IndependentOrder.Count>0)
            {
                result.AppendLine("        return query;").AppendLine("    }");
                result.Append(DerivedRelationNamesRenderer.Service(model,owner,page,relation,visible is not null));continue;
            }
            var optionOrder = relation.OptionsOrder is {} ordering
                ? string.Concat(ordering.Select(item => $".{(item.Descending ? "OrderByDescending" : "OrderBy")}(entity => entity.{item.Column.Property})"))
                : $".OrderBy(entity => entity.{relation.NameColumn.Property}).OrderBy(entity => entity.Id)";
            result.AppendLine("        return query;").AppendLine("    }");
            // 隐藏字段只生成最终值校验所需的私有范围，不新增公开候选方法或Controller路由。
            if (visible is null) continue;
            var detailSignature = relation.OptionDetail is null ? "" : ", bool includeOptionDetail = false";
            if (relation.OptionDetail?.MenuAdminName == true)
                result.Append(CustomPageMenuDisplayRenderer.OptionAdminNames(page, suffix));
            var filterGuard = directoryFilter
                ? "        if (directoryFilter && request.FormParameters is not null) throw new ArgumentException(\"原一级菜单筛选不接受详情表单。\");\n"
                : "";
            var limitError = "关联候选超过 5000 条，请使用 " + relation.Endpoint + "/page 分页查询。";
            result.AppendLine("    /// <summary>旧数组端点最多 5000 项，超限明确要求使用分页，不返回截断结果。</summary>")
                .AppendLine($"    public async Task<IReadOnlyList<GeneratedOption>> Options{suffix}Async(PageRequest request, RuntimeActor actor, CancellationToken cancellationToken, string? targetParentId = null{detailSignature}{directorySignature})")
                .AppendLine("    {").AppendLine("        ArgumentNullException.ThrowIfNull(request);")
                .Append(filterGuard)
                .AppendLine($"        var query = await OptionsScope{suffix}Async(request.ParentId, targetParentId, actor, cancellationToken{optionArguments});")
                .Append(RenderListOptionDetail(relation, suffix, "includeOptionDetail", $"query{optionOrder}.Limit(5001)",
                    $"if (rows.Count > 5000) throw new InvalidOperationException({Literal(limitError)});", "return options;"))
                .AppendLine($"        var entities = await query{optionOrder}.Limit(5001).ToListAsync(entity => new {{ entity.Id, Name = entity.{relation.NameColumn.Property} }}, cancellationToken);")
                .AppendLine($"        if (entities.Count > 5000) throw new InvalidOperationException({Literal("关联候选超过 5000 条，请使用 " + relation.Endpoint + "/page 分页查询。")});")
                .AppendLine($"        return entities.Select(entity => new GeneratedOption(entity.Id, entity.Name, entity.Id, entity.Name)).ToArray();")
                .AppendLine("    }")
                .AppendLine("    /// <summary>关键词参数化，分页和数量基于同一范围；固定声明排序追加主键，其余沿用名称和ID。</summary>")
                .AppendLine($"    public async Task<PageResult<GeneratedOption>> OptionsPage{suffix}Async(RelationOptionsPageRequest request, RuntimeActor actor, CancellationToken cancellationToken{directorySignature})")
                .AppendLine("    {").AppendLine("        ArgumentNullException.ThrowIfNull(request); request.Validate();")
                .Append(filterGuard)
                .AppendLine($"        var query = await OptionsScope{suffix}Async(request.ParentId, request.TargetParentId, actor, cancellationToken{optionArguments});")
                .AppendLine("        if (!string.IsNullOrEmpty(request.Keyword))").AppendLine("        {").AppendLine("            var keyword = request.Keyword;")
                .AppendLine($"            query = query.Where(entity => entity.{relation.NameColumn.Property} != null && entity.{relation.NameColumn.Property}.Contains(keyword));")
                .AppendLine("        }").AppendLine("        var total = await query.CountAsync(cancellationToken);")
                .Append(RenderListOptionDetail(relation, suffix, "request.IncludeOptionDetail", $"query{optionOrder}.Page(request.PageNo, request.PageSize)",
                    null, "return new(options, total, (total + request.PageSize - 1) / request.PageSize, request.PageNo, request.PageSize);"))
                .AppendLine($"        var entities = await query{optionOrder}.Page(request.PageNo, request.PageSize).ToListAsync(entity => new {{ entity.Id, Name = entity.{relation.NameColumn.Property} }}, cancellationToken);")
                .AppendLine($"        return new(entities.Select(entity => new GeneratedOption(entity.Id, entity.Name, entity.Id, entity.Name)).ToArray(), total, (total + request.PageSize - 1) / request.PageSize, request.PageNo, request.PageSize);")
                .AppendLine("    }")
                .AppendLine("    /// <summary>已选回读忽略当前关键词，但不得扩大项目、页面或控件范围。</summary>")
                .AppendLine($"    public async Task<IReadOnlyList<GeneratedOption>> OptionsSelected{suffix}Async(RelationOptionsSelectedRequest request, RuntimeActor actor, CancellationToken cancellationToken{detailSignature}{directorySignature})")
                .AppendLine("    {").AppendLine("        ArgumentNullException.ThrowIfNull(request); var selected = request.ParseIds();")
                .Append(filterGuard)
                .AppendLine($"        var query = await OptionsScope{suffix}Async(request.ParentId, request.TargetParentId, actor, cancellationToken{optionArguments});")
                .AppendLine("        if (selected.Length == 0) return [];")
                .Append(RenderListOptionDetail(relation, suffix, "includeOptionDetail", $"query.Where(entity => selected.Contains(entity.Id)){optionOrder}.Limit(200)",
                    "if (rows.Count != selected.Length) throw new InvalidOperationException(\"关联已选项不存在、已删除或不在当前可选范围。\");", "return options;"))
                .AppendLine($"        var entities = await query.Where(entity => selected.Contains(entity.Id)){optionOrder}.Limit(200).ToListAsync(entity => new {{ entity.Id, Name = entity.{relation.NameColumn.Property} }}, cancellationToken);")
                .AppendLine("        if (entities.Count != selected.Length) throw new InvalidOperationException(\"关联已选项不存在、已删除或不在当前可选范围。\");")
                .AppendLine($"        return entities.Select(entity => new GeneratedOption(entity.Id, entity.Name, entity.Id, entity.Name)).ToArray();")
                .AppendLine("    }");
        }
        return result.ToString();
    }
    /// <summary>附加标量仅进入显式候选查询，沿用原权限过滤、排序、分页和行数校验。</summary>
    private static string RenderListOptionDetail(RelationModel relation, string suffix, string include, string query, string? guard, string output)
    {
        if (relation.OptionDetail is not { } detail) return "";
        var validate = guard is null ? "" : "            " + guard + "\n";
        var projectNames = detail.MenuAdminName
            ? $"            var adminNames = await OptionAdminNames{suffix}Async(rows.Select(row => row.Detail), actor, cancellationToken);\n"
            : "";
        var type = detail.MenuAdminName ? "string" : detail.Column.Source.LogicalType;
        var value = detail.MenuAdminName ? "row.Detail is long adminId ? adminNames.GetValueOrDefault(adminId) : null" : "row.Detail";
        return $$"""
        if ({{include}})
        {
            var rows = await {{query}}.ToListAsync(entity => new { entity.Id, Name = entity.{{relation.NameColumn.Property}}, Detail = entity.{{detail.Column.Property}} }, cancellationToken);
{{validate}}{{projectNames}}            var options = rows.Select(row => new GeneratedOption(row.Id, row.Name, row.Id, row.Name)
            {
                OptionDetail = global::Metarill.Core.Metadata.ListOptionDetailDefinition.Text({{Literal(detail.Label)}}, {{Literal(type)}}, {{value}})
            }).ToArray();
            {{output}}
        }
""" + "\n";
    }

    /// <summary>生成仅首次创建的业务扩展文件。</summary>
    private static string HandwrittenService(GenerationModel model, TableModel table) => TrustedSecurityServiceCompilation.Applies(model,table) ? TrustedSecurityServiceCompilation.Template(model,table) : $$"""
namespace {{model.Namespace}}.Generated.Services;

/// <summary>手写扩展只首次创建。可实现 BeforeSave、BeforeDelete，不会被再生成覆盖。</summary>
public partial class {{table.Name}}Service
{
}

""";
    /// <summary>构造签名与生成DI工厂共享授权依赖判定，固定父关系不能只在手工构造时得到真实授权。</summary>
    private static bool RequiresRelationAuthorization(GenerationModel model, TableModel table) =>
        table.Pages.Any(page => BusinessRecordButtons(model, page).Count > 0) ||
        table.Pages.Any(page => RelationCompilation.ForPage(model, page, true, forExcel: true).Any(relation =>
            relation.ExcelOnly || relation.ExcelTargetExact || relation.Target.IsGlobal || DerivedRelationNamesCompilation.UsesFixedRead(model, relation) ||
            relation.ImportCondition is not null || relation.IndependentOrder.Count > 0 ||
            ImportRenderer.Enabled(page) && SingleSelectionExcelRenderer.RequiresStoredCurrentRead(table, relation) &&
                ImportRenderer.Columns(page).Contains(relation.SourceColumn))) ||
        table.Pages.Any(page=>ExactDataManageCompilation.Declared(page)||MultiGlobalParentCompilation.HasExactListParent(model,page)) ||
        table.Pages.Any(page => CascadeTreeReadCompilation.ForService(model, table, page).Count > 0 || CrossTableReadCompilation.ForService(model, table, page).Count > 0) ||
        table.Pages.Any(page => DatabaseCheckboxCompilation.ForService(model, table, page).Count > 0 || MultiSelectCompilation.ForService(model, table, page).Count > 0 ||
            FixedRoleCheckboxCompilation.ForService(model, table, page) is not null || FixedRoleAdminNameCompilation.ForPage(model, table, page) is not null) ||
        ExportRenderer.RequiresAuthorization(model, table) || BoundRelationValidationRenderer.RequiresAuthorization(table) ||
        TrustedSecurityProjectOptionsCompilation.RequiresAuthorization(model, table);
    /// <summary>固定角色名称只在受限读取后进入VO，不新增实体写入字段。</summary>
    private static string RoleResult(GenerationModel model, TableModel table, PageModel page,string operation)
    {
        if (NonRedundantReadCompilation.Requires(model,table))
        {
            // 非冗余详情已有独立入口，此处写后回显沿用当前读或已授权的窄回执。
            var dedicatedReceipt = ExactDataManageCompilation.Declared(page) || page.Condition is not null;
            var method = dedicatedReceipt ? "MutationResult" : "ReadDetail";
            var currentRead = dedicatedReceipt ? "" : ",true";
            return $"await {method}{page.Source.Id}Async(entity.Id,parentId,actor,cancellationToken{currentRead}) ?? throw RecordWriteRejectedException.MissingReadBack()";
        }
        var expression = FixedRoleCheckboxCompilation.ForPage(model,table,page) is null &&
            (FixedRoleAdminNameCompilation.ForPage(model,table,page) is not {} admin || !FixedRoleAdminNameCompilation.Used(page,admin,operation))
            ? $"{page.Name}Vo.FromEntity(entity)" : "("+ProjectBaseResults(model,table,page,"[entity]",operation)+")[0]";
        // 业务按钮是独立授权来源，回显不得重新索取普通update/query权；客户端没有此选择槽。
        if(operation=="update"&&BusinessRecordButtons(model,page).Count>0&&FixedRoleCheckboxCompilation.ForPage(model,table,page) is null
            &&FixedRoleAdminNameCompilation.ForPage(model,table,page) is {} buttonAdmin&&FixedRoleAdminNameCompilation.Used(page,buttonAdmin,operation))
            expression="(businessButtonId is null ? "+expression+" : await ProjectButtonRoleAdminName"+page.Source.Id+"Async(entity,businessButtonId,actor,cancellationToken))";
        expression = CascadeTreeViewRenderer.One(model,table,page,expression,operation);
        expression = CustomPageMenuDisplayRenderer.Project(table, page, expression, single: true);
        return CustomButtonPageDisplayRenderer.Project(table, page, expression, single: true);
    }
    /// <summary>页读取和写回执共享整页名称计划，避免单个入口遗漏或逐行补名。</summary>
    private static string ProjectResults(GenerationModel model,TableModel table,PageModel page,string entities,string operation)
    {
        var expression = ProjectBaseResults(model, table, page, entities, operation);
        expression = CascadeTreeViewRenderer.Decorate(model,table,page,expression,entities);
        expression = CustomPageMenuDisplayRenderer.Project(table, page, expression, single: false);
        return CustomButtonPageDisplayRenderer.Project(table, page, expression, single: false);
    }

    /// <summary>单条和批量先组装基础记录，再各自回读级联和菜单，防止同一次响应重复读取目录。</summary>
    private static string ProjectBaseResults(GenerationModel model, TableModel table, PageModel page, string entities, string operation)
    {
        var originalCredentials = ManagerCredentialCompilation.IsOriginal(table, page);
        if (FixedRoleCheckboxCompilation.ForPage(model, table, page) is not null)
            return FixedRoleCheckboxRenderer.ProjectCall(page, entities, operation, operation != "list" || !originalCredentials);
        if (FixedRoleAdminNameCompilation.ForPage(model, table, page) is { } admin &&
            FixedRoleAdminNameCompilation.Used(page, admin, operation))
            return FixedRoleAdminNameRenderer.ProjectCall(page, entities, operation);
        return originalCredentials
            ? $"{entities}.Select(entity => {page.Name}Vo.FromEntity(entity,{(operation == "list" ? "false" : "true")})).ToArray()"
            : $"{entities}.Select({page.Name}Vo.FromEntity).ToArray()";
    }
    /// <summary>生成可独立选择数据库会话的服务注册。</summary>
    private static string Registration(GenerationModel model)
    {
        var result = new StringBuilder(CSharpGenerator.Header).AppendLine("using Microsoft.Extensions.DependencyInjection;").AppendLine("using Microsoft.Extensions.DependencyInjection.Extensions;").AppendLine("using Metarill.Data;").AppendLine("using Metarill.Core.Security;").AppendLine("using Metarill.Core.Persistence;")
            .Append(RuleRecordAliases(model))
            .AppendLine($"namespace {model.Namespace}.Generated;").AppendLine("internal sealed record GeneratedDatabaseSession(DatabaseSession Value);").AppendLine("public static class GeneratedRegistration").AppendLine("{")
            .AppendLine("    /// <summary>不同生成项目选择独立业务库；工厂返回由宿主管理生命周期的连接会话。</summary>")
            .AppendLine("    public static IServiceCollection AddGeneratedServices(this IServiceCollection services, Func<IServiceProvider, DatabaseSession>? databaseFactory = null)").AppendLine("    {")
            .AppendLine("        services.AddScoped<GeneratedDatabaseSession>(provider => new((databaseFactory ?? (sp => sp.GetRequiredService<DatabaseSession>()))(provider)));")
            .AppendLine("        services.TryAddSingleton<RecordChangeRegistry>(provider => new(provider.GetServices<RecordChangeSubscription>(),")
            .AppendLine("            provider.GetServices<RequiredRecordChangeSubscription>(), provider.GetRequiredService<IServiceProviderIsService>().IsService));")
            .AppendLine("        services.TryAddScoped<RecordChangePublisher>();");
        foreach (var table in model.Tables.Where(table => table.Source.IsFunctionTable == 0))
            result.AppendLine($"        services.AddScoped<Mappers.{table.Name}Mapper>(provider => new(provider.GetRequiredService<GeneratedDatabaseSession>().Value));")
                .AppendLine($"        services.AddScoped<Services.{table.Name}Service>(provider => new(provider.GetRequiredService<GeneratedDatabaseSession>().Value, provider.GetRequiredService<Mappers.{table.Name}Mapper>(), provider.GetRequiredService<IIdGenerator>(), provider.GetServices<IRecordMutationObserver>(), provider.GetServices<IRecordMutationGuard>(){(RequiresRelationAuthorization(model, table) ? ", provider.GetRequiredService<IRuntimeAuthorization>()" : "")}){(table.Source.IsView == 0 ? " { RecordChanges = provider.GetRequiredService<RecordChangePublisher>() }" : "")});");
        foreach (var table in model.Tables.Where(table => table.Source.IsFunctionTable == 1 && HasFunctionOptions(model, table)))
            result.AppendLine($"        services.AddScoped<Services.{table.Name}Service>(provider => new(provider.GetRequiredService<GeneratedDatabaseSession>().Value, provider.GetRequiredService<IRuntimeAuthorization>()));");
        if(model.TrustedSecurityServices is not null)
        {
            // 只有工厂签发管理图注册初始化；普通业务JSON或相同按钮ID不能取得此能力。
            result.AppendLine("        services.AddScoped<global::Metarill.Runtime.Security.IAdminAccountInitializer, global::Metarill.Runtime.Security.AdminAccountInitializationBusiness>();");
        }
        return result.AppendLine("        return services;").AppendLine("    }").Append(TrustedSecurityPhysicalCompilation.Method(model)).AppendLine("}").Append(model.Tables.Any(table => NonRedundantReadCompilation.Requires(model, table) ||
            table.Pages.Any(page => MultiGlobalParentCompilation.SingleTarget(model,table,page) is not null||
                MultiGlobalParentCompilation.PhysicalPageParent(model,table,page) is not null||
                // 级联的非冗余字典即使只有物理列，生成的逐层读取也引用固定目录。
                CrossTableReadCompilation.ForService(model,table,page).Any(cross=>cross.Levels.Any(level=>level.Target.Source.IsRongyu==0))||
                MultiSelectCompilation.ForService(model,table,page).Any(multi=>DerivedMultiNamesCompilation.UsesFixedRead(model,multi))||
                table.Source.IsFunctionTable==1&&DatabaseCheckboxCompilation.ForPage(model,table,page).Any(checkbox=>checkbox.GlobalParent)||
                DatabaseCheckboxCompilation.ForService(model,table,page).Any(checkbox=>checkbox.DerivedName&&
                    DerivedCheckboxNamesCompilation.UsesScopedCheckboxLabel(model,checkbox))||
                // 可见下拉和隐藏的服务关系都可能从独立上级页读取。
                RelationCompilation.ForPage(model,page).Any(relation=>relation.ControlParentPageId is not null)||
                RelationCompilation.ForPage(model,page,true,forExcel:true).Any(relation=>
                    relation.ControlParentPageId is not null||DerivedRelationNamesCompilation.UsesFixedRead(model,relation))))
            ? NonRedundantCatalog(model) : "").Append(RelationPropagationRenderer.Catalog(model)).Append(RelationMaintenanceRenderer.Catalog(model)).ToString();
    }
}
