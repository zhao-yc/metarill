using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

/// <summary>页级导出仍使用原查询范围和列定义，文件与票据交给共享导出服务。</summary>
internal static class ExportRenderer
{
    /// <summary>保留旧 exportMethod，也支持明确的导出开关。</summary>
    public static bool Enabled(PageModel page) => PageExcelPolicy.CanExport(page.Source);
    /// <summary>未指定时使用列表列，编辑导出明确使用详情列。</summary>
    internal static string Mode(PageModel page) => PageExcelPolicy.ExportMethod(page.Source);
    /// <summary>定制组件没有通用 Excel 表示，不能自动导出内部配置。</summary>
    internal static IReadOnlyList<ColumnModel> Columns(PageModel page) => (Mode(page) == "edit" ? page.DetailColumns : page.ListColumns).Where(column => column.Source.ControlKind != "CustomControl" && !ManagerCredentialCompilation.IsObsolete(column) && !(column.Source.ConfigTableId==ManagerCredentialCompilation.TableId&&column.Source.Id==ManagerCredentialCompilation.PasswordId)).ToArray();
    /// <summary>能力门禁复用真实导出开启和列选择规则，未导出该列不产生该用途缺口。</summary>
    internal static bool IncludesColumn(PageModel page, ColumnModel column) => Enabled(page) && Columns(page).Any(candidate => candidate.Source.Id == column.Source.Id);
    /// <summary>关系导出使用与控件相同的固定目标，不按客户端参数选择授权对象。</summary>
    private static RelationModel[] Relations(GenerationModel model, PageModel page) => RelationCompilation.ForPage(model, page, forExcel: true)
        .Where(relation => Columns(page).Contains(relation.SourceColumn) && FixedRoleAdminNameCompilation.Resolve(model,model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId),page,relation.SourceColumn).Definition is null).ToArray();
    /// <summary>只有原固定声明和实际导出列同时证明时，才使用来源动作的固定投影。</summary>
    private static bool HasFixedRole(GenerationModel model,TableModel table,PageModel page) => FixedRoleCheckboxCompilation.ForPage(model,table,page) is {} role && IncludesColumn(page,role.Source);
    /// <summary>后台名单选输出原辅助名，绝不因普通候选额外要求目标页查询权限。</summary>
    private static FixedRoleAdminNameModel? FixedAdmin(GenerationModel model,TableModel table,PageModel page) => FixedRoleAdminNameCompilation.ForPage(model,table,page) is {} admin && IncludesColumn(page,admin.Source) ? admin : null;
    /// <summary>非冗余多选投影实时名称，冗余整数名称使用同一来源缓存。均保持 Excel 的文本名称数组。</summary>
    private static IReadOnlyList<MultiSelectModel> MultiNames(GenerationModel model,TableModel table,PageModel page)=>
        MultiSelectCompilation.ForPage(model,table,page).Where(multi=>multi.Names is not null&&
            (table.Source.IsRongyu==0||multi.TypedLabel)&&IncludesColumn(page,multi.Source)).ToArray();
    /// <summary>含关系名称的导出必须注入真实授权，独立宿主与平台使用同一Service注册合同。</summary>
    internal static bool RequiresAuthorization(GenerationModel model, TableModel table) => table.Pages.Any(page => Enabled(page) && (Relations(model, page).Length > 0 || MultiNames(model,table,page).Count>0 || HasFixedRole(model,table,page) || FixedAdmin(model,table,page) is not null));
    /// <summary>沿用 initExport 返回票据，下载入口由宿主统一承接。</summary>
    public static string Controller(GenerationModel model, PageModel page) => !Enabled(page) ? "" : $$"""
    /// <summary>使用当前页导出权限生成原页面可使用的两分钟下载凭证。</summary>
    [HttpPost("initExport")]
    public async Task<R<string>> InitExport([FromBody] PageRequest request, [FromServices] Metarill.Core.Exports.IPageExportService exports, CancellationToken cancellationToken)
    {
        var actor = Actor("export");
{{string.Join("\n", Relations(model, page).Select(relation => relation.TargetPage.Source.Id).Distinct(StringComparer.Ordinal).Select(id => "        authorization.RequirePagePermission(" + Literal(id) + ", \"list\");"))}}
        return R<string>.Success(await exports.CreateDownloadAsync(actor, (maxRows, token) => service.Export{{page.Source.Id}}Async(request, actor, maxRows, token), cancellationToken));
    }

""";
    /// <summary>先按页权限查询并固定字段投影，再批量补充关系名称。</summary>
    public static string Service(GenerationModel model, TableModel table, PageModel page)
    {
        if (!Enabled(page)) return "";
        // 列表或详情配置决定导出哪些字段。按原表字段顺序输出，首列覆盖也沿用这一顺序。
        var visible = Columns(page).ToLookup(column => column.Source.Id, StringComparer.Ordinal);
        var columns = table.Columns.SelectMany(column => visible[column.Source.Id]).ToArray();
        var relations = Relations(model, page); var role = HasFixedRole(model,table,page); var admin = FixedAdmin(model,table,page);var multis=MultiNames(model,table,page);var checkboxes=table.Source.IsRongyu==0?DatabaseCheckboxCompilation.ForPage(model,table,page).Where(def=>IncludesColumn(page,def.Source)).ToArray():[];
        var crossLabels=CrossTableExcelRenderer.ExportLabels(model,table,page,columns);
        var crossDependencies=CrossTableExcelRenderer.ExportDependencies(model,table,page,columns)
            .Concat(crossLabels.Values).DistinctBy(column=>column.Source.Id).ToArray();
        var physicalParent=BackendRenderer.HasPublishedPhysicalReadParent(model,table,page);
        var snapshot=physicalParent||CascadeTreeQueryCompilation.Snapshot(model,table,page)||crossDependencies.Length>0;
        var contexts = relations.ToDictionary(relation => relation.SourceColumn.Source.Id, relation => ControlRenderer.RelationContext(page, relation, false));
        var dependencies = contexts.Values.Where(context => context.TargetParentField is not null).Select(context => table.Columns.Single(column => column.JsonName == context.TargetParentField)).Concat(relations.SelectMany(relation=>relation.Conditions?.Forms.Select(binding=>binding.Column)??[])).Concat(checkboxes.SelectMany(def=>def.Dependencies)).DistinctBy(column=>column.Source.Id);
        var result = new StringBuilder().AppendLine("    /// <summary>导出复用列表范围和固定列；关系名称另经真实授权和与候选相同的父范围读取。</summary>")
            .AppendLine($"    public {(snapshot?"Task":"async Task")}<Metarill.Core.Exports.PageExportRequest> Export{page.Source.Id}Async(PageRequest request, RuntimeActor actor, int maxRows, CancellationToken cancellationToken){(snapshot?$" => {GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync<Metarill.Core.Exports.PageExportRequest>(async () =>":"")}")
            .AppendLine("    {")
            .AppendLine("        if (maxRows is < 1 or > 1_048_575) throw new ArgumentOutOfRangeException(nameof(maxRows));");
        if (relations.Length > 0 || multis.Count>0 || checkboxes.Length>0 || role || admin is not null)
        {
            result.AppendLine("        var exportAuthorization = relationAuthorization ?? throw new UnauthorizedAccessException(\"关系导出需要宿主真实授权。\");")
                .AppendLine("        if (exportAuthorization.RequireActor() != actor) throw new UnauthorizedAccessException(\"关系导出身份与当前真实身份不一致。\");")
                .AppendLine($"        exportAuthorization.RequirePagePermission({Literal(page.Source.Id)}, \"export\");");
            foreach (var targetPage in relations.Select(relation => relation.TargetPage.Source.Id).Distinct(StringComparer.Ordinal))
                result.AppendLine($"        exportAuthorization.RequirePagePermission({Literal(targetPage)}, \"list\");");
            if (relations.Length > 0) result.AppendLine($"        await ValidateOptionsSourceParents{page.Source.Id}Async(request.ParentId, actor, cancellationToken);");
        }
        // 即使来源没有匹配行，也必须在同一快照内核对固定父归属。导出采用普通读。
        if(SelectionPageRenderer.HasParentScope(page))
            result.AppendLine($"        await ValidateSelectionParents{page.Source.Id}Async(request.ParentId, actor, cancellationToken);");
        else if(physicalParent||crossDependencies.Length>0&&(SharedRedundantParentCompilation.Enabled(model,table,page)||
            NonRedundantCrossParentCompilation.ChecksPhysicalParentOnExport(model,table,page)))
            result.AppendLine($"        await ValidateParents{page.Source.Id}Async(request.ParentId, actor, cancellationToken, locking: false);");
        var logicalReads=NonRedundantReadCompilation.Requires(model,table);
        IReadOnlySet<string> textLabels=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(logicalReads)
        {
            // 布局仍占原导出表头的位置，单元格留空，不从数据库读取布局字段。
            var projection=columns.Where(column=>!column.IsLayoutOnly).Concat(dependencies).Concat(crossDependencies).Concat(CascadeTreeExcelRenderer.ExportPlans(model,table,page,columns).Select(plan=>plan.Source)).Concat(table.Columns.Where(column=>column.IsId)).DistinctBy(column=>column.Source.Id).ToArray();
            var plan=NonRedundantReadCompilation.ForPage(model,table,page);var names=projection.Select(column=>column.Source.ColumnName).Concat(multis.Select(multi=>multi.Names!.Source.ColumnName)).Distinct(StringComparer.Ordinal).ToArray();
            textLabels=NonRedundantReadCompilation.TextLabelOverrides(table,plan.SingleTargets);
            // 实际导出用途另编译窄投影，不能复用整页可读集合读取未导出列。
            var globalExact=Metarill.Core.Metadata.GlobalCrossTableTarget.DeclaresExactPage(table.Source,page.Source);
            var projectBusinessRows=NonRedundantReadCompilation.GlobalExactProjectBusinessPage(table,page);
            var accountSingle=NonRedundantReadCompilation.GlobalSingleParentPage(table,page);
            var joinedMulti=NonRedundantReadCompilation.GlobalJoinedMultiPage(table,page);
            var globalCandidate=globalExact||accountSingle||joinedMulti;
            var crossScopes=NonRedundantCrossTableCompilation.Bindings(model,table,page);
            var compiled=globalExact
                ?NonRedundantReads.CompileGlobalExactSingleCandidate(model.Catalog,table.Source.Id,page.Source.Id,
                    names,plan.Dependencies,plan.SingleTargets,crossScopes,null,projectBusinessRows,
                    multiTargets:projectBusinessRows?plan.MultiTargets:null)
                :accountSingle
                ?NonRedundantReads.CompileGlobalSingleParentPage(model.Catalog,table.Source.Id,page.Source.Id,names,plan.Dependencies,crossScopes,plan.SingleTargets)
                :joinedMulti
                ?NonRedundantReads.CompileCrossPageCandidate(model.Catalog,table.Source.Id,page.Source.Id,names,plan.Dependencies,crossScopes,plan.SingleTargets)
                :NonRedundantReadCompilation.CompilePage(model,table,names,plan.Dependencies,crossScopes,plan.SingleTargets,plan.MultiTargets,page);
            var outputs="new string[]{"+string.Join(",",names.Select(Literal))+"}";var fixedDependencies="new string[]{"+string.Join(",",plan.Dependencies.Select(Literal))+"}";
            var businessRows=projectBusinessRows?",projectBusinessRows:true"+
                NonRedundantReadCompilation.MultiTargetArgument(plan.MultiTargets,"multiTargets"):"";
            var planCall=globalExact
                ?$"CompileGlobalExactSingleCandidate({Literal(table.Source.Id)},{Literal(page.Source.Id)},{outputs},{fixedDependencies}{NonRedundantCrossTableCompilation.BindingArgument(CrossTableWriteCompilation.ForService(model,table,page),"bindings")}{NonRedundantReadCompilation.SingleTargetArgument(plan.SingleTargets,"singleTargets")}{businessRows})"
                :accountSingle
                ?$"CompileGlobalSingleParentPage({Literal(table.Source.Id)},{Literal(page.Source.Id)},{outputs},{fixedDependencies}{NonRedundantCrossTableCompilation.BindingArgument(model,table,page)}{NonRedundantReadCompilation.SingleTargetArgument(plan.SingleTargets,"singleTargets")})"
                :joinedMulti
                ?$"CompileCrossPageCandidate({Literal(table.Source.Id)},{Literal(page.Source.Id)},{outputs},{fixedDependencies}{NonRedundantCrossTableCompilation.BindingArgument(model,table,page)}{NonRedundantReadCompilation.SingleTargetArgument(plan.SingleTargets,"singleTargets")})"
                :NonRedundantReadCompilation.PagePlanCall(model,table,page,plan,outputs,fixedDependencies);
            result.Insert(0,$"    /// <summary>导出只读取原列及必要依赖，普通请求不重编译元数据。</summary>\n    private static readonly Metarill.Data.Queries.NonRedundantReadPlan ExportReadPlan{page.Source.Id}=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.{planCall};\n");
            result.AppendLine($"        var rawRows=await new Metarill.Data.Queries.NonRedundantReader(session).RowsAsync({NonRedundantCrossTableCompilation.BoundPlan(model,table,page,"ExportReadPlan"+page.Source.Id,singleTargets:plan.SingleTargets.Count>0||compiled.RequiresAccount)},{BackendRenderer.NonRedundantFilterCall(model,table,page,operation:"\"export\"",globalCandidate:globalCandidate)},ReadOrder{page.Source.Id}(request),maxRows+1,cancellationToken,actor.ProjectId{(globalCandidate?"":FixedPageConditionCompilation.ReadArgument(page))});")
                .AppendLine($"        var entities=rawRows.Select(row=>new {table.EntityType}").AppendLine("        {");
            foreach(var column in projection.Where(column=>!textLabels.Contains(column.Source.ColumnName)))
                result.AppendLine($"            {column.Property}=Metarill.Data.Queries.NonRedundantReads.Value<{column.Type}>(row,{Literal(column.Source.ColumnName)}),");
            result.AppendLine("        }).ToList();").AppendLine("        if(entities.Count>maxRows)throw new InvalidOperationException(\"导出记录数量超过服务端上限，请缩小筛选范围后重试。\");");
        }
        else
        {
        // 导出是独立业务用途，原单选页也继续从当前项目导出。
        var queryArguments=ExactDataManageCompilation.Argument(page,"\"export\"")+
            (FixedPageQueryCompilation.UsesStoredGlobalSelectionRows(model.Catalog,table,page)?", candidateRows: false":"");
        result.AppendLine($"        var query = Order{page.Source.Id}({CascadeTreeQueryCompilation.Call(page,extra:queryArguments)}, request);")
            .AppendLine($"        var entities = await query.Limit(maxRows + 1).ToListAsync(entity => new {table.EntityType}").AppendLine("        {");
        // 目标父依赖只在已有可读字段中取固定列，不因此增加导出的表头或VO字段。
        foreach (var column in columns.Concat(dependencies).Concat(crossDependencies).Concat(multis.Select(multi=>multi.Names!)).Concat(table.Columns.Where(column => column.IsId)).DistinctBy(column => column.Source.Id)) result.AppendLine($"            {column.Property} = entity.{column.Property},");
        result.AppendLine("        }, cancellationToken);")
            .AppendLine("        if (entities.Count > maxRows) throw new InvalidOperationException(\"导出记录数量超过服务端上限，请缩小筛选范围后重试。\");");
        }
        foreach(var multi in logicalReads?multis:[])result.AppendLine($"        var multiNames{multi.Source.Source.Id}=rawRows.ToDictionary(row=>Metarill.Data.Queries.NonRedundantReads.Value<long>(row,\"id\"),row=>Metarill.Data.Queries.NonRedundantReads.Value<string?>(row,{Literal(multi.Names!.Source.ColumnName)}));");
        foreach(var checkbox in checkboxes)result.AppendLine($"        var checkboxNames{checkbox.Source.Source.Id}=await ExportCheckbox{page.Source.Id}_{checkbox.Source.Source.Id}Async(entities,actor,{(checkbox.UsesPageParentForExport?"request.ParentId,":"")}cancellationToken);");
        if (admin is not null) result.AppendLine("        var adminNames = " + FixedRoleAdminNameRenderer.ProjectCall(page,"entities","export") + ";");
        foreach (var relation in relations)
        {
            var name = relation.SourceColumn.Property; var context = contexts[relation.SourceColumn.Source.Id];
            var dependency = context.TargetParentField is null ? null : table.Columns.Single(column => column.JsonName == context.TargetParentField);
            var unsupported = context.UnresolvedTarget || dependency is not null && (dependency.IsJsonArray || dependency.Type is not ("string?" or "long?" or "long" or "int?"));
            var parent = dependency is null ? context.SameParent ? "request.ParentId" : "null" : dependency.Type == "string?" ? "entity." + dependency.Property : "Convert.ToString(entity." + dependency.Property + ", CultureInfo.InvariantCulture)";
            result.AppendLine($"        string? TargetParent{name}({table.EntityType} entity) => {parent};")
                .AppendLine($"        var names{name} = new Dictionary<(string? Parent, long Id), string?>();");
            var formScoped = RelationConditionsCompilation.HasForms(relation);
            if (formScoped)
            {
                // 行投影与候选分组共用同一个键。不能解析父范围时也要生成该键，空关联仍可导出。
                var fields = relation.Conditions!.Forms.Select(binding => binding.Column).DistinctBy(column => column.Source.Id);
                var key = string.Join(", ", fields.Select(column => "entity." + column.Property));
                result.AppendLine($"        string CacheKey{name}({table.EntityType} entity) => JsonSerializer.Serialize(new object?[] {{ TargetParent{name}(entity), {key} }}, JsonOptions);");
            }
            if (unsupported)
            {
                // 合理但尚未形成唯一父映射的页面仍可生成，导出名称时明确拒绝，绝不读取宽范围目标。
                result.AppendLine($"        if (entities.Any(entity => entity.{name} is not null)) throw new InvalidOperationException(\"关联导出目标父范围无法唯一确定，请先配置可读的声明外键。\");");
                continue;
            }
            var sourceId = IdExpression(relation.SourceColumn, "entity");
            if(formScoped)
            {
                var formScopeAuthorization=relation.ParentBinding?.Binding is not null?", false, false":"";
                result.AppendLine($"        foreach(var group{name} in entities.Where(entity=>entity.{name} is not null).GroupBy(CacheKey{name}))")
                    .AppendLine("        {")
                    .AppendLine($"            var context{name}=group{name}.First();")
                    .AppendLine($"            var ids{name}=group{name}.Select(entity=>{sourceId}).Distinct().ToArray();")
                    .AppendLine(DerivedRelationNamesCompilation.UsesFixedRead(model,relation)
                        ?$"            var rows{name}=await DerivedOptionsRows{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request.ParentId,TargetParent{name}(context{name}),actor,ids{name},cancellationToken,{RelationConditionsCompilation.EntityValues(relation,"context"+name)});"
                        :$"            var query{name}=await OptionsScope{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request.ParentId,TargetParent{name}(context{name}),actor,cancellationToken{formScopeAuthorization},formValues: {RelationConditionsCompilation.EntityValues(relation,"context"+name)}{relation.ExcelScopeArgument});\n            var rows{name}=await query{name}.Where(entity=>ids{name}.Contains(entity.Id)).ToListAsync(entity=>new {{ entity.Id,Name=entity.{relation.NameColumn.Property} }},cancellationToken);")
                    .AppendLine($"            foreach(var row in rows{name})names{name}[(CacheKey{name}(context{name}),row.Id)]=row.Name;")
                    .AppendLine("        }");
                continue;
            }

            // 导出已验证来源export权限；固定绑定只需重新验证目标读取，不额外要求来源list权限。
            var scopeAuthorization = relation.ParentBinding?.Binding is not null ? ", false, false" : "";
            result.AppendLine("        // 按真实目标父分组隔离名称缓存；相同ID不能借用另一父范围的名称。")
                .AppendLine($"        foreach (var group{name} in entities.Where(entity => entity.{name} is not null).GroupBy(TargetParent{name}))")
                .AppendLine("        {")
                .AppendLine($"            var ids{name} = group{name}.Select(entity => {sourceId}).Distinct().ToArray();")
                .AppendLine(DerivedRelationNamesCompilation.UsesFixedRead(model,relation)
                    ?$"            var rows{name}=await DerivedOptionsRows{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request.ParentId,group{name}.Key,actor,ids{name},cancellationToken);"
                    :$"            var query{name} = await OptionsScope{page.Source.Id}_{relation.SourceColumn.Source.Id}Async(request.ParentId, group{name}.Key, actor, cancellationToken{scopeAuthorization}{relation.ExcelScopeArgument});\n            var rows{name} = await query{name}.Where(entity => ids{name}.Contains(entity.Id)).ToListAsync(entity => new {{ entity.Id, Name = entity.{relation.NameColumn.Property} }}, cancellationToken);")
                .AppendLine($"            foreach (var row in rows{name}) names{name}[(group{name}.Key, row.Id)] = row.Name;")
                .AppendLine("        }");
        }
        var relationCells=relations.ToDictionary(relation=>relation.SourceColumn.Source.Id,
            relation=>ValueExpression(table,page,relation.SourceColumn,relation));
        result.Append(CascadeTreeExcelRenderer.Export(model,table,page,columns))
            .Append(CrossTableExcelRenderer.VerifyAuxiliaryExports(model,table,page,columns,crossLabels,relationCells));
        result.AppendLine(admin is null && !columns.Any(column=>textLabels.Contains(column.Source.ColumnName))
            ? "        var rows = entities.Select(entity => (IReadOnlyList<object?>)new object?[]"
            : "        var rows = entities.Select((entity,index) => (IReadOnlyList<object?>)new object?[]").AppendLine("        {");
        foreach (var column in columns)
        {
            if (column.IsLayoutOnly)
            {
                result.AppendLine("            null,");
                continue;
            }
            if(textLabels.Contains(column.Source.ColumnName))
            {
                // 页级显示值直接进入工作簿，避免将简称写进原类型的实体字段。
                result.AppendLine($"            Metarill.Data.Queries.NonRedundantReads.Value<string?>(rawRows[index],{Literal(column.Source.ColumnName)}),");
                continue;
            }
            var relation = relations.SingleOrDefault(relation => relation.SourceColumn == column);
            if(multis.SingleOrDefault(multi=>multi.Source.Source.Id==column.Source.Id) is{} multi)
            {
                result.AppendLine(logicalReads?$"            multiNames{multi.Source.Source.Id}[entity.Id],":$"            entity.{multi.Names!.Property},");
                continue;
            }
            if(checkboxes.SingleOrDefault(def=>def.Source.Source.Id==column.Source.Id) is{} checkbox){result.AppendLine($"            checkboxNames{checkbox.Source.Source.Id}[entity.Id],");continue;}
            if(column.Source.ControlKind=="CascadeTree"){result.AppendLine($"            ExcelCascade{column.Property}(entity),");continue;}
            if(crossLabels.TryGetValue(column.Source.Id,out var crossLabel))
            {
                result.AppendLine($"            entity.{crossLabel.Property},");
                continue;
            }
            result.AppendLine("            " + (admin?.Source.Source.Id == column.Source.Id ? "adminNames[index]." + FixedRoleAdminNameModel.Property : ValueExpression(table,page,column, relation)) + ",");
        }
        result.AppendLine("        }).ToArray();")
            .AppendLine($"        return new({Literal(page.Source.Id)}, {Literal(page.Source.Name)}, [{string.Join(", ", columns.Select(column => Literal(string.IsNullOrWhiteSpace(column.Source.Name) ? column.JsonName : column.Source.Name)))}], rows);")
            .AppendLine(snapshot?"    }, cancellationToken);":"    }");
        foreach(var checkbox in checkboxes)result.Append(DatabaseCheckboxExcelRenderer.Export(table,page,checkbox));
        return result.ToString();
    }
    /// <summary>关系导出名称，64位整数始终按文本输出避免 Excel 精度损失。</summary>
    private static string ValueExpression(TableModel table,PageModel page,ColumnModel column, RelationModel? relation)
    {
        var access = "entity." + column.Property;
        if (ManagerCredentialCompilation.IsEnabled(table,page,column)) return "Metarill.Core.Contracts.ManagerCredentialValue.ToEnabled("+access+")";
        if (relation is not null)
        {
            var id = IdExpression(column, "entity");
            var lookup = $"{access} is null ? null : names{column.Property}.GetValueOrDefault(({(RelationConditionsCompilation.HasForms(relation)?"CacheKey":"TargetParent")}{column.Property}(entity), {id}))";
            // 原 _id 关系导出辅助名称。名称缺失时留空，避免重导把外键文本当成另一条记录的名称。
            if (column.Source.ColumnName.EndsWith("_id", StringComparison.Ordinal)) return lookup;
            return relation.NameColumn.Type == "string?" ? lookup + $" ?? Convert.ToString({access}, CultureInfo.InvariantCulture)" : lookup;
        }
        if (column.UsesLegacyMediaExcelUrl)
            return $"global::Metarill.Core.Contracts.LegacyMediaValue.FirstExcelUrl({access})";
        if(column.Type=="TimeSpan?")return access+" is {} clock"+column.Property+"?"+TimeFieldCompilation.Value(column)+(TimeFieldCompilation.IsClock(column)?".FormatExport(clock":".Format(clock")+column.Property+"):null";
        // 常量列表沿原导出标签；长整型常量下拉沿用原编码文本。
        if (column.Source.ControlDetail.Contains('|') &&
            (column.Source.ControlKind == "ConstList" ||
             column.Source.ControlKind == "ConstDownList" && column.Type is not ("long" or "long?")))
            return BackendRenderer.ConstantDisplayExpression(column, access);
        // 原工作簿把 LocalDate／LocalDateTime 写成文本，避免 Excel 日期序列和 SheetJS 截掉微秒。
        if (column.Type == "DateTime?")
        {
            var dateOnly = column.Source.LogicalType.Equals("date", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
            return $"{access} is {{ }} calendar{column.Property} ? global::Metarill.Core.Contracts.BusinessCalendar.FormatExcel(calendar{column.Property}, {dateOnly}) : null";
        }
        if (column.Type == "long") return access + ".ToString(CultureInfo.InvariantCulture)";
        if (column.Type == "long?") return access + "?.ToString(CultureInfo.InvariantCulture)";
        return access;
    }
    /// <summary>关联ID以数据库原整数读取，不经过JavaScript浮点数或任意SQL转换。</summary>
    private static string IdExpression(ColumnModel column, string row) => column.Type switch
    {
        "string?" => $"long.Parse({row}.{column.Property}!, CultureInfo.InvariantCulture)",
        "long" => row + "." + column.Property,
        _ => row + "." + column.Property + "!.Value"
    };
    /// <summary>正确转义生成的常量。</summary>
    private static string Literal(string value) => JsonSerializer.Serialize(value);
}
