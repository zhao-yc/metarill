using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>兼容客户端解析 Excel 后的中文标题 JSON 行，写入复用同一 Service 规则。</summary>
internal static class ImportRenderer
{
    /// <summary>页面开关和原导入方式决定是否生成入口。</summary>
    public static bool Enabled(PageModel page) => PageExcelPolicy.CanImport(page.Source);
    internal static bool IsCustom(PageModel page) => Mode(page) == "custom";
    internal static bool IsStandard(PageModel page) => Enabled(page) && !IsCustom(page);
    /// <summary>只有私有生成导入调用携带真实动作，客户端不能绕过多选或级联的目标权限。</summary>
    internal static bool RelationOperationAware(GenerationModel model,TableModel table,PageModel page)=>
        IsStandard(page) && (DatabaseCheckboxCompilation.ForService(model,table,page).Count>0 ||
            CascadeTreeExcelRenderer.OperationAware(model,table,page) ||
            MultiSelectCompilation.ForService(model,table,page).Any(multi=>
                table.Source.IsRongyu==0||multi.ImportCondition is not null&&Columns(page).Contains(multi.Source)));
    /// <summary>读取已声明导入策略，默认追加。</summary>
    public static string Mode(PageModel page) => PageExcelPolicy.ImportMethod(page.Source);

    /// <summary>覆盖匹配以与新增相同的表级首列为准，只冻结该列已声明的初始值。</summary>
    internal static (ColumnModel Column, string Expression)? InitializedOverwriteKey(GenerationModel model, TableModel table, PageModel page)
    {
        if (!IsStandard(page) || Mode(page) != "OverWriteByFirstColumn") return null;
        var columns = Columns(page);
        var key = table.Columns.FirstOrDefault(columns.Contains);
        return key is not null && BackendRenderer.PageInitialValue(model, table, page, key) is { } expression
            ? (key, expression) : null;
    }
    /// <summary>Excel只取原显式编辑列；父键由页面上下文绑定，不接受覆盖。</summary>
    public static IReadOnlyList<ColumnModel> Columns(PageModel page)
    {
        if (IsCustom(page)) return [];
        // 普通表单Writable含隐式级联ID，不能因此向用户模板追加未配置字段。
        var declared=page.DeclaredWritable.Select(column=>column.Source.Id).ToHashSet(StringComparer.Ordinal);
        return page.Writable.Where(column=>declared.Contains(column.Source.Id)&&!ManagerCredentialCompilation.IsObsolete(column)&&!page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column==column)).ToArray();
    }
    /// <summary>生成保留 requestJson 与 parentId 的独立请求契约。</summary>
    public static string Dto(PageModel page) => !Enabled(page) ? "" : $$"""
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial class {{page.Name}}ImportRequest
{
    public JsonElement RequestJson { get; set; }
    public string? ParentId { get; set; }
}

""";
    /// <summary>生成原 V8 精确导入路由，权限不能继承普通新增权限。</summary>
    public static string Controller(PageModel page) => !Enabled(page) ? "" : IsCustom(page) ? $$"""
    /// <summary>定制导入沿用原路由和独立导入页权，直接返回业务响应。</summary>
    [HttpPost("importDatas{{page.Source.Id}}")]
    public Task<R<object?>> Import([FromBody] {{page.Name}}ImportRequest request, CancellationToken cancellationToken) =>
        service.Import{{page.Source.Id}}Async(request, Actor("import"), cancellationToken);

""" : $$"""
    /// <summary>沿用 Excel 前端提交的中文标题 JSON 批次协议。</summary>
    [HttpPost("importDatas{{page.Source.Id}}")]
    public async Task<R<string>> Import([FromBody] {{page.Name}}ImportRequest request, CancellationToken cancellationToken) =>
        R<string>.Success(await service.Import{{page.Source.Id}}Async(request, Actor("import"), cancellationToken));

""";
    /// <summary>生成层负责身份、父归属和事务，原工作簿由手写业务解释。</summary>
    private static string CustomService(GenerationModel model, TableModel table, PageModel page)
    {
        var id = page.Source.Id;
        var request = page.Name + "ImportRequest";
        var prepare = BackendRenderer.PrepareCall(model, table, page, "Import", "null", null, "request.ParentId");
        return $$"""
    /// <summary>使用当前认证身份及已验证父范围执行本页的定制导入。</summary>
    public Task<R<object?>> Import{{id}}Async({{request}} request, RuntimeActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateActor(actor);
        if (request.RequestJson.ValueKind != JsonValueKind.Array) throw PageImportException.Input(PageImportError.RowsArray);
        Func<{{request}}, RuntimeActor, CancellationToken, Task<R<object?>>>? handler = null;
        ResolveCustomImport{{id}}(ref handler);
        if (handler is null) return Task.FromResult(R<object?>.Error("本页尚未接入定制导入。"));
        return global::Metarill.Data.CustomPageImport.RunAsync(session, async () =>
        {
{{prepare.TrimEnd()}}
            await ValidateParents{{id}}Async(request.ParentId, actor, cancellationToken);
            return await handler(request, actor, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>手写 partial 绑定本页业务处理器，项目再次生成时保留其实现。</summary>
    partial void ResolveCustomImport{{id}}(ref Func<{{request}}, RuntimeActor, CancellationToken, Task<R<object?>>>? handler);

""";
    }

    /// <summary>所有行共享真实事务，覆盖匹配严格限定当前页面范围。</summary>
    public static string Service(GenerationModel model, TableModel table, PageModel page)
    {
        if (!Enabled(page)) return "";
        if (IsCustom(page)) return CustomService(model, table, page);
        var columns = Columns(page);
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        var auxiliaries=CrossTableExcelRenderer.Auxiliaries(table,plans,columns).ToDictionary(auxiliary=>auxiliary.Column.Source.Id);
        var relations = RelationCompilation.ForPage(model, page, forExcel: true)
            .Where(relation=>columns.Contains(relation.SourceColumn)&&!auxiliaries.ContainsKey(relation.SourceColumn.Source.Id))
            .ToDictionary(relation=>relation.SourceColumn);
        var crosses=CrossImportPlans(table,plans,columns);
        var hasCross=crosses.Count>0;
        var hiddenSlots=CrossTableExcelRenderer.HiddenImportSlots(model,table,page);
        var hiddenArgument=hiddenSlots.Count==0?"":", crossImportValues: values";
        var fixedCrossReader=FixedCrossReader(model,table,page,crosses,locking:true);
        var hasFixedCross=fixedCrossReader.Length>0;
        var fixedCrossParameter=hasFixedCross?", ReadFixedCrossParent":"";
        var dependency = ImportDependencyCompilation.ForPage(model, table, page);
        var contextual = dependency.Contextual;
        var fileImport = BackendRenderer.HasPhysicalFileColumns(model, table)||ExactDataManageCompilation.Declared(page)||ImportRenderer.RelationOperationAware(model,table,page);
        var importHeaders = columns.Select(Header).ToArray();
        if (importHeaders.Distinct(StringComparer.Ordinal).Count() != columns.Count) throw new InvalidOperationException("导入列中文标题重复，无法明确解析。");
        // 允许原工作簿直接回导。纯显示列只识别标题，不进入匹配、上下文和提交。
        var parentHeaders = page.Scopes.Where(scope => scope.Source == "parent").Select(scope => Header(scope.Column));
        var displayHeaders = ExportRenderer.Enabled(page)
            ? ExportRenderer.Columns(page).Select(Header).Except(importHeaders, StringComparer.Ordinal)
                .Except(parentHeaders, StringComparer.Ordinal).ToArray()
            : [];
        var overwrite = Mode(page) == "OverWriteByFirstColumn";
        // 校验与下方实际选中的表级首列一致，避免页面排序不同漏过数组匹配门禁。
        if (overwrite && columns.Count == 0) throw new InvalidOperationException("覆盖导入至少需要一个可导入字段。");
        var overwriteKey = overwrite ? table.Columns.First(columns.Contains) : null;
        if (overwriteKey?.IsJsonArray == true) throw new InvalidOperationException("覆盖匹配字段不能为数组。");
        var initialized = InitializedOverwriteKey(model, table, page);
        var initializedArgument = initialized is null ? "" : ", initializedKey";
        var initializedParameter = initialized is { } keyValue ? $", {keyValue.Column.Type} initializedKey" : "";
        var createKeyArgument = initialized is { } createKey ? $", importInitialKey: new Optional<{createKey.Column.Type}>(initializedKey)" : "";
        var crossOverwrite=overwrite&&(hasCross||CrossTableExcelRenderer.HasFixedPath(page));
        var logicalMatch=NonRedundantImportMatchRenderer.Resolve(model,table,page,dependency);
        var logicalContext=logicalMatch is { Context.Count:>0 };
        // 缺失的首列不能由父参数或同一行的其它路径补成覆盖匹配键。
        var requireExplicitKey=crossOverwrite||logicalMatch?.Key.Source.ControlKind=="CascadeTree";
        // 原追加入口显式固定 MySQL 可重复读，只有单一全局物理名称副本可能使用合并写回。
        var transaction=!overwrite&&GlobalCachedSourceCompilation.ForModel(model).Count(binding=>binding.Source.Source.Id==table.Source.Id&&binding.Cache is not null)==1
            ?"InScalarCacheImportTransactionAsync":"InTransactionAsync";
        var appendParent=GlobalCachedParentCompilation.ForAppendRecheck(model,table,page);
        var mergeParent=appendParent is not null;
        var packedAppend=mergeParent&&GlobalCachedParentCompilation.CanDeferAppendCandidate(model,table,page);
        var result = new StringBuilder().Append(NonRedundantImportMatchRenderer.Declaration(model,table,page,logicalMatch)).AppendLine("    /// <summary>任意行失败时撤销整批；单行复用标准新增或明确字段更新。</summary>")
            .AppendLine($"    public Task<string> Import{page.Source.Id}Async({page.Name}ImportRequest request, RuntimeActor actor, CancellationToken cancellationToken) => session.{transaction}(async () =>")
            .AppendLine("    {").AppendLine("        ArgumentNullException.ThrowIfNull(request);")
            .Append(BackendRenderer.PrepareCall(model, table, page, "Import", "null", null, "request.ParentId"))
            .AppendLine("        if (request.RequestJson.ValueKind != JsonValueKind.Array) throw PageImportException.Input(PageImportError.RowsArray);")
            .Append(packedAppend?"":$"        await ValidateParents{page.Source.Id}Async(request.ParentId, actor, cancellationToken{NonRedundantCrossParentCompilation.ParentArgument(model,table,page)});\n")
            .Append(mergeParent?$"        var parentRecheck = HasBeforeSave{page.Source.Id} || HasAfterSaveHooks || ids is not SnowflakeIdGenerator || RecordChanges?.HasSubscribers<{table.EntityType}>(RecordMutationOperation.Create) == true ? null : new Metarill.Data.Queries.MySqlExactParentCandidate.ImportRecheck();\n":"")
            .Append(packedAppend?PackedAppendRenderer.ImportSetup(model,table,page,appendParent!):"")
            .AppendLine("        var rowBuffer = new global::System.Buffers.ArrayBufferWriter<byte>();")
            .AppendLine("        using var rowWriter = new Utf8JsonWriter(rowBuffer, new JsonWriterOptions { MaxDepth = 64 });")
            .Append(fixedCrossReader)
            .AppendLine("        var rowNumber = 0;")
            .AppendLine("        foreach (var row in request.RequestJson.EnumerateArray())").AppendLine("        {").AppendLine("            rowNumber++;").AppendLine("            try").AppendLine("            {");
        if (contextual && overwrite) result.AppendLine($"                {(logicalContext?"ImportExistingContext"+page.Source.Id:table.EntityType)}? importExisting = null;");
        // 覆盖先匹配并锁定原对象，再解析其余列；旧父与默认值只作候选上下文，不作为提交字段。
        var parsed = contextual && overwrite ? "keyValues" : "values";
        var initialContext = contextual ? ", null, " + (overwrite ? "true" : "false") : "";
        if (initialized is { } initial)
            result.AppendLine($"                {initial.Column.Type} initializedKey = {initial.Expression};");
        result.AppendLine($"                var {parsed} = await ParseImport{page.Source.Id}Async(row, request.ParentId, actor{initialContext}{fixedCrossParameter}{initializedArgument}, cancellationToken);");
        if (overwriteKey is { } first)
        {
            var textKey=plans.SelectMany(plan=>plan.Levels).Any(level=>level.Id.Source.Id==first.Source.Id&&level.Read.TextKey)||
                first.Source.ControlKind=="CascadeTree"&&CascadeTreeReadCompilation.Resolve(model,table,page,first).Definition is {TextKey:true};
            var rawTextKey=textKey&&auxiliaries.TryGetValue(first.Source.Id,out var auxiliary)&&!auxiliary.UsesName;
            // 单元格可能是名称路径。只有直接填入的业务键与解析后的文本键使用原 Java 空白规则。
            var inputBlank=CrossTableWriteRenderer.BlankCheck(rawTextKey);
            var keyBlank=CrossTableWriteRenderer.BlankCheck(textKey);
            var missingKey = requireExplicitKey
                ? $"!row.TryGetProperty({Literal(Header(first))}, out var keyCell) || keyCell.ValueKind == JsonValueKind.Null || keyCell.ValueKind == JsonValueKind.String && {inputBlank}(keyCell.GetString()) || "
                : "";
            var blankKey = requireExplicitKey && first.Type == "string?"
                ? $" || matchValue.ValueKind == JsonValueKind.String && {keyBlank}(matchValue.GetString())"
                : "";
            // 缺失或歧义属于可修正的首列输入错误，驱动故障仍交给原事务与异常处理。
            var title = Literal(Header(first));
            var ambiguity = crossOverwrite && table.Source.IsRongyu == 0 && page.Scopes.Any(scope => scope.Source == "parent")
                ? PageImportError.AmbiguousOverwrite : PageImportError.AmbiguousPageOverwrite;
            result.AppendLine($"                if ({missingKey}!{parsed}.TryGetValue({Literal(first.JsonName)}, out var matchValue) || matchValue.ValueKind == JsonValueKind.Null{blankKey}) throw PageImportException.Input(PageImportError.MissingOverwriteKey, columnName: {title});")
                .AppendLine($"                var key = matchValue.Deserialize<{first.BoundaryType}>(JsonOptions);");
            if(logicalMatch is not null)result.Append(NonRedundantImportMatchRenderer.Match(model,table,page,logicalMatch,ambiguity,textKey));
            else
            {
                var query=$"Scope{page.Source.Id}(actor, request.ParentId{ExactDataManageCompilation.Argument(page,"\"import\"")}{NonRedundantCrossParentCompilation.LockArgument(model,table,page)})";
                query=first.IsPoint
                    ? $"global::Metarill.Data.MySqlPointSql.WhereEqual({query}, entity => entity.{first.Property}, key)"
                    : textKey
                    ?$"global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent({query},session,{Literal(first.Source.ColumnName)},key!,businessKey:true)"
                    :$"{query}.Where(entity => entity.{first.Property} == key)";
                result.AppendLine($"                var existing = await {query}.ForUpdate().Limit(2).ToListAsync({OverwriteMatchProjection(table,page,dependency)}, cancellationToken);")
                    .AppendLine($"                if (existing.Count > 1) throw PageImportException.Input(PageImportError.{ambiguity}, columnName: {title});");
            }
            if(contextual)
            {
                if(!logicalContext)result.AppendLine("                if (existing.Count == 1) importExisting = existing[0];");
                else result.Append(NonRedundantImportMatchRenderer.Context(page));
                result.AppendLine($"                var values = await ParseImport{page.Source.Id}Async(row, request.ParentId, actor, importExisting, false{fixedCrossParameter}{initializedArgument}, cancellationToken);");
                // 旧联动值可以补足省略的其它列，但不能将覆盖匹配键换成另一条同名候选。
                if (dependency.Dependencies.ContainsKey(first.Source.Id))
                    result.AppendLine($"                if (importExisting is not null && (!values.TryGetValue({Literal(first.JsonName)}, out var resolvedMatchValue) || !JsonElement.DeepEquals(matchValue, resolvedMatchValue))) throw PageImportException.Input(PageImportError.OverwriteKeyChanged, columnName: {Literal(Header(first))});");
            }
            result.AppendLine("                if (existing.Count == 1)").AppendLine("                {")
                .AppendLine("                    values[\"id\"] = JsonSerializer.SerializeToElement(existing[0].Id);")
                .AppendLine($"                    var update = ReadRow<{page.Name}UpdateRequest>(values);")
                .AppendLine($"                    await Update{page.Source.Id}{(fileImport?"Core":"")}Async(update, request.ParentId, actor{(fileImport?", RecordMutationOperation.Import":"")}, cancellationToken{hiddenArgument});")
                .AppendLine("                    continue;").AppendLine("                }");
        }
        result.AppendLine($"                var create = ReadRow<{page.Name}CreateRequest>(values);")
            .AppendLine(mergeParent
                ?$"                await Create{page.Source.Id}WithParentRecheckAsync(create, request.ParentId, actor, parentRecheck, cancellationToken{(packedAppend?", canPackRows ? QueuePackedRow : null, canPackRows ? FlushPackedRowsAsync : null, reuseInitialParentLock: canPackRows && !sharedParentLocked && rowNumber == 1":"")});"
                :$"                await Create{page.Source.Id}{(fileImport||initialized is not null?"Core":"")}Async(create, request.ParentId, actor{(fileImport?", RecordMutationOperation.Import":"")}, cancellationToken{hiddenArgument}{createKeyArgument});")
            .Append(packedAppend?PackedAppendRenderer.FlushAfterRow:"")
            .AppendLine("            }");
        if(packedAppend)
            result.AppendLine("            catch (Exception error) when (canPackRows && error is not OperationCanceledException)")
                .AppendLine("            {")
                .AppendLine("                await FlushPackedRowsAsync();")
                .AppendLine("                var failure = ImportFailure(error, rowNumber);")
                .AppendLine("                if (ReferenceEquals(failure, error)) throw;")
                .AppendLine("                throw failure;")
                .AppendLine("            }");
        result.AppendLine("            catch (PageImportException error) when (error.IsInputError)").AppendLine("            {")
            .AppendLine("                throw error.AtRow(rowNumber);").AppendLine("            }")
            .AppendLine("            catch (BusinessRuleException error) when (error.RequiredFieldName is not null)")
            .AppendLine("            {").AppendLine("                throw PageImportException.Input(PageImportError.Required, rowNumber, error.RequiredFieldName, error);").AppendLine("            }")
            // 其它已声明业务规则保留原类型和提示，由外层事务回滚及宿主HTTP200/R500边界处理。
            .AppendLine("            catch (Exception error) when (error is not OperationCanceledException and not UnauthorizedAccessException and not System.Security.SecurityException and not BusinessRuleException)").AppendLine("            {")
            .AppendLine("                throw PageImportException.Execution(rowNumber, error);").AppendLine("            }");
        result.AppendLine("        }")
            .Append(packedAppend?"        await FlushPackedRowsAsync();\n":"")
            .Append(NonRedundantCrossParentCompilation.Enabled(model,table,page)?$"        await ValidateParents{page.Source.Id}Async(request.ParentId,actor,cancellationToken);\n":"")
            .AppendLine("        return $\"导入成功{rowNumber}条数据\";")
            .Append(packedAppend?PackedAppendRenderer.ImportFunctions(model,table):"")
            .AppendLine()
            .AppendLine("        // 复用当前批次的 UTF-8 缓冲。深度 64 与原默认序列化一致，DTO 转换器与字段存在性沿用原选项。")
            .AppendLine("        T ReadRow<T>(Dictionary<string, JsonElement> values)")
            .AppendLine("        {")
            .AppendLine("            rowBuffer.ResetWrittenCount();")
            .AppendLine("            rowWriter.Reset();")
            .AppendLine(hiddenSlots.Count==0?"            JsonSerializer.Serialize(rowWriter, values);":
                $"            JsonSerializer.Serialize(rowWriter, values.Where(pair=>pair.Key is not ({string.Join(" or ",hiddenSlots.Select(column=>Literal(column.JsonName)))})).ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal));")
            .AppendLine("            rowWriter.Flush();")
            .AppendLine("            return JsonSerializer.Deserialize<T>(rowBuffer.WrittenSpan, JsonOptions)!;")
            .AppendLine("        }")
            .AppendLine("    }, cancellationToken);")
            .AppendLine(displayHeaders.Length == 0
                ? "    /// <summary>仅按当前页已开放的中文标题读取单元格，未知、系统和父键列均拒绝。</summary>"
                : "    /// <summary>按当前页已开放的标题读取导入列，工作簿中的纯显示列跳过，父键继续由页面绑定。</summary>")
            .AppendLine($"    private async Task<Dictionary<string, JsonElement>> ParseImport{page.Source.Id}Async(JsonElement row, string? parentId, RuntimeActor actor{(contextual?", "+(logicalContext?"ImportExistingContext"+page.Source.Id:table.EntityType)+"? existing, bool keyOnly":"")}{(hasFixedCross?", Func<Task<IReadOnlyDictionary<string,JsonElement>>> readFixedCrossParent":"")}{initializedParameter}, CancellationToken cancellationToken)")
            .AppendLine("    {").AppendLine("        await Task.CompletedTask;")
            .AppendLine("        if (row.ValueKind != JsonValueKind.Object) throw PageImportException.Input(PageImportError.RowObject);")
            .AppendLine("        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);")
            .AppendLine("        var seen = new HashSet<string>(StringComparer.Ordinal);");
        if (initialized is { } initializedKey)
            result.AppendLine("        var effectiveKey = JsonSerializer.SerializeToElement(initializedKey, JsonOptions);")
                .AppendLine($"        values[{Literal(initializedKey.Column.JsonName)}] = effectiveKey;");
        if(hasCross)
        {
            var textKeys=crosses.SelectMany(plan=>plan.Levels).Where(level=>level.Read.TextKey).Select(level=>level.Id.JsonName).Distinct(StringComparer.Ordinal).ToArray();
            var textArgument=textKeys.Length==0?"":"new HashSet<string>(StringComparer.Ordinal){"+string.Join(",",textKeys.Select(Literal))+"}";
            result.AppendLine($"        var crossInputs=new Metarill.Core.Cascades.CrossTableExcelRow({textArgument});");
            result.Append(CrossScopeInputs(model,table,page,crosses,"parentId","values","        "));
            if(overwrite&&auxiliaries.Count>0)
            {
                // 初次解析只为匹配首列。匹配后才读取已锁定记录的旧祖先，固定范围复用请求上下文。
                result.AppendLine("        var previousCross=existing is null?null:new Dictionary<string,JsonElement>(values,StringComparer.Ordinal);");
                foreach(var column in dependency.CrossOverwriteValues)
                    result.AppendLine($"        if(existing is not null)previousCross![{Literal(column.JsonName)}]=JsonSerializer.SerializeToElement(existing.{column.Property},JsonOptions);");
            }
        }
        if (contextual)
        {
            result.AppendLine("        var relationContext = new Dictionary<string, JsonElement>(StringComparer.Ordinal);");
            // 追加及覆盖的新记录按新增顺序取初始值、认证归属和列默认值；已匹配记录仍使用锁定行。
            var accountDefaults = BackendRenderer.CreateAccountScopeFields(table, page)
                .ToLookup(scope => scope.Column.Source.Id, scope => scope.Value, StringComparer.Ordinal);
            foreach(var parent in dependency.ContextValues)
            {
                if (parent.Source.Id == initialized?.Column.Source.Id)
                {
                    result.AppendLine($"        relationContext[{Literal(parent.JsonName)}] = effectiveKey;");
                    continue;
                }
                var initializer = BackendRenderer.PageInitialValue(model, table, page, parent);
                var fallback = initializer
                    ?? accountDefaults[parent.Source.Id].LastOrDefault()
                    ?? (BackendRenderer.HasColumnDefault(parent) ? BackendRenderer.DefaultExpression(parent) : $"default({parent.Type})");
                var value="existing is null ? "+fallback+" : existing."+parent.Property;
                if(parent.Source.ColumnName=="yz_project_id")value=ScopeValue(parent,"actor.ProjectId");
                else if(page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==parent.Source.Id))
                    value=CrossTableReadCompilation.IsTextParent(model,table,page,parent)?"parentId!":ScopeValue(parent,"parentId!");
                // 覆盖首检不读取与匹配键无关的新增初始值，避免拦截本来可修改的旧记录。
                var defer = overwrite && initializer is not null && !dependency.MatchFields.Contains(parent.Source.Id);
                result.AppendLine($"        {(defer ? "if (!keyOnly) " : "")}relationContext[{Literal(parent.JsonName)}] = JsonSerializer.SerializeToElement({value}, JsonOptions);");
            }
            result.AppendLine("        // 先验证整行标题，再按固定拓扑顺序解析，JSON属性顺序不决定目标父。")
                .AppendLine("        foreach (var header in row.EnumerateObject())")
                .AppendLine("        {")
                .AppendLine("            if (!seen.Add(header.Name)) throw PageImportException.Input(PageImportError.DuplicateHeader);")
                .AppendLine("            if (header.Name is not ("+string.Join(" or ",importHeaders.Concat(displayHeaders).Select(Literal))+")) throw PageImportException.Input(PageImportError.UnknownHeader);")
                .AppendLine("        }");
            var order=string.Join(", ",dependency.Order.Select((column,index)=>Literal(Header(column))+" => "+index));
            result.AppendLine("        foreach (var cell in row.EnumerateObject().OrderBy(cell => cell.Name switch { "+order+", _ => int.MaxValue }))").AppendLine("        {");
        }
        else result.AppendLine("        foreach (var cell in row.EnumerateObject())").AppendLine("        {")
            .AppendLine("            if (!seen.Add(cell.Name)) throw PageImportException.Input(PageImportError.DuplicateHeader);");
        result.AppendLine("            switch (cell.Name)").AppendLine("            {");
        foreach (var column in columns)
        {
            result.AppendLine($"                case {Literal(Header(column))}:").AppendLine("                {");
            if(contextual&&!dependency.MatchFields.Contains(column.Source.Id))result.AppendLine("                    if (keyOnly) break;");
            var relation = relations.GetValueOrDefault(column);
            var multi=MultiSelectCompilation.ForPage(model,table,page).SingleOrDefault(multi=>multi.Source.Source.Id==column.Source.Id);
            var checkbox=DatabaseCheckboxCompilation.ForPage(model,table,page).SingleOrDefault(def=>def.Source.Source.Id==column.Source.Id);
            if (auxiliaries.TryGetValue(column.Source.Id,out var auxiliary))
            {
                var tail=plans.Where(plan=>plan.Levels.Any(level=>level.Id.Source.Id==column.Source.Id))
                    .SelectMany(plan=>plan.Levels.SkipWhile(level=>level.Id.Source.Id!=column.Source.Id).Skip(1))
                    .Select(level=>level.Id.JsonName).Distinct(StringComparer.Ordinal);
                result.AppendLine("                    try")
                    .AppendLine("                    {")
                    .AppendLine("                        var context=crossInputs.Merge(values);");
                if(hasFixedCross)
                    result.AppendLine("                        var fixedPath=await readFixedCrossParent();")
                        .AppendLine("                        foreach(var pair in fixedPath)if(!context.TryGetValue(pair.Key,out var current)||current.ValueKind==JsonValueKind.Null)context[pair.Key]=pair.Value;");
                result.AppendLine($"                        var prefix=await ImportCrossAuxiliary{page.Source.Id}_{column.Source.Id}Async(cell.Value,context,actor,cancellationToken);")
                    .AppendLine($"                        var clear=prefix[{Literal(column.JsonName)}].ValueKind==JsonValueKind.Null;")
                    .AppendLine($"                        crossInputs.AddAuxiliary({Literal(Header(column))},prefix,clear,{(hasFixedCross?"fixedPath":"null")},[{string.Join(",",tail.Select(Literal))}]{(overwrite?",previousCross":"")});")
                    .AppendLine("                    }")
                    .AppendLine("                    catch(PageImportException error) when(error.IsInputError)")
                    .AppendLine("                    {")
                    .AppendLine($"                        throw PageImportException.Input(error.Code!.Value,error.RowNumber,{Literal(Header(column))},error);")
                    .AppendLine("                    }");
            }
            else if (checkbox is not null)
            {
                result.AppendLine("                    try{")
                    .AppendLine($"                        values[{Literal(column.JsonName)}]=await ImportCheckbox{page.Source.Id}_{column.Source.Id}Async(cell.Value,parentId,actor{(contextual?",relationContext":"")},cancellationToken);")
                    .AppendLine("                    }catch(PageImportException error)when(error.IsInputError){")
                    .AppendLine($"                        throw PageImportException.Input(error.Code!.Value,error.RowNumber,{Literal(Header(column))},error);")
                    .AppendLine("                    }");
            }
            else if(multi is not null)
            {
                result.AppendLine("                    try").AppendLine("                    {")
                    .AppendLine($"                        values[{Literal(column.JsonName)}]=await ImportMulti{page.Source.Id}_{column.Source.Id}Async(cell.Value,parentId,actor{(contextual?", relationContext":"")},cancellationToken);")
                    .AppendLine("                    }").AppendLine("                    catch(PageImportException error) when(error.IsInputError)").AppendLine("                    {")
                    .AppendLine($"                        throw PageImportException.Input(error.Code!.Value,error.RowNumber,{Literal(Header(column))},error);").AppendLine("                    }");
            }
            else if(column.Source.ControlKind=="CascadeTree")
            {
                var cross=CrossTableWriteCompilation.Resolve(model,table,page,column).Definition;
                result.AppendLine("                    try").AppendLine("                    {");
                var parse=$"await ImportCascade{page.Source.Id}_{column.Source.Id}Async(cell.Value,actor,cancellationToken)";
                if(cross is null)
                    result.AppendLine($"                        values[{Literal(column.JsonName)}]={parse};");
                else
                {
                    result.AppendLine($"                        var path={parse};");
                    // 共享路径可能也产生同一个祖先槽。覆盖必须由首列自己提供末级ID。
                    if(requireExplicitKey && column == overwriteKey)
                        result.AppendLine($"                        if (!path.TryGetValue({Literal(column.JsonName)}, out var cellKey) || cellKey.ValueKind == JsonValueKind.Null) throw PageImportException.Input(PageImportError.MissingOverwriteKey);");
                    result.AppendLine($"                        var clear={CascadeTreeExcelRenderer.IsBlankPathCell("cell.Value")};")
                        .AppendLine($"                        crossInputs.Add({Literal(Header(column))},path,clear{(hasFixedCross?",await readFixedCrossParent()":"")});");
                }
                result.AppendLine("                    }").AppendLine("                    catch(PageImportException error) when(error.IsInputError)").AppendLine("                    {")
                    .AppendLine($"                        throw PageImportException.Input(error.Code!.Value,error.RowNumber,{Literal(Header(column))},error);").AppendLine("                    }");
            }
            else if (relation is not null)
            {
                // 数据库和授权异常不能被当成单元格类型错误；只为明确的无匹配分类补上已发布标题。
                result.AppendLine("                    try").AppendLine("                    {")
                    .AppendLine($"                        values[{Literal(column.JsonName)}] = await ImportRelation{page.Source.Id}_{column.Source.Id}Async(cell.Value, parentId, actor{(contextual?", relationContext":"")}, cancellationToken);")
                    .AppendLine("                    }").AppendLine("                    catch (PageImportException error) when (error.IsInputError)").AppendLine("                    {")
                    .AppendLine($"                        throw PageImportException.Input(error.Code!.Value, error.RowNumber, {Literal(Header(column))}, error);")
                    .AppendLine("                    }");
            }
            else if (column.Source.ControlKind is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree")
            {
                result.AppendLine("                    throw new NotSupportedException(\"此关系控件尚无安全的导入候选规则。\");").AppendLine("                }");
                continue;
            }
            else
            {
                // 先在本列内用与DTO一致的类型/JSON选项核验，避免整DTO反序列化后只剩属性路径、丢中文列名。
                result.AppendLine("                    try").AppendLine("                    {")
                    .AppendLine($"                        var normalized = {CellExpression(column)};");
                var binaryMaximum = column.Type == "byte[]?"
                    ? global::Metarill.Core.Contracts.BinaryFieldValue.MaximumLength(column.Source.ColumnLength) : null;
                if (binaryMaximum is { } maximum)
                    result.AppendLine($"                        if (normalized.Deserialize<{column.BoundaryType}>(JsonOptions) is {{ Length: > {maximum} }}) throw PageImportException.Input(PageImportError.BinaryLength);");
                else
                    result.AppendLine($"                        _ = normalized.Deserialize<{column.BoundaryType}>(JsonOptions);");
                if (column.IsJsonArray) result.AppendLine("                        if (normalized.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null)) throw PageImportException.Input(PageImportError.Array);");
                result.AppendLine($"                        values[{Literal(column.JsonName)}] = normalized;")
                    .AppendLine("                    }").AppendLine("                    catch (PageImportException error) when (error.IsInputError)").AppendLine("                    {")
                    .AppendLine($"                        throw PageImportException.Input(error.Code!.Value, error.RowNumber, {Literal(Header(column))}, error);")
                    .AppendLine("                    }").AppendLine("                    catch (Exception error) when (error is JsonException or FormatException or OverflowException)").AppendLine("                    {")
                    .AppendLine($"                        throw PageImportException.Input(PageImportError.{ErrorKind(column)}, columnName: {Literal(Header(column))}, inner: error);")
                    .AppendLine("                    }");
            }
            // 保留单元格类型及候选校验，初始值随后覆盖首列，并供后续同行关联使用。
            if (column.Source.Id == initialized?.Column.Source.Id)
                result.AppendLine($"                    values[{Literal(column.JsonName)}] = effectiveKey;");
            if(contextual&&hasCross&&(auxiliaries.ContainsKey(column.Source.Id)||
                column.Source.ControlKind=="CascadeTree"&&CrossTableWriteCompilation.Resolve(model,table,page,column).Definition is not null))
            {
                result.AppendLine("                    var crossContext=crossInputs.Merge(values);");
                foreach(var parent in dependency.ContextValues)
                    result.AppendLine($"                    if(crossContext.TryGetValue({Literal(parent.JsonName)},out var crossValue{parent.Source.Id}))relationContext[{Literal(parent.JsonName)}]=crossValue{parent.Source.Id};");
            }
            else if(contextual&&dependency.ContextValues.Any(parent=>parent.Source.Id==column.Source.Id))
                result.AppendLine($"                    {(BackendRenderer.PageInitialValue(model,table,page,column) is null?"":"if(existing is not null) ")}relationContext[{Literal(column.JsonName)}] = values[{Literal(column.JsonName)}];");
            result.AppendLine("                    break;").AppendLine("                }");
        }
        foreach (var title in displayHeaders)
            result.AppendLine($"                case {Literal(title)}: break;");
        result.AppendLine("                default: throw PageImportException.Input(PageImportError.UnknownHeader);")
            .AppendLine("            }").AppendLine("        }").AppendLine(hasCross?"        return crossInputs.Merge(values);":"        return values;").AppendLine("    }");
        foreach(var auxiliary in auxiliaries.Values)result.Append(CrossTableExcelRenderer.ImportAuxiliary(page,auxiliary));
        foreach (var relation in relations.Values) result.Append(RelationResolver(model, table, relation, page, dependency));
        foreach(var checkbox in DatabaseCheckboxCompilation.ForPage(model,table,page).Where(def=>columns.Any(column=>column.Source.Id==def.Source.Source.Id)))result.Append(DatabaseCheckboxExcelRenderer.Import(table,page,checkbox,dependency));
        foreach(var source in columns.Where(column=>column.Source.ControlKind=="CascadeTree"))result.Append(CascadeTreeExcelRenderer.Import(model,table,page,source));
        foreach(var multi in MultiSelectCompilation.ForPage(model,table,page).Where(multi=>columns.Any(column=>column.Source.Id==multi.Source.Source.Id)))result.Append(MultiSelectExcelRenderer.Import(model,table,page,multi,dependency));
        return result.ToString();
    }
    /// <summary>按原导入字段选出所有受影响分支，保留不在工作簿中的固定父路径。</summary>
    internal static IReadOnlyList<CrossTableWriteModel> CrossImportPlans(TableModel table,IReadOnlyList<CrossTableWriteModel> plans,IReadOnlyList<ColumnModel> columns)
    {
        // 共享上级的其它分支也可能承载不可覆盖的固定父参数。
        var auxiliaryIds=CrossTableExcelRenderer.Auxiliaries(table,plans,columns).Select(auxiliary=>auxiliary.Column.Source.Id).ToHashSet(StringComparer.Ordinal);
        return plans.Where(plan=>columns.Any(column=>column.Source.Id==plan.Read.Source.Source.Id)||
            plan.Levels.Any(level=>auxiliaryIds.Contains(level.Id.Source.Id))).ToArray();
    }

    /// <summary>导入与导出往返校验共用来源范围，只取实际关联的固定槽。</summary>
    internal static string CrossScopeInputs(GenerationModel model,TableModel table,PageModel page,IReadOnlyList<CrossTableWriteModel> plans,
        string parent,string dictionary,string indent)
    {
        var slots=plans.SelectMany(plan=>plan.Levels).Select(level=>level.Id.Source.Id).ToHashSet(StringComparer.Ordinal);
        return string.Concat(page.Scopes.Where(scope=>slots.Contains(scope.Column.Source.Id)).Select(scope=>
        {
            var value=scope.Source=="parent"&&CrossTableReadCompilation.IsTextParent(model,table,page,scope.Column)?parent+"!":
                ScopeValue(scope.Column,scope.Source=="parent"?parent+"!":"actor.ProjectId");
            return $"{indent}{dictionary}[{Literal(scope.Column.JsonName)}]=JsonSerializer.SerializeToElement({value},JsonOptions);\n";
        }));
    }

    /// <summary>同一固定父路径在导入事务内锁读，在导出快照内普通读。</summary>
    internal static string FixedCrossReader(GenerationModel model,TableModel table,PageModel page,
        IReadOnlyList<CrossTableWriteModel> plans,bool locking)
    {
        var parents=FixedSharedCrossParents(model,table,page,plans);
        return parents.Count==0?RedundantFixedCrossBatchReader(model,table,page,plans,locking):FixedCrossBatchReader(page,parents,locking);
    }

    /// <summary>共享非冗余末级父范围必须反查真实路径祖先。</summary>
    private static IReadOnlyList<CrossTableWriteModel> FixedSharedCrossParents(GenerationModel model,TableModel table,PageModel page,
        IReadOnlyList<CrossTableWriteModel> imported)
    {
        if(table.Source.IsRongyu!=0||imported.Count==0)return [];
        var parents=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column.Source.Id).ToHashSet(StringComparer.Ordinal);
        return SharedCrossTableCompilation.ForPage(model,table,page).Groups
            .Where(group=>group.Plans.Any(plan=>imported.Any(item=>item.Read.Source.Source.Id==plan.Read.Source.Source.Id)))
            .SelectMany(group=>group.Plans)
            .Where(plan=>parents.Contains(plan.Read.Source.Source.Id)&&plan.Levels[^1].Id.Source.Id==plan.Read.Source.Source.Id)
            .ToArray();
    }

    /// <summary>按固定层位锁读，重合祖先必须一致，且不能成为用户提交字段。</summary>
    private static string FixedCrossBatchReader(PageModel page,IReadOnlyList<CrossTableWriteModel> parents,bool locking)
    {
        var body=new StringBuilder();
        foreach(var parent in parents)
        {
            var source=parent.Read.Source.Source.Id;
            body.AppendLine($"            var path{source}=await CrossReader{page.Source.Id}_{source}(actor,{(locking?"true":"false")},false){NonRedundantCrossParentCompilation.PathSuffix(parent.Read,parent.Levels.Count-1,$"LogicalParentId{page.Source.Id}(request.ParentId)")};");
            foreach(var (level,index) in parent.Levels.Take(parent.Levels.Count-1).Select((level,index)=>(level,index)))
            {
                var key=Literal(level.Id.JsonName);
                var value=$"path{source}.Path[{index}].Id";
                body.AppendLine($"            if(!fixedIds.TryAdd({key},JsonSerializer.SerializeToElement({value}))&&fixedIds[{key}].GetString()!={value})throw PageImportException.Input(PageImportError.Relation);");
            }
        }
        return $$"""
        Task<IReadOnlyDictionary<string,JsonElement>>? fixedCrossParent = null;
        Task<IReadOnlyDictionary<string,JsonElement>> ReadFixedCrossParent() => fixedCrossParent ??= LoadFixedCrossParentAsync();
        async Task<IReadOnlyDictionary<string,JsonElement>> LoadFixedCrossParentAsync()
        {
            var fixedIds=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
{{body}}            return fixedIds;
        }

""";
    }

    /// <summary>从实际绑定的冗余路径父键读取同行约束。独立父外键只限制来源记录，不代替级联选择。</summary>
    private static string RedundantFixedCrossBatchReader(GenerationModel model,TableModel table,PageModel page,
        IReadOnlyList<CrossTableWriteModel> imported,bool locking)
    {
        if(imported.Count==0||!SharedRedundantParentCompilation.Enabled(model,table,page))return "";
        var slots=imported.SelectMany(plan=>plan.Levels.Select(level=>level.Id))
            .DistinctBy(column=>column.Source.Id).ToDictionary(column=>column.Source.ColumnName,StringComparer.Ordinal);
        var paths=page.Scopes.Where(scope=>scope.Source=="parent")
            .SelectMany(scope=>SharedRedundantParentCompilation.ForColumn(model,table,page,scope.Column)
                .Where(path=>scope.Column.Source.ColumnName==path.Level.Prefix+"_id"));
        var body=new StringBuilder();
        foreach(var path in paths)
        {
            var shared=path.Read.Levels.Take(path.Index+1).Select((level,index)=>(Name:level.Prefix+"_id",Index:index))
                .Where(level=>slots.ContainsKey(level.Name)).ToArray();
            if(shared.Length==0)continue;
            var local="path"+path.Read.Source.Source.Id+"_"+path.Index;
            body.AppendLine($"            var {local}=await {SharedRedundantParentCompilation.ReadPath(path,page,locking?"true":"false","request.ParentId")};");
            foreach(var (column,index) in shared)
            {
                var key=Literal(slots[column].JsonName);
                var value=$"{local}.Path[{index}].Id";
                body.AppendLine($"            if(!fixedIds.TryAdd({key},JsonSerializer.SerializeToElement({value}))&&fixedIds[{key}].GetString()!={value})throw PageImportException.Input(PageImportError.Relation);");
            }
        }
        if(body.Length==0)return "";
        return $$"""
        Task<IReadOnlyDictionary<string,JsonElement>>? fixedCrossParent = null;
        Task<IReadOnlyDictionary<string,JsonElement>> ReadFixedCrossParent() => fixedCrossParent ??= LoadFixedCrossParentAsync();
        async Task<IReadOnlyDictionary<string,JsonElement>> LoadFixedCrossParentAsync()
        {
            var fixedIds=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
{{body}}            return fixedIds;
        }

""";
    }

    /// <summary>匹配锁定读只取主键和省略输入需要的旧上下文。标准更新再读取完整实体。</summary>
    private static string OverwriteMatchProjection(TableModel table, PageModel page, ImportDependencyPlan dependency)
    {
        var columns = table.Columns.Where(column => column.IsId)
            .Concat(dependency.ExistingValues.Where(column => column.Source.ColumnName != "yz_project_id"
                && !page.Scopes.Any(scope => scope.Source == "parent" && scope.Column.Source.Id == column.Source.Id)))
            .DistinctBy(column => column.Source.Id);
        return $"entity => new {table.EntityType} {{ {string.Join(", ", columns.Select(column => $"{column.Property} = entity.{column.Property}"))} }}";
    }

    /// <summary>候选反查复用目标项目及安全关系范围，重名和不存在均报错。</summary>
    private static string RelationResolver(GenerationModel model, TableModel table, RelationModel relation, PageModel page, ImportDependencyPlan dependency)
    {
        if((relation.ImportCondition is not null||SingleSelectionExcelRenderer.RequiresFixedRead(relation))&&
            !DerivedRelationNamesCompilation.UsesExactSingle(relation))
            return SingleSelectionExcelRenderer.Import(model,relation,page,dependency);
        if(DerivedRelationNamesCompilation.UsesFixedRead(model,relation))return DerivedRelationNamesRenderer.Import(model,relation,page,dependency);
        if (relation.ExcelOnly || relation.ExcelTargetExact || SingleSelectionExcelRenderer.RequiresStoredCurrentRead(table, relation))
            return SingleSelectionExcelRenderer.Import(model, relation, page, dependency);
        var suffix = page.Source.Id + "_" + relation.SourceColumn.Source.Id;
        var textName = relation.NameColumn.Type == "string?";
        var locking = relation.SharedTextParent is not null||relation.SharedSelfTreeParent is not null||relation.SharedInt32CrossParent;
        var result = new StringBuilder().AppendLine("    /// <summary>Excel 关系名称必须唯一落在已授权候选范围，数字 ID 也核对归属。</summary>")
            .AppendLine($"    private async Task<JsonElement> ImportRelation{suffix}Async(JsonElement cell, string? parentId, RuntimeActor actor{(dependency.Contextual?", IReadOnlyDictionary<string, JsonElement> relationContext":"")}, CancellationToken cancellationToken)")
            .AppendLine("    {").AppendLine($"        if (cell.ValueKind == JsonValueKind.Null || {SingleSelectionExcelRenderer.BlankImportCell(textName)}) return JsonSerializer.SerializeToElement<object?>(null);");
        var bound = relation.ParentBinding?.Declared == true;
        var mapped = dependency.Parents.GetValueOrDefault(relation.SourceColumn.Source.Id);
        string nameScope;
        if (bound || locking || relation.Conditions is not null || relation.TargetPage.Condition is not null || relation.SourceColumn.Source.ControlKind=="SelectPage" || mapped is not null)
        {
            // 来源已按import授权；固定源父/目标父不能混用，名称匹配前先复用目标授权和服务器推导范围。
            // 无效声明同样走固定RejectBound，绝不回退宽查询；普通未绑定关系保持原合同。
            if(mapped is not null)result.AppendLine($"        if (!relationContext.TryGetValue({Literal(mapped.JsonName)}, out var targetParent) || targetParent.ValueKind == JsonValueKind.Null || string.IsNullOrWhiteSpace(targetParent.ToString())) throw PageImportException.Input(PageImportError.Relation);");
            nameScope = $"await OptionsScope{suffix}Async(parentId, {(mapped is null?"null":"targetParent.ToString()")}, actor, cancellationToken, {(locking?"true":"false")}, false{RelationConditionsCompilation.ImportArgument(relation)})";
            result.AppendLine($"        var query = {nameScope};");
        }
        else
        {
            nameScope = "NameScope()";
            var indent = textName ? "            " : "        ";
            if (textName) result.AppendLine($"        ISelect<{relation.Target.EntityType}> NameScope()").AppendLine("        {");
            result.AppendLine($"{indent}var query = session.Select<{relation.Target.EntityType}>();");
            if (relation.Target.Columns.Any(column => column.Source.ColumnName == "delete_no")) result.AppendLine($"{indent}query = query.Where(entity => entity.DeleteNo == null);");
            var project = relation.Target.Columns.SingleOrDefault(column => column.Source.ColumnName == "yz_project_id");
            if (project is not null && (!relation.Target.IsGlobal || relation.TargetPage.Scopes.Concat(relation.Scopes).Any(scope => scope.Source == "project")))
                result.AppendLine($"{indent}query = query.Where(entity => entity.{project.Property} == {ScopeValue(project, "actor.ProjectId")});");
            foreach (var (column, source) in relation.TargetPage.Scopes.Concat(relation.Scopes).Where(scope => scope.Source == "parent"))
                result.AppendLine($"{indent}if (string.IsNullOrWhiteSpace(parentId)) throw new ArgumentException(\"关系候选要求父记录上下文。\");")
                    .AppendLine($"{indent}query = query.Where(entity => entity.{column.Property} == {ScopeValue(column, "parentId")});");
            if (textName) result.AppendLine("            return query;").AppendLine("        }")
                .AppendLine($"        var query = {nameScope};");
        }
        result.AppendLine("        if (cell.ValueKind == JsonValueKind.Number)").AppendLine("        {")
            .AppendLine("            long id; try { id = cell.GetInt64(); } catch (Exception error) when (error is FormatException or OverflowException) { throw PageImportException.Input(PageImportError.Number, inner: error); }")
            .AppendLine("            query = query.Where(entity => entity.Id == id);").AppendLine("        }")
            .AppendLine("        else").AppendLine("        {");
        if (textName) result.AppendLine(SingleSelectionExcelRenderer.PreferExactPhysicalName(relation.NameColumn, suffix, nameScope, locking));
        else result.AppendLine("            var label = cell.ToString().Trim();");
        result.AppendLine($"            query = query.Where(entity => entity.{relation.NameColumn.Property} == label);").AppendLine("        }")
            .AppendLine($"        var candidates = await query{(locking?".ForUpdate()":"")}.Limit(2).ToListAsync(entity => new {{ entity.Id }}, cancellationToken);")
            .AppendLine("        if (candidates.Count != 1) throw PageImportException.Input(PageImportError.Relation);")
            .AppendLine("        return JsonSerializer.SerializeToElement(candidates[0].Id.ToString(CultureInfo.InvariantCulture));").AppendLine("    }");
        return result.ToString();
    }
    /// <summary>覆盖键必须已有可执行的单值导入转换，且在来源表可直接按物理值匹配。</summary>
    internal static bool SupportsScalarOverwriteKey(GenerationModel model,TableModel table,PageModel page,ColumnModel key)
    {
        if(key.IsJsonArray||key.IsManagedCascadeName||
            key.Type is not ("string?" or "int?" or "long?" or "decimal?" or "double?" or "bool?" or "DateTime?" or "TimeSpan?")||
            !NonRedundantReadCompilation.Physical(model,table,key))return false;
        return key.Source.ControlKind switch
        {
            "" or "Text" or "TextArea" or "Number" or "ConstList" or "ConstDownList" or "CheckBox" or "date" or "date_time" or "time"=>true,
            "List" or "SelectPage"=>RelationCompilation.ForPage(model,page,forExcel:true).Any(relation=>relation.SourceColumn.Source.Id==key.Source.Id),
            "CascadeTree" when !NonRedundantCrossTableSubset.Declared(key)=>CascadeTreeWriteCompilation.Resolve(model,table,page,key).Definition is not null,
            _=>false
        };
    }

    /// <summary>规范化空值、日期、常量标签和数组单元格，再交给生成 DTO 校验。</summary>
    private static string CellExpression(ColumnModel column)
    {
        if (column.Source.ControlKind is "ConstList" or "ConstDownList")
        {
            var choices = column.Source.ControlDetail.Split(',').Select(token => token.Split('|', 2)).Where(pair => pair.Length == 2).ToArray();
            if (choices.Length == 0) throw new InvalidOperationException("常量导入选项未配置：" + column.Source.Name);
            // 保留已声明的标签与原始值的优先级，再兼容工作簿对数值的规范化。
            var options = choices.Select(pair => (Text: pair[0], Raw: pair[1],
                Number: BackendRenderer.ConstantNumberText(column, pair[1]))).ToArray();
            var declared = options.SelectMany(option => new[] { option.Text, option.Raw }
                .Select(label => (label, value: option.Number ?? option.Raw)));
            var normalized = options.Where(option => option.Number is not null)
                .Select(option => (label: option.Number!, value: option.Number!));
            var cases = declared.Concat(normalized).DistinctBy(pair => pair.label, StringComparer.Ordinal);
            // Excel 的布尔单元格和原数字选项共用同一查找键。显式文本标签仍先匹配。
            var key = column.IsBooleanConstant
                ? "(cell.Value.ValueKind switch { JsonValueKind.True => \"1\", JsonValueKind.False => \"0\", _ => cell.Value.ToString() })"
                : "cell.Value.ToString()";
            var arms = cases.Select(pair =>
            {
                var value = column.Type switch
                {
                    "string?" => Literal(pair.value),
                    "bool?" => pair.value.Length == 0 ? "(bool?)null" : pair.value == "1" ? "true" : "false",
                    _ => $"JsonSerializer.Deserialize<{column.Type}>({Literal(JsonSerializer.Serialize(pair.value))}, JsonOptions)"
                };
                return $"{Literal(pair.label)} => JsonSerializer.SerializeToElement({value})";
            }).ToList();
            // 原表格可包含空白标签或文本编码。先匹配已声明选项，未命中的空白才表示空值。
            arms.Add("_ when string.IsNullOrWhiteSpace(cell.Value.ToString()) => JsonSerializer.SerializeToElement<object?>(null)");
            const string rejected = "_ => throw PageImportException.Input(PageImportError.Constant)";
            if (column.Type == "double?")
            {
                // 原 Excel 的 JSON 数值可能有不同指数写法，确认数值相等后才采用对应选项。
                var numbers = options.Select(option => option.Number).OfType<string>().Distinct(StringComparer.Ordinal);
                var numericArms = numbers.Select(number => $"{number}D => JsonSerializer.SerializeToElement({number}D)").Append(rejected);
                arms.Add("_ when ExactNumericValue.TryDouble(cell.Value.ToString(), out var numericConstant) => numericConstant switch { " +
                    string.Join(", ", numericArms) + " }");
            }
            arms.Add(rejected);
            return "cell.Value.ValueKind == JsonValueKind.Null ? JsonSerializer.SerializeToElement<object?>(null) : "
                + key + " switch { " + string.Join(", ", arms) + " }";
        }
        if(column.Type=="byte[]?")return "cell.Value.Clone()";
        if (column.UsesLegacyMediaExcelUrl) return "global::Metarill.Core.Contracts.LegacyMediaValue.ReadExcelCell(cell.Value)";
        if (column.IsJsonArray) return "cell.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(cell.Value.GetString()) ? JsonSerializer.Deserialize<JsonElement>(cell.Value.GetString()!) : cell.Value.Clone()";
        if (column.IsPoint) return "JsonSerializer.SerializeToElement(PointFieldValue.Parse(cell.Value))";
        if (column.Type == "string?") return "cell.Value.ValueKind == JsonValueKind.Null ? JsonSerializer.SerializeToElement<object?>(null) : JsonSerializer.SerializeToElement(cell.Value.ToString())";
        if (column.Type == "bool?") return "cell.Value.ValueKind == JsonValueKind.Null || string.IsNullOrWhiteSpace(cell.Value.ToString()) ? JsonSerializer.SerializeToElement<object?>(null) : cell.Value.ToString().ToLowerInvariant() switch { \"1\" or \"true\" or \"是\" or \"男\" => JsonSerializer.SerializeToElement(true), \"0\" or \"false\" or \"否\" or \"女\" => JsonSerializer.SerializeToElement(false), _ => throw PageImportException.Input(PageImportError.Boolean) }";
        if(column.Type=="TimeSpan?")return $"JsonSerializer.SerializeToElement({TimeFieldCompilation.Value(column)}.Parse(cell.Value),JsonOptions)";
        if (column.Type == "DateTime?")
        {
            // 首列匹配早于实体赋值，DATE 单元格必须在生成匹配键时取日期部分。
            var dateOnly = column.IsDateColumn ? ".Date" : "";
            return "cell.Value.ValueKind == JsonValueKind.Null || string.IsNullOrWhiteSpace(cell.Value.ToString()) ? JsonSerializer.SerializeToElement<object?>(null) : " +
                $"JsonSerializer.SerializeToElement(DateTime.Parse(cell.Value.ToString(), CultureInfo.InvariantCulture){dateOnly})";
        }
        return "cell.Value.ValueKind == JsonValueKind.Null || string.IsNullOrWhiteSpace(cell.Value.ToString()) ? JsonSerializer.SerializeToElement<object?>(null) : cell.Value.Clone()";
    }
    /// <summary>类型错误只映射固定公开分类，原异常消息不进入返回值。</summary>
    private static string ErrorKind(ColumnModel column) => column.IsPoint ? "Point" : column.Source.ControlKind is "ConstList" or "ConstDownList" ? "Constant" : column.IsJsonArray ? "Array" : column.Type switch { "byte[]?"=>"Binary", "bool?" => "Boolean", "DateTime?" or "TimeSpan?" => "DateTime", _ => "Number" };
    /// <summary>Excel 使用中文标题，空标题回退为稳定字段名。</summary>
    internal static string Header(ColumnModel column) => string.IsNullOrWhiteSpace(column.Source.Name) ? column.JsonName : column.Source.Name;
    /// <summary>安全生成 C# 字符串字面量。</summary>
    private static string Literal(string value) => JsonSerializer.Serialize(value);
    /// <summary>导入候选与标准写入共用规范整数身份，字符串范围不保留前导零别名。</summary>
    private static string ScopeValue(ColumnModel column, string value) => column.Type switch { "string?" => $"long.Parse({value}, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)", "long?" or "long" => $"long.Parse({value}, CultureInfo.InvariantCulture)", "int?" => $"int.Parse({value}, CultureInfo.InvariantCulture)", _ => throw new InvalidOperationException("关系范围字段类型无效。") };
}
