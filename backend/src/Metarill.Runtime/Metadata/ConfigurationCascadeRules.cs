using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>校验级联定义及实体受管列，不重写输入或表级绑定。</summary>
internal static partial class ConfigurationCascadeRules
{
    internal sealed record DictionaryLevel(string Table, string NameField, string ParentField,
        (string Table, string Column)? PreviousBusinessKey);
    internal sealed record ManagedSlot(string Name, bool IsId, DictionaryLevel? Dictionary = null,
        (string Table, string Column)? BusinessKey = null);
    /// <summary>页面可清空覆盖以继承表级定义。显式设置须满足原自树或跨表的字段约束。</summary>
    internal static async Task ValidatePageOverrideAsync(string detail, ColumnMetadata column, TableMetadata owner,
        SqlRowStore store, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(detail)) return;
        if (column.LogicalType == "int32" && owner.IsFunctionTable == 0)
        {
            var node = await RequireInt32CascadeNodeAsync(store, owner, column.ColumnName, detail, token);
            if (CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is { } baseline)
            {
                if (node.Table != baseline.Table ||
                    !string.Equals(node.Key, baseline.Key, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(node.Parent, baseline.Parent, StringComparison.OrdinalIgnoreCase))
                    throw Error("INT 自树的页面设置必须沿用表级目标、节点键和父字段。");
            }
            else if (!CrossTableStorageColumns.KeepsDefinition(column.ControlDetail, detail, allowPageRoleAliases: true,
                allowPageNames: owner is { IsRongyu: 0, IsView: 0 }))
                throw Error("INT 跨表级联的页面设置必须沿用表级层位和节点键。");
        }
        var levels = ValidateDefinition(detail, column.ColumnName, column.LogicalType, allowInt32: true);
        if (owner is not { IsFunctionTable: 0, IsView: 0 } || levels.Count < 2) return;
        if (owner.IsRongyu == 0)
            await RequirePageNameOverrideScopeAsync(detail, column, owner, store, token);

        // 覆盖中的已有窄整型祖先依旧保存真实业务键，不能改用普通 BIGINT 主键。
        var slots = ManagedColumns(detail, column.ColumnName, column.LogicalType, allowInt32: true);
        var fields = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
        {
            ["yz_project_id"] = long.Parse(owner.YzProjectId, CultureInfo.InvariantCulture),
            ["config_table_id"] = long.Parse(owner.Id, CultureInfo.InvariantCulture),
            ["logical_type"] = "int32"
        }, token);
        foreach (var field in fields.Select(MetadataRepository.DecodeRow<ColumnMetadata>).Where(field =>
            field.Id != column.Id && slots.TryGetValue(field.ColumnName, out var slot) && slot.IsId))
            await ValidateManagedColumnAsync(field, slots, store, owner, persistLink: false, token);
    }

    /// <summary>按实际层位在配置事务内核对页级名称，多个共享控件之间的匹配继续在生成时统一验证。</summary>
    private static async Task RequirePageNameOverrideScopeAsync(string detail, ColumnMetadata column, TableMetadata owner,
        SqlRowStore store, CancellationToken token)
    {
        if (column.IsVirtualColumn != 0 || IsJoinColumn(column)) return;
        var baseline = CrossTableStorageColumns.DictionaryLevels(column);
        var effective = CrossTableStorageColumns.DictionaryLevels(column, detail);
        if (baseline.Count == 0 || baseline.Count != effective.Count) return;
        var changes = baseline.Zip(effective).Where(pair =>
            !pair.First.NameField.Equals(pair.Second.NameField, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (changes.Length == 0 ||
            !CrossTableStorageColumns.KeepsDefinition(column.ControlDetail, detail, allowPageRoleAliases: true, allowPageNames: true))
            return;

        var catalog = await ReadConditionCatalogAsync(store, long.Parse(owner.YzProjectId, CultureInfo.InvariantCulture), token);
        foreach (var (original, replacement) in changes)
        {
            var targets = catalog.ConfigTables.Where(table => table.TableName == original.Table).Take(2).ToArray();
            if (targets is [var target])
            {
                var fields = RelationStorageColumns.Expand(target,
                    catalog.ConfigColumns.Where(field => field.ConfigTableId == target.Id))
                    .ToLookup(field => field.ColumnName, StringComparer.OrdinalIgnoreCase);
                if (fields[original.NameField].Take(2).ToArray() is [var previous] &&
                    fields[replacement.NameField].Take(2).ToArray() is [var display] &&
                    CrossTableStorageColumns.DictionaryNameOverridePage(catalog, target, previous, display, original.ParentField) is not null)
                    continue;
            }
            throw Error($"页面名称字段 {original.Table}.{replacement.NameField} 须在原层使用的同一字典页开放。");
        }
    }

    /// <summary>功能表级联的回写字段沿原定义和有效页面覆盖，不依赖物理辅助列。</summary>
    internal static IReadOnlyList<string> FunctionFormOutputs(ColumnMetadata column, string? pageDetail)
    {
        if (IsJoinColumn(column)) return [];
        var detail = string.IsNullOrWhiteSpace(pageDetail) ? column.ControlDetail : pageDetail;
        if (string.IsNullOrWhiteSpace(detail)) return [];
        try
        {
            return ManagedColumns(detail, column.ColumnName, column.LogicalType, allowInt32: true).Keys
                .Where(field => !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(field)).ToArray();
        }
        catch (BusinessRuleException)
        {
            // 旧无效配置可修订，实际选值仍由候选和生成入口核对完整路径。
            return [];
        }
    }

    /// <summary>同步自树或跨表层的真实目标名，保留原层标识、存储前缀及标题。</summary>
    internal static string RenameTarget(string detail, ColumnMetadata source, string oldName, string newName)
    {
        if (ReadTargetNodes(detail, source) is not { } parsed) return detail;
        var (definition, crossTable, nodes) = parsed;
        var targets = nodes.Where(node => StringValue(node, "table") == oldName).ToArray();
        if (targets.Length == 0) return detail;
        var labels = crossTable && definition["labels"] is JsonObject configured &&
            configured.All(item => item.Value is null || item.Value.GetValueKind() == JsonValueKind.String)
            ? configured : null;
        var titles = labels is null ? [] : nodes.Select(node =>
        {
            var table = StringValue(node, "table")!;
            var key = NonblankValue(node, "key") ?? table;
            return (Node: node, Key: key, Title: ReadTitle(labels, key, table));
        }).ToArray();
        foreach (var target in targets)
        {
            if (crossTable)
            {
                if (JavaWhitespace.IsBlank(StringValue(target, "key"))) target["key"] = oldName;
                if (JavaWhitespace.IsBlank(StringValue(target, "columnPrefix"))) target["columnPrefix"] = oldName;
            }
            target["table"] = newName;
        }
        if (labels is not null)
        {
            // 旧标题可按表名回退。只固定显示会变化的层；层标识也可能是另一层的回退键。
            bool changed;
            do
            {
                changed = false;
                foreach (var (node, key, title) in titles)
                {
                    if (ReadTitle(labels, key, StringValue(node, "table")!) == title) continue;
                    labels[key] = title;
                    changed = true;
                }
                // 显式标题优先，每个唯一层标识至多改写一次。
            } while (changed);
        }
        var updated = definition.ToJsonString();
        ValidateDefinition(updated, source.ColumnName, source.LogicalType, allowInt32: true);
        return updated;

        static string ReadTitle(JsonObject labels, string key, string table) =>
            NonblankValue(labels, key) ?? NonblankValue(labels, table) ?? key;

        static string? NonblankValue(JsonObject obj, string key) =>
            obj[key] is JsonValue value && value.TryGetValue<string>(out var text) &&
            !JavaWhitespace.IsBlank(text) ? text : null;
    }

    /// <summary>字典或字段失效前检查仍会存在的级联定义，整表删除排除自身控件。</summary>
    internal static Task RequireUnusedTargetAsync(SqlRowStore store, long project, long tableId, CancellationToken token,
        string? columnName = null, long? deletedColumn = null) =>
        RequireUnusedTargetAsync(store, project, tableId, token, columnName, deletedColumn, (node, parentTable) =>
            columnName is null or "id" || ReferencesKeyOrParent(node, parentTable is not null, columnName) ||
            ReferencesName(node, columnName) ||
            ConfigurationSortRules.ReferencesField(StringValue(node, "orderBy") ?? "", columnName, caseInsensitiveColumns: true));

    /// <summary>父键必须仍是物理列；显式改绑时须指向自树本表或当前跨表层的上一级。</summary>
    internal static async Task RequireCompatibleParentBindingAsync(SqlRowStore store, long project, long tableId,
        string field, bool becomesJoined, long changedTargetId, CancellationToken token)
    {
        string? linkedTable = null;
        if (changedTargetId > 0)
        {
            var row = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
                { ["id"] = changedTargetId, ["yz_project_id"] = project }, token)).SingleOrDefault();
            if (row is not null) linkedTable = SqlRowStore.Text(row, "table_name");
        }

        await RequireUnusedTargetAsync(store, project, tableId, token, field, null, (node, parentTable) =>
            parentTable is not null && string.Equals(StringValue(node, "parentField"), field, StringComparison.OrdinalIgnoreCase) &&
            (becomesJoined || changedTargetId > 0 && linkedTable != parentTable));
    }

    /// <summary>按字段在级联中的实际用途保护已经支持的类型，允许继续使用合法的标量显示与父键。</summary>
    internal static Task RequireCompatibleTargetTypeAsync(SqlRowStore store, long project, long tableId,
        string columnName, string previous, string current, CancellationToken token)
    {
        // 两种类型都可用于级联，但 BIGINT 无法承载原文本键及其有意义的前导零。
        if (previous == "string" && current == "int64")
            return RequireRetainedTextCascadeStorageAsync(store, project, tableId, columnName, token);
        var losesKey = previous is ("string" or "int64") && current is not ("string" or "int64");
        var losesInt32Key = previous == "int32" && current is not ("string" or "int64" or "int32");
        var losesName = IsDisplayType(previous) && !IsDisplayType(current);
        var changesKeyRange = previous == "int32" && current is ("int64" or "string") ||
            previous == "int64" && current == "string";
        if (!losesKey && !losesInt32Key && !losesName)
            return changesKeyRange
                ? RequireRetainedNodeKeyRangeAsync(store, project, tableId, columnName, previous, current, token)
                : Task.CompletedTask;
        return RequireUnusedTargetAsync(store, project, tableId, token, columnName, null, (node, parentTable) =>
            (losesKey || losesInt32Key) && ReferencesKeyOrParent(node, parentTable is not null, columnName) ||
            losesName && ReferencesName(node, columnName));

        static bool IsDisplayType(string type) => type == "string" || MultiValueLabel.IsTyped(type);
    }

    /// <summary>按实际层位保护文本节点键的物理父字段和冗余／非冗余选值字段。</summary>
    private static async Task RequireRetainedTextCascadeStorageAsync(SqlRowStore store, long project, long tableId,
        string field, CancellationToken token)
    {
        var catalog = await ReadConditionCatalogAsync(store, project, token);
        var ownerId = tableId.ToString(CultureInfo.InvariantCulture);
        var owner = catalog.ConfigTables.SingleOrDefault(table => table.Id == ownerId);
        if (owner is not { IsView: 0, IsFunctionTable: 0 }) return;
        var stored = catalog.ConfigColumns.SingleOrDefault(column => column.ConfigTableId == owner.Id &&
            string.Equals(column.ColumnName, field, StringComparison.OrdinalIgnoreCase));
        if (stored is null || stored.IsVirtualColumn != 0 || IsJoinColumn(stored) ||
            ArrayFieldControl.UsesJsonArray(stored.LogicalType, stored.ControlKind)) return;

        var tables = catalog.ConfigTables.ToLookup(table => table.TableName, StringComparer.Ordinal);
        var activeTables = catalog.ConfigTables.Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree", (source, overlay) =>
            Task.FromResult(TextKeyReference(source, overlay ?? source.ControlDetail)), token, requireActivePageOwner: true);

        string? TextKeyReference(ColumnMetadata source, string detail)
        {
            if (!activeTables.Contains(source.ConfigTableId) || ReadTargetNodes(detail, source) is not { } path) return null;
            for (var index = 0; index < path.Nodes.Length; index++)
            {
                var node = path.Nodes[index];
                if (StringValue(node, "table") is not { Length: > 0 } targetName ||
                    StringValue(node, "idField") is not { Length: > 0 } key || key == "id") continue;
                // 跨表的物理父字段属于下一级，选值字段属于控件来源表的同一级。
                var child = path.CrossTable ? path.Nodes.ElementAtOrDefault(index + 1) : node;
                var parent = child is not null && StringValue(child, "table") == owner.TableName &&
                    string.Equals(StringValue(child, "parentField"), field, StringComparison.OrdinalIgnoreCase);
                var selection = source.ConfigTableId == owner.Id &&
                    string.Equals(SelectionStorageName(source, path.CrossTable, node, targetName), field, StringComparison.OrdinalIgnoreCase);
                if ((!parent && !selection) || tables[targetName].Count() != 1) continue;
                try
                {
                    var binding = CascadeTreeStorageColumns.ResolveNodeKey(catalog, tables[targetName].Single(), key);
                    if (binding.Key.LogicalType == "string" &&
                        (selection || MetadataStoragePolicy.ForTable(catalog, owner).IsPhysical(stored)))
                        return $"级联文本节点键 {targetName}.{binding.Key.ColumnName}，{owner.TableName}.{field} 需要保留文本类型";
                }
                catch (NotSupportedException)
                {
                    // 未能用于生成的历史定义继续交由配置入口修复。
                }
            }
            return null;
        }
    }

    /// <summary>数值节点键改型前，按原定义保护已能容纳该键的父列、存储槽及功能表参数。</summary>
    private static async Task RequireRetainedNodeKeyRangeAsync(SqlRowStore store, long project, long tableId,
        string field, string previous, string current, CancellationToken token)
    {
        var catalog = await ReadConditionCatalogAsync(store, project, token);
        var id = tableId.ToString(CultureInfo.InvariantCulture);
        var target = catalog.ConfigTables.SingleOrDefault(table => table.Id == id);
        if (target is null || ProvenNodeKeyName(catalog, target, field) is null) return;

        var owners = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var tables = catalog.ConfigTables.ToLookup(table => table.TableName, StringComparer.Ordinal);
        var columns = catalog.ConfigColumns.ToLookup(column => column.ConfigTableId, StringComparer.Ordinal);
        if (tables[target.TableName].Count() != 1) return;
        var subject = $"级联节点键 {target.TableName}.{field}（仍有不能容纳新类型的整数引用）";
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree", (source, overlay) =>
            Task.FromResult(LosesKeyRange(source, overlay ?? source.ControlDetail) ? subject : null),
            token, requireActivePageOwner: true);

        bool LosesKeyRange(ColumnMetadata source, string detail)
        {
            if (!owners.TryGetValue(source.ConfigTableId, out var owner) ||
                ReadTargetNodes(detail, source) is not { } parsed) return false;
            for (var index = 0; index < parsed.Nodes.Length; index++)
            {
                var node = parsed.Nodes[index];
                if (StringValue(node, "table") != target.TableName ||
                    !string.Equals(StringValue(node, "idField"), field, StringComparison.OrdinalIgnoreCase)) continue;
                // 自树的父列在同一级定义，跨表须检查下一层引用该节点的实际父列。
                var child = parsed.CrossTable ? parsed.Nodes.ElementAtOrDefault(index + 1) : node;
                if (child is not null && LosesParentKeyRange(child)) return true;
                var slot = SelectionStorageName(source, parsed.CrossTable, node, target.TableName);
                if (columns[owner.Id].Any(column => column.ColumnName == slot && Incompatible(column) &&
                    (owner.IsFunctionTable == 1 || MetadataStoragePolicy.ForTable(catalog, owner).IsPhysical(column))))
                    return true;
            }
            return false;
        }

        bool LosesParentKeyRange(JsonObject node)
        {
            if (StringValue(node, "table") is not { Length: > 0 } tableName ||
                StringValue(node, "parentField") is not { Length: > 0 } parent || tables[tableName].Count() != 1)
                return false;
            var table = tables[tableName].Single();
            if (table.IsFunctionTable != 0 || table.IsView != 0) return false;
            var column = columns[table.Id].FirstOrDefault(candidate =>
                string.Equals(candidate.ColumnName, parent, StringComparison.OrdinalIgnoreCase));
            return column is not null && Incompatible(column) && MetadataStoragePolicy.ForTable(catalog, table).IsPhysical(column);
        }

        bool Incompatible(ColumnMetadata column) =>
            CascadeTreeStorageColumns.CanStoreParentKey(column.LogicalType, previous) &&
            !CascadeTreeStorageColumns.CanStoreParentKey(column.LogicalType, current);
    }

    /// <summary>自树保存控件字段，跨表层级按原前缀约定保存独立选值。</summary>
    private static string SelectionStorageName(ColumnMetadata source, bool crossTable, JsonObject level, string targetName)
    {
        if (!crossTable) return source.ColumnName;
        var prefix = StringValue(level, "columnPrefix");
        return (JavaWhitespace.IsBlank(prefix) ? targetName : prefix) + "_id";
    }

    /// <summary>保存现有物理 INT 父列前，锁定实际自树或跨表定义并复核其所有上一级键。</summary>
    internal static async Task<bool> CanKeepInt32ParentAsync(SqlRowStore store, long project,
        ColumnMetadata field, CancellationToken token)
    {
        // 只保留现有逻辑类型，避免原界面回传的 int 把 BIGINT 外键静默缩窄。
        if (!IsInt32ParentCandidate(field)) return false;
        var catalog = await ReadConditionCatalogAsync(store, project, token);
        // 只用本次已合并的级联声明更新已有 INT 字段的证明，普通 BIGINT 外键仍保留原位宽。
        var owner = catalog.ConfigTables.SingleOrDefault(table => table.Id == field.ConfigTableId);
        if (owner is not null && field.ControlKind == "CascadeTree" &&
            CascadeLeafNode(field.ControlDetail, field.ColumnName) is not null)
        {
            var index = catalog.ConfigColumns.FindIndex(column => column.Id == field.Id &&
                column.ConfigTableId == owner.Id && column.LogicalType == "int32");
            if (index >= 0) catalog.ConfigColumns[index] = field;
        }
        return SupportsInt32Parent(catalog, field);
    }

    /// <summary>批量预检把候选列加入本次锁定的目录，沿用实际保存时的父列与节点键证明。</summary>
    internal static async Task<IReadOnlySet<string>> ProvenNewInt32ParentsAsync(SqlRowStore store, long project,
        IEnumerable<ColumnMetadata> fields, CancellationToken token)
    {
        var candidates = fields.Where(IsInt32ParentCandidate).ToArray();
        var catalog = await ReadConditionCatalogAsync(store, project, token);
        // 本批已通过字段校验的控件可以引用同批父列，预检不依赖提交顺序。
        catalog.ConfigColumns.AddRange(fields);
        return candidates.Where(field => SupportsInt32Parent(catalog, field)).Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsInt32ParentCandidate(ColumnMetadata field) =>
        field.LogicalType == "int32" && field.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
        !IndexWorkbenchRules.SystemColumn(field.ColumnName.ToLowerInvariant()) &&
        field.IsVirtualColumn == 0 && !IsJoinColumn(field);

    /// <summary>持久化父列及级联各层存储位均须匹配所有已索引的 INT 节点键，才保留声明类型。</summary>
    private static bool SupportsInt32Parent(MetadataCatalog catalog, ColumnMetadata field)
    {
        var owner = catalog.ConfigTables.SingleOrDefault(table => table.Id == field.ConfigTableId);
        var original = catalog.ConfigColumns.SingleOrDefault(column => column.Id == field.Id &&
            column.ConfigTableId == field.ConfigTableId);
        if (owner is not { IsFunctionTable: 0, IsView: 0 } || original is null ||
            !MetadataStoragePolicy.ForTable(catalog, owner).IsPhysical(original)) return false;

        var tables = catalog.ConfigTables.ToLookup(table => table.TableName, StringComparer.Ordinal);
        if (tables[owner.TableName].Count() != 1) return false;
        var pages = catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        var overrides = catalog.ConfigPageColumns.ToLookup(column => column.ConfigColumnId, StringComparer.Ordinal);
        var activeTables = catalog.ConfigTables.Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
        var referenced = field.ControlKind == "CascadeTree" && Int32CascadeNode(catalog, field.ControlDetail, field.ColumnName) is not null;
        foreach (var source in catalog.ConfigColumns.Where(column => column.ControlKind == "CascadeTree"))
        {
            if (!activeTables.Contains(source.ConfigTableId)) continue;
            if (!ValidReferences(source, source.ControlDetail)) return false;
            foreach (var overlay in overrides[source.Id])
            {
                if (pages.GetValueOrDefault(overlay.ConfigPageId)?.ConfigTableId != source.ConfigTableId) continue;
                if (!ValidReferences(source, overlay.Extra.GetValueOrDefault("controlDetail").ToString())) return false;
            }
        }
        return referenced;

        bool ValidReferences(ColumnMetadata source, string detail)
        {
            if (ReadTargetNodes(detail, source) is not { } parsed) return true;
            for (var index = 0; index < parsed.Nodes.Length; index++)
            {
                var node = parsed.Nodes[index];
                var target = StringValue(node, "table") ?? "";
                // 来源的存储位对应本层节点，候选实体的物理父键对应上一级节点。
                if (parsed.CrossTable && source.ConfigTableId == owner.Id &&
                    string.Equals(SelectionStorageName(source, true, node, target), field.ColumnName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!HasInt32NodeKey(catalog, target, StringValue(node, "idField"), field.LinkConfigTableId)) return false;
                    referenced = true;
                }
                if (parsed.CrossTable && index == 0 || target != owner.TableName ||
                    !string.Equals(StringValue(node, "parentField"), field.ColumnName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var parent = parsed.CrossTable ? parsed.Nodes[index - 1] : node;
                if (!HasInt32NodeKey(catalog, StringValue(parent, "table") ?? "", StringValue(parent, "idField"), field.LinkConfigTableId))
                    return false;
                referenced = true;
            }
            return true;
        }
    }

    /// <summary>索引聚合改动须为原来可解析的业务节点键保留至少一个合格唯一索引。</summary>
    internal static Task RequireRetainedNodeIndexesAsync(SqlRowStore store, long project, TableMetadata target,
        MetadataCatalog previous, MetadataCatalog updated, CancellationToken token) =>
        RequireRetainedNodeKeyAsync(store, project, target, "唯一索引",
            key => ProvenNodeKeyName(previous, target, key) is { } field &&
                ProvenNodeKeyName(updated, target, key) is null ? field : null,
            token);

    /// <summary>字段保存时保护原来可解析的业务节点键，仍在配置中的字段可继续编辑。</summary>
    internal static async Task RequireUsableNodeFieldAsync(SqlRowStore store, long project, long tableId,
        string field, string requirement, CancellationToken token)
    {
        if (field == "id") return;
        var catalog = await ReadConditionCatalogAsync(store, project, token);
        var id = tableId.ToString(CultureInfo.InvariantCulture);
        var target = catalog.ConfigTables.SingleOrDefault(table => table.Id == id);
        if (target is null || ProvenNodeKeyName(catalog, target, field) is null) return;
        await RequireRetainedNodeKeyAsync(store, project, target, requirement,
            key => string.Equals(key, field, StringComparison.OrdinalIgnoreCase) ? field : null, token);
    }

    /// <summary>表级级联和启用的页面覆盖共用节点引用检查。</summary>
    private static Task RequireRetainedNodeKeyAsync(SqlRowStore store, long project, TableMetadata target,
        string requirement, Func<string, string?> lostKeyName, CancellationToken token) =>
        ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree", (source, overlay) =>
            Task.FromResult(LostNodeKey(source, overlay ?? source.ControlDetail, target, requirement, lostKeyName)),
            token, requireActivePageOwner: true);

    private static string? LostNodeKey(ColumnMetadata source, string detail, TableMetadata target,
        string requirement, Func<string, string?> lostKeyName)
    {
        if (ReadTargetNodes(detail, source) is not { } parsed) return null;
        foreach (var node in parsed.Nodes)
        {
            if (StringValue(node, "table") != target.TableName ||
                StringValue(node, "idField") is not { Length: > 0 } key || key == "id") continue;
            if (lostKeyName(key) is { } field)
                return $"级联节点键 {target.TableName}.{field} 的{requirement}";
        }
        return null;
    }

    /// <summary>沿用生成时对实际存储、非空、类型及唯一索引的完整判断。</summary>
    private static string? ProvenNodeKeyName(MetadataCatalog catalog, TableMetadata target, string key)
    {
        try
        {
            var (column, indexId) = CascadeTreeStorageColumns.ResolveNodeKey(catalog, target, key);
            return indexId is null ? null : column.ColumnName;
        }
        catch (NotSupportedException) { return null; } // 仍在配置中的节点键可按原工作台修复。
    }

    private static async Task RequireUnusedTargetAsync(SqlRowStore store, long project, long tableId, CancellationToken token,
        string? columnName, long? deletedColumn, Func<JsonObject, string?, bool> referencesField)
    {
        var tables = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["yz_project_id"] = project }, token))
            .ToDictionary(row => SqlRowStore.Id(row), row => SqlRowStore.Text(row, "table_name"));
        if (!tables.TryGetValue(tableId, out var tableName) || tables.Values.Count(name => name == tableName) != 1) return;
        var activeTables = tables.Keys.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        var subject = columnName is null ? $"级联目标表 {tableName}" : $"级联目标字段 {tableName}.{columnName}";
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree",
            (source, overlay) => Task.FromResult(activeTables.Contains(source.ConfigTableId) &&
                ReferencesTarget(overlay ?? source.ControlDetail, source, tableName, referencesField) ? subject : null), token,
            deletedColumn: deletedColumn, deletedTable: columnName is null ? tableId : null, requireActivePageOwner: true);
    }

    /// <summary>按实际目标层匹配列的用途，跨表首层的父字段只作展示配置。</summary>
    private static bool ReferencesTarget(string detail, ColumnMetadata source, string tableName,
        Func<JsonObject, string?, bool> referencesField)
    {
        if (ReadTargetNodes(detail, source) is not { } parsed) return false;
        for (var index = 0; index < parsed.Nodes.Length; index++)
        {
            var node = parsed.Nodes[index];
            if (StringValue(node, "table") != tableName) continue;
            var parentTable = !parsed.CrossTable ? tableName : index == 0 ? null : StringValue(parsed.Nodes[index - 1], "table");
            if (referencesField(node, parentTable))
                return true;
        }
        return false;
    }

    private static bool ReferencesKeyOrParent(JsonObject node, bool readsParent, string field) =>
        string.Equals(StringValue(node, "idField"), field, StringComparison.OrdinalIgnoreCase) ||
        readsParent && string.Equals(StringValue(node, "parentField"), field, StringComparison.OrdinalIgnoreCase);

    private static bool ReferencesName(JsonObject node, string field) =>
        string.Equals(StringValue(node, "nameField") is { } name && !string.IsNullOrWhiteSpace(name) ? name : "name", field, StringComparison.OrdinalIgnoreCase);

    /// <summary>改名及删除保护解析同一套自树和跨表层定义，历史损坏配置仍由原入口报告。</summary>
    private static (JsonObject Definition, bool CrossTable, JsonObject[] Nodes)? ReadTargetNodes(string detail, ColumnMetadata source)
    {
        if (string.IsNullOrWhiteSpace(detail)) return null;
        try
        {
            if (JsonNode.Parse(detail) is not JsonObject definition) return null;
            var mode = CascadeSourceMode.Read(definition);
            var crossTable = mode == "crossTable";
            JsonObject[] targets = crossTable && definition["levels"] is JsonArray levels
                ? levels.OfType<JsonObject>().ToArray()
                : mode == "selfTree" && definition["selfTree"] is JsonObject tree ? [tree] : [];
            if (targets.Length == 0) return null;
            // 解析既有引用时须识别功能表参数，保存资格仍由所属表决定。
            ValidateDefinition(detail, source.ColumnName, source.LogicalType, allowInt32: true);
            return (definition, crossTable, targets);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static string? StringValue(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? name is "idField" or "nameField" ? CascadeTreeStorageColumns.NormalizePrimaryField(text) : text
            : null;

    /// <summary>表字段必须有实际定义。显式辅助字段可沿用，系统字段及不兼容的已有列不能被接管。</summary>
    internal static async Task ValidateTableFieldAsync(string detail, string columnName, string logicalType,
        IEnumerable<ColumnMetadata> declaredColumns, SqlRowStore store, TableMetadata owner, bool persistLink, CancellationToken token)
    {
        if (logicalType == "int32" && owner.IsFunctionTable == 0)
            await RequireInt32CascadeNodeAsync(store, owner, columnName, detail, token);
        var slots = ManagedColumns(detail, columnName, logicalType, allowInt32: true);
        foreach (var column in declaredColumns)
            await ValidateManagedColumnAsync(column, slots, store, owner, persistLink, token);
    }

    /// <summary>INT 选值列只接受已发布、唯一且同位宽的末级节点键。</summary>
    private static async Task<(string Table, string Parent, string Key)> RequireInt32CascadeNodeAsync(SqlRowStore store,
        TableMetadata owner, string columnName, string detail, CancellationToken token)
    {
        if (owner is { IsView: 0, IsFunctionTable: 0 })
        {
            var catalog = await ReadConditionCatalogAsync(store, long.Parse(owner.YzProjectId, CultureInfo.InvariantCulture), token);
            if (Int32CascadeNode(catalog, detail, columnName) is { } node)
                return node;
        }
        throw Error("实体 INT 级联控件须引用非空且有合格唯一索引的 INT 末级节点键。");
    }

    private static (string Table, string Parent, string Key)? CascadeLeafNode(string detail, string columnName)
    {
        if (CascadeTreeStorageColumns.BusinessNodeReference(detail) is { } tree) return tree;
        var leaf = CrossTableStorageColumns.DictionaryLevels(new() { ColumnName = columnName, ControlDetail = detail }).LastOrDefault();
        return leaf is { IdField: not "id" } ? (leaf.Table, leaf.ParentField, leaf.IdField) : null;
    }

    private static (string Table, string Parent, string Key)? Int32CascadeNode(MetadataCatalog catalog, string detail, string columnName)
    {
        return CascadeLeafNode(detail, columnName) is { } node && HasInt32NodeKey(catalog, node.Table, node.Key)
            ? node : null;
    }

    /// <summary>所有窄整型引用复用节点的非空列、位宽及唯一索引证明。</summary>
    private static bool HasInt32NodeKey(MetadataCatalog catalog, string table, string? key, string linkedTableId = "")
    {
        if (key is null or "" or "id") return false;
        var targets = catalog.ConfigTables.Where(candidate => candidate.TableName == table).Take(2).ToArray();
        if (targets is not [{ IsView: 0, IsFunctionTable: 0 } target] ||
            linkedTableId.Length > 0 && linkedTableId != target.Id) return false;
        try
        {
            return CascadeTreeStorageColumns.ResolveNodeKey(catalog, target, key).Key.LogicalType == "int32";
        }
        catch (NotSupportedException) { return false; }
    }

    /// <summary>仅这些字段名可能占用自树或跨表级联的持久化字段。</summary>
    internal static bool CanBeManagedColumn(string name) =>
        name.EndsWith("_id", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_name", StringComparison.OrdinalIgnoreCase);

    /// <summary>普通字段编辑和批量新增沿表内实际级联声明查找已受管的回填列。</summary>
    internal static IReadOnlyDictionary<string, ManagedSlot> ExistingManagedColumns(IEnumerable<ColumnMetadata> declaredColumns)
    {
        var managed = new Dictionary<string, ManagedSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in declaredColumns.Where(column => column.ControlKind == "CascadeTree" &&
            column.IsVirtualColumn == 0 && !IsJoinColumn(column)))
        {
            try
            {
                foreach (var slot in ManagedColumns(source.ControlDetail, source.ColumnName, source.LogicalType,
                    allowInt32: CascadeLeafNode(source.ControlDetail, source.ColumnName) is not null))
                {
                    if (!managed.TryAdd(slot.Key, slot.Value))
                    {
                        var existing = managed[slot.Key];
                        managed[slot.Key] = existing with
                        {
                            Dictionary = existing.Dictionary == slot.Value.Dictionary ? existing.Dictionary : null,
                            BusinessKey = SameBusinessKey(existing.BusinessKey, slot.Value.BusinessKey) ? existing.BusinessKey : null
                        };
                    }
                }
            }
            catch (BusinessRuleException)
            {
                // 旧无效定义不能证明字段受管。修复其定义或生成时继续按原规则报告。
            }
        }
        return managed;
    }

    private static bool SameBusinessKey((string Table, string Column)? left, (string Table, string Column)? right) =>
        left is { } a && right is { } b && a.Table == b.Table &&
        string.Equals(a.Column, b.Column, StringComparison.OrdinalIgnoreCase);

    /// <summary>显式字段可继续承担共享层或名称缓存，但类型、数组及存储属性必须与各级联一致。</summary>
    internal static async Task ValidateManagedColumnAsync(ColumnMetadata column, IReadOnlyDictionary<string, ManagedSlot> slots,
        SqlRowStore store, TableMetadata owner, bool persistLink, CancellationToken token)
    {
        if (!slots.TryGetValue(column.ColumnName, out var slot)) return;
        var dictionaryList = slot.IsId && column.ControlKind == "List" && slot.Dictionary is not null &&
            (owner.IsRongyu != 0 || column.IsDbNotNull == 0 && string.IsNullOrWhiteSpace(column.DefaultValue));
        var int32Slot = false;
        if (slot.IsId && slot.Dictionary is null && column.LogicalType == "int32")
        {
            if (slot.BusinessKey is { } key && (CrossTableStorageColumns.IsPlainAuxiliary(column) || column.ControlKind == "CascadeTree"))
            {
                var catalog = await ReadConditionCatalogAsync(store, long.Parse(owner.YzProjectId, CultureInfo.InvariantCulture), token);
                int32Slot = HasInt32NodeKey(catalog, key.Table, key.Column, column.LinkConfigTableId);
            }
            else if (column.ControlKind == "CascadeTree")
                int32Slot = CascadeLeafNode(column.ControlDetail, column.ColumnName) is not null;
        }
        var incompatibleType = slot.IsId
            ? IsJoinColumn(column) || column.LogicalType is not ("string" or "int64") && !int32Slot ||
                !CrossTableStorageColumns.IsPlainAuxiliary(column) && column.ControlKind != "CascadeTree" && !dictionaryList
            : column.LogicalType != "string";
        if (column.ColumnName != slot.Name || column.IsVirtualColumn != 0 || incompatibleType ||
            column.ControlKind is "Title" or "Tab" || ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind))
            throw Error("受管列与已有字段类型或存储属性冲突：" + column.ColumnName);
        if (dictionaryList)
            await RequireDictionaryListAsync(store, owner, column, slot.Dictionary!, persistLink, token);
    }

    /// <summary>核对所在层的字典和来源覆盖。原编辑器未提交外键时，从已验证目标补齐。</summary>
    private static async Task RequireDictionaryListAsync(SqlRowStore store, TableMetadata owner, ColumnMetadata column,
        DictionaryLevel level, bool persistLink, CancellationToken token)
    {
        var project = long.Parse(owner.YzProjectId, CultureInfo.InvariantCulture);
        var missingLink = column.LinkConfigTableId.Length == 0;
        BusinessRuleException Conflict() => Error("辅助下拉与级联层必须共用同一项目的主键、名称及候选页：" + column.ColumnName);

        try
        {
            var list = await ConfigurationListRules.ValidateAsync(store, project, column, null, token);
            if (list is null || list.Table.TableName != level.Table || !string.Equals(list.NameField, level.NameField, StringComparison.OrdinalIgnoreCase) ||
                !list.Columns.Contains(list.Display))
                throw Conflict();
            var joined = list.Columns.Any(IsJoinColumn);
            var global = GlobalCrossTableTarget.Declared(list.Table);
            var derivedDictionary = list.Table.IsRongyu == 0 && joined;
            var filters = new Dictionary<string, object?> { ["yz_project_id"] = project };
            var catalog = new MetadataCatalog
            {
                YzProjectId = owner.YzProjectId,
                ConfigTables = (await store.ReadForUpdateAsync("config_table", filters, token))
                    .Select(MetadataRepository.DecodeRow<TableMetadata>).ToList(),
                // 名称或筛选副本的终点可能跨多表或仅通过页面定位，使用同项目的当前锁读。
                ConfigColumns = joined
                    ? (await store.ReadForUpdateAsync("config_column", filters, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToList()
                    : [..list.Columns],
                YzAdminTypes = global || derivedDictionary
                    ? (await store.ReadForUpdateAsync("yz_admin_type", filters, token)).Select(MetadataRepository.DecodeRow<AdminTypeMetadata>).ToList()
                    : []
            };
            // 发布证明按当前锁读目录中的表和字段验证，避免用单次下拉查询的副本代替发布对象。
            var target = catalog.ConfigTables.SingleOrDefault(table => table.Id == list.Table.Id) ?? throw Conflict();
            var name = catalog.ConfigColumns.SingleOrDefault(field => field.Id == list.Display.Id && field.ConfigTableId == target.Id)
                ?? throw Conflict();
            var parent = list.Columns.SingleOrDefault(field => string.Equals(field.ColumnName, level.ParentField, StringComparison.OrdinalIgnoreCase));
            if (level.ParentField.Length > 0 && (parent is null || parent.IsVirtualColumn != 0 || IsJoinColumn(parent) ||
                parent.LogicalType is not ("int64" or "string" or "int32") || !MetadataStoragePolicy.ForTable(catalog, target).IsPhysical(parent)))
                throw Conflict();
            if (parent?.LogicalType == "int32" &&
                !await HasInt32PreviousKeyAsync(store, catalog, project, level.PreviousBusinessKey, token))
                throw Conflict();

            if (joined)
                catalog.ConfigPages = (await store.ReadForUpdateAsync("config_page", filters, token))
                    .Select(MetadataRepository.DecodeRow<PageMetadata>).ToList();
            else foreach (var tableId in new[] { target.Id, owner.Id }.Distinct(StringComparer.Ordinal))
            {
                filters["config_table_id"] = long.Parse(tableId, CultureInfo.InvariantCulture);
                catalog.ConfigPages.AddRange((await store.ReadForUpdateAsync("config_page", filters, token))
                    .Select(MetadataRepository.DecodeRow<PageMetadata>));
            }
            filters.Remove("config_table_id");
            // 实时联接按中间页的实际控件覆盖解析，锁读同项目的页面字段。
            if (derivedDictionary)
                catalog.ConfigPageColumns = (await store.ReadForUpdateAsync("config_page_column", filters, token))
                    .Select(MetadataRepository.DecodeRow<PageColumnMetadata>).ToList();
            else foreach (var columnId in new[] { name.Id, column.Id, parent?.Id ?? "" }.Where(id => id.Length > 0).Distinct(StringComparer.Ordinal))
            {
                filters["config_column_id"] = long.Parse(columnId, CultureInfo.InvariantCulture);
                catalog.ConfigPageColumns.AddRange((await store.ReadForUpdateAsync("config_page_column", filters, token))
                    .Select(MetadataRepository.DecodeRow<PageColumnMetadata>));
            }
            column.LinkConfigTableId = target.Id;
            // 首次保存时，稀疏层在同一锁读目录中也需看到已核对的关联，实际持久化仍在完整证明之后。
            if (derivedDictionary && catalog.ConfigColumns.SingleOrDefault(field => field.Id == column.Id && field.ConfigTableId == owner.Id) is { } pending)
                pending.LinkConfigTableId = target.Id;
            var page = CrossTableStorageColumns.DictionaryListPage(catalog, target, name, level.ParentField);
            if (page is null || !NonRedundantReads.MatchesCrossTableDictionaryList(catalog, owner, column, target, page, name, allowMissingSourcePages: true))
                throw Conflict();
            if (missingLink && persistLink &&
                await store.UpdateAsync("config_column", long.Parse(column.Id, CultureInfo.InvariantCulture),
                    new Dictionary<string, object?> { ["link_config_table_id"] = long.Parse(target.Id, CultureInfo.InvariantCulture) }, token) != 1)
                throw new InvalidOperationException("同步级联辅助下拉的已验证目标表失败。");
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NotSupportedException or BusinessRuleException)
        {
            throw Conflict();
        }
    }

    /// <summary>辅助下拉允许窄父列时，锁读同项目上一级显式业务键核对其实际类型。</summary>
    private static async Task<bool> HasInt32PreviousKeyAsync(SqlRowStore store, MetadataCatalog catalog, long project,
        (string Table, string Column)? previous, CancellationToken token)
    {
        if (previous is not { } key ||
            catalog.ConfigTables.SingleOrDefault(table => table.TableName == key.Table) is not { } parent)
            return false;
        var filters = new Dictionary<string, object?>
        {
            ["yz_project_id"] = project,
            ["config_table_id"] = long.Parse(parent.Id, CultureInfo.InvariantCulture)
        };
        var field = (await store.ReadForUpdateAsync("config_column", filters, token))
            .Select(MetadataRepository.DecodeRow<ColumnMetadata>)
            .SingleOrDefault(column => string.Equals(column.ColumnName, key.Column, StringComparison.OrdinalIgnoreCase));
        return field is { LogicalType: "int32", IsDbNotNull: 1, IsVirtualColumn: 0 } && !IsJoinColumn(field);
    }

    /// <summary>从已校验定义推导同表受管列，避免保存入口分别猜测前缀与用途。</summary>
    private static Dictionary<string, ManagedSlot> ManagedColumns(string detail, string columnName, string logicalType, bool allowInt32 = false)
    {
        if (string.IsNullOrWhiteSpace(detail)) throw Error("控件明细不能为空。");
        var levels = ValidateDefinition(detail, columnName, logicalType, allowInt32);
        var slots = new Dictionary<string, ManagedSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var (prefix, dictionary, businessKey) in levels)
        {
            var id = prefix + "_id";
            var name = prefix + "_name";
            slots.Add(id, new(id, true, dictionary, businessKey));
            slots.Add(name, new(name, false));
        }

        foreach (var name in slots.Keys)
        {
            var normalized = name.ToLowerInvariant();
            if (!MetadataValidation.IsIdentifier(name) || IndexWorkbenchRules.SystemColumn(normalized) ||
                normalized is "insert_user_id" or "update_user_id" or "insert_manager_name" or "update_manager_name" or "yz_project_name")
                throw Error("受管列不能使用系统字段或无效列名：" + name);
        }

        return slots;
    }

    private static bool IsJoinColumn(ColumnMetadata column) =>
        column.Extra.TryGetValue("isJoinColumn", out var join) && (join.ValueKind == JsonValueKind.True || join.ToString() == "1");

    /// <summary>保存与批量预检共用定义解析，返回用于核对实体辅助列的前缀。</summary>
    private static IReadOnlyList<(string Prefix, DictionaryLevel? Dictionary, (string Table, string Column)? BusinessKey)> ValidateDefinition(
        string detail, string columnName, string logicalType, bool allowInt32 = false)
    {
        if ((logicalType is not ("string" or "int64") && !(allowInt32 && logicalType == "int32")) ||
            !columnName.EndsWith("_id", StringComparison.Ordinal))
            throw Error(allowInt32 ? "功能表叶子必须为字符串或整数的 _id 字段。" : "叶子必须为字符串或 int64 的 _id 字段。");

        try
        {
            using var document = JsonDocument.Parse(detail);
            var definition = document.RootElement;
            RequireObject(definition);
            if (definition.TryGetProperty("sourceMode", out var mode) && mode.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw Error("sourceMode 必须为文本。");
            if (CascadeSourceMode.Read(definition) == "selfTree")
            {
                if (!definition.TryGetProperty("selfTree", out var tree))
                    throw Error("缺少 selfTree 定义。");
                ValidateTree(tree);
                return [(columnName[..^3], null, null)];
            }
            if (!definition.TryGetProperty("levels", out var levels) || levels.ValueKind != JsonValueKind.Array || levels.GetArrayLength() < 2)
                throw Error("跨表级联至少需要两级配置。");
            return ValidateLevels(levels, columnName);
        }
        catch (JsonException)
        {
            throw Error("控件明细必须为有效的 JSON 对象。");
        }
    }

    /// <summary>自树的业务节点键可以使用原有非主键列，根和筛选继续使用已支持的固定模式。</summary>
    private static void ValidateTree(JsonElement tree)
    {
        RequireObject(tree);
        ValidateTargetFields(tree, parentRequired: true);
        if (Text(tree, "rootMode", "blank") != "blank")
            throw Error("selfTree.rootMode 仅支持 blank。");
        if (Text(tree, "filterMatchMode", "selfAndDescendants") is not ("selfAndDescendants" or "exact"))
            throw Error("selfTree.filterMatchMode 必须为 selfAndDescendants 或 exact。");
    }

    /// <summary>同一目标表可重复出现，层标识和来源字段前缀仍须独立，且末级匹配原叶子字段。</summary>
    private static IReadOnlyList<(string Prefix, DictionaryLevel? Dictionary, (string Table, string Column)? BusinessKey)> ValidateLevels(JsonElement levels, string columnName)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var slots = new List<(string Prefix, DictionaryLevel? Dictionary, (string Table, string Column)? BusinessKey)>();
        var seenPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastPrefix = "";
        (string Table, string Column)? previousBusinessKey = null;
        foreach (var level in levels.EnumerateArray())
        {
            RequireObject(level);
            var table = ValidateTargetFields(level, parentRequired: keys.Count > 0);
            lastPrefix = Identifier(level, "columnPrefix", table);
            if (!keys.Add(Text(level, "key", table)))
                throw Error("跨表级联的层标识不能重复。");
            if (!seenPrefixes.Add(lastPrefix))
                throw Error("跨表级联的字段前缀不能重复。");
            var parent = slots.Count == 0 ? "" : Text(level, "parentField");
            var key = CascadeTreeStorageColumns.NormalizePrimaryField(Text(level, "idField", "id"));
            var dictionary = key == "id"
                ? new DictionaryLevel(table, CascadeTreeStorageColumns.NormalizePrimaryField(Text(level, "nameField", "name")), parent,
                    previousBusinessKey)
                : null;
            previousBusinessKey = key == "id" ? null : (table, key);
            slots.Add((lastPrefix, dictionary, previousBusinessKey));
        }

        if (lastPrefix + "_id" != columnName)
            throw Error("跨表级联的末级字段前缀必须与当前叶子字段一致。");
        return slots;
    }

    /// <summary>先校验原字段和排序格式，具体目标列及发布范围继续由生成器根据项目目录解析。</summary>
    private static string ValidateTargetFields(JsonElement definition, bool parentRequired)
    {
        var table = Identifier(definition, "table");
        Identifier(definition, "idField", "id");
        Identifier(definition, "nameField", "name");
        if (parentRequired || Text(definition, "parentField").Length > 0)
            Identifier(definition, "parentField");

        if (!MetadataValidation.IsSortExpression(Text(definition, "orderBy")))
            throw Error("orderBy 只能填写字段名及可选的 ASC 或 DESC。");
        return table;
    }

    /// <summary>同时拒绝重复属性，避免保存和生成读取不同的定义。</summary>
    private static void RequireObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            value.EnumerateObject().DistinctBy(property => property.Name, StringComparer.Ordinal).Count() != value.EnumerateObject().Count())
            throw Error("控件明细必须为没有重复属性的对象。");
    }

    private static string Identifier(JsonElement value, string key, string fallback = "")
    {
        var text = Text(value, key, fallback);
        if (!MetadataValidation.IsIdentifier(text)) throw Error(key + " 必须为有效的数据库标识符。");
        return text;
    }

    private static string Text(JsonElement value, string key, string fallback = "")
    {
        if (!value.TryGetProperty(key, out var member) || member.ValueKind == JsonValueKind.Null) return fallback;
        if (member.ValueKind != JsonValueKind.String) throw Error(key + " 必须为文本。");
        var text = member.GetString();
        return JavaWhitespace.IsBlank(text) ? fallback : text!;
    }

    private static BusinessRuleException Error(string message) => new("CascadeTree " + message);
}
