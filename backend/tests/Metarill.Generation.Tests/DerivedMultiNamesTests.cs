using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>多选名称可以来自R0目标的单值联接，原ID数组与名称数组合同保持。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class DerivedMultiNamesTests
{
    /// <summary>多选确认、写入和名称反查使用同一目标页的精确范围，匹配字段可以不出现在页面上。</summary>
    [Theory]
    [InlineData(0,1,"physical")]
    [InlineData(1,1,"physical")]
    [InlineData(1,1,"account")]
    [InlineData(1,0,"derived-name")]
    [InlineData(0,0,"derived-name")]
    [InlineData(1,0,"derived-match")]
    [InlineData(0,0,"account")]
    [InlineData(1,0,"account-derived-name")]
    [InlineData(0,0,"derived-name-derived-match")]
    [InlineData(1,0,"account-derived-name-derived-match")]
    [InlineData(0,1,"physical",true)]
    [InlineData(1,1,"physical",true)]
    [InlineData(0,1,"physical-unowned-parent",true)]
    [InlineData(1,1,"physical-unowned-parent",true)]
    [InlineData(0,1,"physical-project-parent",true)]
    [InlineData(1,1,"physical-project-parent",true)]
    [InlineData(0,0,"physical",true)]
    [InlineData(0,0,"physical-unowned",true)]
    [InlineData(1,0,"account",true)]
    [InlineData(0,0,"derived-name-derived-match",true)]
    public async Task Multi_selection_save_and_import_use_target_exact_scope(int sourceMode,int targetMode,string kind,bool globalTarget=false)
    {
        const string ns="Example.MultiExactRange";
        var catalog=Catalog("multi_exact_range",false);
        catalog.ConfigTables.Single(item=>item.Id=="2").IsRongyu=sourceMode;
        catalog.ConfigTables.Single(item=>item.Id=="3").IsRongyu=targetMode;
        var derivedName=kind.Contains("derived-name",StringComparison.Ordinal);
        var derivedMatch=kind.Contains("derived-match",StringComparison.Ordinal);
        var account=kind.StartsWith("account",StringComparison.Ordinal);
        var storedParent=kind.EndsWith("-parent",StringComparison.Ordinal);
        var scoped=account&&targetMode==0||storedParent;
        var name=catalog.ConfigColumns.Single(item=>item.Id=="32");
        if(!derivedName)name.Extra.Clear();
        if(globalTarget)
        {
            catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(targetMode==0)
            {
                catalog.ConfigTables.Single(item=>item.Id=="4").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                catalog.ConfigPages.Single(item=>item.Id=="401").WhereSql="";
            }
            if(kind.StartsWith("physical-unowned",StringComparison.Ordinal))
            {
                var project=catalog.ConfigColumns.Single(item=>item.ConfigTableId=="3"&&item.ColumnName=="yz_project_id");
                catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigColumnId==project.Id);
                catalog.ConfigColumns.Remove(project);
            }
        }
        var scopeColumn=new ColumnMetadata{Id="381",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
            ColumnName="scope_code",LogicalType="string"};
        if(derivedMatch)
        {
            scopeColumn.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            scopeColumn.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");
        }
        catalog.ConfigColumns.Add(scopeColumn);
        catalog.ConfigColumns.Add(new(){Id="382",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
            ColumnName="store_id",LogicalType="int64"});
        var target=catalog.ConfigPages.Single(item=>item.Id=="301");
        target.WhereSql=kind switch
        {
            "physical-unowned-parent"=>"parent_id=@parentId AND name <> '停用字典'",
            "physical-project-parent"=>"yz_project_id=@current_yz_project_id AND parent_id=@parentId AND name <> '停用字典'",
            _=>account?"store_id=@current_store_id AND flag=87":""
        };
        if(account)
        {
            catalog.ConfigColumns.Add(new(){Id="383",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                ColumnName="flag",LogicalType="int32"});
            if(sourceMode==1&&scoped)
            {
                catalog.ConfigColumns.Add(new(){Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                    ColumnName="store_id",LogicalType="int64"});
                foreach(var sourcePage in catalog.ConfigPages.Where(item=>item.ConfigTableId=="2"))
                    sourcePage.WhereSql+=(sourcePage.WhereSql.Length==0?"":" AND ")+"store_id=@current_store_id";
            }
        }
        target.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("scope_code");
        // 旧测试目录使用相同的两个后台记录，所有候选页均应读取同一固定账号字段。
        foreach(var admin in catalog.YzAdminTypes)
            admin.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");

        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page=table.Pages.Single(item=>item.Source.Id=="201");
        var resolution=MultiSelectCompilation.Resolve(model,table,page,table.Columns.Single(item=>item.Source.Id=="25"));
        Assert.True(resolution.Definition is not null,resolution.Reason);
        var exact=Assert.IsType<ExactDataManageModel>(resolution.Definition.ExactTarget);
        Assert.Equal("scope_code",exact.Column.Source.ColumnName);
        Assert.Equal(derivedMatch,exact.Derived);
        Assert.DoesNotContain(model.Tables.Single(item=>item.Source.Id=="3").Pages.Single(item=>item.Source.Id=="301").Readable,
            item=>item.Source.ColumnName=="scope_code");

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-multi-exact-range");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var serviceCode=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MultiExactRangeSourceService.g.cs"));
            var saveStart=serviceCode.IndexOf("private async Task ValidateMulti201_25Async",StringComparison.Ordinal);
            var importStart=serviceCode.IndexOf("private async Task<JsonElement> ImportMulti201_25Async",StringComparison.Ordinal);
            Assert.True(saveStart>=0&&importStart>=0);
            if(globalTarget)
            {
                var targetCode=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MultiExactRangeTargetService.g.cs"));
                Assert.Contains("ResolveExactDataManage(\"301\",",targetCode);
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileGlobalCandidate(catalog,"3","301",["id"]));
                Assert.Throws<NotSupportedException>(()=>GlobalCrossTableTarget.RequireExactSingleCandidate(
                    catalog,catalog.ConfigTables.Single(item=>item.Id=="3"),target));
            }
            var save=serviceCode[saveStart..];
            var import=serviceCode[importStart..];
            Assert.Contains("""multiExactAuthorization.ResolveExactDataManage("301", "list", "real_name")""",save);
            Assert.Contains("""multiImportExactAuthorization.ResolveExactDataManage("301", "list", "real_name")""",import);
            Assert.Contains(scoped?"selectedFilters.Add(new(\"scope_code\", FixedReadComparison.In":
                derivedMatch?"ExactDataManageSql.ApplyDerived(query, session, global::Example.MultiExactRange.Generated.Services.MultiExactRangeTargetService.ExactReadPlan301":
                "ExactDataManageSql.Apply(query, session, \"scope_code\"",save);
            Assert.Contains(scoped||derivedName?"filters.Add(new(\"scope_code\", FixedReadComparison.In":
                derivedMatch?"ExactDataManageSql.ApplyDerived(query, session":"ExactDataManageSql.Apply(query, session, \"scope_code\"",import);
            Assert.True(import.IndexOf("multiImportExactAuthorization.ResolveExactDataManage",StringComparison.Ordinal)<
                import.IndexOf("var matches=",StringComparison.Ordinal));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType(ns+".Generated.Services.MultiExactRangeSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            if(scoped||derivedName)
            {
                var plan=Assert.IsType<NonRedundantReadPlan>(type.GetField("MultiDerivedPlan201_25",
                    System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null));
                var sql=plan.GetType().GetProperty("MySql",HiddenInstance)!.GetValue(plan)!;
                var fields=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(sql.GetType().GetProperty("Expressions",HiddenInstance)!.GetValue(sql));
                Assert.Contains("scope_code",fields.Keys);
                Assert.Equal(account&&scoped,plan.RequiresAccount);
                if(scoped)
                {
                    var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",HiddenInstance)!.GetValue(sql));
                    if(storedParent)
                    {
                        Assert.Contains("b.`parent_id`",scope);
                        Assert.Contains("multi_exact_range_parent",scope);
                        Assert.Equal("parent_id",sql.GetType().GetProperty("RequiredMultiParent",HiddenInstance)!.GetValue(sql));
                        Assert.Equal(kind=="physical-project-parent",scope.Contains("b.`yz_project_id`",StringComparison.Ordinal));
                        Assert.Contains("停用字典",Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(sql.GetType().GetField("constants",HiddenInstance)!.GetValue(sql)).Values);
                    }
                    else
                    {
                        Assert.Contains("b.`store_id`",scope);
                        Assert.Contains("b.`flag`",scope);
                    }
                    if(sourceMode==1)
                    {
                        var cache=Assert.IsType<NonRedundantReadPlan>(type.GetField("MultiCachePlan201_25_0",
                            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null));
                        Assert.Equal(account,cache.RequiresAccount);
                        Assert.Contains("CurrentRowsAsync(MultiCachePlan201_25_0.BindAccount(actor),selectedFilters",save);
                    }
                }
            }
            if(storedParent)
            {
                // 实际读计划或维护目录必须由来源行父键重算名称，无须继承操作人的角色过滤。
                object sourceRead;
                if(sourceMode==0)
                {
                    var reader=Assert.IsType<NonRedundantReadPlan>(type.GetField("ReadPlan201",
                        System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null));
                    sourceRead=reader.GetType().GetProperty("MySql",HiddenInstance)!.GetValue(reader)!;
                }
                else
                {
                    var maintenance=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                    var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                        maintenance.GetProperty("Catalog")!.GetValue(null));
                    Assert.Contains("multi_exact_range_target",published.MixedTargets);
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                        published.GetType().GetProperty("Plans",HiddenInstance)!.GetValue(published));
                    var plan=plans["2"]!;
                    sourceRead=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                }
                var labels=Assert.IsType<string>(sourceRead.GetType().GetMethod("Expression",HiddenInstance)!
                    .Invoke(sourceRead,["target_names"]));
                Assert.Contains("b.`parent_id`",labels);
                Assert.Contains("multi_exact_range_parent",labels);
                Assert.Equal(kind=="physical-project-parent",labels.Contains("multi_value.`yz_project_id`",StringComparison.Ordinal));
                Assert.DoesNotContain("`scope_code`",labels);
                // 两种来源存储分别验证原前端完整包和独立宿主编译。
                if((sourceMode==0)==(kind=="physical-unowned-parent"))
                {
                    var full=Path.Combine(directory,"app");
                    Assert.True(new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                    foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(full,operation);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>实际生成编译，同时证明显式与自动名称不落物理列。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Derived_multi_names_compile_in_original_crud_and_excel(bool automatic)
    {
        var catalog=Catalog("derived_multi",automatic);var before=JsonSerializer.Serialize(catalog);var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-multi");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.DerivedMulti");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            Assert.NotNull(assembly.GetType("Example.DerivedMulti.Generated.Services.DerivedMultiSourceService"));
            Assert.Equal(before,JsonSerializer.Serialize(catalog));
            Assert.DoesNotContain("target_names",MetadataStoragePolicy.ForTable(catalog,catalog.ConfigTables.Single(table=>table.Id=="2")).PhysicalColumns.Select(column=>column.ColumnName));
            Assert.DoesNotContain("name",MetadataStoragePolicy.ForTable(catalog,catalog.ConfigTables.Single(table=>table.Id=="3")).PhysicalColumns.Select(column=>column.ColumnName));
            Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,"Example.DerivedMulti")));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>固定整数终点参与候选、原 Excel、名称筛选和缓存闭包；真实生成程序集必须可初始化。</summary>
    [Theory]
    [InlineData(false,0,true,"int32","list")]
    [InlineData(false,1,false,"int64","edit")]
    [InlineData(true,0,false,"int64","edit")]
    [InlineData(true,1,true,"int32","list")]
    [InlineData(false,1,false,"decimal","edit")]
    [InlineData(true,0,true,"time","list")]
    [InlineData(false,1,true,"double","edit")]
    public async Task Derived_scalar_labels_complete_both_array_controls(bool checkbox,int mode,bool automatic,string type,string exportMode)
    {
        const string prefix="derived_integer",ns="Example.DerivedInteger";
        var catalog=Catalog(prefix,automatic);
        catalog.ConfigTables.Single(item=>item.Id=="2").IsRongyu=mode;
        var label=catalog.ConfigColumns.Single(item=>item.Id=="32");label.LogicalType=type;
        label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
        catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",YzProjectId=catalog.YzProjectId,ColumnName="reference_code",LogicalType=type});
        if(checkbox)
        {
            var control=catalog.ConfigColumns.Single(item=>item.Id=="25");
            control.ControlKind="MultiCheckBoxDatabase";
            control.ControlDetail="{\"tableId\":\"3\",\"pageId\":\"301\",\"nameField\":\"name\",\"whereSql\":\"parent_id=@parentId\"}";
        }
        var sourcePage=catalog.ConfigPages.Single(item=>item.Id=="201");
        sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="201"&&item.ConfigColumnId=="25");
        field.IsEdit=field.IsShow=1;field.Extra["isDetailShow"]=JsonSerializer.SerializeToElement(1);
        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(item=>item.Source.Id=="2");var page=source.Pages.Single(item=>item.Source.Id=="201");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        var expectedType=type switch{"int32"=>"int?","int64"=>"long?","decimal"=>"decimal?",_=>"TimeSpan?"};
        if(checkbox)
        {
            var def=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,source,page));
            Assert.True(def.DerivedName);Assert.True(def.TypedLabel);
            Assert.Contains($"NonRedundantReads.Value<{expectedType}>",DatabaseCheckboxRenderer.Service(model,source,page));
        }
        else
        {
            var def=Assert.Single(MultiSelectCompilation.ForPage(model,source,page));
            Assert.True(def.TypedLabel);Assert.Single(SelectionNameFilterCompilation.ForPage(model,source,page).Bindings);
        }
        if(mode==0||!checkbox)
            Assert.Contains(type switch{"int32"=>"int.TryParse(label","int64"=>"long.TryParse(label",_=>"MultiValueLabel.Parse"},ImportRenderer.Service(model,source,page));
        if(mode==1)
        {
            var maintenance=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("target_names",maintenance.MixedSourceColumns[source.Source.TableName]);
            Assert.Contains(prefix+"_company",maintenance.MixedTargets);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-integer-names");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.DerivedIntegerSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));Assert.NotNull(service.GetMethod("Export201Async"));

            // 联接别名与真实终点类型不一致时，完整功能审计必须拒绝。
            catalog.ConfigColumns.Single(item=>item.Id=="45").LogicalType="string";
            Assert.NotEmpty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,ns)));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>多选和复选的名称解析必须沿当前中间页读取，不借用同表的默认目标页。</summary>
    [Theory]
    [InlineData(false,0,false)]
    [InlineData(true,0,false)]
    [InlineData(false,1,false)]
    [InlineData(true,1,false)]
    [InlineData(false,0,true)]
    [InlineData(true,0,true)]
    [InlineData(false,1,true)]
    [InlineData(true,1,true)]
    [InlineData(false,0,false,"stored-dictionary")]
    [InlineData(false,1,false,"stored-dictionary")]
    [InlineData(false,0,false,"global-stored-dictionary")]
    [InlineData(false,1,false,"global-stored-dictionary")]
    [InlineData(true,0,false,"global-stored-dictionary")]
    [InlineData(true,1,false,"global-stored-dictionary")]
    [InlineData(false,0,false,"global-page-constant")]
    [InlineData(false,1,false,"global-page-constant")]
    [InlineData(true,0,false,"global-page-constant")]
    [InlineData(true,1,false,"global-page-constant")]
    [InlineData(false,0,false,"stored-account")]
    [InlineData(false,1,false,"stored-account")]
    [InlineData(true,0,false,"stored-account")]
    [InlineData(true,1,false,"stored-account")]
    [InlineData(false,0,false,"global-stored-account")]
    [InlineData(false,1,false,"global-stored-account")]
    [InlineData(true,0,false,"global-stored-account")]
    [InlineData(true,1,false,"global-stored-account")]
    [InlineData(false,0,false,"global-stored-page-account")]
    [InlineData(false,1,false,"global-stored-page-account")]
    [InlineData(true,0,false,"global-stored-page-account")]
    [InlineData(true,1,false,"global-stored-page-account")]
    public async Task Array_label_matching_uses_the_actual_nested_page(bool checkbox,int storage,bool globalAccount,string dictionaryMode="")
    {
        const string ns="Example.DerivedArrayScope";
        var catalog=Catalog("derived_array_scope",false);
        var source=catalog.ConfigTables.Single(table=>table.Id=="2");
        source.IsRongyu=storage;
        var companyTable=catalog.ConfigTables.Single(table=>table.Id=="4");
        var globalStoredPageAccount=dictionaryMode=="global-stored-page-account";
        var globalStoredAccount=dictionaryMode=="global-stored-account"||globalStoredPageAccount;
        var globalStored=dictionaryMode=="global-stored-dictionary"||globalStoredAccount;
        var globalPageConstant=dictionaryMode=="global-page-constant";
        var storedAccount=dictionaryMode=="stored-account"||globalStoredAccount;
        var hasAccount=globalAccount||storedAccount;
        var stored=dictionaryMode=="stored-dictionary"||globalStored||storedAccount;
        companyTable.IsRongyu=stored?1:0;
        var company=catalog.ConfigColumns.Single(column=>column.Id=="37");
        company.ControlDetail=JsonSerializer.Serialize(new{tableId="4",pageId="401",nameField="name",
            whereSql=globalPageConstant?"":"status=17"});
        if(globalStoredPageAccount)
        {
            company.LinkConfigTableId="";
            company.ControlDetail=JsonSerializer.Serialize(new{pageId="401",nameField="name",whereSql="status=17"});
        }
        var companyPage=catalog.ConfigPages.Single(page=>page.Id=="401");
        companyPage.WhereSql+=" AND status>=1";
        catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="status",LogicalType="int32"});
        if(globalStored||globalPageConstant)
        {
            companyTable.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="43");
            companyPage.WhereSql="status>=1";
        }
        if(globalAccount)
        {
            companyTable.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="43");
            catalog.ConfigColumns.Add(new(){Id="46",ConfigTableId="4",ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigColumns.Add(new(){Id="29",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"});
            companyPage.WhereSql="status>=1 AND store_id=@current_store_id";
            foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id))
                sourcePage.WhereSql+=" AND store_id=@current_store_id";
        }
        if(storedAccount)
        {
            // 物理字典按账号限定，List 覆盖使用实际多选目标行的持久表单值。
            catalog.ConfigColumns.AddRange([
                new(){Id="46",ConfigTableId="4",ColumnName="store_id",LogicalType="int64"},
                new(){Id="47",ConfigTableId="4",ColumnName="option_group",LogicalType="int32"},
                new(){Id="312",ConfigTableId="3",ColumnName="stored_group",LogicalType="int32"},
                new(){Id="29",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"}
            ]);
            catalog.ConfigPageColumns.Add(new(){Id="301312",ConfigPageId="301",ConfigColumnId="312",IsEdit=1,IsShow=1});
            companyPage.WhereSql+=" AND store_id=@current_store_id";
            if(storage==1)
                foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id))
                    sourcePage.WhereSql+=" AND store_id=@current_store_id";
        }
        if(!globalPageConstant)
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="301"&&field.ConfigColumnId=="37")
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new{
                    whereSql=storedAccount?"status=3 AND option_group=@formParameters.storedGroup":"status=3"
                }));
        if(checkbox)
        {
            var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
            control.ControlKind="MultiCheckBoxDatabase";
            control.ControlDetail="{\"tableId\":\"3\",\"pageId\":\"301\",\"nameField\":\"name\",\"whereSql\":\"parent_id=@parentId\"}";
        }
        RedundantMultiNameCacheTests.Published(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-array-scope");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.DerivedArrayScopeSourceService",true)!;
            var fieldName=checkbox?"DerivedCheckboxPlan201_25":"MultiDerivedPlan201_25";
            var plan=service.GetField(fieldName,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)?.GetValue(null);
            Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(plan);
            AssertActualPage(plan);
            if(storage==0)
            {
                var pageRead=service.GetField("ReadPlan201",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null);
                var read=AssertActualPage(pageRead);
                var filters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(read.GetType()
                    .GetProperty("ArrayNamePredicates",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(read));
                Assert.Contains(".`status`",filters["target_names"]);
                if(globalStoredAccount)
                {
                    // 名称筛选沿同一个字典页绑定门店和实际中间记录的表单值。
                    Assert.Contains(".`store_id`",filters["target_names"]);
                    Assert.Contains(".`stored_group`",filters["target_names"]);
                }
                AssertActualPage(service.GetField("ExportReadPlan201",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null));
            }
            else
            {
                if(!checkbox)
                    AssertActualPage(service.GetField("MultiCachePlan201_25_0",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null));
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                    assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType()
                    .GetProperty("Plans",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(maintenance));
                var maintenancePlan=plans[source.Id]!;
                var read=maintenancePlan.GetType().GetProperty("Read")!.GetValue(maintenancePlan)!;
                AssertConstants(read);
                Assert.Contains("derived_array_scope_company",maintenance.MixedTargets);
                if(hasAccount)
                {
                    const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                    var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,["target_names"]));
                    Assert.Contains("b.`store_id`",expression);
                    if(storedAccount)
                    {
                        Assert.Contains("multi_value.`stored_group`",expression);
                        var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                            read.GetType().GetProperty("Reverse",hidden)!.GetValue(read));
                        var dictionary=Assert.Single(reverse.Cast<object>(),entry=>
                            Equals(entry.GetType().GetProperty("TargetTable")!.GetValue(entry),"derived_array_scope_company"));
                        var dependencies=Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(
                            dictionary.GetType().GetProperty("Outputs")!.GetValue(dictionary));
                        Assert.Subset(dependencies["target_names"].ToHashSet(),new HashSet<string>{"store_id","option_group","status"});
                    }
                }
            }

            object AssertActualPage(object? value)
            {
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var fixedPlan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(value);
                Assert.Equal(hasAccount,fixedPlan.RequiresAccount);
                var actor=new Metarill.Core.Security.RuntimeActor(7,"sample",false,catalog.YzProjectId,"5"){StoreId=23};
                if(storedAccount)Assert.Throws<UnauthorizedAccessException>(()=>fixedPlan.BindAccount(actor with{StoreId=null}));
                var bound=fixedPlan.BindAccount(actor);
                var read=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
                var constants=AssertConstants(read);
                if(hasAccount)Assert.Contains(23L,constants.Values);
                return read;
            }

            IReadOnlyDictionary<string,object?> AssertConstants(object read)
            {
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(read.GetType()
                    .GetProperty("Constants",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(read));
                if(globalPageConstant)Assert.DoesNotContain(3,constants.Values);
                else Assert.Contains(3,constants.Values);
                Assert.DoesNotContain(17,constants.Values);
                if(stored||globalPageConstant)Assert.Contains(1,constants.Values);
                return constants;
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>保留原弹窗范围，名称导入额外使用当前页的固定条件和整行联动值。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    [InlineData(false,true,true)]
    [InlineData(false,false,false,true)]
    [InlineData(false,false,false,false,1,1)]
    [InlineData(false,true,false,true,1,0)]
    [InlineData(true,true,false,true,1,0,true)]
    [InlineData(false,false,false,false,1,1,false,1)]
    [InlineData(false,true,false,true,1,0,false,1)]
    [InlineData(true,true,false,true,1,0,true,1)]
    [InlineData(false,false,false,true,1,0,true,2)]
    [InlineData(false,true,false,true,1,0,true,3)]
    [InlineData(false,false,false,true,1,0,false,1,true)]
    [InlineData(false,true,false,true,1,0,true,2,true)]
    [InlineData(false,true,false,true,0,0,true,3,true)]
    public async Task Multi_excel_applies_control_conditions_in_addition_to_the_target_page(bool derived,bool overlay,
        bool targetAccount=false,bool joinedCondition=false,int sourceMode=0,int targetMode=0,bool exactTarget=false,int globalTarget=0,
        bool joinedTargetCondition=false)
    {
        const string ns="Example.MultiImportScope";
        var catalog=Catalog("multi_import_scope",false);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=sourceMode;
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetMode;
        var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        source.ControlDetail=JsonSerializer.Serialize(new{pageId="301",nameField="name",whereSql=Where(31)});
        var field=catalog.ConfigPageColumns.Single(column=>column.ConfigPageId=="201"&&column.ConfigColumnId==source.Id);
        if(overlay)field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new{whereSql=Where(32)}));
        if(!derived)
        {
            var name=catalog.ConfigColumns.Single(column=>column.Id=="32");
            name.Extra.Remove("isJoinColumn");
            name.Extra.Remove("columnFullName");
        }
        catalog.ConfigColumns.AddRange([
            new(){Id="28",ConfigTableId="2",ColumnName="segment",LogicalType="string"},
            new(){Id="38",ConfigTableId="3",ColumnName="segment",LogicalType="string"},
            new(){Id="39",ConfigTableId="3",ColumnName="sheet_status",LogicalType="int32"},
            new(){Id="310",ConfigTableId="3",ColumnName="store_id",LogicalType="int64"}]);
        if(joinedCondition)
        {
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="segment",LogicalType="string"});
            var segment=catalog.ConfigColumns.Single(column=>column.Id=="38");
            segment.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            segment.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.segment");
        }
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"))
            catalog.ConfigPageColumns.Add(new(){Id=page.Id+"28",ConfigPageId=page.Id,ConfigColumnId="28",IsEdit=1,IsShow=1});
        var target=catalog.ConfigPages.Single(page=>page.Id=="301");
        if(globalTarget!=0)
        {
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(targetMode==0)
            {
                catalog.ConfigTables.Single(table=>table.Id=="4").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                catalog.ConfigPages.Single(page=>page.Id=="401").WhereSql="";
            }
        }
        target.WhereSql=globalTarget switch
        {
            2=>"sheet_status<>99",
            3=>"yz_project_id=@current_yz_project_id AND sheet_status<>99",
            _=>target.WhereSql+" AND sheet_status<>99"
        };
        if(joinedTargetCondition)
        {
            catalog.ConfigColumns.Add(new(){Id="311",ConfigTableId="3",ColumnName="company_page_tag",LogicalType="string",
                Extra={["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("company.name")}});
            target.WhereSql+=" AND company_page_tag<>'隐藏字典项'";
            target.IsExport=1;
            target.Extra["exportMethod"]=JsonSerializer.SerializeToElement("list");
        }
        if(targetAccount)target.WhereSql+=" AND store_id=@current_store_id";
        if(sourceMode==1)
        {
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
            sourcePage.Extra["importMethod"]=JsonSerializer.SerializeToElement(overlay?"OverWriteByFirstColumn":"OnlyNew");
            sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(overlay?"edit":"list");
        }
        if(exactTarget)
        {
            target.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("sheet_status");
            foreach(var admin in catalog.YzAdminTypes)
                admin.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        }
        foreach(var member in catalog.ConfigColumns.Cast<MetadataRecord>().Concat(catalog.ConfigPageColumns))
            member.YzProjectId=catalog.YzProjectId;
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page201=table.Pages.Single(item=>item.Source.Id=="201");
        var resolved=MultiSelectCompilation.Resolve(model,table,page201,table.Columns.Single(item=>item.Source.Id=="25"));
        Assert.True(resolved.Definition is not null,resolved.Reason);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-multi-import-scope");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var generated=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/MultiImportScopeSourceService.g.cs"));
            var importAt=generated.IndexOf("private async Task<JsonElement> ImportMulti201_25Async",StringComparison.Ordinal);
            Assert.True(importAt>=0);
            var importCode=generated[importAt..];
            Assert.Contains("MultiImportCondition201_25.BindVariables",importCode);
            Assert.Contains("relationContext[\"segment\"]",importCode);
            Assert.Contains("AccountConditionVariables.Require(actor, \"current_store_id\")",importCode);
            var targetModel=model.Tables.Single(item=>item.Source.Id=="3");
            var targetPage=targetModel.Pages.Single(item=>item.Source.Id=="301");
            var scopedRead=FixedPageConditionCompilation.HasMultiTargetScope(model,targetModel,targetPage);
            Assert.Contains(targetAccount||joinedCondition||scopedRead?"condition:importCondition,currentRead:true":
                derived?"condition:importCondition.And(MultiPageCondition201_25)":
                "importCondition.ApplyConstants(query,session,\"multi_control_import_201_25\")",importCode);
            var untilImport=generated[..importAt];
            Assert.DoesNotContain("MultiImportCondition201_25.BindVariables",untilImport);
            if(sourceMode==1)
            {
                Assert.Contains("""RequirePagePermission("201","import")""",importCode);
                Assert.Contains("""if(authorizationOperation==RecordMutationOperation.Import)relationAuthorization.RequirePagePermission("201", "import");else relationAuthorization.RequirePagePermission("301", "list");""",untilImport);
                Assert.Contains("actor, RecordMutationOperation.Import, cancellationToken",untilImport);
                if(overlay)Assert.Contains("update, request.ParentId, actor, RecordMutationOperation.Import, cancellationToken",untilImport);
                if(joinedCondition)
                    Assert.Contains("PageAsync(MultiImportReadPlan201_25.BindAccount(actor)",importCode);
                if(exactTarget)
                {
                    Assert.Contains("""multiImportExactAuthorization.ResolveExactDataManage("301", "list", "real_name")""",importCode);
                    Assert.Contains("""filters.Add(new("sheet_status", FixedReadComparison.In""",importCode);
                }
            }
            Assert.Equal("segment",Assert.Single(ImportDependencyCompilation.ForPage(model,table,page201).Dependencies[source.Id]).Source.ColumnName);

            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.MultiImportScopeSourceService",true)!;
            const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var condition=Assert.IsType<Metarill.Data.Queries.FixedConditionSqlPlan>(service
                .GetField("MultiImportCondition201_25",staticPrivate)!.GetValue(null));
            var bound=condition.BindVariables(new Dictionary<string,object?>
            {
                ["parentId"]="9007199254741197",["current_store_id"]=23L,["formParameters.segment"]="A"
            });
            var clause=bound.GetType().GetMethod("RenderConstants",HiddenInstance)!
                .Invoke(bound,[new Metarill.Data.MySqlDatabaseProvider(),"excel",new Func<string,string>(name=>name)])!;
            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(clause.GetType().GetProperty("Parameters")!.GetValue(clause));
            Assert.Equal(globalTarget>=2?new object?[]{overlay?32:31,23L,"A"}:
                new object?[]{overlay?32:31,9007199254741197L,23L,"A"},parameters.Values);
            if(derived||targetAccount||joinedCondition||scopedRead)
            {
                var readField=joinedCondition?"MultiImportReadPlan201_25":"MultiDerivedPlan201_25";
                var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service
                    .GetField(readField,staticPrivate)!.GetValue(null));
                Assert.Equal(targetAccount,read.RequiresAccount);
                var mysql=read.GetType().GetProperty("MySql",HiddenInstance)!.GetValue(read)!;
                if(globalTarget!=0&&exactTarget)
                {
                    var sql=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",HiddenInstance)!.GetValue(mysql));
                    Assert.Equal(globalTarget is 1 or 3,sql.Contains("b.`yz_project_id`",StringComparison.Ordinal));
                    Assert.Equal(globalTarget==1?"parent_id":null,
                        mysql.GetType().GetProperty("RequiredMultiParent",HiddenInstance)!.GetValue(mysql));
                }
                foreach(var name in new[]{"sheet_status","segment","store_id"})
                    Assert.EndsWith(".`"+name+"`",Assert.IsType<string>(mysql.GetType()
                        .GetMethod("Expression",HiddenInstance)!.Invoke(mysql,[name])));
                if(joinedCondition)
                    Assert.Contains("LEFT JOIN `multi_import_scope_company`",Assert.IsType<string>(mysql.GetType()
                        .GetProperty("From",HiddenInstance)!.GetValue(mysql)));
                if(joinedTargetCondition)
                    AssertDictionaryScope(read);
            }

            if(joinedTargetCondition)
            {
                var dictionaryService=assembly.GetType(ns+".Generated.Services.MultiImportScopeTargetService",true)!;
                foreach(var name in new[]{"CandidateReadPlan301","ExportReadPlan301"})
                    AssertDictionaryScope(Assert.IsType<NonRedundantReadPlan>(
                        dictionaryService.GetField(name,staticPrivate)!.GetValue(null)));
                var dictionaryCode=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/MultiImportScopeTargetService.g.cs"));
                Assert.Contains("ApplyCondition(query,session,CrossConditionPlan301",dictionaryCode);
                Assert.Contains("KeyRowsAsync(CandidateReadPlan301",dictionaryCode);
            }

            if(sourceMode==1)
            {
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(assembly
                    .GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType()
                    .GetProperty("Plans",HiddenInstance)!.GetValue(maintenance));
                var sourcePlan=plans["2"]!;
                var read=sourcePlan.GetType().GetProperty("Read")!.GetValue(sourcePlan)!;
                var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",HiddenInstance)!
                    .Invoke(read,["target_names"]));
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    read.GetType().GetProperty("Constants",HiddenInstance)!.GetValue(read));
                Assert.Contains(".`sheet_status`",expression);
                Assert.Contains(99,constants.Values);
                Assert.DoesNotContain(overlay?32:31,constants.Values);
                Assert.DoesNotContain(".`segment`",expression);
                Assert.DoesNotContain(".`store_id`",expression);
                if(joinedTargetCondition)Assert.Contains("隐藏字典项",constants.Values);
            }
            if(sourceMode==1||joinedTargetCondition)
            {
                // 先装载精简生成程序集，再建立独立完整包，避免 SDK 将嵌套项目的源码编进探针。
                new FrontendPackager().Validate(catalog);
                var app=Path.Combine(directory,"app");
                Assert.True(new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
            }

            field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new
                {whereSql=Where(32)+" AND segment=@parentId"}));
            var rejected=MultiSelectCompilation.Resolve(model,table,page201,table.Columns.Single(item=>item.Source.Id=="25"));
            Assert.Null(rejected.Definition);
            Assert.Contains(joinedCondition?"未证明的父级条件":"父键必须沿用目标页",rejected.Reason);

            // 候选分页、字典导出和导入当前读都在各自的固定查询执行同一发布条件。
            void AssertDictionaryScope(NonRedundantReadPlan read)
            {
                var sql=read.GetType().GetProperty("MySql",HiddenInstance)!.GetValue(read)!;
                var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",HiddenInstance)!.GetValue(sql));
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    sql.GetType().GetProperty("Constants",HiddenInstance)!.GetValue(sql));
                Assert.Contains(constants,parameter=>Equals(parameter.Value,"隐藏字典项")&&scope.Contains(parameter.Key,StringComparison.Ordinal));
                Assert.Equal(globalTarget is 1 or 3,scope.Contains("b.`yz_project_id`",StringComparison.Ordinal));
                Assert.Equal(globalTarget==1?"parent_id":null,
                    sql.GetType().GetProperty("RequiredMultiParent",HiddenInstance)!.GetValue(sql));
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        string Where(int status)=>$"sheet_status>={status}"+
            (globalTarget>=2?"":" AND parent_id=@parentId")+" AND store_id=@current_store_id AND segment=@formParameters.segment";
    }

    /// <summary>备用字典按当前门店发布联接简称，名称筛选与 Excel 共用同一页范围。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task R0_array_alternate_page_publishes_its_own_label(bool detailExport) =>
        R0_array_page_override_uses_the_actual_target(false, true, true,
            dictionaryMode: detailExport ? "alternate-label-detail" : "alternate-label-list");

    /// <summary>原复选默认字典仅用固定状态及父级，备用字典额外绑定当前账号。</summary>
    [Fact]
    public Task R0_checkbox_alternate_page_uses_only_its_declared_account_scope() =>
        R0_array_page_override_uses_the_actual_target(true,true,true);

    /// <summary>原复选切换到备用字典后，使用该页开放的单值联接简称。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task R0_checkbox_alternate_page_uses_its_published_join_label(bool detailExport) =>
        R0_array_page_override_uses_the_actual_target(true,true,true,
            dictionaryMode:detailExport?"alternate-checkbox-label-detail":"alternate-checkbox-label-list");

    /// <summary>同一 R0 名称数组在不同业务页按各自的候选页匹配、显示和导出。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    [InlineData(false,true,true)]
    [InlineData(false,true,false,true)]
    [InlineData(true,true,false,true)]
    [InlineData(false,false,false,false,"stored-dictionary")]
    [InlineData(false,true,true,false,"global-dictionary")]
    [InlineData(true,true,true,false,"global-dictionary")]
    [InlineData(true,false,false,false,"global-owner")]
    [InlineData(true,true,true,false,"global-business-page")]
    [InlineData(false,false,false,false,"global-owner")]
    [InlineData(false,false,false,false,"global-stored-dictionary")]
    [InlineData(true,false,false,false,"global-stored-dictionary")]
    [InlineData(false,false,false,false,"global-stored-project")]
    [InlineData(true,false,false,false,"global-stored-project")]
    [InlineData(false,true,true,false,"global-stored-account")]
    [InlineData(true,true,true,false,"global-stored-account")]
    [InlineData(false,false,false,false,"global-stored-static")]
    [InlineData(true,false,false,false,"global-stored-static")]
    [InlineData(false,false,false,false,"global-stored-parent-only")]
    [InlineData(true,false,false,false,"global-stored-parent-only")]
    public async Task R0_array_page_override_uses_the_actual_target(bool checkbox,bool account,bool overlayOnlyAccount=false,
        bool differentSourceParents=false,string dictionaryMode="")
    {
        const string ns="Example.ArrayPageOverride";
        var catalog=Catalog("array_page_override",false);
        var alternateLabel=dictionaryMode is "alternate-label-list" or "alternate-label-detail" or
            "alternate-checkbox-label-list" or "alternate-checkbox-label-detail";
        catalog.ConfigTables.Single(table=>table.Id=="4").IsRongyu=dictionaryMode=="stored-dictionary"?1:0;
        if(dictionaryMode=="stored-dictionary")catalog.ConfigPages.Single(page=>page.Id=="401").WhereSql+=" AND status>=18";
        var storedGlobalDictionary=dictionaryMode.StartsWith("global-stored-",StringComparison.Ordinal);
        var globalDictionary=storedGlobalDictionary||dictionaryMode is "global-dictionary" or "global-owner" or "global-business-page";
        var projectCheckboxAccountOverride=checkbox&&overlayOnlyAccount&&!globalDictionary;
        if(storedGlobalDictionary)
        {
            var stored=catalog.ConfigTables.Single(table=>table.Id=="3");
            stored.IsRongyu=1;
            stored.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            var label=catalog.ConfigColumns.Single(column=>column.Id=="32");
            label.Extra.Remove("isJoinColumn");
            label.Extra.Remove("columnFullName");
            if(dictionaryMode=="global-stored-parent-only")
            {
                var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id");
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project.Id);
                catalog.ConfigColumns.Remove(project);
            }
        }
        else if(globalDictionary)
        {
            foreach(var table in catalog.ConfigTables.Where(table=>table.Id is "3" or "4"||dictionaryMode=="global-owner"&&table.Id=="2"))
                table.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="401").WhereSql="status>=18";
            if(checkbox&&dictionaryMode=="global-owner")
            {
                var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id");
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project.Id);
                catalog.ConfigColumns.Remove(project);
            }
        }
        catalog.ConfigColumns.Single(column=>column.Id=="37").ControlDetail=
            "{\"tableId\":\"4\",\"pageId\":\"401\",\"nameField\":\"name\",\"whereSql\":\"status=17\"}";
        catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="status",LogicalType="int32"});
        catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",ColumnName="status",LogicalType="int32"});
        if(account)catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",ColumnName="store_id",LogicalType="int64"});
        var original=catalog.ConfigPages.Single(page=>page.Id=="301");
        original.WhereSql=dictionaryMode switch
        {
            "global-owner" or "global-stored-static"=>"status>=31",
            "global-stored-parent-only"=>"parent_id=@parentId AND status>=31",
            "global-stored-project" or "global-stored-account"=>"yz_project_id=@current_yz_project_id AND status>=31",
            _=>original.WhereSql+" AND status>=31"+(account&&!overlayOnlyAccount?" AND store_id=@current_store_id":"")
        };
        var alternative=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;
        alternative.Id="302";
        if(dictionaryMode=="global-business-page")alternative.Extra["type"]=JsonSerializer.SerializeToElement(0);
        alternative.WhereSql=alternative.WhereSql.Replace("31","32",StringComparison.Ordinal);
        if(overlayOnlyAccount)alternative.WhereSql+=" AND store_id=@current_store_id";
        catalog.ConfigPages.Add(alternative);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="301").ToArray())
        {
            var clone=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            clone.Id="302"+field.ConfigColumnId;
            clone.ConfigPageId="302";
            catalog.ConfigPageColumns.Add(clone);
        }
        foreach(var (page,minimum) in new[]{("301",3),("302",9)})
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==page&&field.ConfigColumnId=="37")
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new{whereSql="status="+minimum}));
        if(checkbox)
        {
            var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
            control.ControlKind="MultiCheckBoxDatabase";
            control.ControlDetail=Checkbox("301");
        }
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="202");
        sourcePage.IsImport=sourcePage.IsExport=1;
        if(differentSourceParents)
        {
            catalog.ConfigColumns.Add(new(){Id="28",ConfigTableId="2",ColumnName="secondary_parent_id",
                LogicalType="int64",LinkConfigTableId="1"});
            sourcePage.WhereSql=sourcePage.WhereSql.Replace("parent_id=", "secondary_parent_id=",StringComparison.Ordinal);
        }
        var field201=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25");
        field201.IsShow=field201.IsEdit=1;
        field201.Extra["isDetailShow"]=JsonSerializer.SerializeToElement(1);
        var field202=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field201))!;
        field202.Id="20225";
        field202.ConfigPageId="202";
        field202.Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"pageId\":\"302\"}");
        if(alternateLabel)
        {
            catalog.ConfigColumns.Add(new(){Id="46",ConfigTableId="4",ColumnName="reference_code",LogicalType="decimal"});
            var shortName=new ColumnMetadata(){Id="40",ConfigTableId="3",ColumnName="short_name",LogicalType="decimal"};
            shortName.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            shortName.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
            catalog.ConfigColumns.Add(shortName);
            catalog.ConfigPageColumns.Add(new(){Id="30240",ConfigPageId="302",ConfigColumnId="40",IsShow=1,IsEdit=0});
            field202.Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"pageId\":\"302\",\"nameField\":\"short_name\"}");
            if(dictionaryMode.EndsWith("-detail",StringComparison.Ordinal))
            {
                sourcePage.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
                sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
            }
        }
        catalog.ConfigPageColumns.Add(field202);
        RedundantMultiNameCacheTests.Published(catalog);
        if(dictionaryMode=="global-stored-parent-only")
        {
            var target=catalog.ConfigTables.Single(table=>table.Id=="3");
            var parent=GlobalCrossTableTarget.StoredMultiParent(catalog,target,alternative,checkbox);
            Assert.Equal("parent_id",parent?.Target.ColumnName);
            Assert.Equal("1",parent?.Parent.Id);
            // 父键只证明父记录可见性，不能给字典页增加未声明的项目约束。
            Assert.Null(GlobalCrossTableTarget.StoredProjectMultiParent(catalog,target,alternative,checkbox));
        }
        if(globalDictionary)
        {
            var model=GenerationModel.Create(catalog,ns);
            var owner=model.Tables.Single(table=>table.Source.Id=="2");
            var consumer=owner.Pages.Single(page=>page.Source.Id=="202");
            var source=owner.Columns.Single(column=>column.Source.Id=="25");
            if(checkbox)
            {
                var checkboxResult=DatabaseCheckboxCompilation.Resolve(model,owner,consumer,source);
                Assert.True(checkboxResult.Definition is not null,checkboxResult.Reason);
                Assert.Equal("302",checkboxResult.Definition!.NameTargetPage!.Source.Id);
                Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(catalog,"2",["target_names"],
                    [],[],[],[new("25","202","301",true)]));
            }
            else
            {
                var resolved=MultiSelectCompilation.Resolve(model,owner,consumer,source);
                Assert.True(resolved.Definition is not null,resolved.Reason);
                Assert.Equal("302",resolved.Definition!.TargetPage.Source.Id);
                Assert.Empty(SelectionNameFilterCompilation.ForPage(model,owner,consumer).Gaps);
                // 精简宿主目录仍以实际页面覆盖为准，旧默认页不能冒充本页指定的目标。
                Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(catalog,"2",["target_names"],
                    [],[],[],[new("25","202","301",true)]));
            }
        }
        if (!checkbox && differentSourceParents)
        {
            // 两页可使用不同的来源外键，名称筛选和完整发布按各自页面证明范围。
            var model = GenerationModel.Create(catalog, ns);
            var source = model.Tables.Single(table => table.Source.Id == "2");
            foreach (var page in source.Pages)
            {
                var filter = SelectionNameFilterCompilation.ForPage(model, source, page);
                Assert.Empty(filter.Gaps);
                var name = Assert.Single(filter.Bindings);
                Assert.Equal("targetNames", name.FilterKey);
                Assert.Equal(SelectionNameFilterKind.JoinedJsonArrayAnyLike, name.Kind);
            }
            new FrontendPackager().Validate(catalog);
        }
        if(overlayOnlyAccount)
        {
            var target=catalog.ConfigTables.Single(item=>item.Id=="3");
            // 两种原控件都可用父级和固定状态限定默认页，只有备用页声明账号条件。
            Assert.True(NonRedundantReads.IsScopedMultiTarget(catalog,target,"301"));
            Assert.True(NonRedundantReads.IsScopedMultiTarget(catalog,target,"302"));
        }
        if(checkbox)
        {
            var model=GenerationModel.Create(catalog,ns);
            var source=model.Tables.Single(table=>table.Source.Id=="2");
            var adjusted=Assert.Single(DatabaseCheckboxCompilation.ForService(model,source,source.Pages.Single(page=>page.Source.Id=="202")));
            Assert.Equal("302",adjusted.NameTargetPage!.Source.Id);
            Assert.Contains(adjusted.Scopes,scope=>scope.Source=="parent"&&scope.Column.Source.ColumnName=="parent_id");
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-r0-array-page-override");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            if(alternateLabel&&!checkbox)
            {
                var frontend=Path.Combine(directory,"generated","frontend","pages","yzp");
                var baseDetail=await File.ReadAllTextAsync(Path.Combine(frontend,"array_page_override_source-detail-201.vue"));
                var otherDetail=await File.ReadAllTextAsync(Path.Combine(frontend,"array_page_override_source-detail-202.vue"));
                Assert.Contains("selected-name-field=\"name\"",baseDetail);
                Assert.Contains("selected-name-field=\"shortName\"",otherDetail);
                Assert.Contains("selectedNames=\"entity.targetNames\"",otherDetail);
                Assert.Contains("302",otherDetail);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.ArrayPageOverrideSourceService",true)!;
            var generatedService=await File.ReadAllTextAsync(Path.Combine(directory,"generated","Services","ArrayPageOverrideSourceService.g.cs"));
            var actor=new Metarill.Core.Security.RuntimeActor(7,"sample",false,catalog.YzProjectId,"5"){StoreId=23};
            foreach(var (page,condition,otherCondition,root) in new[]{("201",3,9,31),("202",9,3,32)})
            {
                var read=Read("ReadPlan"+page);
                var values=Parameters(read);
                if(!storedGlobalDictionary)
                {
                    Assert.Contains(condition,values);
                    Assert.DoesNotContain(otherCondition,values);
                    Assert.DoesNotContain(17,values);
                }
                else Assert.DoesNotContain(page=="201"?32:31,values);
                var usesAccount=account&&(!overlayOnlyAccount||page=="202");
                Assert.Equal(usesAccount,values.Contains(23L));
                if(usesAccount||!checkbox||storedGlobalDictionary||projectCheckboxAccountOverride)Assert.Contains(root,values);
                if(projectCheckboxAccountOverride)Assert.DoesNotContain(page=="201"?32:31,values);
                var predicates=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(read.GetType()
                    .GetProperty("ArrayNamePredicates",HiddenInstance)!.GetValue(read));
                Assert.Contains(".`status`",predicates["target_names"]);
                if(alternateLabel)
                {
                    Assert.Equal(page=="202",predicates["target_names"].Contains("`reference_code`",StringComparison.Ordinal));
                    var export=Read("ExportReadPlan"+page);
                    var exportPredicates=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(export.GetType()
                        .GetProperty("ArrayNamePredicates",HiddenInstance)!.GetValue(export));
                    Assert.Equal(page=="202",exportPredicates["target_names"].Contains("`reference_code`",StringComparison.Ordinal));
                    Assert.Equal(page=="202",Parameters(export).Contains(23L));
                    if(checkbox&&page=="202")
                    {
                        var candidate=Read("DerivedCheckboxPlan202_25");
                        var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(candidate.GetType()
                            .GetProperty("Expressions",HiddenInstance)!.GetValue(candidate));
                        Assert.Contains("`reference_code`",expressions["short_name"]);
                    }
                }
                if(dictionaryMode=="global-stored-parent-only")
                {
                    Assert.Contains("b.`parent_id`",predicates["target_names"]);
                    Assert.Contains("array_page_override_parent",predicates["target_names"]);
                    Assert.Contains(".`yz_project_id`",predicates["target_names"]);
                }
                if(differentSourceParents)
                {
                    var (current,other)=page=="201"?("parent_id","secondary_parent_id"):("secondary_parent_id","parent_id");
                    Assert.Contains("b.`"+current+"`",predicates["target_names"]);
                    Assert.DoesNotContain("b.`"+other+"`",predicates["target_names"]);
                    if (!checkbox)
                    {
                        var request = new PageRequest { ParentId = "9007199254740995" };
                        request.Filters.Add("targetNames", JsonSerializer.SerializeToElement("张三"));
                        var readFilters = service.GetMethod("ReadFilters" + page,
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                        var filters = Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(
                            readFilters.Invoke(null, [request, actor]));
                        Assert.Contains(new FixedReadFilter(current, FixedReadComparison.Equal, 9007199254740995L), filters);
                        Assert.DoesNotContain(filters, filter => filter.Field == other);
                        Assert.Contains(new FixedReadFilter("target_names", FixedReadComparison.JsonArrayAnyContains, "张三"), filters);
                    }
                }

                var nameField=(checkbox?"DerivedCheckboxPlan":"MultiDerivedPlan")+page+"_25";
                var storedPhysical=storedGlobalDictionary&&
                    service.GetField(nameField,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static) is null;
                var match=storedPhysical?null:Read(nameField);
                if(!storedGlobalDictionary)
                {
                    Assert.Contains(condition,Parameters(match!));
                    Assert.DoesNotContain(otherCondition,Parameters(match!));
                    if(!checkbox)Assert.Contains(condition,Parameters(Read("ExportReadPlan"+page)));
                    if(alternateLabel&&!checkbox)Assert.Equal(page=="202",Parameters(match!).Contains(23L));
                    if(projectCheckboxAccountOverride)
                    {
                        // 复选候选和 Excel 名称反查可把物理范围作为独立条件和名称计划一起传入。
                        var matchValues=Parameters(match!).ToList();
                        var suffix=page+"_25";
                        var scopeField=service.GetField("CheckboxTargetCondition"+suffix,
                            System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
                        if(scopeField?.GetValue(null) is FixedConditionSqlPlan scope)
                        {
                            Assert.Contains("var publishedCondition=CheckboxTargetCondition"+suffix,generatedService);
                            Assert.Contains(generatedService.Split('\n'),line=>
                                line.Contains(".PageAsync(DerivedCheckboxPlan"+suffix+".BindAccount(actor)",StringComparison.Ordinal)&&
                                line.Contains("condition:condition",StringComparison.Ordinal));
                            using var command=new MySqlConnector.MySqlCommand();
                            using var session=new Metarill.Data.DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                                ConnectionString="Server=localhost;Database=offline;User ID=unused"});
                            _=scope.BindAccount(actor).BindConstants(command,session,"checkboxScope");
                            matchValues.AddRange(command.Parameters.Cast<MySqlConnector.MySqlParameter>().Select(parameter=>parameter.Value));
                        }
                        foreach(var scopedValues in new[]{matchValues.AsEnumerable(),Parameters(Read("ExportReadPlan"+page))})
                        {
                            Assert.Contains(root,scopedValues);
                            Assert.DoesNotContain(page=="201"?32:31,scopedValues);
                            Assert.Equal(usesAccount,scopedValues.Contains(23L));
                        }
                    }
                }
                else if(!checkbox)Assert.Contains(root,Parameters(Read("ExportReadPlan"+page)));
                if(globalDictionary)
                {
                    Assert.Contains("b.`yz_project_id`",Assert.IsType<string>(read.GetType().GetProperty("Scope",HiddenInstance)!.GetValue(read)));
                    if(storedPhysical)
                    {
                        const System.Reflection.BindingFlags privateStatic=System.Reflection.BindingFlags.NonPublic|
                            System.Reflection.BindingFlags.Static;
                        var suffix=page+"_25";
                        var conditionField=checkbox?service.GetField("CheckboxGlobalCondition"+suffix,privateStatic)??
                            service.GetField("CheckboxTargetCondition"+suffix,privateStatic):
                            service.GetField("MultiPageCondition"+suffix,privateStatic);
                        var fixedCondition=Assert.IsType<FixedConditionSqlPlan>(conditionField?.GetValue(null));
                        Assert.Equal(usesAccount,fixedCondition.Variables.Contains("current_store_id"));
                        var bound=fixedCondition.BindVariables(new Dictionary<string,object?>{{"current_store_id",23L}});
                        using var command=new MySqlConnector.MySqlCommand();
                        using var session=new Metarill.Data.DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                            ConnectionString="Server=localhost;Database=offline;User ID=unused"});
                        Assert.Contains("status",bound.BindConstants(command,session,"scope"));
                        Assert.Contains(root,command.Parameters.Cast<MySqlConnector.MySqlParameter>().Select(parameter=>parameter.Value));
                    }
                    else
                    {
                        Assert.Contains(root,Parameters(match!));
                        if(checkbox||storedGlobalDictionary)
                        {
                            var targetScope=Assert.IsType<string>(match!.GetType().GetProperty("Scope",HiddenInstance)!.GetValue(match));
                            Assert.Equal(dictionaryMode is not ("global-owner" or "global-stored-static" or "global-stored-parent-only"),
                                targetScope.Contains("b.`yz_project_id`",StringComparison.Ordinal));
                            Assert.Equal(usesAccount,Parameters(match).Contains(23L));
                        }
                    }
                }
                if(dictionaryMode=="stored-dictionary")
                {
                    Assert.Contains(18,values);
                    Assert.Contains(18,Parameters(match!));
                    Assert.Contains(18,Parameters(Read("ExportReadPlan"+page)));
                }
                Assert.NotNull(service.GetMethod("Import"+page+"Async"));
                Assert.NotNull(service.GetMethod("Export"+page+"Async"));
            }

            if(globalDictionary||alternateLabel)
            {
                new FrontendPackager().Validate(catalog);
                var app=Path.Combine(directory,"app");
                Assert.True(new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
            }
            if(alternateLabel)
            {
                if(checkbox)
                    Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(catalog,"2",["target_names"],
                        [],[],[],[new("25","202","301",true)]));
                var published=catalog.ConfigPageColumns.Single(field=>field.Id=="30240");
                published.IsShow=0;
                var target=catalog.ConfigTables.Single(table=>table.Id=="3");
                Assert.False(NonRedundantReads.IsScopedMultiTarget(catalog,target,"302"));
                Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(catalog,"2",["target_names"],
                    [],[],[],[new("25","202","302",true)]));
            }

            object Read(string field)
            {
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service
                    .GetField(field,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.GetValue(null));
                var bound=plan.BindAccount(actor);
                return bound.GetType().GetProperty("MySql",HiddenInstance)!.GetValue(bound)!;
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        static string Checkbox(string pageId)=>JsonSerializer.Serialize(new{tableId="3",pageId,nameField="name",whereSql="parent_id=@parentId"});
        static IEnumerable<object?> Parameters(object read)=>Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(read.GetType()
            .GetProperty("Constants",HiddenInstance)!.GetValue(read)).Values;
    }

    private const System.Reflection.BindingFlags HiddenInstance=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;

    /// <summary>同一公司表参与两个角色，原候选、Excel 和 R1 维护须源自同一固定路径。</summary>
    [Theory]
    [InlineData(false,0,"string","int64")]
    [InlineData(false,1,"int64","string")]
    [InlineData(true,0,"int64","string")]
    [InlineData(true,1,"string","string")]
    public async Task Multi_hop_labels_keep_original_array_endpoints(bool checkbox,int mode,string firstKey,string secondKey)
    {
        const string prefix="derived_roles",ns="Example.DerivedRoles";
        var catalog=Catalog(prefix,automatic:mode==1);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=mode;
        catalog.ConfigColumns.Single(column=>column.Id=="37").LogicalType=firstKey;
        catalog.ConfigColumns.Single(column=>column.Id=="32").Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.supervisor.name");
        catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="supervisor_id",LogicalType=secondKey,
            ControlKind="List",LinkConfigTableId="4",ControlDetail="{\"tableId\":\"4\",\"nameField\":\"id\"}"});
        if(checkbox)
        {
            var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
            control.ControlKind="MultiCheckBoxDatabase";
            control.ControlDetail="{\"tableId\":\"3\",\"pageId\":\"301\",\"nameField\":\"name\",\"whereSql\":\"parent_id=@parentId\"}";
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-multi-roles");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var model=GenerationModel.Create(catalog,ns);
            Assert.Empty(GenerationCapabilityAudit.Collect(model));
            new FrontendPackager().Validate(catalog);
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var source=assembly.GetType(ns+".Generated.Services.DerivedRolesSourceService",true)!;
            var target=assembly.GetType(ns+".Generated.Services.DerivedRolesTargetService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(source.TypeHandle);
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(target.TypeHandle);
            Assert.NotNull(source.GetMethod("Import201Async"));
            Assert.NotNull(source.GetMethod("Export201Async"));
            if(mode==1)
                Assert.Contains(prefix+"_company",MixedRelationPropagationCompilation.ForModel(model).MixedTargets);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>没有自树同伴的R1多选也必须独立生成编译，并发布完整物理缓存传播计划。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Redundant_multi_alone_compiles_and_publishes_derived_cache(bool automatic, bool linkedPage)
    {
        var catalog = Catalog("r1_multi", automatic);
        var sourceTable = catalog.ConfigTables.Single(table => table.Id == "2");
        sourceTable.IsRongyu = 1;
        if (linkedPage)
        {
            var field = catalog.ConfigColumns.Single(column => column.Id == "25");
            field.LinkConfigTableId = "";
            field.ControlDetail = """{"pageId":null,"nameField":"name"}""";
        }
        var before = JsonSerializer.Serialize(catalog);
        var model = GenerationModel.Create(catalog, "Example.R1Multi");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        Assert.Contains("target_names", MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns[sourceTable.TableName]);
        Assert.Contains("target_names", MetadataStoragePolicy.ForTable(catalog, sourceTable).PhysicalColumns.Select(column => column.ColumnName));
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r1-derived-multi-alone");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), model.Namespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(model.Namespace + ".Generated.Services.R1MultiSourceService", throwOnError: true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var maintenance = Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(assembly.GetType(
                model.Namespace + ".Generated.GeneratedRelationMaintenance", throwOnError: true)!.GetProperty("Catalog")!.GetValue(null));
            Assert.Contains("target_names", maintenance.MixedSourceColumns[sourceTable.TableName]);
            Assert.Equal(before, JsonSerializer.Serialize(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>同一字典的全称和页级简称各自维护，重新装载精简目录时仍有可核对的来源配置。</summary>
    [Theory]
    [InlineData(false,"string",false)]
    [InlineData(false,"string",true)]
    [InlineData(true,"decimal",true)]
    public async Task Redundant_multi_keeps_page_override_in_maintenance(bool automatic,string type,bool derivedTitle)
    {
        const string ns="Example.PageMultiMaintenance";
        var catalog=Catalog("relation",automatic);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
        MultiPageNameCacheTests.AddTitlePage(catalog);
        if(derivedTitle)
        {
            var label=catalog.ConfigColumns.Single(column=>column.Id=="38");
            label.LogicalType=type;
            label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="reference_code",LogicalType=type});
        }
        if(automatic)
        {
            var root=catalog.ConfigColumns.Single(column=>column.Id=="32");
            root.Extra.Remove("isJoinColumn");
            root.Extra.Remove("columnFullName");
        }
        var page=catalog.ConfigPages.Single(item=>item.Id=="204");
        page.IsImport=page.IsExport=1;
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(automatic?"edit":"list");
        if(automatic)page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="204"&&field.ConfigColumnId=="25")
            .Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigMenus.Add(new(){Id="9001",Name="来源简称",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
            Kind="GENERATED_PAGE",ConfigPageId="204"});

        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(table=>table.Source.Id=="2");
        var view=owner.Pages.Single(item=>item.Source.Id=="204");
        var resolved=MultiSelectCompilation.Resolve(model,owner,view,owner.Columns.Single(column=>column.Source.Id=="25"));
        Assert.True(resolved.Definition is not null,resolved.Reason);
        Assert.Equal("title",resolved.Definition!.Name.Source.ColumnName);
        Assert.Empty(SelectionNameFilterCompilation.ForPage(model,owner,view).Gaps);
        var maintenance=MixedRelationPropagationCompilation.ForModel(model);
        Assert.Equal(new[]{"target_names","target_titles"},maintenance.MixedSourceColumns["relation_source"]);
        Assert.Contains("relation_company",maintenance.MixedTargets);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-multi-page-maintenance");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(assembly
                .GetType(ns+".Generated.GeneratedRelationMaintenance",true)!
                .GetProperty("Catalog")!.GetValue(null));
            Assert.Equal(maintenance.MixedSourceColumns["relation_source"],published.MixedSourceColumns["relation_source"]);
            Assert.Contains("relation_company",published.MixedTargets);
            foreach(var field in new[]{"target_names","target_titles"})
                Assert.Equal(MaintenanceExpression(maintenance,field),MaintenanceExpression(published,field));
            if(derivedTitle)Assert.Contains("`reference_code`",MaintenanceExpression(published,"target_titles"));
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationSourceService.g.cs"));
            Assert.Contains("MultiCachePlan204_25",service);
            Assert.Contains("ImportMulti204_25Async",service);
            var package=new ApplicationPackager().Create(catalog,Path.Combine(directory,"application"),ns,
                NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);

            var physical=RelationPropagationCompilation.Definitions(RelationPropagationCompilation.Bindings(model));
            var derived=RelationPropagationCompilation.Definitions(RelationPropagationCompilation.DerivedBindings(model));
            var proof=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,[..physical,..derived]);
            var overrideField=proof.ConfigPageColumns.Single(field=>field.ConfigPageId=="204"&&field.ConfigColumnId=="25");
            var overrideValue=overrideField.Extra["controlDetail"];
            overrideField.Extra.Remove("controlDetail");
            Assert.Throws<NotSupportedException>(()=>Metarill.Data.Relations.DerivedCrossTableCaches.Validate(proof,derived,physical));
            overrideField.Extra["controlDetail"]=overrideValue;
            var publishedLabel=proof.ConfigPageColumns.Single(field=>field.ConfigPageId=="301"&&field.ConfigColumnId=="38");
            publishedLabel.IsShow=publishedLabel.IsEdit=0;
            Assert.Throws<NotSupportedException>(()=>Metarill.Data.Relations.DerivedCrossTableCaches.Validate(proof,derived,physical));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        static string MaintenanceExpression(Metarill.Data.Relations.RelationMaintenanceCatalog catalog,string field)
        {
            var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(catalog.GetType()
                .GetProperty("Plans",HiddenInstance)!.GetValue(catalog));
            var plan=plans["2"]!;
            var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
            return Assert.IsType<string>(read.GetType().GetMethod("Expression",HiddenInstance)!.Invoke(read,[field]));
        }
    }

    /// <summary>完整包按原源码构建并挂载原Vue，更新不覆盖手写partial或组件。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Full_derived_multi_package_preserves_original_vue_and_handwritten_service(bool automatic)
    {
        var root=NonRedundantApplicationFixture.Root();var catalog=Catalog("relation",automatic);catalog.ConfigMenus.Add(new(){Id="9001",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Name="来源",Kind="GENERATED_PAGE",ConfigPageId="201"});var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-multi-full");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            Assert.True(new ApplicationPackager().Create(catalog,output,"Example.DerivedMultiApplication",root).FrontendIncluded);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            foreach(var component in new[]{"common/yzp_runtime/multiSelectFieldMixin.js","common/yzp_runtime/selectionPageMixin.js"})Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin",component)),File.ReadAllBytes(Path.Combine(output,"frontend",component)));
            var start=new System.Diagnostics.ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add(Path.Combine(root,"backend/tests/Metarill.Generation.Tests/GeneratedMultiSelectVueProbe.mjs"));start.ArgumentList.Add(output);using var process=System.Diagnostics.Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await process.WaitForExitAsync(timeout.Token);}catch(Exception error){await SharedSourceBuildGate.StopOwnProcessAsync(process,stdout,stderr,error);throw;}Assert.True(process.ExitCode==0,await stdout+await stderr);
            using(var capabilities=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/generation-capabilities.json")))){var subset=Assert.Single(capabilities.RootElement.GetProperty("supportedControlSubsets").EnumerateArray(),item=>item.GetProperty("controlKind").GetString()=="MultiSelectPage");Assert.True(subset.GetProperty("derivedNameSupported").GetBoolean());Assert.False(subset.GetProperty("renamePropagationSupported").GetBoolean());}
            var hand=Path.Combine(output,"backend/generated/Services/RelationSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 派生多选手写保护。\n");var bytes=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(catalog,candidate,"Example.DerivedMultiApplication",root);var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原多选的导入计划按实际发布页的联接名称条件读取。</summary>
    [Fact]
    public async Task Published_join_name_condition_is_used_for_multi_import()
    {
        const string ns = "Example.JoinConditionMulti";
        var catalog=Catalog("derived_multi",false);
        catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql+=" AND name='允许公司'";
        new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-multi-published-condition");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType(ns+".Generated.Services.DerivedMultiSourceService",true)!;
            var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(type
                .GetField("MultiDerivedPlan201_25",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
            var sql=plan.GetType().GetProperty("MySql",HiddenInstance)!.GetValue(plan)!;
            var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",HiddenInstance)!.GetValue(sql));
            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                sql.GetType().GetProperty("Constants",HiddenInstance)!.GetValue(sql));
            Assert.Contains(parameters,parameter=>Equals(parameter.Value,"允许公司")&&scope.Contains(parameter.Key,StringComparison.Ordinal));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>坏名称、隐藏声明和未接线缓存仍须在完整包落盘前拒绝。</summary>
    [Theory][InlineData("global")][InlineData("hiddenName")][InlineData("credential")][InlineData("array")][InlineData("broken")][InlineData("cycle")][InlineData("decimalKey")][InlineData("redundantBadCache")][InlineData("hiddenBad")]
    public void Invalid_derived_multi_is_rejected_before_staging(string kind)
    {
        var c=Catalog("derived_multi",false);var name=c.ConfigColumns.Single(column=>column.Id=="32");
        if(kind=="global")c.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(kind=="hiddenName")c.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="301"&&field.ConfigColumnId=="32");
        if(kind=="credential"){c.ConfigColumns.Single(column=>column.Id=="42").ColumnName="password";name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.password");}
        if(kind=="array")c.ConfigColumns.Single(column=>column.Id=="42").ControlKind="FileLibrary";
        if(kind is "broken" or "hiddenBad")name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("missing.name");
        if(kind=="hiddenBad")c.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="25");
        if(kind=="cycle"){name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("self.name");c.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",ColumnName="self_id",LogicalType="int64",LinkConfigTableId="3",ControlKind="List",ControlDetail="{\"tableId\":\"3\",\"nameField\":\"id\"}"});}
        if(kind=="decimalKey")c.ConfigColumns.Single(column=>column.Id=="37").LogicalType="decimal";
        if(kind=="redundantBadCache"){c.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;c.ConfigColumns.Single(x=>x.Id=="27").IsVirtualColumn=1;}
        var output=Path.Combine(Path.GetTempPath(),"metarill-derived-multi-reject",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(c,output,"Example.InvalidDerivedMulti",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));
    }
    /// <summary>冗余字典的联接副本仅在实际候选页开放时可通过完整包发布。</summary>
    [Fact]
    public async Task Redundant_target_join_name_requires_its_published_projection()
    {
        const string ns = "Example.StoredMultiTarget";
        var catalog = Catalog("derived_multi",false);
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=1;
        var model = GenerationModel.Create(catalog,ns);
        var source = model.Tables.Single(table=>table.Source.Id=="2");
        var page = source.Pages.Single(item=>item.Source.Id=="201");
        var relation = Assert.Single(MultiSelectCompilation.ForPage(model,source,page));
        Assert.True(relation.HasProjectStoredLabel);
        Assert.Equal(("301","32"),(relation.TargetPage.Source.Id,relation.Name.Source.Id));

        var boundary = Path.Combine(Path.GetTempPath(),"metarill-derived-multi-physical-gate");
        var directory = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var root = NonRedundantApplicationFixture.Root();
            var packager = new ApplicationPackager();
            Assert.True(packager.Create(catalog,Path.Combine(directory,"published"),ns,root).FrontendIncluded);

            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="301"&&field.ConfigColumnId=="32");
            var unpublished = Path.Combine(directory,"unpublished");
            var error = Assert.ThrowsAny<InvalidOperationException>(()=>packager.Create(catalog,unpublished,ns,root));
            Assert.Contains("名称字段不在目标页可读投影或类型未支持",error.Message);
            Assert.False(Directory.Exists(unpublished));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>冗余多选的独立维护目录保留旧关联页和实际联接名称。</summary>
    [Theory]
    [InlineData("null", false)]
    [InlineData("\"   \"", false)]
    [InlineData("\"\\u001c\"", false)]
    [InlineData("\u001c\u3000", true)]
    public void Legacy_linked_multi_page_survives_publication(string pageSetting, bool entireDetail)
    {
        const string ns = "Example.LegacyLinkedMulti";
        var catalog = Catalog("legacy_linked_multi", automatic: false);
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 1;
        var field = catalog.ConfigColumns.Single(column => column.Id == "25");
        Assert.Equal("301", field.Extra["linkConfigPageId"].ToString());
        var baseline = Compile();
        field.LinkConfigTableId = "";
        field.ControlDetail = entireDetail ? pageSetting : "{\"pageId\":" + pageSetting + ",\"nameField\":\"name\"}";

        var model = GenerationModel.Create(catalog, ns);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = source.Pages.Single(item => item.Source.Id == "201");
        var relation = Assert.Single(MultiSelectCompilation.ForPage(model, source, page));
        Assert.Equal("301", relation.TargetPage.Source.Id);
        Assert.Equal("32", relation.Name.Source.Id);
        Assert.Equal(baseline, Compile());

        string[] Compile()
        {
            var current = GenerationModel.Create(catalog, ns);
            var definitions = RelationPropagationCompilation.Definitions(RelationPropagationCompilation.DerivedBindings(current));
            Assert.Contains(definitions, item => item.ForeignColumnId == field.Id && item.ValueColumnId == "32");
            var published = GenerationMetadataPublisher.ForRelations(catalog);
            var dictionary = published.ConfigPages.Single(item => item.Id == "301");
            Assert.Equal("2", dictionary.Extra.GetValueOrDefault("type").ToString());
            var mappings = published.ConfigPageColumns.Where(item => item.ConfigPageId == "301").ToArray();
            Assert.Contains(mappings, mapping => mapping.ConfigColumnId == "32" && mapping.IsVisibleInGrid());
            var maintenance = MixedRelationPropagationCompilation.ForModel(current);
            Assert.Contains("legacy_linked_multi_company", maintenance.MixedTargets);
            return maintenance.MixedSourceColumns["legacy_linked_multi_source"].ToArray();
        }
    }

    /// <summary>目标name由company.name派生，其他页面和多选根定义沿原元数据。</summary>
    internal static MetadataCatalog Catalog(string prefix,bool automatic)
    {
        var c=NonRedundantMultiSelectionTests.Catalog(prefix);c.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;
        var name=c.ConfigColumns.Single(column=>column.Id=="32");name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");
        c.ConfigTables.Add(new(){Id="4",TableName=prefix+"_company",IsRongyu=1});
        c.ConfigColumns.AddRange([new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="42",ConfigTableId="4",ColumnName="name",LogicalType="string"},new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},new(){Id="44",ConfigTableId="4",ColumnName="delete_no",LogicalType="datetime"},new(){Id="37",ConfigTableId="3",ColumnName="company_id",LogicalType="int64",LinkConfigTableId="4",ControlKind="List",ControlDetail="{\"tableId\":\"4\",\"nameField\":\"name\"}"}]);
        c.ConfigPages.Add(new(){Id="401",ConfigTableId="4",WhereSql="yz_project_id=@current_yz_project_id"});
        c.ConfigPageColumns.Add(new(){Id="40142",ConfigPageId="401",ConfigColumnId="42"});c.ConfigPageColumns.Add(new(){Id="30137",ConfigPageId="301",ConfigColumnId="37"});
        if(automatic){c.ConfigColumns.RemoveAll(column=>column.Id=="27");c.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");}
        var source=c.ConfigPages.Single(page=>page.Id=="201");source.IsImport=1;source.IsExport=1;source.IsCopy=1;
        c.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        // 隐藏页默认指向外项目候选，复制／默认值仍必须执行内部最终值校验。
        c.ConfigColumns.Single(column=>column.Id=="25").DefaultValue="[\"9007199254750003\"]";
        var hidden=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;hidden.Id="202";hidden.IsImport=0;hidden.IsExport=0;hidden.IsCopy=0;hidden.Extra.Remove("importMethod");c.ConfigPages.Add(hidden);
        foreach(var field in c.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"&&field.ConfigColumnId!="25").ToArray()){var clone=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;clone.Id="202"+field.Id;clone.ConfigPageId="202";c.ConfigPageColumns.Add(clone);}
        return RedundantMultiNameCacheTests.Published(c);
    }
}
