using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal sealed record ListConfigurationTarget(TableMetadata Table, string NameField);

/// <summary>原下拉配置保存时核对目标字段与附加条件，复杂逻辑路径由生成器按实际发布页校验。</summary>
internal static class ConfigurationListRules
{
    private sealed record Definition(string TableId, string TableName, string PageId, string NameField, string Order,
        string Where, string FixedWhere);

    /// <summary>解析表级及页面覆盖。仅受信任的模板版本目录无需业务目标表。</summary>
    internal static async Task<ListConfigurationTarget?> ValidateAsync(SqlRowStore store, long project,
        ColumnMetadata source, string? pageDetail, CancellationToken token)
    {
        if (ReadDefinition(source, pageDetail) is not { } definition) return null;
        var target = await ResolveTargetAsync(store, project, source, definition, token);
        var (display, columns) = await ConfigurationSelectionRules.ReadDisplayFieldAsync(store, project, target,
            Id(target.Id, "目标数据表"), definition.NameField, "下拉列表", token);
        var join = display.Extra.GetValueOrDefault("isJoinColumn");
        var joined = join.ValueKind == JsonValueKind.True || join.ToString() == "1";
        if (display.IsVirtualColumn != 0 || MetadataStoragePolicy.IsLayoutField(target, display.ControlKind, joined))
            throw new BusinessRuleException("下拉列表显示字段必须可读取：" + definition.NameField);
        if (definition.PageId.Length > 0 && !MayHaveGeneratedDisplayProjection(target, display, columns, joined))
            await ConfigurationSelectionRules.RequirePageDisplayProjectionAsync(store, project, Id(definition.PageId, "目标页面"),
                display, "下拉目标页面未开放读取显示字段：" + display.ColumnName, token);
        RequireOrderFields(target, columns, definition.Order);
        var condition = await EffectiveWhereAsync(store, project, target, definition, token);
        if (condition.Length > 0)
            ValidateCondition(target, ConfigurationPageQueryRules.QueryableColumns(target, columns), source.ColumnName, condition);
        return new(target, definition.NameField);
    }

    /// <summary>固定字段与常量沿生成器语法校验；表单变量对应的实际页面字段和逻辑关系在发布时核验。</summary>
    private static void ValidateCondition(TableMetadata table, ColumnMetadata[] fields, string sourceName, string definition)
    {
        try
        {
            var columns = fields.ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
            var syntax = FixedConditionPlan.Compile(definition, columns.Keys);
            foreach (var term in syntax.Terms)
            {
                var column = columns[term.Field];
                if (ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind) ||
                    table.Id == PlatformRoleCheckboxBinding.ManagerTable && table.TableName == "yz_manager" &&
                    column.ColumnName is ("password" or "salt" or "old_password"))
                    throw InvalidCondition();
                foreach (var value in term.Values.Where(value => value.Kind == FixedConditionValueKind.Variable))
                    RequireVariable(term, column, value.Text);
            }
            _ = FixedConditionSqlPlan.Compile(syntax, syntax.Fields.ToDictionary(field => field, field => columns[field].LogicalType, StringComparer.Ordinal));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new BusinessRuleException($"字段 {sourceName} 的下拉列表附加条件无效，请核对目标字段、比较值和变量。");
        }
    }

    /// <summary>表单路径沿原单字段或表名槽；认证、项目及父范围只允许原等值变量。</summary>
    private static void RequireVariable(FixedConditionTerm term, ColumnMetadata column, string variable)
    {
        const string formPrefix = "formParameters.";
        if (variable.StartsWith(formPrefix, StringComparison.Ordinal))
        {
            var path = variable[formPrefix.Length..].Split('.');
            if (path.Length <= 2 && path.All(MetadataValidation.IsIdentifier)) return;
            throw InvalidCondition();
        }
        if (term.Comparison != FixedConditionComparison.Equal || term.Values.Count != 1)
            throw InvalidCondition();
        var valid = variable.ToLowerInvariant() switch
        {
            "current_yz_project_id" => column.ColumnName == "yz_project_id",
            "parent_id" or "parentid" => column.ColumnName != "yz_project_id",
            _ => AccountConditionVariables.IsSupported(variable) && ConfigurationPageQueryRules.IsAccountColumn(column)
        };
        if (!valid) throw InvalidCondition();
    }

    private static ArgumentException InvalidCondition() => new("下拉列表附加条件无效。");

    /// <summary>级联层和全局名称副本可由可见来源控件加入页面，实际依赖继续由生成器证明。</summary>
    private static bool MayHaveGeneratedDisplayProjection(TableMetadata target, ColumnMetadata display,
        IReadOnlyList<ColumnMetadata> columns, bool joined)
    {
        if (ConfigurationCascadeRules.CanBeManagedColumn(display.ColumnName) &&
            ConfigurationCascadeRules.ExistingManagedColumns(columns).ContainsKey(display.ColumnName))
            return true;
        if (!joined || target.IsRongyu != 1 || !GlobalCrossTableTarget.Declared(target)) return false;

        var path = display.Extra.GetValueOrDefault("columnFullName").ToString().Split('.');
        return path.Length == 2 && columns.Any(column => column.ControlKind is ("List" or "SelectPage") &&
            column.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
            (column.ColumnName == path[0] + "_id" || column.ColumnName == path[0]) &&
            display.ColumnName == column.ColumnName[..^3] + "_" + path[1]);
    }

    /// <summary>在当前项目事务中保护仍会存在的下拉显示和排序字段。</summary>
    internal static Task RequireUnusedColumnAsync(SqlRowStore store, long project, long tableId,
        string columnName, long? deletedColumn, CancellationToken token)
    {
        string[]? conditionFields = null;
        var tableKey = tableId.ToString(CultureInfo.InvariantCulture);
        return RequireUnreferencedAsync(store, project, async (source, definition) =>
        {
            if (definition.TableId.Length > 0 && definition.TableId != tableKey) return null;
            var usage = definition.NameField == columnName ? "显示" :
                ConfigurationSortRules.Fields(definition.Order).Any(field => ConfigurationSortRules.MatchesColumnName(columnName, field))
                    ? "排序" : null;
            if (usage is null && definition.Where.Length == 0 && definition.FixedWhere.Length == 0) return null;
            var target = await ResolveTargetAsync(store, project, source, definition, token);
            if (target.Id != tableKey) return null;
            if (usage is null)
            {
                var definitionText = await EffectiveWhereAsync(store, project, target, definition, token);
                if (definitionText.Length == 0) return null;
                conditionFields ??= ConfigurationPageQueryRules.QueryableColumns(target,
                    (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
                    { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
                    .Select(MetadataRepository.DecodeRow<ColumnMetadata>)).Select(column => column.ColumnName).ToArray();
                FixedConditionPlan plan;
                try { plan = FixedConditionPlan.Compile(definitionText, conditionFields); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return null; }
                if (!plan.Fields.Contains(columnName, StringComparer.Ordinal)) return null;
                usage = "附加条件";
            }
            return $"下拉{usage}字段 {columnName}";
        }, token, deletedColumn: deletedColumn);
    }

    /// <summary>保护显式发布到实际目标页的下拉显示字段，同表其他页可以独立调整。</summary>
    internal static Task RequireUnusedPageDisplayAsync(SqlRowStore store, long project, long pageId, long tableId,
        string columnName, CancellationToken token)
    {
        var pageKey = pageId.ToString(CultureInfo.InvariantCulture);
        var tableKey = tableId.ToString(CultureInfo.InvariantCulture);
        return RequireUnreferencedAsync(store, project, async (source, definition) =>
        {
            if (definition.PageId != pageKey || definition.NameField != columnName) return null;
            var target = await ResolveTargetAsync(store, project, source, definition, token);
            return target.Id == tableKey ? $"下拉目标页面的显示字段 {columnName}" : null;
        }, token);
    }

    /// <summary>在软删前解析实际绑定，仅保护删除后仍存在的配置。</summary>
    internal static async Task RequireDeletableTargetAsync(SqlRowStore store, long project, long recordId, bool deletingTable,
        CancellationToken token)
    {
        var key = recordId.ToString(CultureInfo.InvariantCulture);
        var deletedPages = deletingTable
            ? (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
                { ["config_table_id"] = recordId, ["yz_project_id"] = project }, token)).Select(row => SqlRowStore.Id(row)).ToHashSet()
            : new HashSet<long> { recordId };
        var subject = deletingTable ? "该下拉目标数据表" : "该下拉目标页面";
        await RequireUnreferencedAsync(store, project, async (source, definition) =>
        {
            if (!deletingTable && definition.PageId != key) return null;
            if (deletingTable && definition.TableId.Length > 0 && definition.TableId != key) return null;
            var target = await ResolveTargetAsync(store, project, source, definition, token);
            return !deletingTable || target.Id == key ? subject : null;
        }, token, deletedTable: deletingTable ? recordId : null, deletedPages: deletedPages);
    }

    /// <summary>活动表级控件及其覆盖共用项目锁和匹配规则，跳过随操作一起移除的引用。</summary>
    private static async Task RequireUnreferencedAsync(SqlRowStore store, long project,
        Func<ColumnMetadata, Definition, Task<string?>> resolveSubject, CancellationToken token, long? deletedColumn = null,
        long? deletedTable = null, IReadOnlySet<long>? deletedPages = null)
    {
        var projectFilter = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var controls = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(projectFilter)
            { ["control_kind"] = "List" }, token))
            .Where(row => SqlRowStore.Id(row) != deletedColumn && SqlRowStore.Id(row, "config_table_id") != deletedTable)
            .ToDictionary(row => SqlRowStore.Id(row), MetadataRepository.DecodeRow<ColumnMetadata>);
        foreach (var control in controls.Values)
            if (await ReferenceSubjectAsync(control, null) is { } subject)
                throw new BusinessRuleException($"字段 {control.ColumnName} 正在使用{subject}，请先调整引用。");

        foreach (var ids in controls.Keys.Order().Chunk(1000))
        {
            var fields = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", ids, projectFilter, token);
            foreach (var field in fields)
            {
                if (deletedPages?.Contains(SqlRowStore.Id(field, "config_page_id")) == true) continue;
                var detail = SqlRowStore.Text(field, "control_detail");
                if (!string.IsNullOrWhiteSpace(detail) &&
                    await ReferenceSubjectAsync(controls[SqlRowStore.Id(field, "config_column_id")], detail) is { } subject)
                    throw new BusinessRuleException($"页面 {SqlRowStore.Text(field, "config_page_id")} 的字段覆盖正在使用{subject}，请先调整引用。");
            }
        }

        // 旧的无效配置由配置保存和生成报告，不能以坏声明阻止无关目标字段的修改。
        async Task<string?> ReferenceSubjectAsync(ColumnMetadata source, string? overlay)
        {
            try
            {
                return ReadDefinition(source, overlay) is { } definition ? await resolveSubject(source, definition) : null;
            }
            catch (BusinessRuleException) { return null; }
        }
    }

    /// <summary>保存和引用保护共用控件及覆盖的实际合并规则。</summary>
    private static Definition? ReadDefinition(ColumnMetadata source, string? pageDetail)
    {
        JsonElement original;
        JsonElement overlay;
        string tableId, tableName, pageId, nameField, order, where, fixedWhere;
        var linkedPage = source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        try
        {
            original = Read(source.ControlDetail);
            overlay = Read(pageDetail);
            if (original.TryGetProperty("catalog", out _) || overlay.TryGetProperty("catalog", out _))
            {
                RequireTemplateCatalog(source, original, overlay, pageDetail);
                return null;
            }

            string Effective(string key, string fallback = "") => First(Scalar(overlay, key), Scalar(original, key), fallback);
            tableId = Effective("tableId", source.LinkConfigTableId);
            tableName = Effective("table");
            pageId = First(Scalar(overlay.TryGetProperty("pageId", out _) ? overlay : original, "pageId"), linkedPage);
            nameField = Effective("nameField", "name");
            // 原固定候选允许显式清空控件排序，数据库字段缺省时仍沿用目标页。
            order = Scalar(overlay.TryGetProperty("orderBy", out _) ? overlay : original, "orderBy");
            where = ProjectScopedSingleRelationTarget.EffectiveListWhereSql(original, overlay, fixedQuery: false);
            fixedWhere = ProjectScopedSingleRelationTarget.EffectiveListWhereSql(original, overlay, fixedQuery: true);
        }
        catch (Exception error) when (error is JsonException || error is InvalidOperationException and not BusinessRuleException)
        {
            throw new BusinessRuleException("下拉列表控件明细必须为合法的 JSON 对象，已知配置项须为有效标量。");
        }

        if (!MetadataValidation.IsIdentifier(nameField))
            throw new BusinessRuleException("下拉列表显示字段必须为有效的数据库字段名。");
        if (!MetadataValidation.IsSortExpression(order))
            throw new BusinessRuleException("下拉列表排序只能填写字段名及可选的 ASC 或 DESC。");
        return new(tableId, tableName, pageId, nameField, order, where, fixedWhere);
    }

    /// <summary>仅在显式清空覆盖会导致两种候选模式不同的时候读取项目类型。</summary>
    private static async Task<string> EffectiveWhereAsync(SqlRowStore store, long project, TableMetadata target,
        Definition definition, CancellationToken token)
    {
        if (definition.Where == definition.FixedWhere) return definition.Where;
        if (target is { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 }) return definition.FixedWhere;
        var tables = await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
            { ["yz_project_id"] = project }, token);
        var catalog = new MetadataCatalog { ConfigTables = tables.Select(MetadataRepository.DecodeRow<TableMetadata>).ToList() };
        return ProjectScopedSingleRelationTarget.UsesFixedListCandidates(catalog) ? definition.FixedWhere : definition.Where;
    }

    /// <summary>依据原表、页面或旧外键前缀确定实际目标，不能借用同名字段的其它表。</summary>
    private static async Task<TableMetadata> ResolveTargetAsync(SqlRowStore store, long project,
        ColumnMetadata source, Definition definition, CancellationToken token)
    {
        var (tableId, tableName, pageId, _, _, _, _) = definition;
        long? pageTable = null;
        if (pageId.Length > 0)
        {
            var page = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            {
                ["id"] = Id(pageId, "目标页面"), ["yz_project_id"] = project
            }, token)).SingleOrDefault();
            if (page is null) throw new BusinessRuleException("下拉列表目标页面不存在或不属于当前项目。");
            pageTable = SqlRowStore.Id(page, "config_table_id");
        }

        var filters = new Dictionary<string, object?> { ["yz_project_id"] = project };
        if (tableId.Length > 0) filters["id"] = Id(tableId, "目标数据表");
        else if (tableName.Length == 0 && pageTable is long id) filters["id"] = id;
        else
        {
            var targetName = First(tableName, MetadataNames.LegacySingleTargetName(source));
            if (!MetadataValidation.IsIdentifier(targetName))
                throw new BusinessRuleException("下拉列表配置缺少有效目标数据表。");
            filters["table_name"] = targetName;
        }

        var targets = await store.ReadForUpdateAsync("config_table", filters, token);
        if (targets.Count != 1)
            throw new BusinessRuleException("下拉列表目标数据表不存在、不属于当前项目或无法唯一确定。");

        var target = MetadataRepository.DecodeRow<TableMetadata>(targets[0]);
        var targetId = SqlRowStore.Id(targets[0]);
        if ((tableName.Length > 0 && tableName != target.TableName) ||
            (source.LinkConfigTableId.Length > 0 && source.LinkConfigTableId != target.Id))
            throw new BusinessRuleException("下拉列表目标数据表与关联声明不一致。");
        if (pageTable is not null && pageTable != targetId)
            throw new BusinessRuleException("下拉列表目标页面不属于已声明的目标数据表。");

        return target;
    }

    /// <summary>排序格式已经校验。每段排序须在同一目标表解析为唯一的生成字段。</summary>
    private static void RequireOrderFields(TableMetadata target, ColumnMetadata[] columns, string order)
    {
        if (string.IsNullOrWhiteSpace(order)) return;
        var declared = RelationStorageColumns.Expand(target, columns).Where(column => column.IsVirtualColumn == 0).ToArray();
        ConfigurationSortRules.RequireFields(declared, order, "下拉列表");
    }

    /// <summary>版本目录须使用平台版本字段的固定声明，不按普通关系查库。</summary>
    private static void RequireTemplateCatalog(ColumnMetadata source, JsonElement original, JsonElement overlay, string? pageDetail)
    {
        static bool Valid(JsonElement detail) =>
            detail.EnumerateObject().Count() == 2 &&
            Scalar(detail, "catalog") == TemplateVersionCatalog.CatalogId &&
            Scalar(detail, "nameField") == "name";
        var joined = source.Extra.GetValueOrDefault("isJoinColumn");
        if (source.Id != TemplateVersionCatalog.VersionColumnId || source.ConfigTableId != TemplateVersionCatalog.ProjectTableId ||
            source.ColumnName != "yz_yzp_version_id" || source.LogicalType != "int64" || source.IsVirtualColumn != 0 ||
            joined.ValueKind == JsonValueKind.True || joined.ToString() == "1" || source.LinkConfigTableId.Length > 0 ||
            source.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length > 0 ||
            !Valid(original) || !string.IsNullOrWhiteSpace(pageDetail) && !Valid(overlay))
            throw new BusinessRuleException("下拉列表固定版本目录与平台版本字段声明不一致。");
    }

    private static long Id(string value, string label) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == value
            ? id : throw new BusinessRuleException("下拉列表" + label + "标识无效。");

    private static string First(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    private static JsonElement Read(string? text)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            root.EnumerateObject().DistinctBy(property => property.Name, StringComparer.Ordinal).Count() != root.EnumerateObject().Count())
            throw new InvalidOperationException("控件明细必须为无重复键的对象。");
        return root.Clone();
    }

    private static string Scalar(JsonElement detail, string key)
    {
        if (!detail.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return "";
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
            throw new InvalidOperationException("已知配置必须为标量。");
        return value.ToString();
    }
}
