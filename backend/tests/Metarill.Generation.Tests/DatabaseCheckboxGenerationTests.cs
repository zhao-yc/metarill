using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>真实生成并编译通用复选，原下拉使用ID成员筛选，名称从物理缓存或固定联接读取。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class DatabaseCheckboxGenerationTests
{
    /// <summary>表级按 ID 显示时，页级名称只由本页发布，并按真实名称生成写入和维护。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, true)]
    public async Task Checkbox_named_page_can_override_the_table_primary_key_display(bool nonRedundant, bool automatic, bool derived = false, bool legacyId = false)
    {
        var catalog = derived ? DerivedCheckboxNamesTests.Catalog("relation", automatic) : Published(Catalog(nonRedundant, automatic));
        if (derived)
        {
            catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = nonRedundant ? 0 : 1;
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "28")
                .Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        }
        var relation = catalog.ConfigColumns.Single(column => column.Id == "25");
        var whereSql = DatabaseCheckboxDefinition.Parse(relation.ControlDetail).WhereSql;
        relation.ControlDetail = JsonSerializer.Serialize(new
        {
            pageId = "301", nameField = legacyId ? " \tID\r " : "id", whereSql, orderBy = "id asc"
        });
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        page.IsImport = page.IsExport = 1;
        var sibling = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(page))!;
        sibling.Id = "203";
        sibling.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        sibling.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Add(sibling);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == page.Id).ToArray())
        {
            var copy = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id = "id_" + field.Id;
            copy.ConfigPageId = sibling.Id;
            catalog.ConfigPageColumns.Add(copy);
            if (field.ConfigColumnId == relation.Id) field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new { nameField = "name" });
        }
        if (!nonRedundant)
        {
            var cache = catalog.ConfigColumns.Single(column => column.Id == "27");
            cache.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            cache.Extra["columnFullName"] = JsonSerializer.SerializeToElement("target.name");
        }

        const string ns = "Example.CheckboxPageNamesOnly";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(table => table.Source.Id == "2");
        var source = table.Columns.Single(column => column.Source.Id == relation.Id);
        var names = DatabaseCheckboxCompilation.Resolve(model, table, table.Pages.Single(item => item.Source.Id == "201"), source);
        Assert.True(names.Definition?.Names?.JsonName == "targetNames", names.Reason);
        var id = DatabaseCheckboxCompilation.Resolve(model, table, table.Pages.Single(item => item.Source.Id == "203"), source);
        Assert.True(id.Definition?.Name.IsId == true, id.Reason);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-checkbox-page-names-only");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var detail = Path.Combine(output, "frontend/pages/yzp");
            Assert.Contains("readonlyDisplayText(entity.targetNames)", File.ReadAllText(Path.Combine(detail, "relation_source-detail-201.vue")));
            Assert.Contains("readonlyDisplayText(entity.targetIds)", File.ReadAllText(Path.Combine(detail, "relation_source-detail-203.vue")));
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            Assert.NotNull(assembly.GetTypes().Single(type => type.Name == "RelationSourcePage201Vo").GetProperty("TargetNames"));
            Assert.Null(assembly.GetTypes().Single(type => type.Name == "RelationSourcePage203Vo").GetProperty("TargetNames"));
            var service = assembly.GetTypes().Single(type => type.Name == "RelationSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
            Assert.NotNull(service.GetMethod("Import203Async"));
            Assert.NotNull(service.GetMethod("Export203Async"));
            if (!nonRedundant)
            {
                Assert.Equal("target_names", Assert.Single(DatabaseCheckboxCompilation.Caches(model, table)).Cache.Source.ColumnName);
                AssertTargetNameMaintenance(assembly);
                var generatedService = File.ReadAllText(Path.Combine(output, "Services/RelationSourceService.g.cs"));
                var start = generatedService.IndexOf("private async Task ValidateCheckbox203_25Async", StringComparison.Ordinal);
                Assert.True(start >= 0);
                var write = generatedService[start..generatedService.IndexOf("\n    }", start, StringComparison.Ordinal)];
                Assert.Contains(derived ? "names[id].CacheName" : "names[id].Name", write);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(root, boundary); }

        if (nonRedundant && !automatic && !derived)
        {
            // 页级名称仍要求目标字典实际开放该列，不能借主键默认值读取隐藏名称。
            var targetField = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "301" && field.ConfigColumnId == "32");
            targetField.IsShow = targetField.IsEdit = 0;
            targetField.Extra.Remove("isInGrid");
            targetField.Extra.Remove("isInEdit");
            var restricted = GenerationModel.Create(catalog, ns);
            var restrictedTable = restricted.Tables.Single(item => item.Source.Id == "2");
            var unavailable = DatabaseCheckboxCompilation.Resolve(restricted, restrictedTable,
                restrictedTable.Pages.Single(item => item.Source.Id == "201"), restrictedTable.Columns.Single(column => column.Source.Id == relation.Id));
            Assert.Null(unavailable.Definition);
        }
    }

    /// <summary>同一数据库复选按页面显示名称或主键，写入继续维护表级名称副本。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, true, true, true)]
    [InlineData(true, true, false, false, true)]
    public async Task Checkbox_id_only_page_keeps_the_table_name_projection(bool nonRedundant, bool automatic, bool derived = false, bool onlyIdPage = false, bool legacyId = false)
    {
        var catalog = derived ? DerivedCheckboxNamesTests.Catalog("relation", automatic) : Published(Catalog(nonRedundant, automatic));
        if (derived)
        {
            catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 1;
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "28")
                .Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        }
        var namedPage = catalog.ConfigPages.Single(page => page.Id == "201");
        namedPage.IsImport = namedPage.IsExport = 1;
        namedPage.Extra["importMethod"] = JsonSerializer.SerializeToElement("OnlyNew");
        namedPage.Extra["exportMethod"] = JsonSerializer.SerializeToElement("list");
        var idPage = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(namedPage))!;
        idPage.Id = "203";
        idPage.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        idPage.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Add(idPage);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == namedPage.Id).ToArray())
        {
            var copy = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id = "id_" + field.Id;
            copy.ConfigPageId = idPage.Id;
            if (copy.ConfigColumnId == "25") copy.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new { nameField = legacyId ? " \tID\r " : "id" });
            catalog.ConfigPageColumns.Add(copy);
        }
        if (!nonRedundant && !automatic)
        {
            var cache = catalog.ConfigColumns.Single(column => column.Id == "27");
            cache.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            cache.Extra["columnFullName"] = JsonSerializer.SerializeToElement("target.name");
        }
        if (onlyIdPage)
        {
            // 发布区只有主键页面，表级名称仍通过原保存和维护入口持久化。
            catalog.ConfigPages.RemoveAll(page => page.Id == "201");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "201");
            foreach (var menu in catalog.ConfigMenus.Where(menu => menu.ConfigPageId == "201")) menu.ConfigPageId = idPage.Id;
            if (derived)
            {
                catalog.ConfigPages.RemoveAll(page => page.Id == "202");
                catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "202");
            }
        }

        const string ns = "Example.CheckboxIdSibling";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(table => table.Source.Id == "2");
        var source = table.Columns.Single(column => column.Source.Id == "25");
        var primaryPage = table.Pages.Single(page => page.Source.Id == "203");
        var name = DatabaseCheckboxCompilation.Resolve(model, table,
            onlyIdPage ? primaryPage : table.Pages.Single(page => page.Source.Id == "201"), source, rootDefinition: onlyIdPage);
        var id = DatabaseCheckboxCompilation.Resolve(model, table, primaryPage, source);
        Assert.True(name.Definition?.Names?.JsonName == "targetNames", name.Reason);
        Assert.True(id.Definition?.Name.IsId == true, id.Reason);
        Assert.Null(id.Definition!.Names);
        Assert.Equal(name.Definition!.SourceParent?.Source.Id, id.Definition.SourceParent?.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if (!nonRedundant)
        {
            Assert.Equal("target_names", Assert.Single(DatabaseCheckboxCompilation.Caches(model, table)).Cache.Source.ColumnName);
            var propagation = RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model));
            Assert.Equal("name", Assert.Single(propagation, binding => binding.Foreign.Source.Id == source.Source.Id).Value.Source.ColumnName);
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-checkbox-id-sibling");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var detail = Path.Combine(output, "frontend/pages/yzp");
            if (!onlyIdPage)
                Assert.Contains("readonlyDisplayText(entity.targetNames)", File.ReadAllText(Path.Combine(detail, "relation_source-detail-201.vue")));
            Assert.Contains("readonlyDisplayText(entity.targetIds)", File.ReadAllText(Path.Combine(detail, "relation_source-detail-203.vue")));
            if (!nonRedundant)
            {
                var code = File.ReadAllText(Path.Combine(output, "Services/RelationSourceService.g.cs"));
                var start = code.IndexOf("private async Task ValidateCheckbox203_25Async", StringComparison.Ordinal);
                Assert.True(start >= 0);
                var end = code.IndexOf("\n    }", start, StringComparison.Ordinal);
                var write = code[start..end];
                Assert.Contains(derived ? "names[id].CacheName" : "names[id].Name", write);
                Assert.Contains("entity.TargetNames=", write);
            }
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            if (!onlyIdPage)
                Assert.NotNull(assembly.GetTypes().Single(type => type.Name == "RelationSourcePage201Vo").GetProperty("TargetNames"));
            Assert.Null(assembly.GetTypes().Single(type => type.Name == "RelationSourcePage203Vo").GetProperty("TargetNames"));
            var service = assembly.GetTypes().Single(type => type.Name == "RelationSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            if (derived)
                Assert.Contains("name", Assert.IsAssignableFrom<NonRedundantReadPlan>(service.GetField("DerivedCheckboxPlan203_25",
                    BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)).OutputTypes.Keys);
            if (onlyIdPage)
                AssertTargetNameMaintenance(assembly);
            foreach (var pageId in table.Pages.Where(page => page.Source.Id != "202").Select(page => page.Source.Id))
            {
                Assert.NotNull(service.GetMethod("Import" + pageId + "Async"));
                Assert.NotNull(service.GetMethod("Export" + pageId + "Async"));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(root, boundary); }

        if (!nonRedundant && !automatic && !onlyIdPage)
        {
            // 改显示字段不能让主键页采用与名称副本不同的字典范围。
            var settings = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "203" && field.ConfigColumnId == "25");
            settings.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new { nameField = "id", whereSql = "parent_id=@parentId AND name='其他范围'" });
            var changed = GenerationModel.Create(catalog, ns);
            var changedTable = changed.Tables.Single(item => item.Source.Id == "2");
            var unsafeOverride = DatabaseCheckboxCompilation.Resolve(changed, changedTable,
                changedTable.Pages.Single(page => page.Source.Id == "203"), changedTable.Columns.Single(column => column.Source.Id == "25"));
            Assert.Null(unsafeOverride.Definition);
            Assert.Contains("表级名称副本的固定候选范围", unsafeOverride.Reason);
        }
    }

    /// <summary>装载生成应用的实际维护目录，核对复选名称参与现有回填计划。</summary>
    internal static void AssertTargetNameMaintenance(Assembly assembly)
    {
        var maintenance = assembly.GetTypes().Single(type => type.Name == "GeneratedRelationMaintenance")
            .GetProperty("Catalog")!.GetValue(null)!;
        var plans = (System.Collections.IDictionary)maintenance.GetType()
            .GetProperty("Plans", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(maintenance)!;
        var plan = plans["2"]!;
        Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
        Assert.NotNull(plan.GetType().GetProperty("Read")!.GetValue(plan));
        var fields = (System.Collections.IEnumerable)plan.GetType().GetProperty("Fields")!.GetValue(plan)!;
        Assert.Contains(fields.Cast<object>(), field => Equals("target_names", field.GetType().GetProperty("Name")!.GetValue(field)));
    }

    /// <summary>冗余及显式／自动非冗余名称均生成同一原候选路由，不写手工业务或新弹层。</summary>
    [Theory][InlineData(false,false)][InlineData(true,false)][InlineData(true,true)]
    [InlineData(false,false,true)][InlineData(true,true,true)]
    public async Task Generates_checkbox_contracts_and_protects_handwritten_partial(bool nonRedundant,bool automatic,bool legacyNameCase=false)
    {
        var catalog=Catalog(nonRedundant,automatic);
        if(legacyNameCase)
        {
            catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name").ColumnName="Name";
            catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail="旧第一段;旧第二段;parent_id=@parentId;NAME desc";
            catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["controlDetail"]=
                JsonSerializer.SerializeToElement("""{"nameField":"nAME"}""");
        }
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");page.IsImport=1;page.IsExport=1;var boundary=Path.Combine(Path.GetTempPath(),"metarill-checkbox-generation");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");new CSharpGenerator().Generate(catalog,output,"Example.Checkbox");
            if (legacyNameCase)
            {
                var model = GenerationModel.Create(catalog, "Example.Checkbox");
                var owner = model.Tables.Single(table => table.Source.Id == "2");
                var binding = Assert.Single(DatabaseCheckboxCompilation.ForPage(model, owner, owner.Pages.Single()));
                Assert.Equal("Name", binding.Name.Source.ColumnName);
                Assert.Equal("Name", binding.Order[0].Column.Source.ColumnName);
                Assert.Equal("targetNames", binding.Names!.JsonName);
                Assert.False(binding.UsesNameOverride);
                if (!nonRedundant)
                {
                    var propagated = RelationPropagationCompilation.Bindings(model);
                    Assert.Contains(propagated, item => item.Foreign.Source.Id == "25" && item.Value.Source.ColumnName == "Name" &&
                        item.Cache.Source.ColumnName == "target_names");
                    _ = Metarill.Data.Relations.RelationMutationPlan.Compile(catalog, RelationPropagationCompilation.Definitions(propagated));
                }
            }
            var source=File.ReadAllText(Path.Combine(output,"Services/RelationSourceService.g.cs"));
            Assert.Contains("CheckboxScope201_25Async",source);Assert.Contains("DatabaseCheckboxValue.Parse",source);Assert.Contains("query.ForUpdate()",source);Assert.DoesNotContain("RequirePagePermission(\"301\", \"list\")",source);
            var controller=File.ReadAllText(Path.Combine(output,"Controllers/RelationSourcePage201Controller.g.cs"));Assert.Contains("findNameIdTarget25",controller);Assert.Contains("RelationOptionAuthorization.Require",controller);
            var start=new System.Diagnostics.ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};start.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.Root(),"backend/tests/Metarill.Generation.Tests/DatabaseCheckboxVueProbe.mjs"));start.ArgumentList.Add(output);
            using(var process=System.Diagnostics.Process.Start(start)!){var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await process.WaitForExitAsync(timeout.Token);}catch(Exception error){await SharedSourceBuildGate.StopOwnProcessAsync(process,stdout,stderr,error);throw;}Assert.True(process.ExitCode==0,await stdout+await stderr);}
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var request=assembly.GetTypes().Single(type=>type.Name=="RelationSourcePage201CreateRequest");Assert.Null(request.GetProperty("TargetNames"));
            var vo=assembly.GetTypes().Single(type=>type.Name=="RelationSourcePage201Vo");Assert.Equal(typeof(JsonElement?),vo.GetProperty("TargetIds")!.PropertyType);Assert.Equal(typeof(JsonElement?),vo.GetProperty("TargetNames")!.PropertyType);
            if(nonRedundant)
            {
                var service=assembly.GetTypes().Single(type=>type.Name=="RelationSourceService");var filters=(IReadOnlyList<FixedReadFilter>)service.GetMethod("ReadFilters201",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[new PageRequest{ParentId="71",Filters=new(){{"targetIds",JsonSerializer.SerializeToElement("9007199254740993")}}},new RuntimeActor(1,"复选合同",false,"54","5")])!;
                Assert.Equal(FixedReadComparison.JsonArrayHasId,Assert.Single(filters,item=>item.Field=="target_ids").Comparison);
                Assert.DoesNotContain("target_names",MetadataStoragePolicy.ForTable(catalog,catalog.ConfigTables.Single(table=>table.Id=="2")).PhysicalColumns.Select(column=>column.ColumnName));
            }
            else Assert.Contains("JsonArrayNameQuery.ApplyJsonArrayHasId",source);
            var hand=Path.Combine(output,"Services/RelationSourceService.cs");File.AppendAllText(hand,"\n// 手写复选规则保留\n");var original=File.ReadAllBytes(hand);new CSharpGenerator().Generate(catalog,output,"Example.Checkbox");Assert.Equal(original,File.ReadAllBytes(hand));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>页级简称沿用原复选选项及名称数组，条件及 Excel 按同一份配置编译。</summary>
    [Theory]
    [InlineData(false,1,true)]
    [InlineData(true,0,false)]
    [InlineData(false,1,true,"text-source")]
    [InlineData(true,0,false,"text-target")]
    [InlineData(false,1,true,"text-both")]
    [InlineData(true,0,false,"text-both")]
    [InlineData(false,0,true,"","form-list")]
    [InlineData(true,0,true,"text-both","form-checkbox")]
    [InlineData(false,1,true,"","form-checkbox")]
    [InlineData(true,1,true,"text-both","form-list")]
    [InlineData(false,0,true,"","form-list","ordinary-compound")]
    [InlineData(true,1,true,"text-both","form-checkbox","ordinary-compound")]
    [InlineData(false,0,true,"text-source","","ordinary-compound")]
    [InlineData(true,1,true,"","","ordinary-compound")]
    [InlineData(false,0,true,"","","","compound-owner")]
    [InlineData(true,1,true,"text-both","","","compound-owner")]
    [InlineData(false,0,true,"","","ordinary-compound","compound-owner")]
    [InlineData(true,1,true,"","","ordinary-compound","compound-owner-numeric")]
    [InlineData(false,1,true,"","","","",true)]
    public async Task Checkbox_page_label_override_reuses_candidate_range_and_name_array(bool automatic,int targetStorage,bool explicitPage,
        string textParents="",string parentMode="",string targetParentMode="",string sourceParentMode="",bool mixedCaseName=false)
    {
        var catalog=Published(Catalog(true,automatic));
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");target.IsRongyu=targetStorage;
        SetTextParents(catalog,textParents);
        catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId=target.Id,YzProjectId=catalog.YzProjectId,ColumnName="short_name",Name="简称",LogicalType="string",ColumnLength="100"});
        catalog.ConfigPageColumns.Add(new(){Id="3009",ConfigPageId="301",ConfigColumnId="39",YzProjectId=catalog.YzProjectId,IsShow=1});
        var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(!explicitPage)source.Extra.Remove("linkConfigPageId");
        var settings=catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId==source.Id);
        settings.Extra["controlDetail"]=JsonSerializer.SerializeToElement(mixedCaseName
            ? """{"nameField":"SHORT_Name"}""" : """{"nameField":"short_name"}""");
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsImport=1;page.IsExport=1;
        var formParent=parentMode.Length>0;
        if(formParent)
        {
            source.ControlDetail="""{"tableId":"3","pageId":"301","nameField":"name"}""";
            if(parentMode=="form-checkbox")source.Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
            page.WhereSql="yz_project_id=@current_yz_project_id";
            var dictionary=catalog.ConfigPages.Single(candidate=>candidate.Id=="301");
            dictionary.WhereSql+=" AND active_flag=1";
            catalog.ConfigColumns.Add(new(){Id="399",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                ColumnName="active_flag",LogicalType="int32"});
            catalog.ConfigPageColumns.Add(new(){Id="2026",ConfigPageId=page.Id,ConfigColumnId="26",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
        }
        var compoundParent=targetParentMode=="ordinary-compound"?AddCompoundCheckboxTarget(catalog):null;
        var compoundOwner=sourceParentMode.Length>0?AddCompoundCheckboxSource(catalog,sourceParentMode,page):null;
        if(automatic)
        {
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        }
        else catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="27").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        const string ns="Example.CheckboxPageLabel";
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(table=>table.Source.Id=="2");var pageModel=table.Pages.Single();
        var effective=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,pageModel));
        Assert.Equal("short_name",effective.Name.Source.ColumnName);
        Assert.NotNull(effective.Names);
        Assert.Equal("targetNames",effective.Names.JsonName);
        Assert.Contains(effective.Scopes,scope=>scope.Source=="parent"&&scope.Column.Source.ColumnName=="parent_id");
        if(formParent)Assert.Equal("26",effective.FormParentField?.Source.Id);
        if(compoundParent is not null)
            Assert.Contains(effective.Scopes,scope=>scope.Source=="parent"&&scope.Column.Source.Id==compoundParent.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-checkbox-page-label");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/relation_source-detail-201.vue"));
            Assert.Contains("readonlyDisplayText(entity.targetNames)",detail);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationSourceService.g.cs"));
            Assert.Contains("CheckboxScope201_25Async",service);
            Assert.Contains("ShortName",service);
            if(!automatic)Assert.Contains("FixedReadComparison.JsonArrayAnyContains",service);
            if(textParents is "text-target" or "text-both")
                Assert.Contains("""query=global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,"parent_id",parentId!);""",service);
            if(!formParent&&textParents is ("text-source" or "text-both"))
            {
                Assert.Contains("""query=NonRedundantReads.ApplyTextParent(query,session,"parent_id",parentId!);""",service);
                Assert.Contains("""result.Add(FixedReadFilter.ForTextParent("parent_id",request.ParentId!));""",service);
                Assert.Contains("if(entity.ParentId!=long.Parse(parentId!, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))",service);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType=assembly.GetTypes().Single(type=>type.Name=="RelationSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            if(compoundOwner is not null)
            {
                AssertCompoundSourceParentScope(service,compoundOwner);
                const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
                var plan=Assert.IsType<NonRedundantReadPlan>(serviceType.GetField("ReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var predicates=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(read.GetType()
                    .GetProperty("ArrayNamePredicates",hidden)!.GetValue(read));
                Assert.Contains("BINARY CAST(b.`backup_parent_id` AS CHAR)",Assert.Single(predicates).Value);
                AssertRejectsDifferentCheckboxParent(catalog,ns,compoundOwner,"3");
            }
            if(compoundParent is not null)
            {
                Assert.Contains("""ApplyTextParent(query,session,"review_parent_id",parentId!)""",service);
                AssertCompoundTargetNameScope(serviceType);
                AssertRejectsDifferentCheckboxParent(catalog,ns);
            }
            if(formParent)
            {
                var list=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/relation_source-list-201.vue"));
                Assert.Contains("this.$watch(()=>this.entity.parentId",detail);
                Assert.Contains("parentId:optionParent",detail);
                Assert.Contains("\"formParentField\":\"parentId\"",list);
                Assert.Contains("CheckboxTargetCondition201_25.ApplyConstants",service);
                Assert.Contains("var targetParentId=relationContext[\"parentId\"]",service);
                Assert.Contains("CheckboxScope201_25Async(targetParentId,actor",service);
                Assert.Contains(parentMode=="form-checkbox"?"FixedReadComparison.JsonArrayHasAnyId":"FixedReadComparison.JsonArrayHasId",service);
                var dependency=ImportDependencyCompilation.ForPage(model,table,pageModel);
                Assert.Equal("26",dependency.Parents[source.Id].Source.Id);
                var plan=Assert.IsType<NonRedundantReadPlan>(serviceType.GetField("ReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var sql=plan.GetType().GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(plan)!;
                var predicate=Assert.Single(Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(sql.GetType()
                    .GetProperty("ArrayNamePredicates",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(sql))).Value;
                Assert.Contains("BINARY CAST(b.`parent_id` AS CHAR)",predicate);
                Assert.Contains("multi_value.`active_flag`",predicate);
                var parentSettings=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId=="26");
                catalog.ConfigPageColumns.Remove(parentSettings);
                AssertParentUnresolved();
                catalog.ConfigPageColumns.Add(parentSettings);
                var alternateParent=new ColumnMetadata
                {
                    Id="29",ConfigTableId=table.Source.Id,YzProjectId=catalog.YzProjectId,
                    ColumnName="alternate_parent_id",LogicalType="int64",LinkConfigTableId="1"
                };
                var alternateSettings=new PageColumnMetadata
                {
                    Id="2029",ConfigPageId=page.Id,ConfigColumnId=alternateParent.Id,YzProjectId=catalog.YzProjectId,IsEdit=1
                };
                catalog.ConfigColumns.Add(alternateParent);
                catalog.ConfigPageColumns.Add(alternateSettings);
                AssertParentUnresolved();
                catalog.ConfigPageColumns.Remove(alternateSettings);
                catalog.ConfigColumns.Remove(alternateParent);

                void AssertParentUnresolved()
                {
                    var invalid=GenerationModel.Create(catalog,ns);
                    var sourceTable=invalid.Tables.Single(candidate=>candidate.Source.Id==table.Source.Id);
                    var relation=sourceTable.Columns.Single(column=>column.Source.Id==source.Id);
                    Assert.Null(DatabaseCheckboxCompilation.Resolve(invalid,sourceTable,sourceTable.Pages.Single(),relation).Definition);
                }
            }
            Assert.NotNull(serviceType.GetMethod("Import201Async"));
            Assert.NotNull(serviceType.GetMethod("Export201Async"));
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>原冗余复选在名称页和简称页各自显示及筛选，从任一入口保存都更新两个名称副本。</summary>
    [Theory]
    [InlineData(0, true, false, false, false)]
    [InlineData(1, false, false, false, false)]
    [InlineData(0, true, true, false, false)]
    [InlineData(1, false, true, false, false)]
    [InlineData(0, true, true, true, false)]
    [InlineData(1, false, false, true, false)]
    [InlineData(0, true, true, true, true)]
    [InlineData(1, false, false, true, true)]
    [InlineData(0, true, true, false, false, true, false)]
    [InlineData(1, true, false, false, false, true, false)]
    [InlineData(1, false, true, false, false, true, false)]
    [InlineData(0, true, true, false, false, true, true)]
    [InlineData(0, true, true, false, false, false, false, "current_yz_manager_id")]
    [InlineData(0, true, true, false, false, true, false, "current_store_id")]
    [InlineData(0, true, true, false, false, true, true, "current_yz_manager_id")]
    [InlineData(0, true, true, false, false, false, false, "current_yz_manager_id", "joined-alias")]
    [InlineData(0, true, true, false, false, true, false, "current_store_id", "joined-both")]
    [InlineData(0, true, true, false, false, true, true, "current_yz_manager_id", "joined-name")]
    [InlineData(0, true, true, false, false, false, false, "", "joined-both")]
    [InlineData(0, true, true, false, false, true, false, "", "joined-alias")]
    [InlineData(0, true, false, false, false, true, true, "", "joined-name")]
    [InlineData(0, true, false, false, false, false, false, "", "joined-alias")]
    [InlineData(0, true, true, true, false, false, false, "", "joined-alias", "parent-route")]
    [InlineData(0, true, true, true, true, false, false, "", "joined-both", "parent-form")]
    [InlineData(0, true, false, true, true, false, false, "", "joined-name", "parent-mixed")]
    [InlineData(0, true, true, false, false, false, false, "", "joined-both", "", "inner-literal")]
    [InlineData(0, true, true, true, true, false, false, "", "joined-alias", "parent-form", "inner-literal")]
    [InlineData(0,true,true,true,false,false,false,"","","","","text-source")]
    [InlineData(1,false,false,true,false,false,false,"","","","","text-target")]
    [InlineData(0,true,true,true,false,false,false,"","","","","text-both")]
    [InlineData(1,false,false,true,false,false,false,"","","","","text-both")]
    [InlineData(0,true,true,true,true,false,false,"","","","","text-target")]
    [InlineData(1,false,false,true,true,false,false,"","","","","text-both")]
    [InlineData(0,true,true,true,false,false,false,"","","","","","ordinary-compound")]
    [InlineData(1,true,true,true,false,false,false,"","","","","text-source","ordinary-compound")]
    [InlineData(0,true,true,true,true,false,false,"","","","","text-both","ordinary-compound")]
    [InlineData(1,true,true,true,true,false,false,"","","","","","ordinary-compound")]
    [InlineData(0,true,true,true,false,false,false,"","","","","","","compound-owner")]
    [InlineData(1,true,true,true,false,false,false,"","","","","text-both","","compound-owner")]
    [InlineData(0,true,true,true,false,false,false,"","","","","","ordinary-compound","compound-owner-numeric")]
    [InlineData(1,true,true,true,false,false,false,"","","","","","ordinary-compound","compound-owner")]

    public async Task Redundant_checkbox_page_label_uses_its_own_cache_and_updates_all(int targetStorage,bool includeNamePage,bool fixedTarget,
        bool fixedParent,bool independentParent,bool global=false,bool globalRowProject=false,string accountVariable="",string joinedNames="",
        string parentMode="",string dictionaryMode="",string textParents="",string targetParentMode="",string sourceParentMode="",string controlScope="")
    {
        var catalog=Published(Catalog(false));
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        target.IsRongyu=targetStorage;
        SetTextParents(catalog,textParents);
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        targetPage.WhereSql=global?"":"yz_project_id=@current_yz_project_id";
        if(global)
        {
            target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(!globalRowProject)
            {
                catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId==target.Id&&column.ColumnName=="yz_project_id");
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="33");
            }
        }
        if(fixedParent)targetPage.WhereSql+=" AND parent_id=@parentId";
        var compoundParent=targetParentMode=="ordinary-compound"?AddCompoundCheckboxTarget(catalog):null;
        if(fixedTarget)
        {
            catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                ColumnName="active_flag",LogicalType="int32"});
            targetPage.WhereSql+=global?"active_flag=1":" AND active_flag=1";
        }
        var joinedFields=joinedNames switch
        {
            "joined-alias"=>new[]{"alias"},
            "joined-name"=>["name"],
            "joined-both"=>["name","alias"],
            _=>[]
        };
        foreach(var field in joinedFields)
        {
            // 名称和简称可分别来自不同发布字典，内层可见性和外层账号条件要同时应用。
            var tableId=field=="name"?"9100":"9200";
            var pageId=tableId+"01";
            var dictionary=new TableMetadata {Id=tableId,TableName="account_checkbox_"+field+"_dictionary",
                IsRongyu=dictionaryMode=="inner-literal"?1:0,YzProjectId=catalog.YzProjectId};
            if(global)dictionary.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigTables.Add(dictionary);
            catalog.ConfigColumns.AddRange([
                new(){Id=tableId+"1",ConfigTableId=tableId,ColumnName="id",LogicalType="int64",IsDbNotNull=1,YzProjectId=catalog.YzProjectId},
                new(){Id=tableId+"2",ConfigTableId=tableId,ColumnName="name",LogicalType="string",YzProjectId=catalog.YzProjectId},
                new(){Id=tableId+"4",ConfigTableId=tableId,ColumnName="available_flag",LogicalType="int32",YzProjectId=catalog.YzProjectId},
                new(){Id=tableId+"8",ConfigTableId="3",ColumnName=field+"_ref_id",LogicalType="int64",YzProjectId=catalog.YzProjectId,
                    LinkConfigTableId=tableId,ControlKind="List",ControlDetail=JsonSerializer.Serialize(new{tableId,pageId,nameField="name"})}
            ]);
            if(!global)catalog.ConfigColumns.Add(new(){Id=tableId+"3",ConfigTableId=tableId,ColumnName="yz_project_id",
                LogicalType="int64",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPages.Add(new(){Id=pageId,ConfigTableId=tableId,
                WhereSql=(global?"":"yz_project_id=@current_yz_project_id AND ")+"available_flag=1",
                YzProjectId=catalog.YzProjectId,YzAdminTypeId=targetPage.YzAdminTypeId,
                Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}});
            catalog.ConfigPageColumns.Add(new(){Id=pageId+"2",ConfigPageId=pageId,ConfigColumnId=tableId+"2",YzProjectId=catalog.YzProjectId});
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.ColumnName==field);
            label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"]=JsonSerializer.SerializeToElement(field+"_ref.name");
        }
        var accountScoped=accountVariable.Length>0;
        var sourceOwner=accountVariable=="current_store_id"?"store_id":"record_owner_id";
        var targetOwner=accountVariable=="current_store_id"?"store_id":"dictionary_owner_id";
        if(accountScoped)
        {
            catalog.ConfigColumns.Add(new(){Id="41",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName=sourceOwner,LogicalType="string",ColumnLength="24"});
            catalog.ConfigColumns.Add(new(){Id="42",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                ColumnName=targetOwner,LogicalType="int64"});
            targetPage.WhereSql+=" AND "+targetOwner+"=@"+accountVariable;
        }
        var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        source.ControlDetail=accountScoped||joinedFields.Length>0?"""{"tableId":"3","pageId":"301","nameField":"name"}""":
            """{"tableId":"3","nameField":"name"}""";
        var cache=new ColumnMetadata
        {
            Id="29",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="target_alias",
            Name="目标简称",LogicalType="string",ColumnLength="max",
            Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("target.alias")}
        };
        catalog.ConfigColumns.Add(cache);
        var current=catalog.ConfigPages.Single(page=>page.Id=="201");
        current.IsImport=current.IsExport=1;
        var formScoped=controlScope=="ordinary-form";
        if(formScoped)
        {
            if(!fixedParent)current.WhereSql="yz_project_id=@current_yz_project_id";
            foreach(var tableId in new[]{"2","3"})
                catalog.ConfigColumns.Add(new(){Id=tableId+"996",ConfigTableId=tableId,YzProjectId=catalog.YzProjectId,
                    ColumnName="segment",LogicalType="int32"});
            catalog.ConfigPageColumns.Add(new(){Id="2012996",ConfigPageId="201",ConfigColumnId="2996",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
            source.ControlDetail="""{"tableId":"3","pageId":"301","nameField":"name","whereSql":"yz_project_id=@current_yz_project_id AND segment=@formParameters.relationSource.segment AND active_flag=1 AND segment>0"}""";
        }
        if(global)
        {
            current.WhereSql="yz_project_id=@current_yz_project_id";
            var alias=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.ColumnName=="alias");
            if(!catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==targetPage.Id&&field.ConfigColumnId==alias.Id))
                catalog.ConfigPageColumns.Add(new(){Id="3099",ConfigPageId=targetPage.Id,ConfigColumnId=alias.Id,
                    YzProjectId=catalog.YzProjectId,IsShow=1});
        }
        if(accountScoped)current.WhereSql="yz_project_id=@current_yz_project_id AND "+sourceOwner+"=@"+accountVariable;
        if(independentParent)
        {
            current.WhereSql="yz_project_id=@current_yz_project_id";
            catalog.ConfigPageColumns.Add(new(){Id="2026",ConfigPageId=current.Id,ConfigColumnId="26",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
            if(targetStorage==1)source.Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
        }
        var compoundOwner=sourceParentMode.Length>0?AddCompoundCheckboxSource(catalog,sourceParentMode,current):null;
        if(includeNamePage)
        {
            var original=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(current))!;
            original.Id="202";
            if(compoundOwner is not null)original.WhereSql="yz_project_id=@current_yz_project_id AND backup_parent_id=@parentId AND parent_id=@parentId";
            if(parentMode=="parent-mixed")original.WhereSql+=" AND parent_id=@parentId";
            original.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            original.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
            catalog.ConfigPages.Add(original);
            foreach(var setting in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId==current.Id).ToArray())
            {
                var field=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(setting))!;
                field.Id="202"+field.ConfigColumnId;
                field.ConfigPageId=original.Id;
                catalog.ConfigPageColumns.Add(field);
            }
        }
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==current.Id&&field.ConfigColumnId==source.Id)
            .Extra["controlDetail"]=JsonSerializer.SerializeToElement(formScoped
                ?"""{"nameField":"alias","whereSql":"segment>0 AND segment=@formParameters.relationSource.segment"}"""
                :"""{"nameField":"alias"}""");
        catalog.ConfigPageColumns.Add(new(){Id="2029",ConfigPageId=current.Id,ConfigColumnId=cache.Id,
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});

        const string ns="Example.RedundantCheckboxPageLabel";
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var actual=table.Pages.Single(page=>page.Source.Id==current.Id);
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,actual));
        Assert.Equal("alias",checkbox.Name.Source.ColumnName);
        Assert.NotNull(checkbox.Names);
        Assert.Equal("targetAlias",checkbox.Names.JsonName);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        // 物理名称也可能走派生执行器。两份副本必须都发布，不能按字段类型猜测执行器。
        var physicalBindings=RelationPropagationCompilation.Bindings(model);
        var cacheBindings=physicalBindings.Concat(RelationPropagationCompilation.DerivedBindings(model));
        var propagation=cacheBindings.Where(binding=>binding.Foreign.Source.Id==source.Id)
            .OrderBy(binding=>binding.Cache.Source.ColumnName,StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]{"target_alias","target_names"},propagation.Select(binding=>binding.Cache.Source.ColumnName));
        if(fixedTarget||fixedParent||global||joinedFields.Length>0)
            Assert.All(RelationPropagationCompilation.Definitions(propagation),definition=>Assert.Equal("301",definition.CheckboxTargetPageId));
        if(fixedParent)Assert.All(RelationPropagationCompilation.Definitions(propagation),definition=>
            Assert.Equal("26",definition.CheckboxSourceParentId));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-redundant-checkbox-page");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            string Original(string kind,string id)=>Path.Combine(generated,$"frontend/pages/yzp/relation_source-{kind}-{id}.vue");
            var detail=await File.ReadAllTextAsync(Original("detail","201"));
            var list=await File.ReadAllTextAsync(Original("list","201"));
            Assert.Contains("readonlyDisplayText(entity.targetAlias)",detail);
            Assert.Contains("relationDisplayText(item.targetAlias)",list);
            Assert.Contains("filters.targetAlias",list);
            Assert.Contains("filters.targetIds",list);
            if(independentParent)
            {
                Assert.Contains("String(that.entity.parentId??'')",detail);
                Assert.Contains("parentId:optionParent",detail);
                Assert.DoesNotContain("targetParentId:optionParent",detail);
                Assert.Contains("this.$watch(()=>this.entity.parentId",detail);
                Assert.Contains("\"formParentField\":\"parentId\"",list);
                Assert.Contains(formScoped?"\"formFields\":[\"segment\",\"parentId\"]":"\"formFields\":[\"parentId\"]",list);
                Assert.Contains(targetStorage==1?"targetIdsRange":"target__list",list);
            }
            if(includeNamePage)
                Assert.Contains("relationDisplayText(item.targetNames)",await File.ReadAllTextAsync(Original("list","202")));

            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationSourceService.g.cs"));
            Assert.Contains("case \"targetAlias\":",service);
            if(compoundOwner is not null)AssertCompoundSourceParentScope(service,compoundOwner);
            Assert.Contains("ApplyJsonArrayAnyLike(session,query,entity=>entity.TargetAlias",service);
            if(independentParent&&targetStorage==1)
                Assert.Contains("ApplyJsonArrayHasAnyId(session,query,entity=>entity.TargetIds",service);
            else Assert.Contains("ApplyJsonArrayHasId(session,query,entity=>entity.TargetIds",service);
            foreach(var page in table.Pages)
            {
                var marker="private async Task ValidateCheckbox"+page.Source.Id+"_25Async(";
                var start=service.IndexOf(marker,StringComparison.Ordinal);
                var end=service.IndexOf("\n    }",start,StringComparison.Ordinal);
                var write=service[start..end];
                Assert.Contains("entity.TargetAlias=",write);
                Assert.Contains("entity.TargetNames=",write);
                Assert.Contains("selected.Select(id=>",write);
                if(formScoped)
                {
                    Assert.Contains("entity.Segment",write);
                    Assert.Contains("submitted.Contains(\"segment\")",service);
                    Assert.Contains("formParameters.relationSource.segment",service);
                }
                if(fixedTarget&&joinedFields.Length==0)
                {
                    Assert.Contains((global?"CheckboxGlobalCondition":"CheckboxTargetCondition")+page.Source.Id+"_25",service);
                    Assert.Contains("active_flag",service);
                }
                if(joinedFields.Length>0)
                {
                    Assert.Contains("DerivedCheckboxRows"+page.Source.Id+"_25Async",write);
                    Assert.Contains("names[id].CacheName",write);
                    Assert.Contains("names[id].CacheAlias",write);
                    Assert.Contains("CompileScopedCheckboxLabel",service);
                    Assert.Contains("currentRead:locking",service);
                }
                else if(accountScoped)
                {
                    var condition=(global?"CheckboxGlobalCondition":"CheckboxTargetCondition")+page.Source.Id+"_25";
                    Assert.Contains(condition+".BindAccount(actor).ApplyConstants",service);
                    Assert.Contains("AccountConditionVariables.Require(actor, "+JsonSerializer.Serialize(accountVariable),service);
                    Assert.Contains("ForUpdate()",service);
                }
                if(fixedParent)
                {
                    if(textParents is "text-target" or "text-both")
                        Assert.Contains("""query=global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,"parent_id",parentId!);""",service);
                    else Assert.Contains(".Where(row=>row.ParentId==",service);
                    if(!independentParent&&textParents is ("text-source" or "text-both"))
                    {
                        Assert.Contains("""query = global::Metarill.Data.Queries.NonRedundantReads.ApplyTextParent(query,session,"parent_id",parentId!);""",service);
                        Assert.Contains("if(entity.ParentId!=long.Parse(parentId!, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))",service);
                    }
                    Assert.Contains("entity.ParentId",write);
                    if(compoundParent is not null)
                        Assert.Contains("""ApplyTextParent(query,session,"review_parent_id",parentId!)""",service);
                    if(independentParent&&(parentMode!="parent-mixed"||page.Source.Id=="201"))
                        Assert.Contains("selected.Length==0&&",write);
                }
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType=assembly.GetTypes().Single(type=>type.Name=="RelationSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            foreach(var page in model.Tables.Single(table=>table.Source.Id=="2").Pages)
            {
                Assert.NotNull(serviceType.GetMethod("Import"+page.Source.Id+"Async"));
                Assert.NotNull(serviceType.GetMethod("Export"+page.Source.Id+"Async"));
            }
            if(joinedFields.Length>0)
            {
                const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
                foreach(var page in table.Pages)
                {
                    var candidate=Assert.IsType<NonRedundantReadPlan>(serviceType.GetField("DerivedCheckboxPlan"+page.Source.Id+"_25",
                        BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                    Assert.Equal("string",candidate.OutputTypes["name"]);
                    Assert.Equal("string",candidate.OutputTypes["alias"]);
                    Assert.Equal(accountScoped,candidate.RequiresAccount);
                    const long accountId=9007199254740993L,storeId=9007199254740994L;
                    var actor=new RuntimeActor(accountId,"测试账号",false,catalog.YzProjectId,"5"){StoreId=storeId};
                    var bound=candidate.BindAccount(actor);
                    Assert.False(bound.RequiresAccount);
                    var sql=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
                    var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(sql.GetType()
                        .GetProperty("Constants",hidden)!.GetValue(sql));
                    if(accountScoped)Assert.Contains<object?>(accountVariable=="current_store_id"?storeId:accountId,constants.Values);
                    var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",hidden)!.GetValue(sql));
                    if(accountScoped)Assert.Contains(targetOwner,scope);
                    Assert.Equal(fixedTarget,scope.Contains("active_flag",StringComparison.Ordinal));
                    if(fixedParent)Assert.Equal("parent_id",sql.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(sql));
                    var from=Assert.IsType<string>(sql.GetType().GetProperty("From",hidden)!.GetValue(sql));
                    foreach(var field in joinedFields)
                    {
                        var expression=Assert.IsType<string>(sql.GetType().GetMethod("Expression",hidden)!.Invoke(sql,[field]));
                        Assert.Contains("account_checkbox_"+field+"_dictionary",from);
                        Assert.Contains("available_flag",from+expression);
                    }
                }
            }
            var request=assembly.GetTypes().Single(type=>type.Name=="RelationSourcePage201CreateRequest");
            Assert.Null(request.GetProperty("TargetAlias"));
            Assert.Null(request.GetProperty("TargetNames"));
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
            var maintenance=assembly.GetTypes().Single(type=>type.Name=="GeneratedRelationMaintenance")
                .GetProperty("Catalog")!.GetValue(null)!;
            var plans=(System.Collections.IDictionary)maintenance.GetType()
                .GetProperty("Plans",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(maintenance)!;
            var maintenancePlan=plans["2"]!;
            Assert.Null(maintenancePlan.GetType().GetProperty("Error")!.GetValue(maintenancePlan));
            var read=maintenancePlan.GetType().GetProperty("Read")!.GetValue(maintenancePlan)!;
            Assert.NotNull(read);
            if(formScoped)
            {
                var expression=read.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var dependencies=Assert.IsAssignableFrom<IReadOnlyList<string>>(read.GetType()
                    .GetProperty("SourceDependencies",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(read));
                Assert.Contains("segment",dependencies);
                foreach(var name in new[]{"target_alias","target_names"})
                {
                    var sql=Assert.IsType<string>(expression.Invoke(read,[name]));
                    Assert.Contains("b.`segment`",sql);
                    Assert.Contains("multi_value.`segment`",sql);
                    Assert.Contains("multi_value.`active_flag`",sql);
                    var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(read.GetType()
                        .GetProperty("Reverse",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(read));
                    Assert.Contains(reverse.Cast<object>(),entry=>
                        Equals(entry.GetType().GetProperty("TargetTable")!.GetValue(entry),"relation_target")&&
                        Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(entry.GetType()
                            .GetProperty("Outputs")!.GetValue(entry)).TryGetValue(name,out var affected)&&affected.Contains("segment"));
                }
                var definitions=RelationPropagationCompilation.Definitions(propagation);
                var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
                published.ConfigPageColumns.Single(field=>field.ConfigPageId==current.Id&&field.ConfigColumnId==source.Id)
                    .Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"nameField":"alias","whereSql":"segment=99"}""");
                Assert.Throws<InvalidOperationException>(()=>
                    Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],definitions));
            }
            if(joinedFields.Length>0&&!accountScoped)
            {
                var expression=read.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var affected=(IReadOnlyList<string>)maintenance.GetType().GetProperty("MixedTargets")!.GetValue(maintenance)!;
                Assert.Contains("relation_target",affected);
                foreach(var field in new[]{"name","alias"})
                {
                    var cacheName=field=="name"?"target_names":"target_alias";
                    var sql=Assert.IsType<string>(expression.Invoke(read,[cacheName]));
                    Assert.Equal(fixedTarget,sql.Contains("multi_value.`active_flag`",StringComparison.Ordinal));
                    if(joinedFields.Contains(field))
                    {
                        Assert.Contains("account_checkbox_"+field+"_dictionary",sql);
                        Assert.Contains("available_flag",sql);
                        Assert.Contains("account_checkbox_"+field+"_dictionary",affected);
                    }
                    else Assert.Contains("multi_value.`"+field+"`",sql);
                }
            }
            else if(global&&!accountScoped)
            {
                var propagationType=assembly.GetTypes().Single(type=>type.Name=="GeneratedRelationMutation");
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(propagationType.TypeHandle);
                var expression=read.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
                foreach(var (cacheName,columnName) in new[]{("target_alias","alias"),("target_names","name")})
                {
                    var sql=Assert.IsType<string>(expression.Invoke(read,[cacheName]));
                    Assert.Contains($"multi_value.`{columnName}`",sql);
                    Assert.Equal(fixedTarget,sql.Contains("active_flag",StringComparison.Ordinal));
                    Assert.DoesNotContain("multi_value.`yz_project_id`",sql);
                }
                var definitions=RelationPropagationCompilation.Definitions(propagation);
                var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
                published.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId==targetPage.Id&&
                    field.ConfigColumnId==checkbox.Name.Source.Id);
                Assert.Throws<InvalidOperationException>(()=>Metarill.Data.Relations.RelationMaintenanceCatalog.Compile(published,definitions));
            }
            if(fixedParent)
            {
                var expression=read.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
                foreach(var name in new[]{"target_alias","target_names"})
                {
                    var sql=Assert.IsType<string>(expression.Invoke(read,[name]));
                    Assert.Contains("b.`parent_id`",sql);
                    Assert.Contains("multi_value.`parent_id`",sql);
                    if(compoundOwner is not null)Assert.Contains("BINARY CAST(b.`backup_parent_id` AS CHAR)",sql);
                    if(textParents.Length>0||compoundParent is not null)
                        Assert.Contains("BINARY CAST(b.`parent_id` AS CHAR)",sql);
                    if(compoundParent is not null)
                        Assert.Contains("BINARY CAST(multi_value.`review_parent_id` AS CHAR)",sql);
                    if(fixedTarget)Assert.Contains("active_flag",sql);
                }
                var affected=(IReadOnlyList<string>)maintenance.GetType().GetProperty("MixedTargets")!.GetValue(maintenance)!;
                Assert.Contains("relation_parent",affected);
                Assert.Contains("relation_target",affected);
                if(compoundOwner is not null)
                {
                    AssertRejectsDifferentCheckboxParent(catalog,ns,compoundOwner,"3");
                    var alternatePage=catalog.ConfigPages.Single(page=>page.Id=="202");
                    var publishedScope=alternatePage.WhereSql;
                    alternatePage.WhereSql=publishedScope.Replace(" AND backup_parent_id=@parentId","",StringComparison.Ordinal);
                    try
                    {
                        Assert.Throws<InvalidOperationException>(()=>
                            RelationPropagationCompilation.DerivedBindings(GenerationModel.Create(catalog,ns)));
                    }
                    finally { alternatePage.WhereSql=publishedScope; }
                }
                if(compoundParent is not null)
                {
                    var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(read.GetType()
                        .GetProperty("Reverse",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(read));
                    foreach(var output in new[]{"target_names","target_alias"})
                        Assert.Contains(reverse.Cast<object>(),entry=>
                            Equals(entry.GetType().GetProperty("TargetTable")!.GetValue(entry),"relation_target")&&
                            Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(entry.GetType()
                                .GetProperty("Outputs")!.GetValue(entry)).TryGetValue(output,out var dependencies)&&
                            dependencies.Contains("review_parent_id"));
                    AssertRejectsDifferentCheckboxParent(catalog,ns);
                }
                if(joinedFields.Length>0)
                {
                    // 回填须能在独立装载的目录中重新证明每一页的父外键。
                    var definitions=RelationPropagationCompilation.Definitions(propagation);
                    var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
                    published.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="26");
                    published.ConfigPages.Single(page=>page.Id=="201").WhereSql="yz_project_id=@current_yz_project_id";
                    Assert.Throws<InvalidOperationException>(()=>
                        Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],definitions));
                }
            }
            else if(accountScoped)
            {
                var expression=read.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
                Assert.False(Assert.IsType<bool>(read.GetType().GetProperty("RequiresAccount",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(read)));
                foreach(var name in new[]{"target_alias","target_names"})
                {
                    var sql=Assert.IsType<string>(expression.Invoke(read,[name]));
                    Assert.Contains($"BINARY CAST(b.`{sourceOwner}` AS CHAR)",sql);
                    Assert.Contains($"BINARY CAST(multi_value.`{targetOwner}` AS CHAR)",sql);
                    Assert.Contains("multi_value.`active_flag`",sql);
                    var field=name=="target_alias"?"alias":"name";
                    if(joinedFields.Contains(field))
                    {
                        Assert.Contains("account_checkbox_"+field+"_dictionary",sql);
                        Assert.Contains("available_flag",sql);
                    }
                }
                var affected=(IReadOnlyList<string>)maintenance.GetType().GetProperty("MixedTargets")!.GetValue(maintenance)!;
                Assert.Contains("relation_target",affected);
                foreach(var field in joinedFields)
                    Assert.Contains("account_checkbox_"+field+"_dictionary",affected);
                var definitions=RelationPropagationCompilation.Definitions(propagation);
                var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
                Assert.Contains("@"+accountVariable,published.ConfigPages.Single(page=>page.Id=="202").WhereSql);
                published.ConfigPages.Single(page=>page.Id=="202").WhereSql="yz_project_id=@current_yz_project_id";
                Assert.Throws<InvalidOperationException>(()=>
                    Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],definitions));
            }
            else if(fixedTarget&&!formScoped)
            {
                var expression=read.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
                foreach(var name in new[]{"target_alias","target_names"})
                    Assert.Contains("multi_value.`active_flag`",Assert.IsType<string>(expression.Invoke(read,[name])));
                var propagationPlan=maintenance.GetType().GetProperty("Propagation",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(maintenance)!;
                var bindings=(System.Collections.IEnumerable)propagationPlan.GetType().GetProperty("Bindings",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(propagationPlan)!;
                var expectedCaches=physicalBindings.Where(binding=>binding.Foreign.Source.Id==source.Id)
                    .Select(binding=>binding.Cache.Source.ColumnName).Order(StringComparer.Ordinal);
                var publishedBindings=bindings.Cast<object>().Where(binding=>source.ColumnName.Equals(binding.GetType()
                    .GetProperty("Foreign")!.GetValue(binding) as string,StringComparison.Ordinal)).ToArray();
                var publishedCaches=publishedBindings.Select(binding=>Assert.IsType<string>(binding.GetType()
                    .GetProperty("Cache")!.GetValue(binding))).Order(StringComparer.Ordinal);
                Assert.Equal(expectedCaches,publishedCaches);
                foreach(var binding in publishedBindings)
                {
                    var condition=binding.GetType().GetProperty("PublishedCondition")!.GetValue(binding)!;
                    Assert.Contains("active_flag",Assert.IsAssignableFrom<IReadOnlyList<string>>(condition.GetType().GetProperty("Fields")!.GetValue(condition)));
                }
            }

            // 同一缓存被多个页面读写时，不允许某一页用额外条件改变派生范围。
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==current.Id&&field.ConfigColumnId==source.Id)
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(new{nameField="alias",
                    whereSql=joinedFields.Length>0?"id=5":"name='固定名称'"});
            var mismatch=GenerationModel.Create(catalog,ns);
            var expectedConflict = global ? "同一全局名称副本的页面必须沿用表级复选附加条件。" : "同一名称副本的页面必须沿用表级复选候选条件。";
            Assert.Contains(GenerationCapabilityAudit.Collect(mismatch), gap=>gap.PageId==current.Id&&gap.Column==source.ColumnName&&
                (gap.Reason==("数据库复选尚未支持："+expectedConflict)||
                    gap.Reason=="数据库复选尚未支持：多个物理名称副本要求同一固定目标范围。"));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>只用于筛选的原复选仍按实际候选页的简称取选项，记录投影保持隐藏。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(0,true)]
    [InlineData(1,false)]
    [InlineData(1,true)]
    public async Task Filter_only_checkbox_uses_published_alias_and_preserves_candidate_scope(int targetStorage,bool multiple)
    {
        const string ns="Example.CheckboxAliasOnlyFilter";
        const string scope="yz_project_id=@current_yz_project_id";
        var catalog=Published(Catalog(false));
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetStorage;
        foreach(var candidate in catalog.ConfigPages)candidate.WhereSql=scope;
        catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql+=" AND active_flag=1";
        catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
            ColumnName="active_flag",LogicalType="int32"});
        foreach(var tableId in new[]{"2","3"})
            catalog.ConfigColumns.Add(new(){Id=tableId+"996",ConfigTableId=tableId,YzProjectId=catalog.YzProjectId,
                ColumnName="segment",LogicalType="int32"});
        catalog.ConfigPageColumns.Add(new(){Id="2012996",ConfigPageId="201",ConfigColumnId="2996",
            YzProjectId=catalog.YzProjectId,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
        var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        source.ControlDetail="""{"tableId":"3","pageId":"301","nameField":"name","whereSql":"yz_project_id=@current_yz_project_id AND segment=@formParameters.relationSource.segment AND active_flag=1 AND segment>0"}""";
        if(multiple)source.Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
        catalog.ConfigColumns.Add(new(){Id="29",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
            ColumnName="target_alias",LogicalType="string",ColumnLength="max",Extra=new()
            {
                ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                ["columnFullName"]=JsonSerializer.SerializeToElement("target.alias")
            }});
        var settings=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25");
        settings.IsShow=settings.IsEdit=0;
        settings.Extra["controlDetail"]=JsonSerializer.SerializeToElement(
            """{"nameField":"alias","whereSql":"segment>0 AND segment=@formParameters.relationSource.segment"}""");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="27");
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        var resolved=DatabaseCheckboxCompilation.Resolve(model,table,page,Assert.Single(page.Searchable,field=>field.Source.Id==source.Id));
        Assert.True(resolved.Definition is not null,resolved.Reason);
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));
        Assert.Equal("alias",checkbox.Name.Source.ColumnName);
        Assert.Equal("target_alias",checkbox.Names!.Source.ColumnName);
        Assert.Equal("segment",Assert.Single(checkbox.Conditions!.Forms).Column.JsonName);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-filter-only-checkbox");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var list=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/relation_source-list-201.vue"));
            Assert.Contains(multiple?"<uni-data-checkbox multiple v-model='filters.targetIds'":
                "<zxz-uni-data-select v-model='filters.targetIds'",list);
            Assert.Contains("that.loadOriginalArrayCheckboxOptions",list);
            Assert.Contains($"/admin/auto/relation_source/201/{checkbox.Endpoint}",list);
            Assert.Contains("\"name\":\"segment\"",list);
            var files=BackendRenderer.Render(model).ToDictionary(file=>file.Path,file=>file.Content);
            var controller=Assert.Single(files,file=>file.Key.StartsWith("Controllers/",StringComparison.Ordinal)&&
                file.Value.Contains($"\"{checkbox.Endpoint}\"",StringComparison.Ordinal)).Value;
            Assert.Contains("RelationOptionAuthorization.Require(authorization,\"201\",",controller);
            var service=files["Services/RelationSourceService.g.cs"];
            Assert.Contains("CheckboxTargetCondition201_25.ApplyConstants",service);
            Assert.Contains("CheckboxCondition201_25.Apply",service);
            Assert.Contains("active_flag",service);
            Assert.Contains("Name=row.Alias",service);
            Assert.Contains("formParameters.relationSource.segment",service);
            Assert.Contains(multiple?"ApplyJsonArrayHasAnyId(session,query,entity=>entity.TargetIds":
                "ApplyJsonArrayHasId(session,query,entity=>entity.TargetIds",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var vo=assembly.GetType(ns+".Generated.VOs.RelationSourcePage201Vo",true)!;
            var request=assembly.GetType(ns+".Generated.DTOs.RelationSourcePage201CreateRequest",true)!;
            foreach(var field in new[]{"TargetIds","TargetNames","TargetAlias"})
            {
                Assert.Null(vo.GetProperty(field));
                Assert.Null(request.GetProperty(field));
            }
            Assert.Equal(ApplicationPackageMode.FullApplication,
                new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root()).Mode);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }

        // 取消筛选后不生成公开候选，但仍保留已有内部关系和缓存检查。
        settings.Extra.Remove("isSearch");
        model=GenerationModel.Create(catalog,ns);
        table=model.Tables.Single(table=>table.Source.Id=="2");
        Assert.Empty(DatabaseCheckboxCompilation.ForPage(model,table,Assert.Single(table.Pages)));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        // 可见详情仍要求显式开放携带简称的物理列。
        settings.IsShow=1;
        model=GenerationModel.Create(catalog,ns);
        table=model.Tables.Single(table=>table.Source.Id=="2");
        Assert.Empty(DatabaseCheckboxCompilation.ForPage(model,table,Assert.Single(table.Pages)));
    }

    /// <summary>原数据库复选读取项目内字典已发布的联接名称副本，名称按实际存储列传输。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true, "int32")]
    [InlineData(false, "int64")]
    [InlineData(true, "decimal", true)]
    [InlineData(false, "double", true)]
    [InlineData(true, "bool")]
    [InlineData(false, "date")]
    [InlineData(true, "datetime")]
    [InlineData(false, "time")]
    public async Task Project_checkbox_reads_the_dictionary_published_stored_join_label(
        bool nonRedundant, string labelType = "string", bool fixedCondition = false)
    {
        const string ns = "Example.ProjectStoredCheckbox";
        var catalog = Published(Catalog(nonRedundant));
        var dictionary = catalog.ConfigTables.Single(table => table.Id == "3");
        dictionary.IsRongyu = 1;
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        var dictionaryPage = catalog.ConfigPages.Single(page => page.Id == "301");
        sourcePage.WhereSql = dictionaryPage.WhereSql = "yz_project_id=@current_yz_project_id";
        if (fixedCondition)
        {
            catalog.ConfigColumns.Add(new() { Id = "398", ConfigTableId = dictionary.Id, YzProjectId = catalog.YzProjectId,
                ColumnName = "available_flag", LogicalType = "int32" });
            dictionaryPage.WhereSql += " AND available_flag=1";
        }
        sourcePage.IsImport = sourcePage.IsExport = 1;
        var source = catalog.ConfigColumns.Single(column => column.Id == "25");
        source.ControlDetail = """{"tableId":"3","pageId":"301","nameField":"name"}""";
        var sourceCache = catalog.ConfigColumns.Single(column => column.Id == "27");
        sourceCache.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
        sourceCache.Extra["columnFullName"] = JsonSerializer.SerializeToElement("target.name");
        var parent = catalog.ConfigColumns.Single(column => column.Id == "36");
        parent.ControlKind = "List";
        parent.ControlDetail = """{"tableId":"1","pageId":"101","nameField":"name"}""";
        var label = catalog.ConfigColumns.Single(column => column.Id == "32");
        label.LogicalType = labelType;
        if (labelType != "string")
            catalog.ConfigColumns.Add(new() { Id = "125", ConfigTableId = "1", YzProjectId = catalog.YzProjectId,
                ColumnName = "label_value", LogicalType = labelType });
        label.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
        label.Extra["columnFullName"] = JsonSerializer.SerializeToElement(labelType == "string" ? "parent.name" : "parent.label_value");

        Assert.True(ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog, dictionary, label));
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var result = DatabaseCheckboxCompilation.Resolve(model, table, page, table.Columns.Single(column => column.Source.Id == source.Id));
        Assert.True(result.Definition is not null, result.Reason);
        var definition = Assert.IsType<DatabaseCheckboxModel>(result.Definition);
        Assert.False(definition.DerivedName);
        Assert.Equal(label.Id, definition.Name.Source.Id);
        Assert.Equal(dictionaryPage.Id, definition.NameTargetPage?.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-checkbox-stored-project-label");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var generated = await File.ReadAllTextAsync(Path.Combine(output, "Services/RelationSourceService.g.cs"));
            Assert.Contains("Name=row.Name", generated);
            Assert.Contains(nonRedundant
                ? (labelType == "string" ? "legacyScope.Where(row=>row.Name==name)" : "currentScope.Where(row=>row.Name==name)")
                : "DatabaseCheckboxValue.ProjectIds(DatabaseCheckboxValue.ReadWrite(cell))", generated);
            var service = assembly.GetType(ns + ".Generated.Services.RelationSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
            if (nonRedundant)
            {
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                var plan = Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201",
                    BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                var read = plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan)!;
                var predicates = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(read.GetType()
                    .GetProperty("ArrayNamePredicates", hidden)!.GetValue(read));
                var predicate = Assert.Single(predicates).Value;
                Assert.Contains("multi_value.`name`", predicate);
                if (fixedCondition) Assert.Contains("multi_value.`available_flag`", predicate);
            }
            else AssertTargetNameMaintenance(assembly);

            // 字典列从候选页撤下后，即使物理副本仍在，也不能作为复选显示名称。
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == dictionaryPage.Id && field.ConfigColumnId == label.Id);
            model = GenerationModel.Create(catalog, ns);
            table = model.Tables.Single(item => item.Source.Id == "2");
            result = DatabaseCheckboxCompilation.Resolve(model, table, Assert.Single(table.Pages),
                table.Columns.Single(column => column.Source.Id == source.Id));
            Assert.Null(result.Definition);
            Assert.Contains("物理联接名称", result.Reason);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(root, boundary); }
    }

    /// <summary>普通字典从实际来源表单取附加条件，名称和简称使用同一维护计划。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(1,false,false)]
    [InlineData(0,true,false)]
    [InlineData(1,true,true)]
    public Task Project_checkbox_form_conditions_share_cache(int targetStorage,bool compound,bool independent)=>
        Redundant_checkbox_page_label_uses_its_own_cache_and_updates_all(targetStorage,true,true,compound,independent,
            textParents:compound&&!independent?"text-both":"",targetParentMode:compound?"ordinary-compound":"",
            sourceParentMode:compound&&!independent?"compound-owner":"",controlScope:"ordinary-form");

    /// <summary>只有主名称的普通字典也必须按实际来源表单条件登记完整回填。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Project_checkbox_form_conditions_keep_primary_name_without_page_alias(int targetStorage)
    {
        var catalog=Published(Catalog(false));
        const string scope="yz_project_id=@current_yz_project_id";
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetStorage;
        foreach(var page in catalog.ConfigPages)page.WhereSql=scope;
        foreach(var tableId in new[]{"2","3"})
            catalog.ConfigColumns.Add(new(){Id=tableId+"996",ConfigTableId=tableId,YzProjectId=catalog.YzProjectId,
                ColumnName="segment",LogicalType="int32"});
        catalog.ConfigPageColumns.Add(new(){Id="2012996",ConfigPageId="201",ConfigColumnId="2996",
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
        catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail=
            """{"tableId":"3","pageId":"301","nameField":"name","whereSql":"segment=@formParameters.segment"}""";
        var model=GenerationModel.Create(catalog,"Example.CheckboxPrimaryForm");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var binding=Assert.Single(RelationPropagationCompilation.DerivedBindings(model));
        var definitions=RelationPropagationCompilation.Definitions([binding]);
        Assert.Equal("301",Assert.Single(definitions).CheckboxTargetPageId);
        var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
        var maintenance=Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],definitions);
        Assert.Contains("target_names",maintenance.MixedSourceColumns["relation_source"]);
    }

    /// <summary>子页复选候选直接使用同一来源父值，当前表单只需要提供其余真实依赖。</summary>
    [Fact]
    public async Task Checkbox_options_use_the_source_page_parent_without_a_duplicate_form_value()
    {
        const string generatedNamespace = "Example.CheckboxSourceFormParent";
        var catalog = Published(Catalog(true));
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "20126", ConfigPageId = "201", ConfigColumnId = "26", YzProjectId = catalog.YzProjectId,
            IsShow = 1, IsEdit = 0
        });
        foreach (var tableId in new[] { "2", "3" })
            catalog.ConfigColumns.Add(new()
            {
                Id = tableId + "996", ConfigTableId = tableId, YzProjectId = catalog.YzProjectId,
                ColumnName = "segment", LogicalType = "int32",
                Extra = new() { ["isAutoPostBack"] = JsonSerializer.SerializeToElement(1) }
            });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "2012996", ConfigPageId = "201", ConfigColumnId = "2996", YzProjectId = catalog.YzProjectId,
            IsShow = 1, IsEdit = 1, Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) }
        });
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        control.Extra["isAutoPostBackQuery"] = JsonSerializer.SerializeToElement(1);
        control.ControlDetail = """
            {"tableId":"3","pageId":"301","nameField":"name","whereSql":"parent_id=@parentId AND id>=@formParameters.relationSource.parentId AND segment=@formParameters.segment"}
            """;

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-checkbox-source-form-parent");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, generatedNamespace);
            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services/RelationSourceService.g.cs"));
            Assert.Contains("ReadCheckboxForm201_25(request.FormParameters,request.ParentId)", code);
            Assert.Contains("CheckboxScope201_25Async(request.ParentId,actor,form,false,cancellationToken)", code);
            Assert.Contains("[\"formParameters.relationSource.parentId\"]=entity.ParentId", code);

            var detail = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp/relation_source-detail-201.vue"));
            Assert.Contains("parentId:that.parent_id,formParameters:JSON.parse(optionForm)", detail);
            Assert.Contains("const fields={[\"segment\"]:this.entity[\"segment\"]};", detail);
            Assert.DoesNotContain("this.entity[\"parentId\"]", detail, StringComparison.Ordinal);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(generatedNamespace + ".Generated.Services.RelationSourceService", true)!;
            var reader = service.GetMethod("ReadCheckboxForm201_25", BindingFlags.NonPublic | BindingFlags.Static)!;
            const long parent = 9007199254740993L;
            const string parentText = "9007199254740993";
            const string variable = "formParameters.relationSource.parentId";
            var read = new Func<string?, JsonElement, IReadOnlyDictionary<string, object?>>((id, form) =>
                Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(reader.Invoke(null, [form, id])));
            foreach (var form in new[]
            {
                JsonSerializer.SerializeToElement(new { segment = 17 }),
                JsonSerializer.SerializeToElement(new
                {
                    segment = 17, parentId = "9007199254740994",
                    relationSource = new { parentId = "9007199254740995" }
                })
            })
            {
                var values = read(parentText, form);
                Assert.Equal(parent, values[variable]);
                Assert.Equal(17, values["formParameters.segment"]);
                Assert.Null(read(null, form)[variable]);
            }

            var missing = JsonSerializer.SerializeToElement(new { parentId = parentText });
            var error = Assert.Throws<TargetInvocationException>(() => read(parentText, missing));
            Assert.IsType<ArgumentException>(error.InnerException);
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>原非冗余复选的候选和名称型 Excel 使用同一个 TIME 依赖，保存取最终实体值。</summary>
    [Fact]
    public void Time_checkbox_form_dependency_reaches_candidate_write_and_excel_name_lookup()
    {
        var catalog = Published(Catalog(true));
        foreach (var page in catalog.ConfigPages) page.WhereSql = "yz_project_id=@current_yz_project_id";
        catalog.ConfigPages.Single(page => page.Id == "201").IsImport = 1;
        foreach (var tableId in new[] { "2", "3" })
            catalog.ConfigColumns.Add(new()
            {
                Id = tableId + "996", ConfigTableId = tableId, YzProjectId = catalog.YzProjectId,
                ColumnName = "opens_at", LogicalType = "time", ColumnType = "time", ControlKind = "time"
            });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "2012996", ConfigPageId = "201", ConfigColumnId = "2996",
            YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1
        });
        catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail =
            """{"tableId":"3","pageId":"301","nameField":"name","whereSql":"opens_at=@formParameters.opensAt"}""";

        var model = GenerationModel.Create(catalog, "Example.TimeCheckboxForm");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var code = BackendRenderer.Render(model).Single(file => file.Path == "Services/RelationSourceService.g.cs").Content;
        Assert.Contains("BindTimeFormValue(Metarill.Core.Contracts.FixedConditionFormValue.Read(formParameters", code);
        Assert.Contains("BindTimeFormValue(relationContext[\"opensAt\"], true)", code);
        Assert.Contains("[\"formParameters.opensAt\"]=entity.OpensAt", code);
    }

    /// <summary>同一逻辑目标父范围连接原候选、写入和两份名称回填，实际父键由稀疏级联还原。</summary>
    [Theory]
    [InlineData(null,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(null,true,"current_yz_manager_id")]
    [InlineData(false,false,"current_store_id")]
    [InlineData(true,true,"current_yz_manager_id")]
    [InlineData(null,false,"","physical")]
    [InlineData(null,true,"current_yz_manager_id","logical")]
    [InlineData(false,false,"current_store_id","logical")]
    [InlineData(true,true,"current_yz_manager_id","physical")]
    [InlineData(null,false,"","","form")]
    [InlineData(false,true,"current_store_id","logical","form")]
    [InlineData(true,false,"current_yz_manager_id","physical","mixed")]
    [InlineData(null,true,"","","","both")]
    [InlineData(null,false,"current_yz_manager_id","physical","form","alias")]
    [InlineData(false,true,"current_store_id","logical","mixed","both")]
    [InlineData(true,false,"","","","alias")]
    [InlineData(null,true,"","","","baseline")]
    [InlineData(false,true,"current_store_id","logical","","both",true)]
    [InlineData(true,false,"","physical","","alias",true)]
    public async Task Redundant_checkbox_shares_names_under_a_logical_target_parent(bool? globalWithRowProject,bool explicitCheckbox,
        string accountVariable="",string additionalParent="",string formParentMode="",string joinedNames="",bool realtimeSource=false)
    {
        const string ns="Example.CheckboxLogicalParent";
        var catalog=NonRedundantCrossTableGenerationTests.Catalog("checkbox_parent_label","string","int64");
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        targetPage.WhereSql+=" AND country_id=@parentId AND active_flag=1";
        if(globalWithRowProject is {} rowProject)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            targetPage.WhereSql="country_id=@parentId AND active_flag=1";
            if(!rowProject)catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
        }
        catalog.ConfigColumns.AddRange([
            new(){Id="281",ConfigTableId="2",ColumnName="alias",LogicalType="string"},
            new(){Id="282",ConfigTableId="2",ColumnName="active_flag",LogicalType="int32"},
            new(){Id="91",ConfigTableId="9",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="92",ConfigTableId="9",ColumnName="name",LogicalType="string"},
            new(){Id="93",ConfigTableId="9",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="94",ConfigTableId="9",ColumnName="owner_country_id",LinkConfigTableId="3",LogicalType="string",ColumnLength="24"},
            new(){Id="95",ConfigTableId="9",ColumnName="selected_ids",Name="复选",LogicalType="string",ColumnLength="max",
                ControlKind="MultiCheckBoxDatabase",LinkConfigTableId="2",
                ControlDetail="""{"tableId":"2","pageId":"201","nameField":"name"}"""},
            new(){Id="96",ConfigTableId="9",ColumnName="selected_alias",LogicalType="string",ColumnLength="max",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("selected.alias")}}
        ]);
        if(additionalParent.Length>0)
        {
            targetPage.Extra["type"]=JsonSerializer.SerializeToElement(0);
            targetPage.WhereSql+=" AND alternate_country_id=@parent_id";
            if(additionalParent=="physical")
                catalog.ConfigColumns.Add(new(){Id="284",ConfigTableId="2",ColumnName="alternate_country_id",
                    LinkConfigTableId="3",LogicalType="string",ColumnLength="24"});
            else
            {
                catalog.ConfigColumns.Add(new(){Id="284",ConfigTableId="2",ColumnName="alternate_area_id",
                    LinkConfigTableId="4",LogicalType="int64",ControlKind="CascadeTree",
                    ControlDetail=JsonSerializer.Serialize(new
                    {
                        sourceMode="crossTable",
                        levels=new object[]{new{table="checkbox_parent_label_country",columnPrefix="alternate_country"},
                            new{table="checkbox_parent_label_area",columnPrefix="alternate_area",parentField="checkbox_parent_label_country_id"}}
                    })});
                catalog.ConfigPageColumns.Add(new(){Id="201284",ConfigPageId=targetPage.Id,ConfigColumnId="284",IsEdit=1,IsShow=1});
            }
        }
        var usesFormParent=formParentMode.Length>0;
        if(usesFormParent)
        {
            var parentField=catalog.ConfigColumns.Single(column=>column.Id=="94");
            parentField.LogicalType="int64";
            parentField.ColumnLength="";
            parentField.ControlKind="List";
            parentField.ControlDetail="""{"tableId":"3","pageId":"301","nameField":"id"}""";
            parentField.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
            catalog.ConfigPageColumns.Add(new(){Id="30131",ConfigPageId="301",ConfigColumnId="31",IsShow=1});
        }
        var useAccount=accountVariable.Length>0;
        var storeScope=accountVariable=="current_store_id";
        var targetOwner=storeScope?"store_id":"dictionary_owner_id";
        var sourceOwner=storeScope?"store_id":"record_owner_id";
        if(useAccount)
        {
            catalog.ConfigColumns.Add(new(){Id="283",ConfigTableId="2",ColumnName=targetOwner,LogicalType="int64"});
            catalog.ConfigColumns.Add(new(){Id="97",ConfigTableId="9",ColumnName=sourceOwner,LogicalType="string",ColumnLength="24"});
            targetPage.WhereSql+=" AND "+targetOwner+"=@"+accountVariable;
        }
        var joinedFields=joinedNames switch{"both"=>new[]{"name","alias"},"alias"=>["alias"],"baseline"=>["name"],_=>[]};
        foreach(var field in joinedFields)
        {
            // 两个名称走各自的物理外键和发布页，防止写入复用当前显示列覆盖另一份缓存。
            var primary=field=="name";
            var tableId=primary?"10":"11";
            var pageId=tableId+"01";
            var table=new TableMetadata{Id=tableId,TableName="checkbox_parent_label_"+field+"_dictionary",IsRongyu=0};
            if(globalWithRowProject.HasValue)table.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigTables.Add(table);
            catalog.ConfigColumns.AddRange([
                new(){Id=tableId+"1",ConfigTableId=tableId,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id=tableId+"2",ConfigTableId=tableId,ColumnName="name",LogicalType="string"},
                new(){Id=tableId+"4",ConfigTableId=tableId,ColumnName="enabled_flag",LogicalType="int32"},
                new(){Id=primary?"285":"286",ConfigTableId="2",ColumnName=field+"_ref_id",LogicalType="int64",
                    ControlKind="List",LinkConfigTableId=tableId,
                    ControlDetail=JsonSerializer.Serialize(new{tableId,pageId,nameField="name"}),
                    Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement(pageId)}}
            ]);
            if(!globalWithRowProject.HasValue)
                catalog.ConfigColumns.Add(new(){Id=tableId+"3",ConfigTableId=tableId,ColumnName="yz_project_id",LogicalType="int64"});
            catalog.ConfigPages.Add(new(){Id=pageId,ConfigTableId=tableId,
                WhereSql=(globalWithRowProject.HasValue?"":"yz_project_id=@current_yz_project_id AND ")+"enabled_flag=1",
                Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}});
            catalog.ConfigPageColumns.Add(new(){Id=pageId+"2",ConfigPageId=pageId,ConfigColumnId=tableId+"2",IsShow=1});
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName==field);
            label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"]=JsonSerializer.SerializeToElement(field+"_ref.name");
        }
        catalog.ConfigPageColumns.Add(new(){Id="201281",ConfigPageId="201",ConfigColumnId="281",IsShow=1});
        catalog.ConfigTables.Add(new(){Id="9",TableName="checkbox_parent_label_consumer",IsRongyu=realtimeSource?0:1});
        foreach(var id in new[]{"901","902"})
        {
            var aliasPage=id=="902";
            var formParent=usesFormParent&&(formParentMode!="mixed"||aliasPage);
            var page=new PageMetadata {Id=id,ConfigTableId="9",IsImport=1,IsExport=1,
                WhereSql="yz_project_id=@current_yz_project_id"+(formParent?"":" AND owner_country_id=@parentId")};
            if(formParent)
                catalog.ConfigPageColumns.Add(new(){Id=id+"94",ConfigPageId=id,ConfigColumnId="94",IsShow=1,IsEdit=1,
                    Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
            if(useAccount)page.WhereSql+=" AND "+sourceOwner+"=@"+accountVariable;
            if(aliasPage)
            {
                page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
                page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
            }
            catalog.ConfigPages.Add(page);
            catalog.ConfigPageColumns.Add(new(){Id=id+"92",ConfigPageId=id,ConfigColumnId="92",IsShow=1,IsEdit=1});
            var setting=new PageColumnMetadata {Id=id+"95",ConfigPageId=id,ConfigColumnId="95",IsShow=1,IsEdit=1,
                Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}};
            if(aliasPage||joinedNames=="baseline")
            {
                setting.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"nameField":"alias"}""");
                if(!realtimeSource)catalog.ConfigPageColumns.Add(new(){Id=id+"96",ConfigPageId=id,ConfigColumnId="96",IsShow=1,IsEdit=1});
            }
            catalog.ConfigPageColumns.Add(setting);
        }
        if(explicitCheckbox)
            catalog.ConfigColumns.Single(column=>column.Id=="95").Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
        Published(catalog);

        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(table=>table.Source.Id=="9");
        foreach(var page in owner.Pages)
        {
            var relation=owner.Columns.Single(column=>column.Source.Id=="95");
            var resolution=DatabaseCheckboxCompilation.Resolve(model,owner,page,relation);
            Assert.True(resolution.Definition is not null,resolution.Reason);
            Assert.Equal("201",resolution.Definition!.LogicalTargetPage?.Source.Id);
            Assert.Equal("94",resolution.Definition.SourceParent?.Source.Id);
            Assert.Equal(usesFormParent&&(page.Source.Id=="902"||formParentMode!="mixed")?"94":null,
                resolution.Definition.FormParentField?.Source.Id);
            Assert.Equal(additionalParent.Length>0?2:1,resolution.Definition.Scopes.Count(scope=>scope.Source=="parent"));
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if(realtimeSource)
        {
            // 表级名和简称分别读取，复用实际全局目标页的多条同父条件及账号范围。
            Assert.Empty(DatabaseCheckboxCompilation.Caches(model,owner));
            foreach(var page in owner.Pages)
            {
                var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page));
                var view=NonRedundantReadCompilation.ForPage(model,owner,page);
                Assert.NotNull(checkbox.Names);
                var names=checkbox.Names.Source.ColumnName;
                var read=NonRedundantReadCompilation.CompilePage(model,owner,["id",names],[names],[],
                    view.SingleTargets,view.MultiTargets);
                Assert.Equal(useAccount,read.RequiresAccount);
                const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
                var sql=read.GetType().GetProperty("MySql",hidden)!.GetValue(read)!;
                var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(sql.GetType()
                    .GetProperty("Expressions",hidden)!.GetValue(sql));
                Assert.Contains("active_flag",expressions[names]);
                Assert.Contains("owner_country_id",expressions[names]);
                Assert.Contains(additionalParent=="logical"?"alternate_area_id":"alternate_country_id",expressions[names]);
                var field=page.Source.Id=="902"?"alias":"name";
                if(joinedFields.Contains(field))
                    Assert.Contains("checkbox_parent_label_"+field+"_dictionary",expressions[names]);
                var generated=DatabaseCheckboxRenderer.Service(model,owner,page);
                Assert.Contains("CompileScopedCheckboxLabel",generated);
                Assert.DoesNotContain("entity.SelectedNames=",generated);
            }
            return;
        }
        var bindings=RelationPropagationCompilation.Definitions(RelationPropagationCompilation.DerivedBindings(model)
            .Where(binding=>binding.Foreign.Source.Id=="95").ToArray());
        Assert.Equal(2,bindings.Length);
        Assert.All(bindings,binding=>Assert.Equal("201",binding.CheckboxTargetPageId));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-checkbox-logical-parent-names");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/CheckboxParentLabelConsumerService.g.cs"));
            Assert.Contains("CompileScopedCheckboxLabel",code);
            Assert.Contains("entity.SelectedAlias=",code);
            Assert.Contains("entity.SelectedNames=",code);
            Assert.Contains("names[id].CacheName",code);
            Assert.Contains("names[id].CacheAlias",code);
            Assert.Contains("currentRead:locking",code);
            Assert.Contains(explicitCheckbox?"ApplyJsonArrayHasAnyId":"ApplyJsonArrayHasId",code);
            var list=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/checkbox_parent_label_consumer-list-902.vue"));
            var detail=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/checkbox_parent_label_consumer-detail-902.vue"));
            Assert.Contains("findNameIdSelected95",list);
            Assert.Contains("findNameIdSelected95",detail);
            Assert.Contains("selectedAlias",list);
            Assert.Contains("selectedAlias",detail);
            if(usesFormParent)
            {
                Assert.Contains("String(that.entity.ownerCountryId??'')",detail);
                Assert.Contains("this.$watch(()=>this.entity.ownerCountryId",detail);
                Assert.Contains("parentId:optionParent",detail);
                Assert.Contains("\"formParentField\":\"ownerCountryId\"",list);
                Assert.Contains("submitted.Contains(\"owner_country_id\")",code);
                Assert.Contains("selected.Length==0&&string.IsNullOrWhiteSpace(entity.OwnerCountryId?.ToString(CultureInfo.InvariantCulture))?[]:await DerivedCheckboxRows902_95Async(entity.OwnerCountryId?.ToString(CultureInfo.InvariantCulture)",code);
            }

            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType(ns+".Generated.Services.CheckboxParentLabelConsumerService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            foreach(var id in new[]{"901","902"})
            {
                Assert.NotNull(type.GetMethod("Import"+id+"Async"));
                Assert.NotNull(type.GetMethod("Export"+id+"Async"));
            }
            var candidate=Assert.IsType<NonRedundantReadPlan>(type.GetField("DerivedCheckboxPlan902_95",
                BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null));
            Assert.Equal("string",candidate.OutputTypes["alias"]);
            Assert.Equal("string",candidate.OutputTypes["name"]);
            const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
            var candidateSql=candidate.GetType().GetProperty("MySql",hidden)!.GetValue(candidate)!;
            foreach(var field in joinedFields)
            {
                var expression=Assert.IsType<string>(candidateSql.GetType().GetMethod("Expression",hidden)!.Invoke(candidateSql,[field]));
                var from=Assert.IsType<string>(candidateSql.GetType().GetProperty("From",hidden)!.GetValue(candidateSql));
                Assert.Contains("checkbox_parent_label_"+field+"_dictionary",from);
                Assert.Contains("enabled_flag",from+expression);
                Assert.Contains("/*metarill:nested-current*/",from+expression);
            }
            Assert.Equal(useAccount,candidate.RequiresAccount);
            if(additionalParent.Length>0)
            {
                var sqlPlan=candidate.GetType().GetProperty("MySql",hidden)!.GetValue(candidate)!;
                var scope=Assert.IsType<string>(sqlPlan.GetType().GetProperty("Scope",hidden)!.GetValue(sqlPlan));
                var alternate=Assert.IsType<string>(sqlPlan.GetType().GetMethod("Expression",hidden)!
                    .Invoke(sqlPlan,["alternate_country_id"]));
                Assert.Contains(alternate,scope);
                if(additionalParent=="logical")
                {
                    Assert.StartsWith("CASE WHEN",alternate);
                    Assert.Contains("b.`alternate_area_id`",alternate);
                }
                else Assert.Equal("b.`alternate_country_id`",alternate);
            }
            if(useAccount)
            {
                const long accountId=9007199254740993L;
                const long storeId=9007199254740994L;
                var actor=new RuntimeActor(accountId,"账号",false,catalog.YzProjectId,"5"){StoreId=storeId};
                var bound=candidate.BindAccount(actor);
                Assert.False(bound.RequiresAccount);
                var sqlPlan=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(sqlPlan.GetType()
                    .GetProperty("Constants",hidden)!.GetValue(sqlPlan));
                Assert.Contains<object?>(storeScope?storeId:accountId,constants.Values);
                Assert.DoesNotContain<object?>(storeScope?accountId:storeId,constants.Values);
                if(storeScope)Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(actor with{StoreId=null}));
            }
            var maintenance=assembly.GetTypes().Single(t=>t.Name=="GeneratedRelationMaintenance")
                .GetProperty("Catalog")!.GetValue(null)!;
            var affected=(IReadOnlyList<string>)maintenance.GetType().GetProperty("MixedTargets")!.GetValue(maintenance)!;
            Assert.Contains("checkbox_parent_label_source",affected);
            Assert.Contains("checkbox_parent_label_country",affected);
            Assert.Contains("checkbox_parent_label_area",affected);
            foreach(var field in joinedFields)
                Assert.Contains("checkbox_parent_label_"+field+"_dictionary",affected);
            var plans=(System.Collections.IDictionary)maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance)!;
            var plan=plans["9"]!;
            Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
            var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
            foreach(var name in new[]{"selected_alias","selected_names"})
            {
                var sql=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,[name]));
                Assert.Contains("b.`owner_country_id`",sql);
                Assert.Contains("multi_value.`active_flag`",sql);
                var field=name=="selected_alias"?"alias":"name";
                if(joinedFields.Contains(field))
                {
                    Assert.Contains("checkbox_parent_label_"+field+"_dictionary",sql);
                    Assert.Contains("multi_value.`"+field+"_ref_id`",sql);
                    Assert.Contains("enabled_flag",sql);
                }
                Assert.Contains("CASE WHEN",sql);
                if(additionalParent=="logical")Assert.Contains("multi_value.`alternate_area_id`",sql);
                else if(additionalParent=="physical")Assert.Contains("multi_value.`alternate_country_id`",sql);
                if(useAccount)
                {
                    Assert.Contains($"BINARY CAST(b.`{sourceOwner}` AS CHAR)",sql);
                    Assert.Contains($"BINARY CAST(multi_value.`{targetOwner}` AS CHAR)",sql);
                }
            }
            Assert.False(Assert.IsType<bool>(read.GetType().GetProperty("RequiresAccount",hidden)!.GetValue(read)));
            var package=new ApplicationPackager().Create(catalog,Path.Combine(directory,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);

            var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,bindings);
            if(additionalParent.Length>0)
            {
                // 两个父条件必须绑定同一真实父表，精简目录重新装载时也要拒绝不同角色。
                var publishedTarget=published.ConfigPages.Single(page=>page.Id=="201");
                var where=publishedTarget.WhereSql;
                if(additionalParent=="logical")
                    publishedTarget.WhereSql=where.Replace("alternate_country_id=@parent_id","alternate_area_id=@parent_id",StringComparison.Ordinal);
                else published.ConfigColumns.Single(column=>column.Id=="284").LinkConfigTableId="4";
                Assert.Throws<InvalidOperationException>(()=>
                    Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],bindings));
                publishedTarget.WhereSql=where;
                if(additionalParent=="physical")published.ConfigColumns.Single(column=>column.Id=="284").LinkConfigTableId="3";
            }
            if(useAccount)
            {
                var sourcePage=published.ConfigPages.Single(page=>page.Id=="902");
                var publishedScope=sourcePage.WhereSql;
                sourcePage.WhereSql=publishedScope.Replace(" AND "+sourceOwner+"=@"+accountVariable,"",StringComparison.Ordinal);
                Assert.NotEqual(publishedScope,sourcePage.WhereSql);
                Assert.Throws<InvalidOperationException>(()=>
                    Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],bindings));
                sourcePage.WhereSql=publishedScope;
            }
            if(usesFormParent)
            {
                var savedParent=Assert.Single(published.ConfigPageColumns,field=>field.ConfigPageId=="902"&&field.ConfigColumnId=="94");
                Assert.Equal(1,savedParent.IsEdit);
                published.ConfigPageColumns.Remove(savedParent);
            }
            else published.ConfigPages.Single(page=>page.Id=="902").WhereSql="yz_project_id=@current_yz_project_id";
            Assert.Throws<InvalidOperationException>(()=>
                Metarill.Data.Relations.RelationMaintenanceCatalog.CompileWithDerivedCrossTables(published,[],bindings));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>整数业务名称在原复选中仍输出文本，Excel 与维护使用同一物理字段。</summary>
    [Theory]
    [InlineData(true,false,"int32","list")]
    [InlineData(true,true,"int64","edit")]
    [InlineData(false,false,"int64","list")]
    [InlineData(false,true,"int32","edit")]
    public async Task Integer_checkbox_labels_publish_original_candidate_workbook_and_maintenance(bool nonRedundant,bool automatic,string type,string exportMode)
    {
        var catalog=Published(Catalog(nonRedundant,automatic));
        catalog.ConfigColumns.Single(column=>column.Id=="32").LogicalType=type;
        var pageMetadata=catalog.ConfigPages.Single(page=>page.Id=="201");pageMetadata.IsImport=pageMetadata.IsExport=1;
        pageMetadata.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        var field=catalog.ConfigPageColumns.Single(item=>item.ConfigColumnId=="25");field.IsEdit=field.IsShow=1;
        field.Extra["isDetailShow"]=JsonSerializer.SerializeToElement(1);

        const string ns="Example.IntegerCheckbox";
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");var page=Assert.Single(table.Pages);
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));
        Assert.True(checkbox.IntegerLabel);
        Assert.NotNull(checkbox.Names);
        Assert.Equal(automatic&&!nonRedundant,MultiNameStorageCompilation.IsImplicit(model,checkbox.Names));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        var importer=ImportRenderer.Service(model,table,page);
        var exporter=ExportRenderer.Service(model,table,page);
        if(nonRedundant)
        {
            Assert.Equal("string",NonRedundantReads.Compile(catalog,"2",["target_names"]).OutputTypes["target_names"]);
            Assert.Contains(type=="int32"?"int.TryParse(label":"long.TryParse(label",importer);
            Assert.Contains("row.Name==name",importer);
            Assert.Contains("names[id]?.ToString(CultureInfo.InvariantCulture)",exporter);
        }
        else
        {
            Assert.Contains("DatabaseCheckboxValue.ProjectIds",importer);
            Assert.DoesNotContain("ExportCheckbox201_25Async",exporter);
            Assert.Contains("entity.TargetIds,",exporter);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-integer-checkbox-labels");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");new CSharpGenerator().Generate(catalog,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetTypes().Single(item=>item.Name=="RelationSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));Assert.NotNull(service.GetMethod("Export201Async"));
            var generated=await File.ReadAllTextAsync(Path.Combine(output,"Services/RelationSourceService.g.cs"));
            Assert.Contains("var label=row.Name?.ToString(CultureInfo.InvariantCulture)",generated);
            Assert.Contains("new DatabaseCheckboxOption(id,label,id,label)",generated);
            if(!nonRedundant)
            {
                Assert.Contains("row=>row.Name?.ToString(CultureInfo.InvariantCulture)",generated);
                var maintenance=assembly.GetTypes().Single(item=>item.Name=="GeneratedRelationMaintenance").GetProperty("Catalog")!.GetValue(null)!;
                var plans=(System.Collections.IDictionary)maintenance.GetType().GetProperty("Plans",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(maintenance)!;
                var plan=plans["2"]!;
                Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                Assert.NotNull(plan.GetType().GetProperty("Read")!.GetValue(plan));
            }
            var probe=Path.Combine(NonRedundantApplicationFixture.Root(),"backend/tests/Metarill.Generation.Tests/DatabaseCheckboxVueProbe.mjs");
            var start=new System.Diagnostics.ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
            foreach(var arg in new[]{probe,output,type})start.ArgumentList.Add(arg);
            using var process=System.Diagnostics.Process.Start(start)!;
            var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try{await process.WaitForExitAsync(timeout.Token);}
            catch(Exception error){await SharedSourceBuildGate.StopOwnProcessAsync(process,stdout,stderr,error);throw;}
            Assert.True(process.ExitCode==0,await stdout+await stderr);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>使用包内基础源码构建正式宿主，重复更新只替换归属产物，原复选组件与手写代码保持。</summary>
    [Theory][InlineData(false,false)][InlineData(true,false)][InlineData(true,true)][InlineData(true,false,true)]
    public async Task Full_checkbox_package_builds_and_updates_original_frontend_without_replacing_handwritten_code(bool nonRedundant,bool automatic,bool globalDictionary=false)
    {
        var catalog=Published(Catalog(nonRedundant,automatic));var boundary=Path.Combine(Path.GetTempPath(),"metarill-checkbox-package");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            if(globalDictionary)
            {
                var target=catalog.ConfigTables.Single(table=>table.Id=="3");
                target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                var source=catalog.ConfigTables.Single(table=>table.Id=="2");
                var field=catalog.ConfigColumns.Single(column=>column.Id=="25");
                var proof=GlobalMultipleRelationTarget.Require(catalog,source,field,target);
                Assert.Equal("301",proof.Page.Id);
                Assert.True(proof.UsesPhysicalParentPage);
                Assert.Equal("yz_project_id=@current_yz_project_id AND parent_id=@parentId",proof.Page.WhereSql);
            }
            var model=GenerationModel.Create(catalog,"Example.CheckboxApplication");Assert.Empty(GenerationCapabilityAudit.Collect(model));var package=new ApplicationPackager().Create(catalog,output,model.Namespace,NonRedundantApplicationFixture.Root());Assert.True(package.FrontendIncluded);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            const string component="uni_modules/uni-data-checkbox/components/uni-data-checkbox/uni-data-checkbox.vue";Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(NonRedundantApplicationFixture.Root(),"frontend/metarill_uni_admin",component)),await File.ReadAllBytesAsync(Path.Combine(output,"frontend",component)));
            using var profile=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/generation-capabilities.json")));var subset=Assert.Single(profile.RootElement.GetProperty("supportedControlSubsets").EnumerateArray());Assert.Equal("MultiCheckBoxDatabase",subset.GetProperty("controlKind").GetString());Assert.Equal(5000,subset.GetProperty("maximumItems").GetInt32());Assert.Equal(!nonRedundant,subset.GetProperty("renamePropagationSupported").GetBoolean());
            var hand=Path.Combine(output,"backend/generated/Services/RelationSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 通用复选包手写业务保留。\n");var bytes=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(catalog,candidate,model.Namespace,NonRedundantApplicationFixture.Root());var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>未证明目标、隐藏坏条件及跨项目发布不能借原UI外壳通过Full门禁。</summary>
    [Theory][InlineData("unpublishedGlobalPage")][InlineData("derivedName")][InlineData("targetRealm")][InlineData("hiddenInvalid")][InlineData("provider")][InlineData("kindOverlay")]
    public async Task Full_checkbox_rejects_unproven_or_unpublished_declarations_before_output(string kind)
    {
        var catalog=Published(Catalog());var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(kind=="unpublishedGlobalPage")
        {
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            source.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("9999");
        }
        if(kind=="derivedName")catalog.ConfigColumns.Single(column=>column.Id=="32").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        if(kind=="targetRealm")catalog.ConfigTables.Single(table=>table.Id=="3").YzProjectId="";
        if(kind=="hiddenInvalid"){source.ControlDetail="头;头;password=@actor;id desc";catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="25");}
        if(kind=="provider")catalog.DatabaseProvider="postgresql";
        if(kind=="kindOverlay")catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["controlKind"]=JsonSerializer.SerializeToElement("List");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-checkbox-reject");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try{Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(catalog,output,"Example.RejectedCheckbox",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));}finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>生成业务页的两个父字段都必须在写入口和名称读取中保持。</summary>
    private static ColumnMetadata AddCompoundCheckboxSource(MetadataCatalog catalog,string mode,PageMetadata page)
    {
        var field=new ColumnMetadata{Id="2993",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="backup_parent_id",
            LogicalType=mode=="compound-owner-numeric"?"int64":"string",LinkConfigTableId="1"};
        catalog.ConfigColumns.Add(field);
        page.WhereSql+=" AND backup_parent_id=@parentId";
        return field;
    }

    /// <summary>原保存和导出共用一致性校验，保存也不能被对象钩子改写来源父值。</summary>
    private static void AssertCompoundSourceParentScope(string code,ColumnMetadata second)
    {
        Assert.Contains("复选的来源父字段必须属于同一父记录",code);
        Assert.Contains("当前数据库复选来源页要求规范正整数父键",code);
        var parent="long.Parse(parentId!, CultureInfo.InvariantCulture)";
        if(second.LogicalType=="string")
        {
            parent+=".ToString(CultureInfo.InvariantCulture)";
            Assert.Contains("""ApplyTextParent(query,session,"backup_parent_id",parentId!)""",code);
        }
        Assert.Contains($"if(entity.BackupParentId!={parent})",code);
    }

    /// <summary>实际发布页两个物理外键同时限定同一父记录。</summary>
    private static ColumnMetadata AddCompoundCheckboxTarget(MetadataCatalog catalog)
    {
        var column=new ColumnMetadata{Id="3993",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
            ColumnName="review_parent_id",LogicalType="string",LinkConfigTableId="1"};
        catalog.ConfigColumns.Add(column);
        catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql+=" AND review_parent_id=@parentId";
        return column;
    }

    /// <summary>回显与名称筛选兼用实际发布页的第二个父字段。</summary>
    private static void AssertCompoundTargetNameScope(Type service)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var plan=Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
        var read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
        var predicate=Assert.Single(Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(read.GetType()
            .GetProperty("ArrayNamePredicates",hidden)!.GetValue(read))).Value;
        Assert.Contains("BINARY CAST(b.`parent_id` AS CHAR)",predicate);
        Assert.Contains("BINARY CAST(multi_value.`review_parent_id` AS CHAR)",predicate);
    }

    /// <summary>两个真实父表即便主键相等，也不能用一个父参数合并。</summary>
    private static void AssertRejectsDifferentCheckboxParent(MetadataCatalog catalog,string ns,
        ColumnMetadata? second=null,string otherParent="2")
    {
        second??=catalog.ConfigColumns.Single(column=>column.Id=="3993");
        second.LinkConfigTableId=otherParent;
        try
        {
            var model=GenerationModel.Create(catalog,ns);
            var table=model.Tables.Single(item=>item.Source.Id=="2");
            var relation=table.Columns.Single(item=>item.Source.Id=="25");
            Assert.Null(DatabaseCheckboxCompilation.Resolve(model,table,table.Pages.Single(page=>page.Source.Id=="201"),relation).Definition);
        }
        finally { second.LinkConfigTableId="1"; }
    }

    /// <summary>用同一真实父表的文本外键校验混合存储，保留原路由和控件。</summary>
    private static void SetTextParents(MetadataCatalog catalog,string textParents)
    {
        if(textParents is "text-source" or "text-both")catalog.ConfigColumns.Single(column=>column.Id=="26").LogicalType="string";
        if(textParents is "text-target" or "text-both")catalog.ConfigColumns.Single(column=>column.Id=="36").LogicalType="string";
    }

    /// <summary>发布测试使用明确的同项目表、字段、页面及菜单后台，绝不借空归属模拟正式包。</summary>
    private static MetadataCatalog Published(MetadataCatalog catalog)
    {
        foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns).Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))record.YzProjectId=catalog.YzProjectId;
        catalog.YzAdminTypes.Add(new(){Id="5",YzProjectId=catalog.YzProjectId,Name="复选后台"});foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="5";
        catalog.ConfigMenus.Add(new(){Id="9001",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Name="复选关系",Kind="GENERATED_PAGE",ConfigPageId="201"});return catalog;
    }
    /// <summary>缺少真实项目列或错误范围类型在静态模型阶段拒绝，不产出会宽读或无法编译的候选。</summary>
    [Theory][InlineData("sourceProject")][InlineData("targetProjectCache")][InlineData("parentProjectCache")][InlineData("boolParentScope")]
    public void Checkbox_requires_real_record_identity_and_typed_scope_before_rendering(string kind)
    {
        var catalog=Catalog(false);var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(kind=="sourceProject"){catalog.ConfigColumns.Single(column=>column.Id=="23").ColumnName="project_unknown";catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="parent_id=@parentId";}
        if(kind=="targetProjectCache")catalog.ConfigColumns.Single(column=>column.Id=="33").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        if(kind=="parentProjectCache")catalog.ConfigColumns.Single(column=>column.Id=="13").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        if(kind=="boolParentScope"){catalog.ConfigColumns.Single(column=>column.Id=="36").LogicalType="bool";catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="yz_project_id=@current_yz_project_id";}
        var model=GenerationModel.Create(catalog,"Example.CheckboxIdentity");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);var result=DatabaseCheckboxCompilation.Resolve(model,table,page,table.Columns.Single(column=>column.Source.Id==source.Id));Assert.Null(result.Definition);Assert.NotNull(result.Reason);
    }
    /// <summary>原多选模型仅换回数据库复选定义，页面布局及既有父范围保持。</summary>
    internal static MetadataCatalog Catalog(bool nonRedundant=true,bool automatic=false,string prefix="relation")
    {
        var catalog=GeneratedMultiSelectContractTests.Catalog(prefix);var source=catalog.ConfigColumns.Single(column=>column.Id=="25");source.ControlKind="MultiCheckBoxDatabase";source.ControlDetail="旧第一段;旧第二段;parent_id=@parentId;name desc";
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        if(nonRedundant){catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;var name=catalog.ConfigColumns.Single(column=>column.Id=="27");name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("target.name");}
        if(automatic){catalog.ConfigColumns.RemoveAll(column=>column.Id=="27");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");}
        return catalog;
    }
}
