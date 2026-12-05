using System.Globalization;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>选择控件的已知有效配置，沿平台保存共用的页级继承合同读取。</summary>
internal sealed record SelectionControlDefinition(string PageId,string NameField,string ButtonText,string WhereSql,string OrderBy)
{
    /// <summary>从生成页字段提取原覆盖，保持生成器使用的有效控件配置。</summary>
    internal static SelectionControlDefinition Resolve(ColumnModel column,PageColumnMetadata? settings)
    {
        var definition = SelectionControlDetail.Resolve(column.Source.ControlDetail,
            settings is null ? null : OriginalDetailContext.Text(settings.Extra, "controlDetail"),
            column.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString());
        return FromDetail(definition);
    }

    /// <summary>原弹窗及打包预检共用目标。普通列表不能回传单选结果，多选回执也不能写入单值字段。</summary>
    internal static (SelectionControlDefinition Definition, TableModel Table, PageModel Page, ColumnModel Name) ResolveTarget(
        GenerationModel model, ColumnModel column, PageColumnMetadata? settings)
    {
        var source = column.Source;
        var mode = SelectionControlDetail.TargetPageType(source.ControlKind)
            ?? throw new InvalidOperationException("选择控件类型未知。");
        var linkedPage = source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        var original = SelectionControlDetail.Resolve(source.ControlDetail, null, linkedPage);
        var effective = settings is null ? original : SelectionControlDetail.Resolve(source.ControlDetail,
            OriginalDetailContext.Text(settings.Extra, "controlDetail"), linkedPage);
        var target = model.Tables.SingleOrDefault(table => table.Pages.Any(page => page.Source.Id == effective.PageId));
        if (target is null)
            throw new InvalidOperationException("原选择页目标不存在：" + effective.PageId);
        if (target.Source.IsFunctionTable == 1)
            throw new InvalidOperationException("功能表没有可选择的记录：" + effective.PageId);
        if (!original.MatchesTarget(source, effective, target.Source) ||
            original.PageId.Length > 0 && !target.Pages.Any(page => page.Source.Id == original.PageId) ||
            mode == 1 && ForeignValidationRenderer.Target(model, column) is { } foreign && foreign.Source.Id != target.Source.Id)
            throw new InvalidOperationException("选择页目标与声明关联表不一致。");
        var targetPage = target.Pages.Single(page => page.Source.Id == effective.PageId);
        if (targetPage.Source.Extra.GetValueOrDefault("type").ToString() != mode.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException(mode == 1 ? "单选控件的目标页面必须是单选页。" : "多选控件的目标页面必须是多选页。");
        var name = targetPage.Readable.SingleOrDefault(column =>
            column.Source.ColumnName.Equals(effective.NameField, SelectionControlDetail.DisplayComparison(source.ControlKind)) ||
            column.JsonName == effective.NameField)
            ?? throw new InvalidOperationException("选择页目标页面未开放读取显示字段：" + effective.NameField);
        return (FromDetail(effective), target, targetPage, name);
    }

    private static SelectionControlDefinition FromDetail(SelectionControlDetail detail) =>
        new(detail.PageId, detail.NameField, detail.ButtonText, detail.WhereSql, detail.OrderBy);
}
