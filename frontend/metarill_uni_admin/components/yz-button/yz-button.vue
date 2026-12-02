<template>
	<!-- #ifndef H5 -->
	<view class="yz-button" :class="[type, { disabled: isDisabled, plain, mini: size === 'mini' }]"
		:style="{ color: textColor }" role="button" :aria-disabled="isDisabled ? 'true' : 'false'"
		:aria-busy="loading ? 'true' : undefined" @click="handleClick">
		<!-- 无图标时不创建占位；Iconfont 样式和字体由宿主项目提供。 -->
		<uni-icons v-if="refreshIcon" type="refreshempty" :size="16" color="currentColor" class="yz-button__refresh-icon"
			:class="{ 'yz-button__refresh-icon--spinning': loading }" aria-hidden="true" />
		<view v-else-if="loading" class="yz-button__spinner" aria-hidden="true" />
		<text v-else-if="hasIcon && isIconfont" class="yz-button-icon" :class="icon"
			:style="{ fontSize: iconSize + 'px' }"></text>
		<uni-icons v-else-if="hasIcon" class="yz-button-icon" :type="icon" :size="iconSize" :color="textColor" />
		<text class="yz-button-label" :class="{ 'has-icon': hasIcon || refreshIcon || loading }"><slot></slot></text>
	</view>
	<!-- #endif -->
	<!-- #ifdef H5 -->
	<!-- 使用原生按钮保留键盘、表单和禁用语义，普通按钮默认为 button。 -->
	<component :is="'button'" class="yz-button"
		:class="[type, { disabled: isDisabled, plain, mini: size === 'mini' }]"
		:data-variant="type" :type="nativeButtonType" :disabled="isDisabled" :style="color ? { color } : null"
		:aria-busy="loading ? 'true' : undefined" @click="handleClick">
		<uni-icons v-if="refreshIcon" type="refreshempty" :size="16" color="currentColor" class="yz-button__refresh-icon"
			:class="{ 'yz-button__refresh-icon--spinning': loading }" aria-hidden="true" />
		<view v-else-if="loading" class="yz-button__spinner" aria-hidden="true" />
		<text v-else-if="hasIcon && isIconfont" class="yz-button-icon" :class="icon"
			:style="{ fontSize: iconSize + 'px' }"></text>
		<uni-icons v-else-if="hasIcon" class="yz-button-icon" :type="icon" :size="iconSize" color="currentColor" />
		<slot />
	</component>
	<!-- #endif -->
</template>

<script>
	/** V8 公共按钮：保留 yz-button 调用方式，统一图标、颜色和禁用行为。 */
	export default {
		name: 'yz-button',
		emits: ['click'],
		props: {
			size: { type: String, default: 'default' },
			type: { type: String, default: 'default' },
			nativeType: { type: String, default: 'button' },
			disabled: { type: Boolean, default: false },
			plain: { type: Boolean, default: false },
			loading: { type: Boolean, default: false },
			refreshIcon: { type: Boolean, default: false },
			icon: { type: String, default: null },
			color: { type: String, default: '' }
		},
		computed: {
			/** 加载和禁用共用交互状态，避免重复点击或提交表单。 */
			isDisabled() {
				return this.disabled || this.loading;
			},
			/** H5 表单类型仅接受浏览器支持的值，非法值按普通按钮处理。 */
			nativeButtonType() {
				return ['submit', 'reset'].includes(this.nativeType) ? this.nativeType : 'button';
			},
			/** 空值和空白字符串均不占用图标间距。 */
			hasIcon() {
				return typeof this.icon === 'string' && this.icon.trim().length > 0;
			},
			/** 兼容旧项目通过完整 iconfont 类名指定图标。 */
			isIconfont() {
				return this.hasIcon && this.icon.startsWith('iconfont');
			},
			/** 小按钮同步缩小两类图标，普通尺寸沿用 uni-icons 默认大小。 */
			iconSize() {
				return this.size === 'mini' ? 13 : 16;
			},
			/** 非 H5 端为文字及图标提供同一个颜色。 */
			textColor() {
				if (this.color) return this.color;
				if (this.type === 'primary' || this.type === 'warn') return '#fff';
				return this.isDisabled ? 'rgba(0, 0, 0, 0.3)' : '#000';
			}
		},
		methods: {
			/** 拦截禁用点击，并将原事件交给调用方处理冒泡等行为。 */
			handleClick(event) {
				if (this.isDisabled) return;
				this.$emit('click', event);
			}
		}
	};
</script>

<style lang="scss" scoped>
	/* #ifndef H5 */
	.yz-button {
		text-align: center;
		padding: 0 15px;
		line-height: 2.55556;
		background-color: #f8f8f8;
		border: 1px solid #ececec;
		border-radius: $uni-border-radius;
		cursor: pointer;
		transition: transform 0.1s;
		font-size: 18px;

		&.plain {
			background-color: transparent;
		}
		&.primary {
			background-color: $uni-primary;
			border-color: mix(#000, $uni-primary, 10%);
		}
		&.warn {
			background-color: #e54545;
			border-color: #b73737;
		}
		&.mini {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			font-size: 13px;
			line-height: 2.1;
			vertical-align: top;
		}
		/* 禁用按钮不显示按下态，也不遮挡或吞掉相邻元素。 */
		&:not(.disabled):active {
			background-color: mix(#000, #fff, 10%);
		}
		&.primary:not(.disabled):active {
			background-color: mix(#000, $uni-primary, 20%);
		}
		&.warn:not(.disabled):active {
			background-color: mix(#000, #e54545, 20%);
		}
		&.disabled {
			background: none;
			border-color: rgba(0, 0, 0, 0.1);
			cursor: not-allowed;
		}
		&.primary.disabled {
			background: mix(#fff, $uni-primary, 60%);
		}
		&.warn.disabled {
			background: mix(#fff, #e54545, 60%);
		}
	}
	.yz-button-label.has-icon {
		margin-left: 2px;
	}
	/* #endif */
	/* #ifdef H5 */
	/* 组件自行绘制单层边框，默认前景色允许页面主题和局部样式覆盖。 */
	.yz-button {
		appearance: none;
		display: flex;
		align-items: center;
		justify-content: center;
		gap: 6px;
		box-sizing: border-box;
		max-width: 100%;
		min-height: 40px;
		margin: 0;
		padding: 8px 16px;
		border: 1px solid #d9dee7;
		border-radius: $uni-border-radius;
		background-color: #fff;
		color: #4a576a;
		font: inherit;
		font-size: 14px;
		font-weight: 600;
		line-height: 20px;
		text-align: center;
		cursor: pointer;

		&.mini {
			display: inline-flex;
			min-height: 32px;
			padding: 5px 12px;
			font-size: 13px;
		}
		&.plain {
			background-color: transparent;
		}
		&:not(:disabled):hover,
		&:not(:disabled):active {
			background-color: #f5f7fb;
		}
		&.primary {
			background-color: $uni-primary;
			border-color: mix(#000, $uni-primary, 8%);
			color: #fff;
		}
		&.primary:not(:disabled):hover {
			background-color: mix(#000, $uni-primary, 8%);
		}
		&.primary:not(:disabled):active {
			background-color: var(--yzp-theme-active, #{mix(#000, $uni-primary, 16%)});
		}
		&.warn {
			background-color: #e64340;
			border-color: #d83e3b;
			color: #fff;
		}
		&.warn:not(:disabled):hover,
		&.warn:not(:disabled):active {
			background-color: #ce3c3a;
		}
		&:disabled {
			opacity: .55;
			cursor: not-allowed;
		}
		&:focus-visible {
			outline: 2px solid var(--yzp-theme-active, #{$uni-primary});
			outline-offset: 2px;
		}
	}
	/* #endif */
	.yz-button__refresh-icon,
	.yz-button__spinner {
		vertical-align: middle;
		flex: none;
	}
	.yz-button__refresh-icon {
		display: inline-flex;
	}
	.yz-button__spinner {
		display: inline-block;
		width: 12px;
		height: 12px;
		border: 1px solid currentColor;
		border-right-color: transparent;
		border-radius: 50%;
	}
	.yz-button__refresh-icon--spinning,
	.yz-button__spinner {
		animation: yz-button-spin .7s linear infinite;
	}
	@media (prefers-reduced-motion: reduce) {
		.yz-button__refresh-icon--spinning,
		.yz-button__spinner { animation: none; }
	}
	@keyframes yz-button-spin { to { transform: rotate(360deg); } }
</style>
