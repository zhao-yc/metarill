<template>
  <view class="relation-selection-page">
    <!-- #ifdef H5 -->
    <uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false"
      :title="title" :rightText="canFilter ? '筛选' : ''" @clickRight="openFilter" />
    <component v-if="picker" :is="picker" ref="picker" v-bind="pickerProps"
      @onPopSelect="selectRow" @onPopClose="$yzp.back" />
    <!-- #endif -->
  </view>
</template>

<script>
import { markRaw } from 'vue'

export default {
  data() {
    return { picker: null, pickerProps: {}, title: '', canFilter: false, returning: false }
  },
  onLoad() {
    // 仅同一次导航的调用方可提供候选组件及上下文。直接访问页面时不加载候选。
    this.selectionChannel = this.getOpenerEventChannel?.()
    this.selectionChannel?.once('relationSelectionContext', ({ component, title, props }) => {
      this.title = title
      this.pickerProps = props
      this.picker = markRaw(component)
      this.$nextTick(() => { this.canFilter = Boolean(this.$refs.picker?.page_is_filter) })
    })
  },
  onUnload() {
    this.selectionChannel?.emit('relationSelectionClosed')
    this.selectionChannel = null
  },
  onPullDownRefresh() {
    if (this.$refs.picker) this.$refs.picker.refreshData()
    else uni.stopPullDownRefresh()
  },
  methods: {
    openFilter() {
      if (this.canFilter) this.$refs.picker?.openFilterPopup('bottom')
    },
    /** 点选复用原回执，系统返回和导航栏返回只触发卸载。 */
    selectRow(row) {
      if (this.returning || !row || !this.selectionChannel) return
      this.returning = true
      this.selectionChannel.emit('relationSelected', row)
      this.$yzp.back()
    }
  }
}
</script>

<style>
/* 导航栏已提供标题和筛选，选择列表内的弹窗标题及筛选条只在原弹窗保留。 */
@media (width < 768px) {
  .relation-selection-page :deep(.list-page > .select-page-uni-section),
  .relation-selection-page :deep(.list-page-mobile > .sort-filter-view) {
    display: none;
  }
}
</style>
