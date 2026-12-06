using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>联动依赖在生成阶段签发，导入的首列覆盖和全部依赖拓扑保持明确。</summary>
public sealed class FormConditionGenerationTests
{
    /// <summary>首列若为关联，必须递归解析全部条件依赖；顺序不能取Excel的属性次序。</summary>
    [Fact]
    public async Task Full_form_dependency_closure_compiles_with_original_nested_and_flat_slots()
    {
        var catalog=Catalog();var model=GenerationModel.Create(catalog,"Example.FormPlan");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=table.Pages.Single();
        var plan=ImportDependencyCompilation.ForPage(model,table,page);Assert.Equal(new[]{"25","27","28"},plan.MatchFields.Order());
        var order=plan.Order.Select(column=>column.Source.Id).ToList();Assert.True(order.IndexOf("27")<order.IndexOf("25"));Assert.True(order.IndexOf("28")<order.IndexOf("25"));
        var directory=Path.Combine(Path.GetTempPath(),"metarill-form-plan",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,model.Namespace);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationSourceService.g.cs"));
            Assert.Contains(".ForUpdate().Limit(2).ToListAsync(entity => new global::Example.FormPlan.Generated.Entities.RelationSource { Id = entity.Id, Allowed = entity.Allowed, Minimum = entity.Minimum }, cancellationToken)",service);
            Assert.Contains("var candidates = await query.Limit(2).ToListAsync(entity => new { entity.Id }, cancellationToken);",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            Assert.NotNull(assembly.GetType("Example.FormPlan.Generated.Services.RelationSourceService",true));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,Path.Combine(Path.GetTempPath(),"metarill-form-plan"));}
    }
    /// <summary>首列关联改用锁定记录的联动值再次解析时，禁止覆盖到另一个同名目标。</summary>
    [Theory]
    [InlineData("List")]
    [InlineData("SelectPage")]
    public void Relation_overwrite_keeps_the_key_that_selected_the_locked_record(string control)
    {
        var catalog = Catalog();
        var keyColumn = catalog.ConfigColumns.Single(column => column.Id == "25");
        keyColumn.Name = "关联对象";
        keyColumn.ControlKind = control;
        if (control == "SelectPage")
        {
            catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 0;
            catalog.ConfigPages.Single(page => page.Id == "301").Extra["type"] = JsonSerializer.SerializeToElement(1);
        }
        keyColumn.ControlDetail = JsonSerializer.Serialize(new
        {
            tableId = "3", pageId = "301", nameField = "name", whereSql = "id>=@formParameters.minimum"
        });
        var model = GenerationModel.Create(catalog, "Example.FormOverwrite");
        var table = model.Tables.Single(table => table.Source.Id == "2");
        var service = ImportRenderer.Service(model, table, table.Pages.Single());

        Assert.Contains("existing is null ? JsonSerializer.Deserialize<long?>(\"1\", JsonOptions) : existing.Minimum", service);
        int match = service.IndexOf(".ForUpdate().Limit(2)", StringComparison.Ordinal);
        int reparse = service.IndexOf("actor, importExisting, false", StringComparison.Ordinal);
        int compare = service.IndexOf("!JsonElement.DeepEquals(matchValue, resolvedMatchValue)", StringComparison.Ordinal);
        int update = service.IndexOf("var update = ReadRow", StringComparison.Ordinal);
        Assert.True(match >= 0 && match < reparse && reparse < compare && compare < update);
        Assert.Contains("PageImportError.OverwriteKeyChanged, columnName:", service);
    }

    /// <summary>真实生成服务使用原时钟或原生时长的表单值查候选，Excel 继续通过同一依赖。</summary>
    [Theory]
    [InlineData(true, "2026-11-24 12:34:56.123456", "12:34:56.123456", "-30:00:00")]
    [InlineData(false, "-30:01:02.123456", "-30:01:02.123456", "2026-11-24 12:34:56")]
    public async Task Time_form_dependencies_bind_the_original_options_and_import_contract(bool clock,
        string input, string canonical, string invalid)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "27");
        source.LogicalType = source.ColumnType = "time";
        source.ControlKind = clock ? "time" : "";
        source.DefaultValue = canonical;
        var target = catalog.ConfigColumns.Single(column => column.Id == "35");
        target.LogicalType = target.ColumnType = "time";
        catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail =
            """{"tableId":"3","nameField":"name","whereSql":"parent_id=@parentId AND alias=@formParameters.relationSource.allowed"}""";
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-time-relation-form");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, "Example.TimeForm");
            await File.WriteAllTextAsync(Path.Combine(directory, "Directory.Build.props"),
                "<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType("Example.TimeForm.Generated.Services.RelationSourceService", true)!;
            var reader = service.GetMethod("ReadOptionsForm201_25",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            Assert.NotNull(reader);
            IReadOnlyDictionary<string, object?> Read(JsonElement values) =>
                (IReadOnlyDictionary<string, object?>)reader.Invoke(null, [values])!;
            const string variable = "formParameters.relationSource.allowed";
            Assert.Equal(Metarill.Core.Contracts.SqlTimeValue.ParseText(canonical), Read(
                JsonSerializer.SerializeToElement(new { relationSource = new { allowed = input } }))[variable]);
            Assert.Null(Read(JsonSerializer.SerializeToElement(new { allowed = "" }))[variable]);
            Assert.Null(Read(JsonSerializer.SerializeToElement(new { allowed = (string?)null }))[variable]);
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                Read(JsonSerializer.SerializeToElement(new { allowed = invalid })));
            Assert.IsType<ArgumentException>(error.InnerException);

            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services/RelationSourceService.g.cs"));
            Assert.Contains("relationContext[\"allowed\"] = JsonSerializer.SerializeToElement(existing is null ?", code);
            Assert.Contains("BindTimeFormValue(relationContext[\"allowed\"], " + (clock ? "true" : "false") + ")", code);
            Assert.Contains("[\"formParameters.relationSource.allowed\"] = entity.Allowed", code);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }

    }

    /// <summary>联动字段本身是另一个关系时，循环必须在原子批次写盘前拒绝。</summary>
    [Fact]
    public void Form_dependencies_cannot_cycle_through_another_relation()
    {
        var catalog=Catalog();var allowed=catalog.ConfigColumns.Single(column=>column.Id=="27");allowed.ControlKind="List";allowed.LinkConfigTableId="3";allowed.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
        allowed.ControlDetail=JsonSerializer.Serialize(new{tableId="3",nameField="name",whereSql="id=@formParameters.targetId"});
        var directory=Path.Combine(Path.GetTempPath(),"metarill-form-cycle",Guid.NewGuid().ToString("N"));Assert.Contains("循环依赖",Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,"Example.FormCycle")).Message);Assert.False(Directory.Exists(directory));
    }
    /// <summary>跨对象槽没有可信实体映射、类型不符或未开放字段不能偷偷使用请求值。</summary>
    [Theory]
    [InlineData("alias=@formParameters.otherTable.allowed")]
    [InlineData("alias=@formParameters.missing")]
    [InlineData("alias=@formParameters.minimum")]
    [InlineData("id=@formParameters.allowed")]
    [InlineData("alias=@current_password")]
    [InlineData("id=@formParameters.id")]
    public void Unproven_dependencies_reject_the_whole_batch(string where)
    {
        var catalog=Catalog();catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail=JsonSerializer.Serialize(new{tableId="3",nameField="name",whereSql=where});
        var directory=Path.Combine(Path.GetTempPath(),"metarill-form-invalid",Guid.NewGuid().ToString("N"));Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,"Example.FormInvalid"));Assert.False(Directory.Exists(directory));
    }
    /// <summary>页面未开放的依赖即使物理存在，也不能通过候选请求读取或获得写入上下文。</summary>
    [Fact]
    public void Unpublished_source_fields_do_not_become_form_dependencies()
    {
        var catalog=Catalog();catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");var model=GenerationModel.Create(catalog,"Example.FormHidden");Assert.Throws<InvalidOperationException>(()=>RelationCompilation.ForPage(model,model.Tables.Single(table=>table.Source.Id=="2").Pages.Single()));
    }

    /// <summary>原详情的候选和已选回读使用各自当前表单，列表仍提交草稿中的固定槽。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task Original_list_form_conditions_follow_each_detail_and_filter_instance(int storageMode, bool routeParent)
    {
        var catalog=Catalog();
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu=storageMode;
        if (routeParent)
        {
            // 子页父键固定由路由提供，原详情不为该字段开启自动回传。
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "20126", ConfigPageId = "201", ConfigColumnId = "26", IsShow = 1, IsEdit = 0
            });
            catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail = """
                {"tableId":"3","nameField":"name","whereSql":"parent_id=@formParameters.relationSource.parentId AND name LIKE @formParameters.relationSource.allowed AND id>=@formParameters.minimum"}
                """;
        }
        foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "27" or "28"))column.Extra["isAutoPostBack"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigColumns.Single(column=>column.Id=="25").Extra["isAutoPostBackQuery"]=JsonSerializer.SerializeToElement(1);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigColumnId is "25" or "27" or "28"))
        {
            field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
            // 关系列排在依赖字段之前，首次已选回读必须等整组默认条件应用完毕。
            field.Extra["queryDefaultValue"] = JsonSerializer.SerializeToElement(field.ConfigColumnId switch
            {
                "25" => "9007199254740993",
                "27" => "甲%_'",
                _ => "9007199254743000"
            });
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-form-list-ui");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.FormListUi");
            foreach(var kind in new[]{"detail","list"})
            {
                var source=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/relation_source-"+kind+"-201.vue"));
                Assert.Contains(JsonSerializer.Serialize("formFields")+":"+JsonSerializer.Serialize(new[]{new{field="allowed",table="relationSource"},new{field="minimum",table="relationSource"}}),source);
                Assert.Contains("<zxz-uni-data-select",source);
                if (kind == "detail") Assert.Contains("\"formFromEntity\":true", source);
                else Assert.DoesNotContain("\"formFromEntity\"", source);
            }
            await Probe(output);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>子页下拉直接使用来源父路由，平铺和嵌套表单槽都不能覆盖同一个已发布父键。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task Original_options_bind_the_source_parent_without_a_duplicate_filter(int targetStorage)
    {
        var catalog = Catalog();
        foreach (var table in catalog.ConfigTables) table.YzProjectId = catalog.YzProjectId;
        foreach (var page in catalog.ConfigPages) page.YzProjectId = catalog.YzProjectId;
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        target.IsRongyu = targetStorage;
        // 父字段由页面范围固定，可读但没有额外的列表筛选框。
        catalog.ConfigPageColumns.Add(new() { Id = "20126", ConfigPageId = "201", ConfigColumnId = "26", IsShow = 1, IsEdit = 0 });
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "25")
            .Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail = JsonSerializer.Serialize(new
        {
            tableId = "3", nameField = targetStorage == 0 ? "id" : "name",
            whereSql = "parent_id=@formParameters.relationSource.parentId AND name LIKE @formParameters.allowed"
        });

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-options-source-form-parent");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, "Example.FormSourceParent");
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/RelationSourceService.g.cs"));
            Assert.Equal(3, code.Split("ReadOptionsForm201_25(request.FormParameters, request.ParentId)", StringSplitOptions.None).Length - 1);
            Assert.Contains("ValidateOptionsSourceParents201Async(parentId, actor, cancellationToken)", code);
            Assert.Equal(targetStorage == 0, code.Contains("DerivedOptionsScope201_25Async", StringComparison.Ordinal));
            var list = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/relation_source-list-201.vue"));
            Assert.Contains("\"requireParent\":true", list, StringComparison.Ordinal);
            Assert.DoesNotContain("v-model='filters.parentId'", list, StringComparison.Ordinal);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType("Example.FormSourceParent.Generated.Services.RelationSourceService", true)!;
            var reader = service.GetMethod("ReadOptionsForm201_25", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            const long parent = 9007199254740993L;
            const string parentText = "9007199254740993";
            const string variable = "formParameters.relationSource.parentId";
            foreach (var form in new[]
            {
                JsonSerializer.SerializeToElement(new { allowed = "可选%" }),
                JsonSerializer.SerializeToElement(new { allowed = "可选%", parentId = "9007199254740994",
                    relationSource = new { parentId = "9007199254740995" } })
            })
            {
                var values = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(reader.Invoke(null, [form, parentText]));
                Assert.Equal(parent, values[variable]);
                Assert.Equal("可选%", values["formParameters.allowed"]);
                var noRoute = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(reader.Invoke(null, [form, null]));
                Assert.Null(noRoute[variable]);
            }

            var missing = JsonSerializer.SerializeToElement(new { parentId = parentText });
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => reader.Invoke(null, [missing, parentText]));
            Assert.IsType<ArgumentException>(error.InnerException);
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>只有来源父条件时，原下拉直接沿用父参数，无需访问表单缓存。</summary>
    [Fact]
    public void Parent_only_list_candidates_do_not_publish_a_form_slot()
    {
        var catalog = Catalog();
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "20126", ConfigPageId = "201", ConfigColumnId = "26", IsShow = 1, IsEdit = 0
        });
        catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail = """
            {"tableId":"3","nameField":"name","whereSql":"parent_id=@formParameters.relationSource.parentId"}
            """;
        var model = GenerationModel.Create(catalog, "Example.ParentOnlyDropdown");
        var page = model.Tables.Single(table => table.Source.Id == "2").Pages.Single();
        var column = page.DetailColumns.Single(field => field.Source.Id == "25");
        foreach (var filter in new[] { false, true })
        {
            var descriptor = OriginalRemoteOptionsCompilation.Definition(model, page, column, "target_list", filter, out _);
            Assert.NotNull(descriptor);
            Assert.Contains("\"requireParent\":true", descriptor);
            Assert.DoesNotContain("\"formFields\"", descriptor);
            Assert.DoesNotContain("\"formFromEntity\"", descriptor);
        }
    }

    /// <summary>原列表必须提供候选所需的标量，两种筛选控件都不能发布无法输入的条件。</summary>
    [Theory]
    [InlineData(false, "missing", false)]
    [InlineData(true, "missing", false)]
    [InlineData(false, "range", false)]
    [InlineData(true, "range", false)]
    [InlineData(false, "text", true)]
    [InlineData(true, "text", true)]
    public async Task Original_list_filter_publishes_only_usable_candidate_dependencies(bool checkbox, string dependencyKind, bool valid)
    {
        var catalog = Catalog();
        var relationship = catalog.ConfigColumns.Single(column => column.Id == "25");
        var dependency = catalog.ConfigColumns.Single(column => column.Id == "27");
        var dependencyField = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == dependency.Id);
        var relationshipField = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == relationship.Id);
        relationshipField.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        if (checkbox) relationship.Extra["filterControlKind"] = JsonSerializer.SerializeToElement("CheckBox");
        relationship.ControlDetail = """
            {"tableId":"3","nameField":"name","whereSql":"parent_id=@parentId AND alias=@formParameters.allowed"}
            """;
        if (dependencyKind != "missing")
        {
            dependencyField.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
            dependency.LogicalType = catalog.ConfigColumns.Single(column => column.Id == "35").LogicalType = "date";
            dependency.DefaultValue = "2026-12-06";
            dependency.ControlKind = "date";
            if (dependencyKind == "text") dependencyField.Extra["controlKind"] = JsonSerializer.SerializeToElement("Text");
        }
        foreach (var table in catalog.ConfigTables) table.YzProjectId = catalog.YzProjectId;
        catalog.YzAdminTypes.Add(new() { Id = "5", YzProjectId = catalog.YzProjectId, Name = "联动测试后台" });
        foreach (var page in catalog.ConfigPages)
        {
            page.YzProjectId = catalog.YzProjectId;
            page.YzAdminTypeId = "5";
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-list-filter-dependencies");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            var result = new CSharpGenerator().Generate(catalog, generated, "Example.FilterDependencies");
            if (valid)
            {
                new FrontendPackager().Validate(catalog);
                Assert.DoesNotContain(result.Warnings, warning => warning.Contains("标量筛选", StringComparison.Ordinal));
                var list = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/relation_source-list-201.vue"));
                Assert.Contains(checkbox ? "\"name\":\"allowed\"" : "\"field\":\"allowed\",\"table\":\"relationSource\"", list);
                Assert.Contains("v-model='filters.allowed' confirm-type='search'", list);
                return;
            }

            bool IncludesMissingFilter(string message) =>
                message.Contains("201", StringComparison.Ordinal) &&
                message.Contains("target_id", StringComparison.Ordinal) &&
                message.Contains("allowed", StringComparison.Ordinal) &&
                message.Contains("标量筛选", StringComparison.Ordinal);
            Assert.Contains(result.Warnings, IncludesMissingFilter);
            using var capabilities = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(generated, "generation-capabilities.json")));
            Assert.Contains(capabilities.RootElement.GetProperty("unsupportedControls").EnumerateArray(), item =>
                item.GetProperty("pageId").GetString() == "201" && item.GetProperty("column").GetString() == "target_id" &&
                item.GetProperty("usage").GetString() == "filter" &&
                item.GetProperty("reason").GetString()!.Contains("allowed", StringComparison.Ordinal));

            var full = Path.Combine(directory, "full");
            var error = Assert.Throws<InvalidOperationException>(() =>
                new ApplicationPackager().Create(catalog, full, "Example.FilterDependencies", NonRedundantApplicationFixture.Root()));
            Assert.True(IncludesMissingFilter(error.Message), error.Message);
            Assert.False(Directory.Exists(full));
            Assert.Empty(Directory.EnumerateDirectories(directory, "full.staging-*"));
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>未配置自动回传或只开放列表的依赖继续使用原槽。</summary>
    [Theory]
    [InlineData("query")]
    [InlineData("postback")]
    [InlineData("grid")]
    public void Non_live_relation_slots_keep_the_original_input_source(string reason)
    {
        var catalog = Catalog();
        foreach (var dependency in catalog.ConfigColumns.Where(column => column.Id is "27" or "28"))
            dependency.Extra["isAutoPostBack"] = JsonSerializer.SerializeToElement(reason == "postback" && dependency.Id == "27" ? 0 : 1);
        catalog.ConfigColumns.Single(column => column.Id == "25").Extra["isAutoPostBackQuery"] = JsonSerializer.SerializeToElement(reason == "query" ? 0 : 1);
        if (reason == "grid")
        {
            var gridOnly = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "27");
            gridOnly.IsShow = 1;
            gridOnly.IsEdit = 0;
        }
        var model = GenerationModel.Create(catalog, "Example.Scope");
        var page = model.Tables.Single(table => table.Source.Id == "2").Pages.Single();
        var column = page.DetailColumns.Single(field => field.Source.Id == "25");
        var descriptor = OriginalRemoteOptionsCompilation.Definition(model, page, column, "target_list", false, out _);
        Assert.NotNull(descriptor);
        Assert.Contains("\"formFields\"", descriptor);
        Assert.DoesNotContain("\"formFromEntity\"", descriptor);
    }


    /// <summary>仅替换网络/uni宿主，Node从本仓库锁定依赖加载实际生成Vue和真实运行时。</summary>
    private static async Task Probe(string output,[System.Runtime.CompilerServices.CallerFilePath]string file="")
    {
        var start=new System.Diagnostics.ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(file)!,"GeneratedRelationFormUiProbe.mjs"));start.ArgumentList.Add(output);
        using var process=System.Diagnostics.Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await process.WaitForExitAsync(timeout.Token);Assert.True(process.ExitCode==0,await stdout+await stderr);
    }

    /// <summary>只构造本轮元数据，前端复用原槽，不手写生成Service或物理建表SQL。</summary>
    internal static MetadataCatalog Catalog()
    {
        var catalog=RelationOptionsContractTests.Catalog();var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsImport=1;page.IsExport=1;page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        catalog.ConfigColumns.AddRange([new(){Id="27",ConfigTableId="2",ColumnName="allowed",Name="分类",LogicalType="string",DefaultValue="允许%"},new(){Id="28",ConfigTableId="2",ColumnName="minimum",Name="最小ID",LogicalType="int64",DefaultValue="1"}]);
        catalog.ConfigColumns.Single(column=>column.Id=="25").SortNo=-5;
        foreach(var id in new[]{"27","28"})catalog.ConfigPageColumns.Add(new(){Id="201"+id,ConfigPageId="201",ConfigColumnId=id,IsShow=0});
        catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail=JsonSerializer.Serialize(new{tableId="3",nameField="name",whereSql="parent_id=@parentId AND name LIKE @formParameters.relationSource.allowed AND id>=@formParameters.minimum"});
        return catalog;
    }
}
