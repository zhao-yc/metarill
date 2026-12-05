using System.Globalization;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed partial class MetadataWorkbenchBusiness
{
    /// <summary>预检原 MCP 字段数组。逐个表核实归属，仅返回输入诊断。</summary>
    public Task<BatchColumnPreview> PreviewMcpColumnsAsync(string tableId, string columnsJson, CancellationToken token) =>
        InMetadataTransactionAsync(async () => (await PrepareMcpColumnsAsync(tableId, columnsJson, token)).Preview, token);

    /// <summary>所有表预检通过后才开始写入。字段、页面联动及回读共用一笔事务，结果按原输入顺序返回。</summary>
    public Task<IReadOnlyList<Dictionary<string, object?>>> SaveMcpColumnsAsync(string tableId, string columnsJson,
        CancellationToken token) => InMetadataTransactionAsync<IReadOnlyList<Dictionary<string, object?>>>(async () =>
    {
        var (preview, scopes) = await PrepareMcpColumnsAsync(tableId, columnsJson, token);
        if (!preview.Valid) throw new BatchColumnValidationException(preview);
        var actor = authorization.RequireAdministrator();
        var projectId = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
        var columnIds = await InsertBatchColumnsAsync(preview.Rows.Select(row => (scopes[row.ConfigTableId], row, 0)), actor, token);
        var saved = new List<Dictionary<string, object?>>();
        for (var index = 0; index < columnIds.Count; index++)
        {
            var scope = scopes[preview.Rows[index].ConfigTableId];
            saved.Add(await ConfigurationMetadataReader.ReadCreatedColumnAsync(store, columnIds[index], projectId, scope.Project, scope.Table, token));
        }
        return saved;
    }, token);

    /// <summary>锁定当前项目及其表，再按表执行既有字段校验，其他项目的表无法加入本批事务。</summary>
    private async Task<(BatchColumnPreview Preview, Dictionary<string, TableScope> Scopes)> PrepareMcpColumnsAsync(
        string tableId, string columnsJson, CancellationToken token)
    {
        var rows = BatchColumnParser.ParseMcp(MetadataWorkbenchRules.ParseId(tableId), columnsJson);
        var project = await LockProjectAsync(token);
        var projectId = SqlRowStore.Id(project);
        var tables = await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?> { ["yz_project_id"] = projectId }, token);
        var ownedTables = tables.ToDictionary(table => SqlRowStore.Text(table, "id"));
        var scopes = new Dictionary<string, TableScope>();
        var pageTables = new Dictionary<long, long?>();
        foreach (var group in rows.Where(row => row.ConfigTableId.Length > 0).GroupBy(row => row.ConfigTableId)
            .OrderBy(group => long.Parse(group.Key, CultureInfo.InvariantCulture)))
        {
            if (!ownedTables.TryGetValue(group.Key, out var table)) throw new UnauthorizedAccessException("表配置不可用。");
            var id = SqlRowStore.Id(table);
            var columns = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?> { ["config_table_id"] = id }, token);
            if (columns.Any(column => SqlRowStore.Id(column, "yz_project_id") != projectId))
                throw new InvalidOperationException("表字段的项目引用不一致。");
            var scope = new TableScope(project, table, columns);
            var inputs = group.Where(row => row.McpOptions is not null).ToArray();
            var declaredTargets = inputs.ToDictionary(row => row, row => row.LinkTableId);
            BatchColumnParser.ValidateMcpRows(inputs, HasPhysicalSchema(scope), ConfigurationPageDefaults.IsFunctionTable(scope.Table),
                checkInt32ParentsInScope: true);
            await PrepareColumnsAsync(scope, inputs, appendSortNumbers: false, token, tables);
            foreach (var row in inputs.Where(row => row.Errors.Count == 0))
                await ValidateMcpColumnTargetAsync(row, declaredTargets[row], ownedTables, pageTables, projectId, token);
            scopes.Add(group.Key, scope);
        }
        var owners = scopes.ToDictionary(pair => pair.Key, pair => MetadataRepository.DecodeRow<TableMetadata>(pair.Value.Table),
            StringComparer.Ordinal);
        await ValidateInt32ParentFieldsAsync(rows.Where(row => row.ConfigTableId.Length > 0)
            .Select(row => (row, owners[row.ConfigTableId])), projectId, token);
        return (BatchColumnParser.Preview(rows), scopes);
    }

    /// <summary>检查独立传入的表／页面 ID，禁止控件的推断目标悄悄替换显式关联。</summary>
    private async Task ValidateMcpColumnTargetAsync(BatchColumnPreviewRow row, long? declaredTable,
        IReadOnlyDictionary<string, Dictionary<string, object?>> tables, Dictionary<long, long?> pageTables, long project,
        CancellationToken token)
    {
        if (declaredTable is long target &&
            (!tables.ContainsKey(target.ToString(CultureInfo.InvariantCulture)) || row.LinkTableId != target ||
             row.JoinTable.Length > 0 && SqlRowStore.Text(tables[target.ToString(CultureInfo.InvariantCulture)], "table_name") != row.JoinTable))
        {
            BatchColumnParser.Error(row, "linkConfigTableId", "INVALID_RELATION", "关联表必须属于当前项目并与控件目标一致");
        }
        if (row.McpOptions?.GetValueOrDefault("link_config_page_id") is not long pageId) return;
        if (!pageTables.TryGetValue(pageId, out var pageTable))
        {
            var pages = await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
                { ["id"] = pageId, ["yz_project_id"] = project }, token);
            var page = pages.SingleOrDefault();
            pageTable = page is null ? null : SqlRowStore.Id(page, "config_table_id");
            pageTables.Add(pageId, pageTable);
        }
        if (pageTable is null || !tables.ContainsKey(pageTable.Value.ToString(CultureInfo.InvariantCulture)) ||
            row.LinkTableId is long related && pageTable != related)
        {
            BatchColumnParser.Error(row, "linkConfigPageId", "INVALID_RELATION", "关联页面必须属于当前项目和已声明的目标表");
        }
    }
}
