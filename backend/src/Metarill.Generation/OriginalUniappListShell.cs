using System.Text;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>原列表的组件生命周期、子表弹窗和权限入口。</summary>
internal static partial class OriginalUniappListRenderer
{
    /// <summary>后台固定端点复用原状态机；选择桥接只替换内部完整回读。</summary>
    private static string ScriptTop(GenerationModel model, TableModel table, PageModel page, string detail, bool importDetail, bool selection, bool child, bool textParent, IReadOnlyList<string> optionFields, IReadOnlyList<string> remoteOptions, IReadOnlyList<CheckboxOptionScope> checkboxOptions)
    {
        var endpoint = "/admin/auto/" + table.Source.TableName + "/" + page.Source.Id;
        var pageEndpoint = PlatformTableCopy.IsMenuPicker(table.Source, page.Source)
            ? "/admin/custom/copy_table/menu_options" : endpoint + "/page";
        // 分页和多选共用已发布的行字段，只有精确合计使用十进制恢复，比例与浮点统计沿用原类型。
        var decimalFields = page.Readable.Where(column => column.Type == "decimal?")
            .ToDictionary(column => column.JsonName, _ => false, StringComparer.Ordinal);
        var sums = (OriginalListStatisticsCompilation.ForPage(model, table, page) ?? [])
            .Where(statistic => statistic.Kind == 1 && statistic.Column.Type != "double?")
            .Select(statistic => statistic.Column.JsonName).ToArray();
        var listRequest = decimalFields.Count == 0 && sums.Length == 0 ? "options" :
            "{...options,decimalResponse:" + J(new { shape = "page", fields = decimalFields, sums }) + "}";
        var optionParents = RelationCompilation.ForPage(model,page).Where(relation=>page.Searchable.Contains(relation.SourceColumn))
            .Select(relation=>ControlRenderer.RelationContext(page,relation,true).TargetParentField).Where(field=>field is not null).Distinct(StringComparer.Ordinal).ToArray();
        var result = new StringBuilder("import utils from '@/common/utils';\nimport yzp from '@/common/yzp_runtime/yzp-runtime';\nimport project from '@/common/project';\nimport { menuBoolean } from '@/common/yzp_runtime/menuRuntime';\nimport { createListPageMixin } from '@/common/yzp_runtime/listPageRuntime';\nimport { createOriginalListOptionsMixin } from '@/common/yzp_runtime/originalListOptionsMixin';\n");
        if(remoteOptions.Count>0)result.AppendLine("import { createOriginalRemoteOptionsMixin } from '@/common/yzp_runtime/originalRemoteOptionsMixin';");
        if (importDetail) result.Append("import ").Append(detail).Append(" from '@/pages/yzp/").Append(table.Source.TableName).Append("-detail-").Append(page.Source.Id).AppendLine(".vue';");
        if (selection) result.AppendLine("import { createOriginalSelectionPageMixin } from '@/common/yzp_runtime/originalSelectionPageMixin';");
        // 缺少本机会话的自动加载只清空；真正的项目/页面权限仍由服务端核验。
        var checkboxScopes = checkboxOptions.Count == 0 ? "" : ",checkboxOptionScopes:" + J(checkboxOptions.Select(scope =>
            new { field = scope.Field, parentScoped = scope.ParentScoped, formFields = scope.FormFields }));
        result.Append("export default {mixins:[createOriginalListOptionsMixin({targetParentFields:").Append(J(optionParents)).Append(",optionFields:").Append(J(optionFields)).Append(checkboxScopes).Append("}),").Append(remoteOptions.Count==0?"":"createOriginalRemoteOptionsMixin(["+string.Join(',',remoteOptions)+"],'filters'),").Append("createListPageMixin({")
            .Append(Integer(page.Source.Extra, "type", 0) == 0 ? "skeleton:true," : "")
            .Append(textParent ? "textParent:true," : "")
            .Append("canLoad(){return !!uni.getStorageSync('loginStateId');},url:").Append(J(pageEndpoint)).Append(",pageSize:").Append(page.Source.PageSize).Append(",request(options){return yzp.request(").Append(listRequest).Append(");},onParentChanged(){");
        if (!selection) result.Append("if(Array.isArray(this.selectedList)){this.selectedList=[];this.isSelectAll=false;}");
        if (importDetail) result.Append("if(this.closeChildDetailPopup)this.closeChildDetailPopup();");
        if(NonRedundantSelectionCompilation.ScalarReceiptFields(model,table,page).Length>0)
            result.AppendLine("""
},onLoaded(res){
    // 标签随本次加载的行进入原选择事件，不改变列表字段或其它响应。
    const labels=res.map?.selectionLabels;
    if(labels) {
        for(const row of res.data.records) {
            const label=labels[row.id];
            if(label)Object.defineProperty(row,'$selectionLabels',{value:label,configurable:true});
        }
    }
""");
        else result.Append("},onLoaded(){");
        result.Append("if(this.syncOriginalSelectionRows)this.syncOriginalSelectionRows();else if(this.selectedList){for(const item of this.list)item.isSelect=this.selectedList.some(row=>String(row.id)===String(item.id));this.checkIsAllSelect();}}");
        if (selection) result.Append(",additionalData(){return {selectedIds:this.showSelectedOnly?this.selectedDraftIds.slice():[]};},emptyResult(){return this.showSelectedOnly&&!this.selectedDraftIds.length;}");
        result.Append("}),");
        if (selection) result.Append("createOriginalSelectionPageMixin(").Append(J(endpoint)).Append(',').Append(B(child))
            .Append(decimalFields.Count == 0 ? "" : "," + J(decimalFields)).Append("),");
        result.Append("],props:{parent_id:{type:String},parent_page_sn:{type:String},is_son_page:{type:Boolean,default:").Append(B(child)).Append("},child_page_open_type:{type:Number,default:1},parentReadOnlyCondition:{type:Boolean,default:false}},");
        if (importDetail) result.Append("components:{").Append(detail).Append("},");
        return result.ToString();
    }

    /// <summary>保留原子表详情弹窗的容器、props与onChange/onPopClose事件。</summary>
    private static string Popup(PageModel page, string detail) => "<yzp-popup ref=\"child_detail_popup\" type=\"center\" @change=\"onChildDetailPopupChange\"><view class=\"select-page-dialog-view\"><uni-section title='" + Html(page.Source.Name) + "' class='select-page-uni-section' type='line'><view class='section-view'><view class=\"child-detail-dialog-view\" :class=\"{ 'is-mobile': !$deviceInfo.is_pc }\"><" + detail + " v-if=\"childDetailPopupVisible\" :key=\"childDetailPopupKey\" :is_props=\"true\" :props_id=\"childDetailPopupId\" :props_parent_id=\"parent_id\" :props_parent_page_sn=\"parent_page_sn\" :parentReadOnlyCondition=\"readOnlyCondition\" @onChange=\"handleChildDetailChange\" @onPopClose=\"closeChildDetailPopup\"></" + detail + "></view></view></uni-section></view></yzp-popup>";

    private const string PopupMethods = """
    // 弹窗关闭先卸载子详情，重复打开不能沿用上个实体状态。
    openChildDetailPopup(id){this.childDetailPopupId=id||'';this.childDetailPopupKey++;this.childDetailPopupVisible=true;const key=this.childDetailPopupKey,identity=this.originalListIdentity();this.$nextTick(()=>{if(this._originalListAlive&&this.childDetailPopupVisible&&this.childDetailPopupKey===key&&identity===this.originalListIdentity())this.$refs.child_detail_popup.open('center');});},
    closeChildDetailPopup(){this.childDetailPopupVisible=false;this.childDetailPopupId='';this.$refs.child_detail_popup?.close();},
    onChildDetailPopupChange(e){if(!e.show){this.childDetailPopupVisible=false;this.childDetailPopupId='';}},
    handleChildDetailChange(change){this.handleDetailChange(change);},
    """;

    /// <summary>取消排序保留原order:null，由后端恢复元数据默认排序。</summary>
    private static string SortMethods(PageModel page) => string.Concat(page.Sortable.Select(column => column.JsonName + "SortChange(e){this.orderBy.column=" + J(column.JsonName) + ";this.orderBy.order=e.order;this.refreshData();},\n"));

    private static string Link(string text, string visible, string click, string type) => "<view class='list-action-link" + (type == "warn" ? " list-action-link--warn" : "") + "'" + (visible.Length == 0 ? "" : " v-if=\"" + Html(visible) + "\"") + " @click='" + Html(click) + "'>" + Html(text) + "</view>";
}
