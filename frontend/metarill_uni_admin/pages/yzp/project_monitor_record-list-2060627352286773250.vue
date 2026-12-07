<template>
  <view class='list-page main-page' >
    <!-- PC端 -->
    
    <view v-if='$deviceInfo.is_pc' class='list-page-pc'>
      <uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false" title="项目监控记录"></uni-nav-bar>
      <view class="list-page-pc-body" :aria-busy="load_more_status === 'loading' ? 'true' : undefined" :aria-label="showListSkeleton ? '正在加载列表' : undefined">
          <uni-forms label-width="auto" class="pc-filters" :modelValue='filters' v-if="page_is_filter">
            <uni-forms-item label='监控目标'>
<zxz-uni-data-select v-model='filters.projectMonitorTargetId' :localdata='project_monitor_target_list' filterable dataKey='name' dataValue='id' remote :key="'original-options-2060627582973513728-'+originalRemoteOptions['2060627582973513728'].revision" :remote-selected="originalRemoteOptions['2060627582973513728'].selected" :remote-loading="originalRemoteOptions['2060627582973513728'].loading" :remote-has-more="originalRemoteOptions['2060627582973513728'].hasMore" @open="openOriginalRemoteOptions('2060627582973513728')" @inputChange="searchOriginalRemoteOptions('2060627582973513728',$event)" @loadMore="moreOriginalRemoteOptions('2060627582973513728')" /></uni-forms-item>
<uni-forms-item label='项目类型'>
<uni-data-checkbox v-model='filters.projectType' :localdata='projectTypeRange' /></uni-forms-item>

            <view class="pc-filters-buttons">
              <button class='cancel-btn' size="mini" @click='resetFilter'>重置</button>
              <button size="mini" type='primary' @click='filterList'>筛选</button>
            </view>
          </uni-forms>
          <view class="list-page-buttons">
            <button size="mini" type='primary' @click="toDetail('')" v-if="permissionVersion >= 0 && !readOnlyCondition && page_is_new && $yzp.hasPagePermission(page_sn, 'is_new')">新增</button>
            
          </view>
          <uni-table class="list-page-pc-body-table" border  stripe emptyText="暂无更多数据"><uni-tr>
<!-- 操作列可见性与默认查看权限分离，行内按钮按自身规则显示。 --><uni-th align="center" v-if="page_is_edit" width="90">操作</uni-th>
<uni-th >监控目标</uni-th>
<uni-th >项目类型</uni-th>
<uni-th >整体状态</uni-th>
<uni-th >HTTP状态</uni-th>
<uni-th >数据库状态</uni-th>
<uni-th >Redis状态</uni-th>
<uni-th sortable @sort-change="diskStatusSortChange">磁盘状态</uni-th>
<uni-th >HTTP状态码</uni-th>
<uni-th sortable @sort-change="diskTotalGbSortChange">磁盘总容量GB</uni-th>
<uni-th sortable @sort-change="diskFreeGbSortChange">磁盘剩余容量GB</uni-th>
<uni-th sortable @sort-change="diskUsedPercentSortChange">磁盘使用率</uni-th>
<uni-th >响应耗时毫秒</uni-th>
<uni-th sortable @sort-change="checkTimeSortChange">检查时间</uni-th>
<uni-th >错误信息</uni-th>
</uni-tr>
<template v-if="showListSkeleton">
  <uni-tr v-for="row in listSkeletonRowCount" :key="'skeleton-' + row" class="yzp-list-skeleton__row" aria-hidden="true">
    <uni-td v-if="page_is_edit"><view class="yzp-list-skeleton__bar" /></uni-td>
    <uni-td v-for="column in 14" :key="column"><view class="yzp-list-skeleton__bar" /></uni-td>
  </uni-tr>
</template>
<uni-tr :class="clicked_id == item.id ? 'uni-table-tr-clicked' : ''" v-for='(item, index) in list' :key='item.id'><uni-td v-if="page_is_edit" class="buttons"><view><view class='list-action-link' v-if="permissionVersion &gt;= 0 &amp;&amp; page_is_edit &amp;&amp; $yzp.hasPagePermission(page_sn, &apos;is_query&apos;)" @click='toDetail(item.id)'>查看</view></view></uni-td><uni-td><text>{{$yzp.relationDisplayText(item.projectMonitorTargetName)}}</text></uni-td>
<uni-td>{{item.projectTypeShow}}</uni-td>
<uni-td>{{item.overallStatusShow}}</uni-td>
<uni-td>{{item.httpStatusShow}}</uni-td>
<uni-td>{{item.databaseStatusShow}}</uni-td>
<uni-td>{{item.redisStatusShow}}</uni-td>
<uni-td>{{item.diskStatusShow}}</uni-td>
<uni-td><text >{{item.httpStatusCode}}</text></uni-td>
<uni-td><text >{{item.diskTotalGb}}</text></uni-td>
<uni-td><text >{{item.diskFreeGb}}</text></uni-td>
<uni-td><text >{{item.diskUsedPercent}}</text></uni-td>
<uni-td><text >{{item.responseTimeMillis}}</text></uni-td>
<uni-td><text >{{item.checkTime}}</text></uni-td>
<uni-td><text >{{item.errorMessage}}</text></uni-td>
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
      <uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false" title="项目监控记录" rightText="筛选" @clickRight="openFilterPopup('bottom')"></uni-nav-bar>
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
      <view class="yz-row-container">
            <view class='yz-row' v-for='(item, index) in list' :key='item.id' @click='toDetail(item.id)'>
              <view class='row-item'><text>监控目标</text><text>{{$yzp.relationDisplayText(item.projectMonitorTargetName)}}</text></view><view class='row-item'><text>项目类型</text>{{item.projectTypeShow}}</view><view class='row-item'><text>整体状态</text>{{item.overallStatusShow}}</view><view class='row-item'><text>HTTP状态</text>{{item.httpStatusShow}}</view><view class='row-item'><text>数据库状态</text>{{item.databaseStatusShow}}</view><view class='row-item'><text>Redis状态</text>{{item.redisStatusShow}}</view><view class='row-item'><text>磁盘状态</text>{{item.diskStatusShow}}</view><view class='row-item'><text>HTTP状态码</text><text >{{item.httpStatusCode}}</text></view><view class='row-item'><text>磁盘总容量GB</text><text >{{item.diskTotalGb}}</text></view><view class='row-item'><text>磁盘剩余容量GB</text><text >{{item.diskFreeGb}}</text></view><view class='row-item'><text>磁盘使用率</text><text >{{item.diskUsedPercent}}</text></view><view class='row-item'><text>响应耗时毫秒</text><text >{{item.responseTimeMillis}}</text></view><view class='row-item'><text>检查时间</text><text >{{item.checkTime}}</text></view><view class='row-item span2'><text>错误信息</text><text >{{item.errorMessage}}</text></view>
            </view>
      </view>

      <uni-load-more v-if="!showListSkeleton" @clickLoadMore='loadNextPage()' :status='load_more_status' :contentText="loadMoreText"></uni-load-more>
      <view class='bottom-buttons' v-if="permissionVersion >= 0 && !readOnlyCondition && page_is_new && $yzp.hasPagePermission(page_sn, 'is_new')">
        <button type="primary" @click="toDetail('')">新增</button>
      </view>
    </view>
    <yzp-popup ref="child_detail_popup" type="center" @change="onChildDetailPopupChange"><view class="select-page-dialog-view"><uni-section title='项目监控记录' class='select-page-uni-section' type='line'><view class='section-view'><view class="child-detail-dialog-view" :class="{ 'is-mobile': !$deviceInfo.is_pc }"><project_monitor_record_detail_2060627352286773250 v-if="childDetailPopupVisible" :key="childDetailPopupKey" :is_props="true" :props_id="childDetailPopupId" :props_parent_id="parent_id" :props_parent_page_sn="parent_page_sn" :parentReadOnlyCondition="readOnlyCondition" @onChange="handleChildDetailChange" @onPopClose="closeChildDetailPopup"></project_monitor_record_detail_2060627352286773250></view></view></uni-section></view></yzp-popup>
    <yzp-popup class='filter-popup' ref="filter_popup" background-color="#fff">
      <uni-section title='筛选条件' type='line'>
        <view class='section-view'>
          <uni-forms :modelValue='filters'>
            <uni-forms-item label='监控目标'>
<zxz-uni-data-select v-model='filters.projectMonitorTargetId' :localdata='project_monitor_target_list' filterable dataKey='name' dataValue='id' remote :key="'original-options-2060627582973513728-'+originalRemoteOptions['2060627582973513728'].revision" :remote-selected="originalRemoteOptions['2060627582973513728'].selected" :remote-loading="originalRemoteOptions['2060627582973513728'].loading" :remote-has-more="originalRemoteOptions['2060627582973513728'].hasMore" @open="openOriginalRemoteOptions('2060627582973513728')" @inputChange="searchOriginalRemoteOptions('2060627582973513728',$event)" @loadMore="moreOriginalRemoteOptions('2060627582973513728')" /></uni-forms-item>
<uni-forms-item label='项目类型'>
<uni-data-checkbox v-model='filters.projectType' :localdata='projectTypeRange' /></uni-forms-item>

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
import { createOriginalRemoteOptionsMixin } from '@/common/yzp_runtime/originalRemoteOptionsMixin';
import project_monitor_record_detail_2060627352286773250 from '@/pages/yzp/project_monitor_record-detail-2060627352286773250.vue';
export default {mixins:[createOriginalListOptionsMixin({targetParentFields:[],optionFields:[]}),createOriginalRemoteOptionsMixin([{"id":"2060627582973513728","field":"projectMonitorTargetId","list":"project_monitor_target_list","endpoint":"/admin/auto/project_monitor_record/2060627352286773250/findNameIdProjectMonitorTarget2060627582973513728","requireParent":false,"requireTargetParent":false,"sameParent":false,"targetParentField":null,"readonlyField":null}],'filters'),createListPageMixin({skeleton:true,canLoad(){return !!uni.getStorageSync('loginStateId');},url:"/admin/auto/project_monitor_record/2060627352286773250/page",pageSize:20,request(options){return yzp.request({...options,decimalResponse:{"shape":"page","fields":{"diskTotalGb":false,"diskFreeGb":false,"diskUsedPercent":false},"sums":[]}});},onParentChanged(){if(Array.isArray(this.selectedList)){this.selectedList=[];this.isSelectAll=false;}if(this.closeChildDetailPopup)this.closeChildDetailPopup();},onLoaded(){if(this.syncOriginalSelectionRows)this.syncOriginalSelectionRows();else if(this.selectedList){for(const item of this.list)item.isSelect=this.selectedList.some(row=>String(row.id)===String(item.id));this.checkIsAllSelect();}}}),],props:{parent_id:{type:String},parent_page_sn:{type:String},is_son_page:{type:Boolean,default:false},child_page_open_type:{type:Number,default:1},parentReadOnlyCondition:{type:Boolean,default:false}},components:{project_monitor_record_detail_2060627352286773250},
  data() {
    return {
      page_sn:"2060627352286773250",page_is_new:false,page_is_update:false,page_is_edit:true,page_is_filter:true,permissionVersion:0,childDetailPopupVisible:false,childDetailPopupId:'',childDetailPopupKey:0,project_monitor_target_list:[],projectTypeRange:[{"text":"YZP\u9879\u76EE","value":1},{"text":"\u975EYZP\u9879\u76EE","value":2}],
      
      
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
      uni.$emit('yzpMenuChanged', { pageId: '2060627352286773250', tableName: 'project_monitor_record' });
    },
    // 弹窗关闭先卸载子详情，重复打开不能沿用上个实体状态。
openChildDetailPopup(id){this.childDetailPopupId=id||'';this.childDetailPopupKey++;this.childDetailPopupVisible=true;const key=this.childDetailPopupKey,identity=this.originalListIdentity();this.$nextTick(()=>{if(this._originalListAlive&&this.childDetailPopupVisible&&this.childDetailPopupKey===key&&identity===this.originalListIdentity())this.$refs.child_detail_popup.open('center');});},
closeChildDetailPopup(){this.childDetailPopupVisible=false;this.childDetailPopupId='';this.$refs.child_detail_popup?.close();},
onChildDetailPopupChange(e){if(!e.show){this.childDetailPopupVisible=false;this.childDetailPopupId='';}},
handleChildDetailChange(change){this.handleDetailChange(change);},
    diskStatusSortChange(e){this.orderBy.column="diskStatus";this.orderBy.order=e.order;this.refreshData();},
diskTotalGbSortChange(e){this.orderBy.column="diskTotalGb";this.orderBy.order=e.order;this.refreshData();},
diskFreeGbSortChange(e){this.orderBy.column="diskFreeGb";this.orderBy.order=e.order;this.refreshData();},
diskUsedPercentSortChange(e){this.orderBy.column="diskUsedPercent";this.orderBy.order=e.order;this.refreshData();},
checkTimeSortChange(e){this.orderBy.column="checkTime";this.orderBy.order=e.order;this.refreshData();},

    
    
    // 刷新权限快照后递增版本，触发按钮显示重新计算。
    refreshCurrentPermissions: function() {
      var that = this;
      yzp.refreshCurrentPermissions(function() { that.permissionVersion++; }, function() { that.permissionVersion++; });
    },
    initLists: function () {
      var that = this;
      that.loadOriginalRemoteOptions("2060627582973513728");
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
        url: '/pages/yzp/project_monitor_record-detail-2060627352286773250?id=' + encodeURIComponent(id) + '&parent_id=' + encodeURIComponent(this.parent_id || '') + '&parent_page_sn=' + encodeURIComponent(this.parent_page_sn || '') + '&yzpMenuId=' + encodeURIComponent(this.yzpMenuId || ''),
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
