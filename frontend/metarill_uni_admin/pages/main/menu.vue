<template>
	<view class="menu-page">
		<uni-nav-bar fixed statusBar :border="false" title="菜单"></uni-nav-bar>
		<scroll-view class="mobile-menu" scroll-y="true"><yzp-menu /></scroll-view>
	</view>
</template>
<script>
import YzpMenu from '@/components/yzp-menu/yzp-menu.vue'
// 菜单请求、权限快照、导航定位与角标由 V8 公共运行时统一维护。
export default {
	components: { YzpMenu },
	// #ifdef H5
	data() { return { pageVisible: false } },
	onShow() {
		this.pageVisible = true
		this.returnToWorkbenchOnWideScreen()
	},
	onHide() { this.pageVisible = false },
	watch: {
		'$deviceInfo.is_pc'() { this.returnToWorkbenchOnWideScreen() }
	},
	methods: {
		/** 大屏已有侧栏，只有前台独立菜单标签需要切回工作台。 */
		returnToWorkbenchOnWideScreen() {
			if (this.pageVisible && this.$deviceInfo.is_pc) {
				uni.switchTab({ url: '/pages/main/index' })
			}
		}
	},
	// #endif
}
</script>

<style scoped lang="scss">
	.mobile-menu {
		position: fixed;
		width: 100%;
		height: calc(100vh - (var(--top-window-height)));
		box-sizing: border-box;
		border-right: 1px solid #e5e5e5;
		background-color: #f8f8f8;
		padding-bottom: calc(44px + (var(--window-bottom)));
	}

	/* #ifdef H5 */
	.mobile-menu :deep(*::-webkit-scrollbar) {
		display: none;
	}

	/* #endif */
</style>
