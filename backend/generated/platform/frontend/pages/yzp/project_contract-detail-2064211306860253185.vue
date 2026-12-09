<template>
  <view class='detail-page' :class="{ ispc: $deviceInfo.is_pc, ismobile: !$deviceInfo.is_pc }" :style="$deviceInfo.is_pc ? {'--detail-grid-columns': detailGridColumns} : null">
    <view v-if="!is_props"><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-if='!readOnlyCondition' :border="false" title="合同管理" @clickRight="showCustomerButtons" :rightIcon="hasVisibleCustomerButtons ? 'more-filled' : ''"></uni-nav-bar><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-else :border="false" title="合同管理"></uni-nav-bar></view>
    <view class="base-info" type='line'>
      <view class='section-view yzp-detail-section' :aria-busy="detailLoadState === 'loading' ? 'true' : undefined">
        <view v-if="detailLoadState === 'loading'" class="yzp-detail-skeleton" role="status" aria-label="正在加载详情">
          <view v-for='(span, index) in [1,1,1,1,1,1,1,1,1,2,2]' :key='index' class='yzp-detail-skeleton__field' :style="$deviceInfo.is_pc ? {gridColumn: 'span ' + span} : null" aria-hidden='true'><view class='yzp-detail-skeleton__bar' /><view class='yzp-detail-skeleton__bar' /></view>
        </view>
        <view v-else-if="detailLoadState === 'error'" class="yzp-detail-load-error" role="alert">
          <text>{{ detailLoadError }}</text>
          <button type="default" size="mini" @click="retryDetailLoad">重新加载</button>
        </view>
        <uni-forms ref='entityForm' v-show="detailLoadState === 'ready'" :modelValue='entity' :rules="entity_rules" label-width="96px">
          <uni-forms-item label='项目' name='yzProjectId'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='yzProjectIdReadOnly'>{{readonlyDisplayText(entity.yzProjectName)}}</text><template v-if='!yzProjectIdReadOnly'><zxz-uni-data-select v-model='entity.yzProjectId' :localdata='yz_project_list' filterable :disabled='yzProjectIdReadOnly' dataKey='name' dataValue='id' remote :key="'original-options-2071000000000010001-'+originalRemoteOptions['2071000000000010001'].revision" :remote-selected="originalRemoteOptions['2071000000000010001'].selected" :remote-loading="originalRemoteOptions['2071000000000010001'].loading" :remote-has-more="originalRemoteOptions['2071000000000010001'].hasMore" @open="openOriginalRemoteOptions('2071000000000010001')" @inputChange="searchOriginalRemoteOptions('2071000000000010001',$event)" @loadMore="moreOriginalRemoteOptions('2071000000000010001')" @change='yzProjectIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='客户' name='projectCustomerId' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='projectCustomerIdReadOnly'>{{readonlyDisplayText(entity.projectCustomerName)}}</text><template v-if='!projectCustomerIdReadOnly'><zxz-uni-data-select v-model='entity.projectCustomerId' :localdata='project_customer_list' filterable :disabled='projectCustomerIdReadOnly' dataKey='name' dataValue='id' remote :key="'original-options-2062803079077695488-'+originalRemoteOptions['2062803079077695488'].revision" :remote-selected="originalRemoteOptions['2062803079077695488'].selected" :remote-loading="originalRemoteOptions['2062803079077695488'].loading" :remote-has-more="originalRemoteOptions['2062803079077695488'].hasMore" @open="openOriginalRemoteOptions('2062803079077695488')" @inputChange="searchOriginalRemoteOptions('2062803079077695488',$event)" @loadMore="moreOriginalRemoteOptions('2062803079077695488')" @change='projectCustomerIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='合同名称' name='name' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!nameReadOnly' v-model='entity.name' maxlength='100'   /><text v-if='nameReadOnly'>{{entity.name}}</text>
</uni-forms-item>
<uni-forms-item label='合同编号' name='contractNo' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!contractNoReadOnly' v-model='entity.contractNo' maxlength='100'   /><text v-if='contractNoReadOnly'>{{entity.contractNo}}</text>
</uni-forms-item>
<uni-forms-item label='合同金额' name='contractAmount' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!contractAmountReadOnly' v-model='entity.contractAmount'  type='number'  /><text v-if='contractAmountReadOnly'>{{entity.contractAmount}}</text>
</uni-forms-item>
<uni-forms-item label='维护费比例（%）' name='maintenanceFeeRatio'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!maintenanceFeeRatioReadOnly' v-model='entity.maintenanceFeeRatio'  type='number'  /><text v-if='maintenanceFeeRatioReadOnly'>{{entity.maintenanceFeeRatio}}</text>
<view class='input-tips'>合同明确约定的维护费百分比，例如10表示10%。未约定比例或按固定金额收费时留空；收费起算时间和条件以合同及备注为准。</view>
</uni-forms-item>
<uni-forms-item label='回款金额' name='receivedAmount'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!receivedAmountReadOnly' v-model='entity.receivedAmount'  type='number'  /><text v-if='receivedAmountReadOnly'>{{entity.receivedAmount}}</text>
</uni-forms-item>
<uni-forms-item label='签署日期' name='signDate'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-datetime-picker type='date' :disabled='signDateReadOnly' v-model='entity.signDate' />
</uni-forms-item>
<uni-forms-item label='合同状态' name='contractStatus'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='contractStatusReadOnly'>{{entity.contractStatusShow}}</text><template v-if='!contractStatusReadOnly'><uni-data-checkbox :disabled='contractStatusReadOnly' v-model='entity.contractStatus' :localdata='contractStatusRange' /></template>
</uni-forms-item>
<uni-forms-item label='合同扫描件' name='contractScanFiles'  style='grid-column: span 2;' v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<yzp-file-library v-model='entity.contractScanFiles' config-column-id='2071000000000010010' page-id='2064211306860253185' table-id='2071000000000000001' :record-id='id' :parent-id='parent_id' :parent-page-sn='parent_page_sn' access-mode='PROTECTED' accept='image,file' :max-count='5' :max-size-mb='50' :extensions='[]' :allow-library='true' :crop-images='false' :readonly='contractScanFilesReadOnly' primary-color="#0ab3ad" />
</uni-forms-item>
<uni-forms-item label='备注' name='notes'  style='grid-column: span 2;' v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!notesReadOnly' type='textarea' maxlength='-1' v-model='entity.notes' />
<text v-else style='max-width: 100%; white-space: pre-wrap; overflow-wrap: anywhere;'>{{entity.notes}}</text>
</uni-forms-item>

        </uni-forms>
      </view>
      
    </view>
    
    <view v-if="originalChildrenReady" class='yzp-detail-children yzp-child-inline-actions'><view class="yzp-child-tabs"><scroll-view class="yzp-child-tabs__scroll" scroll-x><view class="yzp-child-tabs__inner">
<template v-for="index in visibleSonIndices" :key="index"><view class="yzp-child-tabs__item" :class="{'is-active':activeSonItem===index}" @click="onClickSonItem({currentIndex:index})"><text class="yzp-child-tabs__text">{{sonItems[index]}}</text></view></template>
</view></scroll-view></view><view class="yzp-child-content"><view v-if="visibleSonIndices.includes(0)" v-show="activeSonItem === 0"><ChildList2064211307250323458 :key="id + ':2064211307250323458'" :parent_id='id' :parentReadOnlyCondition='readOnlyCondition' :parent_page_sn='page_sn' :is_son_page='true' :child_page_open_type='2' ref='ChildList2064211307250323458' /></view><view v-if="visibleSonIndices.includes(1)" v-show="activeSonItem === 1"><ChildList2064211307292266497 :key="id + ':2064211307292266497'" :parent_id='id' :parentReadOnlyCondition='readOnlyCondition' :parent_page_sn='page_sn' :is_son_page='true' :child_page_open_type='2' ref='ChildList2064211307292266497' /></view><view v-if="visibleSonIndices.includes(2)" v-show="activeSonItem === 2"><ChildList2064211307321626625 :key="id + ':2064211307321626625'" :parent_id='id' :parentReadOnlyCondition='readOnlyCondition' :parent_page_sn='page_sn' :is_son_page='true' :child_page_open_type='2' ref='ChildList2064211307321626625' /></view></view></view><view v-else class='section-view'>为避免数据丢失，请先保存当前页面的数据，再维护子表。</view>
    <view class='yzp-detail-fixed-spacer' style="height:150px;" v-if="!is_props"></view><view class='yzp-detail-fixed-actions'><view class='bottom-buttons' :class="{ 'is-embedded': is_props }"><button type='warn' size="mini" v-if="!readOnlyCondition && page_is_delete && $yzp.hasPagePermission(page_sn,'is_delete')" @click='deleteEntity()'>删除</button><button type='primary' size="mini" v-if="!readOnlyCondition && !page_is_function_table && (id ? page_is_save : page_is_new) && $yzp.hasPagePermission(page_sn,id ? 'is_update' : 'is_new')" @click='saveEntity()'>保存</button><button type='default' size="mini" v-if="$deviceInfo.is_pc || is_props" @click="closeDetail()">关闭</button></view></view>
  </view>
</template>
<script>
import utils from "@/common/utils";
import yzp from "@/common/yzp_runtime/yzp-runtime";
import project from "@/common/project";
import { createOriginalRemoteOptionsMixin } from '@/common/yzp_runtime/originalRemoteOptionsMixin';
import ChildList2064211307250323458 from "@/pages/yzp/project_payment_plan-list-2071000000000001002.vue";
import ChildList2064211307292266497 from "@/pages/yzp/project_invoice_record-list-2071000000000001003.vue";
import ChildList2064211307321626625 from "@/pages/yzp/project_payment_record-list-2071000000000001004.vue";

const originalRecordId=value=>typeof value==='string' && !['null','undefined'].includes(value.trim())?value.trim():'';

export default {
  mixins:[createOriginalRemoteOptionsMixin([{"id":"2071000000000010001","field":"yzProjectId","list":"yz_project_list","endpoint":"/admin/auto/project_contract/2064211306860253185/findNameIdYzProject2071000000000010001","requireParent":false,"requireTargetParent":false,"sameParent":false,"targetParentField":null,"readonlyField":"yzProjectIdReadOnly"},{"id":"2062803079077695488","field":"projectCustomerId","list":"project_customer_list","endpoint":"/admin/auto/project_contract/2064211306860253185/findNameIdProjectCustomer2062803079077695488","requireParent":false,"requireTargetParent":false,"sameParent":false,"targetParentField":null,"readonlyField":"projectCustomerIdReadOnly"}]),project.detailPageMixins?.["2064211306860253185"] || {}],
  components: {
    ChildList2064211307250323458,ChildList2064211307292266497,ChildList2064211307321626625,
  },
  props: ['is_props', 'props_id', 'props_parent_id', 'props_parent_page_sn', 'parentReadOnlyCondition'],
  data() {
    return {
      id: '',
      parent_id: '',
      yzpMenuId: '',
      page_sn: '2064211306860253185',
      parent_page_sn: '',
      formParametersName: 'formParameters2064211306860253185',
      loadEntitySuccess: false,
      detailLoadState: 'loading',
      detailLoadError: '',
      detailLoadOptions: null,
      yz_project_list:[],project_customer_list:[],contractStatusRange:[{"text":"\u8349\u7A3F","value":1},{"text":"\u5DF2\u7B7E\u7F72","value":2},{"text":"\u5C65\u7EA6\u4E2D","value":3},{"text":"\u5DF2\u5B8C\u6210","value":4},{"text":"\u5DF2\u7EC8\u6B62","value":5}],originalButtons:[],page_is_update:true,page_is_save:true,page_is_delete:true,page_is_new:true,page_is_copy:false,page_is_function_table:false,detailGridColumns:2,permissionVersion:0,permissionsReady:false,recordReady:false,saving:false,routeReadOnly:false,changes:{},sonItems:["\u4ED8\u6B3E\u8BA1\u5212","\u53D1\u7968\u7BA1\u7406","\u56DE\u6B3E\u8BB0\u5F55"],sonPageIds:["2071000000000001002","2071000000000001003","2071000000000001004"],currentSonItem:0,
      
      
      entity: {
        yzProjectId:"",projectCustomerId:"",name:"",contractNo:"",contractAmount:"",maintenanceFeeRatio:"",receivedAmount:yzp.decimalFormValue("0"),signDate:"",contractStatus:"",contractScanFiles:[],notes:"",
      },
      entity_column_readonly: {
        yzProjectId:false,projectCustomerId:false,name:false,contractNo:false,contractAmount:false,maintenanceFeeRatio:false,receivedAmount:true,signDate:false,contractStatus:false,contractScanFiles:false,notes:false,
      },
      entity_rules: {
        yzProjectId:{rules:[]},projectCustomerId:{rules:[{"required":true,"errorMessage":"\u5BA2\u6237\u4E3A\u5FC5\u586B\u9879"}]},name:{rules:[{"required":true,"errorMessage":"\u5408\u540C\u540D\u79F0\u4E3A\u5FC5\u586B\u9879"},{"maxLength":100,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},contractNo:{rules:[{"required":true,"errorMessage":"\u5408\u540C\u7F16\u53F7\u4E3A\u5FC5\u586B\u9879"},{"maxLength":100,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},contractAmount:{rules:[{"required":true,"errorMessage":"\u5408\u540C\u91D1\u989D\u4E3A\u5FC5\u586B\u9879"},{"format":"number","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6570\u5B57"}]},maintenanceFeeRatio:{rules:[{"format":"number","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6570\u5B57"}]},receivedAmount:{rules:[{"format":"number","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6570\u5B57"}]},signDate:{rules:[]},contractStatus:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},contractScanFiles:{rules:[]},notes:{rules:[]},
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
    
  },
  computed: {
    yzProjectIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.yzProjectId; },
projectCustomerIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.projectCustomerId; },
nameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.name; },
contractNoReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.contractNo; },
contractAmountReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.contractAmount; },
maintenanceFeeRatioReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.maintenanceFeeRatio; },
receivedAmountReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.receivedAmount; },
signDateReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.signDate; },
contractStatusReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.contractStatus; },
contractScanFilesReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.contractScanFiles; },
notesReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.notes; },
hasVisibleCustomerButtons() { this.permissionVersion;return this.originalButtons.some(button=>this['customerButtonShow'+button.id]); },
parentId() { return this.parent_id || ''; },
originalChildrenReady() { return this.recordReady && this.permissionsReady && Boolean(this.id) && originalRecordId(this.entity.id)===this.id; },
readOnlyCondition() { this.permissionVersion;return !this.permissionsReady || Boolean(this.id && !this.recordReady) || Boolean(this.parentReadOnlyCondition || this.routeReadOnly || getApp().globalData.readOnly || (this.page_is_function_table ? !this.page_is_update : this.id ? !this.page_is_update : !this.page_is_new)) || !yzp.hasPagePermission(this.page_sn,this.page_is_function_table || this.id ? 'is_update' : 'is_new'); },
visibleSonIndices() {
  const configured = 'hiddenChildPageIds' in this ? this.hiddenChildPageIds : null;
  const hidden = Array.isArray(configured) ? configured : [];
  return this.sonPageIds.map((_, index) => index).filter(index => !hidden.includes(this.sonPageIds[index]));
},
activeSonItem() {
  return this.visibleSonIndices.includes(this.currentSonItem) ? this.currentSonItem : this.visibleSonIndices[0];
},

    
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
      uni.$emit('yzpMenuChanged', { pageId: '2064211306860253185', tableName: 'project_contract' });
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
      formParameters.projectContract = {};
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
 this.disposeOriginalDetail();this._alive=true;this._detailTasks=[];this._detailRead=0;this.entity={yzProjectId:"",projectCustomerId:"",name:"",contractNo:"",contractAmount:"",maintenanceFeeRatio:"",receivedAmount:yzp.decimalFormValue("0"),signDate:"",contractStatus:"",contractScanFiles:[],notes:"",};this.changes={};this.loadEntitySuccess=false;this.detailLoadState='loading';this.detailLoadError='';this.recordReady=false;this.permissionsReady=false;this.saving=false;this._applyingServerForm=false;this.routeReadOnly=options.parentReadOnly==='1';this.initializeMultiSelections?.();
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
 const copying=method==='POST'&&route.startsWith("/admin/auto/project_contract/2064211306860253185"+'/copy/');
 const mutation=copying||route==="/admin/auto/project_contract/2064211306860253185"&&method==='DELETE'||method==='POST'&&["/admin/auto/project_contract/2064211306860253185"+'/add',"/admin/auto/project_contract/2064211306860253185"+'/update'].includes(route);
 if(mutation){
  this.permissionVersion++;
  // 复制使用独立权限，并且只能复制当前详情已加载的记录。
  if(this.saving||(copying ? route!=="/admin/auto/project_contract/2064211306860253185"+'/copy/'+this.id||!this.canCopyOriginalRecord : this.readOnlyCondition))return null;
  this.saving=true;
 }
 const read=route.startsWith("/admin/auto/project_contract/2064211306860253185"+'/detail/'),sequence=read?++this._detailRead:0,active=()=>current()&&(!read||sequence===this._detailRead)&&(typeof options.isCurrent!=='function'||options.isCurrent());
 const complete=options.complete,success=options.success,fail=options.fail;
 const task=yzp.request({...options,...(read||method==='POST'&&["/admin/auto/project_contract/2064211306860253185/add","/admin/auto/project_contract/2064211306860253185/update"].includes(route)?{decimalResponseFields:{"contractAmount":false,"maintenanceFeeRatio":false,"receivedAmount":false}}:{}),isCurrent:active,success:res=>{if(active())success?.call(options,res);},fail:error=>{if(active())fail?.call(options,error);},complete:value=>{if(this._alive&&epoch===this._detailEpoch&&parent===this.parent_id&&identity===this.currentIdentity()){if(mutation)this.saving=false;complete?.call(options,value);}}});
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
change(field,value) {if(this.readOnlyCondition||!["yzProjectId","projectCustomerId","name","contractNo","contractAmount","maintenanceFeeRatio","signDate","contractStatus","contractScanFiles","notes"].includes(field))return;this.entity[field]=value;this.changes[field]=value;},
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
    url:"/admin/auto/project_contract/2064211306860253185"+(deleting?'':'/copy/'+id)+this.buildParentIdQuery(),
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

    loadOriginalOptions2071000000000010001() {this.loadOriginalRemoteOptions("2071000000000010001");},
yzProjectIdDetailChange(item) { if(this.yzProjectIdReadOnly) return; this.entity.yzProjectId=item ? item.id : ''; this.entity.yzProjectName=item ? item.name : ''; },
loadOriginalOptions2062803079077695488() {this.loadOriginalRemoteOptions("2062803079077695488");},
projectCustomerIdDetailChange(item) { if(this.projectCustomerIdReadOnly) return; this.entity.projectCustomerId=item ? item.id : ''; this.entity.projectCustomerName=item ? item.name : ''; },
showCustomerButtons() { const current=this.originalContext(),actions=this.originalButtons.filter(button=>this['customerButtonShow'+button.id]);if(!actions.length){uni.showToast({title:'暂无可用操作',icon:'none'});return;}uni.showActionSheet({itemList:actions.map(button=>button.name),success:res=>{if(current()&&actions[res.tapIndex])this['customerButtonHandler'+actions[res.tapIndex].id]();}}); },
onClickSonItem(e) { if(this.currentSonItem!==e.currentIndex)this.currentSonItem=e.currentIndex; },

    
    
    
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
      const fields = [];
      const values = {...stored.projectContract};
      for (const field of fields) values[field] = this.entity[field];
      return {...stored, projectContract: values};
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
      that.loadOriginalOptions2071000000000010001();
that.loadOriginalOptions2062803079077695488();

    },
    refreshSonsData: function () {
      // this.getEntity();
      if (!this.originalChildrenReady) return;
      this.$refs.ChildList2064211307250323458?.refreshData();
this.$refs.ChildList2064211307292266497?.refreshData();
this.$refs.ChildList2064211307321626625?.refreshData();
    },
    initDynamicLists: function () {
      if (!this.canLoadOriginalOptions()) return;
      var that = this;
      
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
        url: '/admin/auto/project_contract/2064211306860253185/detail/' + that.id + that.buildParentIdQuery(),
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
        
        const submitted = JSON.parse(JSON.stringify(that.entity));
        let resumeSave;
        that.originalRequest({
          url: '/admin/auto/project_contract/2064211306860253185/' + method + that.buildParentIdQuery(),
          data: that.entity,
          sendSessionId: true,
          method: 'POST',
          complete() {
            if (resumeSave) that.$nextTick(() => { if (resumeSave()) that.saveEntity(successFunction, close); });
          },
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
              // 只比较实际请求发出以后的可写字段。回执已经包含同一编辑时直接接受回显。
              const pending = Object.fromEntries(["yzProjectId","projectCustomerId","name","contractNo","contractAmount","maintenanceFeeRatio","signDate","contractStatus","contractScanFiles","notes"].filter(field => {
                const actual = JSON.stringify(that.entity[field]);
                return actual !== JSON.stringify(submitted[field]) && actual !== JSON.stringify(res.data[field]);
              }).map(field => [field, that.entity[field]]));
              that.applyOriginalServerForm(res.data);
              that.markOriginalRecordReady();
              if (!that.readOnlyCondition && Object.keys(pending).length > 0) {
                // 保留服务器回显和新输入。返还操作结果，但在新输入保存前保持详情打开。
                that.entity = {...that.entity, ...pending};
                if (successFunction || close)
                  resumeSave = that.originalContext();
                that.emitDetailChange('save', res.data, method);
                return;
              }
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
