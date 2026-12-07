using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed partial class MetadataWorkbenchBusiness
{
    private const int BatchColumnSortStep = 10;

    /// <summary>只读解析与校验，不能借此执行DDL或生成代码。</summary>
    public Task<BatchColumnPreview> PreviewBatchColumnsAsync(JsonElement request,CancellationToken cancellationToken=default)
    {
        var input=BatchRequest(request);
        return InFieldWorkbenchScopeAsync(input.TableId,
            async scope => (await PrepareColumnsAsync(scope, input.Content, cancellationToken)).Preview, cancellationToken);
    }
    /// <summary>专门配置领域入口保留原禁用的普通新增页；锁内重检、配置行与afterAdd整体提交。</summary>
    public Task<object> SaveBatchColumnsAsync(JsonElement request,CancellationToken cancellationToken=default)
    {
        var input=BatchRequest(request);
        return InFieldWorkbenchScopeAsync<object>(input.TableId, async scope =>
        {
            var (preview, maximum) = await PrepareColumnsAsync(scope, input.Content, cancellationToken);
            if (!preview.Valid) throw new BatchColumnValidationException(preview);
            var actor = authorization.RequireAdministrator();
            var added = await InsertBatchColumnsAsync(
                preview.Rows.Select((row, index) => (scope, row, maximum + (index + 1) * BatchColumnSortStep)),
                actor, cancellationToken);
            return new { savedCount = added.Count, columnIds = added.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray(),
                configuration = "saved", database = "pending", generation = "pending" };
        },cancellationToken);
    }
    /// <summary>原字段工作台读取当前表配置，不能按任意客户端SQL查询。</summary>
    public Task<object> WorkbenchColumnsAsync(JsonElement request,CancellationToken cancellationToken=default)
    {
        MetadataWorkbenchRules.Object(request, "config_table_id");
        var tableId = FieldWorkbenchTableId(request);
        return InFieldWorkbenchScopeAsync<object>(tableId, scope => Task.FromResult<object>(scope.Columns
            .OrderBy(row=>Convert.ToInt32(row.GetValueOrDefault("sort_no")??0,CultureInfo.InvariantCulture)).ThenBy(row=>SqlRowStore.Id(row))
            .Select(row=>new{id=SqlRowStore.Text(row,"id"),name=SqlRowStore.Text(row,"name"),columnName=SqlRowStore.Text(row,"column_name"),
                columnType=SqlRowStore.Text(row,"column_type"),controlKind=SqlRowStore.Text(row,"control_kind")}).ToArray()),cancellationToken);
    }

    /// <summary>保持原项目锁及字段读取顺序，只把工作台权限和不可访问的表转换成明确的拒绝原因。</summary>
    private Task<T> InFieldWorkbenchScopeAsync<T>(long tableId, Func<TableScope, Task<T>> operation, CancellationToken token)
    {
        if (!authorization.RequireActor().IsAdministrator) throw new FieldWorkbenchAccessException();
        return InMetadataTransactionAsync(async () =>
        {
            var scope = await ReadTableScopeAsync(tableId, token, static () => new FieldWorkbenchAccessException());
            return await operation(scope);
        }, token);
    }
    /// <summary>保持原表单字段名，同时严格拒绝客户端注入归属或系统字段。</summary>
    private (long TableId, string Content) BatchRequest(JsonElement request)
    {
        MetadataWorkbenchRules.Object(request, "config_table_id", "content");
        return (FieldWorkbenchTableId(request), MetadataWorkbenchRules.Text(request, "content"));
    }

    /// <summary>未选表返回原范围拒绝提示，未登录仍使用宿主的会话提示。</summary>
    private long FieldWorkbenchTableId(JsonElement request)
    {
        if (!MetadataWorkbenchRules.MissingId(request, "config_table_id"))
            return MetadataWorkbenchRules.Id(request, "config_table_id");
        _ = authorization.RequireActor();
        throw new FieldWorkbenchAccessException();
    }

    /// <summary>先写入整批字段配置，再执行新增联动，同批引用可在任意顺序下由同一事务读到。</summary>
    private async Task<IReadOnlyList<long>> InsertBatchColumnsAsync(
        IEnumerable<(TableScope Scope, BatchColumnPreviewRow Row, int SortNo)> rows, RuntimeActor actor, CancellationToken token)
    {
        var project = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
        var staged = new List<(long Id, Dictionary<string, object?> Values)>();
        foreach (var (scope, row, sortNo) in rows)
        {
            var id = ids.NextId();
            var now = BusinessCalendar.Now;
            var values = new Dictionary<string, object?>
            {
                ["id"] = id, ["config_table_id"] = SqlRowStore.Id(scope.Table), ["config_table_name"] = SqlRowStore.Text(scope.Table, "name"),
                ["yz_project_id"] = project,
                ["name"] = row.Name, ["column_name"] = row.ColumnName, ["column_type"] = row.ColumnType, ["logical_type"] = row.LogicalType,
                ["column_length"] = row.ColumnLength,
                ["control_kind"] = row.ControlKind, ["control_detail"] = row.ControlDetail, ["join_table"] = row.JoinTable,
                ["link_config_table_id"] = row.LinkTableId, ["precision"] = row.Precision, ["scale"] = row.Scale, ["sort_no"] = sortNo,
                ["insert_time"] = now, ["update_time"] = now, ["insert_manager_id"] = actor.AccountId, ["update_manager_id"] = actor.AccountId
            };
            if (row.McpOptions is { } options)
                foreach (var (key, value) in options) values[key] = value;
            ConfigurationColumnDefaults.Fill(values, registry.Platform);
            await store.InsertAsync("config_column", values, token);
            staged.Add((id, values));
        }
        foreach (var (id, values) in staged)
            await configurationMutations.BeforeCommitAsync(new RecordMutationContext("6217715532627968", "config_column", id,
                actor.ProjectId, values, false, store.Session.CurrentTransaction!, true), token);
        return staged.Select(column => column.Id).ToArray();
    }

    private static bool HasPhysicalSchema(TableScope scope) => SqlRowStore.Id(scope.Table, "is_view") == 0 &&
        SqlRowStore.Id(scope.Table, "is_function_table") == 0;

    /// <summary>既有字段与同项目关系在锁内再次读取，预检成功不是免校验保存凭据。</summary>
    private async Task<(BatchColumnPreview Preview, int MaximumSortNo)> PrepareColumnsAsync(
        TableScope scope, string content, CancellationToken cancellationToken)
    {
        var rows = BatchColumnParser.Parse(SqlRowStore.Id(scope.Table), content, HasPhysicalSchema(scope),
            ConfigurationPageDefaults.IsFunctionTable(scope.Table), checkInt32ParentsInScope: true);
        var maximum = await PrepareColumnsAsync(scope, rows, appendSortNumbers: true, cancellationToken);
        var owner = MetadataRepository.DecodeRow<TableMetadata>(scope.Table);
        await ValidateInt32ParentFieldsAsync(rows.Select(row => (row, owner)), SqlRowStore.Id(scope.Project), cancellationToken);
        return (BatchColumnParser.Preview(rows), maximum);
    }

    /// <summary>统一解析既有字段、目标表和表单上下文。仅网页工作台自动追加排序号。</summary>
    private async Task<int> PrepareColumnsAsync(
        TableScope scope, IReadOnlyList<BatchColumnPreviewRow> rows, bool appendSortNumbers, CancellationToken cancellationToken,
        List<Dictionary<string, object?>>? lockedTables = null)
    {
        var names=scope.Columns.Select(row=>SqlRowStore.Text(row,"column_name")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Where(row => names.Contains(row.ColumnName)))
            BatchColumnParser.Error(row, "columnName", "ALREADY_EXISTS", "数据库字段名已存在于当前表");
        var owner = MetadataRepository.DecodeRow<TableMetadata>(scope.Table);
        // 在第一行校验前纳入同批已解析字段，关联行可以引用排在它后面的表单字段。
        var formScope = new RelationConditionFormScope(owner, scope.Columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>)
            .Concat(rows.Where(row => row.Errors.Count == 0).Select(row => DraftColumn(owner, row))).ToArray());
        var actor=authorization.RequireAdministrator();
        var projectId = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
        var tables = lockedTables ?? await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?> { ["yz_project_id"] = projectId }, cancellationToken);
        var columnCache=new Dictionary<long,List<Dictionary<string,object?>>>();
        foreach(var row in rows)
        {
            if (row.Errors.Count != 0) continue;
            if (ConfigurationSelectionRules.Applies(row.ControlKind))
            {
                try
                {
                    var selectionTarget = await ConfigurationSelectionRules.ValidateAsync(store, projectId,
                        DraftColumn(owner, row), null, cancellationToken, formScope);
                    if (row.JoinTable.Length > 0) row.LinkTableId = long.Parse(selectionTarget.Id, CultureInfo.InvariantCulture);
                }
                catch (BusinessRuleException error)
                {
                    BatchColumnParser.Error(row, "controlDetail", "INVALID_RELATION", error.Message);
                }
                continue;
            }

            if (row.ControlKind == "List")
            {
                await PrepareListColumnAsync(owner, row, projectId, formScope, cancellationToken);
                continue;
            }

            if (row.ControlKind == "MultiCheckBoxDatabase")
            {
                try
                {
                    var checkboxTarget = await ConfigurationCheckboxRules.ValidateAsync(store, projectId,
                        owner, DraftColumn(owner, row), null, cancellationToken, formScope);
                    if (row.JoinTable.Length > 0 && checkboxTarget is not null)
                        row.LinkTableId = long.Parse(checkboxTarget.Id, CultureInfo.InvariantCulture);
                }
                catch (BusinessRuleException error)
                {
                    BatchColumnParser.Error(row, "controlDetail", "INVALID_RELATION", error.Message);
                }
                continue;
            }

            if(row.JoinTable.Length==0)continue;
            JsonElement? detail=null;
            if(row.ControlDetail.Length>0)
                try{using var parsed=JsonDocument.Parse(row.ControlDetail);if(parsed.RootElement.ValueKind!=JsonValueKind.Object)throw new JsonException();detail=parsed.RootElement.Clone();}
                catch(JsonException){BatchColumnParser.Error(row,"controlDetail","INVALID_RELATION","关联控件明细必须是JSON对象");continue;}
            string Value(string key)=>detail is{}element&&element.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()!:"";
            var targetName=row.JoinTable.Length>0?row.JoinTable:Value("table");var targetId=Value("tableId");
            if (targetId.Length == 0 && row.LinkTableId is long declaredTarget)
                targetId = declaredTarget.ToString(CultureInfo.InvariantCulture);
            var target=targetId.Length>0?tables.SingleOrDefault(table=>SqlRowStore.Text(table,"id")==targetId):tables.FirstOrDefault(table=>SqlRowStore.Text(table,"table_name")==targetName);
            if(target is null||(targetName.Length>0&&SqlRowStore.Text(target,"table_name")!=targetName)){BatchColumnParser.Error(row,"controlDetail","INVALID_RELATION","关联表必须存在且属于当前项目");continue;}
            var nameField=Value("nameField");if(nameField.Length==0)nameField="name";
            var id=SqlRowStore.Id(target);
            if(!columnCache.TryGetValue(id,out var columns)){columns=await store.ReadForUpdateAsync("config_column",new Dictionary<string,object?>{{"config_table_id",id}},cancellationToken);columnCache[id]=columns;}
            if(!columns.Any(column=>SqlRowStore.Text(column,"column_name")==nameField&&SqlRowStore.Text(column,"yz_project_id")==actor.ProjectId)){BatchColumnParser.Error(row,"controlDetail","INVALID_RELATION","关联显示字段不存在于当前项目目标表");continue;}
            row.LinkTableId=id;row.JoinTable=SqlRowStore.Text(target,"table_name");
        }
        await ValidateBatchCascadeColumnsAsync(scope.Columns, rows, owner,
            HasPhysicalSchema(scope), cancellationToken);

        // 保存沿用同一事务中核对的最大排序号，预检为首条超限输入返回行错误。
        var maximum = scope.Columns.Count == 0 ? 0 :
            scope.Columns.Max(row => Convert.ToInt32(row.GetValueOrDefault("sort_no") ?? 0, CultureInfo.InvariantCulture));
        var remaining = (int)(((long)int.MaxValue - maximum) / BatchColumnSortStep);
        if (appendSortNumbers && rows.All(row => row.Errors.Count == 0) && rows.Count > remaining)
            BatchColumnParser.Error(rows[remaining], "sortNo", "INVALID_ORDER", "字段排序号已达到上限，请先调整排序");
        return maximum;
    }

    /// <summary>用同批已通过校验的各表字段补充锁定目录，核对 INT 父列的实际节点键。</summary>
    private async Task ValidateInt32ParentFieldsAsync(IEnumerable<(BatchColumnPreviewRow Row, TableMetadata Owner)> rows,
        long project, CancellationToken token)
    {
        var valid = rows.Where(input => input.Row.Errors.Count == 0).ToArray();
        var candidates = valid.Where(input => input.Owner is { IsView: 0, IsFunctionTable: 0 } &&
            input.Row.LogicalType == "int32" && input.Row.ColumnName.EndsWith("_id", StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0) return;
        var drafts = valid.ToDictionary(input => input.Row, input =>
        {
            var field = DraftColumn(input.Owner, input.Row);
            field.Id = $"batch-field-{input.Owner.Id}-{input.Row.RowNumber.ToString(CultureInfo.InvariantCulture)}";
            return field;
        });
        var proven = await ConfigurationCascadeRules.ProvenNewInt32ParentsAsync(store, project, drafts.Values, token);
        foreach (var (row, _) in candidates)
            if (!proven.Contains(drafts[row].Id))
                BatchColumnParser.Error(row, "columnType", "INVALID_TYPE", "INT 标识列须对应实际级联的 INT 节点键。");
    }

    /// <summary>批量保存补齐已核实的目标表，保留原 pageId、排序和清空键。</summary>
    private async Task PrepareListColumnAsync(TableMetadata owner, BatchColumnPreviewRow row, long project, RelationConditionFormScope formScope,
        CancellationToken token)
    {
        var source = DraftColumn(owner, row);
        try
        {
            var target = await ConfigurationListRules.ValidateAsync(store, project, source, null, token, formScope)
                ?? throw new BusinessRuleException("普通批量字段不能声明平台固定目录。");
            if (row.JoinTable.Length > 0 && row.JoinTable != target.Table.TableName)
                throw new BusinessRuleException("下拉列表关联表与目标数据表不一致。");

            row.LinkTableId = long.Parse(target.Table.Id, CultureInfo.InvariantCulture);
            row.JoinTable = target.Table.TableName;
            row.LogicalType = "int64";
            row.ColumnType = "bigint";
            row.ColumnLength = "";
            var detail = string.IsNullOrWhiteSpace(row.ControlDetail) ? new JsonObject() : JsonNode.Parse(row.ControlDetail)!.AsObject();
            detail["table"] = row.JoinTable;
            detail["tableId"] = target.Table.Id;
            detail["nameField"] = target.NameField;
            row.ControlDetail = detail.ToJsonString(JsonDefaults.Options);
        }
        catch (BusinessRuleException error)
        {
            BatchColumnParser.Error(row, "controlDetail", "INVALID_RELATION", error.Message);
        }
    }

    /// <summary>预检兼顾本批新级联和已有级联，配置写入在原事务锁内再次校验。</summary>
    private async Task ValidateBatchCascadeColumnsAsync(List<Dictionary<string, object?>> current,
        IReadOnlyList<BatchColumnPreviewRow> rows, TableMetadata owner, bool entityTable, CancellationToken token)
    {
        var valid = rows.Where(row => row.Errors.Count == 0).ToArray();
        var declaresCascade = valid.Any(row => row.ControlKind == "CascadeTree");
        var canOccupyManagedColumns = entityTable && valid.Any(row => ConfigurationCascadeRules.CanBeManagedColumn(row.ColumnName)) &&
            current.Any(row => SqlRowStore.Text(row, "control_kind") == "CascadeTree");
        if (!declaresCascade && !canOccupyManagedColumns) return;

        var declared = entityTable ? current.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray() : [];
        var pending = valid.ToDictionary(row => row, row => DraftColumn(owner, row));
        var managed = ConfigurationCascadeRules.ExistingManagedColumns(entityTable ? declared.Concat(pending.Values) : []);
        foreach (var (row, field) in pending)
        {
            if (row.ControlKind == "CascadeTree")
            {
                try
                {
                    var others = entityTable ? pending.Values.Where(column => column != field) : Enumerable.Empty<ColumnMetadata>();
                    await ConfigurationCascadeRules.ValidateTableFieldAsync(row.ControlDetail, row.ColumnName, row.LogicalType,
                        declared.Concat(others), store, owner, persistLink: false, token);
                    if (entityTable && owner.IsRongyu == 1)
                    {
                        // 临时标识只进入内存编译目录，原下拉预检仍沿用真实数据库标识。
                        var candidates = pending.ToDictionary(entry => entry.Key, entry =>
                        {
                            var draft = DraftColumn(owner, entry.Key);
                            draft.Id = "batch-draft-" + entry.Key.RowNumber.ToString(CultureInfo.InvariantCulture);
                            draft.LinkConfigTableId = entry.Value.LinkConfigTableId;
                            return draft;
                        });
                        await ConfigurationCascadeRules.RequireCascadeCacheBindingAsync(store, owner, candidates[row], token, candidates.Values);
                    }
                }
                catch (BusinessRuleException error)
                {
                    BatchColumnParser.Error(row, "controlDetail", "INVALID_RELATION", error.Message);
                    continue;
                }
            }

            try
            {
                await ConfigurationCascadeRules.ValidateManagedColumnAsync(field, managed, store, owner, persistLink: false, token);
            }
            catch (BusinessRuleException error)
            {
                BatchColumnParser.Error(row, "columnName", "INVALID_RELATION", error.Message);
            }
        }
    }

    /// <summary>预检控件使用和写入后相同的关系声明，保留原工具提供的目标和虚拟字段标识。</summary>
    private static ColumnMetadata DraftColumn(TableMetadata owner, BatchColumnPreviewRow row)
    {
        var column = new ColumnMetadata
        {
            ConfigTableId = owner.Id, YzProjectId = owner.YzProjectId,
            ColumnName = row.ColumnName, LogicalType = row.LogicalType, ColumnLength = row.ColumnLength,
            ControlKind = row.ControlKind, ControlDetail = row.ControlDetail,
            LinkConfigTableId = row.LinkTableId?.ToString(CultureInfo.InvariantCulture) ?? "",
            IsVirtualColumn = (int?)row.McpOptions?.GetValueOrDefault("is_virtual_column") ?? 0,
            Extra = new() { ["joinTable"] = JsonSerializer.SerializeToElement(row.JoinTable) }
        };
        if (row.McpOptions is { } options)
        {
            if (options.GetValueOrDefault("link_config_page_id") is long pageId)
                column.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement(pageId.ToString(CultureInfo.InvariantCulture));
            column.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(options.GetValueOrDefault("is_join_column"));
        }
        return column;
    }
}
