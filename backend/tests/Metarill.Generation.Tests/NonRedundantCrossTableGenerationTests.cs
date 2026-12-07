using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metarill.Core.Cascades;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>原DTO与页面不改写，真实编译由元数据生成的逻辑VO和稀疏写入。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class NonRedundantCrossTableGenerationTests
{
    /// <summary>四种ID／父键组合生成并编译；名称无物理列，条件在初始化表达式中完整冻结。</summary>
    [Theory][InlineData("string","string")][InlineData("string","int64")][InlineData("int64","string")][InlineData("int64","int64")]
    public async Task Generated_cross_CRUD_compiles_and_keeps_original_protocol(string type,string parentType)
    {
        var catalog=Catalog("nr_cross",type,parentType);var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.NonRedundantCross");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);Assert.Single(CrossTableWriteCompilation.ForService(model,table,page));var read=NonRedundantReadCompilation.ForPage(model,table,page);Assert.Contains(read.Outputs,output=>output.Storage=="country_name");Assert.DoesNotContain(MetadataStoragePolicy.ForTable(catalog,table.Source).PhysicalColumns,column=>column.ColumnName.EndsWith("_name",StringComparison.Ordinal));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nr-cross-generated");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);var service=File.ReadAllText(Path.Combine(directory,"generated/Services/NrCrossSourceService.g.cs"));Assert.Contains("CompileCross(",service);Assert.Contains("PackCross201_25(entity,submitted)",service);Assert.True(service.IndexOf("PackCross201_25(entity,submitted)",StringComparison.Ordinal)<service.IndexOf("await ValidateMutationAsync",StringComparison.Ordinal));var init=service.Split('\n').Single(line=>line.Contains("ReadPlan201="));Assert.Contains("status",init);Assert.DoesNotContain("CrossCondition",init);var hand=Path.Combine(directory,"generated/Services/NrCrossSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 生成后必须保留的手写扩展。\n");var handBytes=await File.ReadAllBytesAsync(hand);new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);Assert.Equal(handBytes,await File.ReadAllBytesAsync(hand));var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var vo = assembly.GetType(model.Namespace + ".Generated.VOs.NrCrossSourcePage201Vo", true)!;
            var row = read.Outputs.ToDictionary(output => output.Storage, _ => (object?)null, StringComparer.Ordinal);
            row["id"] = 9007199254740993L;
            row["country_name"] = "\u00a0";
            row["area_name"] = " \u001c";
            row["place_name"] = " 城\u202f";
            var result = vo.GetMethod("FromReadRow")!.Invoke(null, [row]);
            Assert.Equal("\u00a0/ 城\u202f", vo.GetProperty("PlaceIdDisplayText")!.GetValue(result));
            Assert.Equal(" \u001c", vo.GetProperty("AreaName")!.GetValue(result));
            Assert.Equal(before,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>固定独立R0路径已取得正式证据，原导入开关不再被旧等待文案阻断。</summary>
    [Fact]
    public void Full_package_accepts_independent_R0_lossless_path_import()
    {
        var catalog=Catalog("nr_cross","string","int64");catalog.ConfigPages.Single(page=>page.Id=="201").IsImport=1;RedundantMultiNameCacheTests.Published(catalog);var model=GenerationModel.Create(catalog,"Example.NonRedundantCross");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);
        Assert.Single(CrossTableWriteCompilation.ForService(model,table,page));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
    }

    /// <summary>候选和路径用实际页的标识，Excel 与逻辑条件仍按原稀疏存储层位解析。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, true)]
    public async Task R0_page_role_aliases_keep_sparse_path_and_original_excel(bool shared, bool displayOverride = false,
        bool extraDictionary = false, bool primaryLabel = false)
    {
        const string app = "Example.R0PageRoles";
        var catalog = shared ? CrossTableExcelSharedGenerationTests.Catalog("shared-r0") :
            RedundantMultiNameCacheTests.Published(Catalog("role_sparse", "string", "int64"));
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        control.Name = "主路径";
        control.SortNo = -10_000;
        var original = catalog.ConfigPages.Single(page => page.Id == "201");
        original.Extra.Remove("type");
        original.IsImport = 1;
        original.IsExport = 1;
        var alternate = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;
        alternate.Id = "290";
        alternate.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
        alternate.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        catalog.ConfigPages.Add(alternate);
        var roles = new[] { "page-country", "page-area", "page-place" };
        var detail = JsonNode.Parse(control.ControlDetail)!.AsObject();
        var expectedDisplayField = primaryLabel ? "id" : "page_label";
        string? expectedDictionaryId = null;
        for (var index = 0; index < roles.Length; index++)
            detail["levels"]![index]!["key"] = roles[index];
        if (displayOverride)
        {
            var leafName = detail["levels"]![2]!["table"]!.GetValue<string>();
            var leaf = catalog.ConfigTables.Single(table => table.TableName == leafName);
            var dictionary = catalog.ConfigPages.Single(page => page.ConfigTableId == leaf.Id);
            expectedDictionaryId = dictionary.Id;
            catalog.ConfigColumns.Add(new()
            {
                Id = "690", ConfigTableId = leaf.Id, ColumnName = "page_label", Name = "页面名称",
                LogicalType = "string", ColumnLength = "64"
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "691", ConfigPageId = dictionary.Id, ConfigColumnId = "690", IsShow = 1
            });
            detail["levels"]![2]!["nameField"] = expectedDisplayField;
            if (extraDictionary)
            {
                // 同表的停用字典也可公开简称和父键，原业务页仍只能使用已绑定的活动字典。
                var other = new PageMetadata { Id = "695", ConfigTableId = leaf.Id, WhereSql = "status=0" };
                catalog.ConfigPages.Add(other);
                catalog.ConfigPageColumns.Add(new()
                {
                    Id = "696", ConfigPageId = other.Id, ConfigColumnId = "690", IsShow = 1
                });
                var parentName = detail["levels"]![2]!["parentField"]!.GetValue<string>();
                catalog.ConfigPageColumns.Add(new()
                {
                    Id = "697", ConfigPageId = other.Id, IsShow = 1,
                    ConfigColumnId = catalog.ConfigColumns.Single(field =>
                        field.ConfigTableId == leaf.Id && field.ColumnName == parentName).Id
                });
            }
        }
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == original.Id).ToArray())
        {
            var clone = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            clone.Id = alternate.Id + "_" + field.Id;
            clone.ConfigPageId = alternate.Id;
            if (clone.ConfigColumnId == control.Id)
            {
                clone.IsShow = clone.IsEdit = 1;
                clone.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail.ToJsonString());
            }
            catalog.ConfigPageColumns.Add(clone);
        }
        var model = GenerationModel.Create(catalog, app);
        var table = model.Tables.Single(table => table.Source.Id == source.Id);
        var page = table.Pages.Single(item => item.Source.Id == alternate.Id);
        var definition = CrossTableWriteCompilation.Resolve(model, table, page, table.Columns.Single(column => column.Source.Id == control.Id));
        Assert.True(definition.Definition is not null, definition.Reason);
        var plan = definition.Definition!;
        Assert.Equal(roles, plan.Read.Levels.Select(level => level.Key));
        Assert.Equal(displayOverride ? expectedDisplayField : "name", plan.Read.Levels[^1].Name.Source.ColumnName);
        if (displayOverride) Assert.Equal(expectedDictionaryId, plan.Read.Levels[^1].Page.Source.Id);
        Assert.Equal(new[] { "country_id", "area_id", "place_id" }, plan.Levels.Select(level => level.Id.Source.ColumnName));
        Assert.False(MetadataStoragePolicy.ForTable(catalog, source).IsPhysical(plan.Levels[0].Name.Source));
        var scopeField = displayOverride ? "place_name" : "country_name";
        var membership = NonRedundantReads.CompilePageMembership(catalog, source, alternate, [scopeField],
            new HashSet<string> { scopeField }, new HashSet<string>());
        Assert.Equal("int64", membership.OutputTypes["id"]);
        if (displayOverride && !extraDictionary)
        {
            // 同实体的另一张候选页即使公开别名，也不能替换原级联的固定范围。
            var moved = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
            var leaf = plan.Read.Levels[^1];
            var otherPage = new PageMetadata
            {
                Id = "693", ConfigTableId = leaf.Target.Source.Id, WhereSql = leaf.Page.Source.WhereSql
            };
            moved.ConfigPages.Add(otherPage);
            moved.ConfigPageColumns.Single(field => field.Id == "691").ConfigPageId = otherPage.Id;
            moved.ConfigPageColumns.Add(new()
            { Id = "694", ConfigPageId = otherPage.Id, ConfigColumnId = leaf.Parent!.Source.Id, IsShow = 1 });
            var movedSource = moved.ConfigTables.Single(table => table.Id == source.Id);
            var movedPage = moved.ConfigPages.Single(page => page.Id == alternate.Id);
            var error = Assert.Throws<NotSupportedException>(() => NonRedundantReads.CompilePageMembership(moved, movedSource,
                movedPage, [scopeField], new HashSet<string> { scopeField }, new HashSet<string>()));
            Assert.Contains("同一字典页", error.Message);
        }
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r0-page-roles");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var full = Path.Combine(directory, "full");
            var package = new ApplicationPackager().Create(catalog, full, app, NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            var detailPage = await File.ReadAllTextAsync(Path.Combine(full, "frontend/pages/yzp", source.TableName + "-detail-290.vue"));
            Assert.All(roles, role => Assert.Contains(role, detailPage));
            var replay = Path.Combine(directory, "replay");
            new CSharpGenerator().Generate(catalog, Path.Combine(replay, "generated"), app);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(replay);
            var actor = new RuntimeActor(901, "非冗余页级角色", false, catalog.YzProjectId, "5");
            using var runtime = new SharedExcelReadTransport(assembly, app, table.Name, pageId: "290",
                actor: actor, authorization: new RoleAuthorization(actor));
            var ids = new[] { 11L, 21L, 31L };
            var names = new[] { "国甲", "区甲", primaryLabel ? "31" : displayOverride ? "旧城别称" : "城甲" };
            for (var index = 0; index < plan.Read.Levels.Count; index++)
            {
                var level = plan.Read.Levels[index];
                var values = new Dictionary<string, object?> { ["Id"] = ids[index], ["Name"] = index == 2 ? "城甲" : names[index],
                    ["YzProjectId"] = catalog.YzProjectId, ["Status"] = 1 };
                if (displayOverride && index == 2) values["PageLabel"] = names[index];
                if (level.Parent is { } parentColumn) values[parentColumn.Property] = ids[index - 1];
                runtime.Add(level.Target.Name, values);
            }
            var option = Assert.Single(await runtime.CrossOptions("25", new CascadeTreeOptionsRequest { LevelKey = roles[0] }));
            Assert.Equal(("11", "国甲"), (option.Value, option.Name));
            if (extraDictionary)
            {
                var leaf = plan.Read.Levels[^1];
                runtime.Add(leaf.Target.Name, new Dictionary<string, object?>
                {
                    ["Id"] = 32L, ["Name"] = "停用城市", ["PageLabel"] = names[2], ["Status"] = 0,
                    ["YzProjectId"] = catalog.YzProjectId, [leaf.Parent!.Property] = ids[1]
                });
                var leafOption = Assert.Single(await runtime.CrossOptions("25", new CascadeTreeOptionsRequest
                {
                    LevelKey = roles[2], SelectedPath = JsonSerializer.SerializeToElement(new { countryId = "11", areaId = "21" })
                }));
                Assert.Equal(("31", names[2]), (leafOption.Value, leafOption.Name));
            }
            await Assert.ThrowsAsync<ArgumentException>(() => runtime.CrossOptions("25",
                new CascadeTreeOptionsRequest { LevelKey = plan.Read.Levels[0].StorageRoleKey }));
            var request = new CascadeTreePathRequest { LeafId = JsonSerializer.SerializeToElement("31") };
            var path = await (Task<CrossTablePath>)runtime.GeneratedService.GetType().GetMethod("CrossPath290_25Async")!
                .Invoke(runtime.GeneratedService, [request, actor, CancellationToken.None])!;
            Assert.Equal(roles, path.Path.Select(node => node.LevelKey));
            Assert.Equal(names, path.Path.Select(node => node.Name));

            object storedPlace = plan.Levels[^1].Id.Source.LogicalType == "string" ? "31" : 31L;
            var readNameProjection = false;
            runtime.Transport.QueryRows = (sql, _) =>
            {
                var projectionEnd = sql.IndexOf($" FROM `{source.TableName}`", StringComparison.Ordinal);
                if (projectionEnd < 0) return null;
                var projection = sql[..projectionEnd].Replace("`", "", StringComparison.Ordinal);
                if (displayOverride && Regex.IsMatch(projection, @"\bAS place_name\b"))
                {
                    readNameProjection = true;
                    Assert.Contains($".`{expectedDisplayField}`", sql[..projectionEnd]);
                }
                var row = new Dictionary<string, object?> { ["id"] = 51L, ["name"] = "记录",
                    ["country_id"] = 11L, ["country_name"] = "国甲", ["area_id"] = 21L, ["area_name"] = "区甲",
                    ["place_id"] = 31L, ["place_name"] = names[2], ["warehouse_id"] = null, ["warehouse_name"] = null };
                var receipt = new DataTable();
                var values = new List<object>();
                foreach (var pair in row.Where(pair => Regex.IsMatch(projection, $@"\bAS {pair.Key}\b")))
                    Add(pair.Key, pair.Value);
                foreach (Match input in Regex.Matches(projection, @"b\.(\w+) AS (metarill_cross_input_\d+)"))
                    Add(input.Groups[2].Value, input.Groups[1].Value == "place_id" ? storedPlace : null);
                foreach (Match valid in Regex.Matches(projection, @" AS (metarill_cross_valid_\d+)"))
                    Add(valid.Groups[1].Value, 1);
                receipt.Rows.Add(values.ToArray());
                return receipt;

                void Add(string column, object? value)
                {
                    receipt.Columns.Add(column, typeof(object));
                    values.Add(value ?? DBNull.Value);
                }
            };
            if (displayOverride)
            {
                // 详情直接投影名称。Excel 先读取 ID，再在原快照内按页面名称反查。
                var detailMethod = runtime.GeneratedService.GetType().GetMethod("Detail290Async")!;
                var detailTask = (Task)detailMethod.Invoke(runtime.GeneratedService, [51L, null, actor, CancellationToken.None])!;
                await detailTask;
                var modelValue = detailTask.GetType().GetProperty("Result")!.GetValue(detailTask);
                Assert.NotNull(modelValue);
                Assert.Equal(names[2], modelValue.GetType().GetProperty("PlaceName")!.GetValue(modelValue));
                Assert.True(readNameProjection);
            }
            var export = await runtime.Export();
            var row = export.Headers.Zip(Assert.Single(export.Rows)).ToDictionary(pair => pair.First, pair => pair.Second);
            Assert.Equal(string.Join("/", names), row["主路径"]);
            var parsed = await runtime.Parse(row);
            Assert.Equal(ids.Select(id => id.ToString()), new[] { "countryId", "areaId", "placeId" }.Select(field => parsed[field].ToString()));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>本测试按实际来源及字典页验证原读取权限。</summary>
    private sealed class RoleAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation)
        {
            if (pageId == "290") Assert.Contains(operation, new[] { "list", "import", "export" });
            else { Assert.Equal("list", operation); Assert.Contains(pageId, new[] { "301", "401", "501", "801" }); }
        }
    }

    /// <summary>隐藏控件的固定链仍完整证明，Full可装配但不能扩大只读投影。</summary>
    [Fact]
    public async Task Hidden_proven_cross_keeps_Full_package_and_generation_without_exposing_ids()
    {
        var catalog=Catalog("hidden_nr_cross","string","int64");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="25");RedundantMultiNameCacheTests.Published(catalog);var model=GenerationModel.Create(catalog,"Example.HiddenCross");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);Assert.Single(CrossTableWriteCompilation.ForService(model,table,page));Assert.DoesNotContain(page.Readable,column=>column.Source.Id=="25");Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nr-hidden-cross-gate");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{var full=Path.Combine(directory,"full");Assert.True(new ApplicationPackager().Create(catalog,full,model.Namespace,NonRedundantApplicationFixture.Root()).FrontendIncluded);var backend=Path.Combine(directory,"backend-only");var result=new CSharpGenerator().Generate(catalog,Path.Combine(backend,"generated"),model.Namespace);Assert.DoesNotContain(result.Warnings,warning=>warning.Contains("隐藏控件"));var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(backend);var vo=assembly.GetType(model.Namespace+".Generated.VOs.HiddenNrCrossSourcePage201Vo")!;Assert.Null(vo.GetProperty("PlaceId"));Assert.Null(vo.GetProperty("CountryName"));}
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>新增跨表门禁不扩大到既有selfTree，隐藏的已支持控件仍可正常发布完整包。</summary>
    [Fact]
    public async Task Existing_hidden_self_tree_keeps_its_supported_full_application()
    {
        var catalog=NonRedundantSelfTreeTests.Catalog("hidden_self",automatic:true);catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="25");RedundantMultiNameCacheTests.Published(catalog);var model=GenerationModel.Create(catalog,"Example.HiddenSelf");Assert.Empty(GenerationCapabilityAudit.Collect(model));var boundary=Path.Combine(Path.GetTempPath(),"metarill-hidden-self-full");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try{var result=new ApplicationPackager().Create(catalog,output,model.Namespace,NonRedundantApplicationFixture.Root());Assert.True(result.FrontendIncluded);}finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>导出包只用自己的Core／Data源码编译，不能借工作区DLL掩盖依赖遗漏。</summary>
    [Fact]
    public async Task Backend_only_package_builds_with_its_own_runtime_sources()
    {
        var catalog=Catalog("nr_cross","int64","string");var boundary=Path.Combine(Path.GetTempPath(),"metarill-nr-cross-backend-package");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new ApplicationPackager().Create(catalog,directory,"Example.NonRedundantCrossPackage",NonRedundantApplicationFixture.Root(),ApplicationPackageMode.BackendOnly);foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(directory,operation);Assert.True(File.Exists(Path.Combine(directory,"src/Metarill.Data/Queries/MySqlNonRedundantReadPlan.CrossTable.cs")));}
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>生成与真实MySQL使用同一四表目录，原选择页及字符串ID响应不变。</summary>
    internal static MetadataCatalog Catalog(string prefix,string type,string parentType)
    {
        var catalog=CrossTableReadTests.Catalog(prefix,parentType,parentType);catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;var column=catalog.ConfigColumns.Single(column=>column.Id=="25");column.LogicalType=type;column.ColumnLength=type=="string"?"64":"";var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsCopy=1;page.Extra["type"]=JsonSerializer.SerializeToElement(2);catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);return catalog;
    }
}
