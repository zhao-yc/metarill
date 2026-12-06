namespace Metarill.Core.Metadata;

/// <summary>数据库视图的标准动作按生成规则保持只读，保存和发布采用同一组开关。</summary>
public static class ReadOnlyViewPagePolicy
{
    /// <summary>保存、生成快照及标准动作判断共用的物理配置字段。</summary>
    public static IReadOnlyList<string> WriteActionFields { get; } = Array.AsReadOnly(new[]
    {
        "is_new", "is_save", "is_update", "is_delete", "is_copy", "is_import", "import_method"
    });

    /// <summary>部分保存只检查本次提交的动作，历史页面可以逐项关闭原有写入设置。</summary>
    public static bool HasWriteActions(PageMetadata page, IReadOnlySet<string>? submittedFields = null)
    {
        bool Submitted(string field) => submittedFields is null || submittedFields.Contains(field);

        return Submitted("is_new") && page.IsNew != 0 ||
            (Submitted("is_save") || Submitted("is_update")) && PageUpdatePolicy.CanUpdate(page) ||
            Submitted("is_delete") && page.IsDelete != 0 ||
            Submitted("is_copy") && page.IsCopy != 0 ||
            (Submitted("is_import") || Submitted("import_method")) && PageExcelPolicy.CanImport(page);
    }
}
