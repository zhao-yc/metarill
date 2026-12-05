using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal sealed record FixedParentRelationBinding(ColumnModel SourceParentColumn, TableModel SourceParent, ColumnModel OwnerColumn,
    TableModel TargetParent, ColumnModel TargetParentColumn);
internal sealed record FixedParentRelationResult(bool Declared, FixedParentRelationBinding? Binding, string? Reason);

/// <summary>只编译显式声明的一跳源父归属字段；不猜字段名，不生成任意路径解释器。</summary>
internal static class FixedParentRelationCompilation
{
    internal const string PageOnlyReason = "固定源父归属仅在页面声明。请在表级字段声明归属，或清除页面中的归属声明。";

    /// <summary>声明保存在已有control_detail中，数据库重载与重复生成均能保留，无需新增物理列。</summary>
    internal static bool HasDeclaration(ColumnModel column) => column.Source.ControlKind == "List" && ReadOwner(column.Source.ControlDetail) is not null;

    /// <summary>旧页面覆盖也参与用途判断，未补表级定义前不得回退成普通候选。</summary>
    internal static bool HasDeclaration(GenerationModel model, PageModel page, ColumnModel column) =>
        HasDeclaration(column) || column.Source.ControlKind == "List" && ReadPageOwner(PageField(model, page, column)) is not null;

    /// <summary>在物理模型筛选前识别仅页面声明，隐藏和虚拟字段同样保留修复位置。</summary>
    internal static bool IsPageOnly(ColumnMetadata column, PageColumnMetadata field) =>
        column.ControlKind == "List" && ReadPageOwner(field) is not null && ReadOwner(column.ControlDetail) is null;

    /// <summary>所有边都按稳定ID和显式FK核验；来源父与目标父是不同绑定，客户端只提供来源上下文。</summary>
    internal static FixedParentRelationResult Resolve(GenerationModel model, PageModel page, ColumnModel source,
        IReadOnlyList<TableModel> sourceParents, IReadOnlyList<TableModel> targetParents, IReadOnlyList<(ColumnModel Column, string Source)> targetScopes)
    {
        if (source.Source.ControlKind != "List") return new(false, null, null);
        var value = ReadOwner(source.Source.ControlDetail);
        var overridden = ReadPageOwner(PageField(model, page, source));
        if (value is null) return overridden is null ? new(false, null, null) : new(true, null, PageOnlyReason);
        FixedParentRelationResult Gap(string reason) => new(true, null, "固定源父归属关系尚未支持：" + reason);
        try
        {
            if (!FixedListParentOwner.TryGetId(value, out _)) return Gap("必须声明归属字段的稳定ID。");
            if (overridden is not null && overridden != value) return Gap("页面不能替换字段固定归属声明。");
            if (sourceParents.Count != 1 || targetParents.Count != 1) return Gap("必须具有唯一来源父与唯一目标父。");
            var parent = sourceParents[0]; var targetParent = targetParents[0];
            var sourceScope = page.Scopes.Where(scope => scope.Source == "parent").DistinctBy(scope => scope.Column.Source.Id).ToArray();
            var targetScope = targetScopes.Where(scope => scope.Source == "parent").DistinctBy(scope => scope.Column.Source.Id).ToArray();
            if (sourceScope.Length != 1 || targetScope.Length != 1) return Gap("父范围必须由一个固定字段绑定。");
            var sourceParentColumn = sourceScope[0].Column; var targetParentColumn = targetScope[0].Column;
            var owner = parent.Columns.SingleOrDefault(column => column.Source.Id == value);
            if (source.Source.LinkConfigTableId != targetParentColumn.Source.ConfigTableId || sourceParentColumn.Source.LinkConfigTableId != parent.Source.Id || targetParentColumn.Source.LinkConfigTableId != targetParent.Source.Id ||
                owner is null || owner.Source.LinkConfigTableId != targetParent.Source.Id) return Gap("来源父、归属字段或目标父外键没有完整显式声明。");
            var sourceTable = model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId);
            var target = model.Tables.Single(table => table.Source.Id == source.Source.LinkConfigTableId);
            if (!IsStoredInteger(sourceTable, sourceParentColumn) || !IsStoredInteger(target, targetParentColumn) || !IsStoredInteger(parent, owner))
                return Gap("归属边必须是物理单值整数外键。");
            if (parent.Source.Id == targetParent.Source.Id || !HasProjectKey(parent) || !HasProjectKey(targetParent))
                return Gap("归属表必须独立且具有真实项目字段。");
            if (parent.Source.Id == "2076977530983813120")
            {
                if (targetParent.Columns.Count(column => column.Source.ColumnName is "is_view" or "is_function_table") != 2 ||
                    targetParent.Columns.Where(column => column.Source.ColumnName is "is_view" or "is_function_table").Any(column => column.Type is not ("int?" or "bool?"))) return Gap("索引归属缺少物理表判定字段。");
                if (target.Columns.Count(column => column.Source.ColumnName is "is_virtual_column" or "is_join_column") != 2 ||
                    target.Columns.Where(column => column.Source.ColumnName is "is_virtual_column" or "is_join_column").Any(column => column.Type is not ("int?" or "bool?")) ||
                    !target.Columns.Any(column => column.Source.ColumnName == "control_kind" && column.Type == "string?")) return Gap("索引候选缺少已声明物理列判定字段。");
            }
            return new(true, new(sourceParentColumn, parent, owner, targetParent, targetParentColumn), null);

            bool IsStoredInteger(TableModel table, ColumnModel column) =>
                column.Type is "long" or "long?" && !column.IsJsonArray &&
                FixedListParentOwner.IsStoredInteger(column.Source, MetadataStoragePolicy.ForTable(model.Catalog, table.Source));

            bool HasProjectKey(TableModel table) => table.Source is { IsView: 0, IsFunctionTable: 0 } &&
                table.Columns.Any(column => column.Source.ColumnName == "yz_project_id" && IsStoredInteger(table, column));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return Gap("声明无法安全编译。"); }
    }

    /// <summary>只看当前页对同一稳定字段的原覆盖，不读取其它发布页。</summary>
    private static PageColumnMetadata? PageField(GenerationModel model, PageModel page, ColumnModel column) =>
        model.Catalog.ConfigPageColumns.SingleOrDefault(field => field.ConfigPageId == page.Source.Id && field.ConfigColumnId == column.Source.Id);

    private static string? ReadPageOwner(PageColumnMetadata? field) => ReadOwner(field?.Extra.GetValueOrDefault("controlDetail").ToString());

    /// <summary>只识别固定归属键，原控件 JSON 的语法仍由关系定义入口检查。</summary>
    private static string? ReadOwner(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return null;
        try
        {
            using var definition = JsonDocument.Parse(detail);
            return definition.RootElement.ValueKind == JsonValueKind.Object ? FixedListParentOwner.Read(definition.RootElement) : null;
        }
        catch (JsonException) { return null; }
    }
}
