using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class ListCheckboxOptionsGenerationTests
{
    /// <summary>原关联下拉的显式复选只读取本页发布且经过原权限约束的候选。</summary>
    [Theory]
    [InlineData("same")]
    [InlineData("root")]
    [InlineData("nonredundant")]
    [InlineData("hidden")]
    [InlineData("independent")]
    [InlineData("unbound")]
    [InlineData("form")]
    [InlineData("catalog")]
    public async Task Original_list_checkbox_uses_legacy_array_scope(string scenario)
    {
        var fixedCatalog = scenario == "catalog";
        var catalog = fixedCatalog ? TemplateVersionCatalogTests.Catalog()
            : RedundantMultiNameCacheTests.Published(RelationOptionsContractTests.Catalog());
        var sourceColumn = catalog.ConfigColumns.Single(column => column.Id == (fixedCatalog ? TemplateVersionCatalog.VersionColumnId : "25"));
        var sourcePage = catalog.ConfigPages.Single(page => page.ConfigTableId == sourceColumn.ConfigTableId);
        var field = catalog.ConfigPageColumns.Single(column => column.ConfigPageId == sourcePage.Id && column.ConfigColumnId == sourceColumn.Id);
        sourceColumn.Extra["filterControlKind"] = JsonSerializer.SerializeToElement("CheckBox");
        field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        if (scenario is "same" or "nonredundant")
            field.Extra["queryDefaultValue"] = JsonSerializer.SerializeToElement("""[9007199254740993,"+09223372036854775807"]""");

        if (scenario == "root")
        {
            sourcePage.WhereSql = "yz_project_id=@current_yz_project_id";
            catalog.ConfigPages.Single(page => page.Id == "301").WhereSql = sourcePage.WhereSql;
            sourceColumn.ControlDetail = """{"tableId":"3","nameField":"name"}""";
        }
        if (scenario == "nonredundant") catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 0;
        if (scenario == "hidden") field.IsShow = field.IsEdit = 0;
        if (scenario is "independent" or "unbound")
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = "28", ConfigTableId = "2", YzProjectId = catalog.YzProjectId, ColumnName = "source_owner_id",
                LogicalType = "int64", LinkConfigTableId = "2"
            });
            sourcePage.WhereSql = "source_owner_id=@parentId AND yz_project_id=@current_yz_project_id";
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "2026", ConfigPageId = sourcePage.Id, ConfigColumnId = "26", YzProjectId = catalog.YzProjectId,
                Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(scenario == "independent" ? 1 : 0) }
            });
        }
        if (scenario == "form")
        {
            sourceColumn.ControlDetail =
                """{"tableId":"3","nameField":"name","whereSql":"parent_id=@parentId AND category_id=@formParameters.relationSource.categoryId"}""";
            catalog.ConfigColumns.AddRange([
                new() { Id = "61", ConfigTableId = "2", YzProjectId = catalog.YzProjectId, ColumnName = "category_id", LogicalType = "int64" },
                new() { Id = "62", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "category_id", LogicalType = "int64" }
            ]);
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "20161", ConfigPageId = sourcePage.Id, ConfigColumnId = "61", YzProjectId = catalog.YzProjectId,
                Extra = new()
                {
                    ["isSearch"] = JsonSerializer.SerializeToElement(1),
                    ["queryDefaultValue"] = JsonSerializer.SerializeToElement("9007199254740993")
                }
            });
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-list-checkbox-options");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var root = NonRedundantApplicationFixture.Root();
            const string rootNamespace = "Example.ListCheckboxOptions";
            if (fixedCatalog)
            {
                // 平台目录属于自举配置，直接生成并装配原前端，避免当作普通业务表合并。
                var generated = Path.Combine(output, "backend/generated");
                new CSharpGenerator().Generate(catalog, generated, rootNamespace);
                new FrontendPackager().Create(catalog, Path.Combine(generated, "frontend"), Path.Combine(output, "frontend"), root);
            }
            else
            {
                Assert.True(new ApplicationPackager().Create(catalog, output, rootNamespace, root).FrontendIncluded);
            }
            var table = fixedCatalog ? "yz_project" : "relation_source";
            var controller = await File.ReadAllTextAsync(Path.Combine(output,
                $"backend/generated/Controllers/{GenerationModel.Pascal(table)}Page{sourcePage.Id}Controller.g.cs"));
            var name = fixedCatalog ? "findNameIdYzYzpVersion" + TemplateVersionCatalog.VersionColumnId : "findNameIdTarget25";
            Assert.Contains($"[HttpPost(\"{name}\")]", controller);
            Assert.Contains("Actor(\"list\")", controller);
            if (!fixedCatalog) Assert.Contains("authorization.RequirePagePermission(\"301\", \"list\")", controller);
            if (scenario == "hidden")
                foreach (var command in new[] { "restore", "build" })
                    await NonRedundantApplicationFixture.BuildAsync(output, command);
            await RunVue(output, scenario, table, sourcePage.Id, name);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>列表单值筛选只开放既有候选路由，不增加记录响应或可写字段。</summary>
    [Theory]
    [InlineData("shared-r1")]
    [InlineData("shared-r0")]
    [InlineData("ordinary-r1")]
    [InlineData("ordinary-r0")]
    [InlineData("catalog")]
    public async Task Original_list_dropdown_works_when_only_the_filter_is_visible(string scenario)
    {
        var shared=scenario.StartsWith("shared",StringComparison.Ordinal);
        var fixedCatalog=scenario=="catalog";
        var catalog=shared?CrossTableExcelSharedGenerationTests.Catalog(scenario):fixedCatalog?TemplateVersionCatalogTests.Catalog()
            :RedundantMultiNameCacheTests.Published(RelationOptionsContractTests.Catalog());
        var fieldId=shared?"282":fixedCatalog?TemplateVersionCatalog.VersionColumnId:"25";
        if(shared)
        {
            // 字典的中间层同时服务于隐藏级联和列表筛选。
            var source=new ColumnMetadata {Id=fieldId,ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="area_id",
                LogicalType="string",Name="地区",ControlKind="List",LinkConfigTableId="4",
                ControlDetail="""{"tableId":"4","table":"shared_excel_area","nameField":"name"}"""};
            source.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("401");
            catalog.ConfigColumns.Add(source);
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="201"&&field.ConfigColumnId is "25" or "80");
            catalog.ConfigPageColumns.Add(new() {Id="201282",ConfigPageId="201",ConfigColumnId=fieldId});
        }
        if(scenario=="ordinary-r0")catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        var field=catalog.ConfigColumns.Single(column=>column.Id==fieldId);
        var pageId=catalog.ConfigPages.Single(page=>page.ConfigTableId==field.ConfigTableId).Id;
        var settings=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==pageId&&item.ConfigColumnId==fieldId);
        settings.IsShow=settings.IsEdit=0;
        settings.Extra["isInGrid"]=settings.Extra["isInEdit"]=JsonSerializer.SerializeToElement(0);
        settings.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        field.Extra.Remove("filterControlKind");
        if (scenario is "ordinary-r1" or "ordinary-r0")
            settings.Extra["queryDefaultValue"] = JsonSerializer.SerializeToElement("+09007199254740993");
        var model=GenerationModel.Create(catalog,"Example.FilterOnlyDropdown");
        var table=model.Tables.Single(item=>item.Source.Id==field.ConfigTableId);
        var page=table.Pages.Single(item=>item.Source.Id==pageId);
        var column=Assert.Single(page.Searchable,item=>item.Source.Id==fieldId);
        Assert.DoesNotContain(page.Readable,item=>item.Source.Id==fieldId);
        Assert.DoesNotContain(page.Writable,item=>item.Source.Id==fieldId);
        Assert.DoesNotContain(GenerationCapabilityAudit.Collect(model),gap=>gap.PageId==pageId&&gap.Column==field.ColumnName);

        var output=BackendRenderer.Render(model).ToDictionary(file=>file.Path,file=>file.Content);
        var controller=output[$"Controllers/{page.Name}Controller.g.cs"];
        var endpoint=fixedCatalog?"findNameIdYzYzpVersion"+fieldId:shared?"findNameIdArea282":"findNameIdTarget25";
        Assert.Contains($"[HttpPost(\"{endpoint}\")]",controller);
        Assert.Contains("Actor(\"list\")",controller);
        if(!fixedCatalog)
        {
            var relation=Assert.Single(RelationCompilation.ForPage(model,page),item=>item.SourceColumn.Source.Id==fieldId);
            Assert.Contains($"authorization.RequirePagePermission(\"{relation.TargetPage.Source.Id}\", \"list\")",controller);
            Assert.Contains($"OptionsPage{pageId}_{fieldId}Async",output[$"Services/{table.Name}Service.g.cs"]);
            Assert.Contains($"OptionsSelected{pageId}_{fieldId}Async",output[$"Services/{table.Name}Service.g.cs"]);
        }
        Assert.DoesNotContain($" {column.Property} {{",output[$"VOs/{page.Name}Vo.g.cs"]);
        Assert.DoesNotContain($" {column.Property} {{",output[$"DTOs/{page.Name}Requests.g.cs"]);
        var list=OriginalUniappListRenderer.Render(model,table,page);
        Assert.Contains($"v-model='filters.{column.JsonName}'",list);
        if (scenario is "ordinary-r1" or "ordinary-r0")
            Assert.Contains("""this.filters.targetId="9007199254740993";""", list);
        Assert.Contains(endpoint,list);
        if(shared)await VerifySharedSelectedOptions(catalog,model.Namespace,fieldId);

        // 移除筛选标记后，完全隐藏的字段不能获得候选路由。
        settings.Extra["isSearch"]=settings.Extra["isInFilter"]=JsonSerializer.SerializeToElement(0);
        model=GenerationModel.Create(catalog,"Example.FilterOnlyDropdown");
        controller=Assert.Single(BackendRenderer.Render(model),file=>file.Path==$"Controllers/{page.Name}Controller.g.cs").Content;
        Assert.DoesNotContain($"[HttpPost(\"{endpoint}\")]",controller);
    }

    /// <summary>执行已生成的筛选专用已选回读，确认项目和字典页固定条件均生效。</summary>
    private static async Task VerifySharedSelectedOptions(MetadataCatalog catalog,string rootNamespace,string fieldId)
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-filter-dropdown");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),rootNamespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor=new RuntimeActor(901,"筛选下拉",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,rootNamespace,"SharedExcelSource",actor:actor,
                authorization:new DropdownListAuthorization(actor),mysqlDialect:true);
            Seed(9007199254740993L,"可选地区",catalog.YzProjectId,1);
            Seed(9007199254740994L,"停用地区",catalog.YzProjectId,0);
            Seed(9007199254740995L,"其它项目", "2",1);

            // 大于 JS 安全整数的 ID 字符串必须逐位保留。
            var options=await runtime.SelectedOptions(fieldId,new RelationOptionsSelectedRequest{SelectedIds=["9007199254740993"]});
            Assert.Equal((9007199254740993L,"可选地区"),Assert.Single(options));
            foreach(var id in new[]{"9007199254740994","9007199254740995"})
                await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.SelectedOptions(fieldId,
                    new RelationOptionsSelectedRequest{SelectedIds=[id]}));

            void Seed(long id,string name,string project,int status) =>
                runtime.Add("SharedExcelArea",new Dictionary<string,object?>
                {
                    ["Id"]=id,["Name"]=name,["SharedExcelCountryId"]=11L,["YzProjectId"]=project,["Status"]=status
                });
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>候选入口仅使用来源筛选动作及实际字典页的列表权。</summary>
    private sealed class DropdownListAuthorization(RuntimeActor actor):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string action)
        {
            Assert.Equal("list",action);
            Assert.Contains(page,new[]{"201","401"});
        }
    }

    /// <summary>实际挂载完整包页面，记录原复选及权限候选请求。</summary>
    private static async Task RunVue(string output, string scenario, string table, string page, string endpoint,
        [CallerFilePath] string source = "")
    {
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(source)!, "ListCheckboxOptionsProbe.mjs"));
        foreach (var argument in new[] { output, scenario, table, page, endpoint }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (Exception error) { await SharedSourceBuildGate.StopOwnProcessAsync(process, stdout, stderr, error); throw; }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }
}
