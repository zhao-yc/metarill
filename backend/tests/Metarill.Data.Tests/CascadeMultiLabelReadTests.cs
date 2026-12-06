using System.Text.Json;
using System.Reflection;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Xunit;

namespace Metarill.Data.Tests;

public sealed class CascadeMultiLabelReadTests
{
    /// <summary>业务读取与缓存沿实际树路径，带行项目的来源和项目型字典均验证同一项目。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, false, true, true)]
    [InlineData(true, false, true, true, true)]
    [InlineData(true, true, true, true, true)]
    public void Ordinary_join_reads_and_refreshes_a_published_global_tree(bool projectScoped, bool alternate, bool account,
        bool globalSource = false, bool localTree = false)
    {
        var keyType = alternate ? "string" : "int64";
        var catalog = DerivedMultipleCacheTests.Catalog(keyType, keyType);
        var source = catalog.ConfigTables.Single(table => table.Id == "source");
        source.IsRongyu = 0;
        var tree = catalog.ConfigTables.Single(table => table.Id == "tree");
        tree.IsRongyu = 1;
        if (!localTree) tree.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        tree.YzProjectId = catalog.YzProjectId;
        catalog.ConfigColumns.Single(column => column.Id == "tree_name").Extra.Clear();
        catalog.ConfigColumns.RemoveAll(column => column.Id is "choices" or "choice_names" || !projectScoped && column.Id == "tree_project");
        catalog.ConfigColumns.AddRange([
            new() { Id = "tree_status", ConfigTableId = tree.Id, ColumnName = "status", LogicalType = "int32" },
            new() { Id = "leaf_status", ConfigTableId = source.Id, ColumnName = "leaf_status", LogicalType = "int32",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("tree.status") } }
        ]);
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "201");
        dictionary.Extra["type"] = JsonSerializer.SerializeToElement(0);
        dictionary.YzProjectId = catalog.YzProjectId;
        dictionary.YzAdminTypeId = "admin";
        catalog.YzAdminTypes.Add(new() { Id = "admin", YzProjectId = catalog.YzProjectId });
        dictionary.WhereSql = projectScoped ? "yz_project_id=@current_yz_project_id AND status=1" : "status=1";
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == dictionary.Id).IsShow = 1;
        catalog.ConfigPageColumns.Add(new() { Id = "201parent", ConfigPageId = dictionary.Id, ConfigColumnId = "parent", IsShow = 1 });
        if (alternate)
        {
            var control = catalog.ConfigColumns.Single(column => column.Id == "foreign");
            var detail = System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
            detail["selfTree"]!["idField"] = "business_key";
            control.ControlDetail = detail.ToJsonString();
            catalog.ConfigColumns.Add(new() { Id = "tree_key", ConfigTableId = tree.Id, ColumnName = "business_key",
                LogicalType = "string", ColumnLength = "64", IsDbNotNull = 1 });
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new { id = "tree_index", configTableId = tree.Id, isUnique = 1 }));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new { configIndexId = "tree_index", configColumnId = "tree_key" }));
        }
        if (account) AddAccountScope(catalog, source.Id, dictionary.Id);
        if (globalSource)
        {
            source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            source.YzProjectId = catalog.YzProjectId;
            if (!projectScoped) catalog.ConfigColumns.RemoveAll(column => column.Id == "source_project");
            if (!account) catalog.ConfigPages.Add(new() { Id = "901", ConfigTableId = source.Id });
            var sourcePage = catalog.ConfigPages.Single(page => page.ConfigTableId == source.Id);
            sourcePage.YzProjectId = catalog.YzProjectId;
            sourcePage.YzAdminTypeId = "admin";
        }

        var current = NonRedundantReads.Compile(catalog, source.Id, ["leaf_status"], []).MySql;
        Assert.True(current.RequiresPublishedProjectIdentity);
        Assert.Equal(account, current.RequiresAccount);
        Assert.Contains(alternate ? "r0.`business_key`=BINARY CASE WHEN" : "r0.`id`=CASE WHEN", current.From);
        Assert.Contains("WITH RECURSIVE", current.From);
        Assert.Contains(dictionary.Id, current.CascadeLabelPages);
        Assert.Equal(projectScoped, current.From.Contains("r0.`yz_project_id`", StringComparison.Ordinal));
        Assert.Equal(projectScoped, current.From.Contains("rtree0_ancestor.`yz_project_id`", StringComparison.Ordinal));
        Assert.Equal(new MySqlValueOrigin("ds_tree", "status"), current.Origins["leaf_status"]);

        source.IsRongyu = 1;
        var maintenance = RelationMaintenanceCatalog.Compile(catalog);
        var plan = maintenance.Plans[source.Id];
        Assert.Null(plan.Error);
        var refresh = plan.Read!;
        Assert.False(refresh.RequiresAccount);
        Assert.Equal(account, refresh.From.Contains("b.`record_owner_id`", StringComparison.Ordinal));
        Assert.Equal(!globalSource || projectScoped, refresh.Scope.Contains("b.`yz_project_id`", StringComparison.Ordinal));
        Assert.Equal(projectScoped, refresh.From.Contains("r0.`yz_project_id`", StringComparison.Ordinal));
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "ds_tree" &&
            reverse.Affects("leaf_status", new HashSet<string> { "parent_node_id", "status" }, false, false));
        Assert.Contains("leaf_status", maintenance.MixedSourceColumns[source.TableName]);
        if (globalSource && projectScoped)
        {
            var rowProject = catalog.ConfigColumns.Single(column => column.Id == "source_project");
            catalog.ConfigColumns.Remove(rowProject);
            Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[source.Id].Error);
            source.IsRongyu = 0;
            Assert.Throws<NotSupportedException>(() => NonRedundantReads.Compile(catalog, source.Id, ["leaf_status"], []));
            source.IsRongyu = 1;
            catalog.ConfigColumns.Add(rowProject);
            if (localTree)
            {
                // 联接字段也要求来源物理项目列参与反查，项目变更时旧副本会随之重算。
                Assert.Contains("b.`yz_project_id`", current.From);
                Assert.Contains("yz_project_id", refresh.SourceDependencies);
                var treeProject = catalog.ConfigColumns.Single(column => column.Id == "tree_project");
                treeProject.IsVirtualColumn = 1;
                Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[source.Id].Error);
                source.IsRongyu = 0;
                Assert.Throws<NotSupportedException>(() => NonRedundantReads.Compile(catalog, source.Id, ["leaf_status"], []));
                source.IsRongyu = 1;
                treeProject.IsVirtualColumn = 0;
            }
        }
        if (account)
        {
            if (globalSource)
                catalog.ConfigPages.Single(page => page.ConfigTableId == source.Id).WhereSql = "";
            else
                catalog.ConfigPages.RemoveAll(page => page.ConfigTableId == source.Id);
            Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[source.Id].Error);
        }
    }

    /// <summary>原自树叶键可联接普通字段，实时和回填均判断完整祖先链。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Ordinary_join_follows_the_visible_self_tree_leaf_for_read_and_refresh(bool alternate, bool account)
    {
        var catalog = DerivedMultipleCacheTests.Catalog("string", "string");
        var source = catalog.ConfigTables.Single(table => table.Id == "source");
        source.IsRongyu = 0;
        catalog.ConfigTables.Single(table => table.Id == "tree").IsRongyu = 1;
        catalog.ConfigColumns.Single(column => column.Id == "tree_name").Extra.Clear();
        catalog.ConfigColumns.RemoveAll(column => column.Id is "choices" or "choice_names");
        catalog.ConfigPageColumns.Add(new() { Id = "201parent", ConfigPageId = "201", ConfigColumnId = "parent", IsShow = 1 });
        catalog.ConfigColumns.AddRange([
            new() { Id = "node_status", ConfigTableId = "tree", ColumnName = "status", LogicalType = "int32" },
            new() { Id = "leaf_status", ConfigTableId = source.Id, ColumnName = "leaf_status", LogicalType = "int32",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("tree.status") } }
        ]);
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        page.WhereSql += " AND status=1";
        if (alternate)
        {
            var control = catalog.ConfigColumns.Single(column => column.Id == "foreign");
            var detail = System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
            detail["selfTree"]!["idField"] = "business_key";
            control.ControlDetail = detail.ToJsonString();
            catalog.ConfigColumns.Add(new() { Id = "tree_key", ConfigTableId = "tree", ColumnName = "business_key",
                LogicalType = "string", ColumnLength = "64", IsDbNotNull = 1 });
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new { id = "tree_index", configTableId = "tree", isUnique = 1 }));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new { configIndexId = "tree_index", configColumnId = "tree_key" }));
        }
        if (account) AddAccountScope(catalog, source.Id, page.Id);

        var read = NonRedundantReads.Compile(catalog, source.Id, ["leaf_status"], []).MySql;
        Assert.Equal(account, read.RequiresAccount);
        Assert.Contains("WITH RECURSIVE", read.From);
        Assert.Contains("WHERE (CAST(rtree0_walk.parent_key AS CHAR) IS NULL OR NOT (CAST(rtree0_walk.parent_key AS CHAR) REGEXP", read.From);
        Assert.Contains("LIMIT 1) IS NOT NULL THEN", read.From);
        Assert.Contains(alternate ? ".`business_key`=BINARY CASE WHEN" : ".`id` AS CHAR)=BINARY CASE WHEN", read.From);
        Assert.Equal(new MySqlValueOrigin("ds_tree", "status"), read.Origins["leaf_status"]);

        source.IsRongyu = 1;
        var maintenance = RelationMaintenanceCatalog.Compile(catalog);
        var plan = maintenance.Plans[source.Id];
        Assert.Null(plan.Error);
        var refresh = plan.Read!;
        Assert.False(refresh.RequiresAccount);
        Assert.Equal(account, refresh.From.Contains("b.`record_owner_id`", StringComparison.Ordinal));
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "ds_tree" &&
            reverse.ForeignType == "predicate" && reverse.Outputs["leaf_status"].Contains("parent_node_id"));
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "ds_tree" &&
            reverse.ForeignType == "string" && reverse.Outputs["leaf_status"].Contains("status"));
        Assert.Contains("leaf_status", maintenance.MixedSourceColumns["ds_source"]);
        var published = MySqlNonRedundantReadCompiler.PublishedCascadeLabelPages(catalog, out var owners);
        Assert.Contains(page.Id, published);
        Assert.Equal(account, owners.Contains("901"));
        if (account)
        {
            catalog.ConfigPages.RemoveAll(item => item.ConfigTableId == source.Id);
            Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[source.Id].Error);
        }
    }

    /// <summary>投影和继续联接共用实际级联父键。文本键或字符串形式的主键均按字节保持原值。</summary>
    [Theory]
    [InlineData("int64", false, false)]
    [InlineData("string", false, true)]
    [InlineData("string", true, false)]
    [InlineData("string", true, true)]
    public void Ordinary_join_can_project_and_follow_the_published_sparse_parent_key(string type, bool alternate, bool shared)
    {
        var catalog = shared ? SharedCrossTableReadTests.Catalog("join_key", type, "string") :
            NonRedundantCrossTableReadTests.Catalog("join_key", type, "string");
        var slot = catalog.ConfigColumns.SingleOrDefault(column => column.ConfigTableId == "1" && column.ColumnName == "country_id");
        if (slot is null)
        {
            slot = new() { Id = "key_slot", ConfigTableId = "1", ColumnName = "country_id", LogicalType = type, ColumnLength = "50" };
            catalog.ConfigColumns.Add(slot);
        }
        slot.LinkConfigTableId = "2";
        var key = alternate ? "business_key" : "id";
        if (alternate)
        {
            foreach (var control in catalog.ConfigColumns.Where(column => column.ConfigTableId == "1" && column.ControlKind == "CascadeTree"))
            {
                var definition = System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
                definition["levels"]![0]!["idField"] = key;
                control.ControlDetail = definition.ToJsonString();
            }
            catalog.ConfigColumns.Add(new() { Id = "business_key", ConfigTableId = "2", ColumnName = key,
                LogicalType = "string", ColumnLength = "50", IsDbNotNull = 1 });
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new { id = "210", configTableId = "2", isUnique = 1 }));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new { configIndexId = "210", configColumnId = "business_key" }));
        }
        foreach (var page in catalog.ConfigPages)
            foreach (var column in catalog.ConfigColumns.Where(column => column.ConfigTableId == page.ConfigTableId &&
                column.ColumnName is "name" or "title" or "country_id" or "area_id"))
                catalog.ConfigPageColumns.Add(new() { Id = page.Id + column.Id, ConfigPageId = page.Id, ConfigColumnId = column.Id, IsShow = 1 });

        var consumer = new TableMetadata { Id = "9", TableName = "join_key_consumer", IsRongyu = 0 };
        catalog.ConfigTables.Add(consumer);
        catalog.ConfigColumns.AddRange([
            new() { Id = "91", ConfigTableId = consumer.Id, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "92", ConfigTableId = consumer.Id, ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "93", ConfigTableId = consumer.Id, ColumnName = "source_id", LogicalType = "int64", LinkConfigTableId = "1" },
            new() { Id = "94", ConfigTableId = consumer.Id, ColumnName = "source_country_id", LogicalType = type,
                LinkConfigTableId = "2", Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("source.country_id") } },
            new() { Id = "95", ConfigTableId = consumer.Id, ColumnName = "country_title", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(shared ? "source_country.name" : "source_country.title") } }
        ]);
        AddAccountScope(catalog, consumer.Id, shared ? "201" : "21");

        var current = NonRedundantReads.Compile(catalog, consumer.Id, ["id", "country_title"], ["source_country_id"]).MySql;
        Assert.Equal(type, current.Types["source_country_id"]);
        Assert.Equal(new MySqlValueOrigin("join_key_country", key), current.Origins["source_country_id"]);
        Assert.Contains("CASE WHEN", current.Expression("source_country_id"));
        Assert.Contains("LEFT JOIN `join_key_place`", current.From);
        Assert.Contains("LEFT JOIN `join_key_country` r", current.From);
        Assert.True(current.RequiresAccount);
        var bound = current.BindAccount(new RuntimeActor(9007199254740993L, "操作人", true, catalog.YzProjectId, "1"));
        Assert.Equal(type == "string", bound.JoinedCrossTextKeys.Contains("source_country_id"));
        if (type == "string")
        {
            Assert.Contains("=BINARY CASE WHEN", current.From);
            Assert.Contains(alternate ? ".`business_key`=BINARY" : ".`id` AS CHAR)=BINARY", current.From);
            var filter = typeof(MySqlNonRedundantReader).GetMethod("Filter", BindingFlags.NonPublic | BindingFlags.Static)!;
            var equal = new FixedReadFilter("source_country_id", FixedReadComparison.Equal, "001");
            var list = new FixedReadFilter("source_country_id", FixedReadComparison.In, new object?[] { "001", "1", null });
            var equalSql = (string)filter.Invoke(null, [bound, equal, 0])!;
            var listSql = (string)filter.Invoke(null, [bound, list, 0])!;
            Assert.EndsWith(")=BINARY @filter_0", equalSql);
            Assert.Contains(" IN (BINARY @filter_0_0,BINARY @filter_0_1)", listSql);
            Assert.DoesNotContain("001", listSql);
        }

        consumer.IsRongyu = 1;
        var maintenance = RelationMaintenanceCatalog.Compile(catalog);
        var entry = maintenance.Plans[consumer.Id];
        Assert.Null(entry.Error);
        var refresh = entry.Read!;
        Assert.False(refresh.RequiresAccount);
        Assert.Contains("b.`record_owner_id`", refresh.Expression("source_country_id"));
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "join_key_place" &&
            reverse.Outputs.TryGetValue("source_country_id", out var fields) && fields.Contains("area_id"));
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "join_key_country" &&
            reverse.Outputs.TryGetValue("country_title", out var fields) && fields.Contains(shared ? "name" : "title"));
        Assert.Contains("source_country_id", maintenance.MixedSourceColumns[consumer.TableName]);
        Assert.Contains("country_title", maintenance.MixedSourceColumns[consumer.TableName]);
        var published = MySqlNonRedundantReadCompiler.PublishedCascadeLabelPages(catalog, out var owners);
        Assert.Contains(shared ? "201" : "21", published);
        Assert.Contains("901", owners);

        consumer.IsRongyu = 0;
        var projection = catalog.ConfigColumns.Single(column => column.Id == "94");
        projection.LinkConfigTableId = "3";
        var conflict = Assert.Throws<InvalidOperationException>(() => NonRedundantReads.Compile(catalog, consumer.Id, ["country_title"], []));
        Assert.Contains("级联已发布的物理键不一致", conflict.Message);
    }

    /// <summary>普通联接在独立及共享级联中实时还原祖先名称，并按来源行权限维护每个副本。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Ordinary_join_uses_the_published_sparse_cross_table_name_for_read_and_refresh(bool shared, bool account)
    {
        var catalog = shared ? SharedCrossTableReadTests.Catalog("join_cross", "string", "int64") :
            NonRedundantCrossTableReadTests.Catalog("join_cross", "string", "int64");
        foreach (var page in catalog.ConfigPages)
            foreach (var column in catalog.ConfigColumns.Where(column => column.ConfigTableId == page.ConfigTableId &&
                column.ColumnName is "name" or "title" or "country_id" or "area_id"))
                catalog.ConfigPageColumns.Add(new() { Id = page.Id + column.Id, ConfigPageId = page.Id, ConfigColumnId = column.Id, IsShow = 1 });

        var consumer = new TableMetadata { Id = "9", TableName = "join_cross_consumer", IsRongyu = 0 };
        catalog.ConfigTables.Add(consumer);
        catalog.ConfigColumns.AddRange([
            new() { Id = "91", ConfigTableId = consumer.Id, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "92", ConfigTableId = consumer.Id, ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "93", ConfigTableId = consumer.Id, ColumnName = "source_id", LogicalType = "int64", LinkConfigTableId = "1" }
        ]);
        foreach (var field in new[] { "country_text", "country_copy" })
            catalog.ConfigColumns.Add(new() { Id = field, ConfigTableId = consumer.Id, ColumnName = field, LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("source.country_name") } });
        var countryPage = shared ? "201" : "21";
        if (account) AddAccountScope(catalog, consumer.Id, countryPage);

        var current = NonRedundantReads.Compile(catalog, consumer.Id, ["id", "country_text"], ["country_copy"]).MySql;
        Assert.Equal(account, current.RequiresAccount);
        Assert.Contains("LEFT JOIN `join_cross_country`", current.From);
        Assert.Contains("LEFT JOIN `join_cross_place`", current.From);
        Assert.Equal(shared, current.From.Contains("LEFT JOIN `join_cross_warehouse`", StringComparison.Ordinal));
        Assert.Contains("CASE WHEN", current.Expression("country_text"));
        Assert.DoesNotContain("r0.`country_name`", current.Expression("country_text"));
        Assert.Empty(current.Crosses); // 中间行的坏存储隐藏名称，业务根行保持可读。
        Assert.Contains(countryPage, current.CascadeLabelPages);

        consumer.IsRongyu = 1;
        var maintenance = RelationMaintenanceCatalog.Compile(catalog);
        var plan = maintenance.Plans[consumer.Id];
        Assert.Null(plan.Error);
        var refresh = plan.Read!;
        Assert.False(refresh.RequiresAccount);
        Assert.Equal(refresh.Expression("country_text"), refresh.Expression("country_copy"));
        var label = shared ? "name" : "title";
        foreach (var field in new[] { "country_text", "country_copy" })
        {
            Assert.Equal(new MySqlValueOrigin("join_cross_country", label), refresh.Origins[field]);
            Assert.Equal(account, refresh.Expression(field).Contains("b.`record_owner_id`", StringComparison.Ordinal));
            Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "join_cross_country" && reverse.Outputs.TryGetValue(field, out var changed) && changed.Contains(label));
            Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "join_cross_place" &&
                reverse.Outputs.TryGetValue(field, out var affected) && affected.Contains("area_id"));
            Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "join_cross_source" && reverse.Outputs[field].Contains("place_id"));
            Assert.Contains(field, maintenance.MixedSourceColumns[consumer.TableName]);
        }
        var published = MySqlNonRedundantReadCompiler.PublishedCascadeLabelPages(catalog, out var owners);
        Assert.Contains(countryPage, published);
        Assert.Equal(account, owners.Contains("901"));
        if (account)
        {
            catalog.ConfigPages.RemoveAll(page => page.ConfigTableId == consumer.Id);
            Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[consumer.Id].Error);
        }
    }

    /// <summary>普通单值联接读取目标自树的真实叶名，回填则按已存来源行重算。</summary>
    [Theory]
    [InlineData(false, "project")]
    [InlineData(true, "project")]
    [InlineData(true, "global")]
    [InlineData(true, "global-project")]
    [InlineData(true, "global", true)]
    [InlineData(true, "global-project", true)]
    [InlineData(true, "project", true)]
    [InlineData(true, "global", true, true)]
    [InlineData(true, "global", true, false, "SelectPage")]
    [InlineData(true, "global-project", true, true, "SelectPage")]
    [InlineData(true, "global", true, false, "List", true)]
    [InlineData(true, "global", true, true, "List", true)]
    [InlineData(true, "global-project", true, true, "SelectPage", true)]
    [InlineData(true, "project", true, true, "List", true)]
    public void Ordinary_join_uses_the_published_self_tree_leaf_for_read_and_refresh(bool account, string scope,
        bool globalIntermediate = false, bool scopedIntermediate = false, string intermediateControl = "List", bool scalarOnly = false) =>
        VerifyPublishedSelfTreeJoin(account,scope,globalIntermediate,scopedIntermediate,intermediateControl,scalarOnly,globalSource:false);

    /// <summary>全局消费者和全局中间表分别执行真实行项目范围，回填从最终来源行绑定账号。</summary>
    [Theory]
    [InlineData("global",false,false)]
    [InlineData("global",false,true)]
    [InlineData("global",true,true)]
    [InlineData("global-project",true,false)]
    [InlineData("project",true,true)]
    public void Global_business_join_uses_published_intermediate_and_saved_ownership(string scope,bool scopedIntermediate,bool scalarOnly) =>
        VerifyPublishedSelfTreeJoin(account:true,scope,globalIntermediate:true,scopedIntermediate,"List",scalarOnly,globalSource:true);

    /// <summary>冗余中间表的真实叶名副本继续参与下游传播，读取仍核对发布的节点和祖先。</summary>
    [Theory]
    [InlineData("global",false,false)]
    [InlineData("global",true,true)]
    [InlineData("global-project",false,true)]
    [InlineData("project",true,false)]
    public void Stored_tree_intermediate_keeps_both_visibility_and_reverse_dependencies(string scope,bool scalarOnly,bool globalSource) =>
        VerifyPublishedSelfTreeJoin(account:true,scope,globalIntermediate:true,scopedIntermediate:scope!="global",
            "SelectPage",scalarOnly,globalSource,storedIntermediate:true);

    /// <summary>共享中间页仅有固定状态条件时，名称查询和回填也按该条件判断可见性。</summary>
    [Fact]
    public void Stored_tree_intermediate_keeps_fixed_status_in_read_and_refresh() =>
        VerifyPublishedSelfTreeJoin(account:false,"global",globalIntermediate:true,scopedIntermediate:false,
            "List",scalarOnly:false,globalSource:false,storedIntermediate:true);

    /// <summary>项目内冗余中间记录应用实际页面范围，叶名读真实副本并跟踪选中节点。</summary>
    [Theory]
    [InlineData(true,"project",false,"List")]
    [InlineData(true,"project",true,"SelectPage")]
    [InlineData(false,"global",false,"List")]
    [InlineData(true,"global-project",true,"List")]
    public void Project_stored_tree_intermediate_keeps_visibility_and_reverse_dependencies(bool account,string scope,
        bool scalarOnly,string intermediateControl) => VerifyPublishedSelfTreeJoin(account,scope,globalIntermediate:false,
            scopedIntermediate:true,intermediateControl,scalarOnly,globalSource:false,storedIntermediate:true);

    /// <summary>项目内非冗余中间页的原控件条件和树字段授权同时进入查询及回填。</summary>
    [Theory]
    [InlineData(true,"project",false,"List")]
    [InlineData(true,"project",true,"SelectPage")]
    [InlineData(false,"global",false,"List")]
    [InlineData(true,"global-project",true,"List")]
    public void Project_realtime_tree_intermediate_keeps_visibility_and_reverse_dependencies(bool account,string scope,
        bool scalarOnly,string intermediateControl) => VerifyPublishedSelfTreeJoin(account,scope,globalIntermediate:false,
            scopedIntermediate:true,intermediateControl,scalarOnly,globalSource:false,projectRealtimeIntermediate:true);

    /// <summary>显式限定项目的全局来源从真实中间页读取树，维护仍按持有行的归属和账号回填。</summary>
    [Theory]
    [InlineData("project",false,false,"List")]
    [InlineData("project",true,true,"SelectPage")]
    [InlineData("global",false,true,"List")]
    [InlineData("global-project",true,false,"SelectPage")]
    public void Global_business_join_uses_a_project_tree_intermediate(string scope,bool scalarOnly,
        bool storedIntermediate,string intermediateControl) => VerifyPublishedSelfTreeJoin(account:true,scope,globalIntermediate:false,
            scopedIntermediate:true,intermediateControl,scalarOnly,globalSource:true,storedIntermediate,
            projectRealtimeIntermediate:!storedIntermediate);

    /// <summary>全局来源经已发布自树联接读取关系 ID 时，显示副列沿同一条树路径和保存行归属。</summary>
    [Theory]
    [InlineData("global", false, false)]
    [InlineData("global-project", true, false)]
    [InlineData("global", false, true)]
    [InlineData("global-project", true, true)]
    public void Global_joined_id_companion_keeps_published_tree_scope(string scope, bool scopedIntermediate, bool explicitCompanion) =>
        VerifyPublishedSelfTreeJoin(account:true,scope,globalIntermediate:true,scopedIntermediate,"List",
            scalarOnly:true,globalSource:true,joinedId:true,explicitCompanion:explicitCompanion);

    private static void VerifyPublishedSelfTreeJoin(bool account,string scope,bool globalIntermediate,bool scopedIntermediate,
        string intermediateControl,bool scalarOnly,bool globalSource,bool storedIntermediate=false,bool projectRealtimeIntermediate=false,
        bool joinedId=false,bool explicitCompanion=false)
    {
        var catalog = DerivedMultipleCacheTests.Catalog("int64", "int64");
        catalog.ConfigTables.Single(table => table.Id == "source").IsRongyu = 0;
        catalog.ConfigTables.Single(table => table.Id == "tree").IsRongyu = 1;
        catalog.ConfigColumns.Single(column => column.Id == "tree_name").Extra.Clear();
        catalog.ConfigColumns.RemoveAll(column => column.Id is "choices" or "choice_names");
        catalog.ConfigPageColumns.Add(new() { Id = "201parent", ConfigPageId = "201", ConfigColumnId = "parent", IsShow = 1 });
        if (scope != "project")
        {
            var tree = catalog.ConfigTables.Single(table => table.Id == "tree");
            tree.YzProjectId = catalog.YzProjectId;
            tree.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            var dictionary = catalog.ConfigPages.Single(page => page.Id == "201");
            dictionary.Extra["type"] = JsonSerializer.SerializeToElement(0);
            dictionary.YzProjectId = catalog.YzProjectId;
            dictionary.YzAdminTypeId = "admin";
            dictionary.WhereSql = scope == "global" ? "" : "yz_project_id=@current_yz_project_id";
            catalog.YzAdminTypes.Add(new() { Id = "admin", YzProjectId = catalog.YzProjectId });
            catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "tree_name").IsShow = 1;
        }

        var output=joinedId?"source_branch_id":scalarOnly?"source_status":"source_label";
        var terminal=joinedId?"branch_id":scalarOnly?"status":"name";
        var outputType=joinedId?"int64":scalarOnly?"int32":"string";
        if(scalarOnly)catalog.ConfigColumns.Add(new() { Id="tree_status",ConfigTableId="tree",ColumnName=terminal,LogicalType=outputType });
        if(joinedId)catalog.ConfigColumns.Add(new() { Id="tree_branch_name",ConfigTableId="tree",ColumnName="branch_name",
            LogicalType="string",ColumnLength="80" });
        var consumer = new TableMetadata { Id = "consumer", TableName = "ds_join_consumer", IsRongyu = 0 };
        catalog.ConfigTables.Add(consumer);
        catalog.ConfigColumns.AddRange([
            new() { Id = "consumer_id", ConfigTableId = consumer.Id, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "consumer_project", ConfigTableId = consumer.Id, ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "consumer_fk", ConfigTableId = consumer.Id, ColumnName = "source_id", LogicalType = "int64", LinkConfigTableId = "source" },
            new() { Id = "consumer_label", ConfigTableId = consumer.Id, ColumnName = output, LogicalType = outputType,
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(scalarOnly?"source.tree."+terminal:"source.tree_name") } }
        ]);
        if(explicitCompanion)catalog.ConfigColumns.Add(new()
        {
            Id="consumer_branch_name",ConfigTableId=consumer.Id,ColumnName="source_branch_name",
            ControlKind="Text",LogicalType="string",ColumnLength="96"
        });
        if (account) AddAccountScope(catalog, consumer.Id, "201");
        else if(storedIntermediate&&!globalIntermediate||projectRealtimeIntermediate)
            catalog.ConfigPages.Add(new(){Id="901",ConfigTableId=consumer.Id,YzProjectId=catalog.YzProjectId,YzAdminTypeId="admin"});
        if (globalIntermediate||storedIntermediate||projectRealtimeIntermediate)
        {
            scopedIntermediate|=scope!="global";
            if(scope=="project")catalog.YzAdminTypes.Add(new() { Id="admin",YzProjectId=catalog.YzProjectId });
            var intermediate=catalog.ConfigTables.Single(table=>table.Id=="source");
            intermediate.YzProjectId=catalog.YzProjectId;
            if(globalIntermediate)intermediate.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            consumer.YzProjectId=catalog.YzProjectId;
            var relation=catalog.ConfigColumns.Single(column=>column.Id=="consumer_fk");
            relation.ControlKind=intermediateControl;
            relation.ControlDetail="{\"tableId\":\"source\",\"pageId\":\"101\",\"nameField\":\"title\"}";
            catalog.ConfigColumns.AddRange([
                new() { Id="intermediate_title",ConfigTableId=intermediate.Id,ColumnName="title",LogicalType="string" },
                new() { Id="intermediate_owner",ConfigTableId=intermediate.Id,ColumnName="access_owner_id",LogicalType="int64" }
            ]);
            if(!scopedIntermediate)catalog.ConfigColumns.RemoveAll(column=>column.Id=="source_project");
            var intermediateCondition=account?"access_owner_id=@current_yz_manager_id":"access_status=1";
            if(projectRealtimeIntermediate&&!account)catalog.ConfigColumns.Add(new(){Id="intermediate_status",ConfigTableId=intermediate.Id,
                ColumnName="access_status",LogicalType="int32"});
            if(storedIntermediate)
            {
                intermediate.IsRongyu=1;
                if(!account)catalog.ConfigColumns.Add(new(){Id="intermediate_status",ConfigTableId=intermediate.Id,
                    ColumnName="access_status",LogicalType="int32"});
                catalog.ConfigColumns.Single(column=>column.Id=="cache").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                var dictionary=catalog.ConfigPages.Single(page=>page.Id=="201");
                dictionary.YzProjectId=catalog.YzProjectId;
                dictionary.YzAdminTypeId="admin";
                catalog.ConfigTables.Single(table=>table.Id=="tree").YzProjectId=catalog.YzProjectId;
            }
            catalog.ConfigPages.Add(new() { Id="101",ConfigTableId=intermediate.Id,YzProjectId=catalog.YzProjectId,
                YzAdminTypeId="admin",WhereSql=scopedIntermediate?"yz_project_id=@current_yz_project_id AND "+intermediateCondition:
                    storedIntermediate?intermediateCondition:"",
                Extra=new() { ["type"]=JsonSerializer.SerializeToElement(intermediateControl=="SelectPage"?1:0) } });
            // 同表另页可见不能代替本关系实际选中的中间页。
            catalog.ConfigPages.Add(new() { Id="102",ConfigTableId=intermediate.Id,YzProjectId=catalog.YzProjectId,
                YzAdminTypeId="admin",WhereSql=storedIntermediate?intermediateCondition:"" });
            var intermediateField=scalarOnly?"foreign":"cache";
            catalog.ConfigPageColumns.AddRange([
                new() { Id="101title",ConfigPageId="101",ConfigColumnId="intermediate_title",IsShow=1 },
                new() { Id="101tree",ConfigPageId="101",ConfigColumnId=intermediateField,IsShow=1,IsEdit=0 },
                new() { Id="102tree",ConfigPageId="102",ConfigColumnId=intermediateField,IsShow=1,IsEdit=0 }
            ]);
        }
        if(globalSource)
        {
            consumer.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="901");
            sourcePage.YzProjectId=catalog.YzProjectId;
            sourcePage.YzAdminTypeId="admin";
            if(scopedIntermediate)sourcePage.WhereSql+=" AND yz_project_id=@current_yz_project_id";
            else catalog.ConfigColumns.RemoveAll(column=>column.Id=="consumer_project");
        }

        var current = NonRedundantReads.Compile(catalog, consumer.Id, ["id"], [output]).MySql;
        var readSql=current.From+current.Expression(output);
        Assert.Equal(account, current.RequiresAccount);
        Assert.Equal(scope != "project" || globalIntermediate || globalSource, current.RequiresPublishedProjectIdentity);
        Assert.Contains("WITH RECURSIVE", readSql);
        Assert.Contains("r0.`tree_id`", readSql);
        var storedLabel=storedIntermediate&&!scalarOnly;
        Assert.Equal(storedLabel,readSql.Contains("r0.`tree_name`",StringComparison.Ordinal));
        if (globalIntermediate||storedIntermediate||projectRealtimeIntermediate)
        {
            Assert.Contains("101",current.CascadeLabelPages);
            Assert.Contains("201",current.CascadeLabelPages);
            Assert.Equal(scopedIntermediate,readSql.Contains("r0.`yz_project_id`",StringComparison.Ordinal));
        }
        if(projectRealtimeIntermediate)
        {
            Assert.Contains(account?".`access_owner_id`":".`access_status`",readSql);
            if(intermediateControl=="SelectPage")
            {
                var alternate=catalog.ConfigPages.Single(page=>page.Id=="102");
                alternate.Extra["type"]=JsonSerializer.SerializeToElement(1);
                alternate.WhereSql="alternate_enabled=1";
                catalog.ConfigColumns.Add(new(){Id="intermediate_alternate",ConfigTableId="source",
                    ColumnName="alternate_enabled",LogicalType="int32"});
                var caller=new PageMetadata{Id="902",ConfigTableId=consumer.Id,YzProjectId=catalog.YzProjectId,YzAdminTypeId="admin",
                    WhereSql=globalSource?"yz_project_id=@current_yz_project_id":""};
                var overlay=new PageColumnMetadata{Id="902fk",ConfigPageId=caller.Id,ConfigColumnId="consumer_fk",
                    Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement(new{pageId="102"})}};
                catalog.ConfigPages.Add(caller);
                catalog.ConfigPageColumns.Add(overlay);
                var bound=new NonRedundantSingleTargetScope("consumer_fk",alternate.Id,null){SourcePageId=caller.Id};
                var actual=NonRedundantReads.CompileProjectPage(catalog,consumer.Id,["id"],[output],[],[bound]).MySql;
                Assert.Contains(".`alternate_enabled`",actual.From+actual.Expression(output));
                Assert.Contains(alternate.Id,actual.CascadeLabelPages);
                Assert.DoesNotContain("101",actual.CascadeLabelPages);
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileProjectPage(catalog,consumer.Id,["id"],[output],[],
                    [bound with {PageId="101"}]));
                catalog.ConfigPageColumns.Remove(overlay);
                catalog.ConfigPages.Remove(caller);
            }
        }

        consumer.IsRongyu = 1;
        var maintenance = RelationMaintenanceCatalog.Compile(catalog);
        var plan = maintenance.Plans[consumer.Id];
        Assert.Null(plan.Error);
        var refresh = plan.Read!;
        var refreshSql=refresh.From+refresh.Expression(output);
        Assert.False(refresh.RequiresAccount);
        if(globalSource)Assert.Equal(scopedIntermediate,refresh.Scope.Contains("b.`yz_project_id`",StringComparison.Ordinal));
        Assert.Equal(storedLabel?new MySqlValueOrigin("ds_source","tree_name"):new MySqlValueOrigin("ds_tree",terminal), refresh.Origins[output]);
        Assert.Equal(outputType,refresh.Types[output]);
        Assert.Contains("WITH RECURSIVE", refreshSql);
        Assert.Equal(scope != "global", refreshSql.Contains("rtree0_ancestor.`yz_project_id`", StringComparison.Ordinal));
        Assert.Equal(account, refreshSql.Contains("b.`record_owner_id`", StringComparison.Ordinal));
        Assert.Equal(account, refresh.SourceDependencies.Contains("record_owner_id", StringComparer.Ordinal));
        if(joinedId)
        {
            var label=Assert.Single(plan.Fields,field=>field.DisplayOf==output);
            Assert.Equal("source_branch_name",label.Name);
            Assert.Equal("ds_tree",label.TargetTable);
            Assert.Equal("branch_name",label.TargetColumn);
            var physical=Assert.Single(refresh.PhysicalReferences,reference=>reference.Table==consumer.TableName&&reference.Column.Name==label.Name);
            Assert.Equal(explicitCompanion?"varchar(96)":"varchar(80)",physical.Column.StoreType);
            Assert.Contains("b.`record_owner_id`",refresh.From+refresh.Expression(label.Name));
            Assert.Contains(refresh.Reverse,reverse=>reverse.TargetTable=="ds_tree"&&
                reverse.Outputs.TryGetValue(label.Name,out var fields)&&fields.Contains("branch_name"));
            Assert.Contains(refresh.Reverse,reverse=>reverse.TargetTable=="ds_tree"&&
                reverse.Outputs.TryGetValue(label.Name,out var fields)&&fields.Contains("parent_node_id"));
            if(explicitCompanion)
            {
                var field=catalog.ConfigColumns.Single(column=>column.Id=="consumer_branch_name");
                field.ControlKind="FileLibrary";
                Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[consumer.Id].Error);
                field.ControlKind="Text";
                field.LogicalType="int64";
                Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[consumer.Id].Error);
                field.LogicalType="string";
            }
        }
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "ds_tree" &&
            reverse.Affects(output, new HashSet<string> { terminal, "parent_node_id" }, false, false));
        Assert.Contains(refresh.Reverse, reverse => reverse.TargetTable == "ds_source" &&
            reverse.Affects(output, new HashSet<string> { "tree_id" }, false, false));
        if(storedLabel)
            Assert.Contains(refresh.Reverse,reverse=>reverse.TargetTable=="ds_source"&&
                reverse.Affects(output,new HashSet<string> { "tree_name" },false,false));
        Assert.Contains(output, maintenance.MixedSourceColumns[consumer.TableName]);
        if (globalIntermediate||storedIntermediate||projectRealtimeIntermediate)
        {
            Assert.Contains("101",refresh.CascadeLabelPages);
            var published=MySqlNonRedundantReadCompiler.PublishedCascadeLabelPages(catalog,out var ownershipPages);
            Assert.Contains("101",published);
            Assert.DoesNotContain("102",published);
            if(account)Assert.Contains("901",ownershipPages);
            if(account&&(scopedIntermediate||storedIntermediate))
            {
                Assert.Contains("r0.`access_owner_id`",refreshSql);
                Assert.Contains(refresh.Reverse,reverse=>reverse.TargetTable=="ds_source"&&
                    reverse.Affects(output,new HashSet<string> { "access_owner_id" },false,false));
            }
            if((storedIntermediate||projectRealtimeIntermediate)&&!account)
            {
                Assert.Contains(".`access_status`",readSql);
                Assert.Contains("r0.`access_status`",refreshSql);
                Assert.Contains(refresh.Reverse,reverse=>reverse.TargetTable=="ds_source"&&
                    reverse.Affects(output,new HashSet<string> { "access_status" },false,false));
            }
            var visibleTree=catalog.ConfigPageColumns.Single(field=>field.Id=="101tree");
            visibleTree.IsShow=0;
            Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[consumer.Id].Error);
            consumer.IsRongyu=0;
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.Compile(catalog,consumer.Id,[output],[]));
            consumer.IsRongyu=1;
            visibleTree.IsShow=1;
        }
        if(globalSource&&scopedIntermediate)
        {
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="901");
            sourcePage.WhereSql="record_owner_id=@current_yz_manager_id";
            if(!globalIntermediate)
            {
                Assert.NotNull(RelationMaintenanceCatalog.Compile(catalog).Plans[consumer.Id].Error);
                consumer.IsRongyu=0;
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.Compile(catalog,consumer.Id,[output],[]));
                consumer.IsRongyu=1;
            }
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="consumer_project");
            Assert.Contains("项目归属",RelationMaintenanceCatalog.Compile(catalog).Plans[consumer.Id].Error);
            consumer.IsRongyu=0;
            var denied=Assert.Throws<NotSupportedException>(()=>NonRedundantReads.Compile(catalog,consumer.Id,[output],[]));
            Assert.Contains("项目归属",denied.Message);
            consumer.IsRongyu=1;
        }
        if (account)
        {
            // 名称回填不能借发起人身份代替表上未证明的来源归属。
            catalog.ConfigPages.RemoveAll(page => page.ConfigTableId == consumer.Id);
            var denied = RelationMaintenanceCatalog.Compile(catalog);
            Assert.NotNull(denied.Plans[consumer.Id].Error);
            Assert.DoesNotContain(consumer.TableName, denied.MixedSourceColumns.Keys);
        }
    }

    /// <summary>自树检查完整祖先链及环路，同一名称可用于筛选并记录根及父变更依赖。</summary>
    [Theory]
    [InlineData(false,"string")]
    [InlineData(true,"string")]
    [InlineData(false,"int32")]
    [InlineData(true,"int64")]
    [InlineData(false,"string",true)]
    [InlineData(true,"string",true)]
    [InlineData(true,"string",true,true)]
    public void Self_tree_label_requires_reaching_visible_root(bool account,string type,bool selectedScope=false,bool legacyPath=false)
    {
        var catalog=DerivedMultipleCacheTests.Catalog("string","int64");
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="cache");
        var tree=catalog.ConfigTables.Single(table=>table.Id=="tree");
        tree.IsRongyu=1;
        var treeLabel=catalog.ConfigColumns.Single(column=>column.Id=="tree_name");
        treeLabel.Extra.Clear();
        treeLabel.LogicalType=type;
        var leaf=catalog.ConfigColumns.Single(column=>column.Id=="foreign");
        leaf.ColumnName="leaf_id";
        catalog.ConfigTables.Add(new(){Id="consumer",TableName="ds_label_consumer",IsRongyu=1});
        catalog.ConfigColumns.AddRange([
            new(){Id="leaf_label",ConfigTableId="source",ColumnName="leaf_name",LogicalType="string"},
            new(){Id="label_consumer_id",ConfigTableId="consumer",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="label_consumer_project",ConfigTableId="consumer",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="label_consumer_fk",ConfigTableId="consumer",ColumnName="picked_ids",LogicalType="string",ControlKind="MultiSelectPage",
                LinkConfigTableId="source",ControlDetail="{\"pageId\":\"101\",\"nameField\":\"leaf_name\"}"},
            new(){Id="label_consumer_cache",ConfigTableId="consumer",ColumnName="picked_leaf_names",LogicalType="string",Extra=new()
                {["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("picked.leaf_name")}}
        ]);
        catalog.ConfigColumns.RemoveAll(column=>column.Id is "choices" or "choice_names");
        if(legacyPath)catalog.ConfigColumns.Single(column=>column.Id=="leaf_label").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement(" \t LeAf_ID.NaMe \r\n");
        catalog.ConfigTables.Single(table=>table.Id=="source").IsRongyu=0;
        catalog.ConfigPages.Add(new(){Id="101",ConfigTableId="source",Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}});
        catalog.ConfigPageColumns.Add(new(){Id="101leaf",ConfigPageId="101",ConfigColumnId="leaf_label"});
        catalog.ConfigPageColumns.Add(new(){Id="201parent",ConfigPageId="201",ConfigColumnId="parent"});

        if(account)AddAccountScope(catalog,"consumer","201");
        if(selectedScope)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="target_store",ConfigTableId="source",ColumnName="store_id",LogicalType="int64"},
                new(){Id="consumer_store",ConfigTableId="consumer",ColumnName="store_id",LogicalType="int64"}
            ]);
            catalog.ConfigPages.Single(item=>item.Id=="101").WhereSql="leaf_name <> '排除' AND store_id=@current_store_id";
            var consumerPage=catalog.ConfigPages.SingleOrDefault(item=>item.Id=="901");
            if(consumerPage is null)catalog.ConfigPages.Add(new(){Id="901",ConfigTableId="consumer",WhereSql="store_id=@current_store_id"});
            else consumerPage.WhereSql+=" AND store_id=@current_store_id";
        }
        var candidate=selectedScope
            ?NonRedundantReads.CompileScopedMultiLabel(catalog,"source","101","leaf_name",["leaf_name"],[]).MySql
            :MySqlNonRedundantReadCompiler.CompileMultiLabel(catalog,"source","leaf_name");
        var sql=candidate.Expression("leaf_name");
        Assert.Contains("WITH RECURSIVE",sql);
        Assert.Contains("depth<64",sql);
        Assert.Contains("NOT JSON_CONTAINS",sql);
        Assert.Contains(".parent_key AS CHAR) IS NULL OR NOT (CAST(",sql);
        Assert.Contains(".parent_key AS CHAR) REGEXP CONVERT(0x",sql);
        Assert.Contains("delete_no",sql);
        Assert.Equal(type!="string",sql.Contains(".`"+treeLabel.ColumnName+"` AS CHAR)",StringComparison.Ordinal));
        var binding=new RelationCacheDefinition("consumer","label_consumer_fk","source","leaf_label","label_consumer_cache",true);
        var maintenance=RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog,[],[binding]);
        var read=maintenance.Plans["consumer"].Read!;
        if(account)
        {
            Assert.True(candidate.RequiresAccount);
            Assert.Contains("b.`record_owner_id`",read.MultiProjections["picked_leaf_names"].NameExpression!);
            Assert.Equal(selectedScope?new[]{"record_owner_id","store_id"}:new[]{"record_owner_id"},
                read.MultiProjections["picked_leaf_names"].Owner!.Fields);
            Assert.False(read.RequiresAccount);
        }
        if(selectedScope)
        {
            Assert.True(candidate.RequiresAccount);
            Assert.Contains(".`store_id`=@",candidate.Scope);
            Assert.Contains("WITH RECURSIVE",candidate.Scope);
            Assert.Contains("store_id",read.SourceDependencies);
            Assert.Equal(account,read.SourceDependencies.Contains("record_owner_id",StringComparer.Ordinal));
            Assert.Contains("b.`store_id`",read.MultiProjections["picked_leaf_names"].NameExpression!);
            Assert.Contains("排除",read.Constants.Values);
            Assert.False(read.RequiresAccount);
        }
        var reverse=read.Reverse.Where(item=>item.TargetTable=="ds_tree").ToArray();
        Assert.Equal(selectedScope?2:1,reverse.Length);
        Assert.All(reverse,item=>Assert.Contains("parent_node_id",item.Outputs["picked_leaf_names"]));
        Assert.All(reverse,item=>Assert.Contains("@target_id",item.TargetPredicate));
    }


    /// <summary>来源行归属和全局节点范围独立编译，选中ID与逻辑名称使用同一已发布树。</summary>
    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void Global_self_tree_projects_leaf_in_fixed_page_scope(bool sourceProject,bool targetGlobal)
    {
        var catalog=DerivedMultipleCacheTests.Catalog("string","int64");
        var source=catalog.ConfigTables.Single(table=>table.Id=="source");
        source.IsRongyu=0;
        source.YzProjectId=catalog.YzProjectId;
        source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(!sourceProject)catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId==source.Id&&column.ColumnName=="yz_project_id");
        var tree=catalog.ConfigTables.Single(table=>table.Id=="tree");
        tree.IsRongyu=1;
        tree.YzProjectId=catalog.YzProjectId;
        if(targetGlobal)tree.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var leaf=catalog.ConfigColumns.Single(column=>column.Id=="foreign");
        leaf.ColumnName="tree_id";
        catalog.ConfigColumns.RemoveAll(column=>column.Id is "choices" or "choice_names");
        catalog.ConfigColumns.Single(column=>column.Id=="tree_name").Extra.Clear();
        var page=new PageMetadata{Id="global_tree_source",ConfigTableId=source.Id,YzProjectId=catalog.YzProjectId,YzAdminTypeId="18"};
        catalog.ConfigPages.Add(page);
        catalog.YzAdminTypes.Add(new(){Id="18",YzProjectId=catalog.YzProjectId});
        var targetPage=catalog.ConfigPages.Single(item=>item.Id=="201");
        targetPage.YzProjectId=catalog.YzProjectId;
        targetPage.YzAdminTypeId="18";
        targetPage.WhereSql=targetGlobal?"id > 8":"yz_project_id=@current_yz_project_id AND id > 8";
        catalog.ConfigPageColumns.Add(new(){Id="201parent",ConfigPageId=targetPage.Id,ConfigColumnId="parent"});
        if(!sourceProject&&!targetGlobal)
        {
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.Compile(catalog,source.Id,["id","tree_id"],["tree_name"],deferCascadeNames:true));
            return;
        }

        var regular=NonRedundantReads.Compile(catalog,source.Id,["id","tree_id"],["tree_name"],deferCascadeNames:true).MySql;
        Assert.True(regular.RequiresPublishedProjectIdentity);
        Assert.Equal(sourceProject,regular.Scope.Contains("b.`yz_project_id`",StringComparison.Ordinal));
        var name=regular.Expression("tree_name");
        Assert.Contains("WITH RECURSIVE",name);
        Assert.Equal(!targetGlobal,name.Contains(".`yz_project_id`=",StringComparison.Ordinal));
        Assert.Contains("delete_no",name);
        Assert.Contains(regular.Constants.Values,value=>Equals(value,8L));
        Assert.Contains(targetPage.Id,regular.CascadeLabelPages);
        if(sourceProject)
        {
            var candidate=NonRedundantReads.CompileGlobalPage(catalog,source.Id,page.Id,["id","tree_id"],["tree_name"]).MySql;
            Assert.DoesNotContain("b.`yz_project_id`",candidate.Scope);
            Assert.Equal(name,candidate.Expression("tree_name"));
        }
    }

    /// <summary>自树叶名筛选的每个祖先都使用同页逻辑条件，而不是稀疏物理值。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(true,true,true)]
    public void Scoped_self_tree_leaf_name_reuses_published_cross_filter(bool global,bool cache=false,bool globalSource=false)
    {
        var catalog=NonRedundantCrossTableReadTests.Catalog("mt_scoped_self","string","int64");
        var target=catalog.ConfigTables.Single(table=>table.Id=="1");
        if(global)target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.YzAdminTypes.Add(new(){Id="5",YzProjectId=catalog.YzProjectId});
        foreach(var page in catalog.ConfigPages)
        {
            page.YzAdminTypeId="5";
            foreach(var field in catalog.ConfigColumns.Where(column=>column.ConfigTableId==page.ConfigTableId&&
                (column.ColumnName=="title"||column.LinkConfigTableId.Length>0)))
                catalog.ConfigPageColumns.Add(new(){Id=page.Id+field.Id,ConfigPageId=page.Id,ConfigColumnId=field.Id});
        }
        catalog.ConfigColumns.AddRange([
            new(){Id="node_parent",ConfigTableId="1",ColumnName="node_parent_id",LogicalType="int64"},
            new(){Id="node_store",ConfigTableId="1",ColumnName="store_id",LogicalType="int64"},
            new(){Id="consumer_id",ConfigTableId="9",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="consumer_project",ConfigTableId="9",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="consumer_tree",ConfigTableId="9",ColumnName="node_id",LogicalType="string",ControlKind="CascadeTree",LinkConfigTableId="1",
                ControlDetail="{\"sourceMode\":\"selfTree\",\"selfTree\":{\"table\":\"mt_scoped_self_source\",\"parentField\":\"node_parent_id\"}}"},
            new(){Id="consumer_leaf",ConfigTableId="9",ColumnName="node_name",LogicalType="string"}
        ]);
        catalog.ConfigTables.Add(new(){Id="9",YzProjectId=catalog.YzProjectId,TableName="mt_scoped_self_consumer",IsRongyu=0});
        var pageId="11";
        catalog.ConfigPages.Add(new(){Id=pageId,ConfigTableId="1",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
            WhereSql=(global?"":"yz_project_id=@current_yz_project_id AND ")+"country_name <> '隐藏树节点' AND store_id=@current_store_id"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="11name",ConfigPageId=pageId,ConfigColumnId="12"},
            new(){Id="11parent",ConfigPageId=pageId,ConfigColumnId="node_parent"}
        ]);
        if(cache)
        {
            var source=catalog.ConfigTables.Single(table=>table.Id=="9");
            source.IsRongyu=1;
            if(globalSource)
            {
                source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                catalog.ConfigColumns.RemoveAll(field=>field.Id=="consumer_project");
            }
            catalog.ConfigColumns.Add(new(){Id="consumer_store",ConfigTableId=source.Id,ColumnName="store_id",LogicalType="int64"});
            var sourcePage=new PageMetadata{Id="91",ConfigTableId=source.Id,YzProjectId=catalog.YzProjectId,YzAdminTypeId="5"};
            catalog.ConfigPages.Add(sourcePage);
            Assert.Throws<InvalidOperationException>(()=>SelfTreeCache.Compile(catalog,source.Id,"consumer_tree",pageId));
            sourcePage.WhereSql=(globalSource?"":"yz_project_id=@current_yz_project_id AND ")+"store_id=@current_store_id";
            var binding=SelfTreeCache.Compile(catalog,source.Id,"consumer_tree",pageId);
            Assert.Throws<InvalidOperationException>(()=>RelationMutationPlan.Compile(catalog,[binding]));
            var compiled=RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog,[],[binding]);
            var planForCache=compiled.Plans[source.Id].Read!;
            Assert.False(planForCache.RequiresAccount);
            Assert.Contains("b.`store_id`",planForCache.Expression("node_name"));
            Assert.Contains("WHEN BINARY b.`node_id`=BINARY '' THEN ''",planForCache.Expression("node_name"));
            Assert.Contains("store_id",planForCache.SourceDependencies);
            Assert.Contains("node_name",compiled.MixedSourceColumns["mt_scoped_self_consumer"]);
            var reverse=Assert.Single(planForCache.Reverse,path=>path.TargetTable=="mt_scoped_self_source"&&
                path.Outputs["node_name"].Contains("node_parent_id"));
            Assert.DoesNotContain("`store_id`",reverse.TargetPredicate);
            Assert.DoesNotContain("`delete_no`",reverse.TargetPredicate);
            Assert.Equal(!global,reverse.TargetPredicate.Contains("`yz_project_id`",StringComparison.Ordinal));
            Assert.Contains(planForCache.Reverse,path=>path.TargetTable=="mt_scoped_self_country"&&
                path.Outputs["node_name"].Contains("title")&&path.TargetPredicate.Contains(".node_id"));
            return;
        }
        var actor=new RuntimeActor(1,"树范围",false,catalog.YzProjectId,"5"){StoreId=9007199254741991L};
        var plan=NonRedundantReads.Compile(catalog,"9",["id","node_id"],["node_name"],deferCascadeNames:true).BindAccount(actor).MySql;
        var sql=plan.Expression("node_name");
        Assert.Contains("WITH RECURSIVE",sql);
        Assert.Contains("LEFT JOIN `mt_scoped_self_country`",sql);
        Assert.Contains("`store_id`",sql);
        Assert.Contains("ancestor.`id`",sql);
        Assert.Contains("leaf.`id`",sql);
        Assert.Contains("隐藏树节点",plan.Constants.Values);
        Assert.Contains(actor.StoreId!.Value,plan.Constants.Values);
        Assert.Equal(global,plan.RequiresPublishedProjectIdentity);
    }

    /// <summary>共享祖先名称必须同时核对两个来源分支，冲突不能作为有效名称。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_ancestor_label_uses_both_candidate_branches(bool shortBranch)
    {
        var catalog=SharedCrossTableReadTests.Catalog("b187","string","int64",shortBranch);
        foreach(var page in catalog.ConfigPages)
            foreach(var member in catalog.ConfigColumns.Where(column=>column.ConfigTableId==page.ConfigTableId&&
                column.ColumnName is "name" or "country_id" or "area_id"))
                catalog.ConfigPageColumns.Add(new(){Id=page.Id+member.Id,ConfigPageId=page.Id,ConfigColumnId=member.Id});
        var plan=MySqlNonRedundantReadCompiler.CompileMultiLabel(catalog,"1","country_name");
        Assert.Equal(2,plan.Crosses.Count);
        Assert.Single(plan.Crosses,branch=>branch.RequireRowValidity);
        Assert.Contains("COALESCE",plan.Expression("country_name"));
        Assert.Equal(shortBranch?3:4,plan.CascadeLabelPages.Count);
    }

    /// <summary>稀疏祖先名称共用读取与逆向依赖，末级改父和祖先改名均会刷新。</summary>
    [Theory]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public void Sparse_ancestor_label_is_used_for_array_filter_and_refresh(string kind)
    {
        var catalog=CrossCatalog(kind);
        var candidate=MySqlNonRedundantReadCompiler.CompileMultiLabel(catalog,"1","country_name");
        Assert.Contains("CASE WHEN",candidate.Expression("country_name"));
        Assert.Contains("LEFT JOIN `b185_country`",candidate.From);
        Assert.Contains(candidate.Constants.Values,value=>Equals(value,NonRedundantCrossTableReadTests.BlockedTitle));
        var array=MySqlNonRedundantReadCompiler.Compile(catalog,"9",["selected_country_names"]);
        var name=array.MultiProjections["selected_country_names"].NameExpression!;
        Assert.Contains(name+" LIKE {parameter}",array.ArrayNamePredicates["selected_country_names"]);

        catalog.ConfigTables.Single(table=>table.Id=="9").IsRongyu=1;
        var binding=new RelationCacheDefinition("9","93","1","19","94",true);
        DerivedCrossTableCaches.Validate(catalog,[binding],[]);
        var refresh=MySqlNonRedundantReadCompiler.CompileRefresh(catalog,"9",["selected_country_names"],[binding]);
        Assert.Contains(refresh.Reverse,item=>item.TargetTable=="b185_country"&&item.Outputs["selected_country_names"].Contains("title"));
        Assert.Contains(refresh.Reverse,item=>item.TargetTable=="b185_place"&&item.Outputs["selected_country_names"].Contains("area_id"));
        Assert.Contains(refresh.Reverse,item=>item.TargetTable=="b185_source"&&item.Outputs["selected_country_names"].Contains("place_id"));
    }

    /// <summary>账号读取从可信身份绑定，回填仅依赖来源行归属；任何未证明归属的页面都会阻止缓存发布。</summary>
    [Theory]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public void Actor_read_and_row_owned_refresh_have_separate_bindings(string kind)
    {
        var catalog=CrossCatalog(kind);
        AddAccountScope(catalog,"9","21");
        var candidate=MySqlNonRedundantReadCompiler.Compile(catalog,"9",["selected_country_names"]);
        Assert.True(candidate.RequiresAccount);
        Assert.Throws<InvalidOperationException>(()=>candidate.Constants);
        Assert.Contains(9007199254740993L,candidate.BindAccount(new RuntimeActor(9007199254740993L,"甲",true,catalog.YzProjectId,"1")).Constants.Values);
        Assert.Contains(9007199254740994L,candidate.BindAccount(new RuntimeActor(9007199254740994L,"乙",false,catalog.YzProjectId,"1")).Constants.Values);
        Assert.True(candidate.RequiresAccount);

        catalog.ConfigTables.Single(table=>table.Id=="9").IsRongyu=1;
        var binding=new RelationCacheDefinition("9","93","1","19","94",true);
        var refresh=RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog,[],[binding]).Plans["9"].Read!;
        Assert.False(refresh.RequiresAccount);
        var projection=refresh.MultiProjections["selected_country_names"];
        Assert.Equal(new[]{"record_owner_id"},projection.Owner!.Fields);
        Assert.Contains("b.`record_owner_id`",projection.NameExpression!);
        Assert.Contains(refresh.PhysicalReferences,item=>item.Table=="b185_consumer"&&item.Column.Name=="record_owner_id");
        Assert.Contains(refresh.Reverse,item=>item.TargetTable=="b185_country"&&item.Outputs["selected_country_names"].Contains("node_owner_id"));
        var published=MySqlNonRedundantReadCompiler.PublishedCascadeLabelPages(catalog,out var owners);
        Assert.Contains("21",published);Assert.Contains("901",owners);

        catalog.ConfigPages.Add(new(){Id="902",ConfigTableId="9"});
        Assert.Throws<InvalidOperationException>(()=>DerivedCrossTableCaches.Validate(catalog,[binding],[]));
    }

    /// <summary>沿现有测试目录建立来源与节点两侧的独立账号物理列。</summary>
    internal static void AddAccountScope(MetadataCatalog catalog,string sourceId,string nodePageId)
    {
        var nodePage=catalog.ConfigPages.Single(page=>page.Id==nodePageId);
        catalog.ConfigColumns.Add(new(){Id="node_owner",ConfigTableId=nodePage.ConfigTableId,ColumnName="node_owner_id",LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="record_owner",ConfigTableId=sourceId,ColumnName="record_owner_id",LogicalType="string",ColumnLength="32"});
        nodePage.WhereSql=string.Join(" AND ",new[]{nodePage.WhereSql,"node_owner_id=@current_yz_manager_id"}.Where(term=>term.Length>0));
        catalog.ConfigPages.Add(new(){Id="901",ConfigTableId=sourceId,WhereSql="record_owner_id=@current_yz_manager_id"});
    }

    /// <summary>普通来源与跨表级联显示目标共用的最小元数据。</summary>
    internal static MetadataCatalog CrossCatalog(string kind)
    {
        var catalog=NonRedundantCrossTableReadTests.Catalog("b185","string","int64");
        foreach(var page in catalog.ConfigPages)
            foreach(var column in catalog.ConfigColumns.Where(column=>column.ConfigTableId==page.ConfigTableId&&
                column.ColumnName is "title" or "country_id" or "area_id"))
                catalog.ConfigPageColumns.Add(new(){Id=page.Id+column.Id,ConfigPageId=page.Id,ConfigColumnId=column.Id});
        catalog.ConfigPages.Add(new(){Id="11",ConfigTableId="1",Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}});
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="country_name",LogicalType="string"});
        catalog.ConfigPageColumns.Add(new(){Id="1119",ConfigPageId="11",ConfigColumnId="19"});
        catalog.ConfigTables.Add(new(){Id="9",TableName="b185_consumer",IsRongyu=0});
        catalog.ConfigColumns.AddRange([
            new(){Id="91",ConfigTableId="9",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="92",ConfigTableId="9",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="93",ConfigTableId="9",ColumnName="selected_ids",LogicalType="string",ControlKind=kind,LinkConfigTableId="1",
                ControlDetail="{\"tableId\":\"1\",\"pageId\":\"11\",\"nameField\":\"country_name\"}"},
            new(){Id="94",ConfigTableId="9",ColumnName="selected_country_names",LogicalType="string",Extra=new()
                {["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("selected.country_name")}}
        ]);

        return catalog;
    }
}
