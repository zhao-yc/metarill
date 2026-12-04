using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Runtime.Files;
using Metarill.Runtime.Persistence;
using Xunit;
namespace Metarill.Files.Tests;

/// <summary>R1物理父不会被稀疏重算，公共证明、投影及真实类型在发出查询前固定。</summary>
public sealed class FileRedundantSharedParentScopeTests
{
    /// <summary>四键、长短分支、普通及全局位置和派生目标都逐页冻结实际物理字段。</summary>
    [Theory][InlineData("string","string",false,false)][InlineData("string","int64",false,false)][InlineData("int64","string",false,false)][InlineData("int64","int64",false,false)][InlineData("string","int64",true,false)][InlineData("int64","string",true,false)][InlineData("string","int64",false,true)]
    public void Parent_scopes_keep_actual_physical_fields(string type,string parent,bool shorter,bool derived)
    {
        var catalog=Catalog(type,parent,shorter,derived);foreach(var global in derived?new[]{""}:new[]{"","2","3","4","5"})
        {
            if(shorter&&global=="4")continue;var c=JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;if(global.Length>0)ApplyGlobal(c,global,true);var registry=new FileMetadataContext([c]);var frozen=registry.Catalogs.Single();Assert.True(registry.HasLogicalFileParents);
            foreach(var id in new[]{"101","102","103","104","105"}){var scope=registry.PageScope(frozen,frozen.ConfigPages.Single(p=>p.Id==id));var expected=id=="102"?"area_id":id=="103"?(shorter?"area_id":"place_id"):id=="104"?"warehouse_id":"country_id";Assert.Contains(scope.Crosses,cross=>Assert.Single(cross.StorageNames)==expected);Assert.All(scope.Crosses,cross=>Assert.StartsWith("r1:",cross.SourceId));if(id=="105"&&global=="2"){Assert.Empty(scope.Parents);Assert.Equal(2,scope.Crosses.Count);}else if(id=="105")Assert.Single(scope.Parents);}
            c.ConfigColumns.Single(column=>column.Id=="16").ControlDetail="{}";Assert.Single(registry.PageScope(frozen,frozen.ConfigPages.Single(p=>p.Id=="101")).Crosses);
        }
    }

    /// <summary>附件从实际的两个物理字段读取父值，页面声明也必须保留全局字典的固定范围。</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Legacy_list_page_is_part_of_the_redundant_parent_scope(bool pageInControl, bool noProject)
    {
        var catalog = Catalog("int64", "int64");
        ApplyGlobal(catalog, "2", noProject);
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "18");
        foreign.LinkConfigTableId = "";
        foreign.ControlDetail = pageInControl ? """{"pageId":"201","nameField":"name"}""" : """{"nameField":"name"}""";
        if (pageInControl) foreign.Extra.Remove("linkConfigPageId");

        var context = new FileMetadataContext([catalog]);
        var frozen = Assert.Single(context.Catalogs);
        var parents = RedundantSharedParents.Compile(frozen, "1", "105");
        var level = Assert.Single(parents[foreign.Id].Levels);
        Assert.Equal("201", level.PageId);
        Assert.Equal("enabled=1", level.ConditionDefinition);
        var scope = context.PageScope(frozen, frozen.ConfigPages.Single(page => page.Id == "105"));
        Assert.Empty(scope.Parents);
        Assert.Equal(2, scope.Crosses.Count);
        Assert.Contains(scope.Crosses, path => path.StorageNames.SequenceEqual([foreign.ColumnName]));
    }

    /// <summary>原下拉的固定条件只约束实际物理下拉父字段，共用字典的级联父仍保留原页条件。</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, false, true)]
    public async Task Redundant_list_control_conditions_are_kept_on_the_physical_parent(bool account, bool global, bool pageOverride = false)
    {
        var catalog = Catalog("int64", "int64");
        if(global)ApplyGlobal(catalog, "2", noProject: true);
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "18");
        var whereSql = account ? "name<>'隐藏' AND id=@current_store_id" : "name<>'隐藏'";
        if(pageOverride)
        {
            var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="105"&&item.ConfigColumnId==foreign.Id);
            field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new {whereSql}));
        }
        else foreign.ControlDetail=JsonSerializer.Serialize(new {tableId="2",nameField="name",whereSql});

        var context = new FileMetadataContext([catalog]);
        var frozen = Assert.Single(context.Catalogs);
        var plans = RedundantSharedParents.Compile(frozen, "1", "105");
        var physical = Assert.Single(plans[foreign.Id].Levels);
        Assert.True(physical.RequiresCurrentScope);
        if(!global)Assert.NotNull(physical.ProjectType);
        var scope = Assert.IsType<RedundantListParentScope>(physical.ListScope);
        var actor = new Metarill.Core.Security.RuntimeActor(12,"测试",false,"1","9");
        Assert.Empty(scope.BindAccount(actor with {StoreId=9007199254740993L}).Variables);
        Assert.False(Assert.Single(plans.Values, path => path.ColumnId != foreign.Id).Levels.Single().RequiresCurrentScope);
        var compiled = context.PageScope(frozen, frozen.ConfigPages.Single(page => page.Id == "105"));
        Assert.Equal(2, compiled.Crosses.Count);
        if(account)
        {
            var fileParent=Assert.Single(compiled.Crosses,path=>path.StorageNames.SequenceEqual([foreign.ColumnName]));
            using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});
            var record=new Dictionary<string,object?>{{foreign.ColumnName,9007199254740993L}};
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>fileParent.PathKeysAsync(
                new SqlRowStore(session,frozen),record,actor,false,default));
        }
    }

    /// <summary>共用分支的全局中层同时保留发布页身份与真实文本项目列。</summary>
    [Fact]
    public void Shared_redundant_file_parent_preserves_the_global_dictionary_project()
    {
        var catalog=Catalog("string","int64");
        ApplyGlobal(catalog,"3",false);
        var dictionary=catalog.ConfigPages.Single(page=>page.ConfigTableId=="3");
        dictionary.WhereSql+=" AND yz_project_id=@current_yz_project_id";
        catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id").LogicalType="string";
        var plans=RedundantSharedParents.Compile(catalog,"1","103");
        var path=Assert.Single(plans.Values);
        var level=Assert.Single(path.Levels,item=>item.TableId=="3");
        Assert.Equal(dictionary.Id,level.PageId);
        Assert.Equal("string",level.ProjectType);
        var context=new FileMetadataContext([catalog]);
        var frozen=context.Catalogs.Single();
        Assert.Single(context.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="103")).Crosses);
    }
    /// <summary>单链复用附件范围入口，根、中层和末级都取实际存储父键。</summary>
    [Fact]
    public void Independent_parent_page_uses_the_actual_physical_scope()
    {
        var catalog=Catalog("string","int64");
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="16");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="16"||field.ConfigPageId=="104");
        catalog.ConfigPages.RemoveAll(page=>page.Id=="104");
        var context=new FileMetadataContext([catalog]);
        var frozen=context.Catalogs.Single();
        foreach(var (pageId,column,depth) in new[]{("101","country_id",0),("102","area_id",1),("103","place_id",2)})
        {
            var scope=context.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id==pageId));
            var path=Assert.Single(scope.Crosses);
            Assert.Equal(column,Assert.Single(path.StorageNames));
            Assert.Equal(depth,path.Level);
            Assert.Empty(scope.Parents);
        }
    }

    /// <summary>坏同伴、覆盖、范围、身份和缓存名称不能由另一个有效分支补足。</summary>
    [Theory][InlineData("peer")][InlineData("overlay")][InlineData("unknownExact")]
    [InlineData("globalMissingSourceProject")][InlineData("globalMissingSiblingProject")]
    [InlineData("unpublished")][InlineData("parentName")][InlineData("variable")]
    [InlineData("physicalPage")][InlineData("hidden")][InlineData("nameLink")]
    public void Unproven_parent_page_is_closed(string kind)
    {
        var catalog=Catalog("string","int64");
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="101");
        if(kind=="peer")catalog.ConfigColumns.Single(column=>column.Id=="16").ControlDetail="{}";
        if(kind=="overlay")catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="16")
            .Extra["controlDetail"]=JsonSerializer.SerializeToElement("{}");
        if(kind=="unknownExact")sourcePage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("missing_scope");
        if(kind is "globalMissingSourceProject" or "globalMissingSiblingProject")
        {
            // 全局冗余表的共享物理槽由同表页面共用，每张发布页都必须限定实际行项目。
            catalog.ConfigTables.Single(table=>table.Id=="1").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(kind=="globalMissingSourceProject")sourcePage.WhereSql="country_id=@parentId";
            else catalog.ConfigPages.Single(page=>page.Id=="102").WhereSql="area_id=@parentId";
        }
        if(kind=="unpublished")catalog.ConfigTables.Single(table=>table.Id=="1").YzProjectId="";
        if(kind is "parentName" or "nameLink")sourcePage.WhereSql="country_name=@parentId";
        if(kind=="hidden")
        {
            var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="501"&&item.ConfigColumnId=="52");
            field.IsShow=0;
            field.IsEdit=0;
        }
        if(kind=="nameLink")
            catalog.ConfigColumns.Add(new(){Id="1099",YzProjectId=catalog.YzProjectId,ConfigTableId="1",
                ColumnName="country_name",LogicalType="string",LinkConfigTableId="2"});
        if(kind is "variable" or "physicalPage")
        {
            ApplyGlobal(catalog,"2",false);
            if(kind=="variable")catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="yz_project_id<>@current_yz_project_id";
            else catalog.ConfigColumns.Single(column=>column.Id=="18").Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
        }
        var pageId=kind=="physicalPage"?"105":"101";
        var registry=new FileMetadataContext([catalog]);
        var frozen=registry.Catalogs.Single();
        Assert.Throws<NotSupportedException>(()=>registry.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id==pageId)));
    }
    /// <summary>实际字段类型和规范格式错误时不连接数据库，不能用隐式数值转换借用节点。</summary>
    [Theory][InlineData("string","01")][InlineData("string","+1")][InlineData("string","1.0")][InlineData("string",null)][InlineData("int64","1")]
    public async Task Invalid_actual_parent_is_rejected_before_query(string type,string? value)
    {
        var c=Catalog(type,"int64");var scope=FileReferenceScope.CompilePage(c,c.ConfigTables.Single(t=>t.Id=="1"),c.ConfigPages.Single(p=>p.Id=="101"));using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>FileCrossParentScope.ValuesAsync(scope.Crosses,new SqlRowStore(session,c),new Dictionary<string,object?>{{"country_id",value}},new Metarill.Core.Security.RuntimeActor(12,"测试",false,"1","3"),false,default));
    }
    /// <summary>沿原文件目录，仅改变来源存储及明确发布后台，原页面和字段保持。</summary>
    internal static MetadataCatalog Catalog(string type,string parent,bool shorter=false,bool derived=false)
    {
        var c=FileSharedCrossParentScopeTests.Catalog(type,parent,shorter,derived);c.ConfigTables.Single(t=>t.Id=="1").IsRongyu=1;c.YzAdminTypes.Add(new(){Id="9",YzProjectId=c.YzProjectId});foreach(var page in c.ConfigPages)page.YzAdminTypeId="9";var owner=c.ConfigColumns.Single(column=>column.Id=="18");owner.ControlKind="List";owner.ControlDetail="{\"tableId\":\"2\",\"nameField\":\"name\"}";owner.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");return c;
    }
    /// <summary>全局目标的无项目列不影响来源项目列，固定条件继续保留。</summary>
    private static void ApplyGlobal(MetadataCatalog c,string id,bool noProject)
    {
        c.ConfigTables.Single(t=>t.Id==id).Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");c.ConfigPages.Single(p=>p.ConfigTableId==id).WhereSql="enabled=1";if(noProject){var removed=c.ConfigColumns.Where(column=>column.ConfigTableId==id&&column.ColumnName=="yz_project_id").Select(column=>column.Id).ToHashSet();c.ConfigColumns.RemoveAll(column=>removed.Contains(column.Id));c.ConfigPageColumns.RemoveAll(field=>removed.Contains(field.ConfigColumnId));}
    }
}
