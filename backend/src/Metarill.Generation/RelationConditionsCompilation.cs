using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

/// <summary>关系附加条件使用固定字段和受限变量，逻辑字段由发布的完整级联定义求值。</summary>
internal sealed record RelationConditionModel(string Definition, FixedConditionPlan Syntax,
    IReadOnlyDictionary<string, string> Types, IReadOnlyList<RelationFormBinding> Forms)
{
    internal IReadOnlySet<string> CrossFields { get; init; }=new HashSet<string>(StringComparer.Ordinal);
    internal IReadOnlySet<string> SelfTreeFields { get; init; }=new HashSet<string>(StringComparer.Ordinal);
    internal IReadOnlySet<string> JoinedFields { get; init; }=new HashSet<string>(StringComparer.Ordinal);
    internal bool HasLogicalFields=>CrossFields.Count>0||SelfTreeFields.Count>0||JoinedFields.Count>0;
}

/// <summary>表单变量使用本页已发布标量，嵌套槽沿用原表名驼峰结构。</summary>
internal sealed record RelationFormBinding(string Variable, ColumnModel Column, IReadOnlyList<string> Path,
    IReadOnlyList<string> FallbackPath, bool FromFormOutput = false);

internal static class RelationConditionsCompilation
{
    /// <summary>生成前验证整个条件及字面量类型，不把未支持的变量或派生字段降级为宽查询。</summary>
    internal static (IReadOnlyList<(ColumnModel Column, string Source)> Scopes, RelationConditionModel? Conditions) Compile(
        GenerationModel model, TableModel owner, PageModel page, TableModel target, string definition,bool allowLogicalList=false,
        bool allowLogicalSelectionImport=false,bool allowLogicalListJoin=false)
    {
        try { return CompileCore(model,owner,page,target,definition,allowLogicalList,allowLogicalSelectionImport,allowLogicalListJoin); }
        catch(ArgumentException error) { throw new InvalidOperationException("关系固定条件不能按已发布物理类型安全编译。",error); }
    }

    /// <summary>完整分析后才签发关系条件，语法和类型错误统一保留生成失败合同。</summary>
    private static (IReadOnlyList<(ColumnModel Column, string Source)> Scopes, RelationConditionModel? Conditions) CompileCore(GenerationModel model,TableModel owner,PageModel page,TableModel target,string definition,bool allowLogicalList,bool allowLogicalSelectionImport,bool allowLogicalListJoin)
    {
        var syntax=FixedConditionPlan.Compile(definition,target.Columns.Select(column=>column.Source.ColumnName));
        var (crossFields,selfTreeFields)=LogicalFields(target,syntax,allowLogicalList||allowLogicalSelectionImport);
        var targetStorage=MetadataStoragePolicy.ForTable(model.Catalog,target.Source);
        // 与实际发布的关系计划一致，级联辅助字段只参与自己的路径证明。
        var joinedFields=(allowLogicalSelectionImport||allowLogicalListJoin)&&target.Source.IsRongyu==0?target.Columns.Where(column=>
            syntax.Fields.Contains(column.Source.ColumnName)&&targetStorage.Kind(column.Source)==MetadataFieldStorage.Join&&
            !crossFields.Contains(column.Source.ColumnName)&&!selfTreeFields.Contains(column.Source.ColumnName))
            .Select(column=>column.Source.ColumnName).ToHashSet(StringComparer.Ordinal):new HashSet<string>(StringComparer.Ordinal);
        bool Logical(string field)=>crossFields.Contains(field)||selfTreeFields.Contains(field)||joinedFields.Contains(field);
        var scopes=new List<(ColumnModel Column,string Source)>();
        var forms=new Dictionary<string,RelationFormBinding>(StringComparer.Ordinal);
        var storage=MetadataStoragePolicy.ForTable(model.Catalog,owner.Source);
        foreach(var term in syntax.Terms)
        foreach(var value in term.Values.Where(value=>value.Kind==FixedConditionValueKind.Variable))
        {
            var variable=value.Text;
            if(variable.StartsWith(RelationConditionForm.Prefix,StringComparison.Ordinal))
            {
                var path=variable[RelationConditionForm.Prefix.Length..].Split('.');
                if(!RelationConditionForm.MatchesOwner(path,owner.Source.TableName))throw new InvalidOperationException("表单变量必须绑定本对象的明确物理属性或原表名槽。");
                var column=owner.Columns.SingleOrDefault(column=>column.JsonName==path[^1]);
                var published = column is not null && page.Readable.Concat(page.Writable).Any(field => field.Source.Id == column.Source.Id);
                var output = !published && owner.Source.IsFunctionTable == 1
                    ? FunctionTableCascadeCompilation.CandidateField(model, owner, page, path[^1]) ??
                        OriginalVisibilityCompilation.FunctionFormSingleName(model, owner, page, path[^1])
                    : null;
                if (!published) column = output?.JsonName == path[^1] ? output : null;
                if (column is null || (owner.Source.IsFunctionTable == 0 && !storage.IsPhysical(column.Source)) ||
                    column.IsJsonArray || (column.IsSystem && column.Source.ColumnName != "yz_project_id") ||
                    ManagerCredentialCompilation.IsCredential(owner, column))
                    throw new InvalidOperationException("表单依赖必须为当前页开放的非凭据标量。");
                var targetColumn=target.Columns.Single(column=>column.Source.ColumnName==term.Field);
                if(!RelationConditionForm.TypesMatch(column.Source.LogicalType,targetColumn.Source.LogicalType))throw new InvalidOperationException("表单依赖与候选字段逻辑类型不一致。");
                var fallback = path.Length == 1 ? new[] { GenerationModel.Camel(owner.Source.TableName), path[0] } : new[] { path[^1] };
                forms.TryAdd(variable, new(variable, column, Array.AsReadOnly(path), Array.AsReadOnly(fallback), output is not null));
                continue;
            }
            if(Logical(term.Field)&&!(allowLogicalSelectionImport&&crossFields.Contains(term.Field)&&MultiTargetParentScope.IsParameter(variable)))
                throw new InvalidOperationException("账号、项目或未证明的父级条件必须使用真实物理字段。");
            if(Metarill.Core.Security.AccountConditionVariables.IsSupported(variable))
            {
                if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||!FixedPageConditionCompilation.IsAccountColumn(target.Columns.Single(column=>column.Source.ColumnName==term.Field)))
                    throw new InvalidOperationException("账号关系条件必须绑定已发布物理ID的等值。");
                continue;
            }
            if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1)
                throw new InvalidOperationException("身份或父键变量只支持原等值绑定。");
            var source=variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase)?"project"
                :variable.Equals("parentId",StringComparison.OrdinalIgnoreCase)||variable.Equals("parent_id",StringComparison.OrdinalIgnoreCase)?"parent"
                :throw new InvalidOperationException("账号扩展变量尚未完成全部入口接入。");
            var scoped=target.Columns.Single(column=>column.Source.ColumnName==term.Field);
            if((scoped.Source.ColumnName=="yz_project_id")!=(source=="project"))throw new InvalidOperationException("项目范围必须绑定真实身份。");
            scopes.Add((scoped,source));
        }
        // 原简单范围继续走既有编译器，避免无配置项目的再生成和兼容边界发生变化。
        if(forms.Count==0&&!syntax.Variables.Any(Metarill.Core.Security.AccountConditionVariables.IsSupported)&&syntax.Terms.All(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)))
            return (GenerationModel.CompileScopes(definition,target.Columns),null);
        foreach(var field in syntax.Fields)
        {
            var column=target.Columns.Single(column=>column.Source.ColumnName==field);
            if(!targetStorage.IsPhysical(column.Source)&&!Logical(field)||column.IsJsonArray||ManagerCredentialCompilation.IsCredential(target,column))
                throw new InvalidOperationException("关系固定条件必须使用非凭据物理字段或已声明的逻辑级联字段。");
        }
        var types=syntax.Fields.ToDictionary(field=>field,field=>target.Columns.Single(column=>column.Source.ColumnName==field).Source.LogicalType,StringComparer.Ordinal);
        FixedConditionSqlPlan.Compile(syntax,types);
        return (scopes.AsReadOnly(),new(definition,syntax,types,Array.AsReadOnly(forms.Values.ToArray()))
        {
            CrossFields=crossFields,SelfTreeFields=selfTreeFields,JoinedFields=joinedFields
        });
    }

    /// <summary>原选择控件的 Excel 条件沿目标页已证明的项目和父字段执行。</summary>
    internal static RelationConditionModel SelectionImport(GenerationModel model,TableModel owner,PageModel page,
        FixedPageQueryPlan query,string definition)
    {
        var (scopes,condition)=Compile(model,owner,page,query.Table,definition,allowLogicalSelectionImport:true);
        if(condition is null||scopes.Any(scope=>!query.IdentityScopes.Any(fixedScope=>
            fixedScope.Column.Source.Id==scope.Column.Source.Id&&fixedScope.Source==scope.Source)))
            throw new InvalidOperationException("Excel 附加条件的项目或父键必须沿用目标页已证明的范围。");
        return condition;
    }

    /// <summary>将导入解析出的整行依赖绑定到窄参数，当前身份仍由宿主提供。</summary>
    internal static string BindImport(RelationConditionModel condition,string plan,string parent)
    {
        var forms=condition.Forms.Count==0?"":"        var formValues=new Dictionary<string,object?>{"+
            string.Join(",",condition.Forms.Select(binding=>"["+JsonSerializer.Serialize(binding.Variable)+
                "]="+BindFormValue(binding.Column,"relationContext["+JsonSerializer.Serialize(binding.Column.JsonName)+"]",",")))+"};\n";
        return forms+$"        var importCondition={plan}.BindVariables(new Dictionary<string,object?>{{{Variables(condition,parent)}}});\n";
    }

    /// <summary>隐藏下拉的最终值校验也须登记实际逻辑条件。</summary>
    internal static bool HasLogicalListFields(TableModel target,string definition)
    {
        if(target.Source.IsRongyu!=0||string.IsNullOrWhiteSpace(definition))return false;
        var syntax=FixedConditionPlan.Compile(definition,target.Columns.Select(column=>column.Source.ColumnName));
        var (cross,tree)=LogicalFields(target,syntax,true);
        return cross.Count>0||tree.Count>0;
    }

    /// <summary>从表级级联结构恢复逻辑字段，控件附加条件不能声明或改写路径。</summary>
    private static (IReadOnlySet<string> Cross,IReadOnlySet<string> Tree) LogicalFields(
        TableModel target,FixedConditionPlan syntax,bool allowed)
    {
        if(!allowed||target.Source.IsRongyu!=0)
            return(new HashSet<string>(StringComparer.Ordinal),new HashSet<string>(StringComparer.Ordinal));
        var columns=target.Columns.Select(column=>column.Source).ToArray();
        return(syntax.Fields.Where(field=>CrossTableStorageColumns.IsLogicalPathField(target.Source,columns,field)).ToHashSet(StringComparer.Ordinal),
            syntax.Fields.Where(field=>CascadeTreeStorageColumns.IsLogicalNameField(target.Source,columns,field)).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>生成静态不可变计划，在首次装载时校验同版运行时；普通请求只绑定真实Actor、目标父及已声明的表单叶值。</summary>
    internal static string Declaration(RelationModel relation,string suffix)=>Declaration(relation.Conditions,"OptionsCondition"+suffix);

    /// <summary>关系候选与原多选导入共用静态参数计划声明。</summary>
    internal static string Declaration(RelationConditionModel? condition,string name)
    {
        if(condition is null)return "";
        var fields=string.Join(", ",condition.Syntax.Fields.Select(field=>JsonSerializer.Serialize(field)));
        var types=string.Join(", ",condition.Types.Select(pair=>"["+JsonSerializer.Serialize(pair.Key)+"] = "+JsonSerializer.Serialize(pair.Value)));
        return "    /// <summary>发布时固定的关系条件；请求不能替换字段、操作符或常量。</summary>\n"
            +$"    private static readonly Metarill.Data.Queries.FixedConditionSqlPlan {name} = Metarill.Data.Queries.FixedConditionSqlPlan.Compile(Metarill.Core.Metadata.FixedConditionPlan.Compile({JsonSerializer.Serialize(condition.Definition)}, new string[] {{ {fields} }}), new Dictionary<string, string> {{ {types} }});\n";
    }

    /// <summary>表单只按声明叶值绑定，客户端不能覆盖当前身份或真实父。</summary>
    internal static string Apply(RelationModel relation,string suffix,string? logicalPlan=null)
    {
        if(relation.Conditions is not {} condition)return "";
        var variables=Variables(condition,"targetParentId");
        if(condition.HasLogicalFields)
        {
            if(logicalPlan is null)throw new InvalidOperationException("下拉逻辑条件缺少已发布读取计划。");
            var parent=DerivedRelationNamesCompilation.EmbedsParentScope(relation)?",targetParentId":"";
            return $"        query=NonRedundantCrossTableScopeSql.ApplyCondition(query,session,{logicalPlan},OptionsCondition{suffix}.BindVariables(new Dictionary<string,object?>{{ {variables} }}),\"options_{suffix}\",actor.ProjectId,locking{parent});\n";
        }
        return $"        query = OptionsCondition{suffix}.Apply(query, session, new Dictionary<string, object?> {{ {variables} }}, \"options_{suffix}\");\n";
    }

    /// <summary>原候选查询、导出和导入共用认证归属；父和表单变量只绑定各自已证明的值。</summary>
    internal static string Variables(RelationConditionModel condition,string parent) => string.Join(", ",condition.Syntax.Variables.Select(variable =>
    {
        var name=JsonSerializer.Serialize(variable);
        var value=variable.StartsWith("formParameters.",StringComparison.Ordinal)?"Metarill.Core.Contracts.FixedConditionFormValue.Require(formValues, "+name+")"
            :variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase)?"actor.ProjectId"
            :Metarill.Core.Security.AccountConditionVariables.IsSupported(variable)?"Metarill.Core.Security.AccountConditionVariables.Require(actor, "+name+")":parent;
        return "["+name+"] = "+value;
    }));

    /// <summary>保存只从默认值及钩子处理后的真实实体读取父字段，不采用客户端候选请求上下文。</summary>
    internal static string WriteQuery(GenerationModel model,TableModel table,PageModel page,RelationModel relation,string number)
    {
        var context=ControlRenderer.RelationContext(page,relation,false);
        if(context.UnresolvedTarget)throw new InvalidOperationException("固定条件写入缺少已证明的目标父上下文。");
        var target=context.TargetParentField is null?null:table.Columns.Single(column=>column.JsonName==context.TargetParentField);
        if(target is not null&&!MetadataStoragePolicy.ForTable(model.Catalog,table.Source).IsPhysical(target.Source))throw new InvalidOperationException("固定条件目标父必须来自真实物理字段。");
        var (check,sourceParent)=WriteSourceScope(model,table,page,relation);
        var exactScope=relation.StoredNameWrite&&!DerivedRelationNamesCompilation.UsesFixedRead(model,relation)?relation.ExcelScopeArgument:"";
        return check+$"            var relationQuery{number} = await OptionsScope{page.Source.Id}_{relation.SourceColumn.Source.Id}Async({sourceParent}, {Value(target)}, actor, cancellationToken, true, false{WriteArgument(relation)}{exactScope});\n"
            +$"            relationQuery{number} = relationQuery{number}.Where(row => relationIds{number}.Contains(row.Id));\n";
    }
    /// <summary>原单选和下拉按钩子处理后的实际来源字段校验，稀疏逻辑父使用已授权的页范围。</summary>
    internal static (string Check,string Parent) WriteSourceScope(GenerationModel model,TableModel table,PageModel page,RelationModel relation)
    {
        if(!relation.CompoundProjectSource&&!relation.CompoundStoredBusinessSource&&
            !(relation.SharedSelfTreeParent is not null&&page.Scopes.Count(scope=>scope.Source=="parent")>1))
            return ("",NonRedundantCrossParentCompilation.Enabled(model,table,page)?"logicalRelationParentId":
                Value(page.Scopes.FirstOrDefault(scope=>scope.Source=="parent").Column));
        var sourceParent=Value(relation.FixedSourceParent);
        var mismatch=page.Scopes.Where(scope=>scope.Source=="parent"&&scope.Column!=relation.FixedSourceParent)
            .Select(scope=>$"{Value(scope.Column)}!={sourceParent}").Distinct(StringComparer.Ordinal);
        return ($"            if ({string.Join(" || ",mismatch)}) throw new InvalidOperationException(\"单值关联来源记录的父键必须一致。\");\n",sourceParent);
    }

    /// <summary>只有声明表单依赖的候选签名增加私有窄值槽，其他生成产物逐字保持。</summary>
    internal static string Signature(RelationModel relation)=>HasForms(relation)?", IReadOnlyDictionary<string, object?>? formValues = null":"";
    /// <summary>仅声明了物理表单变量时扩展候选内部合同。</summary>
    internal static bool HasForms(RelationModel relation)=>relation.Conditions?.Forms.Count>0;
    /// <summary>同一候选表单解析供旧数组、分页和已选回读共用。</summary>
    internal static string ReadArgument(PageModel page, RelationModel relation, string suffix) =>
        HasForms(relation) ? ", formValues: " + ReadExpression(page, relation, suffix) : "";

    /// <summary>只有表单依赖引用本页来源父字段时才把原路由父参数传入。</summary>
    internal static string ReadExpression(PageModel page, RelationModel relation, string suffix)
    {
        if (!HasForms(relation)) return "null";
        var parent = relation.Conditions!.Forms.Any(binding => UsesRouteParent(page, relation, binding));
        return $"ReadOptionsForm{suffix}(request.FormParameters{(parent ? ", request.ParentId" : "")})";
    }

    /// <summary>仅认领实际来源页校验的同一个字段，独立表单父与目标父维持各自的槽。</summary>
    internal static bool UsesRouteParent(PageModel page, RelationModel relation, RelationFormBinding binding) =>
        !relation.FunctionForm && relation.SourceParents.Count > 0 &&
        page.Scopes.Any(scope => scope.Source == "parent" && scope.Column.Source.Id == binding.Column.Source.Id);

    /// <summary>生成固定路径提取器，已发布的来源父值随原父真实校验进入候选范围。</summary>
    internal static string Reader(PageModel page, RelationModel relation, string suffix)
    {
        if (!HasForms(relation)) return "";
        var forms = relation.Conditions!.Forms;
        var parent = forms.Any(binding => UsesRouteParent(page, relation, binding)) ? ", string? parentId" : "";
        var values = forms.Select(binding =>
        {
            var value = UsesRouteParent(page, relation, binding) ? "parentId" :
                "Metarill.Core.Contracts.FixedConditionFormValue.Read(formParameters, new string[] { " +
                string.Join(", ", binding.Path.Select(part => JsonSerializer.Serialize(part))) + " }, new string[] { " +
                string.Join(", ", binding.FallbackPath.Select(part => JsonSerializer.Serialize(part))) + " })";
            return "[" + JsonSerializer.Serialize(binding.Variable) + "] = " + BindFormValue(binding.Column, value);
        });
        return "    /// <summary>只提取已发布联动依赖的标量，不信任客户端身份键。</summary>\n" +
            $"    private static IReadOnlyDictionary<string, object?> ReadOptionsForm{suffix}(JsonElement? formParameters{parent}) => new Dictionary<string, object?> {{ " +
            string.Join(", ", values) + " };\n";
    }
    /// <summary>最终写入从真实实体取值，不能用候选请求缓存伪造依赖。</summary>
    private static string WriteArgument(RelationModel relation)=>!HasForms(relation)?"":", "+EntityValues(relation,"entity");
    /// <summary>写入和导出都从窄投影实际实体取值，生成表达式不接受客户端替换。</summary>
    internal static string EntityValues(RelationModel relation,string entity)=>"new Dictionary<string, object?> { "+string.Join(", ",relation.Conditions!.Forms.Select(binding=>"["+JsonSerializer.Serialize(binding.Variable)+"] = "+entity+"."+binding.Column.Property))+" }";
    /// <summary>导入使用解析拓扑中的默认/原记录/单元格值，缺失时整体拒绝。</summary>
    internal static string ImportArgument(RelationModel relation)=>!HasForms(relation)?"":", new Dictionary<string, object?> { "+string.Join(", ",relation.Conditions!.Forms.Select(binding=>"["+JsonSerializer.Serialize(binding.Variable)+"] = "+BindFormValue(binding.Column,"relationContext["+JsonSerializer.Serialize(binding.Column.JsonName)+"]")))+" }";

    /// <summary>普通标量按逻辑类型绑定，TIME 按来源控件分流日内时刻和总小时。</summary>
    internal static string BindFormValue(ColumnModel column, string json, string separator = ", ") =>
        column.Type == "TimeSpan?"
            ? $"Metarill.Data.Queries.FixedConditionSqlPlan.BindTimeFormValue({json}, {(TimeFieldCompilation.IsClock(column) ? "true" : "false")})"
            : $"Metarill.Data.Queries.FixedConditionSqlPlan.BindScalar({json}{separator}{JsonSerializer.Serialize(column.Source.LogicalType)})";
    /// <summary>仅保留候选外键、依赖及目标父的窄原值，不缓存整个实体或账号。</summary>
    internal static string CaptureMutation(GenerationModel model,TableModel table,PageModel page)
    {
        var fields=MutationFields(model,table,page);return fields.Count==0?"":
            "        // 未登记字段不会持久化，校验不能使用与最终数据库记录不同的手写值。\n"
            +"        var originalCandidateValues = new { "+string.Join(", ",fields.Select(column=>"entity."+column.Property))+" };\n";
    }
    /// <summary>未登记的钩子变化必须恢复或明确提交；创建/复制全部写入实体，不需要这一更新保护。</summary>
    internal static string ValidateMutation(GenerationModel model,TableModel table,PageModel page)=>string.Concat(MutationFields(model,table,page).Select(column=>
        $"        if (!submitted.Contains({JsonSerializer.Serialize(column.Source.ColumnName)}) && !EqualityComparer<{column.Type}>.Default.Equals(entity.{column.Property}, originalCandidateValues.{column.Property})) throw new InvalidOperationException(\"手写规则修改候选关联或依赖时必须登记提交字段。\");\n"));
    /// <summary>完整关系计划决定窄观察字段；没有附加条件的既有生成代码保持逐字不变。</summary>
    private static IReadOnlyList<ColumnModel> MutationFields(GenerationModel model,TableModel table,PageModel page)
    {
        var result=new List<ColumnModel>();
        var fixedTargets=RelationCompilation.ForPage(model,page,true)
            .Where(relation=>relation.StoredNameWrite||RelationCompilation.HasProjectTargetScope(relation.Target,relation.TargetPage)||
                RelationCompilation.HasFixedListIdParent(relation)||relation.CompoundProjectSource||relation.SharedSelfTreeParent is not null||
                relation.ControlParentPageId is not null||
                relation.Target.IsGlobal&&relation.FixedParent is {Global:true,Logical:false}&&
                relation.TargetPage.Scopes.Any(scope=>scope.Source=="parent"));
        // 独立上级由专用候选计划绑定，只有父参数时也必须记录实际外键和上级字段。
        foreach(var relation in RelationCompilation.ForPage(model,page)
            .Where(relation=>relation.Conditions is not null||relation.ControlParentPageId is not null)
            .Concat(fixedTargets).DistinctBy(relation=>relation.SourceColumn.Source.Id))
        {
            result.Add(relation.SourceColumn);
            if(relation.CompoundProjectSource)result.AddRange(page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column));
            if(relation.Conditions is {} conditions)result.AddRange(conditions.Forms.Select(binding=>binding.Column));
            var targetParent=ControlRenderer.RelationContext(page,relation,false).TargetParentField;
            if(targetParent is not null)result.Add(table.Columns.Single(column=>column.JsonName==targetParent));
        }
        MetadataStoragePlan? multiStorage = null;
        foreach (var multi in MultiSelectCompilation.ForService(model, table, page))
        {
            var caches = MultiNameWriteCompilation.ForSource(model, table, multi);
            var parent = multi.WriteParentColumn(table, page);
            // 实时名称也依赖真正持久化的父键。逻辑父级继续由级联写入规则验证。
            var dependencies = multi.CompoundSourceDependencies
                .Concat(!multi.LogicalSourceParent && parent is not null ? [parent] : [])
                .Where(column => (multiStorage ??= MetadataStoragePolicy.ForTable(model.Catalog, table.Source))
                    .IsPhysical(column.Source)).ToArray();
            if (caches.Count == 0 && dependencies.Length == 0) continue;

            result.Add(multi.Source);
            result.AddRange(dependencies);
            if (caches.Count == 0) continue;

            result.AddRange(caches.Select(binding => binding.Cache));
            result.AddRange(page.Scopes.Where(scope => scope.Source == "parent").Select(scope => scope.Column));
            if (multi.TargetParentField is not null && parent is not null) result.Add(parent);
        }
        foreach(var checkbox in DatabaseCheckboxCompilation.ForService(model,table,page)){result.Add(checkbox.Source);result.AddRange(checkbox.Dependencies);}
        result.AddRange(DatabaseCheckboxCompilation.Caches(model,table).Select(binding=>binding.Cache));
        return result.DistinctBy(column=>column.Source.Id).ToArray();
    }
    /// <summary>真实物理父键按原字符串ID协议格式化，空值保持空值。</summary>
    private static string Value(ColumnModel? column)=>column is null?"null":column.Type=="string?"?"entity."+column.Property:"entity."+column.Property+(column.Type=="long"?".ToString(CultureInfo.InvariantCulture)":"?.ToString(CultureInfo.InvariantCulture)");
}
