using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

internal sealed record CascadeTreeWriteModel(CascadeTreeReadModel Read,ColumnModel Name,IReadOnlyList<ColumnModel> NameDependencies);
internal sealed record CascadeTreeWriteResult(CascadeTreeWriteModel? Definition,string? Reason);

/// <summary>自关联级联持久化合同；辅助名称只由服务生成，不接受调用者赋值。</summary>
internal static class CascadeTreeWriteCompilation
{
    /// <summary>所有明确的原级联叶子名称从写DTO移除；原页面输入外观仍按保存的元数据生成。</summary>
    internal static GenerationModel Prepare(GenerationModel model)=>model with{Tables=model.Tables.Select(table=>
    {
        var managed=ManagedNames(table).Select(column=>column.Source.Id).ToHashSet(StringComparer.Ordinal);
        ColumnModel Fix(ColumnModel column)=>managed.Contains(column.Source.Id)?column with{IsManagedCascadeName=true}:column;
        IReadOnlyList<ColumnModel> FixAll(IEnumerable<ColumnModel> columns)=>columns.Select(Fix).ToArray();
        return table with{Columns=FixAll(table.Columns),Pages=table.Pages.Select(page=>page with{Readable=FixAll(page.Readable),Writable=FixAll(page.Writable.Where(column=>!managed.Contains(column.Source.Id))),Searchable=FixAll(page.Searchable),Sortable=FixAll(page.Sortable),ListColumns=FixAll(page.ListColumns),DetailColumns=FixAll(page.DetailColumns)}).ToArray()};
    }).ToArray()};

    /// <summary>原协议明确使用同名前缀_name，不把任意关联名称列推断为级联托管列。</summary>
    internal static IReadOnlyList<ColumnModel> ManagedNames(TableModel table)=>table.Columns.Where(source=>source.Source.ControlKind=="CascadeTree"&&source.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal))
        .Select(source=>table.Columns.SingleOrDefault(column=>column.Source.ColumnName==source.Source.ColumnName[..^3]+"_name"&&column.Type=="string?"&&!column.IsSystem&&!column.IsJsonArray)).OfType<ColumnModel>().DistinctBy(column=>column.Source.Id).ToArray();

    /// <summary>隐藏级联也在复制、默认值或手写钩子触发后复核，不因此扩大响应字段。</summary>
    internal static IReadOnlyList<CascadeTreeWriteModel> ForService(GenerationModel model,TableModel table,PageModel page)=>table.Columns.Where(column=>column.Source.ControlKind=="CascadeTree")
        .Select(column=>Resolve(model,table,page,column).Definition).OfType<CascadeTreeWriteModel>().ToArray();

    /// <summary>缺少明确物理名称列、冲突关联目标及未覆盖范围继续生成拒绝规则。</summary>
    internal static CascadeTreeWriteResult Resolve(GenerationModel model,TableModel table,PageModel page,ColumnModel source)
    {
        CascadeTreeWriteResult Gap(string text)=>new(null,"CascadeTree写入尚未支持："+text);
        if(table.Source.IsFunctionTable==1)return Gap("功能表仅提交表单参数。");
        var read=CascadeTreeReadCompilation.Resolve(model,table,page,source);
        if(read.Definition is not{} plan)return Gap(read.Reason??"未证明的读取范围。");
        if(source.Type is not("string?" or "long?" or "int?") || !source.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal) || source.IsSystem || GenerationModel.Enabled(source.Source.Extra,"isJoinColumn"))return Gap("叶子必须是受支持的物理_id列。");
        if(source.Source.LinkConfigTableId.Length>0&&source.Source.LinkConfigTableId!=plan.Target.Source.Id)return Gap("叶子声明关联表与级联目标不一致。");
        var name=ManagedNames(table).SingleOrDefault(column=>column.Source.ColumnName==source.Source.ColumnName[..^3]+"_name");
        if(name is null)return Gap("名称列必须为有效物理字符串；缺省selfTree名称由共用存储计划派生，显式冲突不能覆盖。");
        if(table.Source.IsRongyu==0)
        {
            if(name.Source.IsVirtualColumn!=0)return Gap("非冗余叶子名称不能是任意虚拟表达式。");
            if(RelationStorageColumns.ReadJoinPath(name.Source).Length>0&&
                !RelationStorageColumns.MatchesSingleJoinPath(name.Source,source.Source.ColumnName,(plan.TableNameColumn??plan.Name).Source.ColumnName))
                return Gap("非冗余叶子名称与明确selfTree来源冲突。");
        }
        // 同表书签的名称可能取决于它自己的业务列；按真实树页冻结写后重验字段。
        IReadOnlyList<ColumnModel> dependencies=[];
        if(plan.DerivedName&&plan.Target.Source.Id==table.Source.Id&&plan.Parent.Source.Id!=source.Source.Id)
        {
            var fields=NonRedundantReads.CompileSourceDependencies(model.Catalog,table.Source.Id,
                plan.Name.Source.ColumnName,plan.TargetPage.Source.Id);
            dependencies=fields.Select(field=>table.Columns.Single(column=>column.Source.ColumnName==field))
                .Where(column=>column.CanVerifyStoredScalar).ToArray();
        }
        return new(new(plan,name,dependencies),null);
    }
}
