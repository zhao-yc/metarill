using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Xunit;

namespace Metarill.Metadata.Tests;

/// <summary>真实完整目录种子及ADO参数；仅替代数据库传输，不冒充MySQL首次安装。</summary>
public sealed partial class SecurityIndexSeedIdentityTests
{
    /// <summary>平台与demo全部种子遵守生产物理定义，当前空字符串引用写为NULL，整目录重复无写入。</summary>
    [Fact]
    public async Task Full_published_catalogs_seed_typed_parameters_and_repeat_without_writes()
    {
        var (registry,_)=Load();var provider=new MemoryProvider();var expected=MySqlSchemaPlanner.Compile(registry.Platform,"offline").Tables.ToDictionary(table=>table.Name,StringComparer.Ordinal);
        var inserts=0;var checkedReferences=0;provider.BeforeInsert=(table,record)=>
        {
            ValidateSeedParameters(expected[table],record);inserts++;
            foreach(var name in ReferenceColumns(table)){checkedReferences++;var column=expected[table].Columns.Single(c=>c.Name==name);if(!record.TryGetValue(name,out var value)||value is null)Assert.True(column.Nullable);else Assert.True(Assert.IsType<long>(value)>0);}
        };
        using var session=Session(provider);var repository=new MetadataRepository(new SqlRowStore(session,registry.Platform),registry);
        await repository.SeedAsync(registry.Platform);await repository.SeedAsync(registry.Demo);
        Assert.Equal(SeedCounts(registry.Platform,registry.Demo),provider.Rows.OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToDictionary(pair=>pair.Key,pair=>pair.Value.Count,StringComparer.Ordinal));
        Assert.Equal(provider.Rows.Sum(pair=>pair.Value.Count),inserts);Assert.True(inserts>1000);Assert.Equal(provider.Rows.Sum(pair=>pair.Value.Count*ReferenceColumns(pair.Key).Length),checkedReferences);
        Assert.Contains(provider.Rows["config_column"],row=>row.GetValueOrDefault("link_config_table_id") is null);Assert.Contains(provider.Rows["config_column"],row=>row["link_config_table_id"] is long);
        var before=JsonSerializer.Serialize(provider.Rows);provider.Commands.Clear();var prior=inserts;
        await repository.SeedAsync(registry.Platform);await repository.SeedAsync(registry.Demo);
        Assert.Equal(prior,inserts);Assert.Equal(before,JsonSerializer.Serialize(provider.Rows));Assert.All(provider.Commands,sql=>Assert.StartsWith("SELECT",sql,StringComparison.Ordinal));
    }

    /// <summary>保留原项目名称必填和原列页复选项的可选设置，独立校验物理列约束。</summary>
    [Theory]
    [InlineData("1670726648090251266", "is_auto_post_back_query", false, 1)]
    [InlineData("1669255966219190273", "name", true, 0)]
    public async Task Legacy_page_field_required_seed_does_not_inherit_database_nullability(
        string id, string columnName, bool required, int databaseNotNull)
    {
        var (registry, _) = Load();
        var catalog = registry.Platform;
        var field = catalog.ConfigPageColumns.Single(row => row.Id == id);
        var column = catalog.ConfigColumns.Single(row => row.Id == field.ConfigColumnId);
        Assert.Equal(columnName, column.ColumnName);
        Assert.Equal(databaseNotNull, column.IsDbNotNull);
        Assert.Equal(required, field.HasRequiredFlag());

        var provider = new MemoryProvider();
        using var session = Session(provider);
        var repository = new MetadataRepository(new SqlRowStore(session, catalog), registry);
        await repository.SeedAsync(catalog);
        var persisted = Assert.Single(provider.Rows["config_page_column"], row => row["id"] is long fieldId &&
            fieldId.ToString(CultureInfo.InvariantCulture) == id);
        Assert.Equal(required ? 1 : 0, Assert.IsType<int>(persisted["is_must"]));
    }

    /// <summary>既有编辑与墓碑不能因初始化再运行被覆盖或复活。</summary>
    [Fact]
    public async Task Full_seed_keeps_existing_edited_and_deleted_metadata()
    {
        var (registry,_)=Load();var provider=new MemoryProvider();using var session=Session(provider);var repository=new MetadataRepository(new SqlRowStore(session,registry.Platform),registry);
        await repository.SeedAsync(registry.Platform);await repository.SeedAsync(registry.Demo);
        foreach(var table in new[]{"config_column","config_page_column","config_index"})
        {var row=provider.Rows[table][0];row["name"]="已编辑内容须保留";row["delete_no"]=new DateTime(2026,1,1);}
        var before=JsonSerializer.Serialize(provider.Rows);provider.Commands.Clear();
        await repository.SeedAsync(registry.Platform);await repository.SeedAsync(registry.Demo);
        Assert.Equal(before,JsonSerializer.Serialize(provider.Rows));Assert.All(provider.Commands,sql=>Assert.StartsWith("SELECT",sql,StringComparison.Ordinal));
    }

    /// <summary>原页面字段开关随初始化或开发种子校正落库，加载后仍与生成模板读取的值一致。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_page_field_flags_survive_seed_and_readback(bool developmentSync)
    {
        var (registry, _) = Load();
        var catalog = registry.Demo;
        var shown = catalog.ConfigPageColumns[0];
        var hidden = catalog.ConfigPageColumns[1];
        var fallback = catalog.ConfigPageColumns[2];
        shown.IsEdit = shown.IsShow = shown.IsRequired = 0;
        shown.Extra["isInEdit"] = JsonSerializer.SerializeToElement(true);
        shown.Extra["isInGrid"] = JsonSerializer.SerializeToElement("1");
        shown.Extra["isMust"] = JsonSerializer.SerializeToElement(1);
        hidden.IsEdit = hidden.IsShow = hidden.IsRequired = 1;
        hidden.Extra["isInEdit"] = JsonSerializer.SerializeToElement(false);
        hidden.Extra["isInGrid"] = JsonSerializer.SerializeToElement(0);
        hidden.Extra["isMust"] = JsonSerializer.SerializeToElement(false);
        fallback.IsEdit = fallback.IsShow = fallback.IsRequired = 1;
        foreach (var name in new[] { "isInEdit", "isInGrid", "isMust" }) fallback.Extra.Remove(name);

        var provider = new MemoryProvider();
        using var session = Session(provider, developmentSync ? "metarill_test" : "offline");
        var store = new SqlRowStore(session, registry.Platform);
        var repository = new MetadataRepository(store, registry);
        if (developmentSync)
        {
            // 校正命令既要更新之前写错的行，也要补入还不存在的字段。
            provider.Rows["config_page_column"] =
            [
                new() { ["id"] = long.Parse(shown.Id, CultureInfo.InvariantCulture),
                    ["yz_project_id"] = catalog.YzProjectId, ["is_in_edit"] = 0, ["is_in_grid"] = 0, ["is_must"] = 0 }
            ];
            await SynchronizeDevelopmentSeedAsync(store, registry);
            Assert.Contains(provider.Commands, sql => sql.StartsWith("UPDATE `config_page_column`", StringComparison.Ordinal));
        }
        else
        {
            await repository.SeedAsync(catalog);
        }

        var loaded = await repository.LoadProjectAsync(catalog.YzProjectId);
        AssertFlags(shown, true, 1);
        AssertFlags(hidden, false, 1);
        AssertFlags(fallback, true, 1);

        // 同时核对实际物理参数和普通仓储读回，避免仅验证内存元数据对象。
        void AssertFlags(PageColumnMetadata source, bool visible, int required)
        {
            var stored = provider.Rows["config_page_column"].Single(row => SqlRowStore.Text(row, "id") == source.Id);
            var physical = visible ? 1 : 0;
            Assert.Equal(physical, Assert.IsType<int>(stored["is_in_edit"]));
            Assert.Equal(physical, Assert.IsType<int>(stored["is_in_grid"]));
            Assert.Equal(required, Assert.IsType<int>(stored["is_must"]));
            var field = loaded.ConfigPageColumns.Single(item => item.Id == source.Id);
            Assert.Equal(visible, field.IsVisibleInEdit());
            Assert.Equal(visible, field.IsVisibleInGrid());
            Assert.Equal(required, field.IsRequired);
        }
    }

    /// <summary>原列表打开详情和原修改开关各自持久化，允许旧开关空值沿用保存配置。</summary>
    [Theory]
    [InlineData(false, "null-update", false, true)]
    [InlineData(true, "null-update", false, true)]
    [InlineData(true, "legacy-save", true, true)]
    [InlineData(false, "explicit-update", false, true)]
    [InlineData(false, "explicit-edit-null", false, false)]
    public async Task Published_page_actions_survive_seed_and_readback(bool developmentSync, string shape, bool canOpen, bool canUpdate)
    {
        var (registry, _) = Load();
        var catalog = registry.Demo;
        var page = Assert.Single(catalog.ConfigPages);
        page.Extra.Remove("isEdit");
        page.Extra.Remove("isUpdate");
        page.IsSave = shape is "legacy-save" or "null-update" ? 1 : 0;
        if (shape is "null-update" or "explicit-update") page.Extra["isEdit"] = JsonSerializer.SerializeToElement(false);
        if (shape == "explicit-edit-null") page.Extra["isEdit"] = JsonSerializer.SerializeToElement<object?>(null);
        if (shape == "null-update") page.Extra["isUpdate"] = JsonSerializer.SerializeToElement<object?>(null);
        if (shape == "explicit-update") page.Extra["isUpdate"] = JsonSerializer.SerializeToElement("1");

        var provider = new MemoryProvider();
        using var session = Session(provider, developmentSync ? "metarill_test" : "offline");
        var store = new SqlRowStore(session, registry.Platform);
        var repository = new MetadataRepository(store, registry);
        if (developmentSync) await SynchronizeDevelopmentSeedAsync(store, registry);
        else await repository.SeedAsync(catalog);

        var stored = provider.Rows["config_page"].Single(row => SqlRowStore.Text(row, "id") == page.Id);
        Assert.Equal(canOpen ? 1 : 0, Assert.IsType<int>(stored["is_edit"]));
        Assert.Equal(canUpdate ? 1 : 0, Assert.IsType<int>(stored["is_update"]));
        var loaded = Assert.Single((await repository.LoadProjectAsync(catalog.YzProjectId)).ConfigPages);
        Assert.Equal(canOpen ? 1 : 0, loaded.Extra["isEdit"].GetInt32());
        Assert.Equal(canUpdate, PageUpdatePolicy.CanUpdate(loaded));
        Assert.Equal(canUpdate ? 1 : 0, loaded.IsSave);
    }

    /// <summary>离线种子校正使用本轮专用备份目录，删除由测试自己生成的两个快照。</summary>
    private static async Task SynchronizeDevelopmentSeedAsync(SqlRowStore store, MetadataRegistry registry)
    {
        var backup = Directory.CreateTempSubdirectory("metarill-seed-flags-");
        try
        {
            await new DevelopmentSeedSynchronizer(store, registry).SynchronizeAsync(backup.FullName);
            Assert.Equal(2, backup.GetFiles("*.json").Length);
        }
        finally
        {
            foreach (var file in backup.GetFiles("*.json")) file.Delete();
            backup.Delete();
        }
    }

    /// <summary>完整种子末表插入失败时，之前写入同一目录的全部记录回滚；不是跨库或MySQLDDL事务证明。</summary>
    [Fact]
    public async Task Late_full_seed_failure_rolls_back_prior_metadata_in_the_same_catalog()
    {
        var (registry,_)=Load();var provider=new MemoryProvider();var attempted=0;var failure=new InvalidOperationException("本轮末表故障注入");
        provider.BeforeInsert=(table,_)=>{attempted++;if(table=="config_index_column")throw failure;};
        using var session=Session(provider);var repository=new MetadataRepository(new SqlRowStore(session,registry.Platform),registry);
        Assert.Same(failure,await Assert.ThrowsAsync<InvalidOperationException>(()=>repository.SeedAsync(registry.Platform)));
        Assert.True(attempted>1000);Assert.Equal(1,provider.Rollbacks);Assert.Empty(provider.Rows);
    }

    /// <summary>按生产规划器给出的列型／可空性检查真实驱动参数，不自行编造另一套表结构。</summary>
    private static void ValidateSeedParameters(TableSchema table,IReadOnlyDictionary<string,object?> record)
    {
        var columns=table.Columns.ToDictionary(column=>column.Name,StringComparer.Ordinal);
        Assert.All(record.Keys,key=>Assert.True(columns.ContainsKey(key),"种子含未登记物理字段："+table.Name+"."+key));
        foreach(var column in table.Columns)
        {
            if(!record.TryGetValue(column.Name,out var value)){Assert.True(column.Nullable||column.DefaultSql is not null,"种子缺必填字段："+table.Name+"."+column.Name);continue;}
            if(value is null){Assert.True(column.Nullable,"种子必填字段为NULL："+table.Name+"."+column.Name);continue;}
            if(column.StoreType=="bigint")Assert.IsType<long>(value);
            else if(column.StoreType=="int")Assert.IsType<int>(value);
            else if(column.StoreType.StartsWith("datetime",StringComparison.Ordinal))Assert.IsType<DateTime>(value);
            else if(column.StoreType.StartsWith("varchar",StringComparison.Ordinal)||column.StoreType is "text" or "longtext")
            {
                var text=Assert.IsType<string>(value);var length=Regex.Match(column.StoreType,@"^varchar\((\d+)\)$");
                if(length.Success)Assert.True(text.EnumerateRunes().Count()<=int.Parse(length.Groups[1].Value,CultureInfo.InvariantCulture),"种子超出物理长度："+table.Name+"."+column.Name);
            }
            else throw new InvalidOperationException("本固定目录参数核对未声明类型："+column.StoreType);
        }
        Assert.True(Assert.IsType<long>(record["id"])>0);
    }
    /// <summary>六个已经确认改型的内容引用；其余表不套用这套平台专用清空规则。</summary>
    private static string[] ReferenceColumns(string table)=>table switch
    {"config_child"=>["child_config_page_id"],"config_column"=>["link_config_table_id","link_config_page_id"],"config_page_column"=>["link_config_table_id","link_config_page_id","combine_super_column_id"],_=>[]};
    /// <summary>按原种子调用集合统计行数，保留空集合不读不写的行为。</summary>
    private static Dictionary<string,int> SeedCounts(params MetadataCatalog[] catalogs)
    {
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var c in catalogs)foreach(var (table,count) in new[]{("config_table",c.ConfigTables.Count),("config_column",c.ConfigColumns.Count),("config_page",c.ConfigPages.Count),("config_page_column",c.ConfigPageColumns.Count),("yz_admin_type",c.YzAdminTypes.Count),("config_menu",c.ConfigMenus.Count),("config_custom_page",c.ConfigCustomPages.Count),("config_button",c.ConfigButtons.Count),("config_child",c.ConfigChildren.Count),("config_index",c.ConfigIndexes.Count),("config_index_column",c.ConfigIndexColumns.Count)})
            if(count>0)result[table]=result.GetValueOrDefault(table)+count;
        return result.OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal);
    }
}
