using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>全局共享R0的五种来源父范围由同一目录证明，不借用未经验证的独立全局父表。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalSharedParentGenerationTests
{
    /// <summary>全部有效位置与四键、短控件、有无项目列共176目录，逐页校验逻辑与混合物理父字段。</summary>
    [Theory][InlineData("string","string",false)][InlineData("string","int64",false)][InlineData("int64","string",false)][InlineData("int64","int64",false)]
    [InlineData("string","string",true)][InlineData("string","int64",true)][InlineData("int64","string",true)][InlineData("int64","int64",true)]
    public void Global_shared_parent_catalogs_prove_all_five_parent_pages(string type,string parent,bool shorter)
    {
        for(var mask=1;mask<=15;mask++){if(shorter&&(mask&4)!=0)continue;foreach(var noProject in new[]{false,true})
        {
            var c=Catalog("global_parent",type,parent,shorter,mask,noProject);var before=JsonSerializer.Serialize(c);var m=GenerationModel.Create(c,"Example.GlobalSharedParent");var t=m.Tables.Single(table=>table.Source.Id=="2");foreach(var page in t.Pages){var group=SharedCrossTableCompilation.ForPage(m,t,page);Assert.Empty(group.Gaps);Assert.Equal(2,Assert.Single(group.Groups).Plans.Count);if(page.Source.Id=="201")continue;Assert.True(NonRedundantCrossParentCompilation.Enabled(m,t,page));Assert.NotEmpty(NonRedundantSelfTreeSubset.ParentTables(m,t,page));}
            Assert.Empty(GenerationCapabilityAudit.Collect(m));Assert.Equal(before,JsonSerializer.Serialize(c));
        }}
    }
    [Fact]
    public Task Full_global_source_with_mixed_parent_builds_with_original_vue() =>
        BuildGlobalParentPackage("string", "int64", false, 1, true, false, globalSource: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Full_global_source_with_independent_mixed_parent_builds_with_original_vue(bool dependentList) =>
        BuildGlobalParentPackage("string", "int64", false, 1, true, false, globalSource: true, independent: true,
            dependentList: dependentList);

    /// <summary>实际完整包保留原主子页、文件控件、partial及原parentId传输与共享清理。</summary>
    [Theory][InlineData("string","string",false,1,false,false)][InlineData("string","int64",true,2,true,true)][InlineData("int64","string",false,8,true,false)][InlineData("int64","int64",false,15,true,true)]
    public Task Full_global_parent_packages_build_with_original_vue(string type,string parent,bool shorter,int mask,bool noProject,bool physicalDelete) =>
        BuildGlobalParentPackage(type, parent, shorter, mask, noProject, physicalDelete);

    private static async Task BuildGlobalParentPackage(string type,string parent,bool shorter,int mask,bool noProject,bool physicalDelete,
        bool globalSource = false, bool independent = false, bool dependentList = false)
    {
        var c=Catalog("shared_parent",type,parent,shorter,mask,noProject,true,physicalDelete);
        if (independent) UseIndependentCrossPath(c);
        if (dependentList)
        {
            AddMixedParentUpper(c, "int64");
            AddMixedParentForm(c);
        }
        if (globalSource)
            c.ConfigTables.Single(table => table.Id == "2").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        var root=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-shared-parent");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"app");try
        {
            new ApplicationPackager().Create(c,output,"Example.GlobalParentFull",root);var hand=Path.Combine(output,"backend/generated/Services/SharedParentSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 全局共享主子父范围手写业务。\n");var bytes=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(c,candidate,"Example.GlobalParentFull",root);var updater=new LocalGenerationUpdater();var operations=new[]{"generate-project-config","sync-runtime","generate-all-page"};var plan=updater.Preview(output,candidate,operations);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));var repeated=updater.Preview(output,candidate,operations);Assert.Equal("unchanged",updater.Apply(repeated,repeated.PlanSha256).Status);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);foreach(var name in new[]{"yzp-cascade-tree","yzp-file-library"})Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin/components/"+name+"/"+name+".vue")),File.ReadAllBytes(Path.Combine(output,"frontend/components/"+name+"/"+name+".vue")));
            string[] probes = independent ? ["SharedCrossFilesVueProbe.mjs"] :
                ["SharedCrossParentVueProbe.mjs", "SharedCrossFilesVueProbe.mjs"];
            foreach (var script in probes)
            {
                var probe = NonRedundantApplicationFixture.Start("node", output);
                probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(), script));
                probe.ArgumentList.Add(Path.Combine(output, "frontend"));
                if (script == "SharedCrossParentVueProbe.mjs") probe.ArgumentList.Add(shorter.ToString().ToLowerInvariant());
                if (independent) probe.ArgumentList.Add("independent");
                if (dependentList) probe.ArgumentList.Add("dependent-list");
                await NonRedundantApplicationFixture.RunAsync(probe);
            }
        }finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>同项目发布的全局来源页以同一个实际父层限定逻辑字段及原全局下拉。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, true, true)]
    public void Project_bound_global_source_shares_the_logical_parent_with_its_global_list(bool noProject, bool independent = false,
        bool controlUpper = false, bool sourceForm = false)
    {
        var catalog = Catalog("shared_parent", "string", "int64", false, 1, noProject, files: true);
        if (independent) UseIndependentCrossPath(catalog);
        if (controlUpper) AddMixedParentUpper(catalog, noProject ? "int64" : "string");
        if (sourceForm) AddMixedParentForm(catalog);
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        var model = GenerationModel.Create(catalog, "Example.GlobalSourceSharedParent");
        var table = model.Tables.Single(item => item.Source.Id == source.Id);
        var page = table.Pages.Single(item => item.Source.Id == "206");
        var list = table.Columns.Single(column => column.Source.Id == "91");
        var logical = table.Columns.Single(column => column.Source.ColumnName == "country_id");

        var fromList = Assert.Single(SharedGlobalParentCompilation.ForColumn(model, table, page, list));
        var fromPath = Assert.Single(SharedGlobalParentCompilation.ForColumn(model, table, page, logical));
        Assert.Equal(!independent, fromList.Shared);
        Assert.Equal(controlUpper, fromList.HasControlUpper);
        if (controlUpper || sourceForm)
        {
            var relation = Assert.Single(RelationCompilation.ForPage(model, page), relation => relation.SourceColumn == list);
            Assert.Equal(controlUpper ? "3971" : null, relation.ControlParentPageId);
            Assert.Equal(sourceForm, relation.Conditions?.Forms.Count > 0);
            if (controlUpper)
                Assert.Equal("entryDivisionId", ControlRenderer.RelationContext(page, relation, false).TargetParentField);
        }
        Assert.Equal(fromPath.Level.Page.Source.Id, fromList.Level.Page.Source.Id);
        Assert.Equal(fromPath.Level.Name.Source.Id, fromList.Level.Name.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
    }

    /// <summary>全局来源的混合下拉不能借用本页未绑定的项目或共同层。</summary>
    [Theory]
    [InlineData("yz_project_id=@current_yz_project_id AND ")]
    [InlineData("country_id=@parent_id AND ")]
    public void Global_source_mixed_parent_requires_the_current_project_and_shared_level(string condition)
    {
        var catalog = Catalog("shared_parent", "string", "int64", false, 1, true, files: true);
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "206");
        Assert.Contains(condition, sourcePage.WhereSql);
        sourcePage.WhereSql = sourcePage.WhereSql.Replace(" AND " + condition, " AND ", StringComparison.Ordinal);
        if (sourcePage.WhereSql.StartsWith(condition, StringComparison.Ordinal)) sourcePage.WhereSql = sourcePage.WhereSql[condition.Length..];
        var model = GenerationModel.Create(catalog, "Example.UnpublishedGlobalSource");
        var table = model.Tables.Single(item => item.Source.Id == source.Id);
        var page = table.Pages.Single(item => item.Source.Id == sourcePage.Id);
        var list = table.Columns.Single(column => column.Source.Id == "91");

        Assert.Throws<NotSupportedException>(() => SharedGlobalParentCompilation.ForColumn(model, table, page, list));
    }

    /// <summary>全局共享父页的显示分隔符和附件范围使用同一份已证明层级。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Global_file_parent_allows_page_specific_display_joiner(bool redundant)
    {
        var catalog = redundant
            ? SharedRedundantParentGenerationTests.Catalog("shared_parent", "string", "int64", false, 1, true, true)
            : Catalog("shared_parent", "string", "int64", false, 1, true, true);
        var control = catalog.ConfigColumns.Single(column => column.Id == "80");
        var field = catalog.ConfigPageColumns.Single(column => column.ConfigPageId == "202" && column.ConfigColumnId == control.Id);
        var detail = JsonNode.Parse(control.ControlDetail)!.AsObject();
        detail["displayJoiner"] = " > ";
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail.ToJsonString());

        var model = GenerationModel.Create(catalog, "Example.GlobalFileParent");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = table.Pages.Single(item => item.Source.Id == "202");
        var source = table.Columns.Single(item => item.Source.Id == control.Id);
        Assert.Equal(" > ", CrossTableReadCompilation.Resolve(model, table, page, source).Definition!.Joiner);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
    }

    /// <summary>独立级联和物理下拉使用同一发布父页，附件也沿实际逻辑祖先取父范围。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false, true)]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, false, false, true, "linked")]
    [InlineData(true, true, true, true, false, "control")]
    [InlineData(true, true, false, false, true, "linked", true)]
    [InlineData(false, true, true, true, false, "control", true)]
    public async Task Independent_cross_path_and_stored_foreign_key_share_the_published_parent(bool noProject, bool controlCondition,
        bool sourceForm = false, bool controlUpper = false, bool secondPhysical = false, string legacyParentPage = "",
        bool selectionPage = false)
    {
        var catalog = Catalog("shared_parent", "int64", "int64", false, 1, noProject, files: true);
        UseIndependentCrossPath(catalog);
        if (controlCondition)
        {
            catalog.ConfigColumns.Add(new() { Id = "390", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
                ColumnName = "store_id", LogicalType = "int64" });
            catalog.ConfigColumns.Single(column => column.Id == "91").ControlDetail =
                """{"tableId":"3","nameField":"name","whereSql":"name<>'隐藏' AND store_id=@current_store_id"}""";
        }
        if (sourceForm)
        {
            catalog.ConfigColumns.AddRange([
                new() { Id = "391", ConfigTableId = "2", YzProjectId = catalog.YzProjectId, ColumnName = "entry_zone", LogicalType = "int64" },
                new() { Id = "392", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "zone_id", LogicalType = "int64" }]);
            // 表级下拉配置也用于同表其他页面，在各实际使用页开放同一来源字段。
            foreach (var sourcePage in catalog.ConfigPages.Where(page => page.ConfigTableId == "2"))
                catalog.ConfigPageColumns.Add(new() { Id = sourcePage.Id + "391", ConfigPageId = sourcePage.Id, ConfigColumnId = "391",
                    YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 });
            catalog.ConfigColumns.Single(column => column.Id == "91").ControlDetail =
                """{"tableId":"3","nameField":"name","whereSql":"name<>'隐藏' AND store_id=@current_store_id AND zone_id=@formParameters.entryZone"}""";
        }
        if (controlUpper) AddMixedParentUpper(catalog, noProject ? "int64" : "string");
        if (secondPhysical) AddSecondMixedParent(catalog);
        if (legacyParentPage.Length > 0)
        {
            foreach (var foreign in catalog.ConfigColumns.Where(column => column.Id is "91" or "396"))
            {
                var detail = JsonNode.Parse(foreign.ControlDetail)!.AsObject();
                foreign.LinkConfigTableId = "";
                detail.Remove("tableId");
                if (legacyParentPage == "control")
                {
                    detail["pageId"] = "301";
                    foreign.Extra.Remove("linkConfigPageId");
                }
                foreign.ControlDetail = detail.ToJsonString();
            }
        }
        var derivedReadOnly = legacyParentPage == "control" && !selectionPage;
        if (derivedReadOnly)
        {
            var recordPage = catalog.ConfigPages.Single(item => item.Id == "206");
            recordPage.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("countryId > 0");
            recordPage.Extra["isUpdate"] = JsonSerializer.SerializeToElement(1);
        }
        var embeddedChild = legacyParentPage.Length > 0 && !selectionPage;
        var childOpenType = legacyParentPage == "linked" ? 1 : 2;
        if (embeddedChild)
        {
            // 两种旧关联声明都通过同一个父详情传递实际父主键。
            var parent = catalog.ConfigPages.Single(item => item.Id == "301");
            parent.IsSave = 1;
            catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new
            {
                id = "9011", parentConfigPageId = parent.Id, childConfigPageId = "206",
                childPageOpenType = childOpenType, yzProjectId = catalog.YzProjectId
            }));
        }
        if (selectionPage)
        {
            var selection = catalog.ConfigPages.Single(item => item.Id == "206");
            selection.Extra["type"] = JsonSerializer.SerializeToElement(2);
            if (sourceForm)
            {
                // 固定数据条件启用单独回执，记录允许离开该条件但仍须属于原父级。
                catalog.ConfigColumns.Add(new() { Id = "395", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
                    ColumnName = "receipt_ready", LogicalType = "bool" });
                selection.WhereSql += " AND receipt_ready=1";
            }
        }
        const string projectNamespace = "Example.IndependentPublishedParent";
        var model = GenerationModel.Create(catalog, projectNamespace);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = source.Pages.Single(page => page.Source.Id == "206");
        var physical = page.Scopes.Single(scope => scope.Column.Source.Id == "91").Column;
        var path = Assert.Single(SharedGlobalParentCompilation.ForColumn(model, source, page, physical));
        Assert.False(path.Shared);
        Assert.Equal("301", path.Level.Page.Source.Id);
        Assert.Equal(controlUpper, path.HasControlUpper);
        if (controlUpper)
        {
            var relation = Assert.Single(RelationCompilation.ForPage(model, page), relation => relation.SourceColumn == physical);
            Assert.Equal("3971", relation.ControlParentPageId);
            Assert.Equal("entryDivisionId", ControlRenderer.RelationContext(page, relation, false).TargetParentField);
            Assert.DoesNotContain("@parentId", path.ControlCondition!.Definition);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-independent-published-parent");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), projectNamespace);
            if (controlCondition)
            {
                var code = await File.ReadAllTextAsync(Path.Combine(directory, "generated/Services/SharedParentSourceService.g.cs"));
                Assert.Contains("SharedGlobalParentCondition206_91.BindAccount(actor)", code);
                Assert.Contains($"CrossScope206_{path.Read.Source.Source.Id}_0(actor,false)", code);
                Assert.Contains("@current_store_id", code);
                var candidateParent = GeneratedBody(code, "private async Task ValidateOptionsSourceParents206Async(");
                Assert.Contains("SharedGlobalParentCondition206_91.BindAccount(actor)", candidateParent);
                Assert.Contains("false?parentQuery.ForUpdate()", candidateParent);
                var writeParent = GeneratedBody(code, $"private async Task<ISelect<{path.Level.Target.EntityType}>> OptionsScope206_91Async(");
                Assert.Contains("SharedGlobalParentCondition206_91.BindAccount(actor)", writeParent);
                Assert.Contains("locking?parentQuery.ForUpdate()", writeParent);
                if (secondPhysical)
                {
                    Assert.Contains("SharedGlobalParentCondition206_396.BindAccount(actor)", candidateParent);
                    Assert.Contains("SharedGlobalParentCondition206_396.BindAccount(actor)", writeParent);
                }
                if (legacyParentPage.Length > 0)
                {
                    Assert.Equal("", physical.Source.LinkConfigTableId);
                    Assert.Contains("mutationScopeValues[\"owner_country_id\"]", code);
                    Assert.Contains("[\"owner_country_id\"] = entity.OwnerCountryId", code);
                }
                if (sourceForm)
                {
                    Assert.DoesNotContain("formParameters.entryZone", path.ControlCondition!.Definition);
                    Assert.Contains("submitted.Contains(\"entry_zone\")", code);
                    Assert.Contains("[\"formParameters.entryZone\"] = entity.EntryZone", code);
                    Assert.Contains("ReadOptionsForm206_91", code);
                }
                if (controlUpper)
                {
                    Assert.Contains("OptionsGlobalParent206_91", code);
                    Assert.Contains("submitted.Contains(\"entry_division_id\")", code);
                    Assert.Contains("entity.EntryDivisionId", code);
                }
                if (!selectionPage && legacyParentPage.Length > 0)
                {
                    const string writeCheck = "await ValidateParents206Async(parentId,actor,cancellationToken);";
                    const string readCheck = "await ValidateParents206Async(parentId,actor,cancellationToken,locking:false);";
                    var agent = GeneratedBody(code, " ReadAgentRecord206Async(");
                    Assert.Matches("operation is not \\(\"update\" or \"delete\" or \"copy\"\\)", agent);
                    Assert.DoesNotContain("if(operation==\"copy\")", agent);
                    var authorized = agent.IndexOf("RequirePagePermission(\"206\",operation)", StringComparison.Ordinal);
                    var snapshot = agent.IndexOf("InReadSnapshotAsync", StringComparison.Ordinal);
                    var parentCheck = agent.IndexOf(readCheck, StringComparison.Ordinal);
                    var childRead = agent.IndexOf(derivedReadOnly ? "ReadRuleRecord206CoreAsync(" : "Scope206(", StringComparison.Ordinal);
                    Assert.True(authorized >= 0 && authorized < snapshot && snapshot < parentCheck && parentCheck < childRead);

                    var updateEntry = $"private Task<{page.Name}Vo> Update206CoreAsync(";
                    var update = GeneratedBody(code, code.Contains(updateEntry, StringComparison.Ordinal)
                        ? updateEntry : $"public Task<{page.Name}Vo> Update206Async(");
                    var delete = GeneratedBody(code, "private Task<bool> Delete206InTransactionAsync(");
                    foreach (var write in new[] { update, delete })
                    {
                        var lockParent = write.IndexOf(writeCheck, StringComparison.Ordinal);
                        Assert.True(lockParent >= 0 && lockParent < write.IndexOf("var entity = await", StringComparison.Ordinal));
                    }
                    var count = GeneratedBody(code, "Task<long> Count206Async(");
                    Assert.Contains("InReadSnapshotAsync", count);
                    Assert.Contains("await ValidateParents206Async(request.ParentId,actor,cancellationToken,locking:false)", count);
                    var validation = GeneratedBody(code, "private async Task ValidateParents206Async(");
                    Assert.Contains("locking?parentQuery.ForUpdate()", validation);
                    Assert.Contains("TryExistingPathByKeyAsync(", validation);
                    Assert.Contains("new global::Metarill.Core.Contracts.RecordParentScopeException(\"跨表级联节点不存在", validation);
                    Assert.Contains("new global::Metarill.Core.Contracts.RecordParentScopeException(\"父记录不在当前下拉条件范围", validation);
                    Assert.Contains("SharedGlobalParentCondition206_91.BindAccount(actor)", validation);
                    if (secondPhysical)
                        Assert.Contains("SharedGlobalParentCondition206_396.BindAccount(actor)", validation);
                }
                if (selectionPage)
                {
                    var validation = GeneratedBody(code, "private async Task ValidateSelectionParents206Async(");
                    var checks = validation;
                    if (validation.Contains("await ValidateParents206Async", StringComparison.Ordinal))
                    {
                        Assert.Contains("await ValidateParents206Async(parentId,actor,cancellationToken,locking:false)", validation);
                        checks = GeneratedBody(code, "private async Task ValidateParents206Async(");
                    }
                    else
                        Assert.Contains("false?parentQuery.ForUpdate()", validation);
                    Assert.Contains("SharedGlobalParentCondition206_91.BindAccount(actor)", checks);
                    Assert.DoesNotContain($"session.Select<{path.Level.Target.EntityType}>()", validation);
                    if (secondPhysical)
                        Assert.Contains("SharedGlobalParentCondition206_396.BindAccount(actor)", checks);
                    var selected = GeneratedBody(code, $"> SelectionSelected206Async(");
                    Assert.Contains("InReadSnapshotAsync", selected);
                    Assert.Contains("await ValidateSelectionParents206Async(request.ParentId", selected);
                    Assert.Contains("selectedRows.Count!=selected.Length", selected);
                    var list = GeneratedBody(code, "> Page206Async(PageRequest request,RuntimeActor actor,");
                    Assert.Contains("InReadSnapshotAsync", list);
                    Assert.Contains("await ValidateSelectionParents206Async(request.ParentId", list);
                    var count = GeneratedBody(code, "Task<long> Count206Async(");
                    Assert.Contains("await ValidateSelectionParents206Async(request.ParentId", count);
                    var detail = GeneratedBody(code, $"private async Task<{page.Name}Vo?> ReadDetail206Async(");
                    Assert.Contains("if(currentRead) await ValidateParents206Async(parentId,actor,cancellationToken);", detail);
                    Assert.Contains("else await ValidateSelectionParents206Async(parentId,actor,cancellationToken);", detail);
                    Assert.Contains("currentRead:currentRead", detail);
                    var writeParentCheck = GeneratedBody(code, "private async Task ValidateParents206Async(");
                    Assert.Contains("bool locking=true", writeParentCheck);
                    Assert.Contains("locking?parentQuery.ForUpdate()", writeParentCheck);
                    if (sourceForm)
                    {
                        var receipt = GeneratedBody(code, $"private async Task<{page.Name}Vo?> MutationResult206Async(");
                        var parentCheck = receipt.IndexOf("await ValidateParents206Async(parentId,actor,cancellationToken);", StringComparison.Ordinal);
                        Assert.True(parentCheck >= 0 && parentCheck < receipt.IndexOf(".KeyRowsAsync", StringComparison.Ordinal));
                        Assert.Contains("currentRead:true", receipt);
                        Assert.DoesNotContain("receipt_ready", receipt);
                        Assert.Contains("return await MutationResult206Async(entity.Id,parentId,actor,cancellationToken)", code);
                    }
                    else
                        Assert.Contains("return await ReadDetail206Async(entity.Id,parentId,actor,cancellationToken,true)", code);
                }
            }
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(projectNamespace + ".Generated.Services.SharedParentSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var package = new ApplicationPackager().Create(catalog, Path.Combine(directory, "app"), projectNamespace,
                NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            if (embeddedChild)
            {
                var detail = await File.ReadAllTextAsync(Path.Combine(directory, "app/frontend/pages/yzp/shared_parent_country-detail-301.vue"));
                Assert.Contains("shared_parent_source-list-206.vue", detail);
                Assert.Contains("ref='ChildList9011'", detail);
                Assert.Contains(":parent_id='id'", detail);
                Assert.Contains(":parentReadOnlyCondition='readOnlyCondition'", detail);
                Assert.Contains(":parent_page_sn='page_sn'", detail);
                Assert.Contains($":child_page_open_type='{childOpenType}'", detail);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>只检查指定生成入口，避免由同文件其它调用点补足断言。</summary>
    private static string GeneratedBody(string code, string signature)
    {
        var start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        var end = code.IndexOf("\n    ///", start, StringComparison.Ordinal);
        Assert.True(end > start, signature);
        return code[start..end];
    }

    /// <summary>同一发布父页的第二个实际外键有独立下拉条件，不能按字典去重。</summary>
    private static void AddSecondMixedParent(MetadataCatalog catalog)
    {
        var page = catalog.ConfigPages.Single(item => item.Id == "206");
        page.WhereSql += " AND billing_country_id=@parent_id";
        catalog.ConfigColumns.Add(new() { Id = "396", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
            ColumnName = "billing_country_id", LogicalType = "int64", LinkConfigTableId = "3", ControlKind = "List",
            ControlDetail = """{"tableId":"3","nameField":"name","whereSql":"name<>'归档'"}""",
            Extra = new() { ["linkConfigPageId"] = JsonSerializer.SerializeToElement("301") } });
        catalog.ConfigPageColumns.Add(new() { Id = "206396", ConfigPageId = "206", ConfigColumnId = "396",
            YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 });
    }

    /// <summary>为混合父级页绑定已开放的表单标量，同时保留该页下拉的其它条件。</summary>
    internal static void AddMixedParentForm(MetadataCatalog catalog)
    {
        var project = catalog.YzProjectId;
        catalog.ConfigColumns.AddRange([
            new() { Id = "391", ConfigTableId = "2", YzProjectId = project, ColumnName = "entry_zone", LogicalType = "int64",
                Extra = new() { ["isAutoPostBack"] = JsonSerializer.SerializeToElement(1) } },
            new() { Id = "392", ConfigTableId = "3", YzProjectId = project, ColumnName = "zone_id", LogicalType = "int64" }]);
        catalog.ConfigPageColumns.Add(new() { Id = "206391", ConfigPageId = "206", ConfigColumnId = "391",
            YzProjectId = project, IsShow = 1, IsEdit = 1 });
        var link = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "206" && field.ConfigColumnId == "91");
        var detail = link.Extra.TryGetValue("controlDetail", out var overlay)
            ? JsonNode.Parse(overlay.ToString())!.AsObject()
            : new JsonObject();
        var list = catalog.ConfigColumns.Single(column => column.Id == "91");
        list.Extra["isAutoPostBackQuery"] = JsonSerializer.SerializeToElement(1);
        var where = detail["whereSql"]?.GetValue<string>() ??
            JsonNode.Parse(list.ControlDetail)!["whereSql"]?.GetValue<string>();
        detail["whereSql"] = string.IsNullOrWhiteSpace(where) ? "zone_id=@formParameters.entryZone" :
            where + " AND zone_id=@formParameters.entryZone";
        link.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail);
    }

    /// <summary>额外上级使用独立字典和来源外键，只有混合父级页叠加该条件。</summary>
    internal static void AddMixedParentUpper(MetadataCatalog catalog, string type)
    {
        var project = catalog.YzProjectId;
        const string definition = """{"tableId":"397","pageId":"3971","nameField":"name"}""";
        catalog.ConfigTables.Add(new() { Id = "397", YzProjectId = project, TableName = "shared_parent_division",
            IsRongyu = 1, Extra = new() { ["scopeKind"] = JsonSerializer.SerializeToElement("global") } });
        catalog.ConfigColumns.AddRange([
            new() { Id = "3970", ConfigTableId = "397", YzProjectId = project, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "3972", ConfigTableId = "397", YzProjectId = project, ColumnName = "name", LogicalType = "string" },
            new() { Id = "3973", ConfigTableId = "397", YzProjectId = project, ColumnName = "enabled", LogicalType = "bool" },
            new() { Id = "398", ConfigTableId = "2", YzProjectId = project, ColumnName = "entry_division_id", LogicalType = type,
                LinkConfigTableId = "397", ControlKind = "List", ControlDetail = definition },
            new() { Id = "399", ConfigTableId = "3", YzProjectId = project, ColumnName = "division_id", LogicalType = type,
                LinkConfigTableId = "397", Extra = new() { ["linkConfigPageId"] = JsonSerializer.SerializeToElement("3971") } }]);
        var page = catalog.ConfigPages.Single(item => item.Id == "206");
        catalog.ConfigPages.Add(new() { Id = "3971", ConfigTableId = "397", YzProjectId = project, YzAdminTypeId = page.YzAdminTypeId,
            WhereSql = "enabled=1" });
        catalog.ConfigPageColumns.AddRange([
            new() { Id = "39713972", ConfigPageId = "3971", ConfigColumnId = "3972", YzProjectId = project, IsShow = 1 },
            new() { Id = "206398", ConfigPageId = "206", ConfigColumnId = "398", YzProjectId = project, IsShow = 1, IsEdit = 1 }]);
        var filter = JsonNode.Parse(catalog.ConfigColumns.Single(column => column.Id == "91").ControlDetail)!["whereSql"]?.GetValue<string>();
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "206" && field.ConfigColumnId == "91")
            .Extra["controlDetail"] = JsonSerializer.SerializeToElement(new
            {
                whereSql = string.IsNullOrWhiteSpace(filter) ? "division_id=@parentId" : filter + " AND division_id=@parentId"
            });
    }

    /// <summary>同一已发布的全局R0名称层可作业务及附件的独立或共享逻辑父，实际父键仍由稀疏路径取得。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,true,false)]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    [InlineData(true,false,false,true)]
    [InlineData(true,true,false,true)]
    [InlineData(true,false,false,true,true)]
    [InlineData(true,true,false,true,true)]
    [InlineData(true,false,true,true)]
    [InlineData(true,true,true,true,true)]
    [InlineData(true,false,true,true,false,true)]
    [InlineData(true,true,true,true,true,true)]
    [InlineData(true,false,true,true,false,true,true)]
    [InlineData(true,true,true,true,true,true,true)]
    public async Task Published_global_derived_parent_compiles_business_and_file_scopes(bool shared,bool rowProject,bool accountScoped,
        bool alternateDictionary=false,bool redundantSource=false,bool selfTreeScope=false,bool nestedCrossScope=false)
    {
        const string packageNamespace="Example.GlobalDerivedParent";
        var catalog=Catalog("shared_parent","string","int64",false,1,!rowProject,true);
        if(redundantSource)catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        target.IsRongyu=0;
        var countryPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        if(accountScoped)
        {
            countryPage.WhereSql+=" AND store_id=@current_store_id";
            catalog.ConfigColumns.Add(new(){Id="99017",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigPages.Single(page=>page.Id=="202").WhereSql+=" AND country_name <> '停用'";
            if(redundantSource)
            {
                // 物理名称副本的门店归属来自持久行，与当前账号过滤使用同一字段。
                catalog.ConfigColumns.Add(new(){Id="99018",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                    ColumnName="store_id",LogicalType="int64"});
                foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"))
                    sourcePage.WhereSql+=" AND store_id=@current_store_id";
            }
            if(!alternateDictionary)
            {
                catalog.ConfigPages.RemoveAll(page=>page.Id=="206");
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="206"||field.ConfigColumnId=="91");
                catalog.ConfigMenus.RemoveAll(menu=>menu.ConfigPageId=="206");
                catalog.ConfigColumns.RemoveAll(column=>column.Id=="91");
            }
        }
        var name=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name");
        name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");
        var company=new TableMetadata{Id="99",YzProjectId=catalog.YzProjectId,TableName="shared_parent_company",IsRongyu=1};
        company.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.Add(company);
        catalog.ConfigPages.Add(new(){Id="9901",ConfigTableId=company.Id,YzAdminTypeId=countryPage.YzAdminTypeId,YzProjectId=catalog.YzProjectId});
        catalog.ConfigColumns.AddRange([
            new(){Id="99011",ConfigTableId=company.Id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="99012",ConfigTableId=company.Id,ColumnName="name",LogicalType="string"},
            new(){Id="99013",ConfigTableId="3",ColumnName="company_id",LogicalType="int64",ControlKind="List",LinkConfigTableId=company.Id,ControlDetail="{\"pageId\":\"9901\"}"},
            new(){Id="99014",ConfigTableId="3",ColumnName="company_name",LogicalType="string",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("company.name")}}]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="99015",ConfigPageId="9901",ConfigColumnId="99012",IsShow=1},
            new(){Id="99016",ConfigPageId="301",ConfigColumnId="99013",IsEdit=1}]);
        if(!shared)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.Id is "80" or "91");
            catalog.ConfigPages.RemoveAll(page=>page.Id is "205" or "206");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId is "205" or "206"||field.ConfigColumnId is "80" or "91");
            catalog.ConfigMenus.RemoveAll(menu=>menu.ConfigPageId is "205" or "206");
        }
        if(alternateDictionary)
        {
            // 共享父所在目标页使用备用字典，另一业务页沿用表级字典声明。
            company.IsRongyu=rowProject?0:1;
            catalog.ConfigColumns.Add(new(){Id="99020",ConfigTableId=company.Id,YzProjectId=catalog.YzProjectId,
                ColumnName="segment",LogicalType="int32"});
            catalog.ConfigPages.Single(page=>page.Id=="9901").WhereSql="segment=17";
            catalog.ConfigPages.Add(new(){Id="9902",ConfigTableId=company.Id,YzAdminTypeId=countryPage.YzAdminTypeId,
                YzProjectId=catalog.YzProjectId,WhereSql="segment=7"});
            catalog.ConfigPageColumns.Add(new(){Id="990299012",ConfigPageId="9902",ConfigColumnId="99012",IsShow=1});
            catalog.ConfigPageColumns.Single(field=>field.Id=="99016").Extra["controlDetail"]=
                JsonSerializer.SerializeToElement("""{"pageId":"9902"}""");
            catalog.ConfigPages.Add(new(){Id="302",ConfigTableId=target.Id,YzProjectId=catalog.YzProjectId,
                YzAdminTypeId=countryPage.YzAdminTypeId});
            catalog.ConfigPageColumns.Add(new(){Id="30299013",ConfigPageId="302",ConfigColumnId="99013",IsShow=1,IsEdit=1});
        }
        if(selfTreeScope)
        {
            var visibility=new TableMetadata{Id="98",TableName="shared_parent_visibility",IsRongyu=1,YzProjectId=catalog.YzProjectId};
            visibility.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigTables.Add(visibility);
            catalog.ConfigColumns.AddRange([
                new(){Id="9801",ConfigTableId="98",YzProjectId=catalog.YzProjectId,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="9802",ConfigTableId="98",YzProjectId=catalog.YzProjectId,ColumnName="name",LogicalType="string"},
                new(){Id="9803",ConfigTableId="98",YzProjectId=catalog.YzProjectId,ColumnName="parent_id",LogicalType="int64",LinkConfigTableId="98"},
                new(){Id="9804",ConfigTableId="98",YzProjectId=catalog.YzProjectId,ColumnName="status",LogicalType="int32"},
                new(){Id="9805",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="visibility_id",LogicalType="int64",
                    ControlKind="CascadeTree",LinkConfigTableId="98",
                    ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"shared_parent_visibility","parentField":"parent_id"}}"""}
            ]);
            catalog.ConfigPages.Add(new(){Id="980",ConfigTableId="98",YzProjectId=catalog.YzProjectId,
                YzAdminTypeId=countryPage.YzAdminTypeId,WhereSql="status=1"});
            foreach(var id in new[]{"9802","9803"})
                catalog.ConfigPageColumns.Add(new(){Id="980"+id,ConfigPageId="980",ConfigColumnId=id,IsShow=1,IsEdit=1,
                    YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="3019805",ConfigPageId="301",ConfigColumnId="9805",IsShow=1,IsEdit=1,
                YzProjectId=catalog.YzProjectId});
            countryPage.WhereSql+=" AND visibility_name <> '不可选范围'";
        }
        if(nestedCrossScope)
        {
            // 发布页同时使用独立自树与另一条跨表级联的逻辑名称。条件需要能够还原所选项的实际分类。
            const string accessClass="shared_parent_access_class";
            const string accessOption="shared_parent_access_option";
            foreach(var (id,tableName) in new[]{("96",accessClass),("97",accessOption)})
            {
                var table=new TableMetadata{Id=id,TableName=tableName,IsRongyu=1,YzProjectId=catalog.YzProjectId};
                table.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                catalog.ConfigTables.Add(table);
                catalog.ConfigColumns.AddRange([
                    new(){Id=id+"01",ConfigTableId=id,YzProjectId=catalog.YzProjectId,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                    new(){Id=id+"02",ConfigTableId=id,YzProjectId=catalog.YzProjectId,ColumnName="name",LogicalType="string"}
                ]);
                catalog.ConfigPages.Add(new(){Id=id+"0",ConfigTableId=id,YzProjectId=catalog.YzProjectId,YzAdminTypeId=countryPage.YzAdminTypeId});
                catalog.ConfigPageColumns.Add(new(){Id=id+"002",ConfigPageId=id+"0",ConfigColumnId=id+"02",IsShow=1,IsEdit=1,
                    YzProjectId=catalog.YzProjectId});
            }
            catalog.ConfigColumns.AddRange([
                new(){Id="9703",ConfigTableId="97",YzProjectId=catalog.YzProjectId,ColumnName="access_class_id",LogicalType="int64",LinkConfigTableId="96"},
                new(){Id="9704",ConfigTableId=target.Id,YzProjectId=catalog.YzProjectId,ColumnName="access_option_id",LogicalType="int64",
                    ControlKind="CascadeTree",LinkConfigTableId="97",ControlDetail=JsonSerializer.Serialize(new
                    {
                        sourceMode="crossTable",
                        levels=new object[]{
                            new{table=accessClass,columnPrefix="access_class",nameField="name"},
                            new{table=accessOption,columnPrefix="access_option",nameField="name",parentField="access_class_id"}
                        }
                    })}
            ]);
            catalog.ConfigPageColumns.AddRange([
                new(){Id="9709703",ConfigPageId="970",ConfigColumnId="9703",IsShow=1,IsEdit=1,YzProjectId=catalog.YzProjectId},
                new(){Id="3019704",ConfigPageId="301",ConfigColumnId="9704",IsShow=1,IsEdit=1,YzProjectId=catalog.YzProjectId}
            ]);
            var category=catalog.ConfigTables.Single(table=>table.Id=="96");
            category.IsRongyu=0;
            var categoryName=catalog.ConfigColumns.Single(column=>column.Id=="9602");
            categoryName.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            categoryName.Extra["columnFullName"]=JsonSerializer.SerializeToElement("class_label.name");
            var labels=new TableMetadata{Id="95",TableName="shared_parent_class_label",IsRongyu=0,YzProjectId=catalog.YzProjectId};
            labels.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigTables.Add(labels);
            catalog.ConfigColumns.AddRange([
                new(){Id="9501",ConfigTableId="95",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="9502",ConfigTableId="95",ColumnName="name",LogicalType="string"},
                new(){Id="9503",ConfigTableId="95",ColumnName="store_id",LogicalType="int64"},
                new(){Id="9504",ConfigTableId="95",ColumnName="segment",LogicalType="int32"},
                new(){Id="9603",ConfigTableId="96",ColumnName="class_label_id",LogicalType="int64",ControlKind="List",
                    LinkConfigTableId="95",ControlDetail="""{"pageId":"950"}"""}
            ]);
            foreach(var (pageId,segment) in new[]{("950",711),("951",171)})
            {
                catalog.ConfigPages.Add(new(){Id=pageId,ConfigTableId="95",YzProjectId=catalog.YzProjectId,
                    YzAdminTypeId=countryPage.YzAdminTypeId,WhereSql=$"store_id=@current_store_id AND segment={segment}"});
                catalog.ConfigPageColumns.Add(new(){Id=pageId+"9502",ConfigPageId=pageId,ConfigColumnId="9502",IsShow=1,
                    YzProjectId=catalog.YzProjectId});
            }
            catalog.ConfigPages.Add(new(){Id="961",ConfigTableId="96",YzProjectId=catalog.YzProjectId,
                YzAdminTypeId=countryPage.YzAdminTypeId});
            catalog.ConfigPageColumns.AddRange([
                new(){Id="9609603",ConfigPageId="960",ConfigColumnId="9603",IsEdit=1,YzProjectId=catalog.YzProjectId,
                    Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"951"}""")}},
                new(){Id="9619603",ConfigPageId="961",ConfigColumnId="9603",IsEdit=1,YzProjectId=catalog.YzProjectId}
            ]);
            countryPage.WhereSql+=" AND access_class_name <> '未开放分类'";
        }
        var model=GenerationModel.Create(catalog,packageNamespace);
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var page=source.Pages.Single(item=>item.Source.Id=="202");
        var parentColumn=page.Scopes.Single(scope=>scope.Source=="parent").Column;
        var actor=new RuntimeActor(9,"父级账号范围",false,catalog.YzProjectId,countryPage.YzAdminTypeId)
            {StoreId=9007199254740993L};
        var missingStore=actor with{StoreId=null,IsAdministrator=true};
        void VerifyAccount(FixedConditionSqlPlan? condition)
        {
            var scoped=Assert.IsType<FixedConditionSqlPlan>(condition);
            Assert.Contains("current_store_id",scoped.Variables);
            Assert.Throws<UnauthorizedAccessException>(()=>scoped.BindAccount(missingStore));
            Assert.Empty(scoped.BindAccount(actor).Variables);
        }
        void VerifyParentRead(NonRedundantReadPlan scope,string? logicalField=null)
        {
            Assert.True(scope.RequiresAccount);
            Assert.Throws<UnauthorizedAccessException>(()=>scope.BindAccount(missingStore));
            var bound=scope.BindAccount(actor);
            Assert.False(bound.RequiresAccount);
            if(!selfTreeScope)return;

            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",flags)!.GetValue(bound)!;
            var sql=Assert.IsType<string>(logicalField is null
                ?mysql.GetType().GetProperty("Scope",flags)!.GetValue(mysql)
                :mysql.GetType().GetMethod("Expression",flags)!.Invoke(mysql,[logicalField]));
            Assert.Contains("WITH RECURSIVE",sql);
            Assert.Contains("shared_parent_visibility",sql);
            Assert.Contains("visibility_id",sql);
            Assert.Contains("store_id",sql);
            Assert.DoesNotContain("不可选范围",sql);
            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                mysql.GetType().GetProperty("Constants",flags)!.GetValue(mysql));
            Assert.Contains("不可选范围",parameters.Values);
            Assert.Contains(actor.StoreId,parameters.Values);
            if(nestedCrossScope)
            {
                var from=Assert.IsType<string>(mysql.GetType().GetProperty("From",flags)!.GetValue(mysql));
                Assert.Contains("shared_parent_access_class",from);
                Assert.Contains("shared_parent_access_option",from);
                Assert.Contains("shared_parent_class_label",from);
                Assert.Contains("access_option_id",sql);
                Assert.DoesNotContain("未开放分类",sql);
                Assert.Contains("未开放分类",parameters.Values);
            }
        }
        void VerifyPhysicalParent(RedundantSharedParentLevel level)
        {
            VerifyAccount(level.Condition);
            if(selfTreeScope)VerifyParentRead(Assert.IsType<NonRedundantReadPlan>(level.RecursiveCandidate));
        }
        if(redundantSource)
        {
            var parent=Assert.Single(SharedRedundantParentCompilation.ForColumn(model,source,page,parentColumn));
            Assert.Equal("301",parent.Level.Page.Source.Id);
            Assert.True(parent.Level.DerivedName);
        }
        else
        {
            var parent=Assert.Single(SharedGlobalParentCompilation.ForColumn(model,source,page,parentColumn));
            Assert.Equal("301",parent.Level.Page.Source.Id);
            Assert.True(parent.Level.DerivedName);
            Assert.Equal(shared,parent.Shared);
        }
        if(alternateDictionary)
        {
            var mixed=source.Pages.Single(item=>item.Source.Id=="206");
            Assert.Empty(SharedCrossTableCompilation.ForPage(model,source,mixed).Gaps.Values);
            var physical=mixed.Scopes.Single(scope=>scope.Column.Source.ColumnName=="owner_country_id").Column;
            var level=redundantSource?Assert.Single(SharedRedundantParentCompilation.ForColumn(model,source,mixed,physical)).Level:
                Assert.Single(SharedGlobalParentCompilation.ForColumn(model,source,mixed,physical)).Level;
            Assert.Equal("301",level.Page.Source.Id);
            Assert.Equal(name.Id,level.Name.Source.Id);
            // 从文件运行时冻结目录取第 206 页的实际计划，目录建立成功并不代表该页已发布。
            var files=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
            var snapshot=Assert.Single(files.Catalogs);
            var filePage=snapshot.ConfigPages.Single(item=>item.Id==mixed.Source.Id);
            const System.Reflection.BindingFlags nonPublic=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var scope=typeof(Metarill.Runtime.Files.FileMetadataContext).GetMethod("PageScope",nonPublic)!
                .Invoke(files,[snapshot,filePage])!;
            var global=Assert.IsAssignableFrom<IReadOnlyList<ColumnMetadata>>(scope.GetType().GetProperty("GlobalParents",nonPublic)!.GetValue(scope));
            var crosses=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                scope.GetType().GetProperty("Crosses",nonPublic)!.GetValue(scope));
            if(redundantSource)
            {
                Assert.Empty(global);
                var parentScope=Assert.Single(crosses.Cast<object>(),path=>
                    Equals("r1:"+physical.Source.Id,path.GetType().GetProperty("SourceId",nonPublic)!.GetValue(path)));
                if(accountScoped)
                {
                    var physicalPlan=Assert.IsType<RedundantSharedParentPlan>(
                        parentScope.GetType().GetField("redundant",nonPublic)!.GetValue(parentScope));
                    VerifyPhysicalParent(Assert.Single(physicalPlan.Levels));
                }

                // 允许固定目标页内部使用备用字典，来源页之间仍不能替换这个外键的固定目标页。
                Assert.DoesNotContain(catalog.ConfigColumns,column=>column.ConfigTableId==source.Source.Id&&column.ColumnName=="owner_country_name");
                var incompatible=JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
                incompatible.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==physical.Source.Id)
                    .Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"302"}""");
                var fixedOwner=incompatible.ConfigTables.Single(table=>table.Id==source.Source.Id);
                var fixedParent=incompatible.ConfigTables.Single(table=>table.Id==target.Id);
                var parentKey=incompatible.ConfigColumns.Single(column=>column.Id==physical.Source.Id);
                var rejected=Assert.Throws<InvalidOperationException>(()=>
                    GlobalSingleRelationTarget.RequireCached(incompatible,fixedOwner,parentKey,fixedParent));
                Assert.Contains("物理名称副本必须使用同一目标页",rejected.Message);
            }
            else
            {
                Assert.Equal(physical.Source.Id,Assert.Single(global).Id);
                if(accountScoped)
                {
                    var fileLevels=crosses.Cast<object>().SelectMany(path=>
                        Assert.IsAssignableFrom<IReadOnlyList<NonRedundantCrossTableScope>>(
                            path.GetType().GetProperty("ReadBindings",nonPublic)!.GetValue(path)))
                        .SelectMany(binding=>binding.Levels).Where(target=>target.PageId=="301").ToArray();
                    Assert.NotEmpty(fileLevels);
                    Assert.All(fileLevels,level=>VerifyAccount(level.Condition));
                }
            }
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-derived-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),packageNamespace);
            var generated=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=generated.GetType(packageNamespace+".Generated.Services.SharedParentSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Update202Async"));
            var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/SharedParentSourceService.g.cs"));
            if(redundantSource)
            {
                Assert.NotNull(service.GetMethod("Update206Async"));
                Assert.Contains("VerifySharedR1Parent206Async",code);
            }
            else
            {
                Assert.Contains("LogicalParentScope202",code);
                Assert.Contains("VerifyLogicalParent202Async",code);
            }
            if(accountScoped&&!redundantSource)
            {
                Assert.Contains("LogicalParentPlan202.BindAccount(actor)",code);
                Assert.Contains("CrossConditionPlan202.BindAccount(actor)",code);
            }
            if(accountScoped&&alternateDictionary)
            {
                const System.Reflection.BindingFlags staticPlan=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                if(redundantSource)
                {
                    var accountParents=Assert.IsType<RedundantSharedParentPlan[]>(
                        service.GetField("AccountParentScope206",staticPlan)!.GetValue(null));
                    Assert.Equal(2,accountParents.Length);
                    Assert.All(accountParents,parent=>VerifyPhysicalParent(Assert.Single(parent.Levels)));
                    if(selfTreeScope)
                    {
                        var maintenance=generated.GetType(packageNamespace+".Generated.GeneratedRelationMaintenance",true)!;
                        var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                            maintenance.GetProperty("Catalog")!.GetValue(null));
                        Assert.Contains("country_name",published.MixedSourceColumns[source.Source.TableName]);
                        Assert.Contains(company.TableName,published.MixedTargets);
                        Assert.Contains("shared_parent_visibility",published.MixedTargets);
                        if(nestedCrossScope)
                        {
                            Assert.Contains("shared_parent_access_class",published.MixedTargets);
                            Assert.Contains("shared_parent_access_option",published.MixedTargets);
                            Assert.Contains("shared_parent_class_label",published.MixedTargets);
                            const BindingFlags runtimePlan=BindingFlags.Instance|BindingFlags.NonPublic;
                            var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                                published.GetType().GetProperty("Plans",runtimePlan)!.GetValue(published));
                            var entry=plans[source.Source.Id]!;
                            Assert.Null(entry.GetType().GetProperty("Error")!.GetValue(entry));
                            var read=Assert.IsType<MySqlNonRedundantReadPlan>(entry.GetType().GetProperty("Read")!.GetValue(entry));
                            // 自动传播和整表回填只使用当前持久来源行，不能依赖人工请求恰好带门店参数。
                            Assert.False(Assert.IsType<bool>(read.GetType().GetProperty("RequiresAccount",runtimePlan)!.GetValue(read)));
                            var from=Assert.IsType<string>(read.GetType().GetProperty("From",runtimePlan)!.GetValue(read));
                            var labelsAlias=System.Text.RegularExpressions.Regex.Match(from,
                                @"LEFT JOIN `shared_parent_class_label` (\w+) ON ");
                            Assert.True(labelsAlias.Success);
                            var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",runtimePlan)!
                                .Invoke(read,["country_name"]));
                            Assert.Contains($"BINARY CAST({labelsAlias.Groups[1].Value}.`store_id` AS CHAR)=BINARY CAST(b.`store_id` AS CHAR)",expression);
                            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                                read.GetType().GetProperty("Constants",runtimePlan)!.GetValue(read));
                            Assert.Contains(171,parameters.Values);
                            Assert.DoesNotContain(711,parameters.Values);
                        }
                    }
                }
                else
                {
                    Assert.Contains("LogicalParentPlan206.BindAccount(actor)",code);
                    var scope=Assert.IsType<NonRedundantReadPlan>(
                        service.GetField("LogicalParentPlan206",staticPlan)!.GetValue(null));
                    VerifyParentRead(scope,"country_id");
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>未通过证明的独立全局父、动态目标、坏同伴、错页、物理父覆盖与未知精确字段继续拒绝。</summary>
    [Theory][InlineData("independentWrongLevel")][InlineData("globalR0")][InlineData("wrongProjectOwnerVariable")][InlineData("unpublished")][InlineData("badPeer")][InlineData("physicalPage")][InlineData("legacyPhysicalPage")][InlineData("physicalOverlay")][InlineData("unknownExact")]
    public void Unproven_global_parent_never_publishes_complete_package(string kind)
    {
        var c=Catalog("global_parent","string","int64",false,1,true);
        if (kind == "independentWrongLevel")
        {
            UseIndependentCrossPath(c);
            var page = c.ConfigPages.Single(page => page.Id == "206");
            page.WhereSql = page.WhereSql.Replace("country_id=@parent_id AND", "area_id=@parent_id AND", StringComparison.Ordinal);
        }
        if (kind == "wrongProjectOwnerVariable")
        {
            c.ConfigColumns.Add(new() { Id = "399", ConfigTableId = "3", YzProjectId = c.YzProjectId,
                ColumnName = "yz_project_id", LogicalType = "int64" });
            c.ConfigPages.Single(page => page.Id == "301").WhereSql = "yz_project_id=@current_store_id";
        }
        if (kind == "legacyPhysicalPage")
        {
            var foreign = c.ConfigColumns.Single(column => column.Id == "91");
            foreign.LinkConfigTableId = "";
            foreign.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("401");
        }
        if(kind=="globalR0"){c.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;c.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name").IsVirtualColumn=1;}if(kind=="unpublished")c.ConfigTables.Single(table=>table.Id=="3").YzProjectId="";if(kind=="badPeer")c.ConfigColumns.Single(column=>column.Id=="80").ControlDetail="{}";if(kind=="physicalPage")c.ConfigColumns.Single(column=>column.Id=="91").Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("401");if(kind=="physicalOverlay")c.ConfigPageColumns.Single(field=>field.ConfigPageId=="206"&&field.ConfigColumnId=="91").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{}");if(kind=="unknownExact")c.ConfigPages.Single(page=>page.Id=="202").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("missing_scope");var output=Path.Combine(Path.GetTempPath(),"metarill-global-parent-reject",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(c,output,"Example.Reject",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));
    }
    /// <summary>保留国家、地区、城市的独立链，移除共享仓库字段及专用子页。</summary>
    private static void UseIndependentCrossPath(MetadataCatalog catalog)
    {
        catalog.ConfigColumns.RemoveAll(column => column.Id == "80");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "80" || field.ConfigPageId == "205");
        catalog.ConfigPages.RemoveAll(page => page.Id == "205");
        catalog.ConfigMenus.RemoveAll(menu => menu.ConfigPageId == "205");
    }

    /// <summary>全部页面与字段都来源于原元数据工厂，只增加已发布全局声明。</summary>
    internal static MetadataCatalog Catalog(string prefix,string type,string parent,bool shorter,int mask,bool noProject,bool files=false,bool physicalDelete=false)
    {
        var c=files?SharedCrossFilesGenerationTests.Catalog(prefix,type,parent,shorter,false,physicalDelete):SharedCrossParentGenerationTests.Catalog(prefix,type,parent,shorter);GlobalSharedCrossGenerationTests.ApplyGlobals(c,mask,noProject);return c;
    }
}
