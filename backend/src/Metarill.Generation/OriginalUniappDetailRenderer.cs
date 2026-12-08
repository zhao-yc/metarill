using Metarill.Core.Metadata;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Metarill.Generation.OriginalDetailContext;

namespace Metarill.Generation;

/// <summary>原v8详情模板的C#渲染入口；DOM与操作协议来自原GenerateDetail，仅增加必要身份/生命周期边界。</summary>
internal static class OriginalUniappDetailRenderer
{
    private const string ReadOnlyObjectPath="""
    // 只读取元数据声明的 JSON 对象路径，由公共规则保留数值的实际精度和类型。
    originalReadOnlyPath(field, path) {
      return yzp.readOnlyNumbers.jsonPath(this.entity[field], path, !this.id);
    },
""";
    private const string ReadOnlyArrayLength="""
    // 数组控件可能回显旧 JSON 文本。实际对象、坏数据及缺失值不能伪装成空数组。
    originalReadOnlyArrayLength(field, unselectedIsEmpty) {
      let value = this.entity[field];
      // 功能表的选择名称在第一次选择前尚未回写，此时没有已选项。
      if (unselectedIsEmpty && (value == null || value === '')) return 0;
      if (typeof value === 'string') {
        try { value = JSON.parse(value); } catch { return undefined; }
      }
      return Array.isArray(value) ? value.length : undefined;
    },
""";
    private const string ReadOnlyBooleanOption = """
    // 原布尔选择可回显 0／1，条件只使用底层布尔值及明确的空值。
    originalReadOnlyBoolean(value) {
      if (value === true || value === 1 || value === '1') return true;
      if (value === false || value === 0 || value === '0') return false;
      if (value === null) return null;
      if (!this.id) {
        // 原新增页可用空字符串及文本配置值初始化表单。
        if (value === undefined || value === '') return null;
        if (value === 'true') return true;
        if (value === 'false') return false;
      }
      throw new Error('只读条件的布尔字段无效');
    },
""";
    private const string ReadOnlyLogicalOperands = """
    // 已存记录按服务端检查两侧，返回逻辑运算选中的原值。新建表单沿用短路行为。
    originalReadOnlyLogical(left, readRight, whenTruthy) {
      if (!this.id) return yzp.readOnlyNumbers.choose(left, readRight, whenTruthy);
      const right = readRight();
      return yzp.readOnlyNumbers.truth(left) === whenTruthy ? right : left;
    },
""";
    private const string ReadOnlyEvaluationGuard = """
    // 已装载字段不能按原类型求值时，保持详情只读。
    originalCheckedReadOnly(check) {
      try { return Boolean(check()); } catch { return true; }
    },
""";
    /// <summary>完整渲染单个原详情页，不写生成产物，不依赖旧Java服务或开发机绝对路径。</summary>
    internal static string Render(GenerationModel model, TableModel table, PageModel page, IReadOnlyList<ChildModel> children)
    {
        var c=new OriginalDetailContext(model,table,page,children);var layout=Layout(page);var definition=DetailLayoutConfiguration.Parse(layout);
        var tabs=definition.Mode=="tabs";var groups=definition.Groups.Select(group=>group.Key).ToArray();
        // 隐藏字段与关闭布局也遵守同一引用规则，禁止生成时静默移到常显区。
        foreach(var field in model.Catalog.ConfigPageColumns.Where(field=>field.ConfigPageId==page.Source.Id))
            definition.RequireGroup(Text(field.Extra,"detailGroupKey"));
        var fields=page.DetailColumns.Select(c.Field).ToArray();
        if(tabs)fields=fields.OrderBy(field=>Array.IndexOf(groups,field.GroupKey)).ToArray();
        var inserted=false;
        foreach(var field in fields)
        {
            var group=groups.Contains(field.GroupKey,StringComparer.Ordinal)?field.GroupKey:"";
            if(tabs && group.Length>0 && !inserted){c.Fields.AppendLine(GroupTabs);inserted=true;}
            c.FieldsMetadata.Add(field with {GroupKey=group});OriginalUniappDetailFields.Render(c,field,group,tabs);
        }
        if(c.RemoteOptions.Count>0)
        {
            c.Imports.AppendLine("import { createOriginalRemoteOptionsMixin } from '@/common/yzp_runtime/originalRemoteOptionsMixin';");
            c.Mixins.Add("createOriginalRemoteOptionsMixin(["+string.Join(',',c.RemoteOptions)+"])");
        }
        if(tabs)
        {
            c.Imports.AppendLine("import { createDetailLayoutMixin } from '@/common/yzp_runtime/detailLayoutRuntime';");
            var layoutFields = c.FieldsMetadata.Select(field =>
            {
                var rule = Text(field.Column.Source.Extra, "visibleCondition");
                var options = new Dictionary<string, object> { ["name"] = field.Column.JsonName, ["groupKey"] = field.GroupKey, ["visibleCondition"] = rule };
                foreach (var (key, value) in OriginalVisibilityCompilation.DetailOptions(model,table,page,rule))
                    options.Add(key, value);
                return options;
            });
            c.Mixins.Insert(0, "createDetailLayoutMixin(" + layout.GetRawText() + "," + Js(layoutFields) + ")");
        }
        var custom=OriginalUniappDetailButtons.Render(c);var position=Integer(page.Source.Extra,"detailPageButtonsPosition",0);if(position is not(0 or 1))throw new InvalidOperationException("原详情按钮位置仅支持0（固定底部）或1（子表前）。");
        var readOnly=PageReadOnlyCompilation.Compile(page,name=>OriginalVisibilityCompilation.ImplicitDetailName(model,table,page,name),
            functionForm:table.Source.IsFunctionTable==1);
        if(readOnly?.UsesObjectPaths==true)c.Methods.AppendLine(ReadOnlyObjectPath);
        if(readOnly?.UsesArrayLengths==true)c.Methods.AppendLine(ReadOnlyArrayLength);
        if (readOnly?.UsesBooleanOptions == true) c.Methods.AppendLine(ReadOnlyBooleanOption);
        if (readOnly?.UsesLogicalOperands == true) c.Methods.AppendLine(ReadOnlyLogicalOperands);
        if (readOnly?.GuardsEvaluation == true) c.Methods.AppendLine(ReadOnlyEvaluationGuard);
        c.Computed.AppendLine($$"""
parentId() { return this.parent_id || ''; },
originalChildrenReady() { return this.recordReady && this.permissionsReady && Boolean(this.id) && originalRecordId(this.entity.id)===this.id; },
readOnlyCondition() { this.permissionVersion;return !this.permissionsReady || Boolean(this.id && !this.recordReady) || Boolean(this.parentReadOnlyCondition || this.routeReadOnly || getApp().globalData.readOnly || (this.page_is_function_table ? !this.page_is_update : this.id ? !this.page_is_update : !this.page_is_new)) || !yzp.hasPagePermission(this.page_sn,this.page_is_function_table || this.id ? 'is_update' : 'is_new'){{(readOnly is not null ? " || Boolean("+readOnly.JavaScript+")" : "")}}; },
""");
        c.Data.Append($"page_is_update:{ChildrenCompilation.CanUpdate(page).ToString().ToLowerInvariant()},page_is_save:{ChildrenCompilation.CanUpdate(page).ToString().ToLowerInvariant()},page_is_delete:{(table.Source.IsFunctionTable==0&&page.Source.IsDelete==1).ToString().ToLowerInvariant()},page_is_new:{(table.Source.IsFunctionTable==0&&page.Source.IsNew==1).ToString().ToLowerInvariant()},page_is_copy:{(table.Source.IsFunctionTable==0&&page.Source.IsCopy==1).ToString().ToLowerInvariant()},page_is_function_table:{(table.Source.IsFunctionTable==1).ToString().ToLowerInvariant()},detailGridColumns:{c.GridColumns},permissionVersion:0,permissionsReady:false,recordReady:false,saving:false,routeReadOnly:false,changes:{{}},");
        // 业务父键可以含空格、加号和 URL 保留符，记录主键仍按原模板解释。
        var textParent=page.Scopes.Any(scope=>scope.Source=="parent"&&
            CrossTableReadCompilation.IsTextParent(model,table,page,scope.Column));
        if (c.UsesTextParentKeyCheck || textParent || children.Any(child => child.ParentBusinessKey?.Type == "string?"))
            c.Imports.AppendLine("import { isTextParentKey } from '@/common/yzp_runtime/listPageRuntime';");
        if (c.UsesInt32ParentKeyCheck)
            c.Imports.AppendLine("import { isInt32ParentKey } from '@/common/yzp_runtime/listPageRuntime';");
        // H5 用实际子表和父操作栏的标记处理固定栏叠放，原新增／保存事件与权限完全复用。
        var fixedButtonsWithChildren=position==0&&c.Children.Count>0;
        var childMarkup=Children(c,fixedButtonsWithChildren);
        var bottomSpacer=fixedButtonsWithChildren?" class='yzp-detail-fixed-spacer'":"";
        var bottomActions=fixedButtonsWithChildren?" class='yzp-detail-fixed-actions'":"";
        var values=new Dictionary<string,string>
        {
            ["##mobile_nav_bar##"]=$"<view v-if=\"!is_props\"><uni-nav-bar left-icon=\"left\" @clickLeft=\"$yzp.back\" fixed statusBar v-if='!readOnlyCondition' :border=\"false\" title=\"{Html(page.Source.Name)}\" @clickRight=\"showCustomerButtons\" :rightIcon=\"hasVisibleCustomerButtons ? 'more-filled' : ''\"></uni-nav-bar><uni-nav-bar left-icon=\"left\" @clickLeft=\"$yzp.back\" fixed statusBar v-else :border=\"false\" title=\"{Html(page.Source.Name)}\"></uni-nav-bar></view>",
            ["##detail_skeleton##"]=DetailSkeleton(c.FieldsMetadata),
            ["##detail_group_class##"]=tabs?" yzp-detail-section--grouped":"",
            ["##edit_columns##"]=c.Fields.ToString(),["##child_tables##"]=c.Popups+childMarkup,
            ["##detail_page_top_buttons##"]=position==1?OriginalUniappDetailButtons.Container(custom,true,"!is_props"):"",
            ["##detail_page_embedded_top_buttons##"]=position==1?"<view v-if=\"is_props\">"+OriginalUniappDetailButtons.Container(custom,true)+"</view>":"",
            ["##detail_page_bottom_buttons##"]=position==0?$"<view{bottomSpacer} style=\"height:150px;\" v-if=\"!is_props\"></view><view{bottomActions}>"+OriginalUniappDetailButtons.Container(custom,false)+"</view>":"",
            ["//##detail_layout_import##"]=c.Imports+"\nconst originalRecordId=value=>typeof value==='string' && !['null','undefined'].includes(value.trim())?value.trim():'';",
            ["//##detail_layout_mixin##"]=c.Mixins.Count==0?"":"mixins:["+string.Join(',',c.Mixins)+"],",
            ["//##import_child_tables_component##"]="",["//##defined_child_tables_component##"]=c.Components.ToString(),
            ["//##other_return_data##"]=c.Data.ToString(),["//##lists_list_and_index##"]="",["//##const_list_column_ranges##"]="",
            ["//##entity_columns##"]=c.Defaults.ToString(),["//##entity_column_readonly##"]=c.Readonly.ToString(),["//##entity_rules##"]=c.Rules.ToString(),
            ["//##watch_columns##"]=c.Watches.ToString(),["//##original_option_watchers##"]=c.OptionWatchers.ToString(),["//##computed_columns##"]=c.Computed.ToString(),["//##computed_buttons##"]="",
            ["//##customer_button_handlers##"]=c.Methods.ToString(),["//##rtf_edit_function##"]="",["//##img_component_events##"]="",["//##lists_select_change##"]="",
            ["//##init_lists##"]=c.Init.ToString(),["//##init_dynamic_lists##"]=c.DynamicInit.ToString(),
            ["##option_form_fields##"]=Js(c.FieldsMetadata.Where(field => !field.Derived &&
                Enabled(field.Column.Source.Extra, "isAutoPostBack")).Select(field => field.Column.JsonName).ToArray()),
            ["//##refresh_child_tables##"]=RefreshChildren(children),
            ["//##insert_parent_id_value##"]=string.Join("\n",page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>$"that.entity.{scope.Column.JsonName}=that.parent_id;")),
            ["##save_layout_error##"]=tabs?"            this.revealDetailValidationError(err);\n":"",
            ["//##original_methods##"]=Runtime(c),["##table_name##"]=table.Source.TableName,["##table_camel_name##"]=GenerationModel.Camel(table.Source.TableName),["##page_sn##"]=page.Source.Id,
            ["##$uni-primary##"]=c.PrimaryColor,["##is_auto_back_on_mobile_save##"]=Enabled(page.Source.Extra,"isAutoBackOnMobileSave").ToString().ToLowerInvariant()
        };
        values["##parent_id_input##"]=textParent
            ?"typeof (e.parent_id || e.parentId) === 'string' ? (e.parent_id || e.parentId) : ''"
            :"originalRecordId(e.parent_id || e.parentId)";
        values["##parent_id_is_blank##"]=textParent
            ?"!isTextParentKey(this.parent_id)"
            :"utils.isBlank(this.parent_id) || this.parent_id === 'undefined' || this.parent_id === 'null'";
        values["##parent_id_query_value##"]=textParent?"encodeURIComponent(this.parent_id)":"this.parent_id";
        AddInFlightSaveRecovery(c,values);
        var result=Template("original-detail.vue.tpl");foreach(var (marker,value)in values)result=result.Replace(marker,value,StringComparison.Ordinal);
        if(Regex.IsMatch(result,"##[A-Za-z_$][A-Za-z0-9_$]*##"))throw new InvalidOperationException("原详情模板仍有未填充占位符。");return result;
    }
    /// <summary>原占位使用常显字段和第一个非空分组，跨列沿用详情字段设置。</summary>
    private static string DetailSkeleton(IReadOnlyList<OriginalDetailField> fields)
    {
        var groups = fields.Where(field => field.GroupKey.Length > 0).GroupBy(field => field.GroupKey).ToArray();
        var common = SkeletonFields(fields.Where(field => field.GroupKey.Length == 0));
        if (groups.Length == 0) return common;
        return common +
            $"<view class='yzp-detail-skeleton__tabs' aria-hidden='true'><view v-for='index in {groups.Length}' :key='index' class='yzp-detail-skeleton__bar' /></view>" +
            SkeletonFields(groups[0]);

        static string SkeletonFields(IEnumerable<OriginalDetailField> fields) => $$"""
<view v-for='(span, index) in {{Js(fields.Select(field => field.Span).ToArray())}}' :key='index' class='yzp-detail-skeleton__field' :style="$deviceInfo.is_pc ? {gridColumn: 'span ' + span} : null" aria-hidden='true'><view class='yzp-detail-skeleton__bar' /><view class='yzp-detail-skeleton__bar' /></view>
""";
    }

    /// <summary>原业务详情共用在途草稿。自动保存、再次失焦和保存后动作沿用原续发规则。</summary>
    private static void AddInFlightSaveRecovery(OriginalDetailContext context, Dictionary<string,string> replacements)
    {
        var writable = context.Page.Writable.Select(column => column.JsonName).ToArray();
        var business = context.Table.Source.IsFunctionTable != 1;
        var listEdit = business && Enabled(context.Page.Source.Extra,"isListEdit");
        var autoSave = !business ? [] :
            context.FieldsMetadata.Where(field => !field.ReadOnly && !field.Derived && Enabled(field.Settings.Extra,"isAutoSaveAfterChange"))
                .Select(field => field.Column.JsonName).Intersect(writable,StringComparer.Ordinal).ToArray();
        replacements["##save_capture##"] = "";
        replacements["##save_data##"] = "that.entity";
        replacements["##save_complete##"] = "";
        replacements["##save_pending##"] = "";
        replacements["##save_restore##"] = "";
        if (!business || writable.Length == 0 || !ChildrenCompilation.CanUpdate(context.Page) && context.Page.Source.IsNew != 1)
            return;

        var registerBlur = "";
        var completeBlur = "";
        var resumeBlur = "";
        if (listEdit)
        {
            context.Methods.AppendLine("""
    // 正在保存时只登记同一记录的实际失焦，普通输入本身不会触发下一笔。
    saveOriginalListEdit() {
      if (!this.saving) { this.saveEntity(); return; }
      this.permissionVersion++;
      const active = this._originalListEditSave;
      if (active?.current() && !this.readOnlyCondition) active.pending = true;
    },
""");
            registerBlur = "const listEditSave = { current: that.originalContext(), pending: false };\n        that._originalListEditSave = listEditSave;\n        ";
            completeBlur = "if (that._originalListEditSave === listEditSave) that._originalListEditSave = null;\n            ";
            resumeBlur = "listEditSave.pending || ";
            replacements["//##customer_button_handlers##"] = context.Methods.ToString();
        }
        var resume = resumeBlur + (autoSave.Length == 0 ? "" : Js(autoSave) + ".some(field => Object.prototype.hasOwnProperty.call(pending, field)) || ");
        replacements["##save_capture##"] = "const submitted = JSON.parse(JSON.stringify(that.entity));\n        let resumeSave;\n        " + registerBlur;
        // 自动与行内保存使用固定请求体。普通保存保持原整对象调用，单独保留比较快照。
        if (listEdit || autoSave.Length > 0) replacements["##save_data##"] = "submitted";
        replacements["##save_complete##"] = $$"""
          complete() {
            {{completeBlur}}if (resumeSave) that.$nextTick(() => { if (resumeSave()) that.saveEntity(successFunction, close); });
          },

""";
        replacements["##save_pending##"] = $$"""
// 只比较实际请求发出以后的可写字段。回执已经包含同一编辑时直接接受回显。
              const pending = Object.fromEntries({{Js(writable)}}.filter(field => {
                const actual = JSON.stringify(that.entity[field]);
                return actual !== JSON.stringify(submitted[field]) && actual !== JSON.stringify(res.data[field]);
              }).map(field => [field, that.entity[field]]));
""" + "\n              ";
        replacements["##save_restore##"] = $$"""
if (!that.readOnlyCondition && Object.keys(pending).length > 0) {
                // 保留服务器回显和新输入。返还操作结果，但在新输入保存前保持详情打开。
                that.entity = {...that.entity, ...pending};
                if ({{resume}}successFunction || close)
                  resumeSave = that.originalContext();
                that.emitDetailChange('save', res.data, method);
                return;
              }
""" + "\n              ";
    }
    /// <summary>读取原布局JSON且保留原模板文本，结构和引用统一交给共享规则验证。</summary>
    private static JsonElement Layout(PageModel page)
    {
        var text=Text(page.Source.Extra,"detailLayout");var value=Object(text.Length==0?"{\"version\":1,\"mode\":\"none\",\"groups\":[]}":text,"布局");
        return value;
    }
    /// <summary>原主子Tab/顺排结构，只有真实已读/已存父记录才能挂载；刷新子页不会写父表。</summary>
    private static string Children(OriginalDetailContext c,bool fixedButtonsWithChildren)
    {
        if(c.Children.Count==0)return "";
        var tabs=ChildrenCompilation.Tabs(c.Page);
        // 由父详情标识子表容器，移动样式只作用于这里挂载的列表。
        var childClass = fixedButtonsWithChildren ? "yzp-detail-children yzp-child-inline-actions" : "yzp-detail-children";
        var output=new StringBuilder($"<view v-if=\"originalChildrenReady\" class='{childClass}'>");
        if (tabs)
        {
            // 原项目扩展只控制页签的呈现。子页继续绑定已确认的父记录及原读写范围。
            c.Mixins.Add("project.detailPageMixins?.[" + Js(c.Page.Source.Id) + "] || {}");
            c.Data.Append("sonItems:").Append(Js(c.Children.Select(child => child.Page.Source.Name)))
                .Append(",sonPageIds:").Append(Js(c.Children.Select(child => child.Page.Source.Id))).Append(",currentSonItem:0,");
            c.Computed.AppendLine("""
visibleSonIndices() {
  const configured = 'hiddenChildPageIds' in this ? this.hiddenChildPageIds : null;
  const hidden = Array.isArray(configured) ? configured : [];
  return this.sonPageIds.map((_, index) => index).filter(index => !hidden.includes(this.sonPageIds[index]));
},
activeSonItem() {
  return this.visibleSonIndices.includes(this.currentSonItem) ? this.currentSonItem : this.visibleSonIndices[0];
},
""");
            c.Methods.AppendLine("onClickSonItem(e) { if(this.currentSonItem!==e.currentIndex)this.currentSonItem=e.currentIndex; },");
            output.Append("""
<view class="yzp-child-tabs"><scroll-view class="yzp-child-tabs__scroll" scroll-x><view class="yzp-child-tabs__inner">
<template v-for="index in visibleSonIndices" :key="index"><view class="yzp-child-tabs__item" :class="{'is-active':activeSonItem===index}" @click="onClickSonItem({currentIndex:index})"><text class="yzp-child-tabs__text">{{sonItems[index]}}</text></view></template>
</view></scroll-view></view><view class="yzp-child-content">
""");
        }
        if (c.Children.Any(child => child.ParentBusinessKey is not null))
            c.Data.Append("originalChildParentKeys:{},");
        for (var index=0;index<c.Children.Count;index++)
        {
            var child=c.Children[index];
            c.Import(child.Component,$"@/pages/yzp/{child.Table.Source.TableName}-list-{child.Page.Source.Id}.vue");
            var binding=":parent_id='id'";
            if (child.ParentBusinessKey is {} businessKey)
            {
                var value=$"originalChildParentKeys['{businessKey.JsonName}']";
                binding=$"v-if=\"{value}\" :parent_id=\"{value}\"";
            }
            output.Append(tabs?$"<view v-if=\"visibleSonIndices.includes({index})\" v-show=\"activeSonItem === {index}\">":"")
                .Append($"<{child.Component} :key=\"id + ':{child.Id}'\" {binding} :parentReadOnlyCondition='readOnlyCondition' :parent_page_sn='page_sn' :is_son_page='true' :child_page_open_type='{child.OpenType}' ref='{child.Component}' />")
                .Append(tabs?"</view>":"");
        }
        if(tabs)output.Append("</view>");return output.Append("</view><view v-else class='section-view'>为避免数据丢失，请先保存当前页面的数据，再维护子表。</view>").ToString();
    }
    /// <summary>保存回执可能改变业务键。等子组件收到新父键后再执行原刷新动作。</summary>
    private static string RefreshChildren(IReadOnlyList<ChildModel> children)
    {
        var calls=children.Select(child=>$"this.$refs.ChildList{child.Id}?.refreshData();").ToArray();
        if (children.All(child=>child.ParentBusinessKey is null)) return string.Join("\n",calls);
        return "const current=this.originalContext();\n      this.$nextTick(()=>{\n        if(!current()||!this.originalChildrenReady)return;\n        "+
            string.Join("\n        ",calls)+"\n      });";
    }

    /// <summary>原单表单标签模板，主表字段不因切组卸载。</summary>
    private const string GroupTabs="<view class='yzp-detail-groups' v-if='visibleDetailGroups.length'><scroll-view class='yzp-detail-groups__scroll' scroll-x :show-scrollbar='false' :scroll-into-view=\"'yzp-detail-group-' + activeDetailGroupKey\" scroll-with-animation><view class='yzp-detail-groups__inner' role='tablist'><view v-for='group in visibleDetailGroups' :key='group.key' :id=\"'yzp-detail-group-' + group.key\" class='yzp-detail-groups__item' :class=\"{'is-active':activeDetailGroupKey===group.key}\" role='tab' :aria-selected='activeDetailGroupKey===group.key' @click='selectDetailGroup(group.key)'>{{group.name}}</view></view></scroll-view></view>";
    /// <summary>嵌入原模板保持源码/CLI可搬移，不读取开发机器上的旧YZP文件。</summary>
    private static string Template(string name){var assembly=typeof(OriginalUniappDetailRenderer).Assembly;using var input=assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(resource=>resource.EndsWith("."+name,StringComparison.Ordinal)))!;using var reader=new StreamReader(input);return reader.ReadToEnd();}
    /// <summary>请求边界保留原整entity协议，只隔离在途请求、身份变化及未保存父记录，不裁剪字段。</summary>
    private static string Runtime(OriginalDetailContext c)
    {
        var keys=c.Children.Select(child=>child.ParentBusinessKey).OfType<ColumnModel>().DistinctBy(key=>key.Source.Id).ToArray();
        var readKeys="";
        if (keys.Length>0)
        {
            var fields=keys.Select(key=>
            {
                var field=Js(key.JsonName);
                // VO 的 INT 是 JSON 数字，在子页路由之前转换。文本和 BIGINT 保留响应原文。
                var read=key.Type switch
                {
                    "int?" => "Number.isInteger(value)&&value>0&&value<=2147483647?String(value):''",
                    "string?" => "isTextParentKey(value)?value:''",
                    _ => "typeof value==='string'&&/^[1-9][0-9]*$/.test(value)?value:''"
                };
                return $"[{field},value=>{read}]";
            });
            // 只在读/存回执确认记录 ID 后取值，正在编辑的表单不能切换子页范围。
            readKeys="this.originalChildParentKeys=this.recordReady?Object.fromEntries(["+
                string.Join(",",fields)+"].map(([field,read])=>[field,read(this.entity[field])])):{};";
        }
        // 仅原详情读写回显需要读取 JSON 原文。常量字段的所有选项统一按文本匹配。
        var decimalFields = c.Page.Readable.Where(column => column.Type == "decimal?").ToDictionary(
            column => column.JsonName, column => column.Source.ControlKind is "ConstList" or "ConstDownList", StringComparer.Ordinal);
        var decimalResponse = decimalFields.Count == 0 ? "" :
            $"...(read||method==='POST'&&[{Js(c.Api + "/add")},{Js(c.Api + "/update")}].includes(route)?{{decimalResponseFields:{Js(decimalFields)}}}:{{}}),";
        return Template("original-detail.methods.js.tpl")
            .Replace("##defaults##",c.Defaults.ToString(),StringComparison.Ordinal)
            .Replace("##api##",Js(c.Api),StringComparison.Ordinal)
            .Replace("##button_parent_query##", c.HasParentScopedBusinessButton ? "+that.buildParentIdQuery()" : "", StringComparison.Ordinal)
            .Replace("##confirm_prepare##", c.HasConfirmableButton ? " let confirmationPending=true;\n" : "", StringComparison.Ordinal)
            .Replace("##confirm_claim##", c.HasConfirmableButton ? "if(!confirmationPending)return;confirmationPending=false;" : "", StringComparison.Ordinal)
            .Replace("##decimal_response_fields##",decimalResponse,StringComparison.Ordinal)
            .Replace("##writable##",Js(c.Page.Writable.Select(column=>column.JsonName)),StringComparison.Ordinal)
            .Replace("##reset_child_parent_keys##",keys.Length==0?"":"this.originalChildParentKeys={};",StringComparison.Ordinal)
            .Replace("##read_child_parent_keys##",readKeys,StringComparison.Ordinal);
    }
}
