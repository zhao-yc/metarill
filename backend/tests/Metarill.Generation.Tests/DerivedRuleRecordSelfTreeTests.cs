using System.Reflection;
using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Xunit;
namespace Metarill.Generation.Tests;

public sealed partial class DerivedRuleRecordGenerationTests
{
    /// <summary>仅被规则引用的自树叶名也需按发布页读取。真实生成入口和事务内规则读使用同一固定树路径。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public async Task Self_tree_leaf_used_only_in_record_rules_respects_the_published_tree(bool derived,bool hasParent=false,
        bool pageNameOverride=false)
    {
        const string application="Example.RuleTree";
        const string prefix="rule_tree";
        const long storeId=9007199254741993L;
        const long parentKey=9007199254741995L;
        var requestParent=hasParent?parentKey.ToString(CultureInfo.InvariantCulture):null;
        var catalog=derived?DerivedSelfTreeTests.Catalog(prefix,"int64","string",false):
            RedundantMultiNameCacheTests.Published(NonRedundantSelfTreeTests.Catalog(prefix,"string","int64"));
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");
        source.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("treeName == '受限叶名'");
        source.Extra["isUpdate"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new{id="86000",configPageId=source.Id,
            yzProjectId=catalog.YzProjectId,actionType=1,name="按树叶规则执行",sql="/admin/custom/derived-rule/probe",visibleScheme="VisibleWhenWritable"}));
        var target=catalog.ConfigPages.Single(page=>page.Id=="301");
        target.WhereSql+=" AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new(){Id="93",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"});
        if(pageNameOverride)
        {
            catalog.ConfigColumns.Add(new(){Id="94",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                ColumnName="short_name",LogicalType="string"});
            catalog.ConfigPageColumns.Add(new(){Id="30194",ConfigPageId=target.Id,ConfigColumnId="94",YzProjectId=catalog.YzProjectId});
            var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
            var options=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
            options["selfTree"]!["nameField"]="short_name";
            catalog.ConfigPageColumns.Single(column=>column.ConfigPageId==source.Id&&column.ConfigColumnId==control.Id)
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(options.ToJsonString());
        }
        if(hasParent)AddExactRuleSourceParent(catalog,source);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-rule-tree");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var model=GenerationModel.Create(catalog,application);
            var table=model.Tables.Single(item=>item.Source.Id=="2");
            var page=Assert.Single(table.Pages);
            Assert.DoesNotContain(page.Searchable.Concat(page.Sortable),column=>column.Source.ColumnName=="tree_name");
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),application);
            await File.WriteAllTextAsync(Path.Combine(directory,"Directory.Build.props"),
                "<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var serviceType=assembly.GetType(application+".Generated.Services."+table.Name+"Service",true)!;
            var plan=Assert.IsType<NonRedundantReadPlan>(serviceType.GetField("RuleRecordPlan201",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null));
            Assert.True(plan.RequiresAccount);

            string? leaf="受限叶名";
            var transport=new Transport(plan.OutputTypes){ProjectId=catalog.YzProjectId,
                RowValue=(name,sql)=>name switch
                {
                    "id" when hasParent&&sql.Contains("FROM `rule_tree_owner`",StringComparison.Ordinal)=>parentKey,
                    "id"=>Transport.Id, "yz_project_id"=>catalog.YzProjectId, "name"=>"来源行",
                    "tree_id"=>derived?(object)101L:"101", "tree_name"=>leaf, "owner_id"=>parentKey, _=>null
                }};
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
            var actor=new RuntimeActor(8,"自树规则",false,catalog.YzProjectId,source.YzAdminTypeId){StoreId=storeId};
            var authorization=new Authorization(actor,"201"){ParentPage=hasParent?"9301":null};
            var mapper=Activator.CreateInstance(assembly.GetType(application+".Generated.Mappers."+table.Name+"Mapper",true)!,session)!;
            var service=Activator.CreateInstance(serviceType,[session,mapper,new SnowflakeIdGenerator(949),
                Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
            var rule=ReadOnlyConditionRule.Compile("treeName == '受限叶名'");
            async Task VerifyRead(string method, BindingFlags binding, object?[] args, bool locking)
            {
                transport.Commands.Clear();
                var execution=Assert.IsAssignableFrom<Task>(serviceType.GetMethod(method,binding)!.Invoke(service,args));
                await execution;
                var record=Assert.IsAssignableFrom<IGeneratedRuleRecord>(execution.GetType().GetProperty("Result")!.GetValue(execution));
                Assert.True(record.TryGetLoadedRuleValue("tree_name",out var value));
                Assert.Equal(leaf,value);
                Assert.Equal(leaf is not null,rule.IsReadOnly(new Dictionary<string,object?>{{"treeName",value}}));
                var command=transport.Commands[^1];
                if(hasParent&&binding.HasFlag(BindingFlags.Public))
                {
                    Assert.Equal(2,transport.Commands.Count);
                    var parent=transport.Commands[0];
                    AssertParentQuery(parent.Sql,parent.Values);
                    Assert.Same(parent.Transaction,command.Transaction);
                    Assert.Equal(System.Data.IsolationLevel.RepeatableRead,command.Isolation);
                }
                else Assert.Single(transport.Commands);
                Assert.Contains("WITH RECURSIVE",command.Sql);
                Assert.Contains("JSON_CONTAINS",command.Sql);
                Assert.Contains(prefix+"_tree",command.Sql);
                Assert.Contains(".`delete_no`",command.Sql);
                Assert.Contains(".`store_id`",command.Sql);
                Assert.Contains(".`status`",command.Sql);
                if(pageNameOverride)Assert.Contains(".`short_name`",command.Sql);
                Assert.Contains(command.Values,value=>value is long accountStore&&accountStore==storeId);
                Assert.Contains(command.Values,value=>value is int integer&&integer==1||value is long number&&number==1L);
                Assert.DoesNotContain(storeId.ToString(),command.Sql);
                Assert.Equal(locking,command.Sql.Contains("FOR SHARE",StringComparison.Ordinal));
                if(locking)
                {
                    Assert.Same(session.CurrentTransaction,command.Transaction);
                    Assert.True(System.Text.RegularExpressions.Regex.Matches(command.Sql,"FOR SHARE").Count>=3);
                }
                Assert.Equal(derived&&!pageNameOverride,command.Sql.Contains(prefix+"_company",StringComparison.Ordinal));
            }
            await VerifyRead("ReadAgentRecord201Async",BindingFlags.Public|BindingFlags.Instance,
                [Transport.Id,requestParent,"update",actor,authorization,CancellationToken.None],false);
            await VerifyRead("ReadButtonRecord201Async",BindingFlags.Public|BindingFlags.Instance,
                [Transport.Id,requestParent,"86000",actor,CancellationToken.None],false);
            if(hasParent)
            {
                async Task ReadAgent()
                {
                    var task=Assert.IsAssignableFrom<Task>(serviceType.GetMethod("ReadAgentRecord201Async")!.Invoke(service,
                        [Transport.Id,requestParent,"update",actor,authorization,CancellationToken.None]));
                    await task;
                }
                transport.Commands.Clear();
                authorization.AllowParent=false;
                await Assert.ThrowsAsync<UnauthorizedAccessException>(ReadAgent);
                Assert.Empty(transport.Commands);
                authorization.AllowParent=true;
                transport.HasRow=false;
                await Assert.ThrowsAsync<RecordParentScopeException>(ReadAgent);
                var parent=Assert.Single(transport.Commands);
                AssertParentQuery(parent.Sql,parent.Values);
                Assert.Null(session.CurrentTransaction);
                transport.HasRow=true;
            }
            leaf=null;
            await session.InTransactionAsync(async()=>
            {
                await VerifyRead("ReadRuleRecord201CoreAsync",BindingFlags.NonPublic|BindingFlags.Instance,
                    [Transport.Id,requestParent,"86000",actor,true,true,CancellationToken.None],true);
                return true;
            });
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        static void AssertParentQuery(string sql,object?[] values)
        {
            Assert.Contains("FROM `rule_tree_owner`",sql);
            Assert.DoesNotContain("FROM `rule_tree_source`",sql);
            Assert.Contains("只允许甲",values);
            Assert.Contains("父字典停用",values);
            Assert.Contains(parentKey,values);
            Assert.DoesNotContain("FOR UPDATE",sql);
            Assert.DoesNotContain("FOR SHARE",sql);
        }
    }

    /// <summary>实际原下拉父字典有独立精确范围，来源仍使用物理父键。</summary>
    private static void AddExactRuleSourceParent(MetadataCatalog catalog,PageMetadata source)
    {
        var project=catalog.YzProjectId;
        catalog.ConfigTables.Add(new(){Id="930",YzProjectId=project,TableName="rule_tree_owner",IsRongyu=0,
            Extra=new(){["scopeKind"]=JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="93001",ConfigTableId="930",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="93002",ConfigTableId="930",YzProjectId=project,ColumnName="name",LogicalType="string"},
            new(){Id="93003",ConfigTableId="930",YzProjectId=project,ColumnName="access_tag",LogicalType="string"},
            new(){Id="93004",ConfigTableId="930",YzProjectId=project,ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="93005",ConfigTableId=source.ConfigTableId,YzProjectId=project,ColumnName="owner_id",LogicalType="int64",
                LinkConfigTableId="930",ControlKind="List",ControlDetail="""{"tableId":"930","pageId":"9301","nameField":"name"}"""}
        ]);
        catalog.ConfigPages.Add(new(){Id="9301",ConfigTableId="930",YzProjectId=project,YzAdminTypeId=source.YzAdminTypeId,
            WhereSql="name <> '父字典停用'",Extra=new(){["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("access_tag")}});
        catalog.ConfigPageColumns.Add(new(){Id="93012",ConfigPageId="9301",ConfigColumnId="93002",YzProjectId=project,IsShow=1});
        source.WhereSql+=" AND owner_id=@parent_id";
        catalog.YzAdminTypes.Single(item=>item.Id==source.YzAdminTypeId).Extra["exactDataManageMatchField"]=
            JsonSerializer.SerializeToElement("realName");
    }
}
