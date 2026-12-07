using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>普通复选保存核对目标、显示和查询字段，候选范围由发布的生成计划执行。</summary>
internal static class ConfigurationCheckboxRules
{
    private const string ControlKind = "MultiCheckBoxDatabase";

    /// <summary>校验表级和有效页面定义，确保页面覆盖仍指向同一业务表。</summary>
    internal static async Task<TableMetadata?> ValidateAsync(SqlRowStore store, long project, TableMetadata owner,
        ColumnMetadata source, string? overlay, CancellationToken token, RelationConditionFormScope? formScope = null)
    {
        if (!source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) || source.LogicalType != "string")
            throw Error("来源必须为字符串 _ids 字段。");
        if (PlatformRoleCheckboxBinding.IsProtectedTable(owner))
        {
            RequireFixedRoles(owner, source, overlay);
            return null;
        }

        var (baseline, effective) = ReadDefinitions(source, overlay);
        if (!MetadataValidation.IsSortExpression(effective.OrderBy))
            throw Error("排序只能填写字段名及可选的 ASC 或 DESC。");

        var target = await ResolveEffectiveAsync(store, project, source, baseline, effective, token);
        var (display, columns) = await ConfigurationSelectionRules.ReadDisplayFieldAsync(store, project, target,
            Id(target.Id, "目标表"), effective.NameField, "数据库复选", token, StringComparison.OrdinalIgnoreCase);
        var displayName = display.ColumnName;
        var queryable = ConfigurationPageQueryRules.QueryableColumns(target, columns);
        if (!queryable.Any(column => column.Id == display.Id) || ArrayFieldControl.UsesJsonArray(display.LogicalType, display.ControlKind))
            throw Error("显示字段必须为实际可读取的单值字段：" + effective.NameField);
        // 页级简称在生成时必须从实际字典页读取，保存时先核对直接映射或级联投影。
        var dictionaryId = DictionaryPageId(source, effective);
        if (GlobalCrossTableTarget.IsLogicalCrossName(target, columns, displayName))
            await ConfigurationCascadeRules.RequirePublishedGlobalCrossNameAsync(store, project,
                dictionaryId.Length == 0 ? null : Id(dictionaryId, "目标页"), target, columns, displayName,
                "数据库复选目标页面未开放读取显示字段：" + displayName, token);
        else if (dictionaryId.Length > 0 && ConfigurationCascadeRules.CrossTableNames(columns).Contains(displayName, StringComparer.Ordinal))
        {
            var pageId = Id(dictionaryId, "目标页");
            var storedGlobal = await ConfigurationCascadeRules.HasPublishedStoredGlobalDictionaryAsync(store, project, pageId, target, token);
            if ((storedGlobal || ChangesDictionaryProjection(source, baseline, effective) &&
                    SupportsCrossTableAlias(owner) && SupportsCrossTableAlias(target)) &&
                !await ConfigurationCascadeRules.PublishesCrossTableFieldAsync(store, project, pageId, target, columns,
                    displayName, token, verifiedStoredGlobal: storedGlobal))
                await ConfigurationSelectionRules.RequirePageDisplayProjectionAsync(store, project, pageId, display,
                    "数据库复选目标页面未开放读取显示字段：" + displayName, token);
        }

        ConfigurationSortRules.RequireFields(queryable, effective.OrderBy, "数据库复选", caseInsensitiveColumns: true);
        await ConfigurationRelationConditions.RequireValidAsync(store, project, target, queryable, source, "数据库复选",
            effective.WhereSql, token, formScope);
        return target;
    }

    /// <summary>沿普通复选的实际表级及页面目标读取，固定平台角色走专用配置规则。</summary>
    internal static async Task<TableMetadata?> ReadTargetAsync(SqlRowStore store, long project, ColumnMetadata source,
        string? overlay, CancellationToken token)
    {
        if (source.Id == PlatformRoleCheckboxBinding.RoleColumn) return null;
        var (baseline, effective) = ReadDefinitions(source, overlay);
        return await ResolveEffectiveAsync(store, project, source, baseline, effective, token);
    }

    /// <summary>删除明确绑定的目标时，从现行定义排除随该操作消失的控制项。</summary>
    internal static async Task RequireDeletableTargetAsync(SqlRowStore store, long project, long recordId, bool deletingTable,
        CancellationToken token)
    {
        var key = recordId.ToString(CultureInfo.InvariantCulture);
        var deletedPages = deletingTable
            ? (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
                { ["config_table_id"] = recordId, ["yz_project_id"] = project }, token)).Select(row => SqlRowStore.Id(row)).ToHashSet()
            : new HashSet<long> { recordId };
        await RequireUnreferencedAsync(store, project, async (source, baseline, effective) =>
        {
            var current = TargetReferences(effective, source);
            if (!deletingTable && !current.PageIds.Contains(key, StringComparer.Ordinal)) return null;
            if (deletingTable && current.TableIds.Length > 0 && !current.TableIds.Contains(key, StringComparer.Ordinal)) return null;
            var target = await ResolveEffectiveAsync(store, project, source, baseline, effective, token);
            return deletingTable ? target.Id == key ? "该数据库复选目标表" : null : "该数据库复选目标页";
        }, token, deletedTable: deletingTable ? recordId : null, deletedPages: deletedPages);
    }

    /// <summary>保护活动复选使用的级联简称，以及全局字典页发布的表级层名。</summary>
    internal static async Task RequireRetainedCrossTableDisplayAsync(SqlRowStore store, long project, long pageId, TableMetadata dictionary,
        IReadOnlySet<string> names, CancellationToken token, bool implicitPage = false)
    {
        var logicalGlobal = dictionary.IsRongyu == 0 && GlobalCrossTableTarget.Declared(dictionary);
        var storedGlobal = await ConfigurationCascadeRules.HasPublishedStoredGlobalDictionaryAsync(store, project, pageId, dictionary, token);
        if (!SupportsCrossTableAlias(dictionary, logicalGlobal || storedGlobal)) return;
        var pageKey = pageId.ToString(CultureInfo.InvariantCulture);
        await RequireUnreferencedAsync(store, project, async (source, baseline, effective) =>
        {
            var selectedPage = DictionaryPageId(source, effective);
            if ((!logicalGlobal && !storedGlobal && !ChangesDictionaryProjection(source, baseline, effective)) ||
                !names.Contains(effective.NameField, StringComparer.OrdinalIgnoreCase) ||
                (selectedPage != pageKey && !(implicitPage && selectedPage.Length == 0))) return null;
            var target = await ResolveEffectiveAsync(store, project, source, baseline, effective, token);
            if (target.Id != dictionary.Id) return null;
            var owner = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
                { ["id"] = Id(source.ConfigTableId, "来源表"), ["yz_project_id"] = project }, token)).SingleOrDefault();
            return owner is not null && (storedGlobal ||
                SupportsCrossTableAlias(MetadataRepository.DecodeRow<TableMetadata>(owner), logicalGlobal))
                ? $"数据库复选字典页的显示字段 {effective.NameField}" : null;
        }, token, requireActivePageOwner: true);
    }

    /// <summary>已用的普通复选显示、排序及条件列须先解除实际目标表上的引用。</summary>
    internal static Task RequireUnusedColumnAsync(SqlRowStore store, long project, long tableId, string name, long? deletedColumn,
        CancellationToken token)
    {
        var key = tableId.ToString(CultureInfo.InvariantCulture);
        string[]? fields = null;
        return RequireUnreferencedAsync(store, project, async (source, baseline, effective) =>
        {
            var current = TargetReferences(effective, source);
            if (current.TableIds.Length > 0 && !current.TableIds.Contains(key, StringComparer.Ordinal)) return null;
            var usage = effective.NameField.Equals(name, StringComparison.OrdinalIgnoreCase) ? "显示" :
                ConfigurationSortRules.ReferencesField(effective.OrderBy, name, caseInsensitiveColumns: true) ? "排序" : null;
            if (usage is null && string.IsNullOrWhiteSpace(effective.WhereSql)) return null;
            var target = await ResolveEffectiveAsync(store, project, source, baseline, effective, token);
            if (target.Id != key) return null;
            if (usage is null)
            {
                var filter = new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project };
                fields ??= ConfigurationPageQueryRules.QueryableColumns(target, (await store.ReadForUpdateAsync("config_column", filter, token))
                    .Select(MetadataRepository.DecodeRow<ColumnMetadata>)).Select(column => column.ColumnName).ToArray();
                if (!ConfigurationRelationConditions.ReferencesField(effective.WhereSql, fields, name)) return null;
                usage = "附加条件";
            }
            return $"数据库复选{usage}字段 {name}";
        }, token, deletedColumn: deletedColumn);
    }

    /// <summary>普通复选按真实目标表校验有效显示及查询引用，固定角色走原专用流程。</summary>
    internal static Task RequireCompatibleColumnAsync(SqlRowStore store, long project,
        ConfigurationRelationConditionChange change, CancellationToken token) =>
        RequireUnreferencedAsync(store, project, async (source, baseline, effective) =>
        {
            var unavailable = change.FindUnavailableProjection(effective.NameField, effective.OrderBy, "数据库复选", source.ControlKind);
            if (string.IsNullOrWhiteSpace(effective.WhereSql) && unavailable is null) return null;
            var current = TargetReferences(effective, source);
            if (current.TableIds.Length > 0 && !current.TableIds.Contains(change.TableId, StringComparer.Ordinal) &&
                !change.MayUseSource(source, effective.WhereSql)) return null;
            var target = await ResolveEffectiveAsync(store, project, source, baseline, effective, token);
            return await change.FindConflictAsync(source, target, effective.WhereSql, "数据库复选", unavailable);
        }, token);

    /// <summary>共享活动控件扫描，固定账号角色的配置仍由专用流程处理。</summary>
    private static Task RequireUnreferencedAsync(SqlRowStore store, long project,
        Func<ColumnMetadata, DatabaseCheckboxDefinition, DatabaseCheckboxDefinition, Task<string?>> evaluate, CancellationToken token,
        long? deletedColumn = null, long? deletedTable = null, IReadOnlySet<long>? deletedPages = null,
        bool requireActivePageOwner = false) =>
        ConfigurationControlReferences.RequireUnusedAsync(store, project, ControlKind, async (source, overlay) =>
        {
            if (source.Id == PlatformRoleCheckboxBinding.RoleColumn) return null;
            var (baseline, effective) = ReadDefinitions(source, overlay);
            return await evaluate(source, baseline, effective);
        }, token, deletedColumn, deletedTable, deletedPages, requireActivePageOwner);

    /// <summary>普通复选的原格式及覆盖沿用 Core 解析，保留空值和四段格式。</summary>
    private static (DatabaseCheckboxDefinition Baseline, DatabaseCheckboxDefinition Effective) ReadDefinitions(ColumnMetadata source, string? overlay)
    {
        try
        {
            var baseline = DatabaseCheckboxDefinition.Parse(source.ControlDetail);
            return (baseline, baseline.WithPageOverride(overlay));
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
        {
            throw Error("控件明细无效，请检查原目标表、四段或 JSON 配置。");
        }
    }

    /// <summary>保存和引用保护都以有效绑定为准，页面覆盖必须与表级使用同一目标表。</summary>
    private static async Task<TableMetadata> ResolveEffectiveAsync(SqlRowStore store, long project, ColumnMetadata source,
        DatabaseCheckboxDefinition baseline, DatabaseCheckboxDefinition effective, CancellationToken token)
    {
        var original = TargetReferences(baseline, source);
        var current = TargetReferences(effective, source);
        var target = await ResolveTargetAsync(store, project, current, token);
        if ((!original.TableIds.SequenceEqual(current.TableIds) || !original.TableNames.SequenceEqual(current.TableNames) ||
                !original.PageIds.SequenceEqual(current.PageIds)) &&
            (await ResolveTargetAsync(store, project, original, token)).Id != target.Id)
            throw Error("页面覆盖必须沿用原目标表。");
        return target;
    }

    /// <summary>无效的历史目标交给配置校验提示，引用扫描可以继续核对其它控件。</summary>
    private static (string[] TableIds, string[] TableNames, string[] PageIds) TargetReferences(DatabaseCheckboxDefinition definition,
        ColumnMetadata source)
    {
        try { return definition.TargetReferences(source); }
        catch (InvalidOperationException) { throw Error("配置缺少明确目标表。"); }
    }

    /// <summary>固定账号角色字段按原协议保存，不进入普通候选表查找。</summary>
    private static void RequireFixedRoles(TableMetadata owner, ColumnMetadata source, string? overlay)
    {
        var linkedPage = source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        var joined = source.Extra.GetValueOrDefault("isJoinColumn");
        if (owner.Id != PlatformRoleCheckboxBinding.ManagerTable || owner.TableName != "yz_manager" ||
            source.Id != PlatformRoleCheckboxBinding.RoleColumn || source.ColumnName != "yz_role_ids" ||
            source.ColumnLength != "500" || source.IsVirtualColumn != 0 || joined.ValueKind == JsonValueKind.True || joined.ToString() == "1" ||
            source.ControlDetail != "yz_role" || !JavaWhitespace.IsBlank(overlay) && overlay != "yz_role" ||
            source.LinkConfigTableId is { Length: >0 } linkedTable && linkedTable != PlatformRoleCheckboxBinding.RoleTable ||
            linkedPage.Length > 0 && linkedPage != PlatformRoleCheckboxBinding.RolePage ||
            source.Extra.GetValueOrDefault("joinTable").ToString().Length > 0)
            throw Error("平台安全表只允许原账号角色复选配置。");
    }

    /// <summary>全部表名、表 ID 和页 ID 都要存在于同项目，并指向同一个活动目标表。</summary>
    private static async Task<TableMetadata> ResolveTargetAsync(SqlRowStore store, long project,
        (string[] TableIds, string[] TableNames, string[] PageIds) references, CancellationToken token)
    {
        var tableIds = references.TableIds.Select(value => Id(value, "目标表")).ToHashSet();
        foreach (var pageId in references.PageIds)
        {
            var page = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            {
                ["id"] = Id(pageId, "目标页"), ["yz_project_id"] = project
            }, token)).SingleOrDefault();
            if (page is null) throw Error("目标页不存在或不属于当前项目。");
            tableIds.Add(SqlRowStore.Id(page, "config_table_id"));
        }

        TableMetadata? target = null;
        if (tableIds.Count > 1) throw Error("目标表和目标页的声明不一致。");
        if (tableIds.Count == 1)
            target = await RequireTableAsync("id", tableIds.Single());

        foreach (var name in references.TableNames)
        {
            if (!MetadataValidation.IsIdentifier(name)) throw Error("目标表名称无效。");
            var declared = await RequireTableAsync("table_name", name);
            if (declared.TableName != name || target is not null && target.Id != declared.Id)
                throw Error("目标表名称与已声明的关系不一致。");
            target = declared;
        }

        if (target is null || target.IsFunctionTable == 1 || PlatformRoleCheckboxBinding.IsProtectedTable(target))
            throw Error("目标必须是普通业务数据表。");
        return target;

        async Task<TableMetadata> RequireTableAsync(string field, object value)
        {
            var tables = await store.ReadForUpdateAsync("config_table",
                new Dictionary<string, object?> { [field] = value, ["yz_project_id"] = project }, token);
            return tables.Count == 1 ? MetadataRepository.DecodeRow<TableMetadata>(tables[0])
                : throw Error("目标表不存在、不属于当前项目或无法唯一确定。");
        }
    }

    /// <summary>沿原复选的独立字典页设置及旧链接字段确定实际页。</summary>
    private static string DictionaryPageId(ColumnMetadata source, DatabaseCheckboxDefinition effective) =>
        effective.PageId.Length > 0 ? effective.PageId : source.Extra.GetValueOrDefault("linkConfigPageId").ToString();

    /// <summary>沿用名称但切换字典页时，实际发布的显示投影也随之改变。</summary>
    private static bool ChangesDictionaryProjection(ColumnMetadata source, DatabaseCheckboxDefinition baseline,
        DatabaseCheckboxDefinition effective) =>
        !effective.NameField.Equals(baseline.NameField, StringComparison.OrdinalIgnoreCase) ||
        DictionaryPageId(source, baseline) != DictionaryPageId(source, effective);

    private static bool SupportsCrossTableAlias(TableMetadata table, bool globalDictionary = false) =>
        table is { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 } &&
        (globalDictionary || !GlobalCrossTableTarget.Declared(table));

    private static long Id(string value, string label) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == value
            ? id : throw Error(label + "标识无效。");

    private static BusinessRuleException Error(string message) => new("数据库复选 " + message);
}
