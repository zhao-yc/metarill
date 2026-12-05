using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    private sealed record RequiredVisibilityPlan(string Name,string Definition,IReadOnlyDictionary<string,ColumnModel> Bindings,
        IReadOnlySet<string> ObjectRoots,IReadOnlySet<string> ConstantDisplays,IReadOnlySet<string> PreparedFields,bool UsesReceipt,bool UsesPropagation);

    /// <summary>只有保存校验已经计算或清空的物理关联值才可用于条件必填。</summary>
    private static bool IsPreparedRequiredValue(GenerationModel model,TableModel table,PageModel page,ColumnModel field)
    {
        if(table.Source.IsRongyu!=1)return false;
        var fieldId=field.Source.Id;
        if(field.IsJsonArray)
        {
            // 只认可当前页实际生成的保存校验及其缓存绑定，不能凭数组类型或相似名称识别。
            if(!field.IsManagedMultiNames)return false;
            return MultiSelectCompilation.ForService(model,table,page).Any(definition=>
                    MultiNameWriteCompilation.ForSource(model,table,definition).Any(binding=>binding.Cache.Source.Id==fieldId))||
                DatabaseCheckboxCompilation.Caches(model,table).Any(binding=>binding.Cache.Source.Id==fieldId&&
                    DatabaseCheckboxCompilation.ForService(model,table,page).Any(definition=>definition.Source.Source.Id==binding.Source.Source.Id));
        }
        return MaterializedDerivedWriteCompilation.ForTable(model,table).Any(binding=>binding.Storage.Source.Id==fieldId)||
            field.IsManagedCascadeName&&(CascadeTreeWriteCompilation.ForService(model,table,page).Any(plan=>plan.Name.Source.Id==fieldId)||
                CrossTableWriteCompilation.ForService(model,table,page).Any(plan=>plan.Levels.Any(level=>level.Name.Source.Id==fieldId)));
    }

    /// <summary>只认可实际刷新并回填实体的混合传播标量，包含经多段联接证明的名称副本。</summary>
    private static bool UsesPropagatedRequiredValue(GenerationModel model,TableModel table,ColumnModel field) =>
        table.Source.IsRongyu==1&&!field.IsJsonArray&&
        MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns.GetValueOrDefault(table.Source.TableName,[])
            .Contains(field.Source.ColumnName,StringComparer.Ordinal);

    /// <summary>页面必填只由显式可写字段声明；级联隐式辅助字段不继承页面规则。</summary>
    private static bool IsPageRequired(GenerationModel model,PageModel page,ColumnModel column) =>
        page.DeclaredWritable.Any(item=>item.Source.Id==column.Source.Id)&&model.Catalog.ConfigPageColumns.Any(field=>
            field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==column.Source.Id&&field.HasRequiredFlag());

    /// <summary>校验规则只能使用同一页面已发布的非冗余结果字段。</summary>
    private static bool HasRequiredProjection(GenerationModel model,TableModel table,PageModel page,ColumnModel column) =>
        table.Source.IsRongyu==0&&NonRedundantReadCompilation.Requires(model,table)&&
        NonRedundantReadCompilation.ForPage(model,table,page).Outputs.Any(output=>output.Storage==column.Source.ColumnName);

    /// <summary>级联路径即使只存末级，页面必填也按已发布的逻辑层位校验。</summary>
    private static bool UsesRequiredCrossReceipt(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(!NonRedundantCrossParentCompilation.IsSlot(model,table,column))return false;
        if(!CrossTableWriteCompilation.ForService(model,table,page).Any(plan=>plan.Levels.Any(level=>level.Id.Source.Id==column.Source.Id))||
            !HasRequiredProjection(model,table,page,column))
            throw new InvalidOperationException("必填显示条件必须引用本页真实可读字段："+column.Source.ColumnName);
        return true;
    }

    /// <summary>已发布的显示规则只读取可证明的实体字段或非冗余页面投影。</summary>
    private static RequiredVisibilityPlan? RequiredVisibility(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(!IsPageRequired(model,page,column)||!column.Source.Extra.TryGetValue("visibleCondition",out var configured)||
            configured.ValueKind==JsonValueKind.Null)return null;
        var definition=configured.ValueKind==JsonValueKind.String?configured.GetString()!:configured.GetRawText();
        if(string.IsNullOrWhiteSpace(definition))return null;
        var rule=ButtonVisibilityRule.Compile(definition);
        if(rule.Fields.Count==0)return null;
        var bindings=new Dictionary<string,ColumnModel>(StringComparer.Ordinal);
        var objectRoots=new HashSet<string>(StringComparer.Ordinal);
        var constantDisplays=new HashSet<string>(StringComparer.Ordinal);
        var preparedFields=new HashSet<string>(StringComparer.Ordinal);
        var usesReceipt=UsesRequiredCrossReceipt(model,table,page,column);
        var usesPropagation=false;
        foreach(var path in rule.Fields)
        {
            var segments=path.Split('.');
            if(segments.Any(part=>part.Length==0||part is "__proto__" or "constructor" or "prototype"))
                throw new InvalidOperationException("必填显示条件包含无效的字段路径。");
            var root=segments[0];
            var field=OriginalVisibilityCompilation.ResolveField(page,root);
            if(field is null&&segments.Length==1&&OriginalVisibilityCompilation.ResolveConstantDisplayField(page,root) is { } constant)
            {
                field=constant;
                constantDisplays.Add(root);
            }
            var implicitName=field is null;
            if(implicitName)field=OriginalVisibilityCompilation.ImplicitDetailName(model,table,page,root);
            if(field is null||field.Source.IsVirtualColumn!=0||
                ManagerCredentialCompilation.IsCredential(table,field)||ExactDataManageValues.IsSensitiveField(field.Source.ColumnName))
                throw new InvalidOperationException("必填显示条件必须引用本页真实可读字段："+root);
            if((implicitName&&table.Source.IsRongyu==0)||UsesRequiredCrossReceipt(model,table,page,field))usesReceipt=true;
            else if(!NonRedundantReadCompilation.Physical(model,table,field))
            {
                if(!HasRequiredProjection(model,table,page,field))
                    throw new InvalidOperationException("必填显示条件必须引用本页真实可读字段："+root);
                usesReceipt=true;
            }
            else if(field.IsManagedCascadeName||field.IsManagedMultiNames||GenerationModel.Enabled(field.Source.Extra,"isJoinColumn"))
            {
                var prepared=IsPreparedRequiredValue(model,table,page,field);
                var propagated=!prepared&&UsesPropagatedRequiredValue(model,table,field);
                if(!prepared&&!propagated)
                    throw new InvalidOperationException("必填显示条件缺少可验证的关联值："+root);
                preparedFields.Add(field.Source.Id);
                usesPropagation|=propagated;
            }
            if(field.IsJsonArray)
            {
                if(ButtonVisibilityRule.ArrayLengthRoot(path) is null && (segments.Length!=1||!rule.UsesOnlyBlankChecks(path)))
                    throw new InvalidOperationException("必填显示条件的数组字段只允许判空、判非空或比较长度："+root);
            }
            else if(segments.Length>1)
            {
                if(!field.Source.LogicalType.Equals("json",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("必填显示条件嵌套字段需要JSON对象："+root);
                objectRoots.Add(root);
            }
            bindings[root]=field;
        }
        return new("RequiresVisible"+page.Source.Id+"_"+column.Source.Id,definition,bindings,objectRoots,constantDisplays,preparedFields,usesReceipt,usesPropagation);
    }

    /// <summary>更新前保存窄快照，省略关联时使用锁定记录中实际保持的关联值。</summary>
    private static string CaptureRequiredVisibilityValues(GenerationModel model,TableModel table,PageModel page)
    {
        var fields=page.Writable.Select(column=>RequiredVisibility(model,table,page,column)).OfType<RequiredVisibilityPlan>()
            .SelectMany(rule=>rule.Bindings.Values.Where(field=>rule.PreparedFields.Contains(field.Source.Id)))
            .DistinctBy(field=>field.Source.Id).ToArray();
        if(fields.Length==0)return "";
        var values=string.Join(", ",fields.Select(field=>$"[{Literal(field.Source.ColumnName)}] = entity.{field.Property}"));
        return $"        var originalRequiredValues = new Dictionary<string,object?>(StringComparer.Ordinal) {{ {values} }};\n";
    }

    /// <summary>生成固定显示规则与窄字段读取，不从请求接收条件JSON或隐藏状态。</summary>
    private static string RequiredVisibilityDeclarations(GenerationModel model,TableModel table,PageModel page)
    {
        var result=new StringBuilder();
        foreach(var column in page.Writable)
        {
            if(RequiredVisibility(model,table,page,column) is not {} rule)continue;
            var values=string.Join(", ",rule.Bindings.Select(pair =>
            {
                var access = "entity." + pair.Value.Property;
                var constantDisplay = rule.ConstantDisplays.Contains(pair.Key);
                if(rule.PreparedFields.Contains(pair.Value.Source.Id))
                {
                    var field=Literal(pair.Value.Source.ColumnName);
                    var retained=$"original is not null && submitted is not null && !submitted.Contains({field})";
                    if(constantDisplay)
                    {
                        var label=ConstantDisplayExpression(pair.Value,$"({retained} ? ({pair.Value.Type})original[{field}] : {access})");
                        return $"[{Literal(pair.Key)}] = {label}";
                    }
                    // 先选真实缓存再解码，显式改选可以替换旧的不合法缓存。
                    var actual=pair.Value.IsJsonArray
                        ? $"RequiredFieldValue.VisibilityArray({retained} ? (string?)original[{field}] : {access})"
                        : $"{retained} ? original[{field}] : (object?){access}";
                    return $"[{Literal(pair.Key)}] = {actual}";
                }
                // 同一标签也用于详情回显，原请求不会承载派生显示名。
                if(constantDisplay)
                {
                    var label=rule.UsesReceipt ? access+"Show" : ConstantDisplayExpression(pair.Value,access);
                    return $"[{Literal(pair.Key)}] = {label}";
                }
                // 原附件坏文本沿回显按空处理，其他数组继续使用原必填数组的类型校验。
                var value = rule.UsesReceipt&&pair.Value.IsJsonArray ? access
                    : pair.Value.IsLegacyMedia ? $"LegacyMediaValue.Project({access})"
                    : pair.Value.IsJsonArray ? $"RequiredFieldValue.VisibilityArray({access})"
                    : rule.ObjectRoots.Contains(pair.Key) ? $"RequiredFieldValue.VisibilityObject({access})" : access;
                return $"[{Literal(pair.Key)}] = {value}";
            }));
            // 同一绑定表给日期与 TIME 提供类型，仍跳过 JSON 对象根和普通常量标签。
            var typedBindings=rule.Bindings.Where(pair=>!rule.ObjectRoots.Contains(pair.Key)&&
                !rule.ConstantDisplays.Contains(pair.Key)).ToArray();
            string Modes(Func<ColumnModel,bool?> type)
            {
                var entries=typedBindings.Select(pair=>(pair.Key,Mode:type(pair.Value)))
                    .Where(pair=>pair.Mode.HasValue)
                    .Select(pair=>$"[{Literal(pair.Key)}] = {(pair.Mode==true?"true":"false")}").ToArray();
                return entries.Length==0?"":", new Dictionary<string,bool>(StringComparer.Ordinal) { "+string.Join(", ",entries)+" }";
            }
            var calendarArgument=Modes(OriginalVisibilityCompilation.CalendarDateOnly);
            var timeArgument=Modes(OriginalVisibilityCompilation.TimeIsClock);
            if(timeArgument.Length>0&&calendarArgument.Length==0)calendarArgument=", null";
            var valueParameters=rule.PreparedFields.Count==0 ? "" :
                ", IReadOnlyDictionary<string,object?>? original=null, ISet<string>? submitted=null";
            var valueType=rule.UsesReceipt ? $"{page.Name}Vo" : table.EntityType;
            result.AppendLine($"    private static readonly global::Metarill.Core.Metadata.ButtonVisibilityRule {rule.Name}Rule=global::Metarill.Core.Metadata.ButtonVisibilityRule.Compile({Literal(rule.Definition)}{calendarArgument}{timeArgument});");
            result.AppendLine($"    private static bool {rule.Name}({valueType} entity{valueParameters})=>{rule.Name}Rule.Matches(new Dictionary<string,object?>{{ {values} }});");
        }
        return result.ToString();
    }

    /// <summary>以事务中的实际回读校验关系依赖的必填项，失败时在通知观察者之前回滚。</summary>
    private static string RequiredReceiptValidation(GenerationModel model,TableModel table,PageModel page,string operation)
    {
        var result=new StringBuilder();
        foreach(var column in page.Writable)
        {
            if(!IsPageRequired(model,page,column))continue;
            var rule=RequiredVisibility(model,table,page,column);
            if(rule is not { UsesReceipt:true }&&!UsesRequiredCrossReceipt(model,table,page,column))continue;
            if(result.Length==0)
                result.AppendLine($"        var requiredReceipt = {RoleResult(model,table,page,operation)};");
            var value=$"requiredReceipt.{column.Property}";
            var missing=column.IsJsonArray
                ? $"{value} is not {{ ValueKind: JsonValueKind.Array }} || {value}.Value.GetArrayLength()==0"
                : RequiredMissing(model,table,page,column,value);
            var condition=rule is null ? missing : $"{rule.Name}(requiredReceipt) && ({missing})";
            result.AppendLine($"        if ({condition}) throw BusinessRuleException.RequiredField({Literal(RequiredFieldName(column))});");
        }
        return result.ToString();
    }

    /// <summary>只在当前页的关系副本刷新完之后校验，失败时原写入和所有副本共用事务回滚。</summary>
    private static string RequiredPropagationValidation(GenerationModel model,TableModel table)
    {
        var result=new StringBuilder();
        foreach(var page in table.Pages)
        {
            var checks=new StringBuilder();
            foreach(var column in page.Writable)
            {
                if(RequiredVisibility(model,table,page,column) is not { UsesPropagation:true } rule)continue;
                var missing=RequiredMissing(model,table,page,column,$"entity.{column.Property}");
                checks.AppendLine($"            if ({rule.Name}(entity, originalRequiredValues, submitted) && ({missing})) throw BusinessRuleException.RequiredField({Literal(RequiredFieldName(column))});");
            }
            if(checks.Length>0)
                result.AppendLine($"        if (!deleting && pageId == {Literal(page.Source.Id)})").AppendLine("        {")
                    .Append(checks).AppendLine("        }");
        }
        return result.ToString();
    }

    /// <summary>更新传写前锁定的旧名称，新增和复制直接读取本次刷新结果。</summary>
    private static string RequiredPropagationArgument(GenerationModel model,TableModel table,PageModel page) =>
        HasPropagatedRequiredValidation(model,table,page) ? ", originalRequiredValues: originalRequiredValues" : "";

    /// <summary>判断导入是否必须经过逐行副本刷新及后置校验。</summary>
    internal static bool HasPropagatedRequiredValidation(GenerationModel model,TableModel table,PageModel page) =>
        page.Writable.Any(column=>RequiredVisibility(model,table,page,column) is { UsesPropagation:true });

    private static string RequiredFieldName(ColumnModel column) =>
        string.IsNullOrWhiteSpace(column.Source.Name) ? column.Source.ColumnName : column.Source.Name;

    /// <summary>实际文本节点的必填和保存采用相同空白规则，名称和普通文本沿用各自验证。</summary>
    private static string RequiredMissing(GenerationModel model,TableModel table,PageModel page,ColumnModel column,string value)
    {
        if(column.Type=="byte[]?")return $"{value} is null || {value}.Length==0";
        if(column.IsJsonArray)return $"Metarill.Core.Contracts.RequiredFieldValue.IsEmptyArray({value})";
        if(column.Type!="string?")return $"{value} is null";
        var textKey=CascadeTreeReadCompilation.ForService(model,table,page).Any(plan=>plan.TextKey&&plan.Source==column)||
            CrossTableWriteCompilation.ForService(model,table,page).Any(plan=>plan.Levels.Any(level=>level.Read.TextKey&&level.Id==column));
        return $"{CrossTableWriteRenderer.BlankCheck(textKey)}({value})";
    }
}
