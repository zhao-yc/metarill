using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>原v8详情页编译上下文；所有布局值均从页面/字段原元数据读取，不修改共享模型。</summary>
internal sealed class OriginalDetailContext(GenerationModel model, TableModel table, PageModel page, IReadOnlyList<ChildModel> children)
{
    internal GenerationModel Model { get; } = model;
    internal TableModel Table { get; } = table;
    internal PageModel Page { get; } = page;
    internal IReadOnlyList<ChildModel> Children { get; } = children;
    internal string Api => "/admin/auto/" + Table.Source.TableName + "/" + Page.Source.Id;
    internal int GridColumns => Math.Max(1, Integer(Page.Source.Extra, "cols", 2) <= 0 ? 2 : Integer(Page.Source.Extra, "cols", 2));
    internal string PrimaryColor => Model.Catalog.PrimaryColor;
    internal StringBuilder Fields { get; } = new();
    internal StringBuilder Defaults { get; } = new();
    internal StringBuilder Rules { get; } = new();
    internal StringBuilder Readonly { get; } = new();
    internal StringBuilder Computed { get; } = new();
    internal StringBuilder Methods { get; } = new();
    internal StringBuilder Watches { get; } = new();
    internal StringBuilder OptionWatchers { get; } = new();
    internal StringBuilder Data { get; } = new();
    internal StringBuilder Init { get; } = new();
    internal StringBuilder DynamicInit { get; } = new();
    internal StringBuilder Images { get; } = new();
    internal StringBuilder Imports { get; } = new();
    internal StringBuilder Components { get; } = new();
    internal StringBuilder Popups { get; } = new();
    internal List<OriginalDetailField> FieldsMetadata { get; } = [];
    internal HashSet<string> FormCascadeDefaults { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> ImportedComponents { get; } = new(StringComparer.Ordinal);
    internal List<string> Mixins { get; } = [];
    internal List<string> RemoteOptions { get; } = [];
    internal bool HasConfirmableButton { get; set; }

    /// <summary>解析原详情页字段配置，保留页面独立的默认值与只读规则。</summary>
    internal OriginalDetailField Field(ColumnModel column)
    {
        var settings = Model.Catalog.ConfigPageColumns.Single(item => item.ConfigPageId == Page.Source.Id && item.ConfigColumnId == column.Source.Id);
        var detail = ControlDetail(column, settings);
        var @default = settings.Extra.TryGetValue("defaultValue", out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : column.Source.DefaultValue;
        var span = Integer(column.Source.Extra, "colSpan", 1); span = Math.Min(GridColumns, Math.Max(span, 1));
        var derived=Derived(column);
        // 原冗余页面按页级只读标志生成原输入/校验；派生列的服务端写保护不能改变原DOM。
        var originalJoinInput = Table.Source.IsRongyu == 1 && (Enabled(column.Source.Extra, "isJoinColumn")||column.IsManagedCascadeName) && !column.IsSystem;
        var readOnly = derived || (originalJoinInput ? Enabled(settings.Extra, "isReadOnly") : !Page.Writable.Any(item => item.Source.Id == column.Source.Id));
        return new(column, settings, detail, @default, readOnly, !derived && (settings.IsRequired == 1 || Enabled(settings.Extra, "isMust")), Text(settings.Extra, "detailGroupKey"), span,derived);
    }
    /// <summary>移植原非冗余字段展示归属；联接、审计名称、布局及级联祖先不生成输入/校验/自动保存。</summary>
    private bool Derived(ColumnModel column)
    {
        if(Table.Source.IsRongyu!=0)return false;
        if(Enabled(column.Source.Extra,"isJoinColumn") || column.Source.ColumnName is "insert_manager_real_name" or "update_manager_real_name" or "insert_user_name" or "update_user_name" || column.Source.ControlKind is "Title" or "Tab")return true;
        // 共享组中短控件自己的主字段仍是原控件，不能被另一个成员的祖先归属隐藏。
        if(column.Source.ControlKind=="CascadeTree"&&SharedCrossTableCompilation.ForSource(Model,Table,Page,column.Source.Id) is not null)return false;
        foreach(var cascade in Table.Columns.Where(item=>item.Source.ControlKind=="CascadeTree"&&item.Source.Id!=column.Source.Id))
        {
            var definition=CrossTableFrontendProof.ComponentDefinition(Object(cascade.Source.ControlDetail,"级联"));
            var stem=cascade.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal)?cascade.Source.ColumnName[..^3]:cascade.Source.ColumnName;
            if(column.JsonName==GenerationModel.Camel(stem+"_name"))return true;
            if(!definition.TryGetProperty("levels",out var levels)||levels.ValueKind!=JsonValueKind.Array)continue;
            foreach(var level in levels.EnumerateArray())
            {
                var prefix=Property(level,"columnPrefix",Property(level,"table"));
                if(column.JsonName==Property(level,"idPropertyName",GenerationModel.Camel(prefix+"_id"))||column.JsonName==Property(level,"namePropertyName",GenerationModel.Camel(prefix+"_name")))return true;
            }
        }
        return false;
    }
    /// <summary>导入固定生成组件只登记一次，页面ID不作为任意客户端路径。</summary>
    internal void Import(string component, string path)
    {
        if (ImportedComponents.TryGetValue(component, out var old) && old != path) throw new InvalidOperationException("原详情组件名称冲突。");
        if (ImportedComponents.TryAdd(component, path)) { Imports.AppendLine($"import {component} from {Js(path)};"); Components.Append(component).Append(','); }
    }
    /// <summary>原选项控件的空白页设置继承表定义，有效覆盖值保留原文。</summary>
    internal static string ControlDetail(ColumnModel column, PageColumnMetadata? settings, string? effectiveKind = null)
    {
        var detail = settings is null ? "" : Text(settings.Extra, "controlDetail");
        var kind = effectiveKind ?? column.Source.ControlKind;
        // 级联详情与固定候选编译一致，空白页设置沿用完整的表字段定义。
        return detail.Length == 0 ||
            kind == "CascadeTree" && string.IsNullOrWhiteSpace(detail) ||
            (kind is "ConstList" or "ConstDownList" or "List" or "MultiCheckBoxDatabase") && JavaWhitespace.IsBlank(detail)
            ? column.Source.ControlDetail
            : detail;
    }

    internal static bool IsCustomTag(string value) => Regex.IsMatch(value, @"\Ayzp-[a-z0-9]+(?:-[a-z0-9]+)*\z");

    /// <summary>JSON字符串统一编码；HTML属性另行转义，不能让元数据打断模板。</summary>
    internal static string Js(object? value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    internal static string Html(string? value) => SecurityElement.Escape(value ?? "") ?? "";
    /// <summary>原详情生成开关统一决定页面文件、路由和列表入口。</summary>
    internal static bool EmitsPage(PageMetadata page) => !Enabled(page.Extra, "isNotGenerateDetailPage");
    internal static bool Enabled(IReadOnlyDictionary<string, JsonElement> extra, string key) => Integer(extra, key, 0) == 1;
    internal static string Text(IReadOnlyDictionary<string, JsonElement> extra, string key) => extra.TryGetValue(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ToString() : "";
    /// <summary>旧元数据开关允许整数/布尔，布局枚举拒绝浮点或不可解释的文本。</summary>
    internal static int Integer(IReadOnlyDictionary<string, JsonElement> extra, string key, int fallback) => extra.TryGetValue(key, out var value) ? Integer(value, fallback) : fallback;
    internal static int Integer(JsonElement value, int fallback) => value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()) ? fallback : value.ValueKind == JsonValueKind.True ? 1 : value.ValueKind == JsonValueKind.False ? 0 : int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : throw new InvalidOperationException("原详情配置必须是明确整数。");
    /// <summary>扩展配置仅接受完整JSON对象，不能静默忽略损坏的控件定义。</summary>
    internal static JsonElement Object(string value, string kind)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(value) ? "{}" : value);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("原详情" + kind + "配置必须为对象。"); return document.RootElement.Clone();
    }
    internal static string Property(JsonElement value, string key, string fallback = "") => value.TryGetProperty(key, out var item) && item.ValueKind != JsonValueKind.Null ? item.ToString() : fallback;
    /// <summary>功能表按下拉候选实际发表的名称回写，匹配规则编译时使用的属性。</summary>
    internal static string ListDisplayField(GenerationModel model, TableModel table, PageModel page, ColumnModel column, string detail)
    {
        var actual = table.Source.IsFunctionTable == 1
            ? RelationCompilation.ForPage(model, page, scopeSourceId: column.Source.Id).SingleOrDefault()?.NameColumn.Source.ColumnName
            : null;
        var label = actual ?? (string.IsNullOrWhiteSpace(detail) || !detail.TrimStart().StartsWith("{", StringComparison.Ordinal)
            ? "name" : Property(Object(detail, "关联"), "nameField", "name"));
        return DisplayField(model, table, page, column, label);
    }

    /// <summary>名称列采用现有元数据或已证明目录的计算别名；普通关系缺辅助列仍沿用原ID。</summary>
    internal string DisplayField(ColumnModel column, string nameField = "name") => DisplayField(Model, Table, Page, column, nameField);

    /// <summary>详情模板和用途计划按同一原始规则定位展示属性。</summary>
    internal static string DisplayField(GenerationModel model, TableModel table, PageModel page, ColumnModel column, string nameField = "name")
    {
        if (PlatformTableCopy.IsForm(table.Source, page.Source)
            && (PlatformTableCopy.IsFormOption(column.Source.Id) || column.Source.Id == PlatformTableCopy.MenuFieldId))
            return column.JsonName[..^2] + "Name";
        if (FixedOptionCatalogCompilation.Resolve(model, page, column).Definition is { } catalog) return catalog.JsonName;
        if (FixedRoleAdminNameCompilation.Resolve(model,table,page,column).Definition is not null) return FixedRoleAdminNameModel.Alias;
        if (CustomPageMenuDisplayRenderer.Displays(table,page,column)) return CustomPageMenuDisplayRenderer.Alias;
        if (CustomButtonPageDisplayRenderer.Displays(table,page,column)) return CustomButtonPageDisplayRenderer.Alias;
        if (column.Source.ControlKind == "MultiCheckBoxDatabase" && FixedRoleCheckboxCompilation.Resolve(model,table,page,column).Definition is not null) return FixedRoleCheckboxModel.Alias;
        if (DatabaseCheckboxCompilation.Generic(table,column) &&
            DatabaseCheckboxCompilation.Resolve(model,table,page,column).Definition is { } checkbox)
            return checkbox.Names?.JsonName??column.JsonName;
        if(RelationCompilation.ListDisplaysId(model,page,column) || nameField=="id"&&NonRedundantSelectionCompilation.DisplaysId(model,page,column))
            return column.JsonName;
        var comparison = SelectionControlDetail.DisplayComparison(column.Source.ControlKind);
        if (table.Source.IsRongyu == 1 && table.Source.IsFunctionTable == 0 && column.Source.ControlKind is ("List" or "SelectPage") &&
            !nameField.Equals(SelectionDisplayFieldCompilation.NameField(table, column), comparison) &&
            ForeignValidationRenderer.Target(model, column) is { } target &&
            target.Columns.SingleOrDefault(candidate => candidate.Source.ColumnName.Equals(nameField, comparison)) is { } selected)
        {
            var settings = model.Catalog.ConfigPageColumns.SingleOrDefault(field =>
                field.ConfigPageId == page.Source.Id && field.ConfigColumnId == column.Source.Id);
            var stored=column.Source.ControlKind=="List"
                ?NonRedundantSelectionCompilation.StoredListNameOverride(model,table,page,column,target,selected)
                :NonRedundantSelectionCompilation.StoredPageNameOverride(model,table,page,column,settings,target,selected,
                    SelectionControlDefinition.Resolve(column,null));
            if (stored is not null)
                return stored.Storage.JsonName;
        }
        // 页级简称使用原辅助名，候选切换和只读回显读取同一返回属性。
        if (table.Source.IsRongyu == 0 && table.Source.IsFunctionTable == 0 && column.Source.ControlKind is ("List" or "SelectPage") &&
            RelationCompilation.ForPage(model, page, scopeSourceId: column.Source.Id).SingleOrDefault() is { } relation &&
            relation.NameColumn.Source.ColumnName.Equals(nameField, comparison) &&
            NonRedundantReadCompilation.PageSingleDisplayOverride(model, table, column, relation.Target, relation.NameColumn) is { } published)
            return published.JsonName;
        var stem = column.Source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) ? column.Source.ColumnName[..^4] : column.Source.ColumnName.EndsWith("_id", StringComparison.Ordinal) ? column.Source.ColumnName[..^3] : column.Source.ColumnName;
        var expected = stem + "_" + nameField + (column.Source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) ? "s" : "");
        return table.Columns.SingleOrDefault(item => item.Source.ColumnName.Equals(expected, comparison))?.JsonName ??
            (nameField.Equals(SelectionDisplayFieldCompilation.NameField(table,column), comparison)
                ? SelectionDisplayFieldCompilation.SharedCascadeDisplay(table,column)?.JsonName : null) ??
            SelectionDisplayFieldCompilation.AutomaticSingle(model,table,page,column,nameField)?.JsonName ?? column.JsonName;
    }
}
internal sealed record OriginalDetailField(ColumnModel Column, PageColumnMetadata Settings, string Detail, string Default, bool ReadOnly, bool Required, string GroupKey, int Span, bool Derived = false);
