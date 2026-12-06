using System.Text;
using System.Text.Json;

namespace Metarill.Generation;

/// <summary>复选Excel保留原存储合同：冗余用ID数组，非冗余用名称数组并验证可逆性。</summary>
internal static class DatabaseCheckboxExcelRenderer
{
    /// <summary>非冗余名称在来源import事务和同一实际表单范围内唯一反查，不能复用候选成功缓存。</summary>
    internal static string Import(TableModel table,PageModel page,DatabaseCheckboxModel def,ImportDependencyPlan dependency)
    {
        var suffix=DatabaseCheckboxRenderer.Suffix(page,def);var result=new StringBuilder();
        result.AppendLine("    /// <summary>原单元格只接受有界JSON数组，任何名称歧义或越界使整批回滚。</summary>")
            .AppendLine($"    private async Task<JsonElement> ImportCheckbox{suffix}Async(JsonElement cell,string? parentId,RuntimeActor actor{(dependency.Contextual?",IReadOnlyDictionary<string,JsonElement> relationContext":"")},CancellationToken cancellationToken)")
            .AppendLine("    {")
            .AppendLine("        await Task.CompletedTask;")
            .AppendLine("        if(relationAuthorization is null||relationAuthorization.RequireActor()!=actor||session.CurrentTransaction is null)throw new UnauthorizedAccessException(\"复选导入要求来源真实身份和实际事务。\");")
            .AppendLine($"        relationAuthorization.RequirePagePermission({Literal(page.Source.Id)},\"import\");")
            .AppendLine("        if(cell.ValueKind==JsonValueKind.Null||cell.ValueKind==JsonValueKind.String&&global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(cell.GetString()))return JsonSerializer.SerializeToElement<object?>(null);");
        if(table.Source.IsRongyu==1)
        {
            result.AppendLine("        try{return DatabaseCheckboxValue.ProjectIds(DatabaseCheckboxValue.ReadWrite(cell))??JsonSerializer.SerializeToElement<object?>(null);}catch(ArgumentException error){throw PageImportException.Input(PageImportError.Array,inner:error);}");
        }
        else
        {
            result.AppendLine("        if(cell.ValueKind==JsonValueKind.String){try{cell=JsonSerializer.Deserialize<JsonElement>(cell.GetString()!);}catch(JsonException error){throw PageImportException.Input(PageImportError.Array,inner:error);}}")
                .AppendLine("        if(cell.ValueKind!=JsonValueKind.Array||cell.GetArrayLength()>DatabaseCheckboxValue.MaximumItems)throw PageImportException.Input(PageImportError.Array);");
            // 原名称数组使用文本；整数反查绑定强类型值，拒绝溢出、前导零和浮点写法。
            var textName=def.Name.Source.LogicalType=="string";
            var parseLabel=def.Name.IsId
                ?"long name;try{name=DatabaseCheckboxValue.ReadId(item);}catch(ArgumentException error){throw PageImportException.Input(PageImportError.Relation,inner:error);}"
                :def.TypedLabel?MultiSelectExcelRenderer.ParseLabel(def.Name,"item.ToString()","name"):"var name=item.GetString();";
            var form="new Dictionary<string,object?>{"+string.Join(",",(def.Conditions?.Forms??[]).Select(binding=>"["+Literal(binding.Variable)+"]="+RelationConditionsCompilation.BindFormValue(binding.Column,"relationContext["+Literal(binding.Column.JsonName)+"]",",")))+"}";
            var targetParent="parentId";
            if(dependency.Parents.TryGetValue(def.Source.Source.Id,out var parent))
            {
                // 空选择和空表单父可以一起保存。非空选项继续走事务内的同一候选范围。
                targetParent="targetParentId";
                result.AppendLine($"        var targetParentId=relationContext[{Literal(parent.JsonName)}] is {{ValueKind:not JsonValueKind.Null}} parentCell?parentCell.ToString():null;")
                    .AppendLine("        if(cell.GetArrayLength()==0&&string.IsNullOrWhiteSpace(targetParentId))return JsonSerializer.SerializeToElement(Array.Empty<string>());");
            }
            var physicalMatch=textName?MultiSelectExcelRenderer.ExactTextQuery("currentScope",def.Name,"name!",suffix):
                $"currentScope.Where(row=>row.{def.Name.Property}==name)";
            const string readIds=".OrderBy(row=>row.Id).Limit(2).ToListAsync(row=>new{row.Id},cancellationToken)";
            result.AppendLine($"        _=await CheckboxScope{suffix}Async({targetParent},actor,{form},true,cancellationToken);")
                .AppendLine("        var selected=new List<string>();")
                .AppendLine("        foreach(var item in cell.EnumerateArray())")
                .AppendLine("        {")
                .AppendLine($"            if({MultiSelectExcelRenderer.InvalidLabelKind(def.Name,def.TypedLabel&&!def.IntegerLabel)})throw PageImportException.Input(PageImportError.Relation);"+parseLabel)
                .Append(def.DerivedName?"":$"            var currentScope=await CheckboxScope{suffix}Async({targetParent},actor,{form},true,cancellationToken);\n")
                .AppendLine(def.DerivedName?$"            var matches=await DerivedCheckboxRows{suffix}Async({targetParent},actor,{form},null,name,true,2,true,cancellationToken);":
                    $"            var matches=await {physicalMatch}{readIds};");
            if(textName)
                result.AppendLine(def.DerivedName
                    ?$"            if(matches.Count==0)matches=await DerivedCheckboxRows{suffix}Async({targetParent},actor,{form},null,name,true,2,true,cancellationToken,exactName:false);"
                    :$"            if(matches.Count==0){{var legacyScope=await CheckboxScope{suffix}Async({targetParent},actor,{form},true,cancellationToken);matches=await legacyScope.Where(row=>row.{def.Name.Property}==name){readIds};}}");
            result.AppendLine("            if(matches.Count!=1)throw PageImportException.Input(PageImportError.Relation);")
                .AppendLine("            var id=matches[0].Id.ToString(CultureInfo.InvariantCulture);if(selected.Contains(id))throw PageImportException.Input(PageImportError.Relation);selected.Add(id);")
                .AppendLine("        }")
                .AppendLine("        return JsonSerializer.SerializeToElement(selected);");
        }
        return result.AppendLine("    }").ToString();
    }
    /// <summary>名称导出必须能在当前原条件下唯一回到同一ID，拒绝移动范围或同名重映射。</summary>
    internal static string Export(TableModel table,PageModel page,DatabaseCheckboxModel def)
    {
        var suffix=DatabaseCheckboxRenderer.Suffix(page,def);
        // 逻辑父来自本次导出的已验证范围，稀疏行自身未必存有该层业务键。
        var pageParent=def.UsesPageParentForExport;
        var parent=pageParent?"parentId":DatabaseCheckboxRenderer.ParentValue(def,"entity");
        // 未设置表单父且没有选项时，只保留原 null 或空数组，无需候选查询。
        var emptyParent=def.FormParentField is null?"":$"            if(selected.Length==0&&string.IsNullOrWhiteSpace({DatabaseCheckboxRenderer.ParentValue(def,"entity")})){{values[entity.Id]=entity.{def.Source.Property} is null?null:\"[]\";continue;}}\n";
        var nameQuery=def.Name.Source.LogicalType=="string"?MultiSelectExcelRenderer.ExactTextQuery("nameScope",def.Name,"name!",suffix):
            $"nameScope.Where(row=>row.{def.Name.Property}==name)";
        return $$"""
    /// <summary>源行及候选共用读取快照，文本名称按原文核验能否还原原 ID。</summary>
    private async Task<IReadOnlyDictionary<long,string?>> ExportCheckbox{{suffix}}Async(IReadOnlyList<{{table.EntityType}}> entities,RuntimeActor actor,{{(pageParent?"string? parentId,":"")}}CancellationToken cancellationToken)
    {
        if(relationAuthorization is null||relationAuthorization.RequireActor()!=actor)throw new UnauthorizedAccessException("复选导出要求真实身份。");
        relationAuthorization.RequirePagePermission("{{page.Source.Id}}","export");
        if(session.CurrentTransaction is null)throw new InvalidOperationException("非冗余复选名称导出要求实际读取快照。");
        var values=new Dictionary<long,string?>();
        foreach(var entity in entities)
        {
            var selected=DatabaseCheckboxValue.Parse(entity.{{def.Source.Property}});
{{DatabaseCheckboxRenderer.RequireMatchingParents(def,"entity","            ")}}{{emptyParent}}            var scope=await CheckboxScope{{suffix}}Async({{parent}},actor,{{DatabaseCheckboxRenderer.EntityForm(def,"entity")}},false,cancellationToken);
            {{(def.DerivedName?"var rows=await DerivedCheckboxRows"+suffix+"Async("+parent+",actor,"+DatabaseCheckboxRenderer.EntityForm(def,"entity")+",selected,null,false,DatabaseCheckboxValue.MaximumItems,false,cancellationToken);":"var rows=await scope.Where(row=>selected.Contains(row.Id)).Limit(DatabaseCheckboxValue.MaximumItems).ToListAsync(row=>new{row.Id,Name=row."+def.Name.Property+"},cancellationToken);")}}
            if(rows.Count!=selected.Length{{(def.Name.IsId?"":"||rows.Any(row=>row.Name is null)")}})throw new InvalidOperationException("复选名称导出存在缺失、删除或离开候选范围的目标，不能生成会重映射的名称数组。");
            var names=rows.ToDictionary(row=>row.Id,row=>row.Name);
            foreach(var id in selected)
            {
                var name=names[id];var nameScope=await CheckboxScope{{suffix}}Async({{parent}},actor,{{DatabaseCheckboxRenderer.EntityForm(def,"entity")}},false,cancellationToken);
                {{(def.DerivedName?"var matches=await DerivedCheckboxRows"+suffix+"Async("+parent+",actor,"+DatabaseCheckboxRenderer.EntityForm(def,"entity")+",null,name,true,2,false,cancellationToken);":"var matches=await "+nameQuery+".Limit(2).ToListAsync(row=>new{row.Id},cancellationToken);")}}
                if(matches.Count!=1||matches[0].Id!=id)throw new InvalidOperationException("复选名称导出存在歧义，名称数组不能唯一还原原ID。");
            }
            values[entity.Id]=entity.{{def.Source.Property}} is null?null:JsonSerializer.Serialize(selected.Select(id=>{{DatabaseCheckboxRenderer.LabelText(def,"names[id]")}}).ToArray());
        }
        return values;
    }

""";
    }
    private static string Literal(string value)=>JsonSerializer.Serialize(value);
}
