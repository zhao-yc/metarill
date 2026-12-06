using System.Text;
using System.Text.Json;

namespace Metarill.Generation;

/// <summary>原多选Excel单元格沿JSON名称数组，候选解析和写入均处于来源导入事务。</summary>
internal static class MultiSelectExcelRenderer
{
    /// <summary>名称逐项唯一定位目标，先编译整行物理父依赖，不按客户端任意列或SQL查询。</summary>
    internal static string Import(GenerationModel model,TableModel table,PageModel page,MultiSelectModel multi,ImportDependencyPlan dependency)
    {
        var suffix=page.Source.Id+"_"+multi.Source.Source.Id;
        var declaration=RelationConditionsCompilation.Declaration(multi.ImportCondition,"MultiImportCondition"+suffix);
        if(multi.ImportCondition?.HasLogicalFields==true||DerivedMultiNamesCompilation.UsesFixedRead(model,multi))
            return declaration+DerivedMultiNamesCompilation.LogicalImportDeclaration(model,multi,suffix)+
                DerivedMultiNamesImportRenderer.Render(model,table,page,multi,dependency);
        var result=new StringBuilder(declaration);
        result.AppendLine("    /// <summary>原JSON名称数组只在已授权来源import内反查，重名、缺失或越界让整批回滚。</summary>")
            .AppendLine($"    private async Task<JsonElement> ImportMulti{suffix}Async(JsonElement cell,string? parentId,RuntimeActor actor{(dependency.Contextual?", IReadOnlyDictionary<string,JsonElement> relationContext":"")},CancellationToken cancellationToken)")
            .AppendLine("    {")
            .AppendLine("        if(relationAuthorization is null||relationAuthorization.RequireActor()!=actor||session.CurrentTransaction is null)throw new UnauthorizedAccessException(\"多选导入要求真实身份和来源事务。\");")
            .AppendLine($"        relationAuthorization.RequirePagePermission({Literal(page.Source.Id)},\"import\");")
            .AppendLine("        if(cell.ValueKind==JsonValueKind.Null||cell.ValueKind==JsonValueKind.String&&global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(cell.GetString()))return JsonSerializer.SerializeToElement<object?>(null);")
            .AppendLine("        if(cell.ValueKind==JsonValueKind.String){try{cell=JsonSerializer.Deserialize<JsonElement>(cell.GetString()!);}catch(JsonException error){throw PageImportException.Input(PageImportError.Array,inner:error);}}")
            .AppendLine("        if(cell.ValueKind!=JsonValueKind.Array||cell.GetArrayLength()>200)throw PageImportException.Input(PageImportError.Array);")
            .AppendLine("        var selected=new List<string>();");
        var targetParent="parentId";
        if(multi.TargetParentField is not null)
        {
            var parent=dependency.Parents[multi.Source.Source.Id];
            result.AppendLine($"        if(!relationContext.TryGetValue({Literal(parent.JsonName)},out var parentValue)||parentValue.ValueKind==JsonValueKind.Null)throw PageImportException.Input(PageImportError.Relation);");targetParent="parentValue.ToString()";
        }
        if(multi.SharedSelfTreeParent is not null)
            result.AppendLine($"        var targetParentId={targetParent};await ValidateParents{page.Source.Id}Async(targetParentId,actor,cancellationToken);");
        else if(multi.LogicalSourceParent&&(multi.SharedTextParent is not null||multi.SharedInt32CrossParent))
            result.AppendLine(NonRedundantCrossParentCompilation.ValidateSharedParent(model,table,page,"parentId"));
        else if(multi.SharedTextParent is not null||multi.SharedInt32CrossParent)
            result.AppendLine(SharedRedundantParentCompilation.ValidateBusinessParent(model,table,page,"parentId"));
        else if(multi.TargetParents.Count>0)result.AppendLine($"        var targetParentId={targetParent};if(!long.TryParse(targetParentId,NumberStyles.None,CultureInfo.InvariantCulture,out var parentKey)||parentKey<=0)throw PageImportException.Input(PageImportError.Relation);");
        result.Append(ImportConditionBinding(multi,suffix));
        var textName=multi.Name.Source.LogicalType=="string";
        if(textName)result.AppendLine($"        ISelect<{multi.Target.EntityType}> NameScope()").AppendLine("        {");
        else BeginItems();
        result.AppendLine($"            var query=session.Select<{multi.Target.EntityType}>();");
        if(multi.Target.Columns.Any(column=>column.Source.ColumnName=="delete_no"))result.AppendLine("            query=query.Where(row=>row.DeleteNo==null);");
        if(multi.Target.Columns.SingleOrDefault(column=>column.Source.ColumnName=="yz_project_id") is {} project&&(!multi.Target.IsGlobal||multi.TargetPage.Scopes.Any(scope=>scope.Source=="project")))result.AppendLine($"            query=query.Where(row=>row.{project.Property}=={Scope(project,"actor.ProjectId")});");
        foreach(var scope in multi.TargetPage.Scopes.Where(scope=>scope.Source=="parent"))
            result.AppendLine(MultiSelectFieldRenderer.ParentFilter(multi,scope.Column,"            "));
        result.Append(FixedPageConditionCompilation.Apply(multi.TargetPage,"MultiPageCondition"+suffix,"multi_import_"+suffix))
            .Append(SharedRedundantParentCompilation.ApplyAccountScope(model,multi.Target,multi.TargetPage,"MultiAccountParentScope"+suffix,"r1_import","true"))
            .Append(MultiSelectFieldRenderer.ExactQuery(model,multi,"multiImportExact"));
        if(multi.ImportCondition is not null)
            result.AppendLine($"            query=importCondition.ApplyConstants(query,session,\"multi_control_import_{suffix}\");");
        const string readIds=".OrderBy(row=>row.Id).ForUpdate().Limit(2).ToListAsync(row=>new{row.Id},cancellationToken)";
        if(textName)
        {
            result.AppendLine("            return query;").AppendLine("        }");
            BeginItems();
            result.AppendLine("            var name=item.ToString();")
                .AppendLine($"            var matches=await {ExactTextQuery("NameScope()",multi.Name,"name",suffix)}{readIds};")
                .AppendLine($"            if(matches.Count==0)matches=await NameScope().Where(row=>row.{multi.Name.Property}==name){readIds};");
        }
        else
        {
            if(multi.Name.IsId)result.AppendLine("            if(!long.TryParse(item.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var key)||key<=0)throw PageImportException.Input(PageImportError.Relation);query=query.Where(row=>row.Id==key);");
            else result.AppendLine("            "+ParseLabel(multi.Name,"item.ToString()","key"))
                .AppendLine($"            query=query.Where(row=>row.{multi.Name.Property}==key);");
            result.AppendLine($"            var matches=await query{readIds};");
        }
        result.AppendLine("            if(matches.Count!=1)throw PageImportException.Input(PageImportError.Relation);")
            .AppendLine("            var value=matches[0].Id.ToString(CultureInfo.InvariantCulture);if(selected.Contains(value))throw PageImportException.Input(PageImportError.Relation);selected.Add(value);")
            .AppendLine("        }").AppendLine("        return JsonSerializer.SerializeToElement(selected);").AppendLine("    }");
        return result.ToString();

        void BeginItems()=>result.AppendLine("        foreach(var item in cell.EnumerateArray())").AppendLine("        {")
            .AppendLine($"            if({InvalidLabelKind(multi.Name,true)})throw PageImportException.Input(PageImportError.Relation);");
    }

    /// <summary>已发布的物理名称先按原文绑定参数，旧排序规则查询由同一候选范围重新建立。</summary>
    internal static string ExactTextQuery(string query,ColumnModel name,string value,string suffix)=>
        $"Metarill.Data.Queries.TextCascadeTreeSql.Match({query},session,{Literal(name.Source.ColumnName)},{Literal("mt_excel_label_"+suffix)},[{value}])";
    /// <summary>只绑定来源导入事务已解析的整行值、实际目标父及真实账号身份。</summary>
    internal static string ImportConditionBinding(MultiSelectModel multi,string suffix)
    {
        if(multi.ImportCondition is not {} condition)return "";
        return "        if(cell.GetArrayLength()==0)return JsonSerializer.SerializeToElement(Array.Empty<string>());\n"+
            RelationConditionsCompilation.BindImport(condition,"MultiImportCondition"+suffix,
                multi.TargetParents.Count>0?"targetParentId":"parentId");
    }

    /// <summary>按业务字段类型生成原名称反查的强类型参数。</summary>
    internal static string ParseLabel(ColumnModel label,string input,string result)
    {
        var type = label.Type.TrimEnd('?');
        // 实体主键也是整数显示值，沿用精确整数解析和原关联错误提示。
        if (type is not ("int" or "long"))
            return $"var {result}=({type})MultiValueLabel.Parse({Literal(label.Source.LogicalType)},{input});";
        return $"var label={input};if(!{type}.TryParse(label,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var {result})||{result}.ToString(CultureInfo.InvariantCulture)!=label)throw PageImportException.Input(PageImportError.Relation);";
    }
    /// <summary>名称以文本传输，保持整数、十进制及日历值的精度。</summary>
    internal static string LabelText(ColumnModel label,string input)=>label.Source.LogicalType switch
    {
        "string" => input,
        "int32" or "int64" => input+(label.IsId?".":"?.")+"ToString(CultureInfo.InvariantCulture)",
        _ => "MultiValueLabel.Text("+Literal(label.Source.LogicalType)+","+input+")"
    };
    /// <summary>原工作簿名称接收文本或数值，布尔名称另外兼容原始 JSON 布尔标量。</summary>
    internal static string InvalidLabelKind(ColumnModel label,bool allowNumber,string input="item")=>
        input+".ValueKind is not (JsonValueKind.String"+(allowNumber?" or JsonValueKind.Number":"")+
        (label.Source.LogicalType=="bool"?" or JsonValueKind.True or JsonValueKind.False":"")+")";
    /// <summary>上下文值按声明物理类型绑定，不经浮点数。</summary>
    private static string Scope(ColumnModel column,string value)=>column.Type switch{"string?"=>value,"int?"=>$"int.Parse({value},CultureInfo.InvariantCulture)",_=>$"long.Parse({value},CultureInfo.InvariantCulture)"};
    /// <summary>固定配置只能成为代码字面量。</summary>
    private static string Literal(string value)=>JsonSerializer.Serialize(value);
}
