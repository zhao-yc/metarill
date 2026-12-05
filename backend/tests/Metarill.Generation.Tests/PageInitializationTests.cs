using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class PageInitializationTests
{
    /// <summary>覆盖匹配和新增使用同一首列值，重复导入更新同一行，其它初始值仅在新增时执行。</summary>
    [Theory]
    [InlineData("初始键")]
    [InlineData("\u00a0")]
    public async Task Overwrite_matches_the_same_initialized_first_key_that_create_persists(string initialKey)
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        page.IsImport = 1;
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "12").Extra["initValue"] =
            JsonSerializer.SerializeToElement(initialKey);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").Extra["initValue"] =
            JsonSerializer.SerializeToElement("仅新增");
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-initialized-overwrite");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            await File.WriteAllTextAsync(Path.Combine(directory, "Directory.Build.props"),
                "<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly) { FilterSeededLists = true };
            var service = run.Service([]);
            var operation = Metarill.Core.Persistence.RecordMutationOperation.Import;
            var request = run.Request(operation, """{"requestJson":[{"名称":"表格键","备注":"本次备注"}]}""");

            // 库内只有与 Excel 原值同名的干扰行，必须走新增。
            run.SeedRow = row =>
            {
                row.GetType().GetProperty("Id")!.SetValue(row, 1L);
                row.GetType().GetProperty("YzProjectId")!.SetValue(row, 100L);
                row.GetType().GetProperty("Name")!.SetValue(row, "表格键");
            };
            await run.Invoke(service, operation, request);
            Assert.Contains("read:ForUpdate", run.Trace);
            Assert.Contains("commit", run.Trace);
            Assert.Equal("write:Insert", Assert.Single(run.Trace, item => item.StartsWith("write:", StringComparison.Ordinal)));
            var inserted = run.LastWrittenEntity;
            Assert.NotNull(inserted);
            Assert.Equal(initialKey, Property(inserted, "Name"));
            Assert.Equal("仅新增", Property(inserted, "Remark"));
            Assert.NotEqual(1L, Property(inserted, "Id"));

            // 按真实写入实体作为下一次查询的已提交数据，核对同一 ID 更新。
            run.SeedRow = row =>
            {
                foreach (var property in inserted.GetType().GetProperties())
                    property.SetValue(row, property.GetValue(inserted));
            };
            await AssertUpdatesSameRecord(request, "本次备注");
            await AssertUpdatesSameRecord(run.Request(operation, """{"requestJson":[{"备注":"首列省略"}]}"""), "首列省略");

            async Task AssertUpdatesSameRecord(object? import, string remark)
            {
                run.Trace.Clear();
                await run.Invoke(service, operation, import);
                Assert.Contains("read:ForUpdate", run.Trace);
                Assert.Contains("commit", run.Trace);
                Assert.Equal("write:Update", Assert.Single(run.Trace, item => item.StartsWith("write:", StringComparison.Ordinal)));
                var written = run.LastWrittenEntity;
                Assert.NotNull(written);
                Assert.Equal(Property(inserted, "Id"), Property(written, "Id"));
                Assert.Equal(initialKey, Property(written, "Name"));
                Assert.Equal(remark, Property(written, "Remark"));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }

        static object? Property(object row, string name) => row.GetType().GetProperty(name)!.GetValue(row);
    }

    /// <summary>原 Java 的空白规则决定是否应用页面初始值，新增和追加导入保留相同字节。</summary>
    [Theory]
    [InlineData("\u202f", "\u202f")]
    [InlineData("\u001c", "本次备注")]
    public async Task Original_blank_rule_controls_page_initial_values_on_create_and_append(string initial, string expected)
    {
        var catalog=GeneratorTests.Catalog();
        var page=catalog.ConfigPages.Single();
        page.IsImport=1;
        page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OnlyNew");
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="13").Extra["initValue"]=JsonSerializer.SerializeToElement(initial);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-legacy-blank-initial");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.GuardContract");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run=new GeneratedMutationGuardRun(assembly);
            var service=run.Service([]);
            var create=Metarill.Core.Persistence.RecordMutationOperation.Create;
            var import=Metarill.Core.Persistence.RecordMutationOperation.Import;
            await Check(create,"""{"name":"直接新增","remark":"本次备注"}""");
            await Check(import,"""{"requestJson":[{"名称":"追加导入","备注":"本次备注"}]}""");

            async Task Check(Metarill.Core.Persistence.RecordMutationOperation operation,string payload)
            {
                run.Trace.Clear();
                await run.Invoke(service,operation,run.Request(operation,payload));
                Assert.Contains("write:Insert",run.Trace);
                var written=run.LastWrittenEntity;
                Assert.NotNull(written);
                Assert.Equal(expected,written.GetType().GetProperty("Remark")!.GetValue(written));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>项目和账号初始值采用实际认证值，新增与追加导入均在写入前校验物理容量。</summary>
    [Fact]
    public async Task Account_initializers_validate_actual_identity_on_generated_create_and_import()
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigPages[0].IsImport = 1;
        Add("91", "owner_display", "string", "varchar", "4", "current_yz_manager_id");
        Add("92", "project_display", "string", "varchar", "3", "current_yz_project_id");
        Add("93", "store_code", "int32", "int", "", "current_store_id");
        var boundary = Path.Combine(Path.GetTempPath(), "mait");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            var create = Metarill.Core.Persistence.RecordMutationOperation.Create;
            var import = Metarill.Core.Persistence.RecordMutationOperation.Import;
            var createRequest = run.Request(create, """{"name":"客户","ownerDisplay":"覆盖"}""");
            var importRequest = run.Request(import, """{"requestJson":[{"名称":"客户一"},{"名称":"客户二"}]}""");
            var actor = run.Actor with { StoreId = 17L };
            foreach (var (badActor, field, privateNumber) in new[]
            {
                (actor with { AccountId = 9007199254740993L }, "owner_display", "9007199254740993"),
                (actor with { ProjectId = "1234" }, "project_display", "1234"),
                (actor with { StoreId = 2147483648L }, "store_code", "2147483648")
            })
            {
                run.Actor = badActor;
                foreach (var (operation, request) in new[] { (create, createRequest), (import, importRequest) })
                {
                    run.Trace.Clear();
                    var error = await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(
                        () => run.Invoke(service, operation, request));
                    Assert.Contains(field, error.Message);
                    Assert.DoesNotContain(privateNumber, error.Message);
                    Assert.Contains("rollback", run.Trace);
                    Assert.DoesNotContain("write:Insert", run.Trace);
                    Assert.DoesNotContain("commit", run.Trace);
                }
            }
            run.Trace.Clear();
            run.Actor = actor;
            var createTask = (Task)service.GetType().GetMethod("Create101Async")!
                .Invoke(service, [createRequest, null, run.Actor, CancellationToken.None])!;
            await createTask;
            var result = createTask.GetType().GetProperty("Result")!.GetValue(createTask)!;
            Assert.Equal("8015", result.GetType().GetProperty("OwnerDisplay")!.GetValue(result));
            Assert.Equal("100", result.GetType().GetProperty("ProjectDisplay")!.GetValue(result));
            Assert.Equal(17, result.GetType().GetProperty("StoreCode")!.GetValue(result));
            await run.Invoke(service, import, importRequest);
            Assert.Equal(3, run.Trace.Count(item => item == "write:Insert"));
            Assert.Equal(2, run.Trace.Count(item => item == "commit"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }

        void Add(string id, string name, string logical, string physical, string length, string initializer)
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = id, ConfigTableId = "1", ColumnName = name, LogicalType = logical, ColumnType = physical,
                Name = name, ColumnLength = length
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "1" + id, ConfigPageId = "101", ConfigColumnId = id, IsShow = 1, IsEdit = 1,
                Extra = new() { ["initValue"] = JsonSerializer.SerializeToElement(initializer) }
            });
        }
    }

    /// <summary>普通 JSON 初始值拒绝坏文档，合法文档作为原文本传入实际生成的新增服务。</summary>
    [Fact]
    public async Task Json_initializers_are_validated_before_publish_and_preserved_at_create()
    {
        const string value = " { \"title\": \"草稿\", \"levels\": [9007199254740993,null], \"active\": true } ";
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "config_json", LogicalType = "json", ColumnType = "json",
            ControlKind = "TextArea"
        });
        var field = new PageColumnMetadata { Id = "116", ConfigPageId = "101", ConfigColumnId = "16", IsEdit = 1, IsShow = 1 };
        catalog.ConfigPageColumns.Add(field);
        var boundary = Path.Combine(Path.GetTempPath(), "mjinit");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var output = Path.Combine(directory, "generated");
        try
        {
            foreach (var invalid in new[] { "{bad}", "[1,]", "{\"score\":1e999}", "\"\\uD800\"",
                new string('[', 101) + new string(']', 101) })
            {
                field.Extra["initValue"] = JsonSerializer.SerializeToElement(invalid);
                Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog, output, "Example.GuardContract"));
                Assert.False(Directory.Exists(output));
            }

            var deep = new string('[', 100) + new string(']', 100);
            var metadataColumn = catalog.ConfigColumns.Single(column => column.Id == "16");
            Assert.Equal(deep, MetadataPageInitialValue.Parse(metadataColumn, deep));
            Assert.Equal("null", MetadataPageInitialValue.Parse(metadataColumn, "null"));
            field.Extra["initValue"] = JsonSerializer.SerializeToElement(value);
            new CSharpGenerator().Generate(catalog, output, "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            var request = run.Request(Metarill.Core.Persistence.RecordMutationOperation.Create,
                """{"name":"测试","configJson":"null"}""");
            var operation = (Task)service.GetType().GetMethod("Create101Async")!
                .Invoke(service, [request, null, run.Actor, CancellationToken.None])!;
            await operation;
            var result = operation.GetType().GetProperty("Result")!.GetValue(operation)!;
            Assert.Equal(value, result.GetType().GetProperty("ConfigJson")!.GetValue(result));
            Assert.Equal(1, run.Trace.Count(item => item == "write:Insert"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>发布以 VARCHAR 的字符数和 TEXT 的编码字节数校验文本初始值。</summary>
    [Theory]
    [InlineData("2", "甲😀乙", "甲😀")]
    [InlineData("", "a", "b")]
    [InlineData("text", "汉", "甲")]
    public async Task Text_initializers_require_the_physical_column_capacity(string length, string invalid, string valid)
    {
        if (length == "")
        {
            invalid = new string(invalid[0], 256);
            valid = new string(valid[0], 255);
        }
        if (length == "text")
        {
            invalid = new string(invalid[0], 21846);
            valid = new string(valid[0], 21845);
        }
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "caption", LogicalType = "string",
            ColumnType = "varchar", ColumnLength = length
        });
        var field = new PageColumnMetadata { Id = "116", ConfigPageId = "101", ConfigColumnId = "16", IsEdit = 1 };
        catalog.ConfigPageColumns.Add(field);
        var boundary = Path.Combine(Path.GetTempPath(), "mtxt");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            field.Extra["initValue"] = JsonSerializer.SerializeToElement(invalid);
            var error = Record.Exception(() => new CSharpGenerator().Generate(catalog, output, "Example.TextInitializers"));
            Assert.True(error is InvalidOperationException, error?.ToString() ?? "超长文本初始值被生成器接受。");
            Assert.False(Directory.Exists(output));

            field.Extra["initValue"] = JsonSerializer.SerializeToElement(valid);
            new CSharpGenerator().Generate(catalog, output, "Example.TextInitializers");
            var source = await File.ReadAllTextAsync(Path.Combine(output, "Services/CustomerService.g.cs"));
            Assert.Contains($"entity.Caption = {JsonSerializer.Serialize(valid)};", source);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>发布拒绝数据库会舍入或溢出的 DECIMAL 初始值，合法小数仍生成精确常量。</summary>
    [Theory]
    [InlineData(4, 2, "123.45", "-99.9900")]
    [InlineData(5, 2, "99.999", "99.9900")]
    [InlineData(3, 3, "1", "0.9990")]
    public async Task Decimal_initializers_compile_only_when_the_physical_column_can_store_them(
        int precision, int scale, string invalid, string valid)
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "amount", LogicalType = "decimal", ColumnType = "decimal",
            Precision = precision, Scale = scale
        });
        var field = new PageColumnMetadata { Id = "116", ConfigPageId = "101", ConfigColumnId = "16", IsEdit = 1 };
        catalog.ConfigPageColumns.Add(field);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-decimal-init");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            field.Extra["initValue"] = JsonSerializer.SerializeToElement(invalid);
            Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog, output, "Example.DecimalInitializers"));
            Assert.False(Directory.Exists(output));

            field.Extra["initValue"] = JsonSerializer.SerializeToElement(valid);
            new CSharpGenerator().Generate(catalog, output, "Example.DecimalInitializers");
            var source = await File.ReadAllTextAsync(Path.Combine(output, "Services/CustomerService.g.cs"));
            Assert.Contains($"entity.Amount = {valid}m;", source);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }

    /// <summary>新建接入账号、固定值和业务日期，更新与复制沿用原字段规则；实际生成项目能编译。</summary>
    [Fact]
    public async Task Page_initializers_run_only_on_create_before_business_rules()
    {
        var catalog=GeneratorTests.Catalog();
        catalog.ConfigPages[0].IsCopy=catalog.ConfigPages[0].IsImport=1;
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="13").Extra["initValue"]=JsonSerializer.SerializeToElement("初始备注");
        Add("16","owner_id","int64","current_yz_manager_id");
        Add("17","store_id","int64","current_store_id");
        Add("18","booked_at","date","today");
        Add("19","flag","bool","0");
        Add("20","scheduled_at","datetime","2024-02-29 12:34:56.123","datetime(3)");
        Add("21","elapsed_time","time","-30:12:56.123456","time(6)");
        Add("22","large_count","int64","9007199254740993");
        Add("23","order_amount","decimal","123.45");
        Add("24","coefficient","double","0.125");
        var model=GenerationModel.Create(catalog,"Example.FormInitializers");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-page-init");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);
            var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/CustomerService.g.cs"));
            Assert.Contains("entity.Remark = ",code);
            Assert.Contains("entity.OwnerId = long.Parse(global::Metarill.Core.Security.AccountConditionVariables.Require(actor, \"current_yz_manager_id\")",code);
            Assert.Contains("entity.StoreId = long.Parse(global::Metarill.Core.Security.AccountConditionVariables.Require(actor, \"current_store_id\")",code);
            Assert.Contains("entity.BookedAt = BusinessCalendar.Now.Date;",code);
            Assert.Contains("entity.Flag = false;",code);
            Assert.Contains($"entity.ScheduledAt = new DateTime({new DateTime(2024,2,29,12,34,56,123).Ticks}L, DateTimeKind.Unspecified);",code);
            Assert.Contains("entity.ElapsedTime = global::Metarill.Core.Contracts.SqlTimeValue.ParseText(\"-30:12:56.123456\");",code);
            Assert.Contains("entity.LargeCount = 9007199254740993L;",code);
            Assert.Contains("entity.OrderAmount = 123.45m;",code);
            Assert.Contains("entity.Coefficient = JsonSerializer.Deserialize<double?>(\"0.125\", JsonOptions);",code);
            Assert.Equal(1,code.Split("entity.BookedAt = BusinessCalendar.Now.Date;",StringSplitOptions.None).Length-1);
            Assert.True(code.IndexOf("entity.BookedAt = BusinessCalendar.Now.Date;",StringComparison.Ordinal)<code.IndexOf("BeforeSave(entity, actor, true, submitted);",StringComparison.Ordinal));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            Assert.NotNull(assembly.GetType(model.Namespace+".Generated.Services.CustomerService",true));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
        void Add(string id,string name,string type,string definition,string physical="")
        {
            catalog.ConfigColumns.Add(new(){Id=id,ConfigTableId="1",ColumnName=name,LogicalType=type,ColumnType=physical});
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsEdit=1,Extra=new(){["initValue"]=JsonSerializer.SerializeToElement(definition)}});
        }
    }

    /// <summary>生成服务区分纯空白文本默认值、声明为空和请求显式 null，隐藏列也应用默认。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whitespace_column_defaults_survive_generated_create(bool explicitEmpty)
    {
        const string storedDefault = " \t ";
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "13").DefaultValue = storedDefault;
        catalog.ConfigColumns.Add(new()
        {
            Id = "901", ConfigTableId = "1", ColumnName = "internal_note", LogicalType = "string", DefaultValue = storedDefault
        });
        catalog.ConfigColumns.Add(new()
        {
            Id = "902", ConfigTableId = "1", ColumnName = "optional_note", LogicalType = "string", DefaultValue = "",
            IsEmptyStringDefault = explicitEmpty ? 1 : 0
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "903", ConfigPageId = "101", ConfigColumnId = "902", IsEdit = 1, IsShow = 1
        });
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-whitespace-default");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, "Example.GuardContract");
            await File.WriteAllTextAsync(Path.Combine(directory, "Directory.Build.props"),
                "<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            var omitted = explicitEmpty ? "" : null;
            foreach (var (json, expected, optional) in new (string, string?, string?)[]
            {
                ("{\"name\":\"省略\"}", storedDefault, omitted),
                ("{\"name\":\"显式空\",\"remark\":null,\"optionalNote\":null}", null, null),
                ("{\"name\":\"显式文本\",\"remark\":\"保留\",\"optionalNote\":\"填写\"}", "保留", "填写")
            })
            {
                var request = run.Request(Metarill.Core.Persistence.RecordMutationOperation.Create, json);
                var operation = (Task)service.GetType().GetMethod("Create101Async")!
                    .Invoke(service, [request, null, run.Actor, CancellationToken.None])!;
                await operation;
                var result = operation.GetType().GetProperty("Result")!.GetValue(operation)!;
                Assert.Equal(expected, result.GetType().GetProperty("Remark")!.GetValue(result));
                Assert.Equal(optional, result.GetType().GetProperty("OptionalNote")!.GetValue(result));
            }
            var source = await File.ReadAllTextAsync(Path.Combine(output, "Services/CustomerService.g.cs"));
            Assert.Contains($"entity.InternalNote = {JsonSerializer.Serialize(storedDefault)};", source);
            Assert.Equal(3, run.Trace.Count(item => item == "write:Insert"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>反查恢复的日期默认和原配置的日期时间都进入实际生成服务，显式 null 单独处理。</summary>
    [Fact]
    public async Task Calendar_literals_reach_generated_create_and_original_detail()
    {
        var physical = new Metarill.Data.Schema.DatabaseSchema("temporal_test", [new("customer",
        [
            new("id", "bigint", false, true),
            new("starts_on", "date", true, DefaultSql: "2024-02-29"),
            new("starts_at", "datetime(6)", true, DefaultSql: "2026-11-24 12:34:56.123456")
        ])]);
        var imported = Metarill.Data.Schema.SchemaImportDraftCompiler.Compile(new(new("mysql", physical, "read-only"), []), "100");
        Assert.True(imported.ColumnsAndIndexesRepresentable, string.Join("、", imported.Issues.Select(issue => issue.Message)));
        var catalog = GeneratorTests.Catalog();
        var columns = imported.LogicalMetadata.ConfigColumns.Where(column => column.ColumnName != "id").ToArray();
        for (var index = 0; index < columns.Length; index++)
        {
            var column = columns[index];
            column.Id = "90" + index;
            column.ConfigTableId = "1";
            column.ControlKind = column.LogicalType == "date" ? "date" : "date_time";
            catalog.ConfigColumns.Add(column);
            catalog.ConfigPageColumns.Add(new() { Id = "101" + column.Id, ConfigPageId = "101", ConfigColumnId = column.Id });
        }
        // 原字段配置允许空格分隔的日历时间，生成端与导入后的 ISO 表达都应无损。
        catalog.ConfigColumns.Add(new() { Id = "902", ConfigTableId = "1", ColumnName = "manual_at",
            LogicalType = "datetime", ControlKind = "date_time", DefaultValue = "2026-11-24 12:34:56.123456" });
        catalog.ConfigPageColumns.Add(new() { Id = "101902", ConfigPageId = "101", ConfigColumnId = "902" });
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-calendar-default");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            var expected = new DateTime(2026, 11, 24, 12, 34, 56).AddTicks(1234560);
            var record = await Create("""{"name":"采用默认值"}""");
            var vo = record.GetType();
            Assert.Equal(new DateTime(2024, 2, 29), vo.GetProperty("StartsOn")!.GetValue(record));
            Assert.Equal(expected, vo.GetProperty("StartsAt")!.GetValue(record));
            Assert.Equal(expected, vo.GetProperty("ManualAt")!.GetValue(record));
            var cleared = await Create("""{"name":"明确清空","startsOn":null,"startsAt":null}""");
            Assert.Null(vo.GetProperty("StartsOn")!.GetValue(cleared));
            Assert.Null(vo.GetProperty("StartsAt")!.GetValue(cleared));

            var detail = Assert.Single(Directory.EnumerateFiles(Path.Combine(output, "frontend/pages/yzp"), "*-detail-101.vue"));
            var vue = await File.ReadAllTextAsync(detail);
            Assert.Contains("startsOn:\"2024-02-29\"", vue);
            Assert.Contains("startsAt:\"2026-11-24T12:34:56.123456\"", vue);
            Assert.Contains("manualAt:\"2026-11-24T12:34:56.123456\"", vue);

            /// <summary>实际运行生成的新增服务，离线替身只替换数据库传输。</summary>
            async Task<object> Create(string json)
            {
                var request = run.Request(Metarill.Core.Persistence.RecordMutationOperation.Create, json);
                var task = (Task)service.GetType().GetMethod("Create101Async")!
                    .Invoke(service, [request, null, run.Actor, CancellationToken.None])!;
                await task;
                return task.GetType().GetProperty("Result")!.GetValue(task)!;
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>发布期拒绝坏初始值或客户端不应覆写的真实主键。</summary>
    [Theory]
    [InlineData("11","10")]
    [InlineData("12","today")]
    public void Bad_initializers_do_not_publish_partial_files(string field,string value)
    {
        var catalog=GeneratorTests.Catalog();
        var setting=catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigColumnId==field);
        if(setting is null){setting=new PageColumnMetadata{Id="1111",ConfigPageId="101",ConfigColumnId=field};catalog.ConfigPageColumns.Add(setting);}
        setting.Extra["initValue"]=JsonSerializer.SerializeToElement(value);
        var target=Path.Combine(Path.GetTempPath(),"metarill-bad-page-init",Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,target,"Example.InvalidInitializers"));
        Assert.False(Directory.Exists(target));
    }

    /// <summary>原新建初始值不得在保存到物理字段时丢失日期或小数秒。</summary>
    [Theory]
    [InlineData("date", "date", "", "2024-02-29 12:34:56")]
    [InlineData("datetime", "datetime(3)", "", "2024-02-29 12:34:56.123456")]
    [InlineData("datetime", "datetime", "", "2024-02-29 12:34:56.1234567")]
    [InlineData("time", "time(3)", "time", "12:34:56.123456")]
    public async Task Temporal_initializers_reject_unrepresentable_literals_before_generation(
        string logical, string physical, string control, string value)
    {
        var catalog=GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",ColumnName="scheduled_at",
            LogicalType=logical,ColumnType=physical,ControlKind=control});
        catalog.ConfigPageColumns.Add(new(){Id="116",ConfigPageId="101",ConfigColumnId="16",IsEdit=1,
            Extra=new(){["initValue"]=JsonSerializer.SerializeToElement(value)}});
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-bad-temporal-init");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,output,"Example.TemporalInitializers"));
            Assert.False(Directory.Exists(output));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output,boundary); }
    }
}
