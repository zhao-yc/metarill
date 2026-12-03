using System.Reflection;
using System.Text.Json;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class ScalarCheckboxFilterGenerationTests
{
    /// <summary>原多选复选按列值读取，同页普通日期仍使用原范围。两种存储都实际生成并编译。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Published_scalar_checkboxes_match_discrete_values(int storage)
    {
        const string rootNamespace = "Example.ScalarCheckboxFilters";
        var catalog = storage == 0 ? NonRedundantGeneratedFixture.Catalog("mt_cb_filter") : GeneratorTests.Catalog();
        var tableName = catalog.ConfigTables.Single(table => table.Id == "1").TableName;
        var entityName = GenerationModel.Pascal(tableName);
        foreach (var column in catalog.ConfigColumns.Where(column => column.LogicalType == "id")) column.LogicalType = "int64";
        Add("51", "event_time", "datetime", "date_time",
            "开场|2024-02-01 09:30:00,中场|2024-02-03 10:30:00,终场|2024-02-09 14:00:00", true);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "51").Extra["queryDefaultValue"] =
            JsonSerializer.SerializeToElement("""["2024-02-01 09:30:00","2024-02-03 10:30:00","2024-02-09 14:00:00"]""");
        Add("52", "event_range", "date", "date", "", false);
        Add("53", "batch_code", "string", "ConstList", "甲|a%,乙|b", true);
        Add("54", "reference_no", "int64", "ConstList",
            "奇数|9007199254740993,偶数|9007199254740994,最小值|-9223372036854775808,最大值|9223372036854775807", true);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "54").Extra["queryDefaultValue"] =
            JsonSerializer.SerializeToElement("""[9007199254740993,"+09007199254740994",-9223372036854775808,9223372036854775807]""");
        Add("55", "is_active", "bool", "CheckBox", "有效|1,无效|0", true);
        Add("56", "archived", "bool", "Text", "", false);
        Add("57", "enabled_flag", "bool", "Text", "", false);
        Add("58", "approved_flag", "bool", "Text", "", false);
        Add("59", "text_choice", "string", "ConstList", "原百分号|A%,原下划线| B_ ", true);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "59").Extra["queryDefaultValue"] =
            JsonSerializer.SerializeToElement("""["A%"," B_ "]""");
        Add("60", "clock_choice", "time", "time", "开始|08:05:00.000001,完成|17:30", true);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "60").Extra["queryDefaultValue"] =
            JsonSerializer.SerializeToElement("""["08:05:00.000001","17:30"]""");
        SetPageControl("56", "ConstList", "已归档|true,未归档|false");
        SetPageControl("57", "ConstDownList", "停用|0,启用|1");
        SetPageControl("58", "CheckBox", "");
        if (storage == 1) RedundantMultiNameCacheTests.Published(catalog);
        else
            foreach (var record in catalog.ConfigTables.Cast<Metarill.Core.Metadata.MetadataRecord>()
                         .Concat(catalog.ConfigColumns).Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))
                record.YzProjectId = catalog.YzProjectId;

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-scalar-checkbox-filter");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var fixture = Path.Combine(directory, "fixture");
        var generated = Path.Combine(fixture, "generated");
        try
        {
            var package = new ApplicationPackager().Create(catalog, Path.Combine(directory, "application"), rootNamespace,
                NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            new CSharpGenerator().Generate(catalog, generated, rootNamespace);
            var vue = await File.ReadAllTextAsync(Path.Combine(generated, $"frontend/pages/yzp/{tableName}-list-101.vue"));
            Assert.Contains("multiple v-model='filters.eventTime' :localdata='eventTimeRange'", vue);
            Assert.Contains("multiple v-model='filters.batchCode' :localdata='batchCodeRange'", vue);
            var referenceIds = new[] { "9007199254740993", "9007199254740994", "-9223372036854775808", "9223372036854775807" };
            Assert.Contains($"this.filters.referenceNo={JsonSerializer.Serialize(referenceIds)};", vue);
            var textChoices = new[] { "A%", " B_ " };
            Assert.Contains($"this.filters.textChoice={JsonSerializer.Serialize(textChoices)};", vue);
            var eventTimes = new[] { "2024-02-01 09:30:00", "2024-02-03 10:30:00", "2024-02-09 14:00:00" };
            Assert.Contains($"this.filters.eventTime={JsonSerializer.Serialize(eventTimes)};", vue);
            var clockChoices = new[] { "08:05:00.000001", "17:30" };
            Assert.Contains($"this.filters.clockChoice={JsonSerializer.Serialize(clockChoices)};", vue);
            Assert.Contains("type='daterange' v-model='filters.eventRange'", vue);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(fixture);
            var service = assembly.GetType($"{rootNamespace}.Generated.Services.{entityName}Service", true)!;
            var actor = new RuntimeActor(1, "离线多选筛选", false, catalog.YzProjectId, "5");
            var request = new PageRequest
            {
                ParentId = "71",
                Filters = new()
                {
                    ["eventTime"] = JsonSerializer.SerializeToElement(eventTimes),
                    ["clockChoice"] = JsonSerializer.SerializeToElement(clockChoices),
                    ["eventRange"] = JsonSerializer.SerializeToElement(new[] { "2024-02-01", "2024-02-29" }),
                    ["batchCode"] = JsonSerializer.SerializeToElement("a%"),
                    ["textChoice"] = JsonSerializer.SerializeToElement(textChoices),
                    ["referenceNo"] = JsonSerializer.SerializeToElement(referenceIds),
                    ["isActive"] = JsonSerializer.SerializeToElement(new[] { "1" }),
                    ["archived"] = JsonSerializer.SerializeToElement(0),
                    ["enabledFlag"] = JsonSerializer.SerializeToElement("0"),
                    ["approvedFlag"] = JsonSerializer.SerializeToElement(1)
                }
            };

            if (storage == 0)
            {
                var method = service.GetMethod("ReadFilters101", BindingFlags.NonPublic | BindingFlags.Static)!;
                var filters = Assert.IsType<List<FixedReadFilter>>(method.Invoke(null, [request, actor]));
                var events = Assert.Single(filters, filter => filter.Field == "event_time");
                Assert.Equal(FixedReadComparison.In, events.Comparison);
                Assert.Equal(new DateTime(2024, 2, 3, 10, 30, 0), Assert.IsType<DateTime>(Assert.IsType<object[]>(events.Value)[1]));
                var clocks = Assert.Single(filters, filter => filter.Field == "clock_choice");
                Assert.Equal(FixedReadComparison.In, clocks.Comparison);
                Assert.Equal(new[] { new TimeSpan(8, 5, 0).Add(TimeSpan.FromTicks(10)), new TimeSpan(17, 30, 0) },
                    Assert.IsType<object[]>(clocks.Value).Select(value => Assert.IsType<TimeSpan>(value)));
                Assert.Equal(FixedReadComparison.Equal, Assert.Single(filters, filter => filter.Field == "batch_code").Comparison);
                var textFilter = Assert.Single(filters, filter => filter.Field == "text_choice");
                Assert.Equal(FixedReadComparison.In, textFilter.Comparison);
                Assert.Equal(textChoices, Assert.IsType<object[]>(textFilter.Value).Select(value => Assert.IsType<string>(value)));
                Assert.False(Assert.IsType<bool>(Assert.Single(filters, filter => filter.Field == "archived").Value));
                Assert.False(Assert.IsType<bool>(Assert.Single(filters, filter => filter.Field == "enabled_flag").Value));
                Assert.True(Assert.IsType<bool>(Assert.Single(filters, filter => filter.Field == "approved_flag").Value));
                var active = Assert.Single(filters, filter => filter.Field == "is_active");
                Assert.Equal(FixedReadComparison.In, active.Comparison);
                Assert.True(Assert.IsType<bool>(Assert.Single(Assert.IsType<object[]>(active.Value))));
                var references = Assert.Single(filters, filter => filter.Field == "reference_no");
                Assert.Equal(FixedReadComparison.In, references.Comparison);
                Assert.Equal(new[] { 9007199254740993L, 9007199254740994L, long.MinValue, long.MaxValue },
                    Assert.IsType<object[]>(references.Value).Select(value => Assert.IsType<long>(value)));
                Assert.Contains(filters, filter => filter.Field == "event_range" && filter.Comparison == FixedReadComparison.GreaterOrEqual);
                Assert.Contains(filters, filter => filter.Field == "event_range" && filter.Comparison == FixedReadComparison.Less);
                request.Filters["eventTime"] = JsonSerializer.SerializeToElement(Array.Empty<string>());
                Assert.DoesNotContain(Assert.IsType<List<FixedReadFilter>>(method.Invoke(null, [request, actor])),
                    filter => filter.Field == "event_time");
            }
            else
            {
                using var orm = new FreeSqlBuilder().UseConnectionFactory(DataType.MySql,
                    () => throw new InvalidOperationException("离线筛选验证禁止建立数据库连接。")).UseAutoSyncStructure(false).Build();
                using var session = new DatabaseSession(new()
                    { Provider = "mysql", ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Database=offline;User ID=unused" }, orm);
                var mapper = Activator.CreateInstance(assembly.GetType($"{rootNamespace}.Generated.Mappers.{entityName}Mapper", true)!, session)!;
                var instance = Activator.CreateInstance(service, session, mapper, new SnowflakeIdGenerator(841),
                    Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>())!;
                var selection = service.GetMethod("Query101", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(instance, [request, actor]);
                var sql = (string)typeof(ScalarCheckboxFilterGenerationTests).GetMethod(nameof(Sql), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(assembly.GetType($"{rootNamespace}.Generated.Entities.{entityName}", true)!).Invoke(null, [selection])!;
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(sql, @"(?i)`event_time`\s*\)*\s*IN\s*\("), sql);
                foreach (var time in eventTimes) Assert.Contains(time, sql);
                Assert.Matches(@"(?i)`clock_choice`\s*\)*\s*IN\s*\(", sql);
                Assert.DoesNotContain("`event_time` >=", sql);
                Assert.Contains("`event_range` >=", sql);
                Assert.Contains("`event_range` <", sql);
                Assert.Contains("`batch_code` =", sql);
                Assert.Matches(@"(?i)`text_choice`\s*\)*\s*IN\s*\(", sql);
                foreach (var value in textChoices) Assert.Contains(value, sql);
                Assert.Contains("`archived` =", sql);
                Assert.Contains("`enabled_flag` =", sql);
                Assert.Contains("`approved_flag` =", sql);
                Assert.Matches(@"(?i)`reference_no`\s*\)*\s*IN\s*\(", sql);
                foreach (var id in referenceIds) Assert.Contains(id, sql);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }

        void SetPageControl(string id, string kind, string options)
        {
            var field = catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == id);
            field.Extra["controlKind"] = JsonSerializer.SerializeToElement(kind);
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(options);
        }

        void Add(string id, string name, string type, string kind, string choices, bool checkbox)
        {
            var column = new Metarill.Core.Metadata.ColumnMetadata
            {
                Id = id, ConfigTableId = "1", ColumnName = name, Name = name, LogicalType = type,
                ControlKind = kind, ControlDetail = choices
            };
            if (checkbox) column.Extra["filterControlKind"] = JsonSerializer.SerializeToElement("CheckBox");
            catalog.ConfigColumns.Add(column);
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "10" + id, ConfigPageId = "101", ConfigColumnId = id, IsShow = 1, IsEdit = 1,
                Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) }
            });
        }
    }

    /// <summary>只翻译生成查询，不执行数据库命令。</summary>
    private static string Sql<TEntity>(object query) where TEntity : class => ((ISelect<TEntity>)query).ToSql();
}
