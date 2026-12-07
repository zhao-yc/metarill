using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Data;
using Metarill.Runtime.Files;
using Metarill.Runtime.Persistence;
using Xunit;
namespace Metarill.Files.Tests;

/// <summary>文件父范围不能将隐式祖先当物理外键，编译和坏存储拒绝均不连接数据库。</summary>
public sealed class FileCrossParentScopeTests
{
    /// <summary>页级层标识只用于控件，附件解析仍按固定的独立或共享父键还原路径。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, true)]
    public void File_parent_scope_accepts_page_roles_with_the_same_storage_path(bool shared, bool displayOverride = false,
        bool extraDictionary = false, bool primaryLabel = false)
    {
        var catalog = shared ? FileSharedCrossParentScopeTests.Catalog("string", "int64") :
            Catalog("file_role", "string", "int64");
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        var page = catalog.ConfigPages.Single(item => item.Id == "101");
        var control = catalog.ConfigColumns.Single(column => column.Id == "15");
        var before = Assert.Single(FileReferenceScope.CompilePage(catalog, source, page).Crosses);
        var relation = JsonNode.Parse(control.ControlDetail)!.AsObject();
        relation["levels"]![0]!["key"] = "page-root";
        var displayField = primaryLabel ? "id" : "page_label";
        if (displayOverride)
        {
            var leaf = relation["levels"]!.AsArray()[^1]!;
            var target = catalog.ConfigTables.Single(table => table.TableName == leaf["table"]!.GetValue<string>());
            var dictionary = catalog.ConfigPages.Single(item => item.ConfigTableId == target.Id);
            if (!primaryLabel)
            {
                catalog.ConfigColumns.Add(new()
                { Id = "991", ConfigTableId = target.Id, ColumnName = displayField, LogicalType = "string" });
                catalog.ConfigPageColumns.Add(new()
                { Id = "992", ConfigPageId = dictionary.Id, ConfigColumnId = "991", IsShow = 1 });
            }
            var display = catalog.ConfigColumns.Single(field => field.ConfigTableId == target.Id && field.ColumnName == displayField);
            leaf["nameField"] = displayField;
            if (extraDictionary)
            {
                // 另一页可开放相同简称和父键，但只允许停用节点。
                catalog.ConfigPages.Add(new() { Id = "993", ConfigTableId = target.Id, YzProjectId = catalog.YzProjectId,
                    WhereSql = "yz_project_id=@current_yz_project_id AND enabled=0" });
                var parent = catalog.ConfigColumns.Single(field => field.ConfigTableId == target.Id &&
                    field.ColumnName == leaf["parentField"]!.GetValue<string>());
                catalog.ConfigPageColumns.Add(new() { Id = "994", ConfigPageId = "993", ConfigColumnId = display.Id, IsShow = 1 });
                catalog.ConfigPageColumns.Add(new() { Id = "995", ConfigPageId = "993", ConfigColumnId = parent.Id, IsShow = 1 });
                if (primaryLabel)
                    catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == dictionary.Id && field.ConfigColumnId == display.Id);
            }
        }
        var pageColumn = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == page.Id && field.ConfigColumnId == control.Id);
        pageColumn.Extra["controlDetail"] = JsonSerializer.SerializeToElement(relation.ToJsonString());
        var after = Assert.Single(FileReferenceScope.CompilePage(catalog, source, page).Crosses);
        Assert.Equal((before.SourceId, before.Level, shared), (after.SourceId, after.Level, after.IsShared));
        Assert.Equal(before.StorageNames.ToArray(), after.StorageNames.ToArray());
        if (displayOverride)
        {
            var original = before.ReadBindings.Single(binding => binding.SourceColumnId == control.Id).Levels[^1];
            var actual = after.ReadBindings.Single(binding => binding.SourceColumnId == control.Id).Levels[^1];
            Assert.Equal(original.PageId, actual.PageId);
            Assert.Equal(displayField, actual.NameField);
            using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
                ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" });
            using var originalCommand = new MySqlConnector.MySqlCommand();
            using var actualCommand = new MySqlConnector.MySqlCommand();
            Assert.Equal(original.Condition!.BindConstants(originalCommand, session, "file_cross"),
                actual.Condition!.BindConstants(actualCommand, session, "file_cross"));
            Assert.NotEmpty(actualCommand.Parameters);
            Assert.Equal(originalCommand.Parameters.Cast<System.Data.Common.DbParameter>().Select(parameter => parameter.Value),
                actualCommand.Parameters.Cast<System.Data.Common.DbParameter>().Select(parameter => parameter.Value));
        }
        if (extraDictionary && !primaryLabel)
        {
            var originalDisplay = catalog.ConfigPageColumns.Single(field => field.Id == "992");
            catalog.ConfigPageColumns.Remove(originalDisplay);
            Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, page));
            catalog.ConfigPageColumns.Add(originalDisplay);
        }

        relation["levels"]![0]!["columnPrefix"] = "other_country";
        pageColumn.Extra["controlDetail"] = JsonSerializer.SerializeToElement(relation.ToJsonString());
        Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, page));
    }

    /// <summary>表级主键显示沿用原页面的实体投影，父列和候选范围仍须明确发布。</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, true)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, true)]
    public void Table_level_primary_label_reuses_the_implicit_dictionary_projection(bool shared, int dictionaryStorage,
        bool globalDictionary = false)
    {
        var catalog = shared ? FileSharedCrossParentScopeTests.Catalog("string", "int64") :
            Catalog("file_primary_label", "string", "int64");
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        var page = catalog.ConfigPages.Single(item => item.Id == "101");
        var control = catalog.ConfigColumns.Single(column => column.Id == "15");
        var definition = JsonNode.Parse(control.ControlDetail)!;
        var leaf = definition["levels"]!.AsArray()[^1]!;
        leaf["nameField"] = "ID";
        control.ControlDetail = definition.ToJsonString();

        var dictionary = catalog.ConfigTables.Single(table => table.TableName == leaf["table"]!.GetValue<string>());
        dictionary.IsRongyu = dictionaryStorage;
        if (globalDictionary)
        {
            catalog.YzAdminTypes.Add(new() { Id = "9", YzProjectId = catalog.YzProjectId });
            foreach (var candidate in catalog.ConfigPages) candidate.YzAdminTypeId = "9";
            dictionary.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        }
        var published = catalog.ConfigPages.Single(item => item.ConfigTableId == dictionary.Id);
        var primary = catalog.ConfigColumns.Single(column => column.ConfigTableId == dictionary.Id && column.ColumnName == "id");
        var parent = catalog.ConfigColumns.Single(column => column.ConfigTableId == dictionary.Id &&
            column.ColumnName == leaf["parentField"]!.GetValue<string>());
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == published.Id && field.ConfigColumnId == primary.Id);

        var context = new FileMetadataContext([catalog]);
        var current = Assert.Single(context.Catalogs);
        var currentPage = current.ConfigPages.Single(item => item.Id == page.Id);
        var scope = Assert.Single(context.PageScope(current, currentPage).Crosses);
        Assert.Equal(shared, scope.IsShared);
        var bound = scope.ReadBindings.Single(binding => binding.SourceColumnId == control.Id).Levels[^1];
        Assert.Equal(published.Id, bound.PageId);
        Assert.Equal("id", bound.NameField);
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" });
        using var command = new MySqlConnector.MySqlCommand();
        Assert.Contains("enabled", bound.Condition!.BindConstants(command, session, "file_cross"));
        Assert.Single(command.Parameters);

        catalog.ConfigPages.Add(new() { Id = "993", ConfigTableId = dictionary.Id, YzProjectId = catalog.YzProjectId,
            WhereSql = "yz_project_id=@current_yz_project_id AND enabled=0" });
        var duplicateParent = new PageColumnMetadata
        { Id = "994", ConfigPageId = "993", ConfigColumnId = parent.Id, IsShow = 1 };
        catalog.ConfigPageColumns.Add(duplicateParent);
        Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, page));
        catalog.ConfigPageColumns.Remove(duplicateParent);

        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == published.Id && field.ConfigColumnId == parent.Id);
        Assert.Throws<NotSupportedException>(() => FileReferenceScope.CompilePage(catalog, source, page));
    }

    /// <summary>四种来源／父键类型冻结为逻辑范围，原目录变化不污染已发布路径。</summary>
    [Theory][InlineData("string","string")][InlineData("string","int64")][InlineData("int64","string")][InlineData("int64","int64")]
    public void Published_file_scope_has_frozen_logical_path_instead_of_fake_physical_parent(string type,string parentType)
    {
        var catalog=Catalog("file_cross",type,parentType);var context=new FileMetadataContext([catalog]);var frozen=context.Catalogs.Single();var scope=context.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="101"));Assert.Empty(scope.Parents);var cross=Assert.Single(scope.Crosses);Assert.True(context.HasLogicalFileParents);Assert.Equal(0,cross.Level);Assert.Equal(new[]{"country_id","area_id","place_id"},cross.StorageNames);
        catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="invalid";Assert.Same(scope,context.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="101")));Assert.Throws<InvalidOperationException>(()=>context.PageScope(catalog,catalog.ConfigPages[0]));
    }

    /// <summary>附件沿实际发布的全局根或中间层读取当前项目，继续保留原逻辑父。</summary>
    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public void File_cross_parent_accepts_the_published_global_project_level(string level)
    {
        var catalog=Catalog("file_global_project","string","int64");
        catalog.YzAdminTypes.Add(new(){Id="9",YzProjectId=catalog.YzProjectId});
        foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="9";
        catalog.ConfigTables.Single(table=>table.Id==level).Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var registry=new FileMetadataContext([catalog]);
        var frozen=registry.Catalogs.Single();
        var scope=registry.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id=="101"));
        Assert.Empty(scope.Parents);
        Assert.Single(scope.Crosses);
    }
    /// <summary>业务附件同时保留原逻辑父范围和已认证账号等值，缺少归属时不可生成无条件命令。</summary>
    [Fact]
    public void File_source_binds_the_same_account_values_as_the_parent_page()
    {
        var catalog=Catalog("file_account","string","int64");
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="store_id",LogicalType="int64"});
        catalog.ConfigPages[0].WhereSql+=" AND store_id=@current_store_id";
        var scope=FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],catalog.ConfigPages[0]);
        Assert.Single(scope.Crosses);
        var actor=new Metarill.Core.Security.RuntimeActor(12,"账号",true,"1","3");
        Assert.Throws<UnauthorizedAccessException>(()=>scope.Condition!.BindAccount(actor));
        using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});
        using var command=new MySqlConnector.MySqlCommand();
        var sql=scope.Condition!.BindAccount(actor with{StoreId=9007199254740993}).BindConstants(command,session,"file_page");
        Assert.Contains("store_id",sql);
        Assert.Equal(9007199254740993L,Assert.Single(command.Parameters.Cast<System.Data.Common.DbParameter>()).Value);
    }
    /// <summary>固定页面条件按逻辑层位和账号范围编译，附件快照只需要真实来源主键。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fixed_file_scope_proves_a_logical_condition_on_independent_and_shared_chains(bool shared)
    {
        var catalog=shared?FileSharedCrossParentScopeTests.Catalog("string","int64"):Catalog("file_condition","string","int64");
        var source=catalog.ConfigPages.Single(page=>page.Id=="101");
        source.WhereSql="yz_project_id=@current_yz_project_id AND country_id='9007199254740993' AND "+(shared?"warehouse_name":"place_name")+" LIKE '甲%乙'";
        var target=catalog.ConfigPages.Single(page=>page.Id=="201");
        target.WhereSql+=" AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new(){Id="208",ConfigTableId=target.ConfigTableId,ColumnName="store_id",LogicalType="int64"});
        var registry=new FileMetadataContext([catalog]);
        var frozen=registry.Catalogs.Single();
        var scope=registry.PageScope(frozen,frozen.ConfigPages.Single(page=>page.Id==source.Id));
        Assert.True(registry.NeedsFileReadSnapshot);
        Assert.Empty(scope.Crosses);
        Assert.NotNull(scope.Condition);
        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(scope.LogicalConditionPlan);
        Assert.Equal(new[]{"id"},plan.OutputTypes.Keys);
        var actor=new Metarill.Core.Security.RuntimeActor(12,"账号",false,"1","3");
        Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
        Assert.NotSame(plan,plan.BindAccount(actor with{StoreId=29}));
    }

    /// <summary>页覆盖、未知或派生身份条件、歧义与目标隐藏字段继续拒绝。</summary>
    [Theory][InlineData("override")][InlineData("target")][InlineData("ambiguous")][InlineData("hidden")][InlineData("logicalAccount")][InlineData("targetType")]
    public void Unproved_file_cross_scope_is_rejected_at_publication(string defect)
    {
        var catalog=Catalog("file_bad","string","string");var page=catalog.ConfigPages.Single(page=>page.Id=="101");
        switch(defect)
        {
            case "override":catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="15").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{}");break;
            case "target":catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="name=@unknown";break;
            case "ambiguous":var copy=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page=>page.Id=="201")))!;copy.Id="202";catalog.ConfigPages.Add(copy);foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray()){var clone=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;clone.Id="extra"+field.Id;clone.ConfigPageId="202";catalog.ConfigPageColumns.Add(clone);}break;
            case "hidden":catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="22").IsShow=0;break;
            case "logicalAccount":page.WhereSql+=" AND country_id=@current_yz_manager_id";break;
            case "targetType":catalog.ConfigColumns.Single(column=>column.Id=="32").LogicalType="binary";break;
        }
        Assert.Throws<NotSupportedException>(()=>FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],page));
    }
    /// <summary>已接通的整数名称和物理精确匹配保留同一逻辑父范围。</summary>
    [Fact]
    public void Integer_labels_and_physical_exact_scope_remain_supported()
    {
        var catalog=Catalog("file_existing_scope","string","int64");
        var source=catalog.ConfigPages.Single(page=>page.Id=="101");
        source.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("name");
        catalog.ConfigColumns.Single(column=>column.Id=="32").LogicalType="int64";
        var registry=new FileMetadataContext([catalog]);
        var published=registry.Catalogs.Single();
        var page=published.ConfigPages.Single(candidate=>candidate.Id==source.Id);
        Assert.Single(registry.PageScope(published,page).Crosses);
        var exact=registry.ExactField(published,page);
        Assert.Equal("name",exact.Column.ColumnName);
        Assert.False(exact.Derived);
    }

    /// <summary>歧义、非规范ID、缺槽和空选择只能拒绝，离线端口证明未查询目标或猜最深值。</summary>
    [Theory][InlineData("ambiguous")][InlineData("missing")][InlineData("noncanonical")][InlineData("empty")]
    public async Task Bad_sparse_storage_fails_without_a_database_query(string kind)
    {
        var catalog=Catalog("file_sparse","string","string");var scope=FileReferenceScope.CompilePage(catalog,catalog.ConfigTables[0],catalog.ConfigPages[0]);using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});var row=new Dictionary<string,object?>{{"country_id",null},{"area_id",null},{"place_id",null}};
        if(kind=="ambiguous"){row["country_id"]="1";row["place_id"]="3";}if(kind=="missing")row.Remove("area_id");if(kind=="noncanonical")row["place_id"]="03";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>FileCrossParentScope.ValuesAsync(scope.Crosses,new SqlRowStore(session,catalog),row,new Metarill.Core.Security.RuntimeActor(12,"测试",false,"1","3"),false,default));
    }
    /// <summary>普通R0来源及三个独立R1目标，名称只作为固定目标页定义，不增加文件数据投影。</summary>
    internal static MetadataCatalog Catalog(string prefix,string type,string parentType)
    {
        var result=new MetadataCatalog{YzProjectId="1"};var names=new[]{"source","country","area","place"};
        for(var index=0;index<4;index++)
        {
            var id=(index+1).ToString();result.ConfigTables.Add(new(){Id=id,TableName=prefix+"_"+names[index],IsRongyu=index==0?0:1,YzProjectId="1"});
            Column("1","id","int64",true);Column("2","name","string");Column("3","yz_project_id",index==2?"string":"int64");Column("4","delete_no","datetime");
            if(index==0){Column("7","attachments","string");result.ConfigColumns[^1].ControlKind="FileLibrary";result.ConfigColumns.Add(new(){Id="15",ConfigTableId="1",ColumnName="place_id",LogicalType=type,ColumnLength="64",ControlKind="CascadeTree",LinkConfigTableId="4",ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{new{table=prefix+"_country",columnPrefix="country",nameField="name"},new{table=prefix+"_area",columnPrefix="area",parentField="country_id",nameField="name"},new{table=prefix+"_place",columnPrefix="place",parentField="area_id",nameField="name"}}})});}
            else{Column("5","enabled","bool");if(index>1){Column("6",index==2?"country_id":"area_id",parentType);result.ConfigColumns[^1].LinkConfigTableId=index.ToString();}}
            var page=new PageMetadata{Id=id+"01",ConfigTableId=id,YzProjectId="1",WhereSql="yz_project_id=@current_yz_project_id"+(index==0?" AND country_id=@parent_id":" AND enabled=1")};result.ConfigPages.Add(page);foreach(var field in result.ConfigColumns.Where(field=>field.ConfigTableId==id))result.ConfigPageColumns.Add(new(){Id=page.Id+field.Id,ConfigPageId=page.Id,ConfigColumnId=field.Id,IsShow=1,IsEdit=field.ControlKind=="FileLibrary"?1:0});
            void Column(string suffix,string name,string logical,bool required=false)=>result.ConfigColumns.Add(new(){Id=id+suffix,ConfigTableId=id,YzProjectId="1",ColumnName=name,LogicalType=logical,IsDbNotNull=required?1:0,ColumnLength="100"});
        }
        return result;
    }
}
