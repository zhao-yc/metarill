using System.Globalization;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Compatibility;

/// <summary>复制时按目标项目中的真实表、页和字段重映射关联标识，缺失或有歧义时阻断整笔复制。</summary>
internal sealed class TableCopyReferences(MetadataCatalog source, MetadataCatalog target, long sourceTableId,
    long newTableId, IReadOnlyDictionary<long, long> copiedColumns)
{
    private static readonly HashSet<string> TableKeys = new(StringComparer.OrdinalIgnoreCase)
        { "tableId", "configTableId", "linkConfigTableId", "targetTableId" };
    private static readonly HashSet<string> PageKeys = new(StringComparer.OrdinalIgnoreCase)
        { "pageId", "configPageId", "linkConfigPageId", "targetPageId" };
    // 固定父级归属引用来源父表的字段，也按该字段所属的实际表重绑。
    private static readonly HashSet<string> ColumnKeys = new(StringComparer.OrdinalIgnoreCase)
        { "columnId", "configColumnId", "combineSuperColumnId", FixedListParentOwner.PropertyName };

    /// <summary>显式关系及显示缓存一起更新。目标页必须实际归属同一个关联表。</summary>
    internal void Rebind(Dictionary<string, object?> row, string tableKey, string tableNameKey, string pageKey, string pageNameKey)
    {
        var oldTable = SqlRowStore.Id(row, tableKey);
        var oldPage = SqlRowStore.Id(row, pageKey);
        PageMetadata? resolvedPage = null;
        if (oldPage != 0)
        {
            var sourcePage = SourcePage(Text(oldPage));
            if (oldTable != 0 && sourcePage.ConfigTableId != Text(oldTable))
                throw new InvalidOperationException("复制的关系页和关联表不一致。");
            resolvedPage = Page(Text(oldPage));
            row[pageKey] = resolvedPage.Id;
            row[pageNameKey] = resolvedPage.Name;
        }
        if (oldTable == 0) return;
        var resolvedTable = Table(Text(oldTable));
        if (resolvedPage is not null && resolvedPage.ConfigTableId != resolvedTable.Id)
            throw new InvalidOperationException("目标关联页和关联表不一致。");
        row[tableKey] = resolvedTable.Id;
        row[tableNameKey] = resolvedTable.Name;
    }

    /// <summary>按当前控件及启用模式重绑实际引用，级联标题、未启用草稿和扩展值沿用原配置。</summary>
    internal string RebindControl(string detail, string control)
    {
        var root = JsonNode.Parse(detail) as JsonObject ?? throw new InvalidOperationException("复制的控件配置必须为 JSON 对象。");
        var changed = RebindBindings(root);
        if (control == "CascadeTree")
        {
            IEnumerable<JsonObject> activeLevels = CascadeSourceMode.Read(root) switch
            {
                "selfTree" when root["selfTree"] is JsonObject tree => [tree],
                "crossTable" when root["levels"] is JsonArray levels => levels.OfType<JsonObject>(),
                _ => []
            };
            foreach (var level in activeLevels)
                changed |= RebindBindings(level);
        }
        return changed ? root.ToJsonString() : detail;
    }

    /// <summary>兼容旧关系只写物理表名的配置，同名表仍必须已在目标项目登记。</summary>
    internal void RequireTableName(string name)
    {
        if (string.IsNullOrEmpty(name)) return;
        var definition = RequireUnique(source.ConfigTables.Where(item => item.TableName == name), "源关系表 " + name);
        _ = Table(definition.Id);
    }

    /// <summary>普通字段也能声明关联表名。已有明确表或页 ID 时沿用原重绑结果。</summary>
    internal void RequireNamedJoinTable(ColumnMetadata column)
    {
        if (column.IsVirtualColumn == 0 && column.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
            column.LinkConfigTableId.Length == 0 && column.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length == 0)
            RequireTableName(column.Extra.GetValueOrDefault("joinTable").ToString());
    }

    /// <summary>只收集实际联接首段可能使用的旧整数键，未参加联接的同名业务键不推断字典。</summary>
    internal static IReadOnlyList<(ColumnMetadata Foreign, string ProjectionId)> LegacyJoinCandidates(IReadOnlyList<ColumnMetadata> columns)
    {
        var byName = columns.ToLookup(column => column.ColumnName, StringComparer.OrdinalIgnoreCase);
        var result = new List<(ColumnMetadata, string)>();
        foreach (var projection in columns.Where(column => column.IsVirtualColumn == 0 && ConfigurationReferenceRules.IsJoinColumn(column)))
        {
            var path = RelationStorageColumns.ReadJoinPath(projection).Split('.');
            if (path.Length < 2) continue;
            var foreign = byName[path[0] + "_id"].FirstOrDefault() ?? byName[path[0]].FirstOrDefault();
            if (foreign is { IsVirtualColumn: 0, LogicalType: "int64", ControlKind: "" or "Text" } &&
                foreign.ColumnName.EndsWith("_id", StringComparison.Ordinal) && !MetadataStoragePolicy.IsRelationColumn(foreign))
                result.Add((foreign, projection.Id));
        }
        return result;
    }

    /// <summary>用原字段引用规则复核真正使用的旧外键，避免同前缀多值或级联被当作普通字典。</summary>
    internal void RequireLegacyJoinTables(IReadOnlyList<(ColumnMetadata Foreign, string ProjectionId)> candidates)
    {
        if (candidates.Count == 0) return;
        var tables = source.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var pages = source.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        foreach (var uses in candidates.GroupBy(candidate => candidate.Foreign.Id, StringComparer.Ordinal))
        {
            var foreign = uses.First().Foreign;
            var owner = tables[foreign.ConfigTableId];
            if (RelationStorageColumns.LegacyStoredJoinTarget(tables.Values, source.YzProjectId, owner, foreign) is not { } dictionary)
                continue;
            var consumers = ConfigurationReferenceRules.FindRelationConsumers(source.ConfigColumns, tables, pages,
                new(ConfigurationRelationReferenceKind.Column, foreign.Id));
            if (uses.Any(use => consumers.Contains(use.ProjectionId)))
                _ = Table(dictionary.Id);
        }
    }

    /// <summary>明确的表、页 ID 由原引用重绑。旧下拉只有表名或字段名时沿用配置保存的字典查找规则。</summary>
    internal void RequireListTable(ColumnMetadata column)
    {
        if (ConfigurationListRules.ReadDefinition(column, null) is { TableId: "", PageId: "" } definition)
            RequireTableName(definition.TargetLookup(column, null).Name);
    }

    /// <summary>使用复选发布时的目标规则。旧表名和列名只在没有明确关联时决定字典。</summary>
    internal void RequireCheckboxTables(ColumnMetadata column)
    {
        var definition = DatabaseCheckboxDefinition.Parse(column.ControlDetail);
        foreach (var name in definition.TargetReferences(column).TableNames)
            RequireTableName(name);
    }

    /// <summary>只识别当前绑定对象上的标量标识，防止标题键和附加配置被误作数据库引用。</summary>
    private bool RebindBindings(JsonObject binding)
    {
        var changed = false;
        foreach (var item in binding.ToArray())
        {
            if (item.Value is not JsonValue value) continue;
            if (item.Key.Equals("table", StringComparison.OrdinalIgnoreCase)
                || item.Key.Equals("tableName", StringComparison.OrdinalIgnoreCase))
            {
                RequireTableName(value.ToString());
                continue;
            }
            if (!TableKeys.Contains(item.Key) && !PageKeys.Contains(item.Key) && !ColumnKeys.Contains(item.Key)) continue;
            var id = value.ToString();
            if (id is "" or "0") continue;
            var found = TableKeys.Contains(item.Key) ? Table(id).Id : PageKeys.Contains(item.Key) ? Page(id).Id : Column(id);
            if (found == id) continue;
            binding[item.Key] = found;
            changed = true;
        }
        return changed;
    }

    private TableMetadata Table(string id)
    {
        var table = source.ConfigTables.SingleOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("源表字段引用了源项目以外的配置表。");
        if (id == Text(sourceTableId)) return new TableMetadata { Id = Text(newTableId), Name = table.Name, TableName = table.TableName };
        return RequireUnique(target.ConfigTables.Where(item => item.TableName == table.TableName), "关联表 " + table.TableName);
    }

    private PageMetadata SourcePage(string id) => source.ConfigPages.SingleOrDefault(item => item.Id == id)
        ?? throw new InvalidOperationException("源表字段引用了源项目以外的配置页。");

    private PageMetadata Page(string id)
    {
        var page = SourcePage(id);
        var owner = Table(page.ConfigTableId);
        var type = PageType(page);
        return RequireUnique(target.ConfigPages.Where(item => item.ConfigTableId == owner.Id && item.Name == page.Name
            && PageType(item) == type), "关联页 " + owner.TableName + "/" + page.Name);
    }

    /// <summary>旧页面未保存类型时，生成器同样使用普通页。单选和多选继续独立匹配。</summary>
    private static string PageType(PageMetadata page) => page.Extra.GetValueOrDefault("type").ToString() is { Length: > 0 } type ? type : "0";

    private string Column(string id)
    {
        var column = source.ConfigColumns.SingleOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("源表字段引用了源项目以外的配置列。");
        if (column.ConfigTableId == Text(sourceTableId)) return Text(copiedColumns[long.Parse(id, CultureInfo.InvariantCulture)]);
        var owner = Table(column.ConfigTableId);
        return RequireUnique(target.ConfigColumns.Where(item => item.ConfigTableId == owner.Id && item.ColumnName == column.ColumnName),
            "关联字段 " + owner.TableName + "." + column.ColumnName).Id;
    }

    private static T RequireUnique<T>(IEnumerable<T> values, string description)
    {
        var matches = values.Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("目标项目缺少唯一的" + description + "。");
        return matches[0];
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
