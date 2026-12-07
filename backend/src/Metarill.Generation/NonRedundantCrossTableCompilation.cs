using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

/// <summary>接通固定R0／R1目标及来源单层参与的非冗余跨表生成，逻辑读值与稀疏写值明确分界。</summary>
internal static class NonRedundantCrossTableCompilation
{
    /// <summary>物理ID位不能冒充逻辑父范围；尚未接通的组合在整个生成批次写文件前拒绝。</summary>
    internal static void Require(GenerationModel model,TableModel table,PageModel page,CrossTableReadModel plan)
    {
        if(table.Source.IsRongyu!=0)throw new InvalidOperationException("非冗余跨表要求已声明的非冗余来源。");
        if(table.IsGlobal)GlobalDerivedRelationSource.RequireTable(model.Catalog,table.Source);
        foreach(var level in plan.Levels.Where(level=>level.Target.IsGlobal))NonRedundantCrossTargetsCompilation.RequireGlobal(model,level.Target,level.Page,level.Name);
        var shared=SharedCrossTableCompilation.ForSource(model,table,page,plan.Source.Source.Id);var storage=shared is null?CrossTableSparseSelection.Compile(table.Source,plan.Source.Source.Id,model.Catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Source.Id)):SharedCrossTableSparseSelection.Compile(table.Source,plan.Source.Source.Id,model.Catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Source.Id)).BranchSelection(plan.Source.Source.Id);
        if(plan.HasTextKeys)_=storage.WithTextKeys(plan.Levels.Select(level=>level.TextKey).ToArray());
        if(!storage.Slots.Select(slot=>slot.ColumnName).SequenceEqual(plan.Levels.Select(level=>level.Prefix+"_id"),StringComparer.Ordinal))throw new InvalidOperationException("页级跨表定义不能改变固定存储层位。");
        if (!CrossTableFrontendProof.KeepsStorageDefinition(model, page, plan.Source))
            throw new InvalidOperationException("非冗余跨表页级目标覆盖仍待独立存储证明。");
        _=NonRedundantSelfTreeSubset.ParentTables(model,table,page);
    }
    /// <summary>从完整生成模型冻结真实目标页的常量条件，不从精简关系目录猜测条件。</summary>
    internal static IReadOnlyList<NonRedundantCrossTableScope> Bindings(GenerationModel model,TableModel table,PageModel page)=>
        Bindings(CrossTableWriteCompilation.ForService(model,table,page));
    /// <summary>精确匹配只冻结实际所属共享组，独立显示关系不参与写前锁定。</summary>
    internal static IReadOnlyList<NonRedundantCrossTableScope> Bindings(IReadOnlyList<CrossTableWriteModel> plans)=>plans
        .Select(plan=>new NonRedundantCrossTableScope(plan.Read.Source.Source.Id,plan.Levels.Select(level=>TargetBinding(level.Read)).ToArray())).ToArray();
    /// <summary>发布读取与生成源码冻结同一实际字典页及可选的页级名称。</summary>
    internal static NonRedundantCrossTableTargetScope TargetBinding(CrossTableLevelModel level) =>
        new(level.Page.Source.Id,level.Page.Condition is {} condition?FixedConditionSqlPlan.Compile(condition.Syntax,condition.Types):null)
        { NameField = level.PageNameField };
    /// <summary>直接内联不可变条件表达式，避免ReadPlan先于目标条件字段初始化而丢失范围。</summary>
    internal static string BindingArgument(GenerationModel model,TableModel table,PageModel page)=>
        BindingArgument(CrossTableWriteCompilation.ForService(model,table,page));
    /// <summary>固定单值路径也可能从中间下拉取得账号条件，执行入口统一绑定当前身份。</summary>
    internal static string BoundPlan(GenerationModel model,TableModel table,PageModel page,string name,string actor="actor",bool singleTargets=false)=>
        singleTargets||model.Tables.SelectMany(item=>item.Pages).Any(FixedPageConditionCompilation.HasAccountVariables)
            ?name+".BindAccount("+actor+")"
            :BoundPlan(CrossTableWriteCompilation.ForService(model,table,page),name,actor);

    internal static string BoundPlan(IReadOnlyList<CrossTableWriteModel>? plans,string name,string actor)=>
        plans?.Any(plan=>plan.Read.Levels.Any(level=>FixedPageConditionCompilation.HasAccountVariables(level.Page)||
            FixedPageConditionCompilation.HasLogicalFields(level.Page)))==true
            ?name+".BindAccount("+actor+")":name;

    /// <summary>共享匹配与普通跨表读取使用同一固定目标页字面量。</summary>
    internal static string BindingArgument(IReadOnlyList<CrossTableWriteModel> plans,string? parameter=null)
    {
        if(plans.Count==0)return "";
        return ","+(parameter is null?"":parameter+":")+"new Metarill.Data.Queries.NonRedundantCrossTableScope[]{"+string.Join(",",plans.Select(plan=>"new("+Literal(plan.Read.Source.Source.Id)+",new Metarill.Data.Queries.NonRedundantCrossTableTargetScope[]{"+string.Join(",",plan.Levels.Select(level=>TargetBindingLiteral(level.Read)))+"})"))+"}";
    }
    /// <summary>既有表级名称沿用原绑定字面量，页级名称随页面生成固定字段。</summary>
    private static string TargetBindingLiteral(CrossTableLevelModel level) =>
        "new(" + Literal(level.Page.Source.Id) + "," + Condition(level.Page) + ")" +
        (level.PageNameField is { } name ? "{NameField=" + Literal(name) + "}" : "");
    /// <summary>类型和字段来自已验证的常量计划，所有元数据文本只作为字符串字面量。</summary>
    private static string Condition(PageModel page)=>page.Condition is not{} condition?"null":"Metarill.Data.Queries.FixedConditionSqlPlan.Compile(Metarill.Core.Metadata.FixedConditionPlan.Compile("+Literal(condition.Definition)+",new string[]{"+string.Join(",",condition.Syntax.Fields.Select(Literal))+"}),new Dictionary<string,string>{"+string.Join(",",condition.Types.Select(pair=>"["+Literal(pair.Key)+"]="+Literal(pair.Value)))+"})";
    /// <summary>实时名称来自同一 SQL 行，按原 Java 空白规则拼接，无需逐行查询目标。</summary>
    internal static string VoAssignments(GenerationModel model,TableModel table,PageModel page)=>string.Concat(CrossTableDisplayRenderer.ForPage(model,table,page).Select(plan=>"        "+plan.Read.Source.Property+"DisplayText=string.Join("+Literal(plan.Read.Joiner)+",new[]{"+string.Join(",",plan.Levels.Select(level=>"NonRedundantReads.Value<string?>(row,"+Literal(level.Name.Source.ColumnName)+")"))+"}.Where(text=>!global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(text))),\n"));
    /// <summary>原节点负载只选最深级；逻辑ID表达式负责分页前匹配所有祖先来源。</summary>
    internal static string Filter(CrossTableWriteModel plan,PageModel page)
    {
        var source=plan.Read.Source;var result=new StringBuilder().AppendLine($"        if(request.Filters.TryGetValue({Literal(source.JsonName)},out var crossValue{source.Source.Id})&&!(crossValue{source.Source.Id}.ValueKind==JsonValueKind.Array&&crossValue{source.Source.Id}.GetArrayLength()==0))")
            .AppendLine("        {").AppendLine($"            var selected=CrossFilter{page.Source.Id}_{source.Source.Id}.Parse(crossValue{source.Source.Id});if(selected is not null)switch(selected.Level)").AppendLine("            {");
        for(var index=0;index<plan.Levels.Count;index++){var level=plan.Levels[index];
            var column=Literal(level.Id.Source.ColumnName);
            var value=CrossTableWriteRenderer.ReadKey(level.Id,"selected.Id",canonical:true);
            var filter=level.Read.TextKey?$"FixedReadFilter.ForTextTree({column},[selected.Id])":$"new({column},FixedReadComparison.Equal,{value})";
            result.AppendLine($"                case {index}:result.Add({filter});break;");}
        return result.AppendLine("                default:throw new InvalidOperationException(\"跨表筛选层位无效。\");").AppendLine("            }").AppendLine("        }").ToString();
    }
    /// <summary>统一在逻辑校验／范围之后，写守卫／DML之前编码；未提交关联时保留原始存储。</summary>
    internal static string PackCall(GenerationModel model,TableModel table,PageModel page)=>table.Source.IsRongyu!=0?"":string.Concat(CrossTableWriteCompilation.ForService(model,table,page).Where(plan=>SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is null).Select(plan=>$"        PackCross{page.Source.Id}_{plan.Read.Source.Source.Id}(entity,submitted);\n"))+SharedCrossTableSparseRenderer.PackCall(model,table,page);
    /// <summary>复制只接受可唯一恢复的旧存储，不能把多位非空历史数据静默选成最深位。</summary>
    internal static string ValidateCopy(GenerationModel model,TableModel table,PageModel page)=>table.Source.IsRongyu!=0?"":string.Concat(CrossTableWriteCompilation.ForService(model,table,page).Where(plan=>SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is null).Select(plan=>$"        _=CrossStorage{page.Source.Id}_{plan.Read.Source.Source.Id}.ReadStored{(plan.Read.HasTextKeys?"Key":"")}(new Dictionary<string,object?>{{{string.Join(",",plan.Levels.Select(level=>"["+Literal(level.Id.Source.ColumnName)+"]=source."+level.Id.Property))}}});\n"))+SharedCrossTableSparseRenderer.CopyValidation(model,table,page);
    /// <summary>局部更新先尝试恢复原逻辑值；已证明的新选择独立于缺失的旧路径。</summary>
    internal static string HydrateCall(GenerationModel model,TableModel table,PageModel page,bool operationAware)
    {
        if(table.Source.IsRongyu!=0)return "";var result=new StringBuilder();
        foreach(var plan in CrossTableWriteCompilation.ForService(model,table,page).Where(plan=>SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is null))
        {
            var available=plan.Levels.Where(level=>page.Writable.Any(column=>column.Source.Id==level.Id.Source.Id)).ToArray();if(available.Length==0)continue;
            var any=string.Join("||",available.Select(level=>"request."+level.Id.Property+".IsSpecified"));var all=available.Length==plan.Levels.Count?string.Join("&&",available.Select(level=>"request."+level.Id.Property+".IsSpecified")):"false";
            // 整页保存若重发实际存储的下级，先还原其上级。更深的新选择直接校验新路径。
            var context="";
            var ancestors=CrossTableWriteRenderer.EditableAncestorIndices(page,plan);
            var ordinaryUpdate=operationAware?"authorizationOperation != RecordMutationOperation.Import && ":"";
            if(ancestors.Length>0)
            {
                var retained=Enumerable.Range(ancestors[0]+1,plan.Levels.Count-ancestors[0]-1)
                    .Where(depth=>available.Contains(plan.Levels[depth])).Select(depth=>
                {
                    var level=plan.Levels[depth];
                    var edits=ancestors.Where(index=>index<depth).Select(index=>$"request.{plan.Levels[index].Id.Property}.IsSpecified");
                    var replacement=plan.Levels.Skip(depth+1).Where(available.Contains).Select(child =>
                        $"(request.{child.Id.Property}.IsSpecified && {CrossTableWriteRenderer.HasNode(child,"request."+child.Id.Property+".Value")})").ToArray();
                    var noReplacement=replacement.Length==0?"":$" && !({string.Join(" || ",replacement)})";
                    return $"(({string.Join(" || ",edits)}) && {CrossTableWriteRenderer.HasNode(level,"entity."+level.Id.Property)} && request.{level.Id.Property}.IsSpecified && entity.{level.Id.Property} == request.{level.Id.Property}.Value{noReplacement})";
                }).ToArray();
                if(retained.Length>0)
                    context=$" || ({ordinaryUpdate}({string.Join(" || ",retained)}))";
            }
            var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;
            result.AppendLine($"        IReadOnlyDictionary<string,object?>? missingCrossOriginal{suffix}=null;")
                .AppendLine($"        if(({any})&&!({all}){context})")
                .AppendLine("        {")
                .AppendLine("            var requestedCrossNodes = new List<(int Level,object? Key)>();");
            for(var index=0;index<plan.Levels.Count;index++)
            {
                var level=plan.Levels[index];
                if(available.Contains(level))
                    result.AppendLine($"            if({ordinaryUpdate}request.{level.Id.Property}.IsSpecified)requestedCrossNodes.Add(({index},request.{level.Id.Property}.Value));");
            }
            // 旧路径有效时仍给钩子提供旧逻辑值。导入和不能确定为完整替换的更新都严格读取旧路径。
            result.AppendLine($"            var originalCrossIds = {StoredIds(plan,"entity")};")
                .AppendLine($"            if(requestedCrossNodes.Count==1&&CrossStorage{suffix}.ReplacesStoredSelection(originalCrossIds,requestedCrossNodes[0].Level,requestedCrossNodes[0].Key))")
                .AppendLine("            {")
                .AppendLine($"                if(!await RestoreStoredCross{suffix}Async(entity,actor,cancellationToken,true))missingCrossOriginal{suffix}=originalCrossIds;")
                .AppendLine("            }")
                .AppendLine($"            else await HydrateStoredCross{suffix}Async(entity,actor,cancellationToken);")
                .AppendLine("        }");
        }
        return result.Append(SharedCrossTableSparseRenderer.HydrateCall(model,table,page,operationAware)).ToString();
    }

    /// <summary>钩子或上级规则撤销新值后，已失效的旧路径不能降级成清空或保留。</summary>
    internal static string RequireReplacementAfterHook(GenerationModel model,TableModel table,PageModel page)
    {
        if(table.Source.IsRongyu!=0)return "";
        var result=new StringBuilder();
        foreach(var plan in CrossTableWriteCompilation.ForService(model,table,page)
            .Where(plan=>SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is null))
        {
            if(!plan.Levels.Any(level=>page.Writable.Any(column=>column.Source.Id==level.Id.Source.Id)))continue;
            var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;
            var conditions=plan.Levels.Select((level,index)=>
                $"(submitted.Contains({Literal(level.Id.Source.ColumnName)})&&CrossStorage{suffix}.ReplacesStoredSelection(missingCrossOriginal{suffix},{index},entity.{level.Id.Property}))");
            result.AppendLine($"        if(missingCrossOriginal{suffix} is not null&&!({string.Join("||",conditions)}))")
                .AppendLine("            throw new InvalidOperationException(\"原级联路径已失效，最终保存须包含替换节点。\");");
        }
        return result.ToString();
    }
    /// <summary>编码只接受归一化后的完整路径，实体与观察器的字段都反映真实落库值，名称不持久化。</summary>
    internal static string PackService(GenerationModel model,TableModel table,PageModel page,CrossTableWriteModel plan)
    {
        if(table.Source.IsRongyu!=0)return "";var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;
        var text=plan.Read.HasTextKeys;
        var selection=text?".WithTextKeys("+plan.Read.TextLevels+")":"";
        var result=new StringBuilder().AppendLine($"    private static readonly Metarill.Core.Metadata.CrossTableSparseSelection CrossStorage{suffix}=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.CompileSelection({Literal(table.Source.Id)},{Literal(plan.Read.Source.Source.Id)}){selection};")
            .AppendLine("    /// <summary>省略保持稀疏值；真实提交以最深ID编码，祖先ID及派生名称不缓存。</summary>")
            .AppendLine($"    private static void PackCross{suffix}({table.EntityType} entity,ISet<string> submitted)")
            .AppendLine("    {").AppendLine($"        if(!({CrossTableWriteRenderer.Trigger(plan,"false")}))return;var path=new List<{(text?"string":"long")}>();");
        foreach(var level in plan.Levels)
        {
            var field=$"Convert.ToString(entity.{level.Id.Property},CultureInfo.InvariantCulture)";
            if(text)
                result.AppendLine($"        if({field} is {{Length:>0}} key{level.Id.Property}&&!{CrossTableWriteRenderer.BlankCheck(level.Read.TextKey)}(key{level.Id.Property}))path.Add(key{level.Id.Property});");
            else
                result.AppendLine($"        if(!string.IsNullOrWhiteSpace({field}))path.Add(long.Parse({field}!,NumberStyles.None,CultureInfo.InvariantCulture));");
        }
        result.AppendLine($"        var packed=CrossStorage{suffix}.PackValidated{(text?"Keys":"Path")}(path);");
        foreach(var level in plan.Levels)result.AppendLine($"        entity.{level.Id.Property}=({level.Id.Type})packed[{Literal(level.Id.Source.ColumnName)}];submitted.Add({Literal(level.Id.Source.ColumnName)});entity.{level.Name.Property}=null;submitted.Remove({Literal(level.Name.Source.ColumnName)});");
        result.AppendLine("    }")
            .AppendLine("    /// <summary>严格读取旧路径供局部合并；省略整项时不读取。</summary>")
            .AppendLine($"    private async Task HydrateStoredCross{suffix}Async({table.EntityType} entity,RuntimeActor actor,CancellationToken cancellationToken)")
            .AppendLine($"        => _=await RestoreStoredCross{suffix}Async(entity,actor,cancellationToken,false);")
            .AppendLine("    /// <summary>同一锁定读恢复旧路径；允许缺失时保留原始物理快照。</summary>")
            .AppendLine($"    private async Task<bool> RestoreStoredCross{suffix}Async({table.EntityType} entity,RuntimeActor actor,CancellationToken cancellationToken,bool allowMissing)")
            .AppendLine("    {")
            .AppendLine($"        var selected=CrossStorage{suffix}.ReadStoredKey({StoredIds(plan,"entity")});if(selected is null)return true;")
            .AppendLine($"        var reader=CrossReader{suffix}(actor,true,false);")
            .AppendLine("        var path=allowMissing?await reader.TryExistingPathByKeyAsync(selected.Level,selected.Id,cancellationToken):await reader.PathByKeyAsync(selected.Level,selected.Id,cancellationToken);")
            .AppendLine("        if(path is null)return false;");
        for(var index=0;index<plan.Levels.Count;index++){var level=plan.Levels[index];var value=CrossTableWriteRenderer.ReadKey(level.Id,$"path.Path[{index}].Id");result.AppendLine($"        entity.{level.Id.Property}=path.Path.Count>{index}?{value}:null;entity.{level.Name.Property}=path.Path.Count>{index}?path.Path[{index}].Name:null;");}
        return result.AppendLine("        return true;").AppendLine("    }").ToString();
    }

    /// <summary>锁定行的原始快照仅包含本条级联的物理ID位。</summary>
    private static string StoredIds(CrossTableWriteModel plan,string entity)=>
        "new Dictionary<string,object?>{"+string.Join(",",plan.Levels.Select(level=>"["+Literal(level.Id.Source.ColumnName)+"]="+entity+"."+level.Id.Property))+"}";

    /// <summary>禁止把配置字符串解释为C#代码。</summary>
    private static string Literal(string value)=>JsonSerializer.Serialize(value);
}
