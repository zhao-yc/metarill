using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Generation;

/// <summary>辅助列从已发布目标目录固定绑定，客户端开关不能改变读取路径。</summary>
internal sealed record ListOptionDetailProjection(ColumnModel Column, string Label, bool InFilter, bool MenuAdminName = false)
{
    internal static ListOptionDetailProjection? Resolve(GenerationModel model, TableModel owner, PageModel page,
        ColumnModel relationSource, TableModel target, string? pageDetail)
    {
        var baseTarget = ForeignValidationRenderer.Target(model, relationSource);
        var options = ListOptionDetailDefinition.Resolve(relationSource.Source.ControlDetail, pageDetail,
            baseTarget is null || baseTarget.Source.Id == target.Source.Id);
        if (options.Field is not { } field) return null;
        // 全局描述候选行的范围，表配置仍必须属于当前发布项目。
        if (target.Source.YzProjectId.Length > 0 && target.Source.YzProjectId != model.Catalog.YzProjectId)
            throw new InvalidOperationException("下拉辅助字段必须来自当前项目的目标数据表。");
        var configured = ListOptionDetailDefinition.Require(target.Source, target.Columns.Select(column => column.Source).ToArray(), field);
        var source = target.Columns.Single(column => column.Source.Id == configured.Id);
        if (CustomPageMenuDisplayRenderer.UsesOptionAdminName(model, owner, page, relationSource, target, source))
            return new(source, ListOptionDetailDefinition.Label(configured), options.InFilter, MenuAdminName: true);

        var projection = source;
        if (source.Source.ControlKind is "List" or "SelectPage" && field.EndsWith("_id", StringComparison.Ordinal))
        {
            var name = SelectionDisplayFieldCompilation.NameField(target, source);
            var dictionary = ForeignValidationRenderer.Target(model, source);
            var label = dictionary?.Columns.SingleOrDefault(item =>
                item.Source.ColumnName.Equals(name, SelectionControlDetail.DisplayComparison(source.Source.ControlKind)));
            if (dictionary is not null && label is not null)
            {
                if (ManagerCredentialCompilation.IsCredential(dictionary, label) ||
                    ExactDataManageValues.IsSensitiveField(label.Source.ColumnName) ||
                    string.Equals(label.Source.ControlKind, "Password", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("下拉辅助字段的关联名称不可读取凭据。");
                var display = SelectionDisplayFieldCompilation.Resolve(target, source);
                // 仅复用与当前外键、实际字典字段一致的联接或缓存；缺少显示投影时回退原 ID。
                projection = NonRedundantSelectionCompilation.IsDisplay(source, display, label) ? display :
                    SelectionDisplayFieldCompilation.AutomaticSingle(target, source, label) ?? source;
            }
        }

        if (projection.IsJsonArray || ManagerCredentialCompilation.IsCredential(target, source) ||
            ManagerCredentialCompilation.IsCredential(target, projection) || ExactDataManageValues.IsSensitiveField(projection.Source.ColumnName))
            throw new InvalidOperationException("下拉辅助字段必须为可读取的非凭据单值。");
        return new(projection, ListOptionDetailDefinition.Label(configured), options.InFilter);
    }
}
