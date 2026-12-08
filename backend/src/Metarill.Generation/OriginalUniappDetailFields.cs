using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using static Metarill.Generation.OriginalDetailContext;

namespace Metarill.Generation;

/// <summary>逐项移植原GenerateDetail字段分支；控件标签/props/events沿用v8，不依赖简化ControlRenderer。</summary>
internal static class OriginalUniappDetailFields
{
    /// <summary>输出原字段容器、默认值、校验、只读计算及事件，分组仅v-show不卸载表单项。</summary>
    internal static void Render(OriginalDetailContext c, OriginalDetailField f, string group, bool tabs)
    {
        var column = f.Column; var name = column.JsonName; var ro = name + "ReadOnly";
        var visible = Text(column.Source.Extra, "visibleCondition"); var description = Text(column.Source.Extra, "description");
        var bindings = OriginalVisibilityCompilation.DetailOptions(c.Model,c.Table,c.Page,visible);
        var visibilityConfig = string.Concat(bindings.Select(binding => ", " + binding.Key + ": " + Html(Js(binding.Value))));
        var span = f.Span > 1 ? $" style='grid-column: span {f.Span};'" : "";
        var grouped = tabs ? $" id='yzp-detail-field-{name}'" + (group.Length > 0 ? $" v-show='activeDetailGroupKey === {Html(Js(group))}'" : "") : "";
        c.Fields.AppendLine($"<uni-forms-item label='{Html(column.Source.Name)}' name='{name}' {(f.Required && !f.ReadOnly ? "required" : "")}{span}{grouped} v-if='!loadEntitySuccess || $yzp.isColumnVisible({{visibleCondition: {Html(Js(visible))}{visibilityConfig}}}, entity)'>");
        if(f.Derived)
        {
            c.Readonly.Append(name).Append(":true,");c.Defaults.Append(name).Append(":null,");c.Computed.AppendLine($"{ro}() {{ return true; }},");
            c.Fields.AppendLine($"<text>{{{{readonlyDisplayText(entity.{name})}}}}</text></uni-forms-item>");return;
        }
        c.Readonly.Append(name).Append(':').Append(f.ReadOnly ? "true" : "false").Append(',');
        c.Computed.AppendLine($"{ro}() {{ return this.readOnlyCondition || this.entity_column_readonly.{name}; }},");
        c.Defaults.Append(name).Append(':').Append(Default(f)).Append(',');
        Rules(c, f);
        var content = f.ReadOnly && PlatformCustomerHistory.StoredLabel(c.Table, c.Page, column) is { } label
            ? $"<text>{{{{readonlyDisplayText(entity.{label})}}}}</text>"
            : Control(c, f, ro, description);
        c.Fields.AppendLine(content);
        if (description.Length > 0 && column.Source.ControlKind is not ("Image" or "MultiImage")) c.Fields.AppendLine($"<view class='input-tips'>{Html(description)}</view>");
        c.Fields.AppendLine("</uni-forms-item>");
        var watch = new StringBuilder();
        if (Enabled(column.Source.Extra, "isAutoPostBack")) watch.Append($"var parameters=uni.getStorageSync(this.formParametersName)||{{}}; parameters.{GenerationModel.Camel(c.Table.Source.TableName)}=parameters.{GenerationModel.Camel(c.Table.Source.TableName)}||{{}}; parameters.{GenerationModel.Camel(c.Table.Source.TableName)}.{name}=newVal; uni.setStorageSync(this.formParametersName,parameters); this.scheduleOriginalOptions();");
        // 配置自动保存的字段只处理真正可编辑的本地变更；服务器回显不能再次触发保存。
        if (!f.ReadOnly && Enabled(f.Settings.Extra, "isAutoSaveAfterChange"))
            watch.Append($"if(this.loadEntitySuccess && !this._applyingServerForm && !this.{ro} && JSON.stringify(newVal)!==JSON.stringify(oldVal)) this.saveEntity();");
        if (watch.Length > 0) c.Watches.AppendLine($"'entity.{name}'(newVal,oldVal) {{ if(!this._alive || this.readOnlyCondition) return; {watch} }},");
    }

    /// <summary>原详情默认值按字段明细保留；数组控件首次新增使用数组，读取已有null不在此处改写。</summary>
    private static string Default(OriginalDetailField f)
    {
        if (MetadataFormDefault.StartsWithEmptyArray(f.Column.Source)) return "[]";
        // 配置中的零字节字面量转换为原表单与请求使用的空 Base64 文本。
        if (f.Column.Type == "byte[]?" && f.Default == Metarill.Core.Contracts.BinaryFieldValue.EmptyDefault) return Js("");
        switch (MetadataFormDefault.ReadScalar(f.Column.Source, f.Default))
        {
            // 布尔选项用数字 0／1，普通布尔字段用 JSON 布尔值。
            case bool flag:
                return BackendRenderer.UsesBooleanOptionWireFormat(f.Column)
                    ? (flag ? "1" : "0")
                    : (flag ? "true" : "false");
            case decimal amount:
                var text = Js(DecimalText(amount));
                return f.Column.Source.ControlKind is "ConstList" or "ConstDownList" ? text : $"yzp.decimalFormValue({text})";
            case double floating:
                return floating == 0 ? "0" : ExactNumericValue.FormatDouble(floating);
            case long integer:
                var value = integer.ToString(CultureInfo.InvariantCulture);
                // 64 位整数和级联 ID 继续用字符串，避免浏览器舍入。
                return f.Column.Type == "int?" && f.Column.Source.ControlKind != "CascadeTree" ? value : Js(value);
        }
        if (f.Column.Type == "bool?") return "null";
        if (f.Column.IsMonthDate && DateTime.TryParseExact(f.Default, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            return Js(month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        // 默认值继续通过原 v-model 提交，使用宿主可无损接收微秒的 ISO 文本。
        if (f.Column.Type == "DateTime?" && f.Column.Source.ControlKind is "date" or "date_time")
        {
            var dateOnly = f.Column.Source.LogicalType.Equals("date", StringComparison.OrdinalIgnoreCase);
            if (global::Metarill.Core.Contracts.CalendarColumnDefault.TryParse(f.Default, dateOnly, out var calendar))
                return Js(global::Metarill.Core.Contracts.CalendarColumnDefault.Format(calendar, dateOnly));
        }
        return Js(f.Default);
    }
    /// <summary>恢复原必填、长度、整数和小数校验，字段只读不产生必填规则。</summary>
    private static void Rules(OriginalDetailContext c, OriginalDetailField f)
    {
        var rules = new List<object>();
        if (f.Required && !f.ReadOnly) rules.Add(new { required = true, errorMessage = f.Column.Source.Name + "为必填项" });
        if (f.Column.Type == "string?" && f.Column.Source.ControlKind is not ("List" or "CascadeTree") && int.TryParse(InputLength(c,f), out var maximum) && maximum > 0) rules.Add(new { maxLength = maximum, errorMessage = "长度需在{maxLength}个字符以内" });
        else if (f.Column.Type is "long" or "long?" or "int?") rules.Add(new { pattern = "^-?\\d+$", errorMessage = "只能输入整数" });
        else if (f.Column.Type is "decimal?" or "double?") rules.Add(new { format = "number", errorMessage = "只能输入数字" });
        c.Rules.Append(f.Column.JsonName).Append(":{rules:").Append(Js(rules)).Append("},");
    }
    /// <summary>平台原页面保留原输入上限，数据库按原容量接收联接路径与配置数据。</summary>
    private static string InputLength(OriginalDetailContext c, OriginalDetailField f)
    {
        if (f.Column.IsPoint) return "max";
        if (ManagerCredentialCompilation.IsOriginal(c.Table, c.Page) && ManagerCredentialCompilation.IsPassword(c.Table, f.Column))
            return "50";

        return (c.Page.Source.Id, f.Column.Source.Id) switch
        {
            ("1870796062470516738" or "7097193256583168", "1675765999312535554") => "50",
            ("1870796062470516738" or "7097193256583168" or "2123324900609867777", "1675765996867256321") => "500",
            ("1870796062470516738" or "7097193256583168" or "2123324900609867777", "1774021578269784000") => "2000",
            ("6217715532627968", "1670726649755389953") => "50",
            ("6218036784398336", "1676901027559944194" or "1676901027815796738" or "1676901027941625858") => "50",
            _ => f.Column.Source.ColumnLength,
        };
    }
    /// <summary>原只读选择显示为文本，编辑态才挂载原选择控件。</summary>
    private static string Choice(string ro, string display, string control) => $"<text v-if='{ro}'>{{{{{display}}}}}</text><template v-if='!{ro}'>{control}</template>";
    private static string Hidden(OriginalDetailField f) => $"<uni-easyinput style='display: none;' v-model='entity.{f.Column.JsonName}' maxlength='{Html(f.Column.Source.ColumnLength)}' />";

    /// <summary>保留每个原控件分支，未知控件明确拒绝，不以只读占位冒充完成。</summary>
    private static string Control(OriginalDetailContext c, OriginalDetailField f, string ro, string description)
    {
        var column = f.Column; var name = column.JsonName; var kind = column.Source.ControlKind; var primary = c.PrimaryColor;
        switch (kind)
        {
            case "date_time": return $"<uni-datetime-picker type='datetime' v-if='!{ro}' v-model='entity.{name}' /><text v-if='{ro}'>{{{{entity.{name}}}}}</text>";
            case "date": return $"<uni-datetime-picker type='date' :disabled='{ro}' v-model='entity.{name}' />";
            case "month": case "Month":
                // 日期保存月首；字符串保持原年月文本。内层输入只显示，不接受键盘输入。
                var month = $"entity.{name} ? String(entity.{name}).substring(0,7) : \"\"";
                var day = column.IsMonthDate ? "+'-01'" : "";
                c.Methods.AppendLine($"{name}MonthChange(e) {{ if(this.{ro})return; const value=e?.detail?.value; this.entity.{name}=value ? String(value).slice(0,7){day} : ''; }},");
                return $"<picker mode='date' fields='month' :value='{month}' :disabled='{ro}' @change='{name}MonthChange'><uni-easyinput primaryColor=\"{primary}\" disabled :class=\"{ro} ? '' : 'can-read'\" :value='{month}' suffixIcon='bottom' /></picker>";
            case "time":
                // 原输入组件的清空/键盘事件必须回写实体；保留picker和全部显示属性，只读迟到事件不改值。
                c.Methods.AppendLine("// 原时间控件输入与选择共用绑定，保留文本精度和明确清空。");
                c.Methods.AppendLine($"{name}TimeChange(value) {{ if(!this._alive || this.{ro}) return; this.entity.{name}=value; }},");
                return $"<picker mode='time' :disabled='{ro}' :value='entity.{name}' @change='{name}TimeChange($event.detail.value)'><uni-easyinput :disabled='{ro}' :model-value='entity.{name}' @update:modelValue='{name}TimeChange' /></picker>";
            case "ConstList": case "ConstDownList":
                var choices = f.Detail.Split(',').Select(token => token.Split('|', 2)).Select(pair => new { text = pair[0], value = ConstValue(column, pair.Length == 2 ? pair[1] : pair[0]) }).ToArray();
                c.Data.Append(name).Append("Range:").Append(Js(choices)).Append(',');
                return Choice(ro, $"entity.{name}Show", kind == "ConstList" ? $"<uni-data-checkbox :disabled='{ro}' v-model='entity.{name}' :localdata='{name}Range' />" : $"<zxz-uni-data-select v-model='entity.{name}' :localdata='{name}Range' filterable :disabled='{ro}' />");
            case "CheckBox": return Choice(ro, $"(($checkboxRange || [])[entity.{name}==null?0:entity.{name}] || {{}}).text || ''", $"<uni-data-checkbox :disabled='{ro}' v-model='entity.{name}' :localdata='$checkboxRange' />");
            case "List":
                var list = Stem(column) + "_list"; var handler = FixedOptionCatalogCompilation.Resolve(c.Model,c.Page,column).Definition is not null ? Stem(column) + "SelectChange" : name + "DetailChange"; var display = ListDisplayField(c.Model, c.Table, c.Page, column, f.Detail);
                c.Data.Append(list).Append(":[],");
                var remote = OriginalRemoteOptionsCompilation.Definition(c.Model, c.Page, column, list, false, out var optionDetail);
                if(remote is null)InitList(c,f,list,false);
                else
                {
                    c.RemoteOptions.Add(remote);var method="loadOriginalOptions"+column.Source.Id;
                    c.Methods.AppendLine($"{method}() {{this.loadOriginalRemoteOptions({Js(column.Source.Id)});}},");
                    (Enabled(column.Source.Extra,"isAutoPostBackQuery")?c.DynamicInit:c.Init).AppendLine($"that.{method}();");
                }
                var cascadeChange=SharedCrossTableRenderer.FrontendForList(c.Model,c.Table,c.Page,column);
                var adminForCustomMenu = column.Source.Id == CustomPageMenuDisplayRenderer.AdminColumnId
                    && CustomPageMenuDisplayRenderer.Applies(c.Table,c.Page);
                if(adminForCustomMenu)
                {
                    // 受控选择器先清除旧后台的目录，再更新已选后台和其原名称回显。
                    var displayChange = display == name ? "" : $" this.entity.{display}=item?.name ?? '';";
                    c.Methods.AppendLine($"{handler}(item) {{ if(this.{ro}) return; const id=item?.id ?? ''; if(String(this.entity.{name} ?? '')!==String(id)){{this.entity.configFirstMenuId=null;this.entity.configFirstMenuName='';}} this.entity.{name}=id;{displayChange} }},");
                }
                else if(cascadeChange is null)
                    c.Methods.AppendLine($"{handler}(item) {{ if(this.{ro}) return; this.entity.{name}=item ? item.id : ''; {(display == name ? "" : $"this.entity.{display}=item ? item.name : '';")} }},");
                else
                {
                    // 原选择器先发 modelValue 再发 change，需在 change 里一次提交新值和清理，才能比较旧上级。
                    var incoming=$"{{{name}:item ? item.id : ''{(display==name?"":$",{display}:item ? item.name : ''")}}}";
                    c.Methods.AppendLine($"{handler}(item) {{ if(this.{ro}) return; const value={incoming}; {cascadeChange} }},");
                }
                var binding=cascadeChange is null && !adminForCustomMenu?"v-model":":model-value";
                var disabled=CustomPageMenuDisplayRenderer.Displays(c.Table,c.Page,column) ? ro+" || !entity.yzAdminTypeId" : ro;
                return Choice(ro, $"readonlyDisplayText(entity.{display})", $"<zxz-uni-data-select {binding}='entity.{name}' :localdata='{list}' filterable :disabled='{disabled}' dataKey='name' dataValue='id'{(remote is null ? "" : OriginalRemoteOptionsCompilation.Attributes(column))}{(optionDetail ? " show-option-detail" : "")} @change='{handler}' />");
            case "MultiCheckBoxDatabase":
                var formCheckbox=c.Table.Source.IsFunctionTable==1?DatabaseCheckboxCompilation.Resolve(c.Model,c.Table,c.Page,column).Definition:null;
                var checkboxDisplay=formCheckbox?.Names?.JsonName??c.DisplayField(column);
                // 功能表无保存回执。候选回读和原change事件使用同一身份下的显示名称。
                var updateNames=formCheckbox is null?"":$" const labels=new Map(this.{name}List.map(item=>[String(item.id),item.name]));this.entity.{checkboxDisplay}=yzp.relationArray(this.entity.{name}).map(id=>labels.get(String(id))??null);";
                var changeAfterAll=formCheckbox is null?"":$" this.{name}Change();";
                c.Data.Append(name).Append("List:[],").Append(name).Append("SelectAll:[],"); InitList(c, f, name + "List", true);
                c.Methods.AppendLine($$$"""
{{{name}}}SelectAllChange() { if(this.{{{ro}}}) return; this.entity.{{{name}}}=this.{{{name}}}SelectAll==1 ? this.{{{name}}}List.map(item=>item.id) : [];{{{changeAfterAll}}} },
{{{name}}}Change() { this.{{{name}}}SelectAll=JSON.stringify(this.{{{name}}}List.map(item=>String(item.id)).sort())===JSON.stringify(yzp.relationArray(this.entity.{{{name}}}).map(String).sort()) ? [1] : [];{{{updateNames}}} },
""");
                return Choice(ro, $"readonlyDisplayText(entity.{checkboxDisplay})", $"<view><uni-data-checkbox multiple v-model='{name}SelectAll' :disabled='{ro}' :localdata='$multiCheckboxRange' @change='{name}SelectAllChange' /></view><uni-data-checkbox multiple v-model='entity.{name}' :disabled='{ro}' :localdata='{name}List' @change='{name}Change' />") + Hidden(f);
            case "TextArea":
                // 只读时沿用原 V8 文本展示，保留换行并允许连续长文本在字段内折行。
                var maximum = InputLength(c,f);
                return $"<uni-easyinput primaryColor=\"{primary}\" v-if='!{ro}' type='textarea' maxlength='{(maximum == "max" ? "-1" : Html(maximum))}' v-model='entity.{name}' />\n"
                    + $"<text v-else style='max-width: 100%; white-space: pre-wrap; overflow-wrap: anywhere;'>{{{{entity.{name}}}}}</text>";
            case "CustomControl":
                if (!IsCustomTag(f.Detail)) throw new InvalidOperationException("原详情自定义组件名称无效。");
                c.Methods.AppendLine($"receive{column.Source.Id}(newEntity) {{ if(this.{ro}) return; this.entity=newEntity; }},");
                return $"<{f.Detail}{(f.Detail == "yzp-table-storage-mode" ? "" : $" v-if='!{ro}'")} :entity=\"entity\" :record-id=\"id\" :readonly=\"{ro}\" @receive=\"receive{column.Source.Id}\" />";
            case "FileLibrary": return FileLibrary(c, f, ro);
            case "IntenetImage": return $"<image class='internet-img' mode='widthFix' :src='entity.{name}'></image>";
            case "Base64Image": return $"<image class='base64img' mode='widthFix' :src='entity.{name}'></image>" + Hidden(f);
            case "Image": case "MultiImage": case "Upload": case "Video": return Upload(c, f, ro, description);
            case "SelectPage": case "MultiSelectPage": return OriginalUniappDetailSelection.Render(c, f, ro);
            case "CascadeTree": return Cascade(c, f, ro);
            case "RTF":
                c.Import("YzpRtfPreview", "@/components/yzp-rtf-preview/yzp-rtf-preview.vue");
                c.Methods.AppendLine($$$"""
{{{name}}}RtfDo(action) { if(!['edit','review'].includes(action) || action==='edit' && this.{{{ro}}}) return; const current=this.originalContext(), original=this.entity.{{{name}}}, text=original??'', that=this; uni.navigateTo({url:'/pages/main/rtf/rtf?action='+action,events:{onReceiveRtf(rtf){that.permissionVersion++;if(action==='edit' && !that.{{{ro}}} && current() && typeof rtf==='string' && rtf!==text) that.entity.{{{name}}}=rtf;}},success(result){if(current())result.eventChannel.emit('sendRtf',{data:text});}}); },
""");
                return Hidden(f) + $"<view class='rtf-buttons'><button size='mini' @click=\"{name}RtfDo('review')\">预览</button><button size='mini' v-if='!{ro}' @click=\"{name}RtfDo('edit')\">编辑</button></view><yzp-rtf-preview :html='entity.{name}' />";
            // 原V8样板用Text表达默认文本框，保持与原空类型相同的HTML和数值输入行为。
            case "": case "Text":
                var blur = EditorBlur(c);
                return $"<uni-easyinput primaryColor=\"{primary}\" v-if='!{ro}' v-model='entity.{name}' {(column.Type == "string?" ? $"maxlength='{(InputLength(c,f) == "max" ? "-1" : Html(InputLength(c,f)))}'" : "")} {(column.Type is "int?" or "decimal?" or "double?" ? "type='number'" : "")} {blur} /><text v-if='{ro}'>{{{{entity.{name}}}}}</text>";
            default: throw new InvalidOperationException("原详情尚无该控件的完整移植分支：" + kind);
        }
    }
    /// <summary>业务列表行内保留原失焦事件。功能表继续使用仅校验的原入口。</summary>
    private static string EditorBlur(OriginalDetailContext context) =>
        !Enabled(context.Page.Source.Extra,"isListEdit") ? "" :
        context.Table.Source.IsFunctionTable == 1 ? "@blur='saveEntity()'" : "@blur='saveOriginalListEdit()'";

    /// <summary>下拉仍调用原findNameId与formParameters协议；只为迟到响应增加组件范围核验。</summary>
    private static void InitList(OriginalDetailContext c, OriginalDetailField f, string list, bool checkbox)
    {
        var column = f.Column; var endpoint = c.Api + "/findNameId" + GenerationModel.Pascal(Stem(column)) + column.Source.Id;
        var relation=checkbox?null:RelationCompilation.ForPage(c.Model,c.Page).SingleOrDefault(item=>item.SourceColumn.Source.Id==column.Source.Id);
        var context=relation is null?null:ControlRenderer.RelationContext(c.Page,relation,false);
        var method="loadOriginalOptions"+column.Source.Id;
        var dynamic=Enabled(column.Source.Extra,"isAutoPostBackQuery");
        var checkboxModel = checkbox ? DatabaseCheckboxCompilation.Resolve(c.Model,c.Table,c.Page,column).Definition : null;
        var checkboxParent=(checkboxModel?.FormParentField??checkboxModel?.FunctionParentField)?.JsonName;
        var targetField=context?.TargetParentField??checkboxParent;
        var target=targetField is {} parent?"that.entity."+parent:context?.SameParent==true?"that.parent_id":null;
        var form = DatabaseCheckboxCompilation.LiveDetailForm(column, checkboxModel) is { } forms
            ? WatchLinkedCheckboxForm(c,column,forms,method,checkboxParent)
            : null;
        var captureForm=form is null?"":$"const optionForm=that.{form}();if(optionForm===null)return;";
        var currentForm=form is null?"":$"&&optionForm===that.{form}()";
        var parameters=form is null?"that.originalOptionParameters()":"JSON.parse(optionForm)";
        var parentData=checkboxParent is not null?"parentId:optionParent,":
            "parentId:that.parent_id,"+(target is null?"":"targetParentId:optionParent,");
        var load = context?.UnresolvedTarget==true
            ? "that."+list+"=[];uni.showModal({showCancel:false,content:'关联目标父范围尚未明确，不能加载候选项'});"
            : "(()=>{that._originalOptions=that._originalOptions||{};const optionSequence=(that._originalOptions["+Js(column.Source.Id)+"]||0)+1;that._originalOptions["+Js(column.Source.Id)+"]=optionSequence;const optionParent="+(target is null?"null":"String("+target+"??'')")+";"+captureForm+"that.requestOriginalOptions({url:"+Js(endpoint)+",isCurrent:()=>optionSequence===that._originalOptions["+Js(column.Source.Id)+"]&&"+(target is null?"true":"optionParent===String("+target+"??'')")+currentForm+",data:{"+parentData+"formParameters:"+parameters+(f.ReadOnly?",id:that.entity."+column.JsonName:",...(that.readOnlyCondition?{id:that.entity."+column.JsonName+"}:{})")+"},method:'POST',sendSessionId:true,success(res){if(res.code===200){that."+list+"=res.data||[];"+(checkbox?"that."+column.JsonName+"Change();":"")+"}else uni.showModal({showCancel:false,content:res.msg});}});})();";
        // 独立父字段即使没有开启旧联动标志，也必须失效原候选缓存；实体的已选ID/名称不被清空。
        if(targetField is not null)
        {
            var key=Js(column.Source.Id);
            if(form is null)c.OptionWatchers.AppendLine($$$"""
this.$watch(()=>this.entity.{{{targetField}}},()=>{this.{{{list}}}=[];this._originalOptions=this._originalOptions||{};const sequence=(this._originalOptions[{{{key}}}]||0)+1;this._originalOptions[{{{key}}}]=sequence;const current=this.originalContext(),parent=this.entity.{{{targetField}}};this.$nextTick(()=>{if(current()&&parent===this.entity.{{{targetField}}}&&sequence===this._originalOptions[{{{key}}}])this.{{{method}}}();});},{flush:'sync'});
""");
            var textParent = checkboxModel?.UsesFunctionTextParent == true;
            var int32Parent = checkboxModel?.UsesFunctionInt32Parent == true;
            c.UsesTextParentKeyCheck |= textParent;
            c.UsesInt32ParentKeyCheck |= int32Parent;
            // 只按目标发布键的位宽检查请求，表单值保留原类型供业务按钮使用。
            var invalidParent = textParent ? "!isTextParentKey(optionParent)" : int32Parent ? "!isInt32ParentKey(optionParent)" :
                "!/^[1-9][0-9]{0,18}$/.test(optionParent)||optionParent.length===19&&optionParent>'9223372036854775807'";
            var guard = $"if(!that._alive||!that.permissionsReady||that.id&&!that.recordReady||{invalidParent})return;";
            load=load.Replace(";that.requestOriginalOptions({", ";"+guard+"that.requestOriginalOptions({",StringComparison.Ordinal);
        }
        c.Methods.AppendLine($"{method}() {{if(!this.canLoadOriginalOptions())return;const that=this;that.{list}=[];{load}}},");
        if(form is null)(dynamic?c.DynamicInit:c.Init).AppendLine($"that.{method}();");
    }
    /// <summary>原联动复选使用当前详情的已编译槽，首次读回和同一轮字段变化统一触发一次。</summary>
    private static string WatchLinkedCheckboxForm(OriginalDetailContext c,ColumnModel column,IReadOnlyList<RelationFormBinding> forms,string load,string? parentField)
    {
        var method="originalCheckboxForm"+column.Source.Id;
        var table=Js(GenerationModel.Camel(c.Table.Source.TableName));
        var fields=forms.Select(binding=>binding.Column).DistinctBy(field=>field.JsonName).ToArray();
        var entries=string.Join(",",fields.Select(field=>Js(field.JsonName)).Select(field=>$"[{field}]:this.entity[{field}]"));
        var nonText=Js(fields.Where(field=>field.Type!="string?").Select(field=>field.JsonName));
        var outputs = forms.Where(binding => binding.FromFormOutput).Select(binding => binding.Column.JsonName).Distinct().ToArray();
        var missingOutput = outputs.Length == 0 ? "" :
            " ||\n     " + Js(outputs) + ".some(key=>fields[key]==null || typeof fields[key]==='string' && !fields[key].trim())";
        c.Methods.AppendLine($$$"""
{{{method}}}() {
  if(!this.permissionsReady || !this._alive{{{(c.Table.Source.IsFunctionTable==1?"":" || this.readOnlyCondition")}}}) return null;
  const fields={{{{entries}}}};
  if(Object.values(fields).includes(undefined) ||
     {{{nonText}}}.some(key=>typeof fields[key]==='string' && !fields[key].trim()){{{missingOutput}}}) return null;
  return JSON.stringify({[{{{table}}}]:fields});
},
""");
        // 监听实体引用与固定槽，区分同值回读、实例切换和当前表单编辑；不读取其他实例的页面缓存。
        if(parentField is null)
            c.OptionWatchers.AppendLine($"this.$watch(()=>[this.entity,this.{method}()],()=>this.{load}(),{{flush:'post'}});");
        else
            c.OptionWatchers.AppendLine($"this.$watch(()=>[this.entity,this.{method}(),this.entity.{parentField}],(current,previous)=>{{if(current[2]!==previous[2])this.{column.JsonName}List=[];this.{load}();}},{{flush:'post'}});");
        return method;
    }
    /// <summary>常量小数和长整数按文本匹配，避免原下拉的宽松比较将相邻高精度值认成同一选项。</summary>
    internal static object? ConstValue(ColumnModel column, string value) => column.Type switch
    {
        "string?" => value,
        "long" or "long?" => value.Length==0?null:long.Parse(value,NumberStyles.Integer,CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        "int?" => value.Length==0?null:int.Parse(value,NumberStyles.Integer,CultureInfo.InvariantCulture),
        "decimal?" => value.Length == 0 ? null : DecimalText(column, value),
        "bool?" => value.Length == 0 ? null : BackendRenderer.ReadBooleanConstant(column, value) ? 1 : 0,
        "double?" => value.Length == 0 ? null : BackendRenderer.ReadDoubleConstant(column, value),
        _ => throw new InvalidOperationException("原详情常量值与字段类型不符："+column.Source.ColumnName)
    };

    /// <summary>原控件使用等值规范文本匹配常量，编译时拒绝会舍入的配置。</summary>
    private static string DecimalText(ColumnModel column, string value) => ExactNumericValue.TryDecimal(value, out var number)
        ? DecimalText(number)
        : throw new InvalidOperationException("原详情小数无法精确表示：" + column.Source.ColumnName);

    private static string DecimalText(decimal number) => number.ToString("0.############################", CultureInfo.InvariantCulture);
    private static string Stem(ColumnModel column) => column.Source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) ? column.Source.ColumnName[..^4] : column.Source.ColumnName.EndsWith("_id", StringComparison.Ordinal) ? column.Source.ColumnName[..^3] : column.Source.ColumnName;

    /// <summary>文件库沿用原v-model、上下文和全部控件props，默认保护访问与可信后端一致。</summary>
    private static string FileLibrary(OriginalDetailContext c, OriginalDetailField f, string ro)
    {
        var d = Object(f.Detail, "文件库"); var access = Property(d, "accessMode", "PROTECTED"); if (access is not ("PUBLIC" or "PROTECTED")) throw new InvalidOperationException("文件库访问模式无效。");
        var maximum = d.TryGetProperty("maxCount", out var count) ? Integer(count, 9) : 9; var size = d.TryGetProperty("maxSizeMb", out var bytes) ? Integer(bytes, 50) : 50;
        // 原V8的单独*原样交给文件组件；混合通配及未知类型仍拒绝。
        var accept = Property(d, "accept", "image,file,video"); if (maximum < 1 || size is < 1 or > 10240 || accept != "*" && accept.Split(',').Any(item => item is not ("image" or "file" or "video"))) throw new InvalidOperationException("文件库配置无效。");
        var extensions = d.TryGetProperty("extensions", out var exts) && exts.ValueKind != JsonValueKind.Null ? exts.GetRawText() : "[]";
        return $"<yzp-file-library v-model='entity.{f.Column.JsonName}' config-column-id='{f.Column.Source.Id}' page-id='{c.Page.Source.Id}' table-id='{c.Table.Source.Id}' :record-id='id' :parent-id='parent_id' :parent-page-sn='parent_page_sn' access-mode='{access}' accept='{Html(accept)}' :max-count='{maximum}' :max-size-mb='{Math.Min(size,100)}' :extensions='{Html(extensions)}' :allow-library='{(!d.TryGetProperty("allowLibrary", out var allow) || allow.ValueKind != JsonValueKind.False).ToString().ToLowerInvariant()}' :crop-images='{(d.TryGetProperty("cropImages", out var crop) && crop.ValueKind == JsonValueKind.True).ToString().ToLowerInvariant()}' :readonly='{ro}' primary-color=\"{c.PrimaryColor}\" />";
    }
    /// <summary>原文件选择、裁切和顺序上传共享详情范围，失效的选择和回执不能写入当前详情。</summary>
    private static string Upload(OriginalDetailContext c, OriginalDetailField f, string ro, string description)
    {
        var name=f.Column.JsonName; var kind=f.Column.Source.ControlKind; var limit=9; var crop=false;
        if (kind is "Image" or "MultiImage")
        {
            // 原数字明细或损坏的旧图片配置回落到默认数量且不裁切。
            JsonElement detail;
            try { detail = Object(f.Detail, "图片"); }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { detail = default; }
            if (detail.ValueKind == JsonValueKind.Object)
            {
                if (detail.TryGetProperty("limit", out var value)) limit = Integer(value, 9);
                if (limit <= 0) limit = 9;
                crop = detail.TryGetProperty("cropImages", out var option) && option.ValueKind == JsonValueKind.True;
            }
        }
        else if (!string.IsNullOrWhiteSpace(f.Detail) && !int.TryParse(f.Detail,out limit)) throw new InvalidOperationException("原附件/视频数量必须为整数。");
        if(limit is < 1 or > 100)throw new InvalidOperationException("原上传数量上限无效。");
        var single = kind == "Image";
        var capture = single ? $"const upload=Symbol();that._{name}Upload=upload;" : "";
        var sameSelection = single ? $"&&that._{name}Upload===upload" : "";
        var assign = single ? $"that.entity.{name}=[uploadedResults[0]];"
            : $"const old=Array.isArray(that.entity.{name})?that.entity.{name}.slice():[];that.entity.{name}=old.concat(uploadedResults);";
        c.Methods.AppendLine($$$"""
{{{name}}}CaptureFileSelection() { const current=this.originalContext();return ()=>current()&&!this.{{{ro}}}; },
{{{name}}}FileSelect(e) { if(this.{{{ro}}})return; const that=this,current=this.originalContext();{{{capture}}}
 const active=()=>current()&&!that.{{{ro}}}{{{sameSelection}}};
 yzp.uploadSelectedFiles(e,{cropImages:{{{crop.ToString().ToLowerInvariant()}}},isCurrent:active},function(uploadedResults){that.permissionVersion++;if(!active() || !uploadedResults?.length)return; {{{assign}}}}); },
""");
        // 单图组件收发对象，旧页 entity 始终使用由一个文件组成的数组或 null。
        if (single)
            c.Methods.AppendLine($"{name}PickerChange(file) {{ if(this.{ro})return; this._{name}Upload=null;this.entity.{name}=file?[file]:null; }},");
        var media = kind == "Video" ? "file-mediatype='video' file-extname='mp4'" : kind == "Upload" ? "file-mediatype='all'" : ":imageStyles='$imageStyles'";
        var picker = single
            ? $"return-type='object' :model-value='Array.isArray(entity.{name}) ? entity.{name}[0] || null : null' @update:modelValue='{name}PickerChange'"
            : $"limit='{limit}' v-model='entity.{name}'";
        // 原选择器仅返回本地文件，后续统一由 Metarill 上传和回写。
        return $"<uni-file-picker {media} :disabled='{ro}' {picker} :readonly='{ro}' :auto-upload='false' :capture-selection='{name}CaptureFileSelection' title='{Html(description)}' @select='{name}FileSelect'></uni-file-picker>" + Hidden(f);
    }
    /// <summary>级联原定义和事件直接移植，依赖原固定级联/路径端点，未知定义不生成空壳。</summary>
    private static string Cascade(OriginalDetailContext c, OriginalDetailField f, string ro)
    {
        var d=CrossTableFrontendProof.ComponentDefinition(Object(f.Detail,"级联")); var name=f.Column.JsonName; var mode=Property(d,"sourceMode","crossTable");
        if(mode is not ("selfTree" or "crossTable"))throw new InvalidOperationException("原级联sourceMode无效。");
        var leafName=GenerationModel.Camel(Stem(f.Column)+"_name");
        if(leafName==name)throw new InvalidOperationException("原级联叶子ID和名称不能使用同一属性。");
        var functionForm=c.Table.Source.IsFunctionTable==1;
        void DefaultCascade(string field)
        {
            if(!functionForm||!c.Page.DetailColumns.Any(column=>column.JsonName==field)&&c.FormCascadeDefaults.Add(field))
                c.Defaults.Append(field).Append(":'',");
        }
        if(!functionForm||mode=="selfTree")DefaultCascade(leafName);
        var display=$"readonlyDisplayText(entity.{leafName})";
        if(mode=="crossTable")
        {
            if(!d.TryGetProperty("levels",out var levels)||levels.ValueKind!=JsonValueKind.Array||levels.GetArrayLength()==0)throw new InvalidOperationException("原跨表级联必须包含levels。");
            var names=new List<string>(); foreach(var level in levels.EnumerateArray()) { var prefix=Property(level,"columnPrefix",Property(level,"table")); var id=Property(level,"idPropertyName",GenerationModel.Camel(prefix+"_id")); var label=Property(level,"namePropertyName",GenerationModel.Camel(prefix+"_name")); if(!Regex.IsMatch(id,"^[A-Za-z_][A-Za-z0-9_]*$")||!Regex.IsMatch(label,"^[A-Za-z_][A-Za-z0-9_]*$"))throw new InvalidOperationException("级联需要已经解析的属性定义。"); DefaultCascade(id); DefaultCascade(label); names.Add("entity."+label); }
            // 只读详情与路径、Excel 使用同一分隔符。
            display = $"readonlyDisplayText([{string.Join(',', names)}], {Html(Js(CascadeDisplayJoiner.Read(d)))})";
        }
        var shared=functionForm?FunctionTableCascadeCompilation.Frontend(c.Model,c.Table,c.Page,f.Column):
            SharedCrossTableRenderer.Frontend(c.Model,c.Table,c.Page,f.Column);
        c.Methods.AppendLine(shared is null?$"receiveCascadeTree{f.Column.Source.Id}(value) {{ if(this.{ro})return; this.entity=Object.assign({{}},this.entity,value||{{}}); }},":$"receiveCascadeTree{f.Column.Source.Id}(value) {{ if(this.{ro})return; {shared} }},");
        return Choice(ro,display,$"<yzp-cascade-tree :value='entity' :definition='{Html(d.GetRawText())}' request-url='{c.Api}/cascadeTreeOptions{f.Column.Source.Id}' path-request-url='{c.Api}/cascadeTreePath{f.Column.Source.Id}' leaf-id-property='{name}' leaf-name-property='{leafName}' placeholder=\"请选择{Html(f.Column.Source.Name)}\" :readonly='{ro}' primary-color=\"{c.PrimaryColor}\" @input='receiveCascadeTree{f.Column.Source.Id}' />");
    }
}
