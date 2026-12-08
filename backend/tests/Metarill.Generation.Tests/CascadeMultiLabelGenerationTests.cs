using System.Runtime.CompilerServices;
using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CascadeMultiLabelGenerationTests
{
    /// <summary>只为本机 SQL 生成提供固定角色值，并核对原候选实际传入的动作。</summary>
    private sealed class FixedDictionaryAuthorization(RuntimeActor actor,bool allowSource=false):IRuntimeAuthorization
    {
        internal int Resolutions { get; private set; }
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)
        {
            if(allowSource&&pageId=="901"&&operation is "list" or "import")return;
            Assert.Equal("201",pageId);
            Assert.Equal("list",operation);
        }
        public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
        {
            RequirePagePermission(pageId,operation);
            Assert.Equal("real_name",managerField);
            Resolutions++;
            return new(true,JsonSerializer.SerializeToElement("[\"只允许甲\"]"));
        }
    }

    /// <summary>保留原多选和复选入口，发布目录可独立编译候选、导入、导出与维护计划。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiSelectPage",1,false)]
    [InlineData("MultiCheckBoxDatabase",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    [InlineData("MultiSelectPage",0,true)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    public Task Cascade_names_compile_in_original_endpoints(string kind,int mode,bool selfTree)=>
        CompileCascadeLabel(kind,mode,selfTree,indirect:false);

    /// <summary>目标页仅用物理账号与可选父参数时，原多值入口共享实际发布范围及名称副本。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,false)]
    [InlineData("MultiSelectPage",1,true,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,false,false)]
    [InlineData("MultiSelectPage",0,true,true)]
    [InlineData("MultiSelectPage",1,false,true)]
    [InlineData("MultiCheckBoxDatabase",0,false,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,true)]
    [InlineData("MultiSelectPage",0,true,false,false,false)]
    [InlineData("MultiSelectPage",1,true,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,false,false,false)]
    [InlineData("MultiSelectPage",0,true,true,false,true)]
    [InlineData("MultiSelectPage",1,true,false,false,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,false,false,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,false,true)]
    [InlineData("MultiSelectPage",0,false,false,true,true)]
    [InlineData("MultiSelectPage",1,true,true,true,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,true,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,false,true,true)]
    [InlineData("MultiSelectPage",1,false,false,true,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,true,true,true)]
    public async Task Multi_account_range_compiles_without_cascades(string kind,int mode,bool rowProject,bool derived,
        bool global=true,bool parent=false,bool globalParent=false)
    {
        const string ns="Example.AccountMulti";
        var catalog=DerivedRelationNamesTests.Catalog("dr_names",parent);
        var target=catalog.ConfigPages.Single(page=>page.Id=="201");
        target.Extra["type"]=JsonSerializer.SerializeToElement(2);
        target.WhereSql=(global?"":"yz_project_id=@current_yz_project_id AND ")+
            "status=1 AND store_id=@current_store_id"+(parent?" AND group_id=@parent_id":"");
        if(global)
        {
            var companyPage=catalog.ConfigPages.Single(page=>page.Id=="401");
            companyPage.WhereSql="";
            foreach(var table in catalog.ConfigTables.Where(table=>table.Id is "2" or "4"))
                table.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        }
        if(!rowProject)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="22");
            catalog.ConfigPageColumns.RemoveAll(column=>column.ConfigColumnId=="22");
        }
        if(globalParent)
        {
            var owner=catalog.ConfigTables.Single(table=>table.Id=="3");
            owner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            var ownerPage=catalog.ConfigPages.Single(page=>page.Id=="301");
            ownerPage.WhereSql="store_id=@current_store_id";
            catalog.ConfigColumns.Add(new(){Id="35",ConfigTableId="3",ColumnName="store_id",LogicalType="int64"});
        }
        catalog.ConfigColumns.Add(new(){Id="217",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"});
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="15");
        var label=derived?"company_name":"name";
        foreign.ColumnName="customer_ids";
        foreign.ControlKind=kind;
        foreign.LogicalType="string";
        foreign.ColumnLength="max";
        foreign.DefaultValue="";
        foreign.ControlDetail=JsonSerializer.Serialize(new{tableId="2",pageId="201",nameField=label});
        var display=catalog.ConfigColumns.Single(column=>column.Id=="113");
        display.ColumnName="customer_"+label+"s";
        display.ColumnLength="max";
        display.Extra["columnFullName"]=JsonSerializer.SerializeToElement("customer."+label);
        catalog.ConfigColumns.RemoveAll(column=>column.Id is "16" or "17");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "16" or "17");
        var source=catalog.ConfigTables.Single(table=>table.Id=="1");
        source.IsRongyu=mode;
        catalog.ConfigColumns.Add(new(){Id="118",ConfigTableId="1",ColumnName="store_id",LogicalType="int64"});
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id))
        {
            page.OrderBy="id desc";
            page.WhereSql+=" AND store_id=@current_store_id";
        }
        catalog.YzAdminTypes.Clear();
        RedundantMultiNameCacheTests.Published(catalog);

        var published=GenerationMetadataPublisher.ForRelations(catalog);
        Assert.Contains("store_id=@current_store_id",published.ConfigPages.Single(page=>page.Id=="201").WhereSql);
        if(mode==1)Assert.Contains("store_id=@current_store_id",published.ConfigPages.Single(page=>page.Id=="101").WhereSql);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-account-multi");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var code=File.ReadAllText(Path.Combine(directory,"generated/Services/DrNamesOrderService.g.cs"));
            var checkbox = kind == "MultiCheckBoxDatabase";
            if (checkbox)
            {
                var model = GenerationModel.Create(catalog, ns);
                AssertPublishedCheckbox(model, "1", "101", label);
                Assert.Contains("CheckboxScope101_15Async", code, StringComparison.Ordinal);
            }
            else Assert.Contains("CompileScopedMultiLabel(\"2\",\"201\",\""+label+"\"",code);
            Assert.Contains(".BindAccount(actor)",code);
            Assert.Contains("Import101Async",code);
            Assert.Contains("Export101Async",code);
            if(parent)Assert.Contains("new(\"group_id\",FixedReadComparison.Equal,",code.Replace(" ", "", StringComparison.Ordinal));
            if(global&&parent)
            {
                var targetCode=File.ReadAllText(Path.Combine(directory,"generated/Services/DrNamesPartyService.g.cs"));
                Assert.Contains("CompileGlobalAccountMultiPage(\"2\",\"201\"",targetCode);
                Assert.Contains("PageAsync(CandidateReadPlan201.BindAccount(actor)",targetCode);
                Assert.Contains("StatisticsAsync(CandidateReadPlan201.BindAccount(actor)",targetCode);
                Assert.Contains("KeyRowsAsync(CandidateReadPlan201.BindAccount(actor)",targetCode);
                if(globalParent)Assert.Contains("CompileMultiGlobalParent(\"2\",\"201\")",targetCode);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            foreach(var service in new[]{"DrNamesOrderService","DrNamesPartyService"})
                RuntimeHelpers.RunClassConstructor(assembly.GetType(ns+".Generated.Services."+service,true)!.TypeHandle);
            // 校验实际候选计划绑定认证门店，且缺少门店时拒绝读取。
            var owner = assembly.GetType(ns + ".Generated.Services.DrNamesOrderService", true)!;
            var candidateName = checkbox ? "DerivedCheckboxPlan101_15" : "MultiDerivedPlan101_15";
            var actor = new RuntimeActor(7, "测试门店账号", false, catalog.YzProjectId, "9");
            const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Static;
            var candidate = (NonRedundantReadPlan?)owner.GetField(candidateName, fields)?.GetValue(null);
            if (candidate is not null) Assert.Equal("string", candidate.OutputTypes[label]);
            if (candidate?.RequiresAccount == true)
            {
                Assert.Throws<UnauthorizedAccessException>(() => candidate.BindAccount(actor));
                const BindingFlags properties = BindingFlags.NonPublic | BindingFlags.Instance;
                var sql = typeof(NonRedundantReadPlan).GetProperty("MySql", properties)!.GetValue(candidate.BindAccount(actor with { StoreId = 51 }))!;
                var scope = sql.GetType().GetProperty("Scope", properties)!.GetValue(sql) + " " +
                    sql.GetType().GetProperty("From", properties)!.GetValue(sql);
                Assert.Contains("`store_id`", scope, StringComparison.Ordinal);
                Assert.Contains("`delete_no` IS NULL", scope, StringComparison.Ordinal);
                var constants = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(sql.GetType()
                    .GetProperty("Constants", properties)!.GetValue(sql));
                Assert.Contains(51L, constants.Values);
            }
            else
            {
                // 实体复选及分开绑定的派生计划仍要执行真实发布页的门店谓词。
                Assert.True(checkbox);
                var condition = new[] { "CheckboxTargetCondition101_15", "CheckboxGlobalCondition101_15" }
                    .Where(name => code.Contains(name + ".BindAccount(actor)", StringComparison.Ordinal))
                    .Select(name => (FixedConditionSqlPlan?)owner.GetField(name, fields)?.GetValue(null))
                    .FirstOrDefault(plan => plan?.Variables.Contains("current_store_id", StringComparer.Ordinal) == true);
                Assert.NotNull(condition);
                Assert.Throws<UnauthorizedAccessException>(() => condition.BindAccount(actor));
                using var session = new DatabaseSession(new() { Provider = "mysql", ExpectedDatabase = "offline",
                    ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" });
                using var command = new MySqlConnector.MySqlCommand();
                var predicate = condition.BindAccount(actor with { StoreId = 51 }).BindConstants(command, session, "checkbox_account");
                Assert.Contains("`store_id`=", predicate, StringComparison.Ordinal);
                Assert.Contains(command.Parameters.Cast<MySqlConnector.MySqlParameter>(), parameter => Equals(51L, parameter.Value));
                Assert.Contains("row.DeleteNo==null", code.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
            }
            if(mode==1)
            {
                var runtime=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(runtime.GetProperty("Catalog")!.GetValue(null));
                Assert.Contains("dr_names_party",maintenance.MixedTargets);
                if(derived)Assert.Contains("dr_names_company",maintenance.MixedTargets);
                if(parent)Assert.Contains("dr_names_group",maintenance.MixedTargets);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>从实际发布的复选定义核对字典表、页面和显示列。</summary>
    private static void AssertPublishedCheckbox(GenerationModel model, string ownerId, string pageId, string label)
    {
        var owner = model.Tables.Single(table => table.Source.Id == ownerId);
        var page = owner.Pages.Single(item => item.Source.Id == pageId);
        var checkbox = Assert.Single(DatabaseCheckboxCompilation.ForPage(model, owner, page));
        Assert.Equal("2", checkbox.Target.Source.Id);
        Assert.Equal("201", (checkbox.LogicalTargetPage ?? checkbox.PhysicalTargetPage ??
            checkbox.GlobalPage ?? checkbox.NameTargetPage)?.Source.Id);
        Assert.Equal(label, checkbox.Name.Source.ColumnName);
    }

    /// <summary>通过普通关联取跨表祖先或自树叶名，发布与维护必须包含中间记录的依赖。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    public Task Joined_cascade_names_compile_in_original_endpoints(string kind,int mode,bool selfTree)=>
        CompileCascadeLabel(kind,mode,selfTree,indirect:true);

    /// <summary>原请求绑定当前账号，冗余来源独立初始化传播和维护，覆盖两种控件和树形。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,false)]
    [InlineData("MultiSelectPage",1,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,false)]
    public Task Account_cascade_names_compile_in_original_endpoints(string kind,int mode,bool selfTree,bool indirect)=>
        CompileCascadeLabel(kind,mode,selfTree,indirect,account:true);

    /// <summary>递归候选接入两种原控件，项目内与全局内层共用发布、回显和维护。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    public Task Recursive_cascade_names_compile_in_original_endpoints(string kind,int mode,bool indirect)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect,account:true,recursive:true);

    /// <summary>多选和复选直接引用的目标页按自身逻辑范围生成原候选和写入。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiSelectPage",1,false)]
    [InlineData("MultiCheckBoxDatabase",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    [InlineData("MultiSelectPage",0,true)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    public Task Selected_page_conditions_compile_in_original_endpoints(string kind,int mode,bool physical)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:physical);

    /// <summary>全局根有无项目列，仍保留内层普通项目、账号条件和原多值生成入口。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,true,true)]
    [InlineData("MultiSelectPage",1,false,false)]
    [InlineData("MultiSelectPage",1,true,true)]
    [InlineData("MultiCheckBoxDatabase",0,false,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,false,true)]
    public Task Global_selected_page_conditions_compile_in_original_endpoints(string kind,int mode,bool physical,bool rowProject)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:physical,globalRowProject:rowProject);

    /// <summary>真实生成包复用原候选父参数，写入、Excel、回显及维护共用同一来源字段。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,null,false)]
    [InlineData("MultiSelectPage",1,true,null,true)]
    [InlineData("MultiSelectPage",0,true,true,true)]
    [InlineData("MultiSelectPage",1,false,false,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,null,false)]
    [InlineData("MultiCheckBoxDatabase",1,false,null,false)]
    [InlineData("MultiCheckBoxDatabase",0,false,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,false)]
    public Task Selected_page_parent_conditions_compile_in_original_endpoints(string kind,int mode,bool physical,bool? rowProject,bool formParent)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:physical,globalRowProject:rowProject,
            parent:true,formParent:formParent);

    /// <summary>带项目归属的全局业务表使用同一发布的物理父级及账号范围。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,true)]
    [InlineData("MultiSelectPage",1,false)]
    [InlineData("MultiCheckBoxDatabase",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    [InlineData("MultiSelectPage",0,false,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,true)]
    public Task Global_business_multivalue_uses_published_physical_parent(string kind,int mode,bool rowProject,bool globalParent=false)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:rowProject,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            globalBusinessSource:true);

    /// <summary>全局业务多值字典必须匹配指向同一父表的全部物理父字段。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,true,false)]
    [InlineData("MultiSelectPage",1,false,false)]
    [InlineData("MultiCheckBoxDatabase",0,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,false)]
    [InlineData("MultiSelectPage",0,false,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,true)]
    public Task Global_business_multivalue_uses_compound_physical_parents(string kind,int mode,bool rowProject,bool globalParent)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:rowProject,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            compoundTargetParent:"physical",globalBusinessSource:true);

    /// <summary>全局业务表与字典各有两个物理父字段，均匹配同一实际发布父页。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    public Task Global_business_multivalue_uses_compound_physical_source_and_target(string kind,int mode,bool rowProject)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:rowProject,
            parent:true,globalParent:true,parentWithoutProject:true,parentAccount:true,
            compoundSourceParent:"physicalOnly",compoundTargetParent:"physical",globalCompoundSource:true,globalBusinessSource:true);

    /// <summary>全局字典可只声明父键，也可叠加固定字面条件。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,true,false,false,false)]
    [InlineData("MultiSelectPage",1,false,true,true,false)]
    [InlineData("MultiCheckBoxDatabase",0,false,false,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,false,false)]
    [InlineData("MultiSelectPage",0,false,true,false,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,true,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,true,true)]
    [InlineData("MultiSelectPage",1,true,false,true,false)]
    public Task Global_business_multivalue_uses_static_physical_parent(string kind,int mode,bool rowProject,bool compound,bool literal,bool globalParent)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:rowProject,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            compoundTargetParent:compound?"physical":null,globalBusinessSource:true,onlyParent:true,literalParent:literal);

    /// <summary>普通项目引用全局字典时，也可只按实际发布的父字段和固定条件筛选。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,true,false,false,false)]
    [InlineData("MultiSelectPage",1,false,true,true,false)]
    [InlineData("MultiSelectPage",0,false,true,false,true)]
    [InlineData("MultiSelectPage",1,true,false,true,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,false,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,false,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,true,false,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,false,true,true)]
    public Task Project_business_multivalue_uses_static_global_parent(string kind,int mode,bool rowProject,bool compound,bool literal,bool globalParent)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:rowProject,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            compoundTargetParent:compound?"physical":null,globalBusinessSource:true,onlyParent:true,literalParent:literal,
            ordinaryBusinessSource:true);

    /// <summary>全局字典同时按当前项目和实际父范围隔离，可叠加固定条件或账号等值。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,false,false,false)]
    [InlineData("MultiSelectPage",1,true,false,false,true)]
    [InlineData("MultiSelectPage",1,false,true,true,false)]
    [InlineData("MultiSelectPage",0,true,true,true,false)]
    [InlineData("MultiCheckBoxDatabase",0,false,false,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,false,false,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,true,false)]
    public Task Global_business_multivalue_uses_project_and_physical_parent(string kind,int mode,bool compound,bool globalParent,bool targetAccount,bool literal)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            compoundTargetParent:compound?"physical":null,globalBusinessSource:true,onlyParent:!targetAccount,literalParent:literal,
            projectParentScope:true);

    /// <summary>原多选和数据库复选使用带实际父键的冗余全局字典。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,false)]
    [InlineData("MultiSelectPage",1,true,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,false)]
    public Task Global_business_multivalue_uses_stored_dictionary_physical_parent(string kind,int mode,bool globalParent,bool targetAccount)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            globalBusinessSource:true,onlyParent:!targetAccount,literalParent:!targetAccount,projectParentScope:true,
            storedDictionary:true);

    /// <summary>冗余来源沿实际父级维护名称副本，全局字典页可以只发布父键和静态条件。</summary>
    [Theory]
    [InlineData("MultiSelectPage",true,false)]
    [InlineData("MultiSelectPage",false,true)]
    [InlineData("MultiCheckBoxDatabase",true,false)]
    [InlineData("MultiCheckBoxDatabase",false,true)]
    public Task Stored_business_multivalue_uses_global_dictionary_without_project_column(string kind,bool ordinary,bool compound)=>
        CompileCascadeLabel(kind,1,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:false,
            parent:true,globalParent:compound,parentWithoutProject:compound,parentAccount:compound,
            globalBusinessSource:true,ordinaryBusinessSource:ordinary,onlyParent:true,literalParent:true,
            storedDictionary:true,compoundTargetParent:compound?"physical":null);

    /// <summary>冗余多值字典配置多个物理父键时，所有键须匹配同一个实际父记录。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,false)]
    [InlineData("MultiSelectPage",1,true,true)]
    [InlineData("MultiCheckBoxDatabase",0,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,false)]
    public Task Global_business_multivalue_uses_stored_dictionary_compound_parent(string kind,int mode,bool globalParent,bool targetAccount)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            globalBusinessSource:true,onlyParent:!targetAccount,literalParent:!targetAccount,projectParentScope:true,
            storedDictionary:true,compoundTargetParent:"physical");

    /// <summary>全称和页级简称必须共用冗余全局字典完整的项目、账号和父范围。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(1,false,false)]
    [InlineData(0,true,true)]
    [InlineData(1,true,true)]
    public Task Global_business_checkbox_uses_stored_parent_dictionary_with_alternate_name(int mode,bool compound,bool globalParent)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:true,parent:true,globalParent:globalParent,parentWithoutProject:globalParent,
            parentAccount:globalParent&&mode==1,globalBusinessSource:true,onlyParent:!globalParent,literalParent:!globalParent,
            projectParentScope:true,storedDictionary:true,compoundTargetParent:compound?"physical":null,alternateCheckboxName:true);

    /// <summary>原多选的两个显示名沿同一实际父级、字典页角色范围和已存父记录。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,false)]
    [InlineData(0,true)]
    [InlineData(1,true)]
    public Task Exact_global_parent_multiselect_uses_page_label_and_cache(int mode,bool compound)=>
        CompileCascadeLabel("MultiSelectPage",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:compound,parent:true,globalParent:compound,parentWithoutProject:compound,
            parentAccount:compound,globalBusinessSource:true,onlyParent:!compound,literalParent:!compound,
            projectParentScope:compound,storedDictionary:true,compoundTargetParent:compound?"physical":null,
            exact:true,alternateMultiName:true);

    /// <summary>全局非冗余精确字典按实际物理父键提供两个已发布名称。</summary>
    [Theory]
    [InlineData("MultiCheckBoxDatabase",0,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,true)]
    [InlineData("MultiSelectPage",0,false,true)]
    [InlineData("MultiSelectPage",1,true,false)]
    public Task Exact_global_nonredundant_parent_dictionary_uses_both_names(string kind,int mode,bool ordinary,bool compound)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:true,parent:true,globalParent:compound,parentWithoutProject:compound,parentAccount:compound,
            globalBusinessSource:true,ordinaryBusinessSource:ordinary,onlyParent:true,literalParent:true,
            projectParentScope:true,compoundTargetParent:compound?"physical":null,exact:true,
            alternateCheckboxName:kind=="MultiCheckBoxDatabase",alternateMultiName:kind=="MultiSelectPage");

    /// <summary>精确复选同时按实际字典父键和字典自身的门店范围读写及重算名称。</summary>
    [Theory]
    [InlineData(0,true,false,false)]
    [InlineData(1,true,false,false)]
    [InlineData(1,true,true,false)]
    [InlineData(1,false,true,true)]
    public Task Exact_checkbox_parent_adds_dictionary_store_scope(int mode,bool ordinary,bool compound,bool projectScope)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:projectScope,parent:true,globalParent:compound,parentWithoutProject:compound,parentAccount:compound,
            globalBusinessSource:true,ordinaryBusinessSource:ordinary,projectParentScope:projectScope,
            compoundTargetParent:compound?"physical":null,exact:true,alternateCheckboxName:true);

    /// <summary>原多选的精确字典按实际父记录和字典行门店过滤，并保留两套已发布显示名。</summary>
    [Theory]
    [InlineData(0,true,false,false)]
    [InlineData(1,true,false,false)]
    [InlineData(1,true,true,true)]
    [InlineData(1,false,true,false)]
    public Task Exact_multiselect_parent_adds_dictionary_store_scope(int mode,bool ordinary,bool compound,bool projectScope)=>
        CompileCascadeLabel("MultiSelectPage",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:projectScope,parent:true,globalParent:compound,parentWithoutProject:compound,parentAccount:compound,
            globalBusinessSource:true,ordinaryBusinessSource:ordinary,projectParentScope:projectScope,
            compoundTargetParent:compound?"physical":null,exact:true,alternateMultiName:true);

    /// <summary>独立表单的复选父级只取当前页已开放的真实外键。</summary>
    [Theory]
    [InlineData(0,true,false,true)]
    [InlineData(0,false,true,false)]
    [InlineData(1,true,false,false)]
    [InlineData(1,false,true,true)]
    public Task Exact_nonredundant_checkbox_resolves_the_form_parent(int mode,bool ordinary,bool compound,bool projectScope)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:projectScope,parent:true,globalParent:compound,parentWithoutProject:compound,parentAccount:compound,
            globalBusinessSource:true,ordinaryBusinessSource:ordinary,projectParentScope:projectScope,formParent:true,
            compoundTargetParent:compound?"physical":null,exact:true,alternateCheckboxName:true);

    /// <summary>无父路由时，原控件沿详情中明确选择的实际父记录使用全局字典。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,false)]
    [InlineData("MultiSelectPage",1,true,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,false)]
    [InlineData("MultiCheckBoxDatabase",1,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,true)]
    public Task Global_business_multivalue_uses_stored_dictionary_form_parent(string kind,int mode,bool globalParent,bool compound)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            globalBusinessSource:true,onlyParent:true,literalParent:true,projectParentScope:true,storedDictionary:true,formParent:true,
            compoundTargetParent:compound?"physical":null,alternateCheckboxName:compound);

    /// <summary>附加条件缩小实际物理父范围，覆盖路由父键、详情父外键和多处同父比较。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,false)]
    [InlineData(0,true)]
    [InlineData(1,true)]
    public Task Stored_global_checkbox_combines_parent_and_control_conditions(int mode,bool globalParent)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            globalBusinessSource:true,ordinaryBusinessSource:!globalParent,onlyParent:true,literalParent:true,
            projectParentScope:true,storedDictionary:true,formParent:globalParent,
            compoundTargetParent:globalParent?"physical":null,alternateCheckboxName:true,checkboxConditions:true);

    /// <summary>冗余全局字典的标量和简称共用已经发布的路由或表单父键。</summary>
    [Theory]
    [InlineData(0,false,false,true,"int64")]
    [InlineData(1,false,true,false,"decimal")]
    [InlineData(0,true,true,false,"date")]
    [InlineData(1,true,false,true,"time")]
    public Task Stored_global_checkbox_parent_keeps_page_specific_scalar_display(int mode,bool formParent,bool exact,
        bool ordinarySource,string labelType)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:formParent,parentWithoutProject:formParent,parentAccount:formParent&&mode==1,
            globalBusinessSource:true,ordinaryBusinessSource:ordinarySource,onlyParent:true,
            projectParentScope:true,storedDictionary:true,formParent:formParent,
            compoundTargetParent:formParent?"physical":null,alternateCheckboxName:true,checkboxConditions:true,exact:exact,
            checkboxLabelType:labelType);

    /// <summary>普通非冗余全局字典的物理父键与控件固定筛选和同行条件共同参与名称计算。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,false)]
    [InlineData(0,true)]
    [InlineData(1,true)]
    public Task Nonredundant_global_checkbox_combines_parent_and_control_conditions(int mode,bool globalParent)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            globalBusinessSource:true,ordinaryBusinessSource:!globalParent,onlyParent:true,literalParent:true,
            projectParentScope:true,formParent:globalParent,compoundTargetParent:globalParent?"physical":null,
            alternateCheckboxName:true,checkboxConditions:true);

    /// <summary>实际物理父范围下，复选显示标量时仍使用原候选、保存与 Excel 入口。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"date",true)]
    [InlineData(1,"decimal",false)]
    [InlineData(1,"bool",true)]
    public Task Global_checkbox_physical_parent_keeps_scalar_labels(int mode,string labelType,bool formParent)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:formParent,parentWithoutProject:formParent,parentAccount:formParent&&mode==1,
            globalBusinessSource:true,onlyParent:true,projectParentScope:true,formParent:formParent,
            compoundTargetParent:formParent?"physical":null,checkboxConditions:true,checkboxLabelType:labelType);

    /// <summary>复选沿物理父范围读取固定联接的标量，也须追踪联接终点的变化。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"date",true)]
    [InlineData(1,"decimal",false)]
    [InlineData(1,"time",true)]
    public Task Global_checkbox_physical_parent_keeps_joined_scalar_labels(int mode,string labelType,bool formParent)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:formParent,parentWithoutProject:formParent,parentAccount:formParent&&mode==1,
            globalBusinessSource:true,onlyParent:true,projectParentScope:true,formParent:formParent,
            compoundTargetParent:formParent?"physical":null,checkboxConditions:mode==0||formParent,checkboxLabelType:labelType,
            joinedCheckboxLabel:true,alternateCheckboxName:true);

    /// <summary>精确字典的联接标量与文本简称共用实际父键和当前请求的角色许可。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"date",true)]
    [InlineData(1,"decimal",false)]
    [InlineData(1,"time",true)]
    public Task Global_exact_checkbox_physical_parent_keeps_joined_scalar_labels(int mode,string labelType,bool formParent)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            exact:true,parent:true,globalParent:formParent,parentWithoutProject:formParent,parentAccount:formParent&&mode==1,
            globalBusinessSource:true,onlyParent:true,projectParentScope:true,formParent:formParent,
            compoundTargetParent:formParent?"physical":null,checkboxConditions:true,checkboxLabelType:labelType,
            joinedCheckboxLabel:true,alternateCheckboxName:true);

    /// <summary>普通项目来源与有行项目的全局来源共用显式项目和真实父范围。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,false,false)]
    [InlineData("MultiSelectPage",1,true,true,false)]
    [InlineData("MultiCheckBoxDatabase",0,true,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,false,false,true)]
    public Task Project_business_multivalue_uses_project_and_physical_parent(string kind,int mode,bool compound,bool globalParent,bool targetAccount)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            compoundTargetParent:compound?"physical":null,globalBusinessSource:true,onlyParent:!targetAccount,literalParent:!targetAccount,
            projectParentScope:true,ordinaryBusinessSource:true,textDictionaryProject:compound);

    /// <summary>控件保留与实际字典页一致的项目和父条件，不应因此拒绝发布。</summary>
    [Theory]
    [InlineData(1,false,false,false,false)]
    [InlineData(1,false,true,true,false)]
    [InlineData(1,true,false,true,false)]
    [InlineData(1,true,true,false,false)]
    [InlineData(1,false,true,false,true)]
    [InlineData(1,true,false,true,true)]
    [InlineData(0,false,false,true,true)]
    [InlineData(0,true,true,false,false)]
    public Task Multi_control_repeats_actual_project_and_parent_conditions(int mode,bool globalParent,bool compound,bool pageOverride,bool ordinary)=>
        CompileCascadeLabel("MultiSelectPage",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,globalRowProject:true,
            parent:true,globalParent:globalParent,parentWithoutProject:globalParent,parentAccount:globalParent&&mode==1,
            compoundTargetParent:compound?"physical":null,globalBusinessSource:true,onlyParent:true,literalParent:true,
            projectParentScope:true,ordinaryBusinessSource:ordinary,repeatDictionaryWhere:pageOverride?"page":"column");

    /// <summary>原复选的单父与复合父采用同样的物理外键规则。</summary>
    [Theory]
    [InlineData(0,false,false,false,"int32",false)]
    [InlineData(1,false,false,false,"int32",true)]
    [InlineData(0,true,false,true,"int32",false)]
    [InlineData(1,true,false,false,"string",true)]
    [InlineData(0,true,true,false,"string",false)]
    [InlineData(1,true,true,true,"int32",true)]
    [InlineData(1,true,false,false,"int64",true,false)]
    public Task Checkbox_published_page_uses_single_custom_parent(int mode,bool global,bool globalParent,bool projectScope,string type,bool typeTwo,bool rowProject=true)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:global?rowProject:null,parent:true,onlyParent:true,globalParent:globalParent,parentWithoutProject:globalParent,
            parentAccount:globalParent&&mode==1,globalBusinessSource:true,projectParentScope:projectScope,
            ordinaryBusinessSource:!global,textDictionaryProject:projectScope&&typeTwo,customCheckboxParentType:type,
            customCheckboxTypeTwo:typeTwo);

    /// <summary>已发布的 type=2 字典作为原复选目标时，同父复合条件保留自定义物理键。</summary>
    [Theory]
    [InlineData(0,false,"int32")]
    [InlineData(1,false,"int64")]
    [InlineData(0,true,"int32")]
    [InlineData(1,true,"string")]
    public Task Stored_checkbox_type_two_uses_custom_compound_parent(int mode,bool globalParent,string parentType)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:true,parent:true,globalParent:globalParent,parentWithoutProject:globalParent,
            parentAccount:globalParent&&mode==1,globalBusinessSource:true,onlyParent:!globalParent,literalParent:!globalParent,
            projectParentScope:true,storedDictionary:true,compoundTargetParent:"physical",customCheckboxParentType:parentType,
            customCheckboxTypeTwo:true,alternateCheckboxName:mode==1);

    /// <summary>已选、当前写及 Excel 通过实际级联还原目标父记录，物理祖先列为空也能匹配。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false,null,false,false)]
    [InlineData("MultiSelectPage",1,true,true,true,false)]
    [InlineData("MultiSelectPage",1,true,null,false,true)]
    [InlineData("MultiCheckBoxDatabase",0,false,false,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,true,false,false,true)]
    public Task Selected_page_logical_parent_conditions_compile_in_original_endpoints(string kind,int mode,bool physical,bool? rowProject,bool formParent,bool onlyParent)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:physical,globalRowProject:rowProject,
            parent:true,formParent:formParent,logicalParent:true,onlyParent:onlyParent);

    /// <summary>来源只存末级时，原弹窗、写入和 Excel 稳定绑定同一恢复出的父键。</summary>
    [Theory]
    [InlineData("MultiSelectPage",false,null,false)]
    [InlineData("MultiSelectPage",true,true,false)]
    [InlineData("MultiCheckBoxDatabase",false,false,false)]
    [InlineData("MultiCheckBoxDatabase",true,null,true)]
    public Task Selected_page_source_logical_parent_conditions_compile_in_original_endpoints(string kind,bool logicalTarget,bool? rowProject,bool onlyParent)=>
        CompileCascadeLabel(kind,0,selfTree:false,indirect:false,selectedPage:true,physical:onlyParent,globalRowProject:rowProject,
            parent:true,logicalParent:logicalTarget,onlyParent:onlyParent,sourceLogicalParent:true);

    /// <summary>多选沿业务子页的同一父记录绑定独立级联或额外物理父键。</summary>
    [Theory]
    [InlineData("physical",false,null,false)]
    [InlineData("physical",false,null,true)]
    [InlineData("independent",true,null,false)]
    [InlineData("independent",false,true,false)]
    public Task Selected_page_compound_source_parent_conditions_compile_in_original_endpoints(string sourceScope,bool logicalTarget,
        bool? globalTarget,bool onlyParent)=>
        CompileCascadeLabel("MultiSelectPage",0,selfTree:false,indirect:false,selectedPage:true,
            physical:!logicalTarget,globalRowProject:globalTarget,parent:true,logicalParent:logicalTarget,
            sourceLogicalParent:true,compoundSourceParent:sourceScope,onlyParent:onlyParent);

    /// <summary>原多选目标页的各父字段同时匹配同一真实父记录。</summary>
    [Theory]
    [InlineData("physical",0)]
    [InlineData("mixed",0)]
    [InlineData("mixed",1)]
    [InlineData("independent",0)]
    public Task Selected_page_compound_target_parent_conditions_compile_in_original_endpoints(string targetScope,int storageMode)=>
        CompileCascadeLabel("MultiSelectPage",storageMode,selfTree:false,indirect:false,selectedPage:true,
            physical:targetScope=="physical",parent:true,logicalParent:targetScope!="physical",
            sourceLogicalParent:targetScope=="independent",onlyParent:targetScope=="physical",compoundTargetParent:targetScope);

    /// <summary>数据库复选绑定普通发布目标页的全部父字段，沿原候选、写入和 Excel。</summary>
    [Theory]
    [InlineData("physical",0,false)]
    [InlineData("mixed",0,false)]
    [InlineData("mixed",1,false)]
    [InlineData("independent",0,false)]
    [InlineData("independent",0,true)]
    public Task Checkbox_published_page_compound_target_parents_compile_in_original_endpoints(string targetScope,int storageMode,bool exact)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",storageMode,selfTree:false,indirect:false,selectedPage:true,
            physical:targetScope=="physical",parent:true,logicalParent:targetScope!="physical",
            sourceLogicalParent:targetScope=="independent",onlyParent:targetScope=="physical",
            compoundTargetParent:targetScope,exact:exact);

    /// <summary>显式全局目标的多个物理父字段同时服从发布父页与目标账号条件。</summary>
    [Theory]
    [InlineData("MultiSelectPage",true,true,0)]
    [InlineData("MultiSelectPage",false,false,0)]
    [InlineData("MultiCheckBoxDatabase",true,true,0)]
    [InlineData("MultiCheckBoxDatabase",false,false,1)]
    [InlineData("MultiCheckBoxDatabase",false,true,1)]
    public Task Global_multivalue_target_compound_physical_parents_compile_in_original_endpoints(
        string kind,bool hasRowProject,bool globalParent,int storageMode)=>
        CompileCascadeLabel(kind,storageMode,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:hasRowProject,parent:true,globalParent:globalParent,
            parentWithoutProject:globalParent,parentAccount:globalParent,compoundTargetParent:"physical");

    /// <summary>显式全局目标以实际级联层位和物理键或第二条路径限定同一父记录。</summary>
    [Theory]
    [InlineData("MultiSelectPage","mixed",true,true,0)]
    [InlineData("MultiSelectPage","independent",false,true,0)]
    [InlineData("MultiSelectPage","mixed",false,false,0)]
    [InlineData("MultiCheckBoxDatabase","independent",true,false,0)]
    [InlineData("MultiCheckBoxDatabase","mixed",false,true,1)]
    public Task Global_multivalue_target_compound_cascade_parents_compile_in_original_endpoints(
        string kind,string targetScope,bool hasRowProject,bool globalParent,int storageMode)=>
        CompileCascadeLabel(kind,storageMode,selfTree:false,indirect:false,selectedPage:true,
            globalRowProject:hasRowProject,parent:true,logicalParent:true,globalParent:globalParent,
            parentWithoutProject:globalParent,parentAccount:globalParent,compoundTargetParent:targetScope,
            sourceLogicalParent:kind=="MultiSelectPage"&&targetScope=="independent");

    /// <summary>显式全局父沿实际级联层页校验，覆盖普通／全局目标及普通／逻辑来源父。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,null,true,false)]
    [InlineData("MultiSelectPage",1,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",0,false,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,null,true,false)]
    [InlineData("MultiSelectPage",0,true,true,true)]
    [InlineData("MultiCheckBoxDatabase",0,false,false,true,true)]
    public Task Selected_page_global_parent_conditions_compile_in_original_endpoints(string kind,int mode,bool? rowProject,bool noParentProject,bool sourceLogical,bool parentAccount=false)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:mode==1,globalRowProject:rowProject,
            parent:true,logicalParent:true,sourceLogicalParent:sourceLogical,globalParent:true,parentWithoutProject:noParentProject,parentAccount:parentAccount);

    /// <summary>持久化多选保存使用两侧已发布的全局业务父键。</summary>
    [Theory]
    [InlineData(false,null,false)]
    [InlineData(true,null,false)]
    [InlineData(false,true,false)]
    [InlineData(true,true,false)]
    [InlineData(false,null,true)]
    [InlineData(true,null,true)]
    [InlineData(false,false,true)]
    [InlineData(true,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    public Task Selected_page_global_business_key_is_used_during_multiselect_save(bool exact,bool? dictionaryRowProject,bool textBusinessParent)=>
        CompileCascadeLabel("MultiSelectPage",0,selfTree:false,indirect:false,selectedPage:true,
            globalRowProject:dictionaryRowProject,parent:true,logicalParent:true,sourceLogicalParent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,exact:exact,businessParent:true,textBusinessParent:textBusinessParent);

    /// <summary>业务复选、名称和 Excel 使用同一发布的全局文本父路径。</summary>
    [Theory]
    [InlineData(false,null)]
    [InlineData(true,null)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,false)]
    [InlineData(true,false)]
    public Task Selected_page_global_text_key_is_used_during_checkbox_save(bool exact,bool? dictionaryRowProject)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",0,selfTree:false,indirect:false,selectedPage:true,
            globalRowProject:dictionaryRowProject,parent:true,logicalParent:true,sourceLogicalParent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,exact:exact,businessParent:true,textBusinessParent:true);

    /// <summary>业务复选的候选、保存和 Excel 均按唯一全局整数业务父键校验。</summary>
    [Theory]
    [InlineData(false,null)]
    [InlineData(true,null)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,false)]
    [InlineData(true,false)]
    public Task Selected_page_global_integer_key_is_used_during_checkbox_save(bool exact,bool? dictionaryRowProject)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",0,selfTree:false,indirect:false,selectedPage:true,
            globalRowProject:dictionaryRowProject,parent:true,logicalParent:true,sourceLogicalParent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,exact:exact,businessParent:true);

    [Theory]
    [InlineData("MultiSelectPage",0,null,true,false)]
    [InlineData("MultiCheckBoxDatabase",0,false,true,true,true)]
    [InlineData("MultiSelectPage",1,true,false,false)]
    [InlineData("MultiCheckBoxDatabase",1,null,true,false)]
    public Task Selected_page_global_physical_parent_conditions_compile_in_original_endpoints(
        string kind,int mode,bool? rowProject,bool noParentProject,bool sourceLogical,bool parentAccount=false)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:mode==1,globalRowProject:rowProject,
            parent:true,sourceLogicalParent:sourceLogical,globalParent:true,parentWithoutProject:noParentProject,parentAccount:parentAccount);

    /// <summary>全局复选字典的物理父键可由业务页两条已发布级联的共用父级还原。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Shared_cascade_source_preserves_checkbox_physical_parent(bool rowProject)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",0,selfTree:false,indirect:false,selectedPage:true,physical:true,
            globalRowProject:rowProject,parent:true,sourceLogicalParent:true,globalParent:true,parentWithoutProject:true,
            parentAccount:true,sharedCheckboxSource:true);

    /// <summary>普通物理字典外键使用真实主键，不能把同表的 bigint 业务键作为外键参数。</summary>
    [Theory]
    [InlineData("MultiCheckBoxDatabase",null)]
    [InlineData("MultiCheckBoxDatabase",true)]
    [InlineData("MultiCheckBoxDatabase",false)]
    [InlineData("MultiSelectPage",null)]
    [InlineData("MultiSelectPage",true)]
    [InlineData("MultiSelectPage",false)]
    [InlineData("MultiCheckBoxDatabase",null,true)]
    public Task Physical_dictionary_parent_rejects_a_sparse_business_key(string kind,bool? dictionaryRowProject,bool controlParent=false)=>
        CompileCascadeLabel(kind,0,selfTree:false,indirect:false,selectedPage:true,globalRowProject:dictionaryRowProject,
            parent:true,sourceLogicalParent:true,globalParent:true,parentWithoutProject:true,parentAccount:true,
            rejectPhysicalBusinessParent:true,controlPhysicalParent:controlParent);

    /// <summary>固定自树叶名约束原多选和复选目标页，并随名称副本及父参数一起生成。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,true,null,false)]
    [InlineData("MultiSelectPage",1,false,null,true)]
    [InlineData("MultiCheckBoxDatabase",0,false,true,true)]
    [InlineData("MultiCheckBoxDatabase",1,true,false,false)]
    public Task Selected_self_tree_page_conditions_compile_in_original_endpoints(string kind,int mode,bool physical,bool? rowProject,bool parent)=>
        CompileCascadeLabel(kind,mode,selfTree:true,indirect:false,account:rowProject is null,selectedPage:true,physical:physical,
            globalRowProject:rowProject,parent:parent);

    /// <summary>附加逻辑条件只进入原 Excel 名称反查的发布计划。</summary>
    [Theory]
    [InlineData(false,false,null)]
    [InlineData(true,true,false)]
    [InlineData(false,true,true)]
    [InlineData(false,true,null,true)]
    public Task Multi_import_compiles_control_cascade_conditions(bool selfTree,bool selectedPage,bool? rowProject,bool logicalParent=false)=>
        CompileCascadeLabel("MultiSelectPage",0,selfTree,indirect:false,selectedPage:selectedPage,physical:true,
            globalRowProject:rowProject,parent:logicalParent,logicalParent:logicalParent,importLogical:true);

    /// <summary>精确匹配与级联条件同时进入真实生成宿主，跨表和自树沿原路径读取。</summary>
    [Theory]
    [InlineData(0,true,false,false)]
    [InlineData(1,false,false,false)]
    [InlineData(0,false,true,false)]
    [InlineData(0,true,false,true)]
    [InlineData(1,true,false,true)]
    public Task Multi_exact_scope_combines_cascade_conditions(int mode,bool selfTree,bool logicalParent,bool exactLeaf)=>
        CompileCascadeLabel("MultiSelectPage",mode,selfTree,indirect:false,account:true,selectedPage:true,
            physical:logicalParent, parent:logicalParent, logicalParent:logicalParent, importLogical:logicalParent, exact:true, exactLeaf:exactLeaf);

    /// <summary>全局发布页仍按原级联路径、来源父级及当前角色完成读写。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    public Task Global_multi_exact_scope_combines_cascade_conditions(bool selfTree,bool logicalParent,bool rowProject)=>
        CompileCascadeLabel("MultiSelectPage",0,selfTree,indirect:false,selectedPage:true,
            physical:logicalParent,parent:logicalParent,logicalParent:logicalParent,importLogical:logicalParent,
            globalRowProject:rowProject,exact:true,exactLeaf:selfTree);

    /// <summary>带明确项目范围的全局字典按实际项目读取叶名，覆盖实时名称和冗余副本。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0)]
    [InlineData("MultiSelectPage",1)]
    [InlineData("MultiCheckBoxDatabase",0)]
    [InlineData("MultiCheckBoxDatabase",1)]
    public Task Global_multivalue_exact_dictionary_uses_its_project_tree(string kind,int mode)=>
        CompileCascadeLabel(kind,mode,selfTree:true,indirect:false,selectedPage:true,
            globalRowProject:true,exact:true,exactLeaf:true,projectLocalTree:true,importLogical:kind=="MultiSelectPage");

    /// <summary>原复选直接绑定普通业务页时，仍应沿该页的项目树和精确权限读取。</summary>
    [Theory]
    [InlineData(0,0)]
    [InlineData(1,0)]
    [InlineData(0,null)]
    [InlineData(1,null)]
    public Task Global_checkbox_uses_project_tree_from_exact_business_page(int mode,int? pageType)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:true,indirect:false,selectedPage:true,
            globalRowProject:true,exact:true,exactLeaf:true,projectLocalTree:true,targetPageType:pageType);

    /// <summary>全局精确字典同时使用显式项目等值与实际跨表级联逻辑父级。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,2)]
    [InlineData("MultiSelectPage",1,2)]
    [InlineData("MultiCheckBoxDatabase",0,0)]
    [InlineData("MultiCheckBoxDatabase",1,0)]
    public Task Global_exact_dictionary_uses_project_and_logical_parent(string kind,int mode,int pageType)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,parent:true,logicalParent:true,
            globalRowProject:true,exact:true,projectLogicalParent:true,targetPageType:pageType);

    /// <summary>全局业务来源也按实际持久记录复用字典的项目与级联父级。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,2)]
    [InlineData("MultiSelectPage",1,2)]
    [InlineData("MultiCheckBoxDatabase",0,0)]
    [InlineData("MultiCheckBoxDatabase",1,0)]
    public Task Global_business_source_uses_exact_dictionary_project_and_logical_parent(string kind,int mode,int pageType)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,parent:true,logicalParent:true,
            physical:true,globalRowProject:true,exact:true,projectLogicalParent:true,targetPageType:pageType,
            globalBusinessSource:true);

    /// <summary>全局精确字典的两条独立级联路径必须指向同一个来源父记录。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,2,false)]
    [InlineData("MultiSelectPage",1,2,false)]
    [InlineData("MultiCheckBoxDatabase",0,0,false)]
    [InlineData("MultiCheckBoxDatabase",1,0,false)]
    [InlineData("MultiSelectPage",0,2,true)]
    [InlineData("MultiSelectPage",1,2,true)]
    [InlineData("MultiCheckBoxDatabase",0,0,true)]
    [InlineData("MultiCheckBoxDatabase",1,0,true)]
    public Task Exact_dictionary_project_scope_uses_two_cascade_parents(string kind,int mode,int pageType,bool compoundSource)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,parent:true,logicalParent:true,
            physical:true,globalRowProject:true,exact:true,projectLogicalParent:true,targetPageType:pageType,
            compoundTargetParent:"independent",globalBusinessSource:true,compoundSourceParent:compoundSource?"physicalOnly":null);

    /// <summary>原复选对级联角色匹配沿实际范围绑定名称、缓存与父级。</summary>
    [Theory]
    [InlineData(0,false,true,null)]
    [InlineData(1,true,false,null)]
    [InlineData(0,false,true,true)]
    public Task Checkbox_exact_scope_combines_cascade_conditions(int mode,bool selfTree,bool logicalParent,bool? rowProject)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree,indirect:false,selectedPage:true,
            physical:logicalParent,parent:logicalParent,logicalParent:logicalParent,
            globalRowProject:rowProject,exact:true,exactLeaf:selfTree);

    /// <summary>原弹窗和复选的全局父范围也须执行来源页全部同父条件。</summary>
    [Theory]
    [InlineData("MultiSelectPage","physical","physical",true,0)]
    [InlineData("MultiSelectPage","independent","mixed",false,0)]
    [InlineData("MultiCheckBoxDatabase","physical","mixed",false,0)]
    [InlineData("MultiCheckBoxDatabase","independent","independent",true,0)]
    [InlineData("MultiSelectPage","physicalOnly","physical",false,0)]
    [InlineData("MultiCheckBoxDatabase","physicalOnly","mixed",false,1)]
    public Task Global_multivalue_source_compound_parents_compile_in_original_endpoints(
        string kind,string sourceScope,string targetScope,bool hasRowProject,int storageMode)=>
        CompileCascadeLabel(kind,storageMode,selfTree:false,indirect:false,selectedPage:true,
            physical:targetScope=="physical",globalRowProject:hasRowProject,parent:true,logicalParent:targetScope!="physical",
            sourceLogicalParent:sourceScope!="physicalOnly",globalParent:true,parentWithoutProject:true,parentAccount:true,
            compoundSourceParent:sourceScope,compoundTargetParent:targetScope,globalCompoundSource:true);

    /// <summary>项目内目标仍按项目过滤，同时验证指向同一全局父记录的所有已发布字段。</summary>
    [Theory]
    [InlineData("MultiSelectPage","physical",false,0)]
    [InlineData("MultiSelectPage","mixed",true,0)]
    [InlineData("MultiSelectPage","independent",true,0)]
    [InlineData("MultiCheckBoxDatabase","physical",false,0)]
    [InlineData("MultiCheckBoxDatabase","independent",true,0)]
    [InlineData("MultiCheckBoxDatabase","mixed",false,1)]
    [InlineData("MultiSelectPage","physical",true,0,"physical")]
    [InlineData("MultiCheckBoxDatabase","mixed",false,0,"physicalOnly")]
    public Task Project_multivalue_target_preserves_compound_global_parent(
        string kind,string targetScope,bool logicalSource,int storageMode,string? sourceScope=null)=>
        CompileCascadeLabel(kind,storageMode,selfTree:false,indirect:false,selectedPage:true,
            physical:targetScope=="physical",parent:true,logicalParent:targetScope!="physical",
            sourceLogicalParent:logicalSource,globalParent:true,parentWithoutProject:true,parentAccount:true,
            compoundTargetParent:targetScope,projectTargetGlobalParent:true,
            compoundSourceParent:sourceScope,globalCompoundSource:sourceScope is not null);

    /// <summary>项目内冗余字典可用两个物理字段匹配同一个已发布全局父。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0)]
    [InlineData("MultiSelectPage",1)]
    [InlineData("MultiCheckBoxDatabase",0)]
    [InlineData("MultiCheckBoxDatabase",1)]
    public Task Project_stored_multivalue_dictionary_uses_compound_global_parent(string kind,int mode)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,parent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,compoundTargetParent:"physical",
            projectTargetGlobalParent:true,storedDictionary:true);

    /// <summary>项目内冗余字典的复选全称和简称沿同一已发布全局父页。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task Project_stored_checkbox_uses_alternate_name_with_compound_global_parent(int mode)=>
        CompileCascadeLabel("MultiCheckBoxDatabase",mode,selfTree:false,indirect:false,selectedPage:true,physical:true,parent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,compoundTargetParent:"physical",
            projectTargetGlobalParent:true,storedDictionary:true,globalBusinessSource:true,ordinaryBusinessSource:true,
            alternateCheckboxName:true);

    /// <summary>项目内冗余字典中，账号范围可由实际全局父页独立限定。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    [InlineData("MultiSelectPage",0,true)]
    [InlineData("MultiSelectPage",1,false)]
    [InlineData("MultiCheckBoxDatabase",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    public Task Project_stored_multivalue_dictionary_uses_parent_only_account_scope(string kind,int mode,bool compound)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,parent:true,onlyParent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,compoundTargetParent:compound?"physical":null,
            projectTargetGlobalParent:true,storedDictionary:true);

    /// <summary>项目内冗余字典和业务来源同时使用多个物理字段限定同一个全局父。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiSelectPage",1,false)]
    [InlineData("MultiCheckBoxDatabase",0,false)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    [InlineData("MultiSelectPage",0,true)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    public Task Project_stored_multivalue_dictionary_uses_compound_global_source_parent(string kind,int mode,bool dictionaryAccount)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,parent:true,onlyParent:!dictionaryAccount,
            globalParent:true,parentWithoutProject:true,parentAccount:true,compoundTargetParent:"physical",
            compoundSourceParent:"physicalOnly",globalCompoundSource:true,projectTargetGlobalParent:true,storedDictionary:true);

    /// <summary>冗余全局字典也须沿用业务两处已发布同父字段。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",0,true)]
    [InlineData("MultiCheckBoxDatabase",1,false)]
    public Task Stored_global_multivalue_dictionary_uses_compound_global_source_parent(string kind,int mode,bool ordinary)=>
        CompileCascadeLabel(kind,mode,selfTree:false,indirect:false,selectedPage:true,physical:true,parent:true,
            globalParent:true,parentWithoutProject:true,parentAccount:true,compoundTargetParent:"physical",
            compoundSourceParent:"physicalOnly",globalCompoundSource:true,globalRowProject:true,projectParentScope:true,
            globalBusinessSource:true,ordinaryBusinessSource:ordinary,storedDictionary:true);

    /// <summary>项目内多值页通过单个物理外键绑定实际全局父页，账号条件可只在父页。</summary>
    [Theory]
    [InlineData("MultiSelectPage",0,false)]
    [InlineData("MultiCheckBoxDatabase",0,false)]
    [InlineData("MultiSelectPage",1,true)]
    [InlineData("MultiCheckBoxDatabase",1,true)]
    public Task Project_multivalue_target_preserves_physical_global_parent(string kind,int storageMode,bool exact)=>
        CompileCascadeLabel(kind,storageMode,selfTree:false,indirect:false,selectedPage:true,physical:true,parent:true,
            onlyParent:true,globalParent:true,parentWithoutProject:true,parentAccount:true,exact:exact,projectTargetGlobalParent:true);

    private static async Task CompileCascadeLabel(string kind,int mode,bool selfTree,bool indirect,bool account=false,
        bool recursive=false,bool selectedPage=false,bool physical=false,bool? globalRowProject=null,bool parent=false,bool formParent=false,bool logicalParent=false,bool onlyParent=false,bool sourceLogicalParent=false,
        bool globalParent=false,bool parentWithoutProject=false,bool parentAccount=false,bool importLogical=false,bool exact=false,bool exactLeaf=false,string? compoundSourceParent=null,string? compoundTargetParent=null,
        bool globalCompoundSource=false,bool projectTargetGlobalParent=false,bool globalBusinessSource=false,bool literalParent=false,
        bool projectParentScope=false,bool ordinaryBusinessSource=false,bool textDictionaryProject=false,
        string? customCheckboxParentType=null,bool customCheckboxTypeTwo=false,string? repeatDictionaryWhere=null,bool storedDictionary=false,
        bool alternateCheckboxName=false,bool alternateMultiName=false,bool businessParent=false,bool textBusinessParent=false,
        bool rejectPhysicalBusinessParent=false,bool controlPhysicalParent=false,bool projectLocalTree=false,int? targetPageType=2,
        bool projectLogicalParent=false,bool checkboxConditions=false,string? checkboxLabelType=null,bool joinedCheckboxLabel=false,
        bool sharedCheckboxSource=false)
    {
        const string ns="Example.CascadeLabels";
        var exactGlobalPhysicalDictionary=exact&&globalRowProject is not null&&physical&&parent&&!storedDictionary&&!logicalParent;
        var exactGlobalPhysicalCheckbox=kind=="MultiCheckBoxDatabase"&&exactGlobalPhysicalDictionary;
        var catalog=selfTree?NonRedundantSelfTreeTests.Catalog("label_cross"):
            NonRedundantCrossTableGenerationTests.Catalog("label_cross","string","int64");
        var display=selfTree?"tree_name":"country_name";
        if(selfTree)
        {
            var target=catalog.ConfigPages.Single(page=>page.Id=="201");
            if(targetPageType is {} type)target.Extra["type"]=JsonSerializer.SerializeToElement(type);
            else target.Extra.Remove("type");
        }
        else
        {
            catalog.ConfigColumns.Add(new(){Id="29",ConfigTableId="2",ColumnName=display,LogicalType="string"});
            catalog.ConfigPageColumns.Add(new(){Id="20129",ConfigPageId="201",ConfigColumnId="29",IsEdit=0});
        }
        if(physical)display="name";
        if(checkboxLabelType is not null)
        {
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName==display);
            label.LogicalType=checkboxLabelType;
            if(joinedCheckboxLabel)
            {
                // 只借已发布的单值外键读取终点；父键仍由实际字典页独立约束。
                label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("label_terminal.display_value");
                catalog.ConfigTables.Add(new(){Id="72",TableName="label_terminal",IsRongyu=1,
                    Extra=new(){["scopeKind"]=JsonSerializer.SerializeToElement("global")}});
                catalog.ConfigColumns.AddRange([
                    new(){Id="7201",ConfigTableId="72",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                    new(){Id="7202",ConfigTableId="72",ColumnName="display_value",LogicalType=checkboxLabelType},
                    new(){Id="7203",ConfigTableId="72",ColumnName="delete_no",LogicalType="datetime"},
                    new(){Id="225",ConfigTableId="2",ColumnName="label_terminal_id",LogicalType="int64",ControlKind="List",
                        LinkConfigTableId="72",ControlDetail="""{"tableId":"72","pageId":"721","nameField":"display_value"}"""}
                ]);
                catalog.ConfigPages.Add(new(){Id="721",ConfigTableId="72"});
                catalog.ConfigPageColumns.Add(new(){Id="7217202",ConfigPageId="721",ConfigColumnId="7202",IsShow=1});
            }
        }
        if(storedDictionary)
        {
            // 冗余字典只测试实际物理父键，移除夹具中与本用例无关的稀疏级联。
            catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
            catalog.ConfigColumns.RemoveAll(column=>column.Id is "25" or "29");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "25" or "29");
        }
        var targetTable="2";
        var targetPage="201";
        if(indirect)
        {
            targetTable="8";
            targetPage="801";
            catalog.ConfigTables.Add(new(){Id=targetTable,TableName="label_join",IsRongyu=0});
            catalog.ConfigColumns.AddRange([
                new(){Id="81",ConfigTableId=targetTable,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="82",ConfigTableId=targetTable,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="83",ConfigTableId=targetTable,ColumnName="carrier_id",LogicalType="string",ControlKind="List",LinkConfigTableId="2",
                    ControlDetail="{\"tableId\":\"2\",\"nameField\":\"id\"}"},
                new(){Id="84",ConfigTableId=targetTable,ColumnName="name",LogicalType="string",Extra=new()
                    {["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("carrier."+display)}}
            ]);
            catalog.ConfigPages.Add(new(){Id=targetPage,ConfigTableId=targetTable,WhereSql="yz_project_id=@current_yz_project_id",
                Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}});
            catalog.ConfigPageColumns.Add(new(){Id="80184",ConfigPageId=targetPage,ConfigColumnId="84",IsEdit=0});
            display="name";
        }
        var consumerTable=new TableMetadata{Id="9",TableName="label_consumer",IsRongyu=mode};
        if(globalBusinessSource&&!ordinaryBusinessSource)consumerTable.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.Add(consumerTable);
        catalog.ConfigPages.Add(new(){Id="901",ConfigTableId="9",IsImport=1,IsExport=1,WhereSql="yz_project_id=@current_yz_project_id"});
        catalog.ConfigColumns.AddRange([
            new(){Id="91",ConfigTableId="9",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="92",ConfigTableId="9",ColumnName="name",Name="记录",LogicalType="string"},
            new(){Id="93",ConfigTableId="9",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="94",ConfigTableId="9",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="95",ConfigTableId="9",ColumnName="selected_ids",Name="关联",LogicalType="string",ControlKind=kind,
                LinkConfigTableId=targetTable,ControlDetail=JsonSerializer.Serialize(new{tableId=targetTable,pageId=physical?(object)201L:targetPage,nameField=display})}
        ]);
        if(globalBusinessSource&&mode==1)
        {
            catalog.ConfigColumns.Add(new(){Id="96",ConfigTableId="9",ColumnName="selected_names",LogicalType="string",
                ColumnLength="max",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=JsonSerializer.SerializeToElement("selected.name")}});
            catalog.ConfigPageColumns.Add(new(){Id="90196",ConfigPageId="901",ConfigColumnId="96",IsShow=1});
        }
        catalog.ConfigPageColumns.Add(new(){Id="90192",ConfigPageId="901",ConfigColumnId="92"});
        catalog.ConfigPageColumns.Add(new(){Id="90195",ConfigPageId="901",ConfigColumnId="95",Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
        if(exactGlobalPhysicalCheckbox&&compoundTargetParent=="physical")
            catalog.ConfigColumns.Single(column=>column.Id=="95").Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
        if(account)
        {
            var page=catalog.ConfigPages.Single(item=>item.Id=="301");
            catalog.ConfigColumns.Add(new(){Id="scope_node_owner",ConfigTableId=page.ConfigTableId,ColumnName="node_owner_id",LogicalType="int64"});
            catalog.ConfigColumns.Add(new(){Id="scope_record_owner",ConfigTableId="9",ColumnName="record_owner_id",LogicalType="string",ColumnLength="32"});
            page.WhereSql+=" AND node_owner_id=@current_yz_manager_id";
            catalog.ConfigPages.Single(item=>item.Id=="901").WhereSql+=" AND record_owner_id=@current_yz_manager_id";
        }
        if(recursive)AddRecursiveCountry(catalog,global:kind=="MultiCheckBoxDatabase");
        if(selectedPage)
        {
            catalog.ConfigColumns.Add(new(){Id="219",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigColumns.Add(new(){Id="919",ConfigTableId="9",ColumnName="store_id",LogicalType="int64"});
            var scopePage=catalog.ConfigPages.Single(page=>page.Id=="201");
            if(!onlyParent)
            {
                var scopeName=globalBusinessSource||compoundTargetParent=="physical"&&(globalRowProject is not null||projectTargetGlobalParent)?"name":
                    selfTree?"tree_name":"country_name";
                scopePage.WhereSql+=$" AND {scopeName} <> '排除目标页名称' AND store_id=@current_store_id";
            }
            if(globalRowProject is { } rowProject)
            {
                catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                scopePage.WhereSql=scopePage.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
                if(onlyParent)scopePage.WhereSql=literalParent?"name <> '排除目标页名称'":"";
                if(projectParentScope||projectLocalTree||projectLogicalParent)
                    scopePage.WhereSql="yz_project_id=@current_yz_project_id"+(scopePage.WhereSql.Length==0?"":" AND "+scopePage.WhereSql);
                if(textDictionaryProject)
                {
                    var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
                    project.LogicalType="string";
                    project.ColumnLength="24";
                }
                if(projectLogicalParent&&targetPageType is {} explicitType)
                    scopePage.Extra["type"]=JsonSerializer.SerializeToElement(explicitType);
                if(projectLocalTree)
                    catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql+=" AND name <> '关闭节点'";
                else if(selfTree)
                {
                    catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                    var treePage=catalog.ConfigPages.Single(page=>page.Id=="301");
                    treePage.WhereSql=exact?"name <> '关闭节点'":
                        treePage.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
                }
                if(!rowProject)
                {
                    var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
                    catalog.ConfigColumns.Remove(project);
                    catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project.Id);
                }
            }
            if(!onlyParent||projectTargetGlobalParent&&mode==1||globalBusinessSource&&parentAccount)
                catalog.ConfigPages.Single(page=>page.Id=="901").WhereSql+=" AND store_id=@current_store_id";
        }
        var parentField=customCheckboxParentType is not null?"parent_key":logicalParent?"country_id":"target_scope_id";
        if(parent)
        {
            var parentTable=logicalParent||sourceLogicalParent||globalParent?"3":"71";
            if(!logicalParent&&!sourceLogicalParent&&!globalParent)
            {
                catalog.ConfigTables.Add(new(){Id="71",TableName="label_scope_parent",IsRongyu=1});
                catalog.ConfigColumns.AddRange([
                new(){Id="7101",ConfigTableId="71",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="7102",ConfigTableId="71",ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="7103",ConfigTableId="71",ColumnName="delete_no",LogicalType="datetime"},
                ]);
            }
            if(!logicalParent)catalog.ConfigColumns.Add(new(){Id="214",ConfigTableId="2",ColumnName=parentField,
                LogicalType=customCheckboxParentType??"string",ColumnLength=customCheckboxParentType is null or "string"?"24":"",LinkConfigTableId=parentTable});
            catalog.ConfigColumns.Add(new(){Id="914",ConfigTableId="9",ColumnName="source_scope_id",Name="所属记录",LogicalType="int64",LinkConfigTableId=parentTable});
            var page=catalog.ConfigPages.Single(page=>page.Id=="201");
            page.WhereSql+=(page.WhereSql.Length==0?"":" AND ")+parentField+"=@parent_id";
            if(projectTargetGlobalParent&&kind=="MultiCheckBoxDatabase"||customCheckboxParentType is not null&&!customCheckboxTypeTwo)
                page.Extra["type"]=JsonSerializer.SerializeToElement(0);
            if(compoundTargetParent is not null)
            {
                if(compoundTargetParent=="independent")
                {
                    catalog.ConfigColumns.Add(new(){Id="217",ConfigTableId="2",ColumnName="other_area_id",LogicalType="int64",
                        LinkConfigTableId="4",ControlKind="CascadeTree",ControlDetail=JsonSerializer.Serialize(new
                        {
                            sourceMode="crossTable",levels=new object[]{new{table="label_cross_country",columnPrefix="other_country"},
                                new{table="label_cross_area",columnPrefix="other_area",parentField="label_cross_country_id"}}
                        })});
                    catalog.ConfigPageColumns.Add(new(){Id="201217",ConfigPageId="201",ConfigColumnId="217",IsEdit=1,IsShow=1});
                }
                else catalog.ConfigColumns.Add(new(){Id="217",ConfigTableId="2",ColumnName="other_country_id",LogicalType="int64",LinkConfigTableId=parentTable});
                page.WhereSql+=" AND other_country_id=@parentId";
                if(kind=="MultiCheckBoxDatabase"&&!customCheckboxTypeTwo)page.Extra["type"]=JsonSerializer.SerializeToElement(0);
            }
            if(globalParent)
            {
                var globalDefinition=catalog.ConfigTables.Single(item=>item.Id==parentTable);
                globalDefinition.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                var globalPage=catalog.ConfigPages.Single(item=>item.ConfigTableId==parentTable);
                globalPage.WhereSql=globalPage.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
                if(parentWithoutProject)catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId==parentTable&&column.ColumnName=="yz_project_id");
                if(parentAccount)
                {
                    catalog.ConfigColumns.Add(new(){Id="3099",ConfigTableId=parentTable,ColumnName="store_id",LogicalType="int64"});
                    globalPage.WhereSql+=" AND store_id=@current_store_id";
                }
                if(!sourceLogicalParent&&(formParent&&exactGlobalPhysicalCheckbox||
                    !(parentAccount&&(storedDictionary||projectTargetGlobalParent||
                        compoundTargetParent is not null&&globalRowProject is not null))))
                {
                    var foreign=catalog.ConfigColumns.Single(column=>column.Id=="914");
                    foreign.ControlKind="List";
                    foreign.ControlDetail=JsonSerializer.Serialize(new{tableId=parentTable,pageId=globalPage.Id,nameField="name"});
                    if(globalBusinessSource&&mode==1)
                        catalog.ConfigColumns.Add(new(){Id="917",ConfigTableId="9",ColumnName="source_scope_name",LogicalType="string",
                            ColumnLength="100",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                                ["columnFullName"]=JsonSerializer.SerializeToElement("source_scope.name")}});
                }
            }
            if(sourceLogicalParent)
            {
                catalog.ConfigColumns.Add(new(){Id="915",ConfigTableId="9",ColumnName="source_area_id",LogicalType="int64",ControlKind="CascadeTree",LinkConfigTableId="4",ControlDetail=JsonSerializer.Serialize(new
                {
                    sourceMode="crossTable",levels=new object[]{new{table="label_cross_country",columnPrefix="source_scope"},
                        new{table="label_cross_area",columnPrefix="source_area",parentField="label_cross_country_id"}}
                })});
                catalog.ConfigPageColumns.Add(new(){Id="901915",ConfigPageId="901",ConfigColumnId="915",IsEdit=1,IsShow=1});
                if(sharedCheckboxSource)
                {
                    var original=catalog.ConfigColumns.Single(column=>column.Id=="915");
                    catalog.ConfigColumns.Add(new(){Id="918",ConfigTableId="9",ColumnName="source_alt_id",LogicalType="int64",
                        LinkConfigTableId="4",ControlKind="CascadeTree",
                        ControlDetail=original.ControlDetail.Replace("source_area","source_alt",StringComparison.Ordinal)});
                    catalog.ConfigPageColumns.Add(new(){Id="901918",ConfigPageId="901",ConfigColumnId="918",IsEdit=1,IsShow=1});
                }
            }
            if(formParent)
            {
                var field=new PageColumnMetadata{Id="901914",ConfigColumnId="914",ConfigPageId="901",IsEdit=1,IsShow=1};
                if(storedDictionary||exactGlobalPhysicalCheckbox||checkboxConditions)
                    field.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
                catalog.ConfigPageColumns.Add(field);
            }
            else catalog.ConfigPages.Single(page=>page.Id=="901").WhereSql+=" AND source_scope_id=@parentId";
            if(compoundSourceParent is not null)
            {
                // 物理父条件放在前面；固定缓存和渲染依然必须使用实际逻辑父级。
                var owner=catalog.ConfigPages.Single(page=>page.Id=="901");
                if(compoundSourceParent is "physical" or "physicalOnly")
                {
                    catalog.ConfigColumns.Add(new(){Id="916",ConfigTableId="9",ColumnName="other_country_id",LogicalType="int64",LinkConfigTableId="3"});
                    owner.WhereSql="other_country_id=@parentId AND "+owner.WhereSql;
                }
                else
                {
                    catalog.ConfigColumns.Add(new(){Id="916",ConfigTableId="9",ColumnName="other_area_id",LogicalType="int64",
                        LinkConfigTableId="4",ControlKind="CascadeTree",ControlDetail=JsonSerializer.Serialize(new
                        {
                            sourceMode="crossTable",levels=new object[]{new{table="label_cross_country",columnPrefix="other_country"},
                                new{table="label_cross_area",columnPrefix="other_area",parentField="label_cross_country_id"}}
                        })});
                    catalog.ConfigPageColumns.Add(new(){Id="901916",ConfigPageId="901",ConfigColumnId="916",IsEdit=1,IsShow=1});
                    owner.WhereSql+=" AND other_country_id=@parentId";
                }
            }
        }
        if(checkboxConditions)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="223",ConfigTableId=targetTable,ColumnName="priority",LogicalType="int32"},
                new(){Id="224",ConfigTableId=targetTable,ColumnName="segment",LogicalType="int32"},
                new(){Id="923",ConfigTableId="9",ColumnName="segment",LogicalType="int32"}
            ]);
            catalog.ConfigPageColumns.Add(new(){Id="901923",ConfigPageId="901",ConfigColumnId="923",IsShow=1,IsEdit=1,
                Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
            var dictionary=catalog.ConfigPages.Single(page=>page.Id==targetPage);
            // 控件用另一种原父参数拼写重复声明同一父键，发布时应合并。
            var whereSql=dictionary.WhereSql.Replace("@parent_id","@parentId",StringComparison.Ordinal)+
                " AND priority>=2 AND segment=@formParameters.segment";
            catalog.ConfigColumns.Single(column=>column.Id=="95").ControlDetail=
                JsonSerializer.Serialize(new{tableId=targetTable,pageId=targetPage,nameField=display,whereSql});
        }
        if(importLogical)
        {
            var control=catalog.ConfigColumns.Single(column=>column.Id=="95");
            var pageField=catalog.ConfigPageColumns.Single(column=>column.Id=="90195");
            var whereSql=selfTree?"tree_name LIKE '指定%'":
                "country_id='9007199254741197' AND country_name <> '排除导入名称'";
            if(logicalParent)whereSql="country_id='9007199254741197' AND country_id=@parentId";
            if(selectedPage)
                pageField.Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new{whereSql}));
            else
                control.ControlDetail=JsonSerializer.Serialize(new{pageId=targetPage,nameField=display,whereSql});
        }
        if(repeatDictionaryWhere is not null)
        {
            var whereSql=catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql;
            var field=catalog.ConfigColumns.Single(column=>column.Id=="95");
            if(repeatDictionaryWhere=="page")
                catalog.ConfigPageColumns.Single(column=>column.Id=="90195").Extra["controlDetail"]=
                    JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new{whereSql}));
            else
                field.ControlDetail=JsonSerializer.Serialize(new{tableId=targetTable,pageId=targetPage,nameField=display,whereSql});
        }
        var integerBusinessCheckbox=businessParent&&!textBusinessParent&&kind=="MultiCheckBoxDatabase";
        if(globalBusinessSource||integerBusinessCheckbox)
        {
            var origin=catalog.ConfigPages.Single(page=>page.Id=="901");
            var overwrite=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(origin))!;
            overwrite.Id="902";
            overwrite.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            overwrite.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
            catalog.ConfigPages.Add(overwrite);
            catalog.ConfigColumns.Single(column=>column.Id=="92").SortNo=-10;
            catalog.ConfigPageColumns.Single(field=>field.Id=="90192").SortNo=-10;
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="901").ToArray())
            {
                var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id="902"+field.ConfigColumnId;
                copy.ConfigPageId="902";
                catalog.ConfigPageColumns.Add(copy);
            }
        }
        if(alternateCheckboxName||alternateMultiName)
        {
            // 原详情允许覆盖同一发布页的名称。关联键和父条件仍由表级绑定提供。
            catalog.ConfigColumns.Add(new(){Id="220",ConfigTableId="2",ColumnName="short_name",LogicalType="string"});
            catalog.ConfigPageColumns.Add(new(){Id="201220",ConfigPageId="201",ConfigColumnId="220",IsShow=1});
            var alternate=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="902"&&field.ConfigColumnId=="95");
            alternate.Extra["controlDetail"]=JsonSerializer.SerializeToElement(new{nameField="short_name"});
            if(mode==1)
            {
                catalog.ConfigColumns.Add(new(){Id="9001",ConfigTableId="9",ColumnName="selected_short_names",LogicalType="string",
                    ColumnLength="max",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=JsonSerializer.SerializeToElement("selected.short_name")}});
                catalog.ConfigPageColumns.Add(new(){Id="9029001",ConfigPageId="902",ConfigColumnId="9001",IsShow=1});
            }
        }
        if(exact&&storedDictionary)
            catalog.ConfigColumns.Add(new(){Id="target_scope_code",ConfigTableId=targetTable,ColumnName="scope_code",LogicalType="string"});
        if(businessParent||rejectPhysicalBusinessParent)
        {
            // 全球唯一索引不含项目列。物理字典的反例只改变来源级联层，保留字典物理外键。
            catalog.ConfigColumns.Add(new(){Id="business_3",ConfigTableId="3",ColumnName="business_key",
                LogicalType=textBusinessParent?"string":"int64",ColumnLength=textBusinessParent?"50":"",IsDbNotNull=1});
            if(textBusinessParent)
                foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "45" or "914"))
                {
                    column.LogicalType="string";
                    column.ColumnLength="50";
                }
            if(kind=="MultiCheckBoxDatabase")
                catalog.ConfigColumns.Single(column=>column.Id=="95").Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="business_index_3",configTableId="3",
                isUnique=1,indexName="uniq_country_business"}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="business_index_3_key",
                configIndexId="business_index_3",configColumnId="business_3",sortNo=1}));
        }
        if(businessParent)
        {
            foreach(var id in new[]{"25","915"})
            {
                var control=catalog.ConfigColumns.Single(column=>column.Id==id);
                var path=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
                path["levels"]![0]!["idField"]="business_key";
                control.ControlDetail=path.ToJsonString();
            }
        }
        if(controlPhysicalParent)
        {
            // 单独声明在原复选控件中的范围也将父参数绑定到普通物理外键。
            var dictionary=catalog.ConfigPages.Single(page=>page.Id==targetPage);
            dictionary.WhereSql=dictionary.WhereSql.Replace(" AND target_scope_id=@parent_id","");
            catalog.ConfigColumns.Single(column=>column.Id=="95").ControlDetail=JsonSerializer.Serialize(new
                {tableId=targetTable,pageId=targetPage,nameField=display,whereSql="target_scope_id=@parent_id"});
        }
        RedundantMultiNameCacheTests.Published(catalog);
        if(exact)
        {
            var match=storedDictionary?"scope_code":exactLeaf?"tree_name":logicalParent||selfTree?"name":"country_name";
            catalog.ConfigPages.Single(page=>page.Id==targetPage).Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(match);
            foreach(var admin in catalog.YzAdminTypes)
                admin.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        }

        var model=GenerationModel.Create(catalog,ns);
        if(rejectPhysicalBusinessParent)
        {
            (bool Supported,string? Reason) Resolve(GenerationModel current,bool forService)
            {
                var owner=current.Tables.Single(table=>table.Source.Id=="9");
                var page=owner.Pages.Single(item=>item.Source.Id=="901");
                var relation=owner.Columns.Single(column=>column.Source.Id=="95");
                if(kind=="MultiCheckBoxDatabase")
                {
                    var result=DatabaseCheckboxCompilation.Resolve(current,owner,page,relation,forService);
                    return(result.Definition is not null,result.Reason);
                }
                var multi=MultiSelectCompilation.Resolve(current,owner,page,relation,forService);
                return(multi.Definition is not null,multi.Reason);
            }

            // 使用主键的原配置仍能开启候选与保存。仅改变来源层位后必须拒绝混用。
            foreach(var forService in new[]{false,true})
            {
                var allowed=Resolve(model,forService);
                Assert.True(allowed.Supported,allowed.Reason);
            }
            var source=catalog.ConfigColumns.Single(column=>column.Id=="915");
            var control=System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!;
            control["levels"]![0]!["idField"]="business_key";
            source.ControlDetail=control.ToJsonString();
            var mismatched=GenerationModel.Create(catalog,ns);
            foreach(var forService in new[]{false,true})
            {
                var invalid=Resolve(mismatched,forService);
                Assert.False(invalid.Supported,"来源业务键不能进入物理主键范围。");
                Assert.Contains("同一个已发布业务键",invalid.Reason);
            }
            Assert.Contains(GenerationCapabilityAudit.Collect(mismatched),gap=>gap is {PageId:"901",Column:"selected_ids"}&&
                gap.Reason.Contains("同一个已发布业务键",StringComparison.Ordinal));
            return;
        }
        if(businessParent)
        {
            // 任一侧改用同表主键，仍不能共享两种父键的值域。
            foreach(var id in new[]{"25","915"})
            {
                var control=catalog.ConfigColumns.Single(column=>column.Id==id);
                var original=control.ControlDetail;
                var path=System.Text.Json.Nodes.JsonNode.Parse(original)!;
                path["levels"]![0]!["idField"]="id";
                control.ControlDetail=path.ToJsonString();
                try
                {
                    var mismatched=GenerationModel.Create(catalog,ns);
                    var owner=mismatched.Tables.Single(table=>table.Source.Id=="9");
                    var page=owner.Pages.Single(item=>item.Source.Id=="901");
                    var field=owner.Columns.Single(column=>column.Source.Id=="95");
                    if(kind=="MultiCheckBoxDatabase")
                    {
                        var result=DatabaseCheckboxCompilation.Resolve(mismatched,owner,page,field);
                        Assert.Null(result.Definition);
                        Assert.Contains(textBusinessParent?"文本业务键":"同一个已发布业务键",result.Reason);
                    }
                    else
                    {
                        var result=MultiSelectCompilation.Resolve(mismatched,owner,page,field);
                        Assert.Null(result.Definition);
                        Assert.Contains("来源",result.Reason);
                        Assert.Contains("业务键",result.Reason);
                    }
                }
                finally { control.ControlDetail=original; }
            }
        }
        if(repeatDictionaryWhere is not null)
        {
            var dictionary=model.Tables.Single(table=>table.Source.Id=="2");
            var published=dictionary.Pages.Single(page=>page.Source.Id=="201");
            var selector=new SelectionControlDefinition("201",display,"",published.Source.WhereSql,"");
            var query=FixedPageQueryCompilation.For(dictionary,published);
            Assert.True(FixedPageQueryCompilation.TryProveSelection(catalog,query,selector,out var reason),reason);
            Assert.False(FixedPageQueryCompilation.TryProveSelection(catalog,query,
                selector with{WhereSql=selector.WhereSql+" AND name = '更窄的控件条件'"},out _));

            // 字典仍有项目列，但移除发布页的项目条件后，控件不能借用业务记录的默认项目范围。
            var sharedMetadata=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(published.Source))!;
            sharedMetadata.WhereSql=sharedMetadata.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
            Assert.NotEqual(published.Source.WhereSql,sharedMetadata.WhereSql);
            var sharedPage=published with{Source=sharedMetadata,Scopes=published.Scopes.Where(scope=>scope.Source!="project").ToArray()};
            var sharedDictionary=dictionary with{Pages=[sharedPage]};
            Assert.False(FixedPageQueryCompilation.TryProveSelection(catalog,
                FixedPageQueryCompilation.For(sharedDictionary,sharedPage),selector,out _));
        }
        if(compoundTargetParent is not null)
        {
            var owner=model.Tables.Single(item=>item.Source.Id=="9");
            var child=owner.Pages.Single(item=>item.Source.Id=="901");
            var relation=owner.Columns.Single(item=>item.Source.Id=="95");
            if(kind=="MultiCheckBoxDatabase")
            {
                var resolved=DatabaseCheckboxCompilation.Resolve(model,owner,child,relation);
                Assert.True(resolved.Definition is not null,resolved.Reason);
                Assert.Equal(2,resolved.Definition!.Scopes.Count(scope=>scope.Source=="parent"));
                Assert.NotNull(resolved.Definition.SourceParent);
            }
            else
            {
                var resolved=MultiSelectCompilation.Resolve(model,owner,child,relation);
                Assert.True(resolved.Definition is not null,resolved.Reason);
                Assert.True(resolved.Definition!.SameParent);
            }
        }
        if(globalCompoundSource)
        {
            var owner=model.Tables.Single(item=>item.Source.Id=="9");
            var sourcePage=owner.Pages.Single(item=>item.Source.Id=="901");
            var input=owner.Columns.Single(item=>item.Source.Id=="95");
            if(kind=="MultiSelectPage")
            {
                var resolved=MultiSelectCompilation.Resolve(model,owner,sourcePage,input);
                Assert.True(resolved.Definition is not null,resolved.Reason);
                Assert.True(resolved.Definition!.GlobalParent&&resolved.Definition.SameParent);
                Assert.NotEmpty(resolved.Definition.CompoundSourceDependencies);
            }
            else
            {
                var resolved=DatabaseCheckboxCompilation.Resolve(model,owner,sourcePage,input);
                Assert.True(resolved.Definition is not null,resolved.Reason);
                Assert.True(resolved.Definition!.GlobalParent);
                Assert.Equal(2,resolved.Definition.SourceScopeColumns.Count);
                if(sourceLogicalParent)
                    Assert.Contains(resolved.Definition.CompoundSourceDependencies,field=>field.Source.ColumnName=="source_area_id");
            }
        }
        if(compoundSourceParent is not null&&!globalCompoundSource&&!projectLogicalParent)
        {
            var owner=model.Tables.Single(item=>item.Source.Id=="9");
            var ownerPage=owner.Pages.Single(item=>item.Source.Id=="901");
            var field=owner.Columns.Single(item=>item.Source.Id=="95");
            var resolution=MultiSelectCompilation.Resolve(model,owner,ownerPage,field);
            Assert.True(resolution.Definition is not null,resolution.Reason);
            Assert.True(resolution.Definition!.SameParent);
            Assert.True(resolution.Definition.LogicalSourceParent);
            Assert.Null(resolution.Definition.TargetParentField);
            if(compoundSourceParent=="independent")
            {
                // 全局目标的表级名称读取需要在两个有效来源页得到等价的同一父键证明。
                var reordered=new PageMetadata{Id="902",ConfigTableId=owner.Source.Id,YzProjectId=catalog.YzProjectId,
                    WhereSql=ownerPage.Source.WhereSql.Replace("source_scope_id=@parentId AND other_country_id=@parentId",
                        "other_country_id=@parentId AND source_scope_id=@parentId",StringComparison.Ordinal)};
                Assert.NotEqual(ownerPage.Source.WhereSql,reordered.WhereSql);
                var target=resolution.Definition.Target;
                var boundPage=resolution.Definition.TargetPage;
                var syntax=FixedConditionPlan.Compile(boundPage.Source.WhereSql,target.Columns.Select(column=>column.Source.ColumnName));
                var binding=MultiTargetParentScope.Compile(catalog,target.Source,syntax)!;
                var actual=binding.Source(catalog,owner.Source,field.Source,ownerPage.Source);
                catalog.ConfigPages.Add(reordered);
                try
                {
                    var published=binding.Source(catalog,owner.Source,field.Source);
                    Assert.Equal(actual.Column.Id,published.Column.Id);
                    Assert.Equal(Assert.Single(actual.AdditionalColumns).Id,Assert.Single(published.AdditionalColumns).Id);
                }
                finally{catalog.ConfigPages.Remove(reordered);}
            }
        }
        if(globalBusinessSource&&onlyParent)
        {
            var target=model.Tables.Single(item=>item.Source.Id=="2");
            var targetPageModel=target.Pages.Single(item=>item.Source.Id=="201");
            foreach(var tree in target.Columns.Where(NonRedundantCrossTableSubset.Declared))
            {
                var resolved=CrossTableWriteCompilation.Resolve(model,target,targetPageModel,tree);
                Assert.True(resolved.Definition is not null,resolved.Reason);
            }
            if(!storedDictionary)_=NonRedundantReadCompilation.ForPage(model,target,targetPageModel);
        }
        if(storedDictionary&&mode==0)
        {
            var sourceModel=model.Tables.Single(table=>table.Source.Id=="9");
            foreach(var sourcePage in sourceModel.Pages)
                _=NonRedundantReadCompilation.ForPage(model,sourceModel,sourcePage);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if(sharedCheckboxSource)
        {
            var source=model.Tables.Single(table=>table.Source.Id=="9");
            var page=source.Pages.Single(item=>item.Source.Id=="901");
            var field=source.Columns.Single(column=>column.Source.Id=="95");
            var group=Assert.Single(SharedCrossTableCompilation.ForPage(model,source,page).Groups);
            Assert.Equal(2,group.Plans.Count);
            var definition=Assert.IsType<DatabaseCheckboxModel>(DatabaseCheckboxCompilation.Resolve(model,source,page,field).Definition);
            Assert.True(definition.LogicalSourceParent);
            Assert.Equal("source_scope_id",definition.SourceParent?.Source.ColumnName);
            Assert.Contains(definition.Scopes,scope=>scope.Source=="parent"&&scope.Column.Source.ColumnName=="target_scope_id");
        }
        if(checkboxLabelType is not null)
        {
            var owner=model.Tables.Single(item=>item.Source.Id=="9");
            foreach(var page in owner.Pages)
            {
                var definition=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page));
                Assert.Equal(alternateCheckboxName&&page.Source.Id=="902"?"string":checkboxLabelType,definition.Name.Source.LogicalType);
                Assert.True(storedDictionary?definition.HasStoredGlobalParentScope:definition.HasNonRedundantGlobalPhysicalParentScope);
                Assert.Equal("source_scope_id",definition.SourceParent?.Source.ColumnName);
                if(joinedCheckboxLabel&&(page.Source.Id=="901"||mode==1))Assert.True(definition.DerivedName);
            }
        }
        if(storedDictionary&&formParent&&kind=="MultiCheckBoxDatabase")
        {
            var owner=model.Tables.Single(item=>item.Source.Id=="9");
            var field=owner.Columns.Single(item=>item.Source.Id=="95");
            foreach(var page in owner.Pages)
            {
                var definition=Assert.IsType<DatabaseCheckboxModel>(DatabaseCheckboxCompilation.Resolve(model,owner,page,field).Definition);
                Assert.Empty(definition.SourceScopeColumns);
                Assert.Equal("914",definition.FormParentField?.Source.Id);
                Assert.Equal(definition.SourceParent,definition.FormParentField);
            }
        }
        new FrontendPackager().Validate(catalog);
        if(globalBusinessSource&&globalRowProject is not null&&compoundTargetParent=="physical")
        {
            // 同一请求的第二个父字段不能改指另一张表，也不能靠首个字段继续发布。
            var other=catalog.ConfigColumns.Single(column=>column.Id=="217");
            var validParent=other.LinkConfigTableId;
            other.LinkConfigTableId=globalParent?"4":"3";
            try
            {
                var source=catalog.ConfigTables.Single(table=>table.Id=="9");
                var target=catalog.ConfigTables.Single(table=>table.Id=="2");
                var field=catalog.ConfigColumns.Single(column=>column.Id=="95");
                var error=Assert.Throws<InvalidOperationException>(()=>mode==1
                    ?GlobalMultipleRelationTarget.RequireCached(catalog,source,field,target)
                    :GlobalMultipleRelationTarget.Require(catalog,source,field,target));
                Assert.Contains("父",error.Message);
            }
            finally{other.LinkConfigTableId=validParent;}
        }
        if(recursive)
        {
            var metadata=GenerationMetadataPublisher.ForRelations(catalog);
            Assert.Contains("scope_zone_name",metadata.ConfigPages.Single(page=>page.Id=="301").WhereSql);
            Assert.Contains("有效区域",metadata.ConfigPages.Single(page=>page.Id=="601").WhereSql);
            Assert.Contains(metadata.ConfigPageColumns,field=>field.Id=="30139"&&field.Extra.ContainsKey("controlDetail"));
        }
        if(selectedPage)
        {
            var metadata=GenerationMetadataPublisher.ForRelations(catalog);
            var targetScope=metadata.ConfigPages.Single(page=>page.Id=="201").WhereSql;
            if(!onlyParent||literalParent)Assert.Contains("排除目标页名称",targetScope);
            if(globalBusinessSource&&onlyParent)Assert.DoesNotContain("@current_store_id",targetScope);
            if(projectParentScope)Assert.Contains("yz_project_id=@current_yz_project_id",targetScope);
            if(mode==1&&!onlyParent)Assert.Contains("store_id=@current_store_id",metadata.ConfigPages.Single(page=>page.Id=="901").WhereSql);
            if(parent)
            {
                Assert.Contains(parentField+"=@parent_id",metadata.ConfigPages.Single(page=>page.Id=="201").WhereSql);
                if(!formParent)Assert.Contains("source_scope_id=@parentId",metadata.ConfigPages.Single(page=>page.Id=="901").WhereSql);
            }
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cascade-multi-labels");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            if(account)
            {
                var code=File.ReadAllText(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                Assert.Contains(".BindAccount(actor)",code);
                Assert.Contains("记录不属于当前账号的数据范围",code);
            }
            var projectStoredGlobalParent=storedDictionary&&projectTargetGlobalParent;
            var physicalProjectCheckbox=kind=="MultiCheckBoxDatabase"&&!exact&&globalRowProject is null&&
                (projectStoredGlobalParent||compoundTargetParent=="physical"&&mode==0&&!projectTargetGlobalParent);
            if(selectedPage)
            {
                var code=File.ReadAllText(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                if(physicalProjectCheckbox)
                {
                    // 纯物理复选走实际候选查询，在同一当前读计划中同时验证两个父键。
                    Assert.Contains("CheckboxScope901_95Async(request.ParentId,actor,form,false,cancellationToken)",code);
                    Assert.Contains("ApplyTextParent(query,session,\"target_scope_id\",parentId!)",code);
                    if(compoundTargetParent is not null)Assert.Contains("query=query.Where(row=>row.OtherCountryId==",code);
                    Assert.Contains("return locking?query.ForUpdate():query;",code);
                    if(projectStoredGlobalParent)
                    {
                        Assert.Contains("CompileMultiGlobalParent(\"2\",\"201\")",code);
                        Assert.Contains("CheckboxGlobalParent901_95.BindAccount(actor)",code);
                        if(onlyParent)Assert.DoesNotContain("CheckboxTargetCondition901_95",code);
                        else
                        {
                            Assert.Contains("CheckboxTargetCondition901_95.BindAccount(actor).ApplyConstants",code);
                            Assert.Contains("store_id=@current_store_id",code);
                        }
                    }
                }
                else if(compoundSourceParent is not null&&onlyParent&&!projectStoredGlobalParent)
                    Assert.Contains("var targetParentId = logicalRelationParentId;",code);
                else if(kind=="MultiCheckBoxDatabase"&&(exact||compoundTargetParent is not null))
                {
                    Assert.Contains(storedDictionary?"CompileScopedCheckboxLabel":
                        exact&&globalRowProject is not null?"CompileGlobalExactSingleCandidate":
                        compoundTargetParent is not null?"CompileScopedCheckboxLabel":
                        globalRowProject is not null?"CompileGlobalExactSingleCandidate":
                        textBusinessParent?"CompileScopedCheckboxLabel":
                        logicalParent?"CompileExactCheckboxParentCandidate":
                        projectTargetGlobalParent?"CompileScopedCheckboxLabel":"CompileRelationMembership",code);
                    if(exact)Assert.Contains("""checkboxExactAuthorization.ResolveExactDataManage("201", "list", "real_name")""",code);
                    Assert.Contains("condition:condition,currentRead:locking",code);
                }
                else
                {
                    // 非冗余复选的逻辑目标父级由复选计划承接，校验真实目标页和显示列。
                    // 无行项目列的全局复选沿实际发布字典编译固定名称范围。
                    var publishedGlobalCheckbox=mode==0&&globalParent&&globalRowProject==false&&sourceLogicalParent&&(!physical||sharedCheckboxSource);
                    var compiler=exact?"CompileExactMultiLabel":
                        kind=="MultiCheckBoxDatabase"&&(storedDictionary||mode==0&&logicalParent||customCheckboxParentType is not null||
                            publishedGlobalCheckbox||mode==1&&joinedCheckboxLabel)
                            ?"CompileScopedCheckboxLabel":"CompileScopedMultiLabel";
                    if (kind == "MultiCheckBoxDatabase" && compiler == "CompileScopedMultiLabel")
                    {
                        AssertPublishedCheckbox(model, "9", "901", display);
                        Assert.Contains("CheckboxScope901_95Async", code, StringComparison.Ordinal);
                    }
                    else
                        Assert.Contains(compiler+"(\"2\",\"201\",\""+display+"\"",code);
                    if(exact)
                    {
                        Assert.Contains("""multiExactAuthorization.ResolveExactDataManage("201", "list", "real_name")""",code);
                        Assert.Contains("""multiImportExactAuthorization.ResolveExactDataManage("201", "list", "real_name")""",code);
                    }
                }
                if(exactGlobalPhysicalCheckbox)
                {
                    var source=model.Tables.Single(table=>table.Source.Id=="9");
                    var list=source.Pages.Single(page=>page.Source.Id=="901");
                    var relation=source.Columns.Single(column=>column.Source.Id=="95");
                    var resolution=DatabaseCheckboxCompilation.Resolve(model,source,list,relation);
                    Assert.True(resolution.Definition is {ExactTarget:not null,SourceParent:not null},resolution.Reason);
                    var vue=OriginalUniappListRenderer.Render(model,source,list);
                    Assert.Contains("loadOriginalArrayCheckboxOptions(",vue);
                    Assert.Contains("/901/findNameIdSelected95",vue);
                    if(compoundTargetParent is not null)
                    {
                        var target=catalog.ConfigTables.Single(table=>table.Id=="2");
                        var published=catalog.ConfigPages.Single(page=>page.Id=="201");
                        var binding=GlobalCrossTableTarget.ExactPageParent(catalog,target,published);
                        Assert.Equal("other_country_id",Assert.Single(binding!.AdditionalTargets).Target.ColumnName);
                        var second=catalog.ConfigColumns.Single(column=>column.Id=="217");
                        var original=second.LinkConfigTableId;
                        try
                        {
                            second.LinkConfigTableId="4";
                            Assert.Throws<InvalidOperationException>(()=>GlobalCrossTableTarget.ExactPageParent(catalog,target,published));
                        }
                        finally{second.LinkConfigTableId=original;}
                    }
                    Assert.Contains(formParent?"\"requiresParent\":false":"\"requiresParent\":true",vue);
                    if(formParent)
                    {
                        Assert.Equal("914",resolution.Definition!.FormParentField?.Source.Id);
                        Assert.Contains("\"formParentField\":\"sourceScopeId\"",vue);
                    }
                }
                if(!physicalProjectCheckbox&&(compoundSourceParent is null||!onlyParent))Assert.Contains(".BindAccount(actor)",code);
                Assert.DoesNotContain("MultiPageCondition901_95.ApplyConstants",code);
                if(globalParent)
                {
                    if(businessParent&&kind=="MultiCheckBoxDatabase")
                    {
                        Assert.Contains("var parentKey=LogicalParentId901(parentId);",code);
                        if(textBusinessParent)
                        {
                            Assert.DoesNotContain("CheckboxGlobalParent901_95",code);
                            Assert.Contains(".PathByKeyAsync(0,parentKey,cancellationToken)",code);
                        }
                        else
                        {
                            Assert.Contains("CompileMultiGlobalParent(\"2\",\"201\")",code);
                            Assert.DoesNotContain(".KeyRowsAsync(CheckboxGlobalParent901_95",code);
                            Assert.Contains(".BusinessKeyRowsAsync(CheckboxGlobalParent901_95.BindAccount(actor),"+
                                """new FixedReadFilter("business_key",FixedReadComparison.Equal,parentKey)"""+
                                ",cancellationToken,actor.ProjectId,currentRead:locking)",code);
                        }
                        Assert.Contains("DerivedCheckboxRows901_95Async(request.ParentId,actor,form,request.Selected",code);
                        Assert.Contains("DerivedCheckboxRows901_95Async(logicalRelationParentId",code);
                        Assert.Contains("ImportCheckbox901_95Async",code);
                        Assert.Contains("null,name,true,2,true,cancellationToken",code);
                        Assert.Contains("ExportCheckbox901_95Async(entities,actor,request.ParentId",code);
                        if(integerBusinessCheckbox)
                        {
                            Assert.Contains("ImportCheckbox902_95Async",code);
                            Assert.Contains("if (existing.Count > 1)",code);
                            Assert.Contains("ExportCheckbox902_95Async(entities,actor,request.ParentId",code);
                        }
                    }
                    else
                        Assert.Contains("CompileMultiGlobalParent(\"2\",\"201\")",code);
                    if(textBusinessParent&&kind=="MultiSelectPage")
                    {
                        Assert.DoesNotContain(".KeyRowsAsync(MultiGlobalParent901_95",code);
                        Assert.Contains("var targetParentId=LogicalParentId901(logicalRelationParentId);",code);
                        Assert.Contains(".PathByKeyAsync(0,targetParentId,cancellationToken)",code);
                        Assert.Contains("""filters.Add(FixedReadFilter.ForTextParent("country_id",targetParentId!,businessKey:true));""",code);
                    }
                    else if(businessParent&&!textBusinessParent&&kind=="MultiSelectPage")
                    {
                        Assert.DoesNotContain(".KeyRowsAsync(MultiGlobalParent901_95",code);
                        Assert.Contains(".BusinessKeyRowsAsync(MultiGlobalParent901_95.BindAccount(actor),"+
                            """new FixedReadFilter("business_key",FixedReadComparison.Equal,targetParentKey)"""+
                            ",cancellationToken,actor.ProjectId,currentRead:true)",code);
                    }
                    else if(!businessParent)Assert.Contains(".KeyRowsAsync(",code);
                    Assert.DoesNotContain("session.Select<LabelCrossCountry>().Where(row => row.Id == targetParentKey",code);
                    if(!logicalParent)
                    {
                        var targetCode=File.ReadAllText(Path.Combine(directory,"generated/Services/LabelCrossSourceService.g.cs"));
                        Assert.Contains("CompileMultiGlobalParent(\"2\",\"201\")",targetCode);
                        if(kind=="MultiSelectPage"||compoundTargetParent is null&&!projectTargetGlobalParent&&
                            (customCheckboxParentType is null||customCheckboxTypeTwo))
                            Assert.Contains("ValidateParents201Async(parentId,actor,cancellationToken,locking:false)",targetCode);
                        else
                            Assert.Contains("PageMultiGlobalParent201.BindAccount(actor)",targetCode);
                        var keyArgument="entity."+GenerationModel.Pascal(parentField)+
                            (customCheckboxParentType is "int32" or "int64"?"?.ToString(CultureInfo.InvariantCulture)":"");
                        Assert.Contains(keyArgument+",actor,cancellationToken",targetCode);
                        Assert.Contains("Task<long> Count201Async",targetCode);
                    }
                }
                if(parent)
                {
                    if(compoundSourceParent is not null&&onlyParent&&!projectStoredGlobalParent)
                        Assert.Contains("""new("target_scope_id",FixedReadComparison.Equal,targetParentId!)""",code);
                    else if(textBusinessParent)Assert.Contains(kind=="MultiCheckBoxDatabase"
                        ?"""FixedReadFilter.ForTextParent("country_id",parentId!,businessKey:true)"""
                        :"""FixedReadFilter.ForTextParent("country_id",targetParentId!,businessKey:true)""",code);
                    else if(!physicalProjectCheckbox)Assert.Contains("new(\""+parentField+"\",FixedReadComparison.Equal,",code);
                    if(sourceLogicalParent)
                    {
                        Assert.Contains("logicalRelationParentId: parentId",code);
                        Assert.Contains("VerifyLogicalParent901Async",code);
                        Assert.Contains("LogicalParentScope901",code);
                        if(kind=="MultiCheckBoxDatabase")Assert.Contains("entity.SourceScopeId",code); // 导出实体从逻辑投影取值。
                    }
                    else Assert.Contains("entity.SourceScopeId",code);
                }
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var consumer=assembly.GetType(ns+".Generated.Services.LabelConsumerService",true)!;
            RuntimeHelpers.RunClassConstructor(consumer.TypeHandle);
            if(businessParent)
            {
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                var checkbox=kind=="MultiCheckBoxDatabase";
                var textCheckbox=checkbox&&textBusinessParent;
                var field=checkbox
                    ?textCheckbox?"DerivedCheckboxPlan901_95":"CheckboxGlobalParent901_95"
                    :"MultiGlobalParent901_95";
                var plan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField(field,staticPrivate)!.GetValue(null));
                Assert.True(plan.RequiresAccount);
                Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"70")));
                var sql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",hidden)!.GetValue(sql));
                var sqlScope=textCheckbox?scope+sql.GetType().GetProperty("From",hidden)!.GetValue(sql):scope;
                Assert.Contains(textCheckbox?"`status`":"b.`status`",sqlScope);
                Assert.Contains(textCheckbox?"`store_id`":"b.`store_id`",sqlScope);
                Assert.Contains(textCheckbox?"`delete_no` IS NULL":"b.`delete_no` IS NULL",sqlScope);
                var filter=textBusinessParent?FixedReadFilter.ForTextParent(checkbox?"country_id":"business_key","0007-Ab",businessKey:true):
                    new FixedReadFilter("business_key",FixedReadComparison.Equal,9007199254741197L);
                var predicate=Assert.IsType<string>(typeof(MySqlNonRedundantReader).GetMethod("Filter",staticPrivate)!.Invoke(null,[sql,filter,0]));
                Assert.Contains(textCheckbox?"`business_key`":"b.`business_key`",predicate);
                Assert.Contains(textBusinessParent?"=BINARY @filter_0":"@filter_0",predicate);
                Assert.DoesNotContain(textBusinessParent?"0007-Ab":"9007199254741197",predicate);
                var dictionaryField=checkbox?"DerivedCheckboxPlan901_95":"MultiDerivedPlan901_95";
                var dictionaryPlan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField(dictionaryField,staticPrivate)!.GetValue(null));
                var dictionarySql=dictionaryPlan.GetType().GetProperty("MySql",hidden)!.GetValue(dictionaryPlan)!;
                Assert.Equal("country_id",dictionarySql.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(dictionarySql));
                var targetCode=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelCrossSourceService.g.cs"));
                if(!checkbox)Assert.Contains("SelectionSelected201Async",targetCode);
                if(textBusinessParent)
                {
                    var owner=model.Tables.Single(table=>table.Source.Id=="9");
                    var page=owner.Pages.Single(item=>item.Source.Id=="901");
                    string names;
                    if(checkbox)
                    {
                        var definition=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page));
                        Assert.True(definition.UsesPageTextParent);
                        var list=OriginalUniappListRenderer.Render(model,owner,page);
                        Assert.Contains("loadOriginalArrayCheckboxOptions(",list);
                        Assert.Contains("\"textParent\":true",list);
                        names=definition.Names!.Source.ColumnName;
                    }
                    else
                    {
                        var multi=Assert.Single(MultiSelectCompilation.ForPage(model,owner,page));
                        Assert.NotNull(multi.SharedTextParent);
                        var detail=OriginalUniappDetailRenderer.Render(model,owner,page,[]);
                        Assert.Contains(":parent_id=\"multiTargetParent('selectedIds')\"",detail);
                        Assert.Contains(",[\"selectedIds\"])",detail);
                        names=multi.Names!.Source.ColumnName;
                    }
                    var sourcePlan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ReadPlan901",staticPrivate)!.GetValue(null));
                    var sourceSql=sourcePlan.GetType().GetProperty("MySql",hidden)!.GetValue(sourcePlan)!;
                    var nameSql=Assert.IsType<string>(sourceSql.GetType().GetMethod("Expression",hidden)!.Invoke(sourceSql,[names]));
                    Assert.Contains("BINARY CAST(",nameSql);
                    Assert.Contains("`business_key`",nameSql);
                }
                else if(checkbox)
                {
                    // 回显与名称筛选也从级联还原实际业务列，并保持整数过滤参数。
                    var owner=model.Tables.Single(table=>table.Source.Id=="9");
                    var page=owner.Pages.Single(item=>item.Source.Id=="901");
                    var definition=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page));
                    Assert.Equal("business_key",definition.LogicalParentBusinessKey?.Source.ColumnName);
                    var sourcePlan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ReadPlan901",staticPrivate)!.GetValue(null));
                    var sourceSql=sourcePlan.GetType().GetProperty("MySql",hidden)!.GetValue(sourcePlan)!;
                    var nameSql=Assert.IsType<string>(sourceSql.GetType().GetMethod("Expression",hidden)!.Invoke(sourceSql,[definition.Names!.Source.ColumnName]));
                    Assert.Contains("`business_key`",nameSql);
                    var dictionaryFilter=new FixedReadFilter("country_id",FixedReadComparison.Equal,9007199254741197L);
                    var dictionaryPredicate=Assert.IsType<string>(typeof(MySqlNonRedundantReader).GetMethod("Filter",staticPrivate)!
                        .Invoke(null,[dictionarySql,dictionaryFilter,0]));
                    Assert.Contains("`business_key`",dictionaryPredicate);
                    Assert.Contains("@filter_0",dictionaryPredicate);
                }
                if(exact&&globalRowProject==false&&(textBusinessParent||checkbox))
                {
                    // 全局字典无行项目列时也须在完整包保留业务键和已发布权限。
                    foreach(var published in catalog.ConfigPages)
                        catalog.ConfigMenus.Add(new(){Id="700"+published.Id,YzProjectId=catalog.YzProjectId,
                            YzAdminTypeId=published.YzAdminTypeId,Name="页面"+published.Id,Kind="GENERATED_PAGE",ConfigPageId=published.Id});
                    var full=Path.Combine(directory,"full");
                    new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root());
                    foreach(var operation in new[]{"restore","build"})
                        await NonRedundantApplicationFixture.BuildAsync(full,operation);
                }
            }
            if(projectTargetGlobalParent&&compoundTargetParent is null&&!physicalProjectCheckbox)
            {
                var checkbox=kind=="MultiCheckBoxDatabase";
                const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var plan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField(
                    checkbox?"DerivedCheckboxPlan901_95":"MultiDerivedPlan901_95",staticPrivate)!.GetValue(null));
                var sql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",hidden)!.GetValue(sql));
                Assert.Contains("`yz_project_id`",scope);
                Assert.Contains("`target_scope_id`",scope);
                Assert.Contains("`label_cross_country`",scope);
                Assert.Contains("`store_id`",scope);
                Assert.True(plan.RequiresAccount);
                RuntimeHelpers.RunClassConstructor(assembly.GetType(ns+".Generated.Services.LabelCrossSourceService",true)!.TypeHandle);
                if(mode==1)
                {
                    var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                        assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                        maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                    var read=plans["9"]!.GetType().GetProperty("Read")!.GetValue(plans["9"])!;
                    var owner=model.Tables.Single(item=>item.Source.Id=="9");
                    var ownerPage=owner.Pages.Single(item=>item.Source.Id=="901");
                    var names=checkbox?Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,ownerPage)).Names:
                        Assert.Single(MultiSelectCompilation.ForPage(model,owner,ownerPage)).Names!;
                    Assert.NotNull(names);
                    var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,[names.Source.ColumnName]));
                    Assert.Contains("`target_scope_id`",expression);
                    Assert.Contains("`store_id`",expression);
                }
                var parentKey=catalog.ConfigColumns.Single(item=>item.Id=="214");
                parentKey.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");
                var error=Assert.ThrowsAny<InvalidOperationException>(()=>NonRedundantReads.MultiGlobalParentPageId(catalog,"2","201"));
                Assert.Contains("全局物理父键必须绑定唯一发布页",error.Message);
                parentKey.Extra.Remove("linkConfigPageId");
            }
            if(projectStoredGlobalParent&&physicalProjectCheckbox)
            {
                // 候选用实际实体字段，列表名称和回填用已编译的同父 SQL 表达式。
                const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var owner=model.Tables.Single(item=>item.Source.Id=="9");
                var sourcePage=owner.Pages.Single(item=>item.Source.Id=="901");
                var definition=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,sourcePage));
                Assert.True(definition.GlobalParent);
                Assert.Equal(compoundTargetParent is null?1:2,definition.Scopes.Count(scope=>scope.Source=="parent"));
                object read;
                if(mode==0)
                {
                    var plan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ReadPlan901",staticPrivate)!.GetValue(null));
                    read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                }
                else
                {
                    var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                        assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                        maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                    var registered=plans["9"]!;
                    read=registered.GetType().GetProperty("Read")!.GetValue(registered)!;
                }
                var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!
                    .Invoke(read,[definition.Names!.Source.ColumnName]));
                Assert.Contains("multi_value.`yz_project_id`",expression);
                Assert.Contains("multi_value.`target_scope_id`",expression);
                if(compoundTargetParent is not null)Assert.Contains("multi_value.`other_country_id`",expression);
                Assert.Contains("`store_id`",expression);
                if(onlyParent)Assert.DoesNotContain("multi_value.`store_id`",expression);
                if(alternateCheckboxName&&mode==0)
                {
                    var alternate=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ReadPlan902",staticPrivate)!.GetValue(null));
                    var alternateRead=alternate.GetType().GetProperty("MySql",hidden)!.GetValue(alternate)!;
                    var alternateName=Assert.IsType<string>(alternateRead.GetType().GetMethod("Expression",hidden)!
                        .Invoke(alternateRead,[definition.Names.Source.ColumnName]));
                    Assert.Contains("multi_value.`short_name`",alternateName);
                    Assert.Contains("multi_value.`target_scope_id`",alternateName);
                    if(compoundTargetParent is not null)Assert.Contains("multi_value.`other_country_id`",alternateName);
                    Assert.Contains("multi_value.`yz_project_id`",alternateName);
                }
            }

            if(compoundTargetParent is not null)
            {
                var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                if(!physicalProjectCheckbox)Assert.Contains("new(\"other_country_id\",FixedReadComparison.Equal,",code);
                var checkbox=kind=="MultiCheckBoxDatabase";
                var targetCode=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelCrossSourceService.g.cs"));
                if(checkbox)Assert.Contains("CheckboxOptions901_95Async",code);
                else Assert.Contains("SelectionSelected201Async",targetCode);
                if(!physicalProjectCheckbox)
                {
                    const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                    const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                    var plan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField(
                        checkbox?"DerivedCheckboxPlan901_95":"MultiDerivedPlan901_95",staticPrivate)!.GetValue(null));
                    var sql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                    var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",hidden)!.GetValue(sql));
                    Assert.Contains("BINARY CAST(",scope);
                    Assert.Contains(compoundTargetParent=="independent"?"`other_area_id`":"`other_country_id`",scope);
                    if(projectTargetGlobalParent)
                    {
                        Assert.Contains("`yz_project_id`",scope);
                        Assert.True(plan.RequiresAccount);
                        if(mode==1)
                        {
                            var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                                assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                            var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                                maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                            var registered=plans["9"]!;
                            var read=registered.GetType().GetProperty("Read")!.GetValue(registered)!;
                            var owner=model.Tables.Single(item=>item.Source.Id=="9");
                            var sourcePage=owner.Pages.Single(item=>item.Source.Id=="901");
                            var cache=checkbox?Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,sourcePage)).Names:
                                Assert.Single(MultiSelectCompilation.ForPage(model,owner,sourcePage)).Names!;
                            Assert.NotNull(cache);
                            var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,[cache.Source.ColumnName]));
                            Assert.Contains("`yz_project_id`",expression);
                            Assert.Contains("`other_country_id`",expression);
                            Assert.Contains("`store_id`",expression);
                        }
                    }
                }

                if(projectStoredGlobalParent)
                {
                    // 两个外键都指向同一表，但指定不同的实际父页仍须拒绝。
                    var samePage=catalog.ConfigPages.Single(item=>item.Id=="301");
                    var otherPage=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(samePage))!;
                    otherPage.Id="73301";
                    var first=catalog.ConfigColumns.Single(item=>item.Id=="214");
                    var second=catalog.ConfigColumns.Single(item=>item.Id=="217");
                    first.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(samePage.Id);
                    second.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(otherPage.Id);
                    catalog.ConfigPages.Add(otherPage);
                    try
                    {
                        var error=Assert.ThrowsAny<InvalidOperationException>(()=>NonRedundantReads.MultiGlobalParentPageId(catalog,"2","201"));
                        Assert.Contains("同一个实际发布父页",error.Message);
                    }
                    finally
                    {
                        catalog.ConfigPages.Remove(otherPage);
                        first.Extra.Remove("linkConfigPageId");
                        second.Extra.Remove("linkConfigPageId");
                    }
                }

                var targetMetadata=catalog.ConfigPages.Single(item=>item.Id=="201");
                var previousWhere=targetMetadata.WhereSql;
                var linked=catalog.ConfigColumns.Single(item=>item.Id=="217");
                var previousLink=linked.LinkConfigTableId;
                if(compoundTargetParent=="independent")
                    targetMetadata.WhereSql=previousWhere.Replace("other_country_id=@parentId","other_area_id=@parentId",StringComparison.Ordinal);
                else linked.LinkConfigTableId="4";
                if(globalParent&&(globalRowProject is not null||projectTargetGlobalParent)&&compoundTargetParent!="physical")
                {
                    var error=Assert.ThrowsAny<InvalidOperationException>(()=>NonRedundantReads.MultiGlobalParentPageId(catalog,"2","201"));
                    Assert.Contains("同一真实父表",error.Message);
                    // 全局目标自身依赖路径证明，异父时在生成模型阶段就拒绝。
                    Assert.ThrowsAny<InvalidOperationException>(()=>GenerationModel.Create(catalog,ns));
                }
                else
                {
                    var invalid=GenerationModel.Create(catalog,ns);
                    var invalidOwner=invalid.Tables.Single(item=>item.Source.Id=="9");
                    var invalidPage=invalidOwner.Pages.Single(item=>item.Source.Id=="901");
                    var invalidField=invalidOwner.Columns.Single(item=>item.Source.Id=="95");
                    if(checkbox)Assert.Null(DatabaseCheckboxCompilation.Resolve(invalid,invalidOwner,invalidPage,invalidField).Definition);
                    else Assert.Null(MultiSelectCompilation.Resolve(invalid,invalidOwner,invalidPage,invalidField).Definition);
                }
                targetMetadata.WhereSql=previousWhere;
                linked.LinkConfigTableId=previousLink;

                if(globalParent&&(globalRowProject is not null||projectTargetGlobalParent)&&compoundTargetParent is "physical" or "mixed")
                {
                    // 同一父表的不同发布页不能由两个物理外键或级联与物理外键混用。
                    var parentTable=catalog.ConfigTables.Single(table=>table.Id==previousLink);
                    var publishedParent=catalog.ConfigPages.Single(page=>page.ConfigTableId==parentTable.Id);
                    var another=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(publishedParent))!;
                    another.Id="319";
                    another.WhereSql+=" AND name<>'另一父页'";
                    var canonical=catalog.ConfigColumns.SingleOrDefault(column=>column.Id=="214");
                    if(canonical is not null)canonical.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(publishedParent.Id);
                    linked.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(another.Id);
                    catalog.ConfigPages.Add(another);
                    try
                    {
                        var error=Assert.ThrowsAny<InvalidOperationException>(()=>NonRedundantReads.MultiGlobalParentPageId(catalog,"2","201"));
                        Assert.Contains("同一个实际发布父页",error.Message);
                    }
                    finally
                    {
                        canonical?.Extra.Remove("linkConfigPageId");
                        linked.Extra.Remove("linkConfigPageId");
                        catalog.ConfigPages.Remove(another);
                    }
                }

            }
            if(compoundTargetParent=="physical"&&(globalRowProject is null||kind=="MultiSelectPage"&&globalParent)||
                compoundTargetParent=="independent"&&globalRowProject==false&&kind=="MultiSelectPage"||
                globalCompoundSource&&compoundSourceParent=="independent"&&kind=="MultiCheckBoxDatabase"||
                projectTargetGlobalParent&&compoundTargetParent=="independent"&&kind=="MultiCheckBoxDatabase"||
                customCheckboxParentType=="int32"&&projectParentScope&&globalParent||alternateMultiName||
                exactGlobalPhysicalCheckbox&&compoundTargetParent is not null&&!ordinaryBusinessSource||
                checkboxLabelType is not null&&formParent)
            {
                // 独立包编译使用实际发布目录，原页面继续带原控件及候选参数。
                foreach(var configPage in catalog.ConfigPages)
                    catalog.ConfigMenus.Add(new(){Id="700"+configPage.Id,YzProjectId=catalog.YzProjectId,
                        YzAdminTypeId=configPage.YzAdminTypeId,Name="页面"+configPage.Id,Kind="GENERATED_PAGE",ConfigPageId=configPage.Id});
                var full=Path.Combine(directory,"full");
                new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root());
                foreach(var operation in new[]{"restore","build"})
                    await NonRedundantApplicationFixture.BuildAsync(full,operation);
                var detail=await File.ReadAllTextAsync(Path.Combine(full,"frontend/pages/yzp/label_consumer-detail-901.vue"));
                if(kind=="MultiCheckBoxDatabase")
                {
                    Assert.Contains("<uni-data-checkbox multiple",detail);
                    Assert.Contains("findNameIdSelected95",detail);
                }
                else
                {
                    Assert.Contains("selectPageDialog95",detail);
                    if(alternateMultiName)
                    {
                        var alternate=await File.ReadAllTextAsync(Path.Combine(full,"frontend/pages/yzp/label_consumer-detail-902.vue"));
                        Assert.Contains("selected-name-field=\"shortName\"",alternate);
                        var nameArray=mode==1?"selectedShortNames":"selectedNames";
                        Assert.Contains("selectedNames=\"entity."+nameArray+"\"",alternate);
                    }
                    Assert.Contains(":parent_id=\"multiTargetParent('selectedIds')\"",detail);
                }
            }
            if(globalCompoundSource)
            {
                var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                var dependency=compoundSourceParent=="independent"?"other_area_id":"other_country_id";
                Assert.Contains("submitted.Contains("+JsonSerializer.Serialize(dependency)+")",code);
                if(compoundSourceParent!="independent")
                    Assert.Contains("PageMultiGlobalParent901.BindAccount(actor)",code);
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                if(mode==0)
                {
                    var read=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ReadPlan901",staticPrivate)!.GetValue(null));
                    var sql=read.GetType().GetProperty("MySql",hidden)!.GetValue(read)!;
                    var owner=model.Tables.Single(item=>item.Source.Id=="9");
                    var page=owner.Pages.Single(item=>item.Source.Id=="901");
                    var field=kind=="MultiSelectPage"?Assert.Single(MultiSelectCompilation.ForPage(model,owner,page)).Names!:
                        Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page)).Names;
                    Assert.NotNull(field);
                    var expression=Assert.IsType<string>(sql.GetType().GetMethod("Expression",hidden)!.Invoke(sql,[field.Source.ColumnName]));
                    Assert.Contains("BINARY CAST(",expression);
                    Assert.Contains("`"+dependency+"`",expression);
                    if(compoundSourceParent=="independent")Assert.Contains("`source_area_id`",expression);
                    if(globalBusinessSource||projectStoredGlobalParent)AssertBothPhysicalSourceFields(expression);
                    if(storedDictionary&&projectParentScope)
                        Assert.Contains("multi_value.`yz_project_id`=@project_scope_number",expression);
                }
                else
                {
                    var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                        assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                        maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                    var plan=plans["9"]!;
                    var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                    var owner=model.Tables.Single(item=>item.Source.Id=="9");
                    var page=owner.Pages.Single(item=>item.Source.Id=="901");
                    var cache=kind=="MultiSelectPage"?Assert.Single(MultiSelectCompilation.ForPage(model,owner,page)).Names!:
                        Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page)).Names;
                    Assert.NotNull(cache);
                    var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,[cache.Source.ColumnName]));
                    Assert.Contains("BINARY CAST(",expression);
                    Assert.Contains("`"+dependency+"`",expression);
                    if(globalBusinessSource||projectStoredGlobalParent)AssertBothPhysicalSourceFields(expression);
                }
                if((compoundSourceParent=="physical"||(globalBusinessSource||projectStoredGlobalParent)&&compoundSourceParent=="physicalOnly")&&
                    compoundTargetParent=="physical")
                {
                    // 来源物理父与其他范围引用同一表，但切到另一发布页时必须拒绝。
                    var parentPage=catalog.ConfigPages.Single(item=>item.Id=="301");
                    var different=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(parentPage))!;
                    different.Id="319";
                    different.WhereSql+=" AND name <> '另一来源父页'";
                    var fixedKeys=catalog.ConfigColumns.Where(column=>column.Id is "214" or "217"||
                        (globalBusinessSource||projectStoredGlobalParent)&&column.Id=="914").ToArray();
                    var sourceKey=catalog.ConfigColumns.Single(column=>column.Id=="916");
                    foreach(var key in fixedKeys)key.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(parentPage.Id);
                    sourceKey.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(different.Id);
                    catalog.ConfigPages.Add(different);
                    try
                    {
                        var invalid=Assert.ThrowsAny<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog));
                        if(globalBusinessSource||projectStoredGlobalParent)
                        {
                            // 能力审计可以先汇总包装错误，同时核对数据层拒绝的准确原因。
                            var dictionary=catalog.ConfigTables.Single(table=>table.Id=="2");
                            var fields=catalog.ConfigColumns.Where(column=>column.ConfigTableId=="2");
                            var definition=FixedConditionPlan.Compile(catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql,
                                fields.Select(column=>column.ColumnName));
                            var checkboxTarget=kind=="MultiCheckBoxDatabase";
                            var targetParent=(projectStoredGlobalParent
                                ?checkboxTarget
                                    ?MultiTargetParentScope.CompileCheckboxPage(catalog,dictionary,definition,allowGlobalParent:true,allowStoredPhysicalParents:true)
                                    :MultiTargetParentScope.CompileSelectionPage(catalog,dictionary,definition,allowGlobalParent:true,allowStoredPhysicalParents:true)
                                :storedDictionary
                                    ?GlobalCrossTableTarget.StoredMultiParent(catalog,dictionary,catalog.ConfigPages.Single(page=>page.Id=="201"),checkboxTarget)
                                    :MultiTargetParentScope.CompileGlobalPage(catalog,dictionary,definition,checkboxTarget))!;
                            var source=catalog.ConfigTables.Single(table=>table.Id=="9");
                            var relation=catalog.ConfigColumns.Single(column=>column.Id=="95");
                            var binding=targetParent.Source(catalog,source,relation);
                            invalid=Assert.Throws<InvalidOperationException>(()=>
                                NonRedundantReads.RequireCompoundGlobalSourceParent(catalog,"2","201",binding));
                        }
                        Assert.Contains("来源字段与目标字段必须绑定同一个实际发布父页",invalid.Message);
                    }
                    finally
                    {
                        foreach(var key in fixedKeys)key.Extra.Remove("linkConfigPageId");
                        sourceKey.Extra.Remove("linkConfigPageId");
                        catalog.ConfigPages.Remove(different);
                    }
                }
            }
            if(compoundSourceParent is not null&&!globalCompoundSource&&!projectLogicalParent)
            {
                var owner=model.Tables.Single(item=>item.Source.Id=="9");
                var ownerPage=owner.Pages.Single(item=>item.Source.Id=="901");
                var def=Assert.Single(MultiSelectCompilation.ForPage(model,owner,ownerPage));
                var dependency=compoundSourceParent=="physical"?"other_country_id":"other_area_id";
                Assert.Contains(def.CompoundSourceDependencies,field=>field.Source.ColumnName==dependency);
                var service=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                Assert.Contains("submitted.Contains("+JsonSerializer.Serialize(dependency)+")",service);
                Assert.Contains("var targetParentId = logicalRelationParentId;",service);
                const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var export=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ExportReadPlan901",staticPrivate)!.GetValue(null));
                var sql=export.GetType().GetProperty("MySql",hidden)!.GetValue(export)!;
                var expression=Assert.IsType<string>(sql.GetType().GetMethod("Expression",hidden)!.Invoke(sql,[def.Names!.Source.ColumnName]));
                Assert.Contains("BINARY CAST(",expression);
                Assert.Contains("`"+dependency+"`",expression);

                var published=catalog.ConfigPages.Single(item=>item.Id=="901");
                var originalWhere=published.WhereSql;
                published.WhereSql=originalWhere.Replace("other_country_id=@parentId","source_area_id=@parentId",StringComparison.Ordinal);
                var invalid=GenerationModel.Create(catalog,ns);
                var invalidOwner=invalid.Tables.Single(item=>item.Source.Id=="9");
                var input=invalidOwner.Columns.Single(item=>item.Source.Id=="95");
                Assert.Null(MultiSelectCompilation.Resolve(invalid,invalidOwner,invalidOwner.Pages.Single(item=>item.Source.Id=="901"),input).Definition);
                published.WhereSql=originalWhere;

                if(compoundSourceParent=="physical"&&!onlyParent)
                {
                    // 完整包仍使用原弹窗并把业务子页的父参数带入目标组件。
                    foreach(var configPage in catalog.ConfigPages)
                        catalog.ConfigMenus.Add(new(){Id="700"+configPage.Id,YzProjectId=catalog.YzProjectId,
                            YzAdminTypeId=configPage.YzAdminTypeId,Name="页面"+configPage.Id,Kind="GENERATED_PAGE",ConfigPageId=configPage.Id});
                    var full=Path.Combine(directory,"full");
                    new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root());
                    foreach(var operation in new[]{"restore","build"})
                        await NonRedundantApplicationFixture.BuildAsync(full,operation);
                    var detail=await File.ReadAllTextAsync(Path.Combine(full,"frontend/pages/yzp/label_consumer-detail-901.vue"));
                    Assert.Contains("selectPageDialog95",detail);
                    Assert.Contains(":parent_id=\"multiTargetParent('selectedIds')\"",detail);
                    Assert.Contains("\"sameParent\":true",detail);
                }
            }
            if(importLogical)
            {
                const System.Reflection.BindingFlags staticPrivate=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var read=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("MultiImportReadPlan901_95",staticPrivate)!.GetValue(null));
                Assert.Equal(selectedPage,read.RequiresAccount);
                var sql=read.GetType().GetProperty("MySql",hidden)!.GetValue(read)!;
                string Expression(string field)=>Assert.IsType<string>(sql.GetType().GetMethod("Expression",hidden)!.Invoke(sql,[field]));
                if(!logicalParent)Assert.Contains("CASE WHEN",Expression(selfTree?"tree_name":"country_name"));
                if(!selfTree)Assert.Contains("CASE WHEN",Expression("country_id"));
                if(logicalParent)Assert.Equal("country_id",sql.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(sql));
                var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                Assert.Contains("PageAsync(MultiImportReadPlan901_95.BindAccount(actor)",code);
                Assert.Contains("condition:importCondition,currentRead:true",code);
            }
            var targetService=assembly.GetType(ns+".Generated.Services.LabelCrossSourceService",true)!;
            RuntimeHelpers.RunClassConstructor(targetService.TypeHandle);
            if(projectLocalTree)
                await VerifyProjectTreeEndpoints(catalog,directory,ns,assembly,consumer,targetService,kind,mode);
            if(projectLogicalParent)
                await VerifyProjectLogicalParentPlans(catalog,directory,ns,assembly,consumer,targetService,kind,mode);
            if(customCheckboxParentType is not null)
            {
                const System.Reflection.BindingFlags planFlags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags instanceFlags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var plan=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("DerivedCheckboxPlan901_95",planFlags)!.GetValue(null));
                var sql=plan.GetType().GetProperty("MySql",instanceFlags)!.GetValue(plan)!;
                Assert.Equal(parentField,sql.GetType().GetProperty("RequiredMultiParent",instanceFlags)!.GetValue(sql));
                var types=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    sql.GetType().GetProperty("Types",instanceFlags)!.GetValue(sql));
                Assert.Equal(customCheckboxParentType,types[parentField]);

                var table=catalog.ConfigTables.Single(item=>item.Id=="2");
                var key=catalog.ConfigColumns.Single(item=>item.Id=="214");
                var page=catalog.ConfigPages.Single(item=>item.Id=="201");
                var condition=FixedConditionPlan.Compile(page.WhereSql,catalog.ConfigColumns.Where(column=>column.ConfigTableId=="2")
                    .Select(column=>column.ColumnName));
                // 复选专用父字段不能作为普通多选父字段，也不能省略真实父表关联。
                Assert.Throws<InvalidOperationException>(()=>MultiTargetParentScope.Compile(catalog,table,condition));
                var previousLink=key.LinkConfigTableId;
                key.LinkConfigTableId="";
                try
                {
                    Assert.Throws<InvalidOperationException>(()=>MultiTargetParentScope.CompileCheckboxParent(catalog,table,condition));
                }
                finally{key.LinkConfigTableId=previousLink;}
            }
            var ordinaryStaticDictionary=ordinaryBusinessSource&&globalRowProject is not null&&onlyParent&&!projectParentScope;
            if(projectParentScope||ordinaryStaticDictionary)
            {
                const System.Reflection.BindingFlags planFlags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags instanceFlags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                string PlanScope(Type service,string field,string? requiredParent)
                {
                    var plan=Assert.IsType<NonRedundantReadPlan>(service.GetField(field,planFlags)!.GetValue(null));
                    var sql=plan.GetType().GetProperty("MySql",instanceFlags)!.GetValue(plan)!;
                    if(requiredParent is not null)
                        Assert.Equal(requiredParent,sql.GetType().GetProperty("RequiredMultiParent",instanceFlags)!.GetValue(sql));
                    return Assert.IsType<string>(sql.GetType().GetProperty("Scope",instanceFlags)!.GetValue(sql));
                }
                void RequireDictionaryScope(Type service,string field)
                {
                    var scope=PlanScope(service,field,parentField);
                    Assert.Contains("b.`"+parentField+"`",scope);
                    if(projectParentScope)
                        Assert.Contains("b.`yz_project_id`="+(textDictionaryProject?"@project_scope_text":"@project_scope_number"),scope);
                    else
                        Assert.DoesNotContain("b.`yz_project_id`=",scope);
                }
                RequireDictionaryScope(consumer,kind=="MultiCheckBoxDatabase"?"DerivedCheckboxPlan901_95":"MultiDerivedPlan901_95");
                if(kind=="MultiSelectPage"&&!storedDictionary)RequireDictionaryScope(targetService,"CandidateReadPlan201");
                if(kind=="MultiSelectPage"&&storedDictionary)
                {
                    // 冗余物理字典继续由原实体查询生成 SQL，读回使用相同父行及项目。
                    using var session=new Metarill.Data.DatabaseSession(new()
                    {
                        Provider="mysql",ExpectedDatabase="offline",
                        ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"
                    });
                    var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5"){StoreId=9007199254740993};
                    var authorization=exact?new FixedDictionaryAuthorization(actor):null;
                    var query=NonRedundantGeneratedReadTests.CreateDictionarySql(assembly,ns,"LabelCrossSource",session,authorization);
                    foreach(var request in new[]{new Metarill.Core.Contracts.PageRequest{ParentId="9007199254741197"},
                        new Metarill.Core.Contracts.PageRequest{ParentId="9007199254741197",SelectedIds=["9007199254740993"]}})
                    {
                        var scope=query("Query201",[request,actor]);
                        if(exact)Assert.Contains("scope_code",scope);
                        if(globalRowProject==false)Assert.DoesNotContain("yz_project_id",scope);
                        else Assert.Contains("yz_project_id",scope);
                        Assert.Contains(parentField,scope);
                        // 文本父键沿规范 ID 比较，多字段字典的列表和回读须保留全部父条件。
                        Assert.Contains("BINARY",scope,StringComparison.OrdinalIgnoreCase);
                        if(compoundTargetParent=="physical")Assert.Contains("other_country_id",scope);
                        if(!onlyParent)Assert.Contains("store_id",scope);
                    }
                    if(authorization is not null)Assert.Equal(2,authorization.Resolutions);
                }
                if(ordinaryStaticDictionary&&mode==0)
                    Assert.Contains("b.`yz_project_id`=@project_scope_number",PlanScope(consumer,"ReadPlan901",null));
            }
            if(exactLeaf)
            {
                const System.Reflection.BindingFlags planFlags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                const System.Reflection.BindingFlags instanceFlags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var plan=Assert.IsType<NonRedundantReadPlan>(targetService.GetField("ExactReadPlan201",planFlags)!.GetValue(null));
                Assert.Equal("string",plan.OutputTypes["tree_name"]);
                var targetSql=typeof(NonRedundantReadPlan).GetProperty("MySql",instanceFlags)!.GetValue(plan)!;
                var expression=Assert.IsType<string>(targetSql.GetType().GetMethod("Expression",instanceFlags)!.Invoke(targetSql,["tree_name"]));
                Assert.Contains("WITH RECURSIVE",expression);
                Assert.Contains("`delete_no` IS NULL",expression);
                var locking=typeof(MySqlNonRedundantReadPlan).Assembly.GetType("Metarill.Data.Queries.MySqlNonRedundantReadCompiler",true)!
                    .GetMethod("LockNestedReads",planFlags)!;
                var current=Assert.IsType<string>(locking.Invoke(null,[expression]));
                Assert.Contains("FOR SHARE) UNION ALL (SELECT ",current);
                Assert.Contains("FOR SHARE)) SELECT",current);
                Assert.Contains("LIMIT 1 FOR SHARE) END",current);
            }
            if(indirect)RuntimeHelpers.RunClassConstructor(assembly.GetType(ns+".Generated.Services.LabelJoinService",true)!.TypeHandle);
            if((alternateCheckboxName||alternateMultiName)&&!projectStoredGlobalParent)
            {
                const System.Reflection.BindingFlags staticPlan=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                var prefix=alternateMultiName?"MultiDerivedPlan":"DerivedCheckboxPlan";
                var primary=Assert.IsType<NonRedundantReadPlan>(consumer.GetField(prefix+"901_95",staticPlan)!.GetValue(null));
                var alternate=Assert.IsType<NonRedundantReadPlan>(consumer.GetField(prefix+"902_95",staticPlan)!.GetValue(null));
                Assert.Equal(checkboxLabelType??"string",primary.OutputTypes["name"]);
                Assert.Equal("string",alternate.OutputTypes["short_name"]);
                const System.Reflection.BindingFlags instancePlan=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                string Scope(NonRedundantReadPlan plan)
                {
                    var read=plan.GetType().GetProperty("MySql",instancePlan)!.GetValue(plan)!;
                    return Assert.IsType<string>(read.GetType().GetProperty("Scope",instancePlan)!.GetValue(read));
                }
                var scope=Scope(alternate);
                // 当前读标记由实际页面用途决定，目标范围仍须逐项相同。
                if(checkboxConditions&&!storedDictionary)
                    Assert.Equal(Scope(primary).Replace(" /*metarill:nested-current*/","",StringComparison.Ordinal),
                        scope.Replace(" /*metarill:nested-current*/","",StringComparison.Ordinal));
                else Assert.Equal(Scope(primary),scope);
                if(exactGlobalPhysicalDictionary&&!onlyParent)
                {
                    var storeActor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
                    foreach(var candidate in new[]{primary,alternate})
                    {
                        Assert.True(candidate.RequiresAccount);
                        Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(storeActor));
                        var bound=candidate.BindAccount(storeActor with{StoreId=9007199254740993L});
                        var read=bound.GetType().GetProperty("MySql",instancePlan)!.GetValue(bound)!;
                        var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                            read.GetType().GetProperty("Constants",instancePlan)!.GetValue(read));
                        Assert.Contains(9007199254740993L,parameters.Values);
                    }
                }
                if((!alternateMultiName&&!exactGlobalPhysicalCheckbox)||projectParentScope)Assert.Contains("b.`yz_project_id`=@project_scope_number",scope);
                else Assert.DoesNotContain("b.`yz_project_id`",scope);
                Assert.Contains("b.`"+parentField+"`",scope);
                if(compoundTargetParent=="physical")Assert.Contains("b.`other_country_id`",scope);
                if(!onlyParent)Assert.Contains("b.`store_id`",scope);
                if(mode==0)
                {
                    var source=Assert.IsType<NonRedundantReadPlan>(consumer.GetField("ReadPlan902",staticPlan)!.GetValue(null));
                    var read=source.GetType().GetProperty("MySql",instancePlan)!.GetValue(source)!;
                    var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",instancePlan)!
                        .Invoke(read,["selected_names"]));
                    Assert.Contains("multi_value.`short_name`",expression);
                    Assert.Contains("multi_value.`"+parentField+"`",expression);
                    if(checkboxConditions)
                    {
                        Assert.Contains("multi_value.`priority`",expression);
                        Assert.Contains("multi_value.`segment`=b.`segment`",expression);
                    }
                    if((!alternateMultiName&&!exactGlobalPhysicalCheckbox)||projectParentScope)
                        Assert.Contains("multi_value.`yz_project_id`=@project_scope_number",expression);
                    else Assert.DoesNotContain("multi_value.`yz_project_id`",expression);
                    if(compoundTargetParent=="physical")Assert.Contains("multi_value.`other_country_id`",expression);
                }
                Assert.NotNull(consumer.GetMethod("Import902Async"));
                Assert.NotNull(consumer.GetMethod("Export902Async"));
                if(alternateCheckboxName&&mode==1&&compoundTargetParent=="physical")
                {
                    var package=new ApplicationPackager().Create(catalog,Path.Combine(directory,"application"),ns,
                        NonRedundantApplicationFixture.Root());
                    Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
                    if(checkboxConditions)
                        foreach(var operation in new[]{"restore","build"})
                            await NonRedundantApplicationFixture.BuildAsync(Path.Combine(directory,"application"),operation);
                    var config=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="902"&&field.ConfigColumnId=="95");
                    var original=config.Extra["controlDetail"];
                    try
                    {
                        // TIME 用合法的文字常量，确保失败来自字典范围覆盖而非字段类型校验。
                        var conflictingScope = joinedCheckboxLabel ? "priority>=3 AND segment=@formParameters.segment"
                            : checkboxLabelType == "time" ? "name <> '01:02:03'" : "name <> '另一个范围'";
                        config.Extra["controlDetail"]=JsonSerializer.SerializeToElement(new
                            {nameField="short_name",whereSql=conflictingScope});
                        var table=model.Tables.Single(item=>item.Source.Id=="9");
                        var page=table.Pages.Single(item=>item.Source.Id=="902");
                        var column=table.Columns.Single(item=>item.Source.Id=="95");
                        var rejected=DatabaseCheckboxCompilation.Resolve(model,table,page,column);
                        Assert.Null(rejected.Definition);
                        Assert.Contains(globalRowProject is not null&&(exactGlobalPhysicalCheckbox||!exact&&(storedDictionary||checkboxConditions))
                            ?"表级复选附加条件":"实际发布字典页覆盖",rejected.Reason);
                    }
                    finally{config.Extra["controlDetail"]=original;}
                }
            }
            Assert.NotNull(consumer.GetMethod("Import901Async"));
            Assert.NotNull(consumer.GetMethod("Export901Async"));
            if(globalBusinessSource)
            {
                Assert.NotNull(consumer.GetMethod("Import902Async"));
                Assert.NotNull(consumer.GetMethod("Export902Async"));
                const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                var validate=consumer.GetMethod("ValidateActor",flags)!;
                // 普通来源按已生成的字典项目条件核对，全局来源在身份入口固定发布项目。
                if(!ordinaryBusinessSource||projectParentScope&&!storedDictionary)
                {
                    var error=Assert.Throws<System.Reflection.TargetInvocationException>(()=>
                        validate.Invoke(null,[new RuntimeActor(7,"合成账号",false,"999","9")]));
                    Assert.IsType<UnauthorizedAccessException>(error.InnerException);
                }
                var metadata=GenerationMetadataPublisher.ForRelations(catalog);
                var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/LabelConsumerService.g.cs"));
                Assert.Contains("if (existing.Count > 1)",code);
                if(checkboxConditions)
                {
                    Assert.Contains("FixedConditionPlan.Compile("+
                        JsonSerializer.Serialize("priority>=2 AND segment=@formParameters.segment"),code);
                    Assert.Contains("[\"formParameters.segment\"]=entity.Segment",code);
                    if(mode==0)Assert.Contains("relationContext[\"segment\"]",code);
                }
                if(storedDictionary&&formParent&&kind=="MultiCheckBoxDatabase")
                {
                    Assert.Contains("entity.SourceScopeId",code);
                    if(mode==0)Assert.Contains("relationContext[\"sourceScopeId\"]",code);
                }
                if(projectStoredGlobalParent&&physicalProjectCheckbox)
                    Assert.Contains($"query=session.Select<global::{ns}.Generated.Entities.LabelCrossSource>().Where(row=>row.YzProjectId==long.Parse(actor.ProjectId",code);
                else if(ordinaryBusinessSource&&!projectParentScope)Assert.Contains("projectId:actor.ProjectId",code);
                foreach(var id in new[]{"901","902"})
                {
                    var scope=metadata.ConfigPages.Single(page=>page.Id==id).WhereSql;
                    Assert.Equal(!formParent,scope.Contains("source_scope_id=@parentId",StringComparison.Ordinal));
                    Assert.Equal(!onlyParent||parentAccount,scope.Contains("store_id=@current_store_id",StringComparison.Ordinal));
                }
            }
            if(mode==1)
            {
                var targets=MixedRelationPropagationCompilation.ForModel(model).MixedTargets;
                var physicalGlobal=globalBusinessSource||compoundTargetParent=="physical"&&globalRowProject is not null;
                Assert.Contains(physicalGlobal?"label_cross_source":selfTree?"label_cross_tree":"label_cross_country",targets);
                if(indirect)Assert.Contains("label_cross_source",targets);
                if(parent)Assert.Contains(logicalParent||globalParent?"label_cross_country":"label_scope_parent",targets);
                if(recursive||selectedPage)
                {
                    var target=physicalGlobal?"label_cross_source":recursive?"label_scope_zone":selfTree?"label_cross_tree":"label_cross_country";
                    Assert.Contains(target,targets);
                    var runtime=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                    var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(runtime.GetProperty("Catalog")!.GetValue(null));
                    Assert.Contains(target,published.MixedTargets);
                    if(physicalGlobal)
                    {
                        const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                        var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(published.GetType().GetProperty("Plans",hidden)!.GetValue(published));
                        var plan=plans["9"]!;
                        var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                        var sql=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,["selected_names"]));
                        if(compoundTargetParent=="physical")Assert.Contains("`other_country_id`",sql);
                        if(globalBusinessSource)
                        {
                            Assert.Contains("`source_scope_id`",sql);
                            var scope=Assert.IsType<string>(read.GetType().GetProperty("Scope",hidden)!.GetValue(read));
                            Assert.Contains("`yz_project_id`",scope);
                        }
                        Assert.Contains("`"+parentField+"`",sql);
                        if(checkboxConditions)
                        {
                            Assert.Contains("multi_value.`priority`",sql);
                            Assert.Contains("multi_value.`segment`=b.`segment`",sql);
                            var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                                read.GetType().GetProperty("Reverse",hidden)!.GetValue(read));
                            Assert.Contains(reverse.Cast<object>(),item=>
                                Equals("label_cross_source",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                                outputs.TryGetValue("selected_names",out var fields)&&fields.Contains("priority")&&fields.Contains("segment"));
                        }
                        if(joinedCheckboxLabel)
                        {
                            Assert.Contains("`label_terminal`",sql);
                            var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                                read.GetType().GetProperty("Reverse",hidden)!.GetValue(read));
                            Assert.Contains(reverse.Cast<object>(),item=>
                                Equals("label_terminal",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> fields&&
                                fields.TryGetValue("selected_names",out var changed)&&changed.Contains("display_value"));
                        }
                        if(!onlyParent||parentAccount)Assert.Contains("`store_id`",sql);
                        else Assert.DoesNotContain("`store_id`",sql);
                        if(exactGlobalPhysicalDictionary&&!onlyParent)
                            Assert.Contains("BINARY CAST(multi_value.`store_id` AS CHAR)=BINARY CAST(b.`store_id` AS CHAR)",sql);
                        if(projectParentScope)Assert.Contains("multi_value.`yz_project_id`="+(textDictionaryProject?"@project_scope_text":"@project_scope_number"),sql);
                        else if(storedDictionary&&globalRowProject==false)
                        {
                            Assert.DoesNotContain("multi_value.`yz_project_id`",sql);
                            var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                                read.GetType().GetProperty("Reverse",hidden)!.GetValue(read)).Cast<object>().ToArray();
                            IReadOnlySet<string> Dependencies(string table,string output="selected_names")
                            {
                                var edges=reverse.Where(item=>Equals(table,item.GetType().GetProperty("TargetTable")!.GetValue(item)));
                                return edges.Select(item=>Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(
                                    item.GetType().GetProperty("Outputs")!.GetValue(item))).Where(outputs=>outputs.ContainsKey(output))
                                    .SelectMany(outputs=>outputs[output]).ToHashSet(StringComparer.Ordinal);
                            }
                            var dictionaryFields=Dependencies("label_cross_source");
                            Assert.Contains("name",dictionaryFields);
                            Assert.Contains("delete_no",dictionaryFields);
                            Assert.Contains(parentField,dictionaryFields);
                            if(compoundTargetParent=="physical")Assert.Contains("other_country_id",dictionaryFields);
                            var parentFields=Dependencies(globalParent?"label_cross_country":"label_scope_parent");
                            Assert.Contains("delete_no",parentFields);
                            Assert.Contains(parentAccount?"store_id":"yz_project_id",parentFields);
                            if(alternateMultiName)
                            {
                                var alternateFields=Dependencies("label_cross_source","selected_short_names");
                                Assert.Contains("short_name",alternateFields);
                                Assert.Contains(parentField,alternateFields);
                            }
                        }
                        if(alternateCheckboxName||alternateMultiName)
                        {
                            var alternateSql=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!
                                .Invoke(read,["selected_short_names"]));
                            Assert.Contains("multi_value.`short_name`",alternateSql);
                            Assert.Contains("multi_value.`"+parentField+"`",alternateSql);
                            if((!alternateMultiName&&!exactGlobalPhysicalCheckbox)||projectParentScope)
                                Assert.Contains("multi_value.`yz_project_id`=@project_scope_number",alternateSql);
                            else Assert.DoesNotContain("multi_value.`yz_project_id`",alternateSql);
                            Assert.Contains("b.`source_scope_id`",alternateSql);
                            if(compoundTargetParent=="physical")Assert.Contains("multi_value.`other_country_id`",alternateSql);
                            if(!onlyParent)Assert.Contains("b.`store_id`",alternateSql);
                        }
                        if(literalParent)
                        {
                            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                                read.GetType().GetField("constants",hidden)!.GetValue(read));
                            // 每个显示字段单独编译参数，核对本表达式确实使用发布常量。
                            var parameter=Assert.Single(parameters,pair=>Equals(pair.Value,"排除目标页名称")&&
                                sql.Contains(pair.Key,StringComparison.Ordinal));
                            Assert.Contains(parameter.Key,sql);
                        }
                    }
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>两个来源父键相等后，实际目标的两个字段仍各自参与绑定。</summary>
    private static void AssertBothPhysicalSourceFields(string expression)
    {
        Assert.Contains("BINARY CAST(b.`source_scope_id`",expression);
        Assert.Contains("BINARY CAST(b.`other_country_id`",expression);
        Assert.Contains("multi_value.`target_scope_id`",expression);
        Assert.Contains("multi_value.`other_country_id`",expression);
    }

    /// <summary>执行生成后的固定 SQL 计划，核对候选、Excel 和保存读锁中的项目与逻辑父级。</summary>
    private static async Task VerifyProjectLogicalParentPlans(MetadataCatalog catalog,string directory,string ns,
        Assembly assembly,Type consumerType,Type targetType,string kind,int mode)
    {
        const BindingFlags staticPrivate=BindingFlags.Static|BindingFlags.NonPublic;
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        const string parentId="9007199254741991";
        const long id=9007199254740995L;
        var checkbox=kind=="MultiCheckBoxDatabase";
        var actor=new RuntimeActor(7,"项目级联验收",false,catalog.YzProjectId,"5"){StoreId=9007199254741987L};
        NonRedundantReadPlan Plan(Type service,string field)=>
            Assert.IsType<NonRedundantReadPlan>(service.GetField(field,staticPrivate)!.GetValue(null));
        var plans=checkbox?[Plan(consumerType,"DerivedCheckboxPlan901_95")]:
            new[]{Plan(targetType,"CandidateReadPlan201"),Plan(consumerType,"MultiDerivedPlan901_95")};
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var compound=targetPage.WhereSql.Contains("other_country_id=",StringComparison.Ordinal);
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="901");
        var sourceCompound=sourcePage.WhereSql.Contains("other_country_id=",StringComparison.Ordinal);
        if(sourceCompound)
        {
            var owner=catalog.ConfigTables.Single(table=>table.Id=="9");
            var target=catalog.ConfigTables.Single(table=>table.Id=="2");
            var relation=catalog.ConfigColumns.Single(column=>column.Id=="95");
            var parent=Assert.IsType<MultiTargetParentScope>(GlobalCrossTableTarget.ExactPageParent(catalog,target,targetPage));
            var binding=parent.Source(catalog,owner,relation,sourcePage);
            Assert.Equal(new[]{"other_country_id","source_scope_id"},
                binding.AdditionalColumns.Prepend(binding.Column).Select(field=>field.ColumnName).Order().ToArray());

            // 真实生成的最终保存校验须在查父或写缓存之前拒绝两个不同的持久键。
            var transport=new DerivedRuleRecordGenerationTests.Transport(plans[^1].OutputTypes);
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.LabelConsumerMapper",true)!,session)!;
            var service=Activator.CreateInstance(consumerType,[session,mapper,new SnowflakeIdGenerator(947),
                Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),new FixedDictionaryAuthorization(actor,allowSource:true)])!;
            var entity=Activator.CreateInstance(assembly.GetType(ns+".Generated.Entities.LabelConsumer",true)!)!;
            entity.GetType().GetProperty("SelectedIds")!.SetValue(entity,"[\"9007199254740995\"]");
            entity.GetType().GetProperty("SourceScopeId")!.SetValue(entity,9007199254741991L);
            entity.GetType().GetProperty("OtherCountryId")!.SetValue(entity,9007199254741992L);
            var guard=consumerType.GetMethod(checkbox?"ValidateCheckbox901_95Async":"ValidateMulti901_95Async",hidden)!;
            var submitted=new HashSet<string>{"selected_ids","source_scope_id","other_country_id"};
            object?[] arguments=checkbox
                ?[entity,actor,submitted,CancellationToken.None,RecordMutationOperation.Import]
                :[entity,actor,submitted,true,CancellationToken.None,RecordMutationOperation.Import];
            await session.InTransactionAsync(async()=>
            {
                var rejected=await Assert.ThrowsAsync<InvalidOperationException>(()=>(Task)guard.Invoke(service,arguments)!);
                Assert.Contains(checkbox?"来源父字段必须属于同一父记录":"来源父字段必须指向同一条记录",rejected.Message);
                Assert.Empty(transport.Commands);
                return true;
            });
        }
        foreach(var plan in plans)
        {
            var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",hidden)!.GetValue(plan)!;
            var parentField=Assert.IsType<string>(mysql.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(mysql));
            Assert.Contains(parentField,compound?new[]{"country_id","other_country_id"}:new[]{"country_id"});
            var transport=new DerivedRuleRecordGenerationTests.Transport(plan.OutputTypes){ProjectId=catalog.YzProjectId,CountResult=1};
            transport.RowValue=(field,_)=>field switch{"id"=>id,"country_name"=>"业务父名称","name"=>"只允许甲",
                "country_id"=>parentId,"yz_project_id"=>catalog.YzProjectId,_=>null};
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
            var reader=new NonRedundantReader(session);
            var scoped=plan.BindAccount(actor);
            var missing=await Assert.ThrowsAsync<InvalidOperationException>(()=>
                reader.PageAsync(scoped,[],[new("id")],1,20,projectId:actor.ProjectId));
            Assert.Contains("必须绑定实际父ID",missing.Message);
            Assert.Empty(transport.Commands);
            foreach(var current in new[]{false,true})
            {
                Func<Task<bool>> read=async()=>
                {
                    var rows=await reader.PageAsync(scoped,[new(parentField,FixedReadComparison.Equal,parentId),
                        new("name",FixedReadComparison.In,new object?[]{"只允许甲"})],[new("id")],1,20,
                        projectId:actor.ProjectId,currentRead:current);
                    Assert.Equal(id,NonRedundantReads.Value<long>(Assert.Single(rows.Records),"id"));
                    return true;
                };
                if(current)await session.InTransactionAsync(read);
                else await session.InReadSnapshotAsync(read);
                Assert.NotEmpty(transport.Commands);
                foreach(var command in transport.Commands)
                {
                    Assert.Contains("b.`yz_project_id`=@project_scope_number",command.Sql);
                    Assert.Contains("`label_cross_country`",command.Sql);
                    Assert.Contains("`label_cross_area`",command.Sql);
                    if(compound)
                    {
                        Assert.Contains("b.`place_id`",command.Sql);
                        Assert.Contains("b.`other_area_id`",command.Sql);
                    }
                    Assert.Contains(command.Values,value=>Equals(value,parentId)||Equals(value,9007199254741991L));
                    Assert.Contains(actor.StoreId,command.Values);
                    Assert.Contains("只允许甲",command.Values);
                    Assert.Contains("排除目标页名称",command.Values);
                    Assert.Equal(current,command.Sql.Contains("FOR SHARE",StringComparison.OrdinalIgnoreCase));
                }
                transport.Commands.Clear();
            }
        }

        var model=GenerationModel.Create(catalog,ns);
        if(mode==1)
        {
            var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
            var entries=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
            var entry=entries["9"]!;
            var read=Assert.IsType<MySqlNonRedundantReadPlan>(entry.GetType().GetProperty("Read")!.GetValue(entry));
            var owner=model.Tables.Single(table=>table.Source.Id=="9");
            var page=owner.Pages.Single(item=>item.Source.Id=="901");
            var cache=checkbox?Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page)).Names!:
                Assert.Single(MultiSelectCompilation.ForPage(model,owner,page)).Names!;
            var projection=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,[cache.Source.ColumnName]));
            Assert.Contains("multi_value.`yz_project_id`=@project_scope_number",projection);
            if(sourceCompound)
            {
                var from=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                Assert.Contains("b.`source_scope_id`",from+projection);
                Assert.Contains("b.`other_country_id`",from+projection);
            }
            else Assert.Contains("b.`source_scope_id`",projection);
            Assert.Contains("b.`store_id`",projection);
            if(compound)
            {
                Assert.Contains("multi_value.`place_id`",projection);
                Assert.Contains("multi_value.`other_area_id`",projection);
            }
            var propagation=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("label_cross_country",propagation.MixedTargets);
            Assert.Contains("label_cross_area",propagation.MixedTargets);
            if(owner.IsGlobal)
            {
                // 全局缓存必须同时证明实际字典项目和来源持久父表，两个条件都不可缺少。
                var changed=JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
                var source=changed.ConfigTables.Single(table=>table.Id=="9");
                var target=changed.ConfigTables.Single(table=>table.Id=="2");
                var relation=changed.ConfigColumns.Single(column=>column.Id=="95");
                var dictionary=changed.ConfigPages.Single(item=>item.Id=="201");
                Assert.True(GlobalMultipleRelationTarget.RequireCached(changed,source,relation,target).UsesExactLogicalProjectParentPage);
                var condition=dictionary.WhereSql;
                dictionary.WhereSql=condition.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
                var unscoped=Assert.Throws<NotSupportedException>(()=>
                    GlobalMultipleRelationTarget.RequireCached(changed,source,relation,target));
                Assert.Contains("全局多值来源必须绑定受支持的已发布字典页",unscoped.Message);
                dictionary.WhereSql=condition;
                changed.ConfigColumns.Single(column=>column.Id=="914").LinkConfigTableId="5";
                var wrongParent=Assert.Throws<InvalidOperationException>(()=>
                    GlobalMultipleRelationTarget.RequireCached(changed,source,relation,target));
                Assert.Contains("同一真实父表",wrongParent.Message);
            }
        }
        var full=Path.Combine(directory,"full-project-logical-parent");
        Assert.True(new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
        foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(full,operation);
    }

    /// <summary>执行真实生成的候选、回读和 Excel 解析，核对项目范围与原事务。</summary>
    private static async Task VerifyProjectTreeEndpoints(MetadataCatalog catalog,string directory,string ns,Assembly assembly,
        Type consumerType,Type targetType,string kind,int mode)
    {
        const BindingFlags staticPrivate=BindingFlags.Static|BindingFlags.NonPublic;
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        const long id=9007199254740995L;
        var checkbox=kind=="MultiCheckBoxDatabase";
        var plan=Assert.IsType<NonRedundantReadPlan>((checkbox?consumerType.GetField("DerivedCheckboxPlan901_95",staticPrivate):
            targetType.GetField("CandidateReadPlan201",staticPrivate))!.GetValue(null));
        var actor=new RuntimeActor(7,"项目树多值验收",false,catalog.YzProjectId,"5"){StoreId=9007199254741987L};
        var authorization=new FixedDictionaryAuthorization(actor,allowSource:true);
        var transport=new DerivedRuleRecordGenerationTests.Transport(plan.OutputTypes){ProjectId=catalog.YzProjectId,CountResult=1};
        transport.RowValue=(field,_)=>field switch{"id"=>id,"tree_name"=>"指定项目叶","name"=>"目标名称",
            "yz_project_id"=>catalog.YzProjectId,_=>null};
        using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
            ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
        var consumer=Create(consumerType);
        await session.InReadSnapshotAsync(async()=>
        {
            if(checkbox)
            {
                var read=consumerType.GetMethod("CheckboxOptions901_95Async")!;
                await (Task)read.Invoke(consumer,[new DatabaseCheckboxOptionsRequest(null,null,null),actor,CancellationToken.None])!;
                await (Task)read.Invoke(consumer,[new DatabaseCheckboxOptionsRequest(null,null,[id]),actor,CancellationToken.None])!;
            }
            else
            {
                var target=Create(targetType);
                await (Task)targetType.GetMethod("Page201Async")!.Invoke(target,[new PageRequest{PageNo=1,PageSize=20},actor,CancellationToken.None])!;
                var selected=new SelectionRowsRequest{SelectedIds=["9007199254740995"]};
                await (Task)targetType.GetMethod("SelectionSelected201Async")!.Invoke(target,[selected,actor,CancellationToken.None])!;
            }
            return true;
        });
        // 复选的原候选和已选均使用带计数的固定读取，多选的已选入口只读取主键集合。
        Assert.Equal(checkbox?4:3,transport.Commands.Count);
        Assert.Contains(id,transport.Commands[^1].Values);
        CheckCommands(current:false);
        transport.Commands.Clear();
        await session.InTransactionAsync(async()=>
        {
            var import=consumerType.GetMethod(checkbox?"ImportCheckbox901_95Async":"ImportMulti901_95Async",hidden)!;
            var cell=JsonSerializer.SerializeToElement(new[]{checkbox&&mode==1?"9007199254740995":"指定项目叶"});
            var ids=await (Task<JsonElement>)import.Invoke(consumer,[cell,null,actor,CancellationToken.None])!;
            Assert.Equal("9007199254740995",Assert.Single(ids.EnumerateArray()).GetString());
            if(checkbox&&mode==1)
            {
                // 冗余复选的工作簿保存原 ID，写事务内的最终字段校验负责重新读取范围。
                var entity=Activator.CreateInstance(assembly.GetType(ns+".Generated.Entities.LabelConsumer",true)!)!;
                entity.GetType().GetProperty("SelectedIds")!.SetValue(entity,ids.GetRawText());
                var validate=consumerType.GetMethod("ValidateCheckbox901_95Async",hidden)!;
                await (Task)validate.Invoke(consumer,[entity,actor,new HashSet<string>{"selected_ids"},CancellationToken.None,RecordMutationOperation.Import])!;
            }
            Assert.All(transport.Commands,command=>Assert.Same(session.CurrentTransaction,command.Transaction));
            CheckCommands(current:true);
            return true;
        });

        if(mode==1)
        {
            var model=GenerationModel.Create(catalog,ns);
            var propagation=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("label_cross_tree",propagation.MixedTargets);
            Assert.Contains("label_cross_source",propagation.MixedTargets);
        }
        if(mode==0)
        {
            // 去掉实际项目等值后，全局字典不得再读取项目内树。
            var shared=JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
            var page=shared.ConfigPages.Single(item=>item.Id=="201");
            page.WhereSql=page.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
            var rejected=Assert.Throws<NotSupportedException>(()=>checkbox
                ?NonRedundantReads.CompileGlobalExactSingleCandidate(shared,"2","201",["id","tree_name"],[],null,null,["tree_name"])
                :NonRedundantReads.CompileExactMultiLabel(shared,"2","201","tree_name",["id","tree_name"],[]));
            Assert.Contains("全局共享候选要求显式全局的内部目标树",rejected.Message);
        }
        var full=Path.Combine(directory,"full-project-tree");
        Assert.True(new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
        foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(full,operation);

        object Create(Type serviceType)
        {
            var mapperType=assembly.GetType(ns+".Generated.Mappers."+serviceType.Name[..^"Service".Length]+"Mapper",true)!;
            var mapper=Activator.CreateInstance(mapperType,session)!;
            return Activator.CreateInstance(serviceType,[session,mapper,new SnowflakeIdGenerator(947),
                Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
        }

        void CheckCommands(bool current)
        {
            Assert.NotEmpty(transport.Commands);
            foreach(var command in transport.Commands)
            {
                Assert.Contains("`label_cross_tree`",command.Sql);
                Assert.Contains("b.`yz_project_id`=@project_scope_number",command.Sql);
                Assert.Contains(actor.StoreId,command.Values);
                foreach(var expected in new[]{"排除目标页名称","关闭节点","只允许甲"})Assert.Contains(expected,command.Values);
                Assert.Equal(current&&!checkbox,command.Values.Contains("指定%"));
                Assert.Equal(current,command.Sql.Contains("FOR SHARE",StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    /// <summary>外层国家的候选条件取自内层区域名称，内层仍按当前项目及原固定名称筛选。</summary>
    private static void AddRecursiveCountry(MetadataCatalog catalog,bool global)
    {
        var country=catalog.ConfigTables.Single(table=>table.Id=="3");
        country.IsRongyu=0;
        var candidate=catalog.ConfigPages.Single(page=>page.Id=="301");
        if(global)
        {
            country.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            candidate.WhereSql=candidate.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==country.Id&&column.ColumnName=="yz_project_id");
            catalog.ConfigColumns.Remove(project);
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project.Id);
        }
        candidate.WhereSql+=" AND scope_zone_name <> '排除区域'";
        foreach(var (id,role) in new[]{("6","zone"),("7","site")})
        {
            catalog.ConfigTables.Add(new(){Id=id,TableName="label_scope_"+role,IsRongyu=1});
            catalog.ConfigColumns.AddRange([
                new(){Id=id+"1",ConfigTableId=id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id=id+"2",ConfigTableId=id,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id=id+"3",ConfigTableId=id,ColumnName="name",LogicalType="string"}
            ]);
            catalog.ConfigPages.Add(new(){Id=id+"01",ConfigTableId=id,
                WhereSql="yz_project_id=@current_yz_project_id"+(role=="zone"?" AND name <> '有效区域'":"")});
            catalog.ConfigPageColumns.Add(new(){Id=id+"013",ConfigPageId=id+"01",ConfigColumnId=id+"3"});
        }
        catalog.ConfigColumns.Add(new(){Id="74",ConfigTableId="7",ColumnName="zone_id",LogicalType="int64",LinkConfigTableId="6"});
        catalog.ConfigPageColumns.Add(new(){Id="70174",ConfigPageId="701",ConfigColumnId="74"});
        var definition=JsonSerializer.Serialize(new
        {
            sourceMode="crossTable",
            levels=new object[]{
                new{table="label_scope_zone",columnPrefix="scope_zone"},
                new{table="label_scope_site",columnPrefix="scope_site",parentField="zone_id"}}
        });
        catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",ColumnName="scope_site_id",LogicalType="int64",
            ControlKind="CascadeTree",LinkConfigTableId="7",ControlDetail=definition});
        catalog.ConfigPageColumns.Add(new(){Id="30139",ConfigPageId="301",ConfigColumnId="39",
            Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement(definition)}});
    }
}
