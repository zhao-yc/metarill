using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

internal sealed record FunctionTableSelectionModel(TableModel Target,PageModel Page,ColumnModel Name,
    SelectionControlDefinition Definition,ColumnModel? Parent,bool TextParent,bool Int32Parent);

/// <summary>无记录功能表的单选复用实际目标页，表单外键只承接原确认和业务参数。</summary>
internal static class FunctionTableSelectionCompilation
{
    /// <summary>编译原目标页、名称和当前表单父值，附加条件必须已经由目标页执行。</summary>
    internal static FunctionTableSelectionModel Resolve(GenerationModel model,TableModel owner,PageModel page,ColumnModel source)
    {
        if(source.Source.ConfigTableId!=owner.Source.Id||source.Type is not ("long?" or "string?")||!source.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal))
            throw new InvalidOperationException("功能表单选字段须为已声明的单值ID。");
        var field=model.Catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==source.Source.Id);
        // 与普通详情和完整包共用有效目标校验，再补功能表专用的范围及表单父值证明。
        var (definition,target,targetPage,name)=SelectionControlDefinition.ResolveTarget(model,source,field);
        if(target.Source.IsFunctionTable!=0)
            throw new InvalidOperationException("功能表单选需要已发布的实际业务目标页。");
        if(!target.IsGlobal&&!target.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"))
            throw new InvalidOperationException("功能表单选目标须声明项目范围或全局范围。");
        if(name.IsJsonArray||ManagerCredentialCompilation.IsCredential(target,name)||
            !name.IsId&&name.Type!="string?"&&!DerivedRelationNamesCompilation.IsTypedLabel(name))
            throw new InvalidOperationException("功能表单选名称须为目标页开放的非凭据标量。");
        if(!FixedPageQueryCompilation.TryProveSelection(model.Catalog,FixedPageQueryCompilation.For(target,targetPage),definition,out var reason))
            throw new InvalidOperationException(reason);
        var parent = PublishedParent(model, target, targetPage, source.Source.ControlKind);
        // 与目标页的查询计划共用文本业务键证明，普通物理字符串外键仍使用父记录主键。
        var textParent = CrossTableReadCompilation.TextSourceParent(model, target, targetPage) is not null;
        var int32Parent = parent?.StoredCrossInt32Key is not null ||
            parent is not null && NonRedundantCrossParentCompilation.UsesInt32Parent(model, target, targetPage);
        var fieldParent = parent is null ? null : ResolveParentField(page, source, parent.Parent, allowInt32: int32Parent);
        return new(target, targetPage, name, definition, fieldParent, textParent, int32Parent);
    }

    /// <summary>功能表候选从实际目标页恢复物理或逻辑父键。</summary>
    internal static MultiTargetParentScope? PublishedParent(GenerationModel model, TableModel target, PageModel targetPage, string controlKind)
    {
        if (!targetPage.Scopes.Any(scope => scope.Source == "parent")) return null;
        return NonRedundantReads.CompileFunctionDictionaryPageParent(model.Catalog, target.Source, targetPage.Source, controlKind,
            target.Columns.Select(column => column.Source.ColumnName)) ??
            throw new InvalidOperationException("功能表实际目标页缺少可证明的父级。");
    }

    /// <summary>下拉和单选沿用原发布诊断，绑定方式与多选、复选共用。</summary>
    internal static ColumnModel ResolveParentField(PageModel page, ColumnModel source, TableMetadata parent, bool allowInt32 = false) =>
        FindParentField(page, source, parent, allowInt32) ??
        throw new InvalidOperationException("功能表选择控件须开启唯一可读的目标父字段。");

    /// <summary>功能表父值来自当前页唯一可读的标量，沿用原字段页的关联表名和约定字段名。</summary>
    internal static ColumnModel? FindParentField(PageModel page, ColumnModel source, TableMetadata parent, bool allowInt32)
    {
        var fields = page.Readable.Where(column => !column.IsJsonArray &&
            MetadataColumnTypePolicy.SuppliesFunctionParent(column.Source, source.Source.Id, parent, allowInt32)).Take(2).ToArray();
        return fields.Length == 1 ? fields[0] : null;
    }
}
