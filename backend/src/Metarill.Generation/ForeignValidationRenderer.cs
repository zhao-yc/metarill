using System.Globalization;
using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>明确关联在写入前核对目标记录；更新只检查实际提交的关系字段。</summary>
internal static class ForeignValidationRenderer
{
    /// <summary>绑定元数据声明的目标，未知外部控件不会按任意表名查询。</summary>
    public static TableModel? Target(GenerationModel model, ColumnModel column)
    {
        // 固定目录只认已声明的候选。历史表存在时，仍不能按字段名把 C# 目录推断成数据库外键。
        if (FixedOptionCatalogCompilation.HasDeclaration(column)) return null;
        if (!string.IsNullOrWhiteSpace(column.Source.LinkConfigTableId)) return model.Tables.SingleOrDefault(table => table.Source.Id == column.Source.LinkConfigTableId);
        if (column.Source.ControlKind == "MultiCheckBoxDatabase") return model.Tables.SingleOrDefault(table => table.Source.TableName == column.Source.ControlDetail);
        var list = column.Source.ControlKind == "List";

        if (column.Source.ControlKind is "List" or "SelectPage" or "MultiSelectPage" && !JavaWhitespace.IsBlank(column.Source.ControlDetail))
        {
            using var detail = JsonDocument.Parse(column.Source.ControlDetail);
            // 原下拉和单选的空标量不能遮住已发布的旧关联页。
            bool Declared(string key, out JsonElement value) =>
                detail.RootElement.TryGetProperty(key, out value) && !JavaWhitespace.IsBlank(value.ToString());
            if (Declared("tableId", out var tableId)) return model.Tables.SingleOrDefault(table => table.Source.Id == tableId.ToString());
            if (Declared("table", out var tableName)) return model.Tables.SingleOrDefault(table => table.Source.TableName == tableName.ToString());
            if (Declared("pageId", out var pageId)) return model.Tables.SingleOrDefault(table => table.Pages.Any(page => page.Source.Id == pageId.ToString()));
        }
        var linkedPage = column.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        // 明确关联页的普通外键和选择控件共用发布目录。目标页缺失时不按字段别名串到其它表。
        if (!string.IsNullOrWhiteSpace(linkedPage))
            return model.Tables.SingleOrDefault(table => Owned(table.Source) &&
                table.Pages.Any(page => page.Source.Id == linkedPage && Owned(page.Source)));
        if (list)
            return model.Tables.SingleOrDefault(table => Owned(table.Source) &&
                table.Source.TableName == MetadataNames.LegacySingleTargetName(column.Source));
        var suffix = column.Source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) ? "_ids" : "_id";
        if (!column.Source.ColumnName.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var name = column.Source.ColumnName[..^suffix.Length];
        return model.Tables.SingleOrDefault(table => table.Source.TableName == name);

        bool Owned(MetadataRecord record) =>
            record.YzProjectId.Length == 0 || record.YzProjectId == model.Catalog.YzProjectId;
    }
    /// <summary>调用 Service 规则后的实体值必须仍指向当前项目有效记录。</summary>
    public static string Render(GenerationModel model, TableModel table, PageModel page)
    {
        var controlParentPlans=new StringBuilder();
        var mergeParent=GlobalCachedParentCompilation.ForAppendRecheck(model,table,page);
        var result = new StringBuilder().AppendLine("    /// <summary>不接受跨项目或已删除的关联；省略字段不触发覆盖或清空。</summary>")
            .AppendLine($"    private async Task ValidateRelations{page.Source.Id}Async({table.EntityType} entity, RuntimeActor actor, bool creating, ISet<string> submitted, CancellationToken cancellationToken{(ImportRenderer.RelationOperationAware(model,table,page)?", RecordMutationOperation? cascadeOperation = null":"")}{SharedCrossTableRenderer.Signature(model,table,page)}{(GlobalCachedParentCompilation.HasCombinedCandidate(model,table,page)?", string? lockedParentId = null":"")}{(mergeParent is not null?", Metarill.Data.Queries.MySqlExactParentCandidate.ImportRecheck? parentRecheck = null, int? mergedCandidate = null":"")}{(GlobalCachedParentCompilation.CanDeferAppendCandidate(model,table,page)?", bool deferParentCandidate = false":"")}{(NonRedundantCrossParentCompilation.UsesRelationParent(model,table,page)?", string? logicalRelationParentId = null":"")})")
            .AppendLine("    {").AppendLine("        await Task.CompletedTask;").Append(SharedCrossTableRenderer.ValidateAll(model,table,page));
        var crossFields=CrossTableWriteCompilation.ForService(model,table,page).SelectMany(plan=>plan.Levels).SelectMany(level=>new[]{level.Id.Source.Id,level.Name.Source.Id}).ToHashSet(StringComparer.Ordinal);
        var derived = MaterializedDerivedWriteCompilation.ForTable(model, table)
            .Concat(table.Columns.Select(column => NonRedundantSelectionCompilation.StoredOverrideBinding(model, table, page, column))
                .OfType<MaterializedDerivedWriteBinding>()
                .Where(binding=>!GenerationModel.Enabled(binding.Storage.Source.Extra,"isJoinColumn")))
            .Where(binding=>!crossFields.Contains(binding.Storage.Source.Id)).ToArray();
        var cascadeNames=CascadeTreeWriteCompilation.ForService(model,table,page).Select(plan=>plan.Name.Source.Id).Concat(crossFields).ToHashSet(StringComparer.Ordinal);
        var checkboxCaches=DatabaseCheckboxCompilation.Caches(model,table).ToLookup(binding=>binding.Source.Source.Id);
        var multiReadNames=MultiNameWriteCompilation.ForTable(model,table).Select(binding=>binding.Cache.Source.Id).Concat(MultiSelectCompilation.ForService(model,table,page).Where(multi=>multi.Names is not null).Select(multi=>multi.Names!.Source.Id)).Concat(DatabaseCheckboxCompilation.ForService(model,table,page).Where(def=>def.Names is not null).Select(def=>def.Names!.Source.Id)).Concat(checkboxCaches.SelectMany(group=>group).Select(binding=>binding.Cache.Source.Id)).ToHashSet(StringComparer.Ordinal);
        // 未证明的派生值不能借默认值、复制或手写钩子的submitted集合绕过严格DTO。
        foreach (var storage in table.Columns.Where(column => GenerationModel.Enabled(column.Source.Extra, "isJoinColumn") && !multiReadNames.Contains(column.Source.Id) && !derived.Any(binding => binding.Storage.Source.Id == column.Source.Id)&&!cascadeNames.Contains(column.Source.Id)))
            result.AppendLine($"        if (creating ? entity.{storage.Property} is not null : submitted.Contains({Literal(storage.Source.ColumnName)})) throw new InvalidOperationException({Literal("物理派生写入尚未证明：" + storage.Source.ColumnName)});");
        foreach (var binding in derived)
            result.AppendLine($"        if (!creating && submitted.Contains({Literal(binding.Storage.Source.ColumnName)}) && !submitted.Contains({Literal(binding.ForeignKey.Source.ColumnName)})) throw new InvalidOperationException(\"派生字段只能随已声明关联重算。\");")
                .AppendLine($"        if ((creating || submitted.Contains({Literal(binding.ForeignKey.Source.ColumnName)})) && entity.{binding.ForeignKey.Property} is null) {{ entity.{binding.Storage.Property} = null; submitted.Add({Literal(binding.Storage.Source.ColumnName)}); }}");
        var constantRelations = RelationCompilation.ForPage(model,page).Concat(RelationCompilation.ForPage(model,page,true)
            .Where(relation=>DerivedRelationNamesCompilation.UsesFixedRead(model,relation)||DerivedRelationNamesCompilation.UsesLogicalPage(relation)||
                RelationCompilation.HasFixedTargetScope(relation.Target,relation.TargetPage)||relation.ScopedStoredSingle||relation.SharedTextParent is not null||relation.SharedSelfTreeParent is not null||relation.Target.IsGlobal||relation.StoredNameWrite))
            .GroupBy(relation=>relation.SourceColumn.Source.Id)
            .Select(group=>group.FirstOrDefault(relation=>relation.StoredNameWrite)??group.First())
            .Where(relation=>relation.Conditions is not null||relation.TargetPage.Condition is not null||relation.Target.IsGlobal||relation.StoredNameWrite||
                RelationCompilation.HasFixedTargetScope(relation.Target,relation.TargetPage)||relation.ScopedStoredSingle||relation.SharedTextParent is not null||relation.SharedSelfTreeParent is not null||
                RelationCompilation.HasFixedListIdParent(relation)||
                DerivedRelationNamesCompilation.UsesSelfTreeExact(relation)||DerivedRelationNamesCompilation.UsesExactSingle(relation))
            .ToDictionary(relation=>relation.SourceColumn.Source.Id);
        var shortCheckboxParent=page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Type=="int?")
            ?MultiGlobalParentCompilation.CheckboxPageParent(model,table,page):null;
        bool ShortCheckboxParent(ColumnModel column)=>column.Type=="int?"&&
            shortCheckboxParent is {Logical:false}&&shortCheckboxParent.HasTarget(column.Source.Id);
        var number = 0;
        foreach (var column in table.Columns.Where(column => FixedOptionCatalogCompilation.Resolve(model, page, column).Declared ||
            !column.IsSystem && (column.Source.ControlKind=="CascadeTree" || column.Type is "long?" or "string?" || ShortCheckboxParent(column))))
        {
            var fixedCatalog = FixedOptionCatalogCompilation.Resolve(model, page, column);
            if (fixedCatalog.Declared)
            {
                result.AppendLine($"        if (creating || submitted.Contains({Literal(column.Source.ColumnName)}))");
                result.AppendLine(fixedCatalog.Definition is not null
                    ? $"            Metarill.Core.Metadata.TemplateVersionCatalog.RequireSupported(entity.{column.Property});"
                    : $"            throw new InvalidOperationException({Literal(fixedCatalog.Reason!)});");
                continue;
            }
            if(column.Source.ControlKind=="CascadeTree"){result.Append(CascadeTreeWriteRenderer.Validation(model,table,page,column));continue;}
            if(crossFields.Contains(column.Source.Id))continue;
            var constantRelation = constantRelations.GetValueOrDefault(column.Source.Id);
            if(page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==column.Source.Id)&&
                (ShortCheckboxParent(column)||MultiGlobalParentCompilation.PhysicalScopeTarget(model,table,page) is not null))
            {
                var rowCondition=column.Source.ControlKind is ("List" or "SelectPage")&&table.Source.IsRongyu is 0 or 1&&
                    (!table.IsGlobal||GlobalSingleRelationTarget.HasIndependentGlobalParentPage(model.Catalog,table.Source,page.Source))&&
                    constantRelation is {Target.IsGlobal:true}&&
                    (constantRelation.Conditions?.Forms.Count>0||constantRelation.ControlParentPageId is not null||
                        constantRelation.FixedParent is {Global:true,Logical:false}&&
                        constantRelation.TargetPage.Scopes.Any(scope=>scope.Source=="parent"))&&
                    page.Scopes.Count(scope=>scope.Source=="parent")==1&&
                    (!constantRelation.Target.Columns.Any(field=>field.Source.ColumnName=="yz_project_id")||
                        GlobalCrossTableTarget.IsProjectPhysicalSinglePage(model.Catalog,constantRelation.Target.Source,
                            constantRelation.TargetPage.Source,allowListPage:column.Source.ControlKind=="List")||
                        GlobalCrossTableTarget.HasExactSingleProjectScope(model.Catalog,constantRelation.Target.Source,constantRelation.TargetPage.Source));
                if(!rowCondition)
                {
                    // 按写入前的真实物理键复核，手写规则修改实体也不能绕过父页条件。
                    var key=column.Type=="string?"?$"entity.{column.Property}":$"entity.{column.Property}?.ToString(CultureInfo.InvariantCulture)";
                    result.AppendLine($"        if(creating||submitted.Contains({Literal(column.Source.ColumnName)})) await ValidateParents{page.Source.Id}Async({key},actor,cancellationToken);");
                    continue;
                }
                // 有来源依赖的单值父关系继续使用原关联写前校验，依赖字段改动也会触发。
                if(Metarill.Data.Queries.NonRedundantReads.CompileExactGlobalListParent(model.Catalog,table.Source.Id,page.Source.Id,column.Source.Id) is null)
                    _=Metarill.Data.Queries.NonRedundantReads.CompileRecordGlobalListParent(model.Catalog,table.Source.Id,page.Source.Id,column.Source.Id);
            }
            if(column.Source.ControlKind is not("List" or "SelectPage")&&
                MultiGlobalParentCompilation.FunctionListParentBinding(model,table,page,column) is {} functionList)
            {
                // 隐藏字段的默认值和手写钩子提交仍要校验实际父页。
                var trigger=$"(creating || submitted.Contains({Literal(column.Source.ColumnName)})) && entity.{column.Property} is not null";
                if(functionList.ControlParentPageId is null)
                {
                    var key=column.Type=="string?"?$"entity.{column.Property}":$"entity.{column.Property}?.ToString(CultureInfo.InvariantCulture)";
                    result.AppendLine($"        if ({trigger}) await ValidateParents{page.Source.Id}Async({key},actor,cancellationToken);");
                }
                else
                {
                    var plan="ControlGlobalParent"+page.Source.Id+"_"+column.Source.Id;
                    controlParentPlans.Append(MultiGlobalParentCompilation.Declaration(model,functionList,plan));
                    result.AppendLine($"        if ({trigger})").AppendLine("        {")
                        .AppendLine($"            var controlParentKey={IdExpression(column)};");
                    if(column.Type=="string?")
                        result.AppendLine($"            if(entity.{column.Property}!=controlParentKey.ToString(CultureInfo.InvariantCulture)) throw new ArgumentException(\"关联父键必须是规范正整数。\");");
                    result.AppendLine(MultiGlobalParentCompilation.Check(plan,"controlParentKey","true")).AppendLine("        }");
                }
                continue;
            }
            if(column.Source.ControlKind is not("List" or "SelectPage")&&
                MultiGlobalParentCompilation.SingleParentBinding(model,table,page,column) is {} fixedParent)
            {
                var key=IdExpression(column);
                var plan="OptionsGlobalParent"+page.Source.Id+"_"+fixedParent.Foreign.Source.Id;
                result.AppendLine($"        if((creating||submitted.Contains({Literal(column.Source.ColumnName)}))&&entity.{column.Property} is not null)")
                    .AppendLine("        {");
                if(column.Type=="string?")
                    result.AppendLine($"            if(entity.{column.Property}!={key}.ToString(CultureInfo.InvariantCulture)) throw new ArgumentException(\"关联父键必须是规范正整数。\");");
                result.AppendLine(MultiGlobalParentCompilation.Check(plan,key,"true")).AppendLine("        }");
                continue;
            }
            if (column.Source.ControlKind == "MultiSelectPage")
            {
                var multi = MultiSelectCompilation.Resolve(model, table, page, column, forService: true);
                if (multi.Definition is { } definition)
                {
                    var dependency = definition.TargetParentField is null ? null : table.Columns.Single(field => field.JsonName == definition.TargetParentField).Source.ColumnName;
                    var sources=definition.CompoundSourceDependencies.Select(field=>field.Source.ColumnName)
                        .Concat(dependency is null?[]:[dependency]).Distinct(StringComparer.Ordinal);
                    var trigger=string.Concat(sources.Select(field=>" || submitted.Contains("+Literal(field)+")"));
                    var cacheTrigger=string.Concat(MultiNameWriteCompilation.ForSource(model,table,definition).Select(binding=>" || submitted.Contains("+Literal(binding.Cache.Source.ColumnName)+")"));trigger+=cacheTrigger;
                    result.AppendLine($"        if (creating || submitted.Contains({Literal(column.Source.ColumnName)}){trigger}) await ValidateMulti{page.Source.Id}_{column.Source.Id}Async(entity, actor, submitted, creating || submitted.Contains({Literal(column.Source.ColumnName)}){cacheTrigger}, cancellationToken{(ImportRenderer.RelationOperationAware(model,table,page)?", cascadeOperation":"")}{(definition.LogicalSourceParent?", logicalRelationParentId: logicalRelationParentId":"")});");
                }
                else result.AppendLine($"        if ((creating || submitted.Contains({Literal(column.Source.ColumnName)})) && entity.{column.Property} is not null) throw new InvalidOperationException({Literal(multi.Reason!)});");
                continue;
            }
            if(DatabaseCheckboxCompilation.Generic(table,column))
            {
                var resolved=DatabaseCheckboxCompilation.Resolve(model,table,page,column,forService:true);
                if(resolved.Definition is {} checkbox)
                {
                    var trigger="creating || submitted.Contains("+Literal(column.Source.ColumnName)+")"+string.Concat(checkbox.Dependencies.Concat(checkbox.Names is {} checkboxName?[checkboxName]:[]).Concat(checkboxCaches[column.Source.Id].Select(binding=>binding.Cache)).DistinctBy(field=>field.Source.Id).Select(field=>" || submitted.Contains("+Literal(field.Source.ColumnName)+")"));
                    result.AppendLine($"        if({trigger})await ValidateCheckbox{page.Source.Id}_{column.Source.Id}Async(entity,actor,submitted,cancellationToken{(ImportRenderer.RelationOperationAware(model,table,page)?",cascadeOperation":"")}{(checkbox.LogicalSourceParent?", logicalRelationParentId: logicalRelationParentId":"")});");
                }
                else result.AppendLine($"        if((creating||submitted.Contains({Literal(column.Source.ColumnName)}))&&entity.{column.Property} is not null)throw new InvalidOperationException({Literal(resolved.Reason!)});");
                continue;
            }
            if (column.Source.ControlKind == "MultiCheckBoxDatabase" && FixedRoleCheckboxCompilation.Resolve(model,table,page,column).Definition is not null)
            {
                result.AppendLine($"        if ((creating || submitted.Contains({Literal(column.Source.ColumnName)})) && entity.{column.Property} is not null)")
                    .AppendLine("        {")
                    .AppendLine($"            var roleIds = RoleCheckboxValue.Parse(entity.{column.Property}).Distinct().ToArray();")
                    .AppendLine($"            if (await RoleOptionsScope{page.Source.Id}(actor).Where(role => roleIds.Contains(role.Id)).CountAsync(cancellationToken) != roleIds.Length) throw new InvalidOperationException(\"角色不存在、已删除或不在当前工作区真实后台范围。\");")
                    .AppendLine("        }");
                continue;
            }
            if(table.Source.IsRongyu==0&&column.Source.ControlKind=="SelectPage")
            {
                result.Append(NonRedundantSelectionRenderer.Validate(model,table,page,column));continue;
            }
            var target = Target(model, column);
            var knownRelation = column.Source.ControlKind is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" || !string.IsNullOrWhiteSpace(column.Source.LinkConfigTableId);
            if (target is null && !knownRelation) continue;
            number++;
            var constantContext = constantRelation is null ? null : ControlRenderer.RelationContext(page, constantRelation, false);
            var unresolvedFormParent = constantContext?.UnresolvedTarget == true && RelationConditionsCompilation.HasForms(constantRelation!);
            var constantDependency = constantContext?.TargetParentField;
            var constantDependencyColumn = constantDependency is null ? null : table.Columns.Single(field=>field.JsonName==constantDependency);
            var constantTrigger = "creating || submitted.Contains("+Literal(column.Source.ColumnName)+")"+(constantDependencyColumn is null?"":" || submitted.Contains("+Literal(constantDependencyColumn.Source.ColumnName)+")");
            // 持久业务父字段发生变化时要重验仍保留的关系。
            if(constantRelation is {CompoundStoredBusinessSource:true}||
                constantRelation is {SharedInt32CrossParent:true,LogicalSourceParent:false})
                foreach(var scope in page.Scopes.Where(scope=>scope.Source=="parent"))
                    constantTrigger+=" || submitted.Contains("+Literal(scope.Column.Source.ColumnName)+")";
            foreach(var dependent in (constantRelation?.Conditions?.Forms.Select(binding=>binding.Column)??[]).DistinctBy(field=>field.Source.Id))
                if(dependent.Source.Id!=column.Source.Id&&dependent.Source.Id!=constantDependencyColumn?.Source.Id)constantTrigger+=" || submitted.Contains("+Literal(dependent.Source.ColumnName)+")";
            // 父来源尚不明确时，任何可能改变现有关联范围的父字段写入都不能绕开复核。
            if (unresolvedFormParent)
                foreach (var parent in table.Columns.Where(candidate => candidate != column &&
                    constantRelation!.TargetParents.Any(targetParent => targetParent.Source.Id == candidate.Source.LinkConfigTableId) &&
                    !constantRelation.Conditions!.Forms.Any(binding => binding.Column == candidate)))
                    constantTrigger += " || submitted.Contains(" + Literal(parent.Source.ColumnName) + ")";
            result.AppendLine($"        if (({constantTrigger}) && entity.{column.Property} is not null)").AppendLine("        {");
            if (target is null)
                result.AppendLine($"            throw new InvalidOperationException({Literal("关联目标尚未移植：" + column.Source.Name)});");
            else if (unresolvedFormParent)
                result.AppendLine("            throw new InvalidOperationException(\"固定条件写入缺少已证明的目标父上下文。\");");
            else
            {
                // 数字文本外键与目标主键共用唯一表示；依赖变化触发重验时也登记实际归一化写入。
                if(column.Type=="string?"&&!column.IsJsonArray)result.AppendLine($"            var canonicalRelation{number}=long.Parse(entity.{column.Property},CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);")
                    .AppendLine($"            if(entity.{column.Property}!=canonicalRelation{number}){{entity.{column.Property}=canonicalRelation{number};submitted.Add({Literal(column.Source.ColumnName)});}}");
                if (column.IsJsonArray)
                    result.AppendLine($"            using var relation{number} = JsonDocument.Parse(entity.{column.Property});")
                        .AppendLine($"            if (relation{number}.RootElement.ValueKind != JsonValueKind.Array) throw new ArgumentException(\"多值关联必须为数组。\");")
                        .AppendLine($"            var relationIds{number} = relation{number}.RootElement.EnumerateArray().Select(value => long.Parse(value.ToString(), CultureInfo.InvariantCulture)).Distinct().ToArray();");
                else
                    result.AppendLine($"            var relationIds{number} = new[] {{ {IdExpression(column)} }};");
                var assignments = derived.Where(binding => binding.ForeignKey.Source.Id == column.Source.Id).ToArray();
                var combineParent = constantRelation is not null && assignments.Length==0 && !column.IsJsonArray &&
                    GlobalCachedParentCompilation.CanCombineCandidate(model,table,page,constantRelation);
                if(combineParent)
                {
                    var softDelete=target.Columns.Any(candidate=>candidate.Source.ColumnName=="delete_no")?"true":"false";
                    result.AppendLine($"            if (lockedParentId == relationIds{number}[0].ToString(CultureInfo.InvariantCulture) && Metarill.Data.Queries.MySqlExactParentCandidate.CanUse(session))")
                        .AppendLine("            {").AppendLine("                ValidateActor(actor);")
                        .AppendLine(mergeParent?.SourceColumn==column
                            ?$"                if (mergedCandidate is {{ }} status) Metarill.Data.Queries.MySqlExactParentCandidate.RequireCandidate(status);\n"+
                             $"                else {(GlobalCachedParentCompilation.CanDeferAppendCandidate(model,table,page)?"if (!deferParentCandidate) ":"")}await Metarill.Data.Queries.MySqlExactParentCandidate.RequireAsync(session,{Literal(target.Source.TableName)},relationIds{number}[0],{softDelete},OptionsPageCondition{page.Source.Id}_{column.Source.Id},cancellationToken,parentRecheck);"
                            :$"                await Metarill.Data.Queries.MySqlExactParentCandidate.RequireAsync(session,{Literal(target.Source.TableName)},relationIds{number}[0],{softDelete},OptionsPageCondition{page.Source.Id}_{column.Source.Id},cancellationToken);")
                        .AppendLine("            }").AppendLine("            else").AppendLine("            {");
                }
                if (constantRelation is not null) result.Append(RelationConditionsCompilation.WriteQuery(model,table,page,constantRelation,number.ToString(CultureInfo.InvariantCulture)));
                else result.AppendLine($"            var relationQuery{number} = session.Select<{target.EntityType}>().Where(row => relationIds{number}.Contains(row.Id));");
                if (target.Columns.Any(candidate => candidate.Source.ColumnName == "delete_no")) result.AppendLine($"            relationQuery{number} = relationQuery{number}.Where(row => row.DeleteNo == null);");
                var project = target.Columns.SingleOrDefault(candidate => candidate.Source.ColumnName == "yz_project_id");
                if (project is not null && !target.IsGlobal)
                    result.AppendLine($"            relationQuery{number} = relationQuery{number}.Where(row => row.{project.Property} == {ProjectExpression(project)});");
                else if (project is null && !target.IsGlobal)
                    result.AppendLine($"            if (relationIds{number}.Length != 0) throw new InvalidOperationException(\"关联目标未声明项目归属，需要明确访问规则。\");");
                if (constantRelation is null)
                    result.AppendLine($"            if (await relationQuery{number}.CountAsync(cancellationToken) != relationIds{number}.Length) throw new InvalidOperationException({Literal("关联记录不存在、已删除或不属于当前项目：" + column.Source.Name)});");
                if (constantRelation is not null && assignments.Length == 0)
                    result.AppendLine($"            var lockedRelation{number} = await relationQuery{number}.ForUpdate().ToListAsync(row => new {{ row.Id }}, cancellationToken);")
                        .AppendLine($"            if (lockedRelation{number}.Count != relationIds{number}.Length) throw new InvalidOperationException(\"关联记录已离开当前固定候选范围。\");");
                if (assignments.Length > 0)
                {
                    // 保留同项目活动COUNT预检，再加一次窄当前读；两个页面字段缓存共用此查询。
                    var fields = new[] { "Id" }.Concat(assignments.Select(binding => binding.Value.Property)).Distinct(StringComparer.Ordinal);
                    result.AppendLine($"            var derivedRows{number} = await relationQuery{number}.ForUpdate().ToListAsync(row => new {{ {string.Join(", ", fields.Select(field => "row." + field))} }}, cancellationToken);")
                        .AppendLine($"            if (derivedRows{number}.Count != 1 || derivedRows{number}[0].Id != relationIds{number}[0]) throw new InvalidOperationException(\"派生关联已变化、已删除或不属于当前项目。\");");
                    foreach (var binding in assignments)
                        result.AppendLine($"            entity.{binding.Storage.Property} = derivedRows{number}[0].{binding.Value.Property}; submitted.Add({Literal(binding.Storage.Source.ColumnName)});");
                }
                if(combineParent)result.AppendLine("            }");
            }
            result.AppendLine("        }");
        }
        return controlParentPlans.Append(result.AppendLine("    }").ToString()).ToString();
    }
    /// <summary>关联主键只支持显式整数或整数文本。</summary>
    private static string IdExpression(ColumnModel column) => column.Type == "string?" ? $"long.Parse(entity.{column.Property}, CultureInfo.InvariantCulture)" : $"entity.{column.Property}.Value";
    /// <summary>目标项目键按其持久化类型匹配真实身份。</summary>
    private static string ProjectExpression(ColumnModel column) => column.Type == "string?" ? "actor.ProjectId" : "long.Parse(actor.ProjectId, CultureInfo.InvariantCulture)";
    /// <summary>对生成字符串进行正确转义。</summary>
    private static string Literal(string value) => JsonSerializer.Serialize(value);
}
