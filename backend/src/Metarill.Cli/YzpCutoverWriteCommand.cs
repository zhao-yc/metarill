using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Metadata;
using Metarill.Data;
using Metarill.Data.Schema;
using MySqlConnector;
using static Metarill.Cli.YzpCutoverFileObjects;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

/// <summary>接管数据先在准确库预览，执行时锁定并复核同一份计划，最后在一个事务提交。</summary>
internal static class YzpCutoverWriteCommand
{
    internal sealed record FoundGrant(Grant Grant, string LegacyMenu, string Project, bool Deleted);
    internal sealed record ProjectTemplate(string Value, string? LegacyVersionName);
    internal sealed record RealmRow(string Table, string Id, string AdminTypeId, string? ProjectId);
    internal sealed record State(IReadOnlyDictionary<(string Table, long Id), Dictionary<string, object?>> Rows,
        IReadOnlyList<FoundGrant> Grants, ProjectTemplate? Template = null, YzpCutoverLegacyMetadata.Snapshot? LegacyMetadata = null,
        IReadOnlyList<RealmRow>? RealmRows = null, IReadOnlyList<YzpCutoverFileRelations.FileRow>? FileRows = null,
        ReadyInventory? AttachmentInventory = null, IReadOnlyList<string>? UnavailableRuntimeTables = null);
    internal sealed record Assignment(Row Row, Dictionary<string, object?> From);
    internal sealed record Pending(IReadOnlyList<Row> Menus, IReadOnlyList<Assignment> Owners, IReadOnlyList<Grant> Grants,
        Assignment? ProjectVersion, IReadOnlyList<Row> WorkbenchSeeds, IReadOnlyList<YzpCutoverLegacyMetadata.Backfill> MetadataBackfills,
        IReadOnlyList<YzpCutoverLegacyMetadata.Backfill> CopyPickerRebindings,
        IReadOnlyList<Row> CustomPickerSeeds, IReadOnlyList<YzpCutoverLegacyMetadata.Backfill> CustomPickerRebindings,
        IReadOnlyList<RealmRow> RealmProjectBackfills, IReadOnlyList<YzpCutoverLegacyMetadata.Backfill> FileRelationBackfills,
        IReadOnlyList<YzpCutoverLegacyMetadata.Backfill> TemplatePickerRebindings)
    {
        public bool Empty => Menus.Count == 0 && Owners.Count == 0 && Grants.Count == 0 &&
            ProjectVersion is null && WorkbenchSeeds.Count == 0 && MetadataBackfills.Count == 0 && CopyPickerRebindings.Count == 0 &&
            CustomPickerSeeds.Count == 0 && CustomPickerRebindings.Count == 0 && RealmProjectBackfills.Count == 0 &&
            FileRelationBackfills.Count == 0 && TemplatePickerRebindings.Count == 0;
    }
    internal sealed record Review(PhysicalDatabaseIdentity Target, string Project, string PlanSha256,
        string PublishedSha256, bool SwitchTemplateVersion, bool BackfillLegacyMetadata, Pending Changes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReadyInventory? AttachmentInventory);

    internal interface ITargetTransaction
    {
        Task<State> ReadAsync(CancellationToken token);
        Task WriteAsync(Pending changes, CancellationToken token);
        Task CommitAsync(CancellationToken token);
    }

    /// <summary>离线核对同一组接管材料，目录存在未对齐项目时输出明细及非零退出码。</summary>
    internal static int CheckPublication(string[] args, TextWriter output)
    {
        if (args is not [_, _, "--snapshot", var source, "--plan", var conversion, "--published", var published])
            throw new ArgumentException("用法：metarill cutover publication-check --snapshot 原快照.json --plan 转换计划.json --published 发布元数据.json");
        var review = YzpCutoverWritePlan.CheckPublication(File.ReadAllBytes(source), File.ReadAllBytes(conversion), File.ReadAllBytes(published));
        output.WriteLine(JsonSerializer.Serialize(review, YzpCutoverDataCommand.Json));
        return review.PublicationAligned ? 0 : 3;
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output)
    {
        var apply = args.ElementAtOrDefault(1) == "data-apply";
        var flags = args.Skip(12).TakeWhile(arg => arg is "--switch-template-version" or "--backfill-legacy-metadata").ToArray();
        if (flags.Length != 0) args = [.. args[..12], .. args[(12 + flags.Length)..]];
        var keys = new[] { "--settings", "--server-uuid", "--snapshot", "--plan", "--published" };
        if (apply) keys = [.. keys, "--confirm-sha"];
        if (flags.Distinct(StringComparer.Ordinal).Count() != flags.Length ||
            args.Length != 2 + keys.Length * 2 || keys.Where((key, index) => args[2 + index * 2] != key).Any() ||
            !Guid.TryParseExact(args[5], "D", out var uuid) || uuid == Guid.Empty ||
            apply && !IsDigest(args[13]))
            throw new ArgumentException("用法：metarill cutover data-preview 或 data-apply --settings 私有配置.json --server-uuid MySQL服务器UUID --snapshot 原快照.json --plan 转换计划.json --published 发布元数据.json [--backfill-legacy-metadata] [--switch-template-version]。data-apply 另需 --confirm-sha 审查摘要。");

        var plan = Read(File.ReadAllBytes(args[7]), File.ReadAllBytes(args[9]), File.ReadAllBytes(args[11]),
            flags.Contains("--switch-template-version"), flags.Contains("--backfill-legacy-metadata"));
        var options = YzpCutoverSchemaCommand.ReadDatabaseSettings(args[3]);
        var provider = new MySqlDatabaseProvider();
        // 模板切换两次流式读取附件，沿正文接管的命令时限，纯元数据操作仍用原时限。
        using var deadline = new CancellationTokenSource(plan.SwitchTemplateVersion
            ? YzpCutoverFileCommand.FileOperationTimeout : TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        try
        {
            await using var connection = (MySqlConnection)provider.CreateConnection(options);
            await connection.OpenAsync(token);
            // 写入事务中的旧范围 SELECT 也持锁，防止原配置与授权在审核后、应用前改变。
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, isReadOnly: !apply, cancellationToken: token);
            var identity = await provider.ReadPhysicalDatabaseIdentityAsync(options, transaction, token);
            if (identity.ServerId != uuid.ToString("D"))
                throw new InvalidOperationException("MySQL 服务器身份与调用方审查范围不符。");
            using var session = new DatabaseSession(options, null, provider);
            var target = new YzpCutoverMySqlTarget(plan, connection, transaction, provider, new SchemaService(session), args[3], lockRows: apply);
            var review = apply
                ? await ApplyAsync(plan, identity, target, args[13], token)
                : await PreviewAsync(plan, identity, target, token);
            output.WriteLine(JsonSerializer.Serialize(new { reviewSha256 = ReviewDigest(review), applied = apply, review }, YzpCutoverDataCommand.Json));
            return 0;
        }
        catch (Exception error) when (error is DbException or OperationCanceledException)
        {
            throw new InvalidOperationException("接管数据操作未确认完成。请重新只读预览核对当前结果和库结构；若提交时断开连接，应以重新读取为准。");
        }
    }

    internal static async Task<Review> PreviewAsync(YzpCutoverWritePlan plan, PhysicalDatabaseIdentity identity,
        ITargetTransaction target, CancellationToken token)
    {
        var current = await target.ReadAsync(token);
        return new(identity, plan.Project, plan.PlanSha256, plan.PublishedSha256, plan.SwitchTemplateVersion,
            plan.LegacyColumnTypes is not null, Compare(plan, current), current.AttachmentInventory);
    }

    /// <summary>以事务内当前读重新计算审核摘要，写入后逐项回读通过才提交。</summary>
    internal static async Task<Review> ApplyAsync(YzpCutoverWritePlan plan, PhysicalDatabaseIdentity identity,
        ITargetTransaction target, string confirmed, CancellationToken token)
    {
        var review = await PreviewAsync(plan, identity, target, token);
        if (confirmed != ReviewDigest(review))
            throw new InvalidOperationException("目标或待写数据已变化，请重新预览并审查摘要。");
        if (!review.Changes.Empty)
        {
            await target.WriteAsync(review.Changes, token);
            var after = await target.ReadAsync(token);
            YzpCutoverLegacyMetadata.Verify(review.Changes.MetadataBackfills, after.LegacyMetadata);
            var currentRealms = (after.RealmRows ?? []).ToHashSet();
            if (review.Changes.RealmProjectBackfills.Any(row => !currentRealms.Contains(row)))
                throw new InvalidOperationException("提交前账号或角色所属项目回读不一致。");
            YzpCutoverFileRelations.Verify(review.Changes.FileRelationBackfills, after.FileRows ?? []);
            if (review.AttachmentInventory != after.AttachmentInventory)
                throw new InvalidOperationException("提交前已接管附件清单与审核值不一致。");
            if (!Compare(plan, after).Empty)
                throw new InvalidOperationException("提交前回读与审核数据不一致。");
        }
        await target.CommitAsync(token);
        return review;
    }

    internal static string ReviewDigest(Review review) =>
        Digest(JsonSerializer.SerializeToUtf8Bytes(review, YzpCutoverDataCommand.Json));

    /// <summary>已存在的匹配行幂等跳过。旧权限行由读取层隔离，异值、墓碑或重复授权均拒绝。</summary>
    internal static Pending Compare(YzpCutoverWritePlan plan, State current)
    {
        var menus = MissingInserts(plan.Menus, current, "菜单");
        var seeds = MissingInserts(plan.WorkbenchSeeds, current, "工作台种子");
        var oldPages = LegacyPages(plan.Source);
        var owners = new List<Assignment>();
        foreach (var row in plan.Owners)
        {
            if (!current.Rows.TryGetValue((row.Table, row.Id), out var actual) || actual["delete_no"] is not null)
                throw new InvalidOperationException($"配置 {row.Table}/{row.Id} 不存在或已删除。");
            var before = new Dictionary<string, object?>();
            foreach (var (field, expected) in row.Values)
            {
                var value = actual[field];
                if (Equals(value, expected)) continue;
                if (field == "yz_admin_type_id" && value is not null)
                    throw new InvalidOperationException($"配置 {row.Table}/{row.Id} 已归属其他后台。");
                if (field == "scope_kind" && value is not (null or ""))
                    throw new InvalidOperationException($"配置 {row.Table}/{row.Id} 的 scope_kind 与审核的发布范围冲突。");
                if (row.Table == "config_page" && LegacyPageActionFlags.FirstOrDefault(flag => flag.Column == field).SnapshotKey is { } key &&
                    !Equals(value, LegacyPageActionValue(oldPages[row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)], key)))
                    throw new InvalidOperationException($"配置页面 {row.Id} 的 {field} 已变化，请重新采集并转换。");
                before.Add(field, value);
            }
            if (before.Count != 0) owners.Add(new(row, before));
        }

        var desired = plan.Grants.ToDictionary(Key);
        var matched = new HashSet<(long, string, long)>();
        foreach (var found in current.Grants)
        {
            var key = Key(found.Grant);
            if (found.Deleted || found.LegacyMenu != "0" || found.Project != plan.Project ||
                !desired.TryGetValue(key, out var expected) || !SameDocument(found.Grant.Document, expected.Document) || !matched.Add(key))
                throw new InvalidOperationException($"角色 {found.Grant.Role} 存在不同、重复或已删除的目标授权，请人工核对。");
        }
        var templateChange = plan.SwitchTemplateVersion ? CompareTemplate(plan.Project, current.Template) : null;
        if (plan.SwitchTemplateVersion)
        {
            var unavailable = current.UnavailableRuntimeTables ??
                throw new InvalidOperationException("缺少 C# 运行时基础结构的核验结果，未切换模板版本。");
            if (unavailable.Count != 0)
                throw new InvalidOperationException($"C# 运行时基础表或必需字段缺失（{string.Join("、", unavailable)}），请先完成结构接管再切换模板版本。");
        }

        return new(menus, owners, plan.Grants.Where(grant => !matched.Contains(Key(grant))).ToArray(), templateChange, seeds,
            plan.LegacyColumnTypes is null ? [] : YzpCutoverLegacyMetadata.Compare(plan.Project, plan.LegacyColumnTypes, current.LegacyMetadata),
            ComparePicker(plan.CopyPickerBindings, current, "复制表菜单选择配置"),
            MissingInserts(plan.CustomPickerSeeds, current, "自定义页面所属后台种子"),
            ComparePicker(plan.CustomPickerBindings, current, "自定义页面菜单选择配置"),
            CompareRealmProjects(plan.Project, current.RealmRows ?? []),
            YzpCutoverFileRelations.Compare(current.FileRows ?? []),
            ComparePicker(plan.TemplatePickerBindings, current, "项目模板版本下拉配置"));
    }

    /// <summary>账号与角色只从当前活动后台补齐兼容项目列。已有值与后台不一致时保留原值并停止。</summary>
    private static IReadOnlyList<RealmRow> CompareRealmProjects(string project, IReadOnlyList<RealmRow> rows)
    {
        var pending = new List<RealmRow>();
        foreach (var row in rows)
        {
            if (row.ProjectId == project) continue;
            if (row.ProjectId is not null)
                throw new InvalidOperationException($"接管配置 {row.Table}/{row.Id} 的项目与所属后台不一致。");
            pending.Add(row with { ProjectId = project });
        }
        return pending;
    }

    /// <summary>严格匹配原绑定和发布绑定，只审查需要更新的列。保留其它配置和原记录标识。</summary>
    private static IReadOnlyList<YzpCutoverLegacyMetadata.Backfill> ComparePicker(IReadOnlyList<PickerBinding> bindings, State current, string label)
    {
        var changes = new List<YzpCutoverLegacyMetadata.Backfill>();
        foreach (var binding in bindings)
        {
            var row = binding.Target;
            var id = row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!current.Rows.TryGetValue((row.Table, row.Id), out var actual) || actual["delete_no"] is not null)
                throw new InvalidOperationException($"{label} {row.Table}/{id} 不存在或已删除。");
            var from = new Dictionary<string, object?>();
            var to = new Dictionary<string, object?>();
            foreach (var (field, expected) in row.Values)
            {
                var value = actual[field];
                if (Same(field, value, expected)) continue;
                // 已同步详情选择器的开发库可直接补列表配置，手写值仍需单独处理。
                var previousCustomDirectoryDetail = row.Table == "config_column" &&
                    id == YzpCutoverWritePlan.CustomDirectoryColumnId && field == "control_detail" &&
                    Same(field, value, YzpCutoverWritePlan.PreviousCustomDirectoryControl);
                if (!previousCustomDirectoryDetail &&
                    (!binding.Legacy.TryGetValue(field, out var legacy) || !Same(field, value, legacy)) &&
                    !(binding.OptionalLegacy?.Contains(field, StringComparer.Ordinal) == true && value is null or ""))
                    throw new InvalidOperationException($"{label} {row.Table}/{id} 的 {field} 与原配置不符。");
                from.Add(field, value);
                to.Add(field, expected);
            }
            if (to.Count != 0) changes.Add(new(row.Table, id, from, to, row.Values));
        }
        return changes;

        static bool Same(string field, object? actual, object? expected) => Equals(actual, expected) ||
            field is ("where_sql" or "control_detail" or "column_length") && expected is "" && actual is null ||
            field is ("link_config_table_id" or "link_config_page_id") && expected is null && actual is "" ||
            field == "control_detail" && actual is string text && expected is string json && SamePickerJson(text, json);
    }

    /// <summary>已存在的配置只核对。遇到异值或逻辑删除记录时保留原数据并停止。</summary>
    private static IReadOnlyList<Row> MissingInserts(IEnumerable<Row> expected, State current, string label)
    {
        var missing = new List<Row>();
        foreach (var row in expected)
        {
            if (!current.Rows.TryGetValue((row.Table, row.Id), out var actual))
                missing.Add(row);
            else if (actual["delete_no"] is not null || row.Values.Any(field => !Equals(actual[field.Key], field.Value)))
                throw new InvalidOperationException($"{label} {row.Table}/{row.Id} 已有不同记录或墓碑。");
        }
        return missing;
    }

    /// <summary>原项目必须明确绑定有效 Java V8。已是 C# 的项目为幂等结果，空值和其它版本保留待核对。</summary>
    private static Assignment? CompareTemplate(string project, ProjectTemplate? template)
    {
        if (template?.Value == TemplateVersionCatalog.CurrentId) return null;
        if (template is null || template.LegacyVersionName?.Trim() != "v8")
            throw new InvalidOperationException("原项目模板版本必须明确指向有效的 YZP v8 记录。");
        _ = Id(template.Value);
        var row = new Row("yz_project", Id(project), new() { ["yz_yzp_version_id"] = TemplateVersionCatalog.CurrentId });
        return new(row, new() { ["yz_yzp_version_id"] = template.Value });
    }

    private static bool SameDocument(string left, string right)
    {
        try
        {
            using var leftDocument = JsonDocument.Parse(left);
            using var rightDocument = JsonDocument.Parse(right);
            return JsonElement.DeepEquals(leftDocument.RootElement, rightDocument.RootElement);
        }
        catch (JsonException) { return false; }
    }

    private static bool IsDigest(string value) => value.Length == 64 &&
        value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
