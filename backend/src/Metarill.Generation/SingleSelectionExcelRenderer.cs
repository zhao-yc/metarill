using System.Text.Json;
using Metarill.Data.Queries;

namespace Metarill.Generation;

/// <summary>原单选弹窗范围由目标页决定，Excel 名称反查在原导入事务中叠加控件条件。</summary>
internal static class SingleSelectionExcelRenderer
{
    /// <summary>单选反查必须沿逻辑页面条件，原控件附加条件仍只用于导入。</summary>
    internal static bool RequiresFixedRead(RelationModel relation)=>
        relation.SourceColumn.Source.ControlKind=="SelectPage"&&relation.Target.Source.IsRongyu==0&&
        (relation.ImportCondition is not null||FixedPageConditionCompilation.HasJoinedFields(relation.TargetPage));

    /// <summary>项目内冗余单选有发布父范围时，即使控件条件已被目标页覆盖，名称导入仍须当前读。</summary>
    internal static bool RequiresStoredCurrentRead(TableModel owner, RelationModel relation) =>
        owner.Source.IsRongyu == 1 && !owner.IsGlobal && !relation.Target.IsGlobal &&
        relation.SourceColumn.Source.ControlKind == "SelectPage" && relation.ScopedStoredSingle;

    /// <summary>先复用发布页的真实父校验，再用类型化值唯一匹配目标记录。</summary>
    internal static string Import(GenerationModel model,RelationModel relation,PageModel page,ImportDependencyPlan dependency)
    {
        var condition=relation.ImportCondition;
        var suffix=page.Source.Id+"_"+relation.SourceColumn.Source.Id;
        var conditionName="SingleImportCondition"+suffix;
        var readName="SingleImportReadPlan"+suffix;
        var declaration=condition is null?"":RelationConditionsCompilation.Declaration(condition,conditionName);
        var fixedRead=RequiresFixedRead(relation);
        if(fixedRead)
        {
            var target=relation.Target;var targetPage=relation.TargetPage;var field=relation.NameColumn.Source.ColumnName;
            var importFields=condition?.Syntax.Fields??[];
            var targets=NonRedundantReadCompilation.MergeProjectTargets(
                DerivedRelationNamesCompilation.PublishedNameTargets(model,target,targetPage,relation.NameColumn)
                    .Concat(NonRedundantReadCompilation.ProjectPathTargets(model,target,targetPage,
                        importFields.Concat(targetPage.Condition?.JoinedFields??Enumerable.Empty<string>()))));
            _=NonRedundantReads.CompileSingleImportLabel(model.Catalog,target.Source.Id,targetPage.Source.Id,field,importFields,targets);
            var fields="new string[]{"+string.Join(",",importFields.Select(Literal))+"}";
            var args=string.Join(",",new[]{target.Source.Id,targetPage.Source.Id,field}.Select(Literal));
            declaration+=$"    private static readonly NonRedundantReadPlan {readName}=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.CompileSingleImportLabel({args},{fields}{NonRedundantReadCompilation.SingleTargetArgument(targets)});\n";
        }
        var mapped=dependency.Parents.GetValueOrDefault(relation.SourceColumn.Source.Id);
        var same=ControlRenderer.RelationContext(page,relation,false).SameParent;
        var parent=mapped is not null
            ?$"        if(!relationContext.TryGetValue({Literal(mapped.JsonName)},out var parentValue)||parentValue.ValueKind==JsonValueKind.Null||string.IsNullOrWhiteSpace(parentValue.ToString()))throw PageImportException.Input(PageImportError.Relation);\n        string? targetParentId=parentValue.ToString();"
            :$"        string? targetParentId={(same?"parentId":"null")};";
        // 固定反查使用候选相同的规范父键比较，文本外键不交给 MySQL 排序规则等值。
        var canonicalParent=relation.CanonicalProjectParent||relation.CompoundProjectSource||relation.CompoundProjectTarget;
        var filters=string.Join("\n",relation.TargetPage.Scopes.Select(scope=>
            relation.UsesSharedTreeStringParent(scope.Column)&&scope.Source=="parent"
            ?$"        filters.Add(FixedReadFilter.ForTextParent({Literal(scope.Column.Source.ColumnName)},targetParentId!{(relation.SharedSelfTreeParent is {TextKey:true}?",businessKey:true":"")}));"
            :canonicalParent&&scope.Source=="parent"&&scope.Column.Type=="string?"&&
                relation.FixedParent?.HasTarget(scope.Column.Source.Id,logicalOnly:true)!=true
            ?$"        filters.Add(FixedReadFilter.ForTextParent({Literal(scope.Column.Source.ColumnName)},targetParentId!));"
            :"        filters.Add(new("+Literal(scope.Column.Source.ColumnName)+",FixedReadComparison.Equal,"+
                ScopeValue(scope.Column,scope.Source=="project"?"actor.ProjectId":"targetParentId!")+"));"));
        var name=relation.NameColumn;
        string Match(string field,string value)=>fixedRead
            ?"filters.Add(new("+Literal(field)+",FixedReadComparison.Equal,"+value+"));"
            :$"query=query.Where(row=>row.{(field=="id"?"Id":name.Property)}=={value});";
        var textName = name.Type == "string?";
        var nameScope = $"await OptionsScope{suffix}Async(parentId,targetParentId,actor,cancellationToken,true,false{relation.ExcelScopeArgument})";
        var conditionId = Literal("single_control_import_" + suffix);
        var nameMatch = fixedRead
            ? $"            filters.Add(FixedReadFilter.ForTextLabel({Literal(name.Source.ColumnName)},cell.ToString()));"
            : PreferExactPhysicalName(name, suffix, nameScope, locking: true, conditionId: condition is null ? null : conditionId) +
                "\n            " + Match(name.Source.ColumnName, "label");
        var match=textName?$$"""
        if(cell.ValueKind==JsonValueKind.Number)
        {
            long id;try{id=cell.GetInt64();}catch(Exception error)when(error is FormatException or OverflowException){throw PageImportException.Input(PageImportError.Number,inner:error);}
            {{Match("id","id")}}
        }
        else
        {
{{nameMatch}}
        }
""":$$"""
        if({{MultiSelectExcelRenderer.InvalidLabelKind(name,true,"cell")}})throw PageImportException.Input(PageImportError.Relation);
        {{MultiSelectExcelRenderer.ParseLabel(name,"cell.ToString().Trim()","key")}}
        {{Match(name.Source.ColumnName,"key")}}
""";
        var readRows=$"await new NonRedundantReader(session).PageAsync({readName}.BindAccount(actor),filters,[new(\"id\")],1,2,cancellationToken,projectId:actor.ProjectId,condition:{(condition is null?"null":"importCondition")},currentRead:true)";
        var read=fixedRead?$$"""
        var rows={{readRows}};
{{(textName?RetryWithLegacyName(name,"filters",readRows):"")}}
        if(rows.Records.Count!=1)throw PageImportException.Input(PageImportError.Relation);
        var idValue=NonRedundantReads.Value<long>(rows.Records[0],"id");
""":$$"""
{{(condition is null?"":$"        query=importCondition.ApplyConstants(query,session,{conditionId});")}}
        var rows=await query.ForUpdate().Limit(2).ToListAsync(row=>new{row.Id},cancellationToken);
        if(rows.Count!=1)throw PageImportException.Input(PageImportError.Relation);
        var idValue=rows[0].Id;
""";
        return declaration+$$"""
    /// <summary>只按原页面导入权限和已发布范围反查，匹配必须唯一。</summary>
    private async Task<JsonElement> ImportRelation{{suffix}}Async(JsonElement cell,string? parentId,RuntimeActor actor{{(dependency.Contextual?",IReadOnlyDictionary<string,JsonElement> relationContext":"")}},CancellationToken cancellationToken)
    {
        if(relationAuthorization is null||relationAuthorization.RequireActor()!=actor||session.CurrentTransaction is null)
            throw new UnauthorizedAccessException("单选导入要求来源真实身份和实际事务。");
        relationAuthorization.RequirePagePermission({{Literal(page.Source.Id)}},"import");
        if(cell.ValueKind==JsonValueKind.Null||{{BlankImportCell(textName)}})return JsonSerializer.SerializeToElement<object?>(null);
{{parent}}
        {{(fixedRead?"_":"var query")}}={{nameScope}};
{{(condition is null?"":RelationConditionsCompilation.BindImport(condition,conditionName,"targetParentId"))}}{{(fixedRead?"        var filters=new List<FixedReadFilter>();\n"+filters:"")}}
{{match}}
{{read}}
        return JsonSerializer.SerializeToElement(idValue.ToString(CultureInfo.InvariantCulture));
    }

""";
    }

    /// <summary>文本显示名称沿用原 Java 空白约定，保留不换行空格等可区分名称的字符。</summary>
    internal static string BlankImportCell(bool textName) =>
        textName ? "global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(cell.ToString())" : "string.IsNullOrWhiteSpace(cell.ToString())";

    /// <summary>实体名称原文有唯一匹配即返回。仅无匹配时重建同一范围，兼容旧 Excel 的非空宽松名称。</summary>
    internal static string PreferExactPhysicalName(ColumnModel name, string suffix, string nameScope, bool locking, string? conditionId = null)
    {
        var condition = conditionId is null ? "" : $"            exactQuery=importCondition.ApplyConstants(exactQuery,session,{conditionId});\n";
        return $$"""
            var exactQuery={{MultiSelectExcelRenderer.ExactTextQuery("query",name,"cell.ToString()",suffix)}};
{{condition}}            var exactRows=await exactQuery{{(locking?".ForUpdate()":"")}}.Limit(2).ToListAsync(row=>new{row.Id},cancellationToken);
            if(exactRows.Count==1)return JsonSerializer.SerializeToElement(exactRows[0].Id.ToString(CultureInfo.InvariantCulture));
            if(exactRows.Count>1)throw PageImportException.Input(PageImportError.Relation);
            var label=cell.ToString().Trim();
            if(label.Length==0)throw PageImportException.Input(PageImportError.Relation);
            query={{nameScope}};
""";
    }

    /// <summary>固定读取计划仅替换最后追加的名称条件，保留账号、父级和页面条件。</summary>
    internal static string RetryWithLegacyName(ColumnModel name, string filters, string readRows) => $$"""
        if(cell.ValueKind!=JsonValueKind.Number&&rows.Records.Count==0)
        {
            var trimmedName=cell.ToString().Trim();
            if(trimmedName.Length==0)throw PageImportException.Input(PageImportError.Relation);
            {{filters}}.RemoveAt({{filters}}.Count-1);
            {{filters}}.Add(new({{Literal(name.Source.ColumnName)}},FixedReadComparison.Equal,trimmedName));
            rows={{readRows}};
        }
""";

    /// <summary>实际父键由来源页证明，参数类型沿用目标列声明。</summary>
    private static string ScopeValue(ColumnModel column,string value)=>column.Type switch
    {
        "long?" or "long"=>$"long.Parse({value},CultureInfo.InvariantCulture)",
        "int?" or "int"=>$"int.Parse({value},CultureInfo.InvariantCulture)",
        _=>value
    };

    private static string Literal(string value)=>JsonSerializer.Serialize(value);
}
