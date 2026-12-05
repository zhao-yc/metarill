using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>实际生成的原 Web 控制器使用离线持久化，验证清空、缺省及严格 DTO 的边界。</summary>
public sealed class LegacyNumericBlankTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Original_add_and_update_preserve_blank_numeric_inputs_as_explicit_null(int redundant)
    {
        const string ns="Example.GuardContract";
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-original-blank-numbers");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(Catalog(redundant),Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run=new GeneratedMutationGuardRun(assembly);
            run.SeedRow=row=>row.GetType().GetProperty("Amount")!.SetValue(row,23.45m);
            // 模拟数据库读回刚才写入的实体，精确小数与普通属性仍由实际生成服务处理。
            run.SeedMutationResult=_=>{};
            var authorization=new Authorization(run.Actor);
            using var services=new ServiceCollection().AddOptions()
                .Configure<JsonOptions>(options=>JsonDefaults.CopyTo(options.JsonSerializerOptions)).BuildServiceProvider();
            var controller=(ControllerBase)Activator.CreateInstance(
                assembly.GetType(ns+".Generated.Controllers.CustomerPage101Controller",true)!,
                run.Service([]),authorization)!;
            controller.ControllerContext=new ControllerContext
            {
                HttpContext=new DefaultHttpContext{RequestServices=services}
            };

            const string blank=" \t";
            var created=await Call("Add",JsonSerializer.Serialize(new
            {
                name="明确留空",quantity="",sequenceNo=blank,amount="",ratio=" ",remark=blank,readOnlyCount=""
            }));
            foreach(var field in new[]{"quantity","sequenceNo","amount","ratio"})
                Assert.Equal(JsonValueKind.Null,created.GetProperty(field).ValueKind);
            Assert.Equal(blank,created.GetProperty("remark").GetString());
            Assert.Equal(9,created.GetProperty("readOnlyCount").GetInt32());

            var omitted=await Call("Add","""{"name":"省略字段"}""");
            Assert.Equal(12,omitted.GetProperty("quantity").GetInt32());
            Assert.Equal("9007199254740993",omitted.GetProperty("sequenceNo").GetString());
            Assert.Equal(23.45m,omitted.GetProperty("amount").GetDecimal());
            Assert.Equal(1.5,omitted.GetProperty("ratio").GetDouble());

            var updated=await Call("Update","""{"id":"1","quantity":"","sequenceNo":"0","ratio":null,"remark":""}""");
            Assert.Equal(JsonValueKind.Null,updated.GetProperty("quantity").ValueKind);
            Assert.Equal("0",updated.GetProperty("sequenceNo").GetString());
            Assert.Equal(23.45m,updated.GetProperty("amount").GetDecimal());
            Assert.Equal(JsonValueKind.Null,updated.GetProperty("ratio").ValueKind);
            Assert.Equal("",updated.GetProperty("remark").GetString());

            // 原数值输入直接提交文本，32 位整数必须像原 DTO 一样接受首尾空白和显式正号。
            var signed=await Call("Update","""{"id":"1","quantity":" \t+0032 "}""");
            Assert.Equal(32,signed.GetProperty("quantity").GetInt32());
            var minimum=await Call("Update","""{"id":"1","quantity":" -2147483648 "}""");
            Assert.Equal(int.MinValue,minimum.GetProperty("quantity").GetInt32());

            var strict=assembly.GetType(ns+".Generated.DTOs.CustomerPage101CreateRequest",true)!;
            foreach(var field in new[]{"quantity","sequenceNo","amount","ratio"})
                Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize(
                    JsonSerializer.Serialize(new Dictionary<string,string>{{field,"\u00a0"}}),strict,JsonDefaults.Options));
            await Assert.ThrowsAsync<JsonException>(()=>Call("Add","""{"name":"非法数字","quantity":"2.5"}"""));
            await Assert.ThrowsAsync<JsonException>(()=>Call("Add","""{"name":"非法空白","quantity":"\u00a0"}"""));
            await Assert.ThrowsAsync<JsonException>(()=>Call("Add","""{"name":"非 ASCII 空白","quantity":"\u00a032"}"""));
            await Assert.ThrowsAsync<JsonException>(()=>Call("Add","""{"name":"溢出","quantity":" +2147483648 "}"""));
            authorization.Deny=true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Call("Add","""{"name":"无权提交","quantity":""}"""));
            Assert.Equal(5,run.Trace.Count(step=>step is "write:Insert" or "write:Update"));

            async Task<JsonElement> Call(string action,string body)
            {
                var entity=JsonSerializer.Deserialize<JsonElement>(body);
                var task=(Task)controller.GetType().GetMethod(action)!.Invoke(controller,[entity,null,CancellationToken.None])!;
                await task;
                var response=JsonSerializer.SerializeToElement(task.GetType().GetProperty("Result")!.GetValue(task),JsonDefaults.Options);
                Assert.Equal(200,response.GetProperty("code").GetInt32());
                return response.GetProperty("data");
            }
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    private static MetadataCatalog Catalog(int redundant)
    {
        var catalog=GeneratorTests.Catalog();
        catalog.ConfigTables.Single().IsRongyu=redundant;
        catalog.ConfigPages.Single().IsNew=1;
        foreach(var (id,name,type,value,editable) in new[]
        {
            ("16","quantity","int32","12",1),
            ("17","sequence_no","int64","9007199254740993",1),
            ("18","amount","decimal","23.45",1),
            ("19","ratio","double","1.5",1),
            ("20","read_only_count","int32","9",0)
        })
        {
            catalog.ConfigColumns.Add(new(){Id=id,ConfigTableId="1",ColumnName=name,Name=name,
                LogicalType=type,DefaultValue=value,Precision=12,Scale=2});
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsShow=1,IsEdit=editable});
        }
        return catalog;
    }

    private sealed class Authorization(RuntimeActor actor):IRuntimeAuthorization
    {
        internal bool Deny{get;set;}
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)
        {
            Assert.Equal("101",pageId);
            Assert.Contains(operation,new[]{"create","update"});
            if(Deny)throw new UnauthorizedAccessException("测试拒绝写入权限。");
        }
    }
}
