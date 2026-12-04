using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed partial class FrontendPackagerTests
{
    private const string CustomMenuFile="pages/custom/stock.vue", CustomDetailFile="pages/custom/stock_detail.vue";
    private const string CustomHelperFile="common/stock-label.mjs", CustomPageId="9007199254749221";
    private static readonly byte[] StockView=Encoding.UTF8.GetBytes("<template><view>{{ stockLabel }}</view></template>\r\n<script setup>\r\nimport { stockLabel } from '@/common/stock-label.mjs'\r\n</script>\r\n");

    /// <summary>实际打包两种宿主，确认菜单页、无菜单页、原路由参数和发布字节均落入完整包。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Custom_pages_and_declared_sources_are_published_with_original_style(bool management)
    {
        var app=Demo();
        AddStockPages(app);
        app.ConfigMenus.Single(menu => menu.ConfigCustomPageId == CustomPageId).NavigateUrl = "pages/custom/stock?mode=summary#result";
        var source=Path.Combine(root,"business");
        WriteStockSource(source);
        var output=Path.Combine(root,"package");
        var packager=new ApplicationPackager();
        if(management) packager.CreateManagement(app,output,"Example.CustomStock",SourceRoot(),app.YzAdminTypes[0].Id,source);
        else packager.Create(app,output,"Example.CustomStock",SourceRoot(),customFrontendRoot:source);

        Assert.Equal(StockView,File.ReadAllBytes(Path.Combine(output,"frontend",CustomMenuFile)));
        Assert.True(File.Exists(Path.Combine(output,"frontend",CustomDetailFile)));
        Assert.True(File.Exists(Path.Combine(output,"frontend",CustomHelperFile)));
        Assert.False(File.Exists(Path.Combine(output,"frontend","common/unused-private.js")));
        Assert.False(File.Exists(Path.Combine(output,"frontend","metarill-custom-frontend.json")));
        using var routes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output,"frontend","pages.json")));
        var entries=routes.RootElement.GetProperty("pages").EnumerateArray().ToArray();
        var stock=Assert.Single(entries,entry=>entry.GetProperty("path").GetString()=="pages/custom/stock");
        var style=stock.GetProperty("style");
        Assert.Equal("库存手写页",style.GetProperty("navigationBarTitleText").GetString());
        Assert.Equal("default",style.GetProperty("navigationStyle").GetString());
        Assert.True(style.GetProperty("enablePullDownRefresh").GetBoolean());
        Assert.False(style.GetProperty("leftWindow").GetBoolean());
        Assert.False(style.TryGetProperty("topWindow",out _));
        Assert.Contains(entries,entry=>entry.GetProperty("path").GetString()=="pages/custom/stock_detail");
        using var ownership=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output,"frontend",".metarill-frontend.json")));
        Assert.Equal(new[]{CustomHelperFile,CustomMenuFile,CustomDetailFile},ownership.RootElement.GetProperty("customFiles").EnumerateArray().Select(item=>item.GetString()));
        var validation=await VerifyFrontendAsync(Path.Combine(output,"frontend"));
        Assert.True(validation.Code==0,validation.Error);
        Assert.Equal(app.YzProjectId,new LocalGenerationUpdater().InspectTarget(output).ProjectId);
    }

    /// <summary>旧包本机新增手写页面后可经已确认流程合并归属，源码字节始终属于开发者。</summary>
    [Fact]
    public void Local_request_adopts_custom_sources_without_writing_or_deleting_them()
    {
        var app=Demo();
        var target=Path.Combine(root,"target");
        new ApplicationPackager().Create(app,target,"Example.LocalStock",SourceRoot());
        var local=Path.Combine(target,"frontend");
        WriteStockSource(local);
        AddStockPages(app);
        var request=Path.Combine(root,"request.json");
        var planPath=Path.Combine(root,"first-plan.json");
        var candidate=Path.Combine(root,"candidate");
        var published=LocalGenerationUpdater.CreateRequest(app,"generate-project-config");
        File.WriteAllText(request,JsonSerializer.Serialize(published,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var updater=new LocalGenerationUpdater();
        var prepared=updater.PrepareRequest(request,target,candidate,SourceRoot(),planPath);
        var selected=new[]{"generate-project-config","generate-all-page","sync-runtime"};
        var plan=prepared.Plan.CanApply?prepared.Plan:updater.Preview(target,candidate,selected);
        Assert.True(plan.CanApply);
        foreach(var path in new[]{CustomMenuFile,CustomDetailFile,CustomHelperFile})
        {
            var item=Assert.Single(plan.Files,file=>file.Path=="frontend/"+path);
            Assert.Equal("preserve",item.Action);
        }
        var localPage=Path.Combine(local,CustomMenuFile);
        File.WriteAllText(localPage,"开发者在预览后更新源码");
        Assert.Throws<InvalidOperationException>(()=>updater.Apply(plan,plan.PlanSha256));
        File.WriteAllBytes(localPage,StockView);
        updater.Apply(plan,plan.PlanSha256);
        Assert.Equal(StockView,File.ReadAllBytes(localPage));
        Assert.Equal(app.YzProjectId,updater.InspectTarget(target).ProjectId);
        Assert.All(updater.Preview(target,candidate,selected).Files,item=>Assert.Equal("preserve",item.Action));

        app.ConfigMenus.RemoveAll(menu=>menu.ConfigCustomPageId==CustomPageId);
        app.ConfigCustomPages.RemoveAll(page=>page.Id==CustomPageId);
        var next=LocalGenerationUpdater.CreateRequest(app,"generate-project-config");
        File.WriteAllText(request,JsonSerializer.Serialize(next,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var nextCandidate=Path.Combine(root,"next-candidate");
        var removal=updater.PrepareRequest(request,target,nextCandidate,SourceRoot(),Path.Combine(root,"next-plan.json"));
        var removePlan=removal.Plan.CanApply?removal.Plan:updater.Preview(target,nextCandidate,selected);
        updater.Apply(removePlan,removePlan.PlanSha256);
        Assert.Equal(StockView,File.ReadAllBytes(localPage));
        var routes=File.ReadAllText(Path.Combine(local,"pages.json"));
        Assert.DoesNotContain("\"path\": \"pages/custom/stock\"",routes);
    }

    /// <summary>归属、缺失的文件或依赖与固定资源冲突均拒绝发布，失败的输出没有留下可运行的半包。</summary>
    [Theory]
    [InlineData("no-root","缺少手写前端源码")]
    [InlineData("cross-admin","自定义菜单目标")]
    [InlineData("other-route","自定义菜单目标")]
    [InlineData("missing-import","缺少前端依赖")]
    [InlineData("fixed-resource","不能覆盖固定")]
    [InlineData("traversal","依赖路径无效")]
    public void Custom_invalid_publication_does_not_leave_an_output(string change,string reason)
    {
        var catalog=Demo();
        AddStockPages(catalog);
        var source=Path.Combine(root,"custom");
        WriteStockSource(source);
        if(change=="cross-admin")
        {
            catalog.YzAdminTypes.Add(new(){Id="42",YzProjectId=catalog.YzProjectId,Name="另一个后台"});
            catalog.ConfigCustomPages[0].YzAdminTypeId="42";
        }
        if (change == "other-route")
            catalog.ConfigMenus.Single(menu => menu.ConfigCustomPageId == CustomPageId).NavigateUrl = "pages/custom/other?mode=summary";
        var declares=Path.Combine(source,"metarill-custom-frontend.json");
        if(change=="missing-import") File.WriteAllText(declares,"[]");
        if(change=="fixed-resource") File.WriteAllText(declares,"[\"common/utils.js\"]");
        if(change=="traversal") File.WriteAllText(declares,"[\"common/../private.js\"]");
        var output=Path.Combine(root,"rejected");
        var error=Assert.Throws<InvalidOperationException>(()=>new ApplicationPackager().Create(catalog,output,"Example.InvalidStock",SourceRoot(),
            customFrontendRoot:change=="no-root"?null:source));
        Assert.Contains(reason,error.Message);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateDirectories(root,"rejected.staging-*"));
    }

    private static void AddStockPages(MetadataCatalog app)
    {
        var admin=app.YzAdminTypes[0].Id;
        var rootMenu=app.ConfigMenus.First(menu=>menu.Kind=="DIRECTORY"&&menu.YzAdminTypeId==admin);
        app.ConfigCustomPages.Add(new(){Id=CustomPageId,Name="库存手写页",PagePath="/pages/custom/stock",YzProjectId=app.YzProjectId,YzAdminTypeId=admin,IsQuery=1,
            Extra=new(){["navigationStyle"]=JsonSerializer.SerializeToElement("default"),["enablePullDownRefresh"]=JsonSerializer.SerializeToElement(1),["isShowLeft"]=JsonSerializer.SerializeToElement(0),["isShowTop"]=JsonSerializer.SerializeToElement(1)}});
        app.ConfigCustomPages.Add(new(){Id="9007199254749222",Name="库存手写明细",PagePath="pages/custom/stock_detail",YzProjectId=app.YzProjectId,YzAdminTypeId=admin,IsQuery=1,SortNo=20});
        app.ConfigMenus.Add(new(){Id="9007199254749223",Name="库存",Kind="CUSTOM_PAGE",ParentMenuId=rootMenu.Id,ConfigCustomPageId=CustomPageId,
            YzProjectId=app.YzProjectId,YzAdminTypeId=admin});
    }

    private static void WriteStockSource(string source)
    {
        Directory.CreateDirectory(Path.Combine(source,"pages","custom"));
        Directory.CreateDirectory(Path.Combine(source,"common"));
        File.WriteAllBytes(Path.Combine(source,CustomMenuFile),StockView);
        File.WriteAllText(Path.Combine(source,CustomDetailFile),"<template><view>详情</view></template>\n");
        File.WriteAllText(Path.Combine(source,CustomHelperFile),"export const stockLabel = '库存';\n");
        File.WriteAllText(Path.Combine(source,"common","unused-private.js"),"export const unread = '示例未发布';");
        File.WriteAllText(Path.Combine(source,"metarill-custom-frontend.json"),JsonSerializer.Serialize(new[]{CustomHelperFile}));
    }
}
