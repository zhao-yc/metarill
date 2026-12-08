using System.Reflection;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using System.Text.Json;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>R1父键是实际存储；全局目标声明及共享同伴证明不能改变其页面归属语义。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class SharedRedundantParentGenerationTests
{
    /// <summary>四键、长短分支及所有有效普通／全局组合共192目录，逐个父页证明实际字段。</summary>
    [Theory][InlineData("string","string",false)][InlineData("string","int64",false)][InlineData("int64","string",false)][InlineData("int64","int64",false)]
    [InlineData("string","string",true)][InlineData("string","int64",true)][InlineData("int64","string",true)][InlineData("int64","int64",true)]
    public void All_parent_pages_preserve_physical_r1_identity(string type,string parent,bool shorter)
    {
        for(var mask=0;mask<16;mask++){if(shorter&&(mask&4)!=0)continue;foreach(var noProject in new[]{false,true})
        {
            var catalog=Catalog("r1_parent",type,parent,shorter,mask,noProject);var original=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.SharedR1Parent");var table=model.Tables.Single(table=>table.Source.Id=="2");foreach(var page in table.Pages.Where(page=>page.Source.Id!="201")){SharedRedundantParentCompilation.Require(model,table,page);Assert.Null(RedundantCrossTableSubset.Reason(model,table,page));foreach(var scope in page.Scopes.Where(scope=>scope.Source=="parent"))Assert.True(Metarill.Core.Metadata.MetadataStoragePolicy.ForTable(catalog,table.Source).IsPhysical(scope.Column.Source));}Assert.Empty(GenerationCapabilityAudit.Collect(model));Assert.Equal(original,JsonSerializer.Serialize(catalog));
        }}
    }
    /// <summary>实际完整包保留原Vue与手写partial，普通和全局父页均由同一生成器产生。</summary>
    [Theory][InlineData("string","string",false,0,false)][InlineData("string","int64",true,2,true)][InlineData("int64","string",false,1,true)][InlineData("int64","int64",false,15,true)]
    public async Task Full_original_packages_build_and_repeat_without_overwriting_partial(string type,string parent,bool shorter,int mask,bool noProject)
    {
        var catalog=Catalog("shared_parent",type,parent,shorter,mask,noProject);var root=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-r1-parent");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");try
        {
            new ApplicationPackager().Create(catalog,output,"Example.SharedR1Parent",root);var hand=Path.Combine(output,"backend/generated/Services/SharedParentSourceService.cs");await File.AppendAllTextAsync(hand,"\n// R1父范围手写业务。\n");var bytes=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(catalog,candidate,"Example.SharedR1Parent",root);var updater=new LocalGenerationUpdater();var operations=new[]{"generate-project-config","sync-runtime","generate-all-page"};var plan=updater.Preview(output,candidate,operations);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));Assert.Equal("unchanged",updater.Apply(updater.Preview(output,candidate,operations),updater.Preview(output,candidate,operations).PlanSha256).Status);foreach(var command in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,command);
            Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin/components/yzp-cascade-tree/yzp-cascade-tree.vue")),File.ReadAllBytes(Path.Combine(output,"frontend/components/yzp-cascade-tree/yzp-cascade-tree.vue")));var probe=NonRedundantApplicationFixture.Start("node",output);probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"SharedCrossParentVueProbe.mjs"));probe.ArgumentList.Add(Path.Combine(output,"frontend"));probe.ArgumentList.Add(shorter.ToString().ToLowerInvariant());await NonRedundantApplicationFixture.RunAsync(probe);
        }finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>旧关联页发布的物理下拉与原冗余跨表父级共同生成，用实际字典作用域。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, false, true, true)]
    [InlineData(false, false, false, false, false, true)]
    [InlineData(true, false, true, true, false, true)]
    [InlineData(false, false, false, false, false, false, true)]
    [InlineData(true, false, true, true, false, true, true)]
    public async Task Shared_redundant_parent_keeps_legacy_list_page_in_full_package(bool global, bool pageInControl, bool noProject,
        bool controlCondition = false, bool selectionPage = false, bool sourceForm = false, bool controlUpper = false)
    {
        var catalog = Catalog("shared_parent", "int64", "int64", false, global ? 1 : 0, noProject, files: true);
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "91");
        foreign.LinkConfigTableId = "";
        foreign.ControlDetail = pageInControl ? """{"pageId":"301","nameField":"name"}""" : """{"nameField":"name"}""";
        if (pageInControl) foreign.Extra.Remove("linkConfigPageId");
        if (controlCondition || sourceForm)
        {
            var detail = System.Text.Json.Nodes.JsonNode.Parse(foreign.ControlDetail)!.AsObject();
            var terms=new List<string>();
            if(controlCondition)terms.Add("name<>'隐藏'");
            if(sourceForm)
            {
                terms.Add("zone_id=@formParameters.entryZone");
                catalog.ConfigColumns.AddRange([
                    new() {Id="391",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="entry_zone",LogicalType="int64"},
                    new() {Id="392",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="zone_id",LogicalType="int64"}]);
                foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"))
                    catalog.ConfigPageColumns.Add(new() {Id=sourcePage.Id+"391",ConfigPageId=sourcePage.Id,
                        ConfigColumnId="391",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
            }
            detail["whereSql"] = string.Join(" AND ",terms);
            foreign.ControlDetail = detail.ToJsonString();
        }
        if(controlUpper)GlobalSharedParentGenerationTests.AddMixedParentUpper(catalog,global?"int64":"string");
        var parentPage = catalog.ConfigPages.Single(page => page.Id == "301");
        parentPage.IsSave = 1;
        if(selectionPage)
            catalog.ConfigPages.Single(page=>page.Id=="206").Extra["type"]=JsonSerializer.SerializeToElement(2);
        else
            catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new
            {
                id = "9011", parentConfigPageId = parentPage.Id, childConfigPageId = "206", yzProjectId = catalog.YzProjectId
            }));

        const string ns = "Example.SharedR1LegacyParent";
        var model = GenerationModel.Create(catalog, ns);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = source.Pages.Single(item => item.Source.Id == "206");
        SharedRedundantParentCompilation.Require(model, source, page);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r1-legacy-parent");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, output, ns, NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            if(sourceForm)
            {
                var service=await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/Services/SharedParentSourceService.g.cs"));
                Assert.Contains("ReadOptionsForm206_91",service);
                Assert.Contains("submitted.Contains(\"entry_zone\")",service);
                Assert.Contains("[\"formParameters.entryZone\"] = entity.EntryZone",service);
            }
            if(controlUpper)
            {
                var service=await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/Services/SharedParentSourceService.g.cs"));
                Assert.Contains("OptionsGlobalParent206_91",service);
                Assert.Contains("submitted.Contains(\"entry_division_id\")",service);
                Assert.Contains("entity.EntryDivisionId",service);
                Assert.Contains("originalCandidateValues.EntryDivisionId",service);
                Assert.Contains("originalCandidateValues.OwnerCountryId",service);
                var registration=await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/GeneratedRegistration.g.cs"));
                Assert.Contains("CompileControlGlobalParent(Snapshot",registration);
            }
            var published = JsonSerializer.Deserialize<Metarill.Core.Metadata.MetadataCatalog>(
                await File.ReadAllTextAsync(Path.Combine(output, "backend/metadata/project.json")),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var parents = Metarill.Data.Queries.RedundantSharedParents.Compile(published, "2", "206");
            if (global || controlCondition || sourceForm || controlUpper)
            {
                var physical = Assert.Single(parents.Values, item => item.ColumnId == "91");
                var level = Assert.Single(physical.Levels);
                Assert.Equal("301", level.PageId);
                Assert.Equal(parentPage.WhereSql, level.ConditionDefinition);
                if(!global)Assert.NotNull(level.ProjectType);
                Assert.Equal(controlCondition, level.RequiresCurrentScope);
                if(controlUpper)
                {
                    var record=Assert.IsType<Metarill.Data.Queries.GlobalListParentRecordPlan>(level.ListRecord);
                    Assert.Contains("entry_division_id",record.SourceFields);
                    if(sourceForm)Assert.Contains("entry_zone",record.SourceFields);
                }
                else if(sourceForm)
                {
                    var form=Assert.IsType<Metarill.Data.Queries.RedundantListParentFormScope>(level.FormScope);
                    Assert.Equal("entry_zone",form.Forms["formParameters.entryZone"].ColumnName);
                }
            }
            else Assert.Single(parents);
            if (controlCondition)
            {
                var service = await File.ReadAllTextAsync(Path.Combine(output, "backend/generated/Services/SharedParentSourceService.g.cs"));
                Assert.Contains("ListScope=new(", service);
                Assert.Contains("Apply(query,session,AccountParentScope206,actor", service);
                Assert.Contains("await global::Metarill.Data.Queries.RedundantSharedParentScopeSql.RequireParentAsync(session,", service);
                Assert.Contains("AccountParentScope206.Where(path=>path.Levels[^1].ListScope is not null)", service);
                if(selectionPage)
                    Assert.Contains("await ValidateSelectionParents206Async(request.ParentId, actor, cancellationToken)", service);
                else
                    Assert.Contains("await ValidateParents206Async(request.ParentId, actor, cancellationToken, locking:false)", service);
                Assert.Contains("await ValidateParents206Async(parentId,actor,cancellationToken,locking:false)", service);
            }
            if(!selectionPage)
            {
                var detail = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp/shared_parent_country-detail-301.vue"));
                Assert.Contains("shared_parent_source-list-206.vue", detail);
                Assert.Contains(":parent_id='id'", detail);
            }
            foreach (var operation in new[] { "restore", "build" }) await NonRedundantApplicationFixture.BuildAsync(output, operation);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>坏同伴、虚拟全局 R0 名称、动态目标上下文、未发布来源、物理父错页／覆盖及未知精确字段不能发布。</summary>
    [Theory][InlineData("badPeer")][InlineData("globalVirtual")][InlineData("wrongProjectOwnerVariable")][InlineData("unpublished")][InlineData("singleWrongParentPage")][InlineData("physicalPage")][InlineData("physicalOverlay")][InlineData("unknownExact")][InlineData("cacheParent")][InlineData("selfParent")]
    public void Unproven_r1_parent_never_publishes_full_package(string kind)
    {
        var catalog=Catalog("r1_parent","string","int64",false,kind is "cacheParent" or "selfParent"?0:1,true);if(kind=="cacheParent"){catalog.ConfigPages.Single(page=>page.Id=="202").WhereSql=catalog.ConfigPages.Single(page=>page.Id=="202").WhereSql.Replace("country_id=@parent_id","country_name=@parent_id",StringComparison.Ordinal);}if(kind=="selfParent"){var field=catalog.ConfigColumns.Single(column=>column.Id=="91");field.LinkConfigTableId="2";field.ControlDetail="{\"tableId\":\"2\",\"nameField\":\"name\"}";field.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");}if(kind=="badPeer")catalog.ConfigColumns.Single(column=>column.Id=="80").ControlDetail="{}";if(kind=="globalVirtual"){catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name").IsVirtualColumn=1;}if(kind=="wrongProjectOwnerVariable"){catalog.ConfigColumns.Add(new(){Id="399",YzProjectId=catalog.YzProjectId,ConfigTableId="3",ColumnName="yz_project_id",LogicalType="int64"});catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="yz_project_id=@current_store_id";}if(kind=="unpublished")catalog.ConfigTables.Single(table=>table.Id=="2").YzProjectId="";if(kind=="singleWrongParentPage"){catalog.ConfigColumns.Single(column=>column.Id=="91").Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("401");catalog.ConfigColumns.RemoveAll(column=>column.Id=="80");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="80"||field.ConfigPageId=="205");catalog.ConfigPages.RemoveAll(page=>page.Id=="205");catalog.ConfigMenus.RemoveAll(menu=>menu.ConfigPageId=="205");Metarill.Core.Metadata.MetadataValidation.Validate(catalog);}if(kind=="physicalPage")catalog.ConfigColumns.Single(column=>column.Id=="91").Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("401");if(kind=="physicalOverlay")catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="206"&&field.ConfigColumnId=="91").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{}");if(kind=="unknownExact")catalog.ConfigPages.Single(page=>page.Id=="202").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("missing_scope");var output=Path.Combine(Path.GetTempPath(),"metarill-shared-r1-parent-reject",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(catalog,output,"Example.RejectedR1Parent",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));
    }
    /// <summary>带显式关联的缓存名称也不是父身份，局部证明必须独立拒绝，不能等后续缓存传播门槛拦截。</summary>
    [Fact]public void Managed_name_with_explicit_link_is_rejected_by_parent_proof()
    {
        var catalog=Catalog("r1_name_parent","string","int64",false,0,false);var name=catalog.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId=="2"&&column.ColumnName=="country_name");if(name is null){name=new(){Id="1099",YzProjectId=catalog.YzProjectId,ConfigTableId="2",ColumnName="country_name",LogicalType="string"};catalog.ConfigColumns.Add(name);}name.LinkConfigTableId="3";var source=catalog.ConfigPages.Single(page=>page.Id=="202");source.WhereSql=source.WhereSql.Replace("country_id=@parent_id","country_name=@parent_id",StringComparison.Ordinal);var model=GenerationModel.Create(catalog,"Example.R1NameParent");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=table.Pages.Single(page=>page.Source.Id=="202");Assert.True(table.Columns.Single(column=>column.Source.Id==name.Id).IsManagedCascadeName);Assert.Throws<NotSupportedException>(()=>SharedRedundantParentCompilation.Require(model,table,page));
    }
    /// <summary>文件完整用途必须同时通过生成能力与公共运行时固定元数据证明。</summary>
    [Fact]public void File_parent_full_use_requires_frozen_common_plan()
    {
        var catalog=Catalog("shared_parent","string","int64",false,1,true,true);var model=GenerationModel.Create(catalog,"Example.SharedR1ParentFiles");Assert.Empty(GenerationCapabilityAudit.Collect(model));Assert.Single(new Metarill.Runtime.Files.FileMetadataContext([catalog]).Catalogs);
    }

    /// <summary>全局来源的原附件页面从完整包内重建真实项目及物理父范围。</summary>
    [Fact]
    public async Task Global_row_project_source_publishes_original_shared_parent_files()
    {
        var catalog=Catalog("shared_parent","string","int64",false,0,false,files:true);
        var source=catalog.ConfigTables.Single(table=>table.Id=="2");
        source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-r1-global-source-files");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var package=new ApplicationPackager().Create(catalog,output,"Example.GlobalR1ParentFiles",
                NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            var published=JsonSerializer.Deserialize<Metarill.Core.Metadata.MetadataCatalog>(
                await File.ReadAllTextAsync(Path.Combine(output,"backend/metadata/project.json")),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var context=new Metarill.Runtime.Files.FileMetadataContext([published]);
            var frozen=Assert.Single(context.Catalogs);
            var page=frozen.ConfigPages.Single(item=>item.Id=="206");
            var compile=context.GetType().GetMethod("PageScope",BindingFlags.Instance|BindingFlags.NonPublic)!;
            Assert.NotNull(compile.Invoke(context,[frozen,page]));
            var parent=Assert.Single(Metarill.Data.Queries.RedundantSharedParents.Compile(frozen,source.Id,page.Id)).Value;
            Assert.Equal("country_id",parent.ColumnName);
            Assert.Contains("<yzp-file-library v-model='entity.attachments'",
                await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/shared_parent_source-detail-206.vue")));
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>按实际项目发布的冗余来源和字典共用原父级，页级下拉条件与物理缓存各沿自己的范围。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Global_redundant_mixed_parent_preserves_the_published_list(bool sourceForm, bool controlUpper, bool includeSummary)
    {
        var catalog = Catalog("shared_parent", "int64", "int64", false, 1, noProject: false, files: true);
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        // 物理副本只有一份，保留实际使用这组附加筛选的子页，避免夹具混入第二种缓存定义。
        var otherPages = catalog.ConfigPages.Where(page => page.ConfigTableId == source.Id && page.Id != "206")
            .Select(page => page.Id).ToHashSet(StringComparer.Ordinal);
        catalog.ConfigPages.RemoveAll(page => otherPages.Contains(page.Id));
        catalog.ConfigPageColumns.RemoveAll(field => otherPages.Contains(field.ConfigPageId));
        catalog.ConfigMenus.RemoveAll(menu => menu.ConfigPageId is { } id && otherPages.Contains(id));
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
        dictionary.WhereSql = "yz_project_id=@current_yz_project_id AND " + dictionary.WhereSql;
        AddCache("3910", "owner_country");
        if (controlUpper)
        {
            GlobalSharedParentGenerationTests.AddMixedParentUpper(catalog, "int64");
            catalog.ConfigColumns.Add(new() { Id = "3974", ConfigTableId = "397", YzProjectId = catalog.YzProjectId,
                ColumnName = "yz_project_id", LogicalType = "int64" });
            var upper = catalog.ConfigPages.Single(page => page.Id == "3971");
            upper.WhereSql = "yz_project_id=@current_yz_project_id AND " + upper.WhereSql;
            AddCache("3911", "entry_division");
        }
        if (sourceForm) GlobalSharedParentGenerationTests.AddMixedParentForm(catalog);
        if (includeSummary)
        {
            // 总览读取已存的名称副本，既不开放关联控件，也不建立可写业务入口。
            const string summaryId = "208";
            var summary = new PageMetadata { Id = summaryId, ConfigTableId = source.Id, YzProjectId = catalog.YzProjectId,
                YzAdminTypeId = dictionary.YzAdminTypeId, WhereSql = "yz_project_id=@current_yz_project_id",
                IsNew = 0, IsSave = 0, IsDelete = 0, IsCopy = 0, IsImport = 0 };
            catalog.ConfigPages.Add(summary);
            catalog.ConfigPageColumns.Add(new() { Id = "2083910", ConfigPageId = summaryId, ConfigColumnId = "3910",
                YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 0 });
            // 开放写入后，仍须核对该入口和原业务页是否共用等价缓存条件。
            summary.IsSave = 1;
            var error = Assert.Throws<InvalidOperationException>(() => ProjectScopedSingleRelationTarget.ControlScope(
                catalog, source, catalog.ConfigColumns.Single(column => column.Id == "91"),
                catalog.ConfigTables.Single(candidate => candidate.Id == dictionary.ConfigTableId)));
            Assert.Contains("来源页附加条件必须一致", error.Message);
            summary.IsSave = 0;
        }
        var model = GenerationModel.Create(catalog, "Example.GlobalR1MixedParent");
        var table = model.Tables.Single(candidate => candidate.Source.Id == source.Id);
        var page = table.Pages.Single(candidate => candidate.Source.Id == "206");
        var list = table.Columns.Single(column => column.Source.Id == "91");

        SharedRedundantParentCompilation.Require(model, table, page);
        var plans = Metarill.Data.Queries.RedundantSharedParents.Compile(catalog, source.Id, page.Source.Id);
        Assert.Equal(dictionary.Id, plans[list.Source.Id].Levels[^1].PageId);
        Assert.Equal(controlUpper, plans[list.Source.Id].Levels[^1].ListRecord is not null);
        var relation = Assert.Single(RelationCompilation.ForPage(model, page), candidate => candidate.SourceColumn == list);
        Assert.Equal(controlUpper ? "3971" : null, relation.ControlParentPageId);
        Assert.Equal(sourceForm, relation.Conditions?.Forms.Count > 0);
        Assert.Contains(RelationPropagationCompilation.DerivedBindings(model), binding =>
            binding.Cache.Source.ColumnName == "owner_country_name" && binding.ScopedSinglePageId == dictionary.Id);
        Assert.Contains("owner_country_name", MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns[table.Source.TableName]);
        if (includeSummary)
        {
            var summary = table.Pages.Single(candidate => candidate.Source.Id == "208");
            Assert.Contains(summary.Readable, column => column.Source.ColumnName == "owner_country_name");
            Assert.DoesNotContain(RelationCompilation.ForPage(model, summary), candidate => candidate.SourceColumn == list);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        Assert.Single(new Metarill.Runtime.Files.FileMetadataContext([catalog]).Catalogs);
        if (!sourceForm || !controlUpper) return;

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-r1-list-upper");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, output, "Example.GlobalR1MixedParent",
                NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            var service = await File.ReadAllTextAsync(Path.Combine(output, "backend/generated/Services/SharedParentSourceService.g.cs"));
            Assert.Contains("OptionsGlobalParent206_91", service);
            Assert.Contains("[\"formParameters.entryZone\"] = entity.EntryZone", service);
            Assert.Contains("entity.EntryDivisionId", service);
            if (includeSummary)
            {
                Assert.DoesNotContain("Update208Async(", service);
                Assert.DoesNotContain("OptionsGlobalParent208_91", service);
            }
            foreach (var operation in new[] { "restore", "build" })
                await NonRedundantApplicationFixture.BuildAsync(output, operation);
            var probe = NonRedundantApplicationFixture.Start("node", output);
            probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(), "SharedCrossFilesVueProbe.mjs"));
            probe.ArgumentList.Add(Path.Combine(output, "frontend"));
            probe.ArgumentList.Add("independent");
            probe.ArgumentList.Add("dependent-list");
            await NonRedundantApplicationFixture.RunAsync(probe);
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }

        void AddCache(string id, string stem)
        {
            catalog.ConfigColumns.Add(new() { Id = id, ConfigTableId = source.Id, YzProjectId = catalog.YzProjectId,
                ColumnName = stem + "_name", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(stem + ".name") } });
        }
    }

    /// <summary>原业务查询及文件范围逐级执行账号条件，并以来源实际存储父键为准。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public async Task Account_parent_scope_is_fixed_in_business_and_file_plans(bool shared,bool global)
    {
        const string ns="Example.AccountR1Parent";
        var catalog=AccountCatalog(shared,global);
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        const string pageId="204";
        var page=source.Pages.Single(page=>page.Source.Id==pageId);
        Assert.True(SharedRedundantParentCompilation.HasAccountPath(model,source,page));
        var files=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
        Assert.Single(files.Catalogs);
        var fileParent=Assert.Single(Metarill.Data.Queries.RedundantSharedParents.Compile(catalog,"2",pageId)).Value;
        Assert.Equal("place_id",fileParent.ColumnName);
        Assert.Equal(3,fileParent.Levels.Count);
        Assert.Equal(2,fileParent.Levels.Count(level=>level.Condition?.Variables.Count>0));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-r1-account-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var entity=assembly.GetType(ns+".Generated.Entities.SharedParentSource",true)!;
            var serviceType=assembly.GetType(ns+".Generated.Services.SharedParentSourceService",true)!;
            using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused"});
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.SharedParentSourceMapper",true)!,[session]);
            var args=new object?[serviceType.GetConstructors().Single().GetParameters().Length];
            args[0]=session;args[1]=mapper;args[2]=new SnowflakeIdGenerator(864);args[3]=Array.Empty<IRecordMutationObserver>();
            var service=Activator.CreateInstance(serviceType,args)!;
            var scope=serviceType.GetMethod("Scope"+pageId,BindingFlags.Instance|BindingFlags.NonPublic)!;
            var actor=new RuntimeActor(1,"测试账号",false,"12","5"){StoreId=9007199254740993L};
            object Query(RuntimeActor identity,bool locking=false)=>scope.Invoke(service,[identity,"9007199254742000",locking])!;
            var sql=(string)GetType().GetMethod(nameof(Sql),BindingFlags.Static|BindingFlags.NonPublic)!.MakeGenericMethod(entity).Invoke(null,[Query(actor)])!;
            sql=sql.Replace("\u0060","",StringComparison.Ordinal);
            Assert.Contains("EXISTS (SELECT 1 FROM shared_parent_place rp2",sql);
            Assert.Contains("BINARY CAST(rp2.id AS CHAR)",sql);
            Assert.Contains("BINARY CAST(a.place_id AS CHAR)",sql);
            Assert.Contains("INNER JOIN shared_parent_area rp1",sql);
            Assert.Contains("INNER JOIN shared_parent_country rp0",sql);
            Assert.Contains("rp0.store_id",sql);
            Assert.Contains("rp1.store_id",sql);
            Assert.Equal(!global,sql.Contains("rp0.yz_project_id=",StringComparison.Ordinal));
            Assert.DoesNotContain(actor.StoreId!.Value.ToString(),sql);
            Assert.IsType<UnauthorizedAccessException>(Assert.Throws<TargetInvocationException>(()=>Query(actor with{StoreId=null,IsAdministrator=true})).InnerException);
            Assert.IsType<InvalidOperationException>(Assert.Throws<TargetInvocationException>(()=>Query(actor,true)).InnerException);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }


    /// <summary>冗余子页写后按实际归属核验，列表及写前定位保留页面筛选。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redundant_parent_post_write_verifies_identity_without_the_list_filter(bool selectionPage)
    {
        const string ns="Example.R1ParentWriteReceipt";
        var catalog=Catalog("shared_parent","int64","int64",false,selectionPage?1:0,selectionPage,files:true);
        var page=catalog.ConfigPages.Single(item=>item.Id=="206");
        page.IsSave=page.IsDelete=1;
        if(selectionPage)page.Extra["type"]=JsonSerializer.SerializeToElement(2);
        page.WhereSql+=" AND receipt_ready=1 AND store_id=@current_store_id";
        catalog.ConfigColumns.AddRange([
            new(){Id="9911",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="receipt_ready",LogicalType="bool"},
            new(){Id="9912",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"}]);
        if(!catalog.ConfigColumns.Any(column=>column.ConfigTableId=="2"&&column.ColumnName=="delete_no"))
            catalog.ConfigColumns.Add(new(){Id="9913",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="delete_no",LogicalType="datetime"});
        catalog.ConfigPageColumns.Add(new(){Id="2069911",ConfigPageId=page.Id,ConfigColumnId="9911",
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-r1-parent-write-receipt");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/SharedParentSourceService.g.cs"));
            Assert.Contains("VerifySharedR1Parent206Async(entity,actor,parentId,cancellationToken,afterWrite:true)",code);
            Assert.Contains("VerifySharedR1Parent206Async(entity,actor,parentId,cancellationToken);",code);
            Assert.Contains("afterWrite ? SharedR1PostWriteScope206(actor,parentId) : Scope206",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session=new DatabaseSession(new(){ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused"});
            var type=assembly.GetType(ns+".Generated.Services.SharedParentSourceService",true)!;
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.SharedParentSourceMapper",true)!,[session]);
            var constructorArgs=new object?[type.GetConstructors().Single().GetParameters().Length];
            constructorArgs[0]=session;
            constructorArgs[1]=mapper;
            constructorArgs[2]=new SnowflakeIdGenerator(864);
            constructorArgs[3]=Array.Empty<IRecordMutationObserver>();
            var service=Activator.CreateInstance(type,constructorArgs)!;
            var entity=assembly.GetType(ns+".Generated.Entities.SharedParentSource",true)!;
            var sql=GetType().GetMethod(nameof(Sql),BindingFlags.Static|BindingFlags.NonPublic)!.MakeGenericMethod(entity);
            var actor=new RuntimeActor(1,"测试账号",false,"12","5"){StoreId=9007199254740993L};
            const string parentId="9007199254742000";
            var normal=type.GetMethod("Scope206",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var receipt=type.GetMethod("SharedR1PostWriteScope206",BindingFlags.Instance|BindingFlags.NonPublic)!;
            string Conditions(object query)
            {
                var statement=(string)sql.Invoke(null,[query])!;
                return statement[statement.IndexOf("WHERE",StringComparison.OrdinalIgnoreCase)..];
            }
            var before=Conditions(normal.Invoke(service,[actor,parentId])!);
            var after=Conditions(receipt.Invoke(service,[actor,parentId])!);
            Assert.Contains("receipt_ready",before);
            Assert.DoesNotContain("receipt_ready",after);
            foreach(var field in new[]{"yz_project_id","owner_country_id","country_id","store_id","delete_no"})
                Assert.Contains(field,after);
            Assert.IsType<UnauthorizedAccessException>(Assert.Throws<TargetInvocationException>(()=>
                receipt.Invoke(service,[actor with{StoreId=null},parentId])).InnerException);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>整数候选、原 Excel 查找和回读从同一固定目标页取得冗余父范围。</summary>
    [Theory]
    [InlineData(false,false,"int32","List",false)]
    [InlineData(true,true,"int64","List",false)]
    [InlineData(true,true,"int64","SelectPage",false)]
    [InlineData(false,false,"int64","List",true)]
    public async Task Fixed_integer_candidate_compiles_scoped_reads_and_excel(bool shared,bool global,string logicalType,
        string control,bool cachedConsumer)
    {
        const string ns="Example.R1ParentCandidate";
        var catalog=AccountCatalog(shared,global);
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="204");
        if(control=="SelectPage")targetPage.Extra["type"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigColumns.Add(new(){Id="9010",ConfigTableId="2",ColumnName="code",
            Name="业务编号",LogicalType=logicalType,YzProjectId=catalog.YzProjectId});
        catalog.ConfigPageColumns.Add(new(){Id="9011",ConfigPageId=targetPage.Id,ConfigColumnId="9010",
            IsShow=1,YzProjectId=catalog.YzProjectId,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
        catalog.ConfigTables.Add(new(){Id="90",TableName="candidate_consumer",IsRongyu=cachedConsumer?1:0,
            YzProjectId=catalog.YzProjectId});
        catalog.ConfigPages.Add(new(){Id="900",ConfigTableId="90",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
            WhereSql="yz_project_id=@current_yz_project_id",IsNew=1,IsSave=1,IsImport=1,IsExport=1});
        catalog.ConfigMenus.Add(new(){Id="90900",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
            Name="候选使用方",Kind="GENERATED_PAGE",ConfigPageId="900"});
        var controlDefinition=JsonSerializer.Serialize(new{tableId="2",pageId="204",nameField="code"});
        catalog.ConfigColumns.AddRange([
            new(){Id="9021",ConfigTableId="90",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="9022",ConfigTableId="90",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="9023",ConfigTableId="90",ColumnName="lookup_place_id",Name="归属地",LogicalType="int64",LinkConfigTableId="5"},
            new(){Id="9024",ConfigTableId="90",ColumnName="lookup_target_id",Name="候选记录",LogicalType="int64",
                ControlKind=control,ControlDetail=controlDefinition,LinkConfigTableId="2",
                Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement("204")}},
            new(){Id="9025",ConfigTableId="90",ColumnName="lookup_target_code",Name="候选编号",LogicalType=logicalType,
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("lookup_target.code")}}
        ]);
        foreach(var id in new[]{"9023","9024","9025"})
        {
            catalog.ConfigColumns.Single(column=>column.Id==id).YzProjectId=catalog.YzProjectId;
            catalog.ConfigPageColumns.Add(new(){Id="900"+id,ConfigPageId="900",ConfigColumnId=id,IsShow=1,
                IsEdit=id=="9025"?0:1,YzProjectId=catalog.YzProjectId});
        }

        var directory=Path.Combine(Path.GetTempPath(),"metarill-r1-account-candidate",Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(output,"Services/CandidateConsumerService.g.cs"));
            Assert.Contains("DerivedOptionsPlan900_9024.BindAccount(actor)",service);
            Assert.Contains("RequireParentAsync(session,OptionsAccountParentScope900_9024",service);
            Assert.Contains("FixedReadComparison.IntegerLabelContains",service);
            Assert.Contains("ImportRelation900_9024Async",service);
            Assert.Contains("DerivedOptionsRows900_9024Async(request.ParentId,groupLookupTargetId.Key",service);
            Assert.Contains("targetParent.ToString(),actor,cancellationToken,locking:true",service);
            if(!cachedConsumer)Assert.Contains("ReadPlan900.BindAccount(actor)",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var serviceType=assembly.GetType(ns+".Generated.Services.CandidateConsumerService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            var plan=(Metarill.Data.Queries.NonRedundantReadPlan)serviceType.GetField("DerivedOptionsPlan900_9024",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            var paths=(Metarill.Data.Queries.RedundantSharedParentPlan[])serviceType.GetField("OptionsAccountParentScope900_9024",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            var namePlan=cachedConsumer?null:Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                serviceType.GetField("ReadPlan900",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
            await AccountParentCandidateProbe.VerifyAsync(plan,paths,catalog.YzProjectId,global,logicalType,namePlan);
            Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,ns)));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,Path.GetDirectoryName(directory)!);}
    }

    /// <summary>保留原父链和附件配置，为全部来源页提供相同的账号归属。</summary>
    private static Metarill.Core.Metadata.MetadataCatalog AccountCatalog(bool shared,bool global)
    {
        var catalog=Catalog("shared_parent","string","int64",false,global?1:0,true,true);
        catalog.ConfigPages.RemoveAll(page=>page.Id=="206"||!shared&&page.Id=="205");
        catalog.ConfigMenus.RemoveAll(menu=>menu.ConfigPageId=="206"||!shared&&menu.ConfigPageId=="205");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="206"||field.ConfigColumnId=="91"||
            !shared&&(field.ConfigPageId=="205"||field.ConfigColumnId=="80"));
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="91"||!shared&&column.Id=="80");
        foreach(var configuredPage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"||page.Id is "301" or "401"))
            configuredPage.WhereSql+=" AND store_id=@current_store_id";
        foreach(var table in new[]{"2","3","4"})
            catalog.ConfigColumns.Add(new(){Id=table+"991",ConfigTableId=table,YzProjectId=catalog.YzProjectId,
                ColumnName="store_id",LogicalType=table=="4"?"string":"int64"});
        return catalog;
    }

    private static string Sql<T>(object query) where T:class=>((FreeSql.ISelect<T>)query).ToSql();

    /// <summary>同一原目录只改变来源存储声明，来源页、字段、菜单及目标链全部沿用原工厂。</summary>
    internal static Metarill.Core.Metadata.MetadataCatalog Catalog(string prefix,string type,string parent,bool shorter,int mask,bool noProject,bool files=false)
    {
        var catalog=GlobalSharedParentGenerationTests.Catalog(prefix,type,parent,shorter,mask,noProject,files);catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;return catalog;
    }
}
