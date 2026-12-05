using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Xunit;

namespace Metarill.Api.Tests;

/// <summary>实际平台Program必须注册原工具及新布局聚合；匿名仍在协议前拒绝，不依赖替代宿主证明接线。</summary>
public sealed class MetadataWorkbenchMcpRegistrationTests
{
    /// <summary>私有合成配置指向不可达端口，只解析真实DI工具表和匿名响应，不初始化或执行SQL。</summary>
    [Fact]
    public async Task Actual_program_registers_original_layout_tools_without_exposing_services_or_identity_inputs()
    {
        var root=Path.Combine(Path.GetTempPath(),"metarill-layout-mcp-program",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var path=Path.Combine(root,"settings.json");var previous=Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        var database=new{ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;Connection Timeout=1"};
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{Metarill=new{Database=database,BusinessDatabase=database}}));Environment.SetEnvironmentVariable("METARILL_SETTINGS",path);
        try
        {
            await using var factory=new WebApplicationFactory<Program>();using var client=factory.CreateClient();
            var tools=factory.Services.GetServices<McpServerTool>().Select(tool=>tool.ProtocolTool).ToArray();
            Assert.Contains(tools,tool=>tool.Name=="get_project_metadata");Assert.Contains(tools,tool=>tool.Name=="call_generated_page");
            var snapshot=Assert.Single(tools,tool=>tool.Name=="getPageDetailLayout");var save=Assert.Single(tools,tool=>tool.Name=="savePageDetailLayout");
            Assert.True(snapshot.Annotations?.ReadOnlyHint);Assert.NotEqual(true,save.Annotations?.ReadOnlyHint);
            Assert.Equal(new[]{"pageId"},snapshot.InputSchema.GetProperty("properties").EnumerateObject().Select(item=>item.Name));
            Assert.Equal(new[]{"request"},save.InputSchema.GetProperty("properties").EnumerateObject().Select(item=>item.Name));
            var readTools=new Dictionary<string,string>
            {
                ["listTables"]="projectId",["getTable"]="tableId",
                ["listColumns"]="tableId",["getColumn"]="columnId",["getColumnReferences"]="columnId",
                ["listPages"]="tableId",["getPage"]="pageId",
                ["listPageColumns"]="pageId",["getPageColumn"]="pageColumnId",
                ["listProjects"]="",["getProject"]="projectId",
                ["listAdminTypes"]="projectId",["getAdminType"]="adminTypeId",
                ["listCustomPages"]="projectId",["getCustomPage"]="customPageId",
                ["listButtons"]="pageId",["getButton"]="buttonId",["listChildRelations"]="parentPageId",
                ["listTableIndexes"]="tableId",["getIndexConfig"]="indexId",
                ["listFirstMenus"]="projectId",["getFirstMenu"]="firstMenuId",
                ["listSecondMenus"]="firstMenuId",["getSecondMenu"]="secondMenuId"
            };
            foreach(var (name,argument) in readTools)
            {
                var tool=Assert.Single(tools,tool=>tool.Name==name);
                Assert.True(tool.Annotations?.ReadOnlyHint);
                var properties=tool.InputSchema.GetProperty("properties");
                Assert.Equal(argument.Length==0?Array.Empty<string>():new[]{argument},properties.EnumerateObject().Select(item=>item.Name));
                if(argument.Length>0)Assert.Equal("string",properties.GetProperty(argument).GetProperty("type").GetString());
            }
            var tableWriteTools=new Dictionary<string,string[]>
            {
                ["createTableConfig"]=["projectId","name","tableName","firstMenuId","isFunctionTable","isView","isRongyu","yzAdminTypeId"],
                ["updateTableConfig"]=["tableId","name","tableName","firstMenuId","isFunctionTable","isView","isRongyu","yzAdminTypeId"],
                ["deleteTableConfig"]=["tableId"]
            };
            foreach(var (name,arguments) in tableWriteTools)
            {
                var tool=Assert.Single(tools,tool=>tool.Name==name);
                Assert.False(tool.Annotations?.ReadOnlyHint==true);
                Assert.Equal(arguments.Order(StringComparer.Ordinal),tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Select(item=>item.Name).Order(StringComparer.Ordinal));
                if(name=="deleteTableConfig")Assert.True(tool.Annotations?.DestructiveHint);
            }
            var columnTools = new Dictionary<string, string[]>
            {
                ["previewColumnConfigs"] = ["tableId", "columnsJson"],
                ["createColumnConfigs"] = ["tableId", "columnsJson"],
                ["createColumnConfig"] = ("tableId name columnName columnType controlKind controlDetail columnLength sortNo width controlWidth " +
                    "defaultValue queryDefaultValue initValue matchType colSpan linkConfigTableId linkConfigPageId align visibleCondition " +
                    "joinTable columnConstrain saveOption displayOption trimOption description developerRemarks filterControlKind isAutoPostBack " +
                    "isAutoPostBackQuery isHideSelectGrid isJoinColumn isAutoUpdate isCopy isSort isVirtualColumn mobileListPageColSpan isDbNotNull").Split(' ')
            };
            columnTools["updateColumnConfig"] = ["columnId", ..columnTools["createColumnConfig"].Skip(1), "clearFields"];
            columnTools["deleteColumnConfig"] = ["columnId"];
            foreach (var (name, arguments) in columnTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.Equal(name == "previewColumnConfigs", tool.Annotations?.ReadOnlyHint == true);
                Assert.Equal(arguments.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
                var required = name switch
                {
                    "createColumnConfig" => arguments.Take(4),
                    "updateColumnConfig" => arguments.Take(1),
                    _ => arguments
                };
                Assert.Equal(required.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("required").EnumerateArray()
                    .Select(property => property.GetString()).Order(StringComparer.Ordinal));
                if (name == "deleteColumnConfig") Assert.True(tool.Annotations?.DestructiveHint);
            }
            const string pageFlags = "isEdit isNew isSave isDelete isSearch isUpdate isLazyQuery isSum isPrintPreview isImport isExport " +
                "isBatchDelete isMultiSelect isListEdit isExportEdit isCopy isAfterAdd isAfterDelete isAfterSave isBeforeSave isBeforeDelete " +
                "isRepeatPwd isNoCheck isAutoHide isBeforeQuery isBeforeGet isNotGenerateDetailPage isAutoBackOnMobileSave isUpdateEditColumnsOnly";
            const string pageOptions = "name title type exactDataManageMatchField orderBy whereSql pageSize cols childPlace detailPageButtonsPosition detailLayout ";
            var pageTools = new Dictionary<string, (string[] Properties, string[] Required)>
            {
                ["createPageConfig"] = (("tableId projectId firstMenuId " + pageOptions + pageFlags).Split(' '), ["tableId", "name"]),
                ["updatePageConfig"] = (("pageId mobileListPageStyleType " + pageOptions + pageFlags).Split(' '), ["pageId"]),
                ["deletePageConfig"] = (["pageId"], ["pageId"])
            };
            foreach (var (name, contract) in pageTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.False(tool.Annotations?.ReadOnlyHint == true);
                var properties = tool.InputSchema.GetProperty("properties");
                Assert.Equal(contract.Properties.Order(StringComparer.Ordinal), properties.EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
                Assert.Equal(contract.Required.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("required").EnumerateArray()
                    .Select(item => item.GetString()).Order(StringComparer.Ordinal));
                if (name == "deletePageConfig") Assert.True(tool.Annotations?.DestructiveHint);
                else
                {
                    var type = properties.GetProperty("pageSize").GetProperty("type");
                    if (type.ValueKind == JsonValueKind.String) Assert.Equal("string", type.GetString());
                    else Assert.Contains(type.EnumerateArray(), value => value.GetString() == "string");
                }
            }
            var pageColumnOptions = ("isImportant isInGrid isInFilter isInEdit isReadOnly isMust width defaultValue matchType controlDetail " +
                "initValue queryDefaultValue defaultSaveValue combineCell hint isPrint isAutoFocus developerRemarks description sumKind isAutoSaveAfterChange detailGroupKey").Split(' ');
            var pageColumnTools = new Dictionary<string, (string[] Properties, string[] Required)>
            {
                ["createPageColumnConfig"] = (["pageId", "columnId", "name", ..pageColumnOptions], ["pageId", "columnId", "name"]),
                ["updatePageColumnConfig"] = (["pageColumnId", ..pageColumnOptions], ["pageColumnId"]),
                ["deletePageColumnConfig"] = (["pageColumnId"], ["pageColumnId"])
            };
            foreach (var (name, contract) in pageColumnTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.False(tool.Annotations?.ReadOnlyHint == true);
                Assert.Equal(contract.Properties.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
                Assert.Equal(contract.Required.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("required").EnumerateArray()
                    .Select(item => item.GetString()).Order(StringComparer.Ordinal));
                if (name == "deletePageColumnConfig") Assert.True(tool.Annotations?.DestructiveHint);
            }
            string[] customPageOptions = ["name", "pagePath", "navigationStyle", "enablePullDownRefresh", "isShowLeft", "isShowTop", "sortNo"];
            var customPageTools = new Dictionary<string, (string[] Properties, string[] Required)>
            {
                ["createCustomPageConfig"] = (["projectId", ..customPageOptions, "yzAdminTypeId"], ["projectId", "name", "pagePath"]),
                ["updateCustomPageConfig"] = (["customPageId", ..customPageOptions], ["customPageId"]),
                ["deleteCustomPageConfig"] = (["customPageId"], ["customPageId"]),
                ["setCustomPageAuthorization"] = (["customPageId", "firstMenuId", "isQuery", "isNew", "isUpdate", "isDelete", "isExport"], ["customPageId"])
            };
            foreach (var (name, contract) in customPageTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.False(tool.Annotations?.ReadOnlyHint == true);
                Assert.Equal(contract.Properties.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
                Assert.Equal(contract.Required.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("required").EnumerateArray()
                    .Select(item => item.GetString()).Order(StringComparer.Ordinal));
                if (name == "deleteCustomPageConfig") Assert.True(tool.Annotations?.DestructiveHint);
            }
            string[] buttonOptions = ["name", "place", "actionType", "sortNo", "type", "isNeedConfirm", "confirmMsg", "sql",
                "visibleScheme", "visibleRuleJson", "saveOption", "isAutoCloseAfterAction"];
            var associationTools = new Dictionary<string, (string[] Properties, string[] Required)>
            {
                ["createCustomPageButton"] = (["customPageId", "name", "sortNo"], ["customPageId", "name"]),
                ["createButton"] = (["pageId", ..buttonOptions, "configTableId", "projectId", "isBatchSelectButton"],
                    ["pageId", "name", "place", "actionType"]),
                ["updateButton"] = (["buttonId", ..buttonOptions], ["buttonId"]),
                ["deleteButton"] = (["buttonId"], ["buttonId"]),
                ["createChildRelation"] = (["parentPageId", "childPageId", "sortNo", "childPageOpenType", "projectId"], ["parentPageId", "childPageId"]),
                ["deleteChildRelation"] = (["relationId"], ["relationId"]),
                ["saveIndexConfig"] = (["tableId", "indexName", "indexType", "columns", "indexId", "isEnabled"],
                    ["tableId", "indexName", "indexType", "columns"]),
                ["deleteIndexConfig"] = (["indexId"], ["indexId"]),
                ["createAdminType"] = (["projectId", "name", "userName", "password", "exactDataManageMatchField"], ["projectId", "name"]),
                ["updateAdminType"] = (["adminTypeId", "name", "userName", "password", "exactDataManageMatchField"], ["adminTypeId"]),
                ["deleteAdminType"] = (["adminTypeId"], ["adminTypeId"]),
                ["createFirstMenu"] = (["projectId", "name", "sortNo", "iconName", "adminTypeId"], ["projectId", "name"]),
                ["updateFirstMenu"] = (["firstMenuId", "name", "sortNo", "iconName", "isHidden", "adminTypeId"], ["firstMenuId"]),
                ["deleteFirstMenu"] = (["firstMenuId"], ["firstMenuId"]),
                ["createSecondMenu"] = (["firstMenuId", "name", "sortNo", "configPageId", "configCustomPageId", "configTableId", "iconName", "projectId", "isShowCount"],
                    ["firstMenuId", "name"]),
                ["updateSecondMenu"] = (["secondMenuId", "firstMenuId", "name", "sortNo", "configPageId", "configCustomPageId", "iconName", "isShowCount"],
                    ["secondMenuId"]),
                ["deleteSecondMenu"] = (["secondMenuId"], ["secondMenuId"])
            };
            foreach (var (name, contract) in associationTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.False(tool.Annotations?.ReadOnlyHint == true);
                Assert.Equal(contract.Properties.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
                Assert.Equal(contract.Required.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("required").EnumerateArray()
                    .Select(item => item.GetString()).Order(StringComparer.Ordinal));
                if (name is "deleteButton" or "deleteChildRelation" or "deleteIndexConfig" or "deleteAdminType" or "deleteFirstMenu" or "deleteSecondMenu")
                    Assert.True(tool.Annotations?.DestructiveHint);
                if (name == "saveIndexConfig")
                {
                    var fields = tool.InputSchema.GetProperty("properties").GetProperty("columns").GetProperty("items").GetProperty("properties");
                    Assert.Equal(new[] { "columnName", "configColumnId", "configIndexId", "id", "sortDirection", "sortNo", "yzProjectId" },
                        fields.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
                }
            }
            var schemaTools = new Dictionary<string, string>
            {
                ["dbCreateTable"] = "configTableId",
                ["dbAddColumn"] = "configColumnId",
                ["dbModifyColumn"] = "configColumnId",
                ["dbDeleteTable"] = "configTableId",
                ["dbDropColumn"] = "configColumnId"
            };
            foreach (var (name, configKey) in schemaTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.False(tool.Annotations?.ReadOnlyHint);
                Assert.Equal(name is "dbDeleteTable" or "dbDropColumn", tool.Annotations?.DestructiveHint);
                Assert.Equal(new[] { "confirmation", "confirmed", configKey, "planId" }.Order(StringComparer.Ordinal),
                    tool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
                Assert.Equal(configKey, Assert.Single(tool.InputSchema.GetProperty("required").EnumerateArray()).GetString());
            }
            var generationTools = new Dictionary<string, string[]>
            {
                ["generateProjectConfig"] = ["projectId", "bindingId", "requestId", "confirmed"],
                ["generateJavaAll"] = ["configPageId", "bindingId", "requestId", "confirmed"],
                ["syncRuntime"] = ["projectId", "bindingId", "requestId", "confirmed", "uniappPaths"],
                ["listGenerationAssistantBindings"] = [],
                ["getGenerationTaskStatus"] = ["requestId"]
            };
            foreach (var (name, arguments) in generationTools)
            {
                var tool = Assert.Single(tools, tool => tool.Name == name);
                Assert.Equal(name is "listGenerationAssistantBindings" or "getGenerationTaskStatus", tool.Annotations?.ReadOnlyHint == true);
                Assert.Equal(arguments.Order(StringComparer.Ordinal), tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
                if (arguments.Length != 0)
                    Assert.Equal(arguments.Where(argument => argument != "uniappPaths").Order(StringComparer.Ordinal),
                        tool.InputSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal));
            }
            foreach(var name in new[]{"getPageDetailLayout","savePageDetailLayout"}.Concat(readTools.Keys).Concat(tableWriteTools.Keys).Concat(columnTools.Keys).Concat(pageTools.Keys).Concat(pageColumnTools.Keys).Concat(customPageTools.Keys).Concat(associationTools.Keys).Concat(generationTools.Keys).Concat(schemaTools.Keys))
            {
                using var result=await client.PostAsJsonAsync("/api/mcp",new{jsonrpc="2.0",id=1,method="tools/call",@params=new{name,arguments=new{}}});
                Assert.Equal(HttpStatusCode.Unauthorized,result.StatusCode);
            }
        }
        finally{Environment.SetEnvironmentVariable("METARILL_SETTINGS",previous);File.Delete(path);Directory.Delete(root);}
    }
}
