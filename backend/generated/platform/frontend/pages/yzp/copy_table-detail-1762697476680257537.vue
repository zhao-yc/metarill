<template>
  <view class='detail-page' :class="{ ispc: $deviceInfo.is_pc, ismobile: !$deviceInfo.is_pc }" :style="$deviceInfo.is_pc ? {'--detail-grid-columns': detailGridColumns} : null">
    <view v-if="!is_props"><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-if='!readOnlyCondition' :border="false" title="复制表" @clickRight="showCustomerButtons" :rightIcon="hasVisibleCustomerButtons ? 'more-filled' : ''"></uni-nav-bar><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-else :border="false" title="复制表"></uni-nav-bar></view>
    <view class="base-info" type='line'>
      <view class='section-view yzp-detail-section' :aria-busy="detailLoadState === 'loading' ? 'true' : undefined">
        <view v-if="detailLoadState === 'loading'" class="yzp-detail-skeleton" role="status" aria-label="正在加载详情">
          <view v-for='(span, index) in [1,1,1,1]' :key='index' class='yzp-detail-skeleton__field' :style="$deviceInfo.is_pc ? {gridColumn: 'span ' + span} : null" aria-hidden='true'><view class='yzp-detail-skeleton__bar' /><view class='yzp-detail-skeleton__bar' /></view>
        </view>
        <view v-else-if="detailLoadState === 'error'" class="yzp-detail-load-error" role="alert">
          <text>{{ detailLoadError }}</text>
          <button type="default" size="mini" @click="retryDetailLoad">重新加载</button>
        </view>
        <uni-forms ref='entityForm' v-show="detailLoadState === 'ready'" :modelValue='entity' :rules="entity_rules" label-width="96px">
          <uni-forms-item label='源项目' name='fromYzProjectId' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='fromYzProjectIdReadOnly'>{{readonlyDisplayText(entity.fromYzProjectName)}}</text><template v-if='!fromYzProjectIdReadOnly'><zxz-uni-data-select v-model='entity.fromYzProjectId' :localdata='from_yz_project_list' filterable :disabled='fromYzProjectIdReadOnly' dataKey='name' dataValue='id' @change='fromYzProjectIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='源表' name='fromConfigTableId' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='fromConfigTableIdReadOnly'>{{readonlyDisplayText(entity.fromConfigTableName)}}</text><template v-if='!fromConfigTableIdReadOnly'><zxz-uni-data-select v-model='entity.fromConfigTableId' :localdata='from_config_table_list' filterable :disabled='fromConfigTableIdReadOnly' dataKey='name' dataValue='id' @change='fromConfigTableIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='目标项目' name='toYzProjectId' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='toYzProjectIdReadOnly'>{{readonlyDisplayText(entity.toYzProjectName)}}</text><template v-if='!toYzProjectIdReadOnly'><zxz-uni-data-select v-model='entity.toYzProjectId' :localdata='to_yz_project_list' filterable :disabled='toYzProjectIdReadOnly' dataKey='name' dataValue='id' @change='toYzProjectIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='目标菜单' name='toConfigFirstMenuId' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput style='display: none;' v-model='entity.toConfigFirstMenuId' maxlength='50' /><text v-if='toConfigFirstMenuIdReadOnly'>{{readonlyDisplayText(entity.toConfigFirstMenuName)}}</text><template v-if='!toConfigFirstMenuIdReadOnly'><view class='select-page-input-row'><uni-easyinput disabled primaryColor="#0ab3ad" :model-value='readonlyDisplayText(entity.toConfigFirstMenuName)'/><button v-if='!toConfigFirstMenuIdReadOnly' size='mini' @click='openSelect1762697713180282881()'>选择</button></view></template>
</uni-forms-item>

        </uni-forms>
      </view>
      
    </view>
    
    <yzp-popup ref="selectPageDialog1762697713180282881" type="center" @change="!$event.show && onPopClose1762697713180282881(false)"><view class="select-page-dialog-view"><OriginalSelection1762697713180282881 v-if="originalSelection1762697713180282881" ref='1762697713180282881' @onPopSelect="onPopSelect1762697713180282881" @onPopClose="onPopClose1762697713180282881" :selectedIds="entity.toConfigFirstMenuId" :selectedNames="entity.toConfigFirstMenuName" selected-name-field="name" :parent_id="originalSelectionParent1762697713180282881" :parentReadOnlyCondition="toConfigFirstMenuIdReadOnly || !selectionCurrent1762697713180282881()" /></view></yzp-popup>

    <view style="height:150px;" v-if="!is_props"></view><view><view class='bottom-buttons' :class="{ 'is-embedded': is_props }"><button type='warn' size="mini" v-if="!readOnlyCondition && page_is_delete && $yzp.hasPagePermission(page_sn,'is_delete')" @click='deleteEntity()'>删除</button><button type='primary' size="mini" v-if="!readOnlyCondition && !page_is_function_table && (id ? page_is_save : page_is_new) && $yzp.hasPagePermission(page_sn,id ? 'is_update' : 'is_new')" @click='saveEntity()'>保存</button><button type='default' size="mini" v-if="$deviceInfo.is_pc || is_props" @click="closeDetail()">关闭</button><button size='mini' type='default' v-if='customerButtonShow1762710292862619650' @click='customerButtonHandler1762710292862619650'>复制</button>
</view></view>
  </view>
</template>
<script>
import utils from "@/common/utils";
import yzp from "@/common/yzp_runtime/yzp-runtime";
import project from "@/common/project";
import OriginalSelection1762697713180282881 from "@/pages/yzp/config_menu-list-2092484830187962370.vue";
import { openMobileSelection } from '@/common/yzp_runtime/mobileSelectionNavigation';

const originalRecordId=value=>typeof value==='string' && !['null','undefined'].includes(value.trim())?value.trim():'';

export default {
  
  components: {
    OriginalSelection1762697713180282881,
  },
  props: ['is_props', 'props_id', 'props_parent_id', 'props_parent_page_sn', 'parentReadOnlyCondition'],
  data() {
    return {
      id: '',
      parent_id: '',
      yzpMenuId: '',
      page_sn: '1762697476680257537',
      parent_page_sn: '',
      formParametersName: 'formParameters1762697476680257537',
      loadEntitySuccess: false,
      detailLoadState: 'loading',
      detailLoadError: '',
      detailLoadOptions: null,
      from_yz_project_list:[],from_config_table_list:[],to_yz_project_list:[],originalSelection1762697713180282881:false,originalSelectionParent1762697713180282881:'',originalButtons:[{"id":"1762710292862619650","name":"\u590D\u5236","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/copy_table/copy","close":false}],page_is_update:true,page_is_save:true,page_is_delete:false,page_is_new:false,page_is_copy:false,page_is_function_table:true,detailGridColumns:2,permissionVersion:0,permissionsReady:false,recordReady:false,saving:false,routeReadOnly:false,changes:{},
      
      
      entity: {
        fromYzProjectId:"",fromConfigTableId:"",toYzProjectId:"",toConfigFirstMenuId:"",
      },
      entity_column_readonly: {
        fromYzProjectId:false,fromConfigTableId:false,toYzProjectId:false,toConfigFirstMenuId:false,
      },
      entity_rules: {
        fromYzProjectId:{rules:[{"required":true,"errorMessage":"\u6E90\u9879\u76EE\u4E3A\u5FC5\u586B\u9879"}]},fromConfigTableId:{rules:[{"required":true,"errorMessage":"\u6E90\u8868\u4E3A\u5FC5\u586B\u9879"}]},toYzProjectId:{rules:[{"required":true,"errorMessage":"\u76EE\u6807\u9879\u76EE\u4E3A\u5FC5\u586B\u9879"}]},toConfigFirstMenuId:{rules:[{"required":true,"errorMessage":"\u76EE\u6807\u83DC\u5355\u4E3A\u5FC5\u586B\u9879"},{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},
      }
    }
  },
  watch: {
    readOnlyCondition(readOnly) {
      if (this.page_is_function_table) return;
      if (readOnly) this.invalidateOriginalOptions();
      else this.scheduleOriginalOptions(true);
    },
    props_id() { if (this.is_props) this.initPage({ id: this.props_id, parent_id: this.props_parent_id, parent_page_sn: this.props_parent_page_sn }); },
    props_parent_id() { if (this.is_props) this.initPage({ id: this.props_id, parent_id: this.props_parent_id, parent_page_sn: this.props_parent_page_sn }); },
    'entity.fromYzProjectId'(newVal,oldVal) { if(!this._alive || this.readOnlyCondition) return; var parameters=uni.getStorageSync(this.formParametersName)||{}; parameters.copyTable=parameters.copyTable||{}; parameters.copyTable.fromYzProjectId=newVal; uni.setStorageSync(this.formParametersName,parameters); this.scheduleOriginalOptions(); },
'entity.toYzProjectId'(newVal,oldVal) { if(!this._alive || this.readOnlyCondition) return; var parameters=uni.getStorageSync(this.formParametersName)||{}; parameters.copyTable=parameters.copyTable||{}; parameters.copyTable.toYzProjectId=newVal; uni.setStorageSync(this.formParametersName,parameters); this.scheduleOriginalOptions(); },

  },
  computed: {
    fromYzProjectIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.fromYzProjectId; },
fromConfigTableIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.fromConfigTableId; },
toYzProjectIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.toYzProjectId; },
toConfigFirstMenuIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.toConfigFirstMenuId; },
customerButtonShow1762710292862619650() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1762710292862619650","visibleScheme":"AlwaysVisible","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
hasVisibleCustomerButtons() { this.permissionVersion;return this.originalButtons.some(button=>this['customerButtonShow'+button.id]); },
parentId() { return this.parent_id || ''; },
originalChildrenReady() { return this.recordReady && this.permissionsReady && Boolean(this.id) && originalRecordId(this.entity.id)===this.id; },
readOnlyCondition() { this.permissionVersion;return !this.permissionsReady || Boolean(this.id && !this.recordReady) || Boolean(this.parentReadOnlyCondition || this.routeReadOnly || getApp().globalData.readOnly || (this.page_is_function_table ? !this.page_is_update : this.id ? !this.page_is_update : !this.page_is_new)) || !yzp.hasPagePermission(this.page_sn,this.page_is_function_table || this.id ? 'is_update' : 'is_new'); },

    
  },
  created() {
    // 独立范围观察不覆盖原AutoPostBack/AutoSave字段watcher，也不改变控件布局。
    
  },
  onUnload() { this.disposeOriginalDetail(); },
  beforeUnmount() { this.disposeOriginalDetail(); },
  mounted: function () {
    if (this.is_props) {
      var e = {};
      e.id = this.props_id;
      e.parent_id = this.props_parent_id;
      e.parent_page_sn = this.props_parent_page_sn;
      this.initPage(e);
    }
  },
  onLoad: function (e) {
    this.initPage(e);
  },
  methods: {
    // 成功写入只失效关联资源的角标，普通详情读取不产生刷新事件。
    notifyMenuMutation() {
      uni.$emit('yzpMenuChanged', { pageId: '1762697476680257537', tableName: 'copy_table' });
    },
    initPage(e = {}) {
      this.beginOriginalDetail(e);
      this.detailLoadOptions = {...e};
      var that = this;
      // 功能表没有物理业务表，不能把菜单或 URL 参数当作实体 ID 使用。
      this.id = this.page_is_function_table ? '' : originalRecordId(e.id);
      this.parent_id = originalRecordId(e.parent_id || e.parentId);
      this.parent_page_sn = originalRecordId(e.parent_page_sn || e.parentPageId);
      // 入口标识仅用于导航定位，不参与后端权限判定。
      this.yzpMenuId = e.yzpMenuId || '';

      //全局只读
      if (getApp().globalData.readOnly) {
        this.page_is_update = false
      }

      //初始化成对象，不然会当字符串处理，会报错
      var formParameters = uni.getStorageSync(this.formParametersName) || {};
      formParameters.copyTable = {};
      uni.setStorageSync(this.formParametersName, formParameters);

      // 权限和记录共享当前详情上下文，重试只在当前记录重新发起读取。
      let settled = false;
      const current = this.originalContext();
      const fail = res => {
        if (settled || !current()) return;
        settled = true;
        that.failDetailLoad(res, '无法读取详情权限');
      };
      const task = this.refreshCurrentPermissions(() => {
        if (settled || !current()) return;
        settled = true;
        that.permissionsReady = true;
        that.initPageAfterPermissions();
      }, fail, {showLoading: false, showError: false, timeout: 25000, complete: fail});
      if (!task) fail();
    },
    initPageAfterPermissions: function () {
      if (!this.page_is_function_table && !utils.isBlank(this.id)) {
        this.getEntity();
        return;
      }
      this.detailLoadState = 'ready';
      // 功能表无物理详情，仅启用原控件与当前表单候选。
      if (this.page_is_function_table) this.markOriginalRecordReady();
      this.scheduleOriginalOptions(true);
    },
    retryDetailLoad() {
      if (this.detailLoadState === 'error' && this.detailLoadOptions) this.initPage(this.detailLoadOptions);
    },
    failDetailLoad(res, fallback) {
      const message = /timeout/i.test(res?.errMsg || '') ? '读取超时，请重试' : (res?.msg || res?.message || fallback);
      if (this.detailLoadState === 'ready') {
        // 已加载记录刷新失败时保留最近一次成功的表单。
        uni.showModal({showCancel: false, content: message});
      } else {
        this.detailLoadError = message;
        this.detailLoadState = 'error';
      }
    },
    buildParentIdQuery: function () {
      // 单条接口需要父级范围时才追加 parentId，普通页面和历史 undefined 字符串都不传。
      if (utils.isBlank(this.parent_id) || this.parent_id === 'undefined' || this.parent_id === 'null') {
        return '';
      }
      return '?parentId=' + this.parent_id;
    },
    readonlyDisplayText: function (value, joiner) {
      // 只读态统一展示文本，兼容数组、JSON 数组字符串和普通字符串。
      var separator = joiner || '、';
      if (value === null || value === undefined) {
        return '';
      }
      var normalizedValue = value;
      if (typeof normalizedValue === 'string') {
        var text = normalizedValue.trim();
        if (!text) {
          return '';
        }
        if (text.indexOf('[') === 0 && text.lastIndexOf(']') === text.length - 1) {
          try {
            normalizedValue = JSON.parse(text);
          } catch (e) {
            return normalizedValue;
          }
        } else {
          return normalizedValue;
        }
      }
      if (Array.isArray(normalizedValue)) {
        return normalizedValue.map(function (item) {
          if (item === null || item === undefined) {
            return '';
          }
          if (typeof item === 'object') {
            return item.text || item.name || item.realName || item.value || item.id || '';
          }
          return String(item);
        }).filter(function (item) {
          return item !== '';
        }).join(separator);
      }
      if (typeof normalizedValue === 'object') {
        return normalizedValue.text || normalizedValue.name || normalizedValue.realName || normalizedValue.value || normalizedValue.id || '';
      }
      return String(normalizedValue);
    },
    /** 页面/弹层进入使用同一实例边界，旧回调不能写到下一条记录。 */
beginOriginalDetail(options) {
 this.disposeOriginalDetail();this._alive=true;this._detailTasks=[];this._detailRead=0;this.entity={fromYzProjectId:"",fromConfigTableId:"",toYzProjectId:"",toConfigFirstMenuId:"",};this.changes={};this.loadEntitySuccess=false;this.detailLoadState='loading';this.detailLoadError='';this.recordReady=false;this.permissionsReady=false;this.saving=false;this._applyingServerForm=false;this.routeReadOnly=options.parentReadOnly==='1';this.initializeMultiSelections?.();
},
/** 卸载只取消本详情的任务与订阅，不触发保存或父表刷新。 */
disposeOriginalDetail() {this._alive=false;this.invalidateOriginalOptions();this._detailEpoch=(this._detailEpoch||0)+1;(this._detailTasks||[]).forEach(task=>task?.abort?.());this._detailTasks=[];this.disposeMultiSelections?.();},
/** 当前身份用于迟到隔离，不能替代后端真实授权。 */
currentIdentity() {return JSON.stringify([uni.getStorageSync('loginStateId')||'',uni.getStorageSync('sysParams')||{}]);},
/** 新建保存只允许过渡到服务端确认的ID，父级和身份仍沿用原详情。 */
originalContext(recordId=this.id) {const epoch=this._detailEpoch,parent=this.parent_id,identity=this.currentIdentity();return ()=>Boolean(this._alive&&epoch===this._detailEpoch&&recordId===this.id&&parent===this.parent_id&&identity===this.currentIdentity());},
/** 不裁剪、不补null；原整entity由固定页C#归一器兼容处理。 */
originalRequest(options) {
 const current=this.originalContext(),epoch=this._detailEpoch,parent=this.parent_id,identity=this.currentIdentity(),method=String(options.method||'GET').toUpperCase(),route=String(options.url||'').split('?')[0];
 const copying=method==='POST'&&route.startsWith("/admin/auto/copy_table/1762697476680257537"+'/copy/');
 const mutation=copying||route==="/admin/auto/copy_table/1762697476680257537"&&method==='DELETE'||method==='POST'&&["/admin/auto/copy_table/1762697476680257537"+'/add',"/admin/auto/copy_table/1762697476680257537"+'/update'].includes(route);
 if(mutation){
  this.permissionVersion++;
  // 复制使用独立权限，并且只能复制当前详情已加载的记录。
  if(this.saving||(copying ? route!=="/admin/auto/copy_table/1762697476680257537"+'/copy/'+this.id||!this.canCopyOriginalRecord : this.readOnlyCondition))return null;
  this.saving=true;
 }
 const read=route.startsWith("/admin/auto/copy_table/1762697476680257537"+'/detail/'),sequence=read?++this._detailRead:0,active=()=>current()&&(!read||sequence===this._detailRead)&&(typeof options.isCurrent!=='function'||options.isCurrent());
 const complete=options.complete,success=options.success,fail=options.fail;
 const task=yzp.request({...options,isCurrent:active,success:res=>{if(active())success?.call(options,res);},fail:error=>{if(active())fail?.call(options,error);},complete:value=>{if(this._alive&&epoch===this._detailEpoch&&parent===this.parent_id&&identity===this.currentIdentity()){if(mutation)this.saving=false;complete?.call(options,value);}}});
 if(task)this._detailTasks.push(task);else if(mutation)this.saving=false;return task;
},
/** 详情读取和保存回显可能改字段，Vue 本轮 watcher 只更新显示与候选，不触发自动保存。 */
applyOriginalServerForm(entity) {
 const token=Symbol();
 this._applyingServerForm=token;
 this.entity=entity;
 this.$nextTick(()=>{if(this._applyingServerForm===token)this._applyingServerForm=false;});
},
/** 保留原300ms候选/控件准备时序，只有实际VO标识一致才开放子表。 */
markOriginalRecordReady() {this.recordReady=Boolean(this.id&&originalRecordId(this.entity.id)===this.id);const current=this.originalContext();setTimeout(()=>{if(current())this.loadEntitySuccess=true;},300);},
/** 已验证多选桥接使用原实体；changes仅用于内部选择状态，不替换整entity请求。 */
change(field,value) {if(this.readOnlyCondition||!["fromYzProjectId","fromConfigTableId","toYzProjectId","toConfigFirstMenuId"].includes(field))return;this.entity[field]=value;this.changes[field]=value;},
/** 当前详情区分权限读取成功和失败，离开或重试会取消旧轮次。 */
refreshCurrentPermissions(done, fail = done, options = {}) {
 const current = this.originalContext();
 const finish = callback => value => {
  if (current()) { this.permissionVersion++; callback?.(value); }
 };
 const task = yzp.refreshCurrentPermissions(finish(done), finish(fail), {...options, isCurrent: current});
 if (task) this._detailTasks.push(task);
 return task;
},
copyEntity() { this.confirmOriginalRecordAction('copy'); },
deleteEntity() { this.confirmOriginalRecordAction('delete'); },
/** 删除和复制的确认、权限复核及回执都归属打开弹窗时的详情。 */
confirmOriginalRecordAction(operation) {
 const current=this.originalContext(),id=this.id,deleting=operation==='delete';
 const available=()=>{
  this.permissionVersion++;
  return current()&&Boolean(id)&&originalRecordId(this.entity?.id)===id&&
   this.recordReady&&this.permissionsReady&&!this.saving&&
   (deleting ? !this.readOnlyCondition&&this.page_is_delete&&yzp.hasPagePermission(this.page_sn,'is_delete') : this.canCopyOriginalRecord);
 };
 if(!available())return;
 const confirmation=Symbol();
 this._originalRecordConfirmation=confirmation;
 uni.showModal({
  title:deleting?'确定要删除吗？':'确定要复制吗？',
  ...(deleting?{confirmColor:'#0ab3ad'}:{}),
  success:modal=>{
   if(this._originalRecordConfirmation!==confirmation)return;
   this._originalRecordConfirmation=null;
   if(!modal.confirm||!available())return;
   this._detailRead++;
   this.originalRequest({
    url:"/admin/auto/copy_table/1762697476680257537"+(deleting?'':'/copy/'+id)+this.buildParentIdQuery(),
    method:deleting?'DELETE':'POST',
    ...(deleting?{data:{...this.entity,id}}:{}),
    sendSessionId:true,
    success:res=>{
     if(res.code!=200){uni.showModal({showCancel:false,content:res.msg});return;}
     this.notifyMenuMutation();
     if(!current())return;
     this.emitDetailChange(operation);
     if(current())this.closeDetail();
    }
   });
  }
 });
},
/** 按原Save/NotSave、确认、固定接口或页面动作执行，不接受调用方改写动作。 */
runOriginalButton(id) {
 const button=this.originalButtons.find(item=>item.id===id);if(!button||!this['customerButtonShow'+id])return;const current=this.originalContext(),that=this;
 const available=active=>{if(!active())return false;that.permissionVersion++;return that['customerButtonShow'+id];};
 const action=active=>{
  if(button.action===1)that.originalRequest({url:'/admin/sys/config_button/execute',method:'POST',data:{buttonId:id,entityId:that.id,entity:that.entity},sendSessionId:true,isCurrent:active,success(res){if(res.code===200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,button.close,'detail',active);}});
  else if(button.action===2){const handler=project['customerButtonHandler'+id];if(typeof handler!=='function')throw new Error('项目未提供原按钮扩展：'+id);uni.navigateTo({url:'/'+button.target,success(){if(active())handler(that.entity);}});}
  else if(button.action===3){if(typeof window==='undefined')throw new Error('原新窗口按钮只支持Web端。');window.open(location.href.split('pages')[0]+button.target+'?id='+that.id,'_blank');}
 };
 const execute=()=>{
  if(!available(current))return;
  if(button.save==='NotSave')action(current);
  else that.saveEntity((_,savedCurrent)=>{if(available(savedCurrent))action(savedCurrent);});
 };
 if(button.confirm)uni.showModal({content:button.confirmMsg||'您确定'+button.name+'吗？',success(modal){if(modal.confirm)execute();}});else execute();
},

    loadOriginalOptions1762697710948913154() {if(!this.canLoadOriginalOptions())return;const that=this;that.from_yz_project_list=[];(()=>{that._originalOptions=that._originalOptions||{};const optionSequence=(that._originalOptions["1762697710948913154"]||0)+1;that._originalOptions["1762697710948913154"]=optionSequence;const optionParent=null;that.requestOriginalOptions({url:"/admin/auto/copy_table/1762697476680257537/findNameIdFromYzProject1762697710948913154",isCurrent:()=>optionSequence===that._originalOptions["1762697710948913154"]&&true,data:{parentId:that.parent_id,formParameters:that.originalOptionParameters(),...(that.readOnlyCondition?{id:that.entity.fromYzProjectId}:{})},method:'POST',sendSessionId:true,success(res){if(res.code===200){that.from_yz_project_list=res.data||[];}else uni.showModal({showCancel:false,content:res.msg});}});})();},
fromYzProjectIdDetailChange(item) { if(this.fromYzProjectIdReadOnly) return; this.entity.fromYzProjectId=item ? item.id : ''; this.entity.fromYzProjectName=item ? item.name : ''; },
loadOriginalOptions1762697711867465729() {if(!this.canLoadOriginalOptions())return;const that=this;that.from_config_table_list=[];(()=>{that._originalOptions=that._originalOptions||{};const optionSequence=(that._originalOptions["1762697711867465729"]||0)+1;that._originalOptions["1762697711867465729"]=optionSequence;const optionParent=null;that.requestOriginalOptions({url:"/admin/auto/copy_table/1762697476680257537/findNameIdFromConfigTable1762697711867465729",isCurrent:()=>optionSequence===that._originalOptions["1762697711867465729"]&&true,data:{parentId:that.parent_id,formParameters:that.originalOptionParameters(),...(that.readOnlyCondition?{id:that.entity.fromConfigTableId}:{})},method:'POST',sendSessionId:true,success(res){if(res.code===200){that.from_config_table_list=res.data||[];}else uni.showModal({showCancel:false,content:res.msg});}});})();},
fromConfigTableIdDetailChange(item) { if(this.fromConfigTableIdReadOnly) return; this.entity.fromConfigTableId=item ? item.id : ''; this.entity.fromConfigTableName=item ? item.name : ''; },
loadOriginalOptions1762697712580497410() {if(!this.canLoadOriginalOptions())return;const that=this;that.to_yz_project_list=[];(()=>{that._originalOptions=that._originalOptions||{};const optionSequence=(that._originalOptions["1762697712580497410"]||0)+1;that._originalOptions["1762697712580497410"]=optionSequence;const optionParent=null;that.requestOriginalOptions({url:"/admin/auto/copy_table/1762697476680257537/findNameIdToYzProject1762697712580497410",isCurrent:()=>optionSequence===that._originalOptions["1762697712580497410"]&&true,data:{parentId:that.parent_id,formParameters:that.originalOptionParameters(),...(that.readOnlyCondition?{id:that.entity.toYzProjectId}:{})},method:'POST',sendSessionId:true,success(res){if(res.code===200){that.to_yz_project_list=res.data||[];}else uni.showModal({showCancel:false,content:res.msg});}});})();},
toYzProjectIdDetailChange(item) { if(this.toYzProjectIdReadOnly) return; this.entity.toYzProjectId=item ? item.id : ''; this.entity.toYzProjectName=item ? item.name : ''; },
selectionCurrent1762697713180282881() { return this._selection1762697713180282881?.()===true; },
openSelect1762697713180282881() {
    if(this.toConfigFirstMenuIdReadOnly || this.originalSelection1762697713180282881)return;
    const parent=String(this.entity.toYzProjectId??'');if(!/^[1-9][0-9]{0,18}$/.test(parent)||parent.length===19&&parent>'9223372036854775807'){uni.showModal({showCancel:false,content:'目标父范围尚未明确，请先选择或保存父记录。'});return;}const current=this.originalContext();this.originalSelectionParent1762697713180282881=parent;this._selection1762697713180282881=()=>current()&&parent===String(this.entity.toYzProjectId??'');
    this.originalSelection1762697713180282881=true;
    if(this.$deviceInfo?.is_pc===false && openMobileSelection(this,OriginalSelection1762697713180282881,"\u9009\u62E9\u4E00\u7EA7\u83DC\u5355-\u5168\u90E8\u9879\u76EE",
        {parent_id:this.originalSelectionParent1762697713180282881, selectedIds:this.entity.toConfigFirstMenuId, selectedNames:this.entity.toConfigFirstMenuName, selectedNameField:"name"},
        row=>this.onPopSelect1762697713180282881(row,false), ()=>this.onPopClose1762697713180282881(false)))return;
    this.$nextTick(()=>{if(this._selection1762697713180282881?.())this.$refs.selectPageDialog1762697713180282881.open();});
},
// 主动关闭与popup关闭事件分开，真实close会同步发change，不能回调自身形成递归。
onPopClose1762697713180282881(closePopup=true) { const opened=this.originalSelection1762697713180282881;this.originalSelection1762697713180282881=false;this._selection1762697713180282881=null;this.originalSelectionParent1762697713180282881='';if(closePopup&&opened)this.$refs.selectPageDialog1762697713180282881?.close(); },
onPopSelect1762697713180282881(row,closePopup=true) { this.permissionVersion++;if(this.toConfigFirstMenuIdReadOnly || !this._selection1762697713180282881?.() || !row || !originalRecordId(row.id))return;this.entity.toConfigFirstMenuId=row.id;this.entity.toConfigFirstMenuName=row.name; if(closePopup)this.onPopClose1762697713180282881(); },
customerButtonHandler1762710292862619650() { this.runOriginalButton("1762710292862619650"); },
showCustomerButtons() { const current=this.originalContext(),actions=this.originalButtons.filter(button=>this['customerButtonShow'+button.id]);if(!actions.length){uni.showToast({title:'暂无可用操作',icon:'none'});return;}uni.showActionSheet({itemList:actions.map(button=>button.name),success:res=>{if(current()&&actions[res.tapIndex])this['customerButtonHandler'+actions[res.tapIndex].id]();}}); },

    
    
    
    /** 留在只读显示中的已选文本仍来自原详情，编辑候选仅在当前表单就绪时加载。 */
    canLoadOriginalOptions() {
      return this._alive && this.permissionsReady && this.detailLoadState === 'ready'
        && (this.page_is_function_table || !this.readOnlyCondition);
    },
    invalidateOriginalOptions() {
      this._originalOptionsEpoch = (this._originalOptionsEpoch || 0) + 1;
      this._originalOptionWork = null;
    },
    /** 合并同一轮详情回填和联动观察器，恢复编辑时同时补载固定及动态候选。 */
    scheduleOriginalOptions(includeFixed = false) {
      if (!this.canLoadOriginalOptions()) return;
      if (this.page_is_function_table) {
        if (includeFixed) this.initLists();
        else this.initDynamicLists();
        return;
      }
      if (this._originalOptionWork) {
        this._originalOptionWork.includeFixed ||= includeFixed;
        return;
      }
      const work = { includeFixed };
      const current = this.originalContext();
      this._originalOptionWork = work;
      this.$nextTick(() => {
        if (this._originalOptionWork !== work) return;
        this._originalOptionWork = null;
        if (!current() || !this.canLoadOriginalOptions()) return;
        if (work.includeFixed) this.initLists();
        this.initDynamicLists();
      });
    },
    /** 详情回填时可能尚未触发字段观察器，候选直接消费当前表单的已配置联动值。 */
    originalOptionParameters() {
      const stored = uni.getStorageSync(this.formParametersName) || {};
      const fields = ["fromYzProjectId","toYzProjectId"];
      const values = {...stored.copyTable};
      for (const field of fields) values[field] = this.entity[field];
      return {...stored, copyTable: values};
    },
    /** 只读切换或重新读取当前记录后，旧候选回执不再写入原组件。 */
    requestOriginalOptions(options) {
      if (!this.canLoadOriginalOptions()) return null;
      const epoch = this._originalOptionsEpoch;
      const previous = options.isCurrent;
      const isCurrent = () => this.canLoadOriginalOptions() && epoch === this._originalOptionsEpoch && (!previous || previous());
      return this.originalRequest({...options, isCurrent});
    },
    initLists: function () {
      if (!this.canLoadOriginalOptions()) return;
      var that = this;
      that.loadOriginalOptions1762697710948913154();
that.loadOriginalOptions1762697712580497410();

    },
    refreshSonsData: function () {
      // this.getEntity();
      if (!this.originalChildrenReady) return;
      
    },
    initDynamicLists: function () {
      if (!this.canLoadOriginalOptions()) return;
      var that = this;
      that.loadOriginalOptions1762697711867465729();

    },
    emitDetailChange(action, entity, method) {
      // 仅修改保存时携带最新实体；新增、删除等动作继续使用旧字符串事件。
      var payload = action;
      if (action == 'save' && method == 'update' && entity && entity.id) {
        payload = {
          action: action,
          method: method,
          entity: entity
        };
      }
      if (this.is_props) {
        this.$emit('onChange', payload);
        return;
      }
      const openerEventChannel = this.getOpenerEventChannel ? this.getOpenerEventChannel() : null;
      if (openerEventChannel && openerEventChannel.emit) {
        openerEventChannel.emit('onChange', payload);
      }
    },
    closeDetail() {
      if (this.is_props) {
        this.$emit('onPopClose');
        return;
      }
      // 独立路由页关闭时复用全局返回兜底，避免没有历史栈时停留空操作。
      yzp.back();
    },
    getEntity: function () {
      if (this.page_is_function_table) {
        // 功能表没有物理业务表，刷新时只重载候选数据，避免访问标准详情接口。
        this.markOriginalRecordReady();
        this.scheduleOriginalOptions(true);
        return;
      }
      const that = this;
      const context = this.originalContext(), read = this._detailRead + 1;
      const current = () => context() && read === that._detailRead;
      let settled = false;
      // 业务失败、请求超时和无有效正文完成时统一收口，旧轮次不改变当前表单。
      const fail = res => {
        if (settled || !current()) return;
        settled = true;
        that.failDetailLoad(res, '无法读取详情数据');
      };
      const task = this.originalRequest({
        url: '/admin/auto/copy_table/1762697476680257537/detail/' + that.id + that.buildParentIdQuery(),
        sendSessionId: true,
        showLoading: false,
        showError: false,
        timeout: 25000,
        success(res) {
          if (settled || !current()) return;
          if (res.code != 200) { fail(res); return; }
          // 既有记录必须由当前请求回读同一字符串 ID，再进入原表单及写入口。
          if (!res.data || Array.isArray(res.data) || originalRecordId(res.data.id) !== that.id) {
            fail({msg: '详情返回记录与当前页面不一致，请刷新后重试'});
            return;
          }
          settled = true;
          that.invalidateOriginalOptions();
          that.applyOriginalServerForm(res.data);
          that.markOriginalRecordReady();
          that.detailLoadState = 'ready';
          that.scheduleOriginalOptions(true);
        },
        fail,
        complete: fail
      });
      if (!task) fail();
    },
    // 校验阶段只保留第一次保存。切换记录或会话时，新表单可以独立开始校验。
    async validateOriginalSave(onValid) {
      const current = this.originalContext();
      if (this._originalSaveValidation?.()) return;
      this._originalSaveValidation = current;
      const available = () => this._originalSaveValidation === current && current() &&
        !this.readOnlyCondition && !this.saving && (this.page_is_function_table || (this.id ? this.page_is_save : this.page_is_new));
      try {
        while (available()) {
          await this.$nextTick();
          const form = this.$refs.entityForm;
          if (!available() || !form) return;
          const values = JSON.stringify(this.entity);
          let failure;
          try { await form.validate(); } catch (error) { failure = { error }; }
          if (!available() || this.$refs.entityForm !== form) return;
          // 校验期间编辑了表单时，重新校验当前值再调用原保存或业务按钮。
          if (values !== JSON.stringify(this.entity)) continue;
          if (failure) {
            const err = failure.error;
            console.log('表单错误信息：', err);
            return;
          }
          return onValid(current);
        }
      } finally {
        if (this._originalSaveValidation === current) this._originalSaveValidation = null;
      }
    },
    saveEntity: async function (successFunction, close) {
      this.permissionVersion++;
      if (!this._alive || this.saving || this.readOnlyCondition || (!this.page_is_function_table && (this.id ? !this.page_is_save : !this.page_is_new))) return;
      var that = this;
      return this.validateOriginalSave(validationCurrent => {
        // 功能表沿用先校验再执行按钮的入口，没有标准 add/update。
        if (this.page_is_function_table) {
          successFunction?.({ code: 200, data: that.entity }, validationCurrent);
          return;
        }
        var method = 'add';
        if (!utils.isBlank(this.id)) {
          method = 'update';
        }
        
        that.originalRequest({
          url: '/admin/auto/copy_table/1762697476680257537/' + method + that.buildParentIdQuery(),
          data: that.entity,
          sendSessionId: true,
          method: 'POST',
          success: function (res) {
            if (res.code == 200) {
              const savedId = originalRecordId(res.data?.id);
              if (!savedId || method === 'update' && savedId !== that.id) {
                that.recordReady = false;
                uni.showModal({ showCancel: false, content: '保存返回记录与当前页面不一致，请重新读取后确认' });
                return;
              }
              const savedCurrent = that.originalContext(savedId);
              that.notifyMenuMutation();
              if (!validationCurrent()) return;
              that.id = savedId;
              that.applyOriginalServerForm(res.data);
              that.markOriginalRecordReady();
              // 新建后先确认真实记录ID，再继续原“先保存再执行”按钮动作。
              if (successFunction) {
                successFunction(res, savedCurrent);
              }
              if (!savedCurrent()) return;
              that.emitDetailChange('save', res.data, method);
              if (!savedCurrent()) return;
              if (that.is_props) {
                that.closeDetail();
              } else if (close || (!that.$deviceInfo.is_pc && false)) {
                that.closeDetail();
              } else {
                that.refreshSonsData();
              }
            } else {
              uni.showModal({
                showCancel: false,
                content: res.msg
              })
            }
          },
        })
      });
    }
  }
}
</script>
<style></style>
