<template>
	<scroll-view class="desktop-menu" scroll-y="true">
		<yzp-menu />
	</scroll-view>
</template>

<script>
import YzpMenu from '@/components/yzp-menu/yzp-menu.vue'

export default { components: { YzpMenu } }
</script>

<style scoped lang="scss">
/* 侧栏固定在左窗内独立滚动，宽度取 uni-app 测得的左窗占位。 */
.desktop-menu {
	position: fixed;
	width: var(--window-left);
	height: calc(100vh - var(--top-window-height));
	box-sizing: border-box;
	border-right: 1px solid #e5e5e5;
	background-color: #f8f8f8;
	padding-bottom: 10px;
}

.desktop-menu :deep(*::-webkit-scrollbar) {
	display: none;
}
</style>
