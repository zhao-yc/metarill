<template>
  <view class='detail-page' :class="{ ispc: $deviceInfo.is_pc, ismobile: !$deviceInfo.is_pc }" :style="$deviceInfo.is_pc ? {'--detail-grid-columns': detailGridColumns} : null">
    <view v-if="!is_props"><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-if='!readOnlyCondition' :border="false" title="按钮"></uni-nav-bar><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-else :border="false" title="按钮"></uni-nav-bar></view>
    <view class="base-info" type='line'>
      <view class='section-view yzp-detail-section' :aria-busy="detailLoadState === 'loading' ? 'true' : undefined">
        <view v-if="detailLoadState === 'loading'" class="yzp-detail-skeleton" role="status" aria-label="正在加载详情">
          <view v-for='(span, index) in [1, 1, 1]' :key='index' class='yzp-detail-skeleton__field' :style="$deviceInfo.is_pc ? {gridColumn: 'span ' + span} : null" aria-hidden='true'><view class='yzp-detail-skeleton__bar' /><view class='yzp-detail-skeleton__bar' /></view>
        </view>
        <view v-else-if="detailLoadState === 'error'" class="yzp-detail-load-error" role="alert">
          <text>{{ detailLoadError }}</text>
          <button type="default" size="mini" @click="retryDetailLoad">重新加载</button>
        </view>
        <uni-forms ref='entityForm' v-show="detailLoadState === 'ready'" :modelValue='entity' :rules="entity_rules" label-width="96px">

<uni-forms-item label='id' name='id'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: ""}, entity)'>
<uni-easyinput primaryColor="#007aff" v-if='!idReadOnly' v-model='entity.id' maxlength='50'  />
<text v-if='idReadOnly'>{{entity.id}}</text>
</uni-forms-item>

<uni-forms-item label='名称' name='name' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: ""}, entity)'>
<uni-easyinput primaryColor="#007aff" v-if='!nameReadOnly' v-model='entity.name' maxlength='50'  />
<text v-if='nameReadOnly'>{{entity.name}}</text>
</uni-forms-item>

<uni-forms-item label='排序号' name='sortNo' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: ""}, entity)'>
<uni-easyinput primaryColor="#007aff" v-if='!sortNoReadOnly' v-model='entity.sortNo'  type='number' />
<text v-if='sortNoReadOnly'>{{entity.sortNo}}</text>
</uni-forms-item>

        </uni-forms>
      </view>

    </view>


    <view style="height:150px;" v-if="!is_props"></view><view><view class='bottom-buttons' :class="{ 'is-embedded': is_props }"><button type='warn' size="mini" v-if="detailLoadState === 'ready' && !readOnlyCondition && page_is_delete" @click='deleteEntity()'>删除</button><button type='primary' size="mini" v-if="detailLoadState === 'ready' && !readOnlyCondition && !page_is_function_table" @click='saveEntity()'>保存</button><button type='default' size="mini" @click="closeDetail()">关闭</button><!--<button type='primary' size="mini" v-if="!readOnlyCondition" @click='saveEntity(null, true)'>保存并关闭</button>--><template v-if="detailLoadState === 'ready'"><button type='primary' size='mini' v-if="id && page_is_copy && !readOnlyCondition" @click='copyEntity()'>复制</button></template></view></view>
  </view>
</template>
<script>
import utils from "@/common/utils";
import yzp from "@/common/yzp_runtime/yzp-runtime";
import project from "@/common/project";


export default {

  components: {

  },
  props: ['is_props', 'props_id', 'props_parent_id', 'props_parent_page_sn', 'parentReadOnlyCondition'],
  data() {
    return {
      id: '',
      parent_id: '',
      yzpMenuId: '',
      page_sn: '2123324900609867777',
      parent_page_sn: '',
      formParametersName: 'formParameters2123324900609867777',
      loadEntitySuccess: false,
      detailLoadState: 'loading',
      detailLoadError: '',
      detailLoadVersion: 0,
      detailLoadOptions: null,
      routeReadOnly: false,
      page_is_update:  true ,page_is_delete:  true ,page_is_new:  true ,page_is_copy:  true ,page_is_function_table:  false ,detailGridColumns: 2,permissionVersion: 0,


      entity: {
        id:'',name:'',sortNo:99,
      },
      entity_column_readonly: {
        id:true,name:false,sortNo:false,
      },
      entity_rules: {
        id: {  rules: [  {      maxLength: 50,     errorMessage: '长度需在{maxLength}个字符以内',  },  ]},name: {  rules: [  {      required: true,     errorMessage: '名称为必填项',  },  {      maxLength: 50,     errorMessage: '长度需在{maxLength}个字符以内',  },  ]},sortNo: {  rules: [  {      required: true,     errorMessage: '排序号为必填项',  },  {      pattern: '^-?\\d+$',     errorMessage: '只能输入整数',  },  ]},
      }
    }
  },
  watch: {

  },
  computed: {
    readOnlyCondition() {
      this.permissionVersion;
      const allowed = this.id ? this.page_is_update : this.page_is_new;
      return !allowed || this.parentReadOnlyCondition || this.routeReadOnly ||
        !yzp.hasPagePermission(this.page_sn, this.id ? 'is_update' : 'is_new');
    },
    idReadOnly(){ return this.readOnlyCondition || this.entity_column_readonly.id; },
    nameReadOnly(){ return this.readOnlyCondition || this.entity_column_readonly.name; },
    sortNoReadOnly(){ return this.readOnlyCondition || this.entity_column_readonly.sortNo; },
    hasVisibleCustomerButtons() {if (this.detailLoadState !== 'ready') return false;this.permissionVersion;return false;},
  },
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
  onUnload() {
    this.detailLoadVersion++;
  },
  beforeUnmount() {
    this.detailLoadVersion++;
  },
  methods: {
    // 成功写入只失效关联资源的角标，普通详情读取不产生刷新事件。
    notifyMenuMutation() {
      uni.$emit('yzpMenuChanged', { pageId: '2123324900609867777', tableName: 'config_button' });
    },
    initPage(e) {
      this.detailLoadOptions = e;
      const version = ++this.detailLoadVersion;
      this.detailLoadState = 'loading';
      this.detailLoadError = '';
      // 功能表没有物理业务表，不能把菜单或 URL 参数当作实体 ID 使用。
      this.id = this.page_is_function_table ? '' : e.id;
      this.parent_id = e.parent_id;
      this.parent_page_sn = e.parent_page_sn;
      this.routeReadOnly = e.parentReadOnly === '1';
      // 入口标识仅用于导航定位，不参与后端权限判定。
      this.yzpMenuId = e.yzpMenuId || '';

      //全局只读
      if (getApp().globalData.readOnly) {
        this.page_is_update = false
      }

      //初始化成对象，不然会当字符串处理，会报错
      var formParameters = uni.getStorageSync(this.formParametersName) || {};
      formParameters.configButton = {};
      uni.setStorageSync(this.formParametersName, formParameters);

      // 权限和主记录共用同一轮次，重试或离开时丢弃迟到的回包。
      let settled = false;
      const current = () => version === this.detailLoadVersion;
      const fail = (res) => {
        if (settled || !current()) return;
        settled = true;
        this.failDetailLoad(res, '无法读取详情权限');
      };
      const request = this.refreshCurrentPermissions(() => {
        if (!current()) return;
        settled = true;
        if (!this.page_is_function_table && !utils.isBlank(this.id)) {
          this.getEntity(version);
        } else {
          this.detailLoadState = 'ready';
          if (this.page_is_function_table) this.loadEntitySuccess = true;
          this.initLists();
        }
      }, fail, { isCurrent: current, showLoading: false, showError: false, timeout: 25000, complete: fail });
      if (!request) fail();
    },
    retryDetailLoad() {
      if (this.detailLoadState === 'error' && this.detailLoadOptions) this.initPage(this.detailLoadOptions);
    },
    failDetailLoad(res, fallback) {
      const msg = /timeout/i.test(res?.errMsg || '') ? '读取超时，请重试' : (res?.msg || res?.message || fallback);
      if (this.detailLoadState === 'ready') {
        // 同一记录刷新失败时继续显示最近一次成功的表单。
        uni.showModal({ showCancel: false, content: msg });
      } else {
        this.detailLoadError = msg;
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
    copyEntity: function() {var that = this;uni.showModal({title: '确定要复制吗？',success(modal) {	if (modal.confirm) {		yzp.request({url: '/admin/auto/config_button/2123324900609867777/copy/'+that.id + that.buildParentIdQuery(),method: 'POST',			sendSessionId:true,			success: function(res) {				if (res.code == 200) {that.notifyMenuMutation();					that.getOpenerEventChannel().emit('onChange', 'copy');					uni.navigateBack();				} else {					uni.showModal({						showCancel: false,						content: res.msg					})				}			},		})	}}})},showCustomerButtons: function() {var that = this;var actions = [];if (actions.length == 0) {uni.showToast({title: '暂无可用操作', icon: 'none'});return;}uni.showActionSheet({itemList: actions.map(function(item) { return item.name; }),success: function(res) {actions[res.tapIndex].handler();}});},/* 刷新权限快照后递增版本，触发按钮显示重新计算。 */refreshCurrentPermissions: function(done, fail, options) {var that = this;var notify = function(callback) { return function(res) {that.permissionVersion++;if (typeof callback === 'function') { callback(res); }}; };return yzp.refreshCurrentPermissions(notify(done), notify(fail || done), options);},



    initLists: function () {
      // 整页只读时只展示详情数据，不加载编辑候选项接口。
      if (this.readOnlyCondition && !this.page_is_function_table) {
        return;
      }
      var that = this;

    },
    refreshSonsData: function () {
      // this.getEntity();

    },
    initDynamicLists: function () {
      // 整页只读时不响应联动候选项加载。
      if (this.readOnlyCondition && !this.page_is_function_table) {
        return;
      }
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
    getEntity: function (version = ++this.detailLoadVersion) {
      if (this.page_is_function_table) {
        // 功能表刷新只重载候选项，避免请求物理表详情。
        this.initLists();
        this.loadEntitySuccess = true;
        return;
      }
      var that = this;
      let settled = false;
      const current = () => version === that.detailLoadVersion;
      const fail = (res) => {
        if (settled || !current()) return;
        settled = true;
        that.failDetailLoad(res, '无法读取详情数据');
      };
      const request = yzp.request({
        url: '/admin/auto/config_button/2123324900609867777/detail/' + that.id + that.buildParentIdQuery(),
        sendSessionId: true,
        showLoading: false,
        showError: false,
        timeout: 25000,
        isCurrent: current,
        success: function (res) {
          if (!current()) return;
          if (res.code != 200 || !res.data) {
            fail(res);
            return;
          }
          that.entity = res.data;

          that.loadEntitySuccess = true;
          that.detailLoadState = 'ready';
          settled = true;
          that.initLists();
        },
        fail,
        complete: fail
      });
      if (!request) fail();
    },
    saveEntity: function (successFunction, close) {
      var that = this;
      if (this.page_is_function_table) {
        // 功能表不走标准 add/update，只校验表单后交给自定义按钮继续执行。
        this.$refs.entityForm.validate().then(valid_res => {
          if (successFunction) {
            successFunction({ code: 200, data: that.entity });
          }
        }).catch(err => {

          console.log('表单错误信息：', err);
        })
        return;
      }
      this.$refs.entityForm.validate().then(valid_res => {
        //console.log('表单数据信息：', valid_res);
        var method = 'add';
        if (!utils.isBlank(this.id)) {
          method = 'update';
        }
        that.entity.configCustomPageId = that.parent_id;
        yzp.request({
          url: '/admin/auto/config_button/2123324900609867777/' + method + that.buildParentIdQuery(),
          data: that.entity,
          sendSessionId: true,
          method: 'POST',
          success: function (res) {
            if (res.code == 200) {
              that.notifyMenuMutation();
              if (successFunction) {
                successFunction(res);
              }
              that.id = res.data.id;
              that.entity = res.data;
              that.emitDetailChange('save', res.data, method);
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
      }).catch(err => {

        console.log('表单错误信息：', err);
      })
    },
    deleteEntity: function () {
      var that = this;
      uni.showModal({
        title: '确定要删除吗？',
        confirmColor: '#007aff',
        success(modal) {
          if (modal.confirm) {
            yzp.request({
              url: '/admin/auto/config_button/2123324900609867777' + that.buildParentIdQuery(),
              method: 'DELETE',
              data: that.entity,
              sendSessionId: true,
              success: function (res) {
                if (res.code == 200) {
                  that.notifyMenuMutation();
                  that.emitDetailChange('delete');
                  that.closeDetail();
                } else {
                  uni.showModal({
                    showCancel: false,
                    content: res.msg
                  })
                }
              },
            })
          }
        }
      })
    }
  }
}
</script>
<style></style>
