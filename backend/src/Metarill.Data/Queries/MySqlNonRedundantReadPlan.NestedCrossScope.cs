using System.Collections.Frozen;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Relations;

namespace Metarill.Data.Queries;

public static partial class MySqlNonRedundantReadCompiler
{
    /// <summary>候选名称调用实际中间页的单值范围，同时完整编译名称投影。</summary>
    internal static MySqlNonRedundantReadPlan CompileProjectRelation(MetadataCatalog catalog,string tableId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope> singleTargets)=>
        CompileRelationScope(catalog,tableId,outputs,[],dependencies,deferCascadeNames:false,singleTargets:singleTargets);

    /// <summary>按实际候选页编译固定名称，沿页级控件绑定字典并校验单值来源。</summary>
    internal static MySqlNonRedundantReadPlan CompilePublishedScalarMatch(MetadataCatalog catalog,string tableId,string pageId,string field,
        ISet<string>? publishedTableIds=null)
    {
        MetadataValidation.Validate(catalog);
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        var plan=new Builder(catalog,tableId,matching:true)
            {CrossNameSourcePage=page,PublishedTableIds=publishedTableIds}.Compile([field],[]);
        if(!plan.Origins.TryGetValue(field,out var terminal)||ExactDataManageValues.IsSensitiveField(terminal.Column)||
            plan.MultiProjections.Count>0||plan.Crosses.Count>0)
            throw new NotSupportedException("关系名称必须落到实际发布页的非凭据单值终点。");
        return plan;
    }

    /// <summary>候选与实际父路径使用同一发布页范围；调用端不能替换其中任一逻辑条件。</summary>
    internal static MySqlNonRedundantReadPlan CompileCrossPageCandidate(MetadataCatalog catalog,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,
        IReadOnlyList<NonRedundantCrossTableScope>? displayBindings=null,string rootAlias="b",string aliasPrefix="r",
        HashSet<(string TableId,string ControlId)>? activeSelfTreeScopes=null,IReadOnlyList<string>? listFields=null,
        bool projectSingle=false,string? accountParentPageType=null,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null,bool exactSingleParent=false,
        bool exactCheckboxParent=false,string? projectSingleControlKind=null,bool globalExactSingle=false,
        bool lockPublishedJoinScopes=false,HashSet<string>? activeSinglePages=null,bool useStoredGlobalParent=false,
        bool projectBusinessRows=false,bool selfTreeCandidate=false,bool crossLevelCandidate=false,
        IReadOnlyList<NonRedundantMultiTargetScope>? multiTargets=null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(dependencies);
        if(outputs.Count==0||outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=outputs.Count)
            throw new InvalidOperationException("候选输出字段不能为空或重复。");
        MetadataValidation.Validate(catalog);
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("递归候选尚未完成当前方言适配。");
        var table=catalog.ConfigTables.Single(item=>item.Id==tableId);
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        var global=GlobalCrossTableTarget.Declared(table);
        if(multiTargets is {Count:>0}&&(!projectBusinessRows||multiTargets.Any(target=>target.SourcePageId!=page.Id)))
            throw new NotSupportedException("精确业务读取必须使用当前发布页的多值字典绑定。");
        var exactField=page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString();
        var exactParent=exactSingleParent||exactCheckboxParent;
        var globalExactParent=globalExactSingle?GlobalCrossTableTarget.ExactPageParent(catalog,table,page):null;
        var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==tableId));
        var pageType=page.Extra.GetValueOrDefault("type").ToString();
        // 单选页的级联显示投影统一取实际发布页。精确范围仍按该页自身的匹配字段编译。
        if(global&&pageType=="1")
        {
            if(displayBindings is null)
            {
                var labels=outputs.Concat(dependencies).Where(field=>
                    GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,table,page,field) is not null).ToHashSet(StringComparer.Ordinal);
                if(labels.Count>0)displayBindings=CrossMembershipBindings(catalog,table,page,labels);
            }
            crossLevelCandidate|=!globalExactSingle&&displayBindings is {Count:>0};
        }
        var projectSelectionRows=globalExactSingle&&HasExactCandidateProjectIdentity(catalog,table,page);
        if(projectBusinessRows)
        {
            if(!globalExactSingle||!HasExactProjectBusinessIdentity(table,page,columns))
                throw new NotSupportedException("精确业务行项目范围要求实际发布的全局非冗余业务页及物理项目列。");
            GlobalDerivedRelationSource.RequireTable(catalog,table);
        }
        var publishedMatch=(projectSingle||exactSingleParent)?PublishedSingleExactColumn(catalog,table,page,columns):null;
        // 已保存名称由来源记录授权。候选和写入仍在自己的入口校验目标页精确权限。
        var storedSingle=projectSingle&&publishedMatch is not null&&pageType is "" or "0" or "1"&&
            projectSingleControlKind is "List" or "SelectPage";
        var storedExactParent=exactSingleParent&&table.IsRongyu==1
            ?ProjectScopedSingleRelationTarget.PageParent(catalog,table,page):null;
        if(table.IsRongyu!=0&&storedExactParent is null||exactField.Length>0&&!exactParent&&!storedSingle&&!globalExactSingle||
            page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId)
            throw new NotSupportedException("候选必须属于已发布项目的普通非冗余目标页。");
        if(exactSingleParent&&(global||exactField.Length==0||
            pageType!="1"&&!((publishedMatch is not null||storedExactParent is not null)&&pageType is "" or "0")))
            throw new NotSupportedException("精确单值候选必须使用已发布的项目内单值页面。");
        if(exactCheckboxParent&&(global||exactField.Length==0||
            page.Extra.GetValueOrDefault("type").ToString() is not ("" or "0" or "1" or "2")))
            throw new NotSupportedException("精确复选候选必须使用已发布的项目内业务或选择页面。");
        var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        var logical=syntax.Fields.Where(field=>CrossTableStorageColumns.IsLogicalPathField(table,columns,field)).ToHashSet(StringComparer.Ordinal);
        var treeNames=SelfTreeConditionFields(catalog,table,page,columns,syntax.Fields);
        var listTrees=SelfTreeConditionFields(catalog,table,page,columns,listFields??[]);
        var listCrosses=(listFields??[]).Where(field=>CrossTableStorageColumns.IsLogicalPathField(table,columns,field)).ToArray();
        // 复选独立使用已发布的稀疏父字段，普通业务和多选页沿用各自页面类型。
        var projectParent=exactCheckboxParent?MultiTargetParentScope.Compile(catalog,table,syntax):
            !global?(storedExactParent??ProjectScopedSingleRelationTarget.PageParent(catalog,table,page)):null;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var pageJoins=global?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page):
            ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page);
        var joinedMultiPage=global&&pageType=="2"&&pageJoins.Count>0;
        IReadOnlySet<string> listJoins=FrozenSet<string>.Empty;
        if(listFields is not null&&!exactCheckboxParent)
        {
            // 精确权限与控件的固定联接分别执行，公开候选和写前计划需要同一字段证明。
            if(global&&!exactSingleParent&&(!projectSingle||projectSingleControlKind=="List"))
                listJoins=pageType=="2"&&pageJoins.Count>0
                    ?GlobalCrossTableTarget.MultiJoinedConditionFields(catalog,table,page,listFields)
                    :GlobalCrossTableTarget.ListJoinedConditionFields(catalog,table,page,listFields);
            else if(!global&&(projectSingle&&projectSingleControlKind=="List"||projectParent is {Logical:true,Global:false}))
                listJoins=ProjectScopedSingleRelationTarget.JoinedConditionFields(catalog,table,page,listFields);
        }
        if(exactParent&&projectParent is not ({Logical:true} or {AdditionalTargets.Count:>0})&&
            !(exactSingleParent&&projectParent is {Global:true}))
            throw new NotSupportedException("精确候选缺少已发布的父范围。");
        if(listFields is not null&&!globalExactSingle&&!projectSingle&&
            (!global&&projectParent is null||listTrees.Count==0&&listCrosses.Length==0&&listJoins.Count==0&&pageJoins.Count==0))
            throw new NotSupportedException("固定下拉附加条件必须引用已发布的逻辑级联或联接字段。");
        // 实际发布页决定项目和物理父键。原多选的自树业务键也通过同一范围计划执行。
        var projectTreeMultiParent=globalExactParent is {SelfTreeBusinessParent:true}?globalExactParent:
            global?MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page):null;
        var physicalParent=globalExactSingle?globalExactParent:projectTreeMultiParent??
            (joinedMultiPage?MultiTargetParentScope.CompileGlobalPage(catalog,table,syntax):
                global&&pageType!="2"?GlobalCrossTableTarget.SingleParent(catalog,table,page):null);
        var accountParentPage=accountParentPageType is not null;
        var checkbox=accountParentPageType=="2"&&IsPublishedCheckboxTarget(catalog,table,pageId);
        var hasParentScope=physicalParent is not null||accountParentPage||displayBindings is not null||
            listFields is null&&treeNames.Count>0&&IsScopedMultiTarget(catalog,table,pageId);
        // 控件联接只能增加过滤。字典显式声明项目列时，仍由实际发布页固定项目范围。
        var projectListScope=global&&(projectSingle||listJoins.Count>0||pageJoins.Count>0)&&physicalParent is null&&
            GlobalCrossTableTarget.IsProjectSinglePage(table,page,syntax,allowListPage:true);
        // type=2 的原多选字典也可在发布页明确限定项目，并返回已绑定的跨表层名。
        var projectMultiScope=global&&pageType=="2"&&displayBindings is {Count:>0}&&physicalParent is null&&
            logical.Count==0&&treeNames.Count==0&&GlobalMultipleRelationTarget.IsProjectPage(table,page,syntax);
        var projectCascadeScope=global&&(treeNames.Count>0||selfTreeCandidate&&logical.Count>0||
            crossLevelCandidate&&(logical.Count>0||pageJoins.Count>0||displayBindings is {Count:>0}))&&physicalParent is null&&
            GlobalCrossTableTarget.IsProjectSinglePage(table,page,syntax,allowListPage:true);
        if(global&&!globalExactSingle)
        {
            // 完整级联路径可以与普通联接共同筛选，项目范围继续取自实际发布页。
            if(projectCascadeScope&&treeNames.Count==0&&crossLevelCandidate)
                GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,table,page,projectBoundLevel:true);
            else if(projectCascadeScope)GlobalCrossTableTarget.RequireSelfTreeConditionCandidate(catalog,table,page);
            else if(projectListScope)GlobalCrossTableTarget.RequireProjectSingleCandidate(catalog,table,page,allowListPage:true);
            else if(projectMultiScope)GlobalCrossTableTarget.RequireProjectMultiCandidate(catalog,table,page);
            else if(joinedMultiPage)
            {
                if(treeNames.Count>0)
                    GlobalCrossTableTarget.RequireSelfTreeConditionCandidate(catalog,table,page,allowMultiParent:hasParentScope);
                else GlobalCrossTableTarget.RequireMultiCandidate(catalog,table,page);
            }
            else if(pageJoins.Count>0)
            {
                // 带父范围的实际发布页已由 SingleParent 逐项证明。无父页单独验证。
                if(physicalParent is null)GlobalCrossTableTarget.RequireJoinedSingleCandidate(catalog,table,page);
            }
            else if(treeNames.Count>0)GlobalCrossTableTarget.RequireSelfTreeConditionCandidate(catalog,table,page,allowMultiParent:hasParentScope,checkbox:checkbox);
            else if((displayBindings is null||crossLevelCandidate)&&!accountParentPage&&physicalParent is null)
                GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,table,page);
            // 单值自树父范围已由该页的 SingleParent 证明，复用其业务键与项目约束。
            else if(physicalParent is not {SelfTreeBusinessParent:true})
                GlobalCrossTableTarget.RequireMultiCandidate(catalog,table,page,checkbox);
        }
        if(!globalExactSingle&&!projectSingle&&!accountParentPage&&physicalParent is null&&
            projectParent is not ({Global:true} or {AdditionalTargets.Count:>0})&&logical.Count==0&&
            treeNames.Count==0&&pageJoins.Count==0&&listFields is null&&(!global||displayBindings is not{Count:>0}))
            throw new InvalidOperationException("候选页未声明逻辑级联条件或已证明的全局跨表投影。");
        var parent=physicalParent??projectParent??(hasParentScope||projectSingle
            ?global?MultiTargetParentScope.CompileGlobalPage(catalog,table,syntax,checkbox):MultiTargetParentScope.Compile(catalog,table,syntax)
            :null);
        if(accountParentPage&&(!global||page.Extra.GetValueOrDefault("type").ToString()!=accountParentPageType||
            parent is null||(accountParentPageType=="2"
                ?parent.Logical?parent.AdditionalTargets.Count==0:
                    !syntax.Variables.Any(Metarill.Core.Security.AccountConditionVariables.IsSupported)&&
                    !GlobalCrossTableTarget.UsesOnlyParentVariables(syntax)&&
                    !GlobalMultipleRelationTarget.IsProjectParentPage(table,page,syntax)
                :physicalParent is null)))
            throw new NotSupportedException("全局候选必须使用实际发布的条件和物理父键。");
        var additional=parent?.AdditionalTargets.Select(scope=>scope.Target.ColumnName).ToHashSet(StringComparer.Ordinal);
        // 精确字典的项目值来自认证请求，普通复选字典页和多选页均保留其显式项目条件。
        var exactMulti=globalExactSingle&&GlobalCrossTableTarget.DeclaresExactMulti(table,page);
        var multiProject=parent is null
            ?(globalExactSingle||joinedMultiPage)&&GlobalMultipleRelationTarget.IsProjectPage(table,page,syntax,
                checkbox:globalExactSingle&&!exactMulti,allowExact:globalExactSingle)
            :(globalExactSingle||joinedMultiPage)&&parent is {Logical:false}&&
                GlobalMultipleRelationTarget.IsProjectParentPage(table,page,syntax,
                    checkbox:globalExactSingle&&!exactMulti,allowExact:globalExactSingle);
        var condition=CascadeScopeCondition(table,storage,columns,syntax,parent?.Target,treeNames,additional,pageJoins);
        // 私有匹配和 Excel 条件只扩充投影；不把路径有效性强加给有无限定范围的账号。
        var projectExactMatch=exactParent||globalExactSingle&&!projectSingle;
        var match=projectExactMatch?Metarill.Core.Security.ExactDataManageValues.Field(exactField):"";
        var exactCross=globalExactSingle&&projectExactMatch&&CrossTableStorageColumns.IsLogicalPathField(table,columns,match);
        var pageScopes=globalExactSingle&&(exactCross||listCrosses.Length>0)
            ?logical.Count==0?[]:CrossMembershipBindings(catalog,table,page,logical)
            :null;
        logical.UnionWith(listCrosses);
        if(exactCross)logical.Add(match);
        var projectionTrees=treeNames.Concat(listTrees).ToHashSet(StringComparer.Ordinal);
        if(exactSingleParent||globalExactSingle&&projectExactMatch)
        {
            // 隐藏的精确叶名也要按实际发布的树求值，并验证页面覆盖。
            projectionTrees.UnionWith(SelfTreeConditionFields(catalog,table,page,columns,[match]));
        }
        var scopes=logical.Count==0?[]:CrossMembershipBindings(catalog,table,page,logical);
        // 范围的绑定按发布页生成，其它绑定仅用于该独立选择页展示额外的路径。
        var bindings=scopes.Concat(displayBindings??[]).DistinctBy(path=>path.SourceColumnId,StringComparer.Ordinal).ToArray();
        var activePages=activeSinglePages??new HashSet<string>(StringComparer.Ordinal);
        // 精确范围可以只用物理列；自树键仍须证明实际发布目标，显示名称仍交给固定图投影。
        var exactSelfTree=globalExactSingle&&columns.Any(column=>column.ControlKind=="CascadeTree"&&
            CascadeSourceMode.Read(Definition(column))=="selfTree");
        var builder=new Builder(catalog,tableId,deferCascadeNames:projectionTrees.Count>0||accountParentPage||physicalParent is not null||exactSelfTree,
            crossTables:bindings,rootAlias:rootAlias,aliasPrefix:aliasPrefix,scopedPhysicalCandidate:storedExactParent is not null)
        {
            CrossCandidateCondition=condition,
            LockPublishedJoinScopes=useStoredGlobalParent||lockPublishedJoinScopes||singleTargets is {Count:>0}||pageJoins.Count>0||listJoins.Count>0,
            UseStoredGlobalParent=useStoredGlobalParent,
            ControlConditionJoins=listJoins.Concat(pageJoins).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            SelfTreeCandidateFields=projectionTrees,
            ActiveSelfTreeScopes=activeSelfTreeScopes??new(),
            ActiveSinglePages=activePages,
            MultiCandidateParent=projectSingle&&(parent?.AdditionalTargets.Count is not >0||
                parent is {Global:true,SelfTreeBusinessParent:true})?null:parent,
            MultiCandidatePage=page,
            PublishedSelfTreeProjectScope=projectTreeMultiParent is not null||projectCascadeScope&&treeNames.Count>0,
            MultiCandidateProjectScoped=projectTreeMultiParent is not null||projectBusinessRows||projectSelectionRows||projectListScope||projectMultiScope||
                projectCascadeScope||multiProject||parent is {Logical:false}&&
                (accountParentPageType=="2"&&GlobalMultipleRelationTarget.IsProjectParentPage(table,page,syntax)||
                 physicalParent is not null&&(GlobalCrossTableTarget.IsSingleProjectParentPage(page,syntax)||
                    GlobalCrossTableTarget.IsProjectListParentPage(table,page,syntax))),
            GlobalCrossCandidate=global,
            ExactProjectBusinessRows=projectBusinessRows,
            ExactProjectSelectionRows=projectSelectionRows,
            CrossNameSourcePage=page,
            // 全局下拉的联接条件也要沿该发布页恢复字典自身的固定范围。
            MultiNamePathPage=globalExactSingle||global&&listJoins.Count>0?page:null,
            ProjectSingleTargets=(singleTargets??[]).ToDictionary(binding=>binding.ColumnId,StringComparer.Ordinal),
            ProjectMultiTargets=(multiTargets??[]).ToDictionary(binding=>binding.ColumnId,StringComparer.Ordinal),
            ScopedRootControls=(pageScopes??scopes).Select(path=>path.SourceColumnId).ToHashSet(StringComparer.Ordinal),
            CrossAliasPrefix=rootAlias=="b"?"cross":aliasPrefix+"c"
        };
        // 精确范围与父级条件都留在计划中。授权集合由真实读取入口单独绑定。
        // 对自身或彼此引用的字典页，重复进入同一发布范围会无限展开条件。
        if(!activePages.Add(page.Id))
            throw new NotSupportedException("固定字典页联接条件存在循环依赖。");
        MySqlNonRedundantReadPlan plan;
        try
        {
            plan=builder.Compile(outputs,dependencies.Concat(syntax.Fields).Concat(listFields??[])
                .Concat(projectExactMatch ? new[] { match } : [])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        finally
        {
            activePages.Remove(page.Id);
        }
        // 联接别名必须解析到同类型的实际非凭据标量，运行时只能应用已证明的联接条件。
        foreach(var column in columns.Where(column=>builder.ControlConditionJoins.Contains(column.ColumnName)))
        {
            plan.RequireScalarLabelOrigin(column.ColumnName);
            if(plan.Types[column.ColumnName]!=column.LogicalType)
                throw new NotSupportedException("控件联接条件必须与终点逻辑类型一致。");
        }
        return plan;
    }

    /// <summary>仅实际发布且带物理行项目的全局非冗余业务页可以使用项目内树。</summary>
    private static bool HasExactProjectBusinessIdentity(TableMetadata table,PageMetadata page,IEnumerable<ColumnMetadata> columns)=>
        table.IsRongyu==0&&page.Extra.GetValueOrDefault("type").ToString() is "" or "0"&&
        columns.Any(column=>column.ColumnName=="yz_project_id");

    /// <summary>精确候选只沿实际发布页显式声明的项目列使用项目内树，数据库复选也可绑定业务页。</summary>
    private static bool HasExactCandidateProjectIdentity(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        table.IsRongyu==0&&
        GlobalCrossTableTarget.HasExactPageProjectScope(catalog,table,page);

    /// <summary>写入锁只读取匹配字段的实际联接或级联，目标根的父级和页面条件由外层查询校验。</summary>
    internal static MySqlNonRedundantReadPlan CompileGlobalExactSingleMatch(MetadataCatalog catalog,string tableId,
        string pageId,string field,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)
    {
        MetadataValidation.Validate(catalog);
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("全局精确单选派生匹配要求 MySQL。");
        var table=catalog.ConfigTables.Single(item=>item.Id==tableId);
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        _=GlobalCrossTableTarget.ExactPageParent(catalog,table,page);
        var match=Metarill.Core.Security.ExactDataManageValues.Field(page.Extra["exactDataManageMatchField"].ToString());
        if(field!=match||table.IsRongyu!=0)
            throw new NotSupportedException("全局精确单选必须使用实际发布的派生匹配字段。");
        var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(item=>item.ConfigTableId==tableId));
        var column=columns.Single(item=>item.ColumnName==match);
        var tree=SelfTreeConditionFields(catalog,table,page,columns,[match]);
        var cross=CrossTableStorageColumns.IsLogicalPathField(table,columns,match);
        // 原自树辅助名称也可能标为联接，优先使用已证明的级联表达式。
        var joined=!cross&&tree.Count==0&&MetadataStoragePolicy.ForTable(catalog,table).Kind(column)==MetadataFieldStorage.Join;
        if(!cross&&tree.Count==0&&!joined)
            throw new NotSupportedException("全局精确单选派生字段缺少已发布联接或级联。");
        // 同一个项目参数同时限定实际字典行和真实祖先链。
        var projectBusinessRows=tree.Count>0&&HasExactProjectBusinessIdentity(table,page,columns)&&
            !GlobalCrossTableTarget.Declared(SelfTreeLabel(catalog,columns.Single(item=>item.ColumnName==match[..^5]+"_id")).Target);
        var projectSelectionRows=HasExactCandidateProjectIdentity(catalog,table,page);
        if(projectBusinessRows)GlobalDerivedRelationSource.RequireTable(catalog,table);
        var paths=cross?CrossMembershipBindings(catalog,table,page,new HashSet<string>(StringComparer.Ordinal){match}):[];
        var plan=new Builder(catalog,tableId,matching:joined,deferCascadeNames:tree.Count>0,crossTables:paths)
        {
            GlobalCrossCandidate=true,
            ExactProjectBusinessRows=projectBusinessRows,
            ExactProjectSelectionRows=projectSelectionRows,
            MultiCandidateProjectScoped=projectBusinessRows||projectSelectionRows,
            MultiNamePathPage=page,
            LockPublishedJoinScopes=joined,
            SelfTreeCandidateFields=tree,
            ProjectSingleTargets=(singleTargets??[]).ToDictionary(binding=>binding.ColumnId,StringComparer.Ordinal)
        }.Compile([field],[]);
        if(cross)_=ExactDataManageSql.CrossExpression(plan,match);
        return plan;
    }

    /// <summary>独立父ID校验取实际全局层的发布页。多个共享分支必须指向同一页，不回退到任意全局候选。</summary>
    internal static MySqlNonRedundantReadPlan CompileMultiGlobalParent(MetadataCatalog catalog,string tableId,string pageId,
        string? requiredListColumnId=null)
    {
        MetadataValidation.Validate(catalog);
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("固定全局父页要求已发布的MySQL读取计划。");
        var (parent,published)=ResolveMultiGlobalParent(catalog,tableId,pageId);
        if(GlobalCrossTableTarget.DeclaresExactPage(parent.Parent,published))
            throw new NotSupportedException("精确父字典必须通过目标页授权入口读取。");
        var target=catalog.ConfigTables.Single(table=>table.Id==tableId);
        var key=parent.LogicalAlternateKey(catalog,target)?.ColumnName;
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        key??=PublishedStoredTextParent(catalog,target,page,parent)?.KeyColumn;
        var projectSingle=IsPublishedProjectSingleParent(catalog,parent.Parent,published);
        if(key is null&&IsIndependentGlobalSingleParent(catalog,target,page,parent,requiredListColumnId,allowRowProject:projectSingle))
        {
            var list=ProjectScopedSingleRelationTarget.ControlScope(catalog,target,parent.Target,parent.Parent,page);
            var pageUpper=GlobalCrossTableTarget.PublishedListPhysicalParent(catalog,parent.Parent,published);
            // 表单和上级参数必须由原控件绑定，独立父 ID 校验没有该上下文。
            if(list.Terms.Count>0&&list.Variables.All(AccountConditionVariables.IsSupported))
            {
                RequireGlobalListParentPage(catalog,target,page,parent,published);
                var (read,condition)=CompileListScopedGlobalParent(catalog,parent.Parent,published,list,pageUpper:pageUpper);
                return read.WithPublishedListCondition(condition);
            }
            if(pageUpper is not null&&requiredListColumnId is null)
            {
                RequireGlobalListParentPage(catalog,target,page,parent,published);
                return CompileMultiParentPage(catalog,parent.Parent,published,"b","r",null,false,useStoredGlobalParent:true);
            }
        }
        if(requiredListColumnId is not null)
            throw new NotSupportedException("文件父范围必须应用实际下拉字段的附加条件。");
        return CompileMultiParentPage(catalog,parent.Parent,published,"b","r",null,false,key);
    }

    /// <summary>只接受普通项目页的单一物理单值外键，有行归属的父字典由实际页面另证。</summary>
    private static bool IsIndependentGlobalSingleParent(MetadataCatalog catalog,TableMetadata source,PageMetadata page,MultiTargetParentScope parent,
        string? requiredColumnId,bool allowRowProject=false)=>
        parent is {Logical:false,AdditionalTargets.Count:0}&&parent.Target is ({ControlKind:"List"} or {ControlKind:"SelectPage",LogicalType:"int64"})&&
        (requiredColumnId is null||parent.Target.Id==requiredColumnId)&&
        IsIndependentGlobalSingleSource(catalog,source,page)&&
        (allowRowProject||!MetadataStoragePolicy.ForTable(catalog,parent.Parent).PhysicalColumns.Any(column=>column.ColumnName=="yz_project_id"));

    /// <summary>显式全局来源绑定真实发布，普通冗余来源必须具有本项目的物理隔离列。</summary>
    private static bool IsIndependentGlobalSingleSource(MetadataCatalog catalog,TableMetadata source,PageMetadata page)=>
        GlobalCrossTableTarget.Declared(source)?GlobalSingleRelationTarget.HasIndependentGlobalParentPage(catalog,source,page):
            source is {IsRongyu:0 or 1,IsView:0,IsFunctionTable:0}&&
            (source.IsRongyu==0||MetadataStoragePolicy.ForTable(catalog,source).PhysicalColumns.Any(column=>
                column is {ColumnName:"yz_project_id",LogicalType:"int64" or "string"}));

    /// <summary>冗余来源沿原固定字典证明，非冗余来源可按当前页读取实际目标。</summary>
    private static GlobalSingleRelationPlan RequireIndependentGlobalSingleTarget(MetadataCatalog catalog,TableMetadata source,
        ColumnMetadata column,TableMetadata target,PageMetadata page)=>source.IsRongyu==0
        ?GlobalSingleRelationTarget.Require(catalog,source,column,target,page)
        :GlobalSingleRelationTarget.RequireCached(catalog,source,column,target);

    /// <summary>项目列只有在真实发布页明确使用当前项目等值时，才作为此单值范围的一部分。</summary>
    private static bool IsPublishedProjectSingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        MetadataStoragePolicy.ForTable(catalog,table).PhysicalColumns.Any(column=>column.ColumnName=="yz_project_id")&&
        GlobalCrossTableTarget.IsProjectPhysicalSinglePage(catalog,table,page,allowListPage:true);

    /// <summary>仅按独立的物理单值父键找到实际目标页，通用父查询仍不能使用精确页。</summary>
    internal static GlobalExactListParentPlan? CompileExactGlobalListParent(MetadataCatalog catalog,string tableId,string pageId,
        string? requiredListColumnId=null)
    {
        var source=catalog.ConfigTables.Single(table=>table.Id==tableId);
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        if(!IsIndependentGlobalSingleSource(catalog,source,page))return null;
        var columns=RelationStorageColumns.Expand(source,catalog.ConfigColumns.Where(column=>column.ConfigTableId==tableId));
        if(!columns.Any(column=>column.ControlKind is "List" or "SelectPage"))return null;
        var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        var terms=syntax.Terms.Where(UsesListParentParameter).ToArray();
        if(terms.Length!=1)return null;
        var singleColumn=columns.Single(column=>column.ColumnName==terms[0].Field);
        if(singleColumn is not {ControlKind:"List"} and not {ControlKind:"SelectPage",LogicalType:"int64"}||
            requiredListColumnId is not null&&singleColumn.Id!=requiredListColumnId||
            MultiTargetParentScope.DeclaredPhysicalParent(catalog,singleColumn) is not {} target||
            !catalog.ConfigPages.Any(candidate=>candidate.ConfigTableId==target.Id&&GlobalCrossTableTarget.DeclaresExactSingle(target,candidate)))return null;
        var parent=MultiTargetParentScope.Compile(catalog,source,syntax);
        if(parent is not {Global:true}||!IsIndependentGlobalSingleParent(catalog,source,page,parent,singleColumn.Id,allowRowProject:true))return null;
        var proof=RequireIndependentGlobalSingleTarget(catalog,source,singleColumn,target,page);
        if(!GlobalCrossTableTarget.DeclaresExactSingle(target,proof.Page))return null;
        if(!IsIndependentGlobalSingleParent(catalog,source,page,parent,singleColumn.Id,
            allowRowProject:GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,proof.Page)))return null;
        RequireMatchingSelectPage(catalog,page,singleColumn,proof.Page);
        if(proof.Parent is not null and not {Global:true,Logical:false})return null;
        if(catalog.DatabaseProvider!="mysql"||parent.LogicalAlternateKey(catalog,source) is not null)
            throw new NotSupportedException("精确父字典必须使用已发布的独立物理单值父键。");
        var field=ExactDataManageValues.Field(proof.Page.Extra["exactDataManageMatchField"].GetString());
        var targetColumns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var match=targetColumns.Single(column=>column.ColumnName==field);
        var cross=CrossTableStorageColumns.IsLogicalPathField(target,targetColumns,field);
        var admin=catalog.YzAdminTypes.Single(item=>item.Id==proof.Page.YzAdminTypeId&&item.YzProjectId==catalog.YzProjectId);
        var manager=admin.Extra.GetValueOrDefault("exactDataManageMatchField");
        var managerField=manager.ValueKind is System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Null
            ?"":ExactDataManageValues.Field(manager.GetString());
        if(ExactDataManageValues.IsSensitiveField(managerField))
            throw new NotSupportedException("精确父字典不能按账号凭据匹配。");
        var list=ProjectScopedSingleRelationTarget.ControlScope(catalog,source,singleColumn,target,page);
        var upper=RecordGlobalListUpper(catalog,source,page,parent.Target,parent.Parent,proof.Page,list,proof.Parent);
        var local=WithoutListParentParameter(list,upper);
        var forms=RecordGlobalListForms(catalog,source,page,local,requireForm:false);
        var stored=RecordPlan(local,forms,upper);
        // 业务预检只接收父 ID，从字典自己的外键还原上级；附件再核对实际来源行绑定。
        var point=forms.Count==0&&upper is null?stored:RecordPlan(FixedConditionPlan.Compile(string.Join(" AND ",local.Terms
            .Where(term=>term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable||AccountConditionVariables.IsSupported(value.Text)))
            .Select(term=>term.ToDefinition())),local.Fields),new Dictionary<string,ColumnMetadata>(),null);
        return new(proof.Page.Id,managerField,match,cross,point,stored);

        GlobalListParentRecordPlan RecordPlan(FixedConditionPlan condition,IReadOnlyDictionary<string,ColumnMetadata> bindings,
            GlobalListUpperScope? recordUpper)
        {
            var (read,filter)=CompileListScopedGlobalParent(catalog,target,proof.Page,condition,bindings,
                recordUpper?.Targets.Select(item=>item.Name),pageUpper:proof.Parent,exactField:field);
            return new(new NonRedundantReadPlan(read),filter,bindings,recordUpper);
        }
    }

    /// <summary>单选弹窗以实际发布页为范围，控件的 Excel 专用条件不参与附件校验。</summary>
    private static void RequireMatchingSelectPage(MetadataCatalog catalog,PageMetadata source,ColumnMetadata column,PageMetadata target)
    {
        if(column.ControlKind!="SelectPage")return;
        var field=catalog.ConfigPageColumns.SingleOrDefault(link=>link.ConfigPageId==source.Id&&link.ConfigColumnId==column.Id);
        var detail=SelectionControlDetail.Resolve(column.ControlDetail,field?.Extra.GetValueOrDefault("controlDetail").ToString(),
            column.Extra.GetValueOrDefault("linkConfigPageId").ToString());
        if(detail.PageId!=target.Id||target.Extra.GetValueOrDefault("type").ToString()!="1")
            throw new NotSupportedException("单选父范围必须使用同一实际发布的单选页。");
    }

    /// <summary>来源 List 的实际发布页必须与业务父页一致，不能借另一个页面的范围。</summary>
    private static GlobalSingleRelationPlan RequireGlobalListParentPage(MetadataCatalog catalog,TableMetadata source,PageMetadata page,
        MultiTargetParentScope parent,PageMetadata published,bool allowExactSingle=false)
    {
        var proof=RequireIndependentGlobalSingleTarget(catalog,source,parent.Target,parent.Parent,page);
        var exact=allowExactSingle&&GlobalCrossTableTarget.DeclaresExactSingle(parent.Parent,published);
        var validUpper=exact?proof.Parent is null or {Global:true,Logical:false}:
            proof.Parent is null||GlobalCrossTableTarget.PublishedListPhysicalParent(catalog,parent.Parent,published) is not null;
        if(proof.Page.Id!=published.Id||!validUpper||!exact&&GlobalCrossTableTarget.DeclaresExactPage(parent.Parent,published))
            throw new NotSupportedException("原下拉附加条件必须绑定同一个已发布父页。");
        return proof;
    }

    /// <summary>记录入口从当前已存行读取已发布表单依赖，不允许用请求值补足父范围。</summary>
    internal static GlobalListParentRecordPlan CompileRecordGlobalListParent(MetadataCatalog catalog,string tableId,
        string pageId,string columnId)
    {
        MetadataValidation.Validate(catalog);
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("固定全局父页要求已发布的MySQL读取计划。");
        var (parent,published)=ResolveMultiGlobalParent(catalog,tableId,pageId);
        var source=catalog.ConfigTables.Single(table=>table.Id==tableId);
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        if(!IsIndependentGlobalSingleParent(catalog,source,page,parent,columnId,
            allowRowProject:IsPublishedProjectSingleParent(catalog,parent.Parent,published))||
            parent.LogicalAlternateKey(catalog,source) is not null||PublishedStoredTextParent(catalog,source,page,parent) is not null)
            throw new NotSupportedException("文件父范围必须应用实际下拉字段的附加条件。");
        RequireGlobalListParentPage(catalog,source,page,parent,published);
        var list=ProjectScopedSingleRelationTarget.ControlScope(catalog,source,parent.Target,parent.Parent,page);
        var pageUpper=GlobalCrossTableTarget.PublishedListPhysicalParent(catalog,parent.Parent,published);
        var upper=RecordGlobalListUpper(catalog,source,page,parent.Target,parent.Parent,published,list,pageUpper);
        var local=WithoutListParentParameter(list,upper);
        var forms=RecordGlobalListForms(catalog,source,page,local,requireForm:upper is null);
        var (read,condition)=CompileListScopedGlobalParent(catalog,parent.Parent,published,local,forms,
            upper?.Targets.Select(field=>field.Name),pageUpper);
        return new(new NonRedundantReadPlan(read),condition,forms,upper);
    }

    internal static bool UsesListParentParameter(FixedConditionTerm term)=>term.Values.Any(value=>
        value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text));

    /// <summary>同父级联已核对字典页；用同一记录计划复核物理下拉单独声明的上级与表单条件。</summary>
    internal static GlobalListParentRecordPlan CompileMixedListUpper(MetadataCatalog catalog,TableMetadata source,PageMetadata page,
        ColumnMetadata foreign,TableMetadata target,PageMetadata published,FixedConditionPlan list,FixedConditionPlan local,
        IReadOnlyDictionary<string,ColumnMetadata> forms,bool redundantSharedParent)
    {
        var upper=RecordGlobalListUpper(catalog,source,page,foreign,target,published,list,pageUpper:null,
            independentStoredSource:redundantSharedParent)
            ??throw new InvalidOperationException("同父下拉缺少实际发布的上级。");
        var (read,condition)=CompileListScopedGlobalParent(catalog,target,published,local,forms,
            upper.Targets.Select(field=>field.Name),
            physicalProjectCandidate:redundantSharedParent&&!GlobalCrossTableTarget.Declared(target));
        return new(new NonRedundantReadPlan(read),condition,forms,upper,lockRoot:redundantSharedParent);
    }

    /// <summary>上级参数由实际来源外键单独绑定，其余控件条件保留原值类型。</summary>
    private static FixedConditionPlan WithoutListParentParameter(FixedConditionPlan list,GlobalListUpperScope? upper)=>
        upper is null?list:FixedConditionPlan.Compile(string.Join(" AND ",list.Terms
            .Where(term=>!UsesListParentParameter(term)).Select(term=>term.ToDefinition())),list.Fields);

    /// <summary>额外父参数必须从来源唯一公开的物理外键取得，并复核实际发布的全局上级页。</summary>
    private static GlobalListUpperScope? RecordGlobalListUpper(MetadataCatalog catalog,TableMetadata source,
        PageMetadata page,ColumnMetadata foreign,TableMetadata target,PageMetadata published,FixedConditionPlan list,MultiTargetParentScope? pageUpper,
        string rootAlias="b",string aliasPrefix="r",bool independentStoredSource=false)
    {
        var terms=list.Terms.Where(UsesListParentParameter).ToArray();
        if(terms.Length==0&&pageUpper is null)return null;
        if(terms.Any(term=>term is not {Comparison:FixedConditionComparison.Equal,Values.Count:1}))
            throw new NotSupportedException("下拉的上级条件须为已发布外键等值。");
        var fields=terms.Select(term=>catalog.ConfigColumns.Single(column=>
            column.ConfigTableId==target.Id&&column.ColumnName==term.Field).Id)
            .Concat(pageUpper is null?[]:pageUpper.AdditionalTargets.Prepend(pageUpper).Select(scope=>scope.Target.Id))
            .Distinct(StringComparer.Ordinal).ToArray();
        var (upper,upperPage)=ResolveControlGlobalParent(catalog,target.Id,published.Id,fields);
        var binding=independentStoredSource?upper.IndependentStoredListUpper(catalog,source,foreign,page):
            upper.SingleSource(catalog,source,foreign,page);
        if(binding.Column.Id==foreign.Id||binding.LogicalPages.Count!=0||binding.AdditionalColumns.Count!=0||
            !catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==binding.Column.Id&&PublishedRecordField(field)))
            throw new NotSupportedException("下拉的上级必须来自当前页已开放的独立业务外键。");
        var targets=upper.AdditionalTargets.Prepend(upper).Select(scope=>
            (scope.Target.ColumnName,scope.Target.LogicalType=="string")).ToArray();
        var read=CompileMultiParentPage(catalog,upper.Parent,upperPage,rootAlias,aliasPrefix,null,false);
        return new GlobalListUpperScope(new NonRedundantReadPlan(read),upperPage.Id,binding.Column.ColumnName,Array.AsReadOnly(targets));
    }

    /// <summary>按原页面的显式显示和编辑标志认领来源记录字段。</summary>
    private static bool PublishedRecordField(PageColumnMetadata field)=>
        Enabled(field,"isInGrid",field.IsShow)||Enabled(field,"isInEdit",field.IsEdit);

    private static bool Enabled(PageColumnMetadata field,string flag,int fallback)=>
        field.Extra.TryGetValue(flag,out var value)?value.ValueKind==System.Text.Json.JsonValueKind.True||value.ToString()=="1":fallback==1;

    /// <summary>支持原表单叶值和来源表命名槽，字段必须在本页开放且实际持久化。</summary>
    internal static IReadOnlyDictionary<string,ColumnMetadata> RecordGlobalListForms(MetadataCatalog catalog,TableMetadata source,
        PageMetadata page,FixedConditionPlan list,bool requireForm)
    {
        const string prefix=RelationConditionForm.Prefix;
        var storage=MetadataStoragePolicy.ForTable(catalog,source);
        var forms=new Dictionary<string,ColumnMetadata>(StringComparer.Ordinal);
        foreach(var variable in list.Variables.Where(variable=>!AccountConditionVariables.IsSupported(variable)))
        {
            var path=variable.StartsWith(prefix,StringComparison.Ordinal)?variable[prefix.Length..].Split('.'):[];
            if(!RelationConditionForm.MatchesOwner(path,source.TableName))
                throw new NotSupportedException("文件父范围的表单值必须来自当前业务记录。");
            var field=storage.PhysicalColumns.SingleOrDefault(column=>MetadataNames.Camel(column.ColumnName)==path[^1]);
            if(field is null||!GlobalPhysicalRelationValue.IsScalar(storage,source,field)||
                field.ColumnName is "id" or "delete_no" or "insert_time" or "update_time" or "insert_manager_id" or "update_manager_id" or
                    "insert_manager_name" or "update_manager_name" or "insert_manager_real_name" or "update_manager_real_name" or
                    "insert_user_name" or "update_user_name" or "yz_project_name"||
                !catalog.ConfigPageColumns.Any(link=>link.ConfigPageId==page.Id&&link.ConfigColumnId==field.Id&&PublishedRecordField(link)))
                throw new NotSupportedException("文件父范围的表单值必须为本页已发布的物理标量。");
            forms.Add(variable,field);
        }
        if(requireForm&&forms.Count==0)throw new NotSupportedException("文件父范围没有可读取的来源表单字段。");
        return forms;
    }

    /// <summary>控件附加条件复用已发布的物理列和逻辑路径，账号与表单按各自类型约束。</summary>
    private static (MySqlNonRedundantReadPlan Read,FixedConditionSqlPlan Condition) CompileListScopedGlobalParent(
        MetadataCatalog catalog,TableMetadata parent,PageMetadata published,FixedConditionPlan list,
        IReadOnlyDictionary<string,ColumnMetadata>? forms=null,IEnumerable<string>? additionalFields=null,
        MultiTargetParentScope? pageUpper=null,string? exactField=null,string rootAlias="b",string aliasPrefix="r",
        bool physicalProjectCandidate=false)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,parent);
        var columns=RelationStorageColumns.Expand(parent,catalog.ConfigColumns.Where(column=>column.ConfigTableId==parent.Id));
        var joins=GlobalCrossTableTarget.ListJoinedConditionFields(catalog,parent,published,list.Fields);
        var types=new Dictionary<string,string>(StringComparer.Ordinal);
        var derived=false;
        foreach(var term in list.Terms)
        {
            var column=columns.Single(field=>field.ColumnName==term.Field);
            var physical=GlobalPhysicalRelationValue.IsScalar(storage,parent,column);
            if(term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&AccountConditionVariables.IsSupported(value.Text))&&
                (!physical||column.LogicalType is not("int32" or "int64" or "string")||
                    term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1))
                throw new NotSupportedException("原下拉账号条件要求已发布物理标量的等值。");
            if(!physical&&(column.IsVirtualColumn!=0||ExactDataManageValues.IsSensitiveField(term.Field)||
                !(joins.Contains(term.Field)||CrossTableStorageColumns.IsLogicalPathField(parent,columns,term.Field)||
                    CascadeTreeStorageColumns.IsLogicalNameField(parent,columns,term.Field))))
                throw new NotSupportedException("原下拉附加条件缺少已发布物理或派生字段。");
            if(forms is not null)
                foreach(var value in term.Values.Where(value=>value.Kind==FixedConditionValueKind.Variable&&forms.ContainsKey(value.Text)))
                    if(FormKind(forms[value.Text].LogicalType)!=FormKind(column.LogicalType))
                        throw new NotSupportedException("来源表单条件与父页字段逻辑类型不一致。");
            derived|=!physical;
            types[term.Field]=column.LogicalType;
        }
        var dependencies=(additionalFields??[]).ToArray();
        var usedFields=list.Fields.Concat(dependencies).Distinct(StringComparer.Ordinal).ToArray();
        // 只有实际精确业务页明确绑定当前项目，才可用同项目的树叶计算父字典权限。
        var projectBusinessRows=exactField is not null&&HasExactProjectBusinessIdentity(parent,published,columns)&&
            GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,parent,published);
        // 项目内同父下拉补查真实上级和控件条件，发布字典页自身范围由原父路径执行。
        var plan=physicalProjectCandidate?CompilePhysicalRelation(catalog,parent.Id,["id"],usedFields):
            exactField is not null
            ?parent.IsRongyu==0
                ?CompileCrossPageCandidate(catalog,parent.Id,published.Id,["id"],usedFields.Append(exactField).Distinct(StringComparer.Ordinal).ToArray(),
                    rootAlias:rootAlias,aliasPrefix:aliasPrefix,listFields:derived?list.Fields:null,globalExactSingle:true,
                    useStoredGlobalParent:pageUpper is not null,projectBusinessRows:projectBusinessRows)
                :CompileGlobalCandidate(catalog,parent.Id,published.Id,["id"],usedFields.Append(exactField).Distinct(StringComparer.Ordinal).ToArray(),
                    deferCascadeNames:false,exactSingleCandidate:true,useStoredGlobalParent:pageUpper is not null,
                    rootAlias:rootAlias,aliasPrefix:aliasPrefix)
            :derived
            ?CompileCrossPageCandidate(catalog,parent.Id,published.Id,["id"],dependencies,listFields:list.Fields,
                rootAlias:rootAlias,aliasPrefix:aliasPrefix,useStoredGlobalParent:pageUpper is not null)
            :CompileMultiParentPage(catalog,parent,published,rootAlias,aliasPrefix,null,false,
                conditionFields:usedFields,
                useStoredGlobalParent:pageUpper is not null);
        return (plan,FixedConditionSqlPlan.Compile(list,types));

        static string FormKind(string type)=>FixedConditionSqlPlan.Type(type) switch
        {"int32" or "int64"=>"integer","date" or "datetime"=>"date",var scalar=>scalar};
    }

    /// <summary>无父参数的字典页按原权限读取，控件单独从固定物理字段证明实际全局父页。</summary>
    internal static MySqlNonRedundantReadPlan CompileControlGlobalParent(MetadataCatalog catalog,string tableId,string pageId,
        IReadOnlyList<string> fieldIds)
    {
        MetadataValidation.Validate(catalog);
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("固定全局父页要求已发布的MySQL读取计划。");
        var (scope,published)=ResolveControlGlobalParent(catalog,tableId,pageId,fieldIds);
        return CompileMultiParentPage(catalog,scope.Parent,published,"b","r",null,false);
    }

    /// <summary>筛选字段来自已发布字典，每个物理外键都必须绑定同一个真实全局父页。</summary>
    internal static (MultiTargetParentScope Scope,PageMetadata Page) ResolveControlGlobalParent(
        MetadataCatalog catalog,string tableId,string pageId,IReadOnlyList<string> fieldIds)
    {
        var table=catalog.ConfigTables.Single(item=>item.Id==tableId);
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        if(table.IsFunctionTable!=0||table.IsView!=0||table.IsRongyu is not (0 or 1)||
            table.YzProjectId.Length>0&&table.YzProjectId!=catalog.YzProjectId||
            page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId||fieldIds.Count==0)
            throw new InvalidOperationException("List 的附加父字段须属于当前项目的实际字典页。");

        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==tableId).ToArray();
        var declared=columns.Select(column=>column.ColumnName);
        var scopes=fieldIds.Distinct(StringComparer.Ordinal).Select(id=>
        {
            var column=columns.Single(field=>field.Id==id);
            return MultiTargetParentScope.Compile(catalog,table,
                FixedConditionPlan.Compile(column.ColumnName+"=@parentId",declared))??
                throw new InvalidOperationException("List 的附加父字段缺少固定发布关系。");
        }).ToArray();
        var primary=scopes[0];
        if(scopes.Any(scope=>scope is not {Global:true,Logical:false}||scope.Parent.Id!=primary.Parent.Id))
            throw new InvalidOperationException("List 的父字段必须绑定同一个实际发布父页。");

        // 原下拉的独立上级可以按实际发布页限定当前项目，读取计划继续绑定同一项目参数。
        var published=PublishedPhysicalMultiParent(catalog,primary,projectBoundLevel:true);
        if(scopes.Skip(1).Any(scope=>PublishedPhysicalMultiParent(catalog,scope,projectBoundLevel:true).Id!=published.Id))
            throw new InvalidOperationException("List 的父字段必须绑定同一个实际发布父页。");
        return (primary with{AdditionalTargets=scopes[1..]},published);
    }

    /// <summary>同一父页供请求点查和关联范围使用，维护从实际来源行读取账号归属。</summary>
    private static MySqlNonRedundantReadPlan CompileMultiParentPage(MetadataCatalog catalog,TableMetadata parent,
        PageMetadata published,string alias,string prefix,CascadeCacheOwner? owner,bool trackReverse,string? businessKey=null,
        IReadOnlyList<string>? conditionFields=null,bool useStoredGlobalParent=false)
    {
        var columns=RelationStorageColumns.Expand(parent,catalog.ConfigColumns.Where(column=>column.ConfigTableId==parent.Id));
        var syntax=FixedConditionPlan.Compile(published.WhereSql,columns.Select(column=>column.ColumnName));
        // 业务键仅用于过滤，父页查询仍只输出原记录 ID。
        var dependencies=conditionFields??(businessKey is null?[]:[businessKey]);
        if(useStoredGlobalParent&&parent.IsRongyu==0)
            return CompileCrossPageCandidate(catalog,parent.Id,published.Id,["id"],dependencies,rootAlias:alias,
                aliasPrefix:prefix,useStoredGlobalParent:true);
        var joined=GlobalCrossTableTarget.PageJoinedConditionFields(catalog,parent,published).Count>0;
        var derived=joined||syntax.Fields.Any(member=>CrossTableStorageColumns.IsLogicalPathField(parent,columns,member)||
            CascadeTreeStorageColumns.IsLogicalNameField(parent,columns,member));
        // 从同一实际父页绑定项目。只在该范围成立时允许递归展开项目内的私有树。
        var projectDerived=derived&&GlobalCrossTableTarget.IsProjectSinglePage(parent,published,syntax,allowListPage:true);
        var projectTree=projectDerived&&PublishedSelfTreeConditionFields(catalog,parent,published,columns).Count>0;
        return derived
            ?new Builder(catalog,parent.Id,rootAlias:alias,aliasPrefix:prefix,trackReverse:trackReverse,multiLabel:true,cascadeLabelField:"id",cascadeCacheOwner:owner)
            {
                SelectedMultiPage=published,GlobalCrossCandidate=true,CrossAliasPrefix=prefix+"cross",
                // 联接必须从父页恢复字典的发布条件，写事务使用同一范围锁读。
                MultiNamePathPage=joined?published:null,LockPublishedJoinScopes=joined,
                PublishedProjectDerivedParent=projectDerived,PublishedSelfTreeProjectScope=projectTree
            }.Compile(["id"],dependencies)
            :new Builder(catalog,parent.Id,rootAlias:alias,aliasPrefix:prefix,trackReverse:trackReverse,candidatePage:published,
                cascadeCacheOwner:owner,accountPhysicalCandidate:true,
                globalCandidate:parent.IsRongyu==0&&GlobalCrossTableTarget.Declared(parent))
                {UseStoredGlobalParent=useStoredGlobalParent}.Compile(["id"],dependencies);
    }

    /// <summary>多个目标页可共享同一个实际全局父页面，独立来源父校验只绑定该发布页。</summary>
    internal static (TableMetadata Table,PageMetadata Page) PublishedMultiGlobalParent(MetadataCatalog catalog,string tableId,string pageId)
    {
        var (scope,published)=ResolveMultiGlobalParent(catalog,tableId,pageId);
        return (scope.Parent,published);
    }

    /// <summary>保留实际逻辑层位，父页和唯一业务键由同一次发布证明确定。</summary>
    private static (MultiTargetParentScope Scope,PageMetadata Page) ResolveMultiGlobalParent(MetadataCatalog catalog,string tableId,string pageId)
    {
        var page=catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        var table=catalog.ConfigTables.Single(item=>item.Id==tableId);
        if(page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId)throw new UnauthorizedAccessException("多值目标页不属于已发布项目。");
        var checkbox=IsPublishedCheckboxTarget(catalog,table,page.Id);
        // 精确单选沿自己已发布的父级证明。冗余页的多个物理父键不属于普通多值范围。
        var exactSingle=GlobalCrossTableTarget.DeclaresExactSingle(table,page);
        // 带行项目的精确业务页仍按来源控件确定独立父页，精确范围保留自己的父键证明。
        var exactBusinessParent=exactSingle&&table.IsRongyu==0&&(page.Extra.GetValueOrDefault("type").ToString() is "" or "0")&&
            GlobalSingleRelationTarget.HasIndependentProjectParentPage(catalog,table,page);
        var independentParent=checkbox||exactSingle&&!exactBusinessParent?null:IndependentGlobalParent(catalog,table,page);
        var parent=checkbox?MultiParent(catalog,page,checkbox:true):
            exactSingle?GlobalCrossTableTarget.ExactSingleParent(catalog,table,page):
            independentParent??
            ProjectScopedSingleRelationTarget.PageParent(catalog,table,page)??
            (table.IsRongyu==1?GlobalCrossTableTarget.PhysicalSingleParent(catalog,table,page):null)??
            MultiTargetParentScope.CompileStoredTextGlobalPage(catalog,table,FixedConditionPlan.Compile(page.WhereSql,
                RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
                    .Select(column=>column.ColumnName)))??MultiParent(catalog,page);
        if(parent is not{Global:true})throw new NotSupportedException("多值全局父须显式声明全局表关系。");
        var scopes=parent.AdditionalTargets.Prepend(parent).ToArray();
        var storedLevels=scopes.Select(scope=>PublishedStoredTextParent(catalog,table,page,scope)).ToArray();
        if(storedLevels.Any(level=>level is not null)&&
            storedLevels.Select(level=>level?.KeyColumn).Distinct(StringComparer.Ordinal).Count()!=1)
            throw new InvalidOperationException("全局物理父范围必须使用同一个已发布文本业务键。");
        var useActualTarget=table.IsRongyu==1||independentParent is not null||
            parent.Target.LinkConfigTableId.Length==0&&MultiTargetParentScope.DeclaredPhysicalParent(catalog,parent.Target)?.Id==parent.Parent.Id;
        if(scopes.Length==1&&storedLevels[0] is null&&IsIndependentGlobalSingleParent(catalog,table,page,parent,null,allowRowProject:true)&&
            (useActualTarget||
                catalog.ConfigPages.Any(candidate=>candidate.ConfigTableId==parent.Parent.Id&&IsPublishedProjectSingleParent(catalog,parent.Parent,candidate))))
        {
            // 带行项目的原下拉可以按来源页覆盖目标字典，预检也使用实际目标而非字段默认页。
            var proof=RequireIndependentGlobalSingleTarget(catalog,table,parent.Target,parent.Parent,page);
            if(exactBusinessParent&&GlobalCrossTableTarget.DeclaresExactSingle(parent.Parent,proof.Page)&&
                IsIndependentGlobalSingleParent(catalog,table,page,parent,null,
                    allowRowProject:GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,parent.Parent,proof.Page)))
            {
                RequireMatchingSelectPage(catalog,page,parent.Target,proof.Page);
                return(parent,proof.Page);
            }
            if(IsPublishedProjectSingleParent(catalog,parent.Parent,proof.Page))
            {
                RequireMatchingSelectPage(catalog,page,parent.Target,proof.Page);
                return(parent,proof.Page);
            }
            if(useActualTarget&&!GlobalCrossTableTarget.DeclaresExactPage(parent.Parent,proof.Page)&&
                IsIndependentGlobalSingleParent(catalog,table,page,parent,null))
            {
                RequireMatchingSelectPage(catalog,page,parent.Target,proof.Page);
                return(parent,proof.Page);
            }
        }
        var pages=scopes.Select((scope,index)=>scope.Logical?PublishedLogicalMultiParent(catalog,table,page,scope):
            PublishedPhysicalMultiParent(catalog,scope,storedLevels[index]?.PageId,
                allowStoredUpper:scopes.Length==1&&storedLevels[index] is null&&IsIndependentGlobalSingleParent(catalog,table,page,scope,null)))
            .DistinctBy(item=>item.Id).ToArray();
        if(pages.Length!=1)
            throw new InvalidOperationException("同一全局父记录的各物理外键和级联层位必须绑定同一个实际发布父页。");
        if(IsIndependentGlobalSingleParent(catalog,table,page,parent,null)&&parent.Target.ControlKind=="SelectPage")
            RequireMatchingSelectPage(catalog,page,parent.Target,pages[0]);
        return(parent,pages[0]);
    }

    /// <summary>全局业务页的单值父列沿物理外键解析，复合和已存文本级联分别使用既有范围。</summary>
    private static MultiTargetParentScope? IndependentGlobalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        if(!GlobalSingleRelationTarget.HasIndependentGlobalParentPage(catalog,table,page))return null;
        var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        var terms=syntax.Terms.Where(UsesListParentParameter).ToArray();
        if(terms.Length!=1||columns.Single(column=>column.ColumnName==terms[0].Field).ControlKind is not("List" or "SelectPage"))return null;
        var parent=MultiTargetParentScope.Compile(catalog,table,syntax);
        if(parent is not {Global:true}||CrossTableStorageColumns.DeclaresStoredTextKey(catalog,table,parent.Target))return null;
        return IsIndependentGlobalSingleParent(catalog,table,page,parent,null,allowRowProject:true)?parent:null;
    }

    /// <summary>List 的附加物理父字段必须与实际字典页使用同一个全局父页。</summary>
    internal static void RequireAdditionalGlobalParentTargets(MetadataCatalog catalog,string tableId,string pageId,
        IReadOnlyList<MultiTargetParentScope> additional)
    {
        var (parent,published)=PublishedMultiGlobalParent(catalog,tableId,pageId);
        foreach(var scope in additional)
        {
            if(scope.Logical||scope.Parent.Id!=parent.Id||scope.Target.ConfigTableId!=tableId||
                scope.Target.LinkConfigTableId!=parent.Id||PublishedPhysicalMultiParent(catalog,scope).Id!=published.Id)
                throw new InvalidOperationException("List 的父字段与目标页必须绑定同一个实际发布父页。");
        }
    }

    /// <summary>每条来源路径及物理外键复用目标的实际发布父页；等值字段不能借另一页权限。</summary>
    internal static void RequireCompoundGlobalSourceParent(MetadataCatalog catalog,string tableId,string pageId,MultiSourceParent source)
    {
        if(source.AdditionalColumns.Count==0)return;
        var (parent,published)=PublishedMultiGlobalParent(catalog,tableId,pageId);
        var owner=catalog.ConfigTables.Single(table=>table.Id==source.Column.ConfigTableId);
        var fields=source.AdditionalColumns.Prepend(source.Column).ToArray();
        var storedControls=owner.IsRongyu==1?catalog.ConfigColumns.Where(column=>
            column.ConfigTableId==owner.Id&&column.ControlKind=="CascadeTree"&&column.IsVirtualColumn==0).ToArray():[];
        var storedFields=fields.Where(column=>column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
            storedControls.Any(control=>CrossTableStorageColumns.ContainsPathField(control,column.ColumnName))).ToHashSet();
        var storedPaths=storedFields.Count==0?[]:source.SourcePages.Select(page=>
            RedundantSharedParents.Compile(catalog,owner.Id,page.Id)).ToArray();
        foreach(var column in fields)
        {
            var logical=CrossTableStorageColumns.IsLogicalPathField(owner,catalog.ConfigColumns,column.ColumnName);
            var scope=new MultiTargetParentScope(parent,column,logical);
            string?[] actual;
            if(logical)
                actual=source.LogicalPages.Select(page=>PublishedLogicalMultiParent(catalog,owner,page,scope).Id).ToArray();
            else if(storedFields.Contains(column))
                // 已声明的冗余级联字段由实际来源页证明候选页，缺失路径时不能退回表级猜测。
                actual=storedPaths.Select(paths=>paths.GetValueOrDefault(column.Id)?.Levels.LastOrDefault() is {} level&&
                    level.TableId==parent.Id?PublishedPhysicalMultiParent(catalog,scope,level.PageId).Id:null).ToArray();
            else
                actual=[PublishedPhysicalMultiParent(catalog,scope).Id];
            if(actual.Length==0||actual.Any(id=>id!=published.Id))
                throw new InvalidOperationException("同一全局父记录的来源字段与目标字段必须绑定同一个实际发布父页。");
        }
    }

    /// <summary>沿实际固定级联层位核对全局父页，所有共享支路须指向同一页。</summary>
    private static PageMetadata PublishedLogicalMultiParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        MultiTargetParentScope parent)
    {
        var field=parent.Target.ColumnName;
        var bindings=CrossMembershipBindings(catalog,table,page,new HashSet<string>(StringComparer.Ordinal){field});
        var parentPages=bindings.Select(binding=>
        {
            var control=catalog.ConfigColumns.Single(column=>column.Id==binding.SourceColumnId);
            var levels=Definition(control).GetProperty("levels").EnumerateArray().ToArray();
            for(var index=0;index<levels.Length;index++)
            {
                var name=Value(levels[index],"table");
                var prefix=Value(levels[index],"columnPrefix");
                if((JavaWhitespace.IsBlank(prefix)?name:prefix)+"_id"!=field)continue;
                if(name!=parent.Parent.TableName)throw new InvalidOperationException("多值全局父的层位与发布表不符。");
                return binding.Levels[index].PageId;
            }
            return null;
        }).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if(parentPages.Length!=1)throw new InvalidOperationException("多值全局父缺少唯一固定候选页。");
        var published=catalog.ConfigPages.Single(item=>item.Id==parentPages[0]&&item.ConfigTableId==parent.Parent.Id);
        // 已从真实级联层位取得发布页，沿用该层允许并绑定的当前项目等值。
        RequireFixedGlobalParent(catalog,parent.Parent,published,projectBoundLevel:true);
        return published;
    }

    /// <summary>冗余父字段按实际页面读取文本层位，普通外键继续按页面声明核验。</summary>
    private static RedundantSharedParentLevel? PublishedStoredTextParent(MetadataCatalog catalog,TableMetadata table,
        PageMetadata page,MultiTargetParentScope scope)
    {
        if(table.IsRongyu!=1||scope.Logical||!scope.Global||
            !CrossTableStorageColumns.DeclaresStoredTextKey(catalog,table,scope.Target))return null;
        var path=RedundantSharedParents.Compile(catalog,table.Id,page.Id).GetValueOrDefault(scope.Target.Id);
        if(path?.Levels.LastOrDefault() is not {TextKey:true} level||level.TableId!=scope.Parent.Id)
            throw new InvalidOperationException("全局物理文本父缺少实际发布级联层位。");
        return level;
    }

    /// <summary>物理外键必须直接绑定父表，控件与附加页面声明冲突时拒绝发布。</summary>
    private static PageMetadata PublishedPhysicalMultiParent(MetadataCatalog catalog,MultiTargetParentScope parent,
        string? cascadePageId=null,bool allowStoredUpper=false,bool projectBoundLevel=false)
    {
        var definition=Definition(parent.Target);
        var explicitPage=MultiPageId(definition);
        var linkedPage=Text(parent.Target,"linkConfigPageId");
        if(explicitPage.Length>0&&linkedPage.Length>0&&explicitPage!=linkedPage||
            MultiDefinitionId(definition,"tableId") is {Length:>0} tableId&&tableId!=parent.Parent.Id||
            Value(definition,"table") is {Length:>0} tableName&&tableName!=parent.Parent.TableName||
            Text(parent.Target,"joinTable") is {Length:>0} joinTable&&joinTable!=parent.Parent.TableName)
            throw new InvalidOperationException("全局物理父键的表或页面声明冲突。");
        var declaredPageId=explicitPage.Length>0?explicitPage:linkedPage;
        if(cascadePageId is not null&&declaredPageId.Length>0&&declaredPageId!=cascadePageId)
            throw new InvalidOperationException("全局物理父键的声明页面与实际级联发布页冲突。");
        var pageId=cascadePageId??declaredPageId;
        var pages=catalog.ConfigPages.Where(page=>page.ConfigTableId==parent.Parent.Id&&
            (pageId.Length==0||page.Id==pageId)).Take(2).ToArray();
        if(pages.Length!=1)throw new InvalidOperationException("全局物理父键必须绑定唯一发布页。");
        if(!allowStoredUpper||GlobalCrossTableTarget.PublishedListPhysicalParent(catalog,parent.Parent,pages[0]) is null)
            RequireFixedGlobalParent(catalog,parent.Parent,pages[0],projectBoundLevel);
        return pages[0];
    }

    /// <summary>全局父只使用实际发布页；级联和联接条件随后由同一读取计划执行。</summary>
    private static void RequireFixedGlobalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool projectBoundLevel=false)
    {
        var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        var projectLayer=projectBoundLevel&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,table,page,allowListPage:true);
        if(PublishedSelfTreeConditionFields(catalog,table,page,columns).Count>0)
            GlobalCrossTableTarget.RequireSelfTreeConditionCandidate(catalog,table,page);
        else if(!projectLayer&&GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page).Count>0)
            GlobalCrossTableTarget.RequireJoinedSingleCandidate(catalog,table,page);
        else GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,table,page,projectBoundLevel:projectLayer);
    }

    private sealed partial class Builder
    {
        /// <summary>父 ID 预检从父行的物理外键还原上级，记录级入口可同时验证来源外键。</summary>
        internal bool UseStoredGlobalParent{get;init;}
        internal FixedConditionSqlPlan? CrossCandidateCondition{get;init;}
        internal IReadOnlySet<string> ControlConditionJoins{get;init;}=FrozenSet<string>.Empty;
        internal IReadOnlySet<string> StoredConditionCaches{get;init;}=FrozenSet<string>.Empty;
        internal PageMetadata? SelectedMultiPage{get;init;}
        internal bool AllowLiteralMultiScope{get;init;}
        internal bool MultiCandidateProjectScoped{get;set;}
        internal MultiTargetParentScope? MultiCandidateParent{get;set;}
        internal PageMetadata? MultiCandidatePage{get;init;}
        private string? selectedMultiParentSql;
        private bool selectedMultiParentText;
        private readonly Dictionary<string,string> additionalMultiParentSql=new(StringComparer.Ordinal);

        /// <summary>补全其它实际父字段的逻辑投影，并以同一规范父键同时限定所有层位。</summary>
        private string ApplyAdditionalMultiParents(MultiTargetParentScope parent,string canonical,
            IDictionary<string,string> expressions,IDictionary<string,string> types)
        {
            if(parent.AdditionalTargets.Count==0)return "";
            if(parent is {Global:true,Logical:true})
            {
                // 级联已校验可见路径；混合物理外键还必须与该路径共享同一发布父页。
                var page=SelectedMultiPage??MultiCandidatePage??throw new InvalidOperationException("缺少同父范围的实际发布页。");
                _=PublishedMultiGlobalParent(catalog,root.Id,page.Id);
            }
            var predicates=new List<string>();
            foreach(var scope in parent.AdditionalTargets)
            {
                var field=scope.Target.ColumnName;
                var value=scope.Logical
                    ?additionalMultiParentSql.GetValueOrDefault(field)??expressions[field]
                    :rootAlias+"."+Q(field);
                if(scope.Logical)
                {
                    expressions[field]=value;
                    types[field]=scope.Target.LogicalType;
                }
                else
                {
                    Use(root,scope.Target);
                    Touch(rootAlias,field);
                }
                predicates.Add(SameSingleParent(value,canonical));
            }
            return string.Concat(predicates.Select(predicate=>" AND "+predicate));
        }

        /// <summary>仅选中页的逻辑父级交由真实路径恢复。</summary>
        private bool IsSelectedLogicalParent(string field)=>SelectedMultiPage is not null&&
            MultiCandidateParent is {} parent&&(parent.Logical&&parent.Target.ColumnName==field||
                parent.AdditionalTargets.Any(scope=>scope.Logical&&scope.Target.ColumnName==field));
        internal (CascadeCacheOwner Owner,ColumnMetadata Column,IReadOnlyList<ColumnMetadata> Additional)? MultiParentOwner{get;init;}

        /// <summary>混合存储的实时数组从实际来源还原已验证的业务祖先，目标仍使用物理父列。</summary>
        private bool SharedStoredMultiBusinessParent { get; init; }
        private RedundantSharedParentPlan? StoredMultiBusinessPath { get; init; }

        /// <summary>父表沿用实际项目范围。逻辑父按已发布的业务键核对存在性，文本路径沿用完整可见性证明。</summary>
        private string MultiParentPredicate(MultiTargetParentScope parent,string target)
        {
            var globalTree=parent is {Global:true,SelfTreeBusinessParent:true};
            if((SelectedMultiPage??MultiCandidatePage) is {} page&&!parent.Logical&&
                (parent.SelfTreeBusinessParent||MultiParentOwner is not null&&(AllowsStoredExactCheckbox||AllowsExactMultiSelection))&&
                MultiTargetParentScope.PhysicalSelfTreeKey(catalog,root,parent.Target,parent.Parent,page) is {} treeKey)
            {
                // 候选、名称读取及重算沿完整发布路径，刷新计划同时登记叶和祖先依赖。
                var publishedGlobalDictionary=GlobalCrossTableTarget.Declared(root)&&MultiCandidateProjectScoped&&
                    parent.SelfTreeBusinessParent;
                var visible=SelfTreeLabelExpression(root,rootAlias,parent.Target,null,conditionOwner:MultiParentOwner?.Owner,
                    globalTreeJoin:publishedGlobalDictionary);
                var scope="("+visible+") IS NOT NULL";
                if(MultiParentOwner is not {} treeOwner)return scope;
                if(MultiTargetParentScope.PhysicalSelfTreeKey(catalog,treeOwner.Owner.Table,treeOwner.Column,parent.Parent)?.Id!=treeKey.Id)
                    throw new InvalidOperationException("多值名称的来源父字段与字典不使用同一个自树业务键。");
                if(globalTree)RequireSharedGlobalSelfTreeParent(parent,treeOwner.Column);
                cascadeCacheOwnerFields.Add(treeOwner.Column.ColumnName);
                return scope+" AND "+SameSingleParent(target,treeOwner.Owner.Alias+"."+Q(treeOwner.Column.ColumnName));
            }
            if(MultiParentOwner is {} role&&SelectedMultiPage is {} selected)
            {
                var sourceParent=new MultiSourceParent(role.Column,[]){AdditionalColumns=role.Additional};
                var path=StoredMultiBusinessPath??StoredBusinessCacheParent(role.Owner.Table,sourceParent,root,selected,parent,
                    allowInt32:parent.StoredCrossInt32Key is not null);
                if(path is not null)
                {
                    cascadeCacheOwnerFields.Add(role.Column.ColumnName);
                    return StoredBusinessCacheVisibility(role.Owner.Table,role.Owner.Alias,sourceParent,root,rootAlias,
                        path,cascadeCacheOwner??role.Owner);
                }
            }
            var predicate="("+target+") IS NOT NULL";
            // 精确文本候选已在同句核对真实业务键，不得回退到父表整数主键。
            if(MultiParentOwner is null&&MultiCandidatePage is {} candidate&&
                IsExactGlobalStoredBusinessParent(root,candidate,parent)&&
                candidateParents.Any(path=>path.ColumnId==parent.Target.Id&&path.Levels[^1].TextKey))
                return predicate;
            if (parent.StoredCrossInt32Key is not null && GlobalCrossTableTarget.Declared(root) && !SharedStoredMultiBusinessParent)
            {
                // 候选没有来源行逻辑路径时，使用按当前账号绑定的完整物理路径。
                if (candidateParents.Any(path => path.ColumnId == parent.Target.Id) && MultiParentOwner is null)
                    return predicate;
                throw new NotSupportedException("全局冗余候选缺少完整的 INT 祖先路径。");
            }
            // 投影已校验整条可见路径，业务键不能再用父表整数主键限制一次。
            var verifiedBusinessPath=SharedStoredMultiBusinessParent||parent.Logical&&parent.Target.LogicalType=="string"&&
                (selectedMultiParentText||HasTextParentPath(crossProjections.Where(item=>item.Key.StartsWith(rootAlias+":",StringComparison.Ordinal))
                    .Select(item=>item.Value),parent.Target.ColumnName));
            if(!parent.Logical&&!parent.Global){Use(root,parent.Target);Touch(rootAlias,parent.Target.ColumnName);}
            if(!parent.Global&&!verifiedBusinessPath)
            {
                var alias=aliasPrefix+"multi_parent";
                var parentKey=parent.StoredCrossInt32Key??parent.LogicalAlternateKey(catalog,root)??Column(parent.Parent,"id");
                Use(parent.Parent,parentKey);
                var key=alias+"."+Q(parentKey.ColumnName);
                var same=parent.Target.LogicalType=="string"?"BINARY CAST("+key+" AS CHAR)=BINARY ("+target+")":key+"="+target;
                predicate="EXISTS (SELECT 1 FROM "+Q(parent.Parent.TableName)+" "+alias+" WHERE "+same+" AND "+key+">0 AND "+Scope(parent.Parent,alias)+PublishedJoinLock+")";
            }
            else if(parent.Global&&!parent.Logical&&!verifiedBusinessPath)predicate=PhysicalGlobalParentPredicate(parent,target);
            if(MultiParentOwner is not {} binding)return predicate;
            var (owner,source,additional)=binding;
            cascadeCacheOwnerFields.Add(source.ColumnName);
            var fromOwner=owner.Alias+"."+Q(source.ColumnName);
            cascadeCacheOwnerFields.UnionWith(additional.Select(column=>column.ColumnName));
            // 批量名称读取使用真实行的全部父字段，高位整数仍按文本精确比较。
            return predicate+" AND "+SameSingleParent(target,fromOwner)+
                string.Concat(additional.Select(column=>" AND "+SameSingleParent(owner.Alias+"."+Q(column.ColumnName),fromOwner)));
        }

        /// <summary>节点键相同时仍须校验发布页和拓扑列，避免回填借用同表的另一棵树。</summary>
        private void RequireSharedGlobalSelfTreeParent(MultiTargetParentScope parent,ColumnMetadata source)
        {
            var sourceTree=SelfTreeLabel(catalog,source);
            foreach(var scope in parent.AdditionalTargets.Prepend(parent))
            {
                var targetTree=SelfTreeLabel(catalog,scope.Target);
                if(targetTree.Page.Id!=sourceTree.Page.Id||targetTree.Parent.Id!=sourceTree.Parent.Id)
                    throw new InvalidOperationException("多值名称的来源与字典必须共用同一全局自树父路径。");
            }
        }

        /// <summary>使用完整固定父页关联现有物理键；内层变化即使使父页失去可见性，也进入反向传播。</summary>
        private string PhysicalGlobalParentPredicate(MultiTargetParentScope parent,string target)
        {
            var targetPage=SelectedMultiPage??MultiCandidatePage??throw new InvalidOperationException("缺少目标父范围的实际发布页。");
            var (table,published)=PublishedMultiGlobalParent(catalog,root.Id,targetPage.Id);
            var alias=aliasPrefix+"global_parent";
            FixedConditionPlan? list=null;
            IReadOnlyDictionary<string,ColumnMetadata>? forms=null;
            string? exactField=null;
            MultiTargetParentScope? pageUpper=null;
            GlobalListUpperScope? upper=null;
            var exact=GlobalCrossTableTarget.DeclaresExactSingle(table,published);
            // 精确业务页与附件点查共用发布证明，来源表单只读当前行开放的物理字段。
            if(ExactProjectBusinessRows&&(parent.Target.ControlKind=="List"||exact)&&
                IsIndependentGlobalSingleParent(catalog,root,targetPage,parent,null,
                    allowRowProject:exact?GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,table,published):
                        IsPublishedProjectSingleParent(catalog,table,published)))
            {
                var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,root,parent.Target,table,targetPage);
                if(exact)
                {
                    // 生成入口在同一快照验证固定父 ID 的精确授权，关联只补已发布条件及当前业务行依赖。
                    pageUpper=RequireGlobalListParentPage(catalog,root,targetPage,parent,published,allowExactSingle:true).Parent;
                    exactField=ExactDataManageValues.Field(published.Extra["exactDataManageMatchField"].GetString());
                }
                else pageUpper=GlobalCrossTableTarget.PublishedListPhysicalParent(catalog,table,published);
                if(exact||control.Terms.Count>0||pageUpper is not null)
                {
                    if(!exact)RequireGlobalListParentPage(catalog,root,targetPage,parent,published);
                    var upperAlias=alias+"_upper";
                    upper=RecordGlobalListUpper(catalog,root,targetPage,parent.Target,parent.Parent,published,control,pageUpper,upperAlias,upperAlias+"_");
                    var local=WithoutListParentParameter(control,upper);
                    if(exact||local.Terms.Count>0)
                    {
                        list=local;
                        forms=RecordGlobalListForms(catalog,root,targetPage,local,requireForm:false);
                    }
                }
            }
            if(exact&&exactField is null)
                throw new NotSupportedException("精确父字典必须绑定已发布的精确业务页和独立父键。");
            var upperFields=upper?.Targets.Select(field=>field.Name).ToArray();
            var formValidity=new HashSet<string>(StringComparer.Ordinal);
            MySqlNonRedundantReadPlan plan;
            if(list is null)plan=CompileMultiParentPage(catalog,table,published,alias,alias+"_",cascadeCacheOwner,trackReverse,
                conditionFields:upperFields,useStoredGlobalParent:pageUpper is not null);
            else
            {
                var (read,condition)=CompileListScopedGlobalParent(catalog,table,published,list,forms,upperFields,
                    pageUpper,exactField,rootAlias:alias,aliasPrefix:alias+"_");
                plan=read.WithPublishedListCondition(condition,ConditionParameterPrefix("mt_parent_list_"+alias),
                    forms is {Count:>0}?ProjectForm:null);
            }
            TrackPhysicalGlobalParentPage(plan,published.Id);
            Use(root,parent.Target);Touch(rootAlias,parent.Target.ColumnName);
            var key=alias+".`id`";
            var same=parent.Target.LogicalType=="string"?"BINARY CAST("+key+" AS CHAR)=BINARY ("+target+")":key+"="+target;
            if(upper is not null)
            {
                // 从两个真实存储列比较规范父键，避免高位整数或带前导零的文本通过隐式数值转换。
                Use(root,Column(root,upper.SourceField));Touch(rootAlias,upper.SourceField);
                var source=rootAlias+"."+Q(upper.SourceField);
                same+=string.Concat(upper.Targets.Select(field=>" AND "+SameSingleParent(plan.Expression(field.Name),source)));
                // 父页已有物理上级时，内部读取已验证同一发布页。仅控件声明时补齐等价存在性校验。
                if(pageUpper is null)
                {
                    var scopedUpper=upper.Read.MySql;
                    var upperKey=scopedUpper.Expression("id");
                    TrackPhysicalGlobalParentPage(scopedUpper,upper.PageId);
                    same+=" AND "+Exists(scopedUpper,upperKey,SameSingleParent(upperKey,source));
                }
            }
            TrackGlobalParentDependencies(plan," FROM "+Q(root.TableName)+" "+rootAlias,same);
            return Exists(plan,key,same+string.Concat(formValidity.Select(predicate=>" AND "+predicate)));

            string Exists(MySqlNonRedundantReadPlan read,string id,string predicate)=>
                "EXISTS (SELECT 1"+read.From+" WHERE "+predicate+" AND "+id+">0"+
                (read.Scope.Length==0?"":" AND "+read.Scope)+PublishedJoinLock+")";

            string? ProjectForm(string variable,string type)=>forms?.GetValueOrDefault(variable) is {} field
                ?ProjectControlFormColumn(root,rootAlias,formValidity,field,type):null;
        }

        /// <summary>单值和多值共用全局父页编译，保留条件参数、物理字段及实际归属依赖。</summary>
        private void TrackPhysicalGlobalParentPage(MySqlNonRedundantReadPlan plan,string pageId)
        {
            scopedGlobalCrossTarget=true;
            plan.CopyParametersTo(crossConstants);
            cascadeLabelPages.Add(pageId);
            cascadeLabelPages.UnionWith(plan.CascadeLabelPages);
            cascadeCacheOwnerFields.UnionWith(plan.CascadeCacheOwnerFields);
            foreach(var reference in plan.PhysicalReferences)references.TryAdd((reference.Table,reference.Column.Name),reference);
        }

        /// <summary>保留父页内关联的反查路径，即使父页条件变化后当前行已不可见。</summary>
        private void TrackGlobalParentDependencies(MySqlNonRedundantReadPlan plan,string from,string same)
        {
            foreach(var reverse in plan.Reverse)
            {
                var probe="EXISTS (SELECT 1"+reverse.From+" WHERE "+same+" AND "+reverse.TargetPredicate+")";
                var fields=reverse.Outputs.Values.SelectMany(value=>value).ToHashSet(StringComparer.Ordinal);
                customReverse.Add(new(reverse.TargetTable,from,probe,"predicate",new Dictionary<string,IReadOnlySet<string>>(StringComparer.Ordinal){{output,fields}}){NodeKey=reverse.NodeKey});
            }
        }

        internal bool AllowsExactMultiSelection { get; init; }
        internal bool AllowsStoredExactCheckbox { get; init; }

        /// <summary>固定目标条件用于记录投影与维护。精确权限由发起选择的请求单独叠加。</summary>
        private bool UsesExactMultiSelection(PageMetadata page,string alias) =>
            (AllowsExactMultiSelection||AllowsStoredExactCheckbox)&&alias==rootAlias&&page.Id==SelectedMultiPage?.Id&&
            page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0;

        /// <summary>固定父页使用原发布证明，逻辑条件与根项目绑定共同进入同一查询。</summary>
        internal bool PublishedProjectDerivedParent{get;init;}

        /// <summary>全局多值读取和回填保留发布页明确声明的项目范围。</summary>
        private bool HasScopedMultiProject()
        {
            if(!GlobalCrossCandidate||SelectedMultiPage is not {} page)return false;
            if(PublishedProjectDerivedParent)return true;
            var syntax=FixedConditionPlan.Compile(page.WhereSql,columns[root.Id].Keys);
            // 复选的精确发布页也可以显式声明项目；是否带行项目列不改变全局字典的默认范围。
            var exact=AllowsStoredExactCheckbox?GlobalCrossTableTarget.DeclaresExactPage(root,page):
                AllowsExactMultiSelection&&GlobalCrossTableTarget.DeclaresExactMulti(root,page);
            if(MultiCandidateParent is null)
                return (exact||GlobalCrossTableTarget.PageJoinedConditionFields(catalog,root,page).Count>0)&&
                    GlobalMultipleRelationTarget.IsProjectPage(root,page,syntax,AllowsStoredExactCheckbox,allowExact:exact);
            // 精确字典的逻辑父已由真实级联层位证明，项目仍从字典自己的显式条件获取。
            return (MultiCandidateParent is {Logical:false}||exact&&HasExactCandidateProjectIdentity(catalog,root,page))&&
                (GlobalMultipleRelationTarget.IsProjectParentPage(root,page,syntax,AllowsStoredExactCheckbox,allowExact:exact)||
                    GlobalMultipleRelationTarget.IsStoredProjectParentPage(root,page,syntax,AllowsStoredExactCheckbox,
                        allowExact:exact));
        }

        /// <summary>目标页的条件与名称共用当前记录和联接，维护用途按来源行归属绑定。</summary>
        private string SelectedMultiScope(string scope)
        {
            var page=SelectedMultiPage!;
            if(page.ConfigTableId!=root.Id||page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId)
                throw new UnauthorizedAccessException("多值目标页不属于已发布项目。");
            // 项目从固定目录绑定。账号归属用于实时读取，缓存刷新继续使用实际来源行。
            if(IsNonRedundantProjectMultiPage(catalog,root,page,AllowsStoredExactCheckbox))
            {
                GlobalCrossTableTarget.RequireProjectMultiCandidate(catalog,root,page,AllowsStoredExactCheckbox);
                var projectScope=PublishedScope(root,rootAlias,page,aliasPrefix+"multi_project",allowAccount:true,explicitProject:true);
                return string.Join(" AND ",new[]{scope,projectScope}.Where(part=>part.Length>0));
            }
            var treeNames=PublishedSelfTreeConditionFields(catalog,root,page,columns[root.Id].Values.ToArray());
            var global=GlobalCrossTableTarget.Declared(root);
            // 物理文本父字典的命中校验由生成服务叠加，既有记录的投影和维护复用固定字典条件。
            var storedExact=root.IsRongyu==1&&page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0&&
                IsProjectFixedMultiPage(catalog,root,page,checkboxAccount:AllowsStoredExactCheckbox,allowStoredTextParent:true);
            var exact=!storedExact&&UsesExactMultiSelection(page,rootAlias);
            if(exact)_=RequireExactMultiSelection(catalog,root,page,storedCheckbox:AllowsStoredExactCheckbox);
            else if(global)
            {
                if(treeNames.Count>0||PublishedSelfTreeProjectScope)GlobalCrossTableTarget.RequireSelfTreeConditionCandidate(catalog,root,page,
                    allowMultiParent:MultiCandidateParent is not null,checkbox:AllowsStoredExactCheckbox);
                else if(PublishedProjectDerivedParent)GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,root,page,projectBoundLevel:true);
                else GlobalCrossTableTarget.RequireMultiCandidate(catalog,root,page,checkbox:AllowsStoredExactCheckbox);
            }
            var additional=MultiCandidateParent is {AdditionalTargets.Count:>0} compound
                ?compound.AdditionalTargets.Select(parent=>parent.Target.ColumnName).ToHashSet(StringComparer.Ordinal):null;
            if(additional is not null)cascadeLabelPages.Add(page.Id);
            var separateExactScope=exact||storedExact;
            var pageJoins=global?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,root,page):
                ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,root,page);
            var condition=CrossTableParentCondition.Compile(catalog,root,page,storage[root.Id],allowLogical:true,
                multiParent:MultiCandidateParent?.Target,selfTreeFields:treeNames,separateExactScope:separateExactScope,
                additionalParents:additional,joinedFields:pageJoins);
            if(!condition.Allowed)
                throw new NotSupportedException("多值目标页包含未接通的范围。");
            if(!condition.HasLogical)
            {
                if(!AllowLiteralMultiScope&&!MultiCandidateProjectScoped&&MultiCandidateParent is not {Logical:false}&&
                    additional?.Count is not >0&&condition.Plan is not {Variables.Count:>0})
                    throw new NotSupportedException("多值目标页缺少固定的级联或账号范围。");
                if(condition.Plan is not {} account)return scope;
                cascadeLabelPages.Add(page.Id);
                if(cascadeCacheOwner is {} owner)
                {
                    var predicate=PhysicalAccountCacheCondition(root,rootAlias,page,owner,MultiCandidateParent?.Target,
                        allowFixedOnly:AllowLiteralMultiScope||MultiCandidateProjectScoped||MultiCandidateParent is {Logical:false},
                        separateExactScope:separateExactScope,
                        additionalParents:additional,globalMultiProject:MultiCandidateProjectScoped,
                        allowStoredPageCaches:root.IsRongyu==1);
                    return scope.Length==0?predicate:scope+" AND "+predicate;
                }
                // 项目和父参数已由实际范围负责，账号条件只追加已证明的物理字段。
                var clause=account.RenderAccountProjection(new MySqlDatabaseProvider(),ConditionParameterPrefix(aliasPrefix+"multi_account"),field=>
                    rootAlias+"."+Q(Column(root,field).ColumnName));
                foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
                return scope.Length==0?clause.Sql:scope+" AND "+clause.Sql;
            }
            var plan=condition.Plan;
            var fields=RequireCrossCondition(root,page,plan,MultiCandidateParent?.Target,treeNames,additional,pageJoins);
            output=cascadeLabelField!;
            var level=new CrossLevel(root,Column(root,cascadeLabelField!),null,new(page.Id,plan),page,fields);
            // 项目等值已由根查询绑定，回填复核联接条件时继续从实际字典行读取该项目。
            var selected=NestedCrossCondition(level,rootAlias,multiParent:MultiCandidateParent?.Target,selfTreeFields:treeNames,
                additionalParents:additional,joinedFields:pageJoins,publishedProjectScope:MultiCandidateProjectScoped);
            return scope.Length==0?selected:scope+" AND "+selected;
        }
        internal bool GlobalCrossCandidate{get;init;}
        internal bool ExactProjectBusinessRows{get;init;}
        internal bool ExactProjectSelectionRows{get;set;}
        internal IReadOnlySet<string> ScopedRootControls{get;init;}=new HashSet<string>(StringComparer.Ordinal);

        /// <summary>固定候选页过滤实际可见的整条路径，查询及计数无法省略范围。</summary>
        private string FixedCrossCandidateScope(string scope,IReadOnlyDictionary<string,string> expressions)
        {
            var clause=CrossCandidateCondition?.RenderAccountProjection(new MySqlDatabaseProvider(),
                rootAlias=="b"?"mt_candidate":ConditionParameterPrefix("mt_"+aliasPrefix+"candidate"),
                field=>expressions[field]);
            if(clause is not null)
                foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
            var paths=ScopedRootControls.Select(source=>crossProjections[rootAlias+":"+source]);
            return string.Join(" AND ",new[]{scope,clause?.Sql??""}.Concat(ValidScopedPaths(paths))
                .Where(part=>part.Length>0));
        }
        // 外层普通页含全局递归候选时，内层实体仍使用发布项目绑定的真实行范围。
        private bool scopedGlobalCrossTarget;
        private readonly HashSet<string> activeCrossScopePages=new(StringComparer.Ordinal);
        private readonly Dictionary<string,MySqlCrossTableProjection> scopedCrossProjections=new(StringComparer.Ordinal);

        internal IReadOnlyDictionary<string,NonRedundantSingleTargetScope> ProjectSingleTargets { get; init; }=
            new Dictionary<string,NonRedundantSingleTargetScope>(StringComparer.Ordinal);

        private readonly Dictionary<string,IReadOnlyDictionary<string,NonRedundantSingleTargetScope>> projectAliasTargets=
            new(StringComparer.Ordinal);
        private readonly Dictionary<string,PageMetadata> singleDisplayNamePages=new(StringComparer.Ordinal);

        internal PageMetadata? MultiNamePathPage { get; init; }
        private readonly Dictionary<string,PageMetadata> multiNamePathAliases=new(StringComparer.Ordinal);

        private PageMetadata? MultiNameSourcePage(string alias)=>
            alias==rootAlias?MultiNamePathPage:multiNamePathAliases.GetValueOrDefault(alias);

        /// <summary>按实际来源别名继续读取下一段范围。多值内层沿实际名称页逐段证明。</summary>
        internal PageMetadata? ConditionSourcePage { get; init; }
        internal string? PublishedExactJoinField { get; init; }

        private NonRedundantSingleTargetScope? ProjectSingleBinding(string ownerAlias,ColumnMetadata relation,TableMetadata target)
        {
            var explicitBinding=ExplicitSingleBinding(ownerAlias,relation);
            // 只更换显示列时没有新的目标页范围，沿既有项目联接处理。
            if(explicitBinding is {ApplyPageCondition:false,DisplayNameColumnId:not null,NestedTargets.Count:0})
                return null;
            var crossPage=CrossNamePage(ownerAlias);
            // 根页和正在展开的跨表层都从实际候选页还原字典自身的可见条件。
            var conditionJoin=ControlConditionJoins.Contains(output)&&
                (ConditionSourcePage is not null||CrossNameSourcePage is not null)||
                crossPage is not null&&activeCrossScopePages.Contains(crossPage.Id);
            if(explicitBinding is not null||cascadeCacheOwner is not null||
                (MultiNameSourcePage(ownerAlias)??crossPage) is not {} sourcePage)
                return explicitBinding;
            var owner=tables[relation.ConfigTableId];
            // 附件权限只有发布目录，从实际来源页恢复已配置的项目内冗余字典范围。
            if((conditionJoin||PublishedExactJoinField==output)&&target.IsRongyu==1&&owner.IsRongyu==0&&!GlobalCrossTableTarget.Declared(target)&&
                relation.ControlKind is ("List" or "SelectPage"))
            {
                var local=ProjectScopedSingleRelationTarget.NestedPage(catalog,owner,sourcePage,relation,target,allowStoredTarget:true);
                if(local is null&&conditionJoin)throw new NotSupportedException("附件联接条件缺少实际冗余字典页。");
                if(local is not {Scoped:true} storedPage)return null;
                var localControl=ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,relation,target,sourcePage);
                var localCondition=FixedConditionPlan.Compile(storedPage.Page.WhereSql,columns[target.Id].Keys);
                var localParent=ProjectStoredListParent(owner,relation,target,storedPage.Page,localCondition,localControl,
                    allowStoredGlobalParent:false);
                var localSource=localParent?.SingleSource(catalog,owner,relation,sourcePage,allowLogicalListForm:true);
                return new(relation.Id,storedPage.Page.Id,localSource?.Column.Id){SourcePageId=sourcePage.Id};
            }
            if(crossPage is not null&&target.IsRongyu==1&&owner.IsRongyu==0&&GlobalCrossTableTarget.Declared(target))
            {
                var proof=GlobalSingleRelationTarget.Require(catalog,owner,relation,target,sourcePage);
                // 冗余字典的附加下拉条件仍按实际层位的来源行求值。
                if(proof.UsesListPageScope&&proof.CacheControl is {Terms.Count:>0} storedControl)
                {
                    var storedParent=proof.Parent??MultiTargetParentScope.Compile(catalog,target,storedControl);
                    var storedSource=storedParent?.SingleSource(catalog,owner,relation,sourcePage);
                    return new(relation.Id,proof.Page.Id,storedSource?.Column.Id)
                        {SourcePageId=sourcePage.Id,ControlSourcePageId=sourcePage.Id};
                }
            }
            if(multiLabel&&target.IsRongyu==1&&(crossPage is null||MultiNameSourcePage(ownerAlias) is not null)&&ProjectScopedSingleRelationTarget.NestedPage(
                catalog,owner,sourcePage,relation,target,allowStoredTarget:true) is {Scoped:true} stored)
                return new(relation.Id,stored.Page.Id){SourcePageId=sourcePage.Id};
            if(target.IsRongyu!=0||owner.IsRongyu!=0||
                GlobalCrossTableTarget.Declared(owner)&&!GlobalCrossTableTarget.Declared(target))
                return null;
            PageMetadata page;
            bool scoped;
            MultiTargetParentScope? parent;
            if(GlobalCrossTableTarget.Declared(target))
            {
                var proof=GlobalSingleRelationTarget.Require(catalog,owner,relation,target,sourcePage);
                page=proof.Page;
                // 多值名称的内层全局页即使只有物理常量，也须与缓存回填使用相同的可见性范围。
                scoped=proof.RequiresScopedPage||proof.CacheControl is {Terms.Count:>0}||
                    multiLabel&&!string.IsNullOrWhiteSpace(page.WhereSql);
                parent=proof.Parent;
            }
            else
            {
                if(ProjectScopedSingleRelationTarget.NestedPage(catalog,owner,sourcePage,relation,target) is not {} local)
                    return null;
                (page,scoped)=local;
                parent=scoped?MultiParent(catalog,page):null;
            }
            var control=scoped?ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,relation,target,sourcePage):null;
            parent??=control is null?null:MultiTargetParentScope.Compile(catalog,target,control);
            var source=parent?.SingleSource(catalog,owner,relation,sourcePage);
            return new(relation.Id,page.Id,source?.Column.Id)
            {
                ApplyPageCondition=scoped,
                SourcePageId=source is null?null:sourcePage.Id,
                ControlSourcePageId=control is {Terms.Count:>0}?sourcePage.Id:null
            };
        }

        /// <summary>单值名称使用生成计划中的实际来源页；同时存在的页级证明必须一致。</summary>
        private PageMetadata? SingleSourcePage(string alias,TableMetadata source,ColumnMetadata relation)
        {
            var actual=MultiNameSourcePage(alias)??(alias==rootAlias?candidatePage??SelectedMultiPage:null)??
                CrossNamePage(alias)??singleDisplayNamePages.GetValueOrDefault(alias);
            if(relation.ControlKind is not("List" or "SelectPage")||ExplicitSingleBinding(alias,relation) is not {} binding||
                (binding.SourcePageId??binding.ControlSourcePageId) is not {} pageId)return actual;
            if(actual is not null&&actual.Id!=pageId||binding.ControlSourcePageId is {} controlPage&&controlPage!=pageId)
                throw new InvalidOperationException("单值名称的读取范围必须来自同一实际来源页。");
            return catalog.ConfigPages.Single(page=>page.Id==pageId&&page.ConfigTableId==source.Id);
        }

        internal HashSet<string> ActiveSinglePages { get; init; } = new(StringComparer.Ordinal);
        internal bool LockPublishedJoinScopes{get;init;}
        private string PublishedJoinLock=>LockPublishedJoinScopes?NestedReadLockMarker:"";

        /// <summary>业务页的单值联接只显示其固定候选范围内的名称。目标条件在相关子查询内独立编译。</summary>
        private string ProjectSingleReadCondition(TableMetadata owner,string ownerAlias,ColumnMetadata relation,
            TableMetadata target,string alias,NonRedundantSingleTargetScope binding)
        {
            var global=GlobalCrossTableTarget.Declared(target);
            if(!global&&singleDisplayNamePages.ContainsKey(ownerAlias)&&
                (SingleSourcePage(ownerAlias,owner,relation) is not {} actual||
                    ProjectScopedSingleRelationTarget.NestedPage(catalog,owner,actual,relation,target,allowStoredTarget:true)?.Page.Id!=binding.PageId))
                throw new InvalidOperationException("简称联接必须使用内层关系的实际发布页。");
            if(target.IsRongyu==1&&binding.SourcePageId is {} storedSourceId&&
                (!global||binding.ControlSourcePageId==storedSourceId||!binding.ApplyPageCondition))
            {
                var storedSource=catalog.ConfigPages.Single(page=>page.Id==storedSourceId&&page.ConfigTableId==owner.Id);
                var storedProof=global?GlobalSingleRelationTarget.Require(catalog,owner,relation,target,storedSource):null;
                var stored=storedProof is {} publishedStored
                    ?publishedStored is {UsesListPageScope:true} or {UsesSelectionPageScope:true} or {Parent.SelfTreeBusinessParent:true} or
                        {Parent.StoredCrossInt32Key:not null}||IsExactGlobalStoredBusinessParent(target,publishedStored.Page,publishedStored.Parent)
                        ?publishedStored.Page:null
                    :ProjectScopedSingleRelationTarget.NestedPage(catalog,owner,storedSource,relation,target,allowStoredTarget:true)?.Page;
                if(stored is null||stored.Id!=binding.PageId)
                    throw new InvalidOperationException("名称联接必须使用冗余字典的实际目标页。");
                if(!binding.ApplyPageCondition)return "";
                cascadeLabelPages.Add(storedSource.Id);
                cascadeLabelPages.Add(stored.Id);
                var storedControl=ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,relation,target,storedSource);
                // 已发布的全局业务父范围在联接中已执行；这里只补控件条件，避免再编译同一个父页。
                return ProjectStoredListCondition(owner,ownerAlias,relation,target,alias,storedSource,stored,binding.SourceParentId,storedControl,
                    pageScopeApplied:storedProof is {FixedSelectionPage:true,PhysicalParent:not null});
            }
            // 名称路径按实际来源页重新证明内层全局冗余字典的物理条件。
            if(global&&target.IsRongyu==1&&binding is
                {SourcePageId:not null, SourceParentId:null, ControlSourcePageId:null, ApplyPageCondition:true, NestedTargets.Count:0})
            {
                var nameSource=catalog.ConfigPages.Single(page=>page.Id==binding.SourcePageId&&page.ConfigTableId==owner.Id);
                var stored=GlobalSingleRelationTarget.StoredMultiName(catalog,owner,nameSource,relation,target);
                if(stored is not {} fixedName||fixedName.Page.Id!=binding.PageId)
                    throw new InvalidOperationException("名称联接必须使用已发布的冗余字典页。");
                cascadeLabelPages.Add(nameSource.Id);
                cascadeLabelPages.Add(fixedName.Page.Id);
                return ProjectStoredListCondition(owner,ownerAlias,relation,target,alias,nameSource,fixedName.Page,
                    null,fixedName.Control);
            }
            // 仅专用树联接已登记的实际中间页允许在全局业务行中读取项目内字典。
            var projectTree=publishedTreeIntermediatePages.TryGetValue(alias,out var treePage)&&
                treePage.Id==binding.PageId&&treePage.ConfigTableId==target.Id;
            if(owner.IsRongyu!=0||target.IsRongyu!=0||!global&&GlobalCrossTableTarget.Declared(owner)&&!projectTree||
                relation.ControlKind is not("List" or "SelectPage")||!storage[owner.Id].IsPhysical(relation))
                throw new NotSupportedException("单值读取须使用非冗余表的实际物理外键。");
            var page=catalog.ConfigPages.Single(item=>item.Id==binding.PageId&&item.ConfigTableId==target.Id);
            var multiPage=MultiNameSourcePage(ownerAlias);
            if(global&&multiLabel&&binding.SourcePageId is {} nameSourceId)
            {
                multiPage??=catalog.ConfigPages.Single(item=>item.Id==nameSourceId&&item.ConfigTableId==owner.Id);
                if(multiPage.Id!=nameSourceId)
                    throw new InvalidOperationException("多值名称的全局目标范围与实际来源页不一致。");
            }
            var sourcePage=global?SingleSourcePage(ownerAlias,owner,relation)??multiPage:null;
            var proof=global?(sourcePage is null?GlobalSingleRelationTarget.Require(catalog,owner,relation,target):
                GlobalSingleRelationTarget.Require(catalog,owner,relation,target,sourcePage)):null;
            if(multiPage is not null)
            {
                multiNamePathAliases[alias]=page;
                cascadeLabelPages.Add(multiPage.Id);
                cascadeLabelPages.Add(page.Id);
            }
            if(proof is not null&&proof.Page.Id!=page.Id)
                throw new InvalidOperationException("全局单值读取与发布目标页不一致。");
            // 已证明的全局单值级联名称同样沿实际字典页取完整路径。
            var globalSingleLabel=global&&relation.ControlKind is ("List" or "SelectPage")&&
                CrossTableStorageColumns.IsLogicalPathField(target,columns[target.Id].Values,
                    binding.DisplayNameColumnId is {} labelId
                        ? columns[target.Id].Values.Single(column=>column.Id==labelId).ColumnName
                        : proof!.Name.ColumnName);
            if(globalSingleLabel||CrossNamePage(ownerAlias) is not null)crossNameSourcePages[alias]=page;
            if(binding.NestedTargets.Count>0)
            {
                projectAliasTargets.Add(alias,binding.NestedTargets.ToDictionary(item=>item.ColumnId,StringComparer.Ordinal));
                // 下拉和单选的名称均沿当前字典页向下取值，内层不能自行切换来源页。
                singleDisplayNamePages.Add(alias,page);
            }
            if(!binding.ApplyPageCondition)return "";
            if(global)scopedGlobalCrossTarget=true;

            var controlPage=binding.ControlSourcePageId is null?null:catalog.ConfigPages.Single(
                item=>item.Id==binding.ControlSourcePageId&&item.ConfigTableId==owner.Id);
            var control=controlPage is null?null:ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,relation,target,controlPage);
            var projectParent=global?null:ProjectScopedSingleRelationTarget.PageParent(catalog,target,page);
            var pageParent=global?proof!.Parent:projectParent??MultiParent(catalog,page);
            var parent=SingleParentWithControl(target,relation,page,pageParent,control);
            if((parent is null)!=(binding.SourceParentId is null)||
                !global&&parent is {Global:true,Logical:false}&&projectParent is null)
                throw new InvalidOperationException("项目内单值读取缺少已证明的父绑定。");
            var publishedSource=parent is not null&&binding.SourcePageId is {} pageId
                ?parent.SingleSource(catalog,owner,relation,catalog.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==owner.Id))
                :null;
            if(publishedSource is not null&&publishedSource.Column.Id!=binding.SourceParentId)
                throw new InvalidOperationException("项目内单值读取父键与实际来源页不一致。");
            if(parent is {Global:true,SelfTreeBusinessParent:false}&&publishedSource is {AdditionalColumns.Count:>0})
                RequireCompoundGlobalSourceParent(catalog,target.Id,page.Id,publishedSource);

            var prefix=ConditionParameterPrefix("mt_"+aliasPrefix+alias+"_page");
            // 已保存名称由来源页授权。实际目标页仍须通过全局精确页的发布证明和固定条件。
            var globalExact=global&&GlobalCrossTableTarget.DeclaresExactSingle(target,page);
            var projectBusinessRows=relation.ControlKind=="List"&&UsesProjectBoundExactBusinessRows(target,page);
            var plan=CompileCrossPageCandidate(catalog,target.Id,page.Id,["id"],[],rootAlias:prefix,aliasPrefix:prefix+"_",
                activeSelfTreeScopes:ActiveSelfTreeScopes,listFields:control?.Fields.ToArray(),projectSingle:true,
                projectSingleControlKind:relation.ControlKind,singleTargets:binding.NestedTargets,
                globalExactSingle:globalExact,projectBusinessRows:projectBusinessRows,
                lockPublishedJoinScopes:LockPublishedJoinScopes,activeSinglePages:ActiveSinglePages);
            plan.CopyParametersTo(crossConstants);
            foreach(var reference in plan.PhysicalReferences)
                references.TryAdd((reference.Table,reference.Column.Name),reference);
            var predicate=plan.Expression("id")+"="+alias+".`id`";
            if(plan.Scope.Length>0)predicate+=" AND "+plan.Scope;
            if(control is {Terms.Count:>0})
            {
                var extra=ProjectSingleControlCondition(owner,ownerAlias,target,control,plan,prefix);
                if(extra.Length>0)predicate+=" AND "+extra;
            }
            if(parent is {Logical:true})
            {
                // 目标由实际可见路径还原父级，来源则按同一父记录的持久键或已发布逻辑路径匹配。
                var sourceParent=publishedSource??parent.SingleSource(catalog,owner,relation);
                if(sourceParent.Column.Id!=binding.SourceParentId)
                    throw new InvalidOperationException("项目内单值读取父键与实际级联来源不一致。");
                var sourceValue=SingleSourceParentValue(owner,ownerAlias,sourceParent);
                predicate+=" AND "+SameSingleParent(plan.Expression(parent.Target.ColumnName),sourceValue);
            }
            else if(parent is not null&&publishedSource is ({LogicalPages.Count:>0} or {AdditionalColumns.Count:>0}))
            {
                var sourceValue=SingleSourceParentValue(owner,ownerAlias,publishedSource);
                predicate+=" AND "+SinglePhysicalParentCondition(owner,ownerAlias,prefix,parent,publishedSource.Column,
                    sourceParent:sourceValue,sourcePage:sourcePage);
            }
            else if(parent is not null)
            {
                var field=columns[owner.Id].Values.Single(item=>item.Id==binding.SourceParentId);
                var treeKey=publishedSource is null?null:MultiTargetParentScope.PhysicalSelfTreeKey(catalog,owner,field,parent.Parent);
                if(field.Id==relation.Id||treeKey is null&&(field.LogicalType is not("string" or "int64")||
                    !GlobalPhysicalRelationValue.IsScalar(storage[owner.Id],owner,field)||
                    (field.LinkConfigTableId.Length>0?field.LinkConfigTableId!=parent.Parent.Id:
                        field.ColumnName!=parent.Parent.TableName+"_id")))
                    throw new InvalidOperationException("项目内单值读取父键与目标发布页不一致。");
                predicate+=" AND "+SinglePhysicalParentCondition(owner,ownerAlias,prefix,parent,field,sourcePage:sourcePage);
            }
            // 目标页子计划只包含本页的范围，来自控件的物理父字段也必须与同一实际父键相等。
            if(parent is {Logical:false,AdditionalTargets.Count:>0}&&!global&&control is {Terms.Count:>0}&&
                (pageParent?.Target.Id!=parent.Target.Id||parent.AdditionalTargets.Any(item=>pageParent?.HasTarget(item.Target.Id)!=true)))
                foreach(var scope in parent.AdditionalTargets)
                    predicate+=" AND "+SameSingleParent(prefix+"."+Q(scope.Target.ColumnName),prefix+"."+Q(parent.Target.ColumnName));
            // 根记录锁不会传递给条件子查询，写入时目标页及其联接也须读取当前范围。
            return "EXISTS (SELECT 1"+plan.From+" WHERE "+predicate+PublishedJoinLock+")";
        }

        /// <summary>仅对显式项目等值的精确业务字典沿用项目内自树。</summary>
        private bool UsesProjectBoundExactBusinessRows(TableMetadata table,PageMetadata page)=>
            HasExactProjectBusinessIdentity(table,page,columns[table.Id].Values)&&
            GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,table,page);

        /// <summary>关联目标先按物理键联接。用固定候选子查询隔离跨表层，避免引用后声明的别名。</summary>
        private string PublishedSingleCrossCondition(TableMetadata table,string alias,PageMetadata page,string? sourceParent=null)
        {
            var prefix=ConditionParameterPrefix("mt_"+aliasPrefix+alias+"_single");
            var globalExact=GlobalCrossTableTarget.DeclaresExactSingle(table,page);
            // 名称回显的联接子查询与候选使用同一已发布项目，允许读取该项目的树叶。
            var plan=CompileCrossPageCandidate(catalog,table.Id,page.Id,["id"],[],rootAlias:prefix,aliasPrefix:prefix+"_",
                activeSelfTreeScopes:ActiveSelfTreeScopes,globalExactSingle:globalExact,
                projectBusinessRows:UsesProjectBoundExactBusinessRows(table,page),
                lockPublishedJoinScopes:LockPublishedJoinScopes,activeSinglePages:ActiveSinglePages);
            plan.CopyParametersTo(crossConstants);
            foreach(var reference in plan.PhysicalReferences)
                references.TryAdd((reference.Table,reference.Column.Name),reference);
            scopedGlobalCrossTarget=true;
            var parentScope=sourceParent is null?"":" AND "+SameSingleParent(
                plan.Expression(plan.RequiredMultiParent??throw new InvalidOperationException("固定单值目标缺少逻辑父表达式。")),sourceParent);
            return "EXISTS (SELECT 1"+plan.From+" WHERE "+plan.Expression("id")+"="+alias+".`id` AND "+plan.Scope+
                parentScope+PublishedJoinLock+")";
        }

        /// <summary>单值副本按来源行归属重算，逻辑条件沿目标页的实际级联路径读取。</summary>
        private string PublishedSingleCondition(TableMetadata table,string alias,PageMetadata page,CascadeCacheOwner? cacheOwner=null,
            ColumnMetadata? parentField=null,string? sourceParent=null,bool allowFixedOnly=false,
            IReadOnlyList<MultiTargetParentScope>? additionalScopes=null,bool storedPhysicalExact=false)
        {
            var members=columns[table.Id].Values.ToArray();
            var fields=PublishedSelfTreeConditionFields(catalog,table,page,members);
            var syntax=FixedConditionPlan.Compile(page.WhereSql,members.Select(member=>member.ColumnName));
            var additional=additionalScopes is {Count:>0}
                ?additionalScopes.Select(scope=>scope.Target.ColumnName).ToHashSet(StringComparer.Ordinal):null;
            // 读取和缓存都按同一个实际父页计算，全局父的各外键或逻辑层位不得各自选择发布页。
            if(additional is not null&&additionalScopes![0] is {Global:true,SelfTreeBusinessParent:false,StoredCrossInt32Key:null})
                _=PublishedMultiGlobalParent(catalog,table.Id,page.Id);
            // 原下拉可引用普通业务页。已选名称和缓存沿该页与候选一致的联接范围。
            var global=GlobalCrossTableTarget.Declared(table);
            var pageJoins=global?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page):
                IsSingleDictionaryPage(page)?ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page)
                    :ProjectScopedSingleRelationTarget.JoinedTextPageFields(catalog,table,page);
            // 实际同父字典页的名称副本是物理筛选列，递归回填仍登记该列的反查。
            var storedFilters=table.IsRongyu==1&&parentField is not null&&
                MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,table,page) is not null
                ?GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page):null;
            var condition=CascadeScopeCondition(table,storage[table.Id],members,syntax,parentField,fields,additional,
                storedFilters is {Count:>0}?storedFilters:pageJoins);
            var logical=RequireCrossCondition(table,page,condition,parentField,fields,additional,pageJoins);
            if(GlobalCrossTableTarget.Declared(table))scopedGlobalCrossTarget=true;
            // 已保存副本沿来源行归属重算。候选及写入使用当前身份的实际精确匹配值。
            var globalExact=GlobalCrossTableTarget.DeclaresExactSingle(table,page);
            if(globalExact)GlobalCrossTableTarget.RequireExactSingleCandidate(catalog,table,page);
            var storedExact=cacheOwner is not null&&(globalExact||PublishedSingleExactColumn(catalog,table,page,members) is not null||
                storedPhysicalExact);
            if(cacheOwner is {} row&&logical.Count==0&&pageJoins.Count==0)
            {
                // 项目范围由已发布目录绑定。账号和父记录仍使用正在回填的来源行。
                var projectScope=GlobalCrossTableTarget.IsProjectSinglePage(table,page,syntax,allowListPage:true)||
                    GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,table,page)||
                    parentField is not null&&GlobalCrossTableTarget.Declared(table)&&
                    (GlobalCrossTableTarget.IsSingleProjectParentPage(page,syntax)||
                        GlobalCrossTableTarget.IsProjectListParentPage(table,page,syntax));
                var visible=PhysicalAccountCacheCondition(table,alias,page,row,parentField,
                    allowFixedOnly:allowFixedOnly||!GlobalCrossTableTarget.Declared(table),separateExactScope:storedExact,
                    additionalParents:additional,globalMultiProject:projectScope,allowStoredPageCaches:storedFilters is {Count:>0});
                if(projectScope)
                    visible=string.Join(" AND ",new[]{Scope(table,alias),visible}.Where(part=>part.Length>0));
                if(additional is null)return visible;
                var canonical=alias+"."+Q(parentField!.ColumnName);
                foreach(var scope in additionalScopes!)
                {
                    Use(table,scope.Target);Touch(alias,scope.Target.ColumnName);
                    visible+=(visible.Length==0?"":" AND ")+SameSingleParent(alias+"."+Q(scope.Target.ColumnName),canonical);
                }
                return visible;
            }
            // 冗余单选的条件都是已验证的物理列。实际父范围由独立的父键谓词处理。
            if(table.IsRongyu==1&&parentField is not null&&logical.Count==0&&!trackReverse)
                return condition is null?"":CascadeLabelCondition(table,page,condition,alias,"mt_stored_single_"+alias);
            // 固定项目等值由同一作用域绑定，门店等其它归属仍从本条来源行取得。
            var publishedProjectScope=UsesProjectBoundExactBusinessRows(table,page)||
                HasExactCandidateProjectIdentity(catalog,table,page)||global&&pageJoins.Count>0&&
                (GlobalCrossTableTarget.IsProjectSinglePage(table,page,syntax,allowListPage:true)||
                    parentField is not null&&(GlobalCrossTableTarget.IsSingleProjectParentPage(page,syntax)||
                        GlobalCrossTableTarget.IsProjectListParentPage(table,page,syntax)));
            var predicate=NestedCrossCondition(new(table,Column(table,"id"),null,new(page.Id,condition),page,logical),
                alias,cacheOwner,parentField,fields,sourceParent,storedSingleExact:storedExact,
                additionalParents:additional,compareAdditionalParents:true,joinedFields:pageJoins,
                publishedProjectScope:publishedProjectScope);
            return publishedProjectScope?Scope(table,alias,includeDeleted:true)+" AND "+predicate:predicate;
        }

        private int physicalAccountCacheScopeCount;

        /// <summary>物理账号条件按来源行归属计算，并记录源字段和目标筛选列的反向依赖。</summary>
        private string PhysicalAccountCacheCondition(TableMetadata table,string alias,PageMetadata page,
            CascadeCacheOwner owner,ColumnMetadata? parentField=null,bool allowFixedOnly=false,bool separateExactScope=false,
            IReadOnlySet<string>? additionalParents=null,bool globalMultiProject=false,bool allowStoredPageCaches=false)
        {
            var ownership=AccountScopedCrossCache.Compile(catalog,owner.Table,table,page,owner.GlobalTreeSource,
                parentField,owner.GlobalSingleSource,allowFixedOnly,separateExactScope,additionalParents,globalMultiProject,allowStoredPageCaches);
            cascadeCacheOwnerFields.UnionWith(ownership.Ownership.Select(binding=>binding.Source.ColumnName));
            // 名称与条件可能重复访问同一关联别名，每次保留反查列并单独绑定本段常量。
            var parameterPrefix=ConditionParameterPrefix("mt_cross_cache_"+(multiLabel?aliasPrefix:"")+
                alias+"_"+physicalAccountCacheScopeCount++);
            return AccountCacheScope(ownership,table,alias,owner.Alias,render:true,owner.Table,parameterPrefix);
        }

        /// <summary>先按物理键联接以便失效后仍可反查，再按来源行归属计算可见名称。</summary>
        private (string Sql,string Type) ScopedSingleCacheValue(TableMetadata table,string owner,ColumnMetadata foreign,
            TableMetadata target,ColumnMetadata value,RelationCacheDefinition definition)
        {
            var cacheOwner=new CascadeCacheOwner(table,owner,GlobalSingleSource:GlobalCrossTableTarget.Declared(table));
            var source=Resolve(table,owner,foreign.ColumnName);
            var joined=JoinRegisteredSingleCache(table,owner,foreign,target,source,definition,cacheOwner);
            var label=Resolve(target,joined.Alias,value.ColumnName,joined.CacheOwner);
            return ("CASE WHEN "+joined.Visibility+" THEN "+label.Sql+" END",label.Type);
        }

        /// <summary>实际联接别名与关系角色共同决定页级绑定，不能从同表的其他角色借用。</summary>
        private NonRedundantSingleTargetScope? ExplicitSingleBinding(string owner,ColumnMetadata relation)=>
            (owner==rootAlias?ProjectSingleTargets:projectAliasTargets.GetValueOrDefault(owner))?.GetValueOrDefault(relation.Id);

        /// <summary>稳定的辅助字段名沿表级定义，显式名称只在能证明同一联接时采用页级绑定。</summary>
        private (ColumnMetadata Foreign,string Display)? InferredSingleDisplay(TableMetadata table,string name,string? owner=null,ColumnMetadata? declared=null)
        {
            if(declared is not null&&(owner is null||storage[table.Id].Kind(declared)!=MetadataFieldStorage.Join))
                return null;
            foreach(var foreign in columns[table.Id].Values.Where(MetadataStoragePolicy.IsRelationColumn))
            {
                if(!foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal))continue;
                var display=SelectionControlDetail.NormalizeNameField(Value(Definition(foreign),"nameField"));
                if(display.Length==0)display="name";
                if(display=="id"||!name.Equals(foreign.ColumnName[..^3]+"_"+display,StringComparison.OrdinalIgnoreCase))
                    continue;
                var binding=owner is null?null:ExplicitSingleBinding(owner,foreign);
                if(declared is not null&&binding?.DisplayNameColumnId is null)continue;
                if(binding is {DisplayNameColumnId:{} id})
                {
                    var target=Target(foreign);
                    // 同一来源名称键只能接替已发布关系的原类型。
                    if(!columns[target.Id].TryGetValue(display,out var baseline)||
                        declared is not null&&!MetadataStoragePolicy.IsSingleDisplayJoin(foreign,declared,display,baseline.LogicalType))
                        continue;
                    var column=columns[target.Id].Values.SingleOrDefault(item=>item.Id==id);
                    var scalar=column is not null&&MultiValueLabel.IsTyped(column.LogicalType);
                    var global=GlobalCrossTableTarget.Declared(table)||GlobalCrossTableTarget.Declared(target);
                    var page=catalog.ConfigPages.SingleOrDefault(page=>page.Id==binding.PageId&&page.ConfigTableId==target.Id);
                    if(foreign.ControlKind is not ("List" or "SelectPage")||
                        column is null||column.LogicalType!="string"&&!scalar||
                        Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(column.ColumnName)||
                        page is null)
                        throw new InvalidOperationException("页级关系名称必须是同一目标已发布的文本或标量列。");
                    if(global)
                    {
                        // 全局简称只能从冻结的实际来源页恢复，绑定标识本身不授予列可见性。
                        if(!GlobalCrossTableTarget.Declared(target)||
                            SingleSourcePage(owner!,table,foreign) is not {} sourcePage)
                            throw new InvalidOperationException("全局关系名称缺少实际发布的来源页。");
                        var proof=GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,table,foreign,target,sourcePage);
                        if(proof.Page.Id!=binding.PageId||proof.Name.Id!=column.Id)
                            throw new InvalidOperationException("全局关系名称与同一发布页的可读列不一致。");
                    }
                    // 名称覆盖涉及级联路径时，分别验证表级字典和本页字典。
                    else if(scalar||baseline.LogicalType!="string"||foreign.ControlKind=="List"&&
                        (CrossTableStorageColumns.IsLogicalPathField(target,columns[target.Id].Values,baseline.ColumnName)||
                            CrossTableStorageColumns.IsLogicalPathField(target,columns[target.Id].Values,column.ColumnName)))
                    {
                        if(SingleSourcePage(owner!,table,foreign) is not {} sourcePage||
                            !(foreign.ControlKind=="List"
                                ?ProjectScopedSingleRelationTarget.HasRealtimeListLabel(catalog,table,sourcePage,foreign,target,page,column)
                                :ProjectScopedSingleRelationTarget.HasRealtimeSelectionLabel(catalog,table,sourcePage,foreign,target,page,column)))
                            throw new InvalidOperationException("项目内关系名称与实际发布页的可读列不一致。");
                    }
                    else if(!storage[target.Id].IsPhysical(column)||target.IsRongyu==0&&
                        binding.SourcePageId is not null&&foreign.ControlKind=="SelectPage")
                    {
                        // 派生简称必须从实际单选控件重建；物理列 ID 不能替换已登记简称。
                        if(SingleSourcePage(owner!,table,foreign) is not {} sourcePage||
                            !ProjectScopedSingleRelationTarget.HasRealtimeSelectionText(catalog,table,sourcePage,foreign,target,page,column))
                            throw new InvalidOperationException("项目内单选简称与实际发布页的可读列不一致。");
                    }
                    display=column.ColumnName;
                }
                return(foreign,display);
            }
            return null;
        }

        /// <summary>全局派生标量使用该联接角色的实际来源页；无页面时沿用唯一发布范围。</summary>
        private bool PublishedGlobalValue(ColumnMetadata column)
        {
            var rootStorage=storage[root.Id];
            // 文件列只随已发布的来源业务记录投影，候选与维护仍禁止借关联读取附件。
            if(column is {ControlKind:"FileLibrary",LogicalType:"string",IsVirtualColumn:0}&&
                rootStorage.IsPhysical(column)&&!ExactDataManageValues.IsSensitiveField(column.ColumnName)&&
                (IsGlobalOwnedBusinessRead()||
                    ExactProjectBusinessRows&&MultiCandidatePage is { } businessPage&&
                        catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==businessPage.Id&&field.ConfigColumnId==column.Id)||
                    candidatePage is null&&SelectedMultiPage is null&&!GlobalCrossCandidate&&
                    !matching&&!trackReverse&&refreshFields is null&&catalog.ConfigPages.Any(page=>page.ConfigTableId==root.Id&&
                        catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==column.Id)&&
                        GlobalSingleRelationTarget.HasIndependentGlobalParentPage(catalog,root,page))))
                return true;
            if(rootStorage.Kind(column)!=MetadataFieldStorage.Join)
                return GlobalPhysicalRelationValue.IsPublishedScalar(catalog,rootStorage,root,column);
            if(IsGlobalBusinessJoinRead()&&(IsPublishedGlobalCrossJoin(column)||IsPublishedGlobalTreeJoin(catalog,root,column)))return true;
            var segment=Text(column,"columnFullName").Split('.',2)[0];
            var relation=columns[root.Id].GetValueOrDefault(segment+"_id")??columns[root.Id].GetValueOrDefault(segment);
            var sourcePage=relation is null?null:SingleSourcePage(rootAlias,root,relation);
            return GlobalPhysicalRelationValue.IsPublishedScalar(catalog,rootStorage,root,column,sourcePage);
        }

        /// <summary>普通业务联接不为候选、授权匹配或其它关系的名称终点增加可读字段。</summary>
        private bool IsGlobalBusinessJoinRead()=>!matching&&!multiLabel&&!GlobalCrossCandidate&&
            !ExactProjectSelectionRows&&candidatePage is null&&SelectedMultiPage is null&&
            CrossNameSourcePage is null&&MultiCandidatePage is null;

        /// <summary>全局自动名称使用原发布证明，缺失的任意字段、跨目录关系或凭据不能借显示名读取。</summary>
        private void RequireGlobalSingleDisplay(TableMetadata table,string field)
        {
            if(InferredSingleDisplay(table,field) is not {} inferred)
                throw new InvalidOperationException("缺少字段："+field);
            var target=Target(inferred.Foreign);
            if(IsGlobalBusinessJoinRead()&&IsProjectTreeIntermediateDisplay(catalog,table,inferred.Foreign,target,inferred.Display))return;
            var sourcePage=SingleSourcePage(rootAlias,table,inferred.Foreign);
            if(IsProjectBusinessListDisplay(table,rootAlias,inferred.Foreign,target,inferred.Display))return;
            var proof=sourcePage is null?GlobalSingleRelationTarget.Require(catalog,table,inferred.Foreign,target):
                GlobalSingleRelationTarget.Require(catalog,table,inferred.Foreign,target,sourcePage);
            if(proof.Name.ColumnName!=inferred.Display)
                throw new NotSupportedException("全局R0的自动名称必须使用已发布的单值显示字段。");
        }

        /// <summary>只在已冻结的根业务页使用项目字典，候选及其它角色不能借用该名称。</summary>
        private bool IsProjectBusinessListDisplay(TableMetadata table,string alias,ColumnMetadata foreign,TableMetadata target,string display)
        {
            if(alias!=rootAlias||!IsGlobalBusinessJoinRead()||ExplicitSingleBinding(alias,foreign) is not {} binding||
                SingleSourcePage(alias,table,foreign) is not {} sourcePage)return false;
            return ProjectScopedSingleRelationTarget.GlobalBusinessListDisplayPage(catalog,table,sourcePage,
                foreign,target,display)?.Id==binding.PageId;
        }

        /// <summary>原下拉支持普通业务页和单选页，复选页保留各自的发布约束。</summary>
        private static bool IsSingleDictionaryPage(PageMetadata page)=>
            page.Extra.GetValueOrDefault("type").ToString() is "" or "0" or "1";

        private readonly Dictionary<string,PageMetadata> singleCachePages=new(StringComparer.Ordinal);
        private readonly Dictionary<string,string?> globalSingleVisibility=new(StringComparer.Ordinal);

        /// <summary>同一物理外键的联接字段沿用已登记范围和来源行身份，未登记的项目范围仍由普通联接门禁拒绝。</summary>
        private (string Alias,string? Visibility,CascadeCacheOwner? CacheOwner) JoinSinglePath(
            TableMetadata table,string owner,ColumnMetadata foreign,TableMetadata target,CascadeCacheOwner? cacheOwner,
            bool globalTreeJoin=false,bool treeIntermediate=false)
        {
            var selfTree=IsSelfTreeControl(foreign);
            var source=selfTree
                ?(Sql:SelfTreeLabelExpression(table,owner,foreign,null,globalTreeJoin:globalTreeJoin,conditionOwner:cacheOwner??
                    (refreshFields is null?null:new CascadeCacheOwner(root,rootAlias,GlobalTreeSource:globalTreeJoin))),Type:foreign.LogicalType)
                :Resolve(table,owner,foreign.ColumnName,forJoin:true);
            if(treeIntermediate&&!GlobalCrossTableTarget.Declared(target))
                return JoinProjectTreeIntermediate(table,owner,foreign,target,source,cacheOwner);
            if(selfTree&&(globalTreeJoin||GlobalCrossTableTarget.Declared(target)))
            {
                // 叶键只有在实际字典的祖先链可见时才可用。末端联接必须使用同一项目范围，不能改按普通下拉解释。
                var proof=SelfTreeLabel(catalog,foreign);
                var alias=Join(owner,foreign,target,source.Sql,source.Type,validatedCrossGlobal:true,
                    ordinaryRelation:true,projectScopedCross:proof.GlobalProjectScope);
                return(alias,null,cacheOwner);
            }
            if(refreshFields is not null&&table.Id==root.Id&&owner==rootAlias&&
                refreshMultiples.FirstOrDefault(binding=>!binding.Multiple&&binding.ScopedSinglePageId is not null&&
                    binding.ForeignColumnId==foreign.Id&&binding.TargetTableId==target.Id&&binding.SourceTableId==table.Id) is {} registered)
            {
                var row=new CascadeCacheOwner(table,owner,GlobalSingleSource:GlobalCrossTableTarget.Declared(table));
                return JoinRegisteredSingleCache(table,owner,foreign,target,source,registered,row);
            }
            if(cacheOwner is not null&&owner==rootAlias&&(MultiNamePathPage??CrossNameSourcePage) is {} namePage)
                singleCachePages.TryAdd(owner,namePage);
            if((multiLabel||ControlConditionJoins.Contains(output))&&
                JoinGlobalStoredName(table,owner,foreign,target,source,cacheOwner) is {} globalStored)
                return(globalStored.Alias,globalStored.Visibility,cacheOwner);
            if(cacheOwner is not null&&GlobalCrossTableTarget.Declared(target)&&
                JoinNestedSingleCache(table,owner,foreign,target,source,cacheOwner) is {} globalNested)
                return(globalNested.Alias,globalNested.Visibility,cacheOwner);
            if(cacheOwner is not null&&singleCachePages.TryGetValue(owner,out var sourcePage)&&
                ProjectScopedSingleRelationTarget.NestedPage(catalog,table,sourcePage,foreign,target,
                    // 名称缓存条件引用物理字典时，也从实际发布页保留失效范围和反向依赖。
                    allowStoredTarget:multiLabel&&(CrossNamePage(owner) is null||MultiNameSourcePage(owner) is not null)||
                        target.IsRongyu==1&&IsSingleDictionaryPage(sourcePage)&&
                        (singleControlJoinAliases.Contains(owner)||
                            ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,sourcePage).Count>0||
                            // 同父名称沿整条已发布链保留物理字典条件，失效后仍能反查原副本。
                            trackReverse&&(cacheOwner.SingleTreeParent||
                                MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,table,sourcePage) is not null))) is {} projectNested)
            {
                if(projectNested.Scoped&&target.IsRongyu==1)
                {
                    // 允许追溯变为不可见的字典记录，条件只控制名称是否写回多值副本。
                    var storedAlias=Join(owner,foreign,target,source.Sql,source.Type,ordinaryRelation:true);
                    var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,table,foreign,target,sourcePage);
                    var visible=ProjectStoredListCondition(table,owner,foreign,target,storedAlias,sourcePage,projectNested.Page,
                        null,control,cacheOwner);
                    return(storedAlias,visible,cacheOwner);
                }
                if(projectNested.Scoped)
                {
                    var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,table,foreign,target,sourcePage);
                    var scoped=JoinSingleCacheWithControl(table,owner,foreign,target,source,projectNested.Page,cacheOwner,control,sourcePage);
                    return(scoped.Alias,scoped.Visibility,cacheOwner);
                }
                // 空条件仍须把中间页传给下一段，并保留实际外键的反查位置。
                var alias=Join(owner,foreign,target,source.Sql,source.Type,ordinaryRelation:true);
                singleCachePages[alias]=projectNested.Page;
                return(alias,null,cacheOwner);
            }
            var joined=Join(owner,foreign,target,source.Sql,source.Type,ordinaryRelation:true,
                publishedTreeIntermediate:treeIntermediate);
            if(refreshFields is null&&GlobalCrossTableTarget.Declared(target)&&ProjectSingleBinding(owner,foreign,target) is {} binding)
            {
                // 全局联接继续使用原发布范围。附加条件随当前别名的输出一起计算，零匹配显示为空。
                if(!globalSingleVisibility.TryGetValue(joined,out var visibility))
                {
                    var condition=ProjectSingleReadCondition(table,owner,foreign,target,joined,binding);
                    visibility=condition.Length==0?null:condition;
                    globalSingleVisibility.Add(joined,visibility);
                }
                return(joined,visibility,cacheOwner);
            }
            return(joined,null,cacheOwner);
        }

        /// <summary>沿实际项目内中间页取树字段，读取绑定账号，回填绑定持久的来源行归属。</summary>
        private (string Alias,string Visibility,CascadeCacheOwner? CacheOwner) JoinProjectTreeIntermediate(
            TableMetadata table,string owner,ColumnMetadata foreign,TableMetadata target,(string Sql,string Type) source,
            CascadeCacheOwner? cacheOwner)
        {
            var actual=SingleSourcePage(owner,table,foreign);
            var sourcePages=actual is null?catalog.ConfigPages.Where(page=>page.ConfigTableId==table.Id).ToArray():[actual];
            var globalSource=GlobalCrossTableTarget.Declared(table);
            var pages=sourcePages.Select(page=>ProjectScopedSingleRelationTarget.TreeIntermediatePage(catalog,table,page,foreign,target,
                    allowGlobalSource:globalSource))
                .DistinctBy(page=>page?.Id).ToArray();
            var binding=ExplicitSingleBinding(owner,foreign);
            if(pages.Length!=1||pages[0] is not {} targetPage||
                binding is not null&&binding.PageId!=targetPage.Id)
                throw new NotSupportedException("自树联接须绑定同一实际项目内中间页。");
            var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,table,foreign,target,actual);
            foreach(var sourcePage in sourcePages)cascadeLabelPages.Add(sourcePage.Id);
            if(target.IsRongyu==0&&cacheOwner is not null)
            {
                var scoped=JoinSingleCacheWithControl(table,owner,foreign,target,source,targetPage,cacheOwner,control,actual);
                publishedTreeIntermediatePages[scoped.Alias]=targetPage;
                return(scoped.Alias,BindSourceProject(scoped.Visibility),cacheOwner);
            }

            MultiTargetParentScope? parent;
            if(target.IsRongyu==1)
            {
                var pageCondition=FixedConditionPlan.Compile(targetPage.WhereSql,columns[target.Id].Keys);
                parent=ProjectStoredListParent(table,foreign,target,targetPage,pageCondition,control);
            }
            else
            {
                var pageParent=ProjectScopedSingleRelationTarget.PageParent(catalog,target,targetPage)??MultiParent(catalog,targetPage);
                parent=SingleParentWithControl(target,foreign,targetPage,pageParent,control);
            }
            var parentSource=parent is null?null:actual is null?parent.SingleSource(catalog,table,foreign):
                parent.SingleSource(catalog,table,foreign,actual,allowLogicalListForm:true);
            var alias=Join(owner,foreign,target,source.Sql,source.Type,validatedCrossGlobal:true,scopedCacheLink:true);
            publishedTreeIntermediatePages[alias]=targetPage;
            var visible=target.IsRongyu==1?ProjectStoredListCondition(table,owner,foreign,target,alias,sourcePages[0],targetPage,
                parentSource?.Column.Id,control,cacheOwner):
                ProjectSingleReadCondition(table,owner,foreign,target,alias,new(foreign.Id,targetPage.Id,parentSource?.Column.Id)
                {
                    SourcePageId=sourcePages[0].Id,ControlSourcePageId=sourcePages[0].Id,
                    NestedTargets=binding?.NestedTargets??[]
                });
            return(alias,BindSourceProject(alias+".`id` IS NOT NULL"+(visible.Length==0?"":" AND ("+visible+")")),cacheOwner);

            // 业务根表为全局时，实际来源行也必须属于当前发布项目；中间表的范围不能替代此校验。
            string BindSourceProject(string visibility)=>globalSource?Scope(table,owner)+" AND "+visibility:visibility;
        }

        /// <summary>全局字典先保留物理关系，固定条件再决定多值名称的可见性及维护依赖。</summary>
        private (string Alias,string Visibility)? JoinGlobalStoredName(TableMetadata table,string owner,ColumnMetadata foreign,
            TableMetadata target,(string Sql,string Type) source,CascadeCacheOwner? cacheOwner)
        {
            if(target.IsRongyu!=1||!GlobalCrossTableTarget.Declared(target))return null;
            var binding=ExplicitSingleBinding(owner,foreign);
            var sourcePage=singleCachePages.GetValueOrDefault(owner)??MultiNameSourcePage(owner);
            if(binding?.SourcePageId is {} sourcePageId)
            {
                sourcePage??=catalog.ConfigPages.Single(page=>page.Id==sourcePageId&&page.ConfigTableId==table.Id);
                if(sourcePage.Id!=sourcePageId)
                    throw new InvalidOperationException("全局字典的固定范围与实际来源页不一致。");
            }
            if(sourcePage is null)return null;
            var fixedScope=GlobalSingleRelationTarget.StoredMultiName(catalog,table,sourcePage,foreign,target);
            if(binding?.SourcePageId is not null&&fixedScope?.Page.Id!=binding.PageId)
                throw new InvalidOperationException("全局字典的固定范围与实际目标页不一致。");
            if(fixedScope is not {} published)return null;
            cascadeLabelPages.Add(sourcePage.Id);
            cascadeLabelPages.Add(published.Page.Id);
            var alias=Join(owner,foreign,target,source.Sql,source.Type,ordinaryRelation:true,validatedCrossGlobal:true,
                scopedCacheLink:cacheOwner is not null);
            var visibility=ProjectStoredListCondition(table,owner,foreign,target,alias,sourcePage,published.Page,
                null,published.Control,cacheOwner);
            return(alias,visibility);
        }

        /// <summary>名称副本和同外键的其他联接字段共用实际发布页，逐项保留各自的反向依赖。</summary>
        private (string Alias,string Visibility,CascadeCacheOwner CacheOwner) JoinRegisteredSingleCache(
            TableMetadata table,string owner,ColumnMetadata foreign,TableMetadata target,(string Sql,string Type) source,
            RelationCacheDefinition definition,CascadeCacheOwner cacheOwner)
        {
            var proof=DerivedCrossTableCaches.ScopedSingleTarget(catalog,table,foreign,target);
            if(proof.Page.Id!=definition.ScopedSinglePageId||proof.Name.Id!=definition.ValueColumnId)
                throw new InvalidOperationException("单值名称缓存的目标范围与发布证明不一致。");
            // 中间页即使没有自树父条件，也仍属于此处验证过的同父名称路径。
            var treeParent=IsSingleDictionaryPage(proof.Page)
                ?(GlobalCrossTableTarget.DeclaresExactSingle(target,proof.Page)
                    ?GlobalCrossTableTarget.ExactSingleParent(catalog,target,proof.Page)
                    :MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,target,proof.Page))??
                    MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,target,proof.Page):null;
            if(treeParent is not {SelfTreeBusinessParent:true})treeParent=null;
            if(treeParent is not null)cacheOwner=cacheOwner with{SingleTreeParent=true};
            if(proof.Control is {} control&&(!GlobalCrossTableTarget.Declared(target)||control.Terms.Count>0))
            {
                var controlled=JoinSingleCacheWithControl(table,owner,foreign,target,source,proof.Page,cacheOwner,control);
                return(controlled.Alias,controlled.Visibility,cacheOwner);
            }
            var parent=treeParent??ProjectScopedSingleRelationTarget.PageParent(catalog,target,proof.Page)??MultiParent(catalog,proof.Page);
            var binding=parent?.SingleSource(catalog,table,foreign);
            var scoped=JoinScopedSingleCache(table,owner,foreign,target,source,proof.Page,cacheOwner,parent,binding);
            return(scoped.Alias,scoped.Visibility,cacheOwner);
        }

        /// <summary>先保留真实外键反查，再按最终缓存来源行核对内层账号、父键和级联范围。</summary>
        private (string Alias,string? Visibility)? JoinNestedSingleCache(TableMetadata table,string owner,ColumnMetadata foreign,
            TableMetadata target,(string Sql,string Type) source,CascadeCacheOwner cacheOwner)
        {
            var sourcePage=singleCachePages.GetValueOrDefault(owner);
            var proof=table.IsRongyu==1?GlobalSingleRelationTarget.RequireCached(catalog,table,foreign,target)
                :sourcePage is null?GlobalSingleRelationTarget.Require(catalog,table,foreign,target)
                    :GlobalSingleRelationTarget.Require(catalog,table,foreign,target,sourcePage);
            var control=table.IsRongyu==1&&target.IsRongyu==0&&sourcePage is not null
                ?ProjectScopedSingleRelationTarget.ControlScope(catalog,table,foreign,target,sourcePage):proof.CacheControl;
            if(control is {Terms.Count:>0})
                return JoinSingleCacheWithControl(table,owner,foreign,target,source,proof.Page,cacheOwner,control,sourcePage);
            if(proof.RequiresScopedPage||sourcePage is not null)
                return JoinScopedSingleCache(table,owner,foreign,target,source,proof.Page,cacheOwner,proof.Parent,proof.SourceParent);
            return null;
        }

        /// <summary>先登记物理关联用于反查，命名和其他投影的可见性随后按已发布范围计算。</summary>
        private (string Alias,string Visibility) JoinScopedSingleCache(TableMetadata table,string owner,ColumnMetadata foreign,
            TableMetadata target,(string Sql,string Type) source,PageMetadata page,CascadeCacheOwner cacheOwner,
            MultiTargetParentScope? parent,MultiSourceParent? binding,FixedConditionPlan? control=null)
        {
            if(parent is {Global:true,SelfTreeBusinessParent:false}&&binding is {AdditionalColumns.Count:>0})
                RequireCompoundGlobalSourceParent(catalog,target.Id,page.Id,binding);
            // 同一缓存供所有已发布来源页使用，每个入口都要能证明物理父键与目标逻辑父键等价。
            var sharedTextParent=false;
            if(table.IsRongyu==1&&target.IsRongyu==0&&parent is {Logical:true}&&binding is not null&&
                (!parent.Global||binding.AdditionalColumns.Count>0&&parent.Target.LogicalType=="string")&&
                !GlobalCrossTableTarget.Declared(table)&&(!GlobalCrossTableTarget.Declared(target)||
                    !parent.Global&&parent.LogicalAlternateKey(catalog,target) is {LogicalType:"int32" or "string"}&&
                    GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,page)))
            {
                if(!parent.Global&&parent.LogicalAlternateKey(catalog,target) is {LogicalType:"int32"})
                {
                    if(!UsesSharedSparseBusinessParent(target,page,parent,table,binding,int32Key:true))
                        throw new InvalidOperationException("单值名称缓存缺少共同发布的 INT 业务父路径。");
                }
                else
                {
                    sharedTextParent=UsesSharedSparseBusinessParent(target,page,parent,table,binding);
                    if(!sharedTextParent&&GlobalCrossTableTarget.Declared(target))
                        throw new InvalidOperationException("单值名称缓存缺少共同发布的文本业务父路径。");
                }
            }
            var sourceParent=binding is not null&&(parent?.Logical==true||binding.LogicalPages.Count>0||binding.AdditionalColumns.Count>0)
                ?SingleSourceParentValue(table,owner,binding,cacheOwner):null;
            // 反查需要从最终写回的根表出发，保存中间记录及逻辑父表达式引用的祖先别名。
            var sourceFrom=owner==rootAlias&&sourceParent is null?null:" FROM "+Q(root.TableName)+" "+rootAlias+string.Concat(joins);
            var globalStoredBusiness=IsExactGlobalStoredBusinessParent(target,page,parent);
            // 物理字典的账号范围会跳过项目项；名称联接须在写入副本前核对真实字典行项目。
            var alias=Join(owner,foreign,target,source.Sql,source.Type,validatedCrossGlobal:true,scopedCacheLink:true,
                projectScopedCross:globalStoredBusiness);
            singleCachePages[alias]=page;
            if(GlobalCrossTableTarget.Declared(target))publishedTreeIntermediatePages[alias]=page;
            var physicalExact=globalStoredBusiness||ProjectScopedSingleRelationTarget.HasPhysicalSingleExact(catalog,target,page,foreign.ControlKind);
            var storedPath=parent is {Logical:false}
                ?StoredBusinessCacheParent(table,binding!,target,page,parent,allowInt32:true,allowGlobalSingleSource:globalStoredBusiness)
                :null;
            // 共用冗余业务父路径已独立验证，页面固定条件与全部父列分别约束可见性。
            var visible=storedPath is not null
                ?PhysicalAccountCacheCondition(target,alias,page,cacheOwner,parent!.Target,allowFixedOnly:true,
                    separateExactScope:physicalExact,globalMultiProject:globalStoredBusiness,allowStoredPageCaches:true,
                    additionalParents:parent.AdditionalTargets.Count==0?null:
                        parent.AdditionalTargets.Select(scope=>scope.Target.ColumnName).ToHashSet(StringComparer.Ordinal))
                :PublishedSingleCondition(target,alias,page,cacheOwner,parent?.Target,parent?.Logical==true?sourceParent:null,
                    allowFixedOnly:true,additionalScopes:parent?.AdditionalTargets,storedPhysicalExact:physicalExact);
            if(parent is {Logical:false})
            {
                sharedTextParent=storedPath?.Levels[^1].TextKey==true;
                visible+=(visible.Length==0?"":" AND ")+(storedPath is null?
                    SinglePhysicalParentCondition(table,owner,alias,parent,binding!.Column,cacheOwner,sourceParent,sourceFrom,
                        cacheSourcePages:binding.SourcePages,
                        projectBoundUpper:control?.Terms.Any(UsesListParentParameter)==true):
                    StoredBusinessCacheVisibility(table,owner,binding!,target,alias,storedPath,cacheOwner,parent.AdditionalTargets));
            }
            if(control is {Terms.Count:>0})
            {
                // 控件谓词留在可见性中以保留失效反查，直接目标路径不能简化该计划。
                scalarCacheTarget=null;
                var extra=SingleControlCacheCondition(table,owner,target,alias,page,control,cacheOwner,
                    physicalExact||GlobalCrossTableTarget.DeclaresExactSingle(target,page),
                    listControl:foreign.ControlKind=="List",sharedTextParent:sharedTextParent&&foreign.ControlKind=="List");
                if(extra.Length>0)visible+=(visible.Length==0?"":" AND ")+extra;
            }
            return (alias,alias+".`id` IS NOT NULL"+(visible.Length==0?"":" AND ("+visible+")"));
        }

        /// <summary>来源父键来自发布页的可见级联或持久字段，保持高位 ID 和字符串精度。</summary>
        private string SingleSourceParentValue(TableMetadata source,string owner,MultiSourceParent parent,CascadeCacheOwner? cacheOwner=null)
        {
            if(parent.LogicalPages.Count>0)return LogicalRelationSourceParent(source,owner,parent,cacheOwner);
            string Key(ColumnMetadata column)
            {
                Use(source,column);
                Touch(owner,column.ColumnName);
                if(trackReverse)cascadeCacheOwnerFields.Add(column.ColumnName);
                return owner+"."+Q(column.ColumnName);
            }
            var value=Key(parent.Column);
            if(parent.AdditionalColumns.Count==0)return value;
            var conditions=parent.AdditionalColumns.Select(column=>SameSingleParent(Key(column),value));
            return "CASE WHEN "+string.Join(" AND ",conditions)+" THEN "+value+" END";
        }

        private static string SameSingleParent(string target,string source)=>
            "BINARY CAST("+target+" AS CHAR)=BINARY CAST("+source+" AS CHAR)";

        /// <summary>缓存要求来源和字典的全部已发布物理父列使用同一业务祖先。</summary>
        private RedundantSharedParentPlan? StoredBusinessCacheParent(TableMetadata source,MultiSourceParent binding,
            TableMetadata target,PageMetadata page,MultiTargetParentScope parent,bool allowInt32=false,bool allowGlobalSingleSource=false)
        {
            // 精确且按项目发布的全局字典可用物理跨表父键，完整层位仍由下方重新证明。
            var globalDictionary=GlobalCrossTableTarget.HasExactStoredTextParent(catalog,target,page)||
                allowInt32&&parent.StoredCrossInt32Key is not null&&GlobalCrossTableTarget.HasExactPageProjectScope(catalog,target,page);
            if(source.IsRongyu!=1||target.IsRongyu!=1||parent.Logical||parent.Global||
                GlobalCrossTableTarget.Declared(target)&&!globalDictionary)return null;
            if(GlobalCrossTableTarget.Declared(source))
            {
                if(!allowGlobalSingleSource)return null;
                if(!GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,source))
                    throw new InvalidOperationException("全局单值名称副本要求每个来源页限定实际项目。");
            }
            var sourceFields=binding.AdditionalColumns.Prepend(binding.Column).ToArray();
            var targetFields=parent.AdditionalTargets.Select(scope=>scope.Target).Prepend(parent.Target).ToArray();
            var int32Key=allowInt32&&(parent.StoredCrossInt32Key is not null||
                sourceFields.Any(field=>CrossTableStorageColumns.DeclaresStoredInt32Key(catalog,source,field)));
            if(!int32Key&&!CrossTableStorageColumns.DeclaresStoredTextKey(catalog,source,binding.Column)&&
                !CrossTableStorageColumns.DeclaresStoredTextKey(catalog,target,parent.Target))return null;
            var targetPlans=RedundantSharedParents.Compile(catalog,target.Id,page.Id);
            var path=targetPlans.GetValueOrDefault(parent.Target.Id);
            var sourcePages=catalog.ConfigPages.Where(candidate=>candidate.ConfigTableId==source.Id).ToArray();
            var identity=path is null?null:RedundantSharedParents.Identity(path);
            bool Matches(IReadOnlyDictionary<string,RedundantSharedParentPlan> plans,ColumnMetadata field)=>
                plans.TryGetValue(field.Id,out var plan)&&(int32Key?plan.Levels[^1].Int32Key:plan.Levels[^1].TextKey)&&
                RedundantSharedParents.Identity(plan)==identity;
            if(sourcePages.Length==0||!int32Key&&(sourceFields.Length>1||targetFields.Length>1)||
                !targetFields.All(field=>Matches(targetPlans,field))||
                sourcePages.Any(candidate=>
                {
                    var plans=RedundantSharedParents.Compile(catalog,source.Id,candidate.Id);
                    return !sourceFields.All(field=>Matches(plans,field));
                }))
                throw new InvalidOperationException(int32Key?"冗余来源与目标必须使用相同发布 INT 父路径。":
                    "冗余来源与目标必须使用相同发布文本父路径。");
            return path;
        }

        /// <summary>名称可见性比较实际持久父键，祖先联接登记当前及历史业务键用于反查。</summary>
        private string StoredBusinessCacheVisibility(TableMetadata source,string owner,MultiSourceParent binding,
            TableMetadata target,string targetAlias,RedundantSharedParentPlan path,CascadeCacheOwner cacheOwner,
            IReadOnlyList<MultiTargetParentScope>? additionalTargets=null)
        {
            var sourceValue=SingleSourceParentValue(source,owner,binding,cacheOwner);
            var targetColumn=Column(target,path.ColumnName);
            Use(target,targetColumn);
            Touch(targetAlias,path.ColumnName);
            var value=targetAlias+"."+Q(path.ColumnName);
            var predicates=new List<string>{SameSingleParent(value,sourceValue)};
            foreach(var scope in additionalTargets??[])
            {
                Use(target,scope.Target);
                Touch(targetAlias,scope.Target.ColumnName);
                predicates.Add(SameSingleParent(targetAlias+"."+Q(scope.Target.ColumnName),sourceValue));
            }
            var int32Path=path.Levels[^1].Int32Key;
            var valueType=int32Path?targetColumn.LogicalType:"string";
            // 反查前缀只联接下级实体，父已删除或业务键变更时仍可定位原消费者。
            for(var index=path.Levels.Count-1;index>=0;index--)
            {
                var level=path.Levels[index];
                var table=tables[level.TableId];
                var key=Column(table,level.KeyColumn);
                var role=targetAlias+":stored-cache:"+path.ColumnId+":"+index;
                var added=!aliases.TryGetValue(role,out var found);
                var alias=added?aliasPrefix+"stored_cache_"+aliases.Count:found!;
                if(added)
                {
                    aliases.Add(role,alias);
                    if(trackReverse)RegisterReverse(alias,table," FROM "+Q(root.TableName)+" "+rootAlias+string.Concat(joins),
                        value,valueType,level.AlternateKey is null?null:key);
                }
                Use(table,key);Touch(alias,key.ColumnName);
                Use(table,Column(table,"id"));Touch(alias,"id");
                var keySql=alias+"."+Q(key.ColumnName);
                var project=Scope(table,alias,projectScoped:level.ProjectType is not null);
                if(added)
                {
                    var keyScope=level.TextKey?TextCascadeTreeSql.HasTextKey(keySql):keySql+">0";
                    var join=" LEFT JOIN "+Q(table.TableName)+" "+alias+" ON "+SameSingleParent(keySql,value)+
                        " AND "+keyScope+(project.Length==0?"":" AND "+project);
                    joins.Add(join);
                    if(refreshFields is not null)maintenanceJoins.Add((alias,join));
                }
                var page=catalog.ConfigPages.Single(candidate=>candidate.Id==level.PageId&&candidate.ConfigTableId==table.Id);
                var scope=PublishedSingleCondition(table,alias,page,cacheOwner,allowFixedOnly:true);
                predicates.Add(alias+".`id` IS NOT NULL"+(scope.Length==0?"":" AND ("+scope+")"));
                if(level.Parent is {} parentColumn)
                {
                    var field=Column(table,parentColumn);
                    Use(table,field);Touch(alias,parentColumn);
                    value=alias+"."+Q(parentColumn);
                    if(int32Path)valueType=field.LogicalType;
                }
            }
            return string.Join(" AND ",predicates);
        }

        private int singlePhysicalParentScopeCount;

        /// <summary>项目内和全局父均要求来源和目标实际父键相同；全局父再执行唯一发布页范围。</summary>
        private string SinglePhysicalParentCondition(TableMetadata source,string owner,string targetAlias,
            MultiTargetParentScope parent,ColumnMetadata binding,CascadeCacheOwner? cacheOwner=null,string? sourceParent=null,
            string? sourceFrom=null,PageMetadata? sourcePage=null,IReadOnlyList<PageMetadata>? cacheSourcePages=null,
            bool projectBoundUpper=false)
        {
            // 同一联接可能分别参与显示和筛选，每条父范围须有独立的 SQL 参数名。
            var parentAlias=aliasPrefix+"single_parent_"+targetAlias+"_"+singlePhysicalParentScopeCount++;
            var sourceKey=sourceParent??owner+"."+Q(binding.ColumnName);
            var targetKey=targetAlias+"."+Q(parent.Target.ColumnName);
            var primary=parentAlias+".`id`";
            if(sourceParent is null)
            {
                Use(source,binding);
                Touch(owner,binding.ColumnName);
            }
            var target=tables[parent.Target.ConfigTableId];
            Use(target,parent.Target);
            Touch(targetAlias,parent.Target.ColumnName);
            if((!parent.Global||parent.SelfTreeBusinessParent)&&
                MultiTargetParentScope.PhysicalSelfTreeKey(catalog,target,parent.Target,parent.Parent) is {} key)
            {
                if(MultiTargetParentScope.PhysicalSelfTreeKey(catalog,source,binding,parent.Parent)?.Id!=key.Id)
                    throw new InvalidOperationException("单值名称的来源与目标必须共用已发布的自树业务键。");
                if(parent.Global)
                {
                    // 从生成目录重建回填计划时，校验两端的发布页及拓扑列都对应同一棵树。
                    var sourceTree=SelfTreeLabel(catalog,binding);
                    foreach(var scope in parent.AdditionalTargets.Prepend(parent))
                    {
                        var targetTree=SelfTreeLabel(catalog,scope.Target);
                        if(targetTree.Page.Id!=sourceTree.Page.Id||targetTree.Parent.Id!=sourceTree.Parent.Id)
                            throw new InvalidOperationException("单值名称的来源与字典必须共用同一全局自树父路径。");
                    }
                }
                // 实时读取证明当前页。物理副本由全部来源页共用，回填须逐页证明同一项目归属和业务父键。
                var globalSource=source.Id==root.Id&&owner==rootAlias&&GlobalCrossTableTarget.Declared(source)&&
                    (sourcePage is not null&&MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,source,sourcePage,businessSource:true)
                        ?.HasTarget(binding.Id)==true||cacheSourcePages is {Count:>0}&&cacheSourcePages.All(page=>
                        MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,source,page,businessSource:true)
                            ?.HasTarget(binding.Id)==true));
                // 从来源行证明祖先仍可见，同时登记祖先改动后的名称回填及反查路径。
                var visible=SelfTreeLabelExpression(source,owner,binding,null,conditionOwner:cacheOwner,globalTreeJoin:globalSource);
                var scopes=new List<string>{SameSingleParent(targetKey,sourceKey),visible+" IS NOT NULL"};
                if(globalSource)scopes.Add(Scope(source,owner));
                foreach(var additional in parent.AdditionalTargets)
                {
                    Use(target,additional.Target);
                    Touch(targetAlias,additional.Target.ColumnName);
                    scopes.Add(SameSingleParent(targetAlias+"."+Q(additional.Target.ColumnName),sourceKey));
                }
                return "("+string.Join(" AND ",scopes)+")";
            }
            Use(parent.Parent,Column(parent.Parent,"id"));
            var canonical="BINARY CAST("+primary+" AS CHAR)";
            var sameSource=canonical+"=BINARY CAST("+sourceKey+" AS CHAR)";
            var sameTarget=canonical+"=BINARY CAST("+targetKey+" AS CHAR)";
            var ownerFrom=sourceFrom??" FROM "+Q(source.TableName)+" "+owner;
            var parentFrom=" FROM "+Q(parent.Parent.TableName)+" "+parentAlias;
            string parentScope;
            IReadOnlySet<string> dependencies;
            if(parent.Global)
            {
                // 名称回填也读取实际下拉上级，不把具备项目归属的上级退化成无范围字典。
                var page=PublishedPhysicalMultiParent(catalog,parent,projectBoundLevel:projectBoundUpper);
                var plan=CompileMultiParentPage(catalog,parent.Parent,page,parentAlias,parentAlias+"_",cacheOwner,trackReverse);
                TrackPhysicalGlobalParentPage(plan,page.Id);
                parentFrom=plan.From;
                parentScope=plan.Scope;
                dependencies=plan.PhysicalReferences.Where(reference=>reference.Table==parent.Parent.TableName)
                    .Select(reference=>reference.Column.Name).ToHashSet(StringComparer.Ordinal);
                TrackGlobalParentDependencies(plan,ownerFrom,sameSource);
            }
            else
            {
                parentScope=Scope(parent.Parent,parentAlias);
                dependencies=new HashSet<string>(StringComparer.Ordinal){"id","yz_project_id","delete_no"};
            }
            if(trackReverse)
                customReverse.Add(new(parent.Parent.TableName,ownerFrom,sourceKey,binding.LogicalType,
                    new Dictionary<string,IReadOnlySet<string>>(StringComparer.Ordinal){{output,dependencies}}));
            return "EXISTS (SELECT 1"+parentFrom+" WHERE "+primary+">0 AND "+sameSource+" AND "+sameTarget+
                (parentScope.Length==0?"":" AND "+parentScope)+PublishedJoinLock+")";
        }

        /// <summary>缓存通过已发布候选页求值，目标与内层依赖都进入原传播队列。</summary>
        private (string Sql,string Type) RecursiveCacheValue(TableMetadata table,string owner,ColumnMetadata foreign,
            TableMetadata target,ColumnMetadata value,RelationCacheDefinition definition)
        {
            var (page,condition,treeNames,joined)=CrossTableCacheProof.RequireRecursivePage(catalog,target,value,definition);
            var logical=RequireCrossCondition(target,page,condition,selfTreeFields:treeNames,joinedFields:joined);
            var sourceId=Resolve(table,owner,foreign.ColumnName);
            var alternate=CrossTableCacheProof.AlternateKey(catalog,target,definition);
            var project=GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,page,allowListPage:true);
            var alias=Join(owner,foreign,target,sourceId.Sql,sourceId.Type,
                validatedCrossGlobal:GlobalCrossTableTarget.Declared(target),targetKey:alternate?.ColumnName,
                reverseAlternate:alternate is not null,projectScopedCross:project);
            var level=new CrossLevel(target,value,null,new(page.Id,condition),page,logical){PublishedProjectScope=project};
            // 递归层及内层依赖共用同一来源行的项目和账号证据。
            var row=new CascadeCacheOwner(table,owner,GlobalSingleSource:
                CrossTableCacheProof.UsesProjectBoundSource(catalog,table,definition));
            // 递归条件与派生名称共用实际发布页。先注册别名，使条件联接也进入物理反查。
            var joinedName=storage[target.Id].Kind(value)==MetadataFieldStorage.Join;
            if(joinedName||joined.Count>0)singleCachePages[alias]=page;
            if(joinedName&&definition.CrossTableScalarProjection)crossNameSourcePages[alias]=page;
            var visible=NestedCrossCondition(level,alias,row,selfTreeFields:treeNames,joinedFields:joined,publishedProjectScope:project);
            var nameOwner=joinedName?row:null;
            var name=Resolve(target,alias,value.ColumnName,nameOwner);
            var result=definition.CrossTableScalarProjection?name.Sql:MySqlMultiValueLabel.Text(name.Sql,name.Type);
            return ("CASE WHEN "+alias+".`id` IS NOT NULL AND "+visible+" THEN "+result+" END",
                definition.CrossTableScalarProjection?name.Type:"string");
        }

        /// <summary>同一条查询展开所需祖先，写入沿同一事务锁定全部联接。候选内部的存储校验不进入外层 VO。</summary>
        private string NestedCrossCondition(CrossLevel level,string owner,CascadeCacheOwner? cacheOwner=null,ColumnMetadata? multiParent=null,
            IReadOnlySet<string>? selfTreeFields=null,string? sourceParent=null,bool storedSingleExact=false,
            IReadOnlySet<string>? additionalParents=null,bool compareAdditionalParents=false,IReadOnlySet<string>? joinedFields=null,bool publishedProjectScope=false)
        {
            var table=level.Table;
            cacheOwner??=cascadeCacheOwner;
            if(table.IsRongyu!=0||cacheOwner is null&&trackReverse)
                throw new NotSupportedException("递归候选要求普通非冗余目标；缓存维护需独立证明实际来源行的范围。");
            if(!activeCrossScopePages.Add(level.Page.Id))
                throw new InvalidOperationException("跨表级联候选页条件存在循环依赖。");
            try
            {
                var crossFields=selfTreeFields is {Count:>0}?level.LogicalFields.Except(selfTreeFields).ToHashSet(StringComparer.Ordinal):level.LogicalFields;
                var pathsForScope=crossFields.Count==0?[]:CrossMembershipBindings(catalog,table,level.Page,crossFields);
                var bindings=pathsForScope.ToDictionary(path=>path.SourceColumnId,StringComparer.Ordinal);
                // 精简运行目录必须保留实际使用的内层候选页条件及控件定义。
                if(multiLabel||refreshFields is not null)
                {
                    cascadeLabelPages.Add(level.Page.Id);
                    cascadeLabelPages.UnionWith(bindings.Values.SelectMany(binding=>binding.Levels.Select(target=>target.PageId)));
                }
                var parameterPrefix=ConditionParameterPrefix("mt_nested_"+(multiLabel?aliasPrefix:"")+owner);
                var allowProjectTree=publishedProjectScope&&(level.PublishedProjectScope||HasPublishedTreeRowProject(table,level.Page)||
                    UsesProjectBoundExactBusinessRows(table,level.Page)||
                    HasExactCandidateProjectIdentity(catalog,table,level.Page));
                string Projection(string field)
                {
                    var column=Column(table,field);
                    if(joinedFields?.Contains(field)==true)
                    {
                        // 规则联接有独立的物理终点，不能覆盖当前输出字段的来源证明。
                        var priorOrigin=origin;
                        var priorAlias=physicalOriginAlias;
                        try
                        {
                            origin=null;
                            var value=Resolve(table,owner,field,cacheOwner);
                            MySqlNonRedundantReadPlan.RequireScalarLabelOrigin(origin);
                            if(value.Type!=column.LogicalType)
                                throw new NotSupportedException("页面联接条件必须与终点逻辑类型一致。");
                            return value.Sql;
                        }
                        finally
                        {
                            origin=priorOrigin;
                            physicalOriginAlias=priorAlias;
                        }
                    }
                    if(!level.LogicalFields.Contains(field))
                    {
                        Use(table,column);
                        Touch(owner,field);
                        return owner+"."+Q(field);
                    }

                    if(selfTreeFields?.Contains(field)==true)
                    {
                        var control=Column(table,field[..^5]+"_id");
                        if(!IsPhysicalTreeKey(table,storage[table.Id],control)||
                            GlobalCrossTableTarget.Declared(table)&&
                                !allowProjectTree&&!GlobalCrossTableTarget.Declared(SelfTreeLabel(catalog,control).Target))
                            throw new NotSupportedException("自树固定条件缺少有效的叶子外键或全局发布证明。");
                        return SelfTreeLabelExpression(table,owner,control,column,conditionOwner:cacheOwner);
                    }

                    return ScopedCrossField(table,owner,bindings,field,cacheOwner);
                }
                // 同一可见路径既负责页面条件，也负责恢复可能没有实际落库的逻辑父键。
                var selectedParentField=sourceParent is null&&multiParent is not null&&level.LogicalFields.Contains(multiParent.ColumnName)
                    ?multiParent.ColumnName:null;
                if(selectedParentField is not null)
                    selectedMultiParentSql=Projection(selectedParentField);
                if(additionalParents is not null&&!compareAdditionalParents)
                    foreach(var field in additionalParents.Where(level.LogicalFields.Contains))
                        additionalMultiParentSql[field]=Projection(field);
                string predicate;
                if(cacheOwner is {} row)
                {
                    var proof=AccountScopedCrossCache.CompileRecursive(catalog,row.Table,table,level.Page,multiParent,
                        row.GlobalTreeSource,selfTreeFields,row.GlobalSingleSource,storedSingleExact||UsesExactMultiSelection(level.Page,owner),
                        additionalParents:additionalParents,joinedFields:joinedFields,globalMultiProject:publishedProjectScope);
                    cascadeCacheOwnerFields.UnionWith(proof.Ownership.Select(binding=>binding.Source.ColumnName));
                    predicate=AccountCacheScope(proof,table,owner,row.Alias,render:true,row.Table,parameterPrefix,Projection);
                }
                else if(level.Scope.Condition is {} condition)
                {
                    var clause=condition.RenderAccountProjection(new MySqlDatabaseProvider(),parameterPrefix,Projection);
                    foreach(var parameter in clause.Parameters)crossConstants.Add(parameter.Key,parameter.Value);
                    predicate=clause.Sql;
                }
                else predicate="1=1";
                if(sourceParent is not null)
                {
                    if(multiParent is null||!level.LogicalFields.Contains(multiParent.ColumnName))
                        throw new InvalidOperationException("全局单值缓存缺少已发布逻辑父层位。");
                    predicate+=(predicate.Length==0?"":" AND ")+SameSingleParent(Projection(multiParent.ColumnName),sourceParent);
                }

                if(compareAdditionalParents&&additionalParents is not null)
                {
                    var canonical=Projection(multiParent!.ColumnName);
                    foreach(var field in additionalParents)
                        predicate+=(predicate.Length==0?"":" AND ")+SameSingleParent(Projection(field),canonical);
                }

                // 空选择允许原 IS NULL；已存但不可见或无法恢复的节点不能冒充空值放宽候选。
                var paths=ScopedCrossPaths(owner,bindings.Keys).ToArray();
                // 其它独立层位和固定条件都展开后，才能按完整路径判断主父键类型。
                if(selectedParentField is not null)
                    selectedMultiParentText=HasTextParentPath(paths,selectedParentField);
                return "("+string.Join(" AND ",new[]{predicate}.Concat(ValidScopedPaths(paths))
                    .Where(part=>part.Length>0))+")";
            }
            finally
            {
                activeCrossScopePages.Remove(level.Page.Id);
            }
        }

        /// <summary>内层路径只进入本次范围表达式。路径无效时由调用方隐藏名称或拒绝候选。</summary>
        private string ScopedCrossField(TableMetadata table,string owner,
            IReadOnlyDictionary<string,NonRedundantCrossTableScope> bindings,string field,CascadeCacheOwner? cacheOwner=null)
        {
            var controls=columns[table.Id].Values;
            var control=controls.First(item=>bindings.ContainsKey(item.Id)&&CrossTableStorageColumns.ContainsPathField(item,field));
            var group=SharedCrossGroup(table,control.Id);
            if(group is not null)
                return SharedCrossValue(table,owner,group,field,scopedBindings:bindings,cacheOwner:cacheOwner).Sql;
            var selection=CrossTableSparseSelection.Compile(table,control.Id,controls);
            return CrossValue(table,owner,control,selection,bindings[control.Id],field,scopeOnly:true,cacheOwner:cacheOwner).Sql;
        }

        /// <summary>同一别名已投影过路径时沿用该投影，内层存储校验不进入根记录。</summary>
        private IEnumerable<MySqlCrossTableProjection> ScopedCrossPaths(string owner,IEnumerable<string> sources)=>
            sources.Select(source=>
            {
                var key=owner+":"+source;
                return scopedCrossProjections.GetValueOrDefault(key)??crossProjections[key];
            });

        /// <summary>仅由实际编译路径确认文本键；旧字符串主键沿用整数验证。</summary>
        private static bool HasTextParentPath(IEnumerable<MySqlCrossTableProjection> paths,string field)
        {
            var keys=paths.SelectMany(path=>path.Selection.Slots.Select((slot,index)=>(slot,index))
                .Where(item=>item.slot.ColumnName==field).Select(item=>path.Selection.TextKeys[item.index])).ToArray();
            return keys.Length>0&&keys.All(key=>key);
        }

        /// <summary>已存的路径必须实际可见；只有全部原始槽为空才是未选择。</summary>
        private static IEnumerable<string> ValidScopedPaths(IEnumerable<MySqlCrossTableProjection> paths)=>
            paths.Select(path=>"("+path.Validity+") AND (("+string.Join(" AND ",
                path.RawSlots.Values.Select(value=>"NOT "+Nonempty(value)))+") OR "+path.Reachable+")");
    }
}
