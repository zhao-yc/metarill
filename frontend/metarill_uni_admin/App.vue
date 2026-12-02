<script>
	// #ifdef H5
	import AppearanceSettings from "@/components/yzp-appearance-settings/yzp-appearance-settings.vue"
	import { startAppearance } from "@/common/yzp_runtime/appearanceRuntime"
	// #endif
	import {
		createAppEnvironment
	} from '@/common/environment'

	export default {
		globalData: {
			readOnly: false,
			windowInfo: {},
			environment: createAppEnvironment()
		},
		onLaunch: function() {
			// #ifdef H5
			startAppearance(AppearanceSettings)
			// #endif
			var that = this;

			const desktopImageStyles = { ...this.$imageStyles }
			const updateDeviceLayout = isPc => {
				if (isPc) {
					Object.assign(this.$imageStyles, desktopImageStyles)
				} else {
					Object.keys(this.$imageStyles).forEach(key => delete this.$imageStyles[key])
				}
				this.$deviceInfo.is_pc = isPc
			}
			this.globalData.windowInfo = uni.getWindowInfo();
			// #ifdef H5
			// 和 uni-app 的默认左窗共用视口断点，避免用扣除侧栏后的内容宽度判断设备。
			const desktopViewport = window.matchMedia('(min-width: 768px)')
			updateDeviceLayout(desktopViewport.matches)
			const onViewportChange = ({ matches }) => updateDeviceLayout(matches)
			if (desktopViewport.addEventListener) {
				desktopViewport.addEventListener('change', onViewportChange)
			} else {
				desktopViewport.addListener(onViewportChange)
			}
			// #endif
			// #ifndef H5
			updateDeviceLayout(this.globalData.windowInfo.windowWidth >= 768)
			// #endif
			console.log("windowInfo", this.globalData.windowInfo)
			uni.onWindowResize(function(res) {
				console.log("onWindowResize", res)
				that.globalData.windowInfo.windowWidth = res.size.windowWidth
				that.globalData.windowInfo.windowHeight = res.size.windowHeight
			})


			uni.$on('navigateToChangePassword', function() {
				uni.navigateTo({
					url: "/pages/main/change_password"
				})
			})
		},
		onShow: function() {
			console.log('App Show')
		},
		onHide: function() {
			console.log('App Hide')
		}
	}
</script>

<style lang="scss">

	@import "@/common/yzp.scss";
</style>