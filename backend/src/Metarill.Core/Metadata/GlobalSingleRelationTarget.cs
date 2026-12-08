using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
namespace Metarill.Core.Metadata;

public sealed record GlobalSingleRelationPlan(PageMetadata Page,ColumnMetadata Name)
{
    /// <summary>此目标页必须通过完整自树路径执行条件，不能回退到物理列查询。</summary>
    public bool ScopedSelfTree { get; init; }
    /// <summary>跨表范围须以完整的稀疏路径还原实际层位。</summary>
    public bool ScopedCrossTable { get; internal init; }
    /// <summary>纯物理的账号条件同样必须按已发布页绑定。</summary>
    public bool ScopedAccount { get; internal init; }
    /// <summary>原单值使用实际发布页的固定范围；有账号条件时继续按来源行归属维护。</summary>
    public bool FixedSelectionPage { get; internal init; }
    /// <summary>物理常量可直接由原父记录查询执行，无需构造动态候选计划。</summary>
    public bool FixedPhysicalConstantPage { get; internal init; }
    /// <summary>单选页已明确要求当前项目，实时名称必须沿实际字典行归属读取。</summary>
    public bool ProjectSelectionPage { get; internal init; }
    /// <summary>名称读取和维护从来源行取得持久父键，候选才使用实际父参数。</summary>
    public MultiTargetParentScope? Parent { get; internal init; }
    /// <summary>来源父键的存储方式及其实际页面由同一发布计划证明。</summary>
    public MultiSourceParent? SourceParent { get; internal init; }
    public MultiTargetParentScope? PhysicalParent=>Parent is {Logical:false}?Parent:null;
    public MultiTargetParentScope? AccountParent=>ScopedAccount?PhysicalParent:null;
    /// <summary>已发布单选使用实际物理父键，名称读取不依赖账号条件是否存在。</summary>
    public bool ScopedPhysicalSelectionParent=>PhysicalParent is not null&&Page.Extra.GetValueOrDefault("type").ToString()=="1";
    public bool ScopedJoinedPage { get; internal init; }
    public bool ScopedLogicalPage=>ScopedSelfTree||ScopedCrossTable||ScopedJoinedPage;
    /// <summary>候选、名称联接和回填均须执行该页的实际范围。</summary>
    public bool RequiresScopedPage=>ScopedLogicalPage||ScopedAccount||FixedSelectionPage||ScopedPhysicalSelectionParent;

    /// <summary>同一物理副本的各来源页必须使用等价的下拉附加条件。</summary>
    public FixedConditionPlan? CacheControl { get; internal init; }

    /// <summary>名称联接的中间页面及其控件范围也参与副本重算。</summary>
    internal bool NestedCacheScope { get; init; }

    /// <summary>页面或控件条件决定副本可见性，由统一维护计划重算。</summary>
    public bool RequiresScopedCache=>RequiresScopedPage||NestedCacheScope||CacheControl is {Terms.Count:>0}||
        UsesListPageScope&&!string.IsNullOrWhiteSpace(Page.WhereSql);

    /// <summary>全局下拉有同实体的替代页面绑定，读取和副本均须使用实际页。</summary>
    public bool AlternateListPage { get; internal init; }

    internal bool PageOnlyList { get; init; }
    internal bool StoredListAccount { get; init; }
    internal bool FixedListPage { get; init; }

    /// <summary>固定下拉按实际页面解析目标实体或选择替代页时，该页条件贯穿候选、名称读取和维护。</summary>
    public bool UsesListPageScope => AlternateListPage || PageOnlyList || StoredListAccount || FixedListPage;

    /// <summary>同一实体有多个有效单选目标时，每个来源页包括默认页都必须冻结实际选择。</summary>
    public bool UsesSelectionPageScope { get; internal init; }

    /// <summary>已证明共用表级名称副本的备用发布页，重载维护目录时保留其范围。</summary>
    public IReadOnlyList<string> AlternateCachePageIds { get; internal init; } = [];
}

/// <summary>普通单值全局关系的静态证明，目标和页面必须来自同一明确发布目录。</summary>
public static class GlobalSingleRelationTarget
{
    /// <summary>独立父级要求真实行项目与物理外键。非冗余精确业务页的当前项目也可由运行时固定绑定。</summary>
    public static bool HasIndependentProjectParentPage(MetadataCatalog catalog,TableMetadata source,PageMetadata page)=>
        IndependentParentColumn(catalog,source,page,rowProject:true) is not null;

    /// <summary>纯全局业务页可沿独立物理父键验证已发布范围，冗余来源保留简单 List 的原合并路径。</summary>
    public static bool HasIndependentGlobalParentPage(MetadataCatalog catalog,TableMetadata source,PageMetadata page)
    {
        if(HasIndependentProjectParentPage(catalog,source,page))return true;
        if(page.Extra.GetValueOrDefault("type").ToString() is not ("" or "0")||
            IndependentParentColumn(catalog,source,page,rowProject:false) is not {} foreign)return false;
        var target=MultiTargetParentScope.DeclaredPhysicalParent(catalog,foreign)!;
        var proof=source.IsRongyu==0?Require(catalog,source,foreign,target,page):RequireCached(catalog,source,foreign,target);
        return source.IsRongyu==0||proof.Parent is not null||proof.ScopedLogicalPage||proof.ScopedAccount||
            proof.FixedSelectionPage&&foreign.ControlKind=="SelectPage"||
            GlobalCrossTableTarget.DeclaresExactPage(target,proof.Page)||
            ProjectScopedSingleRelationTarget.ControlScope(catalog,source,foreign,target,page).Terms.Count>0;
    }

    /// <summary>真实行项目和纯全局发布是两种来源证明；虚拟或派生项目列不能充当任一证明。</summary>
    private static ColumnMetadata? IndependentParentColumn(MetadataCatalog catalog,TableMetadata source,PageMetadata page,bool rowProject)
    {
        if(source is not {IsRongyu:0 or 1,IsView:0,IsFunctionTable:0}||!GlobalCrossTableTarget.Declared(source)||
            page.ConfigTableId!=source.Id||source.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId)
            return null;
        var storage=MetadataStoragePolicy.ForTable(catalog,source);
        var sourceColumns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id).ToArray();
        var project=sourceColumns.SingleOrDefault(column=>column.ColumnName=="yz_project_id");
        if(rowProject?(project is not {LogicalType:"int64" or "string"}||!GlobalPhysicalRelationValue.IsScalar(storage,source,project)):project is not null)
            return null;
        var columns=RelationStorageColumns.Expand(source,sourceColumns);
        var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        var parents=condition.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
            MultiTargetParentScope.IsParameter(value.Text))).ToArray();
        // 原精确业务页的普通读取、写入和附件都按当前项目绑定真实物理列。显式条件仍按声明验证。
        var implicitProjectScope=rowProject&&source.IsRongyu==0&&(page.Extra.GetValueOrDefault("type").ToString() is "" or "0")&&
            GlobalCrossTableTarget.DeclaresExactSingle(source,page)&&!condition.Fields.Contains("yz_project_id");
        if(parents is not [{Comparison:FixedConditionComparison.Equal,Values:[_]}]||
            rowProject!=(implicitProjectScope||condition.Terms.Any(GlobalMultipleRelationTarget.IsProjectScope)))return null;
        if(!rowProject&&condition.Terms.Any(term=>term!=parents[0]&&
            term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)&&
            (term is not {Comparison:FixedConditionComparison.Equal,Values:[_]}||
                !AccountConditionVariables.IsPageField(term.Values[0].Text,term.Field))))return null;
        var key=storage.PhysicalColumns.SingleOrDefault(column=>column.ColumnName==parents[0].Field);
        return key is ({ControlKind:"List",LogicalType:"int64" or "string"} or {ControlKind:"SelectPage",LogicalType:"int64"})&&
            !CrossTableStorageColumns.DeclaresStoredTextKey(catalog,source,key)&&
            MultiTargetParentScope.DeclaredPhysicalParent(catalog,key) is {} target&&GlobalCrossTableTarget.Declared(target)
            ?sourceColumns.Single(column=>column.Id==key.Id):null;
    }

    /// <summary>只允许普通R0来源的物理单值外键；缺项目列不能自动变成全局许可。</summary>
    public static GlobalSingleRelationPlan Require(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target)=>RequireSource(catalog,owner,foreign,target,false);
    /// <summary>从已发布的实际中间页核对原下拉条件，并继续证明全局名称路径。</summary>
    public static GlobalSingleRelationPlan Require(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,
        TableMetadata target,PageMetadata sourcePage)
    {
        if(sourcePage.ConfigTableId!=owner.Id||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(page=>page.Id==sourcePage.Id),sourcePage))
            throw new InvalidOperationException("全局单值关系的来源页必须属于该外键及当前发布目录。");
        return RequireSource(catalog,owner,foreign,target,false,sourcePage:sourcePage);
    }

    /// <summary>原候选与实时投影按实际来源页取得简称，表级联接名仍由基础发布证明确定。</summary>
    public static GlobalSingleRelationPlan RequireRealtimeForPage(MetadataCatalog catalog,TableMetadata owner,
        ColumnMetadata foreign,TableMetadata target,PageMetadata sourcePage)=>
        RequireRealtimeForPage(catalog,owner,foreign,target,sourcePage,sharedCascade:false);

    /// <summary>生成共用级联下拉时，另证明实际发布页的物理筛选副本。</summary>
    public static GlobalSingleRelationPlan RequireRealtimeForPage(MetadataCatalog catalog,TableMetadata owner,
        ColumnMetadata foreign,TableMetadata target,PageMetadata sourcePage,bool sharedCascade)
    {
        if(sourcePage.ConfigTableId!=owner.Id||
           !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(page=>page.Id==sourcePage.Id),sourcePage))
            throw new InvalidOperationException("全局单值关系的来源页必须属于该外键及当前发布目录。");
        var plan=RequireSource(catalog,owner,foreign,target,false,sourcePage:sourcePage,sharedCascade:sharedCascade);
        if(foreign.ControlKind is not ("List" or "SelectPage"))return plan;
        var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==sourcePage.Id&&field.ConfigColumnId==foreign.Id)
            ?.Extra.GetValueOrDefault("controlDetail").ToString();
        if(JavaWhitespace.IsBlank(overlay))return plan;
        // 发布证明已核对覆盖对象和目标。这里只读取两个控件共用的名称键。
        using var detail=JsonDocument.Parse(overlay!);
        var selected=ReadValue(detail.RootElement,"nameField");
        if(selected.Length==0||selected.Equals(plan.Name.ColumnName,SelectionControlDetail.DisplayComparison(foreign.ControlKind))||
            selected=="id")return plan;
        var alternate=RealtimePageLabel(catalog,owner,foreign,target,plan.Page,plan.Name,selected)
            ??throw new InvalidOperationException("全局实时名称须是实际字典页已开放的单值标量。");
        return plan with{Name=alternate};
    }

    /// <summary>名称路径沿实际中间页使用全局冗余字典的固定页条件及 List 覆盖。</summary>
    public static (PageMetadata Page,FixedConditionPlan Control)? StoredMultiName(MetadataCatalog catalog,
        TableMetadata owner,PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target)
    {
        if(owner.IsRongyu!=0||target.IsRongyu!=1||!GlobalCrossTableTarget.Declared(target))return null;
        var proof=Require(catalog,owner,foreign,target,sourcePage);
        if(proof.Parent is not null||proof.ScopedLogicalPage||GlobalCrossTableTarget.DeclaresExactSingle(target,proof.Page))
            return null;
        var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,foreign,target,sourcePage);
        return control.Terms.Count>0||!string.IsNullOrWhiteSpace(proof.Page.WhereSql)?(proof.Page,control):null;
    }

    /// <summary>仅供物理R1消费者的冻结缓存计划使用；普通来源保留行项目范围，全局来源须另证发布目录。</summary>
    public static GlobalSingleRelationPlan RequireCached(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target)=>RequireSource(catalog,owner,foreign,target,true);

    /// <summary>候选和工作簿使用实际页的已发布名称，物理名称副本继续沿表级证明维护。</summary>
    public static GlobalSingleRelationPlan RequireCachedForPage(MetadataCatalog catalog,TableMetadata owner,
        ColumnMetadata foreign,TableMetadata target,PageMetadata sourcePage)=>
        RequireCachedForPage(catalog,owner,foreign,target,sourcePage,sharedCascade:false);

    /// <summary>共用级联下拉的候选可使用已证明的筛选副本，回填仍沿固定级联定义。</summary>
    public static GlobalSingleRelationPlan RequireCachedForPage(MetadataCatalog catalog,TableMetadata owner,
        ColumnMetadata foreign,TableMetadata target,PageMetadata sourcePage,bool sharedCascade)
    {
        var plan=RequireSource(catalog,owner,foreign,target,true,sharedCascade:sharedCascade);
        if(foreign.ControlKind is not ("List" or "SelectPage"))return plan;
        if(sourcePage.ConfigTableId!=owner.Id||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(page=>page.Id==sourcePage.Id),sourcePage))
            throw new InvalidOperationException("全局单值关系来源页必须属于当前发布目录。");
        var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==sourcePage.Id&&field.ConfigColumnId==foreign.Id)
            ?.Extra.GetValueOrDefault("controlDetail").ToString();
        if(JavaWhitespace.IsBlank(overlay))return plan;
        string field;
        if(foreign.ControlKind=="List")
        {
            using var document=JsonDocument.Parse(overlay!);
            var pageId=ProjectScopedSingleRelationTarget.ListPageId(catalog,sourcePage,foreign);
            if(pageId.Length>0&&pageId!=plan.Page.Id)
                plan=RequireSource(catalog,owner,foreign,target,true,sourcePage:sourcePage,sharedCascade:sharedCascade);
            if(!MatchesPublishedPage(document.RootElement,target,plan.Page))
                throw new InvalidOperationException("全局下拉名称覆盖必须使用原发布页和目标表。");
            field=ReadValue(document.RootElement,"nameField");
        }
        else
        {
            var linkedPage=foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString();
            var original=SelectionControlDetail.Resolve(foreign.ControlDetail,null,linkedPage);
            var effective=SelectionControlDetail.Resolve(foreign.ControlDetail,overlay,linkedPage);
            if(effective.PageId.Length>0&&effective.PageId!=plan.Page.Id)
                plan=RequireSource(catalog,owner,foreign,target,true,sourcePage:sourcePage,sharedCascade:sharedCascade);
            if(effective.PageId.Length>0&&effective.PageId!=plan.Page.Id||!original.MatchesTarget(foreign,effective,target))
                throw new InvalidOperationException("全局单选名称覆盖必须使用原发布页和目标表。");
            field=effective.NameField;
        }
        if(field.Length==0||field.Equals(plan.Name.ColumnName,SelectionControlDetail.DisplayComparison(foreign.ControlKind))||
            field=="id")return plan;
        var display=(plan.RequiresScopedCache
            ?CachedPageLabel(catalog,owner,foreign,target,plan.Page,plan.Name,field,null):null)
            ??throw new InvalidOperationException("全局单值名称必须是目标页已开放的标量，并使用原名称副本。");
        return plan with {Name=display};
    }

    /// <summary>只有真实名称副本才能共享原响应键，并且简称须按同一个已发布目标页证明。</summary>
    private static ColumnMetadata? CachedPageLabel(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,
        TableMetadata target,PageMetadata page,ColumnMetadata original,string field,ISet<string>? resolving)
    {
        // 冗余名称副本允许已证明的标量类型，简称仍只来自同一实际发布页。
        var storedLabel=original.LogicalType=="string"||MultiValueLabel.IsTyped(original.LogicalType);
        if(owner.IsRongyu!=1||!storedLabel||foreign.ControlKind is not ("List" or "SelectPage")||
            foreign.ControlKind=="SelectPage"&&(foreign.LogicalType!="int64"||page.Extra.GetValueOrDefault("type").ToString()!="1"))
            return null;
        var stem=foreign.ColumnName[..^3];
        var cache=catalog.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId==owner.Id&&column.ColumnName==stem+"_"+original.ColumnName);
        if(cache is not {IsVirtualColumn:0}||cache.LogicalType!=original.LogicalType||
            !MetadataStoragePolicy.ForTable(catalog,owner).IsPhysical(cache)||ExactDataManageValues.IsSensitiveField(cache.ColumnName))
            return null;
        var joined=cache.Extra.GetValueOrDefault("isJoinColumn");
        var path=cache.Extra.GetValueOrDefault("columnFullName").ToString();
        if((joined.ValueKind!=JsonValueKind.True&&joined.ToString()!="1")||
            path!=stem+"."+original.ColumnName&&path!=foreign.ColumnName+"."+original.ColumnName)
            return null;
        return PublishedPageLabel(catalog,target,page,foreign.ControlKind,field,resolving);
    }

    /// <summary>实时简称沿同一已发布字典页验证，联接字段逐段证明实际目标及类型。</summary>
    private static ColumnMetadata? RealtimePageLabel(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,
        TableMetadata target,PageMetadata page,ColumnMetadata original,string field,ISet<string>? resolving=null)
    {
        var supportedLabel=original.LogicalType=="string"||MultiValueLabel.IsTyped(original.LogicalType);
        if(owner.IsRongyu!=0||!supportedLabel||foreign.ControlKind is not ("List" or "SelectPage")||
            foreign.ControlKind=="SelectPage"&&(foreign.LogicalType!="int64"||page.Extra.GetValueOrDefault("type").ToString()!="1"))
            return null;
        return PublishedPageLabel(catalog,target,page,foreign.ControlKind,field,resolving);
    }

    /// <summary>读取和缓存模式使用同一候选证明。已有物理副本仍由表级名称决定。</summary>
    private static ColumnMetadata? PublishedPageLabel(MetadataCatalog catalog,TableMetadata target,PageMetadata page,
        string kind,string field,ISet<string>? resolving)
    {
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id).ToArray();
        field=BindName(target,columns,kind,field);
        if(GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,target,page,field) is {} cross)
            return cross;
        var display=columns.SingleOrDefault(column=>column.ColumnName==field);
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        if(display is null||display.ColumnName=="id"||display.LogicalType!="string"&&!MultiValueLabel.IsTyped(display.LogicalType)||
            !catalog.ConfigPageColumns.Any(item=>
            item.ConfigPageId==page.Id&&item.ConfigColumnId==display.Id&&(item.IsVisibleInGrid()||item.IsVisibleInEdit())))
            return null;
        return GlobalPhysicalRelationValue.IsPublishedScalar(catalog,storage,target,display,
            resolving??new HashSet<string>(StringComparer.Ordinal),page,out _)?display:null;
    }

    /// <summary>原单值控件绑定实际字段，继续由调用入口证明该名称已公开。</summary>
    private static string BindName(TableMetadata table,ColumnMetadata[] columns,string kind,string name)=>
        SelectionControlDetail.DisplayComparison(kind)==StringComparison.OrdinalIgnoreCase&&name.Length>0
            ?SelectionControlDetail.BindDisplayField(kind,name,RelationStorageColumns.Expand(table,columns).Select(column=>column.ColumnName))
            :name;

    /// <summary>带行项目列的自树可以绑定独立项目内父页，关联名称只读取真实父记录。</summary>
    public static GlobalSingleRelationPlan RequireProjectParent(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target)
    {
        if(target.Id==owner.Id||GlobalCrossTableTarget.Declared(target)||
            !ReferenceEquals(catalog.ConfigTables.SingleOrDefault(table=>table.Id==target.Id),target)||
            GlobalCachedRelationSource.RowProjectSelfTreeParentPages(catalog,owner,foreign).Count==0)
            throw new NotSupportedException("普通父范围要求带行项目列的全局自树和独立项目父表。");
        GlobalCachedRelationSource.RequireSingle(catalog,owner,foreign);
        return RequirePublishedTarget(catalog,owner,foreign,target,null,projectParent:true);
    }

    /// <summary>嵌套缓存沿同一证明栈验证，不能在递归入口重置循环/深度检查。</summary>
    internal static GlobalSingleRelationPlan RequireCachedValue(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target,ISet<string> resolving)=>RequireSource(catalog,owner,foreign,target,true,resolving);
    /// <summary>实时派生与缓存维护分别验证来源存储模式，其余发布和终点约束完全相同。</summary>
    private static GlobalSingleRelationPlan RequireSource(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target,bool cached,ISet<string>? resolving=null,
        PageMetadata? sourcePage=null,bool sharedCascade=false)
    {
        var fields=catalog.ConfigColumns.Where(column=>column.ConfigTableId==owner.Id).ToArray();var storage=MetadataStoragePolicy.ForTable(catalog,owner);var project=fields.SingleOrDefault(column=>column.ColumnName=="yz_project_id");
        // 带行项目列的来源先证明物理存储，再证明目标固定范围或既有自树父角色。
        if(!cached&&GlobalCrossTableTarget.Declared(owner)&&owner.IsRongyu==0)GlobalDerivedRelationSource.RequireSingle(catalog,owner,foreign);
        else if(cached&&GlobalCrossTableTarget.Declared(owner))
        {
            GlobalCachedRelationSource.RequireCachedSingleSource(catalog,owner,foreign);
            if(project is not null&&owner.Id==target.Id)
                throw new NotSupportedException("带行项目列的全局缓存要求独立目标表。");
            var proof=RequirePublishedTarget(catalog,owner,foreign,target,resolving,allowScopedRowProject:true,
                cacheControl:true,sourcePage:sourcePage);
            if(project is not null&&!proof.RequiresScopedCache&&!LegacyPlatformCommerce.HasContractProjectReference(owner))
                GlobalCachedRelationSource.RequireSingle(catalog,owner,foreign);
            return proof;
        }
        else if(owner.IsRongyu!=(cached?1:0)||GlobalCrossTableTarget.Declared(owner)||owner.IsView!=0||owner.IsFunctionTable!=0||owner.YzProjectId!=catalog.YzProjectId||project is null||project.LogicalType is not("int64" or "string")||!GlobalPhysicalRelationValue.IsScalar(storage,owner,project))throw new NotSupportedException("全局单值关系要求明确发布且有真实项目列的普通R0来源或已证明的R1消费者。");
        return RequirePublishedTarget(catalog,owner,foreign,target,resolving,cacheControl:cached,sourcePage:sourcePage,sharedCascade:sharedCascade);
    }
    /// <summary>从原控件的表声明或目标页定位候选实体，实际页面范围和冲突声明继续由发布证明核对。</summary>
    public static TableMetadata ResolveTarget(MetadataCatalog catalog,ColumnMetadata foreign)
    {
        using var document=ParseDefinition(foreign);
        var definition=document.RootElement;
        if(definition.ValueKind!=JsonValueKind.Object||
            definition.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.Ordinal).Count()!=definition.EnumerateObject().Count())
            throw Invalid();
        string Value(string key)=>!definition.TryGetProperty(key,out var value)||value.ValueKind==JsonValueKind.Null
            ?"":value.ValueKind is JsonValueKind.String or JsonValueKind.Number?value.ToString():throw Invalid();

        var id=foreign.LinkConfigTableId.Length>0?foreign.LinkConfigTableId:Value("tableId");
        var page=Value("pageId");
        if(page.Length==0)page=foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        if(id.Length==0&&page.Length>0)
            id=catalog.ConfigPages.SingleOrDefault(candidate=>candidate.Id==page)?.ConfigTableId??throw Invalid();

        var table=Value("table");
        if(table.Length==0)table=foreign.Extra.GetValueOrDefault("joinTable").ToString();
        if(table.Length==0)table=foreign.ColumnName[..^3];
        var matches=catalog.ConfigTables.Where(candidate=>id.Length>0?candidate.Id==id:candidate.TableName==table).ToArray();
        return matches.Length==1?matches[0]:throw Invalid();

        static NotSupportedException Invalid()=>new("全局单值关系须指定当前目录的有效目标表或页面。");
    }

    /// <summary>独立字典页必须真的被原 List 指定；普通业务子页的物理父参数不产生候选入口。</summary>
    public static bool HasExplicitListReference(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        var forms=catalog.ConfigTables.Where(owner=>owner.IsFunctionTable==1).Select(owner=>owner.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var foreign in catalog.ConfigColumns.Where(column=>column.ControlKind=="List"&&
            (column.IsVirtualColumn==0||forms.Contains(column.ConfigTableId))&&
            column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
            (column.LinkConfigTableId.Length==0||column.LinkConfigTableId==table.Id)))
        {
            try
            {
                if(forms.Contains(foreign.ConfigTableId))
                {
                    if(catalog.ConfigPages.Any(source=>source.ConfigTableId==foreign.ConfigTableId&&
                        ProjectScopedSingleRelationTarget.ReferencesFunctionListPage(catalog,source,foreign,table,page)))
                        return true;
                    continue;
                }
                if(ResolveTarget(catalog,foreign).Id!=table.Id)continue;
                if(ProjectScopedSingleRelationTarget.UsesFixedListCandidates(catalog))
                {
                    var owner = catalog.ConfigTables.SingleOrDefault(source => source.Id == foreign.ConfigTableId);
                    if (owner is null) continue;
                    // 字典页的候选资格与名称副本使用同一批实际来源入口。
                    var pages = ProjectScopedSingleRelationTarget.CachedListSourcePages(catalog, owner, foreign);
                    if(pages.Count>0)
                    {
                        if(pages.Any(source=>ProjectScopedSingleRelationTarget.ListPageId(catalog,source,foreign)==page.Id))
                            return true;
                        continue;
                    }
                }
                using var definition=ParseDefinition(foreign);
                var selected=definition.RootElement.TryGetProperty("pageId",out var id)&&
                    id.ValueKind is JsonValueKind.String or JsonValueKind.Number?id.ToString():"";
                if(selected.Length==0)selected=foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString();
                if(selected==page.Id)return true;
            }
            catch(Exception error)when(error is JsonException or InvalidOperationException or NotSupportedException)
            {
                // 无效绑定由来源页的正式生成诊断处理，不能据此开放字典读入口。
            }
        }
        return false;
    }

    /// <summary>旧下拉或单选可只在字段保存关联页，空明细采用原默认名称和固定页范围。</summary>
    private static JsonDocument ParseDefinition(ColumnMetadata foreign)
    {
        var linkedPage=foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        var linkedOnly=foreign.ControlKind is "List" or "SelectPage"&&string.IsNullOrWhiteSpace(foreign.ControlDetail)&&
            !string.IsNullOrWhiteSpace(linkedPage);
        return JsonDocument.Parse(linkedOnly?"{}":foreign.ControlDetail);
    }

    /// <summary>表级和页级名称共用原主键判定，其他标量保留原文本供发布范围核验。</summary>
    private static string ReadValue(JsonElement scope,string key)
    {
        if(!scope.TryGetProperty(key,out var value)||value.ValueKind==JsonValueKind.Null)return "";
        if(value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
            throw new InvalidOperationException("全局关系标识必须是固定标量。");
        var text=value.ToString();
        if(JavaWhitespace.IsBlank(text))return "";
        return key=="nameField"?SelectionControlDetail.NormalizeNameField(text):text;
    }

    /// <summary>页级名称只能取当前物理外键已发布的实体和字典页。</summary>
    private static bool MatchesPublishedPage(JsonElement detail,TableMetadata target,PageMetadata page)=>
        detail.ValueKind==JsonValueKind.Object&&
        detail.EnumerateObject().Select(item=>item.Name).Distinct(StringComparer.Ordinal).Count()==detail.EnumerateObject().Count()&&
        (ReadValue(detail,"pageId") is not {Length:>0} pageId||pageId==page.Id)&&
        (ReadValue(detail,"tableId") is not {Length:>0} tableId||tableId==target.Id)&&
        (ReadValue(detail,"table") is not {Length:>0} tableName||tableName==target.TableName);

    /// <summary>单值路径共用完整目标证明；来源资格由各自R0实时或R1缓存入口先行核对。</summary>
    internal static GlobalSingleRelationPlan RequirePublishedTarget(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target,ISet<string>? resolving,bool projectParent=false,bool allowScopedRowProject=false,bool cacheControl=false,PageMetadata? sourcePage=null,bool sharedCascade=false)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,owner);
        if(foreign.ConfigTableId!=owner.Id||foreign.ControlKind is not("List" or "SelectPage")||!foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal)||foreign.LogicalType is not("int64" or "string")||!storage.IsPhysical(foreign)||foreign.IsVirtualColumn!=0)throw new NotSupportedException("全局单值关系必须使用本表物理List或SelectPage外键。");
        using var document=ParseDefinition(foreign);var definition=document.RootElement;if(definition.ValueKind!=JsonValueKind.Object||definition.EnumerateObject().Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()!=definition.EnumerateObject().Count())throw new InvalidOperationException("全局关系定义必须为无重复键对象。");
        string Value(string key)=>ReadValue(definition,key);
        string Extra(string key)=>foreign.Extra.TryGetValue(key,out var value)&&value.ValueKind!=JsonValueKind.Null?value.ToString():"";
        var tableId=Value("tableId");
        var tableName=Value("table");
        var declaredPage=Value("pageId");
        var linkedPage=Extra("linkConfigPageId");
        var fixedList=!projectParent&&foreign.ControlKind=="List"&&ProjectScopedSingleRelationTarget.UsesFixedListCandidates(catalog);
        if(tableId.Length>0&&tableId!=target.Id||foreign.LinkConfigTableId.Length>0&&foreign.LinkConfigTableId!=target.Id||
            tableName.Length>0&&tableName!=target.TableName||Extra("joinTable") is {Length:>0} joined&&joined!=target.TableName||
            !fixedList&&declaredPage.Length>0&&linkedPage.Length>0&&declaredPage!=linkedPage)
            throw new InvalidOperationException("全局关系的表、页面或显示来源声明相互冲突。");
        var pages=catalog.ConfigPages.Where(page=>page.ConfigTableId==target.Id).ToArray();
        var baseline=declaredPage.Length>0?declaredPage:linkedPage;
        var baselinePage=baseline.Length==0?(pages.Length==1?pages[0]:null):
            pages.SingleOrDefault(item=>item.Id==baseline);
        var pageId=baseline;
        var independentPages=false;
        IReadOnlyList<string> alternateCachePages=[];
        if(fixedList)
        {
            // 非冗余读取可使用实际来源页；没有实际页的读取与持久副本需要唯一固定目标。
            if(new[]{declaredPage,linkedPage}.Any(id=>id.Length>0&&!pages.Any(page=>page.Id==id)))
                throw new InvalidOperationException("下拉的原关联页及配置页必须属于同一全局目标表。");
            var selections=ProjectScopedSingleRelationTarget.CachedListSourcePages(catalog,owner,foreign)
                .ToDictionary(page=>page.Id,page=>ProjectScopedSingleRelationTarget.ListPageId(catalog,page,foreign),StringComparer.Ordinal);
            pageId=SelectPublishedPage(selections);
        }
        else if(!projectParent&&foreign.ControlKind=="SelectPage"&&baseline.Length>0)
        {
            // 原页面的非空覆盖只允许同一实体；备用字典先校验与持久名称副本的范围等价。
            var selections=catalog.ConfigPages.Where(page=>page.ConfigTableId==owner.Id).ToDictionary(page=>page.Id,page=>
                SelectionControlDetail.Resolve(foreign.ControlDetail,catalog.ConfigPageColumns
                    .SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==foreign.Id)
                    ?.Extra.GetValueOrDefault("controlDetail").ToString(),linkedPage).PageId,StringComparer.Ordinal);
            if(selections.Values.Append(baseline).Any(id=>!pages.Any(candidate=>candidate.Id==id)))
                throw new InvalidOperationException("全局单选覆盖须使用同一实体的已发布目标页。");
            pageId=SelectPublishedPage(selections);
        }
        var alternateListPage=fixedList&&(independentPages||pageId.Length>0&&(pageId!=baseline||
            declaredPage.Length>0&&linkedPage.Length>0&&declaredPage!=linkedPage));
        // 只有页面声明时，实体通过该真实页面发布，不能沿无页面的字典联接取名称。
        var pageOnlyList=fixedList&&pageId.Length>0&&tableId.Length==0&&tableName.Length==0&&
            foreign.LinkConfigTableId.Length==0;
        pages=pages.Where(page=>pageId.Length==0||page.Id==pageId).ToArray();
        if(pages.Length!=1)
            throw new InvalidOperationException("全局单值关系必须指定真实目标页，省略时目标页必须唯一。");
        var page=pages[0];
        var targetColumns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id).ToArray();
        var expanded=RelationStorageColumns.Expand(target,targetColumns);
        var condition=FixedConditionPlan.Compile(page.WhereSql,expanded.Select(column=>column.ColumnName));
        // 行项目列约束来源数据，已证明的全局目标仍执行实际候选页条件。
        var allowsLogical=!projectParent&&(allowScopedRowProject||owner.IsRongyu==0||!GlobalCrossTableTarget.Declared(owner)||
            !catalog.ConfigColumns.Any(column=>column.ConfigTableId==owner.Id&&column.ColumnName=="yz_project_id"));
        var scopedSelfTree=allowsLogical&&condition.Fields.Any(field=>CascadeTreeStorageColumns.IsLogicalNameField(target,expanded,field));
        var scopedCrossTable=allowsLogical&&condition.Fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(target,expanded,field));
        var joinedFields=allowsLogical?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,target,page,resolving):
            new HashSet<string>(StringComparer.Ordinal);
        // 冗余消费者已通过物理来源证明，固定到同一发布页后由回填计划核对所有入口的持久归属。
        var boundStoredList=owner.IsRongyu==0?sourcePage is not null:
            cacheControl&&pageId.Length>0;
        // 冗余来源已有显式发布页时，只用该页证明物理账号范围，项目中是否存在 R0 表不影响此范围。
        var storedListAccount=allowsLogical&&target.IsRongyu==1&&foreign.ControlKind=="List"&&(fixedList||cacheControl)&&boundStoredList&&
            condition.Variables.Any(AccountConditionVariables.IsSupported);
        var listParent=foreign.ControlKind=="List"&&pageId.Length>0&&
            (GlobalCrossTableTarget.IsListParentPage(target,page,condition,expanded)||
                MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,target,page) is not null);
        var listProjectParent=listParent&&GlobalCrossTableTarget.IsProjectListParentPage(target,page,condition);
        var projectListPage=foreign.ControlKind=="List"&&pageId.Length>0&&
            (GlobalCrossTableTarget.IsProjectSinglePage(target,page,condition,allowListPage:true)||listProjectParent);
        var fixedListPage=projectListPage||listParent||foreign.ControlKind=="List"&&joinedFields.Count>0;
        var usesListPageScope=alternateListPage||pageOnlyList||storedListAccount||fixedListPage;
        // 原弹窗直达显式发布的 type=1 单选页，账号条件与真实单值关系和名称副本共用。
        var storedSelectionAccount=allowsLogical&&target.IsRongyu==1&&foreign.ControlKind=="SelectPage"&&
            pageId.Length>0&&page.Extra.GetValueOrDefault("type").ToString()=="1"&&
            condition.Variables.Any(AccountConditionVariables.IsSupported);
        var scopedAccount=storedListAccount||storedSelectionAccount||fixedListPage&&
            condition.Variables.Any(AccountConditionVariables.IsSupported)||allowsLogical&&target.IsRongyu==0&&!scopedSelfTree&&!scopedCrossTable&&
            condition.Variables.Any(AccountConditionVariables.IsSupported);
        // 原下拉可以引用业务页；弹窗单选继续要求实际发布的 type=1 页面。
        var exactSingle=GlobalCrossTableTarget.DeclaresExactSingle(target,page)&&
            (foreign.ControlKind=="List"||page.Extra.GetValueOrDefault("type").ToString()=="1");
        // 带行项目的冗余副本也须保留精确字典的实际项目和固定范围。
        var scopedExactProject=exactSingle&&cacheControl&&allowScopedRowProject&&
            storage.PhysicalColumns.Any(column=>column.ColumnName=="yz_project_id")&&
            GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,page);
        // 原下拉实时回显与精确候选保持同一已发布的行项目范围。
        var exactListProject=exactSingle&&owner.IsRongyu==0&&target.IsRongyu==0&&foreign.ControlKind=="List"&&
            GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,page);
        if(scopedExactProject||exactListProject)
        {
            usesListPageScope|=foreign.ControlKind=="List";
            scopedAccount|=condition.Variables.Any(AccountConditionVariables.IsSupported);
        }
        var fixedParent=exactSingle?GlobalCrossTableTarget.ExactSingleParent(catalog,target,page,resolving):
            allowsLogical?GlobalCrossTableTarget.SingleParent(catalog,target,page,joinedFields):null;
        // 精确页的实际树父证明同时固定字典项目，角色值仍由各请求按实际页面取得。
        var exactTreeProject=exactSingle&&fixedParent is {SelfTreeBusinessParent:true};
        // 跨表业务键沿真实发布父路径，并继续执行字典的行项目条件和精确权限。
        var exactCrossProject=exactSingle&&IsProjectBoundCrossBusinessParent(catalog,target,page,fixedParent);
        usesListPageScope|=(exactTreeProject||exactCrossProject)&&foreign.ControlKind=="List";
        var sourceParent=sourcePage is not null&&usesListPageScope
            ?fixedParent?.SingleSource(catalog,owner,foreign,sourcePage)
            :fixedParent?.SingleSource(catalog,owner,foreign);
        var projectSelectionPage=exactTreeProject||projectListPage||foreign.ControlKind=="SelectPage"&&pageId.Length>0&&
            (GlobalCrossTableTarget.IsProjectSinglePage(target,page,condition)||
                target.IsRongyu==1&&fixedParent is {SelfTreeBusinessParent:true});
        if(projectParent)RequireProjectParentPage(catalog,target,page);
        else if(projectSelectionPage&&!listParent&&fixedParent is not {SelfTreeBusinessParent:true}&&!exactCrossProject)
            GlobalCrossTableTarget.RequireProjectSingleCandidate(catalog,target,page,projectListPage,joinedFields);
        else if(listParent&&fixedParent is not {Logical:false})
            throw new NotSupportedException("原下拉字典的父范围必须绑定实际物理父记录。");
        else if(!exactSingle&&fixedParent is null)
        {
            if(joinedFields.Count>0)GlobalCrossTableTarget.RequireJoinedSingleCandidate(catalog,target,page,joinedFields);
            else if(scopedSelfTree)GlobalCrossTableTarget.RequireSelfTreeConditionCandidate(catalog,target,page);
            else if(scopedCrossTable)GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,target,page);
            else if(scopedAccount)GlobalCrossTableTarget.RequireAccountCandidate(catalog,target,page);
            else GlobalCrossTableTarget.RequireSingle(catalog,target,page);
        }
        var targetStorage=MetadataStoragePolicy.ForTable(catalog,target);
        var nameField=Value("nameField");
        if(nameField.Length==0)nameField="name";
        nameField=SelectionControlDetail.BindDisplayField(foreign.ControlKind,nameField,expanded.Select(column=>column.ColumnName));
        var selectPage=foreign.ControlKind=="SelectPage"&&page.Extra.GetValueOrDefault("type").ToString()=="1";
        var permitsCrossName=fixedList||!projectParent&&selectPage;
        // 原字典页独立证明表级名称，业务覆盖页不能替原定义开放隐藏的级联层。
        var crossName=permitsCrossName&&baselinePage is not null
            ?GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,target,baselinePage,nameField):null;
        var name=crossName??targetColumns.SingleOrDefault(column=>column.ColumnName==nameField);
        bool Scalar(ColumnMetadata column)=>GlobalPhysicalRelationValue.IsScalar(targetStorage,target,column);
        var key=targetColumns.SingleOrDefault(column=>column.ColumnName=="id");
        if(key is null||key.LogicalType!="int64"||key.IsDbNotNull!=1||!Scalar(key))
            throw new InvalidOperationException("全局单值目标必须使用非空int64物理主键。");
        // 原单选可显示字典主键。各存储模式仍须通过本目录、物理外键和发布页范围证明。
        var allowsIdDisplay=!projectParent&&foreign.LogicalType=="int64"&&
            (foreign.ControlKind=="List"&&!GlobalCrossTableTarget.Declared(owner)||selectPage);
        // 普通与显式全局来源使用同一终点证明；来源的存储模式和发布身份已由各入口核验。
        var typedName = name is not null && name.ColumnName != "id" && MultiValueLabel.IsTyped(name.LogicalType) &&
            owner.IsRongyu is 0 or 1;
        var hasNameCache=cacheControl&&(target.IsRongyu==0||usesListPageScope)&&name is not null&&name!=key&&
            catalog.ConfigColumns.Any(column=>column.ConfigTableId==owner.Id&&column.ColumnName==foreign.ColumnName[..^3]+"_"+name.ColumnName);
        // 冗余外键即使未声明本地名称副本，仍按已经固定的目标页证明派生名称。
        var namePage=cacheControl||sourcePage is not null?page:null;
        var nestedScope=false;
        if (name is null || name.LogicalType != "string" && (!typedName||projectParent) && !(allowsIdDisplay&&name==key) ||
            crossName is null&&!(projectParent?Scalar(name):GlobalPhysicalRelationValue.IsPublishedScalar(catalog,targetStorage,target,name,
                resolving??new HashSet<string>(StringComparer.Ordinal),namePage,out nestedScope)))
            throw new NotSupportedException("全局单值名称要求已证明的非凭据单值标量。");
        if(foreign.ControlKind=="SelectPage"&&pageId!=baseline&&!selectPage)
            throw new InvalidOperationException("全局单选覆盖必须指向实际单选页。");
        // 与生成读取一致，优先使用明确的原页面可见标志。
        static bool Visible(PageColumnMetadata field,string key,int fallback)=>
            field.Extra.TryGetValue(key,out var value)?value.ValueKind==JsonValueKind.True||value.ToString()=="1":fallback==1;
        // 共用下拉沿同一已验证级联字典读取常量筛选。独立下拉和账号仍执行原标量规则。
        var storedFilters=sharedCascade&&target.IsRongyu==1&&
            CrossTableStorageColumns.MatchesDictionaryList(catalog,owner,foreign,target,page,name)
            ?GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,page):null;
        // 逻辑范围只允许已声明的级联字段，其他成员仍按非凭据物理标量验证。
        foreach(var field in condition.Fields)
        {
            var column=expanded.Single(item=>item.ColumnName==field);
            if(Scalar(column)||joinedFields.Contains(field)||storedFilters?.Contains(field)==true||
                (fixedParent is {SelfTreeBusinessParent:true}||exactCrossProject)&&fixedParent!.HasTarget(column.Id))continue;
            if(!ExactDataManageValues.IsSensitiveField(field)&&
                (scopedSelfTree&&CascadeTreeStorageColumns.IsLogicalNameField(target,expanded,field)||
                    scopedCrossTable&&CrossTableStorageColumns.IsLogicalPathField(target,expanded,field)))continue;
            throw new NotSupportedException("目标条件必须使用已证明的非凭据标量或逻辑级联字段。");
        }
        // 只有明确声明了物理名称副本时，才要求所有业务入口的附加条件等价。
        var control=foreign.ControlKind!="List"||target.IsRongyu!=0&&!usesListPageScope?null:
            sourcePage is not null?ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,foreign,target,sourcePage):
            hasNameCache?ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,foreign,target):null;
        // 普通项目的冗余名称副本可绑定无条件全局字典，保留来源行项目和已发布目标身份。
        var globalOwner=GlobalCrossTableTarget.Declared(owner);
        var unfilteredStoredSelection=cacheControl&&!globalOwner&&target.IsRongyu==1&&selectPage&&
            condition.Terms.Count==0&&string.IsNullOrWhiteSpace(Value("whereSql"))&&
            targetColumns.Any(column=>column.ColumnName=="yz_project_id");
        // 物理常量已通过实际发布页和字段证明。普通冗余来源同样使用此范围执行保存和名称维护。
        var fixedSelectionPage=projectSelectionPage||exactCrossProject||listParent||unfilteredStoredSelection||scopedExactProject&&selectPage||cacheControl&&owner.IsRongyu==1&&selectPage&&
            condition.Terms.Count>0&&condition.Variables.Count==0&&
            (globalOwner||!exactSingle&&!scopedCrossTable&&!scopedSelfTree);
        // 实时按实际页证明表和名称。冻结的物理副本仍需跨所有入口使用同一范围。
        var allSourcePages=!independentPages&&(usesListPageScope||fixedParent is not null||!globalOwner&&fixedSelectionPage||
            sourcePage is null&&(nestedScope||control is {Terms.Count:>0}));
        var realtimeNameOverride=false;
        var realtimeCrossOverride=false;
        var cachedCrossOverride=false;
        // 全局字典没有行项目条件时，级联简称仍需要把真实字典页保留给名称副本维护。
        var checkCachedCross=!allSourcePages&&sourcePage is null&&permitsCrossName&&hasNameCache&&target.IsRongyu==0;
        if(allSourcePages||sourcePage is not null||checkCachedCross)
        {
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==foreign.Id&&
                (allSourcePages||checkCachedCross||field.ConfigPageId==sourcePage!.Id)))
            {
                var detail=field.Extra.GetValueOrDefault("controlDetail").ToString();
                if(JavaWhitespace.IsBlank(detail))continue;
                using var overlay=JsonDocument.Parse(detail);
                var scope=overlay.RootElement;
                var selectedField=SelectionControlDetail.BindDisplayField(foreign.ControlKind,ReadValue(scope,"nameField"),
                    expanded.Select(column=>column.ColumnName));
                var crossAlias=fixedList&&CrossTableStorageColumns.IsLogicalPathField(target,targetColumns,selectedField)||
                    selectPage&&!projectParent&&GlobalCrossTableTarget.IsLogicalCrossName(target,targetColumns,selectedField);
                if(checkCachedCross&&!crossAlias)continue;
                if(!MatchesPublishedPage(scope,target,page))
                    throw new InvalidOperationException("全局单值关系范围要求来源页使用已发布的目标和名称。");
                if(selectedField.Length==0||selectedField==name.ColumnName||allowsIdDisplay&&selectedField=="id")continue;
                if(cacheControl&&CachedPageLabel(catalog,owner,foreign,target,page,name,selectedField,resolving) is not null)
                {
                    cachedCrossOverride|=crossAlias;
                    continue;
                }
                if(!cacheControl&&RealtimePageLabel(catalog,owner,foreign,target,page,name,selectedField,resolving) is not null)
                {
                    realtimeNameOverride|=field.ConfigPageId==sourcePage?.Id;
                    realtimeCrossOverride|=crossAlias&&field.ConfigPageId==sourcePage?.Id;
                    continue;
                }
                throw new InvalidOperationException("全局单值关系范围要求来源页使用已发布的目标和名称。");
            }
        }
        if(selectPage&&pageId!=baseline&&!realtimeCrossOverride&&
            (crossName is null||GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,target,page,name.ColumnName) is null)&&
            !catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==name.Id&&
                (Visible(field,"isInGrid",field.IsShow)||Visible(field,"isInEdit",field.IsEdit))))
            throw new NotSupportedException("全局单选覆盖必须绑定开放显示字段的实际单选页。");
        var usesSelectionPageScope=foreign.ControlKind=="SelectPage"&&(independentPages||pageId!=baseline||realtimeNameOverride);
        var plan=new GlobalSingleRelationPlan(page,name){ScopedSelfTree=scopedSelfTree,ScopedCrossTable=scopedCrossTable,
            ScopedAccount=scopedAccount,ScopedJoinedPage=joinedFields.Count>0,FixedSelectionPage=fixedSelectionPage,
            ProjectSelectionPage=projectSelectionPage||exactListProject||exactCrossProject||usesSelectionPageScope&&exactSingle&&
                GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,page),
            FixedPhysicalConstantPage=!exactSingle&&condition.Terms.Count>0&&condition.Variables.Count==0&&
                condition.Fields.All(field=>Scalar(expanded.Single(column=>column.ColumnName==field))),
            Parent=fixedParent,SourceParent=sourceParent,
            CacheControl=control,NestedCacheScope=nestedScope||crossName is not null||cachedCrossOverride,
            AlternateListPage=alternateListPage,PageOnlyList=pageOnlyList,StoredListAccount=storedListAccount,
            FixedListPage=fixedListPage||exactListProject||foreign.ControlKind=="List"&&
                (exactCrossProject||cachedCrossOverride||scopedExactProject||realtimeNameOverride),
            UsesSelectionPageScope=usesSelectionPageScope,AlternateCachePageIds=alternateCachePages};
        if(owner.IsRongyu==1&&GlobalCrossTableTarget.Declared(owner)&&foreign.ControlKind=="SelectPage"&&
            (!plan.RequiresScopedCache||page.Extra.GetValueOrDefault("type").ToString()!="1"))
            throw new NotSupportedException("全局冗余单选要求有固定数据范围的已发布type=1目标页。");
        return plan;

        string SelectPublishedPage(IReadOnlyDictionary<string,string> selections)
        {
            var choices=selections.Values.Distinct(StringComparer.Ordinal).ToArray();
            independentPages=choices.Length>1;
            // 只读总览沿用唯一的业务下拉目标，单选仍按自己的实际来源页解析。
            if(!independentPages)
                return fixedList||sourcePage is null?choices.SingleOrDefault()??baseline:selections.GetValueOrDefault(sourcePage.Id,baseline);

            if(cacheControl&&owner.IsRongyu==1&&baselinePage is not null&&
                GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,baselinePage)&&
                (!GlobalCrossTableTarget.Declared(owner)||GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,owner)))
            {
                RequireEquivalentCacheDictionaries(catalog,foreign,target,baselinePage,selections,Value("nameField"),resolving);
                alternateCachePages=choices.Where(id=>id!=baseline).Order(StringComparer.Ordinal).ToArray();
                // 请求按当前实际页面编译，缓存计划无来源页时继续冻结表级字典。
                return sourcePage is null?baseline:selections.GetValueOrDefault(sourcePage.Id,baseline);
            }
            if(cacheControl||owner.IsRongyu!=0||sourcePage is null)
                throw new InvalidOperationException(fixedList
                    ?"不同来源页的全局下拉需要实际非冗余来源页；物理名称副本必须使用同一目标页。"
                    :"不同来源页的全局单选需要实际非冗余来源页；物理名称副本必须使用同一目标页。");
            return selections.GetValueOrDefault(sourcePage.Id,baseline);
        }
    }

    /// <summary>兼容已有的整数和文本祖先，字典页还须独立限定实际项目。</summary>
    private static bool IsProjectBoundCrossBusinessParent(MetadataCatalog catalog,TableMetadata target,PageMetadata page,
        MultiTargetParentScope? parent)=>
        parent is {Global:false}&&GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,page)&&
        ((parent.StoredCrossInt32Key??parent.LogicalAlternateKey(catalog,target))?.LogicalType is "int32" or "string"||
            GlobalCrossTableTarget.HasExactStoredTextParent(catalog,target,page));

    /// <summary>同一名称副本的备用页须使用等价条件、同一授权字段及相同的字典下游来源。</summary>
    private static void RequireEquivalentCacheDictionaries(MetadataCatalog catalog,ColumnMetadata foreign,TableMetadata target,
        PageMetadata baseline,IReadOnlyDictionary<string,string> selections,string configuredName,ISet<string>? resolving)
    {
        var columns=RelationStorageColumns.ForTable(catalog,target);
        var types=columns.ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.OrdinalIgnoreCase);
        var definition=FixedConditionPlan.Compile(baseline.WhereSql,types.Keys);
        var name=SelectionControlDetail.BindDisplayField(foreign.ControlKind,configuredName.Length==0?"name":configuredName,types.Keys);
        var match=ExactDataManageValues.Field(baseline.Extra.GetValueOrDefault("exactDataManageMatchField").ToString());
        var baselineParent=RequireParent(baseline);
        var label=columns.SingleOrDefault(column=>column.ColumnName==name)??throw Invalid();
        if(!ExposesLabel(baseline))throw Invalid();
        var dependencies=columns.Where(column=>definition.Fields.Contains(column.ColumnName)||
            column.ColumnName==name||column.ColumnName==match).ToArray();
        var pathControls=columns.Where(column=>column.ControlKind=="CascadeTree"&&dependencies.Any(field=>
            CrossTableStorageColumns.ContainsPathField(column,field.ColumnName))).ToArray();
        var joinedFields=dependencies.Where(column=>column.Extra.GetValueOrDefault("isJoinColumn").ToString() is "1" or "True")
            .Select(column=>column.Extra.GetValueOrDefault("columnFullName").ToString().Split('.')[0]).ToHashSet(StringComparer.Ordinal);
        var nestedControls=columns.Where(column=>column.ControlKind is "List" or "SelectPage"&&
            (joinedFields.Contains(column.ColumnName)||column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
                joinedFields.Contains(column.ColumnName[..^3]))).ToArray();

        foreach(var (sourceId,targetId) in selections)
        {
            var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==targetId&&item.ConfigTableId==target.Id)??throw Invalid();
            var overlay=PageControl(sourceId,foreign.Id);
            if(!JavaWhitespace.IsBlank(overlay))
            {
                using var parsed=JsonDocument.Parse(overlay);
                if(!MatchesPublishedPage(parsed.RootElement,target,page))throw Invalid();
                var display=ReadValue(parsed.RootElement,"nameField");
                if(page.Id!=baseline.Id&&display.Length>0&&
                    !display.Equals(name,SelectionControlDetail.DisplayComparison(foreign.ControlKind)))throw Invalid();
            }
            if(page.Id==baseline.Id)continue;
            var parent=RequireParent(page);
            if(!ExposesLabel(page)||page.YzAdminTypeId!=baseline.YzAdminTypeId||
                PageKind(page)!=PageKind(baseline)||
                ExactDataManageValues.Field(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString())!=match||
                parent.Parent.Id!=baselineParent.Parent.Id||parent.Logical!=baselineParent.Logical||
                !parent.AdditionalTargets.Prepend(parent).Select(scope=>scope.Target.Id).SequenceEqual(
                    baselineParent.AdditionalTargets.Prepend(baselineParent).Select(scope=>scope.Target.Id),StringComparer.Ordinal)||
                !definition.HasEquivalentTerms(FixedConditionPlan.Compile(page.WhereSql,types.Keys),types)||
                pathControls.Any(column=>!CrossTableStorageColumns.KeepsDefinition(
                    EffectivePath(baseline.Id,column),EffectivePath(page.Id,column)))||
                nestedControls.Any(column=>PageControl(baseline.Id,column.Id)!=PageControl(page.Id,column.Id)))
                throw Invalid();
        }

        MultiTargetParentScope RequireParent(PageMetadata page)
        {
            if(!GlobalCrossTableTarget.HasExactSingleProjectScope(catalog,target,page)||
                GlobalCrossTableTarget.ExactSingleParent(catalog,target,page,resolving) is not {} parent||
                !IsProjectBoundCrossBusinessParent(catalog,target,page,parent))
                throw Invalid();
            return parent;
        }

        static string PageKind(PageMetadata page)=>page.Extra.GetValueOrDefault("type").ToString() is {Length:>0} kind?kind:"0";
        bool ExposesLabel(PageMetadata page)=>catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&
            field.ConfigColumnId==label.Id&&(field.IsVisibleInGrid()||field.IsVisibleInEdit()));
        string PageControl(string pageId,string columnId)=>catalog.ConfigPageColumns
            .SingleOrDefault(field=>field.ConfigPageId==pageId&&field.ConfigColumnId==columnId)?
            .Extra.GetValueOrDefault("controlDetail").ToString()??"";
        string EffectivePath(string pageId,ColumnMetadata column)=>
            PageControl(pageId,column.Id) is {Length:>0} detail&&!JavaWhitespace.IsBlank(detail)?detail:column.ControlDetail;
        static InvalidOperationException Invalid()=>new("冗余单值关系的备用字典须发布同一业务父键、名称及等价的项目和精确范围。");
    }

    /// <summary>父表及固定页必须属于当前目录，项目列必须真实存在，维护与业务均按当前已验证项目读取。</summary>
    private static void RequireProjectParentPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var fields=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        var project=fields.SingleOrDefault(column=>column.ColumnName=="yz_project_id");
        var deleted=fields.SingleOrDefault(column=>column.ColumnName=="delete_no");
        if(table.IsRongyu is not(0 or 1)||table.IsView!=0||table.IsFunctionTable!=0||table.YzProjectId!=catalog.YzProjectId||
            page.YzProjectId!=catalog.YzProjectId||!catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId)||
            page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0||
            project is not {LogicalType:"int64" or "string"}||!GlobalPhysicalRelationValue.IsScalar(storage,table,project)||
            deleted is not null&&(deleted.LogicalType!="datetime"||deleted.IsDbNotNull!=0||!GlobalPhysicalRelationValue.IsScalar(storage,table,deleted)))
            throw new NotSupportedException("普通父页需要本目录已发布的物理项目归属和活动范围。");
        _=ProjectParentConstants(page,fields.Where(column=>GlobalPhysicalRelationValue.IsScalar(storage,table,column)).Select(column=>column.ColumnName));
    }

    /// <summary>拆出已由物理作用域绑定的项目条件，保留原固定常量；禁止未接线的父或账号变量。</summary>
    public static string ProjectParentConstants(PageMetadata page,IEnumerable<string> fields)
    {
        var conditions=FixedConditionPlan.Compile(page.WhereSql,fields).Terms;
        var constants=new List<string>();
        foreach(var term in conditions)
        {
            if(term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable))constants.Add(term.ToDefinition());
            else if(term.Field!="yz_project_id"||term.Comparison!=FixedConditionComparison.Equal||
                term.Values.Count!=1||!term.Values[0].Text.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("普通父页只支持当前项目和已发布的物理常量条件。");
        }
        return string.Join(" AND ",constants);
    }
}
