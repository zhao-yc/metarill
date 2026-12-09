using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using static Metarill.Generation.OriginalDetailContext;

namespace Metarill.Generation;

/// <summary>原详情自定义按钮、先保存、确认、三类动作与移动端更多菜单，元数据不决定后端授权。</summary>
internal static class OriginalUniappDetailButtons
{
    /// <summary>生成原按钮插槽并保留按sortNo显示顺序，隐藏按钮不生成可见入口。</summary>
    internal static string Render(OriginalDetailContext c)
    {
        var buttons=c.Model.Catalog.ConfigButtons.Where(value=>value.ValueKind==JsonValueKind.Object && Property(value,"configPageId")==c.Page.Source.Id && Property(value,"place") is "Edit" or "EditAndGrid" && Property(value,"visibleScheme","Normal") is "Normal" or "AlwaysVisible" or "VisibleWhenWritable" or "OnlyDeve")
            .OrderBy(value=>value.TryGetProperty("sortNo",out var order)?Integer(order,0):0).ThenBy(value=>Property(value,"id"),StringComparer.Ordinal).ToArray();
        var output=new StringBuilder(); var descriptors=new List<object>();
        var hasInputDialog = false;
        if(c.Table.Source.IsFunctionTable==0&&c.Page.Source.IsCopy==1)
        {
            output.AppendLine("<button type='primary' size='mini' v-if='canCopyOriginalRecord' @click='copyEntity()'>复制</button>");
            c.Computed.AppendLine("canCopyOriginalRecord() { this.permissionVersion; return this.permissionsReady && this.recordReady && Boolean(this.id) && this.page_is_copy && !this.saving && yzp.hasPagePermission(this.page_sn,'is_copy'); },");
        }
        foreach(var button in buttons)
        {
            var id=Property(button,"id"); if(!Regex.IsMatch(id,"^[A-Za-z0-9_]+$"))throw new InvalidOperationException("原详情按钮标识无效。");
            var name=Property(button,"name"); var action=button.TryGetProperty("actionType",out var type)?Integer(type,1):1; var save=Property(button,"saveOption","NotSave");
            if(action is <1 or >3)throw new InvalidOperationException("原GenerateDetail没有该按钮动作的实现，不能输出无效按钮："+id+"/"+action);
            if(save is not ("Save" or "NotSave"))throw new InvalidOperationException("原详情按钮保存选项无效。");
            var style=button.TryGetProperty("type",out var t)?Integer(t,0):0;if(style is <0 or >2)throw new InvalidOperationException("原详情按钮样式无效。");
            var config = OriginalVisibilityCompilation.Button(c.Model,c.Table,c.Page, id,
                Property(button, "visibleScheme", "Normal"), Property(button, "visibleRuleJson"));
            var input = ButtonInputAction.Parse(button);
            if (input is not null && c.Table.Source.IsFunctionTable != 0) throw new InvalidOperationException("输入弹窗须绑定已保存的标准详情记录。");
            var gate = input is null ? "" : "this.recordReady && Boolean(this.id) && ";
            var buttonType = style == 1 ? "primary" : style == 2 ? "warn" : "default";
            var closeAfterAction = button.TryGetProperty("isAutoCloseAfterAction", out var close) && Integer(close, 0) == 1;
            // 记录首屏未成功加载时，原自定义动作不能读取空表单或上一轮权限。
            c.Computed.AppendLine($"customerButtonShow{id}() {{ this.permissionVersion;return this.detailLoadState==='ready' && {gate}yzp.isButtonVisible({Js(config)},this.entity,this.readOnlyCondition); }},");
            output.AppendLine($"<button size='mini' type='{buttonType}' v-if='customerButtonShow{id}' @click='customerButtonHandler{id}'>{Html(name)}</button>");
            if (input is null) c.Methods.AppendLine($"customerButtonHandler{id}() {{ this.runOriginalButton({Js(id)}); }},");
            else
            {
                hasInputDialog = true;
                // 弹窗绑定打开时的记录、父范围和身份。迟到响应不能刷新或关闭下一条详情。
                c.Methods.AppendLine($$"""
customerButtonHandler{{id}}() {
 const current=this.originalContext(),active=()=>current()&&this.customerButtonShow{{id}};
 if(!active())return;
 this.$refs.buttonInputDialog?.open({buttonId:{{Js(id)}},entityId:this.id,parentId:this.parent_id||undefined},res=>{
  if(!active())return;
  if(res.code===200)this.notifyMenuMutation();
  yzp.customButtonHandler(res,this,{{(closeAfterAction ? "true" : "false")}},'detail',current);
 },{{Js(buttonType)}},active,request=>this.originalRequest(request));
},
""");
            }
            var needsConfirmation = button.TryGetProperty("isNeedConfirm", out var confirm) && Integer(confirm, 0) == 1;
            c.HasConfirmableButton |= needsConfirmation && input is null;
            c.HasParentScopedBusinessButton |= action == 1 && input is null && c.Page.Scopes.Any(scope => scope.Source == "parent");
            var confirmMsg = Property(button, "confirmMsg", "您确定" + name + "吗？");
            // 普通按钮沿用原生成器的空白判断，输入弹窗仍由准备接口提供确认文案。
            if (needsConfirmation && input is null && JavaWhitespace.IsBlank(confirmMsg))
                confirmMsg = "您确定" + name + "吗？";
            descriptors.Add(new {id,name,action,save,confirm=needsConfirmation,confirmMsg,target=input is null?Property(button,"sql"):"",close=closeAfterAction});
        }
        if (hasInputDialog)
        {
            c.Import("YzpButtonInputDialog", "@/components/yzp-button-input-dialog/yzp-button-input-dialog.vue");
            c.Popups.AppendLine("<yzp-button-input-dialog v-if='recordReady' :key=\"id+'-'+parent_id\" ref='buttonInputDialog' />");
        }
        c.Data.Append("originalButtons:").Append(Js(descriptors)).Append(',');
        c.Computed.AppendLine("hasVisibleCustomerButtons() { this.permissionVersion;return this.originalButtons.some(button=>this['customerButtonShow'+button.id]); },");
        c.Methods.AppendLine("showCustomerButtons() { const current=this.originalContext(),actions=this.originalButtons.filter(button=>this['customerButtonShow'+button.id]);if(!actions.length){uni.showToast({title:'暂无可用操作',icon:'none'});return;}uni.showActionSheet({itemList:actions.map(button=>button.name),success:res=>{if(current()&&actions[res.tapIndex])this['customerButtonHandler'+actions[res.tapIndex].id]();}}); },");
        return output.ToString();
    }

    /// <summary>移动端独立详情复用顶部返回入口，弹窗详情保留关闭按钮。</summary>
    internal static string Container(string custom, bool beforeChildren, string visible="") => "<view"+(visible.Length>0?$" v-if=\"{visible}\"":"")+" class='bottom-buttons"+(beforeChildren?" is-before-child":"")+"' :class=\"{ 'is-embedded': is_props }\">"
        +"<button type='warn' size=\"mini\" v-if=\"!readOnlyCondition && page_is_delete && $yzp.hasPagePermission(page_sn,'is_delete')\" @click='deleteEntity()'>删除</button>"
        +"<button type='primary' size=\"mini\" v-if=\"!readOnlyCondition && !page_is_function_table && (id ? page_is_save : page_is_new) && $yzp.hasPagePermission(page_sn,id ? 'is_update' : 'is_new')\" @click='saveEntity()'>保存</button>"
        +"<button type='default' size=\"mini\" v-if=\"$deviceInfo.is_pc || is_props\" @click=\"closeDetail()\">关闭</button>"+custom+"</view>";
}
