using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>原平台父级是同库的活动记录，旧关联列以文本保存父记录的整数主键。</summary>
internal static class LegacyPlatformParent
{
    internal static bool Allows(GenerationModel model, TableModel table, PageModel page, ColumnModel column, TableModel parent) =>
        model.Catalog.YzProjectId == LegacyPlatformCommerce.Project && table.IsGlobal && column.Type == "string?" &&
        (LegacyPlatformCommerce.IsPage(table.Source, page.Source) || LegacyProjectMonitoring.IsPage(table.Source, page.Source)) &&
        parent.Source.YzProjectId == model.Catalog.YzProjectId &&
        (page.Source.Id, column.Source.ColumnName, parent.Source.TableName, parent.Source.Id) switch
        {
            ("2071000000000001001", "yz_project_id", "yz_project", "1669251289347932162") or
            ("2071000000000001002" or "2071000000000001003" or "2071000000000001004", "project_contract_id", "project_contract", "2071000000000000001") or
            ("2096806070709260288", "bank_account_id", "bank_account", "2096805747525554176") or
            ("2097212944302608384", "bank_transaction_id", "bank_transaction", "2096805771093348352") => true,
            (LegacyProjectMonitoring.ChildPageId, "project_monitor_target_id", "project_monitor_target", LegacyProjectMonitoring.TargetTableId) => true,
            _ => false
        };

    /// <summary>直接列表和详情必须同时限定实际父键和仍存在的父记录。</summary>
    internal static string ReadScope(TableModel parent) => ParseKey() + $$"""
        query = query.Where(record => session.Orm.Select<{{parent.EntityType}}>()
            .Where(parent => parent.Id == commerceParentId && parent.DeleteNo == null).Any());
""" + "\n";

    /// <summary>写入口在同事务中复核父记录并取当前锁。</summary>
    internal static string WriteCheck(TableModel parent, string locking) => ParseKey() + $$"""
        var commerceParent = session.Select<{{parent.EntityType}}>().Where(parent => parent.Id == commerceParentId && parent.DeleteNo == null);
        if ({{locking}}) commerceParent = commerceParent.ForUpdate();
        if ((await commerceParent.Limit(1).ToListAsync(parent => parent.Id, cancellationToken)).Count != 1)
            throw new UnauthorizedAccessException("父记录不存在或已删除。");
""" + "\n";

    private static string ParseKey() => """
        if (!long.TryParse(parentId, NumberStyles.None, CultureInfo.InvariantCulture, out var commerceParentId) ||
            commerceParentId <= 0 || parentId != commerceParentId.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("当前商务页面要求规范的父记录 ID。");
""" + "\n";
}
