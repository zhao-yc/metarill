using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>只收集会读取真实业务行的按钮与只读规则，不为只读显示额外扩大服务器投影。</summary>
    private static IReadOnlySet<string> RuleRecordRoots(GenerationModel model,TableModel table,PageModel page)
    {
        var roots=new HashSet<string>(StringComparer.Ordinal);
        void Add(IEnumerable<string> fields){foreach(var field in fields)roots.Add(field);}
        var needsReadonly=AgentRecordOperations(page).Count>0;
        foreach(var button in model.Catalog.ConfigButtons.Where(button=>button.ValueKind==JsonValueKind.Object&&button.TryGetProperty("configPageId",out var owner)&&owner.ToString()==page.Source.Id&&button.TryGetProperty("actionType",out var action)&&action.ToString()=="1"))
        {
            if(button.TryGetProperty("visibleScheme",out var scheme)&&scheme.ToString()=="VisibleWhenWritable"&&table.Source.IsFunctionTable!=1)needsReadonly=true;
            if(button.TryGetProperty("visibleRuleJson",out var rule))
            {try{Add(ButtonVisibilityRule.Compile(rule.ValueKind==JsonValueKind.Null?null:rule.ToString()).Fields);}catch(ArgumentException){/* 原发布目录会拒绝坏规则，不能因此放开记录写入。 */}}
        }
        if(needsReadonly&&page.Source.Extra.TryGetValue("readOnlyCondition",out var condition))
        {
            try{Add(ReadOnlyConditionRule.Compile(condition.ValueKind==JsonValueKind.Null?null:condition.ToString()).Fields);}
            catch(ArgumentException){/* 原详情与运行时目录各自报告不可用的只读规则。 */}
        }
        return roots;
    }

    /// <summary>只生成实际已发布并被记录规则引用的常量映射。</summary>
    private static IEnumerable<ColumnModel> RuleRecordDisplays(PageModel page,IEnumerable<string> fields) =>
        fields.Where(field=>!field.Contains('.')&&OriginalVisibilityCompilation.ResolveField(page,field) is null)
            .Select(field=>OriginalVisibilityCompilation.ResolveConstantDisplayField(page,field)).OfType<ColumnModel>();

    /// <summary>同表多页引用同一发布标签时只生成一次转换。</summary>
    private static ColumnModel[] RuleRecordDisplays(GenerationModel model,TableModel table) =>
        table.Pages.Where(page=>page.Readable.Any(column=>column.Source.ControlKind is "ConstList" or "ConstDownList"))
            .SelectMany(page=>RuleRecordDisplays(page,RuleRecordRoots(model,table,page)))
            .DistinctBy(column=>column.Source.Id).OrderBy(column=>column.Source.ColumnName,StringComparer.Ordinal).ToArray();

    /// <summary>仅映射原详情真正发布的自动关系名称。显式字段和常量回显优先。</summary>
    private static IEnumerable<(string Alias,ColumnModel Column)> ImplicitRuleRecordFields(GenerationModel model,TableModel table,
        PageModel page,IEnumerable<string> fields) =>
        fields.Select(field=>field.Split('.')[0]).Distinct(StringComparer.Ordinal)
            .Where(alias=>OriginalVisibilityCompilation.ResolveField(page,alias) is null&&
                OriginalVisibilityCompilation.ResolveConstantDisplayField(page,alias) is null)
            .Select(alias=>(Alias:alias,Column:OriginalVisibilityCompilation.ImplicitDetailName(model,table,page,alias)))
            .Where(binding=>binding.Column is not null).Select(binding=>(binding.Alias,binding.Column!));

    /// <summary>显式多值名称可能声明为文本，由实际生成的物理副本或当前页的数组输出证明长度用途。</summary>
    private static IEnumerable<(string Alias, ColumnModel Column)> ExplicitRuleArrayFields(GenerationModel model,
        TableModel table, PageModel page, IEnumerable<string> fields)
    {
        foreach (var path in fields)
        {
            if (OriginalVisibilityCompilation.ResolveArrayLengthField(page, path, null) is not { IsManagedMultiNames: true } column)
                continue;
            var physical = NonRedundantReadCompilation.Physical(model, table, column);
            if (table.Source.IsRongyu == 1 ? physical : !physical &&
                NonRedundantReadCompilation.ForPage(model, table, page).Outputs.Any(output =>
                    output.Storage == column.Source.ColumnName && output.JsonName == column.JsonName && output.IsJsonArray))
                yield return (path[..path.IndexOf('.')], column);
        }
    }

    /// <summary>宿主只从实际生成程序集加载规则别名及数组证明，按各页保留字段归属。</summary>
    private static string RuleRecordAliases(GenerationModel model)
    {
        var result=new StringBuilder();
        foreach(var table in model.Tables)
        foreach(var page in table.Pages)
        {
            var fields = RuleRecordRoots(model, table, page);
            var declared = fields.Where(field => !field.Contains('.'))
                .Select(alias => (Alias: alias, Column: OriginalVisibilityCompilation.ResolveField(page, alias)))
                .Where(binding => binding.Column is not null).Select(binding => (binding.Alias, Column: binding.Column!));
            var bindings = table.Source.IsFunctionTable == 1
                ? fields.Select(field => field.Split('.', 2)[0]).Distinct(StringComparer.Ordinal)
                    .Select(alias => (Alias: alias, Column: OriginalVisibilityCompilation.ImplicitDetailName(model, table, page, alias)))
                    .Where(binding => binding.Column is not null).Select(binding => (binding.Alias, Column: binding.Column!))
                : ImplicitRuleRecordFields(model, table, page, fields)
                    .Concat(ExplicitRuleArrayFields(model, table, page, fields));
            var textDisplays = OriginalVisibilityCompilation.RuleTextDisplayColumns(model, table, page,
                declared.Concat(bindings).Select(binding => binding.Column));
            // 显式列已有表级绑定，只在实际页覆盖输出类型时发布额外证明。
            var overridden = declared.Where(binding => textDisplays.Contains(binding.Column.Source.ColumnName));
            bindings = bindings.Concat(overridden);
            foreach (var (alias, column) in bindings.OrderBy(binding => binding.Alias, StringComparer.Ordinal))
            {
                var text = textDisplays.Contains(column.Source.ColumnName);
                var calendar=!text && OriginalVisibilityCompilation.CalendarDateOnly(column) is { } dateOnly
                    ?",CalendarType="+Literal(dateOnly?"date":"datetime"):"";
                var time=!text && OriginalVisibilityCompilation.TimeIsClock(column) is { } clock
                    ?",TimeType="+Literal(clock?"clock":"duration"):"";
                var displayType = text ? ",IsTextDisplay=true" : "";
                result.AppendLine($"[assembly:global::Metarill.Core.Contracts.GeneratedRuleAliasAttribute({Literal(model.Catalog.YzProjectId)},{Literal(table.Source.Id)},{Literal(page.Source.Id)},{Literal(alias)},{Literal(column.Source.ColumnName)},{(column.IsJsonArray?"true":"false")},{(table.Source.IsRongyu==0?"true":"false")}{calendar}{time}{displayType})]");
            }
        }
        return result.ToString();
    }

    /// <summary>标签的依赖是实际原值，非冗余派生选值同样由当前记录快照装载。</summary>
    private static IReadOnlyList<ColumnModel> RuleRecordFields(GenerationModel model,TableModel table,PageModel page)
    {
        if(!NonRedundantReadCompilation.Requires(model,table))return [];
        var fields=RuleRecordRoots(model,table,page);
        var displays=RuleRecordDisplays(page,fields).ToDictionary(field=>field.JsonName+"Show",field=>field.Source.Id,StringComparer.Ordinal);
        var roots=fields.Select(field=>field.Split('.')[0]).Where(root=>!displays.ContainsKey(root)).ToHashSet(StringComparer.Ordinal);
        var displayIds=displays.Values.ToHashSet(StringComparer.Ordinal);
        return table.Columns.Where(column=>displayIds.Contains(column.Source.Id)||roots.Any(root=>OriginalVisibilityCompilation.MatchesField(column,root)))
            .Where(column=>!NonRedundantReadCompilation.Physical(model,table,column)||CrossTableWriteCompilation.ForService(model,table,page)
                .Any(plan=>plan.Levels.Any(level=>level.Id.Source.Id==column.Source.Id)))
            .Concat(ImplicitRuleRecordFields(model,table,page,fields).Select(binding=>binding.Column))
            .DistinctBy(column=>column.Source.ColumnName).ToArray();
    }
    /// <summary>仅将规则实际使用的逻辑叶名加入固定祖先路径读取。</summary>
    private static string[] RuleSelfTreeFields(TableModel table,IReadOnlyList<ColumnModel> derived)
    {
        var columns=table.Columns.Select(column=>column.Source).ToArray();
        return derived.Select(column=>column.Source.ColumnName)
            .Where(field=>CascadeTreeStorageColumns.IsLogicalNameField(table.Source,columns,field)).ToArray();
    }

    /// <summary>同一强类型标签表达式服务于 VO、条件必填及读取真实记录的规则。</summary>
    private static string RuleRecordDisplayConversion(IReadOnlyList<ColumnModel> displays)
    {
        var result=new StringBuilder().AppendLine("    /// <summary>可信写规则与 VO 使用同一已生成标签，不参与实体序列化。</summary>")
            .AppendLine("    bool global::Metarill.Core.Contracts.IGeneratedRuleDisplay.TryFormatRuleDisplay(string physicalColumn,object? value,out string? display)")
            .AppendLine("    {").AppendLine("        switch(physicalColumn)").AppendLine("        {");
        foreach(var column in displays)
            result.AppendLine($"            case {Literal(column.Source.ColumnName)}:")
                .AppendLine($"                display={ConstantDisplayExpression(column,$"(({column.Type})value{(column.Type=="long"?"!":"")})")};")
                .AppendLine("                return true;");
        return result.AppendLine("            default: display=null;return false;")
            .AppendLine("        }").AppendLine("    }").ToString();
    }

    /// <summary>实体只在确实加载逻辑值时增加内部快照状态。</summary>
    private static bool RuleRecordEntity(GenerationModel model,TableModel table)=>table.Pages.Any(page=>RuleRecordFields(model,table,page).Count>0);

    /// <summary>装载快照只初始化一次并复制字典/JSON值；未装载实例继续明确拒绝派生判定。</summary>
    private static string RuleRecordEntityState(GenerationModel model,TableModel table)=>"    /// <summary>逻辑规则字段缺装载时必须拒绝，物理存储空位不能冒充逻辑空值。</summary>\n    bool global::Metarill.Core.Contracts.IGeneratedRuleRecord.RequiresLoadedRuleValue(string physicalColumn)=>physicalColumn is "+string.Join(" or ",table.Pages.SelectMany(page=>RuleRecordFields(model,table,page)).Select(column=>column.Source.ColumnName).Distinct(global::System.StringComparer.Ordinal).Select(Literal))+";\n"+"""
    private global::System.Collections.Generic.IReadOnlyDictionary<string,object?>? generatedRuleValues;
    /// <summary>由同程序集固定Service从实际SQL结果捕获，客户端实体不能初始化。</summary>
    internal void SetGeneratedRuleValues(global::System.Collections.Generic.IReadOnlyDictionary<string,object?> values)
    {
        if(generatedRuleValues is not null)throw new global::System.InvalidOperationException("派生规则值已初始化。");
        generatedRuleValues=new global::System.Collections.ObjectModel.ReadOnlyDictionary<string,object?>(values.ToDictionary(pair=>pair.Key,pair=>pair.Value is global::System.Text.Json.JsonElement json?(object)json.Clone():pair.Value,global::System.StringComparer.Ordinal));
    }
    /// <summary>已装载null和未装载分开，规则不能借默认空值变成可写。</summary>
    bool global::Metarill.Core.Contracts.IGeneratedRuleRecord.TryGetLoadedRuleValue(string physicalColumn,out object? value)
    {value=null;return generatedRuleValues is not null&&generatedRuleValues.TryGetValue(physicalColumn,out value);}
"""+Environment.NewLine;
    /// <summary>物理实体值和规则派生值来自同一固定读取快照；条件、父范围和精确管理都在查询前绑定。</summary>
    private static string RuleRecordAccess(GenerationModel model,TableModel table,PageModel page)
    {
        var derived=RuleRecordFields(model,table,page);if(derived.Count==0)return "";
        var physical=table.Columns.Where(column=>NonRedundantReadCompilation.Physical(model,table,column)).ToArray();var columns=physical.Concat(derived).DistinctBy(column=>column.Source.Id).ToArray();
        var fixedQuery=FixedPageQueryCompilation.For(table,page);var exact=ExactDataManageCompilation.Resolve(model,table,page);
        var treeFields=RuleSelfTreeFields(table,derived);
        var dependencies=fixedQuery.IdentityScopes.Select(scope=>scope.Column.Source.ColumnName)
            .Concat(page.Condition?.Syntax.Fields??[]).Concat(exact is null?[]:new[]{exact.Column.Source.ColumnName})
            .Concat(treeFields).Distinct(StringComparer.Ordinal).ToArray();
        var singleTargets=NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,
            derived.Select(column=>column.Source.ColumnName).Concat(dependencies));
        var textLabels=NonRedundantReadCompilation.TextLabelOverrides(table,singleTargets);
        // 按钮和只读规则沿用列表、详情的实际目标页，避免读取目标范围外的名称后得出不同规则结论。
        var multiTargets=NonRedundantReadCompilation.ProjectMultiTargets(model,table,page);
        var selfTreePageId=NonRedundantReadCompilation.HasSelfTreePageName(model,table,page)?page.Source.Id:null;
        var selfTreePageArgument=selfTreePageId is null?"":",selfTreePageId:"+Literal(selfTreePageId);
        var compiled=NonRedundantReads.CompileRuleRecord(model.Catalog,table.Source.Id,columns.Select(column=>column.Source.ColumnName).ToArray(),
            physical.Select(column=>column.Source.ColumnName).ToArray(),NonRedundantCrossTableCompilation.Bindings(model,table,page),dependencies,
            deferCascadeNames:treeFields.Length>0||FixedPageConditionCompilation.HasSelfTreeFields(page)||exact?.SelfTree==true,
            logicalOutputs:derived.Select(column=>column.Source.ColumnName).ToArray(),singleTargets:singleTargets,multiTargets:multiTargets,
            selfTreePageId:selfTreePageId);
        var cross=CrossTableWriteCompilation.ForService(model,table,page).Count>0;
        var result=new StringBuilder().AppendLine("    /// <summary>本页规则记录的固定完整物理实体和必要派生投影，不参与HTTP输出。</summary>")
            .AppendLine($"    private static readonly NonRedundantReadPlan RuleRecordPlan{page.Source.Id}=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.CompileRuleRecord({Literal(table.Source.Id)},new string[]{{{string.Join(",",columns.Select(column=>Literal(column.Source.ColumnName)))}}},new string[]{{{string.Join(",",physical.Select(column=>Literal(column.Source.ColumnName)))}}},new string[]{{{string.Join(",",dependencies.Select(Literal))}}},new string[]{{{string.Join(",",derived.Select(column=>Literal(column.Source.ColumnName)))}}}{(cross?NonRedundantCrossTableCompilation.BindingArgument(model,table,page):",Array.Empty<NonRedundantCrossTableScope>()")}{NonRedundantReadCompilation.SingleTargetArgument(singleTargets)}{NonRedundantReadCompilation.MultiTargetArgument(multiTargets,"multis")}{selfTreePageArgument});")
            .AppendLine("    /// <summary>原权限由公开固定入口建立；这里只消费固定动作、范围和值，不接受客户端字段投影。</summary>")
            .AppendLine($"    private Task<{table.EntityType}?> ReadRuleRecord{page.Source.Id}Async(long id,string? parentId,string operation,RuntimeActor actor,bool button,bool locking,CancellationToken cancellationToken)=>locking?ReadRuleRecord{page.Source.Id}CoreAsync(id,parentId,operation,actor,button,true,cancellationToken):{GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync(()=>ReadRuleRecord{page.Source.Id}CoreAsync(id,parentId,operation,actor,button,false,cancellationToken),cancellationToken);")
            .AppendLine("    /// <summary>分批多值名称加入同一RR读取快照，当前锁读继续加入外层真实业务事务。</summary>")
            .AppendLine($"    private async Task<{table.EntityType}?> ReadRuleRecord{page.Source.Id}CoreAsync(long id,string? parentId,string operation,RuntimeActor actor,bool button,bool locking,CancellationToken cancellationToken)")
            .AppendLine("    {").AppendLine("        ValidateActor(actor);if(id<=0)throw new ArgumentException(\"记录标识无效。\");")
            .AppendLine("        if(locking&&session.CurrentTransaction is null)throw new InvalidOperationException(\"规则记录当前读必须加入真实写事务。\");");
        if(ManagerCredentialCompilation.Unsupported(table,page))result.AppendLine("        ManagerCredentialValue.RequirePublishedPage(false);");
        if(NonRedundantCrossParentCompilation.Enabled(model,table,page))result.AppendLine($"        _=LogicalParentId{page.Source.Id}(parentId);");
        result.AppendLine("        var filters=new List<FixedReadFilter>{new(\"id\",FixedReadComparison.Equal,id)};");
        var fixedTextParent=UsesFixedTextParent(model,table,page);
        foreach(var(column,source)in fixedQuery.IdentityScopes)
        {
            // 与详情沿用同一逻辑父范围，稀疏祖先的业务键保留原文本及大小写。
            if(source=="parent"&&(NonRedundantCrossParentCompilation.IsText(model,table,page,column)||
                CascadeTreeReadCompilation.IsTextSourceParent(model,table,page,column)))
            {
                result.AppendLine($"        filters.Add(FixedReadFilter.ForTextTree({Literal(column.Source.ColumnName)},[parentId!]));");
                continue;
            }
            // 以字符串保存的普通数值父键继续使用已发布的规范整数协议。
            if(source=="parent"&&fixedTextParent&&column.Type=="string?")
            {
                result.AppendLine($"        filters.Add(FixedReadFilter.ForTextParent({Literal(column.Source.ColumnName)},parentId!));");
                continue;
            }
            if(source=="parent")result.AppendLine("        if(string.IsNullOrWhiteSpace(parentId))throw new ArgumentException(\"当前页面要求parentId。\");");
            result.AppendLine($"        filters.Add(new({Literal(column.Source.ColumnName)},FixedReadComparison.Equal,{ScopeValue(column,source=="project"?"actor.ProjectId":"parentId!")}));");
        }
        if(exact is not null)result.AppendLine("        var ruleAuthorization=relationAuthorization??throw new UnauthorizedAccessException(\"精确管理需要宿主真实授权。\");")
            .AppendLine("        if(ruleAuthorization.RequireActor()!=actor)throw new UnauthorizedAccessException(\"规则记录身份与当前真实身份不一致。\");")
            .AppendLine($"        var ruleScope=button?ruleAuthorization.ResolveButtonExactDataManage({Literal(page.Source.Id)},operation,{Literal(exact.ManagerField)}):ruleAuthorization.ResolveExactDataManage({Literal(page.Source.Id)},operation,{Literal(exact.ManagerField)});")
            .AppendLine($"        if(ruleScope.IsRequired)filters.Add({ExactDataManageCompilation.Filter(exact,"ruleScope",spaces:false)});");
        var planName="RuleRecordPlan"+page.Source.Id;
        var readPlan=compiled.RequiresAccount?planName+".BindAccount(actor)":
            NonRedundantCrossTableCompilation.BoundPlan(model,table,page,planName,singleTargets:singleTargets.Count>0);
        result.AppendLine("        var reader=new NonRedundantReader(session);")
            .AppendLine($"        var rows=locking?await reader.CurrentRowsAsync({readPlan},filters,Array.Empty<FixedReadOrder>(),1,cancellationToken,projectId:actor.ProjectId{FixedPageConditionCompilation.ReadArgument(page,true)}):await reader.RowsAsync({readPlan},filters,Array.Empty<FixedReadOrder>(),1,cancellationToken,projectId:actor.ProjectId{FixedPageConditionCompilation.ReadArgument(page,true)});")
            .AppendLine("        if(rows.Count==0)return null;var row=rows.Single();")
            .AppendLine($"        var entity=new {table.EntityType}").AppendLine("        {");
        foreach(var column in columns.Where(column=>!textLabels.Contains(column.Source.ColumnName)&&
            table.Columns.Any(entity=>entity.Source.Id==column.Source.Id)))
            result.AppendLine($"            {column.Property}=NonRedundantReads.Value<{column.Type}>(row,{Literal(column.Source.ColumnName)}),");
        result.AppendLine("        };");
        for(var index=0;index<derived.Count;index++)
        {
            var column=derived[index];
            // 规则和页面读取同一个简称文本，实体本身继续使用表级声明类型。
            var type=textLabels.Contains(column.Source.ColumnName)?"string?":column.Type;
            result.AppendLine($"        var ruleValue{index}=NonRedundantReads.RuleValue<{type}>(RuleRecordPlan{page.Source.Id},row,{Literal(column.Source.ColumnName)});");
        }
        result.AppendLine("        entity.SetGeneratedRuleValues(new Dictionary<string,object?>")
            .AppendLine("        {");
        for(var index=0;index<derived.Count;index++)
        {
            var column=derived[index];var value="ruleValue"+index;
            if(column.IsJsonArray)value=$"({value} is null?null:(object)System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>({value}))";
            result.AppendLine($"            [{Literal(column.Source.ColumnName)}]={value},");
        }
        return result.AppendLine("        });").AppendLine("        return entity;").AppendLine("    }").ToString();
    }
}
