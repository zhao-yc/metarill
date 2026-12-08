using System.Collections.Frozen;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>原字段和按钮的条件只绑定当前页公开的实际字段。</summary>
internal static class OriginalVisibilityCompilation
{
    /// <summary>旧规则和当前生成规则都绑定已发布字段，按精确别名识别大小写。</summary>
    internal static bool MatchesField(ColumnModel column, string name) =>
        column.JsonName == name || column.Source.ColumnName == name ||
        MetadataNames.OriginalRuleFieldName(column.Source.ColumnName) == name;

    /// <summary>物理名、当前 JSON 名和旧名必须唯一落到本页实际可读字段。</summary>
    internal static ColumnModel? ResolveField(PageModel page, string name) =>
        page.Readable.SingleOrDefault(column => MatchesField(column, name));

    /// <summary>常量显示名只绑定本页 VO 已发布的 Show 别名。</summary>
    internal static ColumnModel? ResolveConstantDisplayField(PageModel page, string name) =>
        page.Readable.SingleOrDefault(column => column.JsonName + "Show" == name &&
            column.Source.ControlKind is "ConstList" or "ConstDownList");

    /// <summary>规则可依赖实际发布的数组计数，普通文本和未发布字段不能通过 length 获得额外回显。</summary>
    internal static ColumnModel? ResolveArrayLengthField(PageModel page, string path,
        Func<string, ColumnModel?>? implicitName, bool functionForm = false)
    {
        if (ButtonVisibilityRule.ArrayLengthRoot(path) is not { } root) return null;
        var field = ResolveField(page, root);
        // 功能表显式名称列的数组标志来自控件。其它页有同名列也必须独立证明源控件实际发布。
        if (functionForm && field is { IsManagedMultiNames: true }) field = implicitName?.Invoke(root);
        else field ??= implicitName?.Invoke(root);
        return field is { IsJsonArray: true } && !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(field.Source.ColumnName)
            ? field : null;
    }

    /// <summary>只允许原详情实际发布的关系名称参与条件，不从隐藏配置或请求猜测别名。</summary>
    internal static ColumnModel? ImplicitDetailName(GenerationModel model,TableModel table,PageModel page,string name)
    {
        if (table.Source.IsFunctionTable == 1)
            return FunctionFormArrayName(model, table, page, name) ?? FunctionFormSingleName(model, table, page, name) ??
                FunctionTableCascadeCompilation.RuleField(model, table, page, name);
        // 自树叶名随已发布控件进入详情，已存在的受管列也可能没有对应页面字段。
        var treeNames=CascadeTreeViewRenderer.ImplicitNames(model,table,page);
        if(table.Source.IsRongyu==1&&!NonRedundantReadCompilation.Requires(model,table))
            return treeNames.Concat(MultiNameStorageCompilation.ImplicitNames(model,table,page))
                .SingleOrDefault(column=>MatchesField(column,name));
        if(table.Source.IsRongyu!=0||!NonRedundantReadCompilation.Requires(model,table))return null;
        var relations=page.Readable.Select(column=>SelectionDisplayFieldCompilation.AutomaticSingle(model,table,page,column)).OfType<ColumnModel>()
            .Concat(MultiSelectCompilation.ForPage(model,table,page)
                .Where(relation=>page.Readable.Any(column=>column.Source.Id==relation.Source.Source.Id))
                .Select(relation=>relation.Names).OfType<ColumnModel>())
            .Concat(DatabaseCheckboxCompilation.ForPage(model,table,page)
                .Where(relation=>page.Readable.Any(column=>column.Source.Id==relation.Source.Source.Id))
                .Select(relation=>relation.Names).OfType<ColumnModel>())
            .Where(column=>!model.Catalog.ConfigColumns.Any(declared=>declared.Id==column.Source.Id));
        var candidate=treeNames.Concat(relations).Where(column=>MatchesField(column,name))
            .DistinctBy(column=>column.Source.Id).SingleOrDefault();
        return candidate is not null&&NonRedundantReadCompilation.ForPage(model,table,page).Outputs.Any(output=>
            output.Storage==candidate.Source.ColumnName&&output.JsonName==candidate.JsonName&&output.IsJsonArray==candidate.IsJsonArray)
            ? candidate : null;
    }

    /// <summary>功能表只登记原多选和复选在当前详情回写的实际名称数组。</summary>
    private static ColumnModel? FunctionFormArrayName(GenerationModel model, TableModel table, PageModel page, string name)
    {
        var details = page.DetailColumns;
        var names = MultiSelectCompilation.ForPage(model, table, page)
            .Where(relation => details.Any(column => column.Source.Id == relation.Source.Source.Id))
            .Select(relation => relation.Names)
            .Concat(DatabaseCheckboxCompilation.ForPage(model, table, page)
                .Where(relation => details.Any(column => column.Source.Id == relation.Source.Source.Id))
                .Select(relation => relation.Names));
        var column = names.OfType<ColumnModel>().Where(candidate => MatchesField(candidate, name) &&
            !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(candidate.Source.ColumnName))
            .DistinctBy(candidate => candidate.Source.Id).SingleOrDefault();
        return column is null ? null : column with { IsManagedMultiNames = true };
    }

    /// <summary>原下拉和单选会写回已声明的名称属性，即使页面没有另设一个名称输入框。</summary>
    internal static ColumnModel? FunctionFormSingleName(GenerationModel model, TableModel table, PageModel page, string name)
    {
        var declared = table.Columns.SingleOrDefault(column => MatchesField(column, name) && !column.IsSystem &&
            !column.IsJsonArray && !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(column.Source.ColumnName));
        if (declared is null) return null;
        return page.DetailColumns.Any(source => source.Source.Id != declared.Source.Id &&
            SourceDisplayField(source) == declared.JsonName) ? declared : null;

        string? SourceDisplayField(ColumnModel source)
        {
            if (source.Source.ControlKind == "SelectPage")
            {
                var selected = FunctionTableSelectionCompilation.Resolve(model, table, page, source);
                return OriginalDetailContext.DisplayField(model, table, page, source, selected.Name.Source.ColumnName);
            }
            if (source.Source.ControlKind != "List") return null;
            // 候选编译也会读取回填名称。只取有效名称配置，避免重入同一页的候选编译。
            var label = RelationCompilation.ListNameField(model, page, source);
            return label == "id" ? null : OriginalDetailContext.DisplayField(model, table, page, source, label);
        }
    }

    /// <summary>日期及月份取日期部分，其他明确日历类型保留时分秒。普通文本继续按原文字规则。</summary>
    internal static bool? CalendarDateOnly(ColumnModel column) =>
        column.Type!="DateTime?"?null:CalendarColumnDefault.RuleDateOnly(column.Source.LogicalType,column.Source.ControlKind);

    /// <summary>以实际输出类型认定 TIME，日期、普通文字和名称数组不进入时间比较。</summary>
    internal static bool? TimeIsClock(ColumnModel column) =>
        column.Type!="TimeSpan?"?null:ClockTimeValue.RuleIsClock(column.Source.LogicalType,column.Source.ControlKind);

    /// <summary>简称覆盖后的回显类型只取本页固定读取计划，表级实体类型继续用于存储。</summary>
    internal static IReadOnlySet<string> RuleTextDisplayColumns(GenerationModel model, TableModel table, PageModel page,
        IEnumerable<ColumnModel> fields)
    {
        if (table.Source.IsFunctionTable == 1 || table.Source.IsRongyu != 0) return FrozenSet<string>.Empty;
        var requested = fields.Where(DerivedRelationNamesCompilation.IsTypedLabel)
            .Select(field => field.Source.ColumnName).ToArray();
        return requested.Length == 0 ? FrozenSet<string>.Empty : NonRedundantReadCompilation.TextLabelOverrides(table,
            NonRedundantReadCompilation.ProjectSingleTargets(model, table, page, requested));
    }

    /// <summary>只发布规则实际引用的别名、布尔控件、日期时间及已声明 JSON 对象。</summary>
    private static Dictionary<string, object> Options(GenerationModel model, TableModel table, PageModel page, string rule,
        bool forDetail = false, bool requireBoundFields = false)
    {
        var options = new Dictionary<string, object>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rule)) return options;

        ButtonVisibilityRule compiled;
        try { compiled = ButtonVisibilityRule.Compile(rule); }
        catch (ArgumentException) { return options; }

        ColumnModel? ImplicitName(string name) => ImplicitDetailName(model, table, page, name);
        var functionForm = table.Source.IsFunctionTable == 1;
        var textDisplays = RuleTextDisplayColumns(model, table, page, compiled.Fields.Where(field => !field.Contains('.'))
            .Select(field => ResolveField(page, field) ?? ImplicitName(field)).OfType<ColumnModel>());
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var booleanOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        var calendars = new Dictionary<string, bool>(StringComparer.Ordinal);
        var times = new Dictionary<string, string>(StringComparer.Ordinal);
        var constantDisplays = new Dictionary<string, object>(StringComparer.Ordinal);
        var jsonFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in compiled.Fields)
        {
            var names = path.Split('.', 2);
            var nested = names.Length == 2;
            var jsonRoot = nested ? ReadProjectionCompilation.VisibilityJsonRoot(page, path) : null;
            var column = nested
                ? jsonRoot ?? ResolveArrayLengthField(page, path, ImplicitName, functionForm)
                : ResolveField(page, names[0]);
            if (column is null && !nested && forDetail && ResolveConstantDisplayField(page, names[0]) is { } constant)
            {
                // 使用实际发布的标签。页级选项覆盖只改变控件选项，既有 VO 仍用字段标签。
                var choices = BackendRenderer.ConstantDisplayChoices(constant)
                    .Where(choice => choice.Raw.Length != 0 || constant.Type == "string?")
                    .Select(choice => new { value = OriginalUniappDetailFields.ConstValue(constant, choice.Raw), text = choice.Text })
                    .ToArray();
                constantDisplays.Add(names[0], new { field = constant.JsonName, type = constant.Type, choices });
                continue;
            }
            if (column is null && !nested) column = ImplicitName(names[0]);
            if (column is null)
            {
                if (requireBoundFields)
                    throw new InvalidOperationException($"功能表页面 {page.Source.Id} 的显示条件必须引用详情字段 {path}。");
                continue;
            }
            if (jsonRoot is not null) jsonFields.Add(column.JsonName);
            var typedScalar = !nested && !textDisplays.Contains(column.Source.ColumnName);
            if (typedScalar && CalendarDateOnly(column) is { } dateOnly)
                calendars.TryAdd(names[0],dateOnly);
            if (typedScalar && TimeIsClock(column) is { } clock)
                times.TryAdd(names[0],clock?"clock":"duration");
            if (typedScalar && BackendRenderer.UsesBooleanOptionWireFormat(column))
                booleanOptions.TryAdd(names[0], column.JsonName);
            else if (names[0] != column.JsonName)
                aliases.TryAdd(names[0], column.JsonName);
        }
        if (jsonFields.Count > 0) options.Add("jsonObjectFields", jsonFields.Order(StringComparer.Ordinal).ToArray());
        if (booleanOptions.Count > 0) options.Add("booleanOptionFields", booleanOptions);
        if (aliases.Count > 0) options.Add("fieldAliases", aliases);
        if (calendars.Count > 0) options.Add("calendarFields", calendars);
        if (times.Count > 0) options.Add("timeFields", times);
        if (constantDisplays.Count > 0) options.Add("constantDisplayFields", constantDisplays);
        return options;
    }

    /// <summary>字段与分组使用同一已发布的详情别名。</summary>
    internal static Dictionary<string,object> DetailOptions(GenerationModel model,TableModel table,PageModel page,string rule) =>
        Options(model,table,page,rule,forDetail:true,requireBoundFields:table.Source.IsFunctionTable==1);

    /// <summary>列表与详情按钮共用原规则参数，记录授权继续由原入口执行。</summary>
    internal static Dictionary<string, object> Button(GenerationModel model,TableModel table,PageModel page, string id, string scheme, string rule)
    {
        var config = new Dictionary<string, object> { ["buttonId"] = id, ["visibleScheme"] = scheme, ["visibleRuleJson"] = rule };
        // OnlyDeve 由原运行时直接隐藏，保留其暂未启用的规则配置。
        foreach (var (key, value) in Options(model,table,page,rule,
            requireBoundFields:table.Source.IsFunctionTable==1&&scheme is ("" or "Normal" or "AlwaysVisible" or "VisibleWhenWritable")))
            config.Add(key, value);
        return config;
    }
}
