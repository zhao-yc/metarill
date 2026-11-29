using System.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>从真实元数据生成 Vue，再执行其实际方法，验证请求和原控件协议而不使用人工模板替身。</summary>
public sealed class GeneratedUniappTests
{
    /// <summary>原筛选弹层、排序、显示、RTF回传与整entity更新在真实生成脚本中共同运行。</summary>
    [Fact]
    public async Task Generated_vue_executes_original_query_display_and_whole_entity_write_contracts()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-uniapp");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var result = new CSharpGenerator().Generate(Catalog(), output, "Example.Ui");
            var list = File.ReadAllText(Path.Combine(output, "frontend/pages/yzp/customer-list-101.vue"));
            var detail = File.ReadAllText(Path.Combine(output, "frontend/pages/yzp/customer-detail-101.vue"));
            Assert.Contains("filters.name", list); Assert.Contains("filters.enabled", list); Assert.Contains("type='daterange'", list);
            Assert.Contains("sortable @sort-change=\"nameSortChange\"", list);
            Assert.Contains("remarkRtfDo('edit')", detail); Assert.DoesNotContain("此控件待移植，当前只读</text></uni-forms-item>", detail);
            Assert.Contains("access-mode='PUBLIC' accept='image,video' :max-count='2' :max-size-mb='3'", detail);
            Assert.Contains(":allow-library='false' :crop-images='true'", detail);
            Assert.Contains(":extensions=\"[&quot;.png&quot;,&quot;.webp&quot;]\"", list);
            Assert.Contains("access-mode='PROTECTED'", detail);
            Assert.Contains("\"value\":\"9007199254740993\"", detail);
            var vo = File.ReadAllText(Path.Combine(output, "VOs/CustomerPage101Vo.g.cs"));
            Assert.Contains("JsonPropertyName(\"statusShow\")", vo); Assert.Contains("JsonPropertyName(\"groupName\")", vo); Assert.DoesNotContain("JsonPropertyName(\"ownerName\")", vo);
            using var capabilities = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "generation-capabilities.json")));
            Assert.Contains("filters.attachments", list);
            Assert.DoesNotContain(capabilities.RootElement.GetProperty("unsupportedControls").EnumerateArray(), item => item.GetProperty("column").GetString() == "attachments" && item.GetProperty("usage").GetString() == "filter");
            Assert.DoesNotContain(result.Warnings, warning => warning.Contains("RTF", StringComparison.Ordinal));
            await RunProbe(output);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>执行两种存储模式的原详情写入、列表统计和已选回读，使用真实 JSON 数字输入。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Generated_decimal_pages_roundtrip_precise_values(int storage)
    {
        var catalog = Catalog();
        catalog.ConfigTables.Single(table => table.Id == "1").IsRongyu = storage;
        // 旧列表合同夹具的同名物理显示列只适用于冗余存储，精度场景无需依赖关联。
        var relationColumns = new[] { "20", "21", "22" };
        catalog.ConfigPageColumns.RemoveAll(field => relationColumns.Contains(field.ConfigColumnId));
        catalog.ConfigColumns.RemoveAll(column => relationColumns.Contains(column.Id));
        catalog.ConfigPages.Single(page => page.Id == "101").Extra["isSum"] = JsonSerializer.SerializeToElement(1);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "18").Extra["sumKind"] = JsonSerializer.SerializeToElement(1);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-decimal-detail");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.Ui");
            await RunProbe(output, "DecimalDetailValuesProbe.mjs");
            catalog.ConfigPages.Single(page => page.Id == "101").Extra["type"] = JsonSerializer.SerializeToElement(2);
            new CSharpGenerator().Generate(catalog, Path.Combine(output, "selection"), "Example.Ui");
            await RunProbe(output, "DecimalListValuesProbe.mjs");
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>不支持的复杂只读控件仍列为缺口，不能因不可编辑就宣称已经完成。</summary>
    [Fact]
    public async Task Unsupported_readonly_control_is_explicit_in_capabilities()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-uniapp"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = GeneratorTests.Catalog(); catalog.ConfigColumns.Single(column => column.ColumnName == "remark").ControlKind = "CascadeTree";
            catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").IsEdit = 0;
            new CSharpGenerator().Generate(catalog, output, "Example.Unsupported");
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "generation-capabilities.json")));
            // 能力证明可以报告更具体的范围原因，但只读字段仍必须列出对应页面、用途及非空缺口。
            var gap=Assert.Single(document.RootElement.GetProperty("unsupportedControls").EnumerateArray(),item=>item.GetProperty("column").GetString()=="remark"&&item.GetProperty("pageId").GetString()=="101"&&item.GetProperty("usage").GetString()=="detail");
            Assert.False(string.IsNullOrWhiteSpace(gap.GetProperty("reason").GetString()));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>只读RTF和文件仍使用真实预览组件，空配置沿用后端默认而不变为公开。</summary>
    [Fact]
    public async Task Readonly_media_keeps_preview_and_protected_defaults_without_write_events()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-uniapp"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog();
            foreach (var id in new[] { "13", "23" }) catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == id).Extra["isReadOnly"] = JsonSerializer.SerializeToElement(1);
            catalog.ConfigColumns.Single(column => column.ColumnName == "attachments").ControlDetail = "{\"accessMode\":null,\"maxCount\":null,\"maxSizeMb\":null}";
            new CSharpGenerator().Generate(catalog, output, "Example.Readonly");
            var detail = File.ReadAllText(Path.Combine(output, "frontend/pages/yzp/customer-detail-101.vue"));
            Assert.Contains("v-if='!remarkReadOnly'", detail); Assert.Contains("remarkRtfDo('review')", detail); Assert.Contains("remark:true",detail);
            Assert.DoesNotContain("@update:modelValue=\"change('attachments', $event)\"", detail);
            Assert.Contains("access-mode='PROTECTED' accept='image,file,video' :max-count='9' :max-size-mb='50'", detail);
            Assert.Contains(":readonly='attachmentsReadOnly'", detail); Assert.Contains("attachments:true",detail);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>未知访问级别、错类型或越界配置必须在整个生成批次落盘前失败。</summary>
    [Theory]
    [InlineData("{\"accessMode\":\"PRIVATE\"}")]
    [InlineData("{\"maxCount\":0}")]
    [InlineData("{\"maxSizeMb\":10241}")]
    [InlineData("{\"accept\":\"image,unknown\"}")]
    [InlineData("{\"extensions\":\".png\"}")]
    [InlineData("{\"allowLibrary\":\"false\"}")]
    [InlineData("{\"unknownFlag\":true}")]
    public async Task Invalid_file_control_configuration_never_writes_a_partial_batch(string detail)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-uniapp"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(); catalog.ConfigColumns.Single(column => column.ColumnName == "attachments").ControlDetail = detail;
            Assert.ThrowsAny<Exception>(() => new CSharpGenerator().Generate(catalog, output, "Example.Invalid"));
            Assert.False(Directory.Exists(output));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>使用声明类型与真实关系端点构造查询场景，展示别名只来自实际可读字段。</summary>
    private static MetadataCatalog Catalog()
    {
        var catalog = GeneratorTests.Catalog(); catalog.ConfigPages[0].IsExport = 1;
        catalog.ConfigColumns.Single(column => column.ColumnName == "remark").ControlKind = "RTF";
        void Add(string id, string name, string type, string kind = "", string control = "", bool search = false, bool sort = false, bool readOnly = false)
        {
            catalog.ConfigColumns.Add(new() { Id = id, ConfigTableId = "1", ColumnName = name, LogicalType = type, Name = name, ControlKind = kind, ControlDetail = control });
            var flags = new Dictionary<string, JsonElement>(); if (search) flags["isSearch"] = JsonSerializer.SerializeToElement(1); if (sort) flags["isSort"] = JsonSerializer.SerializeToElement(1); if (readOnly) flags["isReadOnly"] = JsonSerializer.SerializeToElement(1);
            catalog.ConfigPageColumns.Add(new() { Id = "100" + id, ConfigPageId = "101", ConfigColumnId = id, Extra = flags });
        }
        Add("16", "status", "int32", "ConstList", "启用|1,停用|0", search: true);
        Add("17", "enabled", "bool", "CheckBox", search: true);
        Add("18", "amount", "decimal", search: true, sort: true);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "18").Extra["defaultValue"] = JsonSerializer.SerializeToElement("12345678901234567890.12345678");
        Add("19", "signed_at", "datetime", "date", search: true);
        Add("20", "group_id", "int64", "List", "{\"tableId\":\"2\",\"nameField\":\"name\"}", search: true);
        Add("21", "group_name", "string", readOnly: true);
        Add("22", "owner_id", "int64", "List", "{\"tableId\":\"2\",\"nameField\":\"name\"}");
        Add("23", "attachments", "string", "FileLibrary", "{\"accessMode\":\"PUBLIC\",\"accept\":\"image,video\",\"maxCount\":2,\"maxSizeMb\":3,\"extensions\":[\" PNG \",\" .webp \",\" .PNG \"],\"allowLibrary\":false,\"cropImages\":true}", search: true);
        Add("24", "protected_files", "string", "FileLibrary");
        Add("25", "large_enum", "int64", "ConstList", "大整数|9007199254740993");
        Add("26", "fee", "decimal", "ConstList", "一个单位|1.00,同值重复|1,甲|9007199254740993.50,乙|9007199254740993.51");
        Add("27", "rank", "int64", "ConstList", "大整数|9007199254740993");
        Add("28", "tier", "string", "ConstDownList", "basic");
        Add("29", "price", "decimal", "ConstDownList", "甲|-9007199254740993.50,乙|-9007199254740993.51");
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "29").Extra["defaultValue"] = JsonSerializer.SerializeToElement("-9007199254740993.510");
        catalog.ConfigTables.Add(new() { Id = "2", TableName = "group_item", Name = "分组" });
        catalog.ConfigColumns.Add(new() { Id = "201", ConfigTableId = "2", ColumnName = "id", LogicalType = "id" });
        catalog.ConfigColumns.Add(new() { Id = "202", ConfigTableId = "2", ColumnName = "name", LogicalType = "string" });
        catalog.ConfigColumns.Add(new() { Id = "203", ConfigTableId = "2", ColumnName = "yz_project_id", LogicalType = "id" });
        catalog.ConfigPages.Add(new() { Id = "201", ConfigTableId = "2", Name = "分组", WhereSql = "yz_project_id=@current_yz_project_id" });
        catalog.ConfigPageColumns.Add(new() { Id = "1202", ConfigPageId = "201", ConfigColumnId = "202" });
        return catalog;
    }

    /// <summary>由 Node 执行已生成的页面，失败输出断言信息，不连接浏览器或真实业务库。</summary>
    private static async Task RunProbe(string output, string probe = "GeneratedVueBehaviorProbe.mjs", [CallerFilePath] string file = "")
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("NODE_HOST_PATH") ?? "node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8 };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(file)!, probe)); start.ArgumentList.Add(output);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); } catch { process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }
}
