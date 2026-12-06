using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>主子页使用真实元数据和生成 Vue，验证父范围、交互及写入隔离。</summary>
public sealed class GeneratedChildrenTests
{
    /// <summary>执行真正生成的页签、子列表、导航和弹层脚本，不以拼接字符串代替行为验证。</summary>
    [Theory]
    [InlineData("id", false)] [InlineData("string", false)]
    [InlineData("id", true)] [InlineData("string", true)]
    public async Task Generated_children_execute_saved_parent_popup_navigation_and_readonly_contracts(string parentType, bool inlineEdit)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-children"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog();
            catalog.ConfigColumns.Single(column => column.Id == "203").LogicalType = parentType;
            if (inlineEdit)
                catalog.ConfigPages.Single(page => page.Id == "201").Extra["isListEdit"] = JsonSerializer.SerializeToElement(1);
            new CSharpGenerator().Generate(catalog, output, "Example.Children");
            var path = Path.Combine(output, "frontend/pages/yzp/customer-detail-101.vue"); var before = File.ReadAllText(path);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(before, "<uni-forms "));
            Assert.True(before.IndexOf("</uni-forms>", StringComparison.Ordinal) < before.IndexOf("<ChildList", StringComparison.Ordinal));
            Assert.Contains("v-if=\"visibleSonIndices.includes(0)\" v-show=\"activeSonItem === 0\"", before); Assert.Contains(":parent_id='id'", before); Assert.Contains(":parentReadOnlyCondition='readOnlyCondition'", before);
            catalog.ConfigChildren.Reverse(); new CSharpGenerator().Generate(catalog, output, "Example.Children"); Assert.Equal(before, File.ReadAllText(path));
            if (inlineEdit)
            {
                var list = File.ReadAllText(Path.Combine(output, "frontend/pages/yzp/customer_note-list-201.vue"));
                var detail = File.ReadAllText(Path.Combine(output, "frontend/pages/yzp/customer_note-detail-201.vue"));
                Assert.Contains("<template v-for=\"item in list\" :key=\"item.id\">", list);
                Assert.Contains(":props_id='item.id' :props_parent_id='parent_id' :props_parent_page_sn='parent_page_sn'", list);
                Assert.Contains(":parentReadOnlyCondition='readOnlyCondition'", list);
                Assert.Contains("@blur='saveOriginalListEdit()'", detail);
            }
            await RunProbe(output);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>已声明的非 Tab 位置沿用旧 v8 实际顺排行为，空打开方式默认为新页面。</summary>
    [Theory]
    [InlineData(null)] [InlineData("OneWithMany")] [InlineData("NewPage")]
    public async Task Legacy_non_tab_layout_stays_stacked(string? place)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-children"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(); catalog.ConfigPages[0].Extra["childPlace"] = JsonSerializer.SerializeToElement(place);
            new CSharpGenerator().Generate(catalog, output, "Example.Children");
            var detail = File.ReadAllText(Path.Combine(output, "frontend/pages/yzp/customer-detail-101.vue"));
            Assert.DoesNotContain("visibleSonIndices", detail); Assert.DoesNotContain("project.detailPageMixins", detail); Assert.Contains(":child_page_open_type='1'", detail);
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(detail, "<ChildList").Count);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>原子表的空排序号排在已配置的号码之后，页签和顺排使用同一顺序。</summary>
    [Theory]
    [InlineData("Tab", false)]
    [InlineData("Tab", true)]
    [InlineData("OneWithMany", false)]
    [InlineData("OneWithMany", true)]
    public void Missing_child_sort_order_follows_numbered_children(string place, bool omitSort)
    {
        var catalog = Catalog();
        catalog.ConfigPages[0].Extra["childPlace"] = JsonSerializer.SerializeToElement(place);
        // 故意先放空值，覆盖空号误当 0 和用最大整数作为空值哨兵的两种情况。
        var first = JsonNode.Parse(catalog.ConfigChildren[0].GetRawText())!.AsObject();
        if (omitSort) first.Remove("sortNo");
        else first["sortNo"] = null;
        catalog.ConfigChildren[0] = JsonSerializer.SerializeToElement(first);
        var last = JsonNode.Parse(catalog.ConfigChildren[1].GetRawText())!.AsObject();
        last["sortNo"] = int.MaxValue;
        catalog.ConfigChildren[1] = JsonSerializer.SerializeToElement(last);
        catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new
        {
            id = "c0", parentConfigPageId = "101", childConfigPageId = "204", sortNo = 0, yzProjectId = "100"
        }));
        var model = GenerationModel.Create(catalog, "Example.ChildOrder");
        var parent = model.Tables.Single(table => table.Source.Id == "1");
        var ordered = ChildrenCompilation.Compile(model);
        var page = OriginalUniappDetailRenderer.Render(model, parent, parent.Pages.Single(), ordered);
        var childZero = page.IndexOf("<ChildListc0 ", StringComparison.Ordinal);
        var childA = page.IndexOf("<ChildListcA ", StringComparison.Ordinal);
        var childZ = page.IndexOf("<ChildListcZ ", StringComparison.Ordinal);
        var childB = page.IndexOf("<ChildListcB ", StringComparison.Ordinal);
        Assert.True(childZero >= 0 && childZero < childA && childA < childZ && childZ < childB, "子表须按整数排序，未填写的排序号放在最后。");
        if (place == "Tab") Assert.Contains("""sonPageIds:["204","203","202","201"]""", page);
    }

    /// <summary>未知配置、父范围错表、跨项目、循环和重复定义都在落盘前拒绝。</summary>
    [Theory]
    [InlineData("openType")] [InlineData("openFloat")] [InlineData("sort")] [InlineData("unknownProperty")]
    [InlineData("parentPage")] [InlineData("childPage")] [InlineData("noScope")] [InlineData("wrongTable")]
    [InlineData("project")] [InlineData("admin")] [InlineData("cycle")] [InlineData("duplicate")]
    [InlineData("placement")] [InlineData("readonlyExpression")] [InlineData("listEdit")] [InlineData("unknownType")]
    [InlineData("stringCache")] [InlineData("stringVirtual")] [InlineData("badParentType")] [InlineData("unboundIntParent")]
    public async Task Invalid_child_definition_does_not_write_any_output(string scenario)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-children"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = Catalog(); var child = JsonNode.Parse(catalog.ConfigChildren[0].GetRawText())!;
            switch (scenario)
            {
                case "stringCache": catalog.ConfigColumns.Single(column=>column.Id=="203").LogicalType="string";catalog.ConfigColumns.Single(column=>column.Id=="203").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);break;
                case "stringVirtual": catalog.ConfigColumns.Single(column=>column.Id=="203").LogicalType="string";catalog.ConfigColumns.Single(column=>column.Id=="203").IsVirtualColumn=1;break;
                case "badParentType": catalog.ConfigColumns.Single(column=>column.Id=="203").LogicalType="bool";break;
                case "unboundIntParent": catalog.ConfigColumns.Single(column=>column.Id=="203").LogicalType="int32";break;
                case "openType": child["childPageOpenType"] = 3; break;
                case "openFloat": child["childPageOpenType"] = 1.5; break;
                case "sort": child["sortNo"] = "bad"; break;
                case "unknownProperty": child["unknownFlag"] = true; break;
                case "parentPage": child["parentConfigPageId"] = "missing"; break;
                case "childPage": child["childConfigPageId"] = "missing"; break;
                case "noScope": catalog.ConfigPages.Single(page => page.Id == "201").WhereSql = ""; break;
                case "wrongTable": catalog.ConfigColumns.Single(column => column.Id == "203").LinkConfigTableId = "2"; break;
                case "project": child["yzProjectId"] = "other"; break;
                case "admin": catalog.ConfigPages.Single(page => page.Id == "201").YzAdminTypeId = "other"; break;
                case "placement": catalog.ConfigPages[0].Extra["childPlace"] = JsonSerializer.SerializeToElement("Unknown"); break;
                case "readonlyExpression": catalog.ConfigPages[0].Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("locked || sideEffect()"); break;
                case "listEdit": catalog.ConfigPages.Single(page => page.Id == "201").Extra["isListEdit"] = JsonSerializer.SerializeToElement(2); break;
                case "unknownType": catalog.ConfigPages.Single(page => page.Id == "201").Extra["type"] = JsonSerializer.SerializeToElement(2); break;
                case "duplicate": catalog.ConfigChildren.Add(catalog.ConfigChildren[0]); break;
                case "cycle":
                    catalog.ConfigColumns.Add(new() { Id = "17", ConfigTableId = "1", ColumnName = "note_id", LogicalType = "id", LinkConfigTableId = "2" });
                    catalog.ConfigPages[0].WhereSql += " and note_id=@parent_id";
                    catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new { id = "cycle", parentConfigPageId = "201", childConfigPageId = "101", yzProjectId = "100" })); break;
            }
            catalog.ConfigChildren[0] = JsonSerializer.SerializeToElement(child);
            Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog, output, "Example.InvalidChildren")); Assert.False(Directory.Exists(output));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>真实父 VO 保留业务键，嵌入列表只消费已确认的回执，整数和文本均沿用原字符串协议。</summary>
    [Theory]
    [InlineData(0,"string")][InlineData(1,"string")][InlineData(0,"int64")][InlineData(1,"int64")]
    [InlineData(0,"int32")][InlineData(1,"int32")]
    [InlineData(0,"int32",null,true)][InlineData(1,"int32",null,true)]
    [InlineData(0,"int32",null,false,true)][InlineData(1,"int32",null,false,true)]
    [InlineData(0,"string", "\u00a0")][InlineData(1,"string", "\u2007")]
    public async Task Cross_table_children_use_the_business_key_from_the_confirmed_parent(
        int redundant, string logicalType, string? specialTextKey = null, bool leaf = false, bool int32Ancestor = false)
    {
        const string ns="Example.CrossChild";
        var catalog=BusinessKeyCatalog(redundant,logicalType,true,leaf,int32Ancestor);
        var child=Assert.Single(ChildrenCompilation.Compile(GenerationModel.Create(catalog,ns)));
        Assert.Equal(leaf ? "business_5" : "business_3",child.ParentBusinessKey?.Source.Id);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-business-key-children");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(output,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(output);
            if (logicalType == "int32")
            {
                var service = assembly.GetType(ns + ".Generated.Services.CrosschildSourceService", true)!;
                var method = redundant == 0 ? "LogicalParentId201" : "SharedR1ParentKey201";
                var parse = service.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.Equal((long)int.MaxValue, Assert.IsType<long>(parse.Invoke(null, ["2147483647"])));
                var error = Assert.Throws<TargetInvocationException>(() => parse.Invoke(null, ["2147483648"]));
                Assert.IsType<ArgumentException>(error.InnerException);
            }
            var parentType = leaf ? "CrosschildPlace" : "CrosschildCountry";
            var parentPageId = leaf ? "501" : "301";
            var entityType=assembly.GetType(ns+".Generated.Entities."+parentType,true)!;
            var entity=Activator.CreateInstance(entityType)!;
            object value = logicalType switch
            {
                "int32" => int.MaxValue - 1,
                "int64" => 9007199254740997L,
                _ => specialTextKey ?? " 001+甲&北%# "
            };
            entityType.GetProperty("Id")!.SetValue(entity,101L);
            entityType.GetProperty("BusinessKey")!.SetValue(entity,value);
            var voType=assembly.GetType(ns+".Generated.VOs."+parentType+"Page"+parentPageId+"Vo",true)!;
            var vo=voType.GetMethod("FromEntity")!.Invoke(null,[entity]);
            var payload=JsonSerializer.SerializeToElement(vo,Metarill.Runtime.JsonDefaults.Options);
            var wireKey = payload.GetProperty("businessKey");
            if (logicalType == "int32") Assert.Equal(int.MaxValue - 1, wireKey.GetInt32());
            else Assert.Equal(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), wireKey.GetString());
            var probe=NonRedundantApplicationFixture.Start("node",output);
            probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"GeneratedBusinessKeyChildrenProbe.mjs"));
            probe.ArgumentList.Add(generated);
            probe.ArgumentList.Add(payload.GetRawText());
            probe.ArgumentList.Add(logicalType);
            if (specialTextKey is not null) probe.ArgumentList.Add("specialTextKey");
            if (leaf) probe.ArgumentList.Add("intLeaf");
            await NonRedundantApplicationFixture.RunAsync(probe);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output,boundary); }
    }

    /// <summary>缺少父详情读取权限的字段不能被子页定义自动放进父 VO。</summary>
    [Theory]
    [InlineData(0, "string", false)][InlineData(1, "string", false)]
    [InlineData(0, "int32", true)][InlineData(1, "int32", true)]
    public void Cross_table_child_cannot_expand_the_parent_read_projection(int redundant, string logicalType, bool leaf)
    {
        var catalog=BusinessKeyCatalog(redundant,logicalType,false,leaf);
        var model=GenerationModel.Create(catalog,"Example.CrossChild");
        var error=Assert.Throws<InvalidOperationException>(()=>ChildrenCompilation.Compile(model));
        Assert.Contains("业务父键必须由父详情页明确开放读取",error.Message);
    }

    /// <summary>用原主子配置引用跨表根层。根的实际主键和候选业务键互不相等。</summary>
    private static MetadataCatalog BusinessKeyCatalog(int redundant,string logicalType,bool publishKey,bool leaf=false,bool int32Ancestor=false)
    {
        var catalog=CrossTableExcelImportColumnsTests.Catalog("crosschild","string");
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if (leaf) control.LogicalType = "int32";
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,control,primaryLevel:1);
        foreach(var column in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key"||column.Id=="45"))
        {
            column.LogicalType=logicalType;
            if(logicalType=="string")column.ColumnLength="50";
        }
        // 除已声明物理 INT 祖先的组合外，保留原 BIGINT 槽与 INT 业务键混用。
        var slotType = logicalType == "int32" && !int32Ancestor ? "int64" : logicalType;
        if (!leaf)
            catalog.ConfigColumns.Add(new(){Id="282",ConfigTableId="2",ColumnName="country_id",LogicalType=slotType,
                LinkConfigTableId="3",ColumnLength=slotType=="string"?"50":""});
        var child=catalog.ConfigPages.Single(page=>page.Id=="201");
        child.WhereSql+=leaf ? " AND place_id=@parent_id" : " AND country_id=@parent_id";
        child.Extra.Remove("type");
        child.IsNew=child.IsSave=1;
        var parent=catalog.ConfigPages.Single(page=>page.Id==(leaf ? "501" : "301"));
        parent.IsSave=1;
        parent.Extra["childPlace"]=JsonSerializer.SerializeToElement("Tab");
        if(publishKey)catalog.ConfigPageColumns.Add(new(){Id=parent.Id+"90",ConfigPageId=parent.Id,ConfigColumnId=leaf ? "business_5" : "business_3",IsShow=1,IsEdit=1});
        RedundantMultiNameCacheTests.Published(catalog);
        catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new{
            id="9012",parentConfigPageId=parent.Id,childConfigPageId="201",childPageOpenType=2,yzProjectId=catalog.YzProjectId}));
        return catalog;
    }

    /// <summary>共享级联隐式地区槽按真实路径绑定，不能配置为其它父表。</summary>
    [Theory]
    [InlineData("401",true)]
    [InlineData("301",false)]
    public void Shared_cross_parent_uses_the_proven_target(string parentPage,bool supported)
    {
        var catalog=CrossTableExcelSharedGenerationTests.Catalog("shared-r0");
        Assert.DoesNotContain(catalog.ConfigColumns,column=>column.ConfigTableId=="2"&&column.ColumnName=="area_id");
        catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql+=" AND area_id=@parent_id";
        catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new{
            id="9011",parentConfigPageId=parentPage,childConfigPageId="201",childPageOpenType=2,yzProjectId=catalog.YzProjectId}));
        var model=GenerationModel.Create(catalog,"Example.SharedLogicalChild");
        if(!supported)
        {
            Assert.Throws<InvalidOperationException>(()=>ChildrenCompilation.Compile(model));
            return;
        }
        var child=Assert.Single(ChildrenCompilation.Compile(model));
        Assert.Equal("4",child.Parent.Source.ConfigTableId);
        var output=Assert.Single(UniappRenderer.Render(model),file=>file.Path=="frontend/pages/yzp/shared_excel_area-detail-401.vue");
        Assert.Contains(":parent_id='id'",output.Content);
        Assert.Contains(":parent_page_sn='page_sn'",output.Content);
    }

    /// <summary>共享级联也以真实 INT 叶键挂接父详情，保留原组件和父参数。</summary>
    [Theory]
    [InlineData("shared-r0", false)]
    [InlineData("shared-r1", false)]
    [InlineData("short-r0", true)]
    [InlineData("short-r1", true)]
    [InlineData("shared-r0", false, true)]
    [InlineData("shared-r1", false, true)]
    public void Shared_cross_int32_child_uses_the_published_business_key(string profile, bool shorter, bool int32Ancestor = false)
    {
        var catalog = CrossTableExcelSharedGenerationTests.Catalog(profile);
        var middle = shorter || int32Ancestor;
        var parentPageId = middle ? "401" : "501";
        var keyColumnId = middle ? "business_4" : "business_5";
        var parentTable = middle ? "area" : "place";
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        if (int32Ancestor)
            catalog.ConfigColumns.Add(new() { Id = "narrow_area", ConfigTableId = "2", ColumnName = "area_id", LogicalType = "int32" });
        else
            control.LogicalType = "int32";
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog, control, onlyLevel: middle ? 1 : 2);
        if (middle)
        {
            // 短分支的末级同时也是另一分支的上级，两条路径必须声明同一个业务键。
            var peer = catalog.ConfigColumns.Single(column => column.Id == "80");
            CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog, peer, onlyLevel: 1);
        }
        catalog.ConfigColumns.Single(column => column.Id == keyColumnId).LogicalType = "int32";
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "leafKey", ConfigPageId = parentPageId, ConfigColumnId = keyColumnId, IsShow = 1
        });
        catalog.ConfigPages.Single(page => page.Id == "201").WhereSql += $" AND {parentTable}_id=@parent_id";
        catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new
        {
            id = "intLeafChild", parentConfigPageId = parentPageId, childConfigPageId = "201",
            childPageOpenType = 2, yzProjectId = catalog.YzProjectId
        }));

        var model = GenerationModel.Create(catalog, "Example.SharedIntChild");
        var child = Assert.Single(ChildrenCompilation.Compile(model));
        Assert.Equal(keyColumnId, child.ParentBusinessKey?.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var view = Assert.Single(UniappRenderer.Render(model), file =>
            file.Path == $"frontend/pages/yzp/shared_excel_{parentTable}-detail-{parentPageId}.vue");
        Assert.Contains("originalChildParentKeys['businessKey']", view.Content);
        Assert.Contains(":parent_page_sn='page_sn'", view.Content);
    }

    /// <summary>覆盖原八条平台子定义，真实平台元数据必须能够完整渲染。</summary>
    [Fact]
    public async Task Platform_child_metadata_renders_all_existing_children()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-children"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.Combine(SourceRoot(), "metadata/platform.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            new CSharpGenerator().Generate(catalog, output, "Example.Platform");
            foreach (var child in catalog.ConfigChildren)
            {
                var id = child.GetProperty("parentConfigPageId").GetString()!; var page = catalog.ConfigPages.Single(page => page.Id == id); var table = catalog.ConfigTables.Single(table => table.Id == page.ConfigTableId);
                var detail = File.ReadAllText(Path.Combine(output, $"frontend/pages/yzp/{table.TableName}-detail-{id}.vue"));
                Assert.Contains("ref='ChildList" + child.GetProperty("id").GetString() + "'", detail);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>整型排序包含旧字符串数据；三个子页面复用同一已声明父外键。</summary>
    internal static MetadataCatalog Catalog()
    {
        var catalog = GeneratorTests.Catalog(); catalog.ConfigPages[0].IsCopy = 1;
        catalog.ConfigPages[0].Extra["childPlace"] = JsonSerializer.SerializeToElement("Tab"); catalog.ConfigPages[0].Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("locked");
        catalog.ConfigColumns.Add(new() { Id = "16", ConfigTableId = "1", ColumnName = "locked", LogicalType = "bool" });
        catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = "101", ConfigColumnId = "16" });
        catalog.ConfigTables.Add(new() { Id = "2", TableName = "customer_note", Name = "客户备注" });
        foreach (var column in new[] {
            new ColumnMetadata { Id = "201", ColumnName = "id", LogicalType = "id" }, new() { Id = "202", ColumnName = "name", LogicalType = "string" },
            new() { Id = "203", ColumnName = "customer_id", LogicalType = "id", LinkConfigTableId = "1" }, new() { Id = "204", ColumnName = "yz_project_id", LogicalType = "id" },
            new() { Id = "205", ColumnName = "remark", LogicalType = "string", ControlKind = "RTF" } }) { column.ConfigTableId = "2"; catalog.ConfigColumns.Add(column); }
        foreach (var id in new[] { "201", "202", "203", "204" })
        {
            catalog.ConfigPages.Add(new() { Id = id, ConfigTableId = "2", Name = "子页" + id, WhereSql = "customer_id=@parent_id and yz_project_id=@current_yz_project_id", IsCopy = 1, IsImport = 1 });
            foreach (var column in new[] { "202", "205" }) catalog.ConfigPageColumns.Add(new() { Id = id + column, ConfigPageId = id, ConfigColumnId = column, Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1), ["isSort"] = JsonSerializer.SerializeToElement(1) } });
        }
        // 仅新增页面不能因禁用修改而失去新增入口，导入仍须独立的 is_all 权限。
        var createOnly = catalog.ConfigPages.Single(page => page.Id == "204"); createOnly.IsSave = 0; createOnly.IsDelete = 0; createOnly.IsCopy = 0; createOnly.Extra["isUpdate"] = JsonSerializer.SerializeToElement(0);
        catalog.ConfigChildren = [
            JsonSerializer.SerializeToElement(new { id = "cB", parentConfigPageId = "101", childConfigPageId = "201", sortNo = "10", childPageOpenType = 2, yzProjectId = "100" }),
            JsonSerializer.SerializeToElement(new { id = "cZ", parentConfigPageId = "101", childConfigPageId = "202", sortNo = 2, childPageOpenType = 1, yzProjectId = "100" }),
            JsonSerializer.SerializeToElement(new { id = "cA", parentConfigPageId = "101", childConfigPageId = "203", sortNo = "2", childPageOpenType = (int?)null, yzProjectId = "100" })
        ];
        return catalog;
    }

    /// <summary>定位仓库内模板和平台元数据，不依赖测试进程工作目录。</summary>
    private static string SourceRoot([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../.."));
    /// <summary>执行实际生成的 Vue 方法；HTTP 和设备环境为可观察测试边界。</summary>
    private static async Task RunProbe(string output, [CallerFilePath] string file = "")
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("NODE_HOST_PATH") ?? "node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(file)!, "GeneratedChildrenBehaviorProbe.mjs")); start.ArgumentList.Add(output);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); } catch { process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }
}
