using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

internal sealed record DatabaseCheckboxModel(ColumnModel Source,TableModel Target,ColumnModel Name,ColumnModel? Names,IReadOnlyList<(ColumnModel Column,string Source)> Scopes,RelationConditionModel? Conditions,IReadOnlyList<(ColumnModel Column,bool Descending)> Order,IReadOnlyList<TableModel> SourceParents,ColumnModel? SourceParent,bool DerivedName=false,PageModel? GlobalPage=null)
{
    // null 表示沿用原物理排序；空集合仍可以是已证明的固定联接。
    internal IReadOnlyList<NonRedundantSingleTargetScope>? CandidateOrderTargets { get; init; }
    internal PageModel? LogicalTargetPage { get; init; }
    internal bool CompoundTargetParents { get; init; }
    internal bool RealtimeLogicalParentScope { get; init; }
    internal bool GlobalRealtimeNameOverride { get; init; }
    internal bool GlobalPageOverride { get; init; }
    // 没有逻辑候选条件的显式目标页仍决定名称路径内每个关系角色。
    internal PageModel? NameTargetPage { get; init; }
    // 同范围全局自树备用页只用于请求，持久名称仍以表级发布页为准。
    internal PageModel? FixedCacheTargetPage { get; init; }
    // 普通目标页的物理条件参与原候选、保存和 Excel。
    internal PageModel? PhysicalTargetPage { get; init; }
    internal bool UsesPageRead { get; init; }
    internal bool UsesControlRead { get; init; }
    internal bool UsesNameOverride { get; init; }
    internal ColumnModel? FunctionParentField { get; init; }
    internal ColumnModel? FunctionParentBusinessKey { get; init; }
    internal bool UsesFunctionTextParent => FunctionParentBusinessKey is { Type: "string?" };
    internal bool UsesFunctionInt32Parent => FunctionParentBusinessKey is { Type: "int?" };
    internal ColumnModel? FormParentField { get; init; }
    internal bool SharedPublishedScope { get; init; }
    internal bool SharedDerivedPageScope { get; init; }
    internal bool SharedLogicalParentScope { get; init; }
    internal bool HasStoredIdentityScope { get; init; }
    internal bool HasStoredExactScope { get; init; }
    // 非冗余全局字典的物理父范围已经按实际发布字段和来源父键证明。
    internal bool HasNonRedundantGlobalPhysicalParentScope { get; init; }
    internal bool HasPublishedGlobalScalarNames { get; init; }
    /// <summary>全称和简称使用实际发布的冗余字典项目及物理父范围。</summary>
    internal bool HasStoredGlobalParentScope => LogicalTargetPage is {} page&&
        FixedPageConditionCompilation.HasStoredGlobalMultiParentScope(Target,page);
    internal bool HasStoredStaticScope { get; init; }
    /// <summary>无逻辑父级的全局非冗余字典可按持久的固定条件或身份范围计算物理名称。</summary>
    internal bool HasNonRedundantGlobalFixedScope =>
        Target.IsGlobal&&Target.Source.IsRongyu==0&&(HasStoredStaticScope||HasStoredIdentityScope);
    internal bool HasProjectStoredScope { get; init; }
    internal bool HasProjectStoredScalarLabel { get; init; }
    internal bool HasProjectJoinedScope => HasProjectStoredScope&&Target.Source.IsRongyu==0&&LogicalTargetPage is not null;
    internal bool HasJoinedLabelScope { get; init; }
    internal bool CompoundPhysicalSource { get; init; }
    internal bool ProjectFormScope { get; init; }

    /// <summary>原列表勾选的加载和冗余数组匹配共用同一候选范围证明。</summary>
    internal bool SupportsRedundantArrayFilter =>
        FormParentField is not null || SharedLogicalParentScope || HasStoredIdentityScope || HasStoredStaticScope ||
        HasProjectStoredScope || HasStoredGlobalParentScope || HasNonRedundantGlobalPhysicalParentScope || ProjectFormScope ||
        SharedTextParent is not null || SharedInt32CrossParent || UsesIndependentInt32SourceParent || SelfTreeSource;
    internal ExactDataManageModel? ExactTarget { get; init; }
    internal IReadOnlyList<(CrossTableReadModel Read,int Index)> LogicalSourcePaths { get; init; } = [];
    internal bool LogicalSourceParent => LogicalSourcePaths.Count>0;
    internal bool IndependentSourceParent { get; init; }
    /// <summary>来源由实际 INT 级联键授权，字典没有父条件。</summary>
    internal bool UsesIndependentInt32SourceParent=>IndependentSourceParent&&
        (LogicalSourcePaths.Any(path=>path.Read.Levels[path.Index].Int32Key)||IndependentStoredSourcePaths.Any(path=>path.Level.Int32Key));
    internal bool SelfTreeSource { get; init; }
    internal CascadeTreeReadModel? SharedSelfTreeParent { get; init; }
    internal IReadOnlyList<SharedRedundantParentPath> IndependentStoredSourcePaths { get; init; } = [];
    internal ColumnModel? SharedTextParent { get; init; }
    internal bool SharedInt32CrossParent { get; init; }
    internal ColumnModel? LogicalParentBusinessKey { get; init; }
    internal bool UsesPageTextParent=>LogicalSourceParent&&
        (SharedTextParent is not null||IndependentSourceParent&&SourceParent?.Type=="string?");
    internal bool UsesPageParentForExport=>LogicalSourceParent&&
        (IndependentSourceParent||SharedTextParent is not null||LogicalParentBusinessKey is not null);
    internal IReadOnlyList<ColumnModel> SourceScopeColumns { get; init; } = [];
    /// <summary>仅绑定实际来源页固定的父字段，独立表单父与功能表仍从各自的输入槽取值。</summary>
    internal bool UsesPageParentForCandidate(RelationFormBinding binding) =>
        SourceParent is not null && FormParentField is null && FunctionParentField is null &&
        SourceScopeColumns.Any(column => column.Source.Id == binding.Column.Source.Id);
    internal IReadOnlyList<ColumnModel> CompoundSourceDependencies { get; init; } = [];
    internal PageModel? GlobalParentPage { get; init; }
    internal bool GlobalParent => GlobalParentPage is not null;
    // 共享文本范围已用同一发布路径验证实际父页。
    internal bool RequiresGlobalParentLookup => GlobalParent&&SharedTextParent is null;
    internal bool IntegerLabel => Name.Type is ("int?" or "long?");
    internal bool TypedLabel => Metarill.Core.Contracts.MultiValueLabel.IsTyped(Name.Source.LogicalType);
    internal string Endpoint=>"findNameId"+GenerationModel.Pascal(Source.Source.ColumnName[..^4])+Source.Source.Id;
    internal IEnumerable<ColumnModel> Dependencies=>(Conditions?.Forms.Select(binding=>binding.Column)??[])
        .Concat(SourceScopeColumns).Concat(CompoundSourceDependencies)
        .Concat(SourceParent is null?[]:[SourceParent]).DistinctBy(column=>column.Source.Id);
}
internal sealed record DatabaseCheckboxResult(DatabaseCheckboxModel? Definition,string? Reason)
{
    /// <summary>只标记用户可从当前页面配置修复的已知输入错误。</summary>
    internal IReadOnlyList<string>? MissingSourceFilterIds { get; init; }
}

/// <summary>原通用复选按来源字段签发固定候选、写入及Excel范围，账号角色继续走专用协调器。</summary>
internal static class DatabaseCheckboxCompilation
{
    /// <summary>不能用普通复选入口绕过真实账号／角色／后台表的固定归属与写协调。
    /// </summary>
    internal static bool Generic(TableModel table,ColumnModel column)=>column.Source.ControlKind=="MultiCheckBoxDatabase"&&!Protected(table);
    private static bool Protected(TableModel table)=>PlatformRoleCheckboxBinding.IsProtectedTable(table.Source);
    /// <summary>业务记录项目必须为真实物理归属，不使用联接缓存替代；主键固定为框架精确long。</summary>
    private static bool HasIdentity(GenerationModel model,TableModel table)=>table.Columns.Any(column=>column.IsId&&column.Type=="long"&&NonRedundantReadCompilation.Physical(model,table,column)&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"))&&table.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"&&column.Type is "long?" or "string?"&&NonRedundantReadCompilation.Physical(model,table,column)&&!column.IsJsonArray&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"));
    /// <summary>所有明确目标声明必须一致；旧表名字面值仅在没有关联表／页绑定时回退使用。
    /// </summary>
    internal static TableModel Target(GenerationModel model,ColumnModel source,DatabaseCheckboxDefinition definition)
    {
        var declared=new List<TableModel>();
        void TableId(string id){if(id.Length>0)declared.Add(model.Tables.SingleOrDefault(table=>table.Source.Id==id)??throw new InvalidOperationException("数据库复选声明目标表不存在。"));}
        void TableName(string name){if(name.Length>0)declared.Add(model.Tables.SingleOrDefault(table=>table.Source.TableName==name)??throw new InvalidOperationException("数据库复选声明目标表名不存在。"));}
        void PageId(string id){if(id.Length>0)declared.Add(model.Tables.SingleOrDefault(table=>table.Pages.Any(page=>page.Source.Id==id))??throw new InvalidOperationException("数据库复选声明目标页不存在。"));}
        var (tableIds, tableNames, pageIds) = definition.TargetReferences(source.Source);
        foreach (var id in tableIds) TableId(id);
        foreach (var name in tableNames) TableName(name);
        foreach (var id in pageIds) PageId(id);
        if(declared.Select(table=>table.Source.Id).Distinct(StringComparer.Ordinal).Count()!=1)throw new InvalidOperationException("数据库复选的表／页／联接目标声明冲突。");return declared[0];
    }
    /// <summary>隐藏字段也在复制或默认值触发时校验；不因此开放公开候选或VO。
    /// </summary>
    internal static IReadOnlyList<DatabaseCheckboxModel> ForService(GenerationModel model,TableModel table,PageModel page)=>table.Source.IsFunctionTable==1?ForPage(model,table,page):table.Columns.Where(column=>Generic(table,column)).Select(column=>Resolve(model,table,page,column,forService:true).Definition).OfType<DatabaseCheckboxModel>().ToArray();
    /// <summary>候选用于原详情及筛选，名称输出仍单独按实际Readable字段决定。
    /// </summary>
    internal static IReadOnlyList<DatabaseCheckboxModel> ForPage(GenerationModel model,TableModel table,PageModel page)=>page.Readable.Concat(page.Writable).Concat(page.Searchable).DistinctBy(column=>column.Source.Id).Where(column=>Generic(table,column)).Select(column=>Resolve(model,table,page,column).Definition).OfType<DatabaseCheckboxModel>().ToArray();
    /// <summary>原详情联动从当前实体读取已开启自动回传的字段。其他配置沿用原表单参数来源。</summary>
    internal static IReadOnlyList<RelationFormBinding>? LiveDetailForm(ColumnModel source, DatabaseCheckboxModel? checkbox)
    {
        if (checkbox?.Conditions?.Forms is not { Count: > 0 } forms) return null;
        // 来源父键由子页路由传递，无需在实体回读或旧表单缓存中补一份。
        var currentFields = forms.Where(binding => !checkbox.UsesPageParentForCandidate(binding)).ToArray();
        // 控件回填的隐式值只在当前实例拥有，沿用同一次表单快照。
        if (currentFields.Any(binding => binding.FromFormOutput)) return currentFields;
        if (!GenerationModel.Enabled(source.Source.Extra, "isAutoPostBackQuery")) return null;
        return currentFields.All(binding => GenerationModel.Enabled(binding.Column.Source.Extra, "isAutoPostBack"))
            ? currentFields
            : null;
    }

    /// <summary>复选使用物理 ID 和已证明名称。原候选条件完整编译，独立于目标页的其他条件。</summary>
    /// </summary>
    internal static DatabaseCheckboxResult Resolve(GenerationModel model,TableModel table,PageModel page,ColumnModel source,
        bool forService=false,bool rootDefinition=false)
    {
        DatabaseCheckboxResult Gap(string message)=>new(null,"数据库复选尚未支持："+message);
        if(!Generic(table,source))return Gap("固定安全表必须使用其专用协调器。");
        try
        {
            if(model.Catalog.DatabaseProvider!="mysql")return Gap("当前方言尚未完成复选成员及名称用途验收。");
            var functionForm=table.Source.IsFunctionTable==1;
            if(table.Source.IsRongyu is not(0 or 1)||source.Type!="string?"||!source.Source.ColumnName.EndsWith("_ids",StringComparison.Ordinal)||
                !functionForm&&!NonRedundantReadCompilation.Physical(model,table,source))return Gap("来源须为已声明的字符串_ids。");
            if(!functionForm&&!HasIdentity(model,table))return Gap("来源缺少真实物理主键或项目归属。");
            var baseline=DatabaseCheckboxDefinition.Parse(source.Source.ControlDetail);
            var field=model.Catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==source.Source.Id);
            if(field?.Extra.GetValueOrDefault("controlKind").ToString() is{Length:>0} kind&&kind!="MultiCheckBoxDatabase")
                return Gap("页级控件覆盖改变了原复选存储协议。");
            var definition=rootDefinition?baseline:baseline.WithPageOverride(field?.Extra.GetValueOrDefault("controlDetail").ToString());
            var target=Target(model,source,definition);if(target.Source.Id!=Target(model,source,baseline).Source.Id)return Gap("页级目标覆盖未绑定同一物理关系，不能错读名称。");
            if(Protected(target)||target.Source.IsFunctionTable==1)return Gap("目标必须是有记录的业务表。");
            // 大小写变体属于同一目标字段，不能误当成需额外持久化的页级简称。
            var targetNames = target.Columns.Select(column => column.Source.ColumnName).ToArray();
            baseline = baseline.BindName(targetNames);
            definition = definition.BindName(targetNames);
            // 仅有页面和表级条件差异时按目标字段类型复核，沿用实际字典页的固定条件。
            IReadOnlyDictionary<string,string>? conditionTypes=null;
            bool SameConditions(string? first,string? second,PageModel? dictionary)=>
                first==second||FixedConditionSqlPlan.HaveEquivalentConditions(first,second,
                    conditionTypes??=target.Columns.ToDictionary(column=>column.Source.ColumnName,
                        column=>column.Source.LogicalType,StringComparer.OrdinalIgnoreCase),dictionary?.Source.WhereSql);
            PageModel? globalPage=null;
            PageModel? publishedGlobalPage=null;
            PageModel? defaultGlobalPage=null;
            var storedAccountPage=false;
            var storedProjectPage=false;
            var storedStaticPage=false;
            var publishedStaticPage=false;
            var scopedGlobalAccountPage=false;
            var scopedGlobalParentPage=false;
            var scopedGlobalExactPage=false;
            var publishedGlobalScalarNames=false;
            var storedExactPage=false;
            var globalPageOverride=false;
            var cachedGlobalPageOverride=false;
            string? globalConditions=null;
            string? baselineGlobalConditions=null;
            if(target.IsGlobal&&!functionForm)
            {
                var proof=table.Source.IsRongyu==1?GlobalMultipleRelationTarget.RequireCached(model.Catalog,table.Source,source.Source,target.Source):GlobalMultipleRelationTarget.Require(model.Catalog,table.Source,source.Source,target.Source);
                defaultGlobalPage=target.Pages.Single(page=>page.Source.Id==proof.Page.Id);
                globalPageOverride=definition.PageId.Length>0&&definition.PageId!=proof.Page.Id;
                if(globalPageOverride||table.Source.IsRongyu==0&&definition.NameField!=baseline.NameField)
                {
                    cachedGlobalPageOverride=table.Source.IsRongyu==1&&globalPageOverride;
                    if(cachedGlobalPageOverride)
                    {
                        if(table.IsGlobal||definition.NameField!=baseline.NameField)
                            return Gap("全局复选的物理名称副本必须沿用固定关系。");
                        proof=GlobalMultipleRelationTarget.RequireCachedSelectionPage(model.Catalog,table.Source,source.Source,target.Source,page.Source);
                    }
                    else proof=GlobalMultipleRelationTarget.RequirePage(model.Catalog,table.Source,source.Source,target.Source,page.Source);
                    if((definition.PageId.Length>0&&definition.PageId!=proof.Page.Id)||definition.NameField!=proof.Name.ColumnName)
                        return Gap("全局复选的目标页或名称与实际来源配置不一致。");
                }
                // 复选的搜索、回读与 Excel 必须沿已发布缓存目标页的同一固定范围。
                publishedGlobalPage=target.Pages.Single(page=>page.Source.Id==proof.Page.Id);
                globalConditions=definition.AdditionalStoredGlobalConditions(model.Catalog,target.Source,publishedGlobalPage.Source);
                baselineGlobalConditions=baseline.AdditionalStoredGlobalConditions(model.Catalog,target.Source,defaultGlobalPage.Source);
                // 物理字典的账号条件直接进入复选查询，名称副本仍沿同一发布页重算。
                storedAccountPage=proof.UsesStoredAccountPage;
                storedProjectPage=proof.UsesProjectPage;
                scopedGlobalExactPage=(table.IsGlobal||table.Source.IsRongyu==1)&&proof.UsesNonRedundantExactCheckboxPage;
                publishedGlobalScalarNames=proof.AllowsCheckboxScalarNameOverrides;
                scopedGlobalAccountPage=(table.IsGlobal||scopedGlobalExactPage||globalConditions is not null)&&proof.UsesNonRedundantAccountPage;
                scopedGlobalParentPage=proof.UsesPhysicalParentPage;
                storedExactPage=proof.UsesStoredExactCheckboxPage;
                publishedStaticPage=proof.UsesStoredStaticPage;
                storedStaticPage=(table.IsGlobal||storedExactPage||scopedGlobalExactPage||globalConditions is not null||
                    target.Source.IsRongyu==1&&publishedGlobalScalarNames)&&publishedStaticPage;
                if(globalPageOverride||target.Source.IsRongyu==1&&publishedGlobalScalarNames||storedAccountPage||storedProjectPage||storedStaticPage||scopedGlobalAccountPage||scopedGlobalParentPage||scopedGlobalExactPage||NonRedundantReadCompilation.HasGlobalRowProject(target)||FixedPageConditionCompilation.HasMultiTargetScope(model,target,publishedGlobalPage,includeProjectFixedScope:false)||
                    GlobalPhysicalRelationValue.IsPublishedTypedCache(model.Catalog,MetadataStoragePolicy.ForTable(model.Catalog,target.Source),target.Source,proof.Name)||
                    table.Source.IsRongyu==1&&publishedGlobalPage.Condition is not null)
                    globalPage=publishedGlobalPage;
            }
            var storedIdentityPage=storedAccountPage||storedProjectPage||scopedGlobalAccountPage;
            if(table.IsGlobal&&!storedIdentityPage&&!storedStaticPage&&!scopedGlobalParentPage&&!scopedGlobalExactPage)
                return Gap("全局业务来源必须绑定受支持的已发布字典页。");
            if(storedAccountPage&&table.Source.IsRongyu==1&&!functionForm&&
                !SameConditions(baseline.WhereSql,definition.WhereSql,publishedGlobalPage))
                return Gap("同一名称副本的页面必须沿用表级复选候选条件。");
            var name=target.Columns.SingleOrDefault(column=>column.Source.ColumnName==definition.NameField);
            var idLabel=name is not null&&name.IsId&&name.Type=="long"&&NonRedundantReadCompilation.Physical(model,target,name);
            // 主键页继续校验实际字典范围，展示采用原选择值，不参加名称副本的共享证明。
            var usesNameOverride=(!idLabel||functionForm)&&definition.NameField!=baseline.NameField;
            if(name is null||name.IsJsonArray||ManagerCredentialCompilation.IsCredential(target,name))
                return Gap("名称必须为已声明的非凭据且已证明的标量。");
            var derived = !NonRedundantReadCompilation.Physical(model, target, name);
            if(!target.IsGlobal&&!HasIdentity(model,target))return Gap("目标缺少真实项目归属。");
            var linkedPage=source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
            if(linkedPage.Length==0&&publishedGlobalPage is not null)linkedPage=publishedGlobalPage.Source.Id;
            var explicitPage=definition.PageId.Length>0?definition.PageId:linkedPage;
            var namePage=target.Pages.SingleOrDefault(candidate=>candidate.Source.Id==explicitPage);
            bool PublishesProjectLabel(ColumnModel label, PageModel? dictionary) => dictionary is not null &&
                ProjectScopedSingleRelationTarget.PublishesStoredLabel(model.Catalog, target.Source, dictionary.Source, label.Source);
            var publishedProjectLabel = PublishesProjectLabel(name, namePage);
            if (!derived && GenerationModel.Enabled(name.Source.Extra, "isJoinColumn"))
            {
                // 项目内字典的已存联接名称必须由实际候选页明确开放，路径仍按同一项目证明。
                var stored = target.IsGlobal
                    ? GlobalPhysicalRelationValue.IsPublishedScalar(model.Catalog,
                        MetadataStoragePolicy.ForTable(model.Catalog, target.Source), target.Source, name.Source)
                    : publishedProjectLabel;
                if (!stored) return Gap("物理联接名称必须由实际字典页发布，并有已存副本证明。");
            }
            var projectStoredScalarLabel = publishedProjectLabel && MultiValueLabel.IsTyped(name.Source.LogicalType);
            var scalarLabel = projectStoredScalarLabel || MultiSelectCompilation.SupportsTypedLabel(model, table, source, target, name,
                publishedGlobalCheckbox: publishedGlobalPage is not null);
            if (!idLabel && name.Type != "string?" && !scalarLabel)
                return Gap("名称必须为已声明的非凭据且已证明的标量。");
            if(functionForm&&explicitPage.Length>0&&namePage is null)return Gap("功能表复选的显式目标页未在实际目标表发布。");
            var exactTarget=namePage is null?null:ExactDataManageCompilation.Resolve(model,target,namePage);
            var nonRedundantGlobalPhysicalParent=scopedGlobalParentPage&&target.Source.IsRongyu==0;
            var fixedPage=baseline.PageId.Length>0?baseline.PageId:cachedGlobalPageOverride?defaultGlobalPage!.Source.Id:linkedPage;
            if(!functionForm&&table.Source.IsRongyu==1&&idLabel!=(baseline.NameField=="id")&&
                (explicitPage!=fixedPage||!SameConditions(baseline.WhereSql,definition.WhereSql,namePage)))
                return Gap("主键与名称显示页须沿用表级名称副本的固定候选范围。");
            bool UsesProjectStoredScope(PageModel candidate)=>!functionForm&&
                Metarill.Data.Queries.NonRedundantReads.IsProjectStoredCheckboxPage(model.Catalog,target.Source,candidate.Source);
            var projectStoredScope=namePage is not null&&UsesProjectStoredScope(namePage);
            // 备用页必须独立开放自动层名，同实体默认页的映射不能代替。
            var alternateProjectCross=!functionForm&&table.Source.IsRongyu==0&&target.Source.IsRongyu==0&&
                !table.IsGlobal&&!target.IsGlobal&&explicitPage.Length>0&&explicitPage!=fixedPage&&
                name.Source.ColumnName.EndsWith("_name",StringComparison.Ordinal)&&
                CrossTableStorageColumns.IsLogicalPathField(target.Source,model.Catalog.ConfigColumns,name.Source.ColumnName);
            if(alternateProjectCross&&(namePage is null||
                !CrossTableStorageColumns.PublishesPageField(model.Catalog,target.Source,namePage.Source,name.Source.ColumnName)))
                return Gap("备用字典页必须开放实际读取的级联名称。");
            if(!functionForm&&table.Source.IsRongyu==1&&!table.IsGlobal&&!target.IsGlobal&&
                explicitPage!=fixedPage&&namePage is not null)
            {
                var primary=target.Pages.SingleOrDefault(candidate=>candidate.Source.Id==fixedPage);
                var fieldName=name.Source.ColumnName;
                var storedCrossName=CrossTableStorageColumns.PublishesProjectMultiCrossName(
                    model.Catalog,target.Source,namePage.Source,fieldName)||
                    primary is not null&&CrossTableStorageColumns.PublishesProjectMultiCrossName(
                        model.Catalog,target.Source,primary.Source,fieldName);
                if(storedCrossName&&(usesNameOverride||primary is null||!SameConditions(baseline.WhereSql,definition.WhereSql,namePage)||
                    !NonRedundantReads.ShareProjectMultiCrossName(model.Catalog,target.Source,primary.Source,namePage.Source,fieldName)))
                    return Gap("备用字典的级联名称和固定范围须与默认字典一致才能共用名称副本。");
            }
            var projectJoinedScope=projectStoredScope&&ProjectScopedSingleRelationTarget.JoinedPageFields(
                model.Catalog,target.Source,namePage!.Source).Count>0;
            // 发布页的联接条件必须进入固定读计划，即使显示值本身是物理标量。
            var joinedDictionary=publishedGlobalPage??(functionForm?namePage:null);
            var joinedGlobalLabel=publishedGlobalPage is not null&&
                (scalarLabel||usesNameOverride&&publishedGlobalScalarNames&&namePage?.Source.Id==fixedPage);
            var joinedLabelPage=(functionForm||idLabel||joinedGlobalLabel)&&exactTarget is null&&
                joinedDictionary is not null&&FixedPageConditionCompilation.HasJoinedFields(joinedDictionary)?joinedDictionary:null;
            // 普通项目字典的全局父仍按实际发布页核对，目标行继续按当前项目和账号限定。
            var projectStoredGlobalParent=projectStoredScope&&namePage!.Scopes.Any(scope=>scope.Source=="parent")&&
                MultiTargetParentScope.CompileCheckboxPage(model.Catalog,target.Source,
                    FixedConditionPlan.Compile(namePage.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName)),
                    allowGlobalParent:true,allowStoredPhysicalParents:true) is {Global:true} storedGlobalBinding
                ?storedGlobalBinding:null;
            if(table.Source.IsRongyu==1&&explicitPage!=fixedPage&&(projectStoredScope||
                target.Pages.Any(candidate=>candidate.Source.Id==fixedPage&&UsesProjectStoredScope(candidate))))
                return Gap("复选物理名称副本必须沿用表级发布的候选范围。");
            var pageNames=table.Source.IsRongyu==1&&!functionForm&&namePage is not null&&namePage.Source.Id==fixedPage
                ?model.Catalog.ConfigPageColumns.Where(setting=>setting.ConfigColumnId==source.Source.Id&&
                    table.Pages.Any(candidate=>candidate.Source.Id==setting.ConfigPageId))
                    .Select(setting=>baseline.WithPageOverride(setting.Extra.GetValueOrDefault("controlDetail").ToString()).BindName(targetNames).NameField)
                    .Where(field=>field!="id")
                    .ToHashSet(StringComparer.Ordinal):[];
            var hasPageNameOverride=pageNames.Any(field=>field!=baseline.NameField);
            // 名称页负责证明派生显示字段，主键页仍需绑定各页共用的物理候选范围。
            var sharedNamesPage=!idLabel&&hasPageNameOverride;
            // 全称和自动简称共存时，写入和维护必须使用同一个已证明的常量字典页。
            if(sharedNamesPage&&publishedStaticPage&&namePage is not null&&pageNames.Append(baseline.NameField).Any(field=>
                GlobalCrossTableTarget.PublishedLogicalCrossName(model.Catalog,target.Source,namePage.Source,field) is not null))
            {
                storedStaticPage=true;
                globalPage=publishedGlobalPage;
            }
            // 普通物理父范围由实际两端页面证明，逻辑来源继续使用已有的级联路径。
            var sourceScopeColumns=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column).ToArray();
            var sourceBindings=sourceScopeColumns.Select(column=>(Column:column,
                Path:NonRedundantCrossParentCompilation.Find(model,table,page,column),
                Tree:CascadeTreeReadCompilation.SourceParent(model,table,page,column))).ToArray();
            // 实际字典页须和来源绑定同一发布树的节点键及祖先路径。
            // 非冗余来源可读取全局冗余备用字典，由实际精确页重新证明项目和树父范围。
            var sourceTree=!functionForm&&namePage is not null&&
                (explicitPage==fixedPage||cachedGlobalPageOverride||
                    table.Source.IsRongyu==0&&(target.Source.IsRongyu==0||globalPageOverride&&exactTarget is not null))&&
                (exactTarget is null||ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget))
                ?CascadeTreeReadCompilation.CommonFixedSourceParent(model,table,page,target,namePage,checkbox:true):null;
            var sharedSelfTreeParent=sourceTree is not null;
            // 原候选与当前读需要同一联接条件，即使显示名本身是物理字段。
            var selfTreeJoinedScope=sharedSelfTreeParent&&FixedPageConditionCompilation.HasJoinedFields(namePage!);
            var targetTreeFields=namePage?.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column).ToArray()??[];
            var sharedTextParent=namePage is null?null:SharedRedundantParentCompilation.CommonTextParent(model,table,page,target,namePage,
                    allowSparseTarget:true,allowCompoundSource:true,allowGlobalExactTarget:true)??
                NonRedundantCrossParentCompilation.CommonTextParent(model,table,page,target,namePage,
                    allowStoredTarget:true,allowGlobalTarget:true,allowCompoundSource:true);
            var storedInt32Parent=!functionForm&&target.Source.IsRongyu==1&&!table.IsGlobal&&namePage is not null
                ?NonRedundantCrossParentCompilation.StoredInt32Dictionary(model,target,namePage):null;
            var globalSparseInt32=!functionForm&&!table.IsGlobal&&exactTarget is not null&&namePage is not null&&
                NonRedundantCrossParentCompilation.IsGlobalSparseInt32Dictionary(model,target,namePage);
            // 两个实际发布页分别证明与来源共用的父路径，表级页继续负责缓存和传播。
            if(cachedGlobalPageOverride&&(exactTarget is null||defaultGlobalPage is null||namePage is null||
                !MultiSelectCompilation.EquivalentCacheDictionary(model,target,defaultGlobalPage,namePage,name,
                    baseline.WhereSql,definition.WhereSql,exactTarget)||
                (sharedSelfTreeParent
                    ?CascadeTreeReadCompilation.CommonFixedSourceParent(model,table,page,target,defaultGlobalPage,checkbox:true) is null
                    :storedInt32Parent is not null||globalSparseInt32
                        ?!NonRedundantCrossParentCompilation.SharesInt32Parent(model,table,page,target,defaultGlobalPage)
                        :sharedTextParent is null||SharedRedundantParentCompilation.CommonTextParent(model,table,page,target,defaultGlobalPage,
                            allowSparseTarget:true,allowCompoundSource:true,allowGlobalExactTarget:true)!=sharedTextParent)))
                return Gap("冗余复选要求备用字典发布同一名称、同一父键及相同范围。");
            var functionStoredParent = functionForm && namePage is not null
                ? Metarill.Data.Queries.NonRedundantReads.CompileFunctionStoredInt32Parent(model.Catalog, target.Source, namePage.Source)
                : null;
            var sharedInt32CrossParent=!functionForm&&
                (target.Source.IsRongyu==0||storedInt32Parent is not null)&&namePage is not null&&
                NonRedundantCrossParentCompilation.SharesInt32Parent(model,table,page,target,namePage);
            var liveGlobalStoredInt32=table.Source.IsRongyu==0&&target.IsGlobal&&storedInt32Parent is not null;
            if((globalSparseInt32||!functionForm&&!table.IsGlobal&&target.IsGlobal&&target.Source.IsRongyu==0&&
                namePage?.Scopes.Any(scope=>scope.Source=="parent")==true&&
                NonRedundantCrossParentCompilation.UsesInt32Parent(model,table,page))&&!sharedInt32CrossParent)
                return Gap("原复选必须使用来源和字典共同发布的跨表 INT 父键。");
            if(storedInt32Parent is not null&&(!sharedInt32CrossParent||
                explicitPage!=fixedPage&&!cachedGlobalPageOverride&&!liveGlobalStoredInt32||derived||
                FixedPageConditionCompilation.HasLogicalFields(namePage!)||
                exactTarget is not null&&!ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget)))
                return Gap("冗余复选字典必须与来源共用实际发布的 INT 父键和物理候选范围。");
            // 文本父键沿已证明祖先比较，非冗余字典的名称联接沿同一发布页独立验证。
            var liveTextDictionary=sharedTextParent is not null&&!functionForm&&!table.IsGlobal&&table.Source.IsRongyu==0&&
                (!target.IsGlobal&&target.Source.IsRongyu==0||exactTarget is not null&&
                    GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,namePage!.Source));
            if(sharedTextParent is not null&&(name.Type!="string?"&&!scalarLabel||
                explicitPage!=fixedPage&&!cachedGlobalPageOverride&&!liveTextDictionary||
                target.Source.IsRongyu!=0&&(derived||FixedPageConditionCompilation.HasLogicalFields(namePage!)||
                    exactTarget is not null&&!ExactDataManageCompilation.IsDirectPhysicalSource(exactTarget))))
                return Gap("共用文本父键的复选需要表级发布的标量名称和已证明的页面条件。");
            var ordinaryCompoundParent=!sharedInt32CrossParent&&!sharedSelfTreeParent&&!functionForm&&!table.IsGlobal&&exactTarget is null&&namePage is {} actualTarget&&
                (sourceScopeColumns.Length>1||actualTarget.Scopes.Count(scope=>scope.Source=="parent")>1)&&
                !sourceScopeColumns.Any(column=>NonRedundantCrossParentCompilation.Managed(model,table,page,column))
                ?projectStoredGlobalParent??MultiTargetParentScope.CompileProjectCheckboxPhysicalPage(model.Catalog,target.Source,actualTarget.Source)
                :null;
            // 保存使用实际发布页。含账号条件时，维护从每条来源记录读取归属。
            var sharedFixedR0Page=sharedNamesPage&&target.Source.IsRongyu==0&&exactTarget is null&&
                !FixedPageConditionCompilation.HasLogicalFields(namePage!);
            var sharedScalarPage=sharedFixedR0Page&&namePage!.Scopes.All(scope=>scope.Source=="project");
            var sharedStoredAccountScope=sharedNamesPage&&storedIdentityPage;
            var sharedPublishedScope=sharedStoredAccountScope||projectStoredScope&&table.Source.IsRongyu==1||
                sharedScalarPage&&FixedPageConditionCompilation.HasAccountVariables(namePage!);
            var literalConditions=sharedFixedR0Page&&(namePage!.Condition is null||namePage.Condition.Syntax.Variables.Count==0);
            var sharedLiteralScope=sharedScalarPage&&literalConditions;
            // 普通物理目标父沿用原路由及独立表单的持久外键证明。
            var sharedPhysicalParentScope=literalConditions&&!target.IsGlobal&&
                (ordinaryCompoundParent is not null||namePage!.Scopes.Count(scope=>scope.Source=="parent")==1&&namePage.Scopes.Any(scope=>
                    scope.Source=="parent"&&NonRedundantReadCompilation.Physical(model,target,scope.Column)&&
                    !NonRedundantCrossParentCompilation.Managed(model,target,namePage,scope.Column)));
            var sharedGlobalPublishedScope=sharedNamesPage&&publishedGlobalScalarNames&&exactTarget is null;
            if(sharedPublishedScope&&!sharedStoredAccountScope&&!projectStoredScope)
                _=Metarill.Data.Queries.AccountScopedCrossCache.Compile(model.Catalog,table.Source,target.Source,namePage!.Source);
            // 任一副本来自联接时，各页的写入口都必须使用可以一次投影全部名称的计划。
            var sharedDerivedPageScope=(!sharedStoredAccountScope&&sharedPublishedScope||sharedLiteralScope||
                sharedPhysicalParentScope||sharedGlobalPublishedScope)&&
                target.Columns.Any(label=>
                (label.Source.ColumnName==baseline.NameField||pageNames.Contains(label.Source.ColumnName))&&
                !NonRedundantReadCompilation.Physical(model,target,label));
            // 多个目标父层位仍由同一发布页证明，所有名称共用同一个来源父键。
            var sharedLogicalParentScope=sharedNamesPage&&target.Source.IsRongyu==0&&exactTarget is null&&
                namePage!.Scopes.Any(scope=>scope.Source=="parent"&&NonRedundantCrossParentCompilation.Managed(model,target,namePage,scope.Column));
            if(usesNameOverride)
            {
                // 非冗余精确复选沿实际发布页投影。标量显示必须沿用同一固定范围。
                var globalExactName=target.IsGlobal&&(target.Source.IsRongyu==0||storedExactPage)&&exactTarget is not null;
                // 项目内实时名称跟随本页实际发布的固定字典，备用页可使用自己开放的联接标量。
                var projectFixedRealtimeName=table.Source.IsRongyu==0&&target.Source.IsRongyu==0&&!table.IsGlobal&&!target.IsGlobal&&
                    (projectStoredScope||alternateProjectCross&&CrossTableStorageColumns.PublishesProjectMultiCrossName(
                        model.Catalog,target.Source,namePage!.Source,name.Source.ColumnName))&&(exactTarget is null||sharedSelfTreeParent);
                var realtimeFixedName=table.Source.IsRongyu==0&&
                    (target.Source.IsRongyu==0||publishedGlobalScalarNames||storedIdentityPage||storedStaticPage||scopedGlobalParentPage)&&
                    (exactTarget is null||globalExactName||projectFixedRealtimeName||scopedGlobalParentPage&&target.Source.IsRongyu==1)&&
                    namePage is not null&&(namePage.Source.Id==fixedPage||globalPageOverride||projectFixedRealtimeName);
                // 全称和简称共用实际字典页，已证明的联接标签也可以写入物理副本。
                var publishedCacheName=table.Source.IsRongyu==1&&target.IsGlobal&&target.Source.IsRongyu==0&&
                    (sharedGlobalPublishedScope||globalConditions is not null&&(storedStaticPage||storedIdentityPage))&&
                    namePage?.Source.Id==fixedPage;
                var storage=MetadataStoragePolicy.ForTable(model.Catalog,target.Source);
                bool PublishedLabel(ColumnModel label,PageModel? labelPage)=>target.IsGlobal&&
                    (realtimeFixedName||publishedCacheName||scopedGlobalExactPage&&table.Source.IsRongyu==1)&&target.Source.IsRongyu==0
                    ?GlobalMultipleRelationTarget.IsPublishedCheckboxLabel(model.Catalog,target.Source,label.Source,labelPage?.Source,
                        allowTyped:publishedGlobalScalarNames&&namePage?.Source.Id==fixedPage)
                    :MultiSelectCompilation.PhysicalTextLabel(model,target,label)||
                        labelPage?.Source.Id==fixedPage&&PublishesProjectLabel(label,labelPage)||
                        publishedGlobalScalarNames&&labelPage?.Source.Id==fixedPage&&
                        GlobalMultipleRelationTarget.IsPublishedStoredCheckboxScalar(model.Catalog,target.Source,label.Source,labelPage.Source)||
                        (sharedLogicalParentScope||sharedDerivedPageScope||realtimeFixedName)&&
                        (MultiNameStorageColumns.IsDerivedCheckboxText(target.Source,storage,label.Source)||
                            target.Source.IsRongyu==0&&!target.IsGlobal&&label.Type=="string?"&&labelPage is not null&&
                            label.Source.ColumnName.EndsWith("_name",StringComparison.Ordinal)&&
                            CrossTableStorageColumns.PublishesPageField(model.Catalog,target.Source,labelPage.Source,label.Source.ColumnName))||
                        (projectFixedRealtimeName||
                            (projectJoinedScope||projectStoredScope&&target.Source.IsRongyu==1)&&labelPage?.Source.Id==fixedPage)&&
                        labelPage?.Readable.Contains(label)==true&&
                        MultiSelectCompilation.SupportsTypedLabel(model,table,source,target,label);
                var baseName=target.Columns.SingleOrDefault(column=>column.Source.ColumnName==baseline.NameField);
                var baseNamePage=defaultGlobalPage??(projectFixedRealtimeName?
                    target.Pages.SingleOrDefault(candidate=>candidate.Source.Id==fixedPage):namePage);
                // 表级全称和页级简称允许各自使用已发布的不同固定联接。
                if(functionForm||target.IsGlobal&&table.Source.IsRongyu!=1&&!realtimeFixedName&&!publishedCacheName||
                    baseName is null||!MultiNameStorageColumns.IsPrimaryKeyLabel(storage,baseName.Source)&&!PublishedLabel(baseName,baseNamePage)||
                    !PublishedLabel(name,namePage)||namePage is not null&&!namePage.Readable.Any(column=>column.Source.Id==name.Source.Id))
                    return Gap("页级名称须沿用同一固定关系，实际目标页必须开放并证明显示字段。");
            }
            // 功能表没有持久化来源值。纯物理条件直接使用已绑定的账号和当前表单父键。
            var compoundTargetParents=!functionForm&&target.Source.IsRongyu==0&&
                namePage?.Scopes.Count(scope=>scope.Source=="parent")>1;
            // 固定联接条件和名称由同一候选计划计算，纯物理字典沿原物理页绑定账号。
            var logicalPage=sharedSelfTreeParent||storedInt32Parent is not null||functionStoredParent is not null?null:joinedLabelPage??(projectJoinedScope||
                (sharedTextParent is null||target.Source.IsRongyu==0)&&ordinaryCompoundParent is null&&!sharedPublishedScope&&!storedIdentityPage&&namePage is not null&&
                !(projectStoredScope&&target.Source.IsRongyu==0)&&
                (compoundTargetParents||FixedPageConditionCompilation.HasMultiTargetScope(model,target,namePage,includeProjectFixedScope:false))&&
                (!functionForm||FixedPageConditionCompilation.HasLogicalFields(namePage)||namePage.Scopes.Any(scope=>scope.Source=="parent"&&
                    (!NonRedundantReadCompilation.Physical(model,target,scope.Column)||
                     CrossTableStorageColumns.IsLogicalPathField(target.Source,model.Catalog.ConfigColumns,scope.Column.Source.ColumnName)||
                     target.IsGlobal&&model.Tables.Any(parent=>parent.IsGlobal&&parent.Source.Id==scope.Column.Source.LinkConfigTableId))))?namePage:null);
            // 同一候选即使由表级继承，也必须用当前普通非冗余来源页的父键重新证明。
            var pageRead=globalPageOverride||liveGlobalStoredInt32||globalSparseInt32&&table.Source.IsRongyu==0||
                namePage is not null&&table.Source.IsRongyu==0&&target.Source.IsRongyu==0&&!target.IsGlobal&&
                (explicitPage!=fixedPage||projectJoinedScope||logicalPage?.Scopes.Any(scope=>scope.Source=="parent")==true);
            if(explicitPage!=fixedPage&&!pageRead&&(logicalPage is not null||target.Pages.Any(candidate=>candidate.Source.Id==fixedPage&&FixedPageConditionCompilation.HasMultiTargetScope(model,target,candidate,includeProjectFixedScope:false))))
                return Gap("复选不能用页覆盖替换表级固定范围。");
            var whereSql=definition.WhereSql;
            if(table.Source.IsRongyu==1&&!SameConditions(globalConditions,baselineGlobalConditions,publishedGlobalPage))
                return Gap("同一全局名称副本的页面必须沿用表级复选附加条件。");
            if(globalConditions is not null)
                whereSql=globalConditions;
            else if((storedProjectPage||storedStaticPage||storedExactPage||scopedGlobalAccountPage||
                scopedGlobalParentPage)&&table.Source.IsRongyu==1)
            {
                var fields=target.Columns.Select(column=>column.Source.ColumnName).ToArray();
                var publishedCondition=FixedConditionPlan.Compile(publishedGlobalPage!.Source.WhereSql,fields);
                if(!definition.IsCoveredByStaticPage(publishedCondition,fields)&&
                    !SameConditions(definition.WhereSql,null,publishedGlobalPage))
                    return Gap("全局复选的冗余名称要求控件和页面覆盖条件由实际发布字典页覆盖。");
                // 发布字典页已经应用这些条件，物理副本和候选共用一份过滤。
                whereSql="";
            }
            var projectForm=table.Source.IsRongyu==1&&!functionForm&&!table.IsGlobal&&exactTarget is null&&
                namePage is {} formPage&&explicitPage==fixedPage&&logicalPage is null
                ?baseline.AdditionalPhysicalFormConditions(model.Catalog,target.Source,formPage.Source):null;
            if(projectForm is not null)
            {
                if(!SameConditions(projectForm,definition.AdditionalPhysicalFormConditions(model.Catalog,target.Source,namePage!.Source),namePage))
                    return Gap("同一名称副本的页面必须沿用表级复选候选条件。");
                whereSql=projectForm;
            }
            if(projectJoinedScope||projectStoredScope&&table.Source.IsRongyu==1||
                functionForm&&logicalPage is not null&&FixedPageConditionCompilation.HasJoinedFields(logicalPage))
            {
                // 已发布的重复条件由字典执行；持久名称副本还须核对与表级条件等价。
                var targetFields=target.Columns.Select(column=>column.Source.ColumnName);
                var publishedWhere=(logicalPage??namePage!).Source.WhereSql;
                whereSql=definition.AdditionalProjectConditions(publishedWhere,targetFields);
                if(!functionForm&&table.Source.IsRongyu==1&&
                    !SameConditions(whereSql,baseline.AdditionalProjectConditions(publishedWhere,targetFields),logicalPage??namePage))
                    return Gap("同一名称副本的页面必须沿用表级复选候选条件。");
            }
            var (scopes,conditions)=RelationConditionsCompilation.Compile(model,table,page,target,whereSql);
            if(sharedTextParent is not null&&scopes.Any(scope=>scope.Source=="parent"&&scope.Column!=sharedTextParent&&
                !(table.Source.IsRongyu==0&&target.Source.IsRongyu==1&&namePage!.Scopes.Contains(scope))))
                return Gap("复选的控件父范围必须与发布的文本父字段一致。");
            // 发布字典的账号范围不能替代原列表向复选候选传递的同行表单值。
            if ((projectStoredScope || projectForm is not null || globalConditions is not null) &&
                page.Searchable.Contains(source) && conditions is { } controlCondition)
            {
                var missingFilters = controlCondition.Forms.Select(binding => binding.Column)
                    .Where(column => !sourceScopeColumns.Contains(column) && !ControlRenderer.HasScalarSourceFilter(model, page, column))
                    .DistinctBy(column => column.Source.Id).ToArray();
                if (missingFilters.Length > 0)
                    return Gap($"启用复选列表筛选时须开启表单依赖字段的标量筛选：{string.Join("、", missingFilters.Select(column => column.Source.ColumnName))}。")
                        with { MissingSourceFilterIds = missingFilters.Select(column => column.Source.Id).ToArray() };
            }
            var realtimeRead=table.Source.IsRongyu==0&&!functionForm;
            var globalRealtimeNameOverride=realtimeRead&&target.IsGlobal&&target.Source.IsRongyu==0&&usesNameOverride;
            var controlRead=realtimeRead&&(conditions is not null||
                scopes.Any(scope=>scope.Source=="parent"||target.IsGlobal&&scope.Source=="project"));
            // 固定页的项目条件进入候选、写和 Excel，实时名称已从实际发布页读取该条件。
            if(storedIdentityPage||target.IsGlobal&&(sharedSelfTreeParent||storedInt32Parent is not null||
                target.Source.IsRongyu==1&&sharedTextParent is not null))
                scopes=scopes.Concat(publishedGlobalPage!.Scopes)
                    .DistinctBy(scope=>(scope.Column.Source.Id,scope.Source)).ToArray();
            // 旧复选允许只绑定表。具有物理行项目归属的全局目录仍按真实身份限定。
            if (functionForm && NonRedundantReadCompilation.HasGlobalRowProject(target))
            {
                if(!HasIdentity(model,target))return Gap("全局目标缺少物理行项目归属。");
                var rowProject=target.Columns.Single(column=>column.Source.ColumnName=="yz_project_id");
                scopes=scopes.Append((Column:rowProject,Source:"project")).DistinctBy(scope=>(scope.Column.Source.Id,scope.Source)).ToArray();
            }
            PageModel? physicalPage=null;
            var scopeAlreadyBound=logicalPage is not null||globalPage is not null&&
                (!derived||NonRedundantReadCompilation.HasGlobalRowProject(target));
            // 名称页和简称页共用声明的常量、物理父键或已证明的账号条件。
            var sharedFixedPage=sharedPublishedScope||hasPageNameOverride&&!target.IsGlobal&&namePage is not null&&
                (namePage.Condition is {Syntax.Variables.Count:0}||namePage.Condition is null&&namePage.Scopes.Any(scope=>scope.Source=="parent"))&&
                !FixedPageConditionCompilation.HasLogicalFields(namePage)&&namePage.Scopes.Count(scope=>scope.Source=="parent")<=1;
            // 普通全局派生名称没有行项目列时，固定发布条件由复选查询显式合并。
            if((sharedSelfTreeParent||sharedInt32CrossParent||sharedTextParent is not null||realtimeRead||functionForm||globalPage is not null||exactTarget is not null||sharedFixedPage||projectStoredScope||ordinaryCompoundParent is not null||projectForm is not null)&&!scopeAlreadyBound&&namePage is not null&&
                (functionForm||projectForm is not null||namePage.Condition is not null||namePage.Scopes.Any(scope=>scope.Source=="parent")))
            {
                physicalPage=namePage;
                scopes=scopes.Concat(physicalPage.Scopes.Where(scope=>scope.Source=="parent"||target.IsGlobal))
                    .DistinctBy(scope=>(scope.Column.Source.Id,scope.Source)).ToArray();
            }
            if((functionForm||sharedTextParent is not null||sharedInt32CrossParent)&&logicalPage is not null)
                scopes=scopes.Concat(logicalPage.Scopes.Where(scope=>scope.Source=="parent"))
                    .DistinctBy(scope=>(scope.Column.Source.Id,scope.Source)).ToArray();
            bool PublishedLogicalParent(ColumnModel column)=>(functionForm||column==sharedTextParent||sharedInt32CrossParent)&&logicalPage is not null&&
                NonRedundantCrossParentCompilation.Managed(model,target,logicalPage,column);
            if(scopes.Any(scope=>scope.Column.Type is not("long?" or "int?" or "string?")||!NonRedundantReadCompilation.Physical(model,target,scope.Column)&&!PublishedLogicalParent(scope.Column)||scope.Column.IsJsonArray||ManagerCredentialCompilation.IsCredential(target,scope.Column)))return Gap("身份／父范围必须绑定真实物理ID标量或已发布的逻辑父级。");
            TableModel Parent(ColumnModel column)=>model.Tables.SingleOrDefault(parent=>column.Source.LinkConfigTableId.Length>0?parent.Source.Id==column.Source.LinkConfigTableId:parent.Source.TableName+"_id"==column.Source.ColumnName)??throw new InvalidOperationException("复选父范围缺少明确真实父表。");
            var physicalParents=scopes.Where(scope=>scope.Source=="parent").ToArray();
            var pageHasParent=logicalPage?.Scopes.Any(scope=>scope.Source=="parent")==true;
            if(sharedInt32CrossParent&&(storedInt32Parent is null
                ?!pageHasParent||physicalParents.Any(scope=>!PublishedLogicalParent(scope.Column)||!logicalPage!.Scopes.Contains(scope))
                :physicalPage is null&&!target.IsGlobal||physicalParents.Length==0||
                    physicalParents.Any(scope=>!storedInt32Parent.HasTarget(scope.Column.Source.Id)||
                    !namePage!.Scopes.Contains(scope))))
                return Gap("复选目标必须沿用字典页共同发布的跨表 INT 父范围。");
            var independentDictionary=physicalParents.Length==0&&!pageHasParent&&
                namePage?.Scopes.Any(scope=>scope.Source=="parent")!=true;
            // 独立字典不使用来源父参数。来源每个冗余级联父仍须走其实际发布层位。
            var storedPaths=new Dictionary<string,SharedRedundantParentPath>(StringComparer.Ordinal);
            if((independentDictionary||sharedInt32CrossParent)&&table.Source.IsRongyu==1)
                foreach(var column in sourceScopeColumns)
                    if(SharedRedundantParentCompilation.ForColumn(model,table,page,column).SingleOrDefault() is {} path)
                        storedPaths.Add(column.Source.Id,path);
            CrossTableLevelModel? CrossLevel(ColumnModel column,(CrossTableReadModel Read,int Index)? path)=>
                path is {} current?current.Read.Levels[current.Index]:storedPaths.GetValueOrDefault(column.Source.Id)?.Level;
            // INT 只用于已经发布的来源级联槽。独立字典不把这个键当作自身父范围。
            var textSource=CrossTableReadCompilation.TextSourceParent(model,table,page);
            if(sourceBindings.Any(binding=>
            {
                var publishedInt32=(sharedInt32CrossParent||independentDictionary)&&
                    CrossLevel(binding.Column,binding.Path)?.Int32Key==true;
                return (binding.Column!=textSource&&!NonRedundantReadCompilation.Physical(model,table,binding.Column)&&
                    !publishedInt32&&!(sharedTextParent is not null&&NonRedundantCrossParentCompilation.IsText(model,table,page,binding.Column)))||
                    binding.Column.IsJsonArray||binding.Column.Type is not("long?" or "string?")&&
                    !(binding.Column.Type=="int?"&&(binding.Tree is not null||publishedInt32));
            }))
                return Gap("来源父必须为固定标量ID。");
            var independentSelfTreeSource=independentDictionary&&sourceBindings.Any(binding=>binding.Tree is not null);
            if(sharedSelfTreeParent&&physicalParents.Any(scope=>!targetTreeFields.Contains(scope.Column)))
                return Gap("复选控件的自树父字段必须与字典发布范围一致。");
            // 目标有自身父条件时，两端仍需先证明使用同一个实际业务键。
            if(!independentDictionary&&!sharedSelfTreeParent&&sourceBindings.Any(binding=>binding.Tree is not null))
                return Gap("复选目标父尚未证明使用与来源自树相同的业务键。");
            // 一个父参数只能对应同一个已发布键；独立字典不会用该参数过滤自身。
            if(independentDictionary&&sourceBindings.Select(binding=>binding.Tree is {} tree
                    ?tree.Key.IsId?null:tree.Key.Source.Id
                    :CrossLevel(binding.Column,binding.Path)?.AlternateKey?.Source.Id)
                .Distinct(StringComparer.Ordinal).Skip(1).Any())
                return Gap("独立复选字典的多个来源父范围须使用同一个已发布父键。");
            var parents=sourceBindings.Select(binding=>binding.Tree?.Target??CrossLevel(binding.Column,binding.Path)?.Target??Parent(binding.Column))
                .DistinctBy(parent=>parent.Source.Id).ToArray();
            if(parents.Length>1)return Gap("多个来源范围必须绑定同一真实父表。");
            // 目标只有一个 parentId；用可还原的逻辑键作为来源代表，其他同父范围仍逐条验证。
            var logicalBindings=sourceBindings.Where(binding=>binding.Path is not null).ToArray();
            var logicalSource=logicalBindings.Length>0;
            var sourceParent=logicalBindings.FirstOrDefault().Column??(projectStoredScope||sharedSelfTreeParent
                ?sourceScopeColumns.MinBy(column=>column.Source.Id,StringComparer.Ordinal):sourceScopeColumns.FirstOrDefault());
            var ordinaryCompoundSource=ordinaryCompoundParent is not null&&sourceScopeColumns.Length>1;
            if(ordinaryCompoundSource)
            {
                var binding=ordinaryCompoundParent!;
                var owner=binding.CheckboxSource(model.Catalog,table.Source,source.Source,page.Source,allowProjectPhysicalColumns:true);
                if(owner.LogicalPages.Count>0||physicalParents.Any(scope=>!binding.HasTarget(scope.Column.Source.Id))||
                    !owner.AdditionalColumns.Select(column=>column.Id).Append(owner.Column.Id).ToHashSet(StringComparer.Ordinal)
                        .SetEquals(sourceScopeColumns.Select(column=>column.Source.Id)))
                    return Gap("复选来源页必须证明完整的同父物理字段。");
                if(binding.Global)
                    Metarill.Data.Queries.NonRedundantReads.RequireCompoundGlobalSourceParent(model.Catalog,target.Source.Id,namePage!.Source.Id,owner);
                sourceParent=sourceScopeColumns.Single(column=>column.Source.Id==owner.Column.Id);
            }
            var independentSourceParent=independentSelfTreeSource||independentDictionary&&(logicalSource||textSource is not null||storedPaths.Count>0);
            if(textSource is not null&&!independentSourceParent&&!sharedSelfTreeParent&&sharedTextParent is null)
                return Gap("复选目标父尚未证明使用与来源相同的文本业务键。");
            if(logicalSource&&!independentSourceParent&&physicalParents.Length==0&&!pageHasParent)
                return Gap("来源逻辑父键须对应明确的控件或目标页父范围。");
            PageModel? globalParentPage=null;
            if(projectStoredGlobalParent is not null&&!sharedSelfTreeParent)
            {
                // 共用文本业务键已沿实际级联证明，普通全局物理父才需要按记录主键编译。
                if(sharedTextParent is null)
                    _=Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(model.Catalog,target.Source.Id,namePage!.Source.Id);
                globalParentPage=namePage;
            }
            var compoundPublishedSource=storedInt32Parent is not null&&logicalBindings.Length>1;
            ColumnModel? functionParentBusinessKey = null;
            var logicalParentBusinessKey=storedInt32Parent?.StoredCrossInt32Key is {} storedKey
                ?parents.Single().Columns.Single(column=>column.Source.Id==storedKey.Id):null;
            if(functionForm&&physicalParents.Length>0)
            {
                var targetParent=physicalParents[0].Column;
                // 功能表只提供一个父值。多列须由同一实际发布页证明属于同一父记录。
                var targetBinding = functionStoredParent;
                if (targetBinding is not null && physicalParents.Any(scope => !targetBinding.HasTarget(scope.Column.Source.Id)))
                    return Gap("功能表复选的父字段必须使用字典页发布的同一个 INT 业务键。");
                if(targetBinding is null&&namePage is {} parentPage&&physicalParents.All(scope=>parentPage.Scopes.Any(published=>
                    published.Source=="parent"&&published.Column.Source.Id==scope.Column.Source.Id)))
                {
                    targetBinding=GlobalCrossTableTarget.DeclaresExactPage(target.Source,parentPage.Source)
                        ?GlobalCrossTableTarget.ExactPageParent(model.Catalog,target.Source,parentPage.Source)
                        :GlobalCrossTableTarget.StoredMultiParent(model.Catalog,target.Source,parentPage.Source,checkbox:true);
                    if(targetBinding is null&&physicalParents.Length>1&&!target.IsGlobal&&
                        Metarill.Data.Queries.NonRedundantReads.IsProjectExactCheckboxGlobalParent(model.Catalog,target.Source,parentPage.Source))
                        targetBinding=MultiGlobalParentCompilation.CheckboxPageParent(model,target,parentPage);
                    if(targetBinding is null&&physicalParents.Length==1)
                        targetBinding=MultiTargetParentScope.Compile(model.Catalog,target.Source,
                            FixedConditionPlan.Compile(parentPage.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName)));
                }
                if(physicalParents.Length>1&&(targetBinding is not {Logical:false}||
                    physicalParents.Any(scope=>!targetBinding.HasTarget(scope.Column.Source.Id))))
                    return Gap("功能表复选的多个目标父字段须绑定同一实际发布父页。");
                var parent=targetBinding is null?Parent(targetParent):model.Tables.Single(item=>item.Source.Id==targetBinding.Parent.Id);
                if(parent.Source.IsFunctionTable!=0||parent.Source.IsView!=0||Protected(parent))
                    return Gap("复选目标父必须是真实业务实体。");
                // 先证明字典页的逻辑父键。仅真正发布了 INT 业务键的字典可绑定 INT 表单字段。
                if (targetBinding?.StoredCrossInt32Key is { } functionStoredKey)
                    functionParentBusinessKey = parent.Columns.Single(column => column.Source.Id == functionStoredKey.Id);
                else if (logicalPage is { } parentScope &&
                    NonRedundantCrossParentCompilation.Managed(model, target, parentScope, targetParent))
                {
                    var path = NonRedundantCrossParentCompilation.Find(model, target, parentScope, targetParent)!.Value;
                    var level = path.Read.Levels[path.Index];
                    if (level.Target.Source.Id != parent.Source.Id)
                        return Gap("功能表复选未证明目标父层对应的业务键。");
                    functionParentBusinessKey = level.AlternateKey;
                }
                sourceParent = FunctionTableSelectionCompilation.FindParentField(page, source, parent.Source,
                    allowInt32: functionParentBusinessKey?.Type == "int?");
                if (sourceParent is null) return Gap("功能表页面须开启唯一的目标父表单字段。");
                parents=[parent];
                if(parent.IsGlobal&&targetBinding?.StoredCrossInt32Key is null)
                {
                    if(targetBinding is not {Global:true}||namePage is null)return Gap("全局目标父需要显式发布的复选目标页。");
                    _=Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(model.Catalog,target.Source.Id,namePage.Source.Id);
                    globalParentPage=namePage;
                }
            }
            ColumnModel? formParent=null;
            void BindFormParent(MultiTargetParentScope binding,MultiSourceParent owner)
            {
                var field=table.Columns.Single(column=>column.Source.Id==owner.Column.Id);
                if(page.Searchable.Contains(source)&&!ControlRenderer.HasScalarSourceFilter(model,page,field))
                    throw new InvalidOperationException("启用复选列表筛选时须开启表单父字段的标量筛选。");
                formParent=sourceParent=field;
                parents=[model.Tables.Single(candidate=>candidate.Source.Id==binding.Parent.Id)];
            }

            // 无页面父路由时，固定目标页的实际父字段绑定来源详情中唯一的真实表单外键。
            var ordinaryFormParent=ordinaryCompoundParent??(sourceScopeColumns.Length==0&&realtimeRead&&!table.IsGlobal&&
                exactTarget is null&&physicalPage is {} published&&physicalParents.Length==1
                ?MultiTargetParentScope.CompileProjectCheckboxPhysicalPage(model.Catalog,target.Source,published.Source)
                :null);
            if(sourceScopeColumns.Length==0&&(sharedFixedPage&&physicalParents.Length==1||
                projectStoredScope&&physicalParents.Length>0||ordinaryFormParent is not null))
            {
                var binding=ordinaryFormParent;
                if(binding is null)
                {
                    var syntax=FixedConditionPlan.Compile(namePage!.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName));
                    binding=projectStoredScope
                        ?MultiTargetParentScope.CompileCheckboxPage(model.Catalog,target.Source,syntax,allowGlobalParent:true,allowStoredPhysicalParents:true)
                        :MultiTargetParentScope.CompileCheckboxParent(model.Catalog,target.Source,syntax);
                }
                if(binding is null||binding.Global&&projectStoredGlobalParent is null||binding.Logical||physicalParents.Any(scope=>!binding.HasTarget(scope.Column.Source.Id))||
                    Protected(model.Tables.Single(candidate=>candidate.Source.Id==binding.Parent.Id)))
                    return Gap("表单父范围须绑定实际普通目标父键。");
                BindFormParent(binding,binding.CheckboxSource(model.Catalog,table.Source,source.Source,page.Source,allowFormParent:true));
            }
            if(!functionForm&&pageHasParent&&logicalPage is {} scopedPage)
            {
                var syntax=FixedConditionPlan.Compile(scopedPage.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName));
                var storedGlobalParent=GlobalCrossTableTarget.StoredMultiParent(model.Catalog,target.Source,scopedPage.Source,
                    checkbox:true,allowExact:exactTarget is not null);
                var binding=(storedGlobalParent??(target.IsGlobal
                    ?MultiTargetParentScope.CompileGlobalPage(model.Catalog,target.Source,syntax,checkbox:true)
                    :MultiTargetParentScope.CompileCheckboxPage(model.Catalog,target.Source,syntax,allowGlobalParent:true,
                        allowStoredPhysicalParents:projectJoinedScope)))!;
                // 保留实际来源页的父参数。无父路由的物理字典从已开放的表单外键取得父值。
                var usesFormParent=sharedLogicalParentScope||storedGlobalParent is not null||nonRedundantGlobalPhysicalParent||projectJoinedScope;
                var owner=projectJoinedScope?binding.CheckboxSource(model.Catalog,table.Source,source.Source,page.Source,
                    allowFormParent:true,allowProjectPhysicalColumns:true):
                    globalPageOverride?binding.CheckboxSource(model.Catalog,table.Source,source.Source,page.Source,
                    allowFormParent:nonRedundantGlobalPhysicalParent||storedGlobalParent is not null):
                    usesFormParent?binding.CheckboxSource(model.Catalog,table.Source,source.Source):
                    pageRead?binding.Source(model.Catalog,table.Source,source.Source,page.Source):
                    binding.Source(model.Catalog,table.Source,source.Source);
                if(sourceScopeColumns.Length==0&&usesFormParent)
                    BindFormParent(binding,owner);
                if(binding.Global)
                {
                    // 已发布的普通物理外键使用父表主键。只有实际级联层位才声明业务键。
                    var key=binding.LogicalAlternateKey(model.Catalog,target.Source);
                    if(key?.LogicalType=="string"&&sharedTextParent is null)
                        return Gap("全局复选的来源与目标父范围必须使用同一个已发布文本业务键。");
                    if(key?.LogicalType is null or "int32" or "int64"&&
                        !MultiGlobalParentCompilation.MatchesIntegerParentKey(model,table,page,target,owner,binding,key))
                        return Gap("全局复选的来源与目标父范围必须使用同一个已发布业务键。");
                    if(key is {LogicalType:"int32" or "int64"})
                        logicalParentBusinessKey=model.Tables.Single(parent=>parent.Source.Id==binding.Parent.Id)
                            .Columns.Single(column=>column.Source.Id==key.Id);
                    _=Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(model.Catalog,target.Source.Id,scopedPage.Source.Id);
                    globalParentPage=scopedPage;
                }
                if(sharedInt32CrossParent)
                {
                    var key=binding.LogicalAlternateKey(model.Catalog,target.Source);
                    if(key is not {LogicalType:"int32"})return Gap("复选字典缺少已发布的 INT 业务键。");
                    logicalParentBusinessKey=parents.Single().Columns.Single(column=>column.Source.Id==key.Id);
                }
                if(owner.AdditionalColumns.Count>0)
                {
                    // 逻辑字典的父实体可以属于当前项目。稳定的来源代表来自完整同父证明。
                    if(binding.Global)
                        Metarill.Data.Queries.NonRedundantReads.RequireCompoundGlobalSourceParent(model.Catalog,target.Source.Id,scopedPage.Source.Id,owner);
                    sourceParent=sourceScopeColumns.SingleOrDefault(field=>field.Source.Id==owner.Column.Id);
                    compoundPublishedSource=true;
                }
                if(sourceParent?.Source.Id!=owner.Column.Id||(owner.LogicalPages.Count>0)!=logicalSource)
                    return Gap("复选目标页父参数缺少同一来源父记录。");
                scopes=scopes.Concat(scopedPage.Scopes.Where(scope=>scope.Source=="parent")).DistinctBy(scope=>(scope.Column.Source.Id,scope.Source)).ToArray();
            }
            // 控件物理范围必须匹配由路由或详情表单证明的同一张实际父表。
            if(!functionForm&&!sharedSelfTreeParent&&physicalParents.Any(scope=>scope.Column!=sharedTextParent&&
                (!sharedInt32CrossParent||storedInt32Parent is null&&!PublishedLogicalParent(scope.Column))&&
                (sourceParent is null||Parent(scope.Column).Source.Id!=parents[0].Source.Id)))
                return Gap("原parentId必须由来源页同一真实父表证明，不能猜测其他父范围。");
            // 只有显式关联了实际级联祖先时，原复选可直接沿来源的全局层位校验。
            var explicitGlobalPath=logicalSource&&physicalParents.Length>0&&parents[0].IsGlobal&&
                physicalParents.All(scope=>scope.Column.Source.LinkConfigTableId==parents[0].Source.Id);
            // 控件另加的普通物理父范围也使用主键，即使发布字典页本身使用级联业务键。
            if(explicitGlobalPath&&physicalParents.Any(scope=>logicalPage is null||
                !NonRedundantCrossParentCompilation.Managed(model,target,logicalPage,scope.Column))&&
                logicalBindings.Any(binding=>binding.Path is {} path&&path.Read.Levels[path.Index].AlternateKey?.Source.LogicalType is "int32" or "int64"))
                return Gap("全局复选的来源与目标父范围必须使用同一个已发布业务键。");
            if(parents.Any(parent=>Protected(parent)||!(parent.IsGlobal&&
                (globalParentPage is not null||functionStoredParent is {Global:true}||explicitGlobalPath||independentSourceParent||sharedSelfTreeParent))&&!HasIdentity(model,parent)))
                return Gap("来源父须具有普通业务项目归属或实际全局层位证明。");
            // 原非冗余候选优先采用控件排序，省略时继承实际目标页排序。
            var orderBy=definition.OrderBy;
            if(string.IsNullOrWhiteSpace(orderBy)&&table.Source.IsRongyu==0)
                orderBy=namePage?.Source.OrderBy??"";
            var order=GenerationModel.ValidateOrderBy(string.IsNullOrWhiteSpace(orderBy)?definition.NameField+" asc":orderBy,target.Columns,caseInsensitiveColumns:true).ToList();
            if (order.Any(item => item.Column.IsJsonArray || ManagerCredentialCompilation.IsCredential(target, item.Column)))
                return Gap("候选排序须为非凭据标量。");
            var joinedOrder = order.Select(item => item.Column).Where(column =>
                !NonRedundantReadCompilation.Physical(model, target, column) && !(derived && column.Source.Id == name.Source.Id)).ToArray();
            if (joinedOrder.Length > 0 && (namePage is null || joinedOrder.Any(column =>
                    !CascadeTargetOrderCompilation.CanUseJoin(model, target, namePage, column))))
                return Gap("候选排序须为物理标量或实际目标页开放的固定单值联接。");
            if (!order.Any(item => item.Column.IsId)) order.Add((target.Columns.Single(column => column.IsId), false));
            var independentCache=table.Source.IsRongyu==1&&usesNameOverride;
            var names=idLabel?null:functionForm?SelectionDisplayFieldCompilation.FunctionFormNames(table,source,name):
                independentCache?MultiNameStorageCompilation.FindPhysicalName(table,source,name):
                SelectionDisplayFieldCompilation.Resolve(table,source,baseline.NameField=="id"?name.Source.ColumnName:null);
            if(!idLabel&&(names is null||!functionForm&&(names.Source.Id==source.Source.Id||names.Type!="string?"||table.Source.IsRongyu==1&&!MultiNameStorageCompilation.Supports(model,table,source,name,names))))return Gap("冗余模式需要已证明的同一关系名称数组缓存，非冗余使用只读联接或自动名称。");
            // 简称列只在来源记录字段对本页开放时需要可读；筛选候选直接读取已证明的字典名称。
            if(independentCache&&names is not null&&!forService&&
                page.Readable.Concat(page.Writable).Any(column=>column.Source.Id==source.Source.Id)&&
                !page.Readable.Any(column=>column.Source.Id==names.Source.Id))
                return Gap("本页必须开放简称对应的物理名称数组。");
            if(!idLabel&&!functionForm&&table.Source.IsRongyu==0&&(!GenerationModel.Enabled(names!.Source.Extra,"isJoinColumn")||names.Source.IsVirtualColumn!=0))return Gap("非冗余名称必须是明确只读联接或自动投影。");
            var result=new DatabaseCheckboxModel(source,target,name,names,scopes,conditions,order,parents,sourceParent,derived,globalPage)
            {
                CandidateOrderTargets=joinedOrder.Length==0?null:RequireOrderTargets(model,target,namePage!,order),
                LogicalTargetPage=logicalPage,
                CompoundTargetParents=compoundTargetParents,
                NameTargetPage=namePage,
                FixedCacheTargetPage=cachedGlobalPageOverride&&sharedSelfTreeParent?defaultGlobalPage:null,
                PhysicalTargetPage=physicalPage,
                // 普通目标页的物理范围也要进入业务行的回显和名称筛选。
                UsesPageRead=pageRead||realtimeRead&&(physicalPage is not null||
                    target.IsGlobal&&publishedGlobalPage is not null&&(controlRead||globalPage is not null||logicalPage is not null)),
                UsesControlRead=controlRead,
                UsesNameOverride=usesNameOverride,
                FunctionParentField=functionForm?sourceParent:null,
                FunctionParentBusinessKey = functionParentBusinessKey,
                FormParentField=formParent,
                SharedPublishedScope=sharedPublishedScope,
                SharedDerivedPageScope=sharedDerivedPageScope,
                SharedLogicalParentScope=sharedLogicalParentScope,
                HasStoredIdentityScope=storedIdentityPage,
                HasStoredExactScope=storedExactPage||table.Source.IsRongyu==1&&scopedGlobalExactPage,
                HasNonRedundantGlobalPhysicalParentScope=nonRedundantGlobalPhysicalParent,
                HasPublishedGlobalScalarNames=publishedGlobalScalarNames,
                HasStoredStaticScope=storedStaticPage,
                HasProjectStoredScope=projectStoredScope,
                HasProjectStoredScalarLabel=projectStoredScalarLabel,
                HasJoinedLabelScope=joinedLabelPage is not null,
                CompoundPhysicalSource=ordinaryCompoundSource||compoundPublishedSource&&!logicalSource||
                    (projectStoredScope||storedPaths.Count>0||sharedTextParent is not null&&table.Source.IsRongyu==1||
                     sharedSelfTreeParent||independentSelfTreeSource&&!logicalSource)&&sourceScopeColumns.Length>1,
                ProjectFormScope=projectForm is not null,
                GlobalRealtimeNameOverride=globalRealtimeNameOverride,
                GlobalPageOverride=globalPageOverride,
                RealtimeLogicalParentScope=realtimeRead&&exactTarget is null&&logicalPage is not null&&
                    logicalPage.Scopes.Any(scope=>scope.Source=="parent"&&NonRedundantCrossParentCompilation.Managed(model,target,logicalPage,scope.Column)),
                ExactTarget=exactTarget,
                IndependentSourceParent=independentSourceParent,
                SelfTreeSource=independentSelfTreeSource||sharedSelfTreeParent,
                SharedSelfTreeParent=sourceTree,
                IndependentStoredSourcePaths=independentDictionary
                    ?storedPaths.Values.DistinctBy(path=>(path.Read.Source.Source.Id,path.Index)).ToArray():[],
                SharedTextParent=sharedTextParent,
                SharedInt32CrossParent=sharedInt32CrossParent,
                LogicalParentBusinessKey=logicalParentBusinessKey,
                LogicalSourcePaths=logicalBindings.Select(binding=>binding.Path!.Value)
                    .DistinctBy(path=>(path.Read.Source.Source.Id,path.Index)).ToArray(),
                SourceScopeColumns=sourceScopeColumns,
                CompoundSourceDependencies=compoundPublishedSource
                    ?NonRedundantCrossParentCompilation.Dependencies(model,table,page,sourceScopeColumns):[],
                GlobalParentPage=globalParentPage,
                // 全局业务的精确字典由固定查询合并实际字典条件与当前角色，物理显示名同样经过该计划。
                DerivedName=derived||logicalPage is not null||selfTreeJoinedScope||globalRealtimeNameOverride||sharedDerivedPageScope||scopedGlobalExactPage
            };
            if(independentCache&&!CanSharePhysicalNames(result))
                return Gap("多个物理名称副本要求同一固定目标范围。");
            if(result.DerivedName)DerivedCheckboxNamesCompilation.Require(model,table,result);
            return new(result,null);
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or JsonException or NotSupportedException){return Gap(error.Message);}
    }
    /// <summary>只为排序解析实际字典页和中间联接，类型须与已开放的目标字段一致。</summary>
    private static IReadOnlyList<NonRedundantSingleTargetScope> RequireOrderTargets(GenerationModel model,
        TableModel target, PageModel page, IReadOnlyList<(ColumnModel Column, bool Descending)> order)
    {
        var joined = order.Select(item => item.Column).Where(column =>
            !NonRedundantReadCompilation.Physical(model, target, column)).DistinctBy(column => column.Source.Id).ToArray();
        var outputs = new[] { "id" }.Concat(joined.Select(column => column.Source.ColumnName)).ToArray();
        var dependencies = order.Select(item => item.Column.Source.ColumnName).ToArray();
        var targets = NonRedundantReadCompilation.ProjectPathTargets(model, target, page, outputs, multiValuePath: true);
        var plan = NonRedundantReads.CompileProjectRelation(model.Catalog, target.Source.Id, outputs, dependencies, targets);
        if (plan.OutputTypes["id"] != "int64" || joined.Any(column => plan.OutputTypes[column.Source.ColumnName] != column.Source.LogicalType))
            throw new InvalidOperationException("复选排序必须落到同类型的固定单值列。");
        return targets;
    }

    /// <summary>多份物理名称必须共用同一个保存及维护范围；全局范围直接由实际发布页提供。</summary>
    private static bool CanSharePhysicalNames(DatabaseCheckboxModel definition)
    {
        // 精确权限由每次请求绑定。副本范围必须能用实际来源行重算。
        var fixedPhysicalParent=definition.HasStoredGlobalParentScope||definition.HasNonRedundantGlobalPhysicalParentScope||
            definition.Target is {IsGlobal:true,Source.IsRongyu:1}&&definition.SharedSelfTreeParent is not null;
        // 固定项目内字典的标量和文本显示可共用实际发布页与来源条件。
        var fixedProjectScalar=definition.HasProjectStoredScalarLabel||(definition.HasProjectJoinedScope||
            definition.HasProjectStoredScope&&definition.Target.Source.IsRongyu==1)&&definition.TypedLabel&&!definition.Name.IsId;
        var fixedGlobalScalar=definition.HasPublishedGlobalScalarNames&&definition.TypedLabel;
        if(definition.Name.Type!="string?"&&!fixedProjectScalar&&!fixedGlobalScalar||definition.ExactTarget is not null&&
            !fixedPhysicalParent&&!definition.HasStoredExactScope&&definition.SharedSelfTreeParent is null||
            definition.Conditions is not null&&!definition.HasStoredIdentityScope&&!definition.HasStoredStaticScope&&
                !definition.HasProjectStoredScope&&!definition.ProjectFormScope&&!fixedPhysicalParent)
            return false;
        if(fixedPhysicalParent)
            return !definition.LogicalSourceParent&&definition.SourceParent is not null&&definition.SourceParents.Count==1;
        if(definition.SharedLogicalParentScope)
            return !definition.LogicalSourceParent&&definition.SourceParent is not null&&
                (definition.SourceScopeColumns.Count==1||definition.FormParentField is not null);
        // 普通表单范围已有派生名称读写证明。只在实际物理字典页及原父键一致时共享副本。
        if (definition.DerivedName && !definition.SharedDerivedPageScope && !definition.HasStoredExactScope && !definition.HasProjectJoinedScope &&
            !definition.HasNonRedundantGlobalFixedScope && definition.SharedSelfTreeParent is null &&
            definition is not { ProjectFormScope: true, PhysicalTargetPage: not null }) return false;
        // 账号字典的全称和简称可共享控件显式声明的项目等值；各页的完整条件已与表级核对。
        return definition.Target.IsGlobal
            ? definition.NameTargetPage is {} globalPage&&
                (globalPage.Scopes.Count==0||definition.HasStoredIdentityScope&&globalPage.Scopes.All(scope=>scope.Source=="project"))&&
                (definition.Scopes.Count==0||definition.HasStoredIdentityScope&&definition.Scopes.All(scope=>scope.Source=="project"))&&
                (globalPage.Condition is null||globalPage.Condition.Syntax.Variables.Count==0||definition.SharedPublishedScope)
            : (definition.NameTargetPage?.Condition is null||definition.PhysicalTargetPage?.Condition is {Syntax.Variables.Count:0}||
                definition.SharedPublishedScope)&&
                (definition.Scopes.All(scope=>scope.Source=="project")&&definition.NameTargetPage?.Scopes.Any(scope=>scope.Source=="parent")!=true||
                    FixedCacheParent(definition) is not null);
    }

    /// <summary>所有名称缓存绑定同一个来源行键，已发布的全部实际目标父字段必须一致。</summary>
    internal static string? FixedCacheParent(DatabaseCheckboxModel definition)
    {
        // 项目内冗余字典的全局父已经沿各字段的实际发布页核验，副本仍须保存同一个来源物理父键。
        var projectGlobalParent=definition.HasProjectStoredScope&&definition.GlobalParent&&!definition.Target.IsGlobal;
        var page=definition.HasProjectJoinedScope?definition.LogicalTargetPage:definition.PhysicalTargetPage;
        if(page is null||definition.LogicalSourceParent||definition.GlobalParent&&!projectGlobalParent||
            definition.SourceScopeColumns.Count==0&&definition.FormParentField is null||
            definition.SourceScopeColumns.Count>1&&!definition.CompoundPhysicalSource||
            definition.SourceParents.Count!=1||definition.SourceParents[0].IsGlobal&&!projectGlobalParent&&definition.SharedSelfTreeParent is null)
            return null;
        var target=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column.Source.Id).ToArray();
        var effective=definition.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column.Source.Id).ToArray();
        return target.Length>0&&target.ToHashSet(StringComparer.Ordinal).SetEquals(effective)?definition.SourceParent?.Source.Id:null;
    }

    /// <summary>全局固定目录及含物理条件的普通发布页随名称缓存下发。</summary>
    private static string? FixedCachePage(DatabaseCheckboxModel definition) => definition.Target.IsGlobal||
        definition.SharedLogicalParentScope||definition.SharedDerivedPageScope||definition.HasProjectJoinedScope||definition.HasProjectStoredScalarLabel
        ? (definition.FixedCacheTargetPage??definition.NameTargetPage)?.Source.Id
        : definition.PhysicalTargetPage is {} page&&(page.Condition is not null||definition.ProjectFormScope||FixedCacheParent(definition) is not null)?page.Source.Id:null;

    /// <summary>所有写入口以同一事务写齐各页和表级的名称副本。</summary>
    internal static IReadOnlyList<MultiNameWriteBinding> Caches(GenerationModel model,TableModel table)
    {
        if(table.Source.IsRongyu!=1||table.Source.IsFunctionTable==1)return [];
        var definitions=table.Pages.SelectMany(page=>ForService(model,table,page)
            .Select(definition=>(Page:page,Definition:definition))).ToArray();
        var bindings=new List<MultiNameWriteBinding>();
        foreach(var relation in definitions.GroupBy(item=>item.Definition.Source.Source.Id))
        {
            var named=relation.Where(item=>item.Definition.Names is not null).ToArray();
            if(named.Length==0)
            {
                // 所有页面都只显示主键时，表级名称仍是已声明的物理副本，按各页证明原关系。
                named=relation.Select(item=>(item.Page,Definition:Resolve(model,table,item.Page,
                        item.Definition.Source,forService:true,rootDefinition:true).Definition))
                    .Where(item=>item.Definition?.Names is not null)
                    .Select(item=>(item.Page,Definition:item.Definition!)).ToArray();
            }
            var actual=named.Select(item=>item.Definition).ToList();
            var alternate=named.FirstOrDefault(item=>item.Definition.UsesNameOverride);
            if(alternate.Definition is null)alternate=named.FirstOrDefault(item=>item.Definition.ProjectFormScope||item.Definition.HasProjectStoredScalarLabel||
                item.Definition.HasProjectJoinedScope||item.Definition.SharedSelfTreeParent is not null);
            string? fixedPage=null;
            string? fixedParent=null;
            if(alternate.Definition is {} changed)
            {
                var root=Resolve(model,table,alternate.Page,changed.Source,forService:true,rootDefinition:true).Definition;
                if(root is null||actual.Append(root).Any(definition=>definition.Names is not null&&!CanSharePhysicalNames(definition)||
                    definition.Target.Source.Id!=root.Target.Source.Id||FixedCachePage(definition)!=FixedCachePage(root)||
                    FixedCacheParent(definition)!=FixedCacheParent(root)))
                    throw new InvalidOperationException("同一数据库复选的多页名称副本必须采用同一固定候选范围。");
                fixedPage=FixedCachePage(root);
                fixedParent=FixedCacheParent(root);
                actual.Add(root);
            }
            bindings.AddRange(actual.Where(definition=>definition.Names is not null).Select(definition=>new MultiNameWriteBinding(definition.Source,definition.Target,definition.Name,definition.Names!)
                {CheckboxTargetPageId=fixedPage,CheckboxSourceParentId=fixedParent}));
        }
        foreach(var binding in bindings.GroupBy(item=>item.Cache.Source.Id))
            if(binding.Select(item=>(item.Source.Source.Id,item.Target.Source.Id,item.Value.Source.Id)).Distinct().Count()!=1)
                throw new InvalidOperationException("复选的同一物理名称列绑定了不同来源或目标名称。");
        return bindings.DistinctBy(binding=>binding.Cache.Source.Id).OrderBy(binding=>binding.Cache.Source.ColumnName,StringComparer.Ordinal).ToArray();
    }

    /// <summary>名称数组是服务端管理的只读字段；保持原布局，不把普通名称列继续作为可写DTO输入。</summary>
    internal static GenerationModel Prepare(GenerationModel model)=>model with{Tables=model.Tables.Select(table=>
    {
        var byPage=table.Pages.ToDictionary(page=>page.Source.Id,page=>ForService(model,table,page),StringComparer.Ordinal);
        var definitions=byPage.Values.SelectMany(items=>items).ToArray();
        var rootIdDisplays=new HashSet<string>(StringComparer.Ordinal);
        foreach(var source in table.Source is { IsFunctionTable:0 } ? model.Catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Source.Id&&column.ControlKind is "MultiSelectPage" or "MultiCheckBoxDatabase") : [])
        {
            try
            {
                var id=source.ControlKind=="MultiCheckBoxDatabase"
                    ?DatabaseCheckboxDefinition.Parse(source.ControlDetail).NameField=="id"
                    :SelectionControlDetail.DeclaredNameField(source.ControlDetail)=="id";
                if(id)rootIdDisplays.Add(source.ColumnName[..^4]);
            }
            catch(JsonException) { }
        }
        var managed=(table.Source.IsRongyu==1&&table.Source.IsFunctionTable==0
            ?Caches(model,table).Select(binding=>binding.Cache.Source.Id)
            :definitions.Where(def=>def.Names is not null).Select(def=>def.Names!.Source.Id)).ToHashSet(StringComparer.Ordinal);ColumnModel Fix(ColumnModel column)=>managed.Contains(column.Source.Id)?column with{IsManagedMultiNames=true}:column;IReadOnlyList<ColumnModel> All(IEnumerable<ColumnModel> columns)=>columns.Select(Fix).ToArray();
        PageModel PreparePage(PageModel page)
        {
            // 页级主键显示只裁剪本页的旧副本；其他页面仍按表级或自己的名称配置读取。
            var idDisplays=byPage[page.Source.Id].Where(definition=>definition.Name.IsId)
                .Select(definition=>definition.Source.Source.ColumnName[..^4]).Concat(rootIdDisplays).ToHashSet(StringComparer.Ordinal);
            var publishedNames=byPage[page.Source.Id].Select(definition=>definition.Names?.Source.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if(rootIdDisplays.Count>0)
                publishedNames.UnionWith(MultiSelectCompilation.ForPage(model,table,page)
                    .Select(definition=>definition.Names?.Source.Id).OfType<string>());
            bool Stale(ColumnModel column)=>!publishedNames.Contains(column.Source.Id)&&
                column.Source.Extra.GetValueOrDefault("columnFullName").ToString() is {Length:>0} path&&
                idDisplays.Any(stem=>path.StartsWith(stem+".",StringComparison.Ordinal));
            IReadOnlyList<ColumnModel> Visible(IEnumerable<ColumnModel> columns)=>All(columns.Where(column=>!Stale(column)));
            return page with
            {
                Readable=Visible(page.Readable),Writable=Visible(page.Writable.Where(column=>!managed.Contains(column.Source.Id))),
                Searchable=Visible(page.Searchable),Sortable=Visible(page.Sortable),
                ListColumns=Visible(page.ListColumns),DetailColumns=Visible(page.DetailColumns)
            };
        }
        // 原业务记录读写必须保留项目归属；字典范围只用于复选候选。
        var scopedGlobal=table.HasScopedGlobalCache||table.IsGlobal&&table.Source.IsRongyu==1&&definitions.Length>0;
        return table with{HasScopedGlobalCache=scopedGlobal,Columns=All(table.Columns),Pages=table.Pages.Select(PreparePage).ToArray()};
    }).ToArray()};
}
