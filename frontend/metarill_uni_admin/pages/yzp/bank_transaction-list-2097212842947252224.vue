<template>
  <view class='list-page main-page' >
    <!-- PC端 -->
    <uni-section title='选择收入流水' class='select-page-uni-section' type='line'><view class='section-view'>
    <view v-if='$deviceInfo.is_pc' class='list-page-pc'>
      
      <view class="list-page-pc-body">
          <uni-forms label-width="auto" class="pc-filters" :modelValue='filters' v-if="page_is_filter">
            <uni-forms-item label='银行账户'>
<zxz-uni-data-select v-model='filters.bankAccountId' :localdata='bank_account_list' filterable dataKey='name' dataValue='id' remote :key="'original-options-2096806035145756672-'+originalRemoteOptions['2096806035145756672'].revision" :remote-selected="originalRemoteOptions['2096806035145756672'].selected" :remote-loading="originalRemoteOptions['2096806035145756672'].loading" :remote-has-more="originalRemoteOptions['2096806035145756672'].hasMore" @open="openOriginalRemoteOptions('2096806035145756672')" @inputChange="searchOriginalRemoteOptions('2096806035145756672',$event)" @loadMore="moreOriginalRemoteOptions('2096806035145756672')" /></uni-forms-item>
<uni-forms-item label='交易时间'>
<uni-datetime-picker type='datetimerange' v-model='filters.transactionTime' /></uni-forms-item>
<uni-forms-item label='交易流水号'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.transactionNo' confirm-type='search' @confirm='filterList'  /></uni-forms-item>
<uni-forms-item label='对方名称'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.counterpartyName' confirm-type='search' @confirm='filterList'  /></uni-forms-item>

            <view class="pc-filters-buttons">
              <button class='cancel-btn' size="mini" @click='resetFilter'>重置</button>
              <button size="mini" type='primary' @click='filterList'>筛选</button>
            </view>
          </uni-forms>
          <view class="list-page-buttons">
            
            
          </view>
          <uni-table class="list-page-pc-body-table" border  stripe emptyText="暂无更多数据"><uni-tr>
<!-- 操作列可见性与默认查看权限分离，行内按钮按自身规则显示。 --><uni-th align="center" v-if="true" width="90">操作</uni-th>
<uni-th >银行账户</uni-th>
<uni-th >交易时间</uni-th>
<uni-th >交易流水号</uni-th>
<uni-th >贷方收入</uni-th>
<uni-th >对方名称</uni-th>
</uni-tr>
<uni-tr :class="clicked_id == item.id ? 'uni-table-tr-clicked' : ''" v-for='(item, index) in list' :key='item.id'><uni-td v-if="true" class="buttons"><view><view class='list-action-link' @click='selectThis(item)'>选择</view></view></uni-td><uni-td><text>{{$yzp.relationDisplayText(item.bankAccountName)}}</text></uni-td>
<uni-td><text >{{item.transactionTime}}</text></uni-td>
<uni-td><text >{{item.transactionNo}}</text></uni-td>
<uni-td><text >{{item.creditAmount}}</text></uni-td>
<uni-td><text >{{item.counterpartyName}}</text></uni-td>
</uni-tr></uni-table>
          <view v-if="list_error" role="alert" class="uni-pagination-box"><text>{{list_error}}</text><button size="mini" @click="retryListRequest">重试加载</button></view>
          <view v-if="page_size>0" class="uni-pagination-box">
            <uni-pagination :key="page_no + ':' + pagination_version" show-icon :page-size="page_size" :current="page_no" :total="rows_qty"
              @change="paginationChange" />
          </view>
          
        </view>
    </view>
    </view></uni-section>
    <!-- 移动端 -->
    <view v-if='!$deviceInfo.is_pc' class='list-page-mobile'>
      
      <view class="sort-filter-view" v-if="page_is_filter">
        <view class='sort-view'></view>
        <view class="filter-btn" @click="openFilterPopup('bottom')">筛选</view>
      </view>
      <!--<view class="sort-filter-view">
          <view class='sort-view'></view>
          <view class="filter-btn" @click="openFilterPopup('bottom')" v-if="page_is_filter">筛选</view>
      </view>-->
      <view class="yz-row-container">
            <view class='yz-row' v-for='(item, index) in list' :key='item.id' @click='selectThis(item)'>
              <view class='row-item'><text>银行账户</text><text>{{$yzp.relationDisplayText(item.bankAccountName)}}</text></view><view class='row-item'><text>交易时间</text><text >{{item.transactionTime}}</text></view><view class='row-item'><text>交易流水号</text><text >{{item.transactionNo}}</text></view><view class='row-item'><text>贷方收入</text><text >{{item.creditAmount}}</text></view><view class='row-item'><text>对方名称</text><text >{{item.counterpartyName}}</text></view>
            </view>
      </view>

      <uni-load-more @clickLoadMore='loadNextPage()' :status='load_more_status' :contentText="loadMoreText"></uni-load-more>
      
    </view>
    
    <yzp-popup class='filter-popup' ref="filter_popup" background-color="#fff">
      <uni-section title='筛选条件' type='line'>
        <view class='section-view'>
          <uni-forms :modelValue='filters'>
            <uni-forms-item label='银行账户'>
<zxz-uni-data-select v-model='filters.bankAccountId' :localdata='bank_account_list' filterable dataKey='name' dataValue='id' remote :key="'original-options-2096806035145756672-'+originalRemoteOptions['2096806035145756672'].revision" :remote-selected="originalRemoteOptions['2096806035145756672'].selected" :remote-loading="originalRemoteOptions['2096806035145756672'].loading" :remote-has-more="originalRemoteOptions['2096806035145756672'].hasMore" @open="openOriginalRemoteOptions('2096806035145756672')" @inputChange="searchOriginalRemoteOptions('2096806035145756672',$event)" @loadMore="moreOriginalRemoteOptions('2096806035145756672')" /></uni-forms-item>
<uni-forms-item label='交易时间'>
<uni-datetime-picker type='datetimerange' v-model='filters.transactionTime' /></uni-forms-item>
<uni-forms-item label='交易流水号'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.transactionNo' confirm-type='search' @confirm='filterList'  /></uni-forms-item>
<uni-forms-item label='对方名称'>
<uni-easyinput primaryColor="#0ab3ad" v-model='filters.counterpartyName' confirm-type='search' @confirm='filterList'  /></uni-forms-item>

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
export default {mixins:[createOriginalListOptionsMixin({targetParentFields:[],optionFields:[]}),createOriginalRemoteOptionsMixin([{"id":"2096806035145756672","field":"bankAccountId","list":"bank_account_list","endpoint":"/admin/auto/bank_transaction/2097212842947252224/findNameIdBankAccount2096806035145756672","requireParent":false,"requireTargetParent":false,"sameParent":false,"targetParentField":null,"readonlyField":null}],'filters'),createListPageMixin({canLoad(){return !!uni.getStorageSync('loginStateId');},url:"/admin/auto/bank_transaction/2097212842947252224/page",pageSize:20,request(options){return yzp.request({...options,decimalResponse:{"shape":"page","fields":{"creditAmount":false},"sums":[]}});},onParentChanged(){if(Array.isArray(this.selectedList)){this.selectedList=[];this.isSelectAll=false;}},onLoaded(){if(this.syncOriginalSelectionRows)this.syncOriginalSelectionRows();else if(this.selectedList){for(const item of this.list)item.isSelect=this.selectedList.some(row=>String(row.id)===String(item.id));this.checkIsAllSelect();}}}),],props:{parent_id:{type:String},parent_page_sn:{type:String},is_son_page:{type:Boolean,default:false},child_page_open_type:{type:Number,default:1},parentReadOnlyCondition:{type:Boolean,default:false}},
  data() {
    return {
      page_sn:"2097212842947252224",page_is_new:false,page_is_update:false,page_is_edit:false,page_is_filter:true,permissionVersion:0,bank_account_list:[],
      
      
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
      uni.$emit('yzpMenuChanged', { pageId: '2097212842947252224', tableName: 'bank_transaction' });
    },
    
    
    
    
    // 刷新权限快照后递增版本，触发按钮显示重新计算。
    refreshCurrentPermissions: function() {
      var that = this;
      yzp.refreshCurrentPermissions(function() { that.permissionVersion++; }, function() { that.permissionVersion++; });
    },
    initLists: function () {
      var that = this;
      that.loadOriginalRemoteOptions("2096806035145756672");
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
