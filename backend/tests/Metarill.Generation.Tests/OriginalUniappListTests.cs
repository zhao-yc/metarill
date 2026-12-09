using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>原列表DOM、移动分支与真实Vue生命周期，不能以新页面测试代替。</summary>
public sealed class OriginalUniappListTests
{
    /// <summary>三种原移动布局与PC筛选/分页同时存在，原模板不出现简化翻页控件。</summary>
    [Theory]
    [InlineData(1,"uni-list-item")]
    [InlineData(2,"class='yz-row'")]
    [InlineData(3,"class='yz-row3'")]
    public async Task Original_layout_and_actual_vue_keep_query_sort_and_selection(int layout,string mobile)
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-original-list");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var catalog=Catalog(layout); new CSharpGenerator().Generate(catalog,output,"Example.OriginalList");
            var text=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("<uni-table class=\"list-page-pc-body-table\" border emptyText=\"暂无更多数据\">", text);
            Assert.Contains("class='list-page main-page'",text);Assert.Contains("class='list-page-pc'",text);Assert.Contains("class='list-page-mobile'",text);
            Assert.Contains("class=\"pc-filters\"",text);Assert.Contains("@change=\"paginationChange\"",text);Assert.Contains("@clickLoadMore='loadNextPage()'",text);Assert.Contains(mobile,text);
            Assert.Contains("@sort-change=\"nameSortChange\"",text);Assert.Contains("v-model='filters.name'",text);Assert.Contains("list-action-link",text);
            Assert.DoesNotContain("draftFilters",text);Assert.DoesNotContain("上一页</button>",text);Assert.DoesNotContain("下一页</button>",text);
            var selected=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/customer-list-102.vue"));
            Assert.Contains("<uni-table class=\"list-page-pc-body-table\" border emptyText=\"暂无更多数据\">", selected);
            Assert.Contains("选好了（{{ selectedList.length }}）",selected);Assert.Contains("@click=\"chkChange(index)\"",selected);Assert.DoesNotContain("yzp-relation-select",selected);
            await Probe(output);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>普通列表与行内编辑沿用原占位、重试和已有数据刷新交互。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_list_keeps_loading_feedback_for_desktop_and_mobile(bool listEdit)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-list");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(2);
            var page = catalog.ConfigPages[0];
            page.PageSize = 2;
            page.Extra["isListEdit"] = JsonSerializer.SerializeToElement(listEdit ? 1 : 0);
            page.Extra["isSum"] = JsonSerializer.SerializeToElement(1);
            catalog.ConfigColumns.Add(new()
            {
                Id = "total_amount", ConfigTableId = "1", ColumnName = "total_amount", LogicalType = "decimal", Name = "金额"
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "amount_sum", ConfigPageId = page.Id, ConfigColumnId = "total_amount", IsShow = 1,
                Extra = new() { ["sumKind"] = JsonSerializer.SerializeToElement(1) }
            });
            new CSharpGenerator().Generate(catalog, output, "Example.OriginalListLoading");
            await Probe(output, JsonSerializer.Serialize(listEdit ? "editing" : "table"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>整数筛选和单值常量筛选应按原数字类型进入首次请求。</summary>
    [Fact]
    public async Task Integer_filter_defaults_keep_their_numeric_value_in_the_first_request()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-list");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(1);
            var cases = new (string Column, string LogicalType, string ConfiguredValue, string Control, string Options)[]
            {
                ("padded_count", "int", "0008", "Text", ""),
                ("signed_count", "int", "-0002", "Text", ""),
                ("grouped_count", "int", "1,200", "Text", ""),
                ("integral_count", "int", "42.0", "Text", ""),
                ("priority", "int", "42.0", "ConstDownList", "高|42,低|7"),
                ("approval", "integer", "0.0", "ConstList", "否|0,是|1"),
                ("exact_amount", "decimal", "9007199254740993.01", "Text", "")
            };
            foreach (var (column, logicalType, configuredValue, control, options) in cases)
            {
                catalog.ConfigColumns.Add(new()
                {
                    Id = column, ConfigTableId = "1", ColumnName = column, LogicalType = logicalType, Name = column,
                    ControlKind = control, ControlDetail = options
                });
                catalog.ConfigPageColumns.Add(new()
                {
                    Id = column + "_filter", ConfigPageId = "101", ConfigColumnId = column,
                    Extra = new()
                    {
                        ["isSearch"] = JsonSerializer.SerializeToElement(1),
                        ["queryDefaultValue"] = JsonSerializer.SerializeToElement(configuredValue)
                    }
                });
            }

            new CSharpGenerator().Generate(catalog, output, "Example.OriginalIntegerFilter");
            await Probe(output, JsonSerializer.Serialize(new
            {
                paddedCount = 8, signedCount = -2, groupedCount = 1200, integralCount = 42,
                priority = 42, approval = 0, exactAmount = "9007199254740993.01"
            }));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>空白控件明细沿用表字段选项，非空覆盖的标签原样进入列表与详情。</summary>
    [Theory]
    [InlineData(" \t\u3000", "Default", 42)]
    [InlineData(" Override|7", " Override", 7)]
    public async Task Constant_controls_inherit_only_when_page_detail_is_blank(string pageDetail, string label, int value)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-list");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(1);
            catalog.ConfigColumns.Add(new()
            {
                Id = "90", ConfigTableId = "1", ColumnName = "priority", Name = "优先级", LogicalType = "int",
                ControlKind = "ConstDownList", ControlDetail = "Default|42"
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "190", ConfigPageId = "101", ConfigColumnId = "90", IsShow = 1, IsEdit = 1,
                Extra = new()
                {
                    ["isInFilter"] = JsonSerializer.SerializeToElement(1),
                    ["controlDetail"] = JsonSerializer.SerializeToElement(pageDetail),
                    ["queryDefaultValue"] = JsonSerializer.SerializeToElement(value)
                }
            });
            const string targetNamespace = "Example.OriginalConstantDetail";
            new CSharpGenerator().Generate(catalog, output, targetNamespace);

            var folder = Path.Combine(output, "frontend/pages/yzp");
            var range = "priorityRange:" + JsonSerializer.Serialize(new[] { new { text = label, value } });
            Assert.Contains(range, await File.ReadAllTextAsync(Path.Combine(folder, "customer-list-101.vue")));
            Assert.Contains(range, await File.ReadAllTextAsync(Path.Combine(folder, "customer-detail-101.vue")));

            var model = GenerationModel.Create(catalog, targetNamespace);
            var table = Assert.Single(model.Tables);
            var page = table.Pages.Single(item => item.Source.Id == "101");
            var projections = ReadProjectionCompilation.ForPage(model, table, page);
            foreach (var projection in new[] { projections.List, projections.Detail })
                Assert.Equal($"{label}|{value}", projection.OutputFields.Single(field => field.JsonName == "priorityShow").ControlDetail);
            await Probe(output, JsonSerializer.Serialize(new { priority = value }));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>不能生成首次请求就会失败的整数筛选配置，也不能留下部分文件。</summary>
    [Theory]
    [InlineData("1.5", "Text", false)]
    [InlineData("2147483648", "Text", false)]
    [InlineData("not-a-number", "Text", false)]
    [InlineData("1.5", "ConstList", false)]
    [InlineData("2147483648", "ConstDownList", false)]
    [InlineData("1.5", "CheckBox", false)]
    [InlineData("2147483648", "ConstList", true)]
    [InlineData("[42,1.5]", "ConstList", true)]
    [InlineData("[42,2147483648]", "ConstDownList", true)]
    [InlineData("[true]", "ConstDownList", true)]
    [InlineData("[42,]", "ConstList", true)]
    public Task Invalid_integer_filter_default_is_rejected_before_generation(string value, string control, bool checkboxArray) =>
        VerifyInvalidNumericFilterDefault(value, control, checkboxArray, "int");

    /// <summary>已有或直接导入的配置不能在首次请求中静默舍入小数，复选数组逐项校验。</summary>
    [Theory]
    [InlineData("1e-40", "Text", false)]
    [InlineData("12345678901234567890123456789.01", "ConstDownList", false)]
    [InlineData("[9007199254740993.51,1e-40]", "ConstList", true)]
    [InlineData("[42,12345678901234567890123456789.01]", "ConstDownList", true)]
    [InlineData("[42,null]", "ConstList", true)]
    [InlineData("[42,]", "ConstList", true)]
    public Task Invalid_decimal_filter_default_is_rejected_before_generation(string value, string control, bool checkboxArray) =>
        VerifyInvalidNumericFilterDefault(value, control, checkboxArray, "decimal");

    /// <summary>历史配置中的非法布尔单值不能进入首次列表请求。</summary>
    [Theory]
    [InlineData("2", "CheckBox")]
    [InlineData("yes", "ConstList")]
    [InlineData("[false]", "ConstDownList")]
    public Task Invalid_single_boolean_filter_default_is_rejected_before_generation(string value, string control) =>
        VerifyInvalidNumericFilterDefault(value, control, false, "bool");

    private static async Task VerifyInvalidNumericFilterDefault(string value, string control, bool checkboxArray, string logicalType)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-list");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var catalog = Catalog(1);
        var column = new ColumnMetadata
        {
            Id = "quantity", ConfigTableId = "1", ColumnName = "quantity", LogicalType = logicalType,
            ControlKind = control, ControlDetail = control.StartsWith("Const", StringComparison.Ordinal)
                ? logicalType == "bool" ? "默认|1" : "默认|42" : ""
        };
        if (checkboxArray) column.Extra["filterControlKind"] = JsonSerializer.SerializeToElement("CheckBox");
        catalog.ConfigColumns.Add(column);
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "quantity_filter", ConfigPageId = "101", ConfigColumnId = "quantity",
            Extra = new()
            {
                ["isInFilter"] = JsonSerializer.SerializeToElement(1),
                ["queryDefaultValue"] = JsonSerializer.SerializeToElement(value)
            }
        });

        try
        {
            var failure = Assert.ThrowsAny<InvalidOperationException>(() =>
                new CSharpGenerator().Generate(catalog, output, "Example.InvalidNumericFilter"));
            Assert.Contains("quantity", failure.Message);
            Assert.Contains("筛选默认值", failure.Message);
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            if (Directory.Exists(output))
                await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>原常量、日期、下拉框和确认按钮均保留，来源列路由不改成新远程组件。</summary>
    [Fact]
    public async Task Original_controls_and_buttons_keep_their_declared_contracts()
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-original-list");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var catalog=Catalog(1);catalog.PrimaryColor="#123456";
            var column=catalog.ConfigColumns.Single(c=>c.ColumnName=="remark");column.ControlKind="ConstDownList";column.ControlDetail="甲|A,乙|B";
            catalog.ConfigPageColumns.Single(c=>c.ConfigPageId=="101"&&c.ConfigColumnId==column.Id).Extra["isInFilter"]=JsonSerializer.SerializeToElement(1);
            catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new{id="btn1",configPageId="101",name="批量确认",place="List",visibleScheme="Normal",isBatchSelectButton=1,isNeedConfirm=1,confirmMsg="按原文确认？",actionType=1,sql="/admin/custom/confirm"}));
            catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new{id="btn2",configPageId="101",name="行内确认",place="EditAndGrid",visibleScheme="AlwaysVisible",type=2,isNeedConfirm=1,confirmMsg="\t　"}));
            catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new{id="btn3",configPageId="101",name="列表确认",place="List",visibleScheme="Normal",isNeedConfirm=1,confirmMsg="　",actionType=1,sql="/admin/custom/confirm"}));
            new CSharpGenerator().Generate(catalog,output,"Example.OriginalControls");
            var text=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("<zxz-uni-data-select v-model='filters.remark' :localdata='remarkRange' filterable />",text);
            Assert.Contains("primaryColor=\"#123456\"",text);Assert.Contains("@click='customerButtonHandlerbtn1'",text);Assert.Contains("list-action-link--warn",text);
            Assert.Contains("const selected=this.captureListActionSelection();",text);Assert.Contains("data:selected",text);
            Assert.Contains("/admin/sys/config_button/execute",text);Assert.Contains("confirmMsg",JsonSerializer.Serialize(catalog));
            Assert.Contains("content:" + JsonSerializer.Serialize("您确定行内确认吗？"), text);
            Assert.Contains("content:" + JsonSerializer.Serialize("您确定列表确认吗？"), text);
            Assert.Contains("content:" + JsonSerializer.Serialize("按原文确认？"), text);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>实际生成并挂载原列表，验证手机底栏的单独授权和已配置的跳转行为。</summary>
    [Fact]
    public async Task Mobile_footer_runs_configured_actions_without_create_permission()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-list");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(1);
            catalog.ConfigButtons.AddRange(new[]
            {
                (id: "api", name: "调接口", action: 1, batch: 0, path: "/admin/custom/example"),
                (id: "route", name: "打开内部页", action: 2, batch: 0, path: "/pages/custom/example"),
                (id: "newWindow", name: "打开新页面", action: 3, batch: 0, path: "https://example.test/portal"),
                (id: "batch", name: "批量处理", action: 1, batch: 1, path: "/admin/custom/example")
            }.Select((item, index) => JsonSerializer.SerializeToElement(new
            {
                item.id, item.name, configPageId = "101", place = "List", visibleScheme = "Normal",
                actionType = item.action, isBatchSelectButton = item.batch, sql = item.path,
                isNeedConfirm = item.action == 2 ? 1 : 0, sortNo = index
            })));
            new CSharpGenerator().Generate(catalog, output, "Example.MobileListActions");
            await Probe(output, "{\"mobileActions\":true}");
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>主题配置不能逃出原属性边界，把代码注入待编译的Vue模板。</summary>
    [Theory]
    [InlineData("#0ab3ad\" @click=\"alert(1)")]
    [InlineData("url(javascript:alert(1))")]
    [InlineData("red; background:url(https://example.test)")]
    public void Unsafe_theme_is_rejected_before_generation(string color)
    {
        var catalog=Catalog(1);catalog.PrimaryColor=color;
        Assert.Throws<InvalidOperationException>(()=>Metarill.Core.Metadata.MetadataValidation.Validate(catalog));
    }

    /// <summary>从相同字段生成普通、单选与多选列表，区分各自的原行操作。</summary>
    private static MetadataCatalog Catalog(int layout)
    {
        var catalog=GeneratorTests.Catalog();catalog.ConfigPages[0].Extra["isUpdate"]=JsonSerializer.SerializeToElement(0);catalog.ConfigPages[0].Extra["mobileListPageStyleType"]=JsonSerializer.SerializeToElement(layout);
        var selection=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages[0]))!;selection.Id="102";selection.IsNew=0;selection.Extra["type"]=JsonSerializer.SerializeToElement(2);
        var single=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(selection))!;single.Id="103";single.Extra["type"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigColumns.Add(new() { Id="billing",ConfigTableId="1",ColumnName="billing_month",LogicalType="datetime",ControlKind="month",Name="账单月" });
        catalog.ConfigPageColumns.Add(new() { Id="billing-field",ConfigPageId="101",ConfigColumnId="billing",Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)} });
        catalog.ConfigPages.AddRange([selection,single]);
        foreach(var field in catalog.ConfigPageColumns.ToArray())
        foreach(var page in new[]{selection,single})
        {
            var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id+=page.Id;copy.ConfigPageId=page.Id;catalog.ConfigPageColumns.Add(copy);
        }
        return catalog;
    }
    private static async Task Probe(string output, string? expectedFilters = null, [CallerFilePath]string source="")
    {
        var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("NODE_HOST_PATH")??"node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(source)!,"OriginalListVueProbe.mjs"));start.ArgumentList.Add(output);
        if (expectedFilters is not null) start.ArgumentList.Add(expectedFilters);
        using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await process.WaitForExitAsync(timeout.Token);Assert.True(process.ExitCode==0,await stdout+await stderr);
    }
}
