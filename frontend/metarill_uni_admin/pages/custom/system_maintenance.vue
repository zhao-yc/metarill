<template>
	<view />
</template>

<script>
export default {
	onLoad(options) {
		// 老书签可能携带菜单 ID 或菜单页签，跳转到主目录页面时继续传递。
		const query = Object.entries(options || {})
			.map(([key, value]) => encodeURIComponent(key) + '=' + encodeURIComponent(value))
			.join('&');
		uni.redirectTo({ url: '/pages/main/system_maintenance' + (query ? '?' + query : '') });
	}
};
</script>
