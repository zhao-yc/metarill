using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
namespace Metarill.Generation;

/// <summary>跨表默认值/钩子后按最深ID归一化，各级当前读锁保持到原事务结束。</summary>
internal static class CrossTableWriteRenderer
{
    /// <summary>只有创建或关联字段参与更新时才刷新，省略关联保留原受管名称。</summary>
    internal static string Trigger(CrossTableWriteModel plan,string creating="creating")=>creating+"||"+string.Join("||",plan.Levels.SelectMany(level=>new[]{level.Id,level.Name}).Select(column=>"submitted.Contains("+Literal(column.Source.ColumnName)+")"));
    /// <summary>只有来源表参与目标链时，来源的名称、父键和目标SQL条件变化才影响当前图。</summary>
    internal static bool Merged(TableModel table,CrossTableReadModel plan)=>plan.Levels.Any(level=>level.Target.Source.Id==table.Source.Id);
    /// <summary>依赖从固定元数据取得，不使用请求目录；省略关联时仅复核图而保留已存名称。</summary>
    internal static IEnumerable<string> Dependencies(TableModel table,CrossTableWriteModel plan)=>plan.Levels.Where(level=>level.Read.Target.Source.Id==table.Source.Id)
        .SelectMany(level=>new[]{level.Read.Name}.Concat(level.Read.AlternateKey is{} alternate?new[]{alternate}:[]).Concat(level.Read.Parent is{} parent?new[]{parent}:[]).Concat(level.Read.Page.Scopes.Select(scope=>scope.Column)).Concat(level.Read.Page.Condition is{} condition?condition.Syntax.Fields.Select(field=>table.Columns.Single(column=>column.Source.ColumnName==field)):[]))
        .Concat(plan.Levels.Where(level=>level.Read.Target.Source.Id==table.Source.Id).SelectMany(level=>level.Read.NameDependencies??[]).Select(field=>table.Columns.Single(column=>column.Source.ColumnName==field)))
        .Concat(table.Columns.Where(column=>column.Source.ColumnName is "yz_project_id" or "delete_no")).Select(column=>column.Source.ColumnName).Distinct(StringComparer.Ordinal);
    /// <summary>普通独立链保持原触发条件；来源图依赖变化额外触发最终校验。</summary>
    internal static string Trigger(TableModel table,CrossTableWriteModel plan)=>Trigger(plan)+(Merged(table,plan.Read)?string.Concat(Dependencies(table,plan).Select(field=>"||submitted.Contains("+Literal(field)+")")):"");
    /// <summary>每个计划共享读取工厂，私有导入动作决定目标list动作，不由请求选择。</summary>
    internal static string Validation(GenerationModel model,TableModel table,PageModel page,CrossTableWriteModel plan)=>$"        if({Trigger(table,plan)})await NormalizeCross{page.Source.Id}_{plan.Read.Source.Source.Id}Async(entity,actor,submitted,cancellationToken{(CascadeTreeExcelRenderer.OperationAware(model,table,page)?",cascadeOperation != RecordMutationOperation.Import":"")}{(Merged(table,plan.Read)?",creating:creating":"")});\n";
    /// <summary>只识别在原页面独立开放的上级输入。级联隐式传入的上级仍按完整路径处理。</summary>
    internal static int[] EditableAncestorIndices(PageModel page, CrossTableWriteModel plan) =>
        Enumerable.Range(0, plan.Levels.Count-1).Where(index =>
        {
            var column=plan.Levels[index].Id;
            return CrossTableStorageColumns.IsScalarAuxiliary(column.Source) &&
                page.DeclaredWritable.Any(field=>field.Source.Id==column.Source.Id);
        }).ToArray();

    /// <summary>使用已经锁定且完成稀疏还原的行值判断用户是否真正修改了下级。</summary>
    internal static string CaptureAncestors(GenerationModel model, TableModel table, PageModel page) =>
        string.Concat(EditablePaths(model,table,page).SelectMany(edit => edit.Plan.Levels.Select(level =>
            $"        var {OriginalSlot(edit.Plan,level)} = entity.{level.Id.Property};\n")));

    /// <summary>从本次确实修改的上级开始保留新选择，移除会覆盖它的旧路径后缀。</summary>
    internal static string ApplyAncestorChanges(GenerationModel model, TableModel table, PageModel page, bool operationAware)
    {
        var output=new StringBuilder();
        foreach(var (plan,ancestors) in EditablePaths(model,table,page))
        {
            var candidates=ancestors.Select(index=>$"request.{plan.Levels[index].Id.Property}.IsSpecified");
            var imports=operationAware?"authorizationOperation != RecordMutationOperation.Import && ":"";
            output.AppendLine("        // 独立上级输入可能和整页提交的旧路径同时存在，只有实际新选择决定保留深度。")
                .AppendLine($"        if ({imports}({string.Join(" || ",candidates)}))")
                .AppendLine("        {")
                .AppendLine("            var changedDepth = -1;");
            foreach(var index in ancestors)
            {
                var level=plan.Levels[index];
                output.AppendLine($"            if (changedDepth < 0 && request.{level.Id.Property}.IsSpecified && {Changed(level)}) changedDepth = {index};");
            }
            foreach(var index in Enumerable.Range(ancestors[0]+1,plan.Levels.Count-ancestors[0]-1))
            {
                var child=plan.Levels[index];
                var id="entity."+child.Id.Property;
                output.AppendLine($"            if (changedDepth >= 0 && changedDepth < {index} && {HasNode(child,id)} && {Changed(child)}) changedDepth = {index};");
            }
            foreach(var index in Enumerable.Range(ancestors[0]+1,plan.Levels.Count-ancestors[0]-1))
            {
                var child=plan.Levels[index];
                var id="entity."+child.Id.Property;
                output.AppendLine($"            if (changedDepth >= 0 && changedDepth < {index}) {id} = {(child.Id.Type=="string?"?$"{id} is null ? null : string.Empty":"null")};");
            }
            output.AppendLine("        }");

            string Changed(CrossTableWriteLevel level) => level.Id.Type=="string?"
                ?$"!string.Equals(entity.{level.Id.Property} ?? string.Empty, {OriginalSlot(plan,level)} ?? string.Empty, StringComparison.Ordinal)"
                :$"entity.{level.Id.Property} != {OriginalSlot(plan,level)}";
        }
        return output.ToString();
    }

    /// <summary>新路径和稀疏原值按生成列类型比较，空文本和未选节点均不保护旧下级。</summary>
    internal static string HasNode(CrossTableWriteLevel level,string expression) =>
        level.Id.Type=="string?"?$"!{BlankCheck(level.Read.TextKey)}({expression})":$"{expression} is not null";

    /// <summary>只对实际文本业务键使用原空白规则，整数层和名称各用原验证。</summary>
    internal static string BlankCheck(bool textKey)=>textKey?"global::Metarill.Core.Metadata.JavaWhitespace.IsBlank":"string.IsNullOrWhiteSpace";

    /// <summary>共享组由既有协调器处理，独立链只考虑原页面声明的输入。</summary>
    private static IEnumerable<(CrossTableWriteModel Plan,int[] Ancestors)> EditablePaths(GenerationModel model,TableModel table,PageModel page) =>
        CrossTableWriteCompilation.ForService(model,table,page)
            .Where(plan=>SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is null)
            .Select(plan=>(Plan:plan,Ancestors:EditableAncestorIndices(page,plan)))
            .Where(edit=>edit.Ancestors.Length>0);

    private static string OriginalSlot(CrossTableWriteModel plan,CrossTableWriteLevel level) =>
        $"originalCrossAncestor{plan.Read.Source.Source.Id}_{level.Id.Property}";

    /// <summary>先反查完整当前路径，再统一重写ID及名称，拒绝链后段错误而不产生半成品。</summary>
    internal static string Service(GenerationModel model,TableModel table,PageModel page)
    {
        var output=new StringBuilder();
        foreach(var plan in CrossTableWriteCompilation.ForService(model,table,page))
        {
            var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;var merged=Merged(table,plan.Read);
            var shared=SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is not null;
            var canReadMissingOriginal=shared&&table.Source.IsRongyu==0;
            var overrideParameter=merged&&shared?$",{table.EntityType}? sourceOverride=null":"";
            output.AppendLine("    /// <summary>最深非空ID决定路径；用户祖先ID与名称不作为可信值，部分选择清空后段。</summary>")
                .AppendLine($"    private async Task{(canReadMissingOriginal?"<bool>":"")} NormalizeCross{suffix}Async({table.EntityType} entity,RuntimeActor actor,ISet<string> submitted,CancellationToken cancellationToken,bool requireTargetList=true{(merged?",bool creating=false":"")}{overrideParameter}{(canReadMissingOriginal?",bool allowMissingOriginal=false":"")})")
                .AppendLine("    {").AppendLine("        if(session.CurrentTransaction is null)throw new InvalidOperationException(\"跨表保存必须加入原事务。\");ValidateActor(actor);if(relationAuthorization is null||relationAuthorization.RequireActor()!=actor)throw new UnauthorizedAccessException(\"跨表保存要求当前真实身份。\");var deepest=-1;"+(plan.Read.HasTextKeys?"string?":"long?")+" selected=null;");
            // 共享协调器已决定何时读取分支。独立链仍按字段存在性决定是否刷新。
            if(merged&&!shared)output.AppendLine($"        if(!({Trigger(plan)}))return;");
            for(var index=0;index<plan.Levels.Count;index++)
            {
                var level=plan.Levels[index];
                output.AppendLine(Selection(plan,level,index,"entity","text","ArgumentException","跨表级联ID须为规范正整数。"));
            }
            var sourceArgument=!merged?"":shared?",sourceOverride,creating":",entity,creating";
            var reader=$"CrossReader{suffix}(actor,true,requireTargetList{sourceArgument})";
            var requirePath=$"await {reader}.Path{(plan.Read.HasTextKeys?"ByKey":"")}Async(deepest,selected,cancellationToken)";
            var readPath=requirePath;
            if(canReadMissingOriginal)
            {
                var key=plan.Read.HasTextKeys?"selected!":"selected!.Value.ToString(CultureInfo.InvariantCulture)";
                readPath=$"allowMissingOriginal?await {reader}.TryExistingPathByKeyAsync(deepest,{key},cancellationToken):{requirePath}";
            }
            output.AppendLine($"        var path=deepest<0?null:{readPath};");
            if(canReadMissingOriginal)output.AppendLine("        if(deepest>=0&&path is null)return false;");
            for(var index=0;index<plan.Levels.Count;index++)
            {
                var level=plan.Levels[index];var id=level.Id;var name=level.Name;var clear=id.Type=="string?"?$"entity.{id.Property} is null?null:\"\"":"null";var value=ReadKey(id,$"path!.Path[{index}].Id");
                output.AppendLine($"        if(deepest>={index}){{entity.{id.Property}={value};entity.{name.Property}=path!.Path[{index}].Name;}}else{{entity.{id.Property}={clear};entity.{name.Property}={(id.Type=="string?"?$"entity.{id.Property} is null?null:\"\"":"null")};}}submitted.Add({Literal(id.Source.ColumnName)});submitted.Add({Literal(name.Source.ColumnName)});");
            }
            if(canReadMissingOriginal)output.AppendLine("        return true;");
            output.AppendLine("    }");
            if(table.Source.IsRongyu==0&&shared&&!merged)continue;
            if(!shared||table.Source.IsRongyu!=0)output.Append(NonRedundantCrossTableCompilation.PackService(model,table,page,plan));
            var check=plan.Levels.SelectMany(level=>table.Source.IsRongyu==0?new[]{level.Id}:new[]{level.Id,level.Name})
                .Concat(FixedPageQueryCompilation.For(table,page).IdentityScopes.Select(scope=>scope.Column))
                .DistinctBy(column=>column.Source.Id).ToArray();
            var sourceLevels=plan.Levels.Select(level=>level.Read).Where(level=>level.Target.Source.Id==table.Source.Id).ToArray();
            var keys=sourceLevels.SelectMany(level=>new[]{level.Parent,level.AlternateKey}).OfType<ColumnModel>().ToArray();
            var nameDependencies=sourceLevels.SelectMany(level=>level.NameDependencies??[])
                .Select(field=>table.Columns.Single(column=>column.Source.ColumnName==field))
                .Where(column=>column.CanVerifyStoredScalar);
            var structure=keys.Concat(nameDependencies).DistinctBy(column=>column.Source.Id).ToArray();
            var projection=string.Join(",",check.Concat(structure).DistinctBy(column=>column.Source.Id).Select(column=>column.Property+"=row."+column.Property));
            output.AppendLine("    /// <summary>读取实际存储的受管字段，数据库截断或触发器改写时在观察者前整笔回滚，不补写修复。</summary>")
                .AppendLine($"    private async Task VerifyStoredCross{suffix}Async({table.EntityType} entity,RuntimeActor actor,ISet<string> submitted,bool creating,CancellationToken cancellationToken,bool requireTargetList=true)")
                .AppendLine("    {")
                .AppendLine($"        if(!({Trigger(table,plan)}))return;")
                .AppendLine("        // 写后锁读复用 Mapper 的软删除范围，再绑定认证账号。页面展示常量仍只用于原读取和写前定位。")
                .AppendLine("        var query=mapper.Query();")
                .Append(BackendRenderer.ApplyAccountIdentity(table,page))
                .AppendLine($"        var stored=await query.Where(row=>row.Id==entity.Id).ForUpdate().FirstAsync(row=>new {table.EntityType}{{{projection}}},cancellationToken);")
                .AppendLine($"        if(stored is null||{string.Join("||",check.Select(column=>"stored."+column.Property+"!=entity."+column.Property))})throw new InvalidOperationException(\"跨表受管ID、名称或归属在存储后发生变化，未提交。\");");
            // 真实父键或名称表单值被数据库改写时，即使重新解析出合法路径也必须回滚本次提交。
            foreach(var column in structure)
            {
                var message=keys.Contains(column)||column.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal)
                    ?"跨表来源结构外键在存储后发生变化，未提交。"
                    :"跨表派生名称依赖字段在存储后发生变化，未提交。";
                output.AppendLine($"        if((creating||submitted.Contains({Literal(column.Source.ColumnName)}))&&stored.{column.Property}!=entity.{column.Property})throw new InvalidOperationException(\"{message}\");");
            }
            if(merged)output.Append(FinalPath(table,page,plan));output.AppendLine("    }");
        }
        return output.ToString();
    }
    /// <summary>归一化后仍须满足调用者的项目和父上下文，不能由路径或手写钩子改归属。</summary>
    internal static string ScopeCheck(GenerationModel model,TableModel table,PageModel page)
    {
        if(CrossTableWriteCompilation.ForService(model,table,page).Count==0)return "";return string.Concat(FixedPageQueryCompilation.For(table,page).IdentityScopes.Select(scope=>
        {
            var column=scope.Column;var input=scope.Source=="project"?"actor.ProjectId":"parentId!";var expected=column.Type=="string?"?input:column.Type is "long" or "long?"?$"long.Parse({input},CultureInfo.InvariantCulture)":$"int.Parse({input},CultureInfo.InvariantCulture)";
            return $"        if({(scope.Source=="parent"?NonRedundantCrossParentCompilation.SubmittedCondition(model,table,page,column):"")}entity.{column.Property}!={expected})throw new InvalidOperationException(\"跨表归一化不能改变当前项目或页面父归属。\");\n";
        }));
    }
    /// <summary>所有正常DML之后、通知之前仅核验存储，不新增一次修复DML。</summary>
    internal static string After(GenerationModel model,TableModel table,PageModel page,bool creating,bool importContext=false,
        string? writeOperation=null,string? businessButtonId=null)=>
        string.Concat(CrossTableWriteCompilation.ForService(model,table,page)
            .Where(plan=>table.Source.IsRongyu!=0||Merged(table,plan.Read)||SharedCrossTableCompilation.ForSource(model,table,page,plan.Read.Source.Source.Id) is null)
            .Select(plan=>$"        await VerifyStoredCross{page.Source.Id}_{plan.Read.Source.Source.Id}Async(entity,actor,submitted,{creating.ToString().ToLowerInvariant()},cancellationToken{(importContext?",authorizationOperation != RecordMutationOperation.Import":"")});\n"))+
        SharedCrossTableSparseRenderer.After(model,table,page,writeOperation??Literal(creating?"create":"update"),businessButtonId);
    /// <summary>正常DML后重新读取真实SQL路径，不使用写前覆盖实体或补写；刷新时还须逐级名称一致。</summary>
    private static string FinalPath(TableModel table,PageModel page,CrossTableWriteModel plan)
    {
        var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;var result=new StringBuilder().AppendLine("        if(session.CurrentTransaction is null)throw new InvalidOperationException(\"跨表最终校验要求原事务。\");")
            .AppendLine($"        var refresh={Trigger(plan)};var deepest=-1;{(plan.Read.HasTextKeys?"string?":"long?")} selected=null;");
        for(var index=0;index<plan.Levels.Count;index++)
            result.AppendLine(Selection(plan,plan.Levels[index],index,"stored","actual","InvalidOperationException","跨表已存ID无效。"));
        result.AppendLine($"        if(deepest<0)return;var path=await CrossReader{suffix}(actor,true,refresh&&requireTargetList).Path{(plan.Read.HasTextKeys?"ByKey":"")}Async(deepest,selected,cancellationToken);");
        for(var index=0;index<plan.Levels.Count;index++)
        {
            var level=plan.Levels[index];if(level.Read.Target.Source.Id==table.Source.Id)result.AppendLine($"        if(creating&&deepest>={index}&&path.Path[{index}].Id=={(level.Read.AlternateKey is null?"entity.Id.ToString(CultureInfo.InvariantCulture)":"Convert.ToString(stored."+level.Read.KeyProperty+",CultureInfo.InvariantCulture)")})throw new InvalidOperationException(\"跨表路径不能包含本次新建节点。\");");
            // R0仅实际选择位落库；祖先与名称即时派生，不能拿稀疏空位与完整路径比较。
            result.AppendLine(table.Source.IsRongyu==0?$"        if(deepest=={index}&&actual{index}!=path.Path[{index}].Id)throw new InvalidOperationException(\"跨表已存所选ID与最终路径不一致，未提交。\");":$"        if(deepest>={index}&&(actual{index}!=path.Path[{index}].Id||refresh&&stored.{level.Name.Property}!=path.Path[{index}].Name))throw new InvalidOperationException(\"跨表已存各级ID或名称与最终路径不一致，未提交。\");");
        }
        return result.ToString();
    }
    /// <summary>整数保持原规范十进制校验，文本按数据库原值写入和复核。</summary>
    private static string Selection(CrossTableWriteModel plan,CrossTableWriteLevel level,int index,string row,string prefix,string error,string message)
    {
        var variable=prefix+index;
        var check=level.Read.TextKey?"":$"if(!long.TryParse({variable},NumberStyles.None,CultureInfo.InvariantCulture,out var key{index})||key{index}<=0||{variable}!=key{index}.ToString(CultureInfo.InvariantCulture))throw new {error}(\"{message}\");";
        var key=plan.Read.HasTextKeys?variable:"key"+index;
        return $"        var {variable}=Convert.ToString({row}.{level.Id.Property},CultureInfo.InvariantCulture);if(!{BlankCheck(level.Read.TextKey)}({variable})){{{check}deepest={index};selected={key};}}";
    }

    /// <summary>路径原协议是字符串，回写实体或导入快照时按已验证的物理位宽解码。</summary>
    internal static string ReadKey(ColumnModel column,string value,bool canonical=false) => column.Type switch
    {
        "string?" => value,
        "int?" => $"int.Parse({value},NumberStyles.None,CultureInfo.InvariantCulture)",
        _ when canonical => $"long.Parse({value},NumberStyles.None,CultureInfo.InvariantCulture)",
        _ => $"long.Parse({value},CultureInfo.InvariantCulture)"
    };

    /// <summary>元数据只作为C#字符串字面量。</summary>
    private static string Literal(string value)=>JsonSerializer.Serialize(value);
}
