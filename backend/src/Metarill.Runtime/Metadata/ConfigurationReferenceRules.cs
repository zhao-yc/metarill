using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Metadata;

public sealed record ConfigurationPageReference(string PageId, string PageName, string PageColumnId, string PageColumnName, string ControlKind, bool ControlDetailOverridden, string DetailSummary);
public sealed record ConfigurationIndexReference(string IndexId, string IndexName, string IndexColumnId, string ColumnName, int? SortNo, string SortDirection, bool Enabled);
public sealed record ConfigurationControlReference(string SourceType, string ColumnId, string ColumnName, string ColumnLabel, string TableId, string TableName,
    string? PageId, string? PageName, string? PageColumnId, string ControlKind, string ReferencePath, string ReferencedField, string Description);
public sealed record ConfigurationColumnReferences(string ColumnId, string ColumnName, string ColumnLabel, string TableId, string TableName, string ProjectId,
    IReadOnlyList<ConfigurationPageReference> Pages, IReadOnlyList<ConfigurationIndexReference> Indexes, IReadOnlyList<ConfigurationControlReference> Controls, IReadOnlyList<string> Coverage);

internal enum ConfigurationRelationReferenceKind { Column, Table, Page }
internal readonly record struct ConfigurationRelationReference(ConfigurationRelationReferenceKind Kind, string Id);

/// <summary>字段引用是纯元数据精确映射扫描，不执行控件 SQL、不推断手写脚本，也不扩张关系生成能力。</summary>
internal static class ConfigurationReferenceRules
{
    /// <summary>所有对象来自同项目快照，输出仅定位信息，原配置和解析异常内容不得出现在响应。</summary>
    internal static ConfigurationColumnReferences Build(MetadataCatalog catalog, string columnId)
    {
        MetadataValidation.Validate(catalog);
        var target = catalog.ConfigColumns.SingleOrDefault(column => column.Id == columnId) ??
            throw new FieldWorkbenchAccessException(fieldMissing: true);
        var tables = catalog.ConfigTables.Where(table => Owned(table, catalog)).ToDictionary(table => table.Id, StringComparer.Ordinal);
        if (!tables.TryGetValue(target.ConfigTableId, out var owner) || !Owned(target, catalog)) throw new FieldWorkbenchAccessException();
        var columns = catalog.ConfigColumns.Where(column => Owned(column, catalog) && tables.ContainsKey(column.ConfigTableId)).OrderBy(column => Id(column.Id)).ToArray();
        var byId = columns.ToDictionary(column => column.Id, StringComparer.Ordinal);
        var pages = catalog.ConfigPages.Where(page => Owned(page, catalog) && tables.ContainsKey(page.ConfigTableId)).ToDictionary(page => page.Id, StringComparer.Ordinal);
        var fields = catalog.ConfigPageColumns.Where(field => Owned(field, catalog) && pages.ContainsKey(field.ConfigPageId) && byId.ContainsKey(field.ConfigColumnId)
            && pages[field.ConfigPageId].ConfigTableId == byId[field.ConfigColumnId].ConfigTableId).OrderBy(field => Id(field.Id)).ToArray();
        var coverage = new List<string>
        {
            "检查当前项目的页面字段、索引字段、下拉、单选、多选、普通数据库复选和级联的结构化映射及已保存的多级联接。",
            "已支持的候选条件按语法定位字典列与当前表单字段，固定排序沿实际列及页面覆盖定位。",
            "SQL、排序表达式、自定义控件脚本、动态规则和手写代码不做全文推断；无命中不代表不存在这些依赖。",
            "下拉、单选、多选和复选沿各自的有效页面明细，级联页面明细整体覆盖。",
            "显式目标标识越界时不按同名表回退。未知目标和无效配置需打开原配置核对。"
        };
        var direct = fields.Where(field => field.ConfigColumnId == target.Id).Select(field =>
        {
            var overridden = !string.IsNullOrWhiteSpace(Extra(field, "controlDetail"));
            return new ConfigurationPageReference(field.ConfigPageId, pages[field.ConfigPageId].Name, field.Id, field.Name, target.ControlKind, overridden,
                overridden ? "含页面覆盖明细，按控件规则生效" : "继承表字段控件明细");
        }).ToArray();
        var controls = new List<ConfigurationControlReference>();
        string[]? queryFields = null;
        var formProperty = ConfigurationRelationConditions.FormPropertyName(target.ColumnName);
        var joinConsumers = FindRelationConsumers(columns, tables, pages, new(ConfigurationRelationReferenceKind.Column, target.Id),
            source => coverage.Add("未能解析字段 " + source.Id + " 的关联列映射，需打开原配置核对。"));
        foreach (var source in columns)
        {
            Scan(source, null);
            if (joinConsumers.Contains(source.Id))
                Add(source, null, owner, "columnFullName", target.ColumnName);
        }
        foreach (var field in fields) Scan(byId[field.ConfigColumnId], field);
        var indexes = catalog.ConfigIndexes.Where(index => Text(index, "configTableId") == owner.Id && JsonOwned(index, catalog)).ToDictionary(index => Text(index, "id"), StringComparer.Ordinal);
        var indexed = catalog.ConfigIndexColumns.Where(child => JsonOwned(child, catalog) && indexes.ContainsKey(Text(child, "configIndexId")))
            .Where(child => Text(child, "configColumnId") == target.Id || string.IsNullOrWhiteSpace(Text(child, "configColumnId")) && Text(child, "columnName") == target.ColumnName)
            .OrderBy(child => Integer(child, "sortNo") ?? 0).ThenBy(child => Id(Text(child, "id"))).Select(child =>
            {
                var index = indexes[Text(child, "configIndexId")];
                return new ConfigurationIndexReference(Text(index, "id"), Text(index, "indexName"), Text(child, "id"), Text(child, "columnName"), Integer(child, "sortNo"), Text(child, "sortDirection"), Flag(Text(index, "isEnabled")));
            }).ToArray();
        return new(target.Id, target.ColumnName, target.Name, owner.Id, owner.TableName, catalog.YzProjectId, direct, indexed, controls, coverage);

        // 只匹配明确目标表和完整物理字段名，输出映射路径而非控件明细原文。
        void Add(ColumnMetadata source, PageColumnMetadata? field, TableMetadata? referenced, string path, string? property, bool caseInsensitiveColumn = false)
        {
            var comparison = caseInsensitiveColumn ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (referenced?.Id != owner.Id || string.IsNullOrWhiteSpace(property) ||
                !string.Equals(property, target.ColumnName, comparison)) return;
            var sourceTable = tables[source.ConfigTableId]; var page = field is null ? null : pages[field.ConfigPageId];
            controls.Add(new(field is null ? "column" : "pageColumn", source.Id, source.ColumnName, source.Name, sourceTable.Id, sourceTable.TableName,
                page?.Id, page?.Name, field?.Id, source.ControlKind, path, property, "结构化映射 " + path + " 引用该字段"));
        }
        // 表单变量只绑定候选控件所在表。返回固定参数路径及字段位置，无需回显查询文本。
        void AddForm(ColumnMetadata source, PageColumnMetadata? field, string where)
        {
            if (source.ConfigTableId != owner.Id || formProperty.Length == 0) return;
            if (ConfigurationRelationFormReferences.ReadInputProperties(owner.TableName, where).Contains(formProperty, StringComparer.Ordinal))
                Add(source, field, owner, "whereSql.formParameters", target.ColumnName);
        }
        // 字典字段使用和配置保护相同的可查询列。按语法分别定位条件及排序用途。
        void AddDictionaryQuery(ColumnMetadata source, PageColumnMetadata? field, TableMetadata referenced,
            string where, string order, bool caseInsensitiveOrder = false)
        {
            if (referenced.Id != owner.Id) return;
            if (ConfigurationSortRules.ReferencesField(order, target.ColumnName, caseInsensitiveOrder))
                Add(source, field, referenced, "orderBy", target.ColumnName);
            if (string.IsNullOrWhiteSpace(where)) return;
            queryFields ??= ConfigurationPageQueryRules.QueryableColumns(owner, columns.Where(column => column.ConfigTableId == owner.Id))
                .Select(column => column.ColumnName).ToArray();
            if (ConfigurationRelationConditions.ReferencesField(where, queryFields, target.ColumnName))
                Add(source, field, referenced, "whereSql", target.ColumnName);
        }
        // 表名仅在项目内唯一匹配；显式标识不存在时绝不按名称寻找替代对象。
        TableMetadata? Table(string? id, string? name)
        {
            if (!string.IsNullOrWhiteSpace(id)) return tables.GetValueOrDefault(id);
            var matches = tables.Values.Where(table => table.TableName == name).Take(2).ToArray(); return matches.Length == 1 ? matches[0] : null;
        }
        // 页面只能解析到快照内真实所属表，既有失效标识不能被同名表替代。
        TableMetadata? PageTable(string pageId) => pages.TryGetValue(pageId, out var page)
            ? tables.GetValueOrDefault(page.ConfigTableId) : null;
        // 普通复选的表级和页级绑定都必须指向同一张活动业务表。
        TableMetadata? CheckboxTarget(ColumnMetadata source, DatabaseCheckboxDefinition definition)
        {
            var (ids, names, pageIds) = definition.TargetReferences(source);
            var declared = ids.Select(id => Table(id, null)).Concat(names.Select(name => Table(null, name)))
                .Concat(pageIds.Select(PageTable)).ToArray();
            return declared.FirstOrDefault() is { IsFunctionTable: 0 } candidate &&
                !PlatformRoleCheckboxBinding.IsProtectedTable(candidate) && declared.All(table => table?.Id == candidate.Id)
                ? candidate : null;
        }
        // 控件复用各自原解析和覆盖语义，只输出定位字段。
        void Scan(ColumnMetadata source, PageColumnMetadata? field)
        {
            if (source.ControlKind is not ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree")) return;
            try
            {
                var overrideText = field is null ? "" : Extra(field, "controlDetail");
                if (source.ControlKind == "List")
                {
                    if (ConfigurationListRules.ReadDefinition(source, overrideText) is not { } definition) return;
                    // 固定归属以字段 ID 引用来源父表，不参与字典同名列匹配。
                    if (field is null && definition.FixedParentOwnerId == target.Id)
                        Add(source, null, owner, FixedListParentOwner.PropertyName, target.ColumnName);
                    if (definition.Where == definition.FixedWhere) AddForm(source, field, definition.Where);
                    var pageTable = PageTable(definition.PageId);
                    if (definition.PageId.Length > 0 && pageTable is null) return;
                    var (tableId, tableName) = definition.TargetLookup(source, pageTable?.Id);
                    var referenced = Table(tableId, tableName);
                    if (referenced is null || !definition.MatchesTable(source, referenced) ||
                        pageTable is not null && pageTable.Id != referenced.Id) return;
                    var where = definition.Where;
                    if (definition.Where != definition.FixedWhere)
                    {
                        where = ConfigurationListRules.EffectiveWhere(catalog, referenced, definition);
                        AddForm(source, field, where);
                    }
                    Add(source, field, referenced, "nameField", definition.NameField, caseInsensitiveColumn: true);
                    var inheritedTable = definition.InheritedOptionDetailPageId is { } inheritedPage ? PageTable(inheritedPage) : null;
                    if (definition.OptionDetailForTable(referenced.Id, inheritedTable?.Id) is { } optionDetail)
                        Add(source, field, referenced, ListOptionDetailDefinition.Key, optionDetail);
                    Add(source, field, referenced, "idField", "id");
                    AddDictionaryQuery(source, field, referenced, where, definition.Order, caseInsensitiveOrder: true);
                    return;
                }
                if (source.ControlKind is "SelectPage" or "MultiSelectPage")
                {
                    var linkedPage = Extra(source, "linkConfigPageId");
                    var baseline = SelectionControlDetail.Resolve(source.ControlDetail, null, linkedPage);
                    var effective = field is null ? baseline : SelectionControlDetail.Resolve(source.ControlDetail, overrideText, linkedPage);
                    AddForm(source, field, effective.WhereSql);
                    var referenced = PageTable(effective.PageId);
                    if (referenced is not { IsFunctionTable: 0 } || !baseline.MatchesTarget(source, effective, referenced) ||
                        baseline.PageId.Length > 0 && PageTable(baseline.PageId)?.Id != referenced.Id) return;
                    Add(source, field, referenced, "nameField", effective.NameField, caseInsensitiveColumn: true);
                    Add(source, field, referenced, "idField", "id");
                    if (int.TryParse(Extra(pages[effective.PageId], "type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pageType) &&
                        pageType == SelectionControlDetail.TargetPageType(source.ControlKind))
                        AddDictionaryQuery(source, field, referenced, effective.WhereSql, effective.OrderBy);
                    return;
                }
                if (source.ControlKind == "MultiCheckBoxDatabase")
                {
                    if (PlatformRoleCheckboxBinding.IsProtectedTable(tables[source.ConfigTableId])) return;
                    var baseline = DatabaseCheckboxDefinition.Parse(source.ControlDetail);
                    var effective = baseline.WithPageOverride(overrideText);
                    AddForm(source, field, effective.WhereSql);
                    var referenced = CheckboxTarget(source, baseline);
                    if (referenced is null) return;
                    if (effective != baseline && CheckboxTarget(source, effective)?.Id != referenced.Id) return;
                    Add(source, field, referenced, "nameField", effective.NameField, caseInsensitiveColumn: true);
                    Add(source, field, referenced, "idField", "id");
                    AddDictionaryQuery(source, field, referenced, effective.WhereSql, effective.OrderBy, caseInsensitiveOrder: true);
                    return;
                }
                var detail = Definition(string.IsNullOrWhiteSpace(overrideText) ? source.ControlDetail : overrideText);
                var mode = CascadeSourceMode.Read(detail);
                if (mode == "selfTree" && detail["selfTree"] is JsonObject tree)
                    Tree(source, field, tree, "selfTree.");
                else if (mode == "crossTable" && detail["levels"] is JsonArray levels)
                    for (var index = 0; index < levels.Count; index++) if (levels[index] is JsonObject level) Tree(source, field, level, "levels[" + index + "].");
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or ArgumentException or NotSupportedException)
            { coverage.Add("未能解析" + (field is null ? "字段 " + source.Id : "页面字段 " + field.Id) + " 的控件明细，需打开原配置核对。"); }
        }
        // 自树和跨表各层各自定位目标字典，与生成和配置保护共用排序列名规则。
        void Tree(ColumnMetadata source, PageColumnMetadata? field, JsonObject tree, string prefix)
        {
            var referenced = Table(null, Value(tree, "table"));
            Add(source, field, referenced, prefix + "idField", CascadeTreeStorageColumns.NormalizePrimaryField(Default(Value(tree, "idField"), "id")), caseInsensitiveColumn: true);
            Add(source, field, referenced, prefix + "nameField", CascadeTreeStorageColumns.NormalizePrimaryField(Default(Value(tree, "nameField"), "name")), caseInsensitiveColumn: true);
            Add(source, field, referenced, prefix + "parentField", Value(tree, "parentField"), caseInsensitiveColumn: true);
            if (ConfigurationSortRules.ReferencesField(Value(tree, "orderBy"), target.ColumnName, caseInsensitiveColumns: true))
                Add(source, field, referenced, prefix + "orderBy", target.ColumnName);
        }
    }

    /// <summary>解析已保存的联接及普通外键，再按字段、表或页的实际标识查找引用。</summary>
    internal static IReadOnlySet<string> FindRelationConsumers(IReadOnlyList<ColumnMetadata> columns,
        IReadOnlyDictionary<string, TableMetadata> tables, IReadOnlyDictionary<string, PageMetadata> pages,
        ConfigurationRelationReference target, Action<ColumnMetadata>? invalid = null)
    {
        var columnsByTable = columns.GroupBy(column => column.ConfigTableId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToLookup(column => column.ColumnName, StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal);
        var tableNames = tables.Values.ToLookup(table => table.TableName, StringComparer.Ordinal);
        MetadataCatalog? displayCatalog = null;
        var implicitDisplays = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var crossControls = columns.Where(column => column.ControlKind == "CascadeTree" && column.IsVirtualColumn == 0 &&
                !IsJoinColumn(column) && tables.GetValueOrDefault(column.ConfigTableId) is
                    { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 })
            .Select(column => (column, levels: CrossTableStorageColumns.DictionaryLevels(column)))
            .Where(control => control.levels.Count > 0).ToLookup(control => control.column.ConfigTableId, StringComparer.Ordinal);
        var dependents = new Dictionary<ConfigurationRelationReference, List<string>>();
        foreach (var source in columns.Where(column => column.IsVirtualColumn == 0))
        {
            try
            {
                var joined = IsJoinColumn(source);
                var ordinaryBinding = target.Kind != ConfigurationRelationReferenceKind.Column && HasExplicitOrdinaryTarget(source);
                if (!joined && !ordinaryBinding) continue;
                var path = joined ? ReadPath(source) : [];
                if (path is null) continue;
                // 读计划和回填用来源主键标识记录，包括只投影名称或标量的联接。
                if (joined)
                    AddPrimaryKey(source.ConfigTableId, path);
                if (ordinaryBinding)
                    _ = ResolveTarget(source, path);
                foreach (var dependency in path.Distinct())
                {
                    if (!dependents.TryGetValue(dependency, out var consumers)) dependents.Add(dependency, consumers = []);
                    consumers.Add(source.Id);
                }
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                invalid?.Invoke(source);
            }
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        var remaining = new Queue<ConfigurationRelationReference>();
        remaining.Enqueue(target);
        while (remaining.TryDequeue(out var reference))
            if (dependents.TryGetValue(reference, out var consumers))
                foreach (var consumer in consumers)
                    if (found.Add(consumer)) remaining.Enqueue(new(ConfigurationRelationReferenceKind.Column, consumer));
        if (target.Kind == ConfigurationRelationReferenceKind.Column) found.Remove(target.Id);
        return found;

        // 与实际回填一样，表以项目内配置 ID 定位，列以 MySQL 大小写规则匹配。
        ColumnMetadata? FindColumn(string tableId, string name) =>
            columnsByTable.GetValueOrDefault(tableId)?[name].SingleOrDefault();

        // 实体联接需要真实主键，即使输出字段或级联业务键使用另一列。
        void AddPrimaryKey(string tableId, ICollection<ConfigurationRelationReference> path)
        {
            if (FindColumn(tableId, "id") is { IsVirtualColumn: 0 } key)
                path.Add(new(ConfigurationRelationReferenceKind.Column, key.Id));
        }

        // 完整路径由当前目录中的实际关系与目标字段组成。任一层无效时不从相似名称推断引用。
        List<ConfigurationRelationReference>? ReadPath(ColumnMetadata source)
        {
            var parts = RelationStorageColumns.ReadJoinPath(source).Split('.');
            if (parts.Length < 2 || parts.Any(part => !MetadataValidation.IsIdentifier(part))) return null;
            var tableId = source.ConfigTableId;
            var ids = new List<ConfigurationRelationReference>();
            ColumnMetadata? arraySource = null;
            if (parts.Length == 2)
            {
                var controls = crossControls[tableId].Where(control => control.levels.Any(MatchesSlot)).ToArray();
                if (controls.Length > 0) return ReadCascadePath(source, controls, parts[1], MatchesSlot);
                // 数组名称与同前缀单值外键可以共存。按已声明的辅助名称和路径识别实际数组。
                arraySource = new[] { FindColumn(tableId, parts[0] + "_ids"), FindColumn(tableId, parts[0]) }
                    .OfType<ColumnMetadata>().FirstOrDefault(column => MultiNameStorageColumns.IsDeclaredNameJoin(column, source));
            }
            foreach (var segment in parts[..^1])
            {
                var relation = arraySource ?? FindColumn(tableId, segment + "_id") ?? FindColumn(tableId, segment) ??
                    (parts.Length == 2 ? FindColumn(tableId, segment + "_ids") : null);
                if (relation is null || relation.IsVirtualColumn != 0 || ResolveTarget(relation, ids) is not { } table)
                    return null;
                ids.Add(new(ConfigurationRelationReferenceKind.Column, relation.Id));
                tableId = table.Id;
            }
            var leaf = FindColumn(tableId, parts[^1]);
            if (leaf is null || leaf.IsVirtualColumn != 0) return null;
            ids.Add(new(ConfigurationRelationReferenceKind.Column, leaf.Id));
            AddDisplayReferences(source, leaf, ids);
            return ids;

            bool MatchesSlot(CrossTableDictionaryLevel level) => CrossTableStorageColumns.MatchesJoinLayer(parts[0], level.Prefix);
        }

        // 级联层位可以没有字段记录。直接联接应保护实际控制列、目标字段及层定义使用的键和名称。
        List<ConfigurationRelationReference>? ReadCascadePath(
            ColumnMetadata source,
            (ColumnMetadata column, IReadOnlyList<CrossTableDictionaryLevel> levels)[] controls,
            string field, Func<CrossTableDictionaryLevel, bool> matchesSlot)
        {
            var selected = controls.SelectMany(control => control.levels.Where(matchesSlot)).Distinct().ToArray();
            if (selected.Length != 1 || ByName(selected[0].Table) is not { } targetTable ||
                FindColumn(targetTable.Id, field) is not { IsVirtualColumn: 0 } leaf) return null;

            var references = new List<ConfigurationRelationReference> { new(ConfigurationRelationReferenceKind.Column, leaf.Id) };
            AddDisplayReferences(source, leaf, references);
            foreach (var (control, levels) in controls)
            {
                references.Add(new(ConfigurationRelationReferenceKind.Column, control.Id));
                foreach (var level in levels)
                {
                    if (ByName(level.Table) is not { } table) return null;
                    references.Add(new(ConfigurationRelationReferenceKind.Table, table.Id));
                    AddPrimaryKey(table.Id, references);
                    foreach (var name in new[]{level.IdField, level.NameField, level.ParentField})
                        if (columns.SingleOrDefault(candidate => candidate.ConfigTableId == table.Id &&
                            string.Equals(candidate.ColumnName, name, StringComparison.OrdinalIgnoreCase)) is { } member)
                            references.Add(new(ConfigurationRelationReferenceKind.Column, member.Id));
                    if (FindColumn(control.ConfigTableId, level.Prefix + "_id") is { } slot)
                        references.Add(new(ConfigurationRelationReferenceKind.Column, slot.Id));
                }
            }
            return references;
        }

        // 回填的隐式辅助列沿目标 ID 的显示配置。若辅助列显式定义了联接，则由自己的路径登记。
        void AddDisplayReferences(ColumnMetadata source, ColumnMetadata leaf, List<ConfigurationRelationReference> references)
        {
            if (tables[source.ConfigTableId].IsRongyu != 1 ||
                !source.ColumnName.EndsWith("_id", StringComparison.Ordinal) || !leaf.ColumnName.EndsWith("_id", StringComparison.Ordinal)) return;
            var cacheName = MetadataStoragePolicy.Auxiliary(source);
            if (cacheName.Length == 0) return;
            var cache = FindColumn(source.ConfigTableId, cacheName);
            if (cache is null ? !HasImplicitDisplay(source) : cache.IsVirtualColumn != 0 || IsJoinColumn(cache)) return;
            var name = MetadataStoragePolicy.Auxiliary(leaf);
            if (name.Length == 0) return;
            if (FindColumn(leaf.ConfigTableId, name) is { IsVirtualColumn: 0 } display)
            {
                AddColumns(display);
                return;
            }
            if (tables[leaf.ConfigTableId].IsRongyu != 0 || leaf.ControlKind == "CascadeTree" ||
                !MetadataStoragePolicy.IsRelationColumn(leaf)) return;
            var label = leaf.ControlKind is "List" or "SelectPage"
                ? SelectionControlDetail.DeclaredNameField(leaf.ControlDetail) : "name";
            var displayReferences = new List<ConfigurationRelationReference>();
            if (ResolveTarget(leaf, displayReferences) is not { } table ||
                FindColumn(table.Id, label) is not { IsVirtualColumn: 0 } value) return;
            references.AddRange(displayReferences);
            AddColumns(value);

            // 联接同时依赖目标值和来源物理副列，修改任意一端都需要复核原回填计划。
            void AddColumns(ColumnMetadata display)
            {
                references.Add(new(ConfigurationRelationReferenceKind.Column, display.Id));
                if (cache is not null && cache.LogicalType == display.LogicalType &&
                    CrossTableStorageColumns.IsPlainAuxiliary(cache))
                    references.Add(new(ConfigurationRelationReferenceKind.Column, cache.Id));
            }
        }

        // 与物理结构使用同一规则，只登记实际生成的显示副列，避免阻塞未发布草稿。
        bool HasImplicitDisplay(ColumnMetadata source)
        {
            displayCatalog ??= new()
            {
                YzProjectId = tables.Values.Select(table => table.YzProjectId).FirstOrDefault(id => id.Length > 0) ?? source.YzProjectId,
                ConfigTables = tables.Values.ToList(), ConfigColumns = columns.ToList(), ConfigPages = pages.Values.ToList()
            };
            if (!implicitDisplays.TryGetValue(source.ConfigTableId, out var generated))
            {
                generated = RelationStorageColumns.ForTable(displayCatalog, tables[source.ConfigTableId])
                    .Where(column => column.Id.StartsWith(RelationStorageColumns.JoinDisplayIdPrefix, StringComparison.Ordinal))
                    .Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
                implicitDisplays.Add(source.ConfigTableId, generated);
            }
            return generated.Contains(RelationStorageColumns.JoinDisplayIdPrefix + source.Id);
        }

        TableMetadata? ResolveTarget(ColumnMetadata relation, List<ConfigurationRelationReference> path)
        {
            // 复选的单段表名、四段及 JSON 都按实际候选规则解析，显式绑定优先于旧字段名前缀。
            var checkbox = relation.ControlKind == "MultiCheckBoxDatabase";
            var (tableIds, tableNames, pageIds) = checkbox
                ? DatabaseCheckboxDefinition.Parse(relation.ControlDetail).TargetReferences(relation)
                : OrdinaryTargetReferences(relation);
            TableMetadata? resolved = null;
            foreach (var (keys, resolve) in new (string[] Keys, Func<string, TableMetadata?> Resolve)[]
                { (tableIds, ById), (pageIds, ByPage), (tableNames, ByName) })
            {
                foreach (var key in keys)
                {
                    if (!checkbox && string.IsNullOrWhiteSpace(key)) continue;
                    if (resolve(key) is not { } candidate || resolved is not null && candidate.Id != resolved.Id) return null;
                    resolved = candidate;
                }
            }
            if (resolved is null && !checkbox)
            {
                // 旧关系按已匹配字段的真实名称推导目标，路径片段的大小写和外键全名写法不参与查表。
                if (relation.ControlKind == "List" || MetadataStoragePolicy.IsRelationColumn(relation) &&
                    string.IsNullOrWhiteSpace(relation.ControlDetail))
                    resolved = ByName(MetadataNames.LegacySingleTargetName(relation));
                else if (tables.TryGetValue(relation.ConfigTableId, out var owner))
                    resolved = RelationStorageColumns.LegacyStoredJoinTarget(tables.Values, owner.YzProjectId, owner, relation);
                if (resolved is null && string.IsNullOrWhiteSpace(relation.ControlDetail) &&
                    relation.ColumnName.EndsWith("_ids", StringComparison.Ordinal))
                    resolved = ByName(relation.ColumnName[..^4]);
            }
            if (resolved is null) return null;
            path.Add(new(ConfigurationRelationReferenceKind.Table, resolved.Id));
            AddPrimaryKey(resolved.Id, path);
            foreach (var pageId in pageIds.Where(id => !string.IsNullOrWhiteSpace(id)))
                path.Add(new(ConfigurationRelationReferenceKind.Page, pageId));
            return resolved;
        }

        static (string[] TableIds, string[] TableNames, string[] PageIds) OrdinaryTargetReferences(ColumnMetadata relation)
        {
            var detail = relation.ControlKind is "List" or "SelectPage" or "MultiSelectPage"
                ? Definition(relation.ControlDetail) : new JsonObject();
            var tree = relation.ControlKind == "CascadeTree" ? ReadExplicitSelfTree(relation.ControlDetail) : null;
            var targetName = tree is { } selfTree ? Text(selfTree, "table") : Value(detail, "table");
            return ([relation.LinkConfigTableId, Value(detail, "tableId")],
                [Extra(relation, "joinTable"), targetName], [Extra(relation, "linkConfigPageId"), Value(detail, "pageId")]);
        }

        TableMetadata? ById(string id) => tables.GetValueOrDefault(id);
        TableMetadata? ByPage(string id) => pages.TryGetValue(id, out var page) ? ById(page.ConfigTableId) : null;
        TableMetadata? ByName(string name) => tableNames[name].SingleOrDefault();
    }

    /// <summary>沿原布尔标志识别实际的联接字段。</summary>
    internal static bool IsJoinColumn(ColumnMetadata source) => Flag(Extra(source, "isJoinColumn"));

    /// <summary>普通外键的已登记标识也参与生成关系校验，选择和级联控件继续沿各自守卫。</summary>
    private static bool HasExplicitOrdinaryTarget(ColumnMetadata source) =>
        source.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
        source.ControlKind is not ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree") &&
        (!string.IsNullOrWhiteSpace(source.LinkConfigTableId) || !string.IsNullOrWhiteSpace(Extra(source, "linkConfigPageId")));

    /// <summary>读取自树明确声明的实际字典，供字段联接和元数据引用检查共用。</summary>
    internal static JsonElement? ReadExplicitSelfTree(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (!IsUniqueObject(root)) throw new InvalidOperationException("级联配置结构无效。");
            if (CascadeSourceMode.Read(root) != "selfTree") return null;
            if (!root.TryGetProperty("selfTree", out var tree) || !IsUniqueObject(tree) ||
                !MetadataValidation.IsIdentifier(Text(tree, "table")))
                throw new InvalidOperationException("自树配置未声明有效的目标表。");
            return tree.Clone();
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException("级联配置结构无效。", error);
        }
    }

    /// <summary>联接和控件引用使用相同的无重复键约束。</summary>
    private static bool IsUniqueObject(JsonElement value) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() == value.EnumerateObject().Count();

    /// <summary>结构化定义允许空值，重复键或非对象根节点不被解释为映射。</summary>
    private static JsonObject Definition(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new();
        using var parsed = JsonDocument.Parse(text);
        if (!IsUniqueObject(parsed.RootElement))
            throw new InvalidOperationException("控件配置结构无效。");
        return JsonNode.Parse(text)!.AsObject();
    }
    /// <summary>映射值只接受字符串或数值标识，复杂节点不会被转成可执行表达式。</summary>
    private static string Value(JsonObject source, string name) => source[name] is null ? "" : source[name]!.GetValueKind() is JsonValueKind.String or JsonValueKind.Number ? source[name]!.ToString() : throw new InvalidOperationException("映射字段类型无效。");
    /// <summary>只读取元数据扩展键的存储文本，不执行其中的表达式。</summary>
    private static string Extra(MetadataRecord row, string name) => row.Extra.TryGetValue(name, out var value) ? value.ToString() : "";
    /// <summary>索引引用快照仅按明确属性读取定位文本。</summary>
    private static string Text(JsonElement row, string name) => row.TryGetProperty(name, out var value) ? value.ToString() : "";
    /// <summary>按原标志协议识别启用值。</summary>
    private static bool Flag(string value) => value is "1" or "true" or "True";
    /// <summary>排序只接受无符号十进制 ID，异常值排到默认位置。</summary>
    private static long Id(string id) => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
    /// <summary>保留索引字段可空整数排序，不把未知值猜作有效排序。</summary>
    private static int? Integer(JsonElement row, string name) => int.TryParse(Text(row, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    /// <summary>对象归属来自当前项目快照，显式跨项目值不得进入扫描。</summary>
    private static bool Owned(MetadataRecord row, MetadataCatalog catalog) => string.IsNullOrEmpty(row.YzProjectId) || row.YzProjectId == catalog.YzProjectId;
    /// <summary>兼容旧索引快照未带项目键，显式冲突一律拒绝。</summary>
    private static bool JsonOwned(JsonElement row, MetadataCatalog catalog) => string.IsNullOrWhiteSpace(Text(row, "yzProjectId")) || Text(row, "yzProjectId") == catalog.YzProjectId;
    /// <summary>仅在未配置映射时采用控件约定默认值。</summary>
    private static string Default(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
