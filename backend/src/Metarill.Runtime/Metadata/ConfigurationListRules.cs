using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal sealed record ListConfigurationTarget(TableMetadata Table, ColumnMetadata Display, ColumnMetadata[] Columns)
{
    public string NameField => Display.ColumnName;
}

/// <summary>原下拉配置保存时核对目标字段与附加条件，复杂逻辑路径由生成器按实际发布页校验。</summary>
internal static class ConfigurationListRules
{
    internal sealed record Definition(string TableId, string TableName, string PageId, string NameField, string Order,
        string Where, string FixedWhere, string? FixedParentOwnerId, string? FixedParentOwnerOverride,
        string? OptionDetailField, string? InheritedOptionDetailPageId)
    {
        /// <summary>仅以目标页指定字典时，实际表归属相同才继承辅助字段。</summary>
        internal string? OptionDetailForTable(string targetTableId, string? inheritedPageTableId) =>
            InheritedOptionDetailPageId is null || inheritedPageTableId == targetTableId ? OptionDetailField : null;

        /// <summary>表的显式标识优先，其次是目标页所属表，旧关联表名只在没有明确目标时使用。</summary>
        internal (string Id, string Name) TargetLookup(ColumnMetadata source, string? pageTableId)
        {
            if (TableId.Length > 0) return (TableId, "");
            if (TableName.Length > 0) return ("", TableName);
            return pageTableId is not null ? (pageTableId, "") : ("", MetadataNames.LegacySingleTargetName(source));
        }

        /// <summary>查表后仍要核对显式表名及源字段的关联声明。</summary>
        internal bool MatchesTable(ColumnMetadata source, TableMetadata target) =>
            (TableName.Length == 0 || TableName == target.TableName) &&
            (source.LinkConfigTableId.Length == 0 || source.LinkConfigTableId == target.Id);
    }

    /// <summary>固定归属只由表级下拉声明；页级覆盖不能引入另一条归属边。</summary>
    internal static Task RequireUnusedFixedParentOwnerAsync(SqlRowStore store, long project, long ownerColumnId,
        string columnName, CancellationToken token)
    {
        var key = ownerColumnId.ToString(CultureInfo.InvariantCulture);
        return ConfigurationControlReferences.RequireUnusedAsync(store, project, "List", (source, overlay) =>
            Task.FromResult(overlay is null && ReadDefinition(source, null)?.FixedParentOwnerId == key
                ? $"下拉固定父级归属字段 {columnName}" : null),
            token, deletedColumn: ownerColumnId);
    }

    /// <summary>解析表级及页面覆盖。仅受信任的模板版本目录无需业务目标表。</summary>
    internal static async Task<ListConfigurationTarget?> ValidateAsync(SqlRowStore store, long project,
        ColumnMetadata source, string? pageDetail, CancellationToken token, RelationConditionFormScope? formScope = null)
    {
        if (ReadDefinition(source, pageDetail) is not { } definition) return null;
        var target = await ResolveTargetAsync(store, project, source, definition, token);
        var (display, columns) = await ConfigurationSelectionRules.ReadDisplayFieldAsync(store, project, target,
            Id(target.Id, "目标数据表"), definition.NameField, "下拉列表", token, StringComparison.OrdinalIgnoreCase);
        if (await OptionDetailForTargetAsync(store, project, definition, target, token) is { } detail)
        {
            // 目标表已按当前项目解析，辅助字段不改变候选行的发布范围。
            try { _ = ListOptionDetailDefinition.Require(target, columns, detail); }
            catch (InvalidOperationException error) { throw new BusinessRuleException(error.Message); }
        }
        if (definition.FixedParentOwnerOverride is not null && definition.FixedParentOwnerOverride != definition.FixedParentOwnerId)
            throw new BusinessRuleException("页面下拉不能新增或替换字段的固定父级归属声明。");
        if (definition.FixedParentOwnerId is not null)
            await RequireFixedParentOwnerAsync(store, project, source, definition.FixedParentOwnerId, target, columns, token);
        var join = display.Extra.GetValueOrDefault("isJoinColumn");
        var joined = join.ValueKind == JsonValueKind.True || join.ToString() == "1";
        if (display.IsVirtualColumn != 0 || MetadataStoragePolicy.IsLayoutField(target, display.ControlKind, joined))
            throw new BusinessRuleException("下拉列表显示字段必须可读取：" + definition.NameField);
        if (GlobalCrossTableTarget.IsLogicalCrossName(target, columns, display.ColumnName))
            await ConfigurationCascadeRules.RequirePublishedGlobalCrossNameAsync(store, project,
                definition.PageId.Length == 0 ? null : Id(definition.PageId, "目标页面"), target, columns, display.ColumnName,
                "下拉目标页面未开放读取显示字段：" + display.ColumnName, token);
        else if (definition.PageId.Length > 0)
        {
            var pageId = Id(definition.PageId, "目标页面");
            var storedGlobal = ConfigurationCascadeRules.IsStoredGlobalCrossName(target, columns, display.ColumnName) &&
                await ConfigurationCascadeRules.HasPublishedStoredGlobalDictionaryAsync(store, project, pageId, target, token);
            var projected = storedGlobal
                ? await ConfigurationCascadeRules.PublishesCrossTableFieldAsync(store, project, pageId, target, columns,
                    display.ColumnName, token, verifiedStoredGlobal: true)
                : MayHaveGeneratedDisplayProjection(target, display, columns, joined);
            if (!projected)
                await ConfigurationSelectionRules.RequirePageDisplayProjectionAsync(store, project, pageId,
                    display, "下拉目标页面未开放读取显示字段：" + display.ColumnName, token);
        }
        RequireOrderFields(target, columns, definition.Order);
        var condition = await EffectiveWhereAsync(store, project, target, definition, token);
        if (condition.Length > 0)
            await ConfigurationRelationConditions.RequireValidAsync(store, project, target,
                ConfigurationPageQueryRules.QueryableColumns(target, columns), source, "下拉列表", condition, token, formScope);
        return new(target, display, columns);
    }

    /// <summary>保存时锁定实际归属列及两端父表。具体页面采用的父范围继续由发布时的固定查询计划证明。</summary>
    private static async Task RequireFixedParentOwnerAsync(SqlRowStore store, long project, ColumnMetadata source,
        string declaration, TableMetadata target, ColumnMetadata[] targetColumns, CancellationToken token)
    {
        if (!FixedListParentOwner.TryGetId(declaration, out var ownerId))
            throw new BusinessRuleException("下拉固定父级归属必须填写有效的字段字符串 ID。");
        var row = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["id"] = ownerId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (row is null) throw new BusinessRuleException("下拉固定父级归属字段不存在或不属于当前项目。");
        var owner = MetadataRepository.DecodeRow<ColumnMetadata>(row);
        if (source.LinkConfigTableId != target.Id || owner.ConfigTableId == owner.LinkConfigTableId ||
            !FixedListParentOwner.TryGetId(owner.LinkConfigTableId, out var targetParentId))
            throw InvalidBinding();
        var sourceId = Id(source.ConfigTableId, "来源表");
        var sourceParentId = Id(owner.ConfigTableId, "来源父表");
        var tables = (await store.ReadForUpdateByIdsAsync("config_table", "id", new[] { sourceId, sourceParentId, targetParentId }.Distinct().ToArray(),
            new Dictionary<string, object?> { ["yz_project_id"] = project }, token))
            .Select(MetadataRepository.DecodeRow<TableMetadata>).ToDictionary(table => table.Id);
        if (!tables.TryGetValue(source.ConfigTableId, out var sourceTable) || !tables.TryGetValue(owner.ConfigTableId, out var sourceParent) ||
            !tables.TryGetValue(owner.LinkConfigTableId, out var targetParent) ||
            new[] { sourceTable, sourceParent, target, targetParent }.Any(table => table.IsView != 0 || table.IsFunctionTable != 0))
            throw InvalidBinding();

        var sourceParentStorage = await ReadStorageAsync(sourceParentId, sourceParent);
        var targetParentStorage = await ReadStorageAsync(targetParentId, targetParent);
        if (!FixedListParentOwner.IsStoredInteger(owner, sourceParentStorage) ||
            !HasProjectKey(sourceParentStorage) || !HasProjectKey(targetParentStorage) ||
            !HasParent(await ReadStorageAsync(sourceId, sourceTable), sourceParent.Id) ||
            !HasParent(MetadataStoragePolicy.Compile(target, targetColumns), targetParent.Id))
            throw InvalidBinding();

        async Task<MetadataStoragePlan> ReadStorageAsync(long tableId, TableMetadata table) => MetadataStoragePolicy.Compile(table,
            (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
                { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
            .Select(MetadataRepository.DecodeRow<ColumnMetadata>));

        static bool HasProjectKey(MetadataStoragePlan storage) => storage.PhysicalColumns.Any(column =>
            column.ColumnName == "yz_project_id" && FixedListParentOwner.IsStoredInteger(column, storage));
        static bool HasParent(MetadataStoragePlan storage, string parentId) => storage.PhysicalColumns.Any(column =>
            column.LinkConfigTableId == parentId && FixedListParentOwner.IsStoredInteger(column, storage));
        static BusinessRuleException InvalidBinding() => new("下拉固定父级归属需要实际来源父表、目标父表和匹配的物理单值整数外键。");
    }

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
            var isDisplay = definition.NameField.Equals(columnName, StringComparison.OrdinalIgnoreCase);
            var isOptionDetail = definition.OptionDetailField == columnName;
            var isSort = ConfigurationSortRules.ReferencesField(definition.Order, columnName, caseInsensitiveColumns: true);
            if (!isDisplay && !isOptionDetail && !isSort && definition.Where.Length == 0 && definition.FixedWhere.Length == 0) return null;
            var target = await ResolveTargetAsync(store, project, source, definition, token);
            if (target.Id != tableKey) return null;
            var usage = isDisplay ? "显示" :
                isOptionDetail && await OptionDetailForTargetAsync(store, project, definition, target, token) == columnName ? "辅助展示" :
                isSort ? "排序" : null;
            if (usage is null)
            {
                var definitionText = await EffectiveWhereAsync(store, project, target, definition, token);
                if (definitionText.Length == 0) return null;
                conditionFields ??= ConfigurationPageQueryRules.QueryableColumns(target,
                    (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
                    { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
                    .Select(MetadataRepository.DecodeRow<ColumnMetadata>)).Select(column => column.ColumnName).ToArray();
                if (!ConfigurationRelationConditions.ReferencesField(definitionText, conditionFields, columnName)) return null;
                usage = "附加条件";
            }
            return $"下拉{usage}字段 {columnName}";
        }, token, deletedColumn: deletedColumn);
    }

    /// <summary>目标改名沿表级或覆盖的实际原目标解析，固定模板目录没有业务目标。</summary>
    internal static async Task<TableMetadata?> ReadTargetAsync(SqlRowStore store, long project, ColumnMetadata source,
        string? overlay, CancellationToken token) =>
        ReadDefinition(source, overlay) is { } definition ? await ResolveTargetAsync(store, project, source, definition, token) : null;

    /// <summary>表单引用沿原下拉覆盖与普通／固定候选的清空语义识别。</summary>
    internal static async Task<string> ReadFormConditionAsync(SqlRowStore store, long project, ColumnMetadata source,
        string? overlay, CancellationToken token)
    {
        if (ReadDefinition(source, overlay) is not { } definition) return "";
        if (definition.Where == definition.FixedWhere) return definition.Where;
        var target = await ResolveTargetAsync(store, project, source, definition, token);
        return await EffectiveWhereAsync(store, project, target, definition, token);
    }

    /// <summary>按普通或固定候选的实际目标复核显示及查询引用。</summary>
    internal static Task RequireCompatibleColumnAsync(SqlRowStore store, long project,
        ConfigurationRelationConditionChange change, CancellationToken token) =>
        RequireUnreferencedAsync(store, project, async (source, definition) =>
        {
            if (definition.TableId.Length > 0 && definition.TableId != change.TableId &&
                !change.MayUseSource(source, definition.Where) && !change.MayUseSource(source, definition.FixedWhere)) return null;
            var unavailable = change.FindUnavailableProjection(definition.NameField, definition.Order, "下拉", source.ControlKind);
            var unavailableDetail = unavailable is null ? change.FindUnavailableOptionDetail(definition.OptionDetailField) : null;
            if (definition.Where.Length == 0 && definition.FixedWhere.Length == 0 && unavailable is null && unavailableDetail is null) return null;
            var target = await ResolveTargetAsync(store, project, source, definition, token);
            if (unavailableDetail is not null && await OptionDetailForTargetAsync(store, project, definition, target, token) is not null)
                unavailable = unavailableDetail;
            var condition = await EffectiveWhereAsync(store, project, target, definition, token);
            return await change.FindConflictAsync(source, target, condition, "下拉", unavailable);
        }, token);

    /// <summary>保护显式发布到实际目标页的下拉显示字段，同表其他页可以独立调整。</summary>
    internal static Task RequireUnusedPageDisplayAsync(SqlRowStore store, long project, long pageId, long tableId,
        string columnName, CancellationToken token) =>
        RequireAvailablePageDisplayAsync(store, project, pageId, tableId, [columnName], token);

    internal static Task RequireAvailablePageDisplayAsync(SqlRowStore store, long project, long pageId, long tableId,
        IReadOnlyCollection<string> names, CancellationToken token, bool implicitPage = false)
    {
        var pageKey = pageId.ToString(CultureInfo.InvariantCulture);
        var tableKey = tableId.ToString(CultureInfo.InvariantCulture);
        return RequireUnreferencedAsync(store, project, async (source, definition) =>
        {
            if ((definition.PageId != pageKey && !(implicitPage && definition.PageId.Length == 0)) ||
                !names.Contains(definition.NameField, StringComparer.OrdinalIgnoreCase)) return null;
            var target = await ResolveTargetAsync(store, project, source, definition, token);
            return target.Id == tableKey ? $"下拉目标页面的显示字段 {definition.NameField}" : null;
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

    /// <summary>下拉使用共享扫描，按原表级及页面规则解释目标。</summary>
    private static Task RequireUnreferencedAsync(SqlRowStore store, long project,
        Func<ColumnMetadata, Definition, Task<string?>> resolveSubject, CancellationToken token, long? deletedColumn = null,
        long? deletedTable = null, IReadOnlySet<long>? deletedPages = null) =>
        ConfigurationControlReferences.RequireUnusedAsync(store, project, "List", (source, overlay) =>
            ReadDefinition(source, overlay) is { } definition ? resolveSubject(source, definition) : Task.FromResult<string?>(null),
            token, deletedColumn, deletedTable, deletedPages);

    /// <summary>保存和引用保护共用控件及覆盖的实际合并规则。</summary>
    internal static Definition? ReadDefinition(ColumnMetadata source, string? pageDetail)
    {
        JsonElement original;
        JsonElement overlay;
        string tableId, tableName, pageId, nameField, order, where, fixedWhere;
        string? inheritedOptionDetailPageId = null;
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
            pageId = First(PageOverride(overlay) ?? Scalar(original, "pageId"), linkedPage);
            var basePageId = First(Scalar(original, "pageId"), linkedPage);
            if (basePageId.Length > 0 && pageId != basePageId &&
                First(Scalar(original, "tableId"), Scalar(original, "table"), source.LinkConfigTableId).Length == 0 &&
                !overlay.TryGetProperty(ListOptionDetailDefinition.Key, out _))
                inheritedOptionDetailPageId = basePageId;
            // 旧配置的主键显示沿用生成器对大小写和空白的判定。
            nameField = SelectionControlDetail.NormalizeNameField(Effective("nameField", "name"));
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
        var optionDetail = ReadOptionDetail(original, overlay);
        return new(tableId, tableName, pageId, nameField, order, where, fixedWhere,
            FixedListParentOwner.Read(original), FixedListParentOwner.Read(overlay), optionDetail,
            optionDetail is null ? null : inheritedOptionDetailPageId);
    }

    /// <summary>页面覆盖和表字段默认值走同一辅助字段校验及引用保护。</summary>
    private static string? ReadOptionDetail(JsonElement original, JsonElement overlay)
    {
        try { return ListOptionDetailDefinition.Resolve(original, overlay).Field; }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        { throw new BusinessRuleException("下拉辅助字段须为有效的数据库字段名。"); }
    }

    /// <summary>仅在显式清空覆盖会导致两种候选模式不同的时候读取项目类型。</summary>
    private static async Task<string> EffectiveWhereAsync(SqlRowStore store, long project, TableMetadata target,
        Definition definition, CancellationToken token)
    {
        if (definition.Where == definition.FixedWhere || UsesFixedTarget(target)) return definition.FixedWhere;
        var tables = await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
            { ["yz_project_id"] = project }, token);
        var catalog = new MetadataCatalog { ConfigTables = tables.Select(MetadataRepository.DecodeRow<TableMetadata>).ToList() };
        return EffectiveWhere(catalog, target, definition);
    }

    /// <summary>配置引用查询使用同一项目快照，沿用保存时按目标及项目选择的清空规则。</summary>
    internal static string EffectiveWhere(MetadataCatalog catalog, TableMetadata target, Definition definition) =>
        UsesFixedTarget(target) || ProjectScopedSingleRelationTarget.UsesFixedListCandidates(catalog)
            ? definition.FixedWhere : definition.Where;

    private static bool UsesFixedTarget(TableMetadata target) => target is { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 };

    /// <summary>依据原表、页面或旧外键前缀确定实际目标，不能借用同名字段的其它表。</summary>
    /// <summary>候选编辑器在只读快照内复用与配置保存相同的目标归属证明。</summary>
    internal static async Task<TableMetadata> ResolveTargetAsync(SqlRowStore store, long project,
        ColumnMetadata source, Definition definition, CancellationToken token, bool locking = true)
    {
        Task<List<Dictionary<string, object?>>> Read(string table, Dictionary<string, object?> filters) =>
            locking ? store.ReadForUpdateAsync(table, filters, token) : store.ReadAsync(table, filters, token);

        var pageTableId = definition.PageId.Length == 0 ? null :
            await ReadPageTableIdAsync(store, project, definition.PageId, token, locking) ??
                throw new BusinessRuleException("下拉列表目标页面不存在或不属于当前项目。");

        var (tableId, tableName) = definition.TargetLookup(source, pageTableId);
        var filters = new Dictionary<string, object?> { ["yz_project_id"] = project };
        if (tableId.Length > 0) filters["id"] = Id(tableId, "目标数据表");
        else
        {
            if (!MetadataValidation.IsIdentifier(tableName))
                throw new BusinessRuleException("下拉列表配置缺少有效目标数据表。");
            filters["table_name"] = tableName;
        }

        var targets = await Read("config_table", filters);
        if (targets.Count != 1)
            throw new BusinessRuleException("下拉列表目标数据表不存在、不属于当前项目或无法唯一确定。");

        var target = MetadataRepository.DecodeRow<TableMetadata>(targets[0]);
        if (!definition.MatchesTable(source, target))
            throw new BusinessRuleException("下拉列表目标数据表与关联声明不一致。");
        if (pageTableId is not null && pageTableId != target.Id)
            throw new BusinessRuleException("下拉列表目标页面不属于已声明的目标数据表。");

        return target;
    }

    /// <summary>只在继承范围依赖另一张目标页时读取其活动归属，仍使用当前项目的事务或只读快照。</summary>
    internal static async Task<string?> OptionDetailForTargetAsync(SqlRowStore store, long project, Definition definition,
        TableMetadata target, CancellationToken token, bool locking = true)
    {
        var inheritedPageTableId = definition.InheritedOptionDetailPageId is { } pageId
            ? await ReadPageTableIdAsync(store, project, pageId, token, locking) : null;
        return definition.OptionDetailForTable(target.Id, inheritedPageTableId);
    }

    private static async Task<string?> ReadPageTableIdAsync(SqlRowStore store, long project, string pageId,
        CancellationToken token, bool locking)
    {
        var filters = new Dictionary<string, object?>
        {
            ["id"] = Id(pageId, "目标页面"),
            ["yz_project_id"] = project
        };
        var pages = locking ? await store.ReadForUpdateAsync("config_page", filters, token) : await store.ReadAsync("config_page", filters, token);
        return pages.Count == 1 ? SqlRowStore.Id(pages[0], "config_table_id").ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>排序格式已经校验。每段排序须在同一目标表解析为唯一的生成字段。</summary>
    private static void RequireOrderFields(TableMetadata target, ColumnMetadata[] columns, string order)
    {
        if (string.IsNullOrWhiteSpace(order)) return;
        var declared = RelationStorageColumns.Expand(target, columns).Where(column => column.IsVirtualColumn == 0).ToArray();
        // 原 Java 下拉以物理列名绑定排序，旧配置可能使用大写或混合写法。
        ConfigurationSortRules.RequireFields(declared, order, "下拉列表", caseInsensitiveColumns: true);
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
            !Valid(original) || !JavaWhitespace.IsBlank(pageDetail) && !Valid(overlay))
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
        using var document = JsonDocument.Parse(JavaWhitespace.IsBlank(text) ? "{}" : text!);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            root.EnumerateObject().DistinctBy(property => property.Name, StringComparer.Ordinal).Count() != root.EnumerateObject().Count())
            throw new InvalidOperationException("控件明细必须为无重复键的对象。");
        return root.Clone();
    }

    /// <summary>候选请求仅提取目标页，保留省略与显式清空的区别。</summary>
    internal static string? ReadPageOverride(string? pageDetail)
    {
        try
        {
            return PageOverride(Read(pageDetail));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new BusinessRuleException("下拉列表页级明细必须为合法的 JSON 对象，目标页须为有效标量。");
        }
    }

    private static string? PageOverride(JsonElement detail) =>
        detail.TryGetProperty("pageId", out _) ? Scalar(detail, "pageId") : null;

    private static string Scalar(JsonElement detail, string key)
    {
        if (!detail.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return "";
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
            throw new InvalidOperationException("已知配置必须为标量。");
        return value.ToString();
    }
}
