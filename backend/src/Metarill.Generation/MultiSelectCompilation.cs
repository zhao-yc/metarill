using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

internal sealed record MultiSelectModel(ColumnModel Source, TableModel Target, PageModel TargetPage, ColumnModel Name, ColumnModel? Names,
    bool SameParent, string? TargetParentField, IReadOnlyList<TableModel> TargetParents, string ButtonText)
{
    internal bool LogicalSourceParent { get; init; }
    internal ColumnModel? SharedTextParent { get; init; }
    internal bool SharedInt32CrossParent { get; init; }
    internal CascadeTreeReadModel? SharedSelfTreeParent { get; init; }
    internal bool FunctionTextParent { get; init; }
    internal bool FunctionInt32Parent { get; init; }
    internal ColumnModel? LogicalParentBusinessKey { get; init; }
    internal IReadOnlyList<ColumnModel> CompoundSourceDependencies { get; init; } = [];
    internal bool PublishedPhysicalSource { get; init; }
    internal bool UsesPageRead { get; init; }
    internal bool UsesTargetPageScope { get; init; }
    internal bool UsesNameOverride { get; init; }
    internal bool HasProjectStoredLabel { get; init; }
    internal bool GlobalParent { get; init; }
    internal RelationConditionModel? ImportCondition { get; init; }
    internal ExactDataManageModel? ExactTarget { get; init; }
    internal bool UsesGlobalExactRead { get; init; }
    internal bool IntegerLabel => !Name.IsId&&Name.Type is ("int?" or "long?");
    internal bool TypedLabel => !Name.IsId&&Metarill.Core.Contracts.MultiValueLabel.IsTyped(Name.Source.LogicalType);

    /// <summary>候选写校验与旧值检查使用同一个来源父字段。</summary>
    internal ColumnModel? WriteParentColumn(TableModel table, PageModel page) => SameParent
        ? page.Scopes.First(scope => scope.Source == "parent").Column
        : table.Columns.SingleOrDefault(column => column.JsonName == TargetParentField);
}
internal sealed record MultiSelectResult(MultiSelectModel? Definition, string? Reason);

/// <summary>编译可证明的冗余与非冗余多选；未覆盖的范围和派生名称不能静默标为支持。</summary>
internal static class MultiSelectCompilation
{
    /// <summary>辅助名称只读且使用HTTP数组，实体仍保持原JSON文本存储。</summary>
    internal static GenerationModel Prepare(GenerationModel model)
    {
        var definitions = model.Tables.ToDictionary(table => table.Source.Id, table => table.Pages
            .SelectMany(page => table.Source.IsFunctionTable == 1 ? ForPage(model, table, page) : ForService(model, table, page)).ToArray());
        return model with { Tables = model.Tables.Select(table =>
        {
            var actual = definitions[table.Source.Id];
            var names = actual.Where(definition => definition.Names is not null)
                .Select(definition => definition.Names!.Source.Id).ToHashSet(StringComparer.Ordinal);
            names.UnionWith(MultiNameWriteCompilation.ForTable(model,table).Select(binding=>binding.Cache.Source.Id));
            // 可发布全局候选与带真实项目归属的业务记录分别使用各自的查询范围。
            var scopedGlobal = table.HasScopedGlobalCache || table.IsGlobal && table.Source.IsRongyu == 1 &&
                actual.Any(definition => FixedPageConditionCompilation.HasStoredGlobalMultiScope(definition.Target, definition.TargetPage) ||
                    FixedPageConditionCompilation.HasGlobalProjectMultiScope(definition.Target, definition.TargetPage) ||
                    definition.TargetPage.Condition is {} account&&GlobalMultipleRelationTarget.IsNonRedundantAccountPage(
                        definition.Target.Source,definition.TargetPage.Source,account.Syntax,checkbox:false)||
                    UsesStaticGlobalDictionary(definition)||
                    definition.Target.IsGlobal&&
                    GlobalMultipleRelationTarget.RequireCached(model.Catalog,table.Source,definition.Source.Source,definition.Target.Source) is {} range&&
                    (range.UsesPhysicalParentPage||range.UsesExactLogicalProjectParentPage||definition.UsesGlobalExactRead&&
                        (range.UsesStoredStaticPage||range.UsesProjectPage||range.UsesNonRedundantAccountPage)));
            ColumnModel Fix(ColumnModel column) => names.Contains(column.Source.Id) ? column with { IsManagedMultiNames = true } : column;
            IReadOnlyList<ColumnModel> FixAll(IReadOnlyList<ColumnModel> columns) => columns.Select(Fix).ToArray();
            return table with { HasScopedGlobalCache = scopedGlobal, Columns = FixAll(table.Columns), Pages = table.Pages.Select(page => page with { Readable = FixAll(page.Readable), Writable = FixAll(page.Writable.Where(column => !names.Contains(column.Source.Id)).ToArray()), Searchable = FixAll(page.Searchable), Sortable = FixAll(page.Sortable), ListColumns = FixAll(page.ListColumns), DetailColumns = FixAll(page.DetailColumns) }).ToArray() };
        }).ToArray() };
    }

    /// <summary>固定全局字典不读取动态项目或父参数，实际调用仍经过原目标页发布证明。</summary>
    internal static bool UsesStaticGlobalDictionary(MultiSelectModel definition) =>
        definition.TargetPage.Scopes.Count == 0 &&
        (definition.Target.Source.IsRongyu == 1 || !FixedPageConditionCompilation.HasLogicalFields(definition.TargetPage)) &&
        GlobalMultipleRelationTarget.IsStoredStaticPage(definition.Target.Source, definition.TargetPage.Source,
            definition.TargetPage.Condition?.Syntax, allowExact:definition.Target.Source.IsRongyu==1&&definition.ExactTarget is not null);

    /// <summary>来源和目标均绑定稳定元数据ID，客户端不能替换表或页面。</summary>
    internal static IReadOnlyList<MultiSelectModel> ForPage(GenerationModel model, TableModel table, PageModel page) => page.Readable.Concat(page.Writable).DistinctBy(column => column.Source.Id)
        .Where(column => column.Source.ControlKind == "MultiSelectPage").Select(column => Resolve(model, table, page, column).Definition).OfType<MultiSelectModel>().ToArray();

    /// <summary>服务规则覆盖表级关系，隐藏字段仍需在复制或父依赖变化时验证；不会因此下发额外VO字段。</summary>
    internal static IReadOnlyList<MultiSelectModel> ForService(GenerationModel model, TableModel table, PageModel page) => table.Columns.Where(column => column.Source.ControlKind == "MultiSelectPage")
        .Select(column => Resolve(model, table, page, column, forService: true).Definition).OfType<MultiSelectModel>().ToArray();

    /// <summary>非冗余显式复选使用已发布多选页；独立父级必须在本列表能取得实际标量。</summary>
    internal static MultiSelectModel? CheckboxFilterOptions(GenerationModel model, TableModel table, PageModel page, ColumnModel source)
    {
        if (source.Source.ControlKind != "MultiSelectPage" ||
            !ControlRenderer.UsesMultiIdCheckboxFilter(source) ||
            SelectionNameFilterCompilation.EffectiveFilterKind(model, page, source) != "MultiSelectPage")
            return null;
        var definition = Resolve(model, table, page, source, forService: true).Definition;
        if(table.Source.IsRongyu!=0&&definition is not {SharedTextParent:not null,Target.Source.IsRongyu:0}&&
            definition?.SharedInt32CrossParent!=true&&definition?.SharedSelfTreeParent is null)
            return null;
        if (definition?.TargetParentField is {} field &&
            !page.Searchable.Any(column => column.JsonName == field && ControlRenderer.HasScalarSourceFilter(model, page, column)))
            return null;
        return definition;
    }

    /// <summary>额外SQL或未知父映射返回明确缺口，保留原配置而不扩大候选范围。</summary>
    internal static MultiSelectResult Resolve(GenerationModel model, TableModel table, PageModel page, ColumnModel source, bool forService = false, bool rootDefinition = false)
    {
        MultiSelectResult Gap(string reason) => new(null, "MultiSelectPage尚未支持：" + reason);
        var functionForm = table.Source.IsFunctionTable == 1;
        if (table.Source.IsRongyu is not (0 or 1)) return Gap("未识别的多选存储模式。");
        if (source.Type != "string?" || !source.Source.ColumnName.EndsWith("_ids", StringComparison.Ordinal)) return Gap("字段必须为已声明的字符串_ids存储。");
        if (!forService && !page.Readable.Any(column => column.Source.Id == source.Source.Id)) return Gap("来源页未开放ID字段，无法形成完整字段合同。");
        try
        {
            var field = rootDefinition ? null : model.Catalog.ConfigPageColumns.SingleOrDefault(candidate => candidate.ConfigPageId == page.Source.Id && candidate.ConfigColumnId == source.Source.Id);
            var linkedPage = source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
            var root = SelectionControlDetail.Resolve(source.Source.ControlDetail, null, linkedPage);
            var effective = field is null ? root : SelectionControlDetail.Resolve(source.Source.ControlDetail,
                field.Extra.GetValueOrDefault("controlDetail").ToString(), linkedPage);
            var pageId = effective.PageId;
            var target = model.Tables.SingleOrDefault(candidate => candidate.Pages.Any(targetPage => targetPage.Source.Id == pageId));
            var targetPage = target?.Pages.Single(candidate => candidate.Source.Id == pageId);
            if (target is null || target.Source.IsFunctionTable == 1 || targetPage is null || !SelectionPageRenderer.Enabled(targetPage)) return Gap("目标必须是已声明的type=2多选页面。");
            if (!root.MatchesTarget(source.Source, effective, target.Source) ||
                root.PageId.Length > 0 && !target.Pages.Any(candidate => candidate.Source.Id == root.PageId))
                return Gap("目标页与声明关联表不一致。");
            if (!target.IsGlobal && !target.Columns.Any(column => column.Source.ColumnName == "yz_project_id")) return Gap("目标未声明项目归属或明确全局范围。");
            var comparison = SelectionControlDetail.DisplayComparison(source.Source.ControlKind);
            var name = target.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(effective.NameField, comparison));
            // 已存联接名称由实际字典页证明，不能由表名或同名字段推断可读。
            var globalCachedName=name is not null&&target.IsGlobal&&NonRedundantReadCompilation.Physical(model,target,name)&&
                GlobalPhysicalRelationValue.IsPublishedScalar(model.Catalog,MetadataStoragePolicy.ForTable(model.Catalog,target.Source),target.Source,name.Source);
            var storedProjectName = name is not null &&
                ProjectScopedSingleRelationTarget.PublishesStoredLabel(model.Catalog, target.Source, targetPage.Source, name.Source);
            var scalarLabel=name is not null&&(SupportsTypedLabel(model,table,source,target,name)||
                storedProjectName&&Metarill.Core.Contracts.MultiValueLabel.IsTyped(name.Source.LogicalType)||
                target.IsGlobal&&GlobalMultipleRelationTarget.IsPublishedPhysicalMultiScalar(
                    model.Catalog,target.Source,name.Source,targetPage.Source));
            if (name is null || GenerationModel.Enabled(name.Source.Extra,"isJoinColumn")&&
                !DerivedMultiNamesCompilation.Declared(model,target,name)&&!globalCachedName&&!storedProjectName ||
                name.IsJsonArray || name.Type != "string?" && !name.IsId&&!scalarLabel ||
                !targetPage.Readable.Any(column => column.Source.Id == name.Source.Id))
                return Gap("名称字段不在目标页可读投影或类型未支持。");
            if (ManagerCredentialCompilation.IsCredential(target,name)) return Gap("账号凭据不能作为多选名称读取列。");
            var sharedTextParent=SharedRedundantParentCompilation.CommonTextParent(model,table,page,target,targetPage,
                allowSparseTarget:true,allowCompoundSource:true,allowGlobalExactTarget:true)??
                NonRedundantCrossParentCompilation.CommonTextParent(model,table,page,target,targetPage,
                    allowStoredTarget:true,allowGlobalTarget:true,allowCompoundSource:true);
            var storedInt32Parent = functionForm
                ? Metarill.Data.Queries.NonRedundantReads.CompileFunctionStoredInt32Parent(model.Catalog, target.Source, targetPage.Source)
                : target.Source.IsRongyu == 1 && !table.IsGlobal
                    ? NonRedundantCrossParentCompilation.StoredInt32Dictionary(model, target, targetPage)
                    : null;
            var changedName=!root.NameField.Equals(name.Source.ColumnName,comparison);
            // 非冗余字典的名称副本与 ID 校验共用实际范围锁读。
            var globalExactRead=(table.Source.IsRongyu==0&&(table.IsGlobal||changedName)||
                table.Source.IsRongyu==1&&target.Source.IsRongyu==0)&&
                GlobalCrossTableTarget.DeclaresExactMulti(target.Source,targetPage.Source);
            var derived=DerivedMultiNamesCompilation.Declared(model,target,name);
            // 功能表确认直接使用目标页的查询范围；业务表的写入和导入也需要同一精确范围。
            var exactTarget=functionForm?null:ExactDataManageCompilation.Resolve(model,target,targetPage);
            var fixedPage=root.PageId;
            var pageOverride=pageId!=fixedPage;
            var cachePageOverride = !functionForm && table.Source.IsRongyu == 1 && pageOverride;
            var projectCrossDictionary = cachePageOverride && !table.IsGlobal && !target.IsGlobal &&
                (target.Source.IsRongyu == 0 || target.Source.IsRongyu == 1 && !derived);
            var globalExactOverride=cachePageOverride&&!table.IsGlobal&&target.IsGlobal&&exactTarget is not null;
            var globalSparseInt32=!functionForm&&!table.IsGlobal&&exactTarget is not null&&
                NonRedundantCrossParentCompilation.IsGlobalSparseInt32Dictionary(model,target,targetPage);
            var int32CrossDictionary = projectCrossDictionary && (storedInt32Parent is not null ||
                target.Source.IsRongyu == 0 && NonRedundantCrossParentCompilation.UsesInt32Parent(model, target, targetPage)) ||
                globalExactOverride&&(storedInt32Parent is not null||globalSparseInt32)&&
                    ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget!);
            var primary = cachePageOverride ? target.Pages.SingleOrDefault(candidate => candidate.Source.Id == fixedPage) : null;
            var storedCrossName = projectCrossDictionary &&
                (CrossTableStorageColumns.PublishesProjectMultiCrossName(model.Catalog,target.Source,targetPage.Source,name.Source.ColumnName)||
                    primary is not null&&CrossTableStorageColumns.PublishesProjectMultiCrossName(
                        model.Catalog,target.Source,primary.Source,name.Source.ColumnName));
            var globalExactTreeParent=globalExactOverride&&ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget!)
                ?CascadeTreeReadCompilation.CommonFixedSourceParent(model,table,page,target,targetPage):null;
            var globalExactDictionary=globalExactTreeParent is not null||globalExactOverride&&(sharedTextParent is not null||int32CrossDictionary);
            var cachedDictionaryOverride = cachePageOverride &&
                (storedProjectName || storedCrossName || globalExactDictionary ||
                    projectCrossDictionary && (sharedTextParent is not null || int32CrossDictionary));
            if (cachedDictionaryOverride)
            {
                // 两页即使写了相同父条件，也须分别证明与来源共用同一条业务父路径。
                if (changedName || primary is null || !SelectionPageRenderer.Enabled(primary) ||
                    !EquivalentCacheDictionary(model,target,primary,targetPage,name,root.WhereSql,effective.WhereSql,
                        globalExactDictionary?exactTarget:null) ||
                    storedCrossName && !NonRedundantReads.ShareProjectMultiCrossName(
                        model.Catalog,target.Source,primary.Source,targetPage.Source,name.Source.ColumnName) ||
                    sharedTextParent is not null &&
                        SharedRedundantParentCompilation.CommonTextParent(model, table, page, target, primary,
                            allowSparseTarget:true,allowCompoundSource:true,allowGlobalExactTarget:globalExactDictionary) != sharedTextParent ||
                    globalExactTreeParent is not null &&
                        CascadeTreeReadCompilation.CommonFixedSourceParent(model,table,page,target,primary) is null ||
                    int32CrossDictionary &&
                        !NonRedundantCrossParentCompilation.SharesInt32Parent(model, table, page, target, primary))
                    return Gap("冗余多选要求备用字典发布同一名称、同一父键及相同范围。");
            }
            var liveProjectStoredDictionary = table.Source.IsRongyu == 0 && target.Source.IsRongyu == 1 &&
                !table.IsGlobal && !target.IsGlobal &&
                NonRedundantReads.IsProjectFixedMultiSelectTarget(model.Catalog, target.Source, targetPage.Source);
            // 备用页仍须独立证明共用的树节点键和祖先，非冗余来源按实际字典条件读取。
            var sharedSelfTreeParent=globalExactTreeParent??(!functionForm&&
                (!pageOverride||cachedDictionaryOverride||liveProjectStoredDictionary||
                    table.Source.IsRongyu==0&&(target.Source.IsRongyu==0||target.IsGlobal&&exactTarget is not null))&&
                (exactTarget is null||ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget))
                ?CascadeTreeReadCompilation.CommonFixedSourceParent(model,table,page,target,targetPage):null);
            var scoped=sharedSelfTreeParent is null&&storedInt32Parent is null&&(sharedTextParent is null||target.Source.IsRongyu==0)&&
                (globalExactRead||FixedPageConditionCompilation.HasMultiTargetScope(model,target,targetPage));
            // 文本父身份独立于名称联接，非冗余目标的名称终点由固定读取计划复核。
            if(sharedTextParent is not null&&(name.Type!="string?"&&!scalarLabel||
                target.Source.IsRongyu!=0&&(derived||FixedPageConditionCompilation.HasLogicalFields(targetPage)||
                    exactTarget is not null&&!ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget))))
                return Gap("共用文本父键的多选需要已证明的标量名称和发布页面条件。");

            if(!functionForm&&(scoped||derived))DerivedMultiNamesCompilation.Require(model,table,target,targetPage,name,exactTarget);
            // 冗余回填沿默认页，实时读取沿实际页。两种模式均须校验实际候选页的业务父键。
            var unsupportedParentOverride=pageOverride&&!liveProjectStoredDictionary&&!cachedDictionaryOverride;
            if(sharedTextParent is not null&&unsupportedParentOverride)
            {
                // 非冗余备用页可绑定已经证明的同一文本父键。全局字典还须保留实际精确权限及物理项目范围。
                var liveCrossParentDictionary=!functionForm&&table.Source.IsRongyu==0&&!table.IsGlobal&&
                    (!target.IsGlobal&&target.Source.IsRongyu==0||exactTarget is not null&&
                        GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,targetPage.Source));
                if(!liveCrossParentDictionary)return Gap("共用文本父键的多选需沿用表级候选页。");
            }
            var liveGlobalStoredInt32=table.Source.IsRongyu==0&&target.IsGlobal&&storedInt32Parent is not null;
            if(!functionForm&&storedInt32Parent is not null&&(unsupportedParentOverride&&!liveGlobalStoredInt32||derived||
                FixedPageConditionCompilation.HasLogicalFields(targetPage)||
                exactTarget is not null&&!ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget)))
                return Gap("冗余 INT 字典需沿用表级发布的物理字段和已证明的候选条件。");
            // 实时名称绑定实际候选页。普通备用页仍须证明同项目，但无需套用默认字典的固定条件。
            var projectOnlyOverride=pageOverride&&table.Source.IsRongyu==0&&!table.IsGlobal&&
                Metarill.Data.Queries.NonRedundantReads.IsProjectOnlyStoredMultiSelectPage(model.Catalog,target.Source,targetPage.Source);
            // 非冗余来源的备用全局字典页使用自己的查询和范围，持久名称副本仍使用表级页。
            var globalPageRead=table.Source.IsRongyu==0&&target.IsGlobal&&(pageOverride||sharedSelfTreeParent is not null||
                liveGlobalStoredInt32||globalSparseInt32||target.Source.IsRongyu==1&&sharedTextParent is not null);
            var pageRead=globalPageRead||table.Source.IsRongyu==0&&!table.IsGlobal&&!target.IsGlobal&&
                (target.Source.IsRongyu==0||projectOnlyOverride||storedInt32Parent is not null||liveProjectStoredDictionary);
            if(!functionForm&&pageOverride&&!pageRead&&!cachedDictionaryOverride&&
                (scoped||target.Pages.Any(candidate=>candidate.Source.Id==fixedPage&&FixedPageConditionCompilation.HasMultiTargetScope(model,target,candidate))))
                return Gap("限定范围的目标页必须与表级读取和缓存绑定一致。");
            var query=FixedPageQueryCompilation.For(target,targetPage);
            var definition=new SelectionControlDefinition(pageId,name.Source.ColumnName,effective.ButtonText,effective.WhereSql,"");
            RelationConditionModel? importCondition=null;
            if(!FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,definition,out _))
            {
                if(functionForm)return Gap("额外控件范围需要固定来源字段读取协议，不能使用宽范围目标页代替。");
                if(ForeignValidationRenderer.Target(model,source)?.Source.Id!=target.Source.Id)
                    return Gap("导入附加条件的目标页必须与实际存储外键一致。");
                // 原 Excel 反查叠加控件条件；普通候选和名称缓存只使用已发布的目标页范围。
                var condition=RelationConditionsCompilation.SelectionImport(model,table,page,query,definition.WhereSql);
                if(condition.HasLogicalFields)DerivedMultiNamesCompilation.ValidateLogicalImport(model,target,targetPage,name,condition,exactTarget);
                importCondition=condition;
            }
            if (!FixedPageQueryCompilation.MatchesDefaultOrder(query, effective.OrderBy))
                return Gap("控件排序与目标页有效默认排序不一致。");
            TableModel Parent(ColumnModel column) => model.Tables.Single(candidate => !string.IsNullOrWhiteSpace(column.Source.LinkConfigTableId) ? candidate.Source.Id == column.Source.LinkConfigTableId : candidate.Source.TableName + "_id" == column.Source.ColumnName);
            // 非冗余跨表祖先列按固定层位归属实际父表，列前缀与真实表名可以不同。
            TableModel SourceParent(ColumnModel column) =>
                NonRedundantCrossParentCompilation.Find(model, table, page, column) is { } path
                    ? path.Read.Levels[path.Index].Target
                    : CascadeTreeReadCompilation.SourceParent(model,table,page,column)?.Target??
                        SharedRedundantParentCompilation.ForColumn(model,table,page,column).FirstOrDefault()?.Level.Target??Parent(column);
            var sourceScopes=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column).ToArray();
            var sourceParents=sourceScopes.Select(column=>SourceParent(column).Source.Id).Distinct().Order().ToArray();
            var compoundLogical=!functionForm&&sourceScopes.Length>1&&sourceParents.Length==1&&
                sourceScopes.Any(column=>NonRedundantCrossParentCompilation.Managed(model,table,page,column));
            var scopedParent=storedInt32Parent??(sharedSelfTreeParent is null?null:target.IsGlobal
                ?MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(
                    model.Catalog,target.Source,targetPage.Source,checkbox:false,allowExact:exactTarget is not null)
                :MultiTargetParentScope.CompileProjectSelfTreeMultiPage(model.Catalog,target.Source,targetPage.Source));
            if(scopedParent is null&&(scoped||compoundLogical&&sharedTextParent is null)&&targetPage.Scopes.Any(scope=>scope.Source=="parent"))
            {
                var syntax=FixedConditionPlan.Compile(targetPage.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName));
                // 功能表没有业务行写校验，父字段仍须沿实际多选页的精确权限和发布范围证明。
                var allowExactParent=exactTarget is not null||functionForm&&
                    GlobalCrossTableTarget.DeclaresExactMulti(target.Source,targetPage.Source);
                scopedParent=target.IsGlobal?GlobalCrossTableTarget.StoredMultiParent(model.Catalog,target.Source,targetPage.Source,allowExact:allowExactParent)??
                    MultiTargetParentScope.CompileGlobalPage(model.Catalog,target.Source,syntax):
                    MultiTargetParentScope.CompileSelectionPage(model.Catalog,target.Source,syntax,allowGlobalParent:true,
                        allowStoredPhysicalParents:target.Source.IsRongyu==1&&
                            (Metarill.Data.Queries.NonRedundantReads.IsProjectFixedMultiSelectTarget(model.Catalog,target.Source,targetPage.Source)||
                                functionForm&&Metarill.Data.Queries.NonRedundantReads.IsProjectStoredExactMultiGlobalParent(model.Catalog,target.Source,targetPage.Source)));
            }
            if(functionForm)scopedParent??=MultiGlobalParentCompilation.PhysicalPageParent(model,target,targetPage);
            var targetParents = scopedParent is not null?[model.Tables.Single(parent=>parent.Source.Id==scopedParent.Parent.Id)]:
                targetPage.Scopes.Where(scope => scope.Source == "parent").Select(scope => sharedTextParent is not null&&target.Source.IsRongyu==1
                    ?SharedRedundantParentCompilation.ForColumn(model,target,targetPage,scope.Column).Single().Level.Target:Parent(scope.Column))
                    .DistinctBy(parent => parent.Source.Id).ToArray();
            if (scopedParent?.Global!=true&&sharedTextParent is null&&targetParents.Any(parent => !parent.Columns.Any(column => column.Source.ColumnName == "yz_project_id"))) return Gap("目标父表未声明项目归属。");
            // 共用自树已证明全局树的发布范围，普通全局父仍按自己的记录键计划校验。
            var globalRecordParent=storedInt32Parent is null&&scopedParent is {Global:true,SelfTreeBusinessParent:false};
            if(globalRecordParent)_=Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(model.Catalog,target.Source.Id,targetPage.Source.Id);
            // 来源父参数进入固定字典时，存在性校验必须使用同一实际整数业务键。
            var targetAlternateKey=storedInt32Parent?.StoredCrossInt32Key??
                (scopedParent is {Logical:true}?scopedParent.LogicalAlternateKey(model.Catalog,target.Source):null);
            var logicalParentBusinessKey=targetAlternateKey is {LogicalType:"int32" or "int64"} key
                ?targetParents.Single().Columns.Single(column=>column.Source.Id==key.Id):null;
            var same = targetParents.Length > 0 && sourceParents.SequenceEqual(targetParents.Select(parent => parent.Source.Id).Order());
            // 无记录的功能表可直接传入目标发布键，只有业务记录页需要证明两端共用祖先。
            var globalInt32Source=!functionForm&&same&&!table.IsGlobal&&target.IsGlobal&&target.Source.IsRongyu==0&&
                NonRedundantCrossParentCompilation.UsesInt32Parent(model,table,page);
            var sharedInt32CrossParent=!functionForm&&(storedInt32Parent is not null||globalSparseInt32||globalInt32Source||
                same&&!table.IsGlobal&&!target.IsGlobal&&
                (NonRedundantCrossParentCompilation.UsesInt32Parent(model,table,page)||
                    target.Source.IsRongyu==0&&NonRedundantCrossParentCompilation.UsesInt32Parent(model,target,targetPage)));
            if(sharedInt32CrossParent&&(!same||targetAlternateKey?.LogicalType!="int32"||
                !NonRedundantCrossParentCompilation.SharesInt32Parent(model,table,page,target,targetPage)))
                return Gap("原多选必须使用来源和字典共同发布的跨表 INT 父键。");
            if(!functionForm&&scopedParent is {Global:true,Logical:true}&&targetAlternateKey?.LogicalType=="string"&&sharedTextParent is null)
                return Gap("全局多选的来源与目标父范围必须使用同一个已发布文本业务键。");
            if(same&&sharedTextParent is null&&sharedSelfTreeParent is null&&
                (CrossTableReadCompilation.TextSourceParent(model,table,page) is not null||
                 sourceScopes.Any(column=>CascadeTreeReadCompilation.SourceParent(model,table,page,column) is not null)))
                return Gap("多选目标父尚未证明使用与来源相同的业务键。");
            // 功能表的 INT 父字段只绑定实际目标页发布的 INT 业务键，不能凭字段类型推断。
            var functionInt32Parent = functionForm && targetAlternateKey?.LogicalType == "int32";
            string? targetField = null;
            if (targetParents.Length > 1) return Gap("多个目标父定义未形成唯一合同。");
            if (targetParents.Length == 1 && !same)
            {
                if (functionForm)
                {
                    var functionParent = FunctionTableSelectionCompilation.FindParentField(page, source, targetParents[0].Source,
                        allowInt32: functionInt32Parent);
                    if (functionParent is null) return Gap("目标父缺少唯一可读的声明外键。");
                    targetField = functionParent.JsonName;
                }
                else
                {
                    var fields = table.Columns.Where(column => column.Source.Id != source.Source.Id &&
                        column.Source.LinkConfigTableId == targetParents[0].Source.Id && !column.IsJsonArray &&
                        (column.Type is "string?" or "long?")).Take(2).ToArray();
                    if (fields.Length != 1) return Gap("目标父缺少唯一可读的声明外键。");
                    targetField = fields[0].JsonName;
                    if (!forService && !page.Readable.Any(column => column.Source.Id == fields[0].Source.Id))
                        return Gap("来源页未开放目标父字段，前端不能猜测隐藏父值。");
                }
            }
            // 普通非冗余来源按实际页面校验父键，全局关系及冗余缓存继续按其固定范围证明。
            var usesPageRead=pageRead&&(pageOverride||targetParents.Length>0||!scoped&&targetPage.Condition is not null);
            var usesTargetPageScope=usesPageRead&&!projectOnlyOverride;
            var usesNameOverride=false;
            // 混合存储由来源页还原父键，候选目标继续比较实际物理键列。
            var logicalSourceParent=sharedTextParent is not null&&table.Source.IsRongyu==0&&target.Source.IsRongyu==1;
            var publishedPhysicalSource=false;
            IReadOnlyList<ColumnModel> compoundSourceDependencies=[];
            if(scopedParent is not null && !functionForm)
            {
                var owner=usesPageRead?scopedParent.Source(model.Catalog,table.Source,source.Source,page.Source)
                    :scopedParent.Source(model.Catalog,table.Source,source.Source);
                var actual=same?sourceScopes.SingleOrDefault(column=>column.Source.Id==owner.Column.Id):
                    table.Columns.Single(column=>column.JsonName==targetField);
                logicalSourceParent=owner.LogicalPages.Count>0;
                if(actual?.Source.Id!=owner.Column.Id||logicalSourceParent&&(!same||!NonRedundantCrossParentCompilation.Managed(model,table,page,actual)))
                    return Gap("目标页父字段须与来源记录的固定父键一致。");
                // 同一张全局父表的记录 ID 与业务键可能重合，须用实际级联层位证明值域。
                if(globalRecordParent&&targetAlternateKey?.LogicalType is null or "int32" or "int64"&&
                    !MultiGlobalParentCompilation.MatchesIntegerParentKey(model,table,page,target,owner,scopedParent,targetAlternateKey))
                    return Gap("全局多选的来源与目标父范围必须使用同一个已发布业务键。");
                publishedPhysicalSource=same&&!globalRecordParent&&!logicalSourceParent&&!table.IsGlobal&&!target.IsGlobal&&
                    (usesPageRead||owner.AdditionalColumns.Count>0);
                if(owner.AdditionalColumns.Count>0)
                {
                    if(globalRecordParent)
                        Metarill.Data.Queries.NonRedundantReads.RequireCompoundGlobalSourceParent(model.Catalog,target.Source.Id,targetPage.Source.Id,owner);
                    compoundSourceDependencies=NonRedundantCrossParentCompilation.Dependencies(model,table,page,sourceScopes);
                }
            }
            if (functionForm)
            {
                // 功能表没有来源业务行，直接沿实际发布字典页的父键协议读取候选及已选值。
                var textParent = CrossTableReadCompilation.TextSourceParent(model, target, targetPage) is not null;
                return new(new(source, target, targetPage, name, name.IsId ? null : SelectionDisplayFieldCompilation.FunctionFormNames(table, source, name), same,
                    targetField, targetParents, effective.ButtonText)
                    { GlobalParent = globalRecordParent, FunctionTextParent = textParent, FunctionInt32Parent = functionInt32Parent }, null);
            }

            ColumnModel? names = null;
            if (!name.IsId)
            {
                var auxiliary = MultiNameStorageColumns.CacheColumn(source.Source, name.Source.ColumnName);
                // 表级没有名称数组时，仅为实际显示名称的页面生成辅助字段。
                names = table.Source.IsRongyu==0
                    ? SelectionDisplayFieldCompilation.Resolve(table,source,root.NameField=="id"?name.Source.ColumnName:null)
                    : table.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(auxiliary, comparison) &&
                        column.Type == "string?" && !column.IsSystem);
                if(names is not null&&table.Source.IsRongyu==0&&(names.Source.Id==source.Source.Id||names.Type!="string?"||!GenerationModel.Enabled(names.Source.Extra,"isJoinColumn")))return Gap("非冗余名称必须为只读联接或自动派生属性。");
                if (names is null) return Gap((table.Source.IsRongyu==0?"非冗余名称联接列尚未明确声明：":"冗余名称辅助列尚未明确声明：") + auxiliary);
                if(table.Source.IsRongyu==1&&!MultiNameStorageCompilation.Supports(model,table,source,name,names))return Gap("冗余名称缓存没有绑定同一来源ID和目标标量路径。");
                if (!forService && table.Source.IsRongyu==1 && !MultiNameStorageCompilation.IsImplicit(model,names) && !page.Readable.Any(column => column.Source.Id == names.Source.Id)) return Gap("冗余名称辅助列未在来源页开放读取。");
            }
            if(table.Source.IsRongyu==0)
            {
                if(ForeignValidationRenderer.Target(model,source)?.Source.Id!=target.Source.Id)
                    return Gap("页级目标与实际存储外键不一致。");
                if(changedName&&table.IsGlobal&&!target.IsGlobal)
                    return Gap("全局来源的页级多选名称需要已发布的全局字典。");
                // 以 ID 显示时使用原 ID 数组，不要求页面另有名称列，也不登记名称覆盖。
                usesNameOverride=changedName&&!name.IsId;
                if(usesNameOverride&&!target.IsGlobal)
                {
                    var baseline=target.Columns.SingleOrDefault(column=>column.Source.ColumnName.Equals(root.NameField,comparison));
                    var targetStorage=MetadataStoragePolicy.ForTable(model.Catalog,target.Source);
                    // 联接名称继续由已编译的实际字典页证明终点，表级名称数组仍由当前关系所有。
                    bool PageLabel(ColumnModel label, PageModel? dictionary)=>PhysicalTextLabel(model,target,label)||
                        dictionary is not null && (ProjectScopedSingleRelationTarget.PublishesStoredLabel(
                            model.Catalog, target.Source, dictionary.Source, label.Source)||
                            CrossTableStorageColumns.PublishesProjectMultiCrossName(
                                model.Catalog,target.Source,dictionary.Source,label.Source.ColumnName))||
                        MultiNameStorageColumns.IsPhysicalScalarLabel(table.Source,source.Source,target.Source,label.Source,targetStorage)||
                        MultiNameStorageColumns.IsDerivedCheckboxText(target.Source,targetStorage,label.Source)||
                        MultiNameStorageColumns.IsDerivedScalarLabel(target.Source,label.Source,targetStorage);
                    var baselinePage = target.Pages.SingleOrDefault(candidate => candidate.Source.Id == root.PageId);
                    if(names is null||baseline is null||
                        !MultiNameStorageColumns.IsPrimaryKeyLabel(targetStorage,baseline.Source)&&!PageLabel(baseline,baselinePage)||
                        !PageLabel(name,targetPage))
                        return Gap("页级名称必须为同一项目内目标的物理标量或固定单值联接，沿用表级名称数组。");
                }
                if(!NonRedundantReadCompilation.Physical(model,table,source))return Gap("非冗余多选要求物理ID和标量名称。");
                if(target.IsGlobal)
                {
                    var proof=globalPageRead||changedName
                        ?GlobalMultipleRelationTarget.RequirePage(model.Catalog,table.Source,source.Source,target.Source,page.Source)
                        :GlobalMultipleRelationTarget.Require(model.Catalog,table.Source,source.Source,target.Source);
                    if(proof.Page.Id!=targetPage.Source.Id||proof.Name.Id!=name.Source.Id)
                        return Gap("全局多选页级目标和名称声明不一致。");
                    // 只换显示字段时仍冻结实际字典页的权限及候选范围。
                    usesTargetPageScope|=usesNameOverride;
                }
                if(targetField is not null&&!NonRedundantReadCompilation.Physical(model,table,table.Columns.Single(column=>column.JsonName==targetField)))return Gap("非冗余目标父必须为物理外键。");
                if(names is not null)
                {
                    if(usesPageRead||usesNameOverride)
                        Metarill.Data.Queries.NonRedundantReads.CompileProjectPage(model.Catalog,table.Source.Id,[names.Source.ColumnName],
                            [],[],[],[new(source.Source.Id,page.Source.Id,targetPage.Source.Id,usesTargetPageScope)]);
                    else
                        Metarill.Data.Queries.NonRedundantReads.Compile(model.Catalog,table.Source.Id,[names.Source.ColumnName]);
                }
            }
            if(table.Source.IsRongyu==1&&target.IsGlobal)
            {
                var proof=GlobalMultipleRelationTarget.RequireCachedName(model.Catalog,table.Source,source.Source,target.Source,
                    name.Source,rootDefinition?null:page.Source);
                if(proof.Page.Id!=targetPage.Source.Id)
                {
                    // 名称副本仍从原表级页维护，备用页另按实际发布的角色匹配校验候选及写入。
                    if(!globalExactDictionary||proof.Page.Id!=fixedPage)return Gap("全局多选缓存必须使用同一固定字典页。");
                    var selected=GlobalMultipleRelationTarget.RequireCachedSelectionPage(model.Catalog,table.Source,source.Source,target.Source,page.Source);
                    if(selected.Page.Id!=targetPage.Source.Id||selected.Name.Id!=proof.Name.Id)
                        return Gap("全局多选备用页与默认字典的发布名称不一致。");
                }
            }
            // R1派生数组不能只证明候选：同一根定义还须取得数据层缓存证明，Full报告与实际发布保持一致。
            if(table.Source.IsRongyu==1&&names is not null&&(scoped||derived||sharedSelfTreeParent is not null||storedInt32Parent is not null))Metarill.Data.Relations.DerivedCrossTableCaches.Validate(model.Catalog,[new(table.Source.Id,source.Source.Id,target.Source.Id,name.Source.Id,names.Source.Id,true)],[]);
            return new(new(source, target, targetPage, name, names, same, targetField, targetParents, effective.ButtonText)
                {
                    LogicalSourceParent=logicalSourceParent,
                    SharedTextParent=sharedTextParent,
                    SharedInt32CrossParent=sharedInt32CrossParent,
                    SharedSelfTreeParent=sharedSelfTreeParent,
                    LogicalParentBusinessKey=logicalParentBusinessKey,
                    CompoundSourceDependencies=compoundSourceDependencies,
                    PublishedPhysicalSource=publishedPhysicalSource,
                    GlobalParent=globalRecordParent,
                    UsesPageRead=usesPageRead,
                    HasProjectStoredLabel=storedProjectName,
                    UsesTargetPageScope=usesTargetPageScope,
                    UsesNameOverride=usesNameOverride,
                    ImportCondition=importCondition,
                    ExactTarget=exactTarget,
                    UsesGlobalExactRead=globalExactRead
                }, null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or NotSupportedException) { return Gap("配置或范围无法安全编译：" + error.Message); }
    }

    /// <summary>备用字典与表级字典必须发布同一名称、相同固定范围及相同联接，才能共用物理副本。</summary>
    internal static bool EquivalentCacheDictionary(GenerationModel model, TableModel target, PageModel primary, PageModel alternate,
        ColumnModel label, string? primaryCondition, string? alternateCondition, ExactDataManageModel? alternateExact)
    {
        if (primary.Source.YzAdminTypeId != alternate.Source.YzAdminTypeId ||
            !primary.Readable.Any(column => column.Source.Id == label.Source.Id) ||
            target.Source.IsRongyu == 1 && GenerationModel.Enabled(label.Source.Extra,"isJoinColumn") &&
                !ProjectScopedSingleRelationTarget.PublishesStoredLabel(model.Catalog, target.Source, primary.Source, label.Source))
            return false;

        if(ExactDataManageCompilation.Declared(primary)||ExactDataManageCompilation.Declared(alternate))
        {
            // 角色值由当次请求提供。可共用缓存的精确字典必须各自发布同一物理匹配列和项目边界。
            if(alternateExact is null||!ExactDataManageCompilation.IsDirectPhysicalSource(alternateExact)||
                ExactDataManageCompilation.Resolve(model,target,primary) is not {} primaryExact||
                !ExactDataManageCompilation.IsDirectPhysicalSource(primaryExact)||primaryExact.Column.Source.Id!=alternateExact.Column.Source.Id||
                primaryExact.ManagerField!=alternateExact.ManagerField||
                !GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,primary.Source)||
                !GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,alternate.Source))return false;
        }

        var types = target.Columns.ToDictionary(column => column.Source.ColumnName, column => column.Source.LogicalType,
            StringComparer.OrdinalIgnoreCase);
        if (!FixedConditionSqlPlan.HaveEquivalentConditions(primary.Source.WhereSql, alternate.Source.WhereSql, types, null) ||
            !FixedConditionSqlPlan.HaveEquivalentConditions(primaryCondition, alternateCondition, types, primary.Source.WhereSql))
            return false;
        if (target.Source.IsRongyu == 1) return true;

        // 实时联接的实际内层字典也须一致，避免同名字段从不同发布页回填不同结果。
        var fields = (primary.Condition?.Syntax.Fields ?? []).Append(label.Source.ColumnName).ToArray();
        var primaryTargets = NonRedundantReadCompilation.ProjectPathTargets(model,target,primary,fields,multiValuePath:true);
        var alternateTargets = NonRedundantReadCompilation.ProjectPathTargets(model,target,alternate,fields,multiValuePath:true);
        return SameDictionaryTargets(primaryTargets,alternateTargets,primary.Source.Id,alternate.Source.Id,
            columnId => ControlOverride(primary.Source.Id,columnId) == ControlOverride(alternate.Source.Id,columnId));

        string ControlOverride(string pageId,string columnId) => model.Catalog.ConfigPageColumns
            .SingleOrDefault(field => field.ConfigPageId == pageId && field.ConfigColumnId == columnId)
            ?.Extra.GetValueOrDefault("controlDetail").ToString() ?? "";
    }

    /// <summary>字典页自身的来源标记可随备用页改变，实际联接目标、条件和嵌套路径必须一致。</summary>
    private static bool SameDictionaryTargets(IReadOnlyList<NonRedundantSingleTargetScope> first,
        IReadOnlyList<NonRedundantSingleTargetScope> second, string? firstOrigin = null, string? secondOrigin = null,
        Func<string,bool>? sameOuterControl = null) =>
        first.Count == second.Count &&
        first.OrderBy(scope => scope.ColumnId,StringComparer.Ordinal).Zip(second.OrderBy(scope => scope.ColumnId,StringComparer.Ordinal))
            .All(pair => pair.First.ColumnId == pair.Second.ColumnId && pair.First.PageId == pair.Second.PageId &&
                pair.First.SourceParentId == pair.Second.SourceParentId && pair.First.ApplyPageCondition == pair.Second.ApplyPageCondition &&
                (pair.First.ControlSourcePageId == pair.Second.ControlSourcePageId ||
                 pair.First.ControlSourcePageId == firstOrigin && pair.Second.ControlSourcePageId == secondOrigin &&
                 sameOuterControl?.Invoke(pair.First.ColumnId) == true) &&
                pair.First.DisplayNameColumnId == pair.Second.DisplayNameColumnId &&
                (pair.First.SourcePageId == pair.Second.SourcePageId ||
                 pair.First.SourcePageId == firstOrigin && pair.Second.SourcePageId == secondOrigin) &&
                SameDictionaryTargets(pair.First.NestedTargets,pair.Second.NestedTargets));

    /// <summary>核对普通物理文本，类型化的显示字段另走物理标量检查。</summary>
    internal static bool PhysicalTextLabel(GenerationModel model,TableModel target,ColumnModel label)=>
        label.Type=="string?"&&!label.IsJsonArray&&label.Source.ControlKind!="FileLibrary"&&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(label.Source.ColumnName)&&
        NonRedundantReadCompilation.Physical(model,target,label);

    /// <summary>生成与数据层使用同一标量终点证明，范围仍由固定目标页证明。</summary>
    internal static bool SupportsTypedLabel(GenerationModel model,TableModel table,ColumnModel source,TableModel target,
        ColumnModel name,bool publishedGlobalCheckbox=false)
    {
        if(name.IsId||!Metarill.Core.Contracts.MultiValueLabel.IsTyped(name.Source.LogicalType))return false;
        var storage=MetadataStoragePolicy.ForTable(model.Catalog,target.Source);
        return MultiNameStorageColumns.IsPhysicalScalarLabel(table.Source,source.Source,target.Source,name.Source,storage,publishedGlobalCheckbox)||
            MultiNameStorageColumns.IsDerivedScalarLabel(target.Source,name.Source,storage)||
            GlobalPhysicalRelationValue.IsPublishedTypedCache(model.Catalog,storage,target.Source,name.Source);
    }
}
