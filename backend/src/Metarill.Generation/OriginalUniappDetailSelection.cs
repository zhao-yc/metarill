using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using static Metarill.Generation.OriginalDetailContext;

namespace Metarill.Generation;

/// <summary>保留原选择页按钮、弹层、props及事件；多选仅在内部桥接既有完整回读/迟到保护。</summary>
internal static class OriginalUniappDetailSelection
{
    /// <summary>目标页必须来自同一批已发布元数据，不能把字符串配置当作任意路由。</summary>
    internal static string Render(OriginalDetailContext c, OriginalDetailField f, string ro)
    {
        var functionSelection=c.Table.Source.IsFunctionTable==1&&f.Column.Source.ControlKind=="SelectPage"
            ?FunctionTableSelectionCompilation.Resolve(c.Model,c.Table,c.Page,f.Column):null;
        var (definition,targetTable,targetPage,targetName)=functionSelection is {} knownTarget
            ? (knownTarget.Definition,knownTarget.Target,knownTarget.Page,knownTarget.Name)
            : SelectionControlDefinition.ResolveTarget(c.Model,f.Column,f.Settings);
        var button=definition.ButtonText; var id=f.Column.Source.Id; var field=f.Column.JsonName; var display=c.DisplayField(f.Column,targetName.Source.ColumnName); var component="OriginalSelection"+id;
        c.Import(component,$"@/pages/yzp/{targetTable.Source.TableName}-list-{targetPage.Source.Id}.vue");
        var multi=SelectionPageRenderer.Enabled(targetPage);
        if(multi)
        {
            var compiled=MultiSelectCompilation.Resolve(c.Model,c.Table,c.Page,f.Column);
            if(compiled.Definition is not {} known)throw new InvalidOperationException("原多选字段尚不能证明安全回读合同："+compiled.Reason);
            if(!c.Mixins.Any(item=>item.StartsWith("createMultiSelectFieldMixin(",StringComparison.Ordinal)))
            {
                c.Imports.AppendLine("import { createMultiSelectFieldMixin } from '@/common/yzp_runtime/multiSelectFieldMixin';");
                var all=MultiSelectCompilation.ForPage(c.Model,c.Table,c.Page);
                c.Mixins.Add("createMultiSelectFieldMixin("+Js(all.Select(item=>new {tableId=c.Table.Source.Id,columnId=item.Source.Source.Id,field=item.Source.JsonName,namesField=item.Names?.JsonName,nameField=item.Name.JsonName,int32Name=item.IntegerLabel&&item.Name.Type=="int?",sameParent=item.SameParent,targetParentField=item.TargetParentField,requiresTargetParent=item.TargetParents.Count>0,redundant=c.Table.Source.IsRongyu==1,writable=c.Page.Writable.Any(column=>column.Source.Id==item.Source.Source.Id),@ref="selectPageDialog"+item.Source.Source.Id}))+MultiSelectUiRenderer.ParentArguments(all)+")");
            }
            display=known.Names?.JsonName??field;
            c.Methods.AppendLine($"openSelect{id}() {{ this.openMultiSelection({Js(field)}); }}, onPopClose{id}() {{ this.closeMultiSelection({Js(field)}); }}, onPopSelect{id}(rows) {{ this.permissionVersion++;if(!this.multiSelectionCurrent({Js(field)}))return;this.receiveMultiSelection({Js(field)},rows);if(!this.multiSelectionError)this.closeMultiSelection({Js(field)}); }},");
            c.Popups.AppendLine($"<yzp-popup ref=\"selectPageDialog{id}\" type=\"center\" @change=\"multiSelectionPopupChange('{field}', $event)\"><view class=\"select-page-dialog-view\"><{component} v-if=\"multiSelectionField === '{field}'\" :key=\"multiSelectionVersion\" ref='{id}' @onPopSelect=\"onPopSelect{id}\" @onPopClose=\"onPopClose{id}\" :selectedIds=\"entity.{field}\" :selectedNames=\"entity.{display}\" selected-name-field=\"{Html(targetName.JsonName)}\" :parent_id=\"multiTargetParent('{field}')\" :parentReadOnlyCondition=\"{ro} || !multiSelectionCurrent('{field}')\" /></view></yzp-popup>");
        }
        else
        {
            if (!c.UsesMobileSelectionNavigation)
            {
                c.Imports.AppendLine("import { openMobileSelection } from '@/common/yzp_runtime/mobileSelectionNavigation';");
                c.UsesMobileSelectionNavigation = true;
            }
            var targetParent=functionSelection is null?TargetParent(c,f.Column,targetTable,targetPage):"''";
            var parentField = functionSelection?.Parent?.JsonName;
            // 原目标菜单只接收目标项目；复用单选弹层的上下文与迟到响应判断。
            if (PlatformTableCopy.IsForm(c.Table.Source, c.Page.Source) && id == PlatformTableCopy.MenuFieldId)
                parentField = "toYzProjectId";
            if (targetParent.StartsWith("entity.", StringComparison.Ordinal))
                parentField = targetParent["entity.".Length..];
            var capture=$"this._selection{id}=this.originalContext();";
            var release="";
            var popupReadOnly=ro;
            c.Data.Append("originalSelection").Append(id).Append(":false,");
            if (parentField is not null)
            {
                // 功能表和业务详情都以本次打开时的表单父值作为弹层范围，父值变化后拒绝旧回执。
                targetParent="originalSelectionParent"+id;
                c.Data.Append(targetParent).Append(":'',");
                c.Methods.AppendLine($"selectionCurrent{id}() {{ return this._selection{id}?.()===true; }},");
                popupReadOnly+=$" || !selectionCurrent{id}()";
                // 功能表用实际发布页的父键协议。文本只检查判空，保留原值给目标页。
                var textParent = functionSelection?.TextParent == true;
                var int32Parent = functionSelection?.Int32Parent == true;
                c.UsesTextParentKeyCheck |= textParent;
                c.UsesInt32ParentKeyCheck |= int32Parent;
                var invalidParent = textParent ? "!isTextParentKey(parent)" : int32Parent ? "!isInt32ParentKey(parent)" :
                    "!/^[1-9][0-9]{0,18}$/.test(parent)||parent.length===19&&parent>'9223372036854775807'";
                var validateParent = functionSelection is null ? "" :
                    $"if({invalidParent}){{uni.showModal({{showCancel:false,content:'目标父范围尚未明确，请先选择或保存父记录。'}});return;}}";
                var parentValue = $"String(this.entity.{parentField}??'')";
                capture = $"const parent={parentValue};" + validateParent +
                    $"const current=this.originalContext();this.{targetParent}=parent;this._selection{id}=()=>current()&&parent==={parentValue};";
                release=$"this.{targetParent}='';";
            }
            var selectedName="row."+targetName.JsonName;
            // 页级标量继续写入原文本属性。精确小数和日历值从原分页回执读取。
            if(DerivedRelationNamesCompilation.IsTypedLabel(targetName)&&
                NonRedundantSelectionCompilation.PageDisplayOverride(c.Model,c.Table,c.Page,f.Column,f.Settings,targetTable,targetName) is not null)
            {
                if(targetName.Type=="int?")selectedName=$"{selectedName}==null?null:String({selectedName})";
                else if(NonRedundantSelectionCompilation.RequiresScalarReceipt(targetName))
                    selectedName=$"row.$selectionLabels?.[{Js(targetName.JsonName)}]??null";
            }
            var selectionParent = targetParent.StartsWith("originalSelectionParent", StringComparison.Ordinal) ? "this." + targetParent :
                targetParent == "parent_id" ? "this.parent_id" : targetParent;
            c.Methods.AppendLine($$$"""
openSelect{{{id}}}() {
    if(this.{{{ro}}} || this.originalSelection{{{id}}})return;
    {{{capture}}}
    this.originalSelection{{{id}}}=true;
    if(this.$deviceInfo?.is_pc===false && openMobileSelection(this,{{{component}}},{{{Js(targetPage.Source.Name)}}},
        {parent_id:{{{selectionParent}}}, selectedIds:this.entity.{{{field}}}, selectedNames:this.entity.{{{display}}}, selectedNameField:{{{Js(targetName.JsonName)}}}},
        row=>this.onPopSelect{{{id}}}(row,false), ()=>this.onPopClose{{{id}}}(false)))return;
    this.$nextTick(()=>{if(this._selection{{{id}}}?.())this.$refs.selectPageDialog{{{id}}}.open();});
},
// 主动关闭与popup关闭事件分开，真实close会同步发change，不能回调自身形成递归。
onPopClose{{{id}}}(closePopup=true) { const opened=this.originalSelection{{{id}}};this.originalSelection{{{id}}}=false;this._selection{{{id}}}=null;{{{release}}}if(closePopup&&opened)this.$refs.selectPageDialog{{{id}}}?.close(); },
onPopSelect{{{id}}}(row,closePopup=true) { this.permissionVersion++;if(this.{{{ro}}} || !this._selection{{{id}}}?.() || !row || !originalRecordId(row.id))return;this.entity.{{{field}}}=row.id;{{{(display==field?"":$"this.entity.{display}={selectedName};")}}} if(closePopup)this.onPopClose{{{id}}}(); },
""");
            c.Popups.AppendLine($"<yzp-popup ref=\"selectPageDialog{id}\" type=\"center\" @change=\"!$event.show && onPopClose{id}(false)\"><view class=\"select-page-dialog-view\"><{component} v-if=\"originalSelection{id}\" ref='{id}' @onPopSelect=\"onPopSelect{id}\" @onPopClose=\"onPopClose{id}\" :selectedIds=\"entity.{field}\" :selectedNames=\"entity.{display}\" selected-name-field=\"{Html(targetName.JsonName)}\" :parent_id=\"{targetParent}\" :parentReadOnlyCondition=\"{popupReadOnly}\" /></view></yzp-popup>");
        }
        // 原多选摘要只负责展示和打开，弹层继续处理范围校验、完整选中项及回填。
        var buttons=multi ? $"<yzp-multi-select-summary :selected-ids='entity.{field}' :selected-names='entity.{display}' button-text='{Html(button)}' @select='openSelect{id}()' />"
            : $"<view class='select-page-input-row'><uni-easyinput disabled primaryColor=\"{c.PrimaryColor}\" :model-value='readonlyDisplayText(entity.{display})'/><button v-if='!{ro}' size='mini' @click='openSelect{id}()'>{Html(button)}</button>{(!f.Required?$"<button v-if='entity.{field}' size='mini' @click=\"entity.{field}='';{(display==field?"":$"entity.{display}='';")}\">清除</button>":"")}</view>";
        return $"<uni-easyinput style='display: none;' v-model='entity.{field}' maxlength='{Html(f.Column.Source.ColumnLength)}' /><text v-if='{ro}'>{{{{readonlyDisplayText(entity.{display})}}}}</text><template v-if='!{ro}'>{buttons}</template>";
    }
    /// <summary>单选目标父沿用同父或唯一声明外键；缺少可读映射必须拒绝，不能空父退全量。</summary>
    private static string TargetParent(OriginalDetailContext c,ColumnModel foreign,TableModel targetTable,PageModel target)
    {
        // 两页已经校验同一棵树和业务键时，直接沿用原页参数，无需读取其他来源页面的配置。
        if(CascadeTreeReadCompilation.CommonFixedSourceParent(c.Model,c.Table,c.Page,targetTable,target,singleChoice:true) is not null)
            return "parent_id";
        // 非冗余单选及全局文本字典复用当前页已证明的业务父层位。
        var sourceText=CrossTableReadCompilation.TextSourceParent(c.Model,c.Table,c.Page);
        var relation=c.Table.Source.IsRongyu==0||sourceText is not null&&
            GlobalCrossTableTarget.HasExactSingleProjectScope(c.Model.Catalog,targetTable.Source,target.Source)
            ?RelationCompilation.ForPage(c.Model,c.Page,scopeSourceId:foreign.Source.Id).SingleOrDefault()
            :null;
        if((relation?.FixedParent??DerivedRelationNamesCompilation.SingleParent(c.Model,targetTable,target)) is {} fixedParent)
        {
            var sourceKey=relation?.FixedSourceParent?.Source??
                fixedParent.SingleSource(c.Model.Catalog,c.Table.Source,foreign.Source).Column;
            if(c.Page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==sourceKey.Id))return SameParent();
            var stored=c.Page.Readable.SingleOrDefault(column=>column.Source.Id==sourceKey.Id);
            if(stored is null)
                throw new InvalidOperationException($"页面 {c.Page.Source.Id} 的原单选缺少可读父字段 {sourceKey.ColumnName}。");
            return "entity."+stored.JsonName;
        }
        var parents=target.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column.Source.LinkConfigTableId).Distinct(StringComparer.Ordinal).ToArray();
        if(parents.Length==0)return "''";
        if(parents.Length!=1||string.IsNullOrWhiteSpace(parents[0]))throw new InvalidOperationException("原选择目标父缺少唯一声明关系。");
        var source=c.Page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column.Source.LinkConfigTableId).Distinct(StringComparer.Ordinal).ToArray();
        if(source.Length==1&&source[0]==parents[0])return SameParent();
        var links=c.Table.Columns.Where(column=>column.Source.LinkConfigTableId==parents[0]&&!column.IsJsonArray&&c.Page.Readable.Any(read=>read.Source.Id==column.Source.Id)).Take(2).ToArray();
        if(links.Length!=1)throw new InvalidOperationException("原选择目标父没有唯一可读来源字段。");
        return "entity."+links[0].JsonName;

        string SameParent()
        {
            // 原弹层沿用关系已证明的父值，文本业务键不能作为目标主键验证。
            if(relation?.SharedTextParent is null&&sourceText is not null&&
                SharedRedundantParentCompilation.CommonTextParent(c.Model,c.Table,c.Page,targetTable,target,
                    allowSparseTarget:true,allowCompoundSource:true) is null&&
                NonRedundantCrossParentCompilation.CommonTextParent(c.Model,c.Table,c.Page,targetTable,target,
                    allowStoredTarget:true,allowCompoundSource:true) is null)
                throw new NotSupportedException("原单选目标父尚未证明使用与来源相同的文本业务键。");
            return "parent_id";
        }
    }
}
