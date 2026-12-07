using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

/// <summary>原 MCP 字段写入口共用平台字段页的事务守卫、对象规则及删除联动。</summary>
public sealed class McpColumnMutationBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization,
    IEnumerable<IRecordMutationGuard> guards, IEnumerable<IRecordMutationObserver> observers)
{
    private const string Page = "6217715532627968";
    private const string Table = "config_column";
    private static readonly string[] ScopeKeys = ["config_table_id", "yz_project_id", "column_name", "column_type", "column_length",
        "control_kind", "is_virtual_column", "is_join_column", "logical_type", "precision", "scale", "is_db_not_null",
        "control_detail", "column_full_name", "join_table", "link_config_table_id", "link_config_page_id"];

    /// <summary>以当前读合并局部配置。空补丁只检查真实权限和记录归属，保留原审计值。</summary>
    public Task<long> UpdateAsync(string columnId, JsonElement values, IReadOnlyList<string>? clearFields, CancellationToken token)
    {
        var patch = BatchColumnParser.ParseMcpPatch(values, clearFields);
        return MutateAsync(columnId, RecordMutationOperation.Update, patch, token);
    }

    /// <summary>字段和页面字段仅软删除，全部检查和联动使用配置库当前事务。</summary>
    public Task<long> DeleteAsync(string columnId, CancellationToken token) =>
        MutateAsync(columnId, RecordMutationOperation.Delete, new Dictionary<string, object?>(), token);

    private Task<long> MutateAsync(string columnId, RecordMutationOperation operation, Dictionary<string, object?> patch,
        CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseId(columnId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            var transaction = store.Session.CurrentTransaction!;
            var preparation = new RecordMutationPreparation(Page, Table, operation, actor, transaction) { TargetId = id };
            foreach (var guard in guards) await guard.BeforeMutationAsync(preparation, token);

            var original = await ReadOwnedAsync(Table, id, project, token) ??
                throw new UnauthorizedAccessException("字段配置不存在或不属于当前项目。");
            var table = SqlRowStore.Id(original, "config_table_id");
            var owner = await ReadOwnedAsync("config_table", table, project, token)
                ?? throw new UnauthorizedAccessException("字段所属表不存在或不属于当前项目。");

            var deleting = operation == RecordMutationOperation.Delete;
            if (!deleting && patch.Count == 0) return id;
            var merged = new Dictionary<string, object?>(original, StringComparer.Ordinal);
            if (!deleting)
            {
                foreach (var (key, value) in patch) merged[key] = value;
                var column = MetadataRepository.DecodeRow<ColumnMetadata>(merged);
                var cascadeParent = await ConfigurationCascadeRules.CanKeepInt32ParentAsync(store, project, column, token);
                var projectionType = await ConfigurationJoinRules.ReadCrossScalarIdentifierTypeAsync(store, project, column, token);
                NormalizePatch(original, merged, patch, ConfigurationPageDefaults.IsFunctionTable(owner), cascadeParent, projectionType);
                await ValidateLinksAsync(project, merged, patch, token);
            }
            var submitted = patch.Keys.ToHashSet(StringComparer.Ordinal);
            var validation = new RecordMutationValidation(Page, Table, operation, id, actor, Scope(original), Scope(merged),
                submitted, transaction);
            foreach (var guard in guards) await guard.BeforeWriteAsync(validation, token);

            var now = BusinessCalendar.Now;
            if (deleting) patch["delete_no"] = now;
            else
            {
                patch["update_time"] = now;
                patch["update_manager_id"] = actor.AccountId;
                patch["update_manager_real_name"] = actor.AccountRealName;
            }
            RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), operation);
            var context = new RecordMutationContext(Page, Table, id, actor.ProjectId, patch, deleting, transaction)
                { AuthorizationOperation = operation };
            foreach (var observer in observers) await observer.BeforeCommitAsync(context, token);
            return id;
        }, token);
    }

    /// <summary>先归一物理类型和小数定义，再将可用于生成的同事务快照交给原守卫。</summary>
    private static void NormalizePatch(IReadOnlyDictionary<string, object?> original, Dictionary<string, object?> merged,
        Dictionary<string, object?> patch, bool functionForm, bool cascadeParent, string? projectionType)
    {
        if (string.IsNullOrWhiteSpace(SqlRowStore.Text(merged, "name")))
            throw BusinessRuleException.RequiredField("字段名称");
        var name = SqlRowStore.Text(merged, "column_name");
        MetadataValidation.RequireIdentifier(name);
        var physical = SqlRowStore.Text(merged, "column_type");
        var logical = SqlRowStore.Text(original, "logical_type");
        var physicalSubmitted = patch.ContainsKey("column_type");
        var lengthSubmitted = patch.ContainsKey("column_length");
        // 工具显式选择 DOUBLE 时，与新增入口一致保存双精度，避免旧物理别名推导成定点小数。
        var explicitDouble = physicalSubmitted && physical.Equals("double", StringComparison.OrdinalIgnoreCase);
        var newLogical = MetadataColumnTypePolicy.Resolve(name, explicitDouble ? "double" : logical, physical,
            creating: false, logicalSubmitted: explicitDouble,
            physicalSubmitted, allowTextCascadeLeaf: SqlRowStore.Text(merged, "control_kind") == "CascadeTree",
            allowInt32FormParameter: functionForm, allowInt32CascadeParent: cascadeParent, crossScalarIdentifierType: projectionType);
        MetadataColumnTypePolicy.RequirePointDefault(newLogical, SqlRowStore.Text(merged, "default_value"));
        if (DecimalColumnShape.FromSubmission(physical, SqlRowStore.Text(merged, "column_length"), null, null,
            creating: false, lengthSubmitted: lengthSubmitted || physicalSubmitted, precisionSubmitted: false, scaleSubmitted: false) is { } shape)
        {
            Set("column_length", shape.ColumnLength);
            Set("precision", shape.Precision);
            Set("scale", shape.Scale);
        }
        if (explicitDouble || newLogical != logical) Set("logical_type", newLogical);

        void Set(string key, object? value) => merged[key] = patch[key] = value;
    }

    /// <summary>只在明确改动关联时重检候选表和页，避免借补丁跨项目关联。</summary>
    private async Task ValidateLinksAsync(long project, IReadOnlyDictionary<string, object?> merged,
        IReadOnlyDictionary<string, object?> patch, CancellationToken token)
    {
        if (!patch.ContainsKey("link_config_table_id") && !patch.ContainsKey("link_config_page_id")) return;
        var target = SqlRowStore.Id(merged, "link_config_table_id");
        if (target > 0 && await ReadOwnedAsync("config_table", target, project, token) is null)
            throw new BusinessRuleException("关联表必须属于当前项目。");
        var pageId = SqlRowStore.Id(merged, "link_config_page_id");
        if (pageId <= 0) return;
        var page = await ReadOwnedAsync("config_page", pageId, project, token);
        if (page is null || target > 0 && SqlRowStore.Id(page, "config_table_id") != target ||
            await ReadOwnedAsync("config_table", SqlRowStore.Id(page, "config_table_id"), project, token) is null)
            throw new BusinessRuleException("关联页面必须属于当前项目和已声明的目标表。");
    }

    /// <summary>当前读固定元数据表，传入的 ID 只用于参数化过滤。</summary>
    private async Task<Dictionary<string, object?>?> ReadOwnedAsync(string table, long id, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault();

    private static IReadOnlyDictionary<string, object?> Scope(IReadOnlyDictionary<string, object?> row) =>
        ScopeKeys.ToDictionary(key => key, key => row.GetValueOrDefault(key), StringComparer.Ordinal);
}
