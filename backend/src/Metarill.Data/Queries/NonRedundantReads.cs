using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Data.Queries;

/// <summary>生成Service使用的数据库中立读计划句柄；具体SQL仍只在数据适配层构建。</summary>
public sealed class NonRedundantReadPlan
{
    internal NonRedundantReadPlan(MySqlNonRedundantReadPlan mysql){MySql=mysql;}
    internal MySqlNonRedundantReadPlan MySql{get;}
    /// <summary>按调用方已核验的身份绑定目标页账号条件，共享的发布计划保持不可变。</summary>
    public NonRedundantReadPlan BindAccount(Metarill.Core.Security.RuntimeActor actor)
    {
        var bound=MySql.BindAccount(actor);
        return ReferenceEquals(bound,MySql)?this:new(bound);
    }
    /// <summary>指示读取时是否须绑定服务端账号字段。</summary>
    public bool RequiresAccount=>MySql.RequiresAccount;
    public IReadOnlyDictionary<string,string> OutputTypes=>new System.Collections.ObjectModel.ReadOnlyDictionary<string,string>(MySql.Outputs.ToDictionary(name=>name,name=>MySql.Types[name],StringComparer.OrdinalIgnoreCase));

    /// <summary>按编译后的真实物理终点验证显示字段，联接别名不能将凭据发布为名称。</summary>
    public void RequireScalarLabelOrigin(string field)=>MySql.RequireScalarLabelOrigin(field);

    /// <summary>筛选依赖可只在服务端读取，仍须解析到非凭据的真实 JSON 终点。</summary>
    public (string Table, string Column) RequireJsonTextFilterOrigin(string field)
    {
        if (MySql.Types.GetValueOrDefault(field) != "json" || !MySql.Origins.TryGetValue(field, out var origin))
            throw new InvalidOperationException("联接 JSON 筛选必须解析到真实 JSON 字段。");
        MySqlNonRedundantReadPlan.RequireScalarLabelOrigin(origin);
        return (origin.Table, origin.Column);
    }
}

/// <summary>下拉附加父范围保留实际引用的全局上级页以及对应的物理外键。</summary>
internal sealed record GlobalListUpperScope(NonRedundantReadPlan Read,string PageId,string SourceField,
    IReadOnlyList<(string Name,bool Text)> Targets);

/// <summary>全局物理父页的窄记录计划，仅从真实来源记录提取已经发布的表单依赖。</summary>
public sealed class GlobalListParentRecordPlan
{
    private readonly NonRedundantReadPlan read;
    private readonly FixedConditionSqlPlan condition;
    private readonly IReadOnlyDictionary<string,(string ColumnName,string LogicalType)> forms;
    private readonly GlobalListUpperScope? upper;
    private readonly bool lockRoot;

    internal GlobalListParentRecordPlan(NonRedundantReadPlan read,FixedConditionSqlPlan condition,
        IReadOnlyDictionary<string,ColumnMetadata> forms,GlobalListUpperScope? upper=null,bool lockRoot=false)
    {
        this.read=read;
        this.condition=condition;
        this.upper=upper;
        this.lockRoot=lockRoot;
        this.forms=forms.ToDictionary(pair=>pair.Key,pair=>(pair.Value.ColumnName,pair.Value.LogicalType),StringComparer.Ordinal);
        var fields=this.forms.Values.Select(field=>field.ColumnName);
        SourceFields=Array.AsReadOnly((upper is null?fields:fields.Prepend(upper.SourceField)).Distinct(StringComparer.Ordinal).ToArray());
    }

    public IReadOnlyList<string> SourceFields { get; }

    /// <summary>先按来源列类型绑定，再执行同一发布父页；缺列与真实空值保持不同。</summary>
    public Task<bool> ExistsAsync(DatabaseSession session,long id,RuntimeActor actor,
        IReadOnlyDictionary<string,object?> record,bool currentRead,CancellationToken token)
        =>ExistsAsync(session,id,actor,record,currentRead,token,[]);

    /// <summary>范围过滤由已授权的发布入口提供，仍与实际来源行条件在同一次父记录查询中相交。</summary>
    internal async Task<bool> ExistsAsync(DatabaseSession session,long id,RuntimeActor actor,
        IReadOnlyDictionary<string,object?> record,bool currentRead,CancellationToken token,IReadOnlyList<FixedReadFilter> filters)
    {
        var variables=new Dictionary<string,object?>(StringComparer.Ordinal);
        foreach(var variable in condition.Variables)
        {
            if(AccountConditionVariables.IsSupported(variable))
            {
                variables.Add(variable,AccountConditionVariables.Require(actor,variable));
                continue;
            }
            var field=forms[variable];
            if(!record.TryGetValue(field.ColumnName,out var value))
                throw new UnauthorizedAccessException("实际来源记录缺少已发布的下拉依赖字段。");
            variables.Add(variable,FixedConditionSqlPlan.BindScalar(value,field.LogicalType));
        }
        var reader=new MySqlNonRedundantReader(session);
        if(upper is not null)
        {
            // 上级只取实际来源列。规范文本逐字节比较，拒绝空值和数字的非规范别名。
            var text=Convert.ToString(record.GetValueOrDefault(upper.SourceField),CultureInfo.InvariantCulture);
            if(!long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var key)||key<=0||
                text!=key.ToString(CultureInfo.InvariantCulture))
                throw new UnauthorizedAccessException("实际来源记录的下拉上级外键无效。");
            if((await reader.ReadKeyRowsAsync(upper.Read.BindAccount(actor).MySql,[],[key],
                token,actor.ProjectId,currentRead:currentRead)).Count!=1)
                return false;
            filters=[..filters,..upper.Targets.Select(field=>field.Text?FixedReadFilter.ForTextParent(field.Name,text):
                new FixedReadFilter(field.Name,FixedReadComparison.Equal,key))];
        }
        var rows=await reader.ReadKeyRowsAsync(read.BindAccount(actor).MySql,filters,[id],
            token,actor.ProjectId,condition.BindVariables(variables),currentRead,lockRoot);
        return rows.Count==1;
    }
}

/// <summary>父字典的精确范围必须由实际目标页授权计算，来源页权和请求参数都不能替代。</summary>
public sealed class GlobalExactListParentPlan
{
    private readonly string managerField;
    private readonly ColumnMetadata match;
    private readonly bool cross;
    private readonly GlobalListParentRecordPlan point;
    private readonly GlobalListParentRecordPlan stored;

    internal GlobalExactListParentPlan(string pageId,string managerField,ColumnMetadata match,bool cross,
        GlobalListParentRecordPlan point,GlobalListParentRecordPlan stored)
    {
        PageId=pageId;
        this.managerField=managerField;
        this.match=match;
        this.cross=cross;
        this.point=point;
        this.stored=stored;
    }

    public string PageId { get; }
    public IReadOnlyList<string> SourceFields=>stored.SourceFields;

    /// <summary>预检只有父 ID，附件另取实际来源行，两者均先按原候选的目标页查询权计算范围。</summary>
    public Task<bool> ExistsAsync(DatabaseSession session,long id,RuntimeActor actor,IRuntimeAuthorization? authorization,
        bool currentRead,CancellationToken token,IReadOnlyDictionary<string,object?>? record=null)
    {
        if(authorization is null||authorization.RequireActor()!=actor)
            throw new UnauthorizedAccessException("精确管理需要当前真实授权身份。");
        ExactDataManageValues scope;
        try{scope=authorization.ResolveExactDataManage(PageId,"list",managerField);}
        catch(NotSupportedException invalid){throw new UnauthorizedAccessException("宿主没有接入目标页精确数据管理。",invalid);}
        IReadOnlyList<FixedReadFilter> filters=[];
        if(scope.IsRequired)
        {
            var values=scope.ReadLogical(match.LogicalType);
            if(values.Count==0)return Task.FromResult(false);
            filters=[cross?FixedReadFilter.ForCrossExact(match.ColumnName,values):new(match.ColumnName,FixedReadComparison.In,values)];
        }
        return record is null?point.ExistsAsync(session,id,actor,new Dictionary<string,object?>(),currentRead,token,filters):
            stored.ExistsAsync(session,id,actor,record,currentRead,token,filters);
    }
}

/// <summary>业务页发布时固定的单值目标页和可选来源父键，不接受请求指定。</summary>
public sealed record NonRedundantSingleTargetScope(string ColumnId,string PageId,string? SourceParentId=null)
{
    /// <summary>中间页没有额外条件时仍携带后续联接的实际目标页。</summary>
    public bool ApplyPageCondition { get; init; } = true;

    /// <summary>固定父键由实际来源页证明，同表其它页面可以使用不同键。</summary>
    public string? SourcePageId { get; init; }

    /// <summary>下拉附加条件来自生成时固定的实际来源页，表单值从该来源记录求值。</summary>
    public string? ControlSourcePageId { get; init; }

    /// <summary>原下拉页的实际名称列，响应仍沿用表级辅助属性名。</summary>
    public string? DisplayNameColumnId { get; init; }

    /// <summary>子绑定只用于当前目标别名，重复联接同一张表时不能借用其他角色的范围。</summary>
    public IReadOnlyList<NonRedundantSingleTargetScope> NestedTargets { get; init; } = [];
}

/// <summary>同一物理多值关系按当前页绑定名称路径及已证明的目标页范围。</summary>
public sealed record NonRedundantMultiTargetScope(string ColumnId,string SourcePageId,string? TargetPageId,bool ApplyPageScope,bool ApplyControlScope=false);

/// <summary>在生成校验或宿主启动阶段编译，业务方法不判断数据库品牌。</summary>
public static class NonRedundantReads
{
    /// <summary>生成器与读取计划共享全局业务页的项目内树中间关系证明。</summary>
    public static PageMetadata? PublishedProjectTreeIntermediate(MetadataCatalog catalog,TableMetadata source,
        PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target)=>
        MySqlNonRedundantReadCompiler.IsProjectTreeIntermediateDisplay(catalog,source,foreign,target)
            ?ProjectScopedSingleRelationTarget.TreeIntermediatePage(catalog,source,sourcePage,foreign,target,allowGlobalSource:true)
            :null;

    /// <summary>声明可配置非冗余表的方言，具体字段和关系组合仍由生成编译校验。</summary>
    public static bool SupportsProvider(string? provider) =>
        string.Equals(provider, "mysql", StringComparison.OrdinalIgnoreCase);

    /// <summary>输出与隐藏查询依赖分别声明；后者不会自动出现在返回记录中。</summary>
    public static NonRedundantReadPlan Compile(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,IReadOnlyList<string>? dependencies=null,bool deferCascadeNames=false)=>CompileWithCrossTables(metadata,tableId,outputs,[],dependencies,deferCascadeNames);

    /// <summary>配置保存复用生成查询和带实际目标页的回填编译器，核对联接结果类型。</summary>
    public static void RequireJoinProjection(MetadataCatalog metadata, TableMetadata table, ColumnMetadata column) =>
        RequireJoinProjection(metadata, table, column, null);

    /// <summary>通过有效回填计划定位实际使用的范围页，包含下拉按表选中的默认页。</summary>
    public static bool JoinRefreshUsesPage(MetadataCatalog metadata, TableMetadata table, ColumnMetadata column, string pageId)
    {
        if (table.IsRongyu != 1) return false;
        var pages = new HashSet<string>(StringComparer.Ordinal);
        RequireJoinProjection(metadata, table, column, pages);
        return pages.Contains(pageId);
    }

    /// <summary>回填依赖查询和配置保存共用联接结果的类型校验。</summary>
    private static void RequireJoinProjection(MetadataCatalog metadata, TableMetadata table, ColumnMetadata column, ISet<string>? scopePages)
    {
        if(MySqlNonRedundantReadCompiler.TryRequireRootCrossJoinProjection(metadata,table,column))return;
        var fields = new[] { column.ColumnName };
        var type = table.IsRongyu == 1
            ? MySqlNonRedundantReadCompiler.CompileJoinRefresh(metadata, table.Id, column.ColumnName, scopePages).Types[column.ColumnName]
            : Compile(metadata, table.Id, fields).OutputTypes[column.ColumnName];
        if (type != column.LogicalType)
            throw new InvalidOperationException("联接结果类型与字段配置不一致。");
    }
    /// <summary>列表、详情、筛选与导出按业务页绑定的目标范围读取单值名称。</summary>
    public static NonRedundantReadPlan CompileProjectPage(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,
        IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<NonRedundantSingleTargetScope> singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileProjectPage(metadata,tableId,outputs,dependencies,crossTables,singleTargets));

    /// <summary>同一业务页的列表、详情和导出使用实际多值候选的发布配置。</summary>
    public static NonRedundantReadPlan CompileProjectPage(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,
        IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<NonRedundantSingleTargetScope> singleTargets,IReadOnlyList<NonRedundantMultiTargetScope>? multiTargets)=>
        CompileProjectPage(metadata,tableId,outputs,dependencies,crossTables,singleTargets,multiTargets,null);

    /// <summary>绑定原业务页发布的自树名称，保留该页的查询范围。</summary>
    public static NonRedundantReadPlan CompileProjectPage(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,
        IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<NonRedundantSingleTargetScope> singleTargets,IReadOnlyList<NonRedundantMultiTargetScope>? multiTargets,string? selfTreePageId)=>
        new(MySqlNonRedundantReadCompiler.CompileProjectPage(metadata,tableId,outputs,dependencies,crossTables,singleTargets,multiTargets,selfTreePageId));

    /// <summary>派生候选通过实际中间页的单值范围读取名称。</summary>
    public static NonRedundantReadPlan CompileProjectRelation(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,
        IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope> singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileProjectRelation(metadata,tableId,outputs,dependencies,singleTargets));

    /// <summary>只按已发布的全局目标页读取候选；普通对象读取继续使用按行归属的计划。</summary>
    public static NonRedundantReadPlan CompileGlobalCandidate(MetadataCatalog metadata,string tableId,string pageId,IReadOnlyList<string> outputs,IReadOnlyList<string>? dependencies=null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.DatabaseProvider switch
        {
            "mysql"=>new(MySqlNonRedundantReadCompiler.CompileGlobalCandidate(metadata,tableId,pageId,outputs,dependencies)),
            _=>throw new NotSupportedException("该数据库尚未完成固定全局候选读取适配。")
        };
    }
    /// <summary>功能表可使用显式项目限定的全局字典，最终按数据层真实级联父路径证明。</summary>
    public static MultiTargetParentScope? CompileFunctionStoredInt32Parent(MetadataCatalog metadata, TableMetadata target,
        PageMetadata page) => GlobalCrossTableTarget.Declared(target)
        ? MySqlNonRedundantReadCompiler.GlobalStoredInt32Parent(metadata, target, page, out _, allowExact: true)
        : MySqlNonRedundantReadCompiler.ProjectStoredInt32Parent(metadata, target, page, allowGlobalParent: true);

    /// <summary>配置显示名只认可全局精确字典已经发布的实际文本祖先路径。</summary>
    public static bool HasPublishedStoredTextParent(MetadataCatalog metadata, TableMetadata target, PageMetadata page) =>
        MySqlNonRedundantReadCompiler.GlobalStoredTextPaths(metadata, target, page).Count > 0;

    /// <summary>从实际候选页复原功能表使用的父值合同，普通记录键和级联业务键分别沿既有发布规则验证。</summary>
    public static MultiTargetParentScope? CompileFunctionDictionaryPageParent(MetadataCatalog catalog, TableMetadata target,
        PageMetadata page, string controlKind, IEnumerable<string>? queryFields = null)
    {
        if (!FixedConditionPlan.ReadVariableReferences(page.WhereSql).Any(MultiTargetParentScope.IsParameter)) return null;
        if (CompileFunctionStoredInt32Parent(catalog, target, page) is { } stored) return stored;

        var fields = queryFields ?? RelationStorageColumns.ForTable(catalog, target).Select(column => column.ColumnName);
        var condition = FixedConditionPlan.Compile(page.WhereSql, fields);
        var global = GlobalCrossTableTarget.Declared(target);
        if (controlKind is "List" or "SelectPage")
        {
            var parent = GlobalCrossTableTarget.DeclaresExactSingle(target, page)
                ? GlobalCrossTableTarget.ExactSingleParent(catalog, target, page)
                : global ? GlobalCrossTableTarget.SingleParent(catalog, target, page)
                    : ProjectScopedSingleRelationTarget.PageParent(catalog, target, page);
            parent ??= global ? MultiTargetParentScope.Compile(catalog, target, condition)
                : MultiTargetParentScope.CompileListPage(catalog, target, condition.Terms);
            if (parent is { Global: true, AdditionalTargets.Count: > 0 })
                _ = MultiGlobalParentPageId(catalog, target.Id, page.Id);
            return parent;
        }

        var checkbox = controlKind == "MultiCheckBoxDatabase";
        if (!checkbox && controlKind != "MultiSelectPage") return null;
        MultiTargetParentScope? multi;
        if (global)
        {
            multi = checkbox && GlobalCrossTableTarget.DeclaresExactPage(target, page)
                ? GlobalCrossTableTarget.ExactPageParent(catalog, target, page)
                : GlobalCrossTableTarget.StoredMultiParent(catalog, target, page, checkbox, allowExact: true);
            multi ??= MultiTargetParentScope.CompileGlobalPage(catalog, target, condition, checkbox);
        }
        else
        {
            multi = checkbox
                ? MultiTargetParentScope.CompileCheckboxPage(catalog, target, condition, allowGlobalParent: true,
                    allowStoredPhysicalParents: IsProjectExactCheckboxGlobalParent(catalog, target, page))
                : MultiTargetParentScope.CompileSelectionPage(catalog, target, condition, allowGlobalParent: true,
                    allowStoredPhysicalParents: IsProjectFixedMultiSelectTarget(catalog, target, page) ||
                        IsProjectStoredExactMultiGlobalParent(catalog, target, page));
        }
        if (multi is { Global: true, SelfTreeBusinessParent: false })
            _ = MultiGlobalParentPageId(catalog, target.Id, page.Id);
        return multi;
    }

    /// <summary>功能表下拉合并页面与控件的父条件，使用已发布的同一祖先。</summary>
    public static (MultiTargetParentScope? Scope, PageMetadata? ParentPage) ResolveFunctionListControlParent(
        MetadataCatalog catalog, TableMetadata target, PageMetadata page, MultiTargetParentScope? pageScope,
        IReadOnlyList<ColumnMetadata> controlFields)
    {
        if (controlFields.Count == 0) return (pageScope, null);
        var declared = RelationStorageColumns.ForTable(catalog, target).Select(column => column.ColumnName);
        if (pageScope is { Global: true, Logical: false, StoredCrossInt32Key: null })
        {
            var extra = controlFields.Where(column => !pageScope.HasTarget(column.Id)).DistinctBy(column => column.Id)
                .Select(column => MultiTargetParentScope.Compile(catalog, target,
                    FixedConditionPlan.Compile(column.ColumnName + "=@parentId", declared)) ??
                    throw new InvalidOperationException("List 的附加父字段缺少固定发布关系。")).ToArray();
            if (extra.Length == 0) return (pageScope, null);
            RequireAdditionalGlobalParentTargets(catalog, target.Id, page.Id, extra);
            return (pageScope with { AdditionalTargets = [..pageScope.AdditionalTargets, ..extra] }, null);
        }
        if (pageScope is null && controlFields.Any(column =>
            MultiTargetParentScope.DeclaredPhysicalParent(catalog, column) is { } owner && GlobalCrossTableTarget.Declared(owner)))
            return ResolveControlGlobalParent(catalog, target.Id, page.Id, controlFields.Select(column => column.Id).ToArray());
        if (!GlobalCrossTableTarget.Declared(target) && pageScope is (null or { Global: false, Logical: false, StoredCrossInt32Key: null }))
        {
            var allFields = pageScope is null ? controlFields :
                pageScope.AdditionalTargets.Select(scope => scope.Target).Prepend(pageScope.Target).Concat(controlFields);
            var syntax = FixedConditionPlan.Compile(string.Join(" AND ", allFields.Select(column => column.ColumnName)
                .Distinct(StringComparer.Ordinal).Select(name => name + "=@parentId")), declared);
            return MultiTargetParentScope.CompileListPage(catalog, target, syntax.Terms) is { Global: false, Logical: false } parent
                ? (parent, null)
                : throw new InvalidOperationException("功能表的 List 父字段须绑定同一个项目内普通父表。");
        }
        return (pageScope, null);
    }

    /// <summary>候选附带已发布的后续单值关系，页面和输出范围由生成器指定。</summary>
    public static NonRedundantReadPlan CompileGlobalCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileGlobalCandidate(metadata,tableId,pageId,outputs,dependencies,
            deferCascadeNames:false,singleTargets:singleTargets));

    /// <summary>共用级联的下拉只读取已证明的全局字典名称及发布页的物理筛选副本。</summary>
    public static NonRedundantReadPlan CompileGlobalStoredCascadeDictionary(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileGlobalCandidate(metadata,tableId,pageId,outputs,dependencies,
            deferCascadeNames:false,singleTargets:singleTargets,storedCascadeDictionary:true));

    /// <summary>已发布全局页面投影的树路径由生成服务补齐，固定查询依赖仍在SQL中执行。</summary>
    public static NonRedundantReadPlan CompileGlobalPage(MetadataCatalog metadata,string tableId,string pageId,IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>
        CompileGlobalPage(metadata,tableId,pageId,outputs,dependencies,null);

    /// <summary>直接选择页和关联候选使用同一单值关系范围。</summary>
    public static NonRedundantReadPlan CompileGlobalPage(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileGlobalCandidate(metadata,tableId,pageId,outputs,dependencies,
            deferCascadeNames:true,singleTargets:singleTargets));

    /// <summary>生成的项目内 R1 单值候选使用物理投影和项目范围，保留独立的数据库适配入口。</summary>
    public static NonRedundantReadPlan CompilePhysicalRelation(MetadataCatalog metadata, string tableId, IReadOnlyList<string> outputs,
        IReadOnlyList<string>? dependencies = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.DatabaseProvider switch
        {
            "mysql" => new(MySqlNonRedundantReadCompiler.CompilePhysicalRelation(metadata, tableId, outputs, dependencies)),
            _ => throw new NotSupportedException("该数据库尚未完成项目内物理候选读取适配。")
        };
    }

    /// <summary>物理候选的固定范围可以引用生成时已证明的冗余父键。</summary>
    public static NonRedundantReadPlan CompilePhysicalRelation(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,
        IReadOnlyList<string>? dependencies,IReadOnlyList<RedundantSharedParentPlan> parents)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(parents);
        return metadata.DatabaseProvider switch
        {
            "mysql"=>new(MySqlNonRedundantReadCompiler.CompilePhysicalRelation(metadata,tableId,outputs,dependencies,parents)),
            _=>throw new NotSupportedException("该数据库尚未完成项目内物理候选读取适配。")
        };
    }

    /// <summary>冗余字典的固定候选可以使用已发布的物理自树键过滤。</summary>
    public static NonRedundantReadPlan CompilePhysicalSingleTreeRelation(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>
        new(MySqlNonRedundantReadCompiler.CompilePhysicalSingleTreeRelation(metadata,tableId,pageId,outputs,dependencies));

    /// <summary>判断物理外键槽是否属于已声明共享逻辑字段；名称和祖先ID使用同一组存储证明。</summary>
    public static SharedCrossTableSparseSelection? SharedExactGroup(MetadataCatalog metadata,TableMetadata table,string field)=>
        SharedCrossTableSparseSelection.CompileAll(table,metadata.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
            .SingleOrDefault(group=>group.Slots.Any(slot=>slot.ColumnName==field||slot.ColumnName[..^3]+"_name"==field));

    /// <summary>识别已声明独立链的逻辑精确字段，避免用原始空祖先或不可见末端授权。</summary>
    public static CrossTableSparseSelection? IndependentCrossExact(MetadataCatalog metadata,TableMetadata table,string field)=>
        IndependentCrossExact(metadata,table,field,null);

    /// <summary>全局逻辑匹配只开放实际发布的精确单选，附件等原调用保持普通实体边界。</summary>
    public static CrossTableSparseSelection? IndependentCrossExact(MetadataCatalog metadata,TableMetadata table,string field,PageMetadata? page)
    {
        if(table.IsRongyu!=0||GlobalCrossTableTarget.Declared(table)&&
            (page is null||!GlobalCrossTableTarget.DeclaresExactPage(table,page)||
                field!=ExactDataManageValues.Field(page.Extra["exactDataManageMatchField"].ToString())))return null;
        var columns=metadata.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        var members=SharedCrossTableSparseSelection.CompileAll(table,columns).SelectMany(group=>group.Branches)
            .Select(branch=>branch.SourceColumnId).ToHashSet(StringComparer.Ordinal);
        return columns.Where(column=>column.ControlKind=="CascadeTree"&&!members.Contains(column.Id)&&
                CrossTableStorageColumns.ContainsPathField(column,field))
            .Select(column=>CrossTableSparseSelection.Compile(table,column.Id,columns)).SingleOrDefault();
    }

    /// <summary>只编译独立级联范围列及其固定候选路径，启动前核验生成与文件读使用同一逻辑值。</summary>
    public static NonRedundantReadPlan CompileCrossExactMatch(MetadataCatalog metadata,string tableId,string field,IReadOnlyList<NonRedundantCrossTableScope> bindings)
    {
        var plan=CompileWithCrossTables(metadata,tableId,[field],bindings);
        _=ExactDataManageSql.CrossExpression(plan.MySql,field);
        return plan;
    }

    /// <summary>只编译当前权限列及共享同伴需要的固定路径，避免把无关显示字段加入写前锁定。</summary>
    public static NonRedundantReadPlan CompileSharedExactMatch(MetadataCatalog metadata,string tableId,string field,IReadOnlyList<NonRedundantCrossTableScope> bindings)
    {
        var plan=CompileWithCrossTables(metadata,tableId,[field],bindings);
        _=plan.MySql.SharedExactExpression(field);
        return plan;
    }

    /// <summary>规则记录专用：物理根实体输出与逻辑筛选/派生值分开，仍使用同一固定SQL及范围。</summary>
    public static NonRedundantReadPlan CompileRuleRecord(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,IReadOnlyList<string> storageOutputs,IReadOnlyList<NonRedundantCrossTableScope> crossTables,IReadOnlyList<string>? dependencies=null,bool deferCascadeNames=false,IReadOnlyList<string>? logicalOutputs=null) =>
        CompileRuleRecord(metadata,tableId,outputs,storageOutputs,crossTables,dependencies,deferCascadeNames,logicalOutputs,null);

    /// <summary>旧调用继续按其已冻结的单值目标生成规则记录。</summary>
    public static NonRedundantReadPlan CompileRuleRecord(MetadataCatalog metadata,string tableId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> storageOutputs,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<string>? dependencies,bool deferCascadeNames,IReadOnlyList<string>? logicalOutputs,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        CompileRuleRecord(metadata,tableId,outputs,storageOutputs,crossTables,dependencies,deferCascadeNames,logicalOutputs,singleTargets,null);

    /// <summary>规则使用业务页冻结的单值及多值范围，同时保留实体真实根存储。</summary>
    public static NonRedundantReadPlan CompileRuleRecord(MetadataCatalog metadata,string tableId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> storageOutputs,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<string>? dependencies,bool deferCascadeNames,IReadOnlyList<string>? logicalOutputs,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets,IReadOnlyList<NonRedundantMultiTargetScope>? multiTargets)=>
        CompileRuleRecord(metadata,tableId,outputs,storageOutputs,crossTables,dependencies,deferCascadeNames,logicalOutputs,singleTargets,multiTargets,null);

    /// <summary>按钮与只读规则沿用业务页发布的自树名称和账号范围。</summary>
    public static NonRedundantReadPlan CompileRuleRecord(MetadataCatalog metadata,string tableId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> storageOutputs,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<string>? dependencies,bool deferCascadeNames,IReadOnlyList<string>? logicalOutputs,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets,IReadOnlyList<NonRedundantMultiTargetScope>? multiTargets,
        string? selfTreePageId)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.DatabaseProvider switch
        {
            "mysql"=>new(MySqlNonRedundantReadCompiler.CompileRuleRecord(metadata,tableId,outputs,storageOutputs,
                crossTables,dependencies,deferCascadeNames,logicalOutputs,singleTargets,multiTargets,selfTreePageId)),
            _=>throw new NotSupportedException("该数据库尚未完成规则记录读取适配。")
        };
    }
    /// <summary>附件精确联接取实际发布页的目标范围，投影仍保留根记录的真实稀疏存储。</summary>
    public static NonRedundantReadPlan CompilePublishedJoinRecord(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> storageOutputs,IReadOnlyList<NonRedundantCrossTableScope> crossTables,
        IReadOnlyList<string> dependencies)=>
        metadata.DatabaseProvider=="mysql"?new(MySqlNonRedundantReadCompiler.CompilePublishedJoinRecord(
            metadata,tableId,pageId,outputs,storageOutputs,crossTables,dependencies)):
            throw new NotSupportedException("该数据库尚未完成发布联接记录读取。");

    /// <summary>跨表逻辑读取须显式传入冻结目标页范围；保留原Compile签名及无绑定门禁。</summary>
    public static NonRedundantReadPlan CompileWithCrossTables(MetadataCatalog metadata,string tableId,IReadOnlyList<string> outputs,IReadOnlyList<NonRedundantCrossTableScope> crossTables,IReadOnlyList<string>? dependencies=null,bool deferCascadeNames=false)
    {
        ArgumentNullException.ThrowIfNull(metadata);ArgumentNullException.ThrowIfNull(crossTables);
        return metadata.DatabaseProvider switch{"mysql"=>new(MySqlNonRedundantReadCompiler.CompileWithCrossTables(metadata,tableId,outputs,crossTables,dependencies,deferCascadeNames)),_=>throw new NotSupportedException("该数据库尚未完成固定非冗余读取适配。")};
    }
    /// <summary>附件等固定入口只证明记录是否满足条件，不将路径或其他业务字段对外投影。</summary>
    public static NonRedundantReadPlan CompileCrossPageMembership(MetadataCatalog metadata,TableMetadata table,PageMetadata page,
        IReadOnlyList<string> conditionFields,IReadOnlySet<string> crossFields)=>
        CompilePageMembership(metadata,table,page,conditionFields,crossFields,new HashSet<string>(StringComparer.Ordinal));

    /// <summary>发布附件记录范围时复用已证明的跨表路径和自树叶名。</summary>
    public static NonRedundantReadPlan CompilePageMembership(MetadataCatalog metadata,TableMetadata table,PageMetadata page,
        IReadOnlyList<string> conditionFields,IReadOnlySet<string> crossFields,IReadOnlySet<string> selfTreeFields)=>
        CompilePageMembership(metadata,table,page,conditionFields,crossFields,selfTreeFields,["id"],[]);

    /// <summary>关系候选可在同一逻辑页面范围中读取固定的名称和排序字段。</summary>
    public static NonRedundantReadPlan CompilePageMembership(MetadataCatalog metadata,TableMetadata table,PageMetadata page,
        IReadOnlyList<string> conditionFields,IReadOnlySet<string> crossFields,IReadOnlySet<string> selfTreeFields,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>
        CompilePageMembership(metadata,table,page,conditionFields,crossFields,selfTreeFields,outputs,dependencies,null);

    /// <summary>逻辑候选的行范围和派生名称分别使用同一发布目录中的已固定关系。</summary>
    public static NonRedundantReadPlan CompilePageMembership(MetadataCatalog metadata,TableMetadata table,PageMetadata page,
        IReadOnlyList<string> conditionFields,IReadOnlySet<string> crossFields,IReadOnlySet<string> selfTreeFields,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        metadata.DatabaseProvider switch
        {
            "mysql"=>new(MySqlNonRedundantReadCompiler.CompilePageMembership(metadata,table,page,conditionFields,crossFields,selfTreeFields,outputs,dependencies,singleTargets)),
            _=>throw new NotSupportedException("该数据库尚未完成逻辑页面范围适配。")
        };

    /// <summary>候选范围由完整已发布页面固定，调用方只能提供业务身份与原候选筛选。</summary>
    public static NonRedundantReadPlan CompileCrossPageCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies));

    /// <summary>全局独立选择页可同时返回已证明的其它级联显示列；范围条件仍只读取实际依赖路径。</summary>
    public static NonRedundantReadPlan CompileCrossPageCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,bindings));

    /// <summary>逻辑父候选在实际父范围内按已固定的多段关系读取名称。</summary>
    public static NonRedundantReadPlan CompileCrossPageCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope>? bindings,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            bindings,singleTargets:singleTargets));

    /// <summary>自树字典页的显式项目条件与跨表层位同时执行。普通全局跨表候选继续使用原范围。</summary>
    public static NonRedundantReadPlan CompileSelfTreePageCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            singleTargets:singleTargets,selfTreeCandidate:true));

    /// <summary>跨表层候选沿实际字典页执行完整逻辑条件，并绑定该层明确声明的项目范围。</summary>
    public static NonRedundantReadPlan CompileCrossLevelCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope>? bindings=null,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,bindings,
            singleTargets:singleTargets,crossLevelCandidate:true));

    /// <summary>项目内单选沿发布页合并逻辑父级与精确匹配字段，授权集合由宿主提供。</summary>
    public static NonRedundantReadPlan CompileExactSingleParentCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope>? bindings,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        CompileExactSingleParentCandidate(metadata,tableId,pageId,outputs,dependencies,bindings,singleTargets,null);

    /// <summary>选档附加条件只扩充目标计划的字段，授权和值仍由已核验的调用方绑定。</summary>
    public static NonRedundantReadPlan CompileExactSingleParentCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope>? bindings,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets,IReadOnlyList<string>? listFields)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            bindings,listFields:listFields,singleTargets:singleTargets,exactSingleParent:true));

    /// <summary>功能表复选从实际发布的逻辑父级读取，精确授权集合由生成的入口指定。</summary>
    public static NonRedundantReadPlan CompileExactCheckboxParentCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            bindings,singleTargets:singleTargets,exactCheckboxParent:true));

    /// <summary>全局独立多选的分页、统计和已选回读共用实际账号与物理父范围。</summary>
    public static NonRedundantReadPlan CompileGlobalAccountMultiPage(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings)=>
        CompileGlobalAccountMultiPage(metadata,tableId,pageId,outputs,dependencies,bindings,null);

    /// <summary>全局账号父页的候选输出继续沿已发布单值范围读取。</summary>
    public static NonRedundantReadPlan CompileGlobalAccountMultiPage(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            bindings,accountParentPageType:"2",singleTargets:singleTargets));

    /// <summary>保留已生成的账号父范围入口，同页条件交给固定单选编译。</summary>
    public static NonRedundantReadPlan CompileGlobalAccountSinglePage(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings)=>
        CompileGlobalSingleParentPage(metadata,tableId,pageId,outputs,dependencies,bindings);

    /// <summary>全局独立单选同时核验发布的父范围及该页的账号或级联条件。</summary>
    public static NonRedundantReadPlan CompileGlobalSingleParentPage(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings)=>
        CompileGlobalSingleParentPage(metadata,tableId,pageId,outputs,dependencies,bindings,null);

    /// <summary>独立单选的详情及导出也采用同一派生名称范围。</summary>
    public static NonRedundantReadPlan CompileGlobalSingleParentPage(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantCrossTableScope> bindings,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)
    {
        // 业务字典页保留原角色；实际发布的父条件决定候选范围，项目条件独立处理。
        var table=metadata.ConfigTables.Single(item=>item.Id==tableId);
        var page=metadata.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        var role=GlobalCrossTableTarget.IsListParentPage(metadata,table,page)||
            GlobalSingleRelationTarget.HasExplicitListReference(metadata,table,page)&&
            GlobalCrossTableTarget.PublishedListPhysicalParent(metadata,table,page) is not null
            ?page.Extra.GetValueOrDefault("type").ToString():"1";
        return new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            bindings,accountParentPageType:role,singleTargets:singleTargets));
    }

    /// <summary>全局下拉仅登记附加条件依赖，发布页范围和全局资格仍从原元数据读取。</summary>
    public static NonRedundantReadPlan CompileGlobalListCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> fields,IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>
        CompileGlobalListCandidate(metadata,tableId,pageId,fields,outputs,dependencies,null);

    /// <summary>附加逻辑筛选和多段名称的范围由同一候选计划执行。</summary>
    public static NonRedundantReadPlan CompileGlobalListCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> fields,IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
            listFields:fields,singleTargets:singleTargets));

    /// <summary>匹配计划只编译必要单值路径，并验证最终物理值，不能借别名匹配凭据或文件数组。</summary>
    public static NonRedundantReadPlan CompileMatch(MetadataCatalog metadata,string tableId,string field)=>metadata.DatabaseProvider switch
    {"mysql"=>new(MySqlNonRedundantReadCompiler.CompileMatch(metadata,tableId,field)),_=>throw new NotSupportedException("该数据库尚未完成固定匹配读取适配。")};

    /// <summary>仅为真实发布页编译自树精确叶名，完整祖先可见性与固定页面条件沿用同一读计划。</summary>
    public static NonRedundantReadPlan CompileSelfTreeExactMatch(MetadataCatalog metadata,string tableId,string pageId)
    {
        var table=metadata.ConfigTables.Single(item=>item.Id==tableId);
        var page=metadata.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        var field=ExactDataManageValues.Field(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString());
        var columns=RelationStorageColumns.Expand(table,metadata.ConfigColumns.Where(item=>item.ConfigTableId==tableId));
        if(!MySqlNonRedundantReadCompiler.HasPublishedSelfTreeExact(metadata,table,page,columns))
            throw new NotSupportedException("自树精确范围必须绑定本项目普通实体实际发布的叶名。");
        return CompilePageMembership(metadata,table,page,[field],new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal){field},[field],[field]);
    }

    /// <summary>多值显示名称复用单值路径证明，另支持原生 TIME，不扩大精确数据管理的键类型。</summary>
    public static NonRedundantReadPlan CompileMultiLabel(MetadataCatalog metadata,string tableId,string field)=>metadata.DatabaseProvider switch
    {"mysql"=>new(MySqlNonRedundantReadCompiler.CompileMultiLabel(metadata,tableId,field)),_=>throw new NotSupportedException("该数据库尚未完成固定名称读取适配。")};
    /// <summary>多值名称与候选条件、排序依赖一并冻结。</summary>
    public static NonRedundantReadPlan CompileMultiLabel(MetadataCatalog metadata,string tableId,string field,IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>metadata.DatabaseProvider switch
    {"mysql"=>new(MySqlNonRedundantReadCompiler.CompileMultiLabel(metadata,tableId,field,outputs,dependencies)),_=>throw new NotSupportedException("该数据库尚未完成固定名称读取适配。")};

    /// <summary>多值候选沿实际发布页固定中间单值范围。</summary>
    public static NonRedundantReadPlan CompileMultiLabel(MetadataCatalog metadata,string tableId,string field,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        singleTargets is null||singleTargets.Count==0?CompileMultiLabel(metadata,tableId,field,outputs,dependencies):
            new(MySqlNonRedundantReadCompiler.CompileMultiLabel(metadata,tableId,field,outputs,dependencies,singleTargets));

    /// <summary>生成和传播按表级多值定义识别固定逻辑目标页。</summary>
    /// <summary>确认页面由已发布的原数据库复选引用。</summary>
    public static bool IsPublishedCheckboxTarget(MetadataCatalog metadata,TableMetadata target,string pageId)=>
        MySqlNonRedundantReadCompiler.IsPublishedCheckboxTarget(metadata,target,pageId);

    /// <summary>确认该固定页面确实被多选或复选字段引用。</summary>
    public static bool IsScopedMultiTarget(MetadataCatalog metadata,TableMetadata target,string pageId)=>
        MySqlNonRedundantReadCompiler.IsScopedMultiTarget(metadata,target,pageId);

    /// <summary>只识别实际有多选引用的固定目标页，用于该页精确权限与自树的组合证明。</summary>
    public static bool IsScopedMultiSelectTarget(MetadataCatalog metadata,TableMetadata target,string pageId)=>
        MySqlNonRedundantReadCompiler.IsScopedMultiTarget(metadata,target,pageId,selectOnly:true);

    /// <summary>原 ORM 候选页与固定名称计划按同一规范文本父键比较，字段和值不作为请求 SQL。</summary>
    public static FreeSql.ISelect<T> ApplyTextParent<T>(FreeSql.ISelect<T> query,DatabaseSession session,string field,string parentId)
        where T:class=>ApplyTextParent(query,session,field,parentId,businessKey:false);

    /// <summary>已发布的文本业务键保留原字符串，原数字父键仍使用规范校验。</summary>
    public static FreeSql.ISelect<T> ApplyTextParent<T>(FreeSql.ISelect<T> query,DatabaseSession session,string field,string parentId,bool businessKey)
        where T:class
    {
        if(session.Provider.Name!="mysql")throw new NotSupportedException("文本父键比较尚未完成该数据库适配。");
        var parent=FixedReadFilter.RequireTextParent(parentId,businessKey);
        var column=session.Provider.QuoteIdentifier("a")+"."+session.Provider.QuoteIdentifier(field);
        var parameter="mt_parent_"+field;
        return query.As("a").Where("BINARY ("+column+")=BINARY "+session.Provider.ParameterPlaceholder(parameter),
            new Dictionary<string,object?>{{parameter,parent}});
    }

    /// <summary>原数据库复选可绑定同项目普通字典的物理账号等值范围。</summary>
    public static bool IsProjectStoredCheckboxAccountPage(MetadataCatalog metadata,TableMetadata target,PageMetadata page)=>
        MySqlNonRedundantReadCompiler.IsProjectFixedMultiPage(metadata,target,page,checkboxAccount:true,
            requireCheckboxAccount:true);

    /// <summary>项目内显式复选页的固定条件可以仅有物理常量，也可以叠加原账号范围。</summary>
    public static bool IsProjectStoredCheckboxPage(MetadataCatalog metadata,TableMetadata target,PageMetadata page)=>
        MySqlNonRedundantReadCompiler.IsProjectFixedMultiPage(metadata,target,page,checkboxAccount:true);

    /// <summary>原多选可绑定只受当前项目限制的冗余候选页。</summary>
    public static bool IsProjectOnlyStoredMultiSelectPage(MetadataCatalog metadata,TableMetadata target,PageMetadata page)=>
        MySqlNonRedundantReadCompiler.IsProjectOnlyStoredMultiSelectPage(metadata,target,page);

    /// <summary>从已发布的冗余字典页取得真实 INT 业务父键及所有物理父列。</summary>
    public static MultiTargetParentScope? CompileProjectStoredInt32Parent(MetadataCatalog metadata,TableMetadata target,PageMetadata page,
        bool allowGlobalParent=false)=>
        MySqlNonRedundantReadCompiler.ProjectStoredInt32Parent(metadata,target,page,allowGlobalParent:allowGlobalParent);

    /// <summary>实际绑定的项目内多选字典可把物理常量和父键纳入名称及匹配计划。</summary>
    public static bool IsProjectFixedMultiSelectTarget(MetadataCatalog metadata,TableMetadata target,PageMetadata page)=>
        page.Extra.GetValueOrDefault("type").ToString()=="2"&&IsScopedMultiSelectTarget(metadata,target,page.Id)&&
        MySqlNonRedundantReadCompiler.IsProjectFixedMultiPage(metadata,target,page);

    /// <summary>原多选候选页可用精确匹配和多个物理全局父字段，实体名称缓存另行验证。</summary>
    public static bool IsProjectStoredExactMultiGlobalParent(MetadataCatalog metadata,TableMetadata target,PageMetadata page)=>
        MySqlNonRedundantReadCompiler.IsProjectStoredExactMultiGlobalParent(metadata,target,page);

    /// <summary>精确复选的物理全局父字段由项目内的实际字典页声明。</summary>
    public static bool IsProjectExactCheckboxGlobalParent(MetadataCatalog metadata,TableMetadata target,PageMetadata page)=>
        MySqlNonRedundantReadCompiler.IsProjectExactCheckboxGlobalParent(metadata,target,page);

    public static bool HasScopedMultiPage(MetadataCatalog metadata,TableMetadata target,ColumnMetadata relation)=>
        MySqlNonRedundantReadCompiler.MultiTargetLogicalPage(metadata,target,relation) is not null;

    /// <summary>多值控件显式绑定的目标页在读取计划内冻结逻辑条件。</summary>
    /// <summary>由已发布目标页的实际逻辑层编译绑定全局父的ID校验。</summary>
    public static NonRedundantReadPlan CompileMultiGlobalParent(MetadataCatalog metadata,string tableId,string pageId)=>
        new(MySqlNonRedundantReadCompiler.CompileMultiGlobalParent(metadata,tableId,pageId));

    /// <summary>附件按 List 实际来源字段要求完整附加条件，无法绑定时拒绝发布。</summary>
    public static NonRedundantReadPlan CompileMultiGlobalParent(MetadataCatalog metadata,string tableId,string pageId,string requiredListColumnId)=>
        new(MySqlNonRedundantReadCompiler.CompileMultiGlobalParent(metadata,tableId,pageId,requiredListColumnId));

    /// <summary>已有来源记录按当前页发布的物理下拉字段及真实表单列校验父范围。</summary>
    public static GlobalListParentRecordPlan CompileRecordGlobalListParent(MetadataCatalog metadata,string tableId,string pageId,string columnId)=>
        MySqlNonRedundantReadCompiler.CompileRecordGlobalListParent(metadata,tableId,pageId,columnId);

    /// <summary>生成预检和附件仅使用能够接收真实目标页授权的独立 List 父计划。</summary>
    public static GlobalExactListParentPlan? CompileExactGlobalListParent(MetadataCatalog metadata,string tableId,string pageId,string? columnId=null)=>
        MySqlNonRedundantReadCompiler.CompileExactGlobalListParent(metadata,tableId,pageId,columnId);

    /// <summary>控件独有的全局父字段不改变实际字典页的查询条件。</summary>
    public static NonRedundantReadPlan CompileControlGlobalParent(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> fieldIds)=>new(MySqlNonRedundantReadCompiler.CompileControlGlobalParent(metadata,tableId,pageId,fieldIds));

    /// <summary>返回固定的控件父范围和发布页，生成目录仅保留相关页面。</summary>
    public static (MultiTargetParentScope Scope,PageMetadata Page) ResolveControlGlobalParent(
        MetadataCatalog metadata,string tableId,string pageId,IReadOnlyList<string> fieldIds)=>
        MySqlNonRedundantReadCompiler.ResolveControlGlobalParent(metadata,tableId,pageId,fieldIds);

    /// <summary>比较实际全局父的页面身份，目标页不同时仍可复用已证明的同一父范围。</summary>
    public static string MultiGlobalParentPageId(MetadataCatalog metadata,string tableId,string pageId)=>
        CompileExactGlobalListParent(metadata,tableId,pageId)?.PageId??
        MySqlNonRedundantReadCompiler.PublishedMultiGlobalParent(metadata,tableId,pageId).Page.Id;

    /// <summary>原 List 附加父字段沿目标页真实全局父范围验证发布身份。</summary>
    public static void RequireAdditionalGlobalParentTargets(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<MultiTargetParentScope> additional)=>
        MySqlNonRedundantReadCompiler.RequireAdditionalGlobalParentTargets(metadata,tableId,pageId,additional);

    /// <summary>同一全局父记录的来源字段和目标字段必须使用同一个实际发布父页。</summary>
    public static void RequireCompoundGlobalSourceParent(MetadataCatalog metadata,string tableId,string pageId,MultiSourceParent source)=>
        MySqlNonRedundantReadCompiler.RequireCompoundGlobalSourceParent(metadata,tableId,pageId,source);

    public static NonRedundantReadPlan CompileScopedMultiLabel(MetadataCatalog metadata,string tableId,string pageId,string field,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies)=>
        CompileScopedMultiLabel(metadata,tableId,pageId,field,outputs,dependencies,null);

    /// <summary>核对同项目的默认与备用字典是否可以共用级联名称副本。</summary>
    public static bool ShareProjectMultiCrossName(MetadataCatalog metadata, TableMetadata target, PageMetadata baseline,
        PageMetadata alternate, string field) =>
        MySqlNonRedundantReadCompiler.ShareProjectMultiCrossName(metadata, target, baseline, alternate, field);

    /// <summary>目标自身的逻辑范围和中间单值范围同时固定。</summary>
    public static NonRedundantReadPlan CompileScopedMultiLabel(MetadataCatalog metadata,string tableId,string pageId,string field,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets)=>
        new(MySqlNonRedundantReadCompiler.CompileScopedMultiLabel(metadata,tableId,pageId,field,outputs,dependencies,singleTargets));

    /// <summary>复选的真实目标页允许同父多范围，精确授权仍由生成服务绑定。</summary>
    public static NonRedundantReadPlan CompileScopedCheckboxLabel(MetadataCatalog metadata,string tableId,string pageId,string field,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,bool exact,
        IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)=>
        new(MySqlNonRedundantReadCompiler.CompileScopedMultiLabel(metadata,tableId,pageId,field,outputs,dependencies,
            singleTargets,exactMultiSelection:exact,storedExactCheckbox:true,allowLiteralMultiScope:true));

    /// <summary>保留全局复选名称的实际内层页，精简目录据此重建相同候选与回显范围。</summary>
    public static IReadOnlySet<string> PublishedGlobalCheckboxNamePages(MetadataCatalog metadata,string tableId,string pageId,string field)
        =>PublishedCheckboxNamePages(metadata,tableId,pageId,field);

    /// <summary>沿实际复选名称计划取得级联内层字典页，包括固定项目字典。</summary>
    public static IReadOnlySet<string> PublishedCheckboxNamePages(MetadataCatalog metadata,string tableId,string pageId,string field)
    {
        var table=metadata.ConfigTables.Single(item=>item.Id==tableId);
        var page=metadata.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        return CompileScopedCheckboxLabel(metadata,tableId,pageId,field,["id",field],[],
            GlobalCrossTableTarget.DeclaresExactPage(table,page)).MySql.CascadeLabelPages;
    }

    /// <summary>Excel 附加条件以宿主发布的逻辑表达式匹配，绑定值仍由真实导入上下文提供。</summary>
    public static NonRedundantReadPlan CompileMultiImportLabel(MetadataCatalog metadata,string tableId,string pageId,string field,
        IReadOnlyList<string> conditionFields,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)=>
        new(MySqlNonRedundantReadCompiler.CompileScopedMultiLabel(metadata,tableId,pageId,field,
            field=="id"?["id"]:["id",field],[],singleTargets,conditionFields));

    /// <summary>多选当前读取保留实际发布页的逻辑范围和精确匹配依赖，由服务绑定当前账号权限。</summary>
    public static NonRedundantReadPlan CompileExactMultiLabel(MetadataCatalog metadata,string tableId,string pageId,string field,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null,
        IReadOnlyList<string>? conditionFields=null)
    {
        var table=metadata.ConfigTables.Single(item=>item.Id==tableId);
        var page=metadata.ConfigPages.Single(item=>item.Id==pageId&&item.ConfigTableId==tableId);
        // 冗余父范围使用多值当前读，保留实际父锁和每个物理父字段。
        if(GlobalCrossTableTarget.DeclaresExactMulti(table,page)&&
            GlobalCrossTableTarget.StoredMultiParent(metadata,table,page,allowExact:true) is null)
            return CompileGlobalExactSingleCandidate(metadata,tableId,pageId,outputs,dependencies,singleTargets,null,
                (conditionFields??[]).Append(field).Distinct(StringComparer.Ordinal).ToArray());
        return new(MySqlNonRedundantReadCompiler.CompileScopedMultiLabel(metadata,tableId,pageId,field,outputs,dependencies,
            singleTargets,conditionFields,exactMultiSelection:true));
    }

    /// <summary>全局单选的结构按实际页面证明，调用端按本次授权追加类型化精确筛选。</summary>
    public static NonRedundantReadPlan CompileGlobalExactSingleCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)=>
        CompileGlobalExactSingleCandidate(metadata,tableId,pageId,outputs,dependencies,singleTargets,null,null);

    /// <summary>同一候选保留实际父范围及附加级联字段，角色值和选档条件分别由请求绑定。</summary>
    public static NonRedundantReadPlan CompileGlobalExactSingleCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets,
        IReadOnlyList<NonRedundantCrossTableScope>? bindings,IReadOnlyList<string>? listFields)=>
        CompileGlobalExactSingleCandidate(metadata,tableId,pageId,outputs,dependencies,singleTargets,bindings,listFields,projectBusinessRows:false);

    /// <summary>业务行计划由生成器明确指定，并将实际项目归属固定在 SQL 内。</summary>
    public static NonRedundantReadPlan CompileGlobalExactSingleCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets,
        IReadOnlyList<NonRedundantCrossTableScope>? bindings,IReadOnlyList<string>? listFields,bool projectBusinessRows)=>
        CompileGlobalExactSingleCandidate(metadata,tableId,pageId,outputs,dependencies,singleTargets,bindings,listFields,projectBusinessRows,null);

    /// <summary>业务行的多值投影与固定项目、精确条件及当前页字典绑定一并编译。</summary>
    public static NonRedundantReadPlan CompileGlobalExactSingleCandidate(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets,
        IReadOnlyList<NonRedundantCrossTableScope>? bindings,IReadOnlyList<string>? listFields,bool projectBusinessRows,
        IReadOnlyList<NonRedundantMultiTargetScope>? multiTargets)=>
        projectBusinessRows||metadata.ConfigTables.Single(table=>table.Id==tableId).IsRongyu==0
            ?new(MySqlNonRedundantReadCompiler.CompileCrossPageCandidate(metadata,tableId,pageId,outputs,dependencies,
                bindings,listFields:listFields,singleTargets:singleTargets,globalExactSingle:true,projectBusinessRows:projectBusinessRows,
                multiTargets:multiTargets))
            :new(MySqlNonRedundantReadCompiler.CompileGlobalCandidate(metadata,tableId,pageId,outputs,dependencies,
                deferCascadeNames:false,singleTargets:singleTargets,exactSingleCandidate:true));

    /// <summary>写入前的关联校验锁定实际发布的精确联接或级联路径，外层校验父键和页面条件。</summary>
    public static NonRedundantReadPlan CompileGlobalExactSingleMatch(MetadataCatalog metadata,string tableId,string pageId,
        string field,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)=>
        new(MySqlNonRedundantReadCompiler.CompileGlobalExactSingleMatch(metadata,tableId,pageId,field,singleTargets));

    /// <summary>非冗余单选 Excel 使用实际单选页与同一固定条件编译器。</summary>
    public static NonRedundantReadPlan CompileSingleImportLabel(MetadataCatalog metadata,string tableId,string pageId,string field,
        IReadOnlyList<string> conditionFields,IReadOnlyList<NonRedundantSingleTargetScope>? singleTargets=null)
    {
        // 项目过滤由发布页显式传入。即使根查询已限定项目，也须编译该过滤依赖。
        IReadOnlyList<string> dependencies = metadata.ConfigColumns.Any(column =>
            column.ConfigTableId == tableId && column.ColumnName == "yz_project_id") ? ["yz_project_id"] : [];
        // 按主键显示时，名称列和返回的匹配 ID 是同一列，工作簿读取只需要一个输出。
        return new(MySqlNonRedundantReadCompiler.CompileScopedMultiLabel(metadata,tableId,pageId,field,
            [..new[]{"id",field}.Distinct(StringComparer.OrdinalIgnoreCase)],dependencies,singleTargets,conditionFields,importPageType:"1"));
    }

    /// <summary>冗余单值字典编译已发布的物理父级、名称及固定联接条件副本。</summary>
    public static NonRedundantReadPlan CompileStoredSingleRelation(MetadataCatalog metadata,string tableId,string pageId,
        IReadOnlyList<string> outputs,IReadOnlyList<string> dependencies,IReadOnlyList<string> conditionCaches,
        IReadOnlyList<RedundantSharedParentPlan>? parents=null)
    {
        if(metadata.DatabaseProvider!="mysql")throw new NotSupportedException("当前方言尚未接入冗余单值字典。");
        return new(MySqlNonRedundantReadCompiler.CompileStoredSingleRelation(
            metadata,tableId,pageId,outputs,dependencies,conditionCaches,parents));
    }

    /// <summary>生成及维护按实际发布页核对派生名称的固定单值终点。</summary>
    public static NonRedundantReadPlan CompilePublishedScalarMatch(MetadataCatalog catalog,string tableId,string pageId,string field)
    {
        if(catalog.DatabaseProvider!="mysql")throw new NotSupportedException("该数据库尚未完成实际发布页的固定名称适配。");
        return new(MySqlNonRedundantReadCompiler.CompilePublishedScalarMatch(catalog,tableId,pageId,field));
    }

    /// <summary>实际跨表字典页公开的实时联接，只接受同类型、非凭据的单值物理终点，返回生成目录需保留的表。</summary>
    public static IReadOnlySet<string>? PublishedCrossDerivedProjection(MetadataCatalog catalog,TableMetadata target,
        PageMetadata page,ColumnMetadata value)
    {
        if(target is not {IsRongyu:0,IsView:0,IsFunctionTable:0}||target.YzProjectId!=catalog.YzProjectId||
            page.ConfigTableId!=target.Id||page.YzProjectId!=catalog.YzProjectId||value.ConfigTableId!=target.Id||
            value.IsVirtualColumn!=0||(value.LogicalType!="string"&&!MultiValueLabel.IsTyped(value.LogicalType))||
            ExactDataManageValues.IsSensitiveField(value.ColumnName)||
            MetadataStoragePolicy.ForTable(catalog,target).Kind(value)!=MetadataFieldStorage.Join||
            !catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==value.Id&&
                (field.IsVisibleInGrid()||field.IsVisibleInEdit())))return null;

        try
        {
            var tables=new HashSet<string>(StringComparer.Ordinal);
            var read=MySqlNonRedundantReadCompiler.CompilePublishedScalarMatch(catalog,target.Id,page.Id,value.ColumnName,tables);
            read.RequireScalarLabelOrigin(value.ColumnName);
            return read.Types[value.ColumnName]==value.LogicalType?tables:null;
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>配置、生成和回填按同一发布页确认级联共用下拉的单值名称。</summary>
    public static bool MatchesCrossTableDictionaryList(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,
        TableMetadata target,PageMetadata page,ColumnMetadata name,bool allowMissingSourcePages=false)
    {
        return CrossTableStorageColumns.MatchesDictionaryList(catalog,source,foreign,target,page,name,
            allowMissingSourcePages,ProveProjectField);

        // 固定读取编译器核对实际联接、类型及非凭据终点，配置阶段只检查计划。
        bool ProveProjectField(ColumnMetadata field)
        {
            try
            {
                var read=CompilePublishedScalarMatch(catalog,target.Id,page.Id,field.ColumnName);
                return read.OutputTypes.TryGetValue(field.ColumnName,out var type)&&type==field.LogicalType;
            }
            catch(Exception error) when(error is ArgumentException or NotSupportedException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>生成期取得固定单值名称实际读取的来源物理列；同表其它角色可能形成安全超集，不返回SQL。</summary>
    public static IReadOnlyList<string> CompileSourceDependencies(MetadataCatalog metadata,string tableId,string field)
    {
        var plan=CompileMatch(metadata,tableId,field);return Array.AsReadOnly(plan.MySql.SourceDependencies.ToArray());
    }
    /// <summary>同表级联的写后校验沿实际候选页收集物理依赖，包含下拉表单绑定字段。</summary>
    public static IReadOnlyList<string> CompileSourceDependencies(MetadataCatalog metadata,string tableId,string field,string pageId)
    {
        var plan=CompilePublishedScalarMatch(metadata,tableId,pageId,field);
        return Array.AsReadOnly(plan.MySql.SourceDependencies.ToArray());
    }

    /// <summary>生成期证明固定名称路径是否读到指定实体，不向生成层暴露方言计划或SQL。</summary>
    public static bool MatchReadsTable(MetadataCatalog metadata,string tableId,string field,string referencedTable)=>
        MatchReadsTable(metadata,tableId,field,referencedTable,[]);

    /// <summary>已发布的级联名称使用各段实际页面读取，循环检查沿同一投影及范围依赖。</summary>
    public static bool MatchReadsTable(MetadataCatalog metadata,string tableId,string field,string referencedTable,
        IReadOnlyList<NonRedundantSingleTargetScope> singleTargets)=>
        MatchReadsTable(metadata,tableId,field,referencedTable,singleTargets,null);

    /// <summary>逻辑候选页的循环检查还要计入该页范围读取的实际级联与自树依赖。</summary>
    public static bool MatchReadsTable(MetadataCatalog metadata,string tableId,string field,string referencedTable,
        IReadOnlyList<NonRedundantSingleTargetScope> singleTargets,string? logicalCandidatePageId)
    {
        MetadataValidation.RequireIdentifier(referencedTable);
        var plan=logicalCandidatePageId is not null
            ?CompileCrossPageCandidate(metadata,tableId,logicalCandidatePageId,[field],[],null,singleTargets)
            :singleTargets.Count==0?CompileMatch(metadata,tableId,field):
                CompileProjectRelation(metadata,tableId,[field],[],singleTargets);
        return plan.MySql.PhysicalReferences.Any(reference=>reference.Table==referencedTable);
    }
    /// <summary>只读规则取固定逻辑别名；无独立别名的派生名称继续读取原字段，不接受客户端别名。</summary>
    public static T? RuleValue<T>(NonRedundantReadPlan plan,IReadOnlyDictionary<string,object?> row,string name)
    {
        if(!plan.MySql.Outputs.Contains(name,StringComparer.OrdinalIgnoreCase))throw new InvalidOperationException("逻辑规则字段不属于固定输出。");
        return Value<T>(row,plan.MySql.RuleOutputAliases.TryGetValue(name,out var alias)?alias:name);
    }
    /// <summary>将驱动标量转换为生成属性；空值和长ID保持原类型，不经JSON或浮点中转。</summary>
    public static T? Value<T>(IReadOnlyDictionary<string,object?> row,string name)
    {
        if(!row.TryGetValue(name,out var value))throw new InvalidOperationException("已编译读取未返回声明字段。");
        if(value is null)return default;
        var target=Nullable.GetUnderlyingType(typeof(T))??typeof(T);
        // double在精确类型快捷返回前校验，防止驱动非有限值或文本下溢进入原VO。
        if(target==typeof(double))
        {
            double real;
            if(value is string text)
            {
                if(!Metarill.Core.Contracts.ExactNumericValue.TryDouble(text,out real))throw new InvalidOperationException("非冗余浮点读取必须是有限值，不能溢出或下溢为零。");
            }
            else real=Convert.ToDouble(value,CultureInfo.InvariantCulture);
            if(!double.IsFinite(real))throw new InvalidOperationException("非冗余浮点读取必须是有限值。");
            return (T)(object)real;
        }
        if(value is T exact)return exact;
        if(target==typeof(TimeSpan))return (T)(object)(value is TimeSpan span?span:Metarill.Core.Contracts.SqlTimeValue.ParseText(Convert.ToString(value,CultureInfo.InvariantCulture))!.Value);
        return (T)Convert.ChangeType(value,target,CultureInfo.InvariantCulture);
    }
}

/// <summary>数据库中立的固定读取入口；页面授权和真实父记录检查仍由原生成服务建立。</summary>
public sealed class NonRedundantReader(DatabaseSession session)
{
    private readonly MySqlNonRedundantReader mysql=new(session);
    /// <summary>复用适配层完整范围和参数绑定，不扩展页面输出权限。</summary>
    public Task<FixedReadPage> PageAsync(NonRedundantReadPlan plan,IReadOnlyList<FixedReadFilter> filters,IReadOnlyList<FixedReadOrder> order,int page,int pageSize,CancellationToken token=default,bool unpaged=false,string? projectId=null,FixedConditionSqlPlan? condition=null,bool currentRead=false)=>mysql.ReadPageAsync(plan.MySql,filters,order,page,pageSize,token,unpaged,projectId,condition,currentRead);
    /// <summary>独立标量排序只参与候选的分页明细，计数仍使用原范围。</summary>
    public Task<FixedReadPage> OrderedPageAsync(NonRedundantReadPlan plan, NonRedundantReadPlan sortPlan,
        IReadOnlyList<FixedReadFilter> filters, IReadOnlyList<FixedReadOrder> order, int page, int pageSize,
        CancellationToken token=default, string? projectId=null, FixedConditionSqlPlan? condition=null) =>
        mysql.ReadOrderedAsync(plan.MySql,sortPlan.MySql,filters,order,page,pageSize,token,projectId,true,condition);

    /// <summary>原数组及已选回读复用相同的固定排序，名称与范围继续使用原读计划。</summary>
    public async Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> OrderedRowsAsync(
        NonRedundantReadPlan plan, NonRedundantReadPlan sortPlan, IReadOnlyList<FixedReadFilter> filters,
        IReadOnlyList<FixedReadOrder> order, int limit, CancellationToken token=default, string? projectId=null,
        FixedConditionSqlPlan? condition=null) =>
        (await mysql.ReadOrderedAsync(plan.MySql,sortPlan.MySql,filters,order,1,limit,token,projectId,false,condition)).Records;

    /// <summary>按固定主键集合回读，保留原范围、跨表校验与当前读事务约束。</summary>
    public Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> KeyRowsAsync(NonRedundantReadPlan plan,
        IReadOnlyList<FixedReadFilter> filters, IReadOnlyList<long> keys, CancellationToken token=default,
        string? projectId=null, FixedConditionSqlPlan? condition=null, bool currentRead=false)
        => mysql.ReadKeyRowsAsync(plan.MySql, filters, keys, token, projectId, condition, currentRead);

    /// <summary>在已发布范围内按已编译业务键验证唯一记录，不扩大响应字段。</summary>
    public Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> BusinessKeyRowsAsync(NonRedundantReadPlan plan,
        FixedReadFilter key,CancellationToken token,string projectId,bool currentRead=false) =>
        mysql.ReadBusinessKeyRowsAsync(plan.MySql,key,token,projectId,currentRead);

    /// <summary>有界导出按固定顺序读取原列投影，不发出不需要的COUNT。</summary>
    public Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> RowsAsync(NonRedundantReadPlan plan,IReadOnlyList<FixedReadFilter> filters,IReadOnlyList<FixedReadOrder> order,int limit,CancellationToken token=default,string? projectId=null,FixedConditionSqlPlan? condition=null)=>mysql.ReadRowsAsync(plan.MySql,filters,order,limit,token,projectId,condition);
    /// <summary>写校验沿真实事务锁定固定投影及联接名称，不执行COUNT；旧RowsAsync合同保持。</summary>
    public Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> CurrentRowsAsync(NonRedundantReadPlan plan,IReadOnlyList<FixedReadFilter> filters,IReadOnlyList<FixedReadOrder> order,int limit,CancellationToken token=default,string? projectId=null,FixedConditionSqlPlan? condition=null)=>mysql.ReadCurrentRowsAsync(plan.MySql,filters,order,limit,token,projectId,condition);
    /// <summary>覆盖匹配在当前事务最多返回两条，先锁定将要更新的来源行。</summary>
    public Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> ImportMatchesAsync(NonRedundantReadPlan plan,IReadOnlyList<FixedReadFilter> filters,CancellationToken token=default,string? projectId=null,FixedConditionSqlPlan? condition=null)=>mysql.ReadImportMatchesAsync(plan.MySql,filters,token,projectId,condition);
    /// <summary>保持原跨表候选完整数组，方言层执行无COUNT的固定排序查询。</summary>
    public Task<IReadOnlyList<IReadOnlyDictionary<string,object?>>> AllRowsAsync(NonRedundantReadPlan plan,IReadOnlyList<FixedReadFilter> filters,IReadOnlyList<FixedReadOrder> order,CancellationToken token=default,string? projectId=null,FixedConditionSqlPlan? condition=null)=>mysql.ReadAllRowsAsync(plan.MySql,filters,order,token,projectId,condition);
    /// <summary>统计不会继承分页或排序。</summary>
    public Task<FixedReadStatistics> StatisticsAsync(NonRedundantReadPlan plan,IReadOnlyList<FixedReadFilter> filters,IReadOnlyList<string> sums,CancellationToken token=default,string? projectId=null,FixedConditionSqlPlan? condition=null)=>mysql.ReadStatisticsAsync(plan.MySql,filters,sums,token,projectId,condition);
}
