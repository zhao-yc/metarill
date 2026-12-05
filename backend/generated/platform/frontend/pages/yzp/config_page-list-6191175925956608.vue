<template>
  <view class='list-page main-page' >
    <!-- PC端 -->
    
    <view v-if='$deviceInfo.is_pc' class='list-page-pc'>
      <uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false" title="配置页面"></uni-nav-bar>
      <view class="list-page-pc-body" :aria-busy="load_more_status === 'loading' ? 'true' : undefined" :aria-label="showListSkeleton ? '正在加载列表' : undefined">
          <uni-forms label-width="auto" class="pc-filters" :modelValue='filters' v-if="page_is_filter">
            <uni-forms-item label='名称'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.name' confirm-type='search' @confirm='filterList'  /></uni-forms-item>
<uni-forms-item label='表名'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.configTableTableName' confirm-type='search' @confirm='filterList' focus /></uni-forms-item>

            <view class="pc-filters-buttons">
              <button class='cancel-btn' size="mini" @click='resetFilter'>重置</button>
              <button size="mini" type='primary' @click='filterList'>筛选</button>
            </view>
          </uni-forms>
          <view class="list-page-buttons">
            <button size="mini" type='primary' @click="toDetail('')" v-if="permissionVersion >= 0 && !readOnlyCondition && page_is_new && $yzp.hasPagePermission(page_sn, 'is_new')">新增</button>
            
          </view>
          <uni-table class="list-page-pc-body-table" border  stripe emptyText="暂无更多数据"><uni-tr>
<!-- 操作列可见性与默认查看权限分离，行内按钮按自身规则显示。 --><uni-th align="center" v-if="true" width="">操作</uni-th>
<uni-th >名称</uni-th>
<uni-th >表名</uni-th>
<uni-th >config_table_name</uni-th>
<uni-th >parent_config_table_id</uni-th>
<uni-th >parent_config_table_name</uni-th>
<uni-th >parent_config_page_id</uni-th>
<uni-th >parent_config_page_name</uni-th>
<uni-th >yz_project_name</uni-th>
<uni-th >import_no</uni-th>
<uni-th >insert_time</uni-th>
<uni-th >update_time</uni-th>
<uni-th >insert_manager_id</uni-th>
<uni-th >update_manager_id</uni-th>
<uni-th >insert_manager_real_name</uni-th>
<uni-th >update_manager_real_name</uni-th>
<uni-th >insert_user_name</uni-th>
<uni-th >update_user_name</uni-th>
<uni-th >所属后台</uni-th>
</uni-tr>
<template v-if="showListSkeleton">
  <uni-tr v-for="row in listSkeletonRowCount" :key="'skeleton-' + row" class="yzp-list-skeleton__row" aria-hidden="true">
    <uni-td v-if="true"><view class="yzp-list-skeleton__bar" /></uni-td>
    <uni-td v-for="column in 18" :key="column"><view class="yzp-list-skeleton__bar" /></uni-td>
  </uni-tr>
</template>
<uni-tr :class="clicked_id == item.id ? 'uni-table-tr-clicked' : ''" v-for='(item, index) in list' :key='item.id'><uni-td v-if="true" class="buttons"><view><view class='list-action-link' v-if="permissionVersion &gt;= 0 &amp;&amp; page_is_edit &amp;&amp; $yzp.hasPagePermission(page_sn, &apos;is_query&apos;)" @click='toDetail(item.id)'>查看</view>
<view class='list-action-link' v-if="customerButtonShow1675705392114606082(item)" @click='customerButtonHandler1675705392114606082(item)'>生成代码</view>
<view class='list-action-link' v-if="customerButtonShow1676949833760571394(item)" @click='customerButtonHandler1676949833760571394(item)'>列权限</view>
<view class='list-action-link' v-if="customerButtonShow1678020383436009473(item)" @click='customerButtonHandler1678020383436009473(item)'>配置表</view>
<view class='list-action-link' v-if="customerButtonShow2111122691124760576(item)" @click='customerButtonHandler2111122691124760576(item)'>详情布局</view></view></uni-td><uni-td><text class='list-column-important'>{{item.name}}</text></uni-td>
<uni-td><text >{{item.configTableTableName}}</text></uni-td>
<uni-td><text >{{item.configTableName}}</text></uni-td>
<uni-td><text >{{item.parentConfigTableId}}</text></uni-td>
<uni-td><text >{{item.parentConfigTableName}}</text></uni-td>
<uni-td><text >{{item.parentConfigPageId}}</text></uni-td>
<uni-td><text >{{item.parentConfigPageName}}</text></uni-td>
<uni-td><text >{{item.yzProjectName}}</text></uni-td>
<uni-td><text >{{item.importNo}}</text></uni-td>
<uni-td><text >{{item.insertTime}}</text></uni-td>
<uni-td><text >{{item.updateTime}}</text></uni-td>
<uni-td><text >{{item.insertManagerId}}</text></uni-td>
<uni-td><text >{{item.updateManagerId}}</text></uni-td>
<uni-td><text >{{item.insertManagerRealName}}</text></uni-td>
<uni-td><text >{{item.updateManagerRealName}}</text></uni-td>
<uni-td><text >{{item.insertUserName}}</text></uni-td>
<uni-td><text >{{item.updateUserName}}</text></uni-td>
<uni-td><text>{{$yzp.relationDisplayText(item.yzAdminTypeName)}}</text></uni-td>
</uni-tr></uni-table>
          <view v-if="list_error" role="alert" class="uni-pagination-box"><text>{{list_error}}</text><button size="mini" @click="retryListRequest">重试加载</button></view>
          <view v-if="page_size>0" class="uni-pagination-box">
            <uni-pagination :key="page_no + ':' + pagination_version" show-icon :page-size="page_size" :current="page_no" :total="rows_qty"
              @change="paginationChange" />
          </view>
          
        </view>
    </view>
    
    <!-- 移动端 -->
    <view v-if='!$deviceInfo.is_pc' class='list-page-mobile'>
      <uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false" title="配置页面" rightText="筛选" @clickRight="openFilterPopup('bottom')"></uni-nav-bar>
      <!--<view class="sort-filter-view">
          <view class='sort-view'></view>
          <view class="filter-btn" @click="openFilterPopup('bottom')" v-if="page_is_filter">筛选</view>
      </view>-->
<view v-if="showListSkeleton" class="yzp-list-skeleton__cards" role="status" aria-label="正在加载列表">
  <view v-for="row in listSkeletonRowCount" :key="row" class="yzp-list-skeleton__card" aria-hidden="true">
    <view class="yzp-list-skeleton__bar" />
    <view class="yzp-list-skeleton__bar" />
  </view>
</view>
      <uni-list>
        <uni-list-item clickable v-for='(item, index) in list' :key='item.id' @click='toDetail(item.id)'>
          <template v-slot:body>
            <view class='row'>
              <view class='row-item'><text>名称</text><text class='list-column-important'>{{item.name}}</text></view><view class='row-item'><text>表名</text><text >{{item.configTableTableName}}</text></view><view class='row-item'><text>config_table_name</text><text >{{item.configTableName}}</text></view><view class='row-item'><text>parent_config_table_id</text><text >{{item.parentConfigTableId}}</text></view><view class='row-item'><text>parent_config_table_name</text><text >{{item.parentConfigTableName}}</text></view><view class='row-item'><text>parent_config_page_id</text><text >{{item.parentConfigPageId}}</text></view><view class='row-item'><text>parent_config_page_name</text><text >{{item.parentConfigPageName}}</text></view><view class='row-item'><text>yz_project_name</text><text >{{item.yzProjectName}}</text></view><view class='row-item'><text>import_no</text><text >{{item.importNo}}</text></view><view class='row-item'><text>insert_time</text><text >{{item.insertTime}}</text></view><view class='row-item'><text>update_time</text><text >{{item.updateTime}}</text></view><view class='row-item'><text>insert_manager_id</text><text >{{item.insertManagerId}}</text></view><view class='row-item'><text>update_manager_id</text><text >{{item.updateManagerId}}</text></view><view class='row-item'><text>insert_manager_real_name</text><text >{{item.insertManagerRealName}}</text></view><view class='row-item'><text>update_manager_real_name</text><text >{{item.updateManagerRealName}}</text></view><view class='row-item'><text>insert_user_name</text><text >{{item.insertUserName}}</text></view><view class='row-item'><text>update_user_name</text><text >{{item.updateUserName}}</text></view><view class='row-item'><text>所属后台</text><text>{{$yzp.relationDisplayText(item.yzAdminTypeName)}}</text></view>
            </view>
          </template>
        </uni-list-item>
      </uni-list>

      <uni-load-more v-if="!showListSkeleton" @clickLoadMore='loadNextPage()' :status='load_more_status' :contentText="loadMoreText"></uni-load-more>
      <view class='bottom-buttons' v-if="permissionVersion >= 0 && !readOnlyCondition && page_is_new && $yzp.hasPagePermission(page_sn, 'is_new')">
        <button type="primary" @click="toDetail('')">新增</button>
      </view>
    </view>
    <yzp-popup ref="child_detail_popup" type="center" @change="onChildDetailPopupChange"><view class="select-page-dialog-view"><uni-section title='配置页面' class='select-page-uni-section' type='line'><view class='section-view'><view class="child-detail-dialog-view" :class="{ 'is-mobile': !$deviceInfo.is_pc }"><config_page_detail_6191175925956608 v-if="childDetailPopupVisible" :key="childDetailPopupKey" :is_props="true" :props_id="childDetailPopupId" :props_parent_id="parent_id" :props_parent_page_sn="parent_page_sn" :parentReadOnlyCondition="readOnlyCondition" @onChange="handleChildDetailChange" @onPopClose="closeChildDetailPopup"></config_page_detail_6191175925956608></view></view></uni-section></view></yzp-popup>
    <yzp-popup class='filter-popup' ref="filter_popup" background-color="#fff">
      <uni-section title='筛选条件' type='line'>
        <view class='section-view'>
          <uni-forms :modelValue='filters'>
            <uni-forms-item label='名称'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.name' confirm-type='search' @confirm='filterList'  /></uni-forms-item>
<uni-forms-item label='表名'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.configTableTableName' confirm-type='search' @confirm='filterList' focus /></uni-forms-item>

          </uni-forms>
        </view>
      </uni-section>
      <view class="popup-footer">
        <!--<button class='cancel-btn' @click='resetFilter'>重置</button>-->
        <button type="primary" @click='filterList'>确定</button>
      </view>
    </yzp-popup>
  </view>
</template>
<script>
  import utils from '@/common/utils';
import yzp from '@/common/yzp_runtime/yzp-runtime';
import project from '@/common/project';
import { menuBoolean } from '@/common/yzp_runtime/menuRuntime';
import { createListPageMixin } from '@/common/yzp_runtime/listPageRuntime';
import { createOriginalListOptionsMixin } from '@/common/yzp_runtime/originalListOptionsMixin';
import config_page_detail_6191175925956608 from '@/pages/yzp/config_page-detail-6191175925956608.vue';
export default {mixins:[createOriginalListOptionsMixin({targetParentFields:[],optionFields:[]}),createListPageMixin({skeleton:true,canLoad(){return !!uni.getStorageSync('loginStateId');},url:"/admin/auto/config_page/6191175925956608/page",pageSize:14,request(options){return yzp.request(options);},onParentChanged(){if(Array.isArray(this.selectedList)){this.selectedList=[];this.isSelectAll=false;}if(this.closeChildDetailPopup)this.closeChildDetailPopup();},onLoaded(){if(this.syncOriginalSelectionRows)this.syncOriginalSelectionRows();else if(this.selectedList){for(const item of this.list)item.isSelect=this.selectedList.some(row=>String(row.id)===String(item.id));this.checkIsAllSelect();}}}),],props:{parent_id:{type:String},parent_page_sn:{type:String},is_son_page:{type:Boolean,default:false},child_page_open_type:{type:Number,default:1},parentReadOnlyCondition:{type:Boolean,default:false}},components:{config_page_detail_6191175925956608},
  data() {
    return {
      page_sn:"6191175925956608",page_is_new:true,page_is_update:true,page_is_edit:true,page_is_filter:true,permissionVersion:0,childDetailPopupVisible:false,childDetailPopupId:'',childDetailPopupKey:0,
      
      
      isShowCount: false,
      yzpMenuId: '',
      //menu_id: '',
      filters: {},
      clicked_id: '',
      orderBy: {},
      yzManager: uni.getStorageSync("userInfo")
    }
  },
  computed: {
	readOnlyCondition() {
		if (this.parentReadOnlyCondition || getApp().globalData.readOnly) {
			return true;
		}
		return false;
	},
  },
  //作为子表时，onload不执行，所以放在这
  mounted: function (e) {
    //this.menu_id = e.menu_id;
    

    //全局只读
    if (getApp().globalData.readOnly) { this.page_is_new = false; this.page_is_update = false; }

    // 刷新权限快照后递增版本，触发按钮显示重新计算。
    this.refreshCurrentPermissions();
    this.getList();
    this.initLists();
  },
  onLoad: function (e) {
    // URL 布尔值必须明确解析，入口标识只用于详情导航定位。
    this.isShowCount = menuBoolean(e && e.isShowCount);
    this.yzpMenuId = e && e.yzpMenuId || '';
  },
  onReachBottom() {
    //this.loadNextPage();
  },
  methods: {
    // 成功写入只刷新关联页面和表的角标，不依赖当前入口是否显示角标。
    notifyMenuMutation() {
      uni.$emit('yzpMenuChanged', { pageId: '6191175925956608', tableName: 'config_page' });
    },
    // 弹窗关闭先卸载子详情，重复打开不能沿用上个实体状态。
openChildDetailPopup(id){this.childDetailPopupId=id||'';this.childDetailPopupKey++;this.childDetailPopupVisible=true;const key=this.childDetailPopupKey,identity=this.originalListIdentity();this.$nextTick(()=>{if(this._originalListAlive&&this.childDetailPopupVisible&&this.childDetailPopupKey===key&&identity===this.originalListIdentity())this.$refs.child_detail_popup.open('center');});},
closeChildDetailPopup(){this.childDetailPopupVisible=false;this.childDetailPopupId='';this.$refs.child_detail_popup?.close();},
onChildDetailPopupChange(e){if(!e.show){this.childDetailPopupVisible=false;this.childDetailPopupId='';}},
handleChildDetailChange(change){this.handleDetailChange(change);},
    customerButtonShow1675705392114606082(item){this.permissionVersion;return yzp.isButtonVisible({"buttonId":"1675705392114606082","visibleScheme":"Normal","visibleRuleJson":""},item,this.readOnlyCondition);},customerButtonHandler1675705392114606082(item){const that=this,current=this.captureListActionContext();const available=()=>current()&&that.customerButtonShow1675705392114606082(item);if(!available())return;const entityId=item.id;this.clicked_id=entityId;yzp.request({url:'/admin/sys/config_button/execute',data:{buttonId:"1675705392114606082",entityId,visibleScheme:"Normal",visibleRuleJson:""},sendSessionId:true,method:'POST',isCurrent:current,success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,false,'list',current,entityId);}});},customerButtonShow1676949833760571394(item){this.permissionVersion;return yzp.isButtonVisible({"buttonId":"1676949833760571394","visibleScheme":"Normal","visibleRuleJson":""},item,this.readOnlyCondition);},customerButtonHandler1676949833760571394(item){const that=this,current=this.captureListActionContext();const available=()=>current()&&that.customerButtonShow1676949833760571394(item);if(!available())return;const entityId=item.id;this.clicked_id=entityId;yzp.request({url:'/admin/sys/config_button/execute',data:{buttonId:"1676949833760571394",entityId,visibleScheme:"Normal",visibleRuleJson:""},sendSessionId:true,method:'POST',isCurrent:current,success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,false,'list',current,entityId);}});},customerButtonShow1678020383436009473(item){this.permissionVersion;return yzp.isButtonVisible({"buttonId":"1678020383436009473","visibleScheme":"Normal","visibleRuleJson":""},item,this.readOnlyCondition);},customerButtonHandler1678020383436009473(item){const that=this,current=this.captureListActionContext();const available=()=>current()&&that.customerButtonShow1678020383436009473(item);if(!available())return;const entityId=item.id;this.clicked_id=entityId;yzp.request({url:'/admin/sys/config_button/execute',data:{buttonId:"1678020383436009473",entityId,visibleScheme:"Normal",visibleRuleJson:""},sendSessionId:true,method:'POST',isCurrent:current,success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,false,'list',current,entityId);}});},customerButtonShow2111122691124760576(item){this.permissionVersion;return yzp.isButtonVisible({"buttonId":"2111122691124760576","visibleScheme":"Normal","visibleRuleJson":""},item,this.readOnlyCondition);},customerButtonHandler2111122691124760576(item){const that=this,current=this.captureListActionContext();const available=()=>current()&&that.customerButtonShow2111122691124760576(item);if(!available())return;const entityId=item.id;this.clicked_id=entityId;yzp.request({url:'/admin/sys/config_button/execute',data:{buttonId:"2111122691124760576",entityId,visibleScheme:"Normal",visibleRuleJson:""},sendSessionId:true,method:'POST',isCurrent:current,success(res){if(!current())return;if(res.code==200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,false,'list',current,entityId);}});},
    
    
    // 刷新权限快照后递增版本，触发按钮显示重新计算。
    refreshCurrentPermissions: function() {
      var that = this;
      yzp.refreshCurrentPermissions(function() { that.permissionVersion++; }, function() { that.permissionVersion++; });
    },
    initLists: function () {
      var that = this;
      
    },
    filterList() {
      this.refreshData();
      this.closeFilterPopup();
    },
    handleDetailChange(change) {
      var action = typeof change === 'string' ? change : (change && change.action);
      yzp.showDetailPageSuccessToast(action);
      if (this.applyUpdatedEntityFromDetail(change)) {
        return;
      }
      this.refreshData();
    },
    selectThis(item){
	    this.$emit('onPopSelect', item);
    },
    toDetail(id) {
      var that = this;
      this.clicked_id = id;
      // 回执只影响打开详情时的登录和父级上下文。
      const detailIdentity = this.originalListIdentity();
      const detailCurrent = () => this._originalListAlive && detailIdentity === this.originalListIdentity();
      if (this.is_son_page && utils.isBlank(this.parent_id)) {
        uni.showModal({
          showCancel: false,
          content: "为避免数据丢失，请先保存当前页面的数据"
        });
        return;
      }
if (id === '' && (this.readOnlyCondition || !this.page_is_new || !yzp.hasPagePermission(this.page_sn, 'is_new'))) {    return;}if (id !== '' && (!this.page_is_edit || !yzp.hasPagePermission(this.page_sn, 'is_query'))) {    return;}      // 子表弹窗配置只对 PC 端生效，移动端保持新页面打开。
      if (this.is_son_page && this.$deviceInfo.is_pc && this.child_page_open_type === 2 && this.openChildDetailPopup) {
        this.openChildDetailPopup(id);
        return;
      }
      uni.navigateTo({
        url: '/pages/yzp/config_page-detail-6191175925956608?id=' + encodeURIComponent(id) + '&parent_id=' + encodeURIComponent(this.parent_id || '') + '&parent_page_sn=' + encodeURIComponent(this.parent_page_sn || '') + '&yzpMenuId=' + encodeURIComponent(this.yzpMenuId || ''),
        events: {
          onChange: function (change) {
            if (detailCurrent()) that.handleDetailChange(change);
          }
        }
      })
    },
    openFilterPopup(type) {
      this.$refs['filter_popup'].open(type);
    },
    closeFilterPopup() {
      this.$refs['filter_popup'].close();
    },
    resetFilter() {
      this.filters = {};
      
    }
  }
}
</script>
<style>
.navigation {
  display: flex;
  align-items: center;
  border-bottom: 1px solid #EEEEEE;
  background-color: #FFFFFF;
  margin-top: 5px;
}

.navigation-right {
  padding: 0px 20px;
  border-left: 1px solid #EEEEEE;
}
</style>
