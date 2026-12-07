<template>
	<uni-section title="项目配置加载" type="line">
		<view class="section-view">
			<button type="primary" size="mini" :disabled="submitting" @click="reload">重新加载项目配置</button>
			<view v-if="message" class="reload-message" aria-live="polite">{{ message }}</view>
		</view>
	</uni-section>
</template>

<script>
	import yzp from '@/common/yzp_runtime/yzp-runtime';

	export default {
		data() {
			return {message: '', submitting: false, active: true};
		},
		beforeUnmount() {
			this.active = false;
		},
		methods: {
			/** 单次提交异步任务，页面只展示服务端是否接收请求。 */
			reload() {
				if (this.submitting) return;
				this.submitting = true;
				this.message = '';
				const sessionId = uni.getStorageSync('loginStateId');
				const isCurrent = () => this.active && sessionId === uni.getStorageSync('loginStateId');
				yzp.request({
					url: '/admin/sys/system_maintenance/project_config/reload',
					method: 'POST',
					sendSessionId: true,
					sendSessionIdFalseNotReturn: true,
					showLoading: false,
					showError: false,
					isCurrent,
					success: response => {
						this.message = response.code === 200 ? '已提交项目配置加载任务' : response.msg || '项目配置加载任务提交失败';
					},
					complete: response => {
						if (!this.active) return;
						this.submitting = false;
						if (!this.message && isCurrent()) {
							this.message = response?.msg || response?.message || '无法确认任务是否已提交，请查看服务日志';
						}
					}
				});
			}
		}
	};
</script>

<style scoped>
	.reload-message {
		margin-top: 12px;
	}
</style>
