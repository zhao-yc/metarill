using System.Collections.Frozen;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Data.Queries;

public static partial class MySqlNonRedundantReadCompiler
{
    private sealed record CascadeCacheOwner(TableMetadata Table,string Alias,bool GlobalTreeSource=false,bool GlobalSingleSource=false,
        bool SingleTreeParent=false);

    /// <summary>只保存名称投影实际依赖的级联候选页面，运行时可重新证明字段和条件。</summary>
    public static IReadOnlySet<string> PublishedCascadeLabelPages(MetadataCatalog catalog)
        =>PublishedCascadeLabelPages(catalog,out _);

    /// <summary>账号缓存额外保留来源页的归属条件，运行时用来重新证明物理行的归属列。</summary>
    public static IReadOnlySet<string> PublishedCascadeLabelPages(MetadataCatalog catalog,out IReadOnlySet<string> ownershipPages)
    {
        var pages=new HashSet<string>(StringComparer.Ordinal);
        var owners=new HashSet<string>(StringComparer.Ordinal);
        foreach(var (source,target,field,relation,sourcePage,namePage) in DeclaredMultiNameTargets(catalog).Distinct())
            try
            {
                var storage=MetadataStoragePolicy.ForTable(catalog,target);
                var column=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(item=>item.ConfigTableId==target.Id))
                    .SingleOrDefault(item=>item.ColumnName==field);
                if(column is null)continue;
                var checkbox=relation.ControlKind=="MultiCheckBoxDatabase";
                var selected=ScopedMultiTargetPage(catalog,target,namePage,relation,cachedCheckbox:checkbox&&source is {IsRongyu:1});
                // 普通物理父页如果被同父多路径引用，精简目录也必须保留实际目标和来源页。
                var compoundPhysical=selected is null&&namePage is not null&&source is not null&&sourcePage is not null&&
                    HasCompoundMultiSelectSource(catalog,source,sourcePage,relation,namePage);
                var globalOverride=sourcePage is not null&&namePage is not null&&GlobalCrossTableTarget.Declared(target);
                // 普通项目的冗余复选也要随名称副本保留实际静态精确页，便于宿主重证固定条件。
                var storedStatic=namePage is not null&&IsStoredStaticMultiPage(catalog,target,namePage,checkbox)&&
                    (source is {IsRongyu:0}||checkbox&&source is {IsRongyu:1}&&
                        (GlobalCrossTableTarget.DeclaresExactPage(target,namePage)||StoredGlobalCheckboxConditions(catalog,target,namePage,relation) is not null));
                if(compoundPhysical||globalOverride||storedStatic||
                    namePage is not null&&CrossTableStorageColumns.PublishesProjectMultiCrossName(catalog,target,namePage,field))
                    selected=namePage;
                // 普通备用页没有附加 SQL 条件，但宿主仍需用实际覆盖核对候选页。
                if(selected is null&&sourcePage is not null&&namePage is not null&&!checkbox&&
                    IsProjectOnlyStoredMultiSelectPage(catalog,target,namePage))
                {
                    pages.Add(sourcePage.Id);
                    pages.Add(namePage.Id);
                    continue;
                }
                if(selected is null&&(sourcePage is not null||storage.IsPhysical(column)||column.LogicalType!="string"&&
                    !MultiNameStorageColumns.IsDerivedScalarLabel(target,column,storage)))continue;
                var plan=selected is null?CompileMultiLabel(catalog,target.Id,field,[field],[],cacheOwner:null,relation:relation):
                    CompileScopedMultiLabel(catalog,target.Id,selected.Id,field,[field],[],
                        exactMultiSelection:selected.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0&&
                            (!checkbox&&(target.IsRongyu==0||source is {IsRongyu:0}||
                                GlobalCrossTableTarget.DeclaresExactMulti(target,selected))||
                             checkbox&&(target.IsRongyu==1||source is {IsRongyu:1})&&GlobalCrossTableTarget.DeclaresExactPage(target,selected)||
                             GlobalCrossTableTarget.StoredMultiParent(catalog,target,selected,checkbox,allowExact:true) is not null),
                        storedExactCheckbox:relation.ControlKind=="MultiCheckBoxDatabase",
                        allowLiteralMultiScope:compoundPhysical||globalOverride||storedStatic);
                pages.UnionWith(plan.CascadeLabelPages);
                // 维护目录须保留原多选目标页的类型与可见控件，才能重证没有独立映射的自动名称。
                if(source is {IsRongyu:1}&&!checkbox&&namePage is not null&&!GlobalCrossTableTarget.Declared(target)&&
                    CrossTableStorageColumns.PublishesPageField(catalog,target,namePage,field))
                    pages.Add(namePage.Id);
                if(selected is not null)
                {
                    // 即使账号条件全在父页，也须冻结已证明的目标页及具体来源覆盖。
                    pages.Add(selected.Id);
                    if(sourcePage is not null)pages.Add(sourcePage.Id);
                }
                if(source is not null&&(plan.RequiresAccount&&source.IsRongyu==1||selected is not null&&plan.RequiredMultiParent is not null))
                    owners.UnionWith(catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id&&
                        (sourcePage is null||page.Id==sourcePage.Id)).Select(page=>page.Id));
                if(source is not null&&selected is not null&&MultiParent(catalog,selected,checkbox) is {} parent)
                {
                    var physicalGlobalCheckbox=IsPublishedGlobalCheckboxPhysicalParent(catalog,target,selected,parent,checkbox);
                    var sourceParent=physicalGlobalCheckbox
                        ?sourcePage is null?parent.CheckboxSource(catalog,source,relation):
                            parent.CheckboxSource(catalog,source,relation,sourcePage,allowFormParent:true)
                        :sourcePage is null?parent.Source(catalog,source,relation):parent.Source(catalog,source,relation,sourcePage);
                    foreach(var logicalPage in sourceParent.LogicalPages)
                    {
                        var fields=LogicalSourceParentFields(catalog,source,sourceParent);
                        pages.Add(logicalPage.Id);
                        pages.UnionWith(CrossMembershipBindings(catalog,source,logicalPage,fields).SelectMany(binding=>binding.Levels.Select(level=>level.PageId)));
                    }
                }
            }
            catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
            {
                // 无效配置由原控件的发布门禁报告，不冻结猜测到的范围。
            }
        CollectJoinedCascadePages(catalog, pages, owners);
        ownershipPages=owners;
        return pages;
    }

    /// <summary>字段名只预选可能的联接链，实际发布页和回填归属由同一 SQL 编译器确认。</summary>
    private static void CollectJoinedCascadePages(MetadataCatalog catalog, HashSet<string> pages, HashSet<string> owners)
    {
        var tables = catalog.ConfigTables.Where(table => table.IsRongyu is 0 or 1)
            .ToDictionary(table => table.Id, StringComparer.Ordinal);
        // 发布目录根据实际编译的联接保留中间页、树字段和账号归属证明。
        var nonRedundantTables=catalog.ConfigTables.Where(table=>table.IsRongyu==0).Select(table=>table.Id)
            .ToHashSet(StringComparer.Ordinal);
        var controls = catalog.ConfigColumns.Where(column => column.ControlKind == "CascadeTree" &&
                column.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
                tables.TryGetValue(column.ConfigTableId,out var owner)&&
                (!GlobalCrossTableTarget.Declared(owner)||nonRedundantTables.Contains(owner.Id))).ToArray();
        var storedControls=catalog.ConfigColumns.Where(column=>column.ControlKind=="CascadeTree"&&
            column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&tables.TryGetValue(column.ConfigTableId,out var owner)&&
            owner.IsRongyu==1&&GlobalCrossTableTarget.Declared(owner)).ToArray();
        if (controls.Length == 0&&storedControls.Length==0) return;

        var paths = catalog.ConfigColumns.Where(column => tables.ContainsKey(column.ConfigTableId) && CrossFlag(column, "isJoinColumn"))
            .Select(column => (Column: column, Segments: RelationStorageColumns.ReadJoinPath(column).Split('.')))
            .Where(item => item.Segments.Length > 1).ToArray();
        var links = paths.ToLookup(item => item.Segments[^1], item => item.Column, StringComparer.OrdinalIgnoreCase);
        var logicalMembers = controls.SelectMany(CrossTableStorageColumns.DictionaryLevels)
            .SelectMany(level => new[] { level.Prefix + "_id", level.Prefix + "_name" }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 多段路径可以只借用级联 ID 作为中间键，实际输出是下一个表的任意单值字段。
        static string ForeignName(string segment) => segment.EndsWith("_id", StringComparison.OrdinalIgnoreCase) ? segment : segment + "_id";
        var foreignKeys = paths.SelectMany(item => item.Segments[..^1]).Select(ForeignName).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(field => logicalMembers.Contains(field) || controls.Concat(storedControls)
                .Any(control => control.ColumnName.Equals(field, StringComparison.OrdinalIgnoreCase)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = paths.Where(item => item.Segments[..^1].Any(segment => foreignKeys.Contains(ForeignName(segment))))
            .Select(item => item.Column).ToHashSet();
        // 冗余中间表也可能产生叶名终点。这里只搜候选，控件解析和字段公开验证留在正式编译内。
        var names = controls.Concat(storedControls).Select(column => column.ColumnName[..^3] + "_name").ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.UnionWith(links.Select(group => group.Key).Where(logicalMembers.Contains));
        names.UnionWith(candidates.Select(column => column.ColumnName));
        var pending = new Queue<string>(names);
        while (pending.TryDequeue(out var name))
            foreach (var column in links[name])
                if (candidates.Add(column) && names.Add(column.ColumnName))
                    pending.Enqueue(column.ColumnName);

        foreach (var column in candidates)
        {
            var table = tables[column.ConfigTableId];
            try
            {
                if(GlobalCrossTableTarget.Declared(table)&&!IsPublishedGlobalTreeJoin(catalog,table,column))continue;
                var plan = table.IsRongyu == 0
                    ? new Builder(catalog, table.Id).Compile([column.ColumnName], [])
                    : CompileRefresh(catalog, table.Id, [column.ColumnName], []);
                pages.UnionWith(plan.CascadeLabelPages);
                if (table.IsRongyu == 1 && plan.CascadeCacheOwnerFields.Count > 0)
                    owners.UnionWith(catalog.ConfigPages.Where(page => page.ConfigTableId == table.Id).Select(page => page.Id));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
            {
                // 生成和维护入口仍负责报告配置错误，精简目录不保留未证明的页。
            }
        }
    }

    /// <summary>只编译固定页面条件依赖的路径，保留祖先范围及实际目标页条件。</summary>
    internal static MySqlNonRedundantReadPlan CompilePageMembership(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyList<string> conditionFields,IReadOnlySet<string> crossFields,IReadOnlySet<string> selfTreeFields,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)
    {
        var global=GlobalCrossTableTarget.Declared(table);
        var joinedFields=(global?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page)
                .Where(conditionFields.Contains):ProjectScopedSingleRelationTarget.JoinedConditionFields(catalog,table,page,conditionFields))
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        if(!catalog.ConfigPages.Contains(page)||page.ConfigTableId!=table.Id||
            table.IsRongyu!=0||(crossFields.Count==0&&selfTreeFields.Count==0&&joinedFields.Count==0)||
            !crossFields.IsSubsetOf(conditionFields)||!selfTreeFields.IsSubsetOf(conditionFields))
            throw new NotSupportedException("固定逻辑页面范围必须属于普通非冗余来源。");

        var declared=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        if(!selfTreeFields.SetEquals(SelfTreeConditionFields(catalog,table,page,declared,selfTreeFields,allowPageName:true)))
            throw new NotSupportedException("固定自树范围缺少已声明的叶名。");

        // 业务行与显式绑定项目的精确单选沿各自发布范围读取同项目的树。
        var exactProjectBusiness=global&&GlobalCrossTableTarget.DeclaresExactSingle(table,page)&&
            HasExactProjectBusinessIdentity(table,page,declared);
        var exactProjectSelection=HasExactCandidateProjectIdentity(catalog,table,page);
        var bindings=crossFields.Count==0?[]:CrossMembershipBindings(catalog,table,page,crossFields);
        var plan=CompileRelationScope(catalog,table.Id,outputs,bindings,
            conditionFields.Concat(dependencies).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            deferCascadeNames:selfTreeFields.Count>0,singleTargets:singleTargets,conditionJoins:joinedFields,
            conditionSourcePage:joinedFields.Count>0?page:null,globalPageCondition:global&&joinedFields.Count>0,
            projectPageCondition:exactProjectSelection||global&&joinedFields.Count>0&&
                (exactProjectBusiness||
                    GlobalCrossTableTarget.IsProjectSinglePage(catalog,table,page,allowListPage:true)||
                    GlobalCrossTableTarget.IsProjectListParentPage(catalog,table,page)),
            projectBusinessRows:exactProjectBusiness,projectSelectionRows:exactProjectSelection,
            selfTreeSourcePage:selfTreeFields.Count>0?page:null);
        foreach(var field in joinedFields)
        {
            plan.RequireScalarLabelOrigin(field);
            if(plan.Types[field]!=declared.Single(column=>column.ColumnName==field).LogicalType)
                throw new NotSupportedException("页面联接条件必须与终点逻辑类型一致。");
        }
        return plan;
    }

    /// <summary>从实际发布页发现逻辑叶名，然后校验其实际控件定义。</summary>
    internal static IReadOnlySet<string> PublishedSelfTreeConditionFields(MetadataCatalog catalog,TableMetadata table,
        PageMetadata page,IReadOnlyList<ColumnMetadata> declared)=>
        table.IsRongyu==0?SelfTreeConditionFields(catalog,table,page,declared,
            FixedConditionPlan.Compile(page.WhereSql,declared.Select(column=>column.ColumnName)).Fields):
            new HashSet<string>(StringComparer.Ordinal);

    /// <summary>核对项目内发布页的精确匹配字段，普通候选和已保存名称共用页面归属证明。</summary>
    private static ColumnMetadata? PublishedSingleExactColumn(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyList<ColumnMetadata> columns)
    {
        if(table.IsRongyu!=0||GlobalCrossTableTarget.Declared(table)||table.IsView!=0||table.IsFunctionTable!=0||
            page.ConfigTableId!=table.Id||page.YzProjectId!=catalog.YzProjectId||table.YzProjectId!=catalog.YzProjectId||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            return null;
        var field=ExactDataManageValues.Field(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString());
        var match=columns.SingleOrDefault(column=>column.ColumnName==field);
        if(match is null||match.IsVirtualColumn!=0||ExactDataManageValues.IsSensitiveField(field))return null;
        _=ExactDataManageValues.Unrestricted.ReadLogical(match.LogicalType);
        return match;
    }

    /// <summary>叶名范围还必须使用与表级一致的冻结自树定义。</summary>
    internal static bool HasPublishedSelfTreeExact(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyList<ColumnMetadata> columns)=>
        PublishedSingleExactColumn(catalog,table,page,columns) is {} match&&
        SelfTreeConditionFields(catalog,table,page,columns,[match.ColumnName]).Count==1;

    /// <summary>固定范围可以引用本页叶名，节点键和父范围仍须沿用表级自树。</summary>
    internal static IReadOnlySet<string> SelfTreeConditionFields(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyList<ColumnMetadata> declared,IEnumerable<string> fields,bool allowPageName=false)
    {
        var names=fields.Where(field=>CascadeTreeStorageColumns.IsLogicalNameField(table,declared,field)).ToHashSet(StringComparer.Ordinal);
        foreach(var field in names)
        {
            var control=declared.Single(column=>column.ColumnName==field[..^5]+"_id");
            var overlay=catalog.ConfigPageColumns.SingleOrDefault(column=>column.ConfigPageId==page.Id&&column.ConfigColumnId==control.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
            if(!CrossTableStorageColumns.KeepsDefinition(control.ControlDetail,overlay)&&
                (!allowPageName||table is not {IsRongyu:0,IsFunctionTable:0}||
                    !CascadeTreeStorageColumns.KeepsDefinition(control.ControlDetail,overlay,allowPageName:true)))
                throw new NotSupportedException("自树固定页面条件必须沿用表级级联定义。");
        }
        return names;
    }

    /// <summary>查找由原多值关系显式绑定的固定范围页。</summary>
    internal static bool IsScopedMultiTarget(MetadataCatalog catalog,TableMetadata target,string pageId,bool selectOnly=false)=>
        DeclaredMultiNameTargets(catalog).Any(item=>item.Table.Id==target.Id&&item.NamePage?.Id==pageId&&
            (!selectOnly||item.Relation.ControlKind=="MultiSelectPage")&&
            ScopedMultiTargetPage(catalog,target,item.NamePage,item.Relation) is not null);

    /// <summary>复选专用父字段只在实际发布的原复选关系绑定该页时开放。</summary>
    internal static bool IsPublishedCheckboxTarget(MetadataCatalog catalog,TableMetadata table,string pageId)=>
        DeclaredMultiNameTargets(catalog).Any(item=>item.Relation.ControlKind=="MultiCheckBoxDatabase"&&
            item.Table.Id==table.Id&&item.NamePage?.Id==pageId);

    /// <summary>由实际多值控件绑定找到名称所处的页面，纯物理根条件也保留中间页上下文。</summary>
    internal static PageMetadata? MultiTargetNamePage(MetadataCatalog catalog,TableMetadata table,ColumnMetadata relation)
    {
        var global=GlobalCrossTableTarget.Declared(table);
        var checkbox=relation.ControlKind=="MultiCheckBoxDatabase";
        var stored=table.IsRongyu==1&&global&&(checkbox||relation.ControlKind=="MultiSelectPage");
        var pageId=MultiPageId(Definition(relation));
        if(pageId.Length==0)pageId=Text(relation,"linkConfigPageId");
        if(!global&&pageId.Length==0)return null;
        var candidates=catalog.ConfigPages.Where(item=>item.ConfigTableId==table.Id&&
            (item.Id==pageId||global&&pageId.Length==0)).Take(2).ToArray();
        if(candidates.Length!=1)return null;
        var page=candidates[0];
        var multiSelect = relation.ControlKind == "MultiSelectPage" && page.Extra.GetValueOrDefault("type").ToString() == "2";
        if ((checkbox || multiSelect) && table.IsRongyu == 1 && !global)
        {
            // 带物理联接名称的项目内字典即使只限定项目，仍须在回显时重证实际发布页。
            var columns = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id).ToArray();
            var nameField = checkbox
                ? DatabaseCheckboxDefinition.Parse(relation.ControlDetail).BindName(columns.Select(column => column.ColumnName)).NameField
                : SelectionControlDetail.Resolve(relation.ControlDetail, null, Text(relation, "linkConfigPageId")).NameField;
            var label = columns.SingleOrDefault(column => column.ColumnName.Equals(nameField, SelectionControlDetail.DisplayComparison(relation.ControlKind)));
            if (label is not null && (multiSelect || MultiValueLabel.IsTyped(label.LogicalType)) &&
                ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog, table, page, label)) return page;
        }
        return table.IsRongyu==0||
            stored&&(checkbox||pageId.Length>0)&&(StoredIdentityMultiPage(catalog,table,page,checkbox)||
                checkbox&&GlobalCrossTableTarget.DeclaresExactPage(table,page)&&IsStoredStaticMultiPage(catalog,table,page,checkbox:true)||
                StoredGlobalCheckboxConditions(catalog,table,page,relation) is not null||
                GlobalCrossTableTarget.StoredMultiParent(catalog,table,page,checkbox,allowExact:true) is not null)||
            checkbox&&(IsProjectFixedMultiPage(catalog,table,page,checkboxAccount:true,allowStoredTextParent:true)||
                catalog.ConfigTables.Any(source=>source.Id==relation.ConfigTableId&&source.IsFunctionTable==1)&&
                IsProjectExactCheckboxGlobalParent(catalog,table,page))||
            relation.ControlKind=="MultiSelectPage"&&IsProjectFixedMultiPage(catalog,table,page)?page:null;
    }

    /// <summary>按完整目录重证冗余字典的当前项目或账号范围，执行器只读取实际发布条件。</summary>
    private static bool StoredIdentityMultiPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool checkbox=false)
    {
        if(table.IsRongyu!=1||!GlobalCrossTableTarget.Declared(table))return false;
        var condition=FixedConditionPlan.Compile(page.WhereSql,
            catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).Select(column=>column.ColumnName));
        return GlobalMultipleRelationTarget.IsStoredAccountPage(table,page,condition,checkbox)||
            GlobalMultipleRelationTarget.IsStoredExactMultiAccountPage(table,page,condition,checkbox)||
            GlobalMultipleRelationTarget.IsProjectPage(table,page,condition,checkbox,allowExact:true);
    }

    /// <summary>物理全局字典可用发布页的常量筛选限定候选和实时名称。</summary>
    internal static bool IsStoredStaticMultiPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool checkbox=false)=>
        table.IsRongyu==1&&GlobalCrossTableTarget.Declared(table)&&
        GlobalMultipleRelationTarget.IsStoredStaticPage(table,page,FixedConditionPlan.Compile(page.WhereSql,
            catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).Select(column=>column.ColumnName)),checkbox,allowExact:checkbox);

    /// <summary>非冗余全局字典的项目声明只在固定多值候选及名称计划生效。</summary>
    private static bool IsNonRedundantProjectMultiPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool checkbox=false)
    {
        if(table.IsRongyu!=0||!GlobalCrossTableTarget.Declared(table))return false;
        var members=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        if(!members.Any(column=>column.ColumnName=="yz_project_id"))return false;
        // 先以完整模型识别已有的逻辑条件。纯物理项目范围须逐项证明，避免抢占原递归候选。
        var expanded=RelationStorageColumns.Expand(table,members);
        var syntax=FixedConditionPlan.Compile(page.WhereSql,expanded.Select(column=>column.ColumnName));
        if(!GlobalMultipleRelationTarget.IsProjectPage(table,page,syntax,checkbox))return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        return syntax.Fields.All(field=>members.Any(column=>column.ColumnName==field&&
            GlobalPhysicalRelationValue.IsScalar(storage,table,column)));
    }

    /// <summary>普通冗余候选页只依赖当前项目，可保留实际页面而不添加固定父条件。</summary>
    internal static bool IsProjectOnlyStoredMultiSelectPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        if(table.IsRongyu!=1||GlobalCrossTableTarget.Declared(table)||table.IsView!=0||table.IsFunctionTable!=0||
            page.ConfigTableId!=table.Id||page.Extra.GetValueOrDefault("type").ToString()!="2"||
            table.YzProjectId.Length>0&&table.YzProjectId!=catalog.YzProjectId||
            page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId||
            page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0)return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var declared=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        return storage.PhysicalColumns.Any(column=>column is {ColumnName:"yz_project_id",LogicalType:"string" or "int64"}&&
            GlobalPhysicalRelationValue.IsScalar(storage,table,column))&&
            FixedConditionPlan.Compile(page.WhereSql,declared.Select(column=>column.ColumnName))
                .Terms.All(GlobalMultipleRelationTarget.IsProjectScope);
    }

    /// <summary>项目内多选字典保留物理常量、实际父键和冗余字典的原账号等值条件。</summary>
    internal static bool IsProjectFixedMultiPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool checkboxAccount=false,bool allowStoredTextParent=false,bool exactCompoundGlobalParent=false,
        bool requireCheckboxAccount=false)
    {
        var pageType=page.Extra.GetValueOrDefault("type").ToString();
        if(GlobalCrossTableTarget.Declared(table)||table.IsRongyu is not(0 or 1)||table.IsView!=0||table.IsFunctionTable!=0||
            page.ConfigTableId!=table.Id||page.WhereSql.Length==0||
            (checkboxAccount?pageType is not("" or "0" or "1" or "2"):pageType!="2"))return false;
        var exact=page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString();
        if(exactCompoundGlobalParent&&(exact.Length==0||!checkboxAccount&&table.IsRongyu!=1))
            return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        // 发布页的物理条件用于名称投影和回填，当前角色的精确匹配值仍由请求入口处理。
        if(exact.Length>0)
        {
            if(table.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||
                !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))return false;
            var match=ExactDataManageValues.Field(exact);
            if(!storage.PhysicalColumns.Any(column=>column.ColumnName==match&&GlobalPhysicalRelationValue.IsScalar(storage,table,column)&&
                !CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,column.ColumnName)))return false;
        }
        var syntax=FixedConditionPlan.Compile(page.WhereSql,
            RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
                .Select(column=>column.ColumnName));
        var parents=syntax.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
            MultiTargetParentScope.IsParameter(value.Text))).ToArray();
        // 自树选值是已发布的物理父键。来源页在多值名称计划中继续证明使用同一节点键。
        if(!exactCompoundGlobalParent&&parents.Length>0&&
            (!requireCheckboxAccount||syntax.Terms.Any(IsStoredAccount))&&
            MultiTargetParentScope.CompileProjectSelfTreeMultiPage(catalog,table,page) is not null)
            return true;
        // 其他精确复选仍沿专用父级或独立字典证明。
        if(checkboxAccount&&table.IsRongyu==0&&!exactCompoundGlobalParent&&exact.Length>0)return false;
        // 字面条件可读取已证明的物理名称副本，父键和账号仍由各自的归属列校验。
        var storedFilters=GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page);
        var joinedFilters=checkboxAccount&&table.IsRongyu==0&&exact.Length==0
            ?ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page):null;
        if(!syntax.Terms.Any(term=>!GlobalMultipleRelationTarget.IsProjectScope(term))||
            syntax.Terms.Any(term=>!GlobalMultipleRelationTarget.IsProjectScope(term)&&!parents.Contains(term)&&
                term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)&&!IsStoredAccount(term))||
            syntax.Fields.Any(field=>!storedFilters.Contains(field)&&joinedFilters?.Contains(field)!=true&&
                !storage.PhysicalColumns.Any(column=>column.ColumnName==field&&
                GlobalPhysicalRelationValue.IsScalar(storage,table,column))||
                CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,field)||
                checkboxAccount&&table.IsRongyu==0&&
                CascadeTreeStorageColumns.IsLogicalNameField(table,catalog.ConfigColumns,field)))
            return false;
        var usesDictionaryAccount=syntax.Terms.Any(IsStoredAccount);
        if(exactCompoundGlobalParent&&parents.Length<2)
            return false;
        // 无父复选可以只声明物理常量。旧账号探测入口仍按原合同要求账号等值。
        if(parents.Length==0)return (exact.Length==0||table.IsRongyu==0)&&
            (!checkboxAccount||!requireCheckboxAccount||usesDictionaryAccount);
        // 两种多值字典沿用单值字典的同一发布证明，物理字段本身不足以确认父键。
        if(!exactCompoundGlobalParent&&exact.Length==0&&ProjectStoredInt32Parent(catalog,table,page,syntax) is not null)
            return !requireCheckboxAccount||usesDictionaryAccount;
        var binding=checkboxAccount
            ?MultiTargetParentScope.CompileCheckboxPage(catalog,table,syntax,allowGlobalParent:true,allowStoredPhysicalParents:true)
            :MultiTargetParentScope.CompileSelectionPage(catalog,table,syntax,allowGlobalParent:true,allowStoredPhysicalParents:true);
        // 此范围只证明候选查询的物理父字段，不参与名称缓存的写入归属判定。
        if(exactCompoundGlobalParent)
            return binding is {Global:true,Logical:false,AdditionalTargets.Count:>0};
        // 冗余字典可由全局父页限定账号，实际父页在候选、读取和维护编译时重新验证。
        var usesFixedCondition=syntax.Terms.Any(term=>term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable));
        return binding is {Logical:false} parent&&
            (exact.Length==0||table.IsRongyu==0||
                !parent.Global&&parents.Length==1&&CrossTableStorageColumns.DeclaresStoredTextKey(catalog,table,parent.Target))&&
            (parent.Global?table.IsRongyu==1:!checkboxAccount||usesDictionaryAccount||
                !requireCheckboxAccount&&usesFixedCondition||
                allowStoredTextParent&&CrossTableStorageColumns.DeclaresStoredTextKey(catalog,table,parent.Target));

        // 请求通过认证快照绑定，冗余名称回填则由现有归属计划逐页证明来源物理字段。
        bool IsStoredAccount(FixedConditionTerm term)=>(table.IsRongyu==1||checkboxAccount)&&
            term.Field!="yz_project_id"&&
            term is {Comparison:FixedConditionComparison.Equal,Values:[{Kind:FixedConditionValueKind.Variable} value]}&&
            AccountConditionVariables.IsPageField(value.Text,term.Field)&&storage.PhysicalColumns.Any(column=>
                column.ColumnName==term.Field&&column.LogicalType is "int32" or "int64" or "string");
    }

    /// <summary>项目内冗余多选页从已声明的物理精确字段及复合全局父键读取候选。</summary>
    internal static bool IsProjectStoredExactMultiGlobalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        IsProjectFixedMultiPage(catalog,table,page,exactCompoundGlobalParent:true);

    /// <summary>功能表复选复用项目内字典的精确范围，支持多个真实的全局父字段。</summary>
    internal static bool IsProjectExactCheckboxGlobalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        IsProjectFixedMultiPage(catalog,table,page,checkboxAccount:true,exactCompoundGlobalParent:true);

    /// <summary>按实际目标页，将原逻辑、账号或已证明的固定范围嵌入多值计划。</summary>
    internal static PageMetadata? MultiTargetLogicalPage(MetadataCatalog catalog,TableMetadata table,ColumnMetadata relation)
        =>ScopedMultiTargetPage(catalog,table,MultiTargetNamePage(catalog,table,relation),relation,
            cachedCheckbox:relation.ControlKind=="MultiCheckBoxDatabase"&&
                catalog.ConfigTables.Any(source=>source.Id==relation.ConfigTableId&&source.IsRongyu==1));

    /// <summary>识别原来按文本业务父键限定的字典页。</summary>
    public static PageMetadata? StoredTextMultiTargetPage(MetadataCatalog catalog,TableMetadata table,ColumnMetadata relation)=>
        StoredBusinessMultiTargetPage(catalog,table,relation,allowInt32:false);

    /// <summary>精简维护目录保留实际多值字典页和两端完整级联，运行时据此重建业务父路径。</summary>
    public static PageMetadata? StoredBusinessMultiTargetPage(MetadataCatalog catalog,TableMetadata table,ColumnMetadata relation,
        bool allowInt32=true)=>
        table.IsRongyu==1&&!GlobalCrossTableTarget.Declared(table)&&
        relation.ControlKind is ("MultiSelectPage" or "MultiCheckBoxDatabase")&&
        MultiTargetLogicalPage(catalog,table,relation) is {} page&&
        (CrossTableStorageColumns.DeclaresStoredTextParent(catalog,table,page)||
            allowInt32&&ProjectStoredInt32Parent(catalog,table,page) is not null)?page:null;

    /// <summary>比较当前绑定页的逻辑、账号及实际全局父范围，表级和页面覆盖共用同一证明。</summary>
    private static PageMetadata? ScopedMultiTargetPage(MetadataCatalog catalog,TableMetadata table,PageMetadata? page,
        ColumnMetadata relation,bool cachedCheckbox=false)
    {
        if(page is null)return null;
        if(StoredGlobalCheckboxConditions(catalog,table,page,relation) is not null)return page;
        var checkbox=relation.ControlKind=="MultiCheckBoxDatabase";
        // 精确多选即使没有附加字面条件，也按实际发布页重证已存名称的读取。
        if(!checkbox&&GlobalCrossTableTarget.DeclaresExactMulti(table,page))return page;
        if(cachedCheckbox&&table.IsRongyu==0&&GlobalCrossTableTarget.DeclaresExactPage(table,page))return page;
        // 即使字典只有常量条件，自动层名仍需携带实际发布页及完整联接路径。
        var label=SelectionControlDetail.NormalizeNameField(Value(Definition(relation),"nameField"));
        if(CrossTableStorageColumns.PublishesMultiCrossName(catalog,table,page,label))return page;
        if(page.WhereSql.Length==0)return null;
        var members=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        var declared=RelationStorageColumns.Expand(table,members);
        var syntax=FixedConditionPlan.Compile(page.WhereSql,declared.Select(column=>column.ColumnName));
        // 显式固定字典的常量和已证明的物理父键一起进入回显及维护。
        return IsProjectFixedMultiPage(catalog,table,page,checkboxAccount:checkbox,allowStoredTextParent:true)||
            GlobalMultipleRelationTarget.IsProjectPage(table,page,syntax,checkbox,allowExact:true)||
            GlobalMultipleRelationTarget.IsProjectParentPage(table,page,syntax,checkbox,allowExact:true)||
            (GlobalCrossTableTarget.Declared(table)
                ?GlobalMultipleRelationTarget.IsStoredParentPage(table,page,syntax,checkbox,allowExact:true)
                :GlobalMultipleRelationTarget.IsStoredProjectParentPage(table,page,syntax,checkbox))||
            checkbox&&table.IsRongyu==0&&syntax.Terms.Any(term=>term.Values.Any(value=>
                value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text))&&
                members.SingleOrDefault(column=>column.ColumnName==term.Field) is {} key&&
                MultiTargetParentScope.IsCheckboxOnlyParentField(key))||
            syntax.Variables.Any(AccountConditionVariables.IsSupported)||
            table.IsRongyu==0&&GlobalCrossTableTarget.Declared(table)&&
                (checkbox||page.Extra.GetValueOrDefault("type").ToString()=="2")&&GlobalCrossTableTarget.UsesOnlyParentVariables(syntax)||
            (checkbox||page.Extra.GetValueOrDefault("type").ToString()=="2")&&syntax.Terms.Count(term=>term.Values.Any(value=>
                value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text)))>1||
            syntax.Fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(table,members,field)||
                CascadeTreeStorageColumns.IsLogicalNameField(table,declared,field))||
            // 只有实际多值控件绑定的字典页纳入实时名称、传播和维护计划。
            (checkbox||page.Extra.GetValueOrDefault("type").ToString()=="2")&&
                (GlobalCrossTableTarget.Declared(table)?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page):
                    ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page)).Count>0||
            syntax.Terms.Any(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                MultiTargetParentScope.IsParameter(value.Text))&&
                members.SingleOrDefault(column=>column.ColumnName==term.Field) is {LinkConfigTableId.Length:>0} field&&
                catalog.ConfigTables.Any(parent=>parent.Id==field.LinkConfigTableId&&GlobalCrossTableTarget.Declared(parent)))?page:null;
    }

    /// <summary>实际表级复选绑定决定静态字典是否还须执行控件附加条件。</summary>
    private static string? StoredGlobalCheckboxConditions(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        ColumnMetadata relation)=>relation.ControlKind=="MultiCheckBoxDatabase"&&GlobalCrossTableTarget.Declared(table)
        ?DatabaseCheckboxDefinition.Parse(relation.ControlDetail).AdditionalStoredGlobalConditions(catalog,table,page):null;

    /// <summary>原发布元数据的页面 ID 可为精确整数或字符串。</summary>
    private static string MultiPageId(System.Text.Json.JsonElement definition)=>MultiDefinitionId(definition,"pageId");

    /// <summary>空白标识继承旧关联页，保留非空标识供实际绑定检查。</summary>
    private static string MultiDefinitionId(JsonElement definition,string field)
    {
        if(definition.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out var id))
            return id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var text=Value(definition,field);
        return JavaWhitespace.IsBlank(text)?"":text;
    }

    /// <summary>发布已绑定目标页及名称，原候选、导入、回读共用固定条件。</summary>
    internal static MySqlNonRedundantReadPlan CompileScopedMultiLabel(MetadataCatalog catalog,string tableId,string pageId,
        string field,IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null,IReadOnlyList<string>? importFields=null,
        string importPageType="2",bool exactMultiSelection=false,bool storedExactCheckbox=false,bool allowLiteralMultiScope=false)
    {
        MetadataValidation.Validate(catalog);
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("多值目标页逻辑条件要求已发布的MySQL读取计划。");
        var page=catalog.ConfigPages.Single(item=>item.ConfigTableId==tableId&&item.Id==pageId);
        if(page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId)
            throw new UnauthorizedAccessException("多值目标页不属于已发布项目。");
        var table=catalog.ConfigTables.Single(item=>item.Id==tableId);
        if (GlobalCrossTableTarget.Declared(table) && CrossTableStorageColumns.DeclaresStoredInt32Parent(catalog, table, page))
        {
            var read = CompileGlobalCandidate(catalog, tableId, pageId, outputs,
                dependencies.Concat(importFields ?? []).Distinct(StringComparer.Ordinal).ToArray(),
                deferCascadeNames: false, singleTargets: singleTargets, exactSingleCandidate: exactMultiSelection);
            read.RequireScalarLabelOrigin(field);
            return read;
        }
        allowLiteralMultiScope|=CrossTableStorageColumns.PublishesMultiCrossName(catalog,table,page,field);
        // 原单选和多选的字典页联接条件共用候选计划，导入单独扩充反查所需字段。
        if(page.Extra.GetValueOrDefault("type").ToString()==importPageType&&
            !GlobalCrossTableTarget.DeclaresExactPage(table,page)&&
            GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page).Count>0)
        {
            var single=CompileCrossPageCandidate(catalog,tableId,pageId,outputs,dependencies,
                listFields:importFields is {Count:>0}?importFields:null,singleTargets:singleTargets);
            single.RequireScalarLabelOrigin(field);
            return single;
        }
        var storedIdentity=StoredIdentityMultiPage(catalog,table,page,storedExactCheckbox);
        if(importPageType=="2"&&!exactMultiSelection&&(importFields?.Count??0)==0&&
            (storedIdentity||allowLiteralMultiScope&&IsStoredStaticMultiPage(catalog,table,page,storedExactCheckbox)))
            return new Builder(catalog,tableId,candidatePage:page,multiLabel:true,cascadeLabelField:field,
                accountPhysicalCandidate:storedIdentity)
            {
                MultiNamePathPage=page,
                ProjectSingleTargets=(singleTargets??[]).ToDictionary(binding=>binding.ColumnId,StringComparer.Ordinal)
            }.Compile(outputs,dependencies);
        // 写前匹配及 Excel 名称反查也必须装载物理祖先计划，不能只用字典父列过滤。
        var storedInt32=GlobalStoredInt32Parent(catalog,table,page,out var storedInt32Paths,allowExact:exactMultiSelection);
        var storedParent=storedInt32??GlobalCrossTableTarget.StoredMultiParent(catalog,table,page,storedExactCheckbox,allowExact:exactMultiSelection);
        if(exactMultiSelection&&storedParent is null&&table.IsRongyu==1&&
            (storedExactCheckbox?GlobalCrossTableTarget.DeclaresExactPage(table,page):GlobalCrossTableTarget.DeclaresExactMulti(table,page)))
            return CompileGlobalCandidate(catalog,tableId,pageId,outputs,dependencies,
                deferCascadeNames:false,singleTargets:singleTargets,exactSingleCandidate:true);
        var parent=(importPageType=="1"?ProjectScopedSingleRelationTarget.PageParent(catalog,table,page):null)
            ??storedParent??MultiParent(catalog,page,storedExactCheckbox);
        var extraFields=(importFields??[]).ToHashSet(StringComparer.Ordinal);
        if(exactMultiSelection)extraFields.Add(RequireExactMultiSelection(catalog,table,page,storedExactCheckbox));
        var crossFields=new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<ColumnMetadata> importColumns=[];
        IReadOnlyList<NonRedundantCrossTableScope> crossBindings=[];
        if(extraFields.Count>0)
        {
            var pageType=page.Extra.GetValueOrDefault("type").ToString();
            var typeMatches=storedExactCheckbox?pageType is "" or "0" or "1" or "2":pageType==importPageType;
            if(table.IsRongyu!=0&&!(exactMultiSelection&&storedParent is not null)||table.IsView!=0||table.IsFunctionTable!=0||!typeMatches||
                !exactMultiSelection&&page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0)
                throw new NotSupportedException("Excel 逻辑条件要求实际发布的普通非冗余选择页。");
            var members=catalog.ConfigColumns.Where(column=>column.ConfigTableId==tableId).ToArray();
            var declared=RelationStorageColumns.Expand(table,members);
            // 从当前发布页再次验证稀疏层级和自树覆盖，禁止宿主用备用页代替。
            // 同一逻辑父的表达式由目标页范围建立，附加条件直接使用该表达式。
            crossFields=extraFields.Where(name=>(parent is not {Logical:true}||name!=parent.Target.ColumnName)&&
                CrossTableStorageColumns.IsLogicalPathField(table,members,name)).ToHashSet(StringComparer.Ordinal);
            _=SelfTreeConditionFields(catalog,table,page,declared,extraFields);
            importColumns=declared.Where(column=>extraFields.Contains(column.ColumnName)).ToArray();
            if(table.IsRongyu==1)
            {
                // 冗余字典只发布实际物理列，精确匹配和值筛选不能隐式展开逻辑路径。
                var storage=MetadataStoragePolicy.ForTable(catalog,table);
                if(importColumns.Any(column=>!GlobalPhysicalRelationValue.IsScalar(storage,table,column)))
                    throw new NotSupportedException("冗余精确多选的匹配和附加筛选必须使用实际物理标量。");
            }
            if(crossFields.Count>0)crossBindings=CrossMembershipBindings(catalog,table,page,crossFields);
        }
        var projectFixedScope=IsProjectFixedMultiPage(catalog,table,page,checkboxAccount:storedExactCheckbox,allowStoredTextParent:true);

        var pageJoins=ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page);
        // 普通固定复选写入同时取全称和同一字典实际开放的自动级联简称。
        var globalDictionary=GlobalCrossTableTarget.Declared(table);
        var additionalCheckboxLabels=storedExactCheckbox&&allowLiteralMultiScope&&!exactMultiSelection&&table.IsRongyu==0
            ?outputs.Where(output=>output!=field&&output.EndsWith("_name",StringComparison.Ordinal)&&
                (globalDictionary?GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,table,page,output) is not null:
                    CrossTableStorageColumns.PublishesPageField(catalog,table,page,output))).ToFrozenSet(StringComparer.Ordinal)
            :FrozenSet<string>.Empty;
        var plan=new Builder(catalog,tableId,matching:true,multiLabel:true,cascadeLabelField:field,crossTables:crossBindings,
            scopedPhysicalCandidate:table.IsRongyu==1&&projectFixedScope,storedMultiParent:storedParent,candidateParents:storedInt32Paths)
        {
            SelectedMultiPage=page,
            MultiCandidateParent=parent,
            AllowsExactMultiSelection=exactMultiSelection,
            AllowsStoredExactCheckbox=storedExactCheckbox,
            MultiNamePathPage=page,
            // 保存及导入的当前读同时锁定候选名称和物理父记录。
            LockPublishedJoinScopes=pageJoins.Count>0||storedExactCheckbox||storedParent is not null||projectFixedScope&&parent is not null,
            AllowLiteralMultiScope=extraFields.Count>0||allowLiteralMultiScope||projectFixedScope,
            MultiImportFields=extraFields,
            MultiImportCrossFields=crossFields,
            AdditionalCheckboxLabels=additionalCheckboxLabels,
            ScopedRootControls=crossBindings.Select(binding=>binding.SourceColumnId).ToHashSet(StringComparer.Ordinal),
            ProjectSingleTargets=(singleTargets??[]).ToDictionary(binding=>binding.ColumnId,StringComparer.Ordinal),
            GlobalCrossCandidate=globalDictionary,
            PublishedSelfTreeProjectScope=globalDictionary&&parent is { SelfTreeBusinessParent:true }
        }.Compile(outputs,dependencies.Concat(extraFields).Concat(pageJoins).Concat(parent is null?[]:
                parent.AdditionalTargets.Select(item=>item.Target.ColumnName).Prepend(parent.Target.ColumnName))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        if(importColumns.Count!=extraFields.Count||importColumns.Any(column=>
            !plan.Types.TryGetValue(column.ColumnName,out var type)||type!=column.LogicalType))
            throw new NotSupportedException("Excel 逻辑条件必须落到与声明类型一致的固定字段。");
        foreach(var joined in pageJoins)plan.RequireScalarLabelOrigin(joined);
        return plan;
    }

    /// <summary>仅验证实际发布的多选页或已绑定的原复选目标；名称维护沿来源行归属。</summary>
    private static string RequireExactMultiSelection(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool storedCheckbox=false)
    {
        var field=ExactDataManageValues.Field(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString());
        var type=page.Extra.GetValueOrDefault("type").ToString();
        var storedExactParent=table.IsRongyu==1&&!storedCheckbox&&
            GlobalCrossTableTarget.StoredMultiParent(catalog,table,page,allowExact:true) is not null;
        if(field.Length==0||table.IsRongyu!=0&&!(storedCheckbox&&table.IsRongyu==1||storedExactParent)||table.IsFunctionTable!=0||table.IsView!=0||
            page.ConfigTableId!=table.Id||type!="2"&&!(storedCheckbox&&type is "" or "0" or "1")||
            page.YzProjectId!=catalog.YzProjectId||table.YzProjectId!=catalog.YzProjectId||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            throw new NotSupportedException("精确多选必须绑定本项目实际发布的非冗余多选页。");
        if(GlobalCrossTableTarget.Declared(table))_=GlobalCrossTableTarget.ExactPageParent(catalog,table,page);
        var match=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
            .SingleOrDefault(column=>column.ColumnName==field);
        if(match is null||match.IsVirtualColumn!=0||ExactDataManageValues.IsSensitiveField(field))
            throw new NotSupportedException("精确多选缺少已声明的单值匹配字段。");
        _=ExactDataManageValues.Unrestricted.ReadLogical(match.LogicalType);
        return field;
    }

    /// <summary>已发布的全局复选可从实际来源表单外键验证非冗余字典的物理父。</summary>
    private static bool IsPublishedGlobalCheckboxPhysicalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata? page,
        MultiTargetParentScope? parent,bool checkbox)=>
        checkbox&&table.IsRongyu==0&&page is not null&&GlobalCrossTableTarget.Declared(table)&&
        parent is {Logical:false}&&parent.AdditionalTargets.All(range=>!range.Logical)&&
        (GlobalCrossTableTarget.DeclaresExactPage(table,page)||IsPublishedCheckboxTarget(catalog,table,page.Id));

    /// <summary>按实际发布页解析原父参数，父列可能未在页面显示。</summary>
    private static MultiTargetParentScope? MultiParent(MetadataCatalog catalog,PageMetadata page,bool checkbox=false)
    {
        var table=catalog.ConfigTables.Single(item=>item.Id==page.ConfigTableId);
        var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        if(GlobalCrossTableTarget.Declared(table))
            return MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page,checkbox,allowExact:true)??
                GlobalCrossTableTarget.StoredMultiParent(catalog,table,page,checkbox,allowExact:true)??
                MultiTargetParentScope.CompileGlobalPage(catalog,table,syntax,checkbox);
        var selection=page.Extra.GetValueOrDefault("type").ToString()=="2";
        if((checkbox||selection)&&MultiTargetParentScope.CompileProjectSelfTreeMultiPage(catalog,table,page) is {} treeParent)
            return treeParent;
        if((checkbox||selection)&&ProjectStoredInt32Parent(catalog,table,page,syntax) is {} storedInt32)
            return storedInt32;
        if(checkbox)return IsProjectFixedMultiPage(catalog,table,page,checkboxAccount:true,allowStoredTextParent:true)||
            IsProjectExactCheckboxGlobalParent(catalog,table,page)
            ?MultiTargetParentScope.CompileCheckboxPage(catalog,table,syntax,allowGlobalParent:true,allowStoredPhysicalParents:true)
            :MultiTargetParentScope.CompileProjectCheckboxPhysicalPage(catalog,table,page)??
                MultiTargetParentScope.CompileCheckboxPage(catalog,table,syntax,allowGlobalParent:true);
        return selection
            ?MultiTargetParentScope.CompileSelectionPage(catalog,table,syntax,allowGlobalParent:true,
                allowStoredPhysicalParents:table.IsRongyu==1&&(IsProjectFixedMultiPage(catalog,table,page)||
                    IsProjectStoredExactMultiGlobalParent(catalog,table,page)))
            :MultiTargetParentScope.Compile(catalog,table,syntax);
    }

    /// <summary>范围只冻结实际依赖的控件和共享同伴，页面覆盖必须保留相同路径定义。</summary>
    private static IReadOnlyList<NonRedundantCrossTableScope> CrossMembershipBindings(MetadataCatalog catalog,TableMetadata table,
        PageMetadata page,IReadOnlySet<string> crossFields)
    {
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        var selected=columns.Where(column=>column.ControlKind=="CascadeTree"&&
            crossFields.Any(field=>CrossTableStorageColumns.ContainsPathField(column,field))).Select(column=>column.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var group in SharedCrossTableSparseSelection.CompileAll(table,columns))
            if(group.Branches.Any(branch=>selected.Contains(branch.SourceColumnId)))
                selected.UnionWith(group.Branches.Select(branch=>branch.SourceColumnId));
        if(selected.Count==0||crossFields.Any(field=>!CrossTableStorageColumns.IsLogicalPathField(table,columns,field)))
            throw new NotSupportedException("固定页面范围找不到已声明的跨表层位。");
        return columns.Where(column=>selected.Contains(column.Id)).Select(column=>
        {
            var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==column.Id)
                ?.Extra.GetValueOrDefault("controlDetail").ToString();
            // 逻辑条件按表字段及稀疏槽编译。同一存储链允许原页面使用独立的层标识。
            if(!CrossTableStorageColumns.KeepsDefinition(column.ControlDetail,overlay,allowPageRoleAliases:true,
                allowPageNames:table.IsRongyu==0))
                throw new NotSupportedException("固定页面范围不能忽略级联页覆盖引起的路径变化。");
            return CascadeLabelScope(catalog,column,overlay);
        }).ToArray();
    }

    /// <summary>共享缓存的项目内字典须沿同一发布级联及实际名称列读取。</summary>
    internal static bool ShareProjectMultiCrossName(MetadataCatalog catalog, TableMetadata target, PageMetadata baseline,
        PageMetadata alternate, string field)
    {
        try
        {
            if (baseline.YzAdminTypeId != alternate.YzAdminTypeId ||
                !CrossTableStorageColumns.PublishesProjectMultiCrossName(catalog, target, baseline, field) ||
                !CrossTableStorageColumns.PublishesProjectMultiCrossName(catalog, target, alternate, field))
                return false;
            var fields = new HashSet<string>(StringComparer.Ordinal) { field };
            var first = CrossMembershipBindings(catalog, target, baseline, fields);
            var second = CrossMembershipBindings(catalog, target, alternate, fields);
            return first.Count == second.Count && first.Zip(second).All(pair => SamePath(pair.First, pair.Second));

            bool SamePath(NonRedundantCrossTableScope left, NonRedundantCrossTableScope right)
            {
                if (left.SourceColumnId != right.SourceColumnId || left.Levels.Count != right.Levels.Count) return false;
                var layers = CrossTableStorageColumns.DictionaryLevels(
                    catalog.ConfigColumns.Single(column => column.Id == left.SourceColumnId));
                // 每层的发布页固定查询条件。名称只比较本次缓存实际读取的层位。
                return layers.Count == left.Levels.Count && layers.Select((layer, index) =>
                    left.Levels[index].PageId == right.Levels[index].PageId &&
                    (layer.Prefix + "_name" != field || string.Equals(left.Levels[index].NameField,
                        right.Levels[index].NameField, StringComparison.OrdinalIgnoreCase))).All(same => same);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            return false;
        }
    }

    /// <summary>在原业务页上复核直接级联联接；实时投影只能沿真实槽位及同页共享分支读取。</summary>
    internal static bool TryRequireRootCrossJoinProjection(MetadataCatalog catalog,TableMetadata table,ColumnMetadata output)
    {
        if(table is not {IsRongyu:0,IsView:0,IsFunctionTable:0}||!CrossFlag(output,"isJoinColumn")||
            RelationStorageColumns.ReadJoinPath(output).Split('.') is not [var prefix,var member]||
            !MetadataValidation.IsIdentifier(member))return false;
        var slots=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id&&column.ControlKind=="CascadeTree"&&
                column.IsVirtualColumn==0&&!CrossFlag(column,"isJoinColumn"))
            .SelectMany(CrossTableStorageColumns.DictionaryLevels)
            .Where(level=>!output.ColumnName.Equals(level.Prefix+"_name",StringComparison.OrdinalIgnoreCase)&&
                CrossTableStorageColumns.MatchesJoinLayer(prefix,level.Prefix))
            .Select(level=>level.Prefix+"_id").ToHashSet(StringComparer.Ordinal);
        if(slots.Count==0)return false;
        if(slots.Count!=1)throw new InvalidOperationException("联接字段未对应唯一的级联层位。");

        var mappedPages=catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==output.Id)
            .Select(field=>field.ConfigPageId).ToHashSet(StringComparer.Ordinal);
        var pages=catalog.ConfigPages.Where(page=>mappedPages.Contains(page.Id)&&page.ConfigTableId==table.Id).ToArray();
        if(pages.Length==0)throw new NotSupportedException("实时级联联接缺少实际来源页。");
        foreach(var page in pages)
        {
            var bindings=CrossMembershipBindings(catalog,table,page,slots);
            var plan=CompileProjectPage(catalog,table.Id,[output.ColumnName],[],bindings,[]);
            if(plan.Types[output.ColumnName]!=output.LogicalType)
                throw new InvalidOperationException("联接结果类型与字段配置不一致。");
            plan.RequireScalarLabelOrigin(output.ColumnName);
        }
        return true;
    }

    /// <summary>发现实际多值控件绑定的目标名称，普通非关联输出仍使用原读取计划。</summary>
    private static IEnumerable<(TableMetadata? Source,TableMetadata Table,string Field,ColumnMetadata Relation,
        PageMetadata? SourcePage,PageMetadata? NamePage)> DeclaredMultiNameTargets(MetadataCatalog catalog)
    {
        foreach(var relation in catalog.ConfigColumns.Where(column=>column.ControlKind is "MultiSelectPage" or "MultiCheckBoxDatabase"))
        {
            (TableMetadata? Source,TableMetadata Table,string Field,ColumnMetadata Relation,PageMetadata? DefaultPage)? result=null;
            try
            {
                var definition=Definition(relation);
                // 维护目录也按原主键写法查找真实字段，以保留已发布字典的范围条件。
                var field=SelectionControlDetail.NormalizeNameField(Value(definition,"nameField"));
                if(field.Length==0)field="name";
                var pageId=MultiPageId(definition);
                if(pageId.Length==0)pageId=Text(relation,"linkConfigPageId");
                var tableId=MultiDefinitionId(definition,"tableId");
                if(tableId.Length==0)tableId=relation.LinkConfigTableId;
                if(tableId.Length==0&&pageId.Length>0)tableId=catalog.ConfigPages.SingleOrDefault(page=>page.Id==pageId)?.ConfigTableId??"";
                var tableName=Value(definition,"table");
                if(tableName.Length==0)tableName=Text(relation,"joinTable");
                if(tableName.Length==0&&relation.ColumnName.EndsWith("_ids",StringComparison.Ordinal))tableName=relation.ColumnName[..^4];
                var target=catalog.ConfigTables.SingleOrDefault(table=>tableId.Length>0?table.Id==tableId:table.TableName==tableName);
                if(target is null)continue;
                var source=catalog.ConfigTables.SingleOrDefault(table=>table.Id==relation.ConfigTableId);
                var resolvedDefaultPage=MultiTargetNamePage(catalog,target,relation);
                if(target.IsRongyu!=0&&resolvedDefaultPage is null)
                {
                    // 物理字典的实时名称需要保留实际默认页和备用页，持久副本仍沿原编译入口。
                    if(source is {IsRongyu:0}&&GlobalCrossTableTarget.Declared(target))
                        resolvedDefaultPage=GlobalMultipleRelationTarget.Require(catalog,source,relation,target).Page;
                    else if(source is {IsRongyu:1}&&relation.ControlKind=="MultiSelectPage"&&GlobalCrossTableTarget.Declared(target)&&
                        GlobalMultipleRelationTarget.RequireCached(catalog,source,relation,target) is {UsesStoredStaticPage:true} proof&&
                        GlobalCrossTableTarget.DeclaresExactMulti(target,proof.Page))
                    {
                        // 静态精确字典需要随名称副本保留真实发布页，但仍沿物理传播编译。
                        resolvedDefaultPage=proof.Page;
                    }
                    else if(!(relation.ControlKind=="MultiCheckBoxDatabase"&&source is {IsFunctionTable:1}&&
                        !GlobalCrossTableTarget.Declared(target))&&
                        !(relation.ControlKind=="MultiSelectPage"&&source is {IsRongyu:0}&&!GlobalCrossTableTarget.Declared(source)&&
                        catalog.ConfigPages.SingleOrDefault(page=>page.Id==pageId&&page.ConfigTableId==target.Id) is {} original&&
                        IsProjectOnlyStoredMultiSelectPage(catalog,target,original)))continue;
                }
                result=(source,target,field,relation,resolvedDefaultPage);
            }
            catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
            {
                // 无效控件不改变无关页面的读取权限。
            }
            if(result is not {} candidate)continue;
            var (owner,table,name,column,defaultPage)=candidate;
            yield return (owner,table,name,column,null,defaultPage);
            if(owner is null)continue;

            var global=GlobalCrossTableTarget.Declared(table);
            var globalSelection=global&&table.IsRongyu is 0 or 1;
            var functionCheckbox=column.ControlKind=="MultiCheckBoxDatabase"&&owner is {IsFunctionTable:1}&&!global;
            var cachedGlobalSelection=owner.IsRongyu==1&&global&&table.IsRongyu==0&&
                column.ControlKind=="MultiSelectPage";
            var cachedProjectSelection=owner is { IsRongyu: 1, IsFunctionTable: 0, IsView: 0 }&&
                !GlobalCrossTableTarget.Declared(owner)&&!global&&table.IsRongyu==0;
            if(!functionCheckbox&&!cachedGlobalSelection&&!cachedProjectSelection&&(owner is not {IsRongyu:0}||
                !globalSelection&&(GlobalCrossTableTarget.Declared(owner)||global)))
                continue;
            foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId==owner.Id&&
                (page.YzProjectId.Length==0||page.YzProjectId==catalog.YzProjectId)))
            {
                var actual=DeclaredMultiPageOverride(catalog,table,name,column,sourcePage,cachedGlobalSelection);
                var selected=actual?.Page??defaultPage;
                if(functionCheckbox&&table.IsRongyu==1&&defaultPage is null&&
                    (selected is null||!IsProjectExactCheckboxGlobalParent(catalog,table,selected)))continue;
                var display=actual?.Name??name;
                // 冗余项目保留同页简称及已证明可以共用名称缓存的备用页。
                if(cachedProjectSelection&&(actual is null||selected is null||defaultPage is null||
                    !CrossTableStorageColumns.PublishesProjectMultiCrossName(catalog,table,selected,display)||
                    selected.Id!=defaultPage.Id&&(display!=name||
                        !ShareProjectMultiCrossName(catalog,table,defaultPage,selected,display))))continue;
                if(selected is not null&&(selected.Id!=defaultPage?.Id||display!=name||
                    HasCompoundMultiSelectSource(catalog,owner,sourcePage,column,selected)))
                    yield return (owner,table,display,column,sourcePage,selected);
            }
        }
    }

    /// <summary>只保留由普通非冗余来源页证明的多选父范围，无效配置仍由发布门禁报告。</summary>
    private static bool HasCompoundMultiSelectSource(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata relation,PageMetadata targetPage)
    {
        if(relation.ControlKind!="MultiSelectPage"||owner.IsRongyu!=0)return false;
        try
        {
            return MultiParent(catalog,targetPage)?.Source(catalog,owner,relation,sourcePage).AdditionalColumns.Count>0;
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            return false;
        }
    }

    /// <summary>冻结实际候选页和该页选择的多值关系名称。</summary>
    private static (PageMetadata Page,string Name)? DeclaredMultiPageOverride(MetadataCatalog catalog,TableMetadata target,string name,
        ColumnMetadata relation,PageMetadata sourcePage,bool cachedGlobalSelection=false)
    {
        try
        {
            var field=catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==sourcePage.Id&&
                item.ConfigColumnId==relation.Id);
            if(field is null)return null;
            var overlay=field.Extra.GetValueOrDefault("controlDetail").ToString();
            var kind=field.Extra.GetValueOrDefault("controlKind").ToString();
            if(string.IsNullOrWhiteSpace(overlay)||kind.Length>0&&kind!=relation.ControlKind)return null;
            if(GlobalCrossTableTarget.Declared(target))
            {
                var source=catalog.ConfigTables.Single(table=>table.Id==sourcePage.ConfigTableId);
                if(cachedGlobalSelection)
                {
                    // 物理多选副本只冻结与表级字典同页、并由当前来源页声明的级联简称。
                    var linked=Text(relation,"linkConfigPageId");
                    var effective=SelectionControlDetail.Resolve(relation.ControlDetail,overlay,linked);
                    var dictionary=catalog.ConfigPages.SingleOrDefault(page=>page.Id==effective.PageId&&page.ConfigTableId==target.Id);
                    if(dictionary is null||GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,target,dictionary,effective.NameField) is not {} label)
                        return null;
                    var proof=GlobalMultipleRelationTarget.RequireCachedName(catalog,source,relation,target,label,sourcePage);
                    return(proof.Page,proof.Name.ColumnName);
                }
                var actual=GlobalMultipleRelationTarget.RequirePage(catalog,source,relation,target,sourcePage);
                return (actual.Page,actual.Name.ColumnName);
            }
            var linkedPage=Text(relation,"linkConfigPageId");
            if(relation.ControlKind=="MultiSelectPage")
            {
                var baseline=SelectionControlDetail.Resolve(relation.ControlDetail,null,linkedPage);
                var effective=SelectionControlDetail.Resolve(relation.ControlDetail,overlay,linkedPage);
                if(!baseline.MatchesTarget(relation,effective,target))return null;
                var published=catalog.ConfigPages.SingleOrDefault(page=>page.ConfigTableId==target.Id&&page.Id==effective.PageId&&
                    (page.YzProjectId.Length==0||page.YzProjectId==catalog.YzProjectId)&&
                    page.Extra.GetValueOrDefault("type").ToString()=="2");
                if(published is null)return null;
                if(effective.NameField!=baseline.NameField)
                {
                    // 名称与范围从同一发布页取得，避免备用页按默认名称跳过账号及联接条件。
                    var labels=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
                    var original=labels.SingleOrDefault(column=>column.ColumnName==baseline.NameField);
                    var display=labels.SingleOrDefault(column=>column.ColumnName==effective.NameField);
                    var storage=MetadataStoragePolicy.ForTable(catalog,target);
                    var owner=catalog.ConfigTables.Single(table=>table.Id==relation.ConfigTableId);
                    var defaultDictionary=catalog.ConfigPages.SingleOrDefault(page=>page.ConfigTableId==target.Id&&page.Id==baseline.PageId);
                    var originalCross=defaultDictionary is not null&&
                        CrossTableStorageColumns.PublishesProjectMultiCrossName(catalog,target,defaultDictionary,baseline.NameField);
                    var displayCross=CrossTableStorageColumns.PublishesProjectMultiCrossName(catalog,target,published,effective.NameField);
                    if(original is null||display is null||
                        !originalCross&&!IsProjectMultiLabel(owner,relation,target,storage,original)&&
                        !(defaultDictionary is not null&&ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog,target,defaultDictionary,original))||
                        !displayCross&&(!IsProjectMultiLabel(owner,relation,target,storage,display)&&
                            !ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog,target,published,display)||
                            !MySqlPublishedRelationCondition.CheckboxLabelPublished(catalog,published.Id,display.Id)))return null;
                }
                return (published,effective.NameField);
            }

            var checkboxBase=DatabaseCheckboxDefinition.Parse(relation.ControlDetail);
            var checkboxEffective=checkboxBase.WithPageOverride(overlay);
            var definition=checkboxEffective.ReadDefinition(relation);
            var tableId=MultiDefinitionId(definition,"tableId");
            var tableName=Value(definition,"table");
            var nameOverride=Value(definition,"nameField");
            if(tableId.Length>0&&tableId!=target.Id||tableName.Length>0&&tableName!=target.TableName)return null;
            var pageId=MultiPageId(definition);
            if(pageId.Length==0)pageId=linkedPage;
            var selected=catalog.ConfigPages.SingleOrDefault(page=>page.ConfigTableId==target.Id&&page.Id==pageId&&
                (page.YzProjectId.Length==0||page.YzProjectId==catalog.YzProjectId));
            if(selected is null)return null;
            if(nameOverride.Length==0||nameOverride.Equals(name,StringComparison.OrdinalIgnoreCase))return (selected,name);
            var checkboxOwner=catalog.ConfigTables.Single(table=>table.Id==relation.ConfigTableId);
            return ProjectCheckboxDisplayOverride(catalog,checkboxOwner,relation,target,selected,checkboxBase,checkboxEffective) is {} displayName
                ?(selected,displayName):null;
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            // 无效的页级定义由原控件发布门禁报告，不能使其他目标页取得额外范围。
            return null;
        }
    }

    /// <summary>复用固定跨表读取资格，保留每级的唯一可读页、物理条件及原项目范围。</summary>
    private static NonRedundantCrossTableScope CascadeLabelScope(MetadataCatalog catalog,ColumnMetadata source,string? overlay=null)
    {
        using var effective = string.IsNullOrWhiteSpace(overlay) ? null : JsonDocument.Parse(overlay);
        var levels=(effective?.RootElement??Definition(source)).GetProperty("levels").EnumerateArray().ToArray();
        var originalLevels = effective is null ? [] : CrossTableStorageColumns.DictionaryLevels(source);
        var scopes=new List<NonRedundantCrossTableTargetScope>();
        for(var index=0;index<levels.Length;index++)
        {
            var level=levels[index];
            var target=catalog.ConfigTables.Single(table=>table.TableName==Value(level,"table"));
            var name=CrossLevelName(level);
            var parent=index==0?"":Value(level,"parentField");
            string? boundPageId = null;
            if (index < originalLevels.Count && !originalLevels[index].NameField.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                // 固定条件和逻辑路径读取还原同一表级候选页，不能按简称重新搜索字典。
                var fields = RelationStorageColumns.Expand(target,
                    catalog.ConfigColumns.Where(column => column.ConfigTableId == target.Id));
                var original = fields.SingleOrDefault(column =>
                    column.ColumnName.Equals(originalLevels[index].NameField, StringComparison.OrdinalIgnoreCase));
                var display = fields.SingleOrDefault(column => column.ColumnName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (original is null || display is null ||
                    CrossTableStorageColumns.DictionaryNameOverridePage(catalog, target, original, display, parent) is not { } bound)
                    throw new NotSupportedException("跨表页面名称须在原表级使用的同一字典页开放。");
                boundPageId = bound.Id;
            }
            var (page,condition)=CascadeLabelPage(catalog,target,name,parent,allowSelfTree:true,implicitPrimaryLabel:true,
                boundPageId:boundPageId);
            scopes.Add(new(page.Id,condition){NameField=name});
        }
        return new(source.Id,scopes.ToArray());
    }

    /// <summary>自树和跨表候选沿目标页验证固定联接。全局及项目内字典分别执行已发布的范围。</summary>
    internal static IReadOnlySet<string> PublishedCascadeJoinedFields(MetadataCatalog catalog,TableMetadata target,PageMetadata page)=>
        GlobalCrossTableTarget.Declared(target)?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,target,page):
            ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,target,page);

    /// <summary>按原级联选择唯一读页，再用实际发布字段编译账号及固定条件。</summary>
    internal static (PageMetadata Page,FixedConditionSqlPlan? Condition) CascadeLabelPage(
        MetadataCatalog catalog, TableMetadata target, string name, string parent,bool allowSelfTree=false,bool implicitPrimaryLabel=false,
        string? boundPageId=null)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var nameColumn=columns.Single(column=>string.Equals(column.ColumnName,name,StringComparison.OrdinalIgnoreCase));
        var parentColumn=parent.Length==0?null:columns.Single(column=>string.Equals(column.ColumnName,parent,StringComparison.OrdinalIgnoreCase));
        // 主键是业务页已有的投影，级联仍按实际字典核对父字段和发布范围。
        var exposesPrimary = implicitPrimaryLabel &&
            CrossTableStorageColumns.IsImplicitDictionaryPrimaryLabel(catalog, target, nameColumn, storage);
        var required = new[] { exposesPrimary ? null : nameColumn, parentColumn }
            .OfType<ColumnMetadata>().Select(column => column.Id).ToArray();
        var allFields=columns.Select(column=>column.ColumnName).ToArray();
        var candidates=catalog.ConfigPages.Where(page=>page.ConfigTableId==target.Id&&page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length==0&&
            (boundPageId is null||page.Id==boundPageId)&&
            required.All(id=>catalog.ConfigPageColumns.Any(column=>column.ConfigPageId==page.Id&&column.ConfigColumnId==id&&
                ((column.Extra.ContainsKey("isInGrid")?CrossFlag(column,"isInGrid"):column.IsShow==1) ||
                (column.Extra.ContainsKey("isInEdit")?CrossFlag(column,"isInEdit"):column.IsEdit==1)))))
            .Select(page=>(Page:page,Syntax:FixedConditionPlan.Compile(page.WhereSql,allFields)))
            .Where(item=>!item.Syntax.Variables.Any(variable=>variable.Equals("parentId",StringComparison.OrdinalIgnoreCase)||variable.Equals("parent_id",StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if(candidates.Length!=1)throw new NotSupportedException("级联多值名称要求每级唯一且无父参数的可读页面。");
        var (chosen,syntax)=candidates[0];
        var treeNames=allowSelfTree?SelfTreeConditionFields(catalog,target,chosen,columns,syntax.Fields):null;
        var scopedFields=target.IsRongyu==1?GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,chosen):
            PublishedCascadeJoinedFields(catalog,target,chosen);
        return(chosen,CascadeScopeCondition(target,storage,columns,syntax,selfTreeFields:treeNames,joinedFields:scopedFields));
    }

    /// <summary>固定页条件保留实际类型与原账号等值，只有已声明逻辑路径可以引用非物理层位。</summary>
    private static FixedConditionSqlPlan? CascadeScopeCondition(TableMetadata target,MetadataStoragePlan storage,
        IReadOnlyList<ColumnMetadata> columns,FixedConditionPlan syntax,ColumnMetadata? multiParent=null,
        IReadOnlySet<string>? selfTreeFields=null,IReadOnlySet<string>? additionalParents=null,IReadOnlySet<string>? joinedFields=null)
    {
        var terms=syntax.Terms.Where(term=>!IsProjectScope(term)&&!((multiParent?.ColumnName==term.Field||additionalParents?.Contains(term.Field)==true)&&
            term.Values.Count==1&&term.Values[0].Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(term.Values[0].Text))).ToArray();
        if(terms.Length==0)return null;
        var physical=columns.Where(column=>GlobalPhysicalRelationValue.IsScalar(storage,target,column))
            .ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.OrdinalIgnoreCase);
        foreach(var term in terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)))
            if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||term.Field=="yz_project_id"||
                CrossTableStorageColumns.IsLogicalPathField(target,columns,term.Field)||selfTreeFields?.Contains(term.Field)==true||!AccountConditionVariables.IsPageField(term.Values[0].Text,term.Field)||
                !physical.TryGetValue(term.Field,out var type)||type is not("int32" or "int64" or "string"))
                throw new NotSupportedException("级联多值名称只允许原账号字段的物理等值范围。");
        var types=new Dictionary<string,string>(physical,StringComparer.OrdinalIgnoreCase);
        foreach(var column in columns.Where(column=>CrossTableStorageColumns.IsLogicalPathField(target,columns,column.ColumnName)||
            selfTreeFields?.Contains(column.ColumnName)==true||joinedFields?.Contains(column.ColumnName)==true))
            types.TryAdd(column.ColumnName,column.LogicalType);
        var condition=FixedConditionPlan.Compile(string.Join(" AND ",terms.Select(term=>term.ToDefinition())),types.Keys);
        return FixedConditionSqlPlan.Compile(condition,types);
    }

    /// <summary>项目等值由同一物理范围生成，不在内部候选再绑定请求字段。</summary>
    private static bool IsProjectScope(FixedConditionTerm term)=>term.Field=="yz_project_id"&&
        term.Comparison==FixedConditionComparison.Equal&&term.Values.Count==1&&
        term.Values[0].Kind==FixedConditionValueKind.Variable&&
        term.Values[0].Text.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase);

    private static bool CrossFlag(MetadataRecord column,string key)=>column.Extra.TryGetValue(key,out var flag)&&
        (flag.ValueKind==System.Text.Json.JsonValueKind.True||flag.ToString()=="1");

    private sealed partial class Builder
    {
        private readonly string? cascadeLabelField;
        private readonly HashSet<string> cascadeLabelOutputs=new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> cascadeLabelPages=new(StringComparer.Ordinal);
        private HashSet<string>? declaredMultiLabelFields;
        private readonly CascadeCacheOwner? cascadeCacheOwner;
        private readonly HashSet<string> cascadeCacheOwnerFields=new(StringComparer.Ordinal);

        /// <summary>递归父页会叠加多层别名，长参数前缀压缩后仍按原作用域稳定区分。</summary>
        private static string ConditionParameterPrefix(string prefix)=>prefix.Length<=64?prefix:
            "mt_scope_"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(prefix)))[..32];

        /// <summary>读候选绑定请求账号。重算缓存绑定来源记录的物理归属，两条路径复用同一候选条件。</summary>
        private string CascadeLabelCondition(TableMetadata target,PageMetadata page,FixedConditionSqlPlan condition,string alias,string prefix,
            CascadeCacheOwner? cacheOwner=null,bool globalProjectScope=false)
        {
            prefix=ConditionParameterPrefix(prefix);
            if((cacheOwner??cascadeCacheOwner) is {} owner&&condition.Variables.Count>0)
            {
                var proof=AccountScopedCrossCache.Compile(catalog,owner.Table,target,page,owner.GlobalTreeSource,
                    globalSingleSource:owner.GlobalSingleSource,allowStoredPageCaches:target.IsRongyu==1,globalMultiProject:globalProjectScope);
                cascadeCacheOwnerFields.UnionWith(proof.Ownership.Select(binding=>binding.Source.ColumnName));
                return AccountCacheScope(proof,target,alias,owner.Alias,render:true,owner.Table,prefix);
            }
            var clause=condition.RenderAccountProjection(new MySqlDatabaseProvider(),prefix,field=>
            {
                Use(target,Column(target,field));
                Touch(alias,field);
                return alias+"."+Q(field);
            });
            foreach(var pair in clause.Parameters)crossConstants.Add(pair.Key,pair.Value);
            return clause.Sql;
        }

        internal IReadOnlySet<string> MultiImportFields { get; init; }=new HashSet<string>(StringComparer.Ordinal);
        internal IReadOnlySet<string> MultiImportCrossFields { get; init; }=new HashSet<string>(StringComparer.Ordinal);
        internal IReadOnlySet<string> AdditionalCheckboxLabels { get; init; }=FrozenSet<string>.Empty;
        private readonly Dictionary<string,HashSet<(string Alias,string Field)>> joinedCascadeDependencies=new(StringComparer.Ordinal);
        private HashSet<(string Alias,string Field)>? activeJoinedCascadeDependencies;

        /// <summary>精确名称和 Excel 固定条件都可读取已证明的级联表达式。</summary>
        private bool AllowsCascadeLabel(TableMetadata table,string alias)
        {
            if(multiLabel&&(output==cascadeLabelField||MultiImportFields.Contains(output)||
                table.Id==root.Id&&alias==rootAlias&&AdditionalCheckboxLabels.Contains(output)))return true;
            if(matching||refreshFields is not null||table.Id==root.Id&&alias==rootAlias)return false;
            declaredMultiLabelFields??=DeclaredMultiNameTargets(catalog).Where(item=>item.Table.Id==root.Id)
                .Select(item=>item.Field).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return declaredMultiLabelFields.Contains(output);
        }

        /// <summary>从中间行的完整路径还原名称或标识，回填按持有副本的行绑定范围。</summary>
        private (string Sql,string Type)? TryCascadeProjection(TableMetadata table,string owner,ColumnMetadata column,
            CascadeCacheOwner? singleCacheOwner)
        {
            var field=column.ColumnName;
            var importPath=table.Id==root.Id&&owner==rootAlias&&MultiImportCrossFields.Contains(field);
            var joinedPath=!multiLabel&&!matching&&owner!=rootAlias&&
                !GlobalCrossTableTarget.Declared(table)&&!GlobalCrossTableTarget.Declared(root);
            // 全局层名只在已经绑定的单值关系别名上读取，缓存写回沿同一冻结页计算。
            var publishedGlobalPage=!multiLabel&&!matching&&owner!=rootAlias&&GlobalCrossTableTarget.Declared(table)&&
                field.EndsWith("_name",StringComparison.Ordinal)&&
                (crossNameSourcePages.GetValueOrDefault(owner)??singleCachePages.GetValueOrDefault(owner)) is {} candidate&&
                CrossTableStorageColumns.PublishesPageField(catalog,table,candidate,field)?candidate:null;
            var joinedId=joinedPath&&field.EndsWith("_id",StringComparison.Ordinal)&&column.LogicalType is "string" or "int64";
            if(table.IsRongyu!=0||column.IsVirtualColumn!=0||ExactDataManageValues.IsSensitiveField(field)||
                !importPath&&!joinedId&&(column.LogicalType!="string"||storage[table.Id].IsPhysical(column)||!field.EndsWith("_name",StringComparison.Ordinal)))
                return null;
            var control=columns[table.Id].Values.FirstOrDefault(item=>item.ControlKind=="CascadeTree"&&
                (CrossTableStorageColumns.ContainsPathField(item,field)||IsSelfTreeLabel(item,field)));
            if(control is null)return null;
            var selfTree=IsSelfTreeLabel(control,field);
            var joined=!selfTree&&(joinedPath||publishedGlobalPage is not null);
            if(!joined&&!AllowsCascadeLabel(table,owner))return null;
            if(selfTree)
            {
                var leaf=SelfTreeLabelExpression(table,owner,control,column);
                cascadeLabelOutputs.Add(output);
                return(leaf,"string");
            }
            // 多值读取已绑定实际字典页，级联名称也须从该页还原。当前读和来源行缓存复用此投影。
            var publishedPage=multiLabel&&table.Id==root.Id&&owner==rootAlias&&
                (SelectedMultiPage??MultiNamePathPage) is {} dictionary&&
                CrossTableStorageColumns.PublishesPageField(catalog,table,dictionary,field)
                ?dictionary:publishedGlobalPage;
            var group=SharedCrossGroup(table,control.Id);
            var cacheOwner=joined?(singleCacheOwner??(refreshFields is null?null:new CascadeCacheOwner(root,rootAlias))):null;
            if(!joined||!trackReverse)
                return CompileCrossCascadeProjection(table,owner,control,group,field,joined,cacheOwner,publishedPage);

            // 同一路径可以供应多个名称副本。复用联接时为当前副本补齐整条路径的反查字段。
            var key=CrossValueKey(owner,group?.Branches[0].SourceColumnId??control.Id,joined,cacheOwner);
            if(joinedCascadeDependencies.TryGetValue(key,out var existing))
            {
                foreach(var dependency in existing)Touch(dependency.Alias,dependency.Field);
                return CompileCrossCascadeProjection(table,owner,control,group,field,joined,cacheOwner,publishedPage);
            }
            var parent=activeJoinedCascadeDependencies;
            var captured=new HashSet<(string Alias,string Field)>();
            activeJoinedCascadeDependencies=captured;
            try
            {
                var expression=CompileCrossCascadeProjection(table,owner,control,group,field,joined,cacheOwner,publishedPage);
                joinedCascadeDependencies.Add(key,captured);
                parent?.UnionWith(captured);
                return expression;
            }
            finally{activeJoinedCascadeDependencies=parent;}
        }

        /// <summary>中间路径无效时返回空值，继续联接时只使用已证明的实际目标键。</summary>
        private (string Sql,string Type) CompileCrossCascadeProjection(TableMetadata table,string owner,ColumnMetadata control,
            SharedCrossTableSparseSelection? group,string field,bool joined,CascadeCacheOwner? cacheOwner,PageMetadata? publishedPage)
        {
            var published=publishedPage is null?null:CrossMembershipBindings(catalog,table,publishedPage,
                new HashSet<string>(StringComparer.Ordinal){field}).ToDictionary(binding=>binding.SourceColumnId,StringComparer.Ordinal);
            if(publishedPage is not null)cascadeLabelPages.Add(publishedPage.Id);
            NonRedundantCrossTableScope Binding(ColumnMetadata member)=>published is null
                ?CascadeLabelScope(catalog,member):published[member.Id];
            (string Sql,string Type) expression;
            string[] controls;
            if(group is null)
            {
                var binding=Binding(control);
                cascadeLabelPages.UnionWith(binding.Levels.Select(level=>level.PageId));
                var selection=CrossTableSparseSelection.Compile(table,control.Id,columns[table.Id].Values);
                expression=CrossValue(table,owner,control,selection,binding,field,labelPath:true,scopeOnly:joined,
                    cacheOwner:cacheOwner,joinedLabel:joined);
                controls=[control.Id];
            }
            else
            {
                controls=group.Branches.Select(branch=>branch.SourceColumnId).ToArray();
                var bindings=joined?new Dictionary<string,NonRedundantCrossTableScope>(StringComparer.Ordinal):crossTables;
                foreach(var controlId in controls)
                {
                    var member=columns[table.Id].Values.Single(item=>item.Id==controlId);
                    var binding=Binding(member);
                    cascadeLabelPages.UnionWith(binding.Levels.Select(level=>level.PageId));
                    bindings[member.Id]=binding;
                }
                expression=SharedCrossValue(table,owner,group,field,labelPath:true,scopedBindings:joined?bindings:null,
                    cacheOwner:cacheOwner,joinedLabel:joined);
            }
            var projections=joined?scopedCrossProjections:crossProjections;
            var validity=string.Join(" AND ",controls.Select(controlId=>"("+projections[CrossValueKey(owner,controlId,joined,cacheOwner)].Validity+")"));
            var sql="CASE WHEN "+validity+" THEN "+expression.Sql+" END";
            if(joined&&field.EndsWith("_id",StringComparison.Ordinal))
            {
                var keyScope=controls.Select(controlId=>joinedCrossOrigins.GetValueOrDefault(
                    (CrossValueKey(owner,controlId,joined,cacheOwner),field)))
                    .OfType<PublishedRelationKey>().Distinct().Single();
                return BindPublishedRelationKey((sql,expression.Type),keyScope.Origin,keyScope.CrossProjectScope);
            }
            cascadeLabelOutputs.Add(output);
            return(sql,expression.Type);
        }
    }
}
