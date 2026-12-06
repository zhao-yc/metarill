using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Data.Queries;

/// <summary>业务和附件跨表父级使用同一份目标页条件证明。</summary>
public static class CrossTableParentCondition
{
    /// <summary>允许原页面只追加或覆盖下拉条件，表、页、名称和其余控件设置须沿固定关系。</summary>
    public static void RequireListControlOverlay(MetadataCatalog catalog,PageMetadata page,ColumnMetadata foreign)
    {
        var detail = catalog.ConfigPageColumns.SingleOrDefault(field =>
            field.ConfigPageId == page.Id && field.ConfigColumnId == foreign.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
        if (string.IsNullOrWhiteSpace(detail)) return;
        var original = JsonNode.Parse(foreign.ControlDetail);
        var configured = JsonNode.Parse(detail);
        if (JsonNode.DeepEquals(original, configured)) return;
        if (foreign.ControlKind == "List" && original is JsonObject source && configured is JsonObject overlay &&
            overlay.ContainsKey("whereSql") && overlay.All(pair => pair.Key == "whereSql" ||
                source.ContainsKey(pair.Key) && JsonNode.DeepEquals(source[pair.Key],pair.Value))) return;
        throw new NotSupportedException("全局物理父键的页覆盖不能替换固定关系。");
    }

    /// <summary>同父下拉只接受已发布的物理标量，表单依赖必须能从实际业务行读取。</summary>
    public static (FixedConditionPlan Syntax,IReadOnlyDictionary<string,string> Types,FixedConditionSqlPlan Sql,
        IReadOnlyDictionary<string,ColumnMetadata> Forms,GlobalListParentRecordPlan? UpperRecord)? CompileListControl(
        MetadataCatalog catalog,TableMetadata source,PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target,
        PageMetadata published)=>CompileListControl(catalog,source,sourcePage,foreign,target,published,redundantSharedParent:false);

    /// <summary>冗余同父链已单独证明来源页父键，只取下拉自己发布的独立上级范围。</summary>
    internal static (FixedConditionPlan Syntax,IReadOnlyDictionary<string,string> Types,FixedConditionSqlPlan Sql,
        IReadOnlyDictionary<string,ColumnMetadata> Forms,GlobalListParentRecordPlan? UpperRecord)? CompileListControl(
        MetadataCatalog catalog,TableMetadata source,PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target,
        PageMetadata published,bool redundantSharedParent)
    {
        var list = ProjectScopedSingleRelationTarget.ControlScope(catalog, source, foreign, target, sourcePage);
        if (list.Terms.Count == 0) return null;
        var hasUpper = list.Terms.Any(MySqlNonRedundantReadCompiler.UsesListParentParameter);
        var syntax = hasUpper ? FixedConditionPlan.Compile(string.Join(" AND ", list.Terms
            .Where(term => !MySqlNonRedundantReadCompiler.UsesListParentParameter(term))
            .Select(term => term.ToDefinition())), list.Fields) : list;
        var (types, sql, forms) = CompileListTerms(catalog, source, sourcePage, target, syntax);
        var record = hasUpper ? MySqlNonRedundantReadCompiler.CompileMixedListUpper(catalog, source,
            sourcePage, foreign, target, published, list, syntax, forms, redundantSharedParent) : null;
        return (syntax, types, sql, forms, record);
    }

    /// <summary>同父下拉共用物理标量及来源表单的类型证明，上级参数由调用方单独编译。</summary>
    internal static (IReadOnlyDictionary<string,string> Types,FixedConditionSqlPlan Sql,
        IReadOnlyDictionary<string,ColumnMetadata> Forms) CompileListTerms(
        MetadataCatalog catalog,TableMetadata source,PageMetadata sourcePage,TableMetadata target,FixedConditionPlan syntax)
    {
        var storage = MetadataStoragePolicy.ForTable(catalog, target);
        var columns = storage.PhysicalColumns.Where(column => GlobalPhysicalRelationValue.IsScalar(storage, target, column))
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var forms = MySqlNonRedundantReadCompiler.RecordGlobalListForms(catalog, source, sourcePage, syntax, requireForm:false);
        var types = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var term in syntax.Terms)
        {
            if (!columns.TryGetValue(term.Field, out var column))
                throw new NotSupportedException("同父下拉条件须使用实际字典的物理标量。");
            foreach (var variable in term.Values.Where(value => value.Kind == FixedConditionValueKind.Variable))
            {
                if (forms.TryGetValue(variable.Text, out var form))
                {
                    if (!RelationConditionForm.TypesMatch(form.LogicalType, column.LogicalType))
                        throw new NotSupportedException("来源表单条件与父页字段逻辑类型不一致。");
                    continue;
                }
                if (term.Comparison != FixedConditionComparison.Equal || term.Values.Count != 1 ||
                    term.Field == "yz_project_id" || column.LogicalType is not ("string" or "int32" or "int64") ||
                    !AccountConditionVariables.IsPageField(variable.Text, term.Field))
                    throw new NotSupportedException("同父下拉条件须使用固定值、来源表单值或真实账号等值。");
            }
            types.TryAdd(term.Field, column.LogicalType);
        }
        return (types, FixedConditionSqlPlan.Compile(syntax, types), forms);
    }

    /// <summary>目标页的原账号条件只绑定真实物理归属列；父参数与精确页继续不作为固定目标。</summary>
    public static (bool Allowed,FixedConditionSqlPlan? Plan) Compile(MetadataCatalog catalog,TableMetadata table,PageMetadata page,MetadataStoragePlan storage)
    {
        var result=Compile(catalog,table,page,storage,allowLogical:false);
        return(result.Allowed,result.Plan);
    }

    /// <summary>R0 文件父级可使用逻辑目标范围；执行端必须以候选读计划解析该范围。</summary>
    public static (bool Allowed,FixedConditionSqlPlan? Plan,bool HasLogical) Compile(MetadataCatalog catalog,TableMetadata table,
        PageMetadata page,MetadataStoragePlan storage,bool allowLogical,ColumnMetadata? multiParent=null)=>
        Compile(catalog,table,page,storage,allowLogical,multiParent,null);

    /// <summary>沿用生成器的固定候选页资格，业务和附件据此编译同一目标范围。</summary>
    public static (bool Allowed,FixedConditionSqlPlan? Plan,bool HasLogical,bool HasSelfTree) CompileNestedCandidate(
        MetadataCatalog catalog,TableMetadata table,PageMetadata page,MetadataStoragePlan storage)
    {
        if(page.Extra.TryGetValue("exactDataManageMatchField",out var exact)&&exact.ValueKind!=JsonValueKind.Null&&!string.IsNullOrWhiteSpace(exact.ToString()))
            return(false,null,false,false);
        // 先排除依赖请求父键的业务页。来源表兼任字典时，业务页可使用字典条件不开放的级联槽。
        if(FixedConditionPlan.ReadVariableReferences(page.WhereSql).Any(MultiTargetParentScope.IsParameter))
            return(false,null,false,false);
        var declared=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        var fields=MySqlNonRedundantReadCompiler.PublishedSelfTreeConditionFields(catalog,table,page,declared);
        var joined=MySqlNonRedundantReadCompiler.PublishedCascadeJoinedFields(catalog,table,page);
        var result=Compile(catalog,table,page,storage,allowLogical:true,multiParent:null,selfTreeFields:fields,joinedFields:joined);
        return(result.Allowed,result.Plan,result.HasLogical,fields.Count>0);
    }

    /// <summary>自树副本维护传入已经过控件和页面核对的逻辑叶名，其余用途维持原跨表范围。</summary>
    internal static (bool Allowed,FixedConditionSqlPlan? Plan,bool HasLogical) Compile(MetadataCatalog catalog,TableMetadata table,
        PageMetadata page,MetadataStoragePlan storage,bool allowLogical,ColumnMetadata? multiParent,
        IReadOnlySet<string>? selfTreeFields,bool separateExactScope=false,IReadOnlySet<string>? additionalParents=null,
        IReadOnlySet<string>? joinedFields=null)
    {
        // 调用方须证明固定页面条件与请求精确权限分别在各自入口执行。
        if(!separateExactScope&&page.Extra.TryGetValue("exactDataManageMatchField",out var exact)&&
            exact.ValueKind!=JsonValueKind.Null&&!string.IsNullOrWhiteSpace(exact.ToString()))return(false,null,false);
        // 发布父字段由固定父计划处理，自树节点键不能当作普通筛选列。
        bool PublishedTreeParent(ColumnMetadata column)=>
            (multiParent?.Id==column.Id||additionalParents?.Contains(column.ColumnName)==true)&&
            column.ControlKind=="CascadeTree"&&CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is {} node&&
            catalog.ConfigTables.SingleOrDefault(candidate=>candidate.TableName==node.Table) is {} parent&&
            MultiTargetParentScope.PhysicalSelfTreeKey(catalog,table,column,parent,page) is not null;
        var physical=storage.PhysicalColumns.Where(column=>(GlobalPhysicalRelationValue.IsScalar(storage,table,column)||
                PublishedTreeParent(column))&&!CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,column.ColumnName)&&
            selfTreeFields?.Contains(column.ColumnName)!=true)
            .ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.Ordinal);
        var types=new Dictionary<string,string>(physical,StringComparer.Ordinal);
        var stored=GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page);
        foreach(var column in storage.PhysicalColumns.Where(column=>stored.Contains(column.ColumnName)))
            types.TryAdd(column.ColumnName,column.LogicalType);
        if(allowLogical&&table.IsRongyu==0)
            foreach(var column in RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
                .Where(column=>CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,column.ColumnName)||
                    selfTreeFields?.Contains(column.ColumnName)==true||joinedFields?.Contains(column.ColumnName)==true))
                types.TryAdd(column.ColumnName,column.LogicalType);
        var syntax=FixedConditionPlan.Compile(page.WhereSql,types.Keys);
        var logical=syntax.Fields.Any(field=>!physical.ContainsKey(field)&&!stored.Contains(field));
        var conditions=new List<FixedConditionTerm>();
        foreach(var term in syntax.Terms)
        {
            var variables=term.Values.Where(value=>value.Kind==FixedConditionValueKind.Variable).ToArray();
            if(variables.Length==0){conditions.Add(term);continue;}
            if(variables.Any(value=>MultiTargetParentScope.IsParameter(value.Text)))
            {
                if((multiParent?.ColumnName==term.Field||additionalParents?.Contains(term.Field)==true)&&
                    term.Comparison==FixedConditionComparison.Equal&&term.Values.Count==1)continue;
                return(false,null,false);
            }
            if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||variables.Length!=1)
                throw new NotSupportedException("文件跨表目标只支持已证明的账号等值条件。");
            var variable=variables[0].Text;
            if(term.Field=="yz_project_id"&&variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))continue;
            if(term.Field=="yz_project_id"||!AccountConditionVariables.IsPageField(variable,term.Field)||
                !physical.TryGetValue(term.Field,out var type)||type is not("string" or "int32" or "int64"))
                throw new NotSupportedException("文件跨表目标包含未证明的上下文范围。");
            conditions.Add(term);
        }
        if(conditions.Count==0)return(true,null,logical);
        var normalized=FixedConditionPlan.Compile(string.Join(" AND ",conditions.Select(term=>term.ToDefinition())),types.Keys);
        return(true,FixedConditionSqlPlan.Compile(normalized,types),logical);
    }
}
