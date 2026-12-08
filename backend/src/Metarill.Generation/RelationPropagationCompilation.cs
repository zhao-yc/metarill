using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using System.Text.Json;
namespace Metarill.Generation;

internal sealed record RelationPropagationBinding(TableModel Source,ColumnModel Foreign,TableModel Target,ColumnModel Value,ColumnModel Cache,bool Multiple=true,string? CrossTableColumnId=null,string? CrossTableLevelKey=null,string? CrossTablePageId=null)
{
    internal IReadOnlyDictionary<string,string>? CrossTableGlobalPages{get;init;}
    internal string? SelfTreePageId{get;init;}
    internal string? CrossTableAccountPageId { get; init; }
    internal string? CrossTableRecursivePageId { get; init; }
    internal string? ScopedSinglePageId { get; init; }
    internal string? CheckboxTargetPageId { get; init; }
    internal string? CheckboxSourceParentId { get; init; }
    internal string? TargetKey { get; init; }
    internal bool CrossTableScalarProjection { get; init; }
}
/// <summary>下发已证明的普通多值及跨表级联物理名称依赖，平台固定配置仍由其专用协调器维护。</summary>
internal static class RelationPropagationCompilation
{
    /// <summary>来自同一写入证明的根／页关系；R0实时名称不物化，未证明用途不冒充已支持传播。</summary>
    private static IReadOnlyList<RelationPropagationBinding> AllBindings(GenerationModel model)
    {
        var result=new List<RelationPropagationBinding>();
        // 视图的投影由数据库维护，不能登记为需要回填写入的物理名称副本。
        foreach(var table in model.Tables.Where(table=>table.Source.IsRongyu==1&&table.Source.IsView==0&&table.Source.IsFunctionTable==0))
        {
            result.AddRange(SelfTreePropagationCompilation.ForTable(model,table));
            foreach(var binding in MultiNameWriteCompilation.ForTable(model,table))
                result.Add(new(table,binding.Source,binding.Target,binding.Value,binding.Cache));
            foreach(var binding in DatabaseCheckboxCompilation.Caches(model,table))
                result.Add(new(table,binding.Source,binding.Target,binding.Value,binding.Cache){CheckboxTargetPageId=binding.CheckboxTargetPageId,CheckboxSourceParentId=binding.CheckboxSourceParentId});
            if(table.IsGlobal)
            {
                // 原下拉和单选共用已发布的页范围绑定，其余全局角色沿各自已证明的合约。
                result.AddRange(GlobalCachedSourceCompilation.ForModel(model)
                    .Where(binding=>binding.Source.Source.Id==table.Source.Id&&binding.ScopedSingle&&binding.Cache is not null)
                    .Select(binding=>new RelationPropagationBinding(table,binding.Foreign,binding.Target,binding.Name,binding.Cache!,false)
                        {ScopedSinglePageId=binding.Page.Source.Id}));
                // 具备行项目证明的全局源可另有真实物理级联副本。
                if(!table.Columns.Any(NonRedundantCrossTableSubset.Declared)||
                    !GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,table.Source))continue;
            }
            var crossLists=new HashSet<string>(StringComparer.Ordinal);
            // 完整写入链定义各级ID／名称归属；不按字段后缀猜目标，也不接受页间冲突定义。
            foreach(var page in table.Pages)foreach(var plan in CrossTableWriteCompilation.ForService(model,table,page))
            {
                var globalPages=plan.Read.Levels.Any(level=>level.Target.IsGlobal&&
                    (level.Target.Source.IsRongyu==0||FixedPageConditionCompilation.HasAccountVariables(level.Page)))||SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is not null?GlobalPages(plan):null;
                foreach(var level in plan.Levels)
                {
                    if(level.Id.Source.ControlKind=="List")crossLists.Add(level.Id.Source.Id);
                    var recursive=FixedPageConditionCompilation.HasLogicalFields(level.Read.Page);
                    var nameBinding=new RelationPropagationBinding(table,level.Id,level.Read.Target,level.Read.Name,level.Name,false,plan.Read.Source.Source.Id,level.Read.StorageRoleKey,level.Read.Target.IsGlobal?level.Read.Page.Source.Id:null)
                    {
                        CrossTableGlobalPages=globalPages,
                        TargetKey=level.Read.AlternateKey?.Source.ColumnName,
                        CrossTableAccountPageId=!recursive&&FixedPageConditionCompilation.HasAccountVariables(level.Read.Page)?level.Read.Page.Source.Id:null,
                        CrossTableRecursivePageId=recursive?level.Read.Page.Source.Id:null
                    };
                    result.Add(nameBinding);
                    result.AddRange(CrossTableScalarBindings(model,plan,nameBinding,level.Read));
                }
            }
            // 同一上级下拉已由固定级联计划维护，避免为同一物理名称副本登记第二份关系。
            if(!table.IsGlobal)result.AddRange(ScopedSingleBindings(model,table,crossLists));
        }
        foreach(var group in result.GroupBy(binding=>(binding.Source.Source.Id,binding.Cache.Source.Id)))
            if(group.Select(binding=>(binding.Foreign.Source.Id,binding.Target.Source.Id,binding.Value.Source.Id,binding.Multiple,binding.CrossTableColumnId,binding.CrossTableLevelKey,binding.CrossTablePageId,binding.SelfTreePageId,binding.CrossTableAccountPageId,binding.CrossTableRecursivePageId,binding.ScopedSinglePageId,binding.CheckboxTargetPageId,binding.CheckboxSourceParentId,binding.TargetKey,binding.CrossTableScalarProjection,PagesIdentity(binding.CrossTableGlobalPages))).Distinct().Count()!=1&&!group.All(binding=>SharedCrossTableCompilation.Equivalent(model,group.First(),binding)))throw new InvalidOperationException("同一名称缓存存在相互冲突的页面关系定义，未发布传播计划。");
        var bindings=result.GroupBy(binding=>(binding.Source.Source.Id,binding.Cache.Source.Id)).Select(group=>group.OrderByDescending(binding=>binding.CrossTableColumnId==binding.Foreign.Source.Id).ThenBy(binding=>binding.CrossTableColumnId,StringComparer.Ordinal).First()).OrderBy(binding=>binding.Source.Source.TableName,StringComparer.Ordinal).ThenBy(binding=>binding.Cache.Source.ColumnName,StringComparer.Ordinal).ToArray();
        var physical=bindings.Where(binding=>!Derived(model,binding)).ToArray();var derived=bindings.Where(binding=>Derived(model,binding)).ToArray();if(physical.Length>0)_=RelationMutationPlan.Compile(model.Catalog,Definitions(physical));if(derived.Length>0)DerivedCrossTableCaches.Validate(model.Catalog,Definitions(derived),Definitions(physical));return bindings;
    }

    /// <summary>已声明的普通联接副本复用该级联层的实际候选和来源归属。</summary>
    private static IEnumerable<RelationPropagationBinding> CrossTableScalarBindings(GenerationModel model,CrossTableWriteModel plan,
        RelationPropagationBinding layer,CrossTableLevelModel level)
    {
        var storage=MetadataStoragePolicy.ForTable(model.Catalog,level.Target.Source);
        foreach(var (cache,value) in CrossTableScalarColumns(layer.Source,level))
        {
            if(GlobalPhysicalRelationValue.IsScalar(storage,level.Target.Source,value.Source)||
                CrossTableStorageColumns.IsPublishedStoredProjection(model.Catalog,level.Target.Source,storage,level.Page.Source,value.Source)||
                NonRedundantReads.PublishedCrossDerivedProjection(model.Catalog,level.Target.Source,level.Page.Source,value.Source) is not null)
                yield return layer with {Value=value,Cache=cache,CrossTableScalarProjection=true,
                    CrossTableGlobalPages=layer.CrossTableGlobalPages??GlobalPages(plan)};
        }
    }

    /// <summary>读取与回填按同一个直接联接路径定位级联层的普通字段。</summary>
    private static IEnumerable<(ColumnModel Cache,ColumnModel Value)> CrossTableScalarColumns(TableModel owner,CrossTableLevelModel level)
    {
        foreach(var cache in owner.Columns.Where(column=>!column.Source.ColumnName.Equals(level.Prefix+"_name",StringComparison.OrdinalIgnoreCase)&&
            GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")))
        {
            var path=RelationStorageColumns.ReadJoinPath(cache.Source).Split('.');
            if(path.Length==2&&CrossTableStorageColumns.MatchesJoinLayer(path[0],level.Prefix)&&
                level.Target.Columns.SingleOrDefault(column=>string.Equals(column.Source.ColumnName,path[1],StringComparison.OrdinalIgnoreCase)) is{} value)
                yield return(cache,value);
        }
    }

    /// <summary>生成后的实时读取及维护仍需实际字典页的可见性，保留被联接的已存副本所在页。</summary>
    internal static IReadOnlySet<string> PublishedStoredCrossScalarPages(GenerationModel model,int sourceStorage)=>
        PublishedCrossScalarColumns(model,sourceStorage).Where(item=>item.Level.Target.Source.IsRongyu==1&&
                CrossTableStorageColumns.IsPublishedStoredProjection(model.Catalog,item.Level.Target.Source,
                    MetadataStoragePolicy.ForTable(model.Catalog,item.Level.Target.Source),item.Level.Page.Source,item.Value.Source))
            .Select(item=>item.Level.Page.Source.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>实时派生目标的下游单值联接需要来源页覆盖和上游固定范围一同进入生成目录。</summary>
    internal static IReadOnlySet<string> PublishedDerivedCrossScalarTables(GenerationModel model,int sourceStorage)=>
        PublishedCrossScalarColumns(model,sourceStorage).SelectMany(item=>
            NonRedundantReads.PublishedCrossDerivedProjection(model.Catalog,item.Level.Target.Source,item.Level.Page.Source,item.Value.Source)
                ?? Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal);

    /// <summary>生成目录只纳入业务表实际声明的级联联接。</summary>
    private static IEnumerable<(CrossTableLevelModel Level,ColumnModel Value)> PublishedCrossScalarColumns(GenerationModel model,int sourceStorage)=>
        model.Tables.Where(table=>table.Source.IsRongyu==sourceStorage&&table.Columns.Any(column=>
                GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")))
            .SelectMany(table=>table.Pages.SelectMany(page=>CrossTableWriteCompilation.ForService(model,table,page))
                .SelectMany(plan=>plan.Read.Levels.SelectMany(level=>CrossTableScalarColumns(table,level)
                    .Select(pair=>(level,pair.Value))))).DistinctBy(item=>(item.level.Page.Source.Id,item.Value.Source.Id));
    /// <summary>从原单值外键登记名称副本，由实际固定目标页决定逻辑路径和账号归属。</summary>
    private static IEnumerable<RelationPropagationBinding> ScopedSingleBindings(GenerationModel model,TableModel table,IReadOnlySet<string> crossLists)
    {
        foreach(var foreign in table.Columns.Where(column=>!column.IsSystem&&!crossLists.Contains(column.Source.Id)&&column.Source.ControlKind is "List" or "SelectPage"))
        {
            var target=ForeignValidationRenderer.Target(model,foreign);
            if(target is null)continue;
            var cache=SelectionDisplayFieldCompilation.Resolve(table,foreign);
            if(cache.Source.Id==foreign.Source.Id)continue;
            (PageMetadata Page,ColumnMetadata Name) proof;
            if(target.IsGlobal)
            {
                var global=GlobalSingleRelationTarget.RequireCached(model.Catalog,table.Source,foreign.Source,target.Source);
                // 物理全局字典的单选及固定下拉使用同一发布范围和来源行项目回填。
                if(!global.RequiresScopedCache||target.Source.IsRongyu!=0&&!global.UsesListPageScope&&
                    !global.ScopedAccount&&!global.FixedSelectionPage&&!global.ScopedPhysicalSelectionParent)continue;
                proof=(global.Page,global.Name);
            }
            else if(ProjectScopedSingleRelationTarget.Resolve(model.Catalog,table.Source,foreign.Source,target.Source) is {} project)
                proof=project;
            else continue;
            var value=target.Columns.Single(column=>column.Source.Id==proof.Name.Id);
            yield return new(table,foreign,target,value,cache,false){ScopedSinglePageId=proof.Page.Id};
        }
    }

    /// <summary>物理执行器只收到物理值；R0逻辑名称必须由完整维护及混合队列执行。</summary>
    internal static IReadOnlyList<RelationPropagationBinding> Bindings(GenerationModel model)=>AllBindings(model).Where(binding=>!Derived(model,binding)).ToArray();
    /// <summary>派生层继续绑定原控制列和层，不按名称后缀猜测目标。</summary>
    internal static IReadOnlyList<RelationPropagationBinding> DerivedBindings(GenerationModel model)=>AllBindings(model).Where(binding=>Derived(model,binding)).ToArray();
    /// <summary>以逻辑存储计划判断，不把R0表的真实物理名称误作派生。</summary>
    private static bool Derived(GenerationModel model,RelationPropagationBinding binding)=>
        binding.CrossTableScalarProjection||binding.CrossTableAccountPageId is not null||binding.CrossTableRecursivePageId is not null||binding.ScopedSinglePageId is not null||binding.CheckboxSourceParentId is not null||
        SelfTreeCache.UsesWholePath(model.Catalog,binding.Source.Source,binding.SelfTreePageId,binding.Value.Source.Id)||
        binding.CheckboxTargetPageId is {} checkboxPage&&model.Catalog.ConfigPages.SingleOrDefault(page=>page.Id==checkboxPage) is {} published&&
            DatabaseCheckboxDefinition.Parse(binding.Foreign.Source.ControlDetail)
                .AdditionalPhysicalFormConditions(model.Catalog,binding.Target.Source,published) is not null||
        !NonRedundantReadCompilation.Physical(model,binding.Target,binding.Value)||
        binding.Multiple&&Metarill.Data.Queries.NonRedundantReads.HasScopedMultiPage(model.Catalog,binding.Target.Source,binding.Foreign.Source);
    /// <summary>只有静态绑定的精确来源才发布传播能力，不按后缀扩大范围。</summary>
    internal static bool Supports(GenerationModel model,TableModel table,ColumnModel source)=>Bindings(model).Concat(DerivedBindings(model)).Any(binding=>binding.Source.Source.Id==table.Source.Id&&binding.Foreign.Source.Id==source.Source.Id);
    /// <summary>稳定ID是编译器与数据层之间唯一的关系输入，不传SQL或客户端路径。</summary>
    internal static RelationCacheDefinition[] Definitions(IReadOnlyList<RelationPropagationBinding> bindings)=>bindings.Select(binding=>new RelationCacheDefinition(binding.Source.Source.Id,binding.Foreign.Source.Id,binding.Target.Source.Id,binding.Value.Source.Id,binding.Cache.Source.Id,binding.Multiple){CrossTableColumnId=binding.CrossTableColumnId,CrossTableLevelKey=binding.CrossTableLevelKey,CrossTableScalarProjection=binding.CrossTableScalarProjection,CrossTablePageId=binding.CrossTablePageId,CrossTableGlobalPages=binding.CrossTableGlobalPages,SelfTreePageId=binding.SelfTreePageId,CrossTableAccountPageId=binding.CrossTableAccountPageId,CrossTableRecursivePageId=binding.CrossTableRecursivePageId,ScopedSinglePageId=binding.ScopedSinglePageId,CheckboxTargetPageId=binding.CheckboxTargetPageId,CheckboxSourceParentId=binding.CheckboxSourceParentId}).ToArray();
    /// <summary>派生级联或共享控制列携带完整全局页映射，供独立维护编译验证同一层链。</summary>
    internal static IReadOnlyDictionary<string,string>? GlobalPages(CrossTableWriteModel plan)
    {
        var levels=plan.Read.Levels.Where(level=>level.Target.IsGlobal).ToArray();return levels.Length==0?null:levels.ToDictionary(level=>level.StorageRoleKey,level=>level.Page.Source.Id,StringComparer.Ordinal);
    }
    /// <summary>保留名称传播实际使用的级联候选页，未使用的页面不进入维护目录。</summary>
    internal static IReadOnlySet<string> PublishedCascadePages(GenerationModel model,IEnumerable<RelationCacheDefinition> definitions,
        out IReadOnlySet<string> staticMultiPages)
    {
        var r0Tables=model.Catalog.ConfigTables.Where(table=>table.IsRongyu==0).Select(table=>table.Id).ToHashSet(StringComparer.Ordinal);
        var r0Pages=model.Catalog.ConfigPages.Where(page=>r0Tables.Contains(page.ConfigTableId)).Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        var typedNameColumns=model.Catalog.ConfigColumns.Where(column=>MultiValueLabel.IsTyped(column.LogicalType)).Select(column=>column.Id).ToHashSet(StringComparer.Ordinal);
        var pages=new HashSet<string>(StringComparer.Ordinal);
        var staticPages=new HashSet<string>(StringComparer.Ordinal);
        staticMultiPages=staticPages;
        pages.UnionWith(PublishedCrossProjectPages(model,definitions));
        foreach(var definition in definitions)
        {
            // 冻结后仍从同表发布页重验全局物理级联的真实项目归属。
            var projectBoundCross=definition.CrossTableColumnId is not null&&
                model.Catalog.ConfigTables.Any(table=>table.Id==definition.SourceTableId&&GlobalCrossTableTarget.Declared(table));
            if(projectBoundCross)
                pages.UnionWith(model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==definition.SourceTableId).Select(page=>page.Id));
            if(RelationMutationPlan.PublishedStoredCrossPageId(model.Catalog,definition) is {} storedCrossPage)
                pages.Add(storedCrossPage);
            if(definition.CheckboxTargetPageId is {} checkboxPage)pages.Add(checkboxPage);
            if(definition.Multiple&&model.Catalog.ConfigColumns.Single(column=>column.Id==definition.ForeignColumnId) is
                {ControlKind:"MultiCheckBoxDatabase" or "MultiSelectPage"} multi&&
                model.Catalog.ConfigTables.Single(table=>table.Id==definition.TargetTableId) is {} target&&GlobalCrossTableTarget.Declared(target))
            {
                // 物理传播和派生回填在宿主重新装载后仍从实际全局多值发布页读取条件。
                var source=model.Catalog.ConfigTables.Single(table=>table.Id==definition.SourceTableId);
                var proof=GlobalMultipleRelationTarget.RequireCached(model.Catalog,source,multi,target);
                pages.Add(proof.Page.Id);
                if(proof.UsesProjectPage||GlobalCrossTableTarget.Declared(source)&&proof.UsesStoredStaticPage)
                    staticPages.Add(proof.Page.Id);
                if(proof.UsesPhysicalParentPage||proof.UsesNonRedundantAccountPage||proof.UsesProjectPage&&target.IsRongyu==0&&FixedPageConditionCompilation.HasAccountVariables(
                    model.Tables.Single(table=>table.Source.Id==target.Id).Pages.Single(page=>page.Source.Id==proof.Page.Id)))
                {
                    // 精简维护目录须保留每个来源页的物理归属证明，宿主重启后也按实际来源行重算。
                    pages.UnionWith(model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id).Select(page=>page.Id));
                }
            }
            if(definition.SelfTreePageId is{} treePage)
            {
                pages.Add(treePage);
                var selected=model.Tables.Single(table=>table.Source.Id==definition.TargetTableId).Pages.Single(page=>page.Source.Id==treePage);
                if(FixedPageConditionCompilation.HasAccountVariables(selected))
                    pages.UnionWith(model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==definition.SourceTableId).Select(page=>page.Id));
            }
            var scopedTree=SelfTreeCache.HasScopedPage(model.Catalog,definition.SelfTreePageId)?definition.SelfTreePageId:null;
            if((definition.ScopedSinglePageId??definition.CrossTableAccountPageId??definition.CrossTableRecursivePageId??scopedTree) is{} accountPage)
            {
                pages.Add(accountPage);
                pages.UnionWith(model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==definition.SourceTableId).Select(page=>page.Id));
            }
            // 物理主键也须保留实际全局候选的固定条件，重启后的传播与回填继续分辨两侧范围。
            if(definition.CrossTablePageId is{} crossPage&&
                (projectBoundCross||r0Pages.Contains(crossPage)||typedNameColumns.Contains(definition.ValueColumnId)))pages.Add(crossPage);
            if(definition.CrossTableGlobalPages is{} mapping)
                pages.UnionWith(projectBoundCross?mapping.Values:mapping.Values.Where(r0Pages.Contains));
        }
        // 发布目录需能重新证明项目内来源使用的父角色，并在名称回填时执行实际全局父页条件。
        foreach(var binding in GlobalCachedSourceCompilation.ForModel(model))
        {
            var sourcePages=GlobalCachedRelationSource.RowProjectSelfTreeParentPages(model.Catalog,binding.Source.Source,binding.Foreign.Source);
            if(sourcePages.Count==0)continue;
            pages.UnionWith(sourcePages.Select(page=>page.Id));
            pages.Add(binding.Page.Source.Id);
        }
        return pages;
    }
    /// <summary>冻结名称回填所需的备用字段、来源覆盖与候选页可见性。</summary>
    internal static IReadOnlySet<(string Page,string Column)> PublishedCacheProofFields(GenerationModel model,
        IEnumerable<RelationCacheDefinition> definitions,out IReadOnlySet<string> rootListPages)
    {
        var fields=new HashSet<(string,string)>();
        var listPages=new HashSet<string>(StringComparer.Ordinal);
        rootListPages=listPages;
        // 逐行账号缓存的实际全局层也须保留字典字段，重启后重新验证发布资格。
        var scopedCrossPages=PublishedCrossProjectPages(model,definitions);
        fields.UnionWith(model.Catalog.ConfigPageColumns.Where(field=>scopedCrossPages.Contains(field.ConfigPageId))
            .Select(field=>(field.ConfigPageId,field.ConfigColumnId)));
        foreach(var definition in definitions)
        {
            // 字典页的名称和父键可见性也属于精简目录的发布证明。
            if(RelationMutationPlan.PublishedStoredCrossPageId(model.Catalog,definition) is {} storedCrossPage)
                fields.UnionWith(model.Catalog.ConfigPageColumns.Where(field=>field.ConfigPageId==storedCrossPage)
                    .Select(field=>(field.ConfigPageId,field.ConfigColumnId)));
            if(definition.CrossTableColumnId is not null&&model.Catalog.ConfigColumns.Any(column=>
                column.Id==definition.ForeignColumnId&&column.ControlKind=="List"))
            {
                // 重启后重新核对所有来源覆盖、目标页及名称、父键的可见性。
                var control=model.Catalog.ConfigColumns.Single(column=>column.Id==definition.CrossTableColumnId);
                using var detail=JsonDocument.Parse(control.ControlDetail);
                var levels=CrossTableFrontendProof.ComponentDefinition(detail.RootElement).GetProperty("levels").EnumerateArray().ToArray();
                var rank=Array.FindIndex(levels,level=>(level.TryGetProperty("key",out var key)?key.GetString():null)
                    is { Length:>0 } declared?declared==definition.CrossTableLevelKey:level.GetProperty("table").GetString()==definition.CrossTableLevelKey);
                if(rank<0)throw new InvalidOperationException("辅助下拉缺少已发布的级联层位。");
                // 与字典候选按同一列标识规则解析，维护目录保留实际物理父字段的稳定 ID。
                var parentId=rank==0?null:model.Catalog.ConfigColumns.Single(column=>column.ConfigTableId==definition.TargetTableId&&
                    string.Equals(column.ColumnName,levels[rank].GetProperty("parentField").GetString(),StringComparison.OrdinalIgnoreCase)).Id;
                foreach(var page in model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==definition.SourceTableId))
                    fields.Add((page.Id,definition.ForeignColumnId));
                foreach(var page in model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==definition.TargetTableId))
                {
                    listPages.Add(page.Id);
                    fields.Add((page.Id,definition.ValueColumnId));
                    if(parentId is not null)fields.Add((page.Id,parentId));
                }
            }
            if(!definition.Multiple)
            {
                if(definition.ScopedSinglePageId is { } baseline&&
                    model.Catalog.ConfigTables.Single(table=>table.Id==definition.TargetTableId) is {} dictionary&&
                    GlobalCrossTableTarget.Declared(dictionary))
                {
                    var owner=model.Catalog.ConfigTables.Single(table=>table.Id==definition.SourceTableId);
                    var foreign=model.Catalog.ConfigColumns.Single(column=>column.Id==definition.ForeignColumnId);
                    var proof=GlobalSingleRelationTarget.RequireCached(model.Catalog,owner,foreign,dictionary);
                    if(proof.AlternateCachePageIds.Count>0)
                    {
                        // 保留实际覆盖和所有参与共用名称副本的字典证明，宿主重启时复核范围。
                        foreach(var page in model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==owner.Id))
                            fields.Add((page.Id,foreign.Id));
                        var dictionaries=proof.AlternateCachePageIds.Append(baseline).ToHashSet(StringComparer.Ordinal);
                        listPages.UnionWith(dictionaries);
                        fields.UnionWith(model.Catalog.ConfigPageColumns.Where(field=>dictionaries.Contains(field.ConfigPageId))
                            .Select(field=>(field.ConfigPageId,field.ConfigColumnId)));
                    }
                }
                continue;
            }
            var source=model.Tables.Single(table=>table.Source.Id==definition.SourceTableId);
            var relation=source.Columns.Single(column=>column.Source.Id==definition.ForeignColumnId);
            if(relation.Source.ControlKind=="MultiSelectPage")
            {
                var target=model.Tables.Single(table=>table.Source.Id==definition.TargetTableId);
                string pageId;
                if(target.IsGlobal)
                {
                    var root=GlobalMultipleRelationTarget.RequireCached(model.Catalog,source.Source,relation.Source,target.Source);
                    if(root.Name.Id==definition.ValueColumnId)continue;
                    pageId=root.Page.Id;
                }
                else
                {
                    var root=SelectionControlDetail.Resolve(relation.Source.ControlDetail,null,
                        relation.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString());
                    var value=target.Columns.Single(column=>column.Source.Id==definition.ValueColumnId);
                    if(root.NameField.Equals(value.Source.ColumnName,StringComparison.OrdinalIgnoreCase)||
                        NonRedundantReadCompilation.Physical(model,target,value)&&
                        !Metarill.Data.Queries.NonRedundantReads.HasScopedMultiPage(model.Catalog,target.Source,relation.Source))continue;
                    pageId=root.PageId;
                }
                fields.Add((pageId,definition.ValueColumnId));
                foreach(var page in source.Pages.Where(page=>model.Catalog.ConfigPageColumns.Any(field=>
                    field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==relation.Source.Id&&
                    field.Extra.ContainsKey("controlDetail"))))
                    fields.Add((page.Source.Id,relation.Source.Id));
                continue;
            }
            if(relation.Source.ControlKind!="MultiCheckBoxDatabase")continue;
            var shared=definition.CheckboxTargetPageId is not null;
            if(definition.CheckboxTargetPageId is {} targetPage)fields.Add((targetPage,definition.ValueColumnId));
            foreach(var page in source.Pages)
            {
                if(shared&&!fields.Add((page.Source.Id,definition.ForeignColumnId)))continue;
                var checkbox=DatabaseCheckboxCompilation.Resolve(model,source,page,relation,forService:true).Definition;
                if(checkbox is {Conditions:{} condition}&&(checkbox.ProjectFormScope||checkbox.HasProjectJoinedScope))
                    fields.UnionWith(condition.Forms.Select(binding=>(page.Source.Id,binding.Column.Source.Id)));
                if(!page.Scopes.Any(scope=>scope.Source=="parent")&&checkbox is {FormParentField:{} formParent}&&
                    (checkbox.HasProjectStoredScope||checkbox.HasStoredGlobalParentScope||checkbox.HasNonRedundantGlobalPhysicalParentScope||
                     shared&&(checkbox.SharedLogicalParentScope||checkbox.ProjectFormScope)))
                    fields.Add((page.Source.Id,formParent.Source.Id));
            }
        }
        return fields;
    }

    /// <summary>维护和生成读取目录保留实际递归候选涉及的页面、控件和可见性声明。</summary>
    internal static IReadOnlySet<string> PublishedRecursiveTables(GenerationModel model,IEnumerable<(TableModel Table,PageModel Page)> roots)
    {
        var pending=new Queue<(TableModel Table,PageModel Page)>(roots);
        var tables=new HashSet<string>(StringComparer.Ordinal);
        var visited=new HashSet<string>(StringComparer.Ordinal);
        var storedNames=new HashSet<string>(StringComparer.Ordinal);
        while(pending.TryDequeue(out var root))
        {
            if(!visited.Add(root.Page.Source.Id))continue;
            tables.Add(root.Table.Source.Id);
            if(root.Table.IsGlobal&&root.Table.Source.IsRongyu==1)
                foreach(var field in GlobalPhysicalRelationValue.StoredPageConditionFields(model.Catalog,root.Table.Source,root.Page.Source))
                    KeepGlobalCacheProof(root.Table.Source,root.Table.Columns.Single(column=>column.Source.ColumnName==field).Source);
            if((MultiGlobalParentCompilation.SingleTarget(model,root.Table,root.Page)??
                MultiGlobalParentCompilation.PhysicalPageParent(model,root.Table,root.Page)) is {} parent)
            {
                var parentTable=model.Tables.Single(table=>table.Source.Id==parent.Parent.Id);
                var parentPageId=Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(model.Catalog,root.Table.Source.Id,root.Page.Source.Id);
                pending.Enqueue((parentTable,parentTable.Pages.Single(page=>page.Source.Id==parentPageId)));
            }
            if(FixedPageConditionCompilation.HasSelfTreeFields(root.Page))
                foreach(var tree in NonRedundantReadCompilation.SelfTreeNameQueries(model,root.Table,root.Page)
                    .Where(tree=>root.Page.Condition!.SelfTreeFields.Contains(CascadeTreeViewRenderer.Name(root.Table,tree.Source)!.Source.ColumnName)))
                    pending.Enqueue((tree.Target,tree.TargetPage));
            foreach(var dependency in CrossTableWriteCompilation.ForService(model,root.Table,root.Page).SelectMany(path=>path.Read.Levels))
            {
                tables.Add(dependency.Target.Source.Id);
                if(FixedPageConditionCompilation.HasLogicalFields(dependency.Page))
                    pending.Enqueue((dependency.Target,dependency.Page));
            }
        }
        return tables;

        // 运行目录需要上游固定字典页来重证名称副本，而不只需要当前页的物理筛选列。
        void KeepGlobalCacheProof(TableMetadata source,ColumnMetadata cache)
        {
            while(storedNames.Add(cache.Id))
            {
                var binding=GlobalCachedRelationSource.RequireCache(model.Catalog,source,cache);
                var target=model.Tables.Single(table=>table.Source.Id==binding.Target.Id);
                pending.Enqueue((target,target.Pages.Single(page=>page.Source.Id==binding.Page.Id)));
                source=binding.Target;
                cache=binding.Name;
                if(source.IsRongyu!=1||GlobalPhysicalRelationValue.IsScalar(
                    MetadataStoragePolicy.ForTable(model.Catalog,source),source,cache))
                    return;
            }
        }
    }
    /// <summary>精简维护目录与生成校验使用同一页范围，宿主可重新证明递归依赖。</summary>
    internal static MetadataCatalog PublishedMaintenanceMetadata(GenerationModel model,IReadOnlyList<RelationCacheDefinition> definitions)
    {
        var recursive=definitions.Select(item=>item.ScopedSinglePageId??item.CrossTableRecursivePageId??
            (SelfTreeCache.HasScopedPage(model.Catalog,item.SelfTreePageId)?item.SelfTreePageId:null)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var checkboxNamePages=new HashSet<string>(StringComparer.Ordinal);
        // 文本父和级联名称须保留实际字典页的字段发布及内层条件，供维护重新验证。
        foreach(var binding in definitions.Where(item=>item.Multiple))
        {
            var target=model.Tables.Single(table=>table.Source.Id==binding.TargetTableId);
            if(binding.CheckboxTargetPageId is {} sharedPage&&binding.CheckboxSourceParentId is not null)
            {
                var dictionary=target.Pages.Single(page=>page.Source.Id==sharedPage);
                checkboxNamePages.UnionWith(dictionary.Scopes.Where(scope=>scope.Source=="parent")
                    .Select(scope=>CascadeTreeReadCompilation.SourceParent(model,target,dictionary,scope.Column))
                    .OfType<CascadeTreeReadModel>().Select(tree=>tree.TargetPage.Source.Id));
            }
            if(binding.CheckboxTargetPageId is {} checkboxPage&&target.Source.IsRongyu==0)
            {
                var dictionary=target.Pages.Single(page=>page.Source.Id==checkboxPage).Source;
                var name=target.Columns.Single(column=>column.Source.Id==binding.ValueColumnId).Source.ColumnName;
                var publishedName=target.IsGlobal
                    ?GlobalCrossTableTarget.PublishedLogicalCrossName(model.Catalog,target.Source,dictionary,name) is not null
                    :name.EndsWith("_name",StringComparison.Ordinal)&&
                        CrossTableStorageColumns.PublishesPageField(model.Catalog,target.Source,dictionary,name);
                if(publishedName)
                {
                    checkboxNamePages.Add(dictionary.Id);
                    checkboxNamePages.UnionWith(NonRedundantReads.PublishedCheckboxNamePages(model.Catalog,target.Source.Id,dictionary.Id,name));
                }
            }
            if(binding.CheckboxTargetPageId is {} globalCheckboxPage&&target.IsGlobal)
            {
                // 不同存储模式的全局备用页都要保留来源路由及精确字段，供宿主重证共同的树父范围。
                var source=model.Tables.Single(table=>table.Source.Id==binding.SourceTableId);
                var field=source.Columns.Single(column=>column.Source.Id==binding.ForeignColumnId);
                foreach(var sourcePage in source.Pages)
                {
                    var compiled=DatabaseCheckboxCompilation.Resolve(model,source,sourcePage,field,forService:true).Definition;
                    if(compiled?.FixedCacheTargetPage?.Source.Id!=globalCheckboxPage||compiled.NameTargetPage is null||
                        compiled.SharedSelfTreeParent is null)continue;
                    checkboxNamePages.UnionWith([globalCheckboxPage,sourcePage.Source.Id,compiled.NameTargetPage.Source.Id,
                        compiled.SharedSelfTreeParent.TargetPage.Source.Id]);
                }
            }
            var relation=model.Catalog.ConfigColumns.Single(column=>column.Id==binding.ForeignColumnId);
            if(binding.ScopedSinglePageId is {} singlePage&&target.Pages.Single(page=>page.Source.Id==singlePage) is {} single&&
                MultiTargetParentScope.CompileProjectSelfTreeSinglePage(model.Catalog,target.Source,single.Source) is not null)
            {
                checkboxNamePages.Add(singlePage);
                checkboxNamePages.UnionWith(single.Scopes.Where(scope=>scope.Source=="parent")
                    .Select(scope=>CascadeTreeReadCompilation.SourceParent(model,target,single,scope.Column))
                    .OfType<CascadeTreeReadModel>().Select(tree=>tree.TargetPage.Source.Id));
            }
            if(relation.ControlKind=="MultiSelectPage")
            {
                var detail=SelectionControlDetail.Resolve(relation.ControlDetail,null,
                    relation.Extra.GetValueOrDefault("linkConfigPageId").ToString());
                var selection=target.Pages.SingleOrDefault(page=>page.Source.Id==detail.PageId);
                var label=target.Columns.SingleOrDefault(column=>column.Source.Id==binding.ValueColumnId);
                // 物理副本也需要实际候选页的显示列及范围，重启后按同一声明验证回填。
                if(selection is not null&&label is not null&&ProjectScopedSingleRelationTarget.PublishesStoredLabel(
                    model.Catalog,target.Source,selection.Source,label.Source))
                    checkboxNamePages.Add(selection.Source.Id);
                if(selection is not null&&
                    MultiTargetParentScope.CompileProjectSelfTreeMultiPage(model.Catalog,target.Source,selection.Source) is not null)
                {
                    checkboxNamePages.Add(selection.Source.Id);
                    checkboxNamePages.UnionWith(model.Catalog.ConfigPages.Where(page=>page.ConfigTableId==binding.SourceTableId).Select(page=>page.Id));
                    checkboxNamePages.UnionWith(selection.Scopes.Where(scope=>scope.Source=="parent")
                        .Select(scope=>CascadeTreeReadCompilation.SourceParent(model,target,selection,scope.Column))
                        .OfType<CascadeTreeReadModel>().Select(tree=>tree.TargetPage.Source.Id));
                }
            }
            if(MySqlNonRedundantReadCompiler.StoredBusinessMultiTargetPage(model.Catalog,target.Source,relation) is not {} page)
                continue;
            recursive.Add(page.Id);
            recursive.UnionWith(model.Catalog.ConfigPages.Where(source=>source.ConfigTableId==binding.SourceTableId).Select(source=>source.Id));
        }
        var roots=model.Tables.SelectMany(table=>table.Pages.Where(page=>recursive.Contains(page.Source.Id)).Select(page=>(table,page)));
        var treePages=definitions.Where(item=>item.SelfTreePageId is not null&&SelfTreeCache.UsesWholePath(model.Catalog,
            model.Catalog.ConfigTables.Single(table=>table.Id==item.SourceTableId),item.SelfTreePageId,item.ValueColumnId)).Select(item=>item.SelfTreePageId!);
        // 维护目录保留来源页的选择控件覆盖，重新验证副本的固定实际目标。
        var scopedTables=PublishedRecursiveTables(model,roots).ToHashSet(StringComparer.Ordinal);
        scopedTables.UnionWith(PublishedDerivedCrossScalarTables(model,1));
        var scalarReferences=DerivedCrossTableCaches.ScopedSingleReferencedTables(model.Catalog,definitions);
        scopedTables.UnionWith(model.Tables.Where(table=>scalarReferences.Contains(table.Source.TableName)).Select(table=>table.Source.Id));
        scopedTables.UnionWith(definitions.Where(definition=>definition.ScopedSinglePageId is not null&&
            (model.Tables.Any(table=>table.Source.Id==definition.TargetTableId&&!table.IsGlobal)||
                model.Catalog.ConfigColumns.Any(column=>column.Id==definition.ForeignColumnId&&column.ControlKind=="List")))
            .Select(definition=>definition.SourceTableId));
        scopedTables.UnionWith(definitions.Where(definition=>definition.CheckboxSourceParentId is not null)
            .Select(definition=>definition.SourceTableId));
        var pages=PublishedCascadePages(model,definitions,out var staticMultiPages);
        var proofFields=PublishedCacheProofFields(model,definitions,out var rootListPages);
        return GenerationMetadataPublisher.ForRelations(model.Catalog,pages,
            selfTreeNamePages:treePages.Concat(PublishedStoredCrossScalarPages(model,1)).Concat(checkboxNamePages),
            nestedTables:scopedTables,cacheProofFields:proofFields,
            staticMultiPages:staticMultiPages,rootListPages:rootListPages);
    }

    /// <summary>映射按稳定键比较，不把字典引用或插入顺序当作不同权限范围。</summary>
    internal static string PagesIdentity(IReadOnlyDictionary<string,string>? pages)=>pages is null?"":System.Text.Json.JsonSerializer.Serialize(pages.OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToArray());

    /// <summary>只保留实际跨表路径中明确限定项目的全局字典页。</summary>
    private static IReadOnlySet<string> PublishedCrossProjectPages(GenerationModel model,IEnumerable<RelationCacheDefinition> definitions)
    {
        var published=definitions.SelectMany(definition=>definition.CrossTableGlobalPages?.Values??[])
            .Concat(definitions.Select(definition=>definition.CrossTablePageId).OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        return model.Tables.Where(table=>table.IsGlobal).SelectMany(table=>table.Pages.Where(page=>published.Contains(page.Source.Id)&&
            page.Scopes.Any(scope=>scope.Source=="project")).Select(page=>page.Source.Id)).ToHashSet(StringComparer.Ordinal);
    }

}
