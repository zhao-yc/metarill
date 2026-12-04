<template>
	<view class="top">
		<view class="top-bg">
			<view class="top-glow top-glow-left"></view>
			<view class="top-glow top-glow-right"></view>
			<view class="top-grid"></view>
		</view>
		<view class="top-content">
			<view style="margin-left:20px;">
				<image class="slot-image" src="/static/logo.png" mode="widthFix"></image>
			</view>
			<view style="flex: 1;">
				<text class="slot-box slot-text">{{ projectName }}（{{ enevName }}）</text>
			</view>

			<view class="top-right">
				<button v-if="isYzp" size="mini" @click="configureMenus">菜单配置</button>
				<button size="mini" @click="toIndex">首页</button>
				<button v-if="isYzp" size="mini" @click="changeProject">【{{ currentSelectionText }}】切换设备/项目</button>
				<!-- #ifdef H5 -->
				<yzp-action-menu v-model:open="accountMenuOpen" :items="accountActionItems" class="top-right-img"
					@open="showActions" @select="runAccountAction">
					<template #trigger>
						<image class="slot-image" src="/static/images/avatar.png" mode="widthFix"></image>
						<view style="margin-right: 5px;">{{userInfo.merchantName}}[{{userInfo.name}}]</view>
						<uni-icons type="down"></uni-icons>
					</template>
				</yzp-action-menu>
				<!-- #endif -->
				<!-- #ifndef H5 -->
				<view class="top-right-img" @click="showActions">
					<image class="slot-image" src="/static/images/avatar.png" mode="widthFix"></image>
					<view style="margin-right: 5px;">{{userInfo.merchantName}}[{{userInfo.name}}]</view>
					<uni-icons type="down"></uni-icons>
				</view>
				<!-- #endif -->
			</view>
		</view>
	</view>
</template>

<script>
	// #ifdef H5
	import YzpActionMenu from "@/components/yzp-action-menu/yzp-action-menu.vue";
	import { appearanceState, openAppearance } from "@/common/yzp_runtime/appearanceRuntime"
	// #endif
	import { createAccountActions, showNativeAccountActions } from "@/common/yzp_runtime/accountMenuActions";
	import { cancelAgentMenuStatus, withAgentMenuStatus } from "@/common/yzp_runtime/runtimeConfig";
	import yzp from "@/common/yzp.js";
	import application from "@/common/application.generated.json";
	// var app = getApp();
	export default {
		// #ifdef H5
		components: { YzpActionMenu },
		// #endif
		data() {
			return {
				enevName: '',
				projectName: application.name,
				userInfo: {},
				sysParams: {},
				accountMenuOpen: false,
				accountMenuSession: '',
				accountMenuAgentEnabled: false
			}
		},
		computed: {
			accountActionItems() {
				const actions = createAccountActions(this, this.accountMenuAgentEnabled);
				// #ifdef H5
				if (appearanceState.enabled) actions.splice(-1, 0, { id: 'appearance', name: '外观设置', icon: 'gear', handler: openAppearance });
				// #endif
				return actions;
			},
			/** 仅已接线 Agent 的应用显示入口，前端声明不授予服务端权限。 */
			supportsAgentGrants() { return application.capabilities?.agentGrants === true; },
			/** 普通业务工程没有平台配置/设备项目切换能力，保留原入口节点但明确按包能力门禁。 */
			isYzp() { return application.capabilities?.platformManagement === true; },
			currentSelectionText() {
				var deviceName = this.sysParams.yzManagerDevicesName || "未选设备";
				var projectName = this.sysParams.yzProjectName || "未选项目";
				return deviceName + " / " + projectName;
			}
		},
		watch: {
			accountMenuOpen: {
				flush: 'sync',
				handler(open) {
					if (open) return;
					this.accountMenuSession = '';
					cancelAgentMenuStatus(this);
				}
			}
		},
		mounted() {
			var that = this;
			this.enevName = getApp().globalData.environment.name
			this.sysParams = uni.getStorageSync("sysParams");
			this.changeProjectHandler = () => {
				this.accountMenuOpen = false;
				this.sysParams = uni.getStorageSync("sysParams");
			};
			uni.$on("onChangeProject", this.changeProjectHandler);

			var is_login = yzp.checkLogin();
			if (is_login) {
				that.userInfo = uni.getStorageSync("userInfo");
			}

			this.loginHandler = () => {
				this.accountMenuOpen = false;
				this.userInfo = uni.getStorageSync("userInfo");
				this.sysParams = uni.getStorageSync("sysParams");
			};
			this.logoutHandler = () => { this.accountMenuOpen = false; };
			uni.$on("onLoginLoadTop", this.loginHandler);
			uni.$on("onLogout", this.logoutHandler);
		},
		beforeUnmount() {
			this.accountMenuSession = '';
			cancelAgentMenuStatus(this);
			uni.$off("onChangeProject", this.changeProjectHandler);
			uni.$off("onLoginLoadTop", this.loginHandler);
			uni.$off("onLogout", this.logoutHandler);
		},
		methods: {
			/** 打开原头像菜单后读取开关，关闭或换账号使当前请求失效。 */
			showActions() {
				const session = uni.getStorageSync('loginStateId');
				if (!session) {
					this.accountMenuOpen = false;
					return;
				}
				// #ifdef H5
				this.accountMenuSession = session;
				this.accountMenuAgentEnabled = false;
				if (this.supportsAgentGrants) return withAgentMenuStatus(this, options => yzp.request(options), enabled => {
					this.accountMenuAgentEnabled = enabled;
				}, () => this.accountMenuOpen);
				// #endif
				// #ifndef H5
				if (!this.supportsAgentGrants) return showNativeAccountActions(this, false);
				return withAgentMenuStatus(this, options => yzp.request(options), enabled => showNativeAccountActions(this, enabled));
				// #endif
			},
			/** 菜单仅分派一次，另一标签页切换网页登录后旧菜单不能操作当前账号。 */
			runAccountAction(id) {
				const session = this.accountMenuSession;
				this.accountMenuSession = '';
				if (!this.accountMenuOpen || !session || uni.getStorageSync('loginStateId') !== session) return;
				this.accountActionItems.find(item => item.id === id)?.handler();
			},
			/** 当前账号授权管理使用公共路由，跳转失败时显示明确反馈。 */
			openAgentGrants() {
				uni.navigateTo({
					url: '/pages/custom/agent_grants',
					fail: () => uni.showToast({ title: '授权管理页暂时无法打开，请刷新后重试', icon: 'none' })
				})
			},
			// 平台工作台按目标项目版本校验，维护各个 V8 项目的菜单元数据。
			configureMenus() {
				uni.navigateTo({ url: "/pages/custom/menu_workbench" });
			},
			toIndex() {
				uni.reLaunch({
					url: "/pages/main/index"
				})
			},
			changeProject: function() {
				uni.navigateTo({
					url: "/pages/custom/select_project"
				})
			},
			exitLogin: function() {
				yzp.exitLogin();
			},
			editPwd: function() {
				uni.$emit('navigateToChangePassword');
			}
		}
	}
</script>

<style lang="scss">
	.top {
		height: calc(var(--top-window-height) - 1px);
		position: relative;
		overflow: hidden;
		border-bottom: solid 1px $uni-border-2;
		background: linear-gradient(135deg, #f8fbf8 0%, #f0f6f1 50%, #e8f0ea 100%);
		box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.72);
	}

	.top-bg {
		position: absolute;
		inset: 0;
		pointer-events: none;
		overflow: hidden;
	}

	.top-glow {
		position: absolute;
		border-radius: 999px;
		filter: blur(4px);
		opacity: 0.75;
	}

	.top-glow-left {
		left: -70px;
		top: -60px;
		width: 220px;
		height: 160px;
		background: radial-gradient(circle at center, rgba(87, 162, 111, 0.18) 0%, rgba(87, 162, 111, 0.06) 42%, rgba(87, 162, 111, 0) 74%);
	}

	.top-glow-right {
		right: -40px;
		top: -80px;
		width: 260px;
		height: 190px;
		background: radial-gradient(circle at center, rgba(148, 184, 118, 0.22) 0%, rgba(148, 184, 118, 0.08) 45%, rgba(148, 184, 118, 0) 76%);
	}

	.top-grid {
		position: absolute;
		inset: 0;
		background-image:
			linear-gradient(90deg, rgba(74, 111, 84, 0.05) 1px, transparent 1px),
			linear-gradient(180deg, rgba(74, 111, 84, 0.03) 1px, transparent 1px);
		background-size: 120px 100%, 100% 120px;
		opacity: 0.45;
	}

	.top-content {
		position: relative;
		z-index: 1;
		height: 100%;
		display: flex;
		align-items: center;
		justify-content: space-between;
	}

	.top-content>view {
		display: flex;
		justify-content: center;
		align-items: center;
		background-color: transparent;
	}

	.top-right {
		display: flex;
		align-items: center;
		font-size: 14px;
		color: #666;
	}

	.top-right button {
		margin-left: 10px;
	}

	.top-right-img {
		cursor: pointer;
		margin: auto 20px;
		display: flex;
		align-items: center;
	}


	.slot-image {
		/* #ifndef APP-NVUE */
		display: block;
		/* #endif */
		margin-right: 10px;
		width: 30px;
		height: 30px;
	}

	.slot-text {
		flex: 1;
		font-size: 14px;
		color: #666666;
		margin-right: 10px;
	}
</style>
