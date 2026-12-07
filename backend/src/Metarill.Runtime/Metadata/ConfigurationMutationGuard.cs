using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

/// <summary>平台配置聚合统一先锁真实项目，避免生成 CRUD 先锁对象再等待工作台项目锁。</summary>
public sealed class ConfigurationMutationGuard(SqlRowStore store, MetadataRegistry registry, HttpRuntimeAuthorization authorization, SecurityRealmMutationGuard security) : IRecordMutationGuard
{
    // 联接标志本身会改变字段的读取路径，单独切换时也要复核实际消费者。
    private static readonly string[] JoinPlanFields =
        ["control_kind", "control_detail", "column_full_name", "join_table", "link_config_table_id", "link_config_page_id",
            "column_type", "logical_type", "is_join_column"];

    // 开放写入会把原只读页加入名称副本的来源范围，须和父级及字典条件一并校验。
    private static readonly string[] JoinPageFields =
        ["where_sql", "exact_data_manage_match_field", "type", "yz_admin_type_id", "config_table_id", .. ReadOnlyViewPagePolicy.WriteActionFields];

    private static readonly HashSet<string> ConfigurationTables = new(StringComparer.Ordinal)
    {
        "config_table", "config_column", "config_page", "config_custom_page", "config_page_column", "config_button",
        "config_child", "config_index", "config_index_column", "config_menu", "yz_admin_type"
    };

    /// <summary>只处理已发布平台配置页，按真实认证项目加锁，跨库或伪造身份在首次对象访问前拒绝。</summary>
    public async Task BeforeMutationAsync(RecordMutationPreparation preparation, CancellationToken cancellationToken = default)
    {
        var page = registry.Platform.ConfigPages.SingleOrDefault(candidate => candidate.Id == preparation.PageId);
        if (page is null) return;
        var table = registry.Platform.ConfigTables.Single(candidate => candidate.Id == page.ConfigTableId);
        if (table.TableName != preparation.TableName) throw new UnauthorizedAccessException("准备页面与配置表不一致。");
        if (!ConfigurationTables.Contains(table.TableName)) return;
        if(table.TableName=="yz_admin_type")
        {
            // 安全协调器必须排在此守卫前；复用其真实页权和项目/后台锁，不再先锁workspace或加超级门槛。
            security.RequirePrepared(preparation);return;
        }
        var actor = authorization.RequireAdministrator();
        if (actor != preparation.Actor) throw new UnauthorizedAccessException("准备身份与当前认证身份不一致。");
        authorization.RequirePagePermission(page.Id, preparation.Operation switch
        {
            RecordMutationOperation.Create => "create", RecordMutationOperation.Update => "update", RecordMutationOperation.Delete => "delete",
            RecordMutationOperation.Copy => "copy", RecordMutationOperation.Import => "import", _ => throw new InvalidOperationException("准备操作类型无效。")
        });
        if (preparation.Transaction is null || preparation.Transaction.Connection is null || !ReferenceEquals(preparation.Transaction, store.Session.CurrentTransaction))
            throw new InvalidOperationException("配置准备守卫必须使用平台写入的同一连接及事务。");
        if (!long.TryParse(actor.ProjectId, NumberStyles.None, CultureInfo.InvariantCulture, out var project) || project <= 0)
            throw new UnauthorizedAccessException("当前项目标识无效。");
        if ((await store.ReadForUpdateAsync("yz_project", new Dictionary<string, object?> { ["id"] = project }, cancellationToken)).Count != 1)
            throw new UnauthorizedAccessException("当前项目不存在。");
    }

    /// <summary>平台配置写入前比较原事务锁定的值和合并值，保护已发布的存储及页面引用。</summary>
    public Task BeforeWriteAsync(RecordMutationValidation validation, CancellationToken cancellationToken = default)
    {
        if (validation.TableName == "config_custom_page" &&
            registry.Platform.ConfigPages.Any(page => page.Id == validation.PageId && page.ConfigTableId == "2062361618091741184"))
            return ValidateCustomPageAsync(validation, cancellationToken);
        if (validation.TableName == "config_button" && registry.Platform.ConfigPages.Any(page =>
            page.Id == validation.PageId && page.ConfigTableId == "1675764388766908417"))
            return ValidateCustomButtonAsync(validation, cancellationToken);
        if (validation.TableName == "config_page_column" &&
            registry.Platform.ConfigPages.Any(page => page.Id == validation.PageId && page.ConfigTableId == "6218035521716224") &&
            (validation.Operation is RecordMutationOperation.Create or RecordMutationOperation.Copy or RecordMutationOperation.Delete ||
                validation.Operation == RecordMutationOperation.Update &&
                validation.SubmittedFields.Any(key => key is "is_in_grid" or "is_in_edit" or "config_page_id" or "config_column_id" or "control_detail")))
            return ValidateReferencedProjectionAsync(validation, cancellationToken);
        if (validation.TableName == "config_column" &&
            (validation.Operation == RecordMutationOperation.Delete || validation.Operation == RecordMutationOperation.Update &&
                (validation.SubmittedFields.Any(key => key is "column_name" or "config_table_id" or "is_virtual_column" or "precision" or "scale" or "column_length" or "is_db_not_null") ||
                    JoinPlanFields.Any(validation.SubmittedFields.Contains))) &&
            registry.Platform.ConfigPages.Any(page => page.Id == validation.PageId && page.ConfigTableId == "6217714881724416"))
            return ValidateReferencedColumnAsync(validation, cancellationToken);
        if (validation.Operation == RecordMutationOperation.Delete && (validation.TableName is "config_page" or "config_table") &&
            registry.Platform.ConfigPages.Any(page => page.Id == validation.PageId &&
                page.ConfigTableId == (validation.TableName == "config_table" ? "6191080026669056" : "6191173858623488")))
        {
            return ValidateRemovedTargetReferencesAsync(validation, cancellationToken);
        }
        if (validation.Operation != RecordMutationOperation.Update) return Task.CompletedTask;
        if (validation.TableName == "config_page" &&
            registry.Platform.ConfigPages.Any(page => page.Id == validation.PageId && page.ConfigTableId == "6191173858623488"))
            return ValidateReferencedPageAsync(validation, cancellationToken);
        if (validation.TableName != "config_table"
            || !registry.Platform.ConfigPages.Any(page => page.Id == validation.PageId && page.ConfigTableId == "6191080026669056"))
            return Task.CompletedTask;

        if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction)
            || !validation.OriginalScopeValues.TryGetValue("is_rongyu", out var original)
            || !validation.ScopeValues.TryGetValue("is_rongyu", out var current))
            throw new InvalidOperationException("缺少同事务的表配置存储模式快照，请重新生成平台服务。");
        if (!Equals(original, current))
            throw new ArgumentException("配置表首次保存后不能修改冗余模式，请新建配置表");
        if (validation.SubmittedFields.Contains("table_name"))
        {
            if (!validation.OriginalScopeValues.ContainsKey("table_name") || !validation.ScopeValues.ContainsKey("table_name"))
                throw new InvalidOperationException("缺少同事务的原表名快照，请重新生成平台服务。");
            var oldName = SqlRowStore.Text(validation.OriginalScopeValues, "table_name");
            var newName = SqlRowStore.Text(validation.ScopeValues, "table_name");
            MetadataValidation.RequireIdentifier(newName);
            return SynchronizeTableRenameAsync(
                long.Parse(validation.Actor.ProjectId, CultureInfo.InvariantCulture), validation.RecordId, oldName, newName, cancellationToken);
        }
        return Task.CompletedTask;
    }

    /// <summary>网页和 MCP 在项目锁内校验动作开关，不能关闭仍被角色使用的授权。</summary>
    private async Task ValidateCustomPageAsync(RecordMutationValidation validation, CancellationToken token)
    {
        if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction))
            throw new InvalidOperationException("自定义页面授权检查必须加入当前事务。");
        var update = validation.Operation == RecordMutationOperation.Update;
        var disabled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in CustomPagePermissionPolicy.Fields.Where(validation.SubmittedFields.Contains))
        {
            if (!validation.ScopeValues.TryGetValue(field, out var value) || value is not int flag || flag is not (0 or 1))
                throw new BusinessRuleException("页面动作开关必须为0或1。");
            if (!update) continue;
            if (!validation.OriginalScopeValues.TryGetValue(field, out var previous))
                throw new InvalidOperationException("缺少同事务的原动作开关快照，请重新生成平台服务。");
            if (flag == 0 && MetadataWorkbenchRules.StoredFlag(previous) == 1) disabled.Add(field);
        }
        var moving = update && SqlRowStore.Id(validation.OriginalScopeValues, "yz_admin_type_id") !=
            SqlRowStore.Id(validation.ScopeValues, "yz_admin_type_id");
        if (validation.Operation == RecordMutationOperation.Delete || moving)
            await ConfigurationCustomPageReferenceRules.RequireMovablePageAsync(store, validation.RecordId, token);
        else if (disabled.Count > 0)
            await ConfigurationCustomPageReferenceRules.RequireNoActionGrantAsync(store, validation.RecordId, disabled, token);
    }

    /// <summary>配置页与 MCP 共用按钮归属保护，避免已有授权 ID 被改绑到另一入口。</summary>
    private async Task ValidateCustomButtonAsync(RecordMutationValidation validation, CancellationToken token)
    {
        if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction) ||
            !validation.ScopeValues.ContainsKey("config_custom_page_id") ||
            ((validation.Operation is RecordMutationOperation.Update or RecordMutationOperation.Copy or RecordMutationOperation.Delete) &&
             !validation.OriginalScopeValues.ContainsKey("config_custom_page_id")))
            throw new InvalidOperationException("缺少同事务的按钮归属快照，请重新生成平台服务。");
        var previous = SqlRowStore.Id(validation.OriginalScopeValues, "config_custom_page_id");
        var current = SqlRowStore.Id(validation.ScopeValues, "config_custom_page_id");
        if (validation.Operation == RecordMutationOperation.Update && previous != current)
            throw new BusinessRuleException("已有按钮不能更换自定义页面关联，请新建按钮后调整授权。");
        if (validation.Operation == RecordMutationOperation.Copy && previous != current && previous > 0)
            throw new BusinessRuleException("复制自定义按钮必须保留原页面归属。");
        if (current == 0) return;
        var project = MetadataWorkbenchRules.ParseId(validation.Actor.ProjectId);
        var filters = new Dictionary<string, object?> { ["id"] = current, ["yz_project_id"] = project };
        if (validation.Operation == RecordMutationOperation.Delete)
        {
            await ConfigurationCustomPageReferenceRules.RequireDeletableButtonAsync(store, validation.RecordId, token);
            return;
        }
        if (SqlRowStore.Id(validation.ScopeValues, "config_page_id") != 0 || SqlRowStore.Id(validation.ScopeValues, "config_table_id") != 0)
            throw new BusinessRuleException("自定义按钮只能绑定一个自定义页面。");
        var page = (await store.ReadForUpdateAsync("config_custom_page", filters, token)).SingleOrDefault();
        if (page is null || SqlRowStore.Id(page, "yz_admin_type_id") == 0)
            throw new BusinessRuleException("按钮必须关联当前项目已确定后台的自定义页面。");
        filters["id"] = SqlRowStore.Id(page, "yz_admin_type_id");
        if ((await store.ReadForUpdateAsync("yz_admin_type", filters, token)).Count != 1)
            throw new BusinessRuleException("按钮关联的自定义页面后台无效。");
    }

    /// <summary>页面候选类型与查询范围同时改动时，两个检查都以同一事务的原有引用为准。</summary>
    private async Task ValidateReferencedPageAsync(RecordMutationValidation validation, CancellationToken token)
    {
        var original = validation.OriginalScopeValues;
        var current = validation.ScopeValues;
        var project = long.Parse(validation.Actor.ProjectId, CultureInfo.InvariantCulture);
        if (validation.SubmittedFields.Contains("type"))
        {
            RequireSnapshot("type");
            var previousMode = MetadataWorkbenchRules.StoredFlag(original["type"]);
            if (previousMode != MetadataWorkbenchRules.StoredFlag(current["type"]))
                await ConfigurationSelectionRules.RequireUnusedPageTypeAsync(store, project, validation.RecordId, previousMode, token);
        }
        var joinFields = JoinPageFields.Where(validation.SubmittedFields.Contains).ToArray();
        foreach (var field in joinFields) RequireSnapshot(field);
        var moving = validation.SubmittedFields.Contains("config_table_id") &&
            SqlRowStore.Id(original, "config_table_id") != SqlRowStore.Id(current, "config_table_id");
        if (moving || joinFields.Any(key => key is "where_sql" or "exact_data_manage_match_field"))
        {
            RequireSnapshot("where_sql");
            RequireSnapshot("exact_data_manage_match_field");
            if (moving)
            {
                // 换出时保护原表引用，换入时用新条件和归属检查目标表的唯一字典。
                await ValidateRemovedTargetReferencesAsync(validation, token);
                await ConfigurationCascadeRules.RequireMovedDictionaryPageAsync(store, project, validation.RecordId, current, token);
            }
            else
                await ConfigurationCascadeRules.RequireUnchangedDictionaryPageScopeAsync(store, project, validation.RecordId, original, current, token);
        }
        if (joinFields.Any(field => SqlRowStore.Text(original, field) != SqlRowStore.Text(current, field)))
            await ValidateJoinPageChangeAsync(project, validation.RecordId, current, joinFields, token);

        void RequireSnapshot(string key)
        {
            if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction) ||
                !original.ContainsKey(key) || !current.ContainsKey(key))
                throw new InvalidOperationException("缺少同事务的页面配置快照，请重新生成平台服务。");
        }
    }

    /// <summary>来源页和候选页都参与固定单值联接。候选按表发现，包含字段未显式绑定页的下拉。</summary>
    private async Task ValidateJoinPageChangeAsync(long project, long pageId, IReadOnlyDictionary<string, object?> current,
        IReadOnlyList<string> fields, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var rows = await store.ReadForUpdateAsync("config_column", scope, token);
        if (!rows.Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1)) return;
        var catalog = await ConfigurationJoinRules.ReadCatalogAsync(store, project, rows, token);
        var id = pageId.ToString(CultureInfo.InvariantCulture);
        var index = catalog.ConfigPages.FindIndex(page => page.Id == id);
        if (index < 0) return;

        var owner = catalog.ConfigPages[index].ConfigTableId;
        var tables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var destination = fields.Contains("config_table_id") ? SqlRowStore.Text(current, "config_table_id") : owner;
        var candidates = new[] { owner, destination }.Distinct(StringComparer.Ordinal)
            .SelectMany(table => ConfigurationJoinRules.FindPageConsumers(catalog, tables, table))
            .DistinctBy(column => column.Id).ToArray();
        if (candidates.Length == 0) return;

        scope["id"] = pageId;
        var existing = (await store.ReadForUpdateAsync("config_page", scope, token)).Single();
        foreach (var field in fields) existing[field] = current[field];
        var replacement = MetadataRepository.DecodeRow<PageMetadata>(existing);
        await ConfigurationJoinRules.LoadPlanInputsAsync(store, catalog, project, token);
        ConfigurationJoinRules.RequirePreservedPlans(catalog, tables, candidates, () => catalog.ConfigPages[index] = replacement, "页面配置修改");
    }

    /// <summary>先按旧字典名解析并同步目标，再同步来源变量。两组变更与表改名一起提交。</summary>
    private async Task SynchronizeTableRenameAsync(long project, long tableId, string oldName, string newName, CancellationToken token)
    {
        if (oldName == newName) return;
        await ConfigurationRelationTargetRename.SynchronizeAsync(store, project, tableId, oldName, newName, token);
        await ConfigurationRelationFormReferences.RenameOwnerSlotsAsync(store, project, tableId, oldName, newName, token);
    }

    /// <summary>目标离开当前目录前，从同一事务的当前读解析实际候选绑定。</summary>
    private async Task ValidateRemovedTargetReferencesAsync(RecordMutationValidation validation, CancellationToken token)
    {
        if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction))
            throw new InvalidOperationException("候选目标引用检查必须加入当前事务。");
        var project = long.Parse(validation.Actor.ProjectId, CultureInfo.InvariantCulture);
        var deletingTable = validation.TableName == "config_table";
        await ConfigurationListRules.RequireDeletableTargetAsync(store, project, validation.RecordId, deletingTable, token);
        await ConfigurationCheckboxRules.RequireDeletableTargetAsync(store, project, validation.RecordId, deletingTable, token);
        if (deletingTable) await ConfigurationCascadeRules.RequireUnusedTargetAsync(store, project, validation.RecordId, token);
        else await ConfigurationCascadeRules.RequireUnusedDictionaryPageAsync(store, project, validation.RecordId, token, deletingPage: true);
        var id = validation.RecordId.ToString(CultureInfo.InvariantCulture);
        await RequireUnusedRelationTargetAsync(project,
            new(deletingTable ? ConfigurationRelationReferenceKind.Table : ConfigurationRelationReferenceKind.Page, id),
            (deletingTable ? "表 " : "页面 ") + id, token);
    }

    /// <summary>从事务快照核对映射的可读性变化，保护原回执和唯一字典候选。</summary>
    private async Task ValidateReferencedProjectionAsync(RecordMutationValidation validation, CancellationToken token)
    {
        var original = validation.OriginalScopeValues;
        var current = validation.ScopeValues;
        var updatesOriginal = validation.Operation is RecordMutationOperation.Update or RecordMutationOperation.Delete;
        if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction) ||
            new[] { "config_page_id", "config_column_id", "is_in_grid", "is_in_edit" }.Any(key =>
                !current.ContainsKey(key) || updatesOriginal && !original.ContainsKey(key)))
            throw new InvalidOperationException("缺少同事务的页面字段可读快照，请重新生成平台服务。");
        var wasVisible = updatesOriginal && ConfigurationSelectionRules.PublishesDisplay(original);
        var willBeVisible = validation.Operation != RecordMutationOperation.Delete && ConfigurationSelectionRules.PublishesDisplay(current);
        var pageId = SqlRowStore.Id(original, "config_page_id");
        var columnId = SqlRowStore.Id(original, "config_column_id");
        var nextPageId = SqlRowStore.Id(current, "config_page_id");
        var nextColumnId = SqlRowStore.Id(current, "config_column_id");
        var project = long.Parse(validation.Actor.ProjectId, CultureInfo.InvariantCulture);
        var keepsDisplay = wasVisible && willBeVisible && pageId == nextPageId && columnId == nextColumnId;
        await RequirePreservedPageFieldJoinAsync(validation, project, wasVisible && !keepsDisplay, token);
        var replacement = validation.Operation != RecordMutationOperation.Delete && nextPageId == pageId
            ? current : null;
        // 功能表启用另一个父字段也会使现存控件失去唯一绑定，新增或跨页挂载先按目标详情复核。
        if (validation.Operation != RecordMutationOperation.Delete && ConfigurationFieldVisibilityRules.Edits(current) &&
            (!updatesOriginal || !ConfigurationFieldVisibilityRules.Edits(original) || nextPageId != pageId))
            await ConfigurationFunctionFormRules.CheckMappingAsync(store, project, nextPageId, validation.RecordId, current, token);
        if (keepsDisplay && (!ConfigurationFieldVisibilityRules.Edits(original) || ConfigurationFieldVisibilityRules.Edits(current)))
        {
            if (ConfigurationFieldVisibilityRules.Edits(original) && validation.SubmittedFields.Contains("control_detail") &&
                SqlRowStore.Text(original, "control_detail") != SqlRowStore.Text(current, "control_detail"))
                await ConfigurationFunctionFormRules.CheckMappingAsync(store, project, pageId, validation.RecordId, replacement, token);
            return;
        }
        if (wasVisible)
        {
            var functionForm = await ConfigurationFunctionFormRules.CheckMappingAsync(store, project, pageId, validation.RecordId, replacement, token);
            if (keepsDisplay) return;
            var buttons = (await ConfigurationButtonVisibilityRules.ReadAsync(store, project, [pageId], token))[pageId];
            var retained = await ConfigurationCascadeRules.RequireRetainedCrossTablePageDisplayAsync(store, project, pageId,
                new HashSet<long> { columnId },
                willBeVisible && pageId == nextPageId ? new HashSet<long> { nextColumnId } : null, token, buttons,
                replacementEditableColumn: replacement is not null && ConfigurationFieldVisibilityRules.Edits(replacement)
                    ? nextColumnId : null);
            if (!retained.Contains(columnId))
            {
                if (!functionForm)
                    await ConfigurationPageReadOnlyRules.RequireUnusedMappingAsync(store, project, pageId, columnId, token);
                await ConfigurationSelectionRules.RequireUnusedPageDisplayAsync(store, project, pageId, columnId, token);
            }
            if (!functionForm)
                await ConfigurationFieldVisibilityRules.RequireUnusedMappingAsync(store, project, pageId, columnId,
                    validation.RecordId, replacement, retained.Contains(columnId), buttons, token);
        }
        if (willBeVisible)
            await ConfigurationCascadeRules.RequireUniqueDictionaryProjectionAsync(store, project, nextPageId,
                new HashSet<long> { nextColumnId }, token,
                hiding: wasVisible && pageId == nextPageId ? new HashSet<long> { columnId } : null);
    }

    /// <summary>复核显式覆盖和继承表级字典的入口变化，从真实配置行保留未提交的字段。</summary>
    private async Task RequirePreservedPageFieldJoinAsync(RecordMutationValidation validation, long project,
        bool losesProjection, CancellationToken token)
    {
        var original = validation.OriginalScopeValues;
        var current = validation.ScopeValues;
        var update = validation.Operation == RecordMutationOperation.Update;
        var deleting = validation.Operation == RecordMutationOperation.Delete;
        if (validation.SubmittedFields.Contains("control_detail") &&
            (!current.ContainsKey("control_detail") || update && !original.ContainsKey("control_detail")))
            throw new InvalidOperationException("缺少同事务的控件覆盖快照，请重新生成平台服务。");

        var previousDetail = SqlRowStore.Text(original, "control_detail");
        var nextDetail = deleting ? "" : SqlRowStore.Text(current, "control_detail");
        if (update && new[] { "config_page_id", "config_column_id", "control_detail", "is_in_grid", "is_in_edit" }
            .All(field => SqlRowStore.Text(original, field) == SqlRowStore.Text(current, field))) return;
        if (string.IsNullOrWhiteSpace(previousDetail) && string.IsNullOrWhiteSpace(nextDetail))
        {
            var previousColumn = SqlRowStore.Id(original, "config_column_id");
            var nextColumn = SqlRowStore.Id(current, "config_column_id");
            var mappingChanged = !update || previousColumn != nextColumn ||
                SqlRowStore.Id(original, "config_page_id") != SqlRowStore.Id(current, "config_page_id");
            if (!mappingChanged && !losesProjection) return;
            var columns = new[] { previousColumn, nextColumn }.Where(id => id > 0).Distinct().ToArray();
            if (!await HasPageFieldJoinDependencyAsync(project, columns, mappingChanged,
                losesProjection ? previousColumn : null, token)) return;
        }

        var id = validation.RecordId.ToString(CultureInfo.InvariantCulture);
        PageColumnMetadata? replacement = null;
        if (!deleting)
        {
            var row = update
                ? (await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?>
                    { ["id"] = validation.RecordId, ["yz_project_id"] = project }, token)).Single()
                : new Dictionary<string, object?> { ["id"] = validation.RecordId, ["yz_project_id"] = project };
            foreach (var (field, value) in current) row[field] = value;
            replacement = MetadataRepository.DecodeRow<PageColumnMetadata>(row);
        }
        await ConfigurationJoinRules.RequirePageFieldChangesAsync(store, project,
            new Dictionary<string, PageColumnMetadata?> { [id] = replacement }, token);
    }

    /// <summary>仅重新检查失去发布映射的联接字段，或因映射增减而改变回填来源的全局冗余下拉。</summary>
    private async Task<bool> HasPageFieldJoinDependencyAsync(long project, IReadOnlyCollection<long> columnIds,
        bool mappingChanged, long? removedProjection, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var columns = await store.ReadForUpdateByIdsAsync("config_column", "id", columnIds, scope, token);
        if (columns.Any(row => SqlRowStore.Id(row) == removedProjection &&
                MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1)) return true;
        if (!mappingChanged) return false;
        var ownerIds = columns.Where(row => SqlRowStore.Text(row, "control_kind") == "List")
            .Select(row => SqlRowStore.Id(row, "config_table_id")).Where(id => id > 0).Distinct().ToArray();
        var tables = await store.ReadForUpdateByIdsAsync("config_table", "id", ownerIds, scope, token);
        return tables.Select(MetadataRepository.DecodeRow<TableMetadata>)
            .Any(table => table.IsRongyu == 1 && GlobalCrossTableTarget.Declared(table));
    }

    /// <summary>表字段失效前核对控件和页面查询，复用同一锁定的原值。</summary>
    private async Task ValidateReferencedColumnAsync(RecordMutationValidation validation, CancellationToken token)
    {
        var original = validation.OriginalScopeValues;
        var current = validation.ScopeValues;
        if (!ReferenceEquals(validation.Transaction, store.Session.CurrentTransaction) ||
            new[] { "config_table_id", "column_name", "is_virtual_column", "control_kind", "is_join_column" }.Any(key =>
                !original.ContainsKey(key) || !current.ContainsKey(key)))
            throw new InvalidOperationException("缺少同事务的表字段快照，请重新生成平台服务。");
        var deleting = validation.Operation == RecordMutationOperation.Delete;
        var wasVirtual = MetadataWorkbenchRules.StoredFlag(original["is_virtual_column"]) != 0;
        var isVirtual = MetadataWorkbenchRules.StoredFlag(current["is_virtual_column"]) != 0;
        var becomesJoined = !deleting && MetadataWorkbenchRules.StoredFlag(original["is_join_column"]) == 0 &&
            MetadataWorkbenchRules.StoredFlag(current["is_join_column"]) == 1;
        var changesIndexedStorage = !deleting && (!wasVirtual && isVirtual || becomesJoined);
        if ((deleting || changesIndexedStorage) &&
            (await store.ReadForUpdateAsync("config_index_column", new Dictionary<string, object?>
                { ["config_column_id"] = validation.RecordId }, token)).Count != 0)
            throw new BusinessRuleException(deleting ? "字段已被索引引用，请先调整或删除该索引。" : "字段已被索引引用，不能改为虚拟或联接字段。");
        var tableId = SqlRowStore.Id(original, "config_table_id");
        var name = SqlRowStore.Text(original, "column_name");
        var project = long.Parse(validation.Actor.ProjectId, CultureInfo.InvariantCulture);
        var removed = deleting || SqlRowStore.Id(current, "config_table_id") != tableId;
        var renamed = SqlRowStore.Text(current, "column_name") != name;
        var virtualFunctionField = (wasVirtual || !deleting && isVirtual) &&
            (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
                { ["id"] = tableId, ["yz_project_id"] = project }, token))
                .Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_function_table")) == 1);
        if (wasVirtual)
        {
            // 功能表会生成虚拟字段。依赖仍指向表单值，原实体表的虚拟字段沿用现有处理。
            if (!virtualFunctionField) return;
            await RetainFormRulesAsync(removed ? null : current, removed);
            if (removed || renamed)
                await ConfigurationRelationFormReferences.RequireUnusedAsync(store, project, tableId, name, token,
                    deletedControl: removed ? validation.RecordId : null);
            return;
        }
        var previousLinkedTable = SqlRowStore.Id(original, "link_config_table_id");
        var currentLinkedTable = SqlRowStore.Id(current, "link_config_table_id");
        var changesLinkedTable = validation.SubmittedFields.Contains("link_config_table_id") && currentLinkedTable != previousLinkedTable;
        if (removed || changesIndexedStorage || changesLinkedTable && previousLinkedTable > 0)
            await ConfigurationListRules.RequireUnusedFixedParentOwnerAsync(store, project, validation.RecordId, name, token);
        if (!deleting && !isVirtual)
        {
            if (becomesJoined || changesLinkedTable && currentLinkedTable > 0)
                await ConfigurationCascadeRules.RequireCompatibleParentBindingAsync(store, project, tableId, name,
                    becomesJoined, changesLinkedTable ? currentLinkedTable : 0, token);
            string? nodeRequirement = null;
            if (validation.SubmittedFields.Contains("is_db_not_null"))
            {
                if (!original.TryGetValue("is_db_not_null", out var previousNullability) ||
                    !current.TryGetValue("is_db_not_null", out var newNullability))
                    throw new InvalidOperationException("缺少同事务的字段非空快照，请重新生成平台服务。");
                if (MetadataWorkbenchRules.StoredFlag(previousNullability) == 1 &&
                    MetadataWorkbenchRules.StoredFlag(newNullability) != 1)
                    nodeRequirement = "非空约束";
            }
            if (validation.SubmittedFields.Contains("control_kind"))
            {
                var kind = SqlRowStore.Text(current, "control_kind");
                if (kind != SqlRowStore.Text(original, "control_kind") && !GlobalPhysicalRelationValue.SupportsScalarControl(kind))
                    nodeRequirement ??= "标量控件";
            }
            // 同次保存可同时改变非空与控件，只检查一次原本可生成的在用节点键。
            if (nodeRequirement is not null)
                await ConfigurationCascadeRules.RequireUsableNodeFieldAsync(store, project, tableId, name, nodeRequirement, token);
            await ValidateChangedColumnTypeAsync(validation, project, tableId, token);
            await ValidateJoinPlanChangeAsync(validation, project, token);
        }
        if (SqlRowStore.Text(original, "control_kind") is "CascadeTree" or "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" &&
            (deleting || validation.SubmittedFields.Any(key => key is "control_kind" or "control_detail" or
                "column_name" or "config_table_id" or "logical_type" or "column_type" or "is_virtual_column" or "is_join_column")))
            await ConfigurationPageQueryRules.RequireRetainedDerivedColumnsAsync(store, project, tableId, validation, token);
        if (!removed && !renamed && (!isVirtual || virtualFunctionField))
        {
            await RetainFormRulesAsync(current, removeConsumer: false);
            var kind = SqlRowStore.Text(current, "control_kind");
            if (kind is not ("Title" or "Tab") || MetadataWorkbenchRules.StoredFlag(current["is_join_column"]) == 1)
                return;
            // 解除原联接也可能把标题或页签转成纯布局，须按实际目标表的存储模式判断。
            var table = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
                { ["id"] = tableId, ["yz_project_id"] = project }, token)).SingleOrDefault();
            if (table is null) return;
            var target = MetadataRepository.DecodeRow<TableMetadata>(table);
            if (!MetadataStoragePolicy.IsLayoutField(target, kind, false) ||
                MetadataStoragePolicy.IsLayoutField(target, SqlRowStore.Text(original, "control_kind"),
                    MetadataWorkbenchRules.StoredFlag(original["is_join_column"]) == 1))
                return;
            // 非冗余表的纯布局字段不再提供固定父级查询需要的物理归属列。
            await ConfigurationListRules.RequireUnusedFixedParentOwnerAsync(store, project, validation.RecordId, name, token);
        }
        await RetainFormRulesAsync(null, removed);
        await ConfigurationSelectionRules.RequireUnusedColumnAsync(store, project, tableId, validation.RecordId, name, deleting, token);
        await ConfigurationListRules.RequireUnusedColumnAsync(store, project, tableId, name, deleting ? validation.RecordId : null, token);
        await ConfigurationCheckboxRules.RequireUnusedColumnAsync(store, project, tableId, name, deleting ? validation.RecordId : null, token);
        await ConfigurationCascadeRules.RequireUnusedTargetAsync(store, project, tableId, token, name,
            deletedColumn: deleting ? validation.RecordId : null);
        await ConfigurationPageQueryRules.RequireUnusedColumnAsync(store, project, tableId, name, token);
        await ConfigurationRelationFormReferences.RequireUnusedAsync(store, project, tableId, name, token,
            deletedControl: deleting ? validation.RecordId : null);
        await RequireUnusedRelationTargetAsync(project,
            new(ConfigurationRelationReferenceKind.Column, validation.RecordId.ToString(CultureInfo.InvariantCulture)), "字段 " + name, token);

        // 同一锁定字段和页面形状用于只读、按钮、显示和条件必填规则。
        async Task RetainFormRulesAsync(IReadOnlyDictionary<string, object?>? replacement, bool removeConsumer)
        {
            await ConfigurationFunctionFormRules.RequireRetainedColumnNamesAsync(store, project, tableId,
                validation.RecordId, original, replacement, token);
            await ConfigurationPageReadOnlyRules.RequireRetainedColumnAsync(store, project, tableId,
                validation.RecordId, original, replacement, token);
            await ConfigurationFieldVisibilityRules.RequireRetainedColumnAsync(store, project, tableId,
                validation.RecordId, original, replacement, removeConsumer, token);
        }
    }

    /// <summary>用锁定目录比较关联定义和类型的变更。原来可用的联接必须仍能读出声明的类型。</summary>
    private async Task ValidateJoinPlanChangeAsync(RecordMutationValidation validation, long project, CancellationToken token)
    {
        var keys = JoinPlanFields.Where(validation.SubmittedFields.Contains).ToArray();
        if (keys.Length == 0) return;
        var original = validation.OriginalScopeValues;
        var current = validation.ScopeValues;
        if (keys.Any(key => !original.ContainsKey(key) || !current.ContainsKey(key)))
            throw new InvalidOperationException("缺少同事务的关联定义快照，请重新生成平台服务。");
        if (keys.All(key => SqlRowStore.Text(original, key) == SqlRowStore.Text(current, key))) return;

        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var rows = await store.ReadForUpdateAsync("config_column", scope, token);
        if (!rows.Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1)) return;
        var existing = rows.SingleOrDefault(row => SqlRowStore.Id(row) == validation.RecordId);
        if (existing is null) return;

        var catalog = await ConfigurationJoinRules.ReadCatalogAsync(store, project, rows, token);
        var tables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var id = validation.RecordId.ToString(CultureInfo.InvariantCulture);
        var consumers = ConfigurationReferenceRules.FindRelationConsumers(catalog.ConfigColumns, tables,
            catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal),
            new(ConfigurationRelationReferenceKind.Column, id));
        var candidates = catalog.ConfigColumns.Where(column => consumers.Contains(column.Id) ||
            column.Id == id && ConfigurationReferenceRules.IsJoinColumn(column)).ToArray();
        if (candidates.Length == 0) return;

        var edited = new Dictionary<string, object?>(existing);
        foreach (var (key, value) in current) edited[key] = value;
        var replacement = MetadataRepository.DecodeRow<ColumnMetadata>(edited);
        await ConfigurationJoinRules.LoadPlanInputsAsync(store, catalog, project, token);
        ConfigurationJoinRules.RequirePreservedPlans(catalog, tables, candidates,
            () => catalog.ConfigColumns[catalog.ConfigColumns.FindIndex(column => column.Id == id)] = replacement, "字段配置修改");
    }

    /// <summary>在当前事务保护仍存续的消费者。整表删除会同时移除表内的引用。</summary>
    private async Task RequireUnusedRelationTargetAsync(long project, ConfigurationRelationReference target,
        string subject, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var columns = await store.ReadForUpdateAsync("config_column", scope, token);
        if (!columns.Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1 ||
            target.Kind != ConfigurationRelationReferenceKind.Column &&
            (SqlRowStore.Id(row, "link_config_table_id") > 0 || SqlRowStore.Id(row, "link_config_page_id") > 0))) return;
        var catalog = await ConfigurationJoinRules.ReadCatalogAsync(store, project, columns, token);
        var tables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var consumers = ConfigurationReferenceRules.FindRelationConsumers(catalog.ConfigColumns, tables,
            catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal), target);
        var dependent = catalog.ConfigColumns.Where(column => consumers.Contains(column.Id) &&
                (target.Kind != ConfigurationRelationReferenceKind.Table || column.ConfigTableId != target.Id))
            .OrderByDescending(ConfigurationReferenceRules.IsJoinColumn).FirstOrDefault();
        if (dependent is null && target.Kind == ConfigurationRelationReferenceKind.Page)
            dependent = await ConfigurationJoinRules.CheckPageRemovalAsync(store, catalog, tables, project, target.Id, token);
        if (dependent is not null)
        {
            var kind = ConfigurationReferenceRules.IsJoinColumn(dependent) ? "联接字段" : "关联字段";
            throw new BusinessRuleException($"{kind} {tables[dependent.ConfigTableId].TableName}.{dependent.ColumnName} 正在使用{subject}，请先调整引用。");
        }
    }

    /// <summary>按同事务归一后的字段类型复核已有级联引用、初始值和列容量。</summary>
    private async Task ValidateChangedColumnTypeAsync(RecordMutationValidation validation, long project, long tableId, CancellationToken token)
    {
        var original = validation.OriginalScopeValues;
        var current = validation.ScopeValues;
        var kind = SqlRowStore.Text(current, "control_kind");
        var clockChanged = (kind == "time") != (SqlRowStore.Text(original, "control_kind") == "time");
        var logicalSubmitted = validation.SubmittedFields.Contains("logical_type");
        var physicalSubmitted = validation.SubmittedFields.Contains("column_type");
        var decimalShapeSubmitted = validation.SubmittedFields.Contains("precision") || validation.SubmittedFields.Contains("scale");
        var length = SqlRowStore.Text(current, "column_length");
        var lengthChanged = validation.SubmittedFields.Contains("column_length") && length != SqlRowStore.Text(original, "column_length");
        if (!logicalSubmitted && !physicalSubmitted && !clockChanged && !decimalShapeSubmitted && !lengthChanged) return;
        if (!original.ContainsKey("logical_type") || !current.ContainsKey("logical_type") ||
            !original.ContainsKey("column_type") || !current.ContainsKey("column_type"))
            throw new InvalidOperationException("缺少同事务的字段类型快照，请重新生成平台服务。");

        var name = SqlRowStore.Text(current, "column_name");
        var logical = SqlRowStore.Text(current, "logical_type");
        var physical = SqlRowStore.Text(current, "column_type");
        var sameType = !clockChanged && logical == SqlRowStore.Text(original, "logical_type") &&
            physical == SqlRowStore.Text(original, "column_type");
        if (sameType && !(decimalShapeSubmitted && logical == "decimal") && !(lengthChanged && logical == "string")) return;
        // 功能表判定从当前所属表锁读，不能由提交的字段值授予参数类型例外。
        var functionParameter = name.EndsWith("_id", StringComparison.Ordinal) &&
            (logical == "int32" || physicalSubmitted) &&
            (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
            {
                ["id"] = SqlRowStore.Id(current, "config_table_id"), ["yz_project_id"] = project
            }, token)).Any(ConfigurationPageDefaults.IsFunctionTable);
        var parent = MetadataRepository.DecodeRow<ColumnMetadata>(new Dictionary<string, object?>(current));
        parent.Id = validation.RecordId.ToString(CultureInfo.InvariantCulture);
        var resolved = MetadataColumnTypePolicy.Resolve(name, logical, physical, false, logicalSubmitted,
            physicalSubmitted, allowTextCascadeLeaf: kind == "CascadeTree", allowInt32FormParameter: functionParameter,
            allowInt32CascadeParent: await ConfigurationCascadeRules.CanKeepInt32ParentAsync(store, project, parent, token),
            crossScalarIdentifierType: await ConfigurationJoinRules.ReadCrossScalarIdentifierTypeAsync(store, project, parent, token));
        if (SqlRowStore.Text(original, "logical_type") == "int64" && resolved != "int64")
            await ConfigurationListRules.RequireUnusedFixedParentOwnerAsync(store, project, validation.RecordId, name, token);
        var column = new ColumnMetadata { ColumnName = name, LogicalType = resolved, ColumnType = physical, ControlKind = kind, ColumnLength = length };
        if (resolved == "decimal")
        {
            if (!original.ContainsKey("precision") || !current.ContainsKey("precision") ||
                !original.ContainsKey("scale") || !current.ContainsKey("scale"))
                throw new InvalidOperationException("缺少同事务的小数字段精度快照，请重新生成平台服务。");
            var oldPrecision = ReadShape(original, "precision", column.Precision);
            var oldScale = ReadShape(original, "scale", column.Scale);
            column.Precision = ReadShape(current, "precision", column.Precision);
            column.Scale = ReadShape(current, "scale", column.Scale);
            if (sameType && oldPrecision == column.Precision && oldScale == column.Scale) return;
        }
        await ConfigurationCascadeRules.RequireCompatibleTargetTypeAsync(store, project, tableId, name,
            SqlRowStore.Text(original, "logical_type"), resolved, token);
        await ConfigurationPageInitialValueRules.RequireCompatibleAsync(store, project, tableId, validation.RecordId, column, token);

        static int ReadShape(IReadOnlyDictionary<string, object?> shape, string key, int fallback) =>
            Convert.ToInt32(shape[key] ?? fallback, CultureInfo.InvariantCulture);
    }
}
