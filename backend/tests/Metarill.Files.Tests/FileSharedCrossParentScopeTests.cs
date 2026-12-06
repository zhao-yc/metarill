using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Runtime.Files;
using Metarill.Runtime.Persistence;
using Xunit;
namespace Metarill.Files.Tests;

/// <summary>共享文件父范围必须按全部真实末端一致恢复，不能逐控件误判稀疏空祖先。</summary>
public sealed class FileSharedCrossParentScopeTests
{
    /// <summary>四键、短主叶及派生目标都在发布时冻结成同一个组身份；物理父外键保持独立。</summary>
    [Theory][InlineData("string","string",false,false)][InlineData("string","int64",false,false)][InlineData("int64","string",false,false)][InlineData("int64","int64",false,false)][InlineData("string","int64",true,false)][InlineData("int64","string",true,false)][InlineData("string","int64",false,true)]
    public void Published_file_scopes_share_one_group_and_keep_physical_owner(string type,string parent,bool shorter,bool derived)
    {
        var c=Catalog(type,parent,shorter,derived);var context=new FileMetadataContext([c]);var frozen=context.Catalogs.Single();Assert.True(context.HasLogicalFileParents);
        foreach(var id in new[]{"101","102","103","104","105"}){var scope=context.PageScope(frozen,frozen.ConfigPages.Single(p=>p.Id==id));var cross=Assert.Single(scope.Crosses);Assert.Equal("15",cross.SourceId);Assert.Equal(shorter?3:4,cross.StorageNames.Count);if(id=="105")Assert.Single(scope.Parents);else Assert.Empty(scope.Parents);}
        c.ConfigColumns.Single(x=>x.Id=="16").ControlDetail="{}";Assert.Equal(shorter?3:4,Assert.Single(context.PageScope(frozen,frozen.ConfigPages.Single(p=>p.Id=="101")).Crosses).StorageNames.Count);
    }
    /// <summary>已发布的全局共享业务页必须声明真实的行项目等值。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Global_shared_file_parent_requires_a_published_row_project(bool projectColumn)
    {
        var catalog = Catalog("string", "int64");
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        catalog.YzAdminTypes.Add(new() { Id = "9", YzProjectId = catalog.YzProjectId });
        foreach (var page in catalog.ConfigPages.Where(page => page.ConfigTableId == source.Id))
        {
            page.YzAdminTypeId = "9";
            page.WhereSql = page.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ", "", StringComparison.Ordinal);
            if (page.WhereSql == "yz_project_id=@current_yz_project_id") page.WhereSql = "";
        }
        var published = catalog.ConfigPages.Single(page => page.Id == "102");
        if (!projectColumn)
        {
            catalog.ConfigColumns.RemoveAll(column => column.Id == "13");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "13");
        }

        Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, published));
    }

    /// <summary>普通物理列或共享逻辑列和父范围共存，非法精确字段不能放宽文件来源。</summary>
    [Theory]
    [InlineData("name", true, false)]
    [InlineData("countryName", true, true)]
    [InlineData("countryId", true, true)]
    [InlineData("unknown_scope", false, false)]
    [InlineData("api_key", false, false)]
    [InlineData("array_scope", false, false)]
    public void Shared_parent_exact_match_requires_a_published_scalar(string field,bool allowed,bool derived)
    {
        var catalog=Catalog("string","int64");
        var page=catalog.ConfigPages.Single(item=>item.Id=="102");
        catalog.YzAdminTypes.Add(new(){Id="900",YzProjectId=catalog.YzProjectId});
        page.YzAdminTypeId="900";
        page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(field);
        catalog.ConfigColumns.Add(new(){Id="901",YzProjectId=catalog.YzProjectId,ConfigTableId=page.ConfigTableId,ColumnName="api_key",LogicalType="string"});
        catalog.ConfigColumns.Add(new(){Id="902",YzProjectId=catalog.YzProjectId,ConfigTableId=page.ConfigTableId,ColumnName="array_scope",LogicalType="json"});
        var context=new FileMetadataContext([catalog]);
        var frozen=context.Catalogs.Single();
        var source=frozen.ConfigPages.Single(item=>item.Id==page.Id);
        if(!allowed)
        {
            Assert.Throws<NotSupportedException>(()=>context.PageScope(frozen,source));
            return;
        }
        Assert.True(Assert.Single(context.PageScope(frozen,source).Crosses).IsShared);
        var exact=context.ExactField(frozen,source);
        Assert.Equal(derived,exact.Derived);
        Assert.Equal(derived,exact.Shared);
    }

    /// <summary>共享父级叠加普通联接或按来源页绑定的联接，只发布附件和真实父级存储。</summary>
    [Theory]
    [InlineData(false,"shared")]
    [InlineData(true,"shared")]
    [InlineData(false,"independent")]
    [InlineData(true,"independent")]
    [InlineData(true,"mixed")]
    [InlineData(false,"unparented")]
    [InlineData(true,"unparented")]
    [InlineData(true,"physical")]
    public void File_parents_support_a_published_joined_exact_field(bool scoped,string parents)
    {
        var catalog=JoinedExactCatalog(scoped,parents);
        var context=new FileMetadataContext([catalog]);
        var frozen=Assert.Single(context.Catalogs);
        var source=frozen.ConfigPages.Single(item=>item.Id=="102");
        var scope=context.PageScope(frozen,source);
        Assert.Equal(parents switch{"mixed"=>2,"unparented" or "physical"=>0,_=>1},scope.Crosses.Count);
        Assert.Equal(parents is "shared" or "mixed",scope.Crosses.Any(parent=>parent.IsShared));
        Assert.Equal(parents=="physical"?1:0,scope.Parents.Count);
        Assert.True(context.NeedsFileReadSnapshot);
        var exact=context.ExactField(frozen,source);
        Assert.True(exact.Derived);
        Assert.False(exact.Shared);
        var plan=Assert.IsType<NonRedundantReadPlan>(context.DerivedExactPlan(frozen,source,
            frozen.ConfigColumns.Single(item=>item.ColumnName=="attachments")));
        Assert.All(scope.Crosses.SelectMany(parent=>parent.StorageNames),name=>Assert.Contains(name,plan.OutputTypes.Keys));
        Assert.All(scope.Parents,parent=>Assert.Contains(parent.Source.ColumnName,plan.OutputTypes.Keys));
        Assert.DoesNotContain("branch_name",plan.OutputTypes.Keys);
        Assert.Equal(scoped,plan.RequiresAccount);
        if(scoped)
        {
            var actor=new Metarill.Core.Security.RuntimeActor(12,"测试",false,"1","900");
            Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
            Assert.NotSame(plan,plan.BindAccount(actor with{StoreId=5}));
        }
    }

    /// <summary>相同附件联接通过普通页、物理外键子页和逻辑父级验证。</summary>
    internal static MetadataCatalog JoinedExactCatalog(bool scoped,string parents)
    {
        var catalog=Catalog("int64","int64");
        var page=catalog.ConfigPages.Single(item=>item.Id=="102");
        catalog.YzAdminTypes.Add(new(){Id="900",YzProjectId=catalog.YzProjectId});
        page.YzAdminTypeId="900";
        page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("branchName");
        if(parents is "independent" or "mixed")AddIndependentParent(catalog,page,parents=="mixed");
        if(parents is "unparented" or "physical")
        {
            foreach(var sourcePage in catalog.ConfigPages.Where(item=>item.ConfigTableId==page.ConfigTableId))
                sourcePage.WhereSql="yz_project_id=@current_yz_project_id";
            if(parents=="physical")page.WhereSql+=" AND owner_country_id=@parentId";
        }
        catalog.ConfigTables.Add(new(){Id="6",YzProjectId="1",TableName="file_shared_branch",IsRongyu=scoped?0:1});
        catalog.ConfigColumns.AddRange([
            new(){Id="61",YzProjectId="1",ConfigTableId="6",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",YzProjectId="1",ConfigTableId="6",ColumnName="name",LogicalType="string"},
            new(){Id="63",YzProjectId="1",ConfigTableId="6",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="64",YzProjectId="1",ConfigTableId="6",ColumnName="store_id",LogicalType="int64"},
            new(){Id="65",YzProjectId="1",ConfigTableId="6",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="19",YzProjectId="1",ConfigTableId="1",ColumnName="branch_id",LogicalType="int64",
                LinkConfigTableId="6",ControlKind=scoped?"List":"",
                ControlDetail=scoped?"""{"tableId":"6","nameField":"name"}""":""},
            new(){Id="20",YzProjectId="1",ConfigTableId="1",ColumnName="branch_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("branch.name")}}
        ]);
        if(scoped)
        {
            catalog.ConfigPages.Add(new(){Id="601",YzProjectId="1",ConfigTableId="6",
                WhereSql="yz_project_id=@current_yz_project_id AND store_id=@current_store_id"});
            catalog.ConfigPageColumns.Add(new(){Id="60162",YzProjectId="1",ConfigPageId="601",ConfigColumnId="62",IsShow=1});
            catalog.ConfigPageColumns.Add(new(){Id="10219",YzProjectId="1",ConfigPageId="102",ConfigColumnId="19",IsEdit=1});
        }

        return catalog;
    }

    /// <summary>共享逻辑父与独立级联或自树的精确匹配各自核验，并保留真实稀疏存储槽。</summary>
    [Theory]
    [InlineData("isolatedCountryName","string",false,false)]
    [InlineData("isolatedPlaceId","int64",false,false)]
    [InlineData("treeName","string",false,false)]
    [InlineData("isolatedCountryName","string",true,false)]
    [InlineData("treeName","string",true,false)]
    [InlineData("isolatedCountryName","string",false,true)]
    [InlineData("isolatedPlaceId","int64",false,true)]
    [InlineData("treeName","string",false,true)]
    [InlineData("treeName","string",true,true)]
    [InlineData("isolatedCountryName","string",false,false,true)]
    [InlineData("isolatedCountryId","string",false,true,true)]
    [InlineData("isolatedCountryId","string",true,false,true)]
    public void Shared_file_parent_supports_another_published_exact_path(string field,string type,bool changedShape,bool compound,bool textKey=false)
    {
        var catalog=Catalog(type,textKey?"string":"int64");
        var page=catalog.ConfigPages.Single(item=>item.Id=="102");
        catalog.YzAdminTypes.Add(new(){Id="900",YzProjectId=catalog.YzProjectId});
        foreach(var item in catalog.ConfigPages)item.YzAdminTypeId="900";
        page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(field);
        if(compound)AddIndependentParent(catalog,page,true);
        var selfTree=field=="treeName";
        JsonNode definition;
        if(selfTree)
        {
            catalog.ConfigColumns.Add(new(){Id="28",YzProjectId="1",ConfigTableId="2",ColumnName="parent_file_shared_country_id",
                LogicalType="int64",LinkConfigTableId="2"});
            catalog.ConfigPageColumns.Add(new(){Id="20128",YzProjectId="1",ConfigPageId="201",ConfigColumnId="28",IsShow=1});
            definition=JsonNode.Parse("""{"sourceMode":"selfTree","selfTree":{"table":"file_shared_country","idField":"id","nameField":"name","parentField":"parent_file_shared_country_id","rootMode":"blank"}}""")!;
        }
        else
        {
            definition=JsonNode.Parse(catalog.ConfigColumns.Single(item=>item.Id=="15").ControlDetail)!;
            foreach(var level in definition["levels"]!.AsArray())level!["columnPrefix"]="isolated_"+level["columnPrefix"]!.GetValue<string>();
            if(textKey)
            {
                definition["levels"]![0]!["idField"]="business_key";
                catalog.ConfigColumns.Add(new(){Id="209",YzProjectId="1",ConfigTableId="2",ColumnName="business_key",
                    LogicalType="string",ColumnLength="50",IsDbNotNull=1});
                catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="210",configTableId="2",isUnique=1}));
                catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="211",configIndexId="210",configColumnId="209"}));
            }
        }
        catalog.ConfigColumns.Add(new(){Id="19",YzProjectId="1",ConfigTableId="1",ControlKind="CascadeTree",
            ColumnName=selfTree?"tree_id":"isolated_place_id",LinkConfigTableId=selfTree?"2":"4",LogicalType=type,ControlDetail=definition.ToJsonString()});
        var fieldPage=new PageColumnMetadata{Id="10219",YzProjectId="1",ConfigPageId=page.Id,ConfigColumnId="19",IsEdit=1};
        catalog.ConfigPageColumns.Add(fieldPage);
        if(changedShape)
        {
            if(selfTree)definition["selfTree"]!["parentField"]="id";
            else definition["levels"]![1]!["parentField"]="id";
            fieldPage.Extra["controlDetail"]=JsonSerializer.SerializeToElement(definition.ToJsonString());
        }

        var context=new FileMetadataContext([catalog]);
        var frozen=context.Catalogs.Single();
        var source=frozen.ConfigPages.Single(item=>item.Id==page.Id);
        if(changedShape)
        {
            Assert.Throws<NotSupportedException>(()=>context.PageScope(frozen,source));
            return;
        }
        var scopes=context.PageScope(frozen,source).Crosses;
        Assert.Equal(compound?2:1,scopes.Count);
        Assert.Single(scopes,parent=>parent.IsShared);
        var exact=context.ExactField(frozen,source);
        Assert.True(exact.Derived);
        Assert.Equal(!selfTree,exact.Shared);
        Assert.Equal(selfTree,exact.SelfTree);
        var plan=Assert.IsType<NonRedundantReadPlan>(context.DerivedExactPlan(frozen,source,
            frozen.ConfigColumns.Single(item=>item.ColumnName=="attachments")));
        Assert.Contains("attachments",plan.OutputTypes.Keys);
        Assert.All(scopes.SelectMany(parent=>parent.StorageNames),name=>Assert.Contains(name,plan.OutputTypes.Keys));
        Assert.DoesNotContain(exact.Column.ColumnName,plan.OutputTypes.Keys);
    }

    /// <summary>展示分隔符不参与文件父身份；同一页修改目标父键仍须关闭整个范围。</summary>
    [Theory]
    [InlineData("single")]
    [InlineData("shared")]
    [InlineData("redundant")]
    public void Page_display_joiner_preserves_file_parent_proof(string shape)
    {
        var (catalog, controlId, pageId) = shape switch
        {
            "single" => (FileCrossParentScopeTests.Catalog("file_display_joiner", "string", "int64"), "15", "101"),
            "shared" => (Catalog("string", "int64", shorter: true), "16", "105"),
            "redundant" => (FileRedundantSharedParentScopeTests.Catalog("string", "int64"), "16", "105"),
            _ => throw new ArgumentException("未知测试模型。", nameof(shape))
        };
        var control = catalog.ConfigColumns.Single(column => column.Id == controlId);
        var pageField = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == pageId && field.ConfigColumnId == controlId);
        var baseline = FileReferenceScope.CompilePage(catalog, catalog.ConfigTables[0], catalog.ConfigPages.Single(page => page.Id == pageId));
        var overlay = JsonNode.Parse(control.ControlDetail)!.AsObject();
        overlay["displayJoiner"] = " > ";
        pageField.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay.ToJsonString());

        var registry = new FileMetadataContext([catalog]);
        var published = registry.Catalogs.Single();
        Assert.True(registry.HasLogicalFileParents);
        var scope = registry.PageScope(published, published.ConfigPages.Single(page => page.Id == pageId));
        Assert.Equal(Assert.Single(baseline.Crosses).StorageNames, Assert.Single(scope.Crosses).StorageNames);
        Assert.Equal(baseline.Parents.Select(parent => parent.Source.Id), scope.Parents.Select(parent => parent.Source.Id));

        overlay["levels"]![1]!["parentField"] = "id";
        pageField.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay.ToJsonString());
        registry = new FileMetadataContext([catalog]);
        published = registry.Catalogs.Single();
        Assert.Throws<NotSupportedException>(() => registry.PageScope(published, published.ConfigPages.Single(page => page.Id == pageId)));
    }

    /// <summary>共享同伴的坏名称／范围／覆盖、歧义目标页与非法父身份都不能按单个好分支发布。</summary>
    [Theory][InlineData("peer")][InlineData("overlay")][InlineData("target")][InlineData("ambiguous")][InlineData("hidden")][InlineData("logicalAccount")][InlineData("exact")][InlineData("global")][InlineData("view")][InlineData("parentName")]
    public void Broken_shared_peer_or_identity_keeps_entire_page_closed(string kind)
    {
        var c=Catalog("string","int64");if(kind=="peer"){var col=c.ConfigColumns.Single(x=>x.Id=="16");var json=JsonNode.Parse(col.ControlDetail)!;json["levels"]![2]!["nameField"]="missing";col.ControlDetail=json.ToJsonString();}if(kind=="overlay")c.ConfigPageColumns.Single(x=>x.ConfigPageId=="101"&&x.ConfigColumnId=="16").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{}");if(kind=="target")c.ConfigPages.Single(x=>x.Id=="501").WhereSql="name=@unknown";if(kind=="ambiguous"){var page=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(c.ConfigPages.Single(x=>x.Id=="501")))!;page.Id="502";c.ConfigPages.Add(page);foreach(var field in c.ConfigPageColumns.Where(x=>x.ConfigPageId=="501").ToArray()){var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;copy.Id="502_"+copy.Id;copy.ConfigPageId="502";c.ConfigPageColumns.Add(copy);}}if(kind=="hidden"){var field=c.ConfigPageColumns.Single(x=>x.ConfigPageId=="501"&&x.ConfigColumnId=="52");field.IsShow=0;field.IsEdit=0;}if(kind=="logicalAccount")c.ConfigPages.Single(x=>x.Id=="101").WhereSql+=" AND country_id=@current_yz_manager_id";if(kind=="exact")c.ConfigPages.Single(x=>x.Id=="101").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("name");if(kind=="global")c.ConfigTables.Single(x=>x.Id=="5").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");if(kind=="view")c.ConfigTables.Single(x=>x.Id=="5").IsView=1;if(kind=="parentName")c.ConfigPages.Single(x=>x.Id=="101").WhereSql="country_name=@parentId";var context=new FileMetadataContext([c]);var f=context.Catalogs.Single();Assert.Throws<NotSupportedException>(()=>context.PageScope(f,f.ConfigPages.Single(x=>x.Id=="101")));
    }
    /// <summary>已发布全局共同祖先与独立分支同时编译文件范围，目标可不带项目列。</summary>
    [Theory][InlineData("2",false,false)][InlineData("2",true,true)][InlineData("5",false,true)][InlineData("5",true,false)]
    public void Published_global_shared_file_scope_keeps_frozen_group(string targetId,bool shorter,bool noProject)
    {
        var c=Catalog("string","int64",shorter);var target=c.ConfigTables.Single(table=>table.Id==targetId);target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");c.ConfigPages.Single(page=>page.ConfigTableId==targetId).WhereSql="enabled=1";if(noProject){var removed=c.ConfigColumns.Where(column=>column.ConfigTableId==targetId&&column.ColumnName=="yz_project_id").Select(column=>column.Id).ToHashSet(StringComparer.Ordinal);c.ConfigColumns.RemoveAll(column=>removed.Contains(column.Id));c.ConfigPageColumns.RemoveAll(field=>removed.Contains(field.ConfigColumnId));}
        var table=c.ConfigTables[0];var sourcePage=c.ConfigPages.Single(page=>page.Id=="101");var group=SharedCrossTableSparseSelection.Compile(table,"15",c.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));var scopes=group.Branches.Select(branch=>FileCrossParentScope.CompileBranch(c,table,sourcePage,c.ConfigColumns.Single(column=>column.Id==branch.SourceColumnId),group.BranchSelection(branch.SourceColumnId),0).Binding).ToArray();_=NonRedundantReads.CompileWithCrossTables(c,table.Id,["id"],scopes,group.Slots.Select(slot=>slot.ColumnName).ToArray());
        var context=new FileMetadataContext([c]);var frozen=context.Catalogs.Single();Assert.Equal(shorter?3:4,Assert.Single(context.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="101")).Crosses).StorageNames.Count);
    }
    /// <summary>空组、祖先／后代并存、缺位和错误类型在访问目标前拒绝；离线端口不提供任何假成功。</summary>
    [Theory][InlineData("empty")][InlineData("ancestor")][InlineData("missing")][InlineData("format")][InlineData("type")]
    public async Task Invalid_shared_raw_storage_is_denied_before_query(string kind)
    {
        var c=Catalog("string","int64");var scope=FileReferenceScope.CompilePage(c,c.ConfigTables[0],c.ConfigPages[0]);var row=new Dictionary<string,object?>{{"country_id",null},{"area_id",null},{"place_id",null},{"warehouse_id",null}};if(kind=="ancestor"){row["country_id"]="1";row["warehouse_id"]="4";}if(kind=="missing")row.Remove("area_id");if(kind=="format")row["warehouse_id"]="04";if(kind=="type")row["warehouse_id"]=4L;using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>FileCrossParentScope.ValuesAsync(scope.Crosses,new SqlRowStore(session,c),row,new Metarill.Core.Security.RuntimeActor(12,"测试",false,"1","3"),false,default));
    }
    /// <summary>用同一地区表建立另一条完全独立的路径，两条范围引用同一个 parentId。</summary>
    private static void AddIndependentParent(MetadataCatalog catalog,PageMetadata page,bool keepShared)
    {
        var source=catalog.ConfigColumns.Single(column=>column.Id=="15");
        var definition=JsonNode.Parse(source.ControlDetail)!;
        foreach(var level in definition["levels"]!.AsArray())
            level!["columnPrefix"]="parent_"+level["columnPrefix"]!.GetValue<string>();
        catalog.ConfigColumns.Add(new(){Id="950",YzProjectId=catalog.YzProjectId,ConfigTableId=page.ConfigTableId,ControlKind="CascadeTree",
            ColumnName="parent_place_id",LinkConfigTableId=source.LinkConfigTableId,LogicalType=source.LogicalType,ControlDetail=definition.ToJsonString()});
        catalog.ConfigPageColumns.Add(new(){Id=page.Id+"950",YzProjectId=catalog.YzProjectId,
            ConfigPageId=page.Id,ConfigColumnId="950",IsShow=1,IsEdit=1});
        const string condition="parent_area_id=@parentId";
        page.WhereSql=keepShared?page.WhereSql+" AND "+condition:page.WhereSql.Replace("area_id=@parentId",condition,StringComparison.Ordinal);
    }

    /// <summary>在原固定文件模型中只增加共享仓库和物理国家归属；全部范围来自元数据。</summary>
    internal static MetadataCatalog Catalog(string type,string parent,bool shorter=false,bool derived=false)
    {
        const string prefix="file_shared";var c=FileCrossParentScopeTests.Catalog(prefix,type,parent);var first=c.ConfigColumns.Single(x=>x.Id=="15");var warehouse=JsonNode.Parse(first.ControlDetail)!;warehouse["levels"]![2]!["table"]=prefix+"_warehouse";warehouse["levels"]![2]!["columnPrefix"]="warehouse";c.ConfigTables.Add(new(){Id="5",TableName=prefix+"_warehouse",IsRongyu=1});c.ConfigColumns.AddRange([new(){Id="51",ConfigTableId="5",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="52",ConfigTableId="5",ColumnName="name",LogicalType="string"},new(){Id="53",ConfigTableId="5",ColumnName="yz_project_id",LogicalType="int64"},new(){Id="54",ConfigTableId="5",ColumnName="delete_no",LogicalType="datetime"},new(){Id="55",ConfigTableId="5",ColumnName="enabled",LogicalType="bool"},new(){Id="56",ConfigTableId="5",ColumnName="area_id",LogicalType=parent,LinkConfigTableId="3"},new(){Id="16",ConfigTableId="1",ColumnName="warehouse_id",LogicalType=type,ControlKind="CascadeTree",ControlDetail=warehouse.ToJsonString(),LinkConfigTableId="5"},new(){Id="18",ConfigTableId="1",ColumnName="owner_country_id",LogicalType=type,LinkConfigTableId="2"}]);c.ConfigPages.Add(new(){Id="501",ConfigTableId="5",WhereSql="yz_project_id=@current_yz_project_id AND enabled=1"});foreach(var id in new[]{"52","56"})c.ConfigPageColumns.Add(new(){Id="501"+id,ConfigPageId="501",ConfigColumnId=id,IsShow=1});foreach(var id in new[]{"16","18"})c.ConfigPageColumns.Add(new(){Id="101"+id,ConfigPageId="101",ConfigColumnId=id,IsShow=1,IsEdit=1});
        if(shorter){first.ColumnName="area_id";first.LinkConfigTableId="3";var json=JsonNode.Parse(first.ControlDetail)!;json["levels"]!.AsArray().RemoveAt(2);first.ControlDetail=json.ToJsonString();}
        var original=c.ConfigPages.Single(p=>p.Id=="101");foreach(var (id,condition) in new[]{("102","area_id=@parentId"),("103",(shorter?"area":"place")+"_id=@parentId"),("104","warehouse_id=@parentId"),("105","country_id=@parentId AND owner_country_id=@parentId")}){var page=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;page.Id=id;page.WhereSql="yz_project_id=@current_yz_project_id AND "+condition;c.ConfigPages.Add(page);foreach(var field in c.ConfigPageColumns.Where(f=>f.ConfigPageId=="101").ToArray()){var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;copy.Id=id+"_"+field.Id;copy.ConfigPageId=id;c.ConfigPageColumns.Add(copy);}}
        if(derived){c.ConfigTables.Add(new(){Id="6",TableName=prefix+"_company",IsRongyu=1});c.ConfigColumns.AddRange([new(){Id="61",ConfigTableId="6",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="62",ConfigTableId="6",ColumnName="name",LogicalType="string"},new(){Id="63",ConfigTableId="6",ColumnName="yz_project_id",LogicalType="int64"}]);foreach(var t in c.ConfigTables.Where(x=>x.Id is "2" or "3" or "4")){t.IsRongyu=0;var name=c.ConfigColumns.Single(x=>x.ConfigTableId==t.Id&&x.ColumnName=="name");name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");c.ConfigColumns.Add(new(){Id=t.Id+"9",ConfigTableId=t.Id,ColumnName="company_id",LogicalType="int64",LinkConfigTableId="6"});}}
        foreach(var record in c.ConfigTables.Cast<MetadataRecord>().Concat(c.ConfigColumns).Concat(c.ConfigPages).Concat(c.ConfigPageColumns))record.YzProjectId=c.YzProjectId;return c;
    }
}
