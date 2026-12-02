using Metarill.Core.Metadata;
using Metarill.Data.Queries;
namespace Metarill.Generation;

/// <summary>跨表目标按每层真实物理结构及固定单值名称证明，不能只放开存储模式门禁。</summary>
internal static class NonRedundantCrossTargetsCompilation
{
    /// <summary>目标读取共用单值证明；R0不物化名称，R1副本另由完整维护／传播校验。</summary>
    internal static void Require(GenerationModel model,TableModel owner,CrossTableReadModel plan)
    {
        if(owner.Source.IsRongyu is not(0 or 1)||plan.Levels.Any(level=>level.Target.Source.IsView!=0||level.Target.Source.IsFunctionTable!=0))
            throw new InvalidOperationException("跨表目标要求已发布的实体来源及目标。");
        if(owner.IsGlobal)
        {
            if(owner.Source.IsRongyu==0)GlobalDerivedRelationSource.RequireTable(model.Catalog,owner.Source);
            else if(!GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,owner.Source))
                throw new InvalidOperationException("全局冗余跨表来源必须使用真实的行项目范围。");
        }
        foreach(var level in plan.Levels.Where(level=>level.Target.IsGlobal))RequireGlobal(model,level.Target,level.Page,level.Name);
        foreach(var level in plan.Levels.Where(level=>level.Target.Source.IsRongyu==0))_=Plans(model,level);
    }
    /// <summary>全局候选只从已发布目标取名称，逻辑叶名需要单独证明。</summary>
    internal static void RequireGlobal(GenerationModel model,TableModel target,PageModel page,ColumnModel name)
    {
        if(FixedPageConditionCompilation.HasSelfTreeFields(page))
            Metarill.Core.Metadata.GlobalCrossTableTarget.RequireScopedSelfTreeName(model.Catalog,target.Source,page.Source,name.Source);
        else GlobalCrossTableTarget.RequireCrossTableCandidate(model.Catalog,target.Source,page.Source,name.Source,
            projectBoundLevel:!FixedPageConditionCompilation.HasLogicalFields(page));
    }

    /// <summary>名称、父键、账号归属及逻辑条件分别走实际固定字段证明。</summary>
    internal static (IReadOnlyList<string> Dependencies, IReadOnlyList<string> SortDependencies,
        IReadOnlyList<NonRedundantSingleTargetScope> Targets,IReadOnlyList<NonRedundantSingleTargetScope> SortTargets) Plans(GenerationModel model,CrossTableLevelModel level)
    {
        var target=level.Target;var fields=level.Page.Scopes.Select(scope=>scope.Column).Concat(level.Page.Condition?.Syntax.Fields.Select(field=>target.Columns.Single(column=>column.Source.ColumnName==field))??[]).Concat(level.Parent is{} parent?new[]{parent}:[]).DistinctBy(column=>column.Source.Id).ToArray();
        var condition=level.Page.Condition;
        // 联接只用于已发布的常量条件。父键和账号归属仍由各自的物理字段校验。
        bool JoinedCondition(ColumnModel column)=>condition?.JoinedFields.Contains(column.Source.ColumnName)==true;
        if(fields.Any(column=>column.IsJsonArray||
            !NonRedundantReadCompilation.Physical(model,target,column)&&condition?.CrossFields.Contains(column.Source.ColumnName)!=true&&
                condition?.SelfTreeFields.Contains(column.Source.ColumnName)!=true&&!JoinedCondition(column)||
            GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")&&condition?.SelfTreeFields.Contains(column.Source.ColumnName)!=true&&
                !JoinedCondition(column)))
            throw new InvalidOperationException("非冗余跨表父键和身份必须为物理标量，逻辑条件须使用已发布的级联或固定联接。");
        // 项目内层位沿实际发布页证明下游关系，保留全局字典的页级覆盖。
        if(!target.IsGlobal)
            _=NonRedundantReads.CompilePublishedScalarMatch(model.Catalog,target.Source.Id,level.Page.Source.Id,level.Name.Source.ColumnName);
        if (level.DerivedOrder)
        {
            var result = CascadeTargetOrderCompilation.Require(model, target, level.Page, level.Name, level.Parent,
                level.DerivedName, level.DerivedOrder, level.Order, fields);
            return level.AlternateKey is null ? result :
                (result.Dependencies.Append(level.KeyColumn).Distinct(StringComparer.Ordinal).ToArray(),
                    result.SortDependencies.Count==0?result.SortDependencies:result.SortDependencies.Append(level.KeyColumn).Distinct(StringComparer.Ordinal).ToArray(), result.Targets, result.SortTargets);
        }
        var dependencies=fields.Select(column=>column.Source.ColumnName).Concat(level.Order.Select(item=>item.Column.Source.ColumnName))
            .Append("id").Append(level.KeyColumn).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var outputs=Outputs(level);
        // 级联候选及运行时共用实际目标页的名称路径和条件。
        var targets=NonRedundantReadCompilation.ProjectPathTargets(model,target,level.Page,outputs.Concat(dependencies));
        var read=FixedPageConditionCompilation.HasLogicalFields(level.Page)
            ?NonRedundantReads.CompileCrossPageCandidate(model.Catalog,target.Source.Id,level.Page.Source.Id,outputs,dependencies,null,targets)
            :NonRedundantReadCompilation.HasGlobalRowProject(target)
            ?NonRedundantReads.CompileGlobalCandidate(model.Catalog,target.Source.Id,level.Page.Source.Id,outputs,dependencies,targets)
            :targets.Count>0?NonRedundantReads.CompileProjectRelation(model.Catalog,target.Source.Id,outputs,dependencies,targets)
            :NonRedundantReads.Compile(model.Catalog,target.Source.Id,outputs,dependencies);
        if(read.OutputTypes[level.KeyColumn]!=(level.TextKey?"string":"int64")||read.OutputTypes[level.Name.Source.ColumnName]!=level.Name.Source.LogicalType)
            throw new InvalidOperationException("跨表名称必须落到同类型的固定单值。");
        return (dependencies, [], targets, []);
    }

    /// <summary>业务键与原主键都来自物理投影，按实际选用字段返回选项值。</summary>
    internal static string[] Outputs(CrossTableLevelModel level) =>
        new[] {"id",level.Name.Source.ColumnName,level.Parent?.Source.ColumnName,level.AlternateKey?.Source.ColumnName}
            .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
}
