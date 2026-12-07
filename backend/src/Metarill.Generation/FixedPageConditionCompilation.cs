using System.Collections.ObjectModel;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Core.Security;

namespace Metarill.Generation;

internal sealed record FixedPageCondition(string Definition,FixedConditionPlan Syntax,IReadOnlyDictionary<string,string> Types)
{
    internal IReadOnlySet<string> CrossFields { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    internal IReadOnlySet<string> SelfTreeFields { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    internal IReadOnlySet<string> JoinedFields { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>将原页面AND条件拆成项目／父范围与类型化条件；账号变量始终从已认证身份绑定。</summary>
internal static class FixedPageConditionCompilation
{
    /// <summary>先校验每项类型，跨表层位还须通过生成器的固定逻辑路径证明。</summary>
    internal static (IReadOnlyList<(ColumnModel Column,string Source)> Scopes,FixedPageCondition? Condition) Compile(MetadataCatalog catalog,TableMetadata table,IReadOnlyList<ColumnModel> columns,string definition,PageMetadata? page=null)
    {
        try
        {
            var syntax=FixedConditionPlan.Compile(definition,columns.Select(column=>column.Source.ColumnName));
            var scopes=new List<(ColumnModel Column,string Source)>();var conditions=new List<FixedConditionTerm>();
            foreach(var term in syntax.Terms)
            {
                var variables=term.Values.Where(value=>value.Kind==FixedConditionValueKind.Variable).ToArray();
                if(variables.Length==0){conditions.Add(term);continue;}
                if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||variables.Length!=1)throw Rejected();
                var variable=variables[0].Text;
                if(AccountConditionVariables.IsSupported(variable))
                {
                    var accountColumn=columns.Single(column=>column.Source.ColumnName==term.Field);
                    if(!AccountConditionVariables.IsPageField(variable,term.Field)||!IsAccountColumn(accountColumn))throw Rejected();
                    conditions.Add(term);
                    continue;
                }
                var source=variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase)?"project":variable.Equals("parent_id",StringComparison.OrdinalIgnoreCase)||variable.Equals("parentId",StringComparison.OrdinalIgnoreCase)?"parent":throw Rejected();
                var column=columns.Single(column=>column.Source.ColumnName==term.Field);
                if((column.Source.ColumnName=="yz_project_id")!=(source=="project") &&
                    !(source=="parent"&&LegacyPlatformCommerce.IsContractProjectParent(table,page,column.Source.ColumnName)))throw Rejected();
                scopes.Add((column,source));
            }
            if(conditions.Count==0)return(scopes.AsReadOnly(),null);
            var physical=MetadataStoragePolicy.ForTable(catalog,table);var identity=new TableModel(table,GenerationModel.Pascal(table.TableName),columns,[]);
            var fields=conditions.Select(term=>term.Field).Distinct(StringComparer.Ordinal).ToArray();
            var crossFields=fields.Where(field=>CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,field)).ToHashSet(StringComparer.Ordinal);
            var selfTreeFields=fields.Where(field=>CascadeTreeStorageColumns.IsLogicalNameField(table,columns.Select(column=>column.Source),field)).ToHashSet(StringComparer.Ordinal);
            var joinedFields=page is not null&&table.IsRongyu==0&&columns.Any(column=>
                fields.Contains(column.Source.ColumnName)&&physical.Kind(column.Source)==MetadataFieldStorage.Join)
                ?GlobalCrossTableTarget.Declared(table)?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page):
                    ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page)
                :new HashSet<string>(StringComparer.Ordinal);
            foreach(var field in fields)
            {
                var column=columns.Single(column=>column.Source.ColumnName==field);
                if((!physical.IsPhysical(column.Source)&&!crossFields.Contains(field)&&!selfTreeFields.Contains(field)&&!joinedFields.Contains(field))||column.IsJsonArray||column.Source.LogicalType.Equals("json",StringComparison.OrdinalIgnoreCase)||ManagerCredentialCompilation.IsCredential(identity,column))throw Rejected();
            }
            var conditionDefinition=string.Join(" AND ",conditions.Select(Term));
            var plan=FixedConditionPlan.Compile(conditionDefinition,fields);
            var types=fields.ToDictionary(field=>field,field=>columns.Single(column=>column.Source.ColumnName==field).Source.LogicalType,StringComparer.Ordinal);
            _=FixedConditionSqlPlan.Compile(plan,types);
            return(scopes.AsReadOnly(),new(conditionDefinition,plan,new ReadOnlyDictionary<string,string>(types))
            {CrossFields=crossFields,SelfTreeFields=selfTreeFields,JoinedFields=joinedFields});
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException)
        {throw new InvalidOperationException($"页面WhereSql缺少已证明的固定标量条件：{table.TableName}/{page?.Id}。{error.Message}",error);}
    }
    /// <summary>归属字段必须为真实业务标量；系统项目列、join缓存及凭据不能承担账号范围。</summary>
    internal static bool IsAccountColumn(ColumnModel column) =>
        column.Source.ColumnName!="yz_project_id"&&column.Type is ("string?" or "long" or "long?" or "int?")&&
        !column.IsJsonArray&&column.Source.IsVirtualColumn==0&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")&&
        !ExactDataManageValues.IsSensitiveField(column.Source.ColumnName)&&
        column.Source.ControlKind is not("FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList");

    /// <summary>多选辅助名称在模型准备后才标记为数组，再次核对，不能借普通字符串初始形状接入JSON范围。</summary>
    internal static GenerationModel ValidateFinal(GenerationModel model)
    {
        foreach(var table in model.Tables)foreach(var page in table.Pages)
            if(page.Condition is{} condition)
            {
                if(condition.Syntax.Fields.Any(field=>table.Columns.Single(column=>column.Source.ColumnName==field).IsJsonArray))throw Rejected();
                if(condition.CrossFields.Count>0)
                {
                    var published=CrossTableWriteCompilation.ForService(model,table,page).SelectMany(plan=>plan.Levels)
                        .SelectMany(level=>new[]{level.Id.Source.ColumnName,level.Name.Source.ColumnName})
                        .ToHashSet(StringComparer.Ordinal);
                    if(!condition.CrossFields.IsSubsetOf(published))throw Rejected();
                }
                if(condition.SelfTreeFields.Count>0)
                {
                    var published=NonRedundantReadCompilation.SelfTreeNameQueries(model,table,page)
                        .Select(tree=>CascadeTreeViewRenderer.Name(table,tree.Source)!.Source.ColumnName);
                    if(!condition.SelfTreeFields.IsSubsetOf(published))throw Rejected();
                }
                foreach(var term in condition.Syntax.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)))
                {
                    var column=table.Columns.Single(item=>item.Source.ColumnName==term.Field);
                    if(!IsAccountColumn(column)||condition.CrossFields.Contains(term.Field)||condition.SelfTreeFields.Contains(term.Field)||column.IsManagedCascadeName||NonRedundantCrossParentCompilation.IsSlot(model,table,column))throw Rejected();
                }
            }
        return model;
    }
    /// <summary>按已经解析的节点规范化，字符串中的AND、引号和逗号保持原值，绝不按文本分割SQL。</summary>
    internal static string Term(FixedConditionTerm term)=>term.ToDefinition();
    /// <summary>固定条件只在类型装载时编译，普通请求绑定参数而不解释元数据。</summary>
    internal static string Declaration(PageModel page,string name)
    {
        if(page.Condition is not{} condition)return "";
        return "    /// <summary>发布时固定的页面条件，账号值在真实请求中绑定。</summary>\n"+
            $"    private static readonly Metarill.Data.Queries.FixedConditionSqlPlan {name}={ConditionExpression(condition)};\n";
    }
    /// <summary>固定目标父条件与普通页面条件共用同一生成字面量。</summary>
    internal static string ConditionExpression(FixedPageCondition? condition)=>condition is null?"null":
        $"Metarill.Data.Queries.FixedConditionSqlPlan.Compile(Metarill.Core.Metadata.FixedConditionPlan.Compile({JsonSerializer.Serialize(condition.Definition)},new string[]{{{string.Join(",",condition.Syntax.Fields.Select(field=>JsonSerializer.Serialize(field)))}}}),new Dictionary<string,string>{{{string.Join(",",condition.Types.Select(pair=>"["+JsonSerializer.Serialize(pair.Key)+"]="+JsonSerializer.Serialize(pair.Value)))}}})";
    /// <summary>实体读取和当前锁使用同一固定AND计划，逻辑字段只通过已证明的路径比较。</summary>
    internal static string Apply(PageModel page,string name,string prefix,string? logicalPlan=null,string locking="false")
    {
        if(page.Condition is null)return "";
        if(!HasLogicalFields(page))return $"        query={Bound(page,name)}.ApplyConstants(query,session,{JsonSerializer.Serialize(prefix)});\n";
        if(logicalPlan is null)throw new InvalidOperationException("该入口缺少固定页面条件的逻辑读取计划。");
        return $"        query=NonRedundantCrossTableScopeSql.ApplyCondition(query,session,{logicalPlan},{Bound(page,name)},{JsonSerializer.Serialize(prefix)},actor.ProjectId,{locking});\n";
    }
    internal static bool HasCrossFields(PageModel page)=>page.Condition?.CrossFields.Count>0;
    internal static bool HasSelfTreeFields(PageModel page)=>page.Condition?.SelfTreeFields.Count>0;
    internal static bool HasJoinedFields(PageModel page)=>page.Condition?.JoinedFields.Count>0;
    internal static bool HasLogicalFields(PageModel page)=>HasCrossFields(page)||HasSelfTreeFields(page)||HasJoinedFields(page);
    /// <summary>原多选引用物理全局字典，独立项目条件与账号条件均沿实际发布页绑定。</summary>
    internal static bool HasStoredGlobalMultiScope(TableModel table,PageModel page)
    {
        if(table.Source.IsRongyu!=1)return false;
        if(HasGlobalProjectMultiScope(table,page)||HasStoredGlobalMultiParentScope(table,page))return true;
        if(GlobalCrossTableTarget.DeclaresExactMulti(table.Source,page.Source))
        {
            var syntax=FixedConditionPlan.Compile(page.Source.WhereSql,table.Columns.Select(column=>column.Source.ColumnName));
            return GlobalMultipleRelationTarget.IsStoredExactMultiAccountPage(table.Source,page.Source,syntax)||
                GlobalMultipleRelationTarget.IsProjectPage(table.Source,page.Source,syntax,allowExact:true);
        }
        return page.Scopes.All(scope=>scope.Source=="project")&&page.Condition is {} condition&&!HasLogicalFields(page)&&
            GlobalMultipleRelationTarget.IsStoredAccountPage(table.Source,page.Source,condition.Syntax);
    }

    /// <summary>识别声明实际父键的全局冗余字典，物理发布资格由数据计划复核。</summary>
    internal static bool HasStoredGlobalMultiParentScope(TableModel table,PageModel page)=>
        table.IsGlobal&&table.Source.IsRongyu==1&&!HasLogicalFields(page)&&
        page.Scopes.Any(scope=>scope.Source=="parent")&&
        GlobalMultipleRelationTarget.IsStoredParentPage(table.Source,page.Source,
            FixedConditionPlan.Compile(page.Source.WhereSql,table.Columns.Select(column=>column.Source.ColumnName)),
            checkbox:page.Source.Extra.GetValueOrDefault("type").ToString()!="2",allowExact:true);

    /// <summary>实际单值页须显式绑定项目条件；原下拉绑定的业务页也保留该范围。</summary>
    internal static bool HasGlobalProjectSingleScope(TableModel table,PageModel page)=>
        table.IsGlobal&&page.Scopes.Count>0&&page.Scopes.All(scope=>scope.Source=="project")&&!HasLogicalFields(page)&&
        GlobalCrossTableTarget.IsProjectSinglePage(table.Source,page.Source,
            FixedConditionPlan.Compile(page.Source.WhereSql,table.Columns.Select(column=>column.Source.ColumnName)),allowListPage:true);

    /// <summary>原下拉业务页须明确配置物理父范围，逻辑层位及复选专用字段继续走原入口。</summary>
    internal static bool HasGlobalListParentScope(TableModel table,PageModel page)
    {
        if(!table.IsGlobal||page.Source.Extra.GetValueOrDefault("type").ToString() is not ("" or "0")||
            !page.Scopes.Any(scope=>scope.Source=="parent")||HasLogicalFields(page))return false;
        var columns=table.Columns.Select(column=>column.Source).ToArray();
        var condition=FixedConditionPlan.Compile(page.Source.WhereSql,columns.Select(column=>column.ColumnName));
        return GlobalCrossTableTarget.IsListParentPage(table.Source,page.Source,condition,columns);
    }

    /// <summary>生成模型已校验字段和作用域，再从实际发布页确认当前项目及固定条件。</summary>
    internal static bool HasGlobalProjectMultiScope(TableModel table,PageModel page)=>
        table.IsGlobal&&page.Scopes.Count>0&&page.Scopes.All(scope=>scope.Source=="project")&&!HasLogicalFields(page)&&
        GlobalMultipleRelationTarget.IsProjectPage(table.Source,page.Source,
            FixedConditionPlan.Compile(page.Source.WhereSql,table.Columns.Select(column=>column.Source.ColumnName)));

    /// <summary>多值限定页包含账号、逻辑条件或实际发布的父范围。复选单独处理普通物理页面条件。</summary>
    internal static bool HasMultiTargetScope(GenerationModel model,TableModel table,PageModel page,bool includeProjectFixedScope=true)=>HasLogicalFields(page)||
        HasStoredGlobalMultiScope(table,page)||
        table.Source.IsRongyu==0&&HasGlobalProjectMultiScope(table,page)||
        includeProjectFixedScope&&NonRedundantReads.IsProjectFixedMultiSelectTarget(model.Catalog,table.Source,page.Source)||
        table.Source.IsRongyu==0&&page.Scopes.Any(scope=>scope.Source=="parent"&&
            MultiTargetParentScope.IsCheckboxOnlyParentField(scope.Column.Source))&&
        NonRedundantReads.IsPublishedCheckboxTarget(model.Catalog,table.Source,page.Source.Id)||
        table.Source.IsRongyu==0&&(HasAccountVariables(page)||SelectionPageRenderer.Enabled(page)&&
            page.Scopes.Count(scope=>scope.Source=="parent")>1)||page.Scopes.Any(scope=>
        scope.Source=="parent"&&CrossTableStorageColumns.IsLogicalPathField(table.Source,table.Columns.Select(column=>column.Source),scope.Column.Source.ColumnName))||
        table.Source.IsRongyu==0&&page.Scopes.Any(scope=>scope.Source=="parent"&&
            (table.IsGlobal||model.Tables.Any(parent=>parent.IsGlobal&&parent.Source.Id==scope.Column.Source.LinkConfigTableId)))&&
        NonRedundantReads.IsScopedMultiTarget(model.Catalog,table.Source,page.Source.Id);
    /// <summary>非冗余SQL按已编译表达式绑定相同条件；写后回执明确不传页面筛选。</summary>
    internal static string ReadArgument(PageModel page,bool named=false)=>page.Condition is null?"":", "+(named?"condition: ":"")+Bound(page,"PageCondition"+page.Source.Id);
    /// <summary>只有声明账号变量的页面生成请求绑定，普通静态计划维持原调用。</summary>
    internal static string Bound(PageModel page,string name)=>page.Condition is null?"null":HasAccountVariables(page)?name+".BindAccount(actor)":name;
    internal static bool HasAccountVariables(PageModel page)=>page.Condition?.Syntax.Variables.Count>0;
    /// <summary>无变量的固定筛选可以在写后核验时省略，账号变量单独绑定。</summary>
    internal static bool HasLiteralFilters(PageModel page)=>page.Condition?.Syntax.Terms.Any(term=>
        term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable))==true;
    /// <summary>统一拒绝未接线定义，不回退为忽略条件的宽查询。</summary>
    private static InvalidOperationException Rejected()=>new("页面条件包含未接线字段、变量或操作。");
}
