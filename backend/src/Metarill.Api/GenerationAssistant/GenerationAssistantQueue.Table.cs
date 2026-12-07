using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Metarill.Core.Metadata;
using Metarill.Generation;

namespace Metarill.Api.GenerationAssistant;

public sealed record AssistantTablePageView(string? ConfigPageId, string? RequestId, string Status, bool Applied,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ConfigurationMessage = null);
public sealed record AssistantTableGenerationView(string RequestId, string BindingId, string ProjectId, string ConfigTableId,
    string Status, bool Applied, AssistantTablePageView[] Pages,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] AssistantTablePageView? Model = null);

public sealed partial class GenerationAssistantQueue
{
    private sealed record TableGeneration(string RequestId, AssistantOwner Owner, string BindingId, string ConfigTableId,
        bool Apply, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string[] PageIds, GenerationUpdateRequest? Snapshot,
        int IssuedCount, string IntegritySha256);

    /// <summary>同一点击只冻结一次页面清单。等真实助手领取时才准备首个子任务。</summary>
    public AssistantTableGenerationView EnqueueTable(AssistantOwner owner, string requestId, string bindingId,
        string tableId, MetadataCatalog catalog) => Locked(() =>
    {
        RequireOwner(owner, false); Uuid(requestId); TableObjectId(tableId);
        var binding = ReadBinding(bindingId);
        RequireScope(binding, owner);
        if (File.Exists(Safe(TablePath(requestId))))
        {
            var existing = ReadTable(requestId);
            RequireTableScope(existing, owner, bindingId, tableId);
            return TableView(existing);
        }
        if (catalog.YzProjectId != owner.ProjectId || !catalog.ConfigTables.Any(table => table.Id == tableId))
            throw new UnauthorizedAccessException("指定表不属于当前项目。");
        var pages = TablePages(catalog, tableId);
        if (pages.Length > options.MaxTasks || Directory.GetFiles(options.RootDirectory, "tablegen-*.json").Length >= options.MaxTasks)
            throw new InvalidOperationException("按表生成的页面或保留记录已达队列上限。");
        var snapshot = pages.Length == 0
            ? LocalGenerationUpdater.CreateRequest(catalog, SinglePageAction, configTableId: tableId)
            : LocalGenerationUpdater.CreateRequest(catalog, SinglePageAction, configPageId: pages[0]);
        if (!pages.SequenceEqual(TablePages(snapshot.Metadata, tableId)))
            throw new InvalidOperationException("发布元数据的表页清单发生变化。");
        var now = clock.GetUtcNow();
        var batch = new TableGeneration(requestId, owner, bindingId, tableId, binding.Mode == "apply" &&
            binding.AllowedActions.Contains(SinglePageAction, StringComparer.Ordinal), now,
            now.AddSeconds(options.RequestTtlSeconds), pages, snapshot, 0, "");
        SaveTable(batch);
        return TableView(batch);
    });

    /// <summary>原请求重放只读回已冻结的批次；换表或换绑定必须另发新请求。</summary>
    public AssistantTableGenerationView? FindTable(AssistantOwner owner, string requestId, string? bindingId = null, string? tableId = null)
        => Locked<AssistantTableGenerationView?>(() =>
    {
        RequireOwner(owner, false); Uuid(requestId);
        if (!File.Exists(Safe(TablePath(requestId)))) return null;
        var batch = ReadTable(requestId);
        RequireTableScope(batch, owner, bindingId, tableId);
        return TableView(batch);
    });

    /// <summary>由真实助手逐页领取。前一页无明确结果时，同批次的后续页面不进入应用队列。</summary>
    private AssistantTask? PrepareNextTablePage(AssistantOwner owner, string bindingId, bool supportsSinglePage, bool supportsTableModel)
    {
        var batches = Directory.GetFiles(options.RootDirectory, "tablegen-*.json")
            .Select(path => ReadTable(Path.GetFileName(path)[9..^5]))
            .Where(batch => batch.Owner.AccountId == owner.AccountId && batch.Owner.ProjectId == owner.ProjectId &&
                batch.BindingId == bindingId && batch.ExpiresAt > clock.GetUtcNow() &&
                (batch.Snapshot?.ConfigTableId is not null ? supportsTableModel : supportsSinglePage))
            .OrderBy(batch => batch.CreatedAt).ThenBy(batch => batch.RequestId, StringComparer.Ordinal);
        foreach (var batch in batches)
        {
            var current = TableView(batch);
            if (current.Status != "queued") continue;
            var next = current.Model?.Status == "not_started" ? 0 : Array.FindIndex(current.Pages, page => page.Status == "not_started");
            if (next < 0) continue;
            if (Directory.GetFiles(options.RootDirectory, "task-*.json").Length >= options.MaxTasks) return null;
            var pageId = current.Model is null ? batch.PageIds[next] : null;
            var id = TablePageRequestId(batch.RequestId, pageId ?? "model");
            var request = next == 0 ? batch.Snapshot! :
                LocalGenerationUpdater.CreateRequest(batch.Snapshot!.Metadata, SinglePageAction, configPageId: pageId);
            EnqueueCore(batch.Owner, id, bindingId, request, null, null, expiresAt: batch.ExpiresAt);
            // 任务先落盘。此时中断可由确定的子编号读回；已登记子任务丢失则保留现场。
            SaveTable(batch with { IssuedCount = next + 1 });
            return ReadTask(id);
        }
        return null;
    }

    /// <summary>查询原队列回执与尚未开始的页，不创建任务或改动任务状态。</summary>
    private AssistantTableGenerationView TableView(TableGeneration batch)
    {
        var now = clock.GetUtcNow();
        var pages = batch.PageIds.Select(ChildView).ToArray();
        var model = batch.Snapshot?.ConfigTableId is not null ? ChildView(null, 0) : null;
        var children = model is null ? pages : [model];
        bool Complete(AssistantTablePageView page) => batch.Apply ? page.Applied : page.Status is "preview_ready" or "dependencies_required";
        var pending = children.FirstOrDefault(page => !Complete(page));
        var status = (children.Length, pending?.Status) switch
        {
            (0, _) => "empty",
            (_, null) when batch.Apply => "applied",
            (_, null) => children.Any(page => page.Status == "dependencies_required") ? "dependencies_required" : "preview_ready",
            (_, "not_started") => now >= batch.ExpiresAt ? "expired" : "queued",
            (_, "failed" or "expired" or "rolled_back" or "manual_recovery" or "dependencies_required") => pending!.Status,
            _ => "in_progress"
        };
        return new(batch.RequestId, batch.BindingId, batch.Owner.ProjectId, batch.ConfigTableId, status, status == "applied", pages, model);

        AssistantTablePageView ChildView(string? pageId, int index)
        {
            var id = TablePageRequestId(batch.RequestId, pageId ?? "model");
            if (!File.Exists(Safe("task-" + id + ".json")))
                return index < batch.IssuedCount ? new AssistantTablePageView(pageId, id, "manual_recovery", false)
                    : new AssistantTablePageView(pageId, null, "not_started", false);
            var task = ReadTask(id);
            RequireScope(task, batch.Owner);
            if (task.BindingId != batch.BindingId || task.Snapshot.Action != SinglePageAction || task.Snapshot.ConfigPageId != pageId ||
                task.Snapshot.ConfigTableId != (pageId is null ? batch.ConfigTableId : null) ||
                task.Snapshot.MetadataSha256 != batch.Snapshot?.MetadataSha256 || task.RuntimeOrigin is not null)
                throw new InvalidOperationException("按表生成子任务与已冻结页面不符。");
            var view = View(task);
            var status = view.Status;
            if (status is "queued" or "leased" && (now >= task.ExpiresAt || task.LeaseExpiresAt is { } lease && now >= lease))
                status = "expired";
            if (status == "preview_ready" && batch.Apply && now >= batch.ExpiresAt) status = "expired";
            if (status == "awaiting_application" && now >= batch.ExpiresAt) status = "manual_recovery";
            return new AssistantTablePageView(pageId, id, status, view.Applied, view.ConfigurationMessage);
        }
    }

    private static string[] TablePages(MetadataCatalog catalog, string tableId) => catalog.ConfigPages
        .Where(page => page.ConfigTableId == tableId).Select(page => page.Id).Order(StringComparer.Ordinal).ToArray();

    private static void RequireTableScope(TableGeneration batch, AssistantOwner owner, string? bindingId, string? tableId)
    {
        if (batch.Owner != owner) throw new UnauthorizedAccessException("按表生成不属于当前账号或项目。");
        if (bindingId is not null && batch.BindingId != bindingId || tableId is not null && batch.ConfigTableId != tableId)
            throw new InvalidOperationException("原请求编号不能更换生成表或助手绑定。");
    }

    private TableGeneration ReadTable(string id)
    {
        Uuid(id);
        var batch = Read<TableGeneration>(TablePath(id));
        RequireOwner(batch.Owner, false); Uuid(batch.BindingId); TableObjectId(batch.ConfigTableId);
        if (batch.RequestId != id || batch.ExpiresAt <= batch.CreatedAt || batch.PageIds is null ||
            batch.IssuedCount < 0 || batch.IssuedCount > (batch.Snapshot?.ConfigTableId is not null ? 1 : batch.PageIds.Length) ||
            batch.IntegritySha256 != Hash(batch with { IntegritySha256 = "" }))
            throw new InvalidOperationException("按表生成持久记录无效。");
        if (batch.Snapshot is { } snapshot)
        {
            LocalGenerationUpdater.ValidateRequest(snapshot);
            if (snapshot.ProjectId != batch.Owner.ProjectId || snapshot.Action != SinglePageAction ||
                snapshot.ConfigPageId != batch.PageIds.FirstOrDefault() ||
                snapshot.ConfigTableId != (batch.PageIds.Length == 0 ? batch.ConfigTableId : null) ||
                !batch.PageIds.SequenceEqual(TablePages(snapshot.Metadata, batch.ConfigTableId)))
                throw new InvalidOperationException("按表生成范围与冻结快照不符。");
        }
        else if (batch.PageIds.Length != 0) throw new InvalidOperationException("按表生成缺少页面快照。");
        return batch;
    }

    private static void TableObjectId(string id)
    {
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0 ||
            id != value.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("生成表配置标识无效。");
    }

    private void SaveTable(TableGeneration batch) =>
        Save(TablePath(batch.RequestId), batch with { IntegritySha256 = Hash(batch with { IntegritySha256 = "" }) });

    private static string TablePath(string requestId) => "tablegen-" + requestId + ".json";

    /// <summary>不同入口使用不同摘要域，同一批次页面在进程中断后仍只指向同一任务。</summary>
    private static string TablePageRequestId(string requestId, string pageId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("metarill-tablegen-v1\n" + requestId + "\n" + pageId));
        bytes[7] = (byte)((bytes[7] & 15) | 80);
        bytes[8] = (byte)((bytes[8] & 63) | 128);
        return new Guid(bytes.AsSpan(0, 16)).ToString("D");
    }
}
