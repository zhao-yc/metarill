using System.Text.Json;
namespace Metarill.Generation;

/// <summary>非冗余自树使用完整页读取证明；父范围与混合关系逐项编译，不按控件数量排除。</summary>
internal static class NonRedundantSelfTreeSubset
{
    /// <summary>独立／同表R0目标及独立R1目标树、物理父归属和本页其它关系必须全部可执行，不能丢弃坏同伴字段。</summary>
    internal static bool Supports(GenerationModel model,TableModel table,PageModel page,ColumnModel source)
    {
        if(table.Source.IsRongyu!=0||source.Source.ControlKind!="CascadeTree")return false;
        try
        {
            if(table.IsGlobal)Metarill.Core.Metadata.GlobalDerivedRelationSource.RequireTable(model.Catalog,table.Source);
            _=ParentTables(model,table,page);
            if(!FixedTarget(model,table,page,source))return false;
            var trees=table.Columns.Where(column=>column.Source.ControlKind=="CascadeTree").ToArray();
            foreach(var tree in trees.Where(tree=>!NonRedundantCrossTableSubset.Declared(tree)))
                if(!FixedTarget(model,table,page,tree))return false;
            // 跨表同伴按其实际路径与用途验证；不递归调用Supports，隐藏坏链仍拒绝整个包。
            if(trees.Any(NonRedundantCrossTableSubset.Declared))
            {
                if(NonRedundantCrossTableSubset.Reason(model,table,page) is not null)return false;
            }
            else if(ExactDataManageCompilation.Resolve(model,table,page) is {SelfTree:false} exact)
            {
                // 原普通业务页的来源物理列可进入固定筛选和写前锁定；候选页仍须各自通过已有发布证明。
                var ordinary=page.Source.Extra.GetValueOrDefault("type").ToString() is "" or "0";
                if(!ExactDataManageCompilation.IsDirectPhysicalSource(exact) ||
                    !ordinary && (table.IsGlobal || !SelectionPageRenderer.Enabled(page) ||
                        !Metarill.Data.Queries.NonRedundantReads.IsScopedMultiSelectTarget(model.Catalog,table.Source,page.Source.Id)))
                    return false;
            }
            // 实际页面继续证明自树叶名、父范围和固定读取，不以精确范围代替关系验证。
            _=NonRedundantReadCompilation.ForPage(model,table,page);return true;
        }
        catch(Exception error)when(error is InvalidOperationException or NotSupportedException or JsonException or ArgumentException){return false;}
    }
    /// <summary>只证明单个固定R0／R1自树目标，供混合检查共用；不反向依赖跨表完整包审计。</summary>
    internal static bool FixedTarget(GenerationModel model,TableModel table,PageModel page,ColumnModel source)
    {
        var plan=CascadeTreeWriteCompilation.Resolve(model,table,page,source).Definition;
        return plan is not null;
    }
    /// <summary>普通父外键或唯一固定跨表层位均须证明目标物理主键／项目列，不能以来源主键冒充父关系。</summary>
    internal static IReadOnlyList<TableModel> ParentTables(GenerationModel model,TableModel table,PageModel page,Func<ColumnModel,(CrossTableReadModel Read,int Index)?>? resolveCross=null)
    {
        var parents=new List<TableModel>();
        foreach(var scope in page.Scopes.Where(scope=>scope.Source=="parent"))
        {
            var column=scope.Column;
            if(CascadeTreeReadCompilation.NumericSourceParent(model,table,page,column) is {} tree)
            {
                parents.Add(tree.Target);
                continue;
            }
            if(column.IsId||column.Type is not("string?" or "long?" or "int?")||
                !NonRedundantReadCompilation.Physical(model,table,column)||GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"))
                throw new InvalidOperationException("非冗余父范围必须是真实单值外键。");
            var cross=resolveCross is null?NonRedundantCrossParentCompilation.Find(model,table,page,column):resolveCross(column);
            // 普通窄外键保留原复选资格，跨表逻辑父另以实际同位宽目标键证明。
            if(column.Type=="int?"&&!(cross is {} narrow&&narrow.Read.Levels[narrow.Index].Int32Key)&&
                !(MultiGlobalParentCompilation.CheckboxPageParent(model,table,page) is {Logical:false} checkbox&&
                    checkbox.HasTarget(column.Source.Id)))
                throw new InvalidOperationException("非冗余 INT 父范围缺少已发布的同位宽级联键或复选范围。");
            var parent=cross is{} path?path.Read.Levels[path.Index].Target:RelationCompilation.PhysicalParent(model,column);
            // 仅已解析的跨表层位允许以来源表为候选。普通外键不能借自身表绕过父证明。
            if(parent is null||cross is null&&parent.Source.Id==table.Source.Id||parent.Source.IsFunctionTable!=0||parent.Source.IsView!=0)throw new InvalidOperationException("非冗余自树父表缺少明确普通实体归属。");
            if(parent.IsGlobal)
            {
                var compound=MultiGlobalParentCompilation.LogicalCompoundTarget(model,table,page);
                if(compound?.HasTarget(column.Source.Id)!=true&&MultiGlobalParentCompilation.PhysicalTarget(model,table,page) is null&&
                    (cross is not null||MultiGlobalParentCompilation.CompoundSourceTarget(model,table,page) is null)&&
                    SharedGlobalParentCompilation.ForColumn(model,table,page,column).Count==0)
                    throw new NotSupportedException("全局父表缺少R0固定层位证明。");
                parents.Add(parent);continue;
            }
            var id=parent.Columns.Single(candidate=>candidate.IsId);var project=parent.Columns.SingleOrDefault(candidate=>candidate.Source.ColumnName=="yz_project_id");
            if(project is null||project.Type is not("string?" or "long?")||!NonRedundantReadCompilation.Physical(model,parent,id)||!NonRedundantReadCompilation.Physical(model,parent,project)||GenerationModel.Enabled(id.Source.Extra,"isJoinColumn")||GenerationModel.Enabled(project.Source.Extra,"isJoinColumn"))throw new InvalidOperationException("非冗余自树父表主键／项目列必须是已证明的物理身份。");
            parents.Add(parent);
        }
        return parents.DistinctBy(parent=>parent.Source.Id).ToArray();
    }
}
