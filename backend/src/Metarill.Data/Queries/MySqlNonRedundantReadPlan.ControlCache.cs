using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Data.Queries;

public static partial class MySqlNonRedundantReadCompiler
{
    /// <summary>识别项目内冗余字典实际发布的 INT 父列，由两端调用方继续核对祖先身份。</summary>
    internal static MultiTargetParentScope? ProjectStoredInt32Parent(MetadataCatalog catalog,TableMetadata target,
        PageMetadata page,FixedConditionPlan? condition=null,FixedConditionPlan? control=null,bool allowGlobalParent=false)
    {
        if(page.ConfigTableId!=target.Id||target.IsRongyu!=1||GlobalCrossTableTarget.Declared(target))return null;
        condition??=FixedConditionPlan.Compile(page.WhereSql,RelationStorageColumns.ForTable(catalog,target).Select(field=>field.ColumnName));
        return StoredCrossDictionaryParent(catalog,target,page,condition,control,allowTextKey:false,allowGlobalParent:allowGlobalParent);
    }

    /// <summary>保留结构发布范围，并从数据层实际路径复核全局字典的 INT 父键。</summary>
    internal static MultiTargetParentScope? GlobalStoredInt32Parent(MetadataCatalog catalog, TableMetadata target, PageMetadata page,
        out IReadOnlyList<RedundantSharedParentPlan> paths, bool allowExact)
    {
        paths = [];
        var scope = GlobalCrossTableTarget.StoredCascadeInt32Parent(catalog, target, page, allowExact);
        if (scope is null) return null;
        var plans = RedundantSharedParents.Compile(catalog, target.Id, page.Id);
        var fields = scope.AdditionalTargets.Prepend(scope);
        var selected = fields.Select(item => plans.GetValueOrDefault(item.Target.Id)).ToArray();
        if (selected.Any(plan => plan?.Levels[^1] is not { Int32Key: true } ancestor ||
            ancestor.TableId != scope.Parent.Id || ancestor.KeyColumn != scope.StoredCrossInt32Key!.ColumnName) ||
            selected.Select(plan => RedundantSharedParents.Identity(plan!)).Distinct(StringComparer.Ordinal).Count() != 1)
            throw new NotSupportedException("全局冗余字典的实际 INT 父路径不一致。");
        paths = selected.OfType<RedundantSharedParentPlan>().ToArray();
        return scope;
    }

    /// <summary>原单值读取入口只接受对应的已发布单值页。</summary>
    private static IReadOnlyList<RedundantSharedParentPlan> GlobalStoredTextSinglePaths(
        MetadataCatalog catalog, TableMetadata target, PageMetadata page) =>
        GlobalCrossTableTarget.DeclaresExactSingle(target, page) ? GlobalStoredTextPaths(catalog, target, page) : [];

    /// <summary>候选和配置使用同一套文本业务父路径，须由实际发布页及已保存祖先证明。</summary>
    internal static IReadOnlyList<RedundantSharedParentPlan> GlobalStoredTextPaths(
        MetadataCatalog catalog, TableMetadata target, PageMetadata page)
    {
        if (!GlobalCrossTableTarget.HasExactStoredTextParent(catalog, target, page) ||
            GlobalCrossTableTarget.ExactPageParent(catalog, target, page) is not { Logical: false, Global: false } parent)
            return [];
        var plans=RedundantSharedParents.Compile(catalog,target.Id,page.Id);
        var fields=parent.AdditionalTargets.Prepend(parent);
        var paths=fields.Select(scope=>plans.GetValueOrDefault(scope.Target.Id)).ToArray();
        if(paths.Any(path=>path?.Levels[^1] is not {TextKey:true} ancestor||ancestor.TableId!=parent.Parent.Id)||
            paths.Select(path=>RedundantSharedParents.Identity(path!)).Distinct(StringComparer.Ordinal).Count()!=1)
            throw new NotSupportedException("全局冗余字典的实际文本父路径不一致。");
        return paths.OfType<RedundantSharedParentPlan>().ToArray();
    }

    /// <summary>冗余字典只从实际发布页取得物理业务父范围，控件不能改绑其它层位。</summary>
    private static MultiTargetParentScope? StoredCrossDictionaryParent(MetadataCatalog catalog,TableMetadata target,PageMetadata page,
        FixedConditionPlan condition,FixedConditionPlan? control,bool allowTextKey,bool allowGlobalParent=false)
    {
        if(target.IsRongyu!=1||GlobalCrossTableTarget.Declared(target))return null;
        static bool ParentTerm(FixedConditionTerm term)=>term.Values.Any(value=>
            value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text));
        var terms=condition.Terms.Where(ParentTerm).ToArray();
        var columns=RelationStorageColumns.ForTable(catalog,target);
        var fields=terms.Select(term=>columns.Single(field=>field.ColumnName.Equals(term.Field,StringComparison.OrdinalIgnoreCase))).OrderBy(field=>field.Id,StringComparer.Ordinal).ToArray();
        var int32Key=fields.Any(field=>CrossTableStorageColumns.DeclaresStoredInt32Key(catalog,target,field));
        if(!int32Key&&(!allowTextKey||
            !fields.Any(field=>CrossTableStorageColumns.DeclaresStoredTextKey(catalog,target,field))))return null;
        var plans=RedundantSharedParents.Compile(catalog,target.Id,page.Id);
        var paths=fields.Select(field=>plans.GetValueOrDefault(field.Id)).ToArray();
        // 原全局文本祖先沿全局字典的专用发布和授权计划执行。
        if(!int32Key&&paths.Any(path=>path is not null&&GlobalCrossTableTarget.Declared(catalog.ConfigTables.Single(table=>table.Id==path.Levels[^1].TableId))))
            return null;
        if(paths.Any(path=>path is null||!(int32Key?path.Levels[^1].Int32Key:path.Levels[^1].TextKey))||
            paths.Select(path=>RedundantSharedParents.Identity(path!)).Distinct(StringComparer.Ordinal).Count()!=1||
            control?.Terms.Any(term=>ParentTerm(term)&&(term.Comparison!=FixedConditionComparison.Equal||
                term.Values.Count!=1||!terms.Any(published=>published.Field==term.Field)))==true)
            throw new InvalidOperationException("冗余字典只能使用实际发布的业务祖先及相同的父条件。");
        var level=paths[0]!.Levels[^1];
        var parent=catalog.ConfigTables.Single(table=>table.Id==level.TableId);
        // 功能表可消费已证明的全局 INT 祖先；普通业务关系沿用原项目内来源证明。
        if(GlobalCrossTableTarget.Declared(parent)&&(!allowGlobalParent||!int32Key))
            throw new InvalidOperationException("项目内 INT 字典的父范围需要实际项目归属。");
        var key=int32Key?RelationStorageColumns.ForTable(catalog,parent).Single(field=>field.ColumnName==level.KeyColumn):null;
        return new(parent,fields[0],false)
        {
            StoredCrossInt32Key=key,
            AdditionalTargets=fields.Skip(1).Select(field=>new MultiTargetParentScope(parent,field,false)
                {StoredCrossInt32Key=key}).ToArray()
        };
    }

    private sealed partial class Builder
    {
        /// <summary>页面和控件共用实际父键，允许控件单独限定目标物理父级。</summary>
        private (string Alias,string Visibility) JoinSingleCacheWithControl(TableMetadata table,string owner,ColumnMetadata foreign,
            TableMetadata target,(string Sql,string Type) source,PageMetadata page,CascadeCacheOwner cacheOwner,
            FixedConditionPlan control,PageMetadata? sourcePage=null)
        {
            MultiTargetParentScope? parent;
            if(target.IsRongyu==1&&foreign.ControlKind is ("List" or "SelectPage")&&!GlobalCrossTableTarget.Declared(target))
            {
                var condition=FixedConditionPlan.Compile(page.WhereSql,columns[target.Id].Keys);
                // 冗余单选回填先重建项目内业务父路径，随后按来源行与实际字典的父键复核。
                var storedTextParent=table.IsRongyu==1&&foreign.ControlKind=="SelectPage"&&!GlobalCrossTableTarget.Declared(table)
                    ?StoredCrossDictionaryParent(catalog,target,page,condition,control,allowTextKey:true):null;
                parent=storedTextParent??ProjectStoredListParent(table,foreign,target,page,condition,control,allowStoredGlobalParent:false);
            }
            else
            {
                var pageParent=ProjectScopedSingleRelationTarget.PageParent(catalog,target,page)??MultiParent(catalog,page);
                parent=SingleParentWithControl(target,foreign,page,pageParent,control);
            }
            var binding = parent is { Global: true, Logical: false } && table.IsRongyu == 1 &&
                foreign.ControlKind == "List" && control.Terms.Any(UsesListParentParameter)
                ? StoredListUpperCacheBinding(table, foreign, page, parent, sourcePage) : null;
            binding ??= sourcePage is null ? parent?.SingleSource(catalog, table, foreign)
                : parent?.SingleSource(catalog, table, foreign, sourcePage);
            return JoinScopedSingleCache(table,owner,foreign,target,source,page,cacheOwner,parent,binding,control);
        }

        /// <summary>名称副本与附件从同一已发布物理字段取得独立上级，业务路由父参数不参与回填。</summary>
        private MultiSourceParent? StoredListUpperCacheBinding(TableMetadata table, ColumnMetadata foreign,
            PageMetadata targetPage, MultiTargetParentScope parent, PageMetadata? sourcePage)
        {
            var pages = sourcePage is null ? ProjectScopedSingleRelationTarget.CachedListSourcePages(catalog, table, foreign) : [sourcePage];
            var bindings = new List<MultiSourceParent>(pages.Count);
            foreach (var page in pages)
            {
                var proof = RedundantSharedParents.Compile(catalog, table.Id, page.Id).GetValueOrDefault(foreign.Id);
                if (proof?.Levels[^1] is not { ListRecord: not null } level || level.PageId != targetPage.Id)
                    return null;
                bindings.Add(parent.IndependentStoredListUpper(catalog, table, foreign, page));
            }
            if (bindings.Count == 0) return null;
            var binding = bindings[0];
            if (bindings.Any(candidate => candidate.Column.Id != binding.Column.Id))
                throw new InvalidOperationException("同一名称副本的独立上级必须来自同一个物理字段。");
            return binding with { SourcePages = pages };
        }

        /// <summary>项目内下拉允许在实际页面和控件分别声明同父的物理列。</summary>
        private MultiTargetParentScope? SingleParentWithControl(TableMetadata target,ColumnMetadata relation,
            PageMetadata page,MultiTargetParentScope? pageParent,FixedConditionPlan? control)
        {
            if(control is not {Terms.Count:>0})return pageParent;
            if(pageParent is {SelfTreeBusinessParent:true}&&(pageParent.Global||GlobalCrossTableTarget.Declared(target)))
            {
                // 原控件只可重复已发布的父等值，不能补入另一条自树路径或普通主键。
                if(control.Terms.Any(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                    MultiTargetParentScope.IsParameter(value.Text))&&
                    (!pageParent.HasTarget(Column(target,term.Field).Id)||term.Comparison!=FixedConditionComparison.Equal||
                        term.Values.Count!=1)))
                    throw new InvalidOperationException("下拉控件的自树父范围必须与实际发布页一致。");
                return pageParent;
            }
            if(relation.ControlKind=="List"&&!GlobalCrossTableTarget.Declared(target)&&
                pageParent is not ({Logical:true} or {Global:true}))
            {
                var pageTerms=FixedConditionPlan.Compile(page.WhereSql,columns[target.Id].Keys).Terms;
                var combined=MultiTargetParentScope.CompileListPage(catalog,target,pageTerms.Concat(control.Terms));
                if(combined is {Logical:false,Global:false})return combined;
            }
            var controlParent=MultiTargetParentScope.Compile(catalog,target,control);
            if(controlParent is {Logical:true}||pageParent is not null&&controlParent is not null&&!pageParent.HasTarget(controlParent.Target.Id))
                throw new InvalidOperationException("单值读取的目标页与控件父范围不一致。");
            return pageParent??controlParent;
        }

        private readonly HashSet<string> singleControlJoinAliases=new(StringComparer.Ordinal);
        private int singleControlCacheScopeCount;

        /// <summary>控件条件附加到物理联接后的可见性，记录变为不可见时仍可反查并清空副本。</summary>
        private string SingleControlCacheCondition(TableMetadata table,string owner,TableMetadata target,string alias,
            PageMetadata page,FixedConditionPlan condition,CascadeCacheOwner cacheOwner,bool storedPhysicalExact,
            bool listControl,bool sharedTextParent)
        {
            var members=columns[target.Id];
            var tree=SelfTreeConditionFields(catalog,target,page,members.Values.ToArray(),condition.Fields);
            var cross=condition.Fields.Where(field=>CrossTableStorageColumns.IsLogicalPathField(target,members.Values.ToArray(),field))
                .ToHashSet(StringComparer.Ordinal);
            var bindings=(cross.Count==0?[]:CrossMembershipBindings(catalog,target,page,cross))
                .ToDictionary(binding=>binding.SourceColumnId,StringComparer.Ordinal);
            var joined=!listControl?new HashSet<string>(StringComparer.Ordinal):GlobalCrossTableTarget.Declared(target)
                ?GlobalCrossTableTarget.ListJoinedConditionFields(catalog,target,page,condition.Fields)
                :ProjectScopedSingleRelationTarget.JoinedConditionFields(catalog,target,page,condition.Fields);
            if(joined.Count>0)singleControlJoinAliases.Add(alias);
            bool Joined(ColumnMetadata column)=>joined.Contains(column.ColumnName);
            bool Logical(string field)=>tree.Contains(field)||cross.Contains(field)||Joined(Column(target,field));
            if(condition.Fields.Any(field=>!Logical(field)&&!GlobalPhysicalRelationValue.IsScalar(storage[target.Id],target,Column(target,field))&&
                !(sharedTextParent&&ProjectScopedSingleRelationTarget.IsStoredConditionCache(catalog,target,Column(target,field)))))
                throw new InvalidOperationException("名称副本控件条件缺少非凭据物理字段或固定逻辑层位。");
            // 页面条件和控件条件可能沿同一别名重复读取字典，各次参数分别绑定。
            var prefix=ConditionParameterPrefix("mt_single_control_"+alias+"_"+singleControlCacheScopeCount++);
            var account=condition.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                AccountConditionVariables.IsSupported(value.Text))).ToArray();
            var project=condition.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                value.Text.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))).ToArray();
            var predicates=new List<string>();
            if(project.Length>0)
            {
                if(!GlobalCrossTableTarget.Declared(target)||project.Any(term=>term.Field!="yz_project_id"||
                    term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1))
                    throw new InvalidOperationException("全局名称副本的项目条件必须限定实际物理项目列。");
                // 任务使用已发布目录的项目身份。目标虽显式全局，控件仍可只接受本项目的记录。
                predicates.Add(Scope(target,alias));
            }
            if(account.Length>0)
            {
                var definition=new PageMetadata{Id=page.Id,ConfigTableId=target.Id,Extra=page.Extra,
                    WhereSql=string.Join(" AND ",account.Select(term=>term.ToDefinition()))};
                predicates.Add(PhysicalAccountCacheCondition(target,alias,definition,cacheOwner,allowFixedOnly:true,
                    separateExactScope:storedPhysicalExact));
            }
            var terms=condition.Terms.Except(account).Except(project).Where(term=>!term.Values.Any(value=>
                value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text)));
            var syntax=FixedConditionPlan.Compile(string.Join(" AND ",terms.Select(term=>term.ToDefinition())),members.Keys);
            if(syntax.Terms.Count==0)return string.Join(" AND ",predicates);
            var validity=new HashSet<string>(StringComparer.Ordinal);
            var plan=FixedConditionSqlPlan.Compile(syntax,syntax.Fields.ToDictionary(field=>field,field=>Column(target,field).LogicalType,StringComparer.Ordinal));
            var clause=plan.RenderRowProjection(prefix,Projection,
                (variable,type)=>SingleControlFormColumn(table,owner,validity,variable,type));
            foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
            predicates.Add(clause.Sql);
            predicates.AddRange(validity);
            predicates.AddRange(ValidScopedPaths(ScopedCrossPaths(alias,bindings.Keys)));
            return string.Join(" AND ",predicates.Where(part=>part.Length>0));

            string Projection(string field)
            {
                var column=Column(target,field);
                if(tree.Contains(field))
                    return SelfTreeLabelExpression(target,alias,Column(target,field[..^5]+"_id"),column,conditionOwner:cacheOwner);
                if(cross.Contains(field))return ScopedCrossField(target,alias,bindings,field,cacheOwner);
                if(Joined(column))
                {
                    // 与候选读取同样保留字典页可见性，联接终点同时进入反向传播依赖。
                    var value=Resolve(target,alias,field,cacheOwner);
                    if(value.Type!=column.LogicalType)
                        throw new NotSupportedException("名称副本控件联接条件必须与终点逻辑类型一致。");
                    return value.Sql;
                }
                Use(target,column);Touch(alias,field);
                return alias+"."+Q(field);
            }
        }


        private int storedListScopeCount;

        /// <summary>冗余字典按实际页面验证物理条件，实时读取绑定请求账号，维护绑定来源行账号与表单值。</summary>
        private string ProjectStoredListCondition(TableMetadata source,string owner,ColumnMetadata relation,TableMetadata target,
            string targetAlias,PageMetadata sourcePage,PageMetadata page,string? sourceParentId,FixedConditionPlan control,
            CascadeCacheOwner? cacheOwner=null,bool pageScopeApplied=false)
        {
            var members=columns[target.Id];
            var pageCondition=FixedConditionPlan.Compile(page.WhereSql,members.Keys);
            var terms=pageCondition.Terms.Concat(control.Terms).ToArray();
            var global=GlobalCrossTableTarget.Declared(target);
            // 已发布的冗余级联父槽可能没有普通外键声明，实时名称应复用候选实际验证的整条父链。
            var candidatePath=source.IsRongyu==0&&!global&&sourceParentId is not null&&cacheOwner is null&&!trackReverse
                ?StoredCandidateParentPath(target,page,pageCondition,control):null;
            MultiTargetParentScope? parent;
            if(global)
            {
                var pageParent=(GlobalCrossTableTarget.DeclaresExactSingle(target,page)
                    ?GlobalCrossTableTarget.ExactSingleParent(catalog,target,page)
                    :MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,target,page))??
                    MultiTargetParentScope.Compile(catalog,target,pageCondition);
                if(pageParent is {SelfTreeBusinessParent:true})
                    parent=SingleParentWithControl(target,relation,page,pageParent,control);
                else
                {
                    var controlParent=MultiTargetParentScope.Compile(catalog,target,control);
                    if(pageParent is not null&&controlParent is not null&&pageParent.Target.Id!=controlParent.Target.Id)
                        throw new InvalidOperationException("原下拉的目标页与控件必须绑定同一实际父键。");
                    parent=pageParent??controlParent;
                }
            }
            else
            {
                parent=candidatePath is not null
                    ?new(tables[candidatePath.Levels[^1].TableId],Column(target,candidatePath.ColumnName),false)
                    :ProjectStoredListParent(source,relation,target,page,pageCondition,control);
            }
            // 已保存的名称按来源行授权，候选和写入的精确匹配仍通过实际目标页处理。
            var globalStoredBusiness=IsExactGlobalStoredBusinessParent(target,page,parent);
            var physicalExact=ProjectScopedSingleRelationTarget.HasPhysicalSingleExact(catalog,target,page,relation.ControlKind)||
                global&&GlobalCrossTableTarget.DeclaresExactSingle(target,page)&&
                (relation.ControlKind=="List"||parent is {SelfTreeBusinessParent:true}||globalStoredBusiness)&&
                GlobalSingleRelationTarget.Require(catalog,source,relation,target,sourcePage).Page.Id==page.Id;
            if (parent is {Logical:true} || (parent is null)!=(sourceParentId is null) ||
                !physicalExact&&page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0)
                throw new InvalidOperationException("原下拉的冗余字典需要已证明的物理范围和同一实际父键。");

            var parentSource=parent?.SingleSource(catalog,source,relation,sourcePage,
                allowLogicalListForm:!GlobalCrossTableTarget.Declared(source)&&!global);
            if(parentSource?.Column.Id!=sourceParentId)
                throw new InvalidOperationException("冗余字典选项与来源记录没有相同的已发布父范围。");
            // 只有经两端发布路径证明的业务键才能直接与持久的字典父列比较。
            var storedInt32Parent=parent is {Global:false}&&source.IsRongyu==0&&
                CrossTableStorageColumns.DeclaresStoredInt32Key(catalog,target,parent.Target);
            var sharedTextParent=false;
            var sharedInt32Parent=false;
            if(parent is not null&&parentSource is {LogicalPages.Count:>0}&&(!global||globalStoredBusiness))
            {
                sharedTextParent=!storedInt32Parent&&UsesSharedStoredBusinessParent(source,parentSource,target,page,parent);
                if(!sharedTextParent&&!parent.Global)
                    sharedInt32Parent=UsesSharedStoredBusinessParent(source,parentSource,target,page,parent,int32Key:true);
            }
            if(storedInt32Parent&&!sharedInt32Parent)
                throw new InvalidOperationException("冗余字典缺少与来源共同发布的 INT 父范围。");
            if(parent is not null&&(!global&&parent.Global||globalStoredBusiness)&&
                CrossTableStorageColumns.DeclaresStoredTextKey(catalog,target,parent.Target)&&!sharedTextParent)
                throw new InvalidOperationException("冗余字典的全局文本父必须沿同一实际发布路径读取。");
            // 实时回显只继承实际同父字典页已证明的物理副本条件。
            var storedFilters=parent is {SelfTreeBusinessParent:true}
                ?GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,page):null;
            if (terms.Any(term=>!GlobalPhysicalRelationValue.IsScalar(storage[target.Id],target,Column(target,term.Field))&&
                !(storedFilters?.Contains(term.Field)==true&&pageCondition.Terms.Contains(term))&&
                !(candidatePath is not null&&term.Field==candidatePath.ColumnName&&pageCondition.Terms.Contains(term)&&
                    UsesListParentParameter(term))&&
                !(parent is {Logical:false}&&(!parent.Global||parent.SelfTreeBusinessParent)&&parent.HasTarget(Column(target,term.Field).Id)&&
                    term.Values is [{Kind:FixedConditionValueKind.Variable,Text:var variable}]&&MultiTargetParentScope.IsParameter(variable)&&
                    MultiTargetParentScope.PhysicalSelfTreeKey(catalog,target,Column(target,term.Field),parent.Parent,page) is not null)&&
                !(sharedTextParent&&term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable||
                    control.Terms.Contains(term)&&value.Text.StartsWith("formParameters.",StringComparison.Ordinal))&&
                    ProjectScopedSingleRelationTarget.IsStoredConditionCache(catalog,target,Column(target,term.Field)))))
                throw new InvalidOperationException("冗余字典范围只可使用真实的非凭据物理列。");
            // 普通字典已由物理联接限定项目。全局字典只有声明了项目谓词才按当前身份限定。
            static bool Project(FixedConditionTerm term)=>term.Field=="yz_project_id"&&term.Comparison==FixedConditionComparison.Equal&&
                term.Values is [{Kind:FixedConditionValueKind.Variable,Text:var variable}]&&
                variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase);
            var scopeTerms=pageScopeApplied?control.Terms:terms;
            var scoped=scopeTerms.Where(term=>!term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                MultiTargetParentScope.IsParameter(value.Text))&&!Project(term));
            var validity=new HashSet<string>(StringComparer.Ordinal);
            if(!pageScopeApplied&&global&&terms.Any(Project))
                validity.Add(Scope(target,targetAlias,includeDeleted:true));
            if(cacheOwner is {} row)
            {
                var account=scoped.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                    AccountConditionVariables.IsSupported(value.Text))).ToArray();
                if(account.Length>0)
                {
                    var accountPage=new PageMetadata{Id=page.Id,ConfigTableId=page.ConfigTableId,Extra=page.Extra,
                        WhereSql=string.Join(" AND ",account.Select(term=>term.ToDefinition()))};
                    validity.Add(PhysicalAccountCacheCondition(target,targetAlias,accountPage,row,allowFixedOnly:true,
                        separateExactScope:physicalExact));
                    scoped=scoped.Except(account);
                }
            }
            var syntax=FixedConditionPlan.Compile(string.Join(" AND ",scoped.Select(term=>term.ToDefinition())),members.Keys);
            var plan=FixedConditionSqlPlan.Compile(syntax,syntax.Fields.ToDictionary(field=>field,field=>Column(target,field).LogicalType));
            // 同一个字典联接可以同时出现在候选条件和显示名中，分别保留各自的参数。
            var prefix=ConditionParameterPrefix("mt_stored_list_"+targetAlias+"_"+storedListScopeCount++);
            var clause=plan.RenderRowProjection(prefix,Projection,(variable,type)=>AccountConditionVariables.IsSupported(variable)
                    ?null:SingleControlFormColumn(source,owner,validity,variable,type),deferAccount:cacheOwner is null);
            foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
            if (parent is not null&&parentSource is not null&&!pageScopeApplied)
            {
                var sourceParent=SingleSourceParentValue(source,owner,parentSource);
                if(candidatePath is not null)
                {
                    Use(target,parent.Target);
                    Touch(targetAlias,parent.Target.ColumnName);
                    var targetParent=targetAlias+"."+Q(parent.Target.ColumnName);
                    validity.Add(SameSingleParent(targetParent,sourceParent));
                    validity.Add(StoredCandidateParentVisibility(candidatePath,targetParent,prefix));
                }
                else if(sharedTextParent||sharedInt32Parent)
                    validity.Add(PhysicalBusinessParentMatch(target,targetAlias,parent.Target,sourceParent));
                else validity.Add(SinglePhysicalParentCondition(source,owner,targetAlias,parent,parentSource.Column,sourceParent:sourceParent));
                foreach(var additional in parent.AdditionalTargets)
                {
                    Use(target,additional.Target);
                    Touch(targetAlias,additional.Target.ColumnName);
                    validity.Add(SameSingleParent(targetAlias+"."+Q(additional.Target.ColumnName),sourceParent));
                }
            }
            return string.Join(" AND ",new[]{clause.Sql}.Concat(validity).Where(part=>part.Length>0));

            string Projection(string field)
            {
                // 字典的账号或表单筛选列变化后，也要反查旧选择并重算名称。
                Use(target,Column(target,field));
                Touch(targetAlias,field);
                return targetAlias+"."+Q(field);
            }
        }

        /// <summary>全局精确字典的物理父字段须由实际发布的项目条件和级联业务键证明。</summary>
        private bool IsExactGlobalStoredBusinessParent(TableMetadata table,PageMetadata page,MultiTargetParentScope? parent)=>
            parent is {Logical:false,Global:false}&&GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,table,page)&&
            (parent.StoredCrossInt32Key is not null||GlobalCrossTableTarget.HasExactStoredTextParent(catalog,table,page));

        /// <summary>来源祖先已验证，按实际业务键比较目标的持久父字段并保留查询依赖。</summary>
        private string PhysicalBusinessParentMatch(TableMetadata target,string alias,ColumnMetadata field,string sourceParent)
        {
            Use(target,field);
            Touch(alias,field.ColumnName);
            return SameSingleParent(alias+"."+Q(field.ColumnName),sourceParent);
        }

        /// <summary>仅认领页面参数绑定的主键级联槽，并通过和整数候选相同的发布证明。</summary>
        private RedundantSharedParentPlan? StoredCandidateParentPath(TableMetadata target,PageMetadata page,
            FixedConditionPlan pageCondition,FixedConditionPlan control)
        {
            if(pageCondition.Terms.Where(UsesListParentParameter).ToArray() is not
                [{Comparison:FixedConditionComparison.Equal,Values:[_]} term]||
                control.Terms.Any(UsesListParentParameter)||
                !columns[target.Id].Values.Any(column=>column.ControlKind=="CascadeTree"&&
                    CrossTableStorageColumns.ContainsPathField(column,term.Field)))return null;
            var field=Column(target,term.Field);
            var path=RedundantSharedParents.Compile(catalog,target.Id,page.Id).GetValueOrDefault(field.Id);
            return path is not null&&path.Levels[^1].AlternateKey is null&&path.Levels.Any(level=>level.RequiresCurrentScope)&&
                path.Levels.All(level=>level.FormScope is null&&level.ListRecord is null)?path:null;
        }

        /// <summary>按实际账号和当前项目验证祖先，并将祖先条件纳入查询的物理依赖。</summary>
        private string StoredCandidateParentVisibility(RedundantSharedParentPlan path,string targetParent,string prefix)
        {
            var clause=RedundantSharedParentScopeSql.RenderReadScope(new MySqlDatabaseProvider(),[path],
                prefix+"_parent",_=>targetParent,PublishedJoinLock);
            foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
            foreach(var level in path.Levels)
            {
                var table=tables[level.TableId];
                cascadeLabelPages.Add(level.PageId);
                Use(table,Column(table,level.KeyColumn));
                if(level.Parent is not null)Use(table,Column(table,level.Parent));
                if(level.ProjectType is not null)Use(table,Column(table,"yz_project_id"));
                if(level.SoftDelete)Use(table,Column(table,"delete_no"));
                var condition=FixedConditionPlan.Compile(level.ConditionDefinition,columns[table.Id].Keys);
                foreach(var field in condition.Fields)Use(table,Column(table,field));
                if(level.RecursiveCandidate is not { } recursive)continue;
                scopedGlobalCrossTarget|=recursive.MySql.RequiresPublishedProjectIdentity;
                cascadeLabelPages.UnionWith(recursive.MySql.CascadeLabelPages);
                foreach(var reference in recursive.MySql.PhysicalReferences)
                    references.TryAdd((reference.Table,reference.Column.Name),reference);
            }
            return clause.Sql;
        }

        /// <summary>项目内冗余字典的单值联接使用原候选页的物理父范围。</summary>
        private MultiTargetParentScope? ProjectStoredListParent(TableMetadata source,ColumnMetadata relation,TableMetadata target,
            PageMetadata page,FixedConditionPlan pageCondition,FixedConditionPlan control,bool allowStoredGlobalParent=true)
        {
            if(MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,target,page) is {Global:true} tree)
                return SingleParentWithControl(target,relation,page,tree,control);
            if(source.IsRongyu is (0 or 1)&&!GlobalCrossTableTarget.Declared(source)&&
                StoredCrossDictionaryParent(catalog,target,page,pageCondition,control,allowTextKey:source.IsRongyu==0) is {} crossParent)
                return crossParent;
            var storedGlobalParent=allowStoredGlobalParent&&source.IsRongyu==0&&!GlobalCrossTableTarget.Declared(source)
                ?MultiTargetParentScope.CompileStoredTextGlobalPage(catalog,target,pageCondition):null;
            return relation.ControlKind=="SelectPage"
                ?ProjectScopedSingleRelationTarget.PhysicalSelectionParent(catalog,target,page)??storedGlobalParent
                :MultiTargetParentScope.CompileListPage(catalog,target,pageCondition.Terms.Concat(control.Terms),
                    allowGlobalParent:target.IsRongyu==0||storedGlobalParent is not null);
        }

        /// <summary>从实际发布元数据复核两端路径，只有相同业务键可直接比较。</summary>
        private bool UsesSharedStoredBusinessParent(TableMetadata source,MultiSourceParent sourceParent,TableMetadata target,
            PageMetadata targetPage,MultiTargetParentScope targetParent,bool int32Key=false)
        {
            // 每个稀疏字段都须从本页还原同一真实祖先，不能只证明代表列。
            var fields=sourceParent.AdditionalColumns.Prepend(sourceParent.Column);
            var targets=targetParent.AdditionalTargets.Prepend(targetParent).ToArray();
            var matches=fields.SelectMany(field=>targets.Select(scope=>MatchesStoredCrossBusinessParent(source,
                new(field,sourceParent.LogicalPages),target,[targetPage],scope.Target,compoundStored:false,int32Key:int32Key))).ToArray();
            if(matches.Any(match=>match)&&matches.Any(match=>!match))
                throw new InvalidOperationException("非冗余复合来源父必须逐条使用相同发布业务父路径。");
            if(!matches.All(match=>match))return false;
            foreach(var scope in targets.Where(scope=>scope.Global))
            {
                var level=PublishedStoredTextParent(catalog,target,targetPage,scope)??
                    throw new InvalidOperationException("全局物理文本父缺少实际发布级联层位。");
                _=PublishedPhysicalMultiParent(catalog,scope,level.PageId);
            }
            return true;
        }

        /// <summary>稀疏字典的业务父层位必须与全部冗余来源页的持久键一致。</summary>
        private bool UsesSharedSparseBusinessParent(TableMetadata sparse,PageMetadata sparsePage,MultiTargetParentScope scope,
            TableMetadata stored,MultiSourceParent storedParent,bool int32Key=false)
        {
            var storedPages=catalog.ConfigPages.Where(page=>page.ConfigTableId==stored.Id).ToArray();
            var compoundTarget=int32Key?scope.HasSameLogicalKey(catalog,sparse):
                scope.HasCompoundLogicalTextKey(catalog,sparse,allowGlobalParent:true);
            IEnumerable<MultiTargetParentScope> targets=compoundTarget?scope.AdditionalTargets.Prepend(scope):[scope];
            var storedFields=storedParent.AdditionalColumns.Prepend(storedParent.Column);
            // 逐对证明发布路径。先检查全部字段，前一字段无文本路径时仍要拒绝后续混用业务键。
            var matches=targets.SelectMany(child=>storedFields.Select(field=>MatchesStoredCrossBusinessParent(
                sparse,new(child.Target,[sparsePage]),stored,storedPages,field,
                !compoundTarget&&scope.AdditionalTargets.Count>0,storedToSparse:true,int32Key:int32Key))).ToArray();
            return matches.All(match=>match);
        }

        /// <summary>保存、传播和回填从实际发布页复核业务键，不能按存储类型猜测。</summary>
        private bool MatchesStoredCrossBusinessParent(TableMetadata sparse,MultiSourceParent sparseParent,TableMetadata stored,
            IReadOnlyList<PageMetadata> storedPages,ColumnMetadata storedColumn,bool compoundStored,bool storedToSparse=false,bool int32Key=false)
        {
            var field=sparseParent.Column.ColumnName;
            var bindings=sparseParent.LogicalPages.SelectMany(page=>CrossMembershipBindings(catalog,sparse,page,
                new HashSet<string>(StringComparer.Ordinal){field})).DistinctBy(binding=>binding.SourceColumnId).ToArray();
            var paths=new List<(string TableId,string PageId,string NameId,string? Parent,string Key,bool Text,bool Int32)[]>();
            foreach(var binding in bindings)
            {
                var control=catalog.ConfigColumns.Single(column=>column.Id==binding.SourceColumnId&&column.ConfigTableId==sparse.Id);
                if(!CrossTableStorageColumns.ContainsPathField(control,field))continue;
                var entries=Definition(control).GetProperty("levels").EnumerateArray().ToArray();
                var index=System.Array.FindIndex(entries,entry=>
                {
                    var prefix=Value(entry,"columnPrefix");
                    return (JavaWhitespace.IsBlank(prefix)?Value(entry,"table"):prefix)+"_id"==field;
                });
                if(index<0)throw new InvalidOperationException("稀疏记录缺少已声明的父路径层位。");
                paths.Add(entries.Take(index+1).Select((entry,levelIndex)=>
                {
                    var table=tables.Values.Single(table=>table.TableName==Value(entry,"table"));
                    var name=Value(entry,"nameField");
                    var key=CrossTableStorageColumns.AlternateLevelKey(catalog,table,entry);
                    return (table.Id,binding.Levels[levelIndex].PageId,Column(table,name.Length==0?"name":name).Id,
                        levelIndex==0?null:Value(entry,"parentField"),key?.ColumnName??"id",key?.LogicalType=="string",key?.LogicalType=="int32");
                }).ToArray());
            }
            var sparseBusinessKey=paths.Any(path=>int32Key?path[^1].Int32:path[^1].Text);
            if(!sparseBusinessKey&&(int32Key||!storedToSparse||storedColumn.LogicalType!="string"))return false;
            var published=storedPages.Select(page=>RedundantSharedParents.Compile(catalog,stored.Id,page.Id)
                .GetValueOrDefault(storedColumn.Id)).ToArray();
            if(!sparseBusinessKey&&!published.Any(path=>path?.Levels[^1].TextKey==true))return false;
            if(!sparseBusinessKey||published.Length==0||sparse.YzProjectId!=catalog.YzProjectId||stored.YzProjectId!=catalog.YzProjectId||
                sparseParent.LogicalPages.Concat(storedPages).Any(page=>page.YzProjectId!=catalog.YzProjectId)||
                sparseParent.AdditionalColumns.Count>0||compoundStored||
                published.Any(expected=>expected is null||paths.Any(path=>!(int32Key?path[^1].Int32:path[^1].Text)||
                    path.Length!=expected.Levels.Count||path.Where((level,index)=>!level.Equals((
                        expected.Levels[index].TableId,expected.Levels[index].PageId,expected.Levels[index].NameId,
                        expected.Levels[index].Parent,expected.Levels[index].KeyColumn,expected.Levels[index].TextKey,
                        expected.Levels[index].Int32Key))).Any())))
                throw new InvalidOperationException(int32Key?"非冗余与冗余记录必须使用相同发布 INT 父路径。":
                    "非冗余与冗余记录必须使用相同发布文本父路径。");
            return true;
        }

        /// <summary>实时名称在目标子查询中求值，表单参数取实际来源行，账号参数由当前身份绑定。</summary>
        private string ProjectSingleControlCondition(TableMetadata source,string alias,TableMetadata target,
            FixedConditionPlan control,MySqlNonRedundantReadPlan targetPlan,string prefix)
        {
            var members=columns[target.Id];
            var project=control.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                value.Text.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))).ToArray();
            if(project.Any(term=>term.Field!="yz_project_id"||term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1))
                throw new InvalidOperationException("全局名称读取的项目条件必须限定实际物理项目列。");
            var terms=control.Terms.Except(project).Where(term=>!term.Values.Any(value=>
                value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text)));
            var syntax=FixedConditionPlan.Compile(string.Join(" AND ",terms.Select(term=>term.ToDefinition())),members.Keys);
            var plan=FixedConditionSqlPlan.Compile(syntax,syntax.Fields.ToDictionary(field=>field,field=>Column(target,field).LogicalType,StringComparer.Ordinal));
            var validity=new HashSet<string>(StringComparer.Ordinal);
            var clause=plan.RenderRowProjection(prefix+"_control",targetPlan.Expression,(variable,type)=>
                AccountConditionVariables.IsSupported(variable)?null:SingleControlFormColumn(source,alias,validity,variable,type),
                deferAccount:true);
            foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
            if(project.Length>0)validity.Add(Scope(target,prefix,includeDeleted:true));
            return string.Join(" AND ",new[]{clause.Sql}.Concat(validity).Where(part=>part.Length>0));
        }

        /// <summary>表单条件只读当前关系来源的持久标量，禁止凭据和超出目标整数范围的值。</summary>
        private string SingleControlFormColumn(TableMetadata table,string owner,HashSet<string> validity,
            string variable,string expectedType,ISet<string>? fields=null,string? projectionAlias=null)
        {
            const string start="formParameters.";
            if(!variable.StartsWith(start,StringComparison.Ordinal))
                throw new InvalidOperationException("名称控件变量必须来自固定表单字段、父键或账号。");
            var path=variable[start.Length..].Split('.');
            if(path.Length!=1&&(path.Length!=2||path[0]!=MetadataNames.Camel(table.TableName)))
                throw new InvalidOperationException("名称控件表单条件必须取当前关系来源记录。");
            var column=columns[table.Id].Values.SingleOrDefault(field=>MetadataNames.Camel(field.ColumnName)==path[^1]);
            if(column is null||!GlobalPhysicalRelationValue.IsScalar(storage[table.Id],table,column))
                throw new InvalidOperationException("名称控件表单条件缺少真实非凭据物理字段。");
            return ProjectControlFormColumn(table,owner,validity,column,expectedType,fields,projectionAlias);
        }

        /// <summary>为已证明的物理表单字段保留来源依赖及目标整数范围检查。</summary>
        private string ProjectControlFormColumn(TableMetadata table,string owner,HashSet<string> validity,ColumnMetadata column,
            string expectedType,ISet<string>? fields=null,string? projectionAlias=null)
        {
            var type=FixedConditionSqlPlan.Type(column.LogicalType);
            if(type!=expectedType&&!(type is "int32" or "int64"&&expectedType is "int32" or "int64")&&
                !(type is "date" or "datetime"&&expectedType is "date" or "datetime"))
                throw new InvalidOperationException("名称控件表单值与目标逻辑类型不一致。");
            Use(table,column);Touch(owner,column.ColumnName);
            fields?.Add(column.ColumnName);
            var expression=(projectionAlias??owner)+"."+Q(column.ColumnName);
            if(type=="int64"&&expectedType=="int32")
                validity.Add("("+expression+" IS NULL OR "+expression+" BETWEEN -2147483648 AND 2147483647)");
            return expression;
        }
    }
}
