using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

/// <summary>结构、存储与生成共用辅助列扩展入口，避免同一关系在不同层产生不同物理定义。</summary>
public static class RelationStorageColumns
{
    public const string JoinDisplayIdPrefix = "__mt_auto_join_display_";

    /// <summary>沿用原维护对联接路径的解析，只去掉外围空白，保留每段标识符供后续校验。</summary>
    public static string ReadJoinPath(ColumnMetadata column) =>
        JavaWhitespace.TrimToEmpty(column.Extra.GetValueOrDefault("columnFullName").ToString());

    /// <summary>普通单值路径的简写和完整外键写法须指向同一声明字段。</summary>
    public static bool MatchesSingleJoinPath(ColumnMetadata column, string foreign, string member)
    {
        if (!foreign.EndsWith("_id", StringComparison.Ordinal)) return false;
        var path = ReadJoinPath(column);
        return path.Equals(foreign[..^3] + "." + member, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(foreign + "." + member, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>旧字段的显式联接可沿同名物理 BIGINT 键找到项目内实体。仅供联接路径和回填使用。</summary>
    public static TableMetadata? LegacyStoredJoinTarget(IEnumerable<TableMetadata> tables, string projectId,
        TableMetadata owner, ColumnMetadata key)
    {
        if (owner is not { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 } || !InProject(owner) ||
            GlobalCrossTableTarget.Declared(owner) || key.ConfigTableId != owner.Id || key.IsVirtualColumn != 0 ||
            IsJoin(key) || MetadataStoragePolicy.IsRelationColumn(key) || key.LogicalType != "int64" ||
            key.ControlKind is not ("" or "Text") || !string.IsNullOrWhiteSpace(key.ControlDetail) ||
            !key.ColumnName.EndsWith("_id", StringComparison.Ordinal) ||
            ExactDataManageValues.IsSensitiveField(key.ColumnName)) return null;

        var name = MetadataNames.LegacySingleTargetName(key);
        return tables.SingleOrDefault(target => target.TableName == name && InProject(target) &&
            target is { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 } && !GlobalCrossTableTarget.Declared(target));

        bool InProject(TableMetadata table) => table.YzProjectId.Length == 0 || table.YzProjectId == projectId;
    }

    /// <summary>级联包含跨表派生，再补普通冗余多值缓存；所有扩展只返回新集合。</summary>
    public static IReadOnlyList<ColumnMetadata> Expand(TableMetadata table,IEnumerable<ColumnMetadata> declared)=>MultiNameStorageColumns.Expand(table,CascadeTreeStorageColumns.Expand(table,declared));

    /// <summary>从实际联接终点补出显示副列。显式配置仍优先，所补字段不写回管理端配置。</summary>
    public static IReadOnlyList<ColumnMetadata> ForTable(MetadataCatalog catalog, TableMetadata table)
    {
        var columns = Expand(table, catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id));
        if (table is not { IsRongyu: 1, IsView: 0, IsFunctionTable: 0 }) return columns;
        var generated = new List<ColumnMetadata>();
        foreach (var source in columns.Where(column => column.IsVirtualColumn == 0 && IsJoin(column) &&
                     column.ColumnName.EndsWith("_id", StringComparison.Ordinal)))
        {
            var name = DisplayName(source);
            if (name.Length == 0 || ExactDataManageValues.IsSensitiveField(name) ||
                columns.Any(column => column.ColumnName.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                JoinDisplay(catalog, table, source) is not { } display) continue;

            generated.Add(new()
            {
                Id = JoinDisplayIdPrefix + source.Id, ConfigTableId = table.Id, YzProjectId = source.YzProjectId,
                Name = source.Name + "名称", SortNo = source.SortNo, ColumnName = name, ColumnType = display.ColumnType,
                LogicalType = display.LogicalType, ColumnLength = display.ColumnLength, Precision = display.Precision, Scale = display.Scale
            });
        }
        return generated.Count == 0 ? columns : [.. columns, .. generated];
    }

    // 错误的旧控件明细由原配置校验提示，结构计划不为它猜测名称。
    private static string DisplayName(ColumnMetadata source)
    {
        try { return MetadataStoragePolicy.Auxiliary(source); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return ""; }
    }

    // 结构只识别元数据能证明的标量类型。真正的读取范围和反向依赖仍由回填编译器校验。
    private static ColumnMetadata? JoinDisplay(MetadataCatalog catalog, TableMetadata table, ColumnMetadata source)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (visited.Add(source.Id))
            {
                var global = GlobalCrossTableTarget.Declared(table);
                var path = ReadJoinPath(source).Split('.');
                if (path.Length < 2 || !path[^1].EndsWith("_id", StringComparison.OrdinalIgnoreCase) ||
                    path.Any(segment => !MetadataValidation.IsIdentifier(segment)) || global && path.Length > 3) return null;
                var throughTree = false;
                foreach (var segment in path[..^1])
                {
                    var fields = Declared(table);
                    var relation = Field(fields, segment + "_id") ?? Field(fields, segment);
                    if (relation is null || Target(table, relation) is not { } target) return null;
                    throughTree |= relation.ControlKind == "CascadeTree";
                    table = target;
                }
                // 全局来源只生成已接入自树联接发布校验的形状，普通全局缓存继续使用显式定义。
                if (global && !throughTree) return null;
                var targetFields = Declared(table);
                if (Field(targetFields, path[^1]) is not { IsVirtualColumn: 0 } id) return null;
                var name = MetadataStoragePolicy.Auxiliary(id);
                if (name.Length == 0 || ExactDataManageValues.IsSensitiveField(name)) return null;
                var display = Field(targetFields, name);
                if (display is null && table.IsRongyu == 1 && IsJoin(id))
                {
                    // 中间字段也由联接生成时，沿它自己的显示配置读取副列类型；相互依赖的草稿不产生列。
                    source = id;
                    continue;
                }
                if (table.IsRongyu == 0 && display is null && Target(table, id) is { } dictionary)
                    display = Field(Declared(dictionary), SelectionControlDetail.DeclaredNameField(id.ControlKind is "List" or "SelectPage" ? id.ControlDetail : ""));
                return display is { IsVirtualColumn: 0 } && (display.LogicalType == "string" || MultiValueLabel.IsTyped(display.LogicalType)) &&
                    !ExactDataManageValues.IsSensitiveField(display.ColumnName) && display.ControlKind != "FileLibrary" ? display : null;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // 历史无效草稿不声明额外物理结构，保留原配置进行修复。
            return null;
        }
        return null;

        IReadOnlyList<ColumnMetadata> Declared(TableMetadata owner) =>
            Expand(owner, catalog.ConfigColumns.Where(column => column.ConfigTableId == owner.Id));

        TableMetadata? Target(TableMetadata owner, ColumnMetadata relation)
        {
            if (!MetadataStoragePolicy.IsRelationColumn(relation))
                return LegacyStoredJoinTarget(catalog.ConfigTables, catalog.YzProjectId, owner, relation);
            if (relation.IsVirtualColumn != 0 || relation.ControlKind is "MultiSelectPage" or "MultiCheckBoxDatabase" ||
                relation.ColumnName.EndsWith("_ids", StringComparison.Ordinal)) return null;
            var linkedPage = relation.Extra.GetValueOrDefault("linkConfigPageId").ToString();
            var detail = SelectionControlDetail.Resolve(relation.ControlKind is "List" or "SelectPage" ? relation.ControlDetail : "", null);
            var treeTable = relation.ControlKind == "CascadeTree" ? ReadTreeTable(relation.ControlDetail) : "";
            if (relation.ControlKind == "CascadeTree" && treeTable.Length == 0) return null;
            var pages = new[] { detail.PageId, linkedPage }.Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            var ids = pages.Select(id => catalog.ConfigPages.Single(page => page.Id == id).ConfigTableId)
                .Append(relation.LinkConfigTableId).Append(detail.TableId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            var names = new[] { detail.Table, relation.Extra.GetValueOrDefault("joinTable").ToString(), treeTable }
                .Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length > 1 || names.Length > 1) return null;
            var target = ids.Length == 1
                ? catalog.ConfigTables.SingleOrDefault(candidate => candidate.Id == ids[0])
                : catalog.ConfigTables.SingleOrDefault(candidate => candidate.TableName == (names.FirstOrDefault() ??
                    (relation.ColumnName.EndsWith("_id", StringComparison.Ordinal) ? relation.ColumnName[..^3] : "")));
            return target is { IsFunctionTable: 0, IsView: 0 } && (target.YzProjectId.Length == 0 || target.YzProjectId == catalog.YzProjectId) &&
                (names.Length == 0 || names[0] == target.TableName) ? target : null;
        }
    }

    private static string ReadTreeTable(string detail)
    {
        using var document = JsonDocument.Parse(detail);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object && CascadeSourceMode.Read(root) == "selfTree" &&
            root.TryGetProperty("selfTree", out var tree) && tree.ValueKind == JsonValueKind.Object &&
            tree.TryGetProperty("table", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "" : "";
    }

    private static ColumnMetadata? Field(IEnumerable<ColumnMetadata> columns, string name) =>
        columns.SingleOrDefault(column => column.ColumnName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsJoin(ColumnMetadata column) =>
        column.Extra.TryGetValue("isJoinColumn", out var join) && (join.ValueKind == JsonValueKind.True || join.ToString() == "1");

    /// <summary>定向结构操作复用完整表的物理定义。删列只带走没有显式配置且不再被其他关系使用的附属列。</summary>
    public static IReadOnlyList<ColumnMetadata> SelectPhysicalOperationColumns(MetadataCatalog catalog, TableMetadata table,
        ColumnMetadata source, bool deleting)
    {
        var declared = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id).ToArray();
        var physical = MetadataStoragePolicy.ForTable(catalog, table).PhysicalColumns;
        var primary = physical.SingleOrDefault(column => column.Id == source.Id)
            ?? throw new InvalidOperationException("指定字段不是该表的实际存储字段。");
        var names = CompanionNames(catalog, table, source);
        if (deleting)
        {
            // 分享者按名称判断，生成列的内部 ID 可能随共享级联配置顺序改变。
            var shared = declared.Where(other => other.Id != source.Id)
                .SelectMany(other => CompanionNames(catalog, table, other)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (shared.Contains(primary.ColumnName))
                throw new InvalidOperationException("字段仍由其他关系使用，请先调整关系配置。");
            names.ExceptWith(shared);
            names.ExceptWith(declared.Select(column => column.ColumnName));
        }

        return [primary, ..physical.Where(column => column.Id != primary.Id && names.Contains(column.ColumnName))
            .OrderBy(column => column.ColumnName, StringComparer.Ordinal)];
    }

    /// <summary>单控件试算只用于识别所需列名，实际类型、显式优先及稀疏存储由完整表定义决定。</summary>
    private static HashSet<string> CompanionNames(MetadataCatalog catalog, TableMetadata table, ColumnMetadata source)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source.IsVirtualColumn != 0) return names;
        if (IsJoin(source))
        {
            if (table.IsRongyu == 1 && source.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
                DisplayName(source) is { Length: > 0 } display && JoinDisplay(catalog, table, source) is not null)
                names.Add(display);
            return names;
        }
        if (!MetadataStoragePolicy.IsRelationColumn(source)) return names;
        names.UnionWith(Expand(table, [source]).Where(column => column.Id != source.Id).Select(column => column.ColumnName));
        // 单值和已显式配置的冗余名称沿原表级显示字段。非冗余名称不能成为结构变更。
        if (table.IsRongyu == 1 && source.ControlKind != "CascadeTree")
        {
            var name = MetadataStoragePolicy.Auxiliary(source);
            if (name.Length != 0) names.Add(name);
        }
        return names;
    }
}
