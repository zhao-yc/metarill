using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>恢复原列表导入导出、批量勾选与元数据按钮，不另建工具栏。</summary>
internal static partial class OriginalUniappListRenderer
{
    private sealed record ListButtons(string Markup, string Grid, string Methods, bool HasGrid, bool Batch,
        string MobileMarkup, string MobileCondition);

    /// <summary>原按钮显示方案和确认文案属于页面合同，固定端点由后端再次鉴权。</summary>
    private static ListButtons Buttons(GenerationModel model, TableModel table, PageModel page, int kind)
    {
        var allowed = model.Catalog.ConfigButtons.Where(button => ObjText(button,"configPageId") == page.Source.Id).OrderBy(button => ObjInt(button,"sortNo")).ThenBy(button => ObjText(button,"id"),StringComparer.Ordinal).ToArray();
        var grid = allowed.Where(button => ObjText(button,"place") == "EditAndGrid" && ObjText(button,"visibleScheme","Normal") is "Normal" or "AlwaysVisible" or "VisibleWhenWritable" or "OnlyDeve").ToArray();
        var top = allowed.Where(button => ObjText(button,"place") == "List" && ObjText(button,"visibleScheme","Normal") is "Normal" or "AlwaysVisible").ToArray();
        var batch = kind == 2 || top.Any(button => ObjInt(button,"isBatchSelectButton") == 1);
        var markup = new StringBuilder(); var cells = new StringBuilder(); var methods = new StringBuilder();
        var mobileButtons = new List<string>();
        var mobileConditions = new List<string>();
        var endpoint = "/admin/auto/" + table.Source.TableName + "/" + page.Source.Id;
        var child = page.Scopes.Any(scope => scope.Source == "parent");
        var gridButtonUrl = child ? "'/admin/sys/config_button/execute?parentId='+encodeURIComponent(parentId ?? '')" : "'/admin/sys/config_button/execute'";
        if (ExportRenderer.Enabled(page))
        {
            markup.Append("<button size='mini' ").Append(child ? "" : "v-if=\"permissionVersion >= 0 && $yzp.hasPagePermission(page_sn, 'is_export')\" ").Append("@click='initExport'>导出</button>");
            methods.Append("initExport(){const current=this.captureListActionContext();if(!current())return;yzp.request({url:").Append(J(endpoint+"/initExport")).Append(",data:{menuId:this.menu_id,filters:this.filters,parentId:this.parent_id},method:'POST',sendSessionId:true,isCurrent:current,success(res){if(!current())return;if(res.code==200){var exportId=res.data;utils.openUrl(getApp().globalData.environment.base_url+'/admin/sys/export/export?exportId='+exportId);}else{uni.showModal({showCancel:false,content:res.msg});}}});},");
        }
        if (ImportRenderer.Enabled(page))
        {
            markup.Append("<button size='mini' v-if=\"permissionVersion >= 0 && $yzp.hasPagePermission(page_sn, 'is_import')\" @click='initImport'>导入</button>");
            // 标准导入检查原表头并按声明的列处理精度。定制导入由手写业务解释原列和值。
            var custom = ImportRenderer.Mode(page) == "custom";
            var columns = custom ? [] : ImportRenderer.Columns(page);
            var timeHeaders = columns.Where(column => column.Type == "TimeSpan?").Select(ImportRenderer.Header).ToArray();
            var decimalHeaders = columns.Where(column => column.Type == "decimal?").Select(ImportRenderer.Header).ToArray();
            var integerHeaders = columns.Where(column => column.Type is "long" or "long?" or "int?" ||
                column.Source.ControlKind is "List" or "SelectPage" or "CascadeTree").Select(ImportRenderer.Header).ToArray();
            var hasIntegers = integerHeaders.Length > 0;
            var usesExactBody = custom || hasIntegers;
            methods.Append("initImport(){const that=this,parentId=this.parent_id,current=this.captureListActionContext();if(!current())return;yzp.chooseImportFile(function(importData").Append(usesExactBody ? ",writeBody" : "")
                .Append("){if(!current())return;yzp.request({url:").Append(J(endpoint+"/importDatas"+page.Source.Id))
                .Append(",data:").Append(usesExactBody ? "writeBody ? writeBody(parentId) : " : "")
                .Append("{parentId,requestJson:importData},method:'POST',sendSessionId:true,isCurrent:current,success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.importSuccessAction(res,that,current);}});}")
                .Append(custom ? ",[],[],[],true,false" : $",{J(timeHeaders)},{J(decimalHeaders)},{J(integerHeaders)},false,true")
                .Append(",current);},");
        }
        foreach (var button in grid)
        {
            var id=ButtonId(button); var handler="customerButtonHandler"+id; var visible="customerButtonShow"+id;
            var config = J(OriginalVisibilityCompilation.Button(model,table,page, id,
                ObjText(button, "visibleScheme", "Normal"), ObjText(button, "visibleRuleJson")));
            cells.Append('\n').Append(Link(ObjText(button,"name"),visible+"(item)",handler+"(item)",ButtonType(button)));
            methods.Append(visible).Append("(item){this.permissionVersion;return yzp.isButtonVisible(").Append(config).Append(",item,this.readOnlyCondition);},");
            // 在确认前固定父键，旧列表失效时不能用后来打开的父记录发请求。
            methods.Append(handler).Append("(item){const that=this,current=this.captureListActionContext()")
                .Append(child ? ",parentId=this.parent_id" : "").Append(";const available=()=>current()&&that.").Append(visible)
                .Append("(item);if(!available())return;const entityId=item.id;this.clicked_id=entityId;").Append(ConfirmStart(button));
            methods.Append("yzp.request({url:").Append(gridButtonUrl).Append(",data:{buttonId:").Append(J(id)).Append(",entityId,visibleScheme:").Append(J(ObjText(button,"visibleScheme","Normal"))).Append(",visibleRuleJson:").Append(J(ObjText(button,"visibleRuleJson"))).Append("},sendSessionId:true,method:'POST',isCurrent:current,success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,").Append(B(ObjInt(button,"isAutoCloseAfterAction")==1)).Append(",'list',current,entityId);}});").Append(ConfirmEnd(button)).Append("},");
        }
        foreach (var button in top)
        {
            var id=ButtonId(button); var handler="customerButtonHandler"+id;
            var action=ObjInt(button,"actionType");
            var batchButton=ObjInt(button,"isBatchSelectButton")==1;
            var condition = "$yzp.hasButtonPermission('" + id + "')";
            if (action == 3) condition = "canOpenListWindow() && " + condition;
            var listButton = $"<button size='mini' type='{ButtonType(button)}' v-if=\"permissionVersion >= 0 && {condition}\" @click='{handler}'>{Html(ObjText(button, "name"))}</button>";
            markup.Append(listButton);
            // 手机普通列表没有桌面的批选入口，直接复用无需选行的配置按钮和处理方法。
            if (kind == 0 && !batchButton && action is 1 or 2 or 3)
            {
                mobileButtons.Add(listButton);
                mobileConditions.Add(condition);
            }
            methods.Append(handler).Append("(){const that=this,current=this.captureListActionContext();const available=()=>current()&&yzp.hasButtonPermission(")
                .Append(J(id)).Append(')').Append(action == 3 ? "&&that.canOpenListWindow()" : "").Append(";if(!available())return;");
            if (batchButton) methods.Append("if(!that.selectedList.length){uni.showModal({showCancel:false,content:'请至少选择一条数据'});return;}");
            // 确认前固定列表范围和记录，等待确认期间的刷新及勾选变化不能改变提交目标。
            if (action==1) methods.Append("const parentId=this.parent_id;");
            if (action==1&&batchButton) methods.Append("const selected=this.captureListActionSelection();");
            methods.Append(ConfirmStart(button));
            var target=ObjText(button,"sql");
            switch (action)
            {
                case 1:
                    var parent=page.Scopes.Any(scope=>scope.Source=="parent"&&
                        CrossTableReadCompilation.IsTextParent(model,table,page,scope.Column))
                        ?"encodeURIComponent(parentId || '')":"parentId";
                    methods.Append("yzp.request({url:").Append(J(target+"?parentId=")).Append('+').Append(parent).Append(",sendSessionId:true,method:'POST',isCurrent:current,");
                    if (batchButton) methods.Append("data:selected,");
                    methods.Append("success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,false,'list',current);}});"); break;
                case 2:
                    // 路由本身即可完成跳转，项目只在需要时提供成功回调。
                    methods.Append("uni.navigateTo({url:").Append(J("/" + target.TrimStart('/'))).Append(",success:()=>{if(available())project.").Append(handler).Append("?.(that.entity);}});");
                    break;
                case 3: methods.Append("window.open(").Append(target.StartsWith("http",StringComparison.Ordinal) ? J(target) : "location.href.split('pages')[0]+"+J(target)).Append(",'_blank');"); break;
            }
            methods.Append(ConfirmEnd(button)).Append("},");
        }
        if (top.Any(button => ObjInt(button, "actionType") == 3))
            methods.Append("canOpenListWindow(){return typeof window!=='undefined'&&typeof window.open==='function';},");
        if(batch && kind!=2) methods.Append(BatchMethods);
        var mobileCondition = mobileConditions.Count == 0 ? "" : "permissionVersion >= 0 && (" + string.Join(" || ", mobileConditions) + ")";
        return new(markup.ToString(), cells.ToString(), methods.ToString(), grid.Length > 0, batch,
            string.Join("\n        ", mobileButtons), mobileCondition);
    }

    /// <summary>底栏按实际可用操作显示，配置按钮拥有自己的授权，并可用于不生成详情的列表。</summary>
    private static string MobileFooter(ListButtons buttons, bool emitsDetail, string newVisible)
    {
        var hasConfiguredActions = buttons.MobileCondition.Length > 0;
        if (!emitsDetail && !hasConfiguredActions) return "";
        var visibility = !emitsDetail ? buttons.MobileCondition
            : hasConfiguredActions ? $"({newVisible}) || ({buttons.MobileCondition})" : newVisible;
        var newGuard = hasConfiguredActions ? $" v-if=\"{newVisible}\"" : "";
        var footer = new StringBuilder($"<view class='bottom-buttons' v-if=\"{visibility}\">\n");
        if (emitsDetail) footer.Append($"        <button size=\"mini\" type=\"primary\"{newGuard} @click=\"toDetail('')\">新增</button>\n");
        if (hasConfiguredActions) footer.Append("        ").Append(buttons.MobileMarkup).Append('\n');
        return footer.Append("      </view>").ToString();
    }

    private const string BatchMethods = """
    // 批量按钮沿用原行草稿，翻页后重标记，成功动作仍由后端再次验证每一行。
    checkIsAllSelect(){this.isSelectAll=this.list.length>0&&this.list.every(item=>item.isSelect===true);},
    selectAll(){this.isSelectAll=!this.isSelectAll;for(const item of this.list){item.isSelect=this.isSelectAll;this.selectedList=this.selectedList.filter(row=>row.id!==item.id);if(this.isSelectAll)this.selectedList.push(item);}},
    chkChange(index){var item=this.list[index];item.isSelect=!item.isSelect;if(item.isSelect)this.selectedList.push(item);else this.selectedList=this.selectedList.filter(row=>row.id!==item.id);this.checkIsAllSelect();},
    sureClose(){this.$emit('onPopClose');},
    sureSelect(){this.$emit('onPopSelect',this.selectedList);this.sureClose();},
    """;
    private static string ObjText(JsonElement value,string key,string fallback="")=>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var item)&&item.ValueKind!=JsonValueKind.Null ? item.ToString() : fallback;
    private static int ObjInt(JsonElement value,string key)=>int.TryParse(ObjText(value,key),out var number)?number:0;
    /// <summary>按钮ID进入JS标识符前校验，名称与URL均走JSON编码。</summary>
    private static string ButtonId(JsonElement button)
    {
        var id=ObjText(button,"id");
        if(!System.Text.RegularExpressions.Regex.IsMatch(id,"^[A-Za-z0-9_]+$"))throw new InvalidOperationException("原按钮标识包含不能生成方法名的字符。");
        return id;
    }
    private static string ButtonType(JsonElement button)=>ObjInt(button,"type")switch{1=>"primary",2=>"warn",_=>"default"};
    /// <summary>每次提示只接收首次结果。确认后以当时页面范围及按钮权限决定是否执行。</summary>
    private static string ConfirmStart(JsonElement button)
    {
        if (ObjInt(button, "isNeedConfirm") != 1) return "";
        var message = ObjText(button, "confirmMsg");
        // 原生成器将纯空白提示视为未配置，含有正文的自定义提示按原文使用。
        if (JavaWhitespace.IsBlank(message)) message = "您确定" + ObjText(button, "name") + "吗？";
        return "let confirmationPending=true;uni.showModal({content:" + J(message) +
            ",success(modal){if(!confirmationPending)return;confirmationPending=false;if(modal.confirm&&available()){";
    }
    private static string ConfirmEnd(JsonElement button)=>ObjInt(button,"isNeedConfirm")==1?"}}});":"";
}
