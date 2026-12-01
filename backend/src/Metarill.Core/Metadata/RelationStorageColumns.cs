namespace Metarill.Core.Metadata;

/// <summary>结构、存储与生成共用辅助列扩展入口，避免同一关系在不同层产生不同物理定义。</summary>
public static class RelationStorageColumns
{
    /// <summary>级联包含跨表派生，再补普通冗余多值缓存；所有扩展只返回新集合。</summary>
    public static IReadOnlyList<ColumnMetadata> Expand(TableMetadata table,IEnumerable<ColumnMetadata> declared)=>MultiNameStorageColumns.Expand(table,CascadeTreeStorageColumns.Expand(table,declared));

    /// <summary>定向结构操作复用完整表的物理定义。删列只带走没有显式配置且不再被其他关系使用的附属列。</summary>
    public static IReadOnlyList<ColumnMetadata> SelectPhysicalOperationColumns(MetadataCatalog catalog, TableMetadata table,
        ColumnMetadata source, bool deleting)
    {
        var declared = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id).ToArray();
        var physical = MetadataStoragePolicy.Compile(table, declared).PhysicalColumns;
        var primary = physical.SingleOrDefault(column => column.Id == source.Id)
            ?? throw new InvalidOperationException("指定字段不是该表的实际存储字段。");
        var names = CompanionNames(table, source);
        if (deleting)
        {
            // 分享者按名称判断，生成列的内部 ID 可能随共享级联配置顺序改变。
            var shared = declared.Where(other => other.Id != source.Id)
                .SelectMany(other => CompanionNames(table, other)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (shared.Contains(primary.ColumnName))
                throw new InvalidOperationException("字段仍由其他关系使用，请先调整关系配置。");
            names.ExceptWith(shared);
            names.ExceptWith(declared.Select(column => column.ColumnName));
        }

        return [primary, ..physical.Where(column => column.Id != primary.Id && names.Contains(column.ColumnName))
            .OrderBy(column => column.ColumnName, StringComparer.Ordinal)];
    }

    /// <summary>单控件试算只用于识别所需列名，实际类型、显式优先及稀疏存储由完整表定义决定。</summary>
    private static HashSet<string> CompanionNames(TableMetadata table, ColumnMetadata source)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source.IsVirtualColumn != 0 || !MetadataStoragePolicy.IsRelationColumn(source) ||
            (source.Extra.TryGetValue("isJoinColumn", out var join) && (join.ToString() == "1" || join.ValueKind == System.Text.Json.JsonValueKind.True)))
            return names;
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
