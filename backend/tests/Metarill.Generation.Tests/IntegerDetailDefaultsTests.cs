using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>使用真实生成的 Vue 和 Service 验证整数默认值，数据库写入由离线替身承接。</summary>
public sealed class IntegerDetailDefaultsTests
{
    [Fact]
    public async Task Original_detail_uses_canonical_integer_defaults_in_the_add_request()
    {
        var catalog=Catalog(pageDefaults:true);
        var model=GenerationModel.Create(catalog,"Example.IntegerDefaults");
        var source=Assert.Single(model.Tables);
        var detail=OriginalUniappDetailRenderer.Render(model,source,Assert.Single(source.Pages),[]);
        await OriginalUniappDetailTests.Probe(detail,"integer-defaults");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Generated_create_uses_exact_table_defaults_when_integer_fields_are_omitted(int redundant)
    {
        const string ns="Example.GuardContract";
        var catalog=Catalog(pageDefaults:false);
        catalog.ConfigTables.Single().IsRongyu=redundant;
        var columns=MySqlSchemaPlanner.Compile(catalog,"offline").Tables.Single().Columns;
        Assert.Equal("10",columns.Single(column=>column.Name=="rank_no").DefaultSql);
        Assert.Equal("-2147483648",columns.Single(column=>column.Name=="batch_no").DefaultSql);
        Assert.Equal("-9223372036854775808",columns.Single(column=>column.Name=="serial_no").DefaultSql);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-integer-detail-defaults");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run=new GeneratedMutationGuardRun(assembly);
            var service=run.Service([]);
            const RecordMutationOperation operation=RecordMutationOperation.Create;
            var created=await run.Invoke(service,operation,run.Request(operation,"""{"name":"省略整数"}"""));
            var row=JsonSerializer.SerializeToElement(created,JsonDefaults.Options);
            Assert.Equal(10,row.GetProperty("rankNo").GetInt32());
            Assert.Equal(int.MinValue,row.GetProperty("batchNo").GetInt32());
            Assert.Equal("-9223372036854775808",row.GetProperty("serialNo").GetString());

            var cleared=await run.Invoke(service,operation,run.Request(operation,
                """{"name":"明确清空","rankNo":null,"batchNo":0,"serialNo":null}"""));
            row=JsonSerializer.SerializeToElement(cleared,JsonDefaults.Options);
            Assert.Equal(JsonValueKind.Null,row.GetProperty("rankNo").ValueKind);
            Assert.Equal(0,row.GetProperty("batchNo").GetInt32());
            Assert.Equal(JsonValueKind.Null,row.GetProperty("serialNo").ValueKind);
            Assert.Equal(2,run.Trace.Count(step=>step=="write:Insert"));
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    [Theory]
    [InlineData("rank_no","2147483648")]
    [InlineData("rank_no","42.00000000000000000000000000001")]
    [InlineData("serial_no","9223372036854775808")]
    public void Original_detail_rejects_non_integer_or_out_of_range_defaults_before_rendering(string field,string invalid)
    {
        var catalog=Catalog(pageDefaults:true);
        var column=catalog.ConfigColumns.Single(column=>column.ColumnName==field);
        catalog.ConfigPageColumns.Single(mapping=>mapping.ConfigColumnId==column.Id).Extra["defaultValue"]=
            JsonSerializer.SerializeToElement(invalid);
        var model=GenerationModel.Create(catalog,"Example.InvalidIntegerDefault");
        var table=Assert.Single(model.Tables);
        var error=Assert.Throws<InvalidOperationException>(()=>OriginalUniappDetailRenderer.Render(model,table,Assert.Single(table.Pages),[]));
        Assert.Contains(field,error.Message);
    }

    /// <summary>页面默认值覆盖和字段默认值使用不同配置，分别走原表单及省略请求入口。</summary>
    private static MetadataCatalog Catalog(bool pageDefaults)
    {
        var catalog=GeneratorTests.Catalog();
        catalog.ConfigPages.Single().IsNew=1;
        foreach(var key in catalog.ConfigColumns.Where(column=>column.LogicalType=="id"))
            key.LogicalType="int64";
        foreach(var (id,name,type,pageValue,tableValue) in new[]
        {
            ("16","rank_no","int32","-0010","+00010"),
            ("17","batch_no","int32","4.2e1","-0002147483648"),
            ("18","serial_no","int64","+09007199254740993","-09223372036854775808")
        })
        {
            catalog.ConfigColumns.Add(new(){Id=id,ConfigTableId="1",ColumnName=name,Name=name,
                LogicalType=type,ControlKind="Text",DefaultValue=pageDefaults?"":tableValue});
            var field=new PageColumnMetadata{Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsShow=1,IsEdit=1};
            if(pageDefaults)field.Extra["defaultValue"]=JsonSerializer.SerializeToElement(pageValue);
            catalog.ConfigPageColumns.Add(field);
        }
        return catalog;
    }
}
