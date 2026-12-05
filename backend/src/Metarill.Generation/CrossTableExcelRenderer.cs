using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
namespace Metarill.Generation;

internal sealed record CrossTableExcelAuxiliary(CrossTableWriteModel Plan,int Index,bool UsesName)
{
    internal ColumnModel Column=>Plan.Levels[Index].Id;
}

/// <summary>固定跨表Excel保留选择深度；名称反查、快照和目标范围复用原生成链。</summary>
internal static class CrossTableExcelRenderer
{
    internal const string ImportAcceptancePending="跨表级联无损路径已接生成源头，完整往返及正式事务验收尚待完成，完整包暂不开放该导入用途。";
    internal const string ExportAcceptancePending="跨表级联路径单元格导出尚待完整往返证明，完整包不能开放该导出用途。";
    /// <summary>固定末级列从工作簿排除，导入仍须验证页面绑定的路径。</summary>
    internal static bool HasFixedPath(PageModel page)=>page.Scopes.Any(scope=>scope.Source=="parent"&&NonRedundantCrossTableSubset.Declared(scope.Column));

    /// <summary>隐式各级ID只作为读取依赖，不扩大原导出表头。</summary>
    internal static IReadOnlyList<ColumnModel> ExportDependencies(GenerationModel model,TableModel table,PageModel page,IReadOnlyList<ColumnModel> columns)=>
        CrossTableWriteCompilation.ForService(model,table,page).Where(plan=>columns.Any(column=>column.Source.Id==plan.Read.Source.Source.Id)).SelectMany(plan=>plan.Levels.Select(level=>level.Id))
            .Concat(ExportedAuxiliaries(model,table,page,columns).Select(auxiliary=>auxiliary.Column)).DistinctBy(column=>column.Source.Id).ToArray();

    /// <summary>同时开放导入和导出的上级列需要保证可往返。只作报表输出的原列沿用已有投影。</summary>
    private static IReadOnlyList<CrossTableExcelAuxiliary> ExportedAuxiliaries(GenerationModel model,TableModel table,PageModel page,
        IReadOnlyList<ColumnModel> columns)=>
        !ImportRenderer.Enabled(page)||ImportRenderer.Mode(page)=="custom"?[]:
        Auxiliaries(table,CrossTableWriteCompilation.ForService(model,table,page),ImportRenderer.Columns(page))
            .Where(auxiliary=>columns.Any(column=>column.Source.Id==auxiliary.Column.Source.Id)).ToArray();

    /// <summary>按原导出规则解析辅助 ID 的显示列，非冗余名称由同一逻辑读取计划投影。</summary>
    internal static IReadOnlyDictionary<string,ColumnModel> ExportLabels(
        GenerationModel model,TableModel table,PageModel page,IReadOnlyList<ColumnModel> columns)
    {
        var labels=new Dictionary<string,ColumnModel>(StringComparer.Ordinal);

        var exported=columns.Select(column=>column.Source.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var level in CrossTableWriteCompilation.ForService(model,table,page).SelectMany(plan=>plan.Levels))
        {
            // 无明确关联声明的非冗余辅助 ID 沿原规则保留逻辑节点键。
            if(CrossTableStorageColumns.IsPlainAuxiliary(level.Id.Source)&&exported.Contains(level.Id.Source.Id)&&
                (table.Source.IsRongyu==1||MetadataStoragePolicy.IsRelationColumn(level.Id.Source)))
                labels.TryAdd(level.Id.Source.Id,level.Name);
            if(exported.Contains(level.Name.Source.Id))labels.TryAdd(level.Name.Source.Id,level.Name);
        }
        return labels;
    }

    /// <summary>只允许原页面明确开放的上级 ID；同一共享槽已在写入计划中证明等价。</summary>
    internal static IReadOnlyList<CrossTableExcelAuxiliary> Auxiliaries(TableModel table,IReadOnlyList<CrossTableWriteModel> plans,
        IReadOnlyList<ColumnModel> columns)
    {
        var imported=columns.Select(column=>column.Source.Id).ToHashSet(StringComparer.Ordinal);
        return plans.SelectMany(plan=>plan.Levels.Take(plan.Levels.Count-1).Select((level,index)=>
                new CrossTableExcelAuxiliary(plan,index,table.Source.IsRongyu==1||MetadataStoragePolicy.IsRelationColumn(level.Id.Source))))
            .Where(auxiliary=>imported.Contains(auxiliary.Column.Source.Id)&&CrossTableStorageColumns.IsScalarAuxiliary(auxiliary.Column.Source))
            .DistinctBy(auxiliary=>auxiliary.Column.Source.Id).ToArray();
    }

    /// <summary>只给辅助列生成的固定祖先和尾槽开放内部写入，普通请求的 DTO 白名单保持原样。</summary>
    internal static IReadOnlyList<ColumnModel> HiddenImportSlots(GenerationModel model,TableModel table,PageModel page)
    {
        if(!ImportRenderer.Enabled(page))return [];
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        var selected=Auxiliaries(table,plans,ImportRenderer.Columns(page)).Select(auxiliary=>auxiliary.Column.Source.Id).ToHashSet(StringComparer.Ordinal);
        if(selected.Count==0)return [];
        var writable=ManagerCredentialCompilation.Writable(table,page).Select(column=>column.Source.Id).ToHashSet(StringComparer.Ordinal);
        return plans.Where(plan=>plan.Levels.Any(level=>selected.Contains(level.Id.Source.Id)))
            .SelectMany(plan=>plan.Levels.Select(level=>level.Id)).DistinctBy(column=>column.Source.Id)
            .Where(column=>!writable.Contains(column.Source.Id)).ToArray();
    }

    /// <summary>固定父列仅用于同行一致性校验，最终仍由页面上下文赋值。</summary>
    internal static string AssignHiddenImportSlots(PageModel page,IReadOnlyList<ColumnModel> slots)=>string.Concat(
        slots.Where(column=>!page.Scopes.Any(scope=>scope.Column.Source.Id==column.Source.Id)).Select(column=>
            $"        if(crossImportValues?.TryGetValue({L(column.JsonName)},out var importCross{column.Property})==true){{entity.{column.Property}=importCross{column.Property}.Deserialize<{column.Type}>(JsonOptions);submitted.Add({L(column.Source.ColumnName)});}}\n"));

    /// <summary>每页每控件只发一次固定反查；开关来自内部调用，Excel不能指定SQL、表或权限动作。</summary>
    internal static string Helpers(GenerationModel model,TableModel table,PageModel page)
    {
        var result=new StringBuilder();
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        var imported=ImportRenderer.Enabled(page)?ImportRenderer.Columns(page):[];
        var auxiliaryNames=Auxiliaries(table,plans,imported).Where(auxiliary=>auxiliary.UsesName)
            .Select(auxiliary=>auxiliary.Plan.Read.Source.Source.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var plan in plans.Where(plan=>imported.Any(column=>column.Source.Id==plan.Read.Source.Source.Id)||
            auxiliaryNames.Contains(plan.Read.Source.Source.Id)||ExportRenderer.IncludesColumn(page,plan.Read.Source)))
        {
            var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;
            var node=NodeType(plan.Read);var key=plan.Read.HasTextKeys?"string":"long";
            result.AppendLine("    /// <summary>按名称与明确父键有界反查，导入当前读持锁，导出加入同一只读快照。</summary>")
                .AppendLine($"    private async Task<IReadOnlyList<{node}>> CrossExcelFind{suffix}Async(int index,string text,{key}? parent,bool bindParent,bool currentRead,RuntimeActor actor,CancellationToken ct)")
                .AppendLine("    {switch(index){");
            for(var index=0;index<plan.Levels.Count;index++)
            {
                var level=plan.Levels[index].Read;var scope=suffix+"_"+index;
                result.AppendLine($"        case {index}:{{");
                var lookup="text";
                var textName=level.Name.Type=="string?";
                var nameColumn=level.Name.Source.ColumnName;
                var labelType = level.Name.Type.TrimEnd('?');
                if(labelType is "int" or "long")
                {
                    // 旧简写也匹配主键名称，无效整数仅表示当前层没有匹配。
                    result.AppendLine($"            if(!{labelType}.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var key)||key.ToString(CultureInfo.InvariantCulture)!=text)return [];");
                    lookup="key";
                }
                else if(MultiValueLabel.IsTyped(level.Name.Source.LogicalType))
                {
                    // 旧短写可以匹配其他层，当前层的类型错误只结束该层反查。
                    result.AppendLine($"            {labelType} key;try{{key=({labelType})MultiValueLabel.Parse({L(level.Name.Source.LogicalType)},text);}}catch(PageImportException error) when(error.IsInputError){{return [];}}")
                        .AppendLine($"            if(MultiValueLabel.Text({L(level.Name.Source.LogicalType)},key)!=text)return [];");
                    lookup="key";
                }
                if(level.Target.Source.IsRongyu==0)
                {
                    // 路径按原名称校验；有界反查前先排除排序规则视为相等的不同名称。
                    var filter=textName?$"FixedReadFilter.ForTextLabel({L(nameColumn)},text)":
                        $"new({L(nameColumn)},FixedReadComparison.Equal,{lookup})";
                    result.AppendLine($"            var filters=new List<FixedReadFilter>{{{filter}}};");
                    if(level.Parent is not null)result.AppendLine($"            if(bindParent)filters.Add({NonRedundantCrossTargetsRenderer.ParentFilter(plan.Read,index)});");
                    result.AppendLine($"            return await CrossTargetRows{scope}Async(actor,filters,2,currentRead,ct);");
                }
                else
                {
                    var scopeQuery=$"CrossScope{scope}(actor,false)";
                    var query=textName?CrossTableReadRenderer.TextMatch(scopeQuery,nameColumn,"mt_cross_excel_name_"+scope,"[text]"):
                        $"{scopeQuery}.Where(row=>row.{level.Name.Property}=={lookup})";
                    result.AppendLine($"            var query={query};");
                    var parentFilter=CrossTableReadRenderer.ParentFilter(plan.Read,index,"mt_cross_excel_parent_"+scope);
                    if(parentFilter.Length>0)result.AppendLine($"            if(bindParent){{{parentFilter}}}");
                    var projection=CrossTableReadRenderer.Projection(level);
                    result.AppendLine($"            if(currentRead)query=query.ForUpdate();var rows=await query.OrderBy(row=>row.Id).Limit(2).ToListAsync({projection},ct);")
                        .AppendLine($"            return rows.Select(row=>{CrossTableReadRenderer.Node(plan.Read,level,"row")}).ToArray();");
                }
                result.AppendLine("        }");
            }
            result.AppendLine("        default:throw new ArgumentException(\"跨表Excel层号无效。\");}}")
                .AppendLine("    /// <summary>完整路径及唯一旧简写复用同一固定层图，不把排序第一条当作唯一匹配。</summary>")
                .AppendLine($"    private Task<Metarill.Core.Cascades.CrossTablePath> CrossExcelResolve{suffix}Async(string text,bool currentRead,RuntimeActor actor,CancellationToken ct,Func<int,{key},CancellationToken,Task<Metarill.Core.Cascades.CrossTablePath>>? readPath=null,Func<int,string,{key}?,bool,CancellationToken,Task<IReadOnlyList<{node}>>>? findNames=null)=>Metarill.Core.Cascades.CrossTableExcelPath.Resolve{(plan.Read.HasTextKeys?"ByKey":"")}Async(text,{plan.Levels.Count},{L(plan.Read.Joiner)},{(plan.Read.HasTextKeys?plan.Read.TextLevels+",":"")}findNames??((index,name,parent,bound,token)=>CrossExcelFind{suffix}Async(index,name,parent,bound,currentRead,actor,token)),readPath??((index,id,token)=>CrossReader{suffix}(actor,currentRead,false).Path{(plan.Read.HasTextKeys?"ByKey":"")}Async(index,id,token)),ct);");
        }
        return result.ToString();
    }

    /// <summary>返回全部级ID而非只有叶子；空值仍由整行合并保留同行显式祖先。</summary>
    internal static string Import(PageModel page,CrossTableWriteModel plan)
    {
        var source=plan.Read.Source;var suffix=page.Source.Id+"_"+source.Source.Id;
        var result=new StringBuilder().AppendLine("    /// <summary>部分路径恢复到明确深度，后段保持null；最终Service仍核对当前路径与实际存储。</summary>")
            .AppendLine($"    private async Task<IReadOnlyDictionary<string,JsonElement>> ImportCascade{suffix}Async(JsonElement cell,RuntimeActor actor,CancellationToken cancellationToken)")
            .AppendLine("    {")
            .AppendLine("        cancellationToken.ThrowIfCancellationRequested();if(session.CurrentTransaction is null)throw new InvalidOperationException(\"跨表导入要求来源事务。\");")
            .AppendLine("        var values=new Dictionary<string,JsonElement>(StringComparer.Ordinal);");
        foreach(var level in plan.Levels)result.AppendLine($"        values[{L(level.Id.JsonName)}]=JsonSerializer.SerializeToElement<object?>(null);");
        result.AppendLine("        if(cell.ValueKind==JsonValueKind.Null||cell.ValueKind==JsonValueKind.String&&string.IsNullOrWhiteSpace(cell.GetString()))return values;")
            .AppendLine($"        if(cell.ValueKind is not(JsonValueKind.String or JsonValueKind.Number{(plan.Levels.Any(level=>level.Read.Name.Source.LogicalType=="bool")?" or JsonValueKind.True or JsonValueKind.False":"")}))throw PageImportException.Input(PageImportError.Relation);")
            .AppendLine($"        var path=await CrossExcelResolve{suffix}Async(cell.ValueKind==JsonValueKind.True?\"true\":cell.ValueKind==JsonValueKind.False?\"false\":cell.ToString(),true,actor,cancellationToken);");
        for(var index=0;index<plan.Levels.Count;index++)
        {
            var level=plan.Levels[index];var value=level.Id.Type=="string?"?$"path.Path[{index}].Id":$"long.Parse(path.Path[{index}].Id,CultureInfo.InvariantCulture)";
            result.AppendLine($"        if(path.Path.Count>{index})values[{L(level.Id.JsonName)}]=JsonSerializer.SerializeToElement({value},JsonOptions);");
        }
        return result.AppendLine("        return values;").AppendLine("    }").ToString();
    }

    /// <summary>上级独立列只在声明层反查，按当前行或固定父上下文核对真实前缀。</summary>
    internal static string ImportAuxiliary(PageModel page,CrossTableExcelAuxiliary auxiliary)
    {
        var plan=auxiliary.Plan;var index=auxiliary.Index;var column=auxiliary.Column;
        var suffix=page.Source.Id+"_"+plan.Read.Source.Source.Id;
        var byKey=plan.Read.HasTextKeys;
        var blankCheck=CrossTableWriteRenderer.BlankCheck(!auxiliary.UsesName&&plan.Levels[index].Read.TextKey);
        var result=new StringBuilder().AppendLine("    /// <summary>解析显式上级单元格，返回完整祖先和当前节点，后续深度由整行合并决定。</summary>")
            .AppendLine($"    private async Task<IReadOnlyDictionary<string,JsonElement>> ImportCrossAuxiliary{page.Source.Id}_{column.Source.Id}Async(JsonElement cell,IReadOnlyDictionary<string,JsonElement> context,RuntimeActor actor,CancellationToken cancellationToken,bool locking=true)")
            .AppendLine("    {")
            .AppendLine("        if(session.CurrentTransaction is null||locking&&!session.HasWriteTransaction)throw new InvalidOperationException(\"跨表辅助列反查要求来源事务。\");")
            .AppendLine("        var values=new Dictionary<string,JsonElement>(StringComparer.Ordinal);")
            .AppendLine($"        if(cell.ValueKind==JsonValueKind.Null||cell.ValueKind==JsonValueKind.String&&{blankCheck}(cell.GetString())){{values[{L(column.JsonName)}]=JsonSerializer.SerializeToElement<object?>(null);return values;}}");
        var boolean=auxiliary.UsesName&&plan.Levels[index].Read.Name.Source.LogicalType=="bool";
        result.AppendLine($"        if(cell.ValueKind is not(JsonValueKind.String or JsonValueKind.Number{(boolean?" or JsonValueKind.True or JsonValueKind.False":"")}))throw PageImportException.Input(PageImportError.Relation);");
        if(auxiliary.UsesName)
        {
            result.AppendLine($"        var name={(boolean?"cell.ValueKind==JsonValueKind.True?\"true\":cell.ValueKind==JsonValueKind.False?\"false\":":"")}cell.ToString();");
            var parentKey=index==0?"null":$"context.TryGetValue({L(plan.Levels[index-1].Id.JsonName)},out var parent)&&parent.ValueKind!=JsonValueKind.Null?parent.ToString():null";
            result.AppendLine($"        string? parentKey={parentKey};");
            var parent=byKey?"parentKey":"parentKey is null?(long?)null:long.Parse(parentKey,CultureInfo.InvariantCulture)";
            result.AppendLine($"        var candidates=await CrossExcelFind{suffix}Async({index},name,{parent},{(index==0?"true":"!string.IsNullOrEmpty(parentKey)")},locking,actor,cancellationToken);")
                .AppendLine("        if(candidates.Count!=1||candidates[0].Name!=name)throw PageImportException.Input(PageImportError.Relation);")
                .AppendLine($"        var key=candidates[0].{(byKey?"Key":"Id")};");
        }
        else
        {
            result.AppendLine("        var text=cell.ToString();");
            if(!plan.Levels[index].Read.TextKey)
                result.AppendLine("        if(!long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var numeric)||numeric<=0||text!=numeric.ToString(CultureInfo.InvariantCulture))throw PageImportException.Input(PageImportError.Relation);");
            else result.AppendLine("        if(cell.ValueKind!=JsonValueKind.String)throw PageImportException.Input(PageImportError.Relation);");
            result.AppendLine($"        var key={(byKey?"text":"numeric")};");
        }
        result.AppendLine($"        var path=await CrossReader{suffix}(actor,locking,false).Path{(byKey?"ByKey":"")}Async({index},key,cancellationToken);");
        for(var depth=0;depth<=index;depth++)
        {
            var level=plan.Levels[depth];var resolved=$"path.Path[{depth}].Id";
            var value=level.Id.Type=="string?"?resolved:$"long.Parse({resolved},CultureInfo.InvariantCulture)";
            result.AppendLine($"        values[{L(level.Id.JsonName)}]=JsonSerializer.SerializeToElement({value},JsonOptions);");
        }
        return result.AppendLine("        return values;").AppendLine("    }").ToString();
    }

    /// <summary>导出保留原表头，以固定ID读取实际路径并验证名称可唯一反查；按层批读并缓存同一快照内的重复选择。</summary>
    internal static string Export(TableModel table,PageModel page,CrossTableWriteModel plan)
    {
        var source=plan.Read.Source;var suffix=page.Source.Id+"_"+source.Source.Id;var name=suffix;
        var node=NodeType(plan.Read);var key=plan.Read.HasTextKeys?"string":"long";
        var pathMode=plan.Read.HasTextKeys?"ByKey":"";
        var textArgument=plan.Read.HasTextKeys?","+plan.Read.TextLevels:"";
        // 局部变量按固定数字ID命名，避免合法字段CachePlaceId／PathsPlaceId与另一控件前缀碰撞。
        var result=new StringBuilder()
            .AppendLine($"        var crossExcel{name}=new Dictionary<long,string?>();var crossExcelCache{name}=new Dictionary<(int Depth,{key} Id),Metarill.Core.Cascades.CrossTablePath>();")
            .AppendLine($"        var crossExcelSelections{name}=new Dictionary<long,(int Depth,{key} Id,string?[] Ancestors)>();")
            .AppendLine("        foreach(var entity in entities){")
            .AppendLine($"            var ids=new string?[]{{{string.Join(",",plan.Levels.Select(StoredKey))}}};")
            .AppendLine("            var deepest=-1;for(var index=0;index<ids.Length;index++)if(!string.IsNullOrEmpty(ids[index]))deepest=index;")
            .AppendLine($"            if(deepest<0){{crossExcel{name}[entity.Id]=null;continue;}}")
            .AppendLine(plan.Read.HasTextKeys?"            var selected=ids[deepest]!;":
                "            if(!long.TryParse(ids[deepest],NumberStyles.None,CultureInfo.InvariantCulture,out var selected)||selected<=0||ids[deepest]!=selected.ToString(CultureInfo.InvariantCulture))throw new InvalidOperationException(\"跨表导出ID无效。\");");
        if(table.Source.IsRongyu==1)result.AppendLine("            if(ids.Take(deepest+1).Any(string.IsNullOrEmpty))throw new InvalidOperationException(\"跨表导出路径存在空洞。\");");
        result.AppendLine($"            crossExcelSelections{name}.Add(entity.Id,(deepest,selected,ids));")
            .AppendLine("        }")
            .AppendLine($"        var crossExcelPaths{name}=await CrossReader{suffix}(actor,false,false).Paths{pathMode}Async(crossExcelSelections{name}.Values.Select(item=>(item.Depth,item.Id)).ToArray(),cancellationToken);")
            .AppendLine($"        var crossExcelNames{name}=new Dictionary<(int Level,string Text,{key}? Parent,bool Bound),IReadOnlyList<{node}>>();")
            .AppendLine("        // 仅同一只读快照去重名称反查，保留两条候选用于歧义判断；不跨写入或请求缓存。")
            .AppendLine($"        async Task<IReadOnlyList<{node}>> CrossExcelNames{name}Async(int level,string label,{key}? parent,bool bound,CancellationToken ct){{")
            .AppendLine($"            ct.ThrowIfCancellationRequested();var key=(level,label,parent,bound);if(!crossExcelNames{name}.TryGetValue(key,out var rows)){{var found=await CrossExcelFind{suffix}Async(level,label,parent,bound,false,actor,ct);ct.ThrowIfCancellationRequested();rows=Array.AsReadOnly(found.ToArray());crossExcelNames{name}.Add(key,rows);}}")
            .AppendLine("            else{switch(level){");
        // 命中只省SQL，不省当前真实身份校验；范围依赖已冻结常量及本次固定身份。
        for(var index=0;index<plan.Levels.Count;index++)result.AppendLine($"                case {index}:_=CrossScope{suffix}_{index}(actor,false);break;");
        result.AppendLine("                default:throw new ArgumentException(\"跨表Excel层号无效。\");}}return rows;}")
            .AppendLine($"        foreach(var selection in crossExcelSelections{name}){{var (deepest,selected,ids)=selection.Value;")
            .AppendLine($"            if(!crossExcelCache{name}.TryGetValue((deepest,selected),out var path)){{")
            .AppendLine($"                path=crossExcelPaths{name}[(deepest,selected)];")
            .AppendLine("                // 名称唯一性仍逐路径反查；回读只复用本次同一快照的已核验路径，不跳过ID对照。")
            .AppendLine("                try{")
            .AppendLine($"                    var text=Metarill.Core.Cascades.CrossTableExcelPath.Format(path,{plan.Levels.Count},{L(plan.Read.Joiner)}{textArgument})!;")
            .AppendLine($"                    var restored=await CrossExcelResolve{suffix}Async(text,false,actor,cancellationToken,(depth,id,ct)=>{{ct.ThrowIfCancellationRequested();return Task.FromResult(crossExcelPaths{name}.TryGetValue((depth,id),out var cached)?cached:throw new InvalidOperationException(\"跨表导出路径不能唯一还原原ID。\"));}},CrossExcelNames{name}Async);")
            .AppendLine("                    if(!path.Path.Select(node=>node.Id).SequenceEqual(restored.Path.Select(node=>node.Id)))throw new InvalidOperationException(\"跨表导出路径不能唯一还原原ID。\");")
            .AppendLine("                }catch(PageImportException error)when(error.IsInputError){throw new InvalidOperationException(\"跨表导出路径不能唯一还原原ID。\",error);}")
            .AppendLine($"                crossExcelCache{name}[(deepest,selected)]=path;}}")
            .AppendLine("            for(var index=0;index<=deepest;index++)if(!string.IsNullOrEmpty(ids[index])&&ids[index]!=path.Path[index].Id)throw new InvalidOperationException(\"跨表导出祖先与实际路径不符。\");")
            .AppendLine($"            crossExcel{name}[selection.Key]=Metarill.Core.Cascades.CrossTableExcelPath.Format(path,{plan.Levels.Count},{L(plan.Read.Joiner)}{textArgument});")
            .AppendLine("        }")
            .AppendLine($"        string? ExcelCascade{source.Property}({table.EntityType} entity)=>crossExcel{name}[entity.Id];");
        return result.ToString();
    }
    /// <summary>复用导入的解析顺序与固定父范围，确认已输出的上级列能还原到同一节点。</summary>
    internal static string VerifyAuxiliaryExports(GenerationModel model,TableModel table,PageModel page,
        IReadOnlyList<ColumnModel> columns,IReadOnlyDictionary<string,ColumnModel> labels,
        IReadOnlyDictionary<string,string> relationCells)
    {
        var auxiliaries=ExportedAuxiliaries(model,table,page,columns).ToDictionary(auxiliary=>auxiliary.Column.Source.Id);
        if(auxiliaries.Count==0)return "";
        var imported=ImportRenderer.Columns(page);
        var crosses=ImportRenderer.CrossImportPlans(table,CrossTableWriteCompilation.ForService(model,table,page),imported);
        var exported=columns.Select(column=>column.Source.Id).ToHashSet(StringComparer.Ordinal);
        var contextPaths=crosses.Where(plan=>exported.Contains(plan.Read.Source.Source.Id)&&
            imported.Any(column=>column.Source.Id==plan.Read.Source.Source.Id)&&
            plan.Levels.Any(level=>auxiliaries.ContainsKey(level.Id.Source.Id))).ToDictionary(plan=>plan.Read.Source.Source.Id);
        var order=ImportDependencyCompilation.ForPage(model,table,page).Order;
        var fixedReader=ImportRenderer.FixedCrossReader(model,table,page,crosses,locking:false);
        var textKeys=crosses.SelectMany(plan=>plan.Levels).Where(level=>level.Read.TextKey).Select(level=>level.Id.JsonName).Distinct(StringComparer.Ordinal).ToArray();
        var textArgument=textKeys.Length==0?"":"new HashSet<string>(StringComparer.Ordinal){"+string.Join(",",textKeys.Select(L))+"}";
        var result=new StringBuilder().Append(fixedReader);
        foreach(var id in auxiliaries.Keys)
            result.AppendLine($"        var crossAuxCache{id}=new Dictionary<(string? Cell,string? Parent),IReadOnlyDictionary<string,JsonElement>>();");
        result.AppendLine("        foreach(var entity in entities){")
            .AppendLine("            cancellationToken.ThrowIfCancellationRequested();")
            .AppendLine($"            var inputs=new Metarill.Core.Cascades.CrossTableExcelRow({textArgument});")
            .AppendLine("            var declared=new Dictionary<string,JsonElement>(StringComparer.Ordinal);")
            .Append(ImportRenderer.CrossScopeInputs(model,table,page,crosses,"request.ParentId","declared","            "))
            .AppendLine($"            IReadOnlyDictionary<string,JsonElement>? fixedPath={(fixedReader.Length>0?"await ReadFixedCrossParent()":"null")};")
            .AppendLine("            try{");
        foreach(var column in order)
        {
            if(contextPaths.TryGetValue(column.Source.Id,out var path))
            {
                var suffix=page.Source.Id+"_"+column.Source.Id;
                // 完整路径已用同一名称解析校验，只将工作簿实际包含的路径作为同行上下文。
                result.AppendLine($"                if(crossExcelSelections{suffix}.TryGetValue(entity.Id,out var selected{suffix})){{")
                    .AppendLine($"                    var ancestors=crossExcelPaths{suffix}[(selected{suffix}.Depth,selected{suffix}.Id)].Path;")
                    .AppendLine("                    var prefix=new Dictionary<string,JsonElement>(StringComparer.Ordinal);");
                foreach(var (level,index) in path.Levels.Select((level,index)=>(level,index)))
                    result.AppendLine($"                    if(ancestors.Count>{index})prefix[{L(level.Id.JsonName)}]=JsonSerializer.SerializeToElement(ancestors[{index}].Id);");
                result.AppendLine($"                    inputs.Add({L(ImportRenderer.Header(column))},prefix,false,fixedPath);")
                    .AppendLine("                }");
            }
            if(!auxiliaries.TryGetValue(column.Source.Id,out var auxiliary))continue;
            var id=column.Source.Id;var key=L(column.JsonName);
            // 显式下拉按当前授权读取原导出名称，往返校验使用实际写入工作簿的同一值。
            var label=relationCells.GetValueOrDefault(id)??(labels.TryGetValue(id,out var display)
                ?$"entity.{display.Property}":$"Convert.ToString(entity.{column.Property},CultureInfo.InvariantCulture)");
            var originalKey=StoredKey(auxiliary.Plan.Levels[auxiliary.Index]);
            var parent=auxiliary.Index==0?"null":$"context.TryGetValue({L(auxiliary.Plan.Levels[auxiliary.Index-1].Id.JsonName)},out var ancestor)&&ancestor.ValueKind!=JsonValueKind.Null?ancestor.ToString():null";
            result.AppendLine("                {")
                .AppendLine($"                    var cell={label};var context=inputs.Merge(declared);")
                .AppendLine("                    if(fixedPath is not null)foreach(var pair in fixedPath)if(!context.TryGetValue(pair.Key,out var current)||current.ValueKind==JsonValueKind.Null)context[pair.Key]=pair.Value;")
                .AppendLine($"                    (string? Cell,string? Parent) cacheKey=(cell,{parent});")
                .AppendLine($"                    if(!crossAuxCache{id}.TryGetValue(cacheKey,out var restored)){{")
                .AppendLine($"                        restored=await ImportCrossAuxiliary{page.Source.Id}_{id}Async(JsonSerializer.SerializeToElement(cell),context,actor,cancellationToken,locking:false);")
                .AppendLine($"                        crossAuxCache{id}.Add(cacheKey,restored);")
                .AppendLine("                    }")
                .AppendLine($"                    if(restored[{key}].ToString()!=({originalKey}??string.Empty))throw new InvalidOperationException(\"跨表导出上级列不能唯一还原原节点。\");")
                .AppendLine($"                    inputs.Add({L(ImportRenderer.Header(column))},restored,restored[{key}].ValueKind==JsonValueKind.Null,fixedPath);")
                .AppendLine("                }");
        }
        return result.AppendLine("                _=inputs.Merge(declared);")
            .AppendLine("            }catch(PageImportException error)when(error.IsInputError){throw new InvalidOperationException(\"跨表导出上级列不能唯一还原原节点。\",error);}")
            .AppendLine("        }").ToString();
    }

    /// <summary>仅把原 Java 空白文本键视为未选择，有效键不修剪，混合路径里的数字保留原转换。</summary>
    private static string StoredKey(CrossTableWriteLevel level)
    {
        var value=$"entity.{level.Id.Property}";
        return level.Read.TextKey?$"({CrossTableWriteRenderer.BlankCheck(true)}({value})?null:{value})":
            $"Convert.ToString({value},CultureInfo.InvariantCulture)";
    }

    private static string NodeType(CrossTableReadModel plan)=>"Metarill.Core.Cascades."+(plan.HasTextKeys?"TextCascadeTreeNode":"CascadeTreeNode");

    /// <summary>配置文本仅作为C#字面量，不成为代码或SQL。</summary>
    private static string L(string text)=>JsonSerializer.Serialize(text);
}
