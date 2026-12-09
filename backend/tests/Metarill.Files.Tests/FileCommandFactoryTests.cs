using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Api.Controllers;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Runtime;
using Metarill.Runtime.Files;
using Metarill.Runtime.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using Xunit;

namespace Metarill.Files.Tests;

/// <summary>实际调用文件浏览Service，以明确替身验证适配器路由、原事务和连接所有权；不冒充实库权限验收。</summary>
public sealed class FileCommandFactoryTests
{
    /// <summary>从原键查询到的同键行均须为本项目公开已完成文件，选中后走实际存储流。</summary>
    [Theory]
    [InlineData("public", true)]
    [InlineData("same-locator", true)]
    [InlineData("protected", false)]
    [InlineData("deleted", false)]
    [InlineData("old-ready", false)]
    [InlineData("different-locator", false)]
    [InlineData("different-project", false)]
    public async Task Legacy_public_object_lookup_preserves_same_key_denials(string scenario, bool allowed)
    {
        const string key = "19/2026/11/05/old.png";
        const string storageKey = "0123456789abcdef0123456789abcdef.blob";
        byte[] bytes = [1, 3, 5, 7];
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var locator = JsonSerializer.Serialize(new { providerCode = "local", accessMode = "PUBLIC", objectKey = key, attributes = new { } });
        var provider = new Provider
        {
            Read = command =>
            {
                Assert.EndsWith("WHERE object_key=@legacy_object_key ORDER BY id", command.CommandText, StringComparison.Ordinal);
                Assert.Equal(key, command.Parameters["legacy_object_key"].Value);
                var data = new DataTable();
                string[] columns = ["id", "yz_project_id", "delete_no", "status", "access_mode", "object_key", "provider_code",
                    "storage_locator_json", "name", "content_type", "size", "storage_key", "sha256"];
                foreach (var column in columns) data.Columns.Add(column, typeof(object));
                object[] first = [21L, 19L, DBNull.Value, "ready", "PUBLIC", key, "local", locator, "原.png", "image/png",
                    (long)bytes.Length, storageKey, digest];
                data.Rows.Add(first);
                if (scenario != "public")
                {
                    var second = first.ToArray();
                    second[0] = 22L;
                    if (scenario == "protected") second[4] = "PROTECTED";
                    if (scenario == "deleted") second[2] = new DateTime(2026, 11, 5);
                    if (scenario == "old-ready") second[3] = "READY";
                    if (scenario == "different-locator")
                        second[7] = locator.Replace("\"attributes\":{}", "\"attributes\":{\"bucket\":\"other\"}", StringComparison.Ordinal);
                    if (scenario == "different-project") second[1] = 20L;
                    data.Rows.Add(second);
                }
                return data.CreateDataReader();
            }
        };
        var catalog = new MetadataCatalog { YzProjectId = "19" };
        using var session = new DatabaseSession(
            new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" },
            null, provider);
        var root = Path.Combine(Path.GetTempPath(), "metarill-legacy-public-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, storageKey);
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllBytes(path, bytes);
            var files = new FileLibraryService(new SqlRowStore(session, catalog), new FileMetadataContext([catalog]),
                new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions { RootDirectory = root });
            if (allowed)
            {
                var content = await files.OpenLegacyPublicContentAsync(key, "19", default);
                await using var stream = content.Stream;
                using var output = new MemoryStream();
                await stream.CopyToAsync(output);
                Assert.Equal(bytes, output.ToArray());
                Assert.Equal(digest, content.Sha256);
            }
            else await Assert.ThrowsAsync<UnauthorizedAccessException>(() => files.OpenLegacyPublicContentAsync(key, "19", default));
            Assert.Equal(1, provider.Last!.Command!.Executions);
        }
        finally
        {
            File.Delete(path);
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }

    /// <summary>原文件库的名称和目录拒绝必须回滚并保留可返回页面的业务提示。</summary>
    [Theory]
    [InlineData("create-missing", "文件夹名称不能为空")]
    [InlineData("create-blank", "文件夹名称不能为空")]
    [InlineData("rename-long-folder", "文件夹名称不能超过100个字符")]
    [InlineData("rename-missing-file", "文件名称不能为空")]
    [InlineData("rename-blank-file", "文件名称不能为空")]
    [InlineData("rename-long-file", "文件名称不能超过255个字符")]
    [InlineData("duplicate", "同级目录已存在相同名称")]
    [InlineData("delete-child", "文件夹下存在子文件夹，不能删除")]
    [InlineData("delete-file", "文件夹下存在文件，不能删除")]
    [InlineData("move-self", "不能移动到自身下")]
    [InlineData("move-child", "不能移动到自己的子文件夹下")]
    [InlineData("move-cycle", "目标文件夹层级异常")]
    public async Task Original_file_management_failures_are_displayable_and_roll_back(string scenario, string message)
    {
        const long folderId = 41;
        const long childId = 42;
        const long fileId = 43;
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var infrastructurePath = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(infrastructurePath), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var provider = new Provider { Read = Read };
        using var session = new DatabaseSession(
            new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" },
            null, provider);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            new FileMetadataContext([catalog]), new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions());

        Func<Task> action = scenario switch
        {
            "create-missing" => () => files.CreateFolderAsync(null),
            "create-blank" => () => files.CreateFolderAsync(" "),
            "rename-long-folder" => () => files.RenameFolderWithResultAsync(folderId, new string('长', 101)),
            "rename-missing-file" => () => files.RenameWithResultAsync(fileId, null),
            "rename-blank-file" => () => files.RenameWithResultAsync(fileId, " "),
            "rename-long-file" => () => files.RenameWithResultAsync(fileId, new string('长', 256)),
            "duplicate" => () => files.CreateFolderAsync(" 同名 "),
            "delete-child" or "delete-file" => () => files.DeleteFolderAsync(folderId),
            "move-self" => () => files.MoveFolderWithResultAsync(folderId, folderId),
            _ => () => files.MoveFolderWithResultAsync(folderId, childId)
        };

        var failure = await Assert.ThrowsAsync<BusinessRuleException>(action);
        Assert.Equal(message, failure.Message);
        Assert.Equal(0, provider.Last!.Commits);
        Assert.Equal(1, provider.Last.Rollbacks);

        DbDataReader Read(DbCommand command)
        {
            // 分别模拟已在原范围内读到的父目录、同级和文件，无需自造另一套事务逻辑。
            var rows = new DataTable();
            rows.Columns.Add("id", typeof(long));
            rows.Columns.Add("yz_project_id", typeof(long));
            rows.Columns.Add("name", typeof(string));
            rows.Columns.Add("parent_folder_id", typeof(long));
            rows.Columns.Add("status", typeof(string));
            if (command.CommandText.Contains("WHERE `id`=@p0", StringComparison.Ordinal)
                || command.CommandText.Contains("AND `id`=@p0", StringComparison.Ordinal))
            {
                var id = Convert.ToInt64(command.Parameters["p0"].Value);
                long? parentId = id == childId ? scenario == "move-cycle" ? childId : folderId : null;
                rows.Rows.Add(id, 1L, "目录", parentId is { } parent ? parent : DBNull.Value, DBNull.Value);
            }
            else if (scenario == "duplicate" && command.CommandText.Contains("`name`=@p1", StringComparison.Ordinal))
                rows.Rows.Add(folderId, 1L, "同名", DBNull.Value, DBNull.Value);
            else if (scenario == "delete-child" && command.CommandText.Contains("`parent_folder_id`=@p0", StringComparison.Ordinal))
                rows.Rows.Add(childId, 1L, "子文件夹", folderId, DBNull.Value);
            else if (scenario == "delete-file" && command.CommandText.Contains("FROM `yz_file_library`", StringComparison.Ordinal))
                rows.Rows.Add(fileId, 1L, "业务文件", DBNull.Value, "ready");
            return rows.CreateDataReader();
        }
    }

    /// <summary>目录新建和两种重命名以原规则保留有意义的空格，实际写入与预期名称一致。</summary>
    [Theory]
    [InlineData("create-folder", "\u00a0", "\u00a0")]
    [InlineData("create-folder", "\u001c甲\u001f", "甲")]
    [InlineData("rename-folder", " \u3000归档\u3000 ", "\u3000归档\u3000")]
    [InlineData("rename-file", " \u202f报告.txt\u00a0 ", "\u202f报告.txt\u00a0")]
    public async Task Original_file_display_names_keep_java_trim_contract(string operation, string name, string expected)
    {
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var provider = new Provider { Read = Read };
        var writes = 0;
        provider.Write = command =>
        {
            Assert.NotNull(command.Transaction);
            Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, expected));
            writes++;
            return 1;
        };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" }, null, provider);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            new FileMetadataContext([catalog]), new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions());

        if (operation == "create-folder") Assert.Equal(expected, (await files.CreateFolderAsync(name)).Name);
        else if (operation == "rename-folder") await files.RenameFolderAsync(41, name);
        else await files.RenameAsync(41, name);

        Assert.Equal(1, writes);
        Assert.Equal(1, provider.Last!.Commits);
        Assert.Equal(0, provider.Last.Rollbacks);

        DbDataReader Read(DbCommand command)
        {
            var rows = new DataTable();
            rows.Columns.Add("id", typeof(long));
            rows.Columns.Add("yz_project_id", typeof(long));
            rows.Columns.Add("name", typeof(string));
            rows.Columns.Add("parent_folder_id", typeof(long));
            rows.Columns.Add("access_mode", typeof(string));
            rows.Columns.Add("status", typeof(string));
            if (command.CommandText.Contains("WHERE `id`=@p0", StringComparison.Ordinal)
                || command.CommandText.Contains("AND `id`=@p0", StringComparison.Ordinal))
                rows.Rows.Add(41L, 1L, "旧名称", DBNull.Value, "PUBLIC", "ready");
            return rows.CreateDataReader();
        }
    }

    /// <summary>原文件和目录动作只确认已写入的变化，原值重试仍按幂等成功返回。</summary>
    [Theory]
    [InlineData("rename-file", false)]
    [InlineData("move-file", false)]
    [InlineData("rename-folder", false)]
    [InlineData("move-folder", false)]
    [InlineData("delete-folder", false)]
    [InlineData("rename-file", true)]
    [InlineData("move-file", true)]
    [InlineData("rename-folder", true)]
    [InlineData("move-folder", true)]
    public async Task Original_file_management_confirms_changed_metadata_before_reporting_success(string operation, bool unchanged)
    {
        const long fileId = 43;
        const long folderId = 41;
        const long destinationId = 42;
        const string original = "原名";
        var requestedName = unchanged ? original : "新名";
        long? requestedParent = unchanged ? null : destinationId;
        var fileName = original;
        var folderName = original;
        long? fileParent = null;
        long? folderParent = null;
        var folderDeleted = false;
        var reject = true;
        var throwDriverError = false;
        var provider = new Provider { Read = Read, Write = Write };
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source), JsonDefaults.Options)!;
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var authorization = new Authorization();
        var metadata = new FileMetadataContext([catalog]);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            metadata, new SnowflakeIdGenerator(29), authorization, new FileLibraryOptions());
        var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, metadata, authorization));

        if (!unchanged)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(Apply);
            Assert.Equal("文件操作失败，请稍后重试", error.Message);
            Assert.Equal(0, provider.Last!.Commits);
            Assert.Equal(1, provider.Last.Rollbacks);
            Assert.Equal((original, original, null, null, false), (fileName, folderName, fileParent, folderParent, folderDeleted));
            throwDriverError = true;
            var receipt = await Apply();
            Assert.Equal(500, receipt.GetProperty("code").GetInt32());
            Assert.Equal("文件操作失败，请稍后重试", receipt.GetProperty("msg").GetString());
            Assert.Equal(0, provider.Last!.Commits);
            Assert.Equal(1, provider.Last.Rollbacks);
            Assert.Equal((original, original, null, null, false), (fileName, folderName, fileParent, folderParent, folderDeleted));
            reject = false;
        }

        var response = await Apply();
        Assert.Equal(200, response.GetProperty("code").GetInt32());
        Assert.Equal(1, provider.Last!.Commits);
        Assert.Equal(0, provider.Last.Rollbacks);
        var data = response.GetProperty("data");
        switch (operation)
        {
            case "rename-file": Assert.Equal(requestedName, data.GetProperty("originalName").GetString()); break;
            case "rename-folder": Assert.Equal(requestedName, data.GetProperty("name").GetString()); break;
            case "move-file": Assert.Equal(requestedParent, fileParent); Assert.Equal("移动成功", data.GetString()); break;
            case "move-folder": Assert.Equal(requestedParent, folderParent); break;
            case "delete-folder": Assert.True(folderDeleted); Assert.Equal("删除成功", data.GetString()); break;
        }

        Task<JsonElement> Apply() => operation switch
        {
            "rename-file" => Reply(controller.Rename(fileId, new(requestedName), default)),
            "move-file" => Reply(controller.Move(new(fileId, requestedParent?.ToString(CultureInfo.InvariantCulture)), default)),
            "rename-folder" => Reply(controller.RenameFolder(folderId, new(requestedName), default)),
            "move-folder" => Reply(controller.MoveFolder(folderId, new(requestedParent?.ToString(CultureInfo.InvariantCulture)), default)),
            "delete-folder" => Reply(controller.DeleteFolder(folderId, default)),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        static async Task<JsonElement> Reply<T>(Task<R<T>> receipt) => JsonSerializer.SerializeToElement(await receipt, JsonDefaults.Options);

        DbDataReader Read(DbCommand command)
        {
            var rows = new DataTable();
            rows.Columns.Add("id", typeof(long));
            rows.Columns.Add("yz_project_id", typeof(long));
            rows.Columns.Add("name", typeof(string));
            rows.Columns.Add("parent_folder_id", typeof(long));
            rows.Columns.Add("folder_id", typeof(long));
            rows.Columns.Add("status", typeof(string));
            rows.Columns.Add("access_mode", typeof(string));
            if (!command.CommandText.Contains("`id`=@p0", StringComparison.Ordinal)) return rows.CreateDataReader();
            var id = Convert.ToInt64(command.Parameters["p0"].Value, CultureInfo.InvariantCulture);
            if (id == fileId)
                rows.Rows.Add(fileId, 1L, fileName, DBNull.Value, fileParent is { } value ? value : DBNull.Value, "ready", "PUBLIC");
            else if (id == folderId && !folderDeleted)
                rows.Rows.Add(folderId, 1L, folderName, folderParent is { } parent ? parent : DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
            else if (id == destinationId)
                rows.Rows.Add(destinationId, 1L, "目标目录", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
            return rows.CreateDataReader();
        }

        int Write(DbCommand command)
        {
            Assert.NotNull(command.Transaction);
            Assert.Equal(operation.EndsWith("-file", StringComparison.Ordinal) ? fileId : folderId, command.Parameters["record_id"].Value);
            if (reject && throwDriverError) throw new FileWriteDbException("合成驱动错误");
            if (reject) return 0;
            switch (operation)
            {
                case "rename-file": fileName = requestedName; break;
                case "move-file": fileParent = requestedParent; break;
                case "rename-folder": folderName = requestedName; break;
                case "move-folder": folderParent = requestedParent; break;
                case "delete-folder": folderDeleted = true; break;
            }
            return 1;
        }
    }

    /// <summary>上传计划和新建目录使用原 Web 动作，只在草稿或目录真正保存后返回成功。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Original_library_create_returns_file_failure_when_insert_is_rejected(bool uploadPlan)
    {
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var infrastructurePath = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(infrastructurePath), JsonDefaults.Options)!;
        var provider = new Provider { Read = _ => new DataTable().CreateDataReader() };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" }, null, provider);
        var registry = new FileMetadataContext([catalog]);
        var auth = new Authorization();
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            registry, new SnowflakeIdGenerator(29), auth, new FileLibraryOptions());
        var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, registry, auth));
        var affected = 0;
        var inserts = 0;
        var writesTable = uploadPlan ? "yz_file_library" : "yz_file_library_folder";
        provider.Write = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            Assert.StartsWith($"INSERT INTO `{writesTable}`", command.CommandText);
            inserts++;
            return affected;
        };

        var rejected = await Assert.ThrowsAsync<BusinessRuleException>(ApplyAsync);
        Assert.Equal("文件操作失败，请稍后重试", rejected.Message);
        Assert.Equal(1, provider.Last!.Rollbacks);
        Assert.Equal(0, provider.Last.Commits);

        affected = 2;
        await Assert.ThrowsAsync<InvalidOperationException>(ApplyAsync);
        Assert.Equal(1, provider.Last!.Rollbacks);
        Assert.Equal(0, provider.Last.Commits);

        var write = provider.Write;
        provider.Write = _ => throw new FileWriteDbException("合成插入故障");
        Assert.Equal((500, "文件操作失败，请稍后重试"), await ApplyAsync());
        Assert.Equal(1, provider.Last!.Rollbacks);
        Assert.Equal(0, provider.Last.Commits);
        provider.Write = write;
        affected = 1;
        Assert.Equal((200, (string?)null), await ApplyAsync());
        Assert.Equal(3, inserts);
        Assert.Equal(0, provider.Last!.Rollbacks);
        Assert.Equal(1, provider.Last.Commits);

        async Task<(int, string?)> ApplyAsync()
        {
            if (uploadPlan)
            {
                var reply = await controller.Plan(new("合同.txt", null, 15), default);
                return (reply.Code, reply.Msg);
            }
            var folder = await controller.CreateFolder(new("合同文件"), default);
            return (folder.Code, folder.Msg);
        }
    }

    /// <summary>事务启动、提交回执或回滚本身失败时不能提示重试，取消沿用宿主处理。</summary>
    [Theory]
    [InlineData("begin", 0, 0, 0)]
    [InlineData("commit", 1, 1, 1)]
    [InlineData("rollback", 1, 0, 1)]
    [InlineData("cancel", 1, 0, 1)]
    public async Task File_write_retry_requires_confirmed_rollback_before_commit(string stage, int writes, int commits, int rollbacks)
    {
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var path = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(path), JsonDefaults.Options)!;
        var error = new FileWriteDbException("合成事务故障");
        using var canceled = new CancellationTokenSource();
        var writeCount = 0;
        var provider = new Provider
        {
            BeginFailure = stage == "begin" ? error : null,
            CommitFailure = stage == "commit" ? error : null,
            RollbackFailure = stage == "rollback" ? error : null,
            Write = _ =>
            {
                writeCount++;
                if (stage == "rollback") throw new FileWriteDbException("合成写入故障");
                if (stage == "cancel") { canceled.Cancel(); throw error; }
                return 1;
            }
        };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var authorization = new Authorization();
        var registry = new FileMetadataContext([catalog]);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            registry, new SnowflakeIdGenerator(29), authorization, new FileLibraryOptions());
        var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, registry, authorization));

        var failure = await Record.ExceptionAsync(() => controller.CreateFolder(new("合同文件"), canceled.Token));
        Assert.Same(error, failure);
        Assert.Equal(writes, writeCount);
        Assert.Equal(commits, provider.Last!.Commits);
        Assert.Equal(rollbacks, provider.Last.Rollbacks);
    }

    /// <summary>原文件库的关键词拆分决定跨目录查询，真实 SQL 继续使用各片段的参数。</summary>
    [Theory]
    [InlineData(null, new string[] { })]
    [InlineData("\u001c\u3000", new string[] { })]
    [InlineData("\u00a0", new[] { "%\u00a0%" })]
    [InlineData("甲\u3000乙", new[] { "%甲%\u3000%乙%" })]
    [InlineData("\u001c甲😀\t乙\u001f", new[] { "%甲%😀%", "%乙%" })]
    [InlineData("甲 \u3000 乙", new[] { "%甲%", "%乙%" })]
    public async Task Original_file_search_keeps_java_keyword_boundaries(string? keyword, string[] patterns)
    {
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables = [new() { Id = "10", TableName = "attachment_form" }],
            ConfigColumns = [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "14", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "string",
                    ControlKind = "FileLibrary", ControlDetail = """{"accessMode":"PROTECTED"}""" }
            ]
        };
        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" }, null, provider);
        var files = new FileLibraryService(new SqlRowStore(session, catalog), new FileMetadataContext([catalog]),
            new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions());
        Assert.Empty(await files.ListAccessibleAsync("14", keyword, 42));

        var command = Assert.IsType<Command>(provider.Last!.Command);
        var parameters = command.Parameters.Cast<DbParameter>().ToArray();
        Assert.Equal(patterns, parameters.Where(parameter => parameter.ParameterName.StartsWith("search_", StringComparison.Ordinal))
            .Select(parameter => Assert.IsType<string>(parameter.Value)));
        Assert.Equal(patterns.Length == 0, command.CommandText.Contains("`folder_id`=@browse_folder", StringComparison.Ordinal));
        Assert.Equal("PROTECTED", command.Parameters["browse_mode"].Value);
        Assert.Equal(1L, command.Parameters["browse_project"].Value);
    }

    /// <summary>合法字段按可见文件计数，无效明细保留项目目录和原基础计数。</summary>
    [Theory]
    [InlineData("14", """{"accessMode":"PUBLIC"}""", "PUBLIC", 1)]
    [InlineData("14", """{"accessMode":"PROTECTED"}""", "PROTECTED", 0)]
    [InlineData(null, null, null, 2)]
    [InlineData("14", """{"maxCount":0}""", null, 2)]
    [InlineData("14", """{"maxSizeMb":0}""", null, 2)]
    [InlineData("14", """{"maxCount":"错误值"}""", null, 2)]
    [InlineData("14", "{", null, 2)]
    [InlineData("214", null, null, 0)]
    public async Task Original_folder_tree_preserves_directory_when_field_counts_are_unavailable(
        string? columnId, string? detail, string? expectedMode, int expectedCount)
    {
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables = [new() { Id = "10", TableName = "attachment_form" }],
            ConfigColumns = [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "14", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "string",
                    ControlKind = "FileLibrary", ControlDetail = detail ?? "" }
            ]
        };
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source), JsonDefaults.Options)!;
        var reads = 0;
        var provider = new Provider { Read = Read };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" }, null, provider);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            new FileMetadataContext([catalog]), new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions());

        if (columnId == "214")
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => files.ListFolderTreeAsync(columnId));
            Assert.Equal(0, reads);
            return;
        }

        var folders = await files.ListFolderTreeAsync(columnId);
        Assert.Collection(folders,
            parent => { Assert.Equal(42, parent.Id); Assert.Equal(expectedCount, parent.FileCount); },
            child => { Assert.Equal(43, child.Id); Assert.Equal(42, child.ParentFolderId); Assert.Equal(0, child.FileCount); });
        Assert.Equal(2, reads);

        if (expectedMode is null && columnId is not null)
        {
            var failure = await Record.ExceptionAsync(() => files.ListAccessibleAsync(columnId, null, 42));
            Assert.True(failure is JsonException or InvalidOperationException or FormatException);
            Assert.Equal(2, reads);
        }

        if (expectedMode == "PUBLIC")
        {
            var failure = new InvalidOperationException("模拟文件计数查询失败");
            provider.Read = command => command.CommandText.Contains("FROM `yz_file_library`", StringComparison.Ordinal)
                ? throw failure
                : Read(command);
            Assert.Same(failure, await Record.ExceptionAsync(() => files.ListFolderTreeAsync(columnId)));
        }

        DbDataReader Read(DbCommand command)
        {
            reads++;
            var rows = new DataTable();
            if (command.CommandText.Contains("FROM `yz_file_library_folder`", StringComparison.Ordinal))
            {
                Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, 1L));
                rows.Columns.Add("id", typeof(long));
                rows.Columns.Add("name", typeof(string));
                rows.Columns.Add("parent_folder_id", typeof(long));
                rows.Rows.Add(42L, "资料", DBNull.Value);
                rows.Rows.Add(43L, "子目录", 42L);
                return rows.CreateDataReader();
            }

            Assert.Contains("FROM `yz_file_library`", command.CommandText);
            Assert.Equal(1L, command.Parameters["browse_project"].Value);
            Assert.Contains("`delete_no` IS NULL", command.CommandText);
            var mode = command.Parameters.Contains("browse_mode") ? (string)command.Parameters["browse_mode"].Value! : null;
            Assert.Equal(expectedMode, mode);
            rows.Columns.Add("folder_id", typeof(long));
            rows.Columns.Add("yz_project_id", typeof(long));
            rows.Columns.Add("access_mode", typeof(string));
            rows.Columns.Add("status", typeof(string));
            if (mode is null or "PUBLIC") rows.Rows.Add(42L, 1L, "PUBLIC", "ready");
            if (mode is null or "PROTECTED") rows.Rows.Add(42L, 1L, "PROTECTED", "planned");
            return rows.CreateDataReader();
        }
    }

    /// <summary>原文件浏览入口遇到读取故障整批返回重试提示，恢复后的同一请求仍走原查询。</summary>
    [Theory]
    [InlineData("list", 1, 1)]
    [InlineData("folders", 2, 1)]
    [InlineData("resolve", 2, 2)]
    public async Task Original_file_browsing_returns_retry_when_database_read_fails(string action, int readsPerCall, int resultCount)
    {
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables = [new() { Id = "10", TableName = "attachment_form" }],
            ConfigColumns =
            [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "14", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "string",
                    ControlKind = "FileLibrary", ControlDetail = """{"accessMode":"PUBLIC"}""" }
            ]
        };
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var metadata = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source), JsonDefaults.Options)!;
        var error = new FileWriteDbException("合成驱动错误，包含内部查询详情");
        var reads = 0;
        var fail = true;
        var cancelOnFailure = false;
        using var canceled = new CancellationTokenSource();
        var provider = new Provider { Read = Read };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var authorization = new Authorization();
        var registry = new FileMetadataContext([catalog]);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, metadata)),
            registry, new SnowflakeIdGenerator(29), authorization, new FileLibraryOptions());
        var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, registry, authorization));
        var failed = await Invoke(default);
        Assert.Equal(500, failed.Code);
        Assert.Equal("文件操作失败，请稍后重试", failed.Msg);
        Assert.Null(failed.Data);
        Assert.Equal(readsPerCall, reads);
        fail = false;
        var retried = await Invoke(default);
        Assert.Equal(200, retried.Code);
        Assert.Equal(resultCount, JsonSerializer.SerializeToElement(retried.Data, JsonDefaults.Options).GetArrayLength());
        Assert.Equal(2 * readsPerCall, reads);

        fail = true;
        reads = 0;
        cancelOnFailure = true;
        Assert.Same(error, await Assert.ThrowsAsync<FileWriteDbException>(() => Invoke(canceled.Token)));

        Task<R<object>> Invoke(CancellationToken token) => action switch
        {
            "list" => controller.List(new("14", null, "42"), token),
            "folders" => controller.Folders(new("14"), token),
            "resolve" => controller.Resolve(new(["51", "52"]), token),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };

        DbDataReader Read(DbCommand command)
        {
            Assert.Null(command.Transaction);
            if (++reads == readsPerCall && fail)
            {
                if (cancelOnFailure) canceled.Cancel();
                throw error;
            }
            var rows = new DataTable();
            rows.Columns.Add("id", typeof(long));
            rows.Columns.Add("yz_project_id", typeof(long));
            rows.Columns.Add("name", typeof(string));
            if (command.CommandText.Contains("FROM `yz_file_library_folder`", StringComparison.Ordinal))
            {
                rows.Columns.Add("parent_folder_id", typeof(long));
                rows.Rows.Add(42L, 1L, "项目资料", DBNull.Value);
                return rows.CreateDataReader();
            }
            rows.Columns.Add("content_type", typeof(string));
            rows.Columns.Add("size", typeof(long));
            rows.Columns.Add("access_mode", typeof(string));
            rows.Columns.Add("status", typeof(string));
            rows.Columns.Add("owner_id", typeof(long));
            rows.Columns.Add("folder_id", typeof(long));
            var id = command.Parameters.Contains("p0") ? (long)command.Parameters["p0"].Value! : 51L;
            rows.Rows.Add(id, 1L, "原文件.png", "image/png", 16L, "PUBLIC", "ready", 2L, 42L);
            return rows.CreateDataReader();
        }
    }

    /// <summary>原组件整批解析文件，保留请求顺序和重复项，到最后一条仍核对文件真实归属。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("duplicates")]
    [InlineData("directory")]
    [InlineData("foreign-at-end")]
    public async Task Original_file_access_resolution_preserves_batch_contract(string scenario)
    {
        const long first = 9007199254740993;
        var expected = scenario switch
        {
            "missing" or "null" or "empty" => Array.Empty<long>(),
            "duplicates" => [first + 2, first, first + 2],
            _ => Enumerable.Range(0, 125).Reverse().Select(offset => first + offset).ToArray()
        };
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var metadata = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source), JsonDefaults.Options)!;
        var readIds = new List<long>();
        var provider = new Provider { Read = Read };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" }, null, provider);
        var authorization = new Authorization();
        var context = new FileMetadataContext([catalog]);
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, metadata)),
            context, new SnowflakeIdGenerator(29), authorization, new FileLibraryOptions());
        var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, context, authorization));
        var requestJson = scenario switch
        {
            "missing" => "{}",
            "null" => """{"fileIds":null}""",
            _ => JsonSerializer.Serialize(new { fileIds = expected.Select(id => id.ToString(CultureInfo.InvariantCulture)) })
        };
        var request = JsonSerializer.Deserialize<ResolveFilesRequest>(requestJson, JsonDefaults.Options)!;

        if (scenario == "foreign-at-end")
        {
            await Assert.ThrowsAsync<AuthenticatedFileReadDeniedException>(() => controller.Resolve(request, CancellationToken.None));
            Assert.Equal(expected, readIds);
            return;
        }

        var response = await controller.Resolve(request, CancellationToken.None);
        var data = JsonSerializer.SerializeToElement(response, JsonDefaults.Options).GetProperty("data");
        Assert.Equal(200, response.Code);
        Assert.Equal(expected.Select(id => id.ToString(CultureInfo.InvariantCulture)),
            data.EnumerateArray().Select(item => item.GetProperty("fileId").GetString()));
        Assert.Equal(expected, readIds);
        if (scenario == "directory")
        {
            Assert.Equal("LOCAL_STREAM", data[0].GetProperty("mode").GetString());
            Assert.EndsWith($"/protected-content/{first + 124}", data[0].GetProperty("url").GetString());
            Assert.Equal("REDIRECT_URL", data[1].GetProperty("mode").GetString());
        }

        DbDataReader Read(DbCommand command)
        {
            var rows = new DataTable();
            rows.Columns.Add("id", typeof(long));
            rows.Columns.Add("yz_project_id", typeof(long));
            rows.Columns.Add("name", typeof(string));
            rows.Columns.Add("content_type", typeof(string));
            rows.Columns.Add("size", typeof(long));
            rows.Columns.Add("access_mode", typeof(string));
            rows.Columns.Add("status", typeof(string));
            rows.Columns.Add("owner_id", typeof(long));
            var id = Convert.ToInt64(command.Parameters["p0"].Value);
            readIds.Add(id);
            var isProtected = (id - first) % 2 == 0;
            var project = scenario == "foreign-at-end" && id == first ? 2L : 1L;
            rows.Rows.Add(id, project, "句式.png", "image/png", 16L, isProtected ? "PROTECTED" : "PUBLIC",
                isProtected ? "uploaded" : "ready", 2L);
            return rows.CreateDataReader();
        }
    }

    /// <summary>上传计划的可纠正输入错误必须返回固定提示，并且不写入草稿。</summary>
    [Theory]
    [InlineData(null, 1, null, "文件信息不能为空")]
    [InlineData(" ", 1, null, "文件信息不能为空")]
    [InlineData("../invalid.txt", 1, null, "文件名无效，不允许路径或控制字符。")]
    [InlineData("document.txt", -1, null, "文件大小超过字段限制")]
    [InlineData("document.txt", 1_048_577, null, "文件大小超过字段限制")]
    [InlineData("document.html", 1, null, "文件后缀不在字段允许范围内")]
    [InlineData("document.txt", 1, "bad", "SHA-256 摘要格式无效。")]
    public async Task Original_upload_plan_exposes_caller_errors_without_creating_a_draft(
        string? name, long size, string? digest, string message)
    {
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var provider = new Provider();
        using var session = new DatabaseSession(
            new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" },
            null, provider);
        var files = new FileLibraryService(new SqlRowStore(session, catalog), new FileMetadataContext([catalog]),
            new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions { MaxFileBytes = 1_048_576 });

        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => files.PlanUploadAsync(new(name, null, size, Sha256: digest)));
        Assert.Equal(message, failure.Message);
        Assert.Equal(0, provider.Commands);
        Assert.Equal(0, provider.Last!.Commits);
        Assert.Equal(1, provider.Last.Rollbacks);
    }

    private const string SizeLimitError = "文件大小超过字段限制";
    private const string SuffixLimitError = "文件后缀不在字段允许范围内";

    /// <summary>只读子页仍可预览已有附件。同一业务列的可编辑页面继续使用原上传动作。</summary>
    [Theory]
    [InlineData("true", false, false)]
    [InlineData("1", false, false)]
    [InlineData("\"1\"", true, false)]
    [InlineData("0", false, true)]
    public async Task Published_read_only_child_attachment_can_preview_but_cannot_reconcile_from_that_page(
        string readOnly, bool hasEditablePage, bool isView)
    {
        const long parentId = 61, recordId = 71, fileId = 81;
        var parent = new TableMetadata { Id = "30", TableName = "readonly_file_parent", YzProjectId = "1" };
        var source = new TableMetadata { Id = "10", TableName = "readonly_file_child", YzProjectId = "1", IsView = isView ? 1 : 0 };
        var child = new PageMetadata { Id = "20", ConfigTableId = source.Id, YzProjectId = "1", YzAdminTypeId = "3",
            WhereSql = "parent_id=@parent_id" };
        var field = new ColumnMetadata { Id = "14", ConfigTableId = source.Id, YzProjectId = "1",
            ColumnName = "attachments", LogicalType = "string", ControlKind = "FileLibrary" };
        using var flag = JsonDocument.Parse(readOnly);
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1", ConfigTables = [parent, source], YzAdminTypes = [new() { Id = "3", YzProjectId = "1" }],
            ConfigPages = [child, new() { Id = "31", ConfigTableId = parent.Id, YzProjectId = "1", YzAdminTypeId = "3" }],
            ConfigColumns =
            [
                field,
                new() { Id = "11", ConfigTableId = source.Id, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                new() { Id = "12", ConfigTableId = source.Id, ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "13", ConfigTableId = source.Id, ColumnName = "parent_id", LogicalType = "int64", LinkConfigTableId = parent.Id },
                new() { Id = "32", ConfigTableId = parent.Id, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                new() { Id = "33", ConfigTableId = parent.Id, ColumnName = "yz_project_id", LogicalType = "int64" }
            ],
            ConfigPageColumns = [new() { Id = "24", ConfigPageId = child.Id, ConfigColumnId = field.Id,
                IsShow = 0, Extra = { ["isReadOnly"] = flag.RootElement.Clone() } }],
            ConfigChildren = [JsonSerializer.SerializeToElement(new { id = "36", parentConfigPageId = "31", childConfigPageId = child.Id })]
        };
        if (hasEditablePage)
        {
            catalog.ConfigPages.Add(new() { Id = "21", ConfigTableId = source.Id, YzProjectId = "1", YzAdminTypeId = "3" });
            catalog.ConfigPageColumns.Add(new() { Id = "25", ConfigPageId = "21", ConfigColumnId = field.Id });
        }
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(
            Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json")), JsonDefaults.Options)!;
        var registry = new FileMetadataContext([catalog]);
        var actor = new RuntimeActor(12, "测试", false, "1", "3");
        var authorization = new JoinedFileAuthorization(actor, true, pageId: child.Id, parentPageId: hasEditablePage ? "21" : null);
        var writes = new List<string>();
        var provider = new Provider
        {
            Write = command => { writes.Add(command.CommandText); return 1; },
            Read = command => command.CommandText.Contains("FROM `yz_file_ref`", StringComparison.Ordinal)
                ? Row(("record_id", recordId), ("field_name", field.ColumnName))
                : Row(("id", recordId), ("yz_project_id", 1L), ("attachments", "[\"81\"]"), ("parent_id", parentId)),
            Scalar = command =>
            {
                Assert.Contains("FROM `readonly_file_parent`", command.CommandText);
                Assert.Equal(parentId, command.Parameters["parent_id"].Value);
                return parentId;
            }
        };
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var store = new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure));
        var files = new FileLibraryService(store, registry, new SnowflakeIdGenerator(29), authorization, new());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => files.SynchronizeReferencesAsync(new(child.Id, source.Id,
            field.Id, source.TableName, recordId.ToString(), parentId.ToString(), field.ColumnName, [fileId.ToString()])));
        Assert.Equal(0, provider.Commands);
        var request = new FileUploadRequest("sample.txt", null, 3, field.Id);
        if (hasEditablePage)
        {
            Assert.True((await files.PlanUploadAsync(request)).FileId > 0);
            Assert.StartsWith("INSERT INTO `yz_file_library`", Assert.Single(writes));
        }
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => files.PlanUploadAsync(request));
            Assert.Empty(writes);
        }
        Assert.True(await FileReferenceReadAuthorization.CanReadAsync(store, registry, authorization, fileId, actor, default));
    }

    /// <summary>上传计划按原文件控件的默认和显式大小、后缀校验，服务器上限仍然优先。</summary>
    [Theory]
    [InlineData("", true, 100, 50, 0, "plan.txt", null)]
    [InlineData("", true, 100, 50, 1, "plan.txt", SizeLimitError)]
    [InlineData("{}", true, 100, 50, 1, "plan.txt", SizeLimitError)]
    [InlineData("{\"maxCount\":125}", true, 100, 50, 0, "plan.txt", null)]
    [InlineData("{\"maxSizeMb\":null}", true, 100, 50, 1, "plan.txt", SizeLimitError)]
    [InlineData("{\"maxSizeMb\":80}", true, 100, 80, 0, "plan.txt", null)]
    [InlineData("{\"maxSizeMb\":80}", true, 100, 80, 1, "plan.txt", SizeLimitError)]
    [InlineData("{\"maxSizeMb\":80}", true, 60, 60, 1, "plan.txt", SizeLimitError)]
    [InlineData("", true, 30, 30, 1, "plan.txt", SizeLimitError)]
    [InlineData("", false, 100, 80, 0, "plan.txt", null)]
    [InlineData("{\"extensions\":[\" TXT \",\" .PDF \"]}", true, 100, 1, 0, "plan.TXT", null)]
    [InlineData("{\"extensions\":[\" TXT \",\" .PDF \"]}", true, 100, 1, 0, "plan.pdf", null)]
    [InlineData("{\"extensions\":[\" TXT \",\" .PDF \"]}", true, 100, 1, 0, "plan.csv", SuffixLimitError)]
    [InlineData("{\"extensions\":[\"txt\",\" .EXE \"]}", true, 100, 1, 0, "plan.exe", SuffixLimitError)]
    [InlineData("", true, 100, 1, 0, "扫描.BMP", null, "image/bmp")]
    [InlineData("{\"extensions\":[\" .MOV \"]}", true, 100, 1, 0, "现场.MOV", null, "video/quicktime")]
    [InlineData("", true, 100, 1, 0, "片段.avi", null, "video/x-msvideo")]
    [InlineData("{\"extensions\":[\"mkv\"]}", true, 100, 1, 0, "回放.mkv", null, "video/matroska")]
    [InlineData("{\"extensions\":[\"txt\"]}", true, 100, 1, 0, "扫描.bmp", SuffixLimitError)]
    [InlineData("{\"extensions\":[\"mov\"]}", true, 100, 1, 0, "现场.mov", SuffixLimitError, null, ".txt")]
    public async Task Web_upload_plan_shares_original_file_field_limits(
        string detail, bool published, int hostLimit, int sizeMb, int extraBytes, string fileName, string? expectedError,
        string? expectedMime = null, string? hostExtension = null)
    {
        const long mib = 1024L * 1024L;
        var table = new TableMetadata { Id = "10", TableName = "attachment_form", IsFunctionTable = 1 };
        var page = new PageMetadata { Id = "20", ConfigTableId = table.Id, YzAdminTypeId = "3" };
        var field = new ColumnMetadata
        {
            Id = "14", ConfigTableId = table.Id, ColumnName = "attachments", ControlKind = "FileLibrary",
            LogicalType = "string", IsVirtualColumn = 1, ControlDetail = detail
        };
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1", ConfigTables = [table], ConfigPages = [page], ConfigColumns = [field],
            ConfigPageColumns = [new() { Id = "21", ConfigPageId = page.Id, ConfigColumnId = field.Id, IsEdit = 1 }],
            YzAdminTypes = [new() { Id = "3" }]
        };
        var infrastructurePath = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(infrastructurePath), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var writes = new List<string>();
        var provider = new Provider
        {
            Write = command =>
            {
                writes.Add(command.CommandText);
                if (expectedMime is not null)
                {
                    var parameters = command.Parameters.Cast<DbParameter>();
                    Assert.Contains(parameters, parameter => Equals(parameter.Value, expectedMime));
                    Assert.DoesNotContain(parameters, parameter => Equals(parameter.Value, "text/html"));
                }
                return 1;
            }
        };
        using var session = new DatabaseSession(
            new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" },
            null, provider);
        var options = new FileLibraryOptions { MaxFileBytes = hostLimit * mib };
        if (hostExtension is not null)
            options = options with { AllowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hostExtension } };
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            new FileMetadataContext([catalog]), new SnowflakeIdGenerator(29), new FunctionFileAuthorization("upload"), options);
        var request = new FileUploadRequest(fileName, expectedMime is null ? null : "text/html",
            sizeMb * mib + extraBytes, published ? field.Id : null);

        if (expectedError is null)
        {
            Assert.True((await files.PlanUploadAsync(request)).FileId > 0);
            Assert.Contains("INSERT INTO `yz_file_library`", Assert.Single(writes));
            Assert.Equal(1, provider.Last!.Commits);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => files.PlanUploadAsync(request));
            Assert.Equal(expectedError, failure.Message);
            Assert.Empty(writes);
            Assert.Equal(1, provider.Last!.Rollbacks);
        }
    }

    /// <summary>已有附件按历史字段规则验证，显式大小继续限制引用。</summary>
    [Theory]
    [InlineData("{}", 100)]
    [InlineData("{\"maxSizeMb\":null}", 100)]
    [InlineData("{\"maxSizeMb\":60}", 60)]
    public void Existing_file_reference_keeps_the_previous_size_policy(string detail, int expectedMb)
    {
        const long mib = 1024L * 1024L;
        var column = new ColumnMetadata { ControlDetail = detail };
        var options = new FileLibraryOptions { MaxFileBytes = 100L * mib };

        Assert.Equal(expectedMb * mib, FileValidation.Policy(column, options).MaximumBytes);
    }

    /// <summary>从原完成动作读取计划的真实 MIME，失败回滚文件行，按原计划重传后可完成。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_complete_validates_the_staged_type_from_the_saved_plan(bool rejectStateWrite)
    {
        await FileObjectStorageTests.InRoot(async root =>
        {
            const string plannedType = "video/matroska";
            var options = new FileLibraryOptions
            {
                RootDirectory = root,
                Storage = new FileStorageOptions
                {
                    DefaultProfile = "test",
                    S3Profiles = new()
                    {
                        ["test"] = new() { Endpoint = "https://s3.invalid", Bucket = "metarill-test",
                            AccessKey = "synthetic-key", SecretKey = "synthetic-secret", DirectUploadEndpoint = "https://uploads.invalid" }
                    }
                }
            };
            var transport = new FileObjectStorageTests.DirectTransport();
            using var storage = new FileObjectStorage(options, _ => transport);
            var key = storage.CreateKey(allowDirect: true);
            var plan = Assert.IsType<LocalUploadPlan>(await storage.TryPlanDirectAsync(key, plannedType, 2, DateTimeOffset.UtcNow.AddMinutes(5)));
            var stage = plan.FormData["key"];
            transport.Objects[stage] = ([1, 2], null, "application/octet-stream");

            var catalog = new MetadataCatalog { YzProjectId = "1" };
            var path = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
            var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var provider = new Provider
            {
                Read = _ =>
                {
                    var rows = new DataTable();
                    rows.Columns.Add("id", typeof(long));
                    rows.Columns.Add("owner_id", typeof(long));
                    rows.Columns.Add("yz_project_id", typeof(long));
                    rows.Columns.Add("status", typeof(string));
                    rows.Columns.Add("storage_key", typeof(string));
                    rows.Columns.Add("size", typeof(long));
                    rows.Columns.Add("sha256", typeof(string));
                    rows.Columns.Add("content_type", typeof(string));
                    rows.Columns.Add("name", typeof(string));
                    rows.Columns.Add("access_mode", typeof(string));
                    rows.Columns.Add(FileUploadLifetime.DeadlineColumn, typeof(DateTime));
                    rows.Rows.Add(41L, 2L, 1L, "planned", key, 2L, "", plannedType, "合成.mkv", "PROTECTED", DateTime.UtcNow.AddMinutes(5));
                    return rows.CreateDataReader();
                }
            };
            var writes = new List<object?[]>();
            var reject = rejectStateWrite;
            provider.Write = command => { writes.Add(command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).ToArray()); return reject ? 0 : 1; };
            using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
            var metadata = new FileMetadataContext([catalog]);
            var authorization = new Authorization();
            var store = new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure));
            var service = new FileLibraryService(store, metadata, new SnowflakeIdGenerator(29), authorization, options, storage);
            var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(service, metadata, authorization));

            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => controller.Complete(new(41), default));
            Assert.Equal("S3文件类型与上传计划不一致", failure.Message);
            Assert.Equal(1, provider.Last!.Rollbacks);
            Assert.Equal(0, provider.Last.Commits);
            Assert.Empty(writes);
            Assert.Null(transport.Put);

            transport.Objects[stage] = ([1, 2], null, plannedType);
            if (rejectStateWrite)
            {
                var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => controller.Complete(new(41), default));
                Assert.Equal("文件操作失败，请稍后重试", rejected.Message);
                Assert.Equal(1, provider.Last!.Rollbacks);
                Assert.Equal(0, provider.Last.Commits);
                Assert.Single(transport.Objects);
                Assert.DoesNotContain(stage, transport.Objects.Keys);
                writes.Clear();
                reject = false;
            }
            var result = await controller.Complete(new(41), default);
            Assert.Equal(200, result.Code);
            Assert.Equal(plannedType, result.Data!.MimeType);
            Assert.Equal("ready", result.Data.Status);
            Assert.Contains("ready", Assert.Single(writes));
            Assert.Equal(1, provider.Last!.Commits);
            Assert.Single(transport.Objects);
            Assert.False(transport.Objects.ContainsKey(stage));
        });
    }

    /// <summary>状态写入未命中时拒绝原动作，保留已上传字节供原计划重试，删除必须等墓碑提交。</summary>
    [Theory]
    [InlineData("planned", "uploading", false)]
    [InlineData("planned", "uploaded", true)]
    [InlineData("uploaded", "ready", true)]
    [InlineData("ready", "deleted", true)]
    public Task File_state_changes_require_confirmed_database_writes(string status, string rejectedStatus, bool objectExists) =>
        FileObjectStorageTests.InRoot(async root =>
        {
            const long id = 41;
            byte[] bytes = [1, 2];
            var key = Guid.NewGuid().ToString("N") + ".blob";
            var path = Path.Combine(root, key);
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            if (status != "planned") await File.WriteAllBytesAsync(path, bytes);
            var catalog = new MetadataCatalog { YzProjectId = "1" };
            var infrastructurePath = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
            var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(infrastructurePath), JsonDefaults.Options)!;
            var reject = true;
            var provider = new Provider { Read = Read, Write = Write };
            using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
            var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
                new FileMetadataContext([catalog]), new SnowflakeIdGenerator(29), new Authorization(), new FileLibraryOptions { RootDirectory = root });

            var failure = await Record.ExceptionAsync(Apply);
            Assert.Equal(objectExists, File.Exists(path));
            var rejection = Assert.IsType<BusinessRuleException>(failure);
            Assert.Equal(status == "planned" ? "文件上传失败，请稍后重试" : "文件操作失败，请稍后重试", rejection.Message);
            Assert.Equal(1, provider.Last!.Rollbacks);
            Assert.Equal(0, provider.Last.Commits);
            if (objectExists) Assert.Equal(bytes, await File.ReadAllBytesAsync(path));

            reject = false;
            await Apply();
            Assert.Equal(1, provider.Last!.Commits);
            Assert.Equal(0, provider.Last.Rollbacks);
            if (status == "ready") Assert.False(File.Exists(path));
            else Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            if (status == "uploaded")
            {
                // 状态已提交后，同一时间精度内的重复确认可以没有变更。
                status = "ready";
                reject = true;
                Assert.Equal("ready", (await files.CompleteAsync(id)).Status);
                Assert.Equal(1, provider.Last!.Commits);
            }

            async Task Apply()
            {
                if (status == "planned")
                {
                    using var stream = new MemoryStream(bytes);
                    await files.UploadAsync(id, stream);
                }
                else if (status == "uploaded") await files.CompleteAsync(id);
                else Assert.True((await files.DeleteAsync(id)).StorageRemoved);
            }

            DbDataReader Read(DbCommand command)
            {
                var rows = new DataTable();
                if (command.CommandText.Contains("FROM `yz_file_ref`", StringComparison.Ordinal)) return rows.CreateDataReader();
                Assert.Contains("FROM `yz_file_library`", command.CommandText);
                rows.Columns.Add("id", typeof(long));
                rows.Columns.Add("owner_id", typeof(long));
                rows.Columns.Add("yz_project_id", typeof(long));
                rows.Columns.Add("status", typeof(string));
                rows.Columns.Add("storage_key", typeof(string));
                rows.Columns.Add("size", typeof(long));
                rows.Columns.Add("sha256", typeof(string));
                rows.Columns.Add("content_type", typeof(string));
                rows.Columns.Add("access_mode", typeof(string));
                rows.Columns.Add("name", typeof(string));
                rows.Columns.Add("delete_no", typeof(DateTime));
                rows.Columns.Add(FileUploadLifetime.DeadlineColumn, typeof(DateTime));
                rows.Rows.Add(id, 2L, 1L, status, key, 2L, digest, "application/octet-stream", "PUBLIC", "验收.bin", DBNull.Value,
                    DateTime.UtcNow.AddMinutes(5));
                return rows.CreateDataReader();
            }

            int Write(DbCommand command)
            {
                Assert.NotNull(command.Transaction);
                Assert.Equal(id, command.Parameters["record_id"].Value);
                return reject && command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, rejectedStatus)) ? 0 : 1;
            }
        });

    /// <summary>使用真实本地流和文件事务，检查原上传回执、失败清理及权限错误分类。</summary>
    [Theory]
    [InlineData("original-ack", "上传成功")]
    [InlineData("driver-ack", "上传成功")]
    [InlineData("expired", "上传计划已过期。")]
    [InlineData("expired-direct", "上传计划已过期。")]
    [InlineData("short", "实际文件大小与上传计划不一致")]
    [InlineData("long", "实际文件大小与上传计划不一致")]
    [InlineData("hash", "上传内容摘要与计划不一致。")]
    [InlineData("complete-before-upload", "文件尚未上传完成")]
    [InlineData("wrong-channel", "当前文件须通过已签发的直传表单上传。")]
    [InlineData("already-uploaded", "文件状态不允许重新上传。")]
    [InlineData("invalid-deadline", "上传计划期限无效。")]
    [InlineData("other-owner", "文件或目录不存在或不可访问。")]
    public async Task Original_upload_preserves_acknowledgement_and_failure_rollback(string scenario, string message)
    {
        var key = Guid.NewGuid().ToString("N") + ".blob";
        var root = Path.Combine(Path.GetTempPath(), "metarill-file-upload-" + Guid.NewGuid().ToString("N"));
        var catalog = new MetadataCatalog { YzProjectId = "1" };
        var infrastructurePath = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(infrastructurePath), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var writes = new List<string>();
        var failUploadWrite = scenario == "driver-ack";
        var provider = new Provider
        {
            Write = command =>
            {
                writes.Add(command.CommandText);
                if (failUploadWrite && writes.Count == 2) throw new FileWriteDbException("合成上传状态写入故障");
                return 1;
            },
            Read = _ =>
            {
                var row = new DataTable();
                row.Columns.Add("id", typeof(long));
                row.Columns.Add("owner_id", typeof(long));
                row.Columns.Add("yz_project_id", typeof(long));
                row.Columns.Add("status", typeof(string));
                row.Columns.Add("storage_key", typeof(string));
                row.Columns.Add("size", typeof(long));
                row.Columns.Add("sha256", typeof(string));
                row.Columns.Add(FileUploadLifetime.DeadlineColumn, typeof(object));
                row.Rows.Add(41L, scenario == "other-owner" ? 3L : 2L, 1L, scenario == "already-uploaded" ? "uploaded" : "planned",
                    scenario is "wrong-channel" or "expired-direct" ? "s3:profile:object:direct" : key, 2L, scenario == "hash" ? new string('0', 64) : "",
                    scenario == "invalid-deadline" ? "invalid" : DateTime.UtcNow.AddMinutes(scenario is "expired" or "expired-direct" ? -5 : 5));
                return row.CreateDataReader();
            }
        };

        using var session = new DatabaseSession(
            new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" },
            null, provider);
        var metadataContext = new FileMetadataContext([catalog]);
        var authorization = new Authorization();
        var files = new FileLibraryService(new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure)),
            metadataContext, new SnowflakeIdGenerator(29), authorization,
            new FileLibraryOptions { RootDirectory = root });
        var writeAttempt = scenario is "short" or "long" or "hash";
        try
        {
            using var stream = new MemoryStream(scenario switch { "short" => [1], "long" => [1, 2, 3], _ => [1, 2] });
            if (scenario is "original-ack" or "driver-ack")
            {
                var context = new DefaultHttpContext();
                context.Request.ContentType = "multipart/form-data; boundary=metarill-test";
                context.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>(),
                    new FormFileCollection { new FormFile(stream, 0, stream.Length, "file", "example.txt") });
                var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, metadataContext, authorization))
                {
                    ControllerContext = new ControllerContext { HttpContext = context }
                };
                if (failUploadWrite)
                {
                    var failureReceipt = await controller.Upload(41, default);
                    Assert.Equal(500, failureReceipt.Code);
                    Assert.Equal("文件上传失败，请稍后重试", failureReceipt.Msg);
                    Assert.Equal(1, provider.Last!.Rollbacks);
                    Assert.Equal(0, provider.Last.Commits);
                    Assert.Equal(2, writes.Count);
                    Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(Path.Combine(root, key)));
                    failUploadWrite = false;
                    writes.Clear();
                    stream.Position = 0;
                }
                var response = JsonSerializer.SerializeToElement(await controller.Upload(41, CancellationToken.None), JsonDefaults.Options);
                Assert.Equal(1, provider.Last!.Commits);
                Assert.Equal(0, provider.Last.Rollbacks);
                Assert.Equal(2, writes.Count);
                Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(Path.Combine(root, key)));
                Assert.Equal(200, response.GetProperty("code").GetInt32());
                var data = response.GetProperty("data");
                Assert.Equal(JsonValueKind.String, data.ValueKind);
                Assert.Equal(message, data.GetString());
                return;
            }

            Func<Task> action = scenario is "complete-before-upload" or "expired-direct" ? () => files.CompleteAsync(41) : () => files.UploadAsync(41, stream);
            var failure = scenario switch
            {
                "invalid-deadline" => (Exception)await Assert.ThrowsAsync<InvalidOperationException>(action),
                "other-owner" => await Assert.ThrowsAsync<UnauthorizedAccessException>(action),
                _ => await Assert.ThrowsAsync<BusinessRuleException>(action)
            };
            Assert.Equal(message, failure.Message);
            Assert.Equal(0, provider.Last!.Commits);
            Assert.Equal(1, provider.Last.Rollbacks);
            if (writeAttempt) Assert.Contains("UPDATE `yz_file_library`", Assert.Single(writes));
            else Assert.Empty(writes);
            if (Directory.Exists(root)) Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            if (File.Exists(Path.Combine(root, key))) File.Delete(Path.Combine(root, key));
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }

    /// <summary>无事务自管连接、有事务复用连接；成功、驱动异常和取消均只执行一次原查询。</summary>
    [Theory]
    [InlineData(false,0)][InlineData(true,0)][InlineData(false,1)][InlineData(true,1)][InlineData(false,2)][InlineData(true,2)]
    public async Task Browsing_uses_provider_factory_and_preserves_transaction_and_failure(bool transactional,int failure)
    {
        using var cancellation=new CancellationTokenSource();var expected=failure switch{1=>new InvalidOperationException("原驱动失败"),2=>(Exception)new OperationCanceledException(cancellation.Token),_=>null};
        var provider=new Provider{Failure=expected};var options=new DatabaseOptions{ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused",ExpectedDatabase="offline"};
        using var session=new DatabaseSession(options,null,provider);var catalog=new MetadataCatalog{YzProjectId="1"};
        var service=new FileLibraryService(new SqlRowStore(session,catalog),new FileMetadataContext([catalog]),new SnowflakeIdGenerator(29),new Authorization(),new FileLibraryOptions());
        async Task<int> Work()
        {
            var transaction=session.CurrentTransaction;
            if(expected is null)Assert.Empty(await service.ListAsync(42,cancellation.Token));
            else{var actual=await Record.ExceptionAsync(()=>service.ListAsync(42,cancellation.Token));Assert.Same(expected,actual);throw actual!;}
            Assert.Same(transaction,provider.Last!.Command!.Transaction);Assert.False(provider.Last.IsDisposed);return 1;
        }
        if(transactional)
        {
            if(expected is null)await session.InTransactionAsync(Work);
            else Assert.Same(expected,await Record.ExceptionAsync(()=>session.InTransactionAsync(Work)));
        }
        else if(expected is null)await service.ListAsync(42,cancellation.Token);
        else Assert.Same(expected,await Record.ExceptionAsync(()=>service.ListAsync(42,cancellation.Token)));
        var connection=Assert.IsType<Connection>(provider.Last);var command=Assert.IsType<Command>(connection.Command);
        Assert.Equal(1,provider.Commands);Assert.Equal(1,provider.Connections);Assert.Equal(1,connection.Opens);Assert.Equal(1,command.Executions);Assert.True(connection.IsDisposed);Assert.True(command.IsDisposed);
        Assert.Same(connection,command.Connection);Assert.Equal(transactional,command.Transaction is not null);
        Assert.Equal(transactional&&expected is null?1:0,connection.Commits);Assert.Equal(transactional&&expected is not null?1:0,connection.Rollbacks);
        Assert.Equal(42L,command.Parameters["browse_folder"].Value);Assert.Equal(1L,command.Parameters["browse_project"].Value);Assert.Equal("deleted",command.Parameters["deleted_status"].Value);
        Assert.Contains("`yz_file_library`",command.CommandText);Assert.Contains("`folder_id`=@browse_folder",command.CommandText);Assert.DoesNotContain("42",command.CommandText);Assert.Equal(cancellation.Token,command.Token);
    }
    /// <summary>原功能表的浏览和上传计划使用实际页面权限，无记录时不能创建文件引用。</summary>
    [Theory]
    [InlineData("upload",true,true)]
    [InlineData("readonly",true,false)]
    [InlineData("readOnlyField",true,false)]
    [InlineData("legacyDetailFlag",true,true)]
    [InlineData("createOnly",false,false)]
    [InlineData("hidden",false,false)]
    [InlineData("foreign",false,false)]
    [InlineData("ordinaryVirtual",false,true)]
    [InlineData("ordinaryShown",true,true)]
    [InlineData("ordinaryHidden",true,false)]
    public async Task Function_form_attachment_uses_original_file_endpoints_and_no_record_binding(string kind,bool browse,bool upload)
    {
        var table=new TableMetadata { Id="10", TableName="attachment_form",
            IsFunctionTable=kind.StartsWith("ordinary",StringComparison.Ordinal)?0:1 };
        var page=new PageMetadata { Id="20",ConfigTableId="10",YzAdminTypeId="3" };
        var field=new ColumnMetadata { Id="14",ConfigTableId="10",ColumnName="attachments",ControlKind="FileLibrary",
            LogicalType="string",IsVirtualColumn=kind is "ordinaryShown" or "ordinaryHidden"?0:1,
            ControlDetail="""{"accessMode":"PROTECTED","extensions":["txt"],"maxCount":2}""" };
        var link=new PageColumnMetadata { Id="21",ConfigPageId="20",ConfigColumnId="14",IsEdit=1 };
        if(kind is "hidden" or "legacyDetailFlag" or "ordinaryShown")link.IsEdit=0;
        if(kind=="legacyDetailFlag")link.Extra["isInEdit"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
        if(kind is "ordinaryShown" or "ordinaryHidden")
            link.Extra["isInEdit"]=System.Text.Json.JsonSerializer.SerializeToElement(kind=="ordinaryShown");
        if(kind=="readOnlyField")link.Extra["isReadOnly"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
        if(kind=="foreign")page.YzProjectId="2";
        var catalog=new MetadataCatalog { YzProjectId="1",ConfigTables=[table],ConfigPages=[page],
            ConfigColumns=[new(){Id="11",ConfigTableId="10",ColumnName="id",LogicalType="int64"},field],
            ConfigPageColumns=[link],YzAdminTypes=[new(){Id="3"}] };
        var registry=new FileMetadataContext([catalog]);
        var snapshot=Assert.Single(registry.Catalogs);
        if(table.IsFunctionTable==1) Assert.Empty(registry.PhysicalColumns(snapshot, Assert.Single(snapshot.ConfigTables)));

        // 计划仍使用标准文件基础设施，连接替身仅捕获真实参数，不接触数据库或存储对象。
        var source=Path.Combine(Path.GetDirectoryName(SourcePath())!,"../../metadata/files.json");
        var infrastructure=System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused"},null,provider);
        var auth=new FunctionFileAuthorization(kind);
        var service=new FileLibraryService(new SqlRowStore(session,MetadataCatalogComposition.MergePhysical(catalog,infrastructure)),
            registry,new SnowflakeIdGenerator(29),auth,new FileLibraryOptions());
        if(browse)
        {
            Assert.Empty(await service.ListAccessibleAsync(field.Id,null,null));
            var command=Assert.IsType<Command>(provider.Last!.Command);
            Assert.Equal("PROTECTED",command.Parameters["browse_mode"].Value);
            Assert.Equal(1L,command.Parameters["browse_project"].Value);
        }
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.ListAccessibleAsync(field.Id,null,null));
            Assert.Equal(0,provider.Commands);
        }
        var writes=new List<string>();
        provider.Write=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("INSERT INTO `yz_file_library`",command.CommandText);
            Assert.Contains(command.Parameters.Cast<DbParameter>(),item=>Equals(item.Value,"PROTECTED"));
            Assert.Contains(command.Parameters.Cast<DbParameter>(),item=>Equals(item.Value,2L));
            writes.Add(command.CommandText);
            return 1;
        };
        var request=new FileUploadRequest("合成.txt","text/plain",61,field.Id);
        if(upload)
        {
            var plan=await service.PlanUploadAsync(request);
            Assert.Equal("SERVER_MULTIPART",plan.Plan.UploadMode);
            Assert.EndsWith("/"+plan.FileId,plan.Plan.UploadUrl);
            Assert.Single(writes);
        }
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.PlanUploadAsync(request));
            Assert.Empty(writes);
        }
        if(table.IsFunctionTable==1)Assert.DoesNotContain("create",auth.Operations);
        if(kind is not ("ordinaryShown" or "ordinaryHidden"))
        {
            var before=provider.Commands;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(
                new(page.Id,table.Id,field.Id,table.TableName,"9",null,field.ColumnName,["8"])));
            Assert.Equal(before,provider.Commands);
        }
    }

    /// <summary>报错仍保留原页面操作权限，测试区分只读、可写及只获旧新增权。</summary>
    private sealed class FunctionFileAuthorization(string kind):IRuntimeAuthorization
    {
        internal List<string> Operations { get; } = [];
        public RuntimeActor RequireActor()=>new(2,"测试",false,"1","3");
        public void RequirePagePermission(string pageId,string operation)
        {
            Assert.Equal("20",pageId);
            Operations.Add(operation);
            if(kind=="createOnly"?operation!="create":operation==(kind=="readonly"?"update":"delete"))
                throw new UnauthorizedAccessException();
        }
    }

    /// <summary>从固定源码目录使用现有文件库基础设施模型。</summary>
    private static string SourcePath([System.Runtime.CompilerServices.CallerFilePath]string path="")=>path;

    /// <summary>从已发布元数据解析原请求，在同一实际事务核对记录及修改权限后同步已保存的文件 ID。</summary>
    [Theory]
    [InlineData("allowed")]
    [InlineData("wrong-field")]
    [InlineData("legacy-disabled")]
    [InlineData("missing-scope")]
    [InlineData("wrong-values")]
    [InlineData("exact-allowed")]
    [InlineData("exact-denied")]
    [InlineData("explicit-shown")]
    [InlineData("explicit-hidden")]
    [InlineData("explicit-hidden-standard")]
    [InlineData("bulk-sync")]
    [InlineData("bulk-standard")]
    [InlineData("bulk-limit")]
    [InlineData("bulk-foreign")]
    [InlineData("allowed", "归档.txt", "application/pdf", ".pdf")]
    [InlineData("rename-standard", "报告.docx", "application/pdf", ".pdf")]
    [InlineData("allowed", "归档", "image/jpeg", ".jpg")]
    [InlineData("file-type-denied", "归档.pdf", "text/plain", ".pdf")]
    [InlineData("allowed", "历史回放.mkv", "application/octet-stream", ".mkv")]
    [InlineData("file-type-denied", "证照.jpeg", "image/jpeg", ".jpg")]
    [InlineData("allowed", "历史.pdf", "", ".pdf")]
    [InlineData("account-allowed")]
    [InlineData("account-mismatch")]
    [InlineData("account-missing")]
    [InlineData("unlink-sync")]
    [InlineData("unlink-driver-sync")]
    [InlineData("unlink-replace")]
    [InlineData("unlink-clear")]
    [InlineData("unlink-delete")]
    [InlineData("insert-sync")]
    [InlineData("insert-replace")]
    public async Task Original_reference_sync_only_reconciles_the_persisted_authorized_file_field(
        string mode, string displayName = "document.txt", string contentType = "", string? allowedExtension = null)
    {
        const long recordId = 9007199254740993;
        const long fileId = 9007199254740994;
        const long storeId = 9007199254740995;
        const long firstReference = 81;
        const long secondReference = 82;
        var account = mode.StartsWith("account-", StringComparison.Ordinal);
        var bulk = mode.StartsWith("bulk-", StringComparison.Ordinal);
        var unlink = mode.StartsWith("unlink-", StringComparison.Ordinal);
        var rejectInsertInitially = mode.StartsWith("insert-", StringComparison.Ordinal);
        var deleting = mode == "unlink-delete";
        long[] selected = bulk ? Enumerable.Range(0, 125).Reverse().Select(offset => fileId + offset).ToArray()
            : rejectInsertInitially ? [fileId, fileId + 1]
            : mode is "unlink-clear" or "unlink-delete" ? [] : [fileId];
        var stringIds = selected.Select(value => value.ToString(CultureInfo.InvariantCulture)).ToArray();
        var stored = JsonSerializer.Serialize(stringIds);
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables =
            [
                new() { Id = "10", TableName = "sync_record" },
                new() { Id = "40", TableName = "yz_file_ref" },
                new() { Id = "50", TableName = "yz_file_library" }
            ],
            ConfigPages = [new() { Id = "20", ConfigTableId = "10", YzAdminTypeId = "3", WhereSql = "yz_project_id=@current_yz_project_id AND status=1" }],
            YzAdminTypes = [new() { Id = "3" }],
            ConfigColumns =
            [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "12", ConfigTableId = "10", ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "13", ConfigTableId = "10", ColumnName = "status", LogicalType = "int32" },
                new() { Id = "14", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "string",
                    ControlKind = "FileLibrary", ControlDetail = """{"accessMode":"PUBLIC","maxCount":2,"allowedExtensions":[".txt"]}""" }
            ],
            ConfigPageColumns = [new() { Id = "21", ConfigPageId = "20", ConfigColumnId = "14" }]
        };
        if (bulk)
        {
            var field = catalog.ConfigColumns.Single(column => column.Id == "14");
            field.LogicalType = "text";
            field.ControlDetail = JsonSerializer.Serialize(new { accessMode = "PUBLIC", maxCount = mode == "bulk-limit" ? 124 : 125 });
        }
        if (allowedExtension is not null)
            catalog.ConfigColumns.Single(column => column.Id == "14").ControlDetail =
                JsonSerializer.Serialize(new { accessMode = "PUBLIC", extensions = new[] { allowedExtension } });
        static void AddColumns(MetadataCatalog catalog, string tableId, params string[] names)
        {
            for (var i = 0; i < names.Length; i++)
                catalog.ConfigColumns.Add(new() { Id = tableId + (i + 1).ToString(), ConfigTableId = tableId, ColumnName = names[i],
                    LogicalType = names[i] switch
                    {
                        "insert_time" or "delete_no" => "datetime",
                        "field_name" or "status" or "name" or "access_mode" or "content_type" => "string",
                        _ => "int64"
                    } });
        }
        AddColumns(catalog, "40", "id", "file_id", "page_id", "record_id", "field_name", "yz_project_id", "insert_time", "insert_manager_id", "delete_no");
        AddColumns(catalog, "50", "id", "yz_project_id", "status", "name", "size", "access_mode", "owner_id", "delete_no", "content_type");
        if (deleting)
        {
            catalog.ConfigPages[0].IsDelete = 1;
            catalog.ConfigColumns.Add(new() { Id = "16", ConfigTableId = "10", ColumnName = "delete_no", LogicalType = "datetime" });
        }
        if (mode == "legacy-disabled") catalog.ConfigPages[0].Extra["isUpdate"] = System.Text.Json.JsonSerializer.SerializeToElement(0);
        if (mode is "explicit-shown" or "explicit-hidden" or "explicit-hidden-standard")
        {
            var link = Assert.Single(catalog.ConfigPageColumns);
            link.IsEdit = mode == "explicit-shown" ? 0 : 1;
            link.Extra["isInEdit"] = System.Text.Json.JsonSerializer.SerializeToElement(mode == "explicit-shown");
        }
        if (mode is "exact-allowed" or "exact-denied")
        {
            catalog.ConfigPages[0].Extra["exactDataManageMatchField"] = System.Text.Json.JsonSerializer.SerializeToElement("status");
            catalog.YzAdminTypes[0].Extra["exactDataManageMatchField"] = System.Text.Json.JsonSerializer.SerializeToElement("department_id");
        }
        if (account)
        {
            catalog.ConfigPages[0].WhereSql += " AND store_id=@current_store_id";
            catalog.ConfigColumns.Add(new() { Id = "15", ConfigTableId = "10", ColumnName = "store_id", LogicalType = "int64" });
        }

        var provider = new Provider();
        var options = new DatabaseOptions { ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused", ExpectedDatabase = "offline" };
        using var session = new DatabaseSession(options, null, provider);
        var authorization = new ReferenceSyncAuthorization(mode == "exact-allowed",
            account && mode != "account-missing" ? storeId : null, deleting ? "delete" : "update");
        var store = new SqlRowStore(session, catalog);
        var registry = new FileMetadataContext([catalog]);
        var ids = new SnowflakeIdGenerator(29);
        var files = new FileLibraryService(store, registry, ids, authorization, new FileLibraryOptions());
        var mutations = new List<string>();
        var filters = new List<DbCommand>();
        var locked = new List<long>();
        var inserted = new List<long>();
        var removedReferences = new List<long>();
        var rejectUnlink = unlink;
        var rejectInsert = rejectInsertInitially;
        var deletedAt = BusinessCalendar.Now;
        var requests = new FileReferenceSyncRequest("20", "10", "14", "sync_record", recordId.ToString(), null,
            mode == "wrong-field" ? "other_field" : "attachments", mode == "wrong-values" ? ["1"] : stringIds);

        provider.Read = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            var sql = command.CommandText;
            if (sql.Contains("FROM `sync_record`", StringComparison.Ordinal))
            {
                var table = new DataTable();
                table.Columns.Add("id", typeof(long)); table.Columns.Add("yz_project_id", typeof(long));
                table.Columns.Add("attachments", typeof(string)); table.Columns.Add("status", typeof(int));
                if (deleting)
                {
                    table.Columns.Add("delete_no", typeof(DateTime));
                    table.Rows.Add(recordId, 1L, "[\"91\",\"92\"]", 1, deletedAt);
                    return table.CreateDataReader();
                }
                if (account)
                {
                    table.Columns.Add("store_id", typeof(long));
                    filters.Add(command);
                    var actualStore = mode == "account-mismatch" ? storeId + 1 : storeId;
                    var accountParameter = command.Parameters.Cast<DbParameter>()
                        .SingleOrDefault(parameter => parameter.ParameterName.StartsWith("file_account_", StringComparison.Ordinal));
                    // 模拟已经离开列表筛选的行，按生成命令的真实账号参数查询。
                    if (accountParameter is null || Equals(accountParameter.Value, actualStore))
                        table.Rows.Add(recordId, 1L, stored, 2, actualStore);
                    return table.CreateDataReader();
                }
                if (sql.Contains("file_page", StringComparison.Ordinal)) filters.Add(command);
                if (mode != "missing-scope" || !sql.Contains("file_page", StringComparison.Ordinal))
                    table.Rows.Add(recordId, 1L, stored, 1);
                return table.CreateDataReader();
            }
            if (sql.Contains("FROM `yz_file_library`", StringComparison.Ordinal))
            {
                var table = new DataTable();
                table.Columns.Add("id", typeof(long)); table.Columns.Add("yz_project_id", typeof(long));
                table.Columns.Add("status", typeof(string)); table.Columns.Add("name", typeof(string));
                table.Columns.Add("size", typeof(long)); table.Columns.Add("access_mode", typeof(string));
                table.Columns.Add("content_type", typeof(string));
                var requestedId = Convert.ToInt64(command.Parameters["p0"].Value);
                locked.Add(requestedId);
                var project = mode == "bulk-foreign" && requestedId == selected[0] ? 2L : 1L;
                table.Rows.Add(requestedId, project, "ready", displayName, 3L, "PUBLIC", contentType);
                return table.CreateDataReader();
            }
            Assert.Contains("FROM `yz_file_ref`", sql);
            var references = new DataTable();
            if (unlink || rejectInsertInitially)
            {
                references.Columns.Add("id", typeof(long));
                references.Columns.Add("page_id", typeof(long));
                references.Columns.Add("field_name", typeof(string));
                references.Rows.Add(firstReference, 20L, "attachments");
                references.Rows.Add(secondReference, 20L, "attachments");
            }
            return references.CreateDataReader();
        };
        provider.Write = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            mutations.Add(command.CommandText);
            if (command.CommandText.StartsWith("UPDATE `yz_file_ref`", StringComparison.Ordinal))
            {
                var id = Convert.ToInt64(command.Parameters["record_id"].Value, CultureInfo.InvariantCulture);
                removedReferences.Add(id);
                if (rejectUnlink && id == secondReference && mode == "unlink-driver-sync")
                    throw new FileWriteDbException("合成后续引用写入故障");
                return rejectUnlink && id == secondReference ? 0 : 1;
            }
            if (command.CommandText.StartsWith("UPDATE `sync_record`", StringComparison.Ordinal)) return 1;
            var insertedId = Convert.ToInt64(command.Parameters["p1"].Value);
            inserted.Add(insertedId);
            Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, recordId));
            return rejectInsert && insertedId == selected[^1] ? 0 : 1;
        };

        if (unlink || rejectInsertInitially)
        {
            var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(files, registry, authorization));
            var originalSync = mode.EndsWith("-sync", StringComparison.Ordinal);
            if (mode == "unlink-driver-sync")
            {
                var failure = await controller.SyncReferences(requests, default);
                Assert.Equal(500, failure.Code);
                Assert.Equal("文件操作失败，请稍后重试", failure.Msg);
            }
            else
            {
                var failure = await Assert.ThrowsAsync<BusinessRuleException>(ApplyAsync);
                Assert.Equal("文件操作失败，请稍后重试", failure.Message);
            }
            Assert.Equal(new[] { firstReference, secondReference }, removedReferences);
            Assert.Equal(rejectInsertInitially ? selected : [], inserted);
            Assert.Equal(2 + (originalSync ? 0 : 1) + (rejectInsertInitially ? selected.Length : 0), mutations.Count);
            if (!originalSync) Assert.StartsWith("UPDATE `sync_record`", mutations[0]);
            Assert.Equal(1, provider.Last!.Rollbacks);
            Assert.Equal(0, provider.Last.Commits);

            rejectUnlink = false;
            rejectInsert = false;
            removedReferences.Clear();
            inserted.Clear();
            await ApplyAsync();
            Assert.Equal(new[] { firstReference, secondReference }, removedReferences);
            Assert.Equal(selected, inserted);
            Assert.Equal(0, provider.Last!.Rollbacks);
            Assert.Equal(1, provider.Last.Commits);
            return;

            async Task ApplyAsync()
            {
                if (originalSync) Assert.Equal(200, (await controller.SyncReferences(requests, default)).Code);
                else await ObserveStandardAsync();
            }
        }

        if (account)
        {
            if (mode == "account-allowed")
            {
                await ObserveStandardAsync();
                Assert.Single(mutations);
                Assert.Equal(1, provider.Last!.Commits);
            }
            else
            {
                await Assert.ThrowsAsync<UnauthorizedAccessException>(ObserveStandardAsync);
                Assert.Empty(mutations);
                Assert.Empty(locked);
                Assert.Equal(1, provider.Last!.Rollbacks);
            }
            if (mode == "account-missing") Assert.Empty(filters);
            else
            {
                var command = Assert.Single(filters);
                Assert.Contains("`store_id`=@file_account_",command.CommandText);
                Assert.DoesNotContain("`status`=",command.CommandText);
                Assert.Contains("FOR UPDATE",command.CommandText);
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,storeId));
            }
            Assert.Contains("update",authorization.Operations);
            return;
        }
        if (mode is "allowed" or "exact-allowed" or "explicit-shown" or "bulk-sync" or "bulk-standard" or "rename-standard")
        {
            if (mode is "bulk-standard" or "rename-standard") await ObserveStandardAsync();
            else await files.SynchronizeReferencesAsync(requests);
            Assert.Equal(selected.Length, mutations.Count);
            Assert.All(mutations, sql => Assert.Contains("INSERT INTO `yz_file_ref`", sql));
            Assert.Equal(selected, inserted);
            Assert.Equal(selected.Order(), locked);
            Assert.Equal(1, provider.Last!.Commits);
        }
        else if (mode == "explicit-hidden-standard")
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(ObserveStandardAsync);
            Assert.Contains("update", authorization.Operations);
            Assert.Equal(1, provider.Last!.Rollbacks);
            Assert.Empty(mutations);
            Assert.Empty(filters);
        }
        else if (mode == "bulk-limit")
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(ObserveStandardAsync);
            Assert.Equal("文件数量超过控件上限。", error.Message);
            Assert.Empty(locked);
            Assert.Empty(mutations);
            Assert.Equal(1, provider.Last!.Rollbacks);
        }
        else if (mode == "bulk-foreign")
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => files.SynchronizeReferencesAsync(requests));
            Assert.Equal(selected.Order(), locked);
            Assert.Empty(mutations);
            Assert.Equal(1, provider.Last!.Rollbacks);
        }
        else if (mode == "file-type-denied")
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => files.SynchronizeReferencesAsync(requests));
            Assert.Equal("文件不符合当前控件的访问级别、大小或扩展名规则。", error.Message);
            Assert.Empty(mutations);
            Assert.Equal(1, provider.Last!.Rollbacks);
        }
        else
        {
            var failure = await Record.ExceptionAsync(() => files.SynchronizeReferencesAsync(requests));
            Assert.NotNull(failure);
            Assert.Empty(mutations);
        }
        if (mode is "wrong-field" or "legacy-disabled" or "explicit-hidden") Assert.Equal(0, provider.Connections);
        else if (mode == "exact-denied")
        {
            Assert.Empty(filters);
            Assert.Equal(1, provider.Last!.Rollbacks);
        }
        else if (mode is not ("explicit-hidden-standard" or "bulk-standard" or "bulk-limit" or "rename-standard"))
        {
            var scopeCommand = Assert.Single(filters);
            Assert.Contains("FOR UPDATE", scopeCommand.CommandText);
            Assert.Contains("update", authorization.Operations);
            if (mode == "exact-allowed") Assert.Contains("`status` IN (@exact_0)", scopeCommand.CommandText);
        }
        Assert.Equal(mode is "exact-allowed" or "exact-denied" ? 1 : 0, authorization.ExactCalls);

        // 标准 Service 在观察器拒绝时回滚业务写入和引用。
        Task ObserveStandardAsync() => session.InTransactionAsync(async () =>
        {
            var observer = new FileReferenceMutationObserver(store, registry, authorization, ids);
            var values = deleting ? new Dictionary<string, object?> { ["delete_no"] = deletedAt }
                : new Dictionary<string, object?> { ["attachments"] = selected };
            if (unlink || rejectInsertInitially)
            {
                // 模拟已执行的生成实体更新，要求后续引用写入失败使同一个事务回滚。
                var persisted = deleting ? values : new Dictionary<string, object?> { ["attachments"] = stored };
                Assert.Equal(1, await store.UpdateAsync("sync_record", recordId, persisted));
            }
            var context = new RecordMutationContext("20", "sync_record", recordId, "1",
                values, deleting, session.CurrentTransaction!)
                { AuthorizationOperation = deleting ? RecordMutationOperation.Delete : RecordMutationOperation.Update };
            await observer.BeforeCommitAsync(context);
            return true;
        });
    }

    /// <summary>保存或原引用同步保留同表其他页已授权的同一附件，并解除实际移除的文件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saving_attachments_preserves_live_references_from_other_pages(bool originalSync)
    {
        const long recordId = 9007199254740993L;
        const long keptFile = 9007199254740994L;
        const long removedFile = 9007199254740995L;
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables = [new() { Id = "10", TableName = "shared_record" }],
            ConfigPages =
            [
                new() { Id = "20", ConfigTableId = "10", YzAdminTypeId = "3" },
                new() { Id = "21", ConfigTableId = "10", YzAdminTypeId = "3", IsSave = 0 },
                new() { Id = "22", ConfigTableId = "10", YzAdminTypeId = "3", IsSave = 0 }
            ],
            YzAdminTypes = [new() { Id = "3" }],
            ConfigColumns =
            [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "12", ConfigTableId = "10", ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "13", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "text",
                    ControlKind = "FileLibrary", ControlDetail = """{"accessMode":"PROTECTED","maxCount":2,"extensions":[".txt"]}""" }
            ],
            ConfigPageColumns =
            [
                new() { Id = "2013", ConfigPageId = "20", ConfigColumnId = "13" },
                new() { Id = "2113", ConfigPageId = "21", ConfigColumnId = "13", IsEdit = 0 },
                new() { Id = "2213", ConfigPageId = "22", ConfigColumnId = "13", IsEdit = 0 }
            ]
        };
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(
            Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json")), JsonDefaults.Options)!;
        var references = new Dictionary<long, (long File, long Page)>
        {
            [81] = (keptFile, 20L), [82] = (keptFile, 21L),
            [83] = (removedFile, 20L), [84] = (removedFile, 21L)
        };
        var persisted = JsonSerializer.Serialize(new[] { keptFile, removedFile });
        var chosen = new[] { keptFile.ToString(CultureInfo.InvariantCulture) };
        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var store = new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure));
        var registry = new FileMetadataContext([catalog]);
        var ids = new SnowflakeIdGenerator(29);
        var editor = new JoinedFileAuthorization(new(12, "编辑者", false, "1", "3"), true, pageId: "20");
        var editingService = new FileLibraryService(store, registry, ids, editor, new());
        var reader = Reader("21");
        var readerWithoutReference = Reader("22");
        provider.Read = command =>
        {
            var sql = command.CommandText;
            if (sql.Contains("FROM `shared_record`", StringComparison.Ordinal))
                return Row(("id", recordId), ("yz_project_id", 1L), ("attachments", persisted));
            if (sql.Contains("FROM `yz_file_library`", StringComparison.Ordinal))
                return Row(("id", Key(command, "p0")), ("yz_project_id", 1L), ("status", "ready"),
                    ("name", "sample.txt"), ("size", 3L), ("owner_id", 7L), ("access_mode", "PROTECTED"));

            Assert.Contains("FROM `yz_file_ref`", sql);
            var matches = sql.Contains("`page_id` IN (", StringComparison.Ordinal)
                ? references.Where(reference => command.Parameters.Cast<DbParameter>().Skip(2)
                    .Any(parameter => Equals(parameter.Value, reference.Value.Page)))
                : references.Where(reference => reference.Value == (Key(command, "p0"), Key(command, "p1")));
            var rows = new DataTable();
            rows.Columns.Add("id", typeof(long)); rows.Columns.Add("file_id", typeof(long));
            rows.Columns.Add("page_id", typeof(long)); rows.Columns.Add("record_id", typeof(long));
            rows.Columns.Add("field_name", typeof(string));
            foreach (var (id, (file, pageId)) in matches) rows.Rows.Add(id, file, pageId, recordId, "attachments");
            return rows.CreateDataReader();
        };
        provider.Write = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            if (command.CommandText.StartsWith("UPDATE `shared_record`", StringComparison.Ordinal))
                persisted = Assert.IsType<string>(command.Parameters["p0"].Value);
            else if (command.CommandText.StartsWith("UPDATE `yz_file_ref`", StringComparison.Ordinal))
                Assert.True(references.Remove(Key(command, "record_id")));
            else
            {
                Assert.StartsWith("INSERT INTO `yz_file_ref`", command.CommandText);
                var columns = command.CommandText.Split('(', ')')[1].Split(',');
                long InsertedKey(string name) => Key(command, "p" + Array.IndexOf(columns, $"`{name}`"));
                references.Add(InsertedKey("id"), (InsertedKey("file_id"), InsertedKey("page_id")));
            }
            return 1;
        };

        Assert.Equal(keptFile, (await reader.ResolveAsync(keptFile)).FileId);
        Assert.Equal(removedFile, (await reader.ResolveAsync(removedFile)).FileId);
        if (originalSync)
        {
            persisted = JsonSerializer.Serialize(chosen);
            var controller = new FileLibraryController(new SingleDatabaseFileLibraryResolver(editingService, registry, editor));
            var request = new FileReferenceSyncRequest("20", "10", "13", "shared_record",
                recordId.ToString(CultureInfo.InvariantCulture), null, "attachments", chosen);
            Assert.Equal(200, (await controller.SyncReferences(request, default)).Code);
        }
        else
        {
            await session.InTransactionAsync(async () =>
            {
                var changes = new Dictionary<string, object?> { ["attachments"] = JsonSerializer.Serialize(chosen) };
                Assert.Equal(1, await store.UpdateAsync("shared_record", recordId, changes));
                var observer = new FileReferenceMutationObserver(store, registry, editor, ids);
                await observer.BeforeCommitAsync(new("20", "shared_record", recordId, "1", changes, false, session.CurrentTransaction!));
                return true;
            });
        }
        Assert.Equal(1, provider.Last!.Commits);
        Assert.Equal(keptFile, (await reader.ResolveAsync(keptFile)).FileId);
        await Assert.ThrowsAsync<AuthenticatedFileReadDeniedException>(() => reader.ResolveAsync(removedFile));
        await Assert.ThrowsAsync<AuthenticatedFileReadDeniedException>(() => readerWithoutReference.ResolveAsync(keptFile));
        Assert.Equal((keptFile, 21L), references[82]);
        Assert.Equal(new[] { (keptFile, 20L), (keptFile, 21L) }, references.Values.OrderBy(reference => reference.Page));

        FileLibraryService Reader(string page) => new(store, registry, ids,
            new JoinedFileAuthorization(new(13, "只读者", false, "1", "3"), true, pageId: page), new());
        static long Key(DbCommand command, string name) => Assert.IsType<long>(command.Parameters[name].Value);
    }

    /// <summary>隐藏空附件只查同一业务表各页的活动引用，其他表的相同记录号不影响保存。</summary>
    [Theory]
    [InlineData(30L, false)]
    [InlineData(20L, false)]
    [InlineData(21L, false)]
    [InlineData(30L, true)]
    public async Task Hidden_empty_attachment_checks_only_its_table_pages(long referencedPage, bool manyPages)
    {
        const long recordId = 9007199254740993L;
        const long fileId = 9007199254740994L;
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables = [new() { Id = "10", TableName = "source_record" }, new() { Id = "15", TableName = "other_record" }],
            ConfigPages =
            [
                new() { Id = "20", ConfigTableId = "10", YzAdminTypeId = "3" },
                new() { Id = "21", ConfigTableId = "10", YzAdminTypeId = "3" },
                new() { Id = "030", ConfigTableId = "10", YzAdminTypeId = "3" },
                new() { Id = "30", ConfigTableId = "15", YzAdminTypeId = "3" }
            ],
            YzAdminTypes = [new() { Id = "3" }],
            ConfigColumns =
            [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "12", ConfigTableId = "10", ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "13", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "string", ControlKind = "FileLibrary" },
                new() { Id = "14", ConfigTableId = "10", ColumnName = "public_files", LogicalType = "string", ControlKind = "FileLibrary",
                    ControlDetail = """{"accessMode":"PUBLIC","allowedExtensions":[".txt"]}""" },
                new() { Id = "121", ConfigTableId = "15", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "122", ConfigTableId = "15", ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "123", ConfigTableId = "15", ColumnName = "attachments", LogicalType = "string", ControlKind = "FileLibrary" }
            ],
            ConfigPageColumns =
            [
                new() { Id = "2013", ConfigPageId = "20", ConfigColumnId = "13", IsEdit = 0 },
                new() { Id = "2014", ConfigPageId = "20", ConfigColumnId = "14", IsEdit = 1 },
                new() { Id = "2113", ConfigPageId = "21", ConfigColumnId = "13", IsEdit = 1 },
                new() { Id = "3013", ConfigPageId = "30", ConfigColumnId = "123", IsEdit = 1 }
            ]
        };
        if (manyPages)
            catalog.ConfigPages.AddRange(Enumerable.Range(2000, 1000).Select(id => new PageMetadata
                { Id = id.ToString(CultureInfo.InvariantCulture), ConfigTableId = "10", YzAdminTypeId = "3" }));
        var infrastructure = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(
            Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var store = new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure));
        var observer = new FileReferenceMutationObserver(store, new FileMetadataContext([catalog]),
            new ReferenceSyncAuthorization(false, action: "create"), new SnowflakeIdGenerator(29));
        var queriedPages = new List<long[]>();
        var writes = new List<string>();
        var files = JsonSerializer.Serialize(new[] { fileId.ToString(CultureInfo.InvariantCulture) });

        provider.Read = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            Assert.EndsWith("FOR UPDATE", command.CommandText);
            if (command.CommandText.Contains("FROM `source_record`", StringComparison.Ordinal))
                return Row(("id", recordId), ("yz_project_id", 1L), ("attachments", null), ("public_files", files));
            if (command.CommandText.Contains("FROM `yz_file_library`", StringComparison.Ordinal))
                return Row(("id", fileId), ("yz_project_id", 1L), ("status", "ready"), ("name", "sample.txt"),
                    ("size", 3L), ("access_mode", "PUBLIC"));

            Assert.Contains("FROM `yz_file_ref`", command.CommandText);
            Assert.Equal(recordId, command.Parameters["p0"].Value);
            Assert.Equal(1L, command.Parameters["p1"].Value);
            if (command.CommandText.Contains("`page_id` IN (", StringComparison.Ordinal))
            {
                var ids = command.Parameters.Cast<DbParameter>().Skip(2).Select(parameter => Assert.IsType<long>(parameter.Value)).ToArray();
                queriedPages.Add(ids);
                if (!ids.Contains(referencedPage)) return new DataTable().CreateDataReader();
            }
            return Row(("id", 81L), ("record_id", recordId), ("page_id", referencedPage), ("field_name", "attachments"));
        };
        provider.Write = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            writes.Add(command.CommandText);
            return 1;
        };
        Task<bool> Save() => session.InTransactionAsync(async () =>
        {
            var fields = new Dictionary<string, object?> { ["id"] = recordId, ["yz_project_id"] = 1L,
                ["attachments"] = null, ["public_files"] = files };
            await store.InsertAsync("source_record", fields);
            await observer.BeforeCommitAsync(new("20", "source_record", recordId, "1", fields, false,
                session.CurrentTransaction!, IsCreate: true));
            return true;
        });

        if (referencedPage == 30)
        {
            Assert.True(await Save());
            Assert.Equal(1, provider.Last!.Commits);
            Assert.Equal(0, provider.Last.Rollbacks);
            Assert.Collection(writes, sql => Assert.StartsWith("INSERT INTO `source_record`", sql),
                sql => Assert.StartsWith("INSERT INTO `yz_file_ref`", sql));
        }
        else
        {
            var rejected = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Save());
            Assert.Contains("隐藏文件字段已有引用", rejected.Message);
            Assert.Equal(0, provider.Last!.Commits);
            Assert.Equal(1, provider.Last.Rollbacks);
            Assert.StartsWith("INSERT INTO `source_record`", Assert.Single(writes));
        }
        Assert.Equal(manyPages ? 2 : 1, queriedPages.Count);
        Assert.DoesNotContain(30L, queriedPages.SelectMany(ids => ids));
        Assert.Equal(manyPages ? 1002 : 2, queriedPages.SelectMany(ids => ids).Distinct().Count());
        Assert.Contains(20L, queriedPages.SelectMany(ids => ids));
        Assert.Contains(21L, queriedPages.SelectMany(ids => ids));
    }

    /// <summary>保护文件读取和原引用同步核对同一个实际存储父键，文本父键必须逐字对应真实父记录。</summary>
    [Theory]
    [InlineData("string", false, "identity")]
    [InlineData("text", false, "identity")]
    [InlineData("varchar", false, "identity")]
    [InlineData("string", true, "identity")]
    [InlineData("int64", false, "identity")]
    [InlineData("string", false, "current")]
    [InlineData("int64", false, "snapshot")]
    [InlineData("string", false, "nested-snapshot")]
    public async Task File_read_and_reference_sync_share_project_parent_identity(string type, bool noncanonical, string mode)
    {
        const long parentId = 9007199254740993;
        const long recordId = 71;
        const long fileId = 81;
        var parentText = parentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var storedParent = noncanonical ? "0" + parentText : parentText;
        var catalog = new MetadataCatalog
        {
            YzProjectId = "1",
            ConfigTables =
            [
                new() { Id = "10", TableName = "child_record" },
                new() { Id = "30", TableName = "parent_record" }
            ],
            ConfigPages = [new() { Id = "20", ConfigTableId = "10", YzAdminTypeId = "3", WhereSql = "parent_id=@parentId AND yz_project_id=@current_yz_project_id" }],
            YzAdminTypes = [new() { Id = "3" }],
            ConfigColumns =
            [
                new() { Id = "11", ConfigTableId = "10", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "12", ConfigTableId = "10", ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = "13", ConfigTableId = "10", ColumnName = "parent_id", LogicalType = type, LinkConfigTableId = "30" },
                new() { Id = "14", ConfigTableId = "10", ColumnName = "attachments", LogicalType = "string",
                    ControlKind = "FileLibrary", ControlDetail = """{"accessMode":"PROTECTED","maxCount":2,"allowedExtensions":[".txt"]}""" },
                new() { Id = "31", ConfigTableId = "30", ColumnName = "id", LogicalType = "int64" },
                new() { Id = "32", ConfigTableId = "30", ColumnName = "yz_project_id", LogicalType = "int64" }
            ],
            ConfigPageColumns = [new() { Id = "21", ConfigPageId = "20", ConfigColumnId = "14" }]
        };
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json");
        var infrastructure = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(source),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var registry = new FileMetadataContext([catalog]);
        var provider = new Provider();
        using var session = new DatabaseSession(new()
        {
            ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused"
        }, null, provider);
        var store = new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(catalog, infrastructure));
        var authorization = new ReferenceSyncAuthorization(false);
        var files = new FileLibraryService(store, registry, new SnowflakeIdGenerator(29), authorization, new FileLibraryOptions());
        var synchronizing = false;
        var writes = 0;
        var parentChecks = 0;
        var authorizationReadCount = 0;
        DbTransaction? authorizationTransaction = null;
        void AssertAuthorizationRead(DbCommand command)
        {
            if (mode == "identity" || synchronizing) return;
            Assert.Equal(mode == "current", command.CommandText.EndsWith("FOR UPDATE", StringComparison.Ordinal));
            Assert.NotNull(command.Transaction);
            authorizationTransaction ??= command.Transaction;
            Assert.Same(authorizationTransaction, command.Transaction);
            authorizationReadCount++;
        }
        provider.Scalar = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            if (command.CommandText.Contains("FROM `yz_file_ref`", StringComparison.Ordinal))
            {
                Assert.True(synchronizing);
                Assert.Equal(fileId, command.Parameters["history_file"].Value);
                return null;
            }
            Assert.Contains("FROM `parent_record`", command.CommandText);
            Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, parentId));
            Assert.Contains(command.Parameters.Cast<DbParameter>(), parameter => Equals(parameter.Value, 1L));
            AssertAuthorizationRead(command);
            if (mode == "identity" || synchronizing)
                Assert.Equal(synchronizing, command.CommandText.EndsWith("FOR UPDATE", StringComparison.Ordinal));
            parentChecks++;
            return parentId;
        };
        provider.Read = command =>
        {
            var data = new DataTable();
            var sql = command.CommandText;
            AssertAuthorizationRead(command);
            if (sql.Contains("FROM `child_record`", StringComparison.Ordinal))
            {
                data.Columns.Add("id", typeof(long));
                data.Columns.Add("yz_project_id", typeof(long));
                data.Columns.Add("parent_id", type == "int64" ? typeof(long) : typeof(string));
                data.Columns.Add("attachments", typeof(string));
                data.Rows.Add(recordId, 1L, type == "int64" ? (object)parentId : storedParent, "[\"81\"]");
            }
            else if (sql.Contains("FROM `yz_file_library`", StringComparison.Ordinal))
            {
                data.Columns.Add("id", typeof(long));
                data.Columns.Add("yz_project_id", typeof(long));
                data.Columns.Add("status", typeof(string));
                data.Columns.Add("name", typeof(string));
                data.Columns.Add("size", typeof(long));
                data.Columns.Add("access_mode", typeof(string));
                data.Columns.Add("owner_id", typeof(long));
                data.Rows.Add(fileId, 1L, "ready", "sample.txt", 3L, "PROTECTED", 2L);
            }
            else
            {
                Assert.Contains("FROM `yz_file_ref`", sql);
                data.Columns.Add("record_id", typeof(long));
                data.Columns.Add("field_name", typeof(string));
                if (!synchronizing) data.Rows.Add(recordId, "attachments");
            }
            return data.CreateDataReader();
        };
        provider.Write = command =>
        {
            Assert.Contains("INSERT INTO `yz_file_ref`", command.CommandText);
            Assert.Same(session.CurrentTransaction, command.Transaction);
            writes++;
            return 1;
        };

        Task<bool> CanRead() => FileReferenceReadAuthorization.CanReadAsync(store, registry, authorization, fileId,
            authorization.RequireActor(), default);
        var canRead = mode switch
        {
            "current" => await session.InTransactionAsync(CanRead),
            "nested-snapshot" => await session.InReadSnapshotAsync(CanRead),
            _ => await CanRead()
        };
        if (mode != "identity") Assert.Equal(3, authorizationReadCount);
        synchronizing = true;
        var request = new FileReferenceSyncRequest("20", "10", "14", "child_record", "71", parentText, "attachments", ["81"]);
        if (noncanonical)
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => files.SynchronizeReferencesAsync(request));
        else
            await files.SynchronizeReferencesAsync(request);

        Assert.Equal(!noncanonical, canRead);
        Assert.Equal(noncanonical ? 0 : 2, parentChecks);
        Assert.Equal(noncanonical ? 0 : 1, writes);
        Assert.Equal(noncanonical ? 1 : 0, provider.Last!.Rollbacks);
    }

    /// <summary>普通附件沿用账号目标范围，并让引用与业务行位于同一快照或写事务。</summary>
    [Theory]
    [InlineData("snapshot",false)]
    [InlineData("current",false)]
    [InlineData("missing-store",false)]
    [InlineData("unrestricted-update",false)]
    [InlineData("snapshot",true)]
    [InlineData("current",true)]
    [InlineData("missing-store",true)]
    public async Task Ordinary_file_uses_published_join_scope_for_reference_access(string mode,bool textForeignKey)
    {
        const long recordId=9007199254740993;
        const long fileId=9007199254740994;
        var catalog=FileSharedCrossParentScopeTests.JoinedExactCatalog(true,"unparented");
        if(textForeignKey)
        {
            var foreign=catalog.ConfigColumns.Single(column=>column.Id=="19");
            foreign.LogicalType="string";
            foreign.LinkConfigTableId="";
        }
        catalog.ConfigTables.Add(new(){Id="80",TableName="yz_file_ref",YzProjectId="1"});
        var ordinal=0;
        foreach(var name in new[]{"id","yz_project_id","file_id","page_id","record_id","field_name"})
            catalog.ConfigColumns.Add(new(){Id="8_"+(++ordinal),ConfigTableId="80",YzProjectId="1",
                ColumnName=name,LogicalType=name=="field_name"?"string":"int64"});

        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id=="102");
        var entity=frozen.ConfigTables.Single(item=>item.Id==page.ConfigTableId);
        var physical=registry.PhysicalColumns(frozen,entity);
        var field=physical.Single(item=>item.ColumnName=="attachments");
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=mode is "snapshot" or "current"?21L:null};
        var authorization=new JoinedFileAuthorization(actor,mode=="unrestricted-update");
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,frozen);
        var recordReads=0;
        provider.Read=command=>
        {
            Assert.NotNull(command.Transaction);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var data=new DataTable();
            var sql=command.CommandText;
            if(sql.Contains("FROM `yz_file_ref`",StringComparison.Ordinal))
            {
                data.Columns.Add("record_id",typeof(long));
                data.Columns.Add("field_name",typeof(string));
                data.Rows.Add(recordId,"attachments");
                return data.CreateDataReader();
            }
            recordReads++;
            Assert.Contains("FROM `file_shared_source`",sql);
            Assert.DoesNotContain(" AS `branch_name`",sql);
            if(mode=="unrestricted-update")
            {
                Assert.DoesNotContain("JOIN",sql);
                Assert.EndsWith("FOR UPDATE",sql);
            }
            else
            {
                Assert.Contains("EXISTS (SELECT 1",sql);
                Assert.Contains(".`store_id`",sql);
                if(textForeignKey)
                    Assert.Matches(@"BINARY CAST\(r\d+\.`id` AS CHAR\)=BINARY b\.`branch_id`",sql);
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,21L));
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,"分组甲"));
                Assert.Equal(mode=="current",sql.Contains(" FOR SHARE)",StringComparison.Ordinal));
                Assert.Equal(mode=="current",sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            }
            data.Columns.Add("id",typeof(long));data.Columns.Add("yz_project_id",typeof(long));
            data.Columns.Add("attachments",typeof(string));
            data.Rows.Add(recordId,1L,"[\""+fileId+"\"]");
            return data.CreateDataReader();
        };

        Task<bool> CanRead()=>FileReferenceReadAuthorization.CanReadAsync(store,registry,authorization,fileId,actor,default);
        if(mode=="unrestricted-update")
        {
            await session.InTransactionAsync(async()=>
            {
                await FileReferenceReadAuthorization.RequireCurrentUpdateScopeAsync(store,registry,authorization,
                    frozen,entity,page,field,physical,registry.PageScope(frozen,page),recordId,actor,default);
                return true;
            });
        }
        else if(mode=="current")Assert.True(await session.InTransactionAsync(CanRead));
        else Assert.Equal(mode=="snapshot",await CanRead());

        Assert.Equal(mode=="missing-store"?0:1,recordReads);
        Assert.Equal(1,provider.Connections);
    }

    /// <summary>附件范围用实际字典页和来源页联接常量，快照及当前读均保留同一组查询条件。</summary>
    [Theory]
    [InlineData(false,false,true,true)]
    [InlineData(false,true,false,true)]
    [InlineData(true,false,false,true)]
    [InlineData(true,true,true,true)]
    [InlineData(false,false,true,false)]
    [InlineData(false,true,false,false)]
    [InlineData(true,false,false,false)]
    [InlineData(true,true,true,false)]
    [InlineData(false,false,true,false,"int64")]
    [InlineData(false,true,false,false,"string")]
    [InlineData(true,false,false,false,"int64")]
    [InlineData(true,true,true,false,"string")]
    public async Task File_page_uses_joined_dictionary_conditions(bool stored,bool locking,bool visible,bool parented,string? physicalType=null)
    {
        const long recordId=9007199254740993L;
        var catalog=JoinedConditionFileCatalog(stored);
        var source=catalog.ConfigPages.Single(item=>item.Id=="101");
        if(!parented)
            source.WhereSql="yz_project_id=@current_yz_project_id AND display_region='可下载'";
        if(physicalType is not null)
        {
            catalog.ConfigColumns.Add(new(){Id="185",ConfigTableId="1",ColumnName="owner_country_id",
                LogicalType=physicalType,LinkConfigTableId="2",YzProjectId="1"});
            source.WhereSql+=" AND owner_country_id=@parent_id";
        }
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id=="101");
        var scope=registry.PageScope(frozen,page);
        Assert.True(registry.NeedsFileReadSnapshot);
        Assert.Equal(parented?1:0,scope.Crosses.Count);
        if(physicalType is not null)
        {
            var parent=Assert.Single(scope.Parents);
            Assert.Equal("2",parent.Parent.Id);
            Assert.Equal("owner_country_id",parent.Source.ColumnName);
            Assert.Equal(physicalType,parent.Source.LogicalType);
        }
        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(scope.LogicalConditionPlan);
        var actor=new RuntimeActor(12,"测试",false,"1","3");
        Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
        actor=actor with{StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.NotNull(command.Transaction);
            Assert.Contains("`file_joined_scope_label`",command.CommandText);
            Assert.Contains(".`store_id`",command.CommandText);
            Assert.Contains(".`name`",command.CommandText);
            Assert.DoesNotContain("b.`display_region`",command.CommandText);
            Assert.Equal(locking,command.CommandText.Contains("FOR SHARE",StringComparison.Ordinal));
            if(!stored)Assert.Equal(locking,command.CommandText.Contains(" FOR SHARE)",StringComparison.Ordinal));
            foreach(var expected in new object[]{recordId,29L,"停用","可下载"})
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,expected)&&
                    command.CommandText.Contains(parameter.ParameterName,StringComparison.Ordinal));
            var data=new DataTable();
            data.Columns.Add("id",typeof(long));
            if(visible)data.Rows.Add(recordId);
            return data.CreateDataReader();
        };
        Task<bool> Read()=>FilePageScope.MatchesAsync(session,plan.BindAccount(actor),scope.Condition!.BindAccount(actor),
            recordId,actor.ProjectId,locking,default);
        Assert.Equal(visible,locking?await session.InTransactionAsync(Read):await session.InReadSnapshotAsync(Read));
        Assert.Equal(1,provider.Last?.Command?.Executions);
    }

    /// <summary>通过中间字典解析名称时，末级字典继续按中间字典的实际页面取范围。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_page_uses_each_published_scope_of_chained_dictionary_conditions(bool terminalStored)
    {
        var catalog=JoinedConditionFileCatalog(stored:false);
        var label=catalog.ConfigColumns.Single(column=>column.Id=="19");
        label.Extra["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("label_item.terminal_caption");
        catalog.ConfigTables.Add(new(){Id="6",TableName="file_joined_scope_terminal",IsRongyu=terminalStored?1:0,YzProjectId="1"});
        catalog.ConfigColumns.AddRange([
            new(){Id="505",ConfigTableId="5",ColumnName="terminal_id",LogicalType="int64",YzProjectId="1",
                ControlKind="List",LinkConfigTableId="6",ControlDetail="""{"tableId":"6","pageId":"601","nameField":"name"}""",
                Extra={["linkConfigPageId"]=System.Text.Json.JsonSerializer.SerializeToElement("601")}},
            new(){Id="506",ConfigTableId="5",ColumnName="terminal_caption",LogicalType="string",YzProjectId="1",
                Extra={["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("terminal.name")}},
            new(){Id="601",ConfigTableId="6",ColumnName="id",LogicalType="int64",YzProjectId="1",IsDbNotNull=1},
            new(){Id="602",ConfigTableId="6",ColumnName="name",LogicalType="string",YzProjectId="1"},
            new(){Id="603",ConfigTableId="6",ColumnName="yz_project_id",LogicalType="int64",YzProjectId="1"}
        ]);
        catalog.ConfigPages.Add(new(){Id="601",ConfigTableId="6",YzProjectId="1",YzAdminTypeId="3",
            WhereSql="yz_project_id=@current_yz_project_id AND name <> '末级停用'"});
        catalog.ConfigPageColumns.Add(new(){Id="f601602",ConfigPageId="601",ConfigColumnId="602",YzProjectId="1",IsShow=1});
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id=="101");
        var scope=registry.PageScope(frozen,page);
        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(scope.LogicalConditionPlan);
        var actor=new RuntimeActor(12,"测试",false,"1","3"){StoreId=29};

        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        provider.Read=command=>
        {
            var sql=command.CommandText;
            Assert.Contains("`file_joined_scope_label`",sql);
            Assert.Contains("`file_joined_scope_terminal`",sql);
            foreach(var expected in new[]{"停用","末级停用","可下载"})
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,expected)&&
                    sql.Contains(parameter.ParameterName,StringComparison.Ordinal));
            var expectedNestedLocks=terminalStored?1:2;
            Assert.Equal(expectedNestedLocks,System.Text.RegularExpressions.Regex.Matches(sql,@" FOR SHARE\)").Count);
            return new DataTable().CreateDataReader();
        };
        Assert.False(await session.InTransactionAsync(()=>FilePageScope.MatchesAsync(
            session,plan.BindAccount(actor),scope.Condition!.BindAccount(actor),97,actor.ProjectId,true,default)));
        Assert.Equal(1,provider.Last?.Command?.Executions);
    }

    /// <summary>业务关联的目标页条件由该页实际绑定求值，字典中间层和末级范围进入同一当前读。</summary>
    [Theory]
    [InlineData(false,false,true)]
    [InlineData(true,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    [InlineData(false,false,false)]
    [InlineData(true,true,false)]
    public async Task Business_lookup_locks_the_pages_used_by_dictionary_conditions(bool stored,bool explicitTarget,bool parented)
    {
        var catalog=JoinedConditionFileCatalog(stored);
        if(!parented)
            catalog.ConfigPages.Single(item=>item.Id=="101").WhereSql=
                "yz_project_id=@current_yz_project_id AND display_region='可下载'";
        catalog.ConfigTables.Add(new(){Id="7",TableName="file_joined_scope_order",IsRongyu=0,YzProjectId="1"});
        catalog.ConfigColumns.AddRange([
            new(){Id="71",ConfigTableId="7",ColumnName="id",LogicalType="int64",IsDbNotNull=1,YzProjectId="1"},
            new(){Id="72",ConfigTableId="7",ColumnName="yz_project_id",LogicalType="int64",YzProjectId="1"},
            new(){Id="73",ConfigTableId="7",ColumnName="country_id",LogicalType="string",LinkConfigTableId="2",YzProjectId="1"},
            new(){Id="74",ConfigTableId="7",ColumnName="document_id",LogicalType="int64",LinkConfigTableId="1",YzProjectId="1",
                ControlKind="List",ControlDetail="""{"tableId":"1","pageId":"101","nameField":"name"}""",
                Extra={["linkConfigPageId"]=System.Text.Json.JsonSerializer.SerializeToElement("101")}},
            new(){Id="75",ConfigTableId="7",ColumnName="document_name",LogicalType="string",YzProjectId="1",
                Extra={["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("document.name")}}
        ]);
        catalog.ConfigPages.Add(new(){Id="701",ConfigTableId="7",YzAdminTypeId="3",YzProjectId="1",
            WhereSql="yz_project_id=@current_yz_project_id AND country_id=@parent_id"});
        var binding=new Metarill.Data.Queries.NonRedundantSingleTargetScope("74","101",parented?"73":null)
        {
            SourcePageId="701",
            NestedTargets=explicitTarget?[new("18","501"){SourcePageId="101"}]:[]
        };
        var plan=Metarill.Data.Queries.NonRedundantReads.CompileProjectPage(catalog,"7",["id"],["document_name"],[],[binding]);
        var actor=new RuntimeActor(12,"测试",false,"1","3");
        Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
        var bound=plan.BindAccount(actor with{StoreId=29});

        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        provider.Read=command=>
        {
            var sql=command.CommandText;
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("`file_joined_scope_label`",sql);
            Assert.Contains(".`store_id`",sql);
            Assert.DoesNotContain(" AS `document_name`",sql);
            Assert.EndsWith("FOR SHARE",sql,StringComparison.Ordinal);
            Assert.Equal(stored?1:2,System.Text.RegularExpressions.Regex.Matches(sql,@" FOR SHARE\)").Count);
            foreach(var expected in new object[]{29L,"停用","可下载"})
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,expected)&&
                    sql.Contains(parameter.ParameterName,StringComparison.Ordinal));
            return new DataTable().CreateDataReader();
        };
        var reader=new Metarill.Data.Queries.NonRedundantReader(session);
        await session.InTransactionAsync(async()=>
        {
            var rows=await reader.CurrentRowsAsync(bound,[],[],1,projectId:actor.ProjectId);
            Assert.Empty(rows);
            return true;
        });
        Assert.Equal(1,provider.Last?.Command?.Executions);
    }

    /// <summary>精确匹配的冗余字典独立于附件页面常量，仍须按实际目标页限制账号和状态。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,true,false)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    public async Task File_exact_match_uses_published_stored_dictionary_scope(bool locking,bool textForeignKey,bool selection)
    {
        const long recordId=9007199254740993L;
        var catalog=JoinedConditionFileCatalog(stored:true);
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="18");
        if(textForeignKey)foreign.LogicalType="string";
        if(selection)
        {
            foreign.ControlKind="SelectPage";
            catalog.ConfigPages.Single(item=>item.Id=="501").Extra["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
        }
        var source=catalog.ConfigPages.Single(item=>item.Id=="101");
        source.WhereSql=source.WhereSql.Replace(" AND display_region='可下载'","",StringComparison.Ordinal);
        source.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("display_region");
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id==source.Id);
        var file=frozen.ConfigColumns.Single(item=>item.ConfigTableId==page.ConfigTableId&&item.ColumnName=="attachments");
        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(registry.DerivedExactPlan(frozen,page,file));
        var actor=new RuntimeActor(12,"测试",false,"1","3");
        Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
        actor=actor with{StoreId=29};

        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.NotNull(command.Transaction);
            var sql=command.CommandText;
            Assert.Contains("JOIN `file_joined_scope_label`",sql);
            if(textForeignKey)
                Assert.Matches(@"BINARY CAST\(r\d+\.`id` AS CHAR\)=BINARY b\.`label_item_id`",sql);
            Assert.Contains(".`store_id`",sql);
            Assert.DoesNotContain("AS `display_region`",sql);
            Assert.Equal(locking,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            foreach(var expected in new object[]{recordId,29L,"停用","授权名"})
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,expected)&&
                    sql.Contains(parameter.ParameterName,StringComparison.Ordinal));
            return new DataTable().CreateDataReader();
        };
        var bound=plan.BindAccount(actor);
        var reader=new Metarill.Data.Queries.NonRedundantReader(session);
        var filters=new Metarill.Data.Queries.FixedReadFilter[]{
            new("id",Metarill.Data.Queries.FixedReadComparison.Equal,recordId),
            new("display_region",Metarill.Data.Queries.FixedReadComparison.In,new object?[]{"授权名"})};
        async Task<bool> Verify()
        {
            var rows=locking?await reader.CurrentRowsAsync(bound,filters,[],1,projectId:actor.ProjectId):
                await reader.RowsAsync(bound,filters,[],1,projectId:actor.ProjectId);
            Assert.Empty(rows);
            return true;
        }
        if(locking)await session.InTransactionAsync(Verify);
        else await session.InReadSnapshotAsync(Verify);
        Assert.Equal(1,provider.Last?.Command?.Executions);
    }

    /// <summary>附件联接条件的别名必须落到非凭据终点。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void File_joined_dictionary_condition_rejects_credential_terminal(bool parented)
    {
        var catalog=JoinedConditionFileCatalog(stored:true);
        if(!parented)
            catalog.ConfigPages.Single(item=>item.Id=="101").WhereSql=
                "yz_project_id=@current_yz_project_id AND display_region='可下载'";
        catalog.ConfigColumns.Add(new(){Id="505",ConfigTableId="5",ColumnName="password",LogicalType="string",YzProjectId="1"});
        catalog.ConfigColumns.Single(column=>column.Id=="19").Extra["columnFullName"]=
            System.Text.Json.JsonSerializer.SerializeToElement("label_item.password");
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],catalog.ConfigPages[0]));
    }

    /// <summary>普通页列可以联接本表，只有目标页条件重新引用同一发布范围时才拒绝。</summary>
    [Fact]
    public void File_joined_dictionary_condition_rejects_recursive_page()
    {
        var catalog=JoinedConditionFileCatalog(stored:false);
        var page=catalog.ConfigPages.Single(item=>item.Id=="101");
        page.WhereSql="yz_project_id=@current_yz_project_id AND display_region='可下载'";
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="18");
        foreign.LinkConfigTableId="1";
        foreign.ControlDetail="""{"tableId":"1","pageId":"101","nameField":"name"}""";
        foreign.Extra["linkConfigPageId"]=System.Text.Json.JsonSerializer.SerializeToElement("101");
        var error=Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],page));
        Assert.Contains("循环依赖",error.Message);
    }

    /// <summary>使用已有跨表祖先模型，联接目标通过实际页面限制门店和名称。</summary>
    private static MetadataCatalog JoinedConditionFileCatalog(bool stored)
    {
        var catalog=FileCrossParentScopeTests.Catalog("file_joined_scope","string","string");
        catalog.YzAdminTypes.Add(new(){Id="3",YzProjectId="1"});
        foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="3";
        var tree=catalog.ConfigColumns.Single(column=>column.Id=="15");
        var definition=System.Text.Json.Nodes.JsonNode.Parse(tree.ControlDetail)!;
        definition["levels"]![0]!["idField"]="business_key";
        tree.ControlDetail=definition.ToJsonString();
        catalog.ConfigColumns.Add(new(){Id="209",ConfigTableId="2",ColumnName="business_key",LogicalType="string",YzProjectId="1",IsDbNotNull=1,ColumnLength="50"});
        catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{id="210",configTableId="2",isUnique=1}));
        catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{configIndexId="210",configColumnId="209"}));
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="label_item_id",LogicalType="int64",YzProjectId="1",
            ControlKind="List",LinkConfigTableId="5",ControlDetail="""{"tableId":"5","pageId":"501","nameField":"name"}""",
            Extra={["linkConfigPageId"]=System.Text.Json.JsonSerializer.SerializeToElement("501")}});
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="display_region",LogicalType="string",YzProjectId="1",
            Extra={["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
            ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("label_item.name")}});
        catalog.ConfigTables.Add(new(){Id="5",TableName="file_joined_scope_label",IsRongyu=stored?1:0,YzProjectId="1"});
        catalog.ConfigColumns.AddRange([
            new(){Id="501",ConfigTableId="5",ColumnName="id",LogicalType="int64",YzProjectId="1",IsDbNotNull=1},
            new(){Id="502",ConfigTableId="5",ColumnName="name",LogicalType="string",YzProjectId="1"},
            new(){Id="503",ConfigTableId="5",ColumnName="yz_project_id",LogicalType="int64",YzProjectId="1"},
            new(){Id="504",ConfigTableId="5",ColumnName="store_id",LogicalType="int64",YzProjectId="1"}
        ]);
        catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",YzProjectId="1",YzAdminTypeId="3",
            WhereSql="yz_project_id=@current_yz_project_id AND store_id=@current_store_id AND name <> '停用'"});
        catalog.ConfigPageColumns.Add(new(){Id="f501502",ConfigPageId="501",ConfigColumnId="502",YzProjectId="1",IsShow=1});
        catalog.ConfigPages[0].WhereSql+=" AND display_region='可下载'";
        return catalog;
    }

    /// <summary>原保护读取快照和引用写事务校验同一实际全局父页，条件缺失时拒绝。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_global_physical_file_parent_uses_fixed_page_and_current_account(bool locking)
    {
        const long id=9007199254740993;
        var catalog=FileSharedCrossParentScopeTests.Catalog("string","int64");
        var parent=catalog.ConfigTables.Single(item=>item.Id=="2");
        parent.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        var project=catalog.ConfigColumns.Single(item=>item.ConfigTableId==parent.Id&&item.ColumnName=="yz_project_id");
        catalog.ConfigColumns.Remove(project);
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigColumnId==project.Id);
        catalog.ConfigColumns.Add(new(){Id="290",ConfigTableId=parent.Id,ColumnName="store_id",LogicalType="int64"});
        var targetPage=catalog.ConfigPages.Single(item=>item.Id=="201");
        targetPage.WhereSql="enabled=1 AND store_id=@current_store_id";
        catalog.YzAdminTypes.Add(new(){Id="900",YzProjectId=catalog.YzProjectId});
        foreach(var item in catalog.ConfigPages)item.YzAdminTypeId="900";

        var foreign=catalog.ConfigColumns.Single(item=>item.ColumnName=="owner_country_id");
        foreign.ControlKind="List";
        foreign.ControlDetail="""{"tableId":"2","pageId":"201","nameField":"name"}""";
        var sourcePage=catalog.ConfigPages.Single(item=>item.Id=="105");
        sourcePage.WhereSql="yz_project_id=@current_yz_project_id AND owner_country_id=@parent_id";
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id==sourcePage.Id);
        var scope=registry.PageScope(frozen,page);
        Assert.Empty(scope.Crosses);
        Assert.Empty(scope.GlobalParents);
        var physical=Assert.Single(scope.Parents);
        Assert.Equal("201",physical.PublishedPageId);
        Assert.Null(physical.Project);
        Assert.True(registry.NeedsFileReadSnapshot);
        Assert.Equal(id,physical.ReadStoredId(new Dictionary<string,object?>{{"owner_country_id",id.ToString()}}));

        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var enabled=true;
        provider.Scalar=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.NotNull(command.Transaction);
            var sql=command.CommandText;
            Assert.Contains("`file_shared_country`",sql);
            Assert.Contains("`enabled`",sql);
            Assert.Contains("`store_id`",sql);
            Assert.Contains("`delete_no` IS NULL",sql);
            Assert.DoesNotContain("`yz_project_id`",sql);
            Assert.Equal(locking,sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            Assert.Equal(id,command.Parameters["parent_id"].Value);
            return enabled&&command.Parameters.Cast<DbParameter>().Any(parameter=>Equals(parameter.Value,29L))?id:null;
        };
        async Task<bool> Run()
        {
            Task<bool> Check(RuntimeActor identity)=>physical.ExistsAsync(session,id,identity,locking,default);
            Assert.True(await Check(actor));
            Assert.False(await Check(actor with{StoreId=30}));
            enabled=false;
            Assert.False(await Check(actor));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(actor with{StoreId=null}));
            return true;
        }
        if(locking)await session.InTransactionAsync(Run);
        else await session.InReadSnapshotAsync(Run);
        Assert.Equal(3,provider.Commands);
        Assert.Equal(1,provider.Connections);
    }

    /// <summary>全局物理父在下载快照和写事务中按相同的级联、联接条件与服务端账号校验。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    [InlineData(false,false,"joined")]
    [InlineData(false,true,"joined")]
    [InlineData(false,false,"combined")]
    [InlineData(false,true,"combined")]
    [InlineData(true,false,"combined")]
    [InlineData(true,true,"combined")]
    [InlineData(false,false,null,"physical-r1")]
    [InlineData(false,true,null,"physical-r1")]
    [InlineData(false,false,null,"physical")]
    [InlineData(false,true,null,"physical")]
    [InlineData(false,false,null,"logical")]
    [InlineData(false,true,null,"logical")]
    [InlineData(true,false,null,"logical")]
    [InlineData(true,true,null,"logical")]
    [InlineData(false,false,"joined","logical")]
    [InlineData(false,true,"joined","logical")]
    [InlineData(false,false,null,"override")]
    [InlineData(false,true,null,"cleared")]
    public async Task Published_global_physical_file_parent_uses_derived_page(bool selfTree,bool locking,string? joinMode=null,string? listMode=null)
    {
        const long id=9007199254740993;
        var catalog=DerivedFileParentCatalog(selfTree,joinMode,listMode);
        const string parentPageId="101";
        // 先证明业务入口已经接受该模型，再核对附件沿用同一个发布父页。
        Assert.Equal(parentPageId,Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"5","501"));
        _=Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(catalog,"5","501");
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var scope=registry.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="501"));
        var physical=Assert.Single(scope.Parents);
        Assert.Empty(scope.Crosses);
        Assert.Equal(parentPageId,physical.PublishedPageId);
        Assert.True(registry.NeedsFileReadSnapshot);
        Assert.Equal(id,physical.ReadStoredId(new Dictionary<string,object?>{{"owner_id",id.ToString()}}));
        Assert.Throws<UnauthorizedAccessException>(()=>physical.ReadStoredId(new Dictionary<string,object?>{{"owner_id","0"+id}}));

        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var expectedMatch=true;
        var executions=0;
        provider.Read=command=>
        {
            executions++;
            Assert.NotNull(command.Transaction);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            Assert.Contains("`file_derived_parent_source`",sql);
            if(joinMode!="joined"&&listMode!="physical-r1")
                Assert.Contains("`file_derived_parent_country`",sql);
            var parameters=command.Parameters.Cast<DbParameter>().ToArray();
            if(joinMode is not null)
            {
                var region=System.Text.RegularExpressions.Regex.Match(sql,@"JOIN `file_derived_parent_region` (\w+)");
                Assert.True(region.Success,sql);
                var alias=region.Groups[1].Value;
                Assert.True(sql.Contains(alias+".`enabled`",StringComparison.Ordinal),sql);
                Assert.Contains(alias+".`delete_no` IS NULL",sql);
                Assert.Contains(parameters,parameter=>Equals(parameter.Value,listMode=="logical"?"附加值":"内区"));
            }
            Assert.Contains("`store_id`",sql);
            Assert.Contains("`delete_no` IS NULL",sql);
            Assert.DoesNotContain("`yz_project_id`",sql);
            Assert.Equal(locking,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,id));
            if(joinMode!="joined"&&listMode is not("logical" or "physical-r1"))
                Assert.Contains(parameters,parameter=>Equals(parameter.Value,"有效"));
            var activeList=listMode is not null and not "cleared";
            Assert.Equal(activeList,parameters.Any(parameter=>parameter.ParameterName.StartsWith("mt_parent_list",StringComparison.Ordinal)));
            if(activeList)
            {
                Assert.Contains("`manager_id`",sql);
                if(listMode=="logical")
                    Assert.Contains(parameters,parameter=>Equals(parameter.Value,"附加值"));
                else if(listMode=="override")
                {
                    Assert.Contains(parameters,parameter=>Equals(parameter.Value,"页面条件"));
                    Assert.DoesNotContain(parameters,parameter=>Equals(parameter.Value,"字段条件"));
                }
                else
                    Assert.Contains(parameters,parameter=>Equals(parameter.Value,"字段条件"));
            }
            var data=new DataTable();
            if(expectedMatch&&parameters.Any(parameter=>Equals(parameter.Value,29L))&&
                (!activeList||parameters.Any(parameter=>Equals(parameter.Value,12L))))
            {
                // 模拟适配器查询返回的合法物理行，并按实际投影补齐跨表校验列。
                var aliases=System.Text.RegularExpressions.Regex.Matches(sql.Split(" FROM ",2)[0],@" AS `([^`]+)`")
                    .Select(match=>match.Groups[1].Value).ToArray();
                Assert.Contains("id",aliases);
                foreach(var alias in aliases)data.Columns.Add(alias,typeof(long));
                var stored=aliases.FirstOrDefault(alias=>alias.StartsWith("metarill_cross_input_",StringComparison.Ordinal));
                var row=data.NewRow();
                row["id"]=id;
                foreach(var alias in aliases.Where(alias=>alias.StartsWith("metarill_cross_valid_",StringComparison.Ordinal)))
                    row[alias]=1L;
                if(stored is not null)row[stored]=10L;
                data.Rows.Add(row);
            }
            return data.CreateDataReader();
        };
        async Task<bool> Run()
        {
            Task<bool> Check(RuntimeActor identity)=>physical.ExistsAsync(session,id,identity,locking,default);
            Assert.True(await Check(actor));
            Assert.False(await Check(actor with{StoreId=30}));
            if(listMode is not null and not "cleared")
                Assert.False(await Check(actor with{AccountId=13}));
            expectedMatch=false;
            Assert.False(await Check(actor));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(actor with{StoreId=null}));
            return true;
        }
        if(locking)await session.InTransactionAsync(Run);
        else await session.InReadSnapshotAsync(Run);
        Assert.Equal(listMode is not null and not "cleared"?4:3,executions);
        Assert.Equal(1,provider.Connections);
    }

    /// <summary>使用已发布的级联和联接条件构造同一类全局父页。</summary>
    private static MetadataCatalog DerivedFileParentCatalog(bool selfTree,string? joinMode=null,string? listMode=null)
    {
        var catalog=FileCrossParentScopeTests.Catalog("file_derived_parent","int64","int64");
        var parent=catalog.ConfigTables.Single(item=>item.Id=="1");
        var target=catalog.ConfigPages.Single(item=>item.Id=="101");
        var control=catalog.ConfigColumns.Single(item=>item.Id=="15");
        var projectColumns=catalog.ConfigColumns.Where(item=>item.ColumnName=="yz_project_id"||item.ColumnName=="attachments")
            .Select(item=>item.Id).ToHashSet();
        catalog.ConfigColumns.RemoveAll(item=>projectColumns.Contains(item.Id));
        catalog.ConfigPageColumns.RemoveAll(item=>projectColumns.Contains(item.ConfigColumnId));
        foreach(var table in catalog.ConfigTables)
            table.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        catalog.YzAdminTypes.Add(new(){Id="900",YzProjectId="1"});
        foreach(var page in catalog.ConfigPages)
        {
            page.YzAdminTypeId="900";
            page.WhereSql="enabled=1";
        }
        if(selfTree)
        {
            var dictionary=catalog.ConfigTables.Single(item=>item.Id=="2");
            catalog.ConfigColumns.Add(new(){Id="27",ConfigTableId=dictionary.Id,YzProjectId="1",
                ColumnName="parent_file_derived_parent_country_id",LogicalType="int64",LinkConfigTableId=dictionary.Id});
            catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27",YzProjectId="1",IsShow=1});
            control.ColumnName="tree_id";
            control.LinkConfigTableId=dictionary.Id;
            control.ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"file_derived_parent_country","idField":"id","nameField":"name","parentField":"parent_file_derived_parent_country_id","rootMode":"blank"}}""";
        }
        var label=selfTree?"tree_name":"country_name";
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="store_id",LogicalType="int64"});
        target.WhereSql=label+"='有效' AND store_id=@current_store_id";
        catalog.ConfigTables.Add(new(){Id="5",TableName="file_derived_parent_child",YzProjectId="1",IsRongyu=0});
        catalog.ConfigColumns.AddRange([
            new(){Id="51",ConfigTableId="5",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="52",ConfigTableId="5",YzProjectId="1",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="53",ConfigTableId="5",YzProjectId="1",ColumnName="owner_id",LogicalType="string",ControlKind="List",
                LinkConfigTableId=parent.Id,ControlDetail="""{"tableId":"1","pageId":"101","nameField":"name"}"""},
            new(){Id="54",ConfigTableId="5",YzProjectId="1",ColumnName="attachments",LogicalType="string",ControlKind="FileLibrary"}
        ]);
        catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",YzProjectId="1",YzAdminTypeId="900",
            WhereSql="yz_project_id=@current_yz_project_id AND owner_id=@parent_id"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="50153",ConfigPageId="501",ConfigColumnId="53",YzProjectId="1",IsShow=1,IsEdit=1},
            new(){Id="50154",ConfigPageId="501",ConfigColumnId="54",YzProjectId="1",IsShow=1,IsEdit=1}
        ]);
        if(joinMode is not null)
            AddPublishedParentJoin(catalog,target,joinMode=="joined");
        if(listMode is not null)
            ApplyParentListCondition(catalog,parent,target,selfTree?"tree_name":joinMode is null?"country_name":"region_name",listMode);
        return catalog;
    }

    /// <summary>控件条件使用真实字段定义或原页面逐键覆盖，发布页另有账号条件。</summary>
    private static void ApplyParentListCondition(MetadataCatalog catalog,TableMetadata parent,PageMetadata target,string logicalField,string mode)
    {
        const string account=" AND manager_id=@current_yz_manager_id";
        var source=catalog.ConfigColumns.Single(column=>column.Id=="53");
        var where="scope_label='字段条件'";
        catalog.ConfigColumns.AddRange([
            new(){Id="91",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="manager_id",LogicalType="int64"},
            new(){Id="92",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="scope_label",LogicalType="string"}
        ]);
        if(mode=="logical")
        {
            target.WhereSql="store_id=@current_store_id";
            where=logicalField+"='附加值'";
        }
        else if(mode=="physical-r1")
        {
            parent.IsRongyu=1;
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="15");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="15");
            target.WhereSql="store_id=@current_store_id";
        }
        source.ControlDetail=System.Text.Json.JsonSerializer.Serialize(new{tableId=parent.Id,pageId=target.Id,nameField="name",whereSql=where+account});
        if(mode is "override" or "cleared")
        {
            var field=catalog.ConfigPageColumns.Single(item=>item.Id=="50153");
            field.Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(
                System.Text.Json.JsonSerializer.Serialize(new{whereSql=mode=="cleared"?"":"scope_label='页面条件'"+account}));
        }
    }

    /// <summary>没有来源行表单上下文的父 ID 查询不能跳过实际控件条件。</summary>
    [Fact]
    public void Published_global_physical_file_parent_requires_actual_list_scope()
    {
        var catalog=DerivedFileParentCatalog(false,listMode:"physical");
        var child=catalog.ConfigTables.Single(table=>table.Id=="5");
        var page=catalog.ConfigPages.Single(item=>item.Id=="501");
        var field=catalog.ConfigColumns.Single(item=>item.Id=="53");
        Assert.Throws<NotSupportedException>(()=>Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(catalog,child.Id,page.Id,"54"));
        field.ControlDetail="""{"tableId":"1","pageId":"101","nameField":"name","whereSql":"scope_label=@formParameters.scopeLabel"}""";
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,child,page));
    }

    /// <summary>只有上级外键的控件条件也能发布，隐藏列或非等值上级条件拒绝。</summary>
    [Fact]
    public void Published_global_physical_file_parent_requires_open_upper_key()
    {
        var catalog=RecordBoundFileParentCatalog("stored",false,"string");
        var target=catalog.ConfigPageColumns.Single(field=>field.Id=="50153");
        var source=catalog.ConfigPageColumns.Single(field=>field.Id=="50157");
        var child=catalog.ConfigTables.Single(table=>table.Id=="5");
        var page=catalog.ConfigPages.Single(item=>item.Id=="501");
        target.Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(
            """{"whereSql":"division_id=@parent_id"}""");
        var plan=Assert.Single(FileReferenceScope.CompilePage(catalog,child,page).Parents).PublishedRecord;
        Assert.Equal(new[]{"division_id"},plan!.SourceFields);
        source.IsShow=source.IsEdit=0;
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,child,page));
        source.IsShow=1;
        target.Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(
            """{"whereSql":"division_id<>@parentId"}""");
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,child,page));
    }

    /// <summary>组合投影编译两处父范围时各自绑定实际发布页的 SQL 参数。</summary>
    [Fact]
    public void Published_global_physical_file_parent_compiles_combined_dictionary_projection()
    {
        var catalog=RecordBoundFileParentCatalog("stored",false,"string",true);
        catalog.ConfigPages.Single(page=>page.Id=="101").Extra["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
        var plan=NonRedundantReads.CompileProjectPage(catalog,"5",
            ["attachments","division_id","owner_id","scope_label","id","division_name","owner_name"],
            ["yz_project_id","owner_id","id"],[],
            [new("57","701"){SourcePageId="501",ControlSourcePageId="501"},
                new("53","101","57"){SourcePageId="501",ControlSourcePageId="501"}]);
        Assert.Equal("string",plan.OutputTypes["owner_name"]);
    }

    /// <summary>来源权限不能代替目标字典精确范围，只有实际允许值与已存表单条件同时成立才匹配。</summary>
    [Theory]
    [InlineData("cross",false)]
    [InlineData("stored",true)]
    [InlineData("cross",false,"int64")]
    [InlineData("stored",true,"string")]
    public async Task Published_global_physical_file_parent_requires_target_exact_values(string mode,bool locking,string? upperType=null)
    {
        const long id=9007199254740993,upperId=9007199254740995;
        var catalog=ExactFileParentCatalog(mode,upperType);
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var parent=Assert.Single(registry.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="501")).Parents);
        Assert.Equal("101",parent.PublishedExact!.PageId);
        Assert.Equal(upperType is null?new[]{"scope_label"}:new[]{"division_id","scope_label"},parent.PublishedExact.SourceFields);
        Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMultiGlobalParent(frozen,"5","501"));
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var record=new Dictionary<string,object?>{{"scope_label","表单限定"},{"division_id",upperId.ToString()}};
        var reads=0;
        var upperReads=0;
        var upperVisible=true;
        var point=false;
        var sameUpper=true;
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("`delete_no` IS NULL",command.CommandText);
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
            if(command.CommandText.Split(" FROM ",2)[1].StartsWith("`file_derived_parent_division`",StringComparison.Ordinal))
            {
                upperReads++;
                Assert.Contains(upperId,values);
                Assert.Contains(29L,values);
                return upperVisible?Row(("id",upperId)):new DataTable().CreateDataReader();
            }
            reads++;
            Assert.Contains(id,values);
            Assert.Contains(29L,values);
            Assert.Equal(!point,values.Contains("表单限定"));
            Assert.Equal(upperType is not null,command.CommandText.Contains("EXISTS (SELECT 1 FROM `file_derived_parent_division`",StringComparison.Ordinal));
            Assert.Equal(upperType is not null&&locking,command.CommandText.Contains(" FOR SHARE)",StringComparison.Ordinal));
            if(upperType is not null&&!point)
                Assert.Contains(upperType=="string"?(object)upperId.ToString():upperId,values);
            return sameUpper&&values.Contains("字典允许")?PublishedParentRow(command.CommandText,id):new DataTable().CreateDataReader();
        };
        async Task<bool> Run()
        {
            Task<bool> Check(IRuntimeAuthorization? auth)=>parent.ExistsAsync(session,id,actor,locking,default,record,auth);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(null));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(new JoinedFileAuthorization(actor,true,pageId:"501")));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(new JoinedFileAuthorization(actor with{AccountId=13},true,pageId:"101")));
            Assert.Equal(0,reads);
            Assert.True(await Check(new JoinedFileAuthorization(actor,false,"字典允许",pageId:"101")));
            Assert.False(await Check(new JoinedFileAuthorization(actor,false,"其他",pageId:"101")));
            if(upperType is not null)
            {
                var allowed=new JoinedFileAuthorization(actor,false,"字典允许",pageId:"101");
                upperVisible=false;
                Assert.False(await Check(allowed));
                upperVisible=true;
                sameUpper=false;
                Assert.False(await Check(allowed));
                point=true;
                sameUpper=true;
                Assert.True(await parent.PublishedExact.ExistsAsync(session,id,actor,allowed,locking,default));
            }
            return true;
        }
        if(locking)await session.InTransactionAsync(Run);
        else await session.InReadSnapshotAsync(Run);
        Assert.Equal(upperType is null?2:4,reads);
        Assert.Equal(upperType is null?0:4,upperReads);
    }

    /// <summary>匹配字段来自目标字典配置，仍保留来源表单范围。</summary>
    private static MetadataCatalog ExactFileParentCatalog(string mode,string? upperType=null)
    {
        var catalog=RecordBoundFileParentCatalog(mode,false,upperType,pageUpper:upperType is not null);
        var page=catalog.ConfigPages.Single(item=>item.Id=="101");
        page.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("name");
        catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("real_name");
        return catalog;
    }

    /// <summary>独立单选父预检使用目标页范围，附件再比较来源行真实上级并绑定实际角色值。</summary>
    [Theory]
    [InlineData("cross","int64",false)]
    [InlineData("stored","string",false)]
    [InlineData("cross","int64",true)]
    [InlineData("stored","string",true)]
    public async Task Published_global_physical_file_parent_uses_select_page(string mode,string upperType,bool exact)
    {
        const long id=9007199254740993,upper=9007199254740995;
        var catalog=SelectFileParentCatalog(mode,upperType,exact);
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var filePage=frozen.ConfigPages.Single(page=>page.Id=="501");
        var parent=Assert.Single(registry.PageScope(frozen,filePage).Parents);
        Assert.Equal("101",parent.PublishedPageId);
        Assert.Equal(new[]{"division_id"},parent.PublishedExact?.SourceFields??parent.PublishedRecord!.SourceFields);
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var allowed=new JoinedFileAuthorization(actor,false,"单选允许",pageId:"101");
        var record=new Dictionary<string,object?>{{"owner_id",id},{"division_id",upper.ToString()}};
        var point=false;
        var reachable=true;
        var dictionaryReads=0;
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.EndsWith(" FOR SHARE",command.CommandText,StringComparison.Ordinal);
            var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
            Assert.Contains(29L,values);
            if(command.CommandText.Split(" FROM ",2)[1].StartsWith("`file_derived_parent_division`",StringComparison.Ordinal))
            {
                Assert.Contains(upper,values);
                return Row(("id",upper));
            }
            dictionaryReads++;
            Assert.Contains(id,values);
            Assert.Equal(exact,values.Contains("单选允许"));
            Assert.Contains("EXISTS (SELECT 1 FROM `file_derived_parent_division`",command.CommandText);
            Assert.Contains(" FOR SHARE)",command.CommandText);
            var boundUpper=upperType=="string"?(object)upper.ToString():upper;
            Assert.Equal(!point,values.Contains(boundUpper));
            return reachable?PublishedParentRow(command.CommandText,id):new DataTable().CreateDataReader();
        };
        await session.InTransactionAsync(async()=>
        {
            if(exact)
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>parent.ExistsAsync(session,id,actor,true,default,record));
            Assert.True(await parent.ExistsAsync(session,id,actor,true,default,record,allowed));
            reachable=false;
            Assert.False(await parent.ExistsAsync(session,id,actor,true,default,record,allowed));
            point=reachable=true;
            if(exact)Assert.True(await parent.PublishedExact!.ExistsAsync(session,id,actor,allowed,true,default));
            else Assert.Single(await new NonRedundantReader(session).KeyRowsAsync(
                NonRedundantReads.CompileMultiGlobalParent(frozen,"5","501").BindAccount(actor),[],[id],default,actor.ProjectId,currentRead:true));
            return true;
        });
        Assert.Equal(3,dictionaryReads);
    }

    /// <summary>附件和预检都拒绝与实际固定页冲突的单选覆盖。</summary>
    [Fact]
    public void Published_global_physical_file_parent_rejects_different_select_page()
    {
        var catalog=SelectFileParentCatalog("cross","int64",false);
        catalog.ConfigPages.Add(new(){Id="102",ConfigTableId="1",YzProjectId="1",YzAdminTypeId="900",
            Extra=new(){["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1)}});
        catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra["controlDetail"]=
            System.Text.Json.JsonSerializer.SerializeToElement(new{pageId="102"});
        var source=catalog.ConfigTables.Single(table=>table.Id=="5");
        var page=catalog.ConfigPages.Single(page=>page.Id=="501");
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,source,page));
        Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMultiGlobalParent(catalog,"5","501"));
    }

    /// <summary>单选沿用固定页发布，页面覆盖不允许附件借另一个字典页。</summary>
    private static MetadataCatalog SelectFileParentCatalog(string mode,string upperType,bool exact)
    {
        var catalog=ExactFileParentCatalog(mode,upperType);
        var target=catalog.ConfigPages.Single(page=>page.Id=="101");
        target.Extra["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
        if(!exact)target.Extra.Remove("exactDataManageMatchField");
        var column=catalog.ConfigColumns.Single(field=>field.Id=="53");
        column.ControlKind="SelectPage";
        column.LogicalType="int64";
        catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra.Remove("controlDetail");
        return catalog;
    }

    /// <summary>真实项目、字典页固定值及附件实际表单条件同时参与父级验证。</summary>
    [Theory]
    [InlineData(false,"int64",false)]
    [InlineData(true,"string",false)]
    [InlineData(false,"string",true)]
    [InlineData(true,"int64",true)]
    [InlineData(false,"int64",false,true)]
    [InlineData(true,"string",false,true)]
    [InlineData(false,"string",true,true)]
    [InlineData(true,"int64",true,true)]
    [InlineData(false,"int64",false,true,"int64")]
    [InlineData(true,"string",false,true,"string")]
    [InlineData(false,"string",true,true,"string")]
    [InlineData(true,"int64",true,true,"int64")]
    [InlineData(false,"int64",false,false,null,true)]
    [InlineData(true,"string",false,true,null,true)]
    [InlineData(false,"string",true,true,null,true)]
    [InlineData(true,"int64",true,false,null,true)]
    [InlineData(false,null,false,false,null,true)]
    [InlineData(true,null,true,true,null,true)]
    [InlineData(false,"int64",false,false,null,true,true)]
    [InlineData(true,"string",false,true,null,true,true)]
    [InlineData(false,null,true,true,null,true,true)]
    [InlineData(true,null,true,false,null,true,true)]
    [InlineData(false,"int64",false,true,"int64",true)]
    [InlineData(true,"string",true,true,"string",true)]
    [InlineData(false,"string",true,true,"string",true,true)]
    [InlineData(true,"int64",false,true,"int64",true,true)]
    [InlineData(false,null,false,false,null,false,true)]
    [InlineData(true,"int64",true,false,"int64",false,true)]
    [InlineData(false,"string",false,true,"string",false,true)]
    [InlineData(true,"int64",true,true,"int64",false,true)]
    [InlineData(false,null,false,false,null,false,true,true)]
    [InlineData(true,"int64",true,true,"int64",false,true,true)]
    [InlineData(false,null,false,true,"string",true,true,true)]
    [InlineData(true,"int64",true,false,"int64",true,true,true)]
    [InlineData(false,null,false,false,null,false,true,true,true)]
    [InlineData(true,"int64",true,true,"int64",false,true,false,true)]
    [InlineData(false,null,false,true,"string",true,true,true,true)]
    [InlineData(true,"int64",true,false,"int64",true,true,true,true)]
    [InlineData(false,null,false,false,null,false,false,false,true)]
    [InlineData(false,null,false,false,null,false,true,true,true,true)]
    [InlineData(true,"int64",true,true,"int64",false,true,false,true,true)]
    [InlineData(true,"int64",true,false,"int64",true,true,true,true,true)]
    [InlineData(true,"int64",false,true,"int64",true,true,false,true,true)]
    [InlineData(true,"int64",false,false,"int64",true,true,true,true,true)]
    [InlineData(true,"int64",false,false,"int64",true,true,true,true)]
    public async Task Published_global_physical_file_parent_uses_row_project_page(bool stored,string? projectType,bool selection,bool exact=false,
        string? upperType=null,bool storedSource=false,bool globalSource=false,bool noSourceProject=false,bool pageOnly=false,bool linkedOnly=false)
    {
        const long id=9007199254740993,upper=9007199254740995;
        var registry=new FileMetadataContext([ProjectFileParentCatalog(stored,projectType,selection,exact,upperType,storedSource,globalSource,noSourceProject,pageOnly,linkedOnly)]);
        var catalog=Assert.Single(registry.Catalogs);
        var source=catalog.ConfigPages.Single(page=>page.Id=="501");
        var parent=Assert.Single(registry.PageScope(catalog,source).Parents);
        Assert.Equal("101",parent.PublishedPageId);
        Assert.Equal(projectType,parent.Project?.LogicalType);
        Assert.Equal(exact,parent.PublishedExact is not null);
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var allowed=new JoinedFileAuthorization(actor,false,"角色允许",pageId:"101");
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var record=new Dictionary<string,object?>{{"scope_label","实际表单"},{"division_id",upper.ToString()}};
        var rowProjectMatches=true;
        var rowVisible=true;
        var fileCheck=true;
        var upperVisible=true;
        object expectedProject=projectType=="string"?"1":1L;
        bool Matches(DbCommand command)
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            Assert.Contains("`delete_no` IS NULL",sql);
            Assert.Contains("`store_id`",sql);
            var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
            Assert.Contains(29L,values);
            if(sql.Split(" FROM ",2)[1].StartsWith("`file_derived_parent_division`",StringComparison.Ordinal))
            {
                Assert.Contains(upper,values);
                Assert.EndsWith(" FOR SHARE",sql,StringComparison.Ordinal);
                return upperVisible;
            }
            Assert.Equal(projectType is not null,sql.Contains("`yz_project_id`",StringComparison.Ordinal));
            if(projectType is not null)Assert.Contains(expectedProject,values);
            Assert.Contains("有效父字典",values);
            Assert.Contains(id,values);
            Assert.Equal(fileCheck&&!selection&&!(linkedOnly&&storedSource),values.Contains("实际表单"));
            if(upperType is not null)
            {
                Assert.Contains("EXISTS (SELECT 1 FROM `file_derived_parent_division`",sql);
                Assert.Contains(" FOR SHARE)",sql);
                var upperValue=upperType=="string"?(object)upper.ToString():upper;
                Assert.Equal(fileCheck,values.Contains(upperValue));
            }
            if(exact)Assert.Contains("`access_group`",sql);
            return rowProjectMatches&&rowVisible&&(!exact||values.Contains("角色允许"));
        }
        provider.Scalar=command=>Matches(command)?id:null;
        provider.Read=command=>Matches(command)?PublishedParentRow(command.CommandText,
            command.CommandText.Split(" FROM ",2)[1].StartsWith("`file_derived_parent_division`",StringComparison.Ordinal)?upper:id):new DataTable().CreateDataReader();
        await session.InTransactionAsync(async()=>
        {
            Task<bool> Check(IRuntimeAuthorization authorization)=>parent.ExistsAsync(session,id,actor,true,default,record,authorization);
            if(exact)
            {
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(new JoinedFileAuthorization(actor,true,pageId:"501")));
                Assert.False(await Check(new JoinedFileAuthorization(actor,false,"其他角色",pageId:"101")));
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMultiGlobalParent(catalog,"5","501"));
            }
            Assert.True(await Check(allowed));
            if(upperType is not null)
            {
                upperVisible=false;
                Assert.False(await Check(allowed));
                upperVisible=true;
            }
            if(projectType is not null)
            {
                rowProjectMatches=false;
                Assert.False(await Check(allowed));
                rowProjectMatches=true;
            }
            rowVisible=false;
            Assert.False(await Check(allowed));
            fileCheck=false;
            rowVisible=true;
            if(exact)Assert.True(await parent.PublishedExact!.ExistsAsync(session,id,actor,allowed,true,default));
            else
            {
                var plan=NonRedundantReads.CompileMultiGlobalParent(catalog,"5","501");
                Assert.Single(await new NonRedundantReader(session).KeyRowsAsync(plan.BindAccount(actor),[],[id],default,actor.ProjectId,currentRead:true));
            }
            return true;
        });
    }

    /// <summary>原业务页覆盖默认单选页后，附件使用同一实体的实际发布范围。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,true)]
    [InlineData(true,true,false)]
    [InlineData(true,false,false)]
    public void Published_global_physical_file_parent_uses_selection_page_override(bool storedSource,bool exact,bool independent)
    {
        var catalog=SelectionOverlayFileParentCatalog(storedSource,exact,independent);
        var registry=new FileMetadataContext([catalog]);
        var snapshot=Assert.Single(registry.Catalogs);
        var page=snapshot.ConfigPages.Single(item=>item.Id=="501");
        var parent=Assert.Single(registry.PageScope(snapshot,page).Parents);
        Assert.Equal("101",parent.PublishedPageId);
        Assert.Equal(exact,parent.PublishedExact is not null);
        Assert.Equal("101",NonRedundantReads.MultiGlobalParentPageId(snapshot,"5","501"));
        if(independent)
        {
            var other=snapshot.ConfigPages.Single(item=>item.Id=="502");
            var otherParent=Assert.Single(registry.PageScope(snapshot,other).Parents);
            Assert.Equal("109",otherParent.PublishedPageId);
            Assert.Equal("109",NonRedundantReads.MultiGlobalParentPageId(snapshot,"5","502"));
        }
    }

    /// <summary>同一个冗余物理副本不能在不同业务页使用两套过滤后的名称。</summary>
    [Fact]
    public void Published_global_physical_file_parent_rejects_multiple_selection_pages_for_cache()
    {
        var catalog=SelectionOverlayFileParentCatalog(storedSource:true,exact:true,independent:true);
        Assert.Throws<InvalidOperationException>(()=>GlobalSingleRelationTarget.RequireCached(catalog,
            catalog.ConfigTables.Single(table=>table.Id=="5"),catalog.ConfigColumns.Single(column=>column.Id=="53"),
            catalog.ConfigTables.Single(table=>table.Id=="1")));
    }

    /// <summary>同一实际字典发布两页，源端使用原页面字段的非空覆盖选择目标。</summary>
    private static MetadataCatalog SelectionOverlayFileParentCatalog(bool storedSource,bool exact,bool independent)
    {
        var catalog=ProjectFileParentCatalog(stored:true,projectType:"int64",selection:true,exact:exact,upperType:"int64",
            storedSource:storedSource,globalSource:true,noSourceProject:storedSource);
        var foreign=catalog.ConfigColumns.Single(field=>field.Id=="53");
        foreign.ControlDetail="""{"tableId":"1","pageId":"109","nameField":"name"}""";
        var target=catalog.ConfigPages.Single(page=>page.Id=="101");
        var source=catalog.ConfigPages.Single(page=>page.Id=="501");
        var sourceField=catalog.ConfigPageColumns.Single(field=>field.Id=="50153");
        sourceField.Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(new{pageId="101"});
        CopyPage(target,"109").WhereSql=target.WhereSql.Replace("有效父字典","独立发布字典",StringComparison.Ordinal);
        if(independent)
        {
            CopyPage(source,"502");
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="502"&&field.ConfigColumnId=="53").Extra["controlDetail"]=
                System.Text.Json.JsonSerializer.SerializeToElement(new{pageId="109"});
        }
        return catalog;

        // 单选页同表同后台，分别保留自己的实际条件和开放字段。
        PageMetadata CopyPage(PageMetadata original,string id)
        {
            var copy=System.Text.Json.JsonSerializer.Deserialize<PageMetadata>(System.Text.Json.JsonSerializer.Serialize(original))!;
            copy.Id=id;
            catalog.ConfigPages.Add(copy);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId==original.Id).ToArray())
            {
                var link=System.Text.Json.JsonSerializer.Deserialize<PageColumnMetadata>(System.Text.Json.JsonSerializer.Serialize(field))!;
                link.Id=id+field.Id;
                link.ConfigPageId=id;
                catalog.ConfigPageColumns.Add(link);
            }
            return copy;
        }
    }

    /// <summary>缺失或互相冲突的页面声明不能按物理列名退回其它父表。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("table")]
    [InlineData("linked")]
    public void Published_global_physical_file_parent_rejects_invalid_page_only_target(string invalid)
    {
        var catalog=ProjectFileParentCatalog(stored:false,projectType:null,selection:false,globalSource:true,pageOnly:true);
        catalog.ConfigTables.Add(new(){Id="99",TableName="owner",IsRongyu=1,YzProjectId="1"});
        catalog.ConfigColumns.AddRange([
            new(){Id="9901",ConfigTableId="99",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="9902",ConfigTableId="99",YzProjectId="1",ColumnName="yz_project_id",LogicalType="int64"}
        ]);
        var source=catalog.ConfigTables.Single(table=>table.Id=="5");
        var page=catalog.ConfigPages.Single(item=>item.Id=="501");
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="53");
        if(invalid=="missing")foreign.ControlDetail="""{"pageId":"999","nameField":"name"}""";
        if(invalid=="table")foreign.ControlDetail="""{"tableId":"5","pageId":"101","nameField":"name"}""";
        if(invalid=="linked")foreign.Extra["linkConfigPageId"]=System.Text.Json.JsonSerializer.SerializeToElement("501");
        Assert.Throws<InvalidOperationException>(()=>MultiTargetParentScope.DeclaredPhysicalParent(catalog,foreign));
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,source,page));
    }

    /// <summary>原全局冗余 List 的静态字典条件在下载和当前写入中都参与父记录判断。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public async Task Published_global_physical_file_parent_uses_legacy_list_constants(bool stored,bool locking)
    {
        const long id=9007199254740993;
        var catalog=ProjectFileParentCatalog(stored,null,false,storedSource:true,globalSource:true,noSourceProject:true);
        catalog.ConfigColumns.Single(column=>column.Id=="53").ControlDetail="""{"tableId":"1","pageId":"101","nameField":"name"}""";
        catalog.ConfigPages.Single(page=>page.Id=="101").WhereSql="name='有效父字典' AND store_id<>0";
        var registry=new FileMetadataContext([catalog]);
        var snapshot=Assert.Single(registry.Catalogs);
        var parent=Assert.Single(registry.PageScope(snapshot,snapshot.ConfigPages.Single(page=>page.Id=="501")).Parents);
        Assert.Equal("101",parent.PublishedPageId);
        Assert.Null(parent.Project);
        Assert.NotNull(parent.PublishedCondition);

        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var visible=true;
        provider.Scalar=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("`delete_no` IS NULL",command.CommandText);
            Assert.DoesNotContain("`yz_project_id`",command.CommandText);
            var compact=command.CommandText.Replace(" ",string.Empty,StringComparison.Ordinal);
            Assert.Contains("`name`=",compact);
            Assert.Contains("`store_id`<>",compact);
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            Assert.Equal(id,command.Parameters["parent_id"].Value);
            Assert.Contains("有效父字典",command.Parameters.Cast<DbParameter>().Select(item=>item.Value));
            return visible?id:null;
        };
        async Task<bool> Check()
        {
            Assert.True(await parent.ExistsAsync(session,id,actor,locking,default));
            visible=false;
            Assert.False(await parent.ExistsAsync(session,id,actor,locking,default));
            return true;
        }
        if(locking)await session.InTransactionAsync(Check);
        else await session.InReadSnapshotAsync(Check);
    }

    /// <summary>附件快照及写入当前读都按实际父键绑定下拉的固定值和认证门店。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Mixed_cascade_parent_applies_list_condition_to_actual_attachment_parent(bool locking, bool sourceForm = false)
    {
        const long rowId = 9007199254740993L;
        const long storeId = 9007199254740997L;
        const long zone = 9007199254740999L;
        var catalog = FileGlobalSharedMixedParentScopeTests.IndependentCatalog(noProject: true);
        catalog.ConfigColumns.Add(new() { Id = "299", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
            ColumnName = "store_id", LogicalType = "int64" });
        catalog.ConfigColumns.Single(column => column.Id == "18").ControlDetail =
            """{"tableId":"2","nameField":"name","whereSql":"name<>'隐藏' AND store_id=@current_store_id"}""";
        IReadOnlyDictionary<string, object?>? record = null;
        if (sourceForm)
        {
            catalog.ConfigColumns.AddRange([
                new() { Id = "297", ConfigTableId = "1", YzProjectId = catalog.YzProjectId, ColumnName = "entry_zone", LogicalType = "int64" },
                new() { Id = "298", ConfigTableId = "2", YzProjectId = catalog.YzProjectId, ColumnName = "zone_id", LogicalType = "int64" }]);
            catalog.ConfigPageColumns.Add(new() { Id = "105297", ConfigPageId = "105", ConfigColumnId = "297",
                YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 });
            catalog.ConfigColumns.Single(column => column.Id == "18").ControlDetail =
                """{"tableId":"2","nameField":"name","whereSql":"name<>'隐藏' AND store_id=@current_store_id AND zone_id=@formParameters.entryZone"}""";
            record = new Dictionary<string, object?> { ["entry_zone"] = zone };
        }
        var registry = new FileMetadataContext([catalog]);
        var snapshot = Assert.Single(registry.Catalogs);
        var scope = registry.PageScope(snapshot, snapshot.ConfigPages.Single(page => page.Id == "105"));
        var parent = Assert.Single(scope.Parents);
        Assert.Equal("201", parent.PublishedPageId);
        Assert.Single(scope.Crosses);
        if (sourceForm) Assert.Contains("entry_zone", scope.StoredParentFields);

        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var actor = new RuntimeActor(12, "测试", false, "1", "900") { StoreId = storeId };
        var matches = true;
        var emptyZone = false;
        provider.Scalar = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            Assert.Contains("`delete_no` IS NULL", command.CommandText);
            Assert.Contains("`name`<>", command.CommandText.Replace(" ", "", StringComparison.Ordinal));
            Assert.Contains("`store_id`=", command.CommandText.Replace(" ", "", StringComparison.Ordinal));
            Assert.Equal(locking, command.CommandText.EndsWith(" FOR UPDATE", StringComparison.Ordinal));
            Assert.Equal(rowId, command.Parameters["parent_id"].Value);
            var values = command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).ToArray();
            Assert.Contains("隐藏", values);
            Assert.Contains(storeId, values);
            if (sourceForm)
            {
                if (emptyZone)
                {
                    Assert.Contains("`zone_id`=NULL", command.CommandText.Replace(" ", "", StringComparison.Ordinal));
                    Assert.DoesNotContain(zone, values);
                }
                else
                {
                    Assert.Contains("`zone_id`=", command.CommandText.Replace(" ", "", StringComparison.Ordinal));
                    Assert.Contains(zone, values);
                }
            }
            return matches ? rowId : null;
        };
        async Task<bool> Check()
        {
            if (sourceForm)
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => parent.ExistsAsync(session, rowId, actor, locking, default));
            Assert.True(await parent.ExistsAsync(session, rowId, actor, locking, default, record));
            matches = false;
            Assert.False(await parent.ExistsAsync(session, rowId, actor, locking, default, record));
            if (sourceForm)
            {
                emptyZone = true;
                var empty = new Dictionary<string, object?> { ["entry_zone"] = null };
                Assert.False(await parent.ExistsAsync(session, rowId, actor, locking, default, empty));
            }
            return true;
        }
        if (locking) await session.InTransactionAsync(Check);
        else await session.InReadSnapshotAsync(Check);
    }

    /// <summary>冗余下拉父范围以实际来源表单列绑定文件读取和引用写入，空值与漏列分别验证。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redundant_attachment_parent_binds_the_persisted_form(bool locking)
    {
        const long parentId=9007199254740993L, zone=9007199254740999L;
        var catalog=FileRedundantSharedParentScopeTests.Catalog("int64","int64");
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="18");
        foreign.ControlDetail=locking
            ? """{"tableId":"2","nameField":"name","whereSql":"name<>'隐藏' AND zone_id=@formParameters.fileSharedSource.entryZone"}"""
            : """{"tableId":"2","nameField":"name","whereSql":"zone_id=@formParameters.entryZone"}""";
        catalog.ConfigColumns.AddRange([
            new() {Id="297",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="entry_zone",LogicalType="int64"},
            new() {Id="298",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="zone_id",LogicalType="int64"}]);
        catalog.ConfigPageColumns.Add(new() {Id="105297",ConfigPageId="105",ConfigColumnId="297",
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var scope=registry.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="105"));
        Assert.Contains("entry_zone",scope.StoredParentFields);
        var parent=Assert.Single(scope.Crosses,path=>path.StorageNames.SequenceEqual([foreign.ColumnName]));
        var actor=new RuntimeActor(12,"测试",false,"1","9");
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,frozen);
        var seen=0;
        var empty=false;
        provider.Read=command=>
        {
            seen++;
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            Assert.Contains("FROM `file_shared_country`",command.CommandText);
            Assert.Equal(parentId,command.Parameters["node"].Value);
            Assert.Equal(1L,command.Parameters["project"].Value);
            var sql=command.CommandText.Replace(" ","",StringComparison.Ordinal);
            var values=command.Parameters.Cast<DbParameter>().Select(item=>item.Value).ToArray();
            Assert.Contains("`zone_id`=",sql);
            if(locking)Assert.Contains("隐藏",values);
            if(empty)
            {
                Assert.Contains("`zone_id`=NULL",sql);
                Assert.DoesNotContain(zone,values);
                return new DataTable().CreateDataReader();
            }
            Assert.Contains(zone,values);
            return Row(("id",parentId));
        };

        async Task<bool> Check()
        {
            var record=new Dictionary<string,object?>{{foreign.ColumnName,parentId}};
            Task<string[]> Read()=>parent.PathKeysAsync(store,record,actor,locking,default);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(Read);
            Assert.Equal(0,seen);
            record["entry_zone"]=zone;
            Assert.Equal(parentId.ToString(System.Globalization.CultureInfo.InvariantCulture),Assert.Single(await Read()));
            empty=true;
            record["entry_zone"]=null;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(Read);
            Assert.Equal(2,seen);
            return true;
        }

        if(locking)await session.InTransactionAsync(Check);
        else await session.InReadSnapshotAsync(Check);
    }

    /// <summary>冗余附件同时核对实际持久化上级、下拉字典和原级联父路径。</summary>
    [Theory]
    [InlineData(false,"string",false)]
    [InlineData(true,"int64",true)]
    [InlineData(false,"string",true,true)]
    [InlineData(true,"int64",true,true)]
    public async Task Redundant_attachment_parent_uses_the_persisted_upper(bool locking,string type,bool global,bool projectUpper=false)
    {
        const long id=9007199254740993L, upperId=9007199254740995L;
        var catalog=FileRedundantSharedParentScopeTests.Catalog("int64","int64");
        if(global)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="enabled=1";
        }
        AddPublishedUpperDivision(catalog,type,"2","1","201","105",type);
        var upperPage=catalog.ConfigPages.Single(page=>page.Id=="701");
        upperPage.YzAdminTypeId="9";
        if(projectUpper)
        {
            // 两个字典分别按同一个已登录项目发布，附件还须从实际行取表单依赖。
            catalog.ConfigTables.Single(table=>table.Id=="1").Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="yz_project_id=@current_yz_project_id AND enabled=1";
            catalog.ConfigColumns.Add(new(){Id="76",ConfigTableId="7",YzProjectId="1",ColumnName="yz_project_id",LogicalType="int64"});
            upperPage.WhereSql="yz_project_id=@current_yz_project_id AND "+upperPage.WhereSql;
        }
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="18");
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="105"&&field.ConfigColumnId==foreign.Id)
            .Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                whereSql=(global?"name<>'隐藏' AND division_id=@parent_id":"division_id=@parent_id")+
                    (projectUpper?" AND name=@formParameters.name":"")
            });
        var metadata=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(metadata.Catalogs);
        var scope=metadata.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="105"));
        Assert.Contains("division_id",scope.StoredParentFields);
        var path=Assert.Single(scope.Crosses,parent=>parent.StorageNames.SequenceEqual([foreign.ColumnName]));
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,frozen);
        var actor=new RuntimeActor(12,"测试",false,"1","9"){StoreId=29};
        var upperVisible=true;
        var dictionaryMatches=true;
        var calls=new List<string>();
        object upperValue=type=="string"?upperId.ToString(System.Globalization.CultureInfo.InvariantCulture):upperId;
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            var values=command.Parameters.Cast<DbParameter>().Select(item=>item.Value).ToArray();
            if(sql.Contains("FROM `file_derived_parent_division`",StringComparison.Ordinal))
            {
                calls.Add("上级");
                Assert.Equal(locking,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
                Assert.Contains(29L,values);
                Assert.Contains(upperId,values);
                if(projectUpper)
                {
                    Assert.Contains("b.`yz_project_id`=@project_scope_number",sql);
                    Assert.Contains(1L,values);
                }
                return upperVisible?Row(("id",upperId)):new DataTable().CreateDataReader();
            }
            Assert.Contains("FROM `file_shared_country`",sql);
            Assert.Contains(id,values);
            if(sql.Contains("`division_id`",StringComparison.Ordinal))
            {
                calls.Add("下拉");
                Assert.Equal(locking,sql.Contains(" FOR UPDATE OF ",StringComparison.Ordinal));
                if(!global||projectUpper)Assert.Contains("`yz_project_id`",sql);
                Assert.Contains(upperValue,values);
                if(global)Assert.Contains("隐藏",values);
                if(projectUpper)Assert.Contains("表单范围",values);
                return dictionaryMatches?PublishedParentRow(sql,id):new DataTable().CreateDataReader();
            }
            calls.Add("父路径");
            Assert.Equal(locking,sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            return Row(("id",id));
        };

        async Task<bool> Check()
        {
            var record=new Dictionary<string,object?>{{foreign.ColumnName,id}};
            if(projectUpper)record["name"]="表单范围";
            Task<string[]> Read()=>path.PathKeysAsync(store,record,actor,locking,default);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(Read);
            Assert.Empty(calls);
            record["division_id"]=upperValue;
            Assert.Equal(id.ToString(System.Globalization.CultureInfo.InvariantCulture),Assert.Single(await Read()));
            Assert.Equal(new[]{"上级","下拉","父路径"},calls);
            calls.Clear();
            dictionaryMatches=false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(Read);
            Assert.Equal(new[]{"上级","下拉"},calls);
            calls.Clear();
            upperVisible=false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(Read);
            Assert.Equal(new[]{"上级"},calls);
            return true;
        }

        if(locking)await session.InTransactionAsync(Check);
        else await session.InReadSnapshotAsync(Check);
    }

    /// <summary>同页两个外键引用同一字典时，真实文件下载与引用写入必须检查两个独立下拉条件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Mixed_cascade_attachment_requires_every_physical_parent_condition(bool legacyPages, bool globalSource = false,
        bool independent = false)
    {
        const long id = 9007199254740993L, recordId = 71L, fileId = 81L, storeId = 9007199254740997L;
        var sharedSource = globalSource && !independent;
        var catalog = sharedSource ? FileGlobalSharedMixedParentScopeTests.Catalog("int64", "int64", false, noProject: true)
            : FileGlobalSharedMixedParentScopeTests.IndependentCatalog(noProject: true);
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        if (globalSource)
            source.Extra["scopeKind"] = System.Text.Json.JsonSerializer.SerializeToElement("global");
        var page = catalog.ConfigPages.Single(item => item.Id == "105");
        page.WhereSql += " AND billing_country_id=@parent_id";
        catalog.ConfigColumns.Single(column => column.Id == "18").ControlDetail =
            """{"tableId":"2","nameField":"name","whereSql":"name<>'作废'"}""";
        catalog.ConfigColumns.AddRange([
            new() { Id = "291", ConfigTableId = "2", YzProjectId = catalog.YzProjectId, ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "292", ConfigTableId = source.Id, YzProjectId = catalog.YzProjectId, ColumnName = "billing_country_id",
                LogicalType = "int64", LinkConfigTableId = "2", ControlKind = "List",
                ControlDetail = """{"tableId":"2","nameField":"name","whereSql":"store_id=@current_store_id"}""",
                Extra = new() { ["linkConfigPageId"] = System.Text.Json.JsonSerializer.SerializeToElement("201") } }]);
        if (legacyPages || globalSource)
        {
            catalog.YzAdminTypes.Add(new() { Id = "900", YzProjectId = catalog.YzProjectId });
            foreach (var scopePage in catalog.ConfigPages) scopePage.YzAdminTypeId = "900";
        }
        if (legacyPages)
        {
            // 只声明页面的旧下拉仍须指向实际登记的后台发布页。
            foreach (var foreign in catalog.ConfigColumns.Where(column => column.Id is "18" or "292"))
            {
                var detail = System.Text.Json.Nodes.JsonNode.Parse(foreign.ControlDetail)!.AsObject();
                foreign.LinkConfigTableId = "";
                detail.Remove("tableId");
                foreign.ControlDetail = detail.ToJsonString();
            }
        }
        var registry = new FileMetadataContext([catalog]);
        var frozen = Assert.Single(registry.Catalogs);
        var scope = registry.PageScope(frozen, frozen.ConfigPages.Single(item => item.Id == page.Id));
        Assert.Equal(2, scope.Parents.Count);
        Assert.Equal(sharedSource, Assert.Single(scope.Crosses).IsShared);
        var infrastructure = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(SourcePath())!, "../../metadata/files.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var actor = new RuntimeActor(12, "测试", false, "1", page.YzAdminTypeId) { StoreId = storeId };
        var authorization = new JoinedFileAuthorization(actor, true, pageId: page.Id);
        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var store = new SqlRowStore(session, MetadataCatalogComposition.MergePhysical(frozen, infrastructure));
        var observer = new FileReferenceMutationObserver(store, registry, authorization, new SnowflakeIdGenerator(29));
        var syncing = false;
        var secondMatches = true;
        var secondId = id;
        var inserts = 0;
        var checks = new List<string>();
        provider.Read = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            var sql = command.CommandText;
            if (sql.Contains("FROM `file_shared_source`", StringComparison.Ordinal))
                return Row(("id", recordId), ("yz_project_id", 1L), ("attachments", "[\"81\"]"),
                    ("country_id", id), ("area_id", null), ("place_id", null), ("warehouse_id", null),
                    ("owner_country_id", id), ("billing_country_id", secondId));
            if (sql.Contains("FROM `file_shared_country`", StringComparison.Ordinal))
            {
                Assert.Equal(id, command.Parameters["node"].Value);
                return Row(("id", id));
            }
            if (sql.Contains("FROM `yz_file_library`", StringComparison.Ordinal))
                return Row(("id", fileId), ("yz_project_id", 1L), ("status", "ready"), ("name", "sample.txt"),
                    ("size", 3L), ("access_mode", "PROTECTED"), ("owner_id", actor.AccountId));
            Assert.Contains("FROM `yz_file_ref`", sql);
            return syncing ? new DataTable().CreateDataReader() : Row(("record_id", recordId), ("field_name", "attachments"));
        };
        provider.Scalar = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            if (command.Parameters.Contains("history_file")) return null;
            Assert.Contains("FROM `file_shared_country`", command.CommandText);
            Assert.Equal(syncing, command.CommandText.EndsWith(" FOR UPDATE", StringComparison.Ordinal));
            Assert.Equal(id, command.Parameters["parent_id"].Value);
            var values = command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).ToArray();
            if (values.Contains(storeId))
            {
                checks.Add("门店");
                return secondMatches ? id : null;
            }
            Assert.Contains("作废", values);
            checks.Add("固定值");
            return id;
        };
        provider.Write = command =>
        {
            Assert.StartsWith("INSERT INTO `yz_file_ref`", command.CommandText);
            Assert.Same(session.CurrentTransaction, command.Transaction);
            inserts++;
            return 1;
        };

        Task<bool> Read()=>FileReferenceReadAuthorization.CanReadAsync(store, registry, authorization, fileId, actor, default);
        Task<bool> Sync()=>session.InTransactionAsync(async () =>
        {
            var context = new RecordMutationContext(page.Id, source.TableName, recordId, actor.ProjectId,
                new Dictionary<string, object?> { ["attachments"] = "[\"81\"]" }, false, session.CurrentTransaction!);
            await observer.BeforeCommitAsync(context);
            return true;
        });
        Assert.True(await Read());
        Assert.Equal(new[]{"固定值", "门店"}, checks);
        checks.Clear();
        secondMatches = false;
        Assert.False(await Read());
        Assert.Equal(new[]{"固定值", "门店"}, checks);
        checks.Clear();
        secondId = id + 1;
        Assert.False(await Read());
        Assert.Empty(checks);
        secondId = id;
        syncing = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Sync());
        Assert.Equal(new[]{"固定值", "门店"}, checks);
        Assert.Equal(0, inserts);
        checks.Clear();
        secondMatches = true;
        Assert.True(await Sync());
        Assert.Equal(new[]{"固定值", "门店"}, checks);
        Assert.Equal(1, inserts);
    }

    /// <summary>同父附件以真实来源行中的独立上级约束下拉，沿原快照或事务校验两层记录。</summary>
    [Theory]
    [InlineData(false, "string", true)]
    [InlineData(true, "int64", false)]
    [InlineData(false, "string", true, true)]
    [InlineData(true, "int64", false, true)]
    [InlineData(true, "int64", false, true, true)]
    public async Task Mixed_cascade_parent_uses_actual_attachment_upper(bool locking, string parentType, bool hasProject,
        bool globalSource = false, bool shared = false)
    {
        const long id = 9007199254740993L, upperId = 9007199254740995L;
        var catalog = shared ? FileGlobalSharedMixedParentScopeTests.Catalog("int64", "int64", false, noProject: !hasProject)
            : FileGlobalSharedMixedParentScopeTests.IndependentCatalog(noProject: !hasProject);
        AddPublishedUpperDivision(catalog, parentType, "2", "1", "201", "105", parentType);
        var condition = "name <> '隐藏' AND division_id=@parent_id";
        if (globalSource)
        {
            catalog.ConfigTables.Single(table => table.Id == "1").Extra["scopeKind"] =
                System.Text.Json.JsonSerializer.SerializeToElement("global");
            catalog.YzAdminTypes.Add(new() { Id = "900", YzProjectId = catalog.YzProjectId });
            foreach (var published in catalog.ConfigPages) published.YzAdminTypeId = "900";
            condition += " AND name=@formParameters.name";
        }
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "105" && field.ConfigColumnId == "18")
            .Extra["controlDetail"] = System.Text.Json.JsonSerializer.SerializeToElement(new { whereSql = condition });
        var registry = new FileMetadataContext([catalog]);
        var frozen = Assert.Single(registry.Catalogs);
        var scope = registry.PageScope(frozen, frozen.ConfigPages.Single(page => page.Id == "105"));
        var parent = Assert.Single(scope.Parents);
        Assert.Equal(shared, Assert.Single(scope.Crosses).IsShared);
        Assert.Equal("201", parent.PublishedPageId);
        Assert.Contains("division_id", scope.StoredParentFields);
        Assert.Equal(globalSource ? ["division_id", "name"] : new[] { "division_id" }, parent.PublishedRecord!.SourceFields);

        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var actor = new RuntimeActor(12, "测试", false, "1", "900") { StoreId = 29 };
        var upperVisible = true;
        var parentMatches = true;
        var parentReads = 0;
        object storedUpper = parentType == "string" ? upperId.ToString() : upperId;
        provider.Read = command =>
        {
            Assert.Same(session.CurrentTransaction, command.Transaction);
            var sql = command.CommandText;
            Assert.Equal(locking, sql.EndsWith(" FOR SHARE", StringComparison.Ordinal));
            var values = command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).ToArray();
            if (sql.Contains("FROM `file_derived_parent_division`", StringComparison.Ordinal))
            {
                Assert.Contains(upperId, values);
                Assert.Contains(29L, values);
                Assert.Contains("`enabled`", sql);
                return upperVisible ? Row(("id", upperId)) : new DataTable().CreateDataReader();
            }
            Assert.Contains("FROM `file_shared_country`", sql);
            Assert.Contains(storedUpper, values);
            Assert.Contains(id, values);
            Assert.Contains("隐藏", values);
            if (globalSource) Assert.Contains("来源行值", values);
            Assert.Equal(parentType == "string", sql.Contains("BINARY (b.`division_id`)", StringComparison.Ordinal));
            parentReads++;
            return parentMatches ? PublishedParentRow(sql, id) : new DataTable().CreateDataReader();
        };
        async Task<bool> Check()
        {
            var record = new Dictionary<string, object?> { ["division_id"] = storedUpper };
            if (globalSource)
            {
                // 附件没有请求表单可以兜底，必须从真实业务记录取得本页条件所需字段。
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => parent.ExistsAsync(session, id, actor, locking, default, record));
                record["name"] = "来源行值";
            }
            Assert.True(await parent.ExistsAsync(session, id, actor, locking, default, record));
            parentMatches = false;
            Assert.False(await parent.ExistsAsync(session, id, actor, locking, default, record));
            upperVisible = false;
            Assert.False(await parent.ExistsAsync(session, id, actor, locking, default, record));
            record["division_id"] = "0" + upperId;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => parent.ExistsAsync(session, id, actor, locking, default, record));
            Assert.Equal(2, parentReads);
            return true;
        }
        if (locking) await session.InTransactionAsync(Check);
        else await session.InReadSnapshotAsync(Check);

        // 源字段必须保持开放，等值上级也不能被宽松的比较替换。
        var sourceField = catalog.ConfigPageColumns.Single(field => field.Id == "10557");
        sourceField.IsShow = sourceField.IsEdit = 0;
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        var page = catalog.ConfigPages.Single(item => item.Id == "105");
        Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, page));
        sourceField.IsShow = 1;
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "105" && field.ConfigColumnId == "18")
            .Extra["controlDetail"] = System.Text.Json.JsonSerializer.SerializeToElement(new { whereSql = "division_id<>@parentId" });
        Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, page));
    }

    /// <summary>有项目列的精确字典省略发布项目条件时，附件范围不能退回只检查行项目。</summary>
    [Fact]
    public void Published_global_physical_file_parent_requires_explicit_exact_project_scope()
    {
        var catalog=ProjectFileParentCatalog(stored:false,projectType:"string",selection:true,exact:true);
        catalog.ConfigPages.Single(page=>page.Id=="101").WhereSql="store_id=@current_store_id";
        Assert.Null(NonRedundantReads.CompileExactGlobalListParent(catalog,"5","501"));
        var source=catalog.ConfigTables.Single(table=>table.Id=="5");
        var page=catalog.ConfigPages.Single(page=>page.Id=="501");
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,source,page));
    }

    /// <summary>发布页显式使用字典的物理项目列，保留实际门店和固定数据条件。</summary>
    private static MetadataCatalog ProjectFileParentCatalog(bool stored,string? projectType,bool selection,bool exact=false,
        string? upperType=null,bool storedSource=false,bool globalSource=false,bool noSourceProject=false,bool pageOnly=false,bool linkedOnly=false)
    {
        var catalog=RecordBoundFileParentCatalog("stored",false,upperType,pageUpper:upperType is not null);
        catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=stored?1:0;
        if(projectType is not null)
            catalog.ConfigColumns.Add(new(){Id="95",ConfigTableId="1",YzProjectId="1",ColumnName="yz_project_id",LogicalType=projectType});
        var target=catalog.ConfigPages.Single(page=>page.Id=="101");
        var projectCondition=projectType is null?"":"yz_project_id=@current_yz_project_id AND ";
        target.WhereSql=projectCondition+"store_id=@current_store_id AND name='有效父字典'";
        if(upperType is not null)target.WhereSql+=" AND division_id=@parentId";
        if(exact)
        {
            catalog.ConfigColumns.Add(new(){Id="96",ConfigTableId="1",YzProjectId="1",ColumnName="access_group",LogicalType="string"});
            target.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("access_group");
            catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("real_name");
        }
        if(selection)
        {
            target.Extra["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
            var source=catalog.ConfigColumns.Single(field=>field.Id=="53");
            source.ControlDetail="""{"tableId":"1","pageId":"101","nameField":"name"}""";
            source.ControlKind="SelectPage";
            source.LogicalType="int64";
            catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra.Remove("controlDetail");
        }
        else if(!stored)
        {
            // 字段默认页与本页覆盖故意不同，预检和附件都应使用覆盖后的项目字典。
            catalog.ConfigPages.Add(new(){Id="109",ConfigTableId="1",YzProjectId="1",YzAdminTypeId="900",
                WhereSql=projectCondition+"name='其他字典页'"});
            var name=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName=="name");
            catalog.ConfigPageColumns.Add(new(){Id="10901",ConfigPageId="109",YzProjectId="1",ConfigColumnId=name.Id,IsShow=1});
            var source=catalog.ConfigColumns.Single(field=>field.Id=="53");
            source.ControlDetail="""{"tableId":"1","pageId":"109","nameField":"name"}""";
            catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(
                """{"pageId":"101","whereSql":"scope_label=@formParameters.scopeLabel AND manager_id=@current_yz_manager_id"}""");
        }
        if(storedSource)
        {
            // 冗余名称按来源行所属门店和经理回填，附件读取实际来源记录的表单值。
            catalog.ConfigTables.Single(table=>table.Id=="5").IsRongyu=1;
            catalog.ConfigPages.Single(page=>page.Id=="501").WhereSql+=" AND store_id=@current_store_id AND manager_id=@current_yz_manager_id";
            catalog.ConfigColumns.AddRange([
                new(){Id="58",ConfigTableId="5",YzProjectId="1",ColumnName="store_id",LogicalType="int64"},
                new(){Id="59",ConfigTableId="5",YzProjectId="1",ColumnName="manager_id",LogicalType="int64"},
                new(){Id="60",ConfigTableId="5",YzProjectId="1",ColumnName="owner_name",LogicalType="string",
                    Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("owner.name")}}
            ]);
            catalog.ConfigPageColumns.Add(new(){Id="50160",ConfigPageId="501",ConfigColumnId="60",YzProjectId="1",IsShow=1});
            if(upperType is not null)
            {
                catalog.ConfigColumns.Add(new(){Id="61",ConfigTableId="5",YzProjectId="1",ColumnName="division_name",LogicalType="string",
                    Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("division.name")}});
                catalog.ConfigPageColumns.Add(new(){Id="50161",ConfigPageId="501",ConfigColumnId="61",YzProjectId="1",IsShow=1});
            }
        }
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="5").Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
            if(storedSource&&!selection)
            {
                // 全局名称副本的固定字典由表字段统一发布。
                var source=catalog.ConfigPages.Single(page=>page.Id=="501");
                var column=catalog.ConfigColumns.Single(field=>field.Id=="53");
                var condition=ProjectScopedSingleRelationTarget.ListWhereSql(catalog,source,column);
                column.ControlDetail=System.Text.Json.JsonSerializer.Serialize(new{tableId="1",pageId="101",nameField="name",whereSql=condition});
                catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra.Remove("controlDetail");
            }
            if(noSourceProject)
            {
                // 纯全局来源没有行归属列，独立父级仍绑定真实发布目录与字典范围。
                var rowProject=catalog.ConfigColumns.Single(field=>field.ConfigTableId=="5"&&field.ColumnName=="yz_project_id");
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==rowProject.Id);
                catalog.ConfigColumns.Remove(rowProject);
                var source=catalog.ConfigPages.Single(page=>page.Id=="501");
                source.WhereSql=source.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ",string.Empty,StringComparison.Ordinal);
            }
        }
        if(pageOnly)
        {
            // 原控件可只绑定实际发布页。列名 owner_id 不能用作目标表的猜测。
            var foreign=catalog.ConfigColumns.Single(field=>field.Id=="53");
            foreign.LinkConfigTableId=string.Empty;
            var definition=System.Text.Json.Nodes.JsonNode.Parse(foreign.ControlDetail)!.AsObject();
            definition.Remove("tableId");
            if(linkedOnly)
            {
                foreign.Extra["linkConfigPageId"]=System.Text.Json.JsonSerializer.SerializeToElement(definition["pageId"]!.GetValue<string>());
                foreign.ControlDetail=string.Empty;
                if(storedSource&&selection)
                    catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra["controlDetail"]=
                        System.Text.Json.JsonSerializer.SerializeToElement("{}");
            }
            else foreign.ControlDetail=definition.ToJsonString();
        }
        return catalog;
    }

    /// <summary>受保护下载和引用写入只绑定已存业务值，拒绝不匹配的实际值和伪造的提交值。</summary>
    [Theory]
    [InlineData("stored",false)]
    [InlineData("cross",true)]
    [InlineData("tree",false)]
    [InlineData("joined",true)]
    [InlineData("stored",false,"string")]
    [InlineData("joined",true,"int64")]
    [InlineData("stored",false,"string",true)]
    [InlineData("joined",true,"int64",true)]
    [InlineData("tree",false,"string",true)]
    [InlineData("cross",true,"int64",true)]
    [InlineData("stored",false,"string",true,true)]
    [InlineData("joined",true,"int64",true,true)]
    [InlineData("tree",false,"string",true,true)]
    [InlineData("cross",true,"int64",true,true)]
    public async Task Published_global_physical_file_parent_uses_stored_form_values(string mode,bool nested,string? upperType=null,
        bool pageUpper=false,bool selectionPage=false)
    {
        const long id=9007199254740993,upperId=9007199254740995,recordId=71,fileId=81;
        var catalog=RecordBoundFileParentCatalog(mode,nested,upperType,pageUpper);
        if(selectionPage)
            catalog.ConfigPages.Single(item=>item.Id=="101").Extra["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id=="501");
        var parent=Assert.Single(registry.PageScope(frozen,page).Parents);
        Assert.Equal(upperType is null?["scope_label"]:new[]{"division_id","scope_label"},parent.PublishedRecord!.SourceFields);

        var infrastructure=System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(SourcePath())!,"../../metadata/files.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,MetadataCatalogComposition.MergePhysical(frozen,infrastructure));
        var authorization=new JoinedFileAuthorization(actor,true,pageId:"501");
        var observer=new FileReferenceMutationObserver(store,registry,authorization,new SnowflakeIdGenerator(29));
        string? stored="可绑定";
        var syncing=false;
        var parentReads=0;
        var upperReads=0;
        var upperVisible=true;
        var upperValue=upperId.ToString();
        var prechecking=false;
        var parentUpperMatches=true;
        var writes=0;
        provider.Scalar=command=>
        {
            Assert.True(syncing);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("FROM `yz_file_ref`",command.CommandText);
            Assert.Equal(fileId,command.Parameters["history_file"].Value);
            return null;
        };
        provider.Read=command=>
        {
            Assert.NotNull(command.Transaction);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            if(sql.Contains("FROM `yz_file_ref`",StringComparison.Ordinal))
                return syncing?new DataTable().CreateDataReader():Row(("record_id",recordId),("field_name","attachments"));
            if(sql.Contains("FROM `yz_file_library`",StringComparison.Ordinal))
            {
                Assert.True(syncing);
                return Row(("id",fileId),("yz_project_id",1L),("status","ready"),("name","sample.txt"),
                    ("size",3L),("access_mode","PROTECTED"),("owner_id",12L));
            }
            if(sql.Contains("FROM `file_derived_parent_child`",StringComparison.Ordinal))
            {
                Assert.Contains("`scope_label`",sql);
                Assert.Equal(syncing,sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
                if(!syncing)Assert.DoesNotContain("`hidden_value`",sql);
                var values=new List<(string,object?)>{("id",recordId),("yz_project_id",1L),("owner_id",id.ToString()),
                    ("attachments","[\"81\"]"),("scope_label",stored)};
                if(upperType is not null)
                {
                    Assert.Contains("`division_id`",sql);
                    values.Add(("division_id",upperValue));
                }
                return Row(values.ToArray());
            }
            if(sql.Split(" FROM ",2)[1].StartsWith("`file_derived_parent_division`",StringComparison.Ordinal))
            {
                Assert.Equal(syncing,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
                Assert.Contains("`enabled`",sql);
                Assert.Contains("`delete_no` IS NULL",sql);
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,29L));
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,upperId));
                upperReads++;
                return upperVisible?Row(("id",upperId)):new DataTable().CreateDataReader();
            }
            Assert.Contains("FROM `file_derived_parent_source`",sql);
            Assert.Equal(syncing,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            Assert.Contains("`delete_no` IS NULL",sql);
            Assert.Equal(pageUpper,sql.Contains("FROM `file_derived_parent_division`",StringComparison.Ordinal));
            if(pageUpper)
            {
                Assert.Contains("EXISTS (SELECT 1 FROM `file_derived_parent_division`",sql);
                Assert.Contains(".`enabled`",sql);
                Assert.Equal(syncing,sql.Contains(" FOR SHARE)",StringComparison.Ordinal));
                if(mode is "tree" or "cross")
                {
                    Assert.Contains("`file_derived_parent_country`",sql);
                    Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,"已停用"));
                }
            }
            if(prechecking)
            {
                Assert.DoesNotContain(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,upperId));
                return PublishedParentRow(sql,id);
            }
            if(mode=="joined")Assert.Contains(".`enabled`",sql);
            var parameters=command.Parameters.Cast<DbParameter>().ToArray();
            if(upperType is not null)
            {
                object expected=upperType=="string"?upperId.ToString():upperId;
                Assert.Contains(parameters,parameter=>Equals(parameter.Value,expected));
                Assert.Equal(upperType=="string",sql.Contains("BINARY (b.`division_id`)",StringComparison.Ordinal));
            }
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,id));
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,29L));
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,12L));
            parentReads++;
            if(stored is null)
                Assert.Contains("=NULL",sql);
            else
                Assert.Contains(parameters,parameter=>parameter.ParameterName.Contains("page_condition",StringComparison.Ordinal)&&
                    Equals(parameter.Value,stored));
            return stored=="可绑定"&&parentUpperMatches?PublishedParentRow(sql,id):new DataTable().CreateDataReader();
        };
        provider.Write=command=>
        {
            Assert.True(syncing);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("INSERT INTO `yz_file_ref`",command.CommandText);
            writes++;
            return 1;
        };
        Task<bool> Download()=>FileReferenceReadAuthorization.CanReadAsync(store,registry,authorization,fileId,actor,default);
        Task<bool> Synchronize()=>session.InTransactionAsync(async()=>
        {
            await observer.BeforeCommitAsync(new("501","file_derived_parent_child",recordId,"1",
                new Dictionary<string,object?>{{"attachments","[\"81\"]"},{"scope_label","可绑定"}},
                false,session.CurrentTransaction!));
            return true;
        });
        Assert.True(await Download());
        stored="拒绝";
        Assert.False(await Download());
        stored=null;
        Assert.False(await Download());
        syncing=true;
        stored="拒绝";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Synchronize());
        Assert.Equal(0,writes);
        Assert.Equal(1,provider.Last!.Rollbacks);
        stored="可绑定";
        Assert.True(await Synchronize());
        Assert.Equal(1,writes);
        Assert.Equal(5,parentReads);
        if(upperType is not null)
        {
            Assert.Equal(5,upperReads);
            upperVisible=false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Synchronize());
            syncing=false;
            Assert.False(await Download());
            upperValue="0"+upperId;
            Assert.False(await Download());
            Assert.Equal(7,upperReads);
            Assert.Equal(5,parentReads);
            Assert.Equal(1,writes);
        }
        if(pageUpper)
        {
            upperVisible=true;
            upperValue=upperId.ToString();
            parentUpperMatches=false;
            Assert.False(await Download());
            Assert.Equal(8,upperReads);
            Assert.Equal(6,parentReads);
            // 业务列表的直接父 ID 预检没有来源记录，此时从父记录的已存外键核对实际发布上级。
            prechecking=true;
            var plan=Metarill.Data.Queries.NonRedundantReads.CompileMultiGlobalParent(catalog,"5","501");
            var found=await session.InReadSnapshotAsync(()=>new Metarill.Data.Queries.NonRedundantReader(session)
                .KeyRowsAsync(plan.BindAccount(actor),[],[id],default,actor.ProjectId));
            Assert.Single(found);
        }

    }

    /// <summary>替身按实际 SQL 投影返回父 ID 和通过校验的级联输入。</summary>
    private static DbDataReader PublishedParentRow(string sql,long id)
    {
        var fields=new List<(string Name,object? Value)>{("id",id)};
        var hasInput=false;
        foreach(System.Text.RegularExpressions.Match alias in System.Text.RegularExpressions.Regex.Matches(sql,
            " AS `(metarill_cross_(?:input|valid)_[0-9]+)`"))
        {
            var name=alias.Groups[1].Value;
            if(name.StartsWith("metarill_cross_valid_",StringComparison.Ordinal))
                fields.Add((name,1L));
            else
            {
                fields.Add((name,hasInput?null:10L));
                hasInput=true;
            }
        }
        return Row(fields.ToArray());
    }

    /// <summary>保留替身返回的实际列名、类型与空值。</summary>
    private static DbDataReader Row(params (string Name,object? Value)[] fields)
    {
        var data=new DataTable();
        foreach(var field in fields)data.Columns.Add(field.Name,field.Value?.GetType()??typeof(string));
        data.Rows.Add(fields.Select(field=>field.Value??DBNull.Value).ToArray());
        return data.CreateDataReader();
    }

    /// <summary>用实际页配置覆盖字段条件，保持来源物理字段与目标已发布路径的类型一致。</summary>
    private static MetadataCatalog RecordBoundFileParentCatalog(string mode,bool nested,string? upperType=null,bool pageUpper=false)
    {
        var catalog=DerivedFileParentCatalog(mode=="tree",mode=="joined"?"joined":null,mode=="stored"?"physical-r1":null);
        var parent=catalog.ConfigPages.Single(page=>page.Id=="101");
        parent.WhereSql="store_id=@current_store_id";
        catalog.ConfigColumns.AddRange([
            new(){Id="55",ConfigTableId="5",YzProjectId="1",ColumnName="scope_label",LogicalType="string"},
            new(){Id="56",ConfigTableId="5",YzProjectId="1",ColumnName="hidden_value",LogicalType="string"}
        ]);
        catalog.ConfigPageColumns.Add(new(){Id="50155",ConfigPageId="501",YzProjectId="1",ConfigColumnId="55",IsShow=1,IsEdit=1});
        if(mode!="stored")catalog.ConfigColumns.Add(new(){Id="91",ConfigTableId="1",YzProjectId="1",ColumnName="manager_id",LogicalType="int64"});
        var term=mode switch{"tree"=>"tree_name","cross"=>"country_name","joined"=>"region_name",_=>"scope_label"};
        var variable=nested?"formParameters.fileDerivedParentChild.scopeLabel":"formParameters.scopeLabel";
        var condition=term+"=@"+variable+" AND manager_id=@current_yz_manager_id";
        if(upperType is not null)
        {
            AddPublishedUpperDivision(catalog,upperType);
            if(pageUpper)
            {
                parent.WhereSql+=" AND division_id=@parentId";
                if(mode is "tree" or "cross")
                    parent.WhereSql+=$" AND {term}<>'已停用'";
            }
            else
                condition+=" AND division_id=@parentId";
        }
        catalog.ConfigPageColumns.Single(field=>field.Id=="50153").Extra["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(
            System.Text.Json.JsonSerializer.Serialize(new{whereSql=condition}));
        catalog.ConfigColumns.Single(column=>column.Id=="54").ControlDetail="""{"accessMode":"PROTECTED","extensions":[".txt"]}""";
        return catalog;
    }

    /// <summary>上级页独立发布，来源业务外键与父字典字段分别保留自己的物理类型。</summary>
    private static void AddPublishedUpperDivision(MetadataCatalog catalog,string type,string dictionaryTable="1",
        string sourceTable="5",string dictionaryPage="101",string sourcePage="501",string sourceType="string")
    {
        catalog.ConfigTables.Add(new(){Id="7",TableName="file_derived_parent_division",YzProjectId="1",IsRongyu=1,
            Extra=new(){["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="71",ConfigTableId="7",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="72",ConfigTableId="7",YzProjectId="1",ColumnName="name",LogicalType="string"},
            new(){Id="73",ConfigTableId="7",YzProjectId="1",ColumnName="enabled",LogicalType="bool"},
            new(){Id="74",ConfigTableId="7",YzProjectId="1",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="75",ConfigTableId="7",YzProjectId="1",ColumnName="store_id",LogicalType="int64"},
            new(){Id="93",ConfigTableId=dictionaryTable,YzProjectId="1",ColumnName="division_id",LogicalType=type,LinkConfigTableId="7",
                ControlKind="List",ControlDetail="""{"tableId":"7","pageId":"701","nameField":"name"}"""},
            new(){Id="57",ConfigTableId=sourceTable,YzProjectId="1",ColumnName="division_id",LogicalType=sourceType,LinkConfigTableId="7",
                ControlKind="List",ControlDetail="""{"tableId":"7","pageId":"701","nameField":"name"}"""}
        ]);
        if(catalog.ConfigTables.Single(table=>table.Id==dictionaryTable).IsRongyu==1)
            catalog.ConfigColumns.Add(new(){Id="94",ConfigTableId=dictionaryTable,YzProjectId="1",ColumnName="division_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("division.name")}});
        catalog.ConfigPages.Add(new(){Id="701",ConfigTableId="7",YzProjectId="1",YzAdminTypeId="900",
            WhereSql="enabled=1 AND store_id=@current_store_id"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="70172",ConfigPageId="701",ConfigColumnId="72",YzProjectId="1",IsShow=1},
            new(){Id=dictionaryPage+"93",ConfigPageId=dictionaryPage,ConfigColumnId="93",YzProjectId="1",IsShow=1,IsEdit=1},
            new(){Id=sourcePage+"57",ConfigPageId=sourcePage,ConfigColumnId="57",YzProjectId="1",IsShow=1,IsEdit=1}
        ]);
    }

    /// <summary>联接终点使用独立全局 List 字典页，既校验显示值，也校验字典自己的固定条件。</summary>
    private static void AddPublishedParentJoin(MetadataCatalog catalog,PageMetadata target,bool joinedOnly)
    {
        var global=System.Text.Json.JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.Add(new(){Id="6",TableName="file_derived_parent_region",YzProjectId="1",IsRongyu=1,
            Extra=new(){["scopeKind"]=global}});
        catalog.ConfigColumns.AddRange([
            new(){Id="61",ConfigTableId="6",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",ConfigTableId="6",YzProjectId="1",ColumnName="name",LogicalType="string"},
            new(){Id="63",ConfigTableId="6",YzProjectId="1",ColumnName="enabled",LogicalType="bool"},
            new(){Id="64",ConfigTableId="6",YzProjectId="1",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="16",ConfigTableId="1",YzProjectId="1",ColumnName="region_id",LogicalType="int64",
                ControlKind="List",LinkConfigTableId="6",ControlDetail="""{"tableId":"6","pageId":"601","nameField":"name"}"""},
            new(){Id="17",ConfigTableId="1",YzProjectId="1",ColumnName="region_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("region.name")}}
        ]);
        catalog.ConfigPages.Add(new(){Id="601",ConfigTableId="6",YzProjectId="1",YzAdminTypeId="900",WhereSql="enabled=1"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="60162",ConfigPageId="601",ConfigColumnId="62",YzProjectId="1",IsShow=1},
            new(){Id="10116",ConfigPageId=target.Id,ConfigColumnId="16",YzProjectId="1",IsShow=1,IsEdit=1},
            new(){Id="10117",ConfigPageId=target.Id,ConfigColumnId="17",YzProjectId="1",IsShow=1}
        ]);
        target.WhereSql=(joinedOnly?"store_id=@current_store_id":target.WhereSql)+" AND region_name='内区'";
    }

    /// <summary>原附件查询与写前校验按发布的文本级联授权，页面无需把匹配路径同时用作父级。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task File_exact_text_cascade_applies_to_lookup_and_reference_validation(bool shared,bool locking)
    {
        const long recordId=9007199254740993;
        const long fileId=9007199254740994;
        const string key="001-A";
        var catalog=FileCrossParentScopeTests.Catalog("file_exact_text","string","string");
        var source=catalog.ConfigPages[0];
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId==source.Id))
            field.ConfigPageId="102";
        source.Id="102";
        source.WhereSql="yz_project_id=@current_yz_project_id";
        source.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("countryId");
        catalog.YzAdminTypes.Add(new(){Id="900",YzProjectId="1"});
        foreach(var publishedPage in catalog.ConfigPages)publishedPage.YzAdminTypeId="900";

        var control=catalog.ConfigColumns.Single(column=>column.Id=="15");
        var definition=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
        definition["levels"]![0]!["idField"]="business_key";
        control.ControlDetail=definition.ToJsonString();
        catalog.ConfigColumns.AddRange([
            new(){Id="209",ConfigTableId="2",ColumnName="business_key",LogicalType="string",ColumnLength="50",IsDbNotNull=1},
            new(){Id="208",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"}
        ]);
        catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{id="210",configTableId="2",isUnique=1}));
        catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{id="211",configIndexId="210",configColumnId="209"}));
        catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql+=" AND store_id=@current_store_id";
        if(shared)
        {
            definition["levels"]![2]!["columnPrefix"]="warehouse";
            catalog.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",ColumnName="warehouse_id",LogicalType="string",
                ControlKind="CascadeTree",LinkConfigTableId="4",ControlDetail=definition.ToJsonString()});
        }

        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id=="102");
        var table=frozen.ConfigTables.Single(item=>item.Id=="1");
        var physical=registry.PhysicalColumns(frozen,table);
        var file=physical.Single(item=>item.ColumnName=="attachments");
        var scope=registry.PageScope(frozen,page);
        Assert.Empty(scope.Crosses);
        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(registry.DerivedExactPlan(frozen,page,file));
        Assert.True(plan.RequiresAccount);
        Assert.DoesNotContain("country_id",plan.OutputTypes.Keys);

        var filesPath=Path.Combine(Path.GetDirectoryName(SourcePath())!,"../../metadata/files.json");
        var infrastructure=System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(filesPath),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=29};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,MetadataCatalogComposition.MergePhysical(frozen,infrastructure));
        var scopeReads=0;
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            var data=new DataTable();
            if(sql.Contains(" FROM `yz_file_ref`",StringComparison.Ordinal))
            {
                Assert.False(locking);
                data.Columns.Add("record_id",typeof(long));
                data.Columns.Add("field_name",typeof(string));
                data.Rows.Add(recordId,"attachments");
                return data.CreateDataReader();
            }

            scopeReads++;
            Assert.Contains("`file_exact_text_country`",sql);
            Assert.Contains(".`business_key`",sql);
            Assert.Contains(".`store_id`",sql);
            Assert.Contains("utf8mb4_bin",sql);
            Assert.Contains(" IN (@filter_1_0)",sql);
            Assert.DoesNotContain("AS `country_id`",sql);
            Assert.Equal(locking,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,29L));
            Assert.Equal(recordId,command.Parameters["@filter_0"].Value);

            // 模拟驱动返回满足条件的源记录，测试固定 SQL 和参数，不替代真实 MySQL 排序规则验收。
            if(Equals(command.Parameters["@filter_1_0"].Value,key))
            {
                data.Columns.Add("attachments",typeof(string));
                var values=new List<object>{System.Text.Json.JsonSerializer.Serialize(new[]{fileId.ToString()})};
                foreach(System.Text.RegularExpressions.Match alias in System.Text.RegularExpressions.Regex.Matches(sql,
                    " AS `(metarill_cross_(?:input|valid)_[0-9]+)`"))
                {
                    var name=alias.Groups[1].Value;
                    data.Columns.Add(name,typeof(long));
                    values.Add(name.StartsWith("metarill_cross_valid_",StringComparison.Ordinal)?1L:DBNull.Value);
                }
                data.Rows.Add(values.ToArray());
            }
            return data.CreateDataReader();
        };
        var allowed=new JoinedFileAuthorization(actor,false,key);
        var denied=new JoinedFileAuthorization(actor,false,"001-a");
        if(locking)
        {
            Task Check(IRuntimeAuthorization authorization)=>FileReferenceReadAuthorization.RequireCurrentUpdateScopeAsync(
                store,registry,authorization,frozen,table,page,file,physical,scope,recordId,actor,default);
            await session.InTransactionAsync(async()=>
            {
                await Check(allowed);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Check(denied));
                return true;
            });
        }
        else
        {
            Assert.True(await FileReferenceReadAuthorization.CanReadAsync(store,registry,allowed,fileId,actor,default));
            Assert.False(await FileReferenceReadAuthorization.CanReadAsync(store,registry,denied,fileId,actor,default));
        }
        Assert.Equal(2,scopeReads);
    }

    /// <summary>全局业务记录的受保护下载和原引用同步共用项目内实时叶名、真实父记录和事务。</summary>
    [Theory]
    [InlineData("string","allowed")]
    [InlineData("int64","leaf-denied")]
    [InlineData("string","parent-deleted")]
    [InlineData("string","allowed",true)]
    [InlineData("int64","outside-parent-page",true)]
    [InlineData("string","allowed",true,true)]
    [InlineData("int64","outside-parent-page",true,true)]
    [InlineData("string","allowed",true,true,true)]
    [InlineData("int64","outside-parent-control",true,false,true)]
    [InlineData("string","allowed",true,true,true,true)]
    [InlineData("int64","outside-upper",true,false,true,true)]
    [InlineData("int64","upper-page-denied",true,false,false,true)]
    [InlineData("string","allowed",true,true,true,false,"flat")]
    [InlineData("int64","outside-form",true,false,true,true,"nested")]
    [InlineData("string","allowed",true,true,false,false,null,true)]
    [InlineData("string","upper-page-denied",true,true,true,false,"flat",true)]
    [InlineData("int64","allowed",true,false,true,true,"nested",true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true)]
    [InlineData("int64","parent-exact-denied",true,false,true,true,"nested",true,true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true,true)]
    [InlineData("int64","parent-exact-denied",true,false,true,true,"nested",true,true,true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true,true,true)]
    [InlineData("int64","parent-exact-denied",true,false,true,true,"nested",true,true,true,true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true,false,false,true)]
    [InlineData("int64","parent-exact-denied",true,false,true,true,"nested",true,true,false,false,true)]
    [InlineData("int64","outside-source-join",true,false,true,true,"nested",true,true,false,false,true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true,false,false,true,true)]
    [InlineData("int64","outside-source-tree",true,false,true,true,"nested",true,true,false,false,true,true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true,true,true,true,false,true)]
    [InlineData("int64","outside-parent-tree",true,false,true,true,"nested",true,true,true,true,true,false,true)]
    [InlineData("string","allowed",true,true,true,false,"flat",false,true,false,false,true,false,false,true)]
    [InlineData("int64","leaf-denied",true,false,true,true,"nested",true,true,false,false,true,true,false,true)]
    public async Task File_exact_project_tree_leaf_scopes_read_and_reference_sync(string type,string scenario,bool globalParent=false,
        bool implicitProject=false,bool parentControl=false,bool parentUpper=false,string? formSlot=null,bool controlUpper=false,
        bool exactParent=false,bool derivedParent=false,bool projectTreeParent=false,bool joinedParent=false,bool sourceTreeCondition=false,
        bool parentTreeCondition=false,bool sourceMatchJoin=false)
    {
        const long recordId=71;
        const long fileId=81;
        const long parentId=9007199254740993;
        const long upperId=9007199254740995;
        const string allowedLeaf="当前叶名";
        const string storedLabel="来源实际表单值";
        var hasUpper=parentUpper||controlUpper;
        var catalog=FileCrossParentScopeTests.Catalog("file_exact_leaf",type,"int64");
        var source=catalog.ConfigTables.Single(item=>item.Id=="1");
        source.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        var page=catalog.ConfigPages.Single(item=>item.Id=="101");
        page.WhereSql=implicitProject?"owner_id=@parentId":"owner_id=@parentId AND yz_project_id=@current_yz_project_id";
        page.YzAdminTypeId="900";
        page.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement(sourceMatchJoin?"regionName":"treeName");
        var admin=new AdminTypeMetadata{Id="900",YzProjectId="1"};
        admin.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("realName");
        catalog.YzAdminTypes.Add(admin);
        foreach(var item in catalog.ConfigPages)item.YzAdminTypeId=admin.Id;
        catalog.ConfigColumns.Single(item=>item.Id=="13").LogicalType=type;
        var control=catalog.ConfigColumns.Single(item=>item.Id=="15");
        control.ColumnName="tree_id";
        control.LinkConfigTableId="2";
        control.ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"file_exact_leaf_country","idField":"id","nameField":"name","parentField":"parent_file_exact_leaf_country_id","rootMode":"blank"}}""";
        var field=catalog.ConfigColumns.Single(item=>item.Id=="17");
        field.ControlDetail="""{"accessMode":"PROTECTED","maxCount":2,"extensions":[".txt"]}""";
        catalog.ConfigColumns.AddRange([
            new(){Id="18",ConfigTableId="1",ColumnName="owner_id",LogicalType=type,LinkConfigTableId="3",YzProjectId="1"},
            new(){Id="27",ConfigTableId="2",ColumnName="parent_file_exact_leaf_country_id",LogicalType="int64",LinkConfigTableId="2",YzProjectId="1"}
        ]);
        catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27",IsShow=1,YzProjectId="1"});
        if(globalParent)
        {
            var parent=catalog.ConfigTables.Single(item=>item.Id=="3");
            parent.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(item=>item.Id=="33");
            catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigColumnId=="33");
            var foreign=catalog.ConfigColumns.Single(item=>item.Id=="18");
            foreign.ControlKind="List";
            foreign.ControlDetail="""{"tableId":"3","pageId":"301","nameField":"name"}""";
            if(parentControl)catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId=parent.Id,ColumnName="manager_id",
                LogicalType="int64",YzProjectId="1"});
            catalog.ConfigPages.Single(item=>item.Id=="301").WhereSql="name='默认父页'";
            catalog.ConfigPages.Add(new(){Id="302",ConfigTableId="3",YzProjectId="1",YzAdminTypeId=admin.Id,WhereSql="name='当前父页'"});
            if(hasUpper)AddExactLeafUpperPage(catalog,type,parentUpper);
            if(exactParent)
            {
                if(derivedParent)AddExactLeafParentMatchTree(catalog,parent,projectTreeParent,type);
                if(joinedParent)AddExactLeafParentMatchJoin(catalog,parent);
                if(!derivedParent&&!joinedParent)catalog.ConfigColumns.Add(new(){Id="382",ConfigTableId=parent.Id,ColumnName="access_tag",LogicalType="string",YzProjectId="1"});
                catalog.ConfigPages.Single(item=>item.Id=="302").Extra["exactDataManageMatchField"]=
                    System.Text.Json.JsonSerializer.SerializeToElement(derivedParent?"accessTreeName":joinedParent?"regionName":"accessTag");
            }
            var listWhere=parentControl?"manager_id=@current_yz_manager_id AND name <> '下拉排除'":"";
            if(formSlot is not null)
            {
                catalog.ConfigColumns.AddRange([
                    new(){Id="190",ConfigTableId=source.Id,ColumnName="scope_label",LogicalType="string",YzProjectId="1"},
                    new(){Id="381",ConfigTableId=parent.Id,ColumnName="scope_label",LogicalType="string",YzProjectId="1"}
                ]);
                catalog.ConfigPageColumns.Add(new(){Id="101190",ConfigPageId=page.Id,ConfigColumnId="190",IsShow=1,IsEdit=1,YzProjectId="1"});
                listWhere+=" AND scope_label=@formParameters."+(formSlot=="nested"?"fileExactLeafSource.":"")+"scopeLabel";
            }
            if(controlUpper)listWhere=(listWhere.Length==0?"":listWhere+" AND ")+"division_id=@parentId";
            if(parentTreeCondition)
            {
                // 旧生成元数据会同时声明叶名和联接标记。实际下拉仍应沿父字典自己的树和区域页求值。
                catalog.ConfigColumns.Add(new(){Id="388",ConfigTableId=parent.Id,ColumnName="access_tree_name",LogicalType="string",YzProjectId="1",
                    Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1)}});
                listWhere+=" AND access_tree_name <> '父树外' AND region_name <> '父区域外'";
            }
            if(joinedParent)page.WhereSql+=" AND region_name <> '业务区外'";
            if(sourceTreeCondition)page.WhereSql+=" AND tree_name <> '业务树外'";
            catalog.ConfigPageColumns.AddRange([
                new(){Id="30232",ConfigPageId="302",ConfigColumnId="32",IsShow=1,YzProjectId="1"},
                new(){Id="10118",ConfigPageId=page.Id,ConfigColumnId=foreign.Id,YzProjectId="1",
                    Extra=new(){["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement(
                        System.Text.Json.JsonSerializer.Serialize(new{pageId="302",whereSql=listWhere}))}}
            ]);
            if(implicitProject)
            {
                page.Extra["type"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
                Assert.False(GlobalSingleRelationTarget.HasIndependentProjectParentPage(catalog,source,page));
                page.Extra.Remove("type");
                var condition=page.WhereSql;
                page.WhereSql+=" AND yz_project_id=2";
                Assert.False(GlobalSingleRelationTarget.HasIndependentProjectParentPage(catalog,source,page));
                page.WhereSql=condition;
            }
            Assert.Equal("302",NonRedundantReads.MultiGlobalParentPageId(catalog,source.Id,page.Id));
        }

        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        if(sourceTreeCondition)
        {
            var publishedSource=frozen.ConfigTables.Single(item=>item.Id==source.Id);
            var publishedPage=frozen.ConfigPages.Single(item=>item.Id==page.Id);
            Assert.NotNull(FileReferenceScope.CompilePage(frozen,publishedSource,publishedPage).LogicalConditionPlan);
            if(!sourceMatchJoin)
                Assert.Contains("tree_name",NonRedundantReads.CompileGlobalExactSingleMatch(frozen,source.Id,page.Id,"tree_name").OutputTypes.Keys);
        }
        var projection=Assert.IsType<NonRedundantReadPlan>(registry.DerivedExactPlan(frozen,
            frozen.ConfigPages.Single(item=>item.Id==page.Id),frozen.ConfigColumns.Single(item=>item.Id==field.Id)));
        if(sourceMatchJoin)
        {
            // 文件投影和生成业务页使用同一个实际来源页的区域联接。
            var business=NonRedundantReads.CompileGlobalExactSingleMatch(frozen,source.Id,page.Id,"region_name");
            Assert.Equal("string",business.OutputTypes["region_name"]);
        }
        var fields=new List<string>{"attachments","id","owner_id","yz_project_id"};
        if(hasUpper)fields.Add("division_id");
        if(formSlot is not null)fields.Add("scope_label");
        Assert.Equal(fields.Order(),projection.OutputTypes.Keys.Order());
        var actor=new RuntimeActor(12,"附件权限",false,"1","900"){StoreId=29};
        var exactParentValue=scenario=="parent-exact-denied"?"其他范围":"字典允许";
        var authorization=new JoinedFileAuthorization(actor,false,scenario=="leaf-denied"?"过期叶名":allowedLeaf,page.Id,
            exactParent?"302":null,exactParentValue);
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var infrastructure=System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(SourcePath())!,"../../metadata/files.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var store=new SqlRowStore(session,MetadataCatalogComposition.MergePhysical(frozen,infrastructure));
        var service=new FileLibraryService(store,registry,new SnowflakeIdGenerator(29),authorization,new());
        var upperUnavailable=scenario=="upper-page-denied";
        var sourceConditionDenied=scenario is "outside-source-join" or "outside-source-tree";
        var parentTreeDenied=scenario=="outside-parent-tree";
        var parentUnavailable=upperUnavailable||parentTreeDenied||scenario is "parent-deleted" or "outside-parent-page" or "outside-parent-control" or "outside-upper" or "outside-form" or "parent-exact-denied";
        if(globalParent)
        {
            if(exactParent)
            {
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMultiGlobalParent(frozen,source.Id,page.Id));
                var exact=Assert.IsType<GlobalExactListParentPlan>(NonRedundantReads.CompileExactGlobalListParent(frozen,source.Id,page.Id));
                var pointReads=0;
                var pointAvailable=exactParentValue=="字典允许"&&!parentTreeDenied;
                provider.Read=command=>
                {
                    pointReads++;
                    Assert.Same(session.CurrentTransaction,command.Transaction);
                    AssertParentExactSql(command);
                    var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
                    Assert.Contains(parentId,values);
                    Assert.Contains(exactParentValue,values);
                    Assert.DoesNotContain(storedLabel,values);
                    return pointAvailable?Row(("id",parentId)):new DataTable().CreateDataReader();
                };
                var sourceOnly=new JoinedFileAuthorization(actor,false,allowedLeaf,page.Id);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>session.InReadSnapshotAsync(()=>
                    exact.ExistsAsync(session,parentId,actor,sourceOnly,false,default)));
                Assert.Equal(0,pointReads);
                Assert.Equal(pointAvailable,await session.InReadSnapshotAsync(()=>
                    exact.ExistsAsync(session,parentId,actor,authorization,false,default)));
                Assert.Equal(1,pointReads);
            }
            var read=NonRedundantReads.CompileGlobalExactSingleCandidate(frozen,source.Id,page.Id,["id","attachments"],["owner_id"],
                null,null,null,projectBusinessRows:true);
            provider.Read=command=>
            {
                Assert.Same(session.CurrentTransaction,command.Transaction);
                Assert.Contains("FROM `file_exact_leaf_area`",command.CommandText);
                var projectParameter="project_scope_"+(type=="string"?"text":"number");
                Assert.Contains("b.`yz_project_id`=@"+projectParameter,command.CommandText);
                Assert.Equal(type=="string"?(object)"1":1L,command.Parameters[projectParameter].Value);
                var parameters=command.Parameters.Cast<DbParameter>().ToArray();
                Assert.Contains(parameters,parameter=>Equals(parameter.Value,"当前父页"));
                Assert.DoesNotContain(parameters,parameter=>Equals(parameter.Value,"默认父页"));
                if(joinedParent)
                {
                    Assert.Contains(parameters,parameter=>Equals(parameter.Value,"业务区外"));
                    Assert.Contains(parameters,parameter=>Equals(parameter.Value,"实际区域页"));
                    Assert.DoesNotContain(parameters,parameter=>Equals(parameter.Value,"默认区域页"));
                }
                if(sourceTreeCondition)AssertSourceTreeCondition(command);
                if(parentTreeCondition)AssertParentControlConditions(command);
                if(hasUpper)
                {
                    Assert.Contains("FROM `file_exact_leaf_division`",command.CommandText);
                    Assert.Contains("AS CHAR)=BINARY CAST(b.`division_id` AS CHAR)",command.CommandText);
                    Assert.Contains(parameters,parameter=>Equals(parameter.Value,actor.StoreId));
                }
                if(formSlot is not null)
                {
                    Assert.Contains(".`scope_label`=b.`scope_label`",command.CommandText);
                    Assert.DoesNotContain(parameters,parameter=>Equals(parameter.Value,storedLabel));
                }
                if(parentControl)AssertListScope(command);
                return new DataTable().CreateDataReader();
            };
            var parentFilter=type=="string"?FixedReadFilter.ForTextParent("owner_id",parentId.ToString(System.Globalization.CultureInfo.InvariantCulture)):
                new FixedReadFilter("owner_id",FixedReadComparison.Equal,parentId);
            await session.InReadSnapshotAsync(()=>new NonRedundantReader(session).KeyRowsAsync(read.BindAccount(actor),
                [parentFilter],[recordId],default,actor.ProjectId));
        }
        var syncing=false;
        var scopeReads=0;
        var joinedScopeReads=0;
        var parents=0;
        var upperReads=0;
        var writes=0;
        provider.Scalar=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            if(command.CommandText.Contains("FROM `yz_file_ref`",StringComparison.Ordinal))
            {
                Assert.True(syncing);
                Assert.Equal(fileId,command.Parameters["history_file"].Value);
                return null;
            }
            parents++;
            Assert.Contains("FROM `file_exact_leaf_area`",command.CommandText);
            Assert.Contains("`delete_no` IS NULL",command.CommandText);
            Assert.Equal(parentId,command.Parameters["parent_id"].Value);
            if(globalParent)
            {
                Assert.DoesNotContain("`yz_project_id`",command.CommandText);
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,"当前父页"));
                Assert.DoesNotContain(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,"默认父页"));
            }
            else Assert.Equal("1",command.Parameters["parent_project"].Value);
            Assert.Equal(syncing,command.CommandText.EndsWith("FOR UPDATE",StringComparison.Ordinal));
            return parentUnavailable?null:parentId;
        };
        provider.Read=command=>
        {
            Assert.NotNull(command.Transaction);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var data=new DataTable();
            var sql=command.CommandText;
            if(sql.Contains("FROM `file_exact_leaf_source`",StringComparison.Ordinal))
            {
                var matchProjection=sourceMatchJoin&&sql.Contains("AS `attachments`",StringComparison.Ordinal);
                if(joinedParent&&!matchProjection&&sql.Contains("JOIN `file_exact_leaf_region`",StringComparison.Ordinal))
                {
                    joinedScopeReads++;
                    var projectParameter="project_scope_"+(type=="string"?"text":"number");
                    Assert.Contains("b.`yz_project_id`=@"+projectParameter,sql);
                    var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
                    Assert.Contains("业务区外",values);
                    Assert.Contains("实际区域页",values);
                    Assert.DoesNotContain("默认区域页",values);
                    Assert.Contains(actor.StoreId,values);
                    if(sourceTreeCondition)AssertSourceTreeCondition(command);
                    Assert.Equal(syncing,sql.EndsWith("FOR SHARE",StringComparison.Ordinal));
                    return sourceConditionDenied?data.CreateDataReader():Row(("id",recordId));
                }
                var exact=matchProjection||sql.Contains("WITH RECURSIVE",StringComparison.Ordinal);
                var includeRow=true;
                if(exact)
                {
                    scopeReads++;
                    Assert.Contains("b.`yz_project_id`=@",sql);
                    Assert.Contains(".`delete_no` IS NULL",sql);
                    if(matchProjection)
                    {
                        Assert.Contains("JOIN `file_exact_leaf_region`",sql);
                        Assert.Matches(@"\.`name`(?: END)?\)* IN \(",sql);
                        var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
                        Assert.Contains("实际区域页",values);
                        Assert.DoesNotContain("默认区域页",values);
                        Assert.Contains(actor.StoreId,values);
                        Assert.DoesNotContain("AS `region_name`",sql);
                    }
                    else
                    {
                        Assert.Contains("`file_exact_leaf_country`",sql);
                        Assert.Contains(".`yz_project_id`=@project_scope_number",sql);
                        Assert.DoesNotContain("AS `tree_name`",sql);
                    }
                    Assert.DoesNotContain(allowedLeaf,sql);
                    var selected=command.Parameters["@filter_1_0"].Value;
                    Assert.Equal(syncing,sql.EndsWith("FOR SHARE",StringComparison.Ordinal));
                    if(syncing)Assert.True(sql.Split("FOR SHARE",StringSplitOptions.None).Length>2);
                    includeRow=Equals(selected,allowedLeaf);
                }
                else Assert.True(syncing);
                var identityType=type=="string"?typeof(string):typeof(long);
                data.Columns.Add("id",typeof(long));
                data.Columns.Add("yz_project_id",identityType);
                data.Columns.Add("owner_id",identityType);
                data.Columns.Add("attachments",typeof(string));
                if(hasUpper)data.Columns.Add("division_id",identityType);
                if(formSlot is not null)data.Columns.Add("scope_label",typeof(string));
                if(includeRow)data.Rows.Add(recordId,type=="string"?"1":(object)1L,
                    type=="string"?parentId.ToString(System.Globalization.CultureInfo.InvariantCulture):(object)parentId,"[\"81\"]");
                if(hasUpper&&includeRow)data.Rows[0]["division_id"]=type=="string"?upperId.ToString(System.Globalization.CultureInfo.InvariantCulture):(object)upperId;
                if(formSlot is not null&&includeRow)data.Rows[0]["scope_label"]=storedLabel;
            }
            else if((parentControl||hasUpper)&&sql.Contains("FROM `file_exact_leaf_area`",StringComparison.Ordinal))
            {
                parents++;
                Assert.Equal(syncing,sql.EndsWith("FOR SHARE",StringComparison.Ordinal));
                if(parentControl)AssertListScope(command);
                if(formSlot is not null)
                {
                    Assert.Contains(".`scope_label`=@",sql);
                    Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,storedLabel));
                }
                if(exactParent)
                {
                    AssertParentExactSql(command);
                    Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,exactParentValue));
                }
                if(hasUpper)
                {
                    Assert.Equal(parentUpper,sql.Contains("FROM `file_exact_leaf_division`",StringComparison.Ordinal));
                    var expected=type=="string"?(object)upperId:upperId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,expected));
                }
                data.Columns.Add("id",typeof(long));
                if(!parentUnavailable)data.Rows.Add(parentId);
            }
            else if(hasUpper&&sql.Contains("FROM `file_exact_leaf_division`",StringComparison.Ordinal))
            {
                upperReads++;
                Assert.Equal(syncing,sql.EndsWith("FOR SHARE",StringComparison.Ordinal));
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,actor.StoreId));
                data.Columns.Add("id",typeof(long));
                if(!upperUnavailable)data.Rows.Add(upperId);
            }
            else if(sql.Contains("FROM `yz_file_library`",StringComparison.Ordinal))
            {
                Assert.True(syncing);
                foreach(var name in new[]{"id","yz_project_id","status","name","size","access_mode","owner_id"})data.Columns.Add(name,typeof(object));
                data.Rows.Add(fileId,1L,"ready","sample.txt",3L,"PROTECTED",actor.AccountId);
            }
            else
            {
                Assert.Contains("FROM `yz_file_ref`",sql);
                data.Columns.Add("record_id",typeof(long));
                data.Columns.Add("field_name",typeof(string));
                if(!syncing)data.Rows.Add(recordId,"attachments");
            }
            return data.CreateDataReader();
        };
        provider.Write=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("INSERT INTO `yz_file_ref`",command.CommandText);
            writes++;
            return 1;
        };

        var allowed=scenario=="allowed";
        Assert.Equal(allowed,await FileReferenceReadAuthorization.CanReadAsync(store,registry,authorization,fileId,actor,default));
        syncing=true;
        var request=new FileReferenceSyncRequest(page.Id,source.Id,field.Id,source.TableName,recordId.ToString(),
            parentId.ToString(System.Globalization.CultureInfo.InvariantCulture),field.ColumnName,["81"]);
        if(allowed)await service.SynchronizeReferencesAsync(request);
        else await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(request));
        Assert.Equal(sourceConditionDenied?0:parentUnavailable?1:2,scopeReads);
        Assert.Equal(joinedParent?(parentUnavailable?1:2):0,joinedScopeReads);
        Assert.Equal(upperUnavailable?0:scenario=="leaf-denied"||sourceConditionDenied?1:2,parents);
        Assert.Equal(hasUpper?(scenario=="leaf-denied"||sourceConditionDenied?1:2):0,upperReads);
        Assert.Equal(allowed?1:0,writes);
        Assert.Equal(allowed?0:1,provider.Last!.Rollbacks);

        // 页面固定条件须从当前项目的真实树节点取叶名，不能退回缓存或其它项目的树。
        static void AssertSourceTreeCondition(DbCommand command)
        {
            Assert.Contains("WITH RECURSIVE",command.CommandText);
            Assert.Contains("`file_exact_leaf_country`",command.CommandText);
            Assert.Contains(".`yz_project_id`=@project_scope_number",command.CommandText);
            Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,"业务树外"));
        }

        void AssertListScope(DbCommand command)
        {
            Assert.Contains(".`manager_id`=@",command.CommandText);
            Assert.DoesNotContain("下拉排除",command.CommandText);
            var parameters=command.Parameters.Cast<DbParameter>().ToArray();
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,actor.AccountId));
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,"下拉排除"));
        }

        void AssertParentExactSql(DbCommand command)
        {
            var sql=command.CommandText;
            if(joinedParent)
            {
                Assert.Contains("JOIN `file_exact_leaf_region`",sql);
                if(!derivedParent)Assert.Matches(@"\.`name`(?: END)?\)* IN \(",sql);
                var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
                Assert.Contains("实际区域页",values);
                Assert.DoesNotContain("默认区域页",values);
                Assert.Contains(actor.StoreId,values);
            }
            if(!joinedParent&&!derivedParent)Assert.Contains(".`access_tag` IN",sql);
            if(derivedParent)
            {
                Assert.Contains("WITH RECURSIVE",sql);
                Assert.Contains(projectTreeParent?"`file_exact_leaf_country`":"`file_exact_leaf_parent_tree`",sql);
                if(projectTreeParent)
                    Assert.Contains(".`yz_project_id`=@project_scope_",sql);
                Assert.Contains(" IN (",sql);
            }
            if(parentTreeCondition)AssertParentControlConditions(command);
        }

        static void AssertParentControlConditions(DbCommand command)
        {
            Assert.Contains("WITH RECURSIVE",command.CommandText);
            Assert.Contains("`file_exact_leaf_country`",command.CommandText);
            Assert.Contains(".`yz_project_id`=@project_scope_number",command.CommandText);
            var values=command.Parameters.Cast<DbParameter>().Select(parameter=>parameter.Value).ToArray();
            Assert.Contains("父树外",values);
            Assert.Contains("父区域外",values);
        }
    }

    /// <summary>父字典通过实际下拉页的联接名称匹配精确权限。</summary>
    private static void AddExactLeafParentMatchJoin(MetadataCatalog catalog,TableMetadata parent)
    {
        parent.IsRongyu=0;
        catalog.ConfigTables.Add(new(){Id="6",TableName="file_exact_leaf_region",YzProjectId="1",IsRongyu=0,
            Extra=new(){["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="61",ConfigTableId="6",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",ConfigTableId="6",YzProjectId="1",ColumnName="name",LogicalType="string"},
            new(){Id="63",ConfigTableId="6",YzProjectId="1",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="64",ConfigTableId="6",YzProjectId="1",ColumnName="store_id",LogicalType="int64"},
            new(){Id="65",ConfigTableId="6",YzProjectId="1",ColumnName="region_scope",LogicalType="string"},
            new(){Id="382",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="region_id",LogicalType="int64",LinkConfigTableId="6",
                ControlKind="List",ControlDetail="""{"tableId":"6","pageId":"601","nameField":"name"}"""},
            new(){Id="383",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="region_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("region.name")}},
            new(){Id="191",ConfigTableId="1",YzProjectId="1",ColumnName="region_id",LogicalType="int64",LinkConfigTableId="6",
                ControlKind="List",ControlDetail="""{"tableId":"6","pageId":"601","nameField":"name"}"""},
            new(){Id="192",ConfigTableId="1",YzProjectId="1",ColumnName="region_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("region.name")}}
        ]);
        catalog.ConfigPages.AddRange([
            new(){Id="601",ConfigTableId="6",YzProjectId="1",YzAdminTypeId="900",WhereSql="region_scope='默认区域页'"},
            new(){Id="602",ConfigTableId="6",YzProjectId="1",YzAdminTypeId="900",WhereSql="region_scope='实际区域页' AND store_id=@current_store_id"}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="60162",ConfigPageId="601",ConfigColumnId="62",YzProjectId="1",IsShow=1},
            new(){Id="60262",ConfigPageId="602",ConfigColumnId="62",YzProjectId="1",IsShow=1},
            new(){Id="302382",ConfigPageId="302",ConfigColumnId="382",YzProjectId="1",IsShow=1,IsEdit=1,
                Extra=new(){["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement("""{"pageId":"602"}""")}},
            new(){Id="101191",ConfigPageId="101",ConfigColumnId="191",YzProjectId="1",IsShow=1,IsEdit=1,
                Extra=new(){["controlDetail"]=System.Text.Json.JsonSerializer.SerializeToElement("""{"pageId":"602"}""")}}
        ]);
    }

    /// <summary>父字典按自己发布的非冗余自树叶名匹配，来源继续使用自己的项目内树。</summary>
    private static void AddExactLeafParentMatchTree(MetadataCatalog catalog,TableMetadata parent,bool projectTree,string projectType)
    {
        parent.IsRongyu=0;
        if(projectTree)
        {
            var accessTree=catalog.ConfigColumns.Single(item=>item.Id=="15");
            catalog.ConfigColumns.AddRange([
                new(){Id="33",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="yz_project_id",LogicalType=projectType},
                new(){Id="387",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="access_tree_id",LogicalType="int64",
                    LinkConfigTableId=accessTree.LinkConfigTableId,ControlKind="CascadeTree",ControlDetail=accessTree.ControlDetail}
            ]);
            foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId==parent.Id))
                page.WhereSql+=" AND yz_project_id=@current_yz_project_id";
            return;
        }
        catalog.ConfigTables.Add(new(){Id="6",TableName="file_exact_leaf_parent_tree",YzProjectId="1",IsRongyu=1,
            Extra=new(){["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="61",ConfigTableId="6",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",ConfigTableId="6",YzProjectId="1",ColumnName="name",LogicalType="string"},
            new(){Id="63",ConfigTableId="6",YzProjectId="1",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="64",ConfigTableId="6",YzProjectId="1",ColumnName="parent_file_exact_leaf_parent_tree_id",LogicalType="int64",LinkConfigTableId="6"},
            new(){Id="382",ConfigTableId=parent.Id,YzProjectId="1",ColumnName="access_tree_id",LogicalType="int64",LinkConfigTableId="6",
                ControlKind="CascadeTree",ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"file_exact_leaf_parent_tree","idField":"id","nameField":"name","parentField":"parent_file_exact_leaf_parent_tree_id","rootMode":"blank"}}"""}
        ]);
        catalog.ConfigPages.Add(new(){Id="601",ConfigTableId="6",YzProjectId="1",YzAdminTypeId="900"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="60162",ConfigPageId="601",ConfigColumnId="62",YzProjectId="1",IsShow=1},
            new(){Id="60164",ConfigPageId="601",ConfigColumnId="64",YzProjectId="1",IsShow=1}
        ]);
    }

    /// <summary>实际父页和来源分别保存上级键，使用不同物理类型验证规范比较。</summary>
    private static void AddExactLeafUpperPage(MetadataCatalog catalog,string type,bool pageUpper)
    {
        const string control="""{"tableId":"7","pageId":"701","nameField":"name"}""";
        catalog.ConfigTables.Add(new(){Id="7",TableName="file_exact_leaf_division",YzProjectId="1",IsRongyu=1,
            Extra=new(){["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="71",ConfigTableId="7",YzProjectId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="72",ConfigTableId="7",YzProjectId="1",ColumnName="name",LogicalType="string"},
            new(){Id="73",ConfigTableId="7",YzProjectId="1",ColumnName="store_id",LogicalType="int64"},
            new(){Id="74",ConfigTableId="7",YzProjectId="1",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="19",ConfigTableId="1",YzProjectId="1",ColumnName="division_id",LogicalType=type,LinkConfigTableId="7",
                ControlKind="List",ControlDetail=control},
            new(){Id="39",ConfigTableId="3",YzProjectId="1",ColumnName="division_id",LogicalType=type=="string"?"int64":"string",LinkConfigTableId="7",
                ControlKind="List",ControlDetail=control}
        ]);
        catalog.ConfigPages.Add(new(){Id="701",ConfigTableId="7",YzProjectId="1",YzAdminTypeId="900",WhereSql="store_id=@current_store_id"});
        if(pageUpper)catalog.ConfigPages.Single(item=>item.Id=="302").WhereSql+=" AND division_id=@parentId";
        catalog.ConfigPageColumns.AddRange([
            new(){Id="70172",ConfigPageId="701",ConfigColumnId="72",YzProjectId="1",IsShow=1},
            new(){Id="10119",ConfigPageId="101",ConfigColumnId="19",YzProjectId="1",IsShow=1,IsEdit=1},
            new(){Id="30239",ConfigPageId="302",ConfigColumnId="39",YzProjectId="1",IsShow=1,IsEdit=1}
        ]);
    }

    /// <summary>原附件更新校验对物理和联接TIME字段使用原写事务及有类型的微秒参数。</summary>
    [Theory]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,false)]
    [InlineData(true,false)]
    public async Task File_exact_time_uses_typed_values_in_current_read(bool derived,bool valid)
    {
        var catalog=FileSharedCrossParentScopeTests.JoinedExactCatalog(derived,"unparented");
        var source=catalog.ConfigPages.Single(item=>item.Id=="102");
        if(derived)
        {
            catalog.ConfigColumns.Add(new(){Id="66",ConfigTableId="6",ColumnName="shift_time",LogicalType="time",YzProjectId="1"});
            var match=catalog.ConfigColumns.Single(item=>item.Id=="20");
            match.LogicalType="time";
            match.Extra["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("branch.shift_time");
        }
        else
        {
            source.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("shiftTime");
            catalog.ConfigColumns.Add(new(){Id="69",ConfigTableId="1",ColumnName="shift_time",LogicalType="time",YzProjectId="1"});
        }
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var page=frozen.ConfigPages.Single(item=>item.Id==source.Id);
        var table=frozen.ConfigTables.Single(item=>item.Id==page.ConfigTableId);
        var physical=registry.PhysicalColumns(frozen,table);
        var file=physical.Single(item=>item.ColumnName=="attachments");
        var actor=new RuntimeActor(12,"测试",false,"1","900"){StoreId=21};
        var text=valid?"-30:01:02.123456":"839:00:00";
        var authorization=new JoinedFileAuthorization(actor,false,text);
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,frozen);
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.NotNull(command.Transaction);
            Assert.Contains("`shift_time`",command.CommandText);
            Assert.DoesNotContain(text,command.CommandText);
            Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>
                Equals(parameter.Value,Metarill.Core.Contracts.SqlTimeValue.ParseText(text))&&
                command.CommandText.Contains(parameter.ParameterName,StringComparison.Ordinal));
            Assert.EndsWith(derived?"FOR SHARE":"FOR UPDATE",command.CommandText,StringComparison.Ordinal);
            return new DataTable().CreateDataReader();
        };
        await session.InTransactionAsync(async()=>
        {
            Task Check()=>FileReferenceReadAuthorization.RequireCurrentUpdateScopeAsync(store,registry,authorization,
                frozen,table,page,file,physical,registry.PageScope(frozen,page),97,actor,default);
            if(valid)await Assert.ThrowsAsync<UnauthorizedAccessException>(Check);
            else await Assert.ThrowsAsync<ArgumentOutOfRangeException>(Check);
            return true;
        });
        Assert.Equal(valid?1:0,provider.Last?.Command?.Executions??0);
    }

    /// <summary>固定测试身份只获一张来源页的精确数据范围，其他页拒绝。</summary>
    private sealed class JoinedFileAuthorization(RuntimeActor actor,bool unrestricted,string permittedValue="分组甲",string pageId="102",
        string? parentPageId=null,string? parentValue=null):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string requestedPageId,string operation)
        {
            if(requestedPageId!=pageId&&requestedPageId!=parentPageId)throw new UnauthorizedAccessException();
        }
        public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
        {
            RequirePagePermission(pageId,operation);
            return unrestricted?ExactDataManageValues.Unrestricted:
                new(true,System.Text.Json.JsonSerializer.SerializeToElement(pageId==parentPageId?parentValue:permittedValue));
        }
    }

    /// <summary>只放行当前测试项目明确选用的源记录动作。</summary>
    private sealed class ReferenceSyncAuthorization(bool match, long? storeId = null, string action = "update") : IRuntimeAuthorization
    {
        internal List<string> Operations { get; } = [];
        internal int ExactCalls;
        public ExactDataManageValues ResolveExactDataManage(string pageId, string operation, string managerField)
        {
            Assert.Equal(("20", "update", "department_id"), (pageId, operation, managerField));
            ExactCalls++;
            return new(true, match ? System.Text.Json.JsonSerializer.SerializeToElement(1) : null);
        }
        public RuntimeActor RequireActor() => new RuntimeActor(2, "测试", false, "1", "3") { StoreId = storeId };
        public void RequireFileSourcePagePermission(string pageId) => Assert.Equal("20", pageId);
        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal("20", pageId);
            Assert.Equal(action, operation);
            Operations.Add(operation);
        }
    }

    /// <summary>全局业务来源仍按实际行项目读取，共享父与物理父范围使用同一个业务父键。</summary>
    [Theory]
    [InlineData("string", true)]
    [InlineData("int64", true)]
    [InlineData("string", false)]
    [InlineData("int64", false)]
    public async Task Global_shared_file_source_requires_the_current_row_project(string projectType, bool redundant)
    {
        const long recordId=71;
        const long fileId=81;
        const long countryId=9007199254740993L;
        const string country="9007199254740993";
        var catalog=redundant?FileRedundantSharedParentScopeTests.Catalog("string","int64"):
            FileSharedCrossParentScopeTests.Catalog("string","int64");
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        source.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        catalog.ConfigColumns.Single(column=>column.Id=="13").LogicalType=projectType;
        var page=catalog.ConfigPages.Single(item=>item.Id=="105");
        if(!redundant)
        {
            catalog.YzAdminTypes.Add(new(){Id="9",YzProjectId=catalog.YzProjectId});
            foreach(var sourcePage in catalog.ConfigPages.Where(item=>item.ConfigTableId==source.Id))
                sourcePage.YzAdminTypeId="9";
        }
        page.IsSave=1;
        var file=catalog.ConfigColumns.Single(column=>column.Id=="17");
        file.ControlDetail="""{"accessMode":"PROTECTED","maxCount":2,"extensions":[".txt"]}""";
        var registry=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(registry.Catalogs);
        var scope=registry.PageScope(frozen,frozen.ConfigPages.Single(item=>item.Id==page.Id));
        var cross=Assert.Single(scope.Crosses);
        Assert.Equal(!redundant,cross.IsShared);
        Assert.Equal(redundant?["country_id"]:new[]{"area_id","country_id","place_id","warehouse_id"},
            cross.StorageNames.Order(StringComparer.Ordinal));
        Assert.Equal("owner_country_id",Assert.Single(scope.Parents).Source.ColumnName);

        var actor=new RuntimeActor(12,"项目附件",false,"1","9");
        var authorization=new JoinedFileAuthorization(actor,true,pageId:page.Id);
        object projectValue=projectType=="string"?"1":1L;
        var rowInProject=true;
        var syncing=false;
        var parentReads=0;
        var writes=0;
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var infrastructure=System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(SourcePath())!,"../../metadata/files.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var store=new SqlRowStore(session,MetadataCatalogComposition.MergePhysical(frozen,infrastructure));
        var service=new FileLibraryService(store,registry,new SnowflakeIdGenerator(29),authorization,new());
        provider.Read=command=>
        {
            Assert.NotNull(command.Transaction);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            if(sql.Contains("FROM `file_shared_source`",StringComparison.Ordinal))
            {
                var projectParameter=command.Parameters.Contains("project_id")?"project_id":"project";
                Assert.Contains("`yz_project_id`=@"+projectParameter,sql);
                Assert.Equal(projectValue,command.Parameters[projectParameter].Value);
                Assert.Equal(syncing,sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
                return rowInProject?Row(("id",recordId),("yz_project_id",projectValue),("attachments","[\"81\"]"),
                    ("country_id",country),("owner_country_id",country),("area_id",null),("place_id",null),
                    ("warehouse_id",null)):new DataTable().CreateDataReader();
            }
            if(sql.Contains("FROM `file_shared_country`",StringComparison.Ordinal))
            {
                parentReads++;
                Assert.Contains("`enabled`=",sql);
                Assert.Contains("`yz_project_id`=@project",sql);
                Assert.Equal(countryId,command.Parameters["node"].Value);
                Assert.Equal(1L,command.Parameters["project"].Value);
                Assert.Equal(syncing,sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
                return Row(("id",countryId));
            }
            if(sql.Contains("FROM `yz_file_library`",StringComparison.Ordinal))
                return Row(("id",fileId),("yz_project_id",1L),("status","ready"),("name","sample.txt"),
                    ("size",3L),("access_mode","PROTECTED"),("owner_id",actor.AccountId));
            Assert.Contains("FROM `yz_file_ref`",sql);
            return syncing?new DataTable().CreateDataReader():Row(("record_id",recordId),("field_name","attachments"));
        };
        provider.Scalar=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            if(command.CommandText.Contains("FROM `yz_file_ref`",StringComparison.Ordinal))
            {
                Assert.Equal(fileId,command.Parameters["history_file"].Value);
                Assert.EndsWith(" FOR UPDATE",command.CommandText);
                return null;
            }
            Assert.Contains("FROM `file_shared_country`",command.CommandText);
            Assert.Equal(countryId,command.Parameters["parent_id"].Value);
            Assert.Equal(1L,command.Parameters["parent_project"].Value);
            Assert.Equal(syncing,command.CommandText.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            parentReads++;
            return countryId;
        };
        provider.Write=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("INSERT INTO `yz_file_ref`",command.CommandText);
            writes++;
            return 1;
        };

        var request=new FileReferenceSyncRequest(page.Id,source.Id,file.Id,source.TableName,"71",country,file.ColumnName,["81"]);
        Task<bool> CanRead()=>FileReferenceReadAuthorization.CanReadAsync(store,registry,authorization,fileId,actor,default);
        Assert.True(await CanRead());
        Assert.Equal(2,parentReads);
        rowInProject=false;
        Assert.False(await CanRead());
        syncing=true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(request));
        Assert.Equal(2,parentReads);
        Assert.Equal(0,writes);
        Assert.Equal(1,provider.Last!.Rollbacks);
        rowInProject=true;
        await service.SynchronizeReferencesAsync(request);
        Assert.Equal(4,parentReads);
        Assert.Equal(1,writes);
    }

    /// <summary>实际独立及共享父路径逐层发送参数。账号不满足任一级条件时不能取得文件父范围。</summary>
    [Theory]
    [InlineData(false,false,false,false)]
    [InlineData(false,true,true,false)]
    [InlineData(true,false,true,false)]
    [InlineData(true,true,false,false)]
    [InlineData(false,false,true,true)]
    [InlineData(true,true,false,true)]
    public async Task Logical_file_parent_binds_real_account_on_each_target(bool shared,bool global,bool locking,bool redundant)
    {
        const long storeId=9007199254740993L;
        const long merchantId=9007199254740994L;
        var catalog=redundant?FileRedundantSharedParentScopeTests.Catalog("string","int64"):
            shared?FileSharedCrossParentScopeTests.Catalog("string","int64"):
            FileCrossParentScopeTests.Catalog("file_actor","string","int64");
        if(redundant)
        {
            // 只给本轮两条路径提供相同来源归属，移除指向同一目标的独立 List。
            catalog.ConfigPages.RemoveAll(page=>page.Id=="105"||!shared&&page.Id=="104");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="105"||field.ConfigColumnId=="18"||
                !shared&&(field.ConfigPageId=="104"||field.ConfigColumnId=="16"));
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="18"||!shared&&column.Id=="16");
            foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))
                page.WhereSql+=" AND store_id=@current_store_id AND merchant_id=@current_merchant_id";
            catalog.ConfigColumns.Add(new(){Id="190",ConfigTableId="1",ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigColumns.Add(new(){Id="191",ConfigTableId="1",ColumnName="merchant_id",LogicalType="string"});
        }
        var country=catalog.ConfigTables.Single(table=>table.Id=="2");
        var countryPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var areaPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        if(global)
        {
            country.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
            countryPage.WhereSql="enabled=1";
        }
        countryPage.WhereSql+=" AND store_id=@current_store_id";
        areaPage.WhereSql+=" AND merchant_id=@current_merchant_id";
        catalog.ConfigColumns.Add(new(){Id="290",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="390",ConfigTableId="3",ColumnName="merchant_id",LogicalType="string"});
        var sourcePage=redundant?catalog.ConfigPages.Single(page=>page.Id==(shared?"104":"103")):catalog.ConfigPages[0];
        if(!redundant)sourcePage.WhereSql+=" AND country_name <> '排除'";
        var scope=FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],sourcePage);
        Assert.Equal(!redundant,scope.LogicalConditionPlan is not null);
        var stored=new Dictionary<string,object?>{{"country_id",redundant?"99":null},{"area_id",null},{"place_id",shared?null:"30"}};
        if(shared)stored.Add("warehouse_id","30");
        var actor=new RuntimeActor(14,"账号",false,"1","3"){ StoreId=storeId,MerchantId=merchantId };

        var executions=new List<(long Node,DbTransaction? Transaction)>();
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused"},null,provider);
        var rowStore=new SqlRowStore(session,catalog);
        provider.Read=command=>
        {
            var id=Assert.IsType<long>(command.Parameters["node"].Value);
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            executions.Add((id,command.Transaction));
            var data=new DataTable();
            data.Columns.Add("id",typeof(long));
            if(id!=10)data.Columns.Add("parent",typeof(long));
            if(id==10)
            {
                Assert.Contains("`store_id`=",command.CommandText);
                Assert.Equal(!global,command.CommandText.Contains("`yz_project_id`=",StringComparison.Ordinal));
                if(command.Parameters.Cast<DbParameter>().Any(parameter=>Equals(parameter.Value,storeId)))
                    data.Rows.Add(10L);
            }
            else if(id==20)
            {
                Assert.Contains("`merchant_id`=",command.CommandText);
                Assert.Contains(command.Parameters.Cast<DbParameter>(),parameter=>Equals(parameter.Value,"9007199254740994"));
                data.Rows.Add(20L,10L);
            }
            else
            {
                Assert.Equal(30L,id);
                data.Rows.Add(30L,20L);
            }
            return data.CreateDataReader();
        };

        Task<long[]> Read(RuntimeActor identity)=>FileCrossParentScope.ValuesAsync(scope.Crosses,rowStore,stored,identity,locking,default);
        // 归属在打开连接前绑定，管理员状态也不能替代真实门店。
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Read(actor with { StoreId=null,IsAdministrator=true }));
        Assert.Equal(0,provider.Connections);

        async Task<bool> Check()
        {
            Assert.Equal(redundant?30L:10L,Assert.Single(await Read(actor)));
            Assert.Equal(new[]{30L,20L,10L},executions.Select(item=>item.Node));
            Assert.All(executions,item=>Assert.Same(session.CurrentTransaction,item.Transaction));
            executions.Clear();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Read(actor with { StoreId=91 }));
            Assert.Equal(new[]{30L,20L,10L},executions.Select(item=>item.Node));
            return true;
        }
        if(locking)await session.InTransactionAsync(Check);
        else await session.InReadSnapshotAsync(Check,default);
    }


    /// <summary>附件父节点复用递归候选 SQL，始终在原快照或写事务内核对实际嵌套范围。</summary>
    [Theory]
    [InlineData(false,false,"ordinary",false,false)]
    [InlineData(true,true,"ordinary",false,false)]
    [InlineData(false,true,"row-project",false,false)]
    [InlineData(true,false,"without-project",false,false)]
    [InlineData(false,true,"ordinary",true,false)]
    [InlineData(true,false,"without-project",true,false)]
    [InlineData(false,false,"ordinary",false,true)]
    [InlineData(true,true,"ordinary",true,true)]
    public async Task Logical_file_parent_checks_recursive_candidate_condition(bool shared,bool locking,string mode,bool redundant,bool int32Key)
    {
        const long storeId=9007199254740993L;
        var catalog=shared?FileSharedCrossParentScopeTests.Catalog("string","int64"):
            FileCrossParentScopeTests.Catalog("file_nested","string","int64");
        var country=catalog.ConfigTables.Single(item=>item.Id=="2");
        country.IsRongyu=0;
        var candidatePage=catalog.ConfigPages.Single(item=>item.Id=="201");
        if(int32Key)
        {
            const string keyId="295", indexId="296";
            catalog.ConfigColumns.Add(new(){Id=keyId,ConfigTableId=country.Id,ColumnName="business_key",
                LogicalType="int32",IsDbNotNull=1});
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==country.Id&&column.ColumnName=="yz_project_id");
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id=indexId,configTableId=country.Id,isUnique=1,indexName="uniq_project_business"}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="297",configIndexId=indexId,configColumnId=project.Id,sortNo=1}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="298",configIndexId=indexId,configColumnId=keyId,sortNo=2}));
            foreach(var control in catalog.ConfigColumns.Where(column=>column.ConfigTableId=="1"&&column.ControlKind=="CascadeTree"))
            {
                var detail=JsonNode.Parse(control.ControlDetail)!;
                detail["levels"]![0]!["idField"]="business_key";
                control.ControlDetail=detail.ToJsonString();
            }
        }
        if(mode!="ordinary")
        {
            country.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
            country.YzProjectId=catalog.YzProjectId;
            candidatePage.YzProjectId=catalog.YzProjectId;
            candidatePage.YzAdminTypeId="9";
            catalog.YzAdminTypes.Add(new(){Id="9",YzProjectId=catalog.YzProjectId});
            candidatePage.WhereSql="enabled=1";
        }
        if(mode=="without-project")
        {
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==country.Id&&column.ColumnName=="yz_project_id");
            catalog.ConfigColumns.Remove(project);
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project.Id);
        }
        candidatePage.WhereSql+=" AND scope_zone_name <> '排除区域' AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new(){Id="290",ConfigTableId=country.Id,ColumnName="store_id",LogicalType="int64"});
        var prefix=country.TableName+"_scope";
        foreach(var (id,role) in new[]{("91","zone"),("92","site")})
        {
            catalog.ConfigTables.Add(new(){Id=id,TableName=prefix+"_"+role,IsRongyu=1});
            catalog.ConfigColumns.AddRange([
                new(){Id=id+"01",ConfigTableId=id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id=id+"02",ConfigTableId=id,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id=id+"03",ConfigTableId=id,ColumnName="name",LogicalType="string"}
            ]);
            catalog.ConfigPages.Add(new(){Id=id+"0",ConfigTableId=id,WhereSql="yz_project_id=@current_yz_project_id"});
            catalog.ConfigPageColumns.Add(new(){Id=id+"003",ConfigPageId=id+"0",ConfigColumnId=id+"03",IsShow=1});
        }
        catalog.ConfigColumns.Add(new(){Id="9204",ConfigTableId="92",ColumnName="zone_id",LogicalType="int64",LinkConfigTableId="91"});
        catalog.ConfigPageColumns.Add(new(){Id="92004",ConfigPageId="920",ConfigColumnId="9204",IsShow=1});
        catalog.ConfigColumns.Add(new(){Id="291",ConfigTableId=country.Id,ColumnName="scope_site_id",LogicalType="int64",
            ControlKind="CascadeTree",LinkConfigTableId="92",ControlDetail=System.Text.Json.JsonSerializer.Serialize(new
            {
                sourceMode="crossTable",
                levels=new object[]{
                    new{table=prefix+"_zone",nameField="name",columnPrefix="scope_zone"},
                    new{table=prefix+"_site",nameField="name",columnPrefix="scope_site",parentField="zone_id"}
                }
            })});
        var source=catalog.ConfigTables.Single(item=>item.Id=="1");
        if(redundant)
        {
            source.IsRongyu=1;
            if(!catalog.YzAdminTypes.Any(item=>item.Id=="9"))
                catalog.YzAdminTypes.Add(new(){Id="9",YzProjectId=catalog.YzProjectId});
            foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigPages))
                record.YzProjectId=catalog.YzProjectId;
            foreach(var page in catalog.ConfigPages)
            {
                page.YzAdminTypeId="9";
                if(page.ConfigTableId==source.Id)page.WhereSql+=" AND store_id=@current_store_id";
            }
            catalog.ConfigColumns.Add(new(){Id="191",ConfigTableId=source.Id,ColumnName="store_id",LogicalType="int64"});
        }
        var scope=FileReferenceScope.CompilePage(catalog,source,catalog.ConfigPages.Single(item=>item.Id=="101"));
        var parent=Assert.Single(scope.Crosses);
        Assert.Equal(redundant,parent.SourceId.StartsWith("r1:",StringComparison.Ordinal));
        if(redundant)Assert.Equal("country_id",Assert.Single(parent.StorageNames));
        var stored=new Dictionary<string,object?>{{"country_id","10"},{"area_id",null},{"place_id",null}};
        if(shared)stored.Add("warehouse_id",null);
        var actor=new RuntimeActor(14,"候选附件账号",false,"1","3"){StoreId=storeId};
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,catalog);
        var reads=0;
        provider.Read=command=>
        {
            reads++;
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains(prefix+"_zone",command.CommandText);
            Assert.Contains(prefix+"_site",command.CommandText);
            Assert.Contains("@mt_candidate_",command.CommandText);
            Assert.Equal(mode=="ordinary",command.CommandText.Contains("b.`yz_project_id`=",StringComparison.Ordinal));
            Assert.Contains("cross0.`yz_project_id`=@project_scope_number",command.CommandText);
            Assert.DoesNotContain("排除区域",command.CommandText);
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            Assert.Equal(int32Key?(object)10:10L,command.Parameters["filter_0"].Value);
            var data=new DataTable();
            data.Columns.Add("id",typeof(long));
            data.Columns.Add("metarill_cross_valid_0",typeof(int));
            // 主键直读和业务键筛选的隐藏投影序号不同，按实际 SQL 回送选中槽。
            var values=new List<object>{int32Key?9007199254740995L:10L,1};
            var inputs=System.Text.RegularExpressions.Regex.Matches(command.CommandText,
                @"`(scope_zone_id|scope_site_id)` AS `(metarill_cross_input_[0-9]+)`");
            Assert.Equal(2,inputs.Count);
            foreach(System.Text.RegularExpressions.Match input in inputs)
            {
                data.Columns.Add(input.Groups[2].Value,typeof(long));
                values.Add(input.Groups[1].Value=="scope_site_id"?99L:DBNull.Value);
            }
            if(int32Key)
            {
                data.Columns.Add("business_key",typeof(int));
                values.Add(10);
            }
            if(command.Parameters.Cast<DbParameter>().Any(parameter=>Equals(parameter.Value,storeId)))
                data.Rows.Add(values.ToArray());
            return data.CreateDataReader();
        };
        Task<long[]> Read(RuntimeActor identity)=>FileCrossParentScope.ValuesAsync(scope.Crosses,store,stored,identity,locking,default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Read(actor with{StoreId=null}));
        Assert.Equal(0,provider.Connections);
        async Task<bool> Verify()
        {
            Assert.Equal(10L,Assert.Single(await Read(actor)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Read(actor with{StoreId=31}));
            if(int32Key)
            {
                stored["country_id"]="2147483648";
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Read(actor));
            }
            return true;
        }
        if(locking)await session.InTransactionAsync(Verify);
        else await session.InReadSnapshotAsync(Verify);
        Assert.Equal(2,reads);
        Assert.Equal(1,provider.Connections);
    }

    /// <summary>业务附件从实际存储恢复混合父链，文本键逐字绑定，大小写相异直接拒绝。</summary>
    [Theory]
    [InlineData(false,false,false,false,false)]
    [InlineData(true,false,false,false,false)]
    [InlineData(false,true,false,false,false)]
    [InlineData(true,true,false,false,false)]
    [InlineData(false,false,true,false,false)]
    [InlineData(true,false,true,false,false)]
    [InlineData(false,true,true,false,false)]
    [InlineData(true,true,true,false,false)]
    [InlineData(false,true,false,true,false)]
    [InlineData(true,true,true,true,false)]
    [InlineData(false,false,false,true,false)]
    [InlineData(true,false,true,true,false)]
    [InlineData(false,true,false,false,true)]
    [InlineData(true,true,false,true,true)]
    [InlineData(false,false,true,false,true)]
    [InlineData(true,true,true,true,true)]
    [InlineData(false,false,true,true,true,true)]
    [InlineData(true,true,true,false,true,true)]
    public async Task File_parent_scope_restores_actual_text_keys(
        bool locking,bool redundant,bool globalRoot,bool shared,bool derivedRoot,bool account=false)
    {
        var catalog=FileCrossParentScopeTests.Catalog("file_text","string","string");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="15");
        var definition=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
        foreach(var (index,tableId) in new[]{(0,"2"),(2,"4")})
        {
            definition["levels"]![index]!["idField"]="business_key";
            var columnId=tableId+"09";
            var indexId=tableId+"10";
            catalog.ConfigColumns.Add(new(){Id=columnId,ConfigTableId=tableId,ColumnName="business_key",
                LogicalType="string",ColumnLength="50",IsDbNotNull=1});
            catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{id=indexId,configTableId=tableId,isUnique=1}));
            catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{configIndexId=indexId,configColumnId=columnId}));
        }
        control.ControlDetail=definition.ToJsonString();
        if(redundant)
        {
            catalog.ConfigTables[0].IsRongyu=1;
            catalog.ConfigPages[0].WhereSql="yz_project_id=@current_yz_project_id AND place_id=@parent_id";
        }
        if(shared)
        {
            // 同一目标被两个叶子角色引用时，附件依旧从本页实际 place_id 复核共同祖先。
            var peer=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
            peer["levels"]![2]!["columnPrefix"]="warehouse";
            peer["levels"]![2]!["key"]="warehouse";
            catalog.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",ColumnName="warehouse_id",LogicalType="string",
                ControlKind="CascadeTree",LinkConfigTableId="4",ControlDetail=peer.ToJsonString()});
        }
        if(globalRoot)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=
                System.Text.Json.JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="enabled=1";
        }
        if(derivedRoot)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="name");
            label.Extra["isJoinColumn"]=System.Text.Json.JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"]=System.Text.Json.JsonSerializer.SerializeToElement("company.name");
            var dictionary=new TableMetadata{Id="5",YzProjectId="1",TableName="file_text_company",IsRongyu=1};
            catalog.ConfigTables.Add(dictionary);
            catalog.ConfigColumns.AddRange([
                new(){Id="51",ConfigTableId="5",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="52",ConfigTableId="5",ColumnName="name",LogicalType="string"},
                new(){Id="53",ConfigTableId="5",ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="54",ConfigTableId="2",ColumnName="company_id",LogicalType="int64",LinkConfigTableId="5"}
            ]);
            if(globalRoot)
            {
                dictionary.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
                catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",YzProjectId="1"});
                catalog.ConfigPageColumns.Add(new(){Id="50152",ConfigPageId="501",ConfigColumnId="52",IsShow=1});
                var dictionaryId=catalog.ConfigColumns.Single(column=>column.Id=="54");
                dictionaryId.ControlKind="List";
                dictionaryId.ControlDetail="""{"tableId":"5","pageId":"501","nameField":"name"}""";
            }
        }
        if(redundant||globalRoot)
        {
            catalog.YzAdminTypes.Add(new(){Id="3",YzProjectId="1"});
            foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="3";
        }
        const long dealer=9007199254740993;
        if(account)
        {
            catalog.ConfigColumns.Add(new(){Id="country_dealer",ConfigTableId="2",ColumnName="dealer_id",LogicalType="string"});
            catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql+=" AND dealer_id=@current_dealer_id";
            if(redundant)
            {
                catalog.ConfigColumns.Add(new(){Id="source_dealer",ConfigTableId="1",ColumnName="record_dealer_id",LogicalType="int64"});
                catalog.ConfigPages[0].WhereSql+=" AND record_dealer_id=@current_dealer_id";
            }
        }
        var scope=FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],catalog.ConfigPages[0]);
        Assert.True(Assert.Single(scope.Crosses).TextKey);
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var store=new SqlRowStore(session,catalog);
        var actor=new RuntimeActor(14,"文本父范围",false,"1","3"){DealerId=account?dealer:null};
        var source=new Dictionary<string,object?>{{"country_id",null},{"area_id",null},{"place_id","Leaf-A"}};
        if(shared)source["warehouse_id"]=null;
        var visited=new List<object>();
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            if(globalRoot&&command.CommandText.Contains("`file_text_country`",StringComparison.Ordinal))
            {
                Assert.False(command.Parameters.Contains("project"));
                Assert.Contains("`enabled`=@",command.CommandText);
            }
            else
            {
                var project=command.Parameters["project"].Value;
                if(command.CommandText.Contains("`file_text_area`",StringComparison.Ordinal))
                    Assert.Equal("1",Assert.IsType<string>(project));
                else
                    Assert.Equal(1L,Assert.IsType<long>(project));
            }
            var value=command.Parameters["node"].Value!;
            visited.Add(value);
            var data=new DataTable();
            if(command.CommandText.Contains("`file_text_place`",StringComparison.Ordinal))
            {
                Assert.Contains("BINARY `business_key`=BINARY @node",command.CommandText);
                data.Columns.Add("business_key",typeof(string));
                data.Columns.Add("area_id",typeof(string));
                if(Equals(value,"Leaf-A"))data.Rows.Add("Leaf-A","21");
            }
            else if(command.CommandText.Contains("`file_text_area`",StringComparison.Ordinal))
            {
                Assert.Equal(21L,value);
                data.Columns.Add("id",typeof(long));
                data.Columns.Add("country_id",typeof(string));
                data.Rows.Add(21L,"001");
            }
            else
            {
                Assert.Contains("`file_text_country`",command.CommandText);
                Assert.Contains("BINARY `business_key`=BINARY @node",command.CommandText);
                Assert.Equal("001",value);
                if(derivedRoot)Assert.DoesNotContain("file_text_company",command.CommandText);
                data.Columns.Add("business_key",typeof(string));
                if(account)Assert.Contains("`dealer_id`=@file_cross_",command.CommandText);
                if(!account||command.Parameters.Cast<DbParameter>().Any(parameter=>
                    Equals(parameter.Value,dealer.ToString(System.Globalization.CultureInfo.InvariantCulture))))
                    data.Rows.Add("001");
            }
            return data.CreateDataReader();
        };
        async Task<bool> Verify()
        {
            Assert.Equal(redundant?"Leaf-A":"001",Assert.Single(await FileCrossParentScope.KeyValuesAsync(scope.Crosses,store,source,actor,locking,default)));
            Assert.Equal(new object[]{"Leaf-A",21L,"001"},visited);
            source["place_id"]="leaf-a";
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>FileCrossParentScope.KeyValuesAsync(scope.Crosses,store,source,actor,locking,default));
            Assert.Equal("leaf-a",visited[^1]);
            Assert.Equal(4,visited.Count);
            if(account)
            {
                source["place_id"]="Leaf-A";
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>FileCrossParentScope.KeyValuesAsync(
                    scope.Crosses,store,source,actor with{DealerId=null},locking,default));
                Assert.Equal(4,visited.Count);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>FileCrossParentScope.KeyValuesAsync(
                    scope.Crosses,store,source,actor with{DealerId=dealer+1},locking,default));
                Assert.Equal(7,visited.Count);
            }
            return true;
        }
        if(locking)await session.InTransactionAsync(Verify);
        else await session.InReadSnapshotAsync(Verify);
        Assert.Equal(1,provider.Connections);
    }

    /// <summary>只给固定身份；本用例没有任何文件行，不触发或替代来源权限判定。</summary>
    private sealed class Authorization:IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>new(2,"测试",false,"1","3");public void RequirePagePermission(string page,string operation)=>throw new UnauthorizedAccessException();
    }
    /// <summary>工厂计数发生在提供程序而非连接，漏接工厂会令本用例失败。</summary>
    /// <summary>文件实际父值和目标查询沿同一个已发布 INT 业务键，并在查询前拒绝错误的存储类型。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public async Task File_parent_uses_the_actual_int32_cascade_leaf(bool locking,bool sparse=false)
    {
        var catalog=FileRedundantSharedParentScopeTests.Catalog("string","int64");
        if(sparse)catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=0;
        var control=catalog.ConfigColumns.Single(column=>column.Id=="15");
        control.LogicalType="int32";
        var definition=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
        definition["levels"]![2]!["idField"]="business_key";
        control.ControlDetail=definition.ToJsonString();
        catalog.ConfigColumns.Add(new(){Id="int_leaf_key",ConfigTableId="4",ColumnName="business_key",
            LogicalType="int32",IsDbNotNull=1,YzProjectId=catalog.YzProjectId});
        catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{
            id="int_leaf_index",configTableId="4",indexName="uniq_project_leaf",isUnique=1}));
        catalog.ConfigIndexColumns.AddRange([
            System.Text.Json.JsonSerializer.SerializeToElement(new{id="int_leaf_project",configIndexId="int_leaf_index",
                configColumnId=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="4"&&column.ColumnName=="yz_project_id").Id,sortNo=1}),
            System.Text.Json.JsonSerializer.SerializeToElement(new{id="int_leaf_code",configIndexId="int_leaf_index",
                configColumnId="int_leaf_key",sortNo=2})
        ]);
        var scope=FileReferenceScope.CompilePage(catalog,catalog.ConfigTables.Single(table=>table.Id=="1"),
            catalog.ConfigPages.Single(page=>page.Id=="103"));
        var path=Assert.Single(scope.Crosses);
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var actor=new RuntimeActor(12,"INT 附件父级",false,"1","9");
        var store=new SqlRowStore(session,catalog);
        var reads=0;
        provider.Read=command=>
        {
            reads++;
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            if(sql.Contains("FROM `file_shared_place`",StringComparison.Ordinal))
            {
                Assert.Contains("`business_key`=@node",sql);
                Assert.Equal(int.MaxValue,Assert.IsType<int>(command.Parameters["node"].Value));
                return Row(("business_key",int.MaxValue),("area_id",21L));
            }
            if(sql.Contains("FROM `file_shared_area`",StringComparison.Ordinal))
            {
                Assert.Equal(21L,command.Parameters["node"].Value);
                return Row(("id",21L),("country_id",11L));
            }
            Assert.Contains("FROM `file_shared_country`",sql);
            Assert.Equal(11L,command.Parameters["node"].Value);
            return Row(("id",11L));
        };
        var record=new Dictionary<string,object?>{{"place_id",(long)int.MaxValue}};
        if(sparse)
        {
            record["country_id"]=null;
            record["area_id"]=null;
            record["warehouse_id"]=null;
        }
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>path.PathKeysAsync(store,record,actor,false,default));
        Assert.Equal(0,reads);
        record["place_id"]=int.MaxValue;
        Task<string[]> Read()=>path.PathKeysAsync(store,record,actor,locking,default);
        var keys=locking?await session.InTransactionAsync(Read):await Read();
        var leaf=int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(sparse)
        {
            var bySlot=path.StorageNames.Zip(keys).ToDictionary(item=>item.First,item=>item.Second,StringComparer.Ordinal);
            Assert.Equal("11",bySlot["country_id"]);
            Assert.Equal("21",bySlot["area_id"]);
            Assert.Equal(leaf,bySlot["place_id"]);
            Assert.Empty(bySlot["warehouse_id"]);
        }
        else Assert.Equal(new[]{"11","21",leaf},keys);
        Assert.Equal(3,reads);
    }

    /// <summary>共享级联的附件父范围按实际 INT 祖先键读取，稀疏记录从真正的后代还原该键。</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(0, true)]
    public async Task File_parent_resolves_an_explicit_int32_cross_ancestor(int redundant, bool locking)
    {
        var catalog = FileRedundantSharedParentScopeTests.Catalog("string", "int64");
        var table = catalog.ConfigTables.Single(item => item.Id == "1");
        table.IsRongyu = redundant;
        catalog.ConfigColumns.Add(new()
        {
            Id = "narrow_country", ConfigTableId = table.Id, ColumnName = "country_id",
            LogicalType = "int32", YzProjectId = catalog.YzProjectId
        });
        foreach (var control in catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id && column.ControlKind == "CascadeTree"))
        {
            var definition = System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
            definition["levels"]![0]!["idField"] = "business_key";
            control.ControlDetail = definition.ToJsonString();
        }
        catalog.ConfigColumns.Add(new()
        {
            Id = "int_root_key", ConfigTableId = "2", ColumnName = "business_key",
            LogicalType = "int32", IsDbNotNull = 1, YzProjectId = catalog.YzProjectId
        });
        catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new
            { id = "int_root_index", configTableId = "2", indexName = "uniq_root", isUnique = 1 }));
        catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(new
            { id = "int_root_index_column", configIndexId = "int_root_index", configColumnId = "int_root_key", sortNo = 1 }));

        var scope = FileReferenceScope.CompilePage(catalog, table, catalog.ConfigPages.Single(page => page.Id == "101"));
        var provider = new Provider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var actor = new RuntimeActor(12, "INT 附件父级", false, "1", "9");
        var store = new SqlRowStore(session, catalog);
        var reads = 0;
        provider.Read = command =>
        {
            reads++;
            Assert.Equal(locking, command.CommandText.EndsWith(" FOR UPDATE", StringComparison.Ordinal));
            Assert.Same(session.CurrentTransaction, command.Transaction);
            var sql = command.CommandText;
            if (sql.Contains("FROM `file_shared_place`", StringComparison.Ordinal))
                return Row(("id", 31L), ("area_id", 21L));
            if (sql.Contains("FROM `file_shared_area`", StringComparison.Ordinal))
                return Row(("id", 21L), ("country_id", (long)int.MaxValue));

            Assert.Contains("FROM `file_shared_country`", sql);
            Assert.Contains("`business_key`=@node", sql);
            Assert.Equal(int.MaxValue, Assert.IsType<int>(command.Parameters["node"].Value));
            return Row(("business_key", int.MaxValue));
        };
        var record = new Dictionary<string, object?>
        {
            ["country_id"] = (long)int.MaxValue, ["area_id"] = null,
            ["place_id"] = null, ["warehouse_id"] = null
        };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            FileCrossParentScope.KeyValuesAsync(scope.Crosses, store, record, actor, false, default));
        Assert.Equal(0, reads);

        record["country_id"] = redundant == 1 ? int.MaxValue : null;
        if (redundant == 0) record["place_id"] = "31";
        Task<string[]> Read() => FileCrossParentScope.KeyValuesAsync(scope.Crosses, store, record, actor, locking, default);
        var keys = locking ? await session.InTransactionAsync(Read) : await Read();
        Assert.Equal("2147483647", Assert.Single(keys));
        Assert.Equal(redundant == 1 ? 1 : 3, reads);
    }

    /// <summary>附件沿独立树的真实业务节点逐层核验，主键和越界值均不能替代。</summary>
    [Theory]
    [InlineData(0,false,0)]
    [InlineData(1,true,0)]
    [InlineData(0,false,1)]
    [InlineData(1,true,1)]
    [InlineData(0,false,0,"shared")]
    [InlineData(1,true,1,"shared")]
    [InlineData(0,true,1,"project")]
    [InlineData(1,false,0,"project")]
    [InlineData(0,false,0,"ordinary","int64")]
    [InlineData(1,true,1,"ordinary","string")]
    [InlineData(0,true,1,"project","string")]
    [InlineData(1,false,0,"shared","int64")]
    public async Task File_parent_reads_an_independent_numeric_self_tree(int storage,bool locking,int targetStorage,string targetScope="ordinary",string sourceType="int32")
    {
        var narrow=sourceType=="int32";
        var max=narrow?int.MaxValue:long.MaxValue;
        var nodeType=narrow?"int32":"int64";
        object StoredNode(long key)=>narrow?(object)(int)key:key;
        var catalog=FileRedundantSharedParentScopeTests.Catalog("string","int64");
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        source.IsRongyu=storage;
        var target=catalog.ConfigTables.Single(table=>table.Id=="4");
        target.IsRongyu=targetStorage;
        if(targetScope!="ordinary")
            target.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="15");
        control.LogicalType=sourceType;
        control.ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"file_shared_place","idField":"node_key","parentField":"tree_parent_id"}}""";
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="16");
        catalog.ConfigPageColumns.RemoveAll(column=>column.ConfigColumnId=="16");
        catalog.ConfigColumns.AddRange([
            new(){Id="tree_node_key",ConfigTableId="4",ColumnName="node_key",LogicalType=nodeType,IsDbNotNull=1,YzProjectId=catalog.YzProjectId},
            new(){Id="tree_parent_key",ConfigTableId="4",ColumnName="tree_parent_id",LogicalType=nodeType,YzProjectId=catalog.YzProjectId}
        ]);
        var dictionary=catalog.ConfigPages.Single(page=>page.ConfigTableId=="4");
        if(targetScope=="shared")dictionary.WhereSql="enabled=1";
        if(targetScope=="project")dictionary.WhereSql="enabled=1 AND yz_project_id=@current_yz_project_id";
        catalog.ConfigPageColumns.Add(new(){Id="tree_parent_field",ConfigPageId=dictionary.Id,ConfigColumnId="tree_parent_key",IsShow=1});
        catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{
            id="file_int_tree_index",configTableId="4",indexName="uq_node_key",isUnique=1}));
        catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{
            configIndexId="file_int_tree_index",configColumnId="tree_node_key",sortNo=1}));
        var page=catalog.ConfigPages.Single(item=>item.Id=="103");
        var scope=Assert.Single(FileReferenceScope.CompilePage(catalog,source,page).Parents);
        Assert.NotNull(scope.SelfTree);
        var malformed=sourceType=="int64"?(object)1:sourceType=="int32"?1L:"01";
        var stored=sourceType=="string"?max.ToString(System.Globalization.CultureInfo.InvariantCulture):StoredNode(max);
        Assert.Throws<UnauthorizedAccessException>(()=>scope.ReadStoredId(new Dictionary<string,object?>{{"place_id",malformed}}));
        Assert.Equal(max,scope.ReadStoredId(new Dictionary<string,object?>{{"place_id",stored}}));

        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var actor=new RuntimeActor(12,"附件自树父范围",false,catalog.YzProjectId,"9");
        var seen=new List<long>();
        var hideAncestor=false;
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("`file_shared_place`",command.CommandText);
            Assert.Contains("`enabled`",command.CommandText);
            Assert.Contains("`delete_no` IS NULL",command.CommandText);
            Assert.Equal(targetScope!="shared",command.CommandText.Contains("`yz_project_id`",StringComparison.Ordinal));
            if(targetScope!="shared")
                Assert.Equal(long.Parse(actor.ProjectId,System.Globalization.CultureInfo.InvariantCulture),
                    Assert.IsType<long>(command.Parameters["project_scope_number"].Value));
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            var predicate=System.Text.RegularExpressions.Regex.Match(command.CommandText,@"`node_key`\s*=\s*@([A-Za-z_0-9]+)");
            Assert.True(predicate.Success,command.CommandText);
            var parameter=command.Parameters[predicate.Groups[1].Value].Value;
            var key=narrow?Assert.IsType<int>(parameter):Assert.IsType<long>(parameter);
            seen.Add(key);
            return key switch
            {
                _ when key==max=>Row(("id",52L),("node_key",StoredNode(key)),("tree_parent_id",StoredNode(11))),
                11 when !hideAncestor=>Row(("id",51L),("node_key",StoredNode(key)),("tree_parent_id",(object?)null)),
                _=>new DataTable().CreateDataReader()
            };
        };
        Task<bool> Read(long id)=>session.InTransactionAsync(()=>scope.ExistsAsync(session,id,actor,locking,default));
        Assert.True(await Read(max));
        Assert.Equal(new[]{max,11L},seen);
        hideAncestor=true;
        Assert.False(await Read(max));
        var before=seen.Count;
        Assert.False(await Read(narrow?(long)int.MaxValue+1:0));
        Assert.Equal(before,seen.Count);
    }

    /// <summary>附件回读和锁写分别执行文本键 SQL，每一层都绑定发布字典的实际范围。</summary>
    [Theory]
    [InlineData(0,0,false,"ordinary")]
    [InlineData(1,1,true,"ordinary")]
    [InlineData(0,1,true,"project")]
    [InlineData(1,0,false,"shared")]
    public async Task File_parent_reads_the_original_text_self_tree_key(int storage,int targetStorage,bool locking,string targetScope)
    {
        const string leaf=" 001-A & ";
        const string root="00-Root";
        var catalog=TextSelfTreeFileCatalog(storage,targetStorage,targetScope);
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        var scope=Assert.Single(FileReferenceScope.CompilePage(catalog,source,
            catalog.ConfigPages.Single(page=>page.Id=="103")).Parents);
        Assert.NotNull(scope.TextSelfTree);

        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var actor=new RuntimeActor(12,"附件文本自树父范围",false,catalog.YzProjectId,"9");
        var seen=new List<string>();
        var hideAncestor=false;
        provider.Read=command=>
        {
            Assert.Same(session.CurrentTransaction,command.Transaction);
            Assert.Contains("`file_shared_place`",command.CommandText);
            Assert.Contains("`enabled`",command.CommandText);
            Assert.Contains("`delete_no` IS NULL",command.CommandText);
            Assert.Equal(targetScope!="shared",command.CommandText.Contains("`yz_project_id`",StringComparison.Ordinal));
            if(targetScope!="shared")
                Assert.Equal(long.Parse(actor.ProjectId,System.Globalization.CultureInfo.InvariantCulture),
                    Assert.IsType<long>(command.Parameters["project_scope_number"].Value));
            Assert.Equal(locking,command.CommandText.EndsWith(" FOR SHARE",StringComparison.Ordinal));
            var predicate=System.Text.RegularExpressions.Regex.Match(command.CommandText,
                @"BINARY\s+\([^)]*`node_key`\)\s+IN\s*\(BINARY\s+@([A-Za-z_0-9]+)\)");
            Assert.True(predicate.Success,command.CommandText);
            var key=Assert.IsType<string>(command.Parameters[predicate.Groups[1].Value].Value);
            seen.Add(key);
            return key switch
            {
                leaf=>Row(("id",52L),("node_key",key),("tree_parent_id",root)),
                root when !hideAncestor=>Row(("id",51L),("node_key",key),("tree_parent_id",(object?)null)),
                _=>new DataTable().CreateDataReader()
            };
        };
        Assert.Throws<UnauthorizedAccessException>(()=>scope.ReadStoredKey(RowOf("   ")));
        Assert.Throws<UnauthorizedAccessException>(()=>scope.ReadStoredKey(RowOf(52L)));
        Assert.Empty(seen);
        Assert.Equal(leaf,scope.ReadStoredKey(RowOf(leaf)).Identity);
        Assert.True(await Read(leaf));
        Assert.Equal(new[]{leaf,root},seen);
        Assert.False(await Read(leaf.Trim()));
        Assert.False(await Read(leaf.ToLowerInvariant()));
        Assert.False(await Read("52"));
        hideAncestor=true;
        Assert.False(await Read(leaf));

        static IReadOnlyDictionary<string,object?> RowOf(object value)=>new Dictionary<string,object?>{{"place_id",value}};
        Task<bool> Read(string value)
        {
            var record=RowOf(value);
            return session.InTransactionAsync(()=>scope.ExistsAsync(session,scope.ReadStoredKey(record),actor,locking,default,record,null));
        }
    }

    /// <summary>实际引用同步和受保护读取都按原文本树父键处理当前项目的来源。</summary>
    [Theory]
    [InlineData(0,"shared")]
    [InlineData(1,"project")]
    [InlineData(0,"shared",true)]
    [InlineData(1,"project",true)]
    public async Task File_reference_sync_uses_the_published_text_self_tree_parent(int storage,string targetScope,bool exact=false)
    {
        const string leaf=" 001-A & ";
        const string root="00-Root";
        var catalog=TextSelfTreeFileCatalog(storage,0,targetScope);
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        source.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        var page=catalog.ConfigPages.Single(item=>item.Id=="103");
        page.IsSave=1;
        if(exact)page.Extra["exactDataManageMatchField"]=System.Text.Json.JsonSerializer.SerializeToElement("name");
        var file=catalog.ConfigColumns.Single(column=>column.Id=="17");
        file.ControlDetail="""{"accessMode":"PROTECTED","maxCount":2,"allowedExtensions":[".txt"]}""";
        var registry=new FileMetadataContext([catalog]);
        var published=Assert.Single(registry.Catalogs);
        Assert.NotNull(Assert.Single(registry.PageScope(published,published.ConfigPages.Single(item=>item.Id==page.Id)).Parents).TextSelfTree);

        var actor=new RuntimeActor(12,"文本附件父级",false,catalog.YzProjectId,"9");
        var authorization=new JoinedFileAuthorization(actor,!exact,pageId:page.Id);
        var provider=new Provider();
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline"},null,provider);
        var infrastructure=System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(SourcePath())!,"../../metadata/files.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var store=new SqlRowStore(session,MetadataCatalogComposition.MergePhysical(published,infrastructure));
        var service=new FileLibraryService(store,registry,new SnowflakeIdGenerator(29),authorization,new());
        var syncing=true;
        var rowInProject=true;
        var hideAncestor=false;
        var inExactScope=true;
        var writes=0;
        var exactReads=0;
        provider.Read=command=>
        {
            Assert.NotNull(command.Transaction);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            var sql=command.CommandText;
            if(sql.Contains("FROM `file_shared_source`",StringComparison.Ordinal))
            {
                var parameter=command.Parameters.Contains("project_id")?"project_id":"project";
                Assert.Contains("`yz_project_id`=@"+parameter,sql);
                Assert.Equal(1L,command.Parameters[parameter].Value);
                Assert.Equal(syncing,sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
                var checksExact=command.Parameters.Contains("exact_0");
                if(checksExact)
                {
                    exactReads++;
                    Assert.True(exact);
                    Assert.Contains("`name` IN (@exact_0)",sql);
                    Assert.Equal("分组甲",command.Parameters["exact_0"].Value);
                }
                return rowInProject&&(!checksExact||inExactScope)?
                    Row(("id",71L),("yz_project_id",1L),("place_id",leaf),("attachments","[\"81\"]")):
                    new DataTable().CreateDataReader();
            }
            if(sql.Contains("FROM `file_shared_place`",StringComparison.Ordinal))
            {
                Assert.Equal(syncing,sql.EndsWith(" FOR SHARE",StringComparison.Ordinal));
                Assert.Contains("BINARY (b.`node_key`) IN",sql);
                Assert.Equal(targetScope=="project",sql.Contains("`yz_project_id`",StringComparison.Ordinal));
                if(targetScope=="project")Assert.Equal(1L,command.Parameters["project_scope_number"].Value);
                var key=Assert.Single(command.Parameters.Cast<DbParameter>(),parameter=>
                    parameter.Value is string text&&(text==leaf||text==root)).Value;
                if(Equals(key,leaf))return Row(("id",52L),("node_key",leaf),("tree_parent_id",root));
                return hideAncestor?new DataTable().CreateDataReader():Row(("id",51L),("node_key",root),("tree_parent_id",(object?)null));
            }
            if(sql.Contains("FROM `yz_file_library`",StringComparison.Ordinal))
                return Row(("id",81L),("yz_project_id",1L),("status","ready"),("name","sample.txt"),
                    ("size",3L),("access_mode","PROTECTED"),("owner_id",actor.AccountId));
            Assert.Contains("FROM `yz_file_ref`",sql);
            return syncing?new DataTable().CreateDataReader():Row(("record_id",71L),("field_name","attachments"));
        };
        provider.Scalar=command=>
        {
            Assert.Contains("FROM `yz_file_ref`",command.CommandText);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            return null;
        };
        provider.Write=command=>
        {
            Assert.Contains("INSERT INTO `yz_file_ref`",command.CommandText);
            Assert.Same(session.CurrentTransaction,command.Transaction);
            writes++;
            return 1;
        };

        var request=new FileReferenceSyncRequest(page.Id,source.Id,file.Id,source.TableName,"71",leaf,file.ColumnName,["81"]);
        await service.SynchronizeReferencesAsync(request);
        Assert.Equal(1,writes);
        Assert.Equal(exact?1:0,exactReads);
        if(exact)
        {
            inExactScope=false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(request));
            Assert.Equal(2,exactReads);
            Assert.Equal(1,provider.Last!.Rollbacks);
        }
        foreach(var mismatch in new[]{leaf.Trim(),leaf.ToLowerInvariant(),"52","\u00a0"})
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(request with{SourceParentId=mismatch}));
            Assert.Equal(1,provider.Last!.Rollbacks);
        }
        hideAncestor=true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(request));
        hideAncestor=false;
        rowInProject=false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.SynchronizeReferencesAsync(request));
        Assert.Equal(1,writes);

        syncing=false;
        Assert.False(await CanRead());
        rowInProject=true;
        if(exact)
        {
            Assert.False(await CanRead());
            inExactScope=true;
        }
        Assert.True(await CanRead());
        hideAncestor=true;
        Assert.False(await CanRead());

        Task<bool> CanRead()=>FileReferenceReadAuthorization.CanReadAsync(store,registry,authorization,81L,actor,default);
    }

    /// <summary>未发布项目归属的树业务键不能被当成目标记录主键。</summary>
    [Fact]
    public void File_scope_with_unpublished_text_tree_key_rejects_the_record_id_fallback()
    {
        var catalog=TextSelfTreeFileCatalog(0,0,"shared");
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        source.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        var page=catalog.ConfigPages.Single(item=>item.Id=="103");
        page.WhereSql="place_id=@parentId";
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,source,page));
    }

    /// <summary>发布原文本自树测试目录，保留字典实际项目条件与唯一业务键。</summary>
    private static MetadataCatalog TextSelfTreeFileCatalog(int storage,int targetStorage,string targetScope)
    {
        var catalog=FileRedundantSharedParentScopeTests.Catalog("string","int64");
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        var target=catalog.ConfigTables.Single(table=>table.Id=="4");
        source.IsRongyu=storage;
        target.IsRongyu=targetStorage;
        if(targetScope!="ordinary")
            target.Extra["scopeKind"]=System.Text.Json.JsonSerializer.SerializeToElement("global");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="15");
        control.LogicalType="string";
        control.ColumnLength="48";
        control.ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"file_shared_place","idField":"node_key","parentField":"tree_parent_id"}}""";
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="16");
        catalog.ConfigPageColumns.RemoveAll(column=>column.ConfigColumnId=="16");
        catalog.ConfigColumns.AddRange([
            new(){Id="file_text_node",ConfigTableId="4",ColumnName="node_key",LogicalType="string",
                ColumnLength="48",IsDbNotNull=1,YzProjectId=catalog.YzProjectId},
            new(){Id="file_text_parent",ConfigTableId="4",ColumnName="tree_parent_id",LogicalType="string",
                ColumnLength="48",YzProjectId=catalog.YzProjectId}
        ]);
        var dictionary=catalog.ConfigPages.Single(page=>page.ConfigTableId=="4");
        if(targetScope=="shared")dictionary.WhereSql="enabled=1";
        if(targetScope=="project")dictionary.WhereSql="enabled=1 AND yz_project_id=@current_yz_project_id";
        catalog.ConfigPageColumns.Add(new(){Id="file_text_parent_field",ConfigPageId=dictionary.Id,ConfigColumnId="file_text_parent",IsShow=1});
        catalog.ConfigIndexes.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{
            id="file_text_tree_index",configTableId="4",indexName="uq_node_key",isUnique=1}));
        catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(new{
            id="file_text_tree_index_column",configIndexId="file_text_tree_index",configColumnId="file_text_node",sortNo=1}));
        return catalog;
    }

    private sealed class Provider:IDatabaseProvider
    {
        internal int Commands,Connections;internal Exception? Failure;internal Connection? Last;
        internal DbException? BeginFailure,CommitFailure,RollbackFailure;
        internal Func<DbCommand,DbDataReader>? Read;
        internal Func<DbCommand,int>? Write;
        internal Func<DbCommand,object?>? Scalar;
        public string Name=>"mysql";public DatabaseCapabilities Capabilities=>new("mysql",true,false);public void Validate(DatabaseOptions options){}
        public IFreeSql CreateOrm(DatabaseOptions options)=>new MySqlDatabaseProvider().CreateOrm(options);
        public DbConnection CreateConnection(DatabaseOptions options){Connections++;return Last=new(this);}
        public DbCommand CreateCommand(DbConnection connection){Commands++;return connection.CreateCommand();}
        public string QuoteIdentifier(string name)=>new MySqlDatabaseProvider().QuoteIdentifier(name);public string ParameterPlaceholder(string name)=>"@"+name;
        public string BuildSelectForUpdate(string sql)=>new MySqlDatabaseProvider().BuildSelectForUpdate(sql);
        public void ValidateTimeValue(TimeSpan value)=>new MySqlDatabaseProvider().ValidateTimeValue(value);
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection,CancellationToken cancellationToken=default)
            =>connection.BeginTransactionAsync(IsolationLevel.RepeatableRead,cancellationToken);
    }
    /// <summary>替身连接只记录所有权，不联网；事务结束时保留身份供断言。</summary>
    private sealed class Connection(Provider owner):DbConnection
    {
        internal int Opens,Commits,Rollbacks;internal bool IsDisposed;internal Command? Command;
        [System.Diagnostics.CodeAnalysis.AllowNull]public override string ConnectionString{get;set;}="";
        public override string Database=>"offline";public override string DataSource=>"offline";public override string ServerVersion=>"fake";public override ConnectionState State=>ConnectionState.Open;
        public override void Open()=>Opens++;public override void Close(){}public override void ChangeDatabase(string name)=>throw new NotSupportedException();
        protected override DbCommand CreateDbCommand()=>Command=new(this,owner.Failure,owner.Read,owner.Write,owner.Scalar);
        protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>owner.BeginFailure is { } error
            ? throw error : new Transaction(this,level,owner);
        protected override void Dispose(bool disposing){IsDisposed=true;base.Dispose(disposing);}
    }
    private sealed class Transaction(Connection connection,IsolationLevel level,Provider owner):DbTransaction
    {
        public override IsolationLevel IsolationLevel=>level;protected override DbConnection DbConnection=>connection;
        public override void Commit(){connection.Commits++;if(owner.CommitFailure is { } error)throw error;}
        public override void Rollback(){connection.Rollbacks++;if(owner.RollbackFailure is { } error)throw error;}
    }
    private sealed class FileWriteDbException(string message):DbException(message);
    /// <summary>仅复用MySQL参数集合，实际执行返回空reader或原异常；不解释SQL、不读写文件。</summary>
    private sealed class Command(Connection connection,Exception? failure,Func<DbCommand,DbDataReader>? read,Func<DbCommand,int>? write,Func<DbCommand,object?>? scalar):DbCommand
    {
        private readonly MySqlCommand parameters=new();internal int Executions;internal bool IsDisposed;internal CancellationToken Token;
        [System.Diagnostics.CodeAnalysis.AllowNull]public override string CommandText{get;set;}="";public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}
        protected override DbConnection? DbConnection{get;set;}=connection;protected override DbTransaction? DbTransaction{get;set;}protected override DbParameterCollection DbParameterCollection=>parameters.Parameters;
        public override void Cancel(){}public override void Prepare(){}protected override DbParameter CreateDbParameter()=>new MySqlParameter();public override int ExecuteNonQuery()=>write?.Invoke(this)??throw new NotSupportedException();public override object? ExecuteScalar()=>scalar is null?throw new NotSupportedException():scalar(this);
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)=>throw new NotSupportedException();
        /// <summary>异步执行保留传入取消标记及异常对象，供真实调用链断言。</summary>
        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior,CancellationToken token){Executions++;Token=token;return failure is null?Task.FromResult(read?.Invoke(this)??new DataTable().CreateDataReader()):Task.FromException<DbDataReader>(failure);}
        protected override void Dispose(bool disposing){IsDisposed=true;if(disposing)parameters.Dispose();base.Dispose(disposing);}
    }
}
