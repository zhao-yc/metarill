using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Cli;
using Metarill.Core.Metadata;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverWriteTests
{
    private const string ProjectVersionPage = "6186303424888832";
    private const long ProjectVersionField = 1669606903854936066L;
    private const long ProjectVersionColumn = 1669606903854936065L;
    private const string JavaPicker = """{"table":"yz_yzp_version","orderBy":"","tableId":"6186338421112832","whereSql":"","nameField":"name"}""";
    private const string JavaDefault = "2104907095303213057";

    /// <summary>原版本下拉的四处配置必须随项目版本一起审核、写入和回读。</summary>
    [Fact]
    public async Task Template_switch_rebinds_the_original_project_version_picker()
    {
        var (source, conversion, published) = PlatformVersionPickerInputs();
        var plan = Read(source, conversion, published, switchTemplateVersion: true);
        var db = VersionPickerTarget(plan);
        var preview = await PreviewAsync(plan, Database, db, default);
        using var receipt = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(preview, YzpCutoverDataCommand.Json));
        Assert.True(receipt.RootElement.GetProperty("changes").TryGetProperty("templatePickerRebindings", out var bindings));
        Assert.Equal(2, bindings.GetArrayLength());
        Assert.Equal(new[] { "control_detail", "default_value", "description", "hint" },
            bindings.EnumerateArray().SelectMany(item => item.GetProperty("to").EnumerateObject())
                .Select(item => item.Name).Order(StringComparer.Ordinal));

        var field = db.Rows[("config_page_column", ProjectVersionField)];
        field["default_value"] = "9007199254740994";
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));
        Assert.Equal(0, db.Writes);
        Assert.Equal(0, db.Commits);
        Assert.Equal(OldV8Version, db.Template!.Value);
        Assert.Equal("9007199254740994", field["default_value"]);

        field["default_value"] = JavaDefault;
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.Equal(TemplateVersionCatalog.CurrentId, db.Template!.Value);
        Assert.Equal(TemplateVersionCatalog.CurrentId, db.Rows[("config_page_column", ProjectVersionField)]["default_value"]);
        Assert.Contains(TemplateVersionCatalog.CatalogId, Assert.IsType<string>(db.Rows[("config_column", ProjectVersionColumn)]["control_detail"]));
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);
    }

    /// <summary>重复执行只认可计划写入的 C# 模板默认值，现场异值仍需重新核对。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Snapshot_only_restores_approved_project_version_default(bool approved)
    {
        var (source, conversion, published) = PlatformVersionPickerInputs();
        var plan = Read(source, conversion, published, switchTemplateVersion: true);
        var original = plan.Source.GetProperty("configPageColumns")[0];
        var currentDigest = YzpCutoverDataCommand.ButtonSettingDigest(approved ? TemplateVersionCatalog.CurrentId : "9007199254740994");
        var liveRow = new Dictionary<string, object?>
        {
            ["id"] = ProjectVersionFieldId, ["configPageId"] = ProjectVersionPage, ["configColumnId"] = TemplateVersionCatalog.VersionColumnId,
            ["defaultValueSha256"] = currentDigest,
        };
        var live = new Dictionary<string, object> { ["configPageColumns"] = new List<Dictionary<string, object?>> { liveRow } };
        YzpCutoverMySqlTarget.RestoreFieldSnapshotProjection(live, plan.Source, plan.TemplatePickerBindings, []);
        var restored = JsonSerializer.SerializeToElement(liveRow["defaultValueSha256"]);
        Assert.Equal(approved ? original.GetProperty("defaultValueSha256").GetString() : currentDigest, restored.GetString());
    }

    private static MemoryTarget VersionPickerTarget(YzpCutoverWritePlan plan)
    {
        var target = new MemoryTarget(plan) { Template = new(OldV8Version, "v8") };
        target.Rows.Add(("config_column", ProjectVersionColumn), new()
        {
            ["config_table_id"] = TemplateVersionCatalog.ProjectTableId, ["column_name"] = "yz_yzp_version_id", ["control_kind"] = "List",
            ["control_detail"] = JavaPicker, ["link_config_table_id"] = null, ["link_config_page_id"] = null, ["delete_no"] = null,
            ["description"] = "新项目默认 v8；旧项目保留原版本。已有生成目录不能直接切换版本。",
        });
        target.Rows.Add(("config_page_column", ProjectVersionField), new()
        {
            ["config_page_id"] = ProjectVersionPage, ["config_column_id"] = TemplateVersionCatalog.VersionColumnId,
            ["control_detail"] = null, ["link_config_table_id"] = null, ["link_config_page_id"] = null, ["delete_no"] = null,
            ["default_value"] = JavaDefault, ["hint"] = "新项目默认使用 v8；旧项目保留原版本。已有生成目录不能直接切换版本。",
        });
        return target;
    }

    /// <summary>保留精简接管夹具，并从实际随包元数据取得项目版本控件的现行配置。</summary>
    private static (byte[] Source, byte[] Conversion, byte[] Published) PlatformVersionPickerInputs([CallerFilePath] string path = "")
    {
        var source = AsPlatform(Source);
        var catalog = AsPlatform(Published);
        var distribution = JsonNode.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!,
            "..", "..", "metadata", "platform.json"))))!;
        var table = Entry("configTables", TemplateVersionCatalog.ProjectTableId);
        var page = Entry("configPages", ProjectVersionPage);
        var column = Entry("configColumns", TemplateVersionCatalog.VersionColumnId);
        var field = Entry("configPageColumns", ProjectVersionField.ToString(System.Globalization.CultureInfo.InvariantCulture));
        source["configTables"]!.AsArray().Add(new JsonObject { ["id"] = TemplateVersionCatalog.ProjectTableId,
            ["tableName"] = "yz_project", ["configFirstMenuId"] = "109" });
        source["configPages"]!.AsArray().Add(new JsonObject { ["id"] = ProjectVersionPage,
            ["configTableId"] = TemplateVersionCatalog.ProjectTableId, ["configFirstMenuId"] = "109" });
        source["configPageColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = ProjectVersionFieldId, ["configPageId"] = ProjectVersionPage, ["configColumnId"] = TemplateVersionCatalog.VersionColumnId,
            ["defaultValueSha256"] = YzpCutoverDataCommand.ButtonSettingDigest(JavaDefault),
        });
        page["yzAdminTypeId"] = "102";
        catalog["configTables"]!.AsArray().Add(table);
        catalog["configPages"]!.AsArray().Add(page);
        catalog["configColumns"] = new JsonArray(column);
        catalog["configPageColumns"] = new JsonArray(field);

        var bytes = Bytes(source.ToJsonString());
        var conversion = AsPlatform(Conversion(bytes));
        conversion["tableOwners"]!.AsArray().Add(new JsonObject { ["id"] = TemplateVersionCatalog.ProjectTableId, ["yzAdminTypeId"] = "102" });
        conversion["pageOwners"]!.AsArray().Add(new JsonObject { ["id"] = ProjectVersionPage, ["yzAdminTypeId"] = "102", ["kind"] = "GENERATED_PAGE" });
        return (bytes, Bytes(conversion.ToJsonString()), Bytes(catalog.ToJsonString()));

        JsonNode Entry(string collection, string id) => distribution[collection]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == id)!.DeepClone();

        static JsonObject AsPlatform(byte[] input) => JsonNode.Parse(Encoding.UTF8.GetString(input)
            .Replace("\"101\"", "\"" + PlatformProjectId + "\"", StringComparison.Ordinal))!.AsObject();
    }
}
