<!--
  第三方来源：zxz-uni-data-select 1.0.20，作者 182***@qq.com。
  作者发布页明确采用 MIT：https://ext.dcloud.net.cn/plugin?name=zxz-uni-data-select
  基于 DCloud uni-data-select（Apache-2.0）；完整许可与来源见同目录 NOTICE.md。
  Metarill 保留默认本地交互，另提供可选受控远程模式；修改说明见 NOTICE.md。
-->
<template>
	<view class="uni-stat__select">
		<!-- hide-on-phone -->
		<span v-if="label" class="uni-label-text">{{label + '：'}}</span>
		<view class="uni-stat-box" :class="{'uni-stat__actived': current}">
			<view class="uni-select" :style="{height:multiple?'100%':' 35px'}"
				:class="{'uni-select--disabled':disabled}">
				<view class="uni-select__input-box" :style="{height:multiple?'100%':'35px'}" @click="toggleSelector">
					<view class="" style="display: flex;flex-wrap: wrap;width: 100%;" v-if="multiple&&current.length>0">
						<view class="tag-calss"
							v-for="(item,index) in collapseTags?current.slice(0,collapseTagsNum):current"
							:key="item[dataValue]">
							<span class="text">{{item[dataKey]}}</span>
							<view class="" @click.stop="delItem(item)">
								<uni-icons type="clear" style="margin-left: 4px;" color="#c0c4cc" />
							</view>
						</view>
						<view v-if="current.length>collapseTagsNum&&collapseTags" class="tag-calss">
							<span class="text">+{{current.length-collapseTagsNum}}</span>
						</view>
					</view>
					<view v-else-if="current&&current.length>0" class="uni-select__input-text">
						{{current}}
					</view>
					<view v-else class="uni-select__input-text uni-select__input-placeholder">{{typePlaceholder}}</view>
					<uni-icons v-if="(current.length>0 && clear&&!disabled)||(currentArr.length>0&&clear&&!disabled)"
						type="clear" color="#c0c4cc" size="24" style="position: absolute;right: 0;" @click.stop="clearVal" />
					<uni-icons style="right: 0;position: absolute;" v-else :type="showSelector? 'top' : 'bottom'"
						size="14" color="#999" />
				</view>
				<view class="uni-select--mask" v-if="showSelector" @click="toggleSelector" />
				<view class="uni-select__selector" v-if="showSelector" :style="selectorStyle"
					:class="isDown?'uni-select__selector__down':'uni-select__selector__upwards'">
					<view class="uni-popper__arrow"></view>
					<view v-if="filterable" class="uni-select__search-row">
						<input class="uni-select__search-input" type="text" confirm-type="search"
							:placeholder="searchPlaceholder" :aria-label="searchPlaceholder"
							:focus="searchAutoFocus" :value="filterInput" @input="inputChange" />
						<text class="uni-select__search-count" aria-live="polite">{{ remote ? '已加载' : '共' }} <text class="uni-select__search-total">{{ filterMixinDatacomResData.length }}</text> 项</text>
					</view>
					<scroll-view scroll-y="true" class="uni-select__selector-scroll" @scrolltolower="loadMore" :style="selectorScrollStyle">
						<view class="uni-select__selector-empty" v-if="filterMixinDatacomResData.length === 0">
							<span>{{emptyTips}}</span>
						</view>
						<view v-else class="uni-select__selector-item"
							:class="{'uni-select_selector-item_active': isOptionSelected(item)}"
							style="display: flex;justify-content: space-between;align-items: center;"
							v-for="(item,index) in filterMixinDatacomResData" :key="index" @click="change(item)">
							<view v-if="showOptionDetail && item.optionDetail" class="uni-select__option-content"
								:class="{'uni-select__selector__disabled': item.disable}">
								<text class="uni-select__option-name">{{formatItemName(item)}}</text>
								<text class="uni-select__option-detail">{{item.optionDetail}}</text>
							</view>
							<span v-else
								:class="{'uni-select__selector__disabled': item.disable}">{{formatItemName(item)}}</span>
							<uni-icons v-if="isOptionSelected(item)" type="checkmarkempty"
								color="currentColor" />
						</view>
						<view v-if="remote && remoteLoading" class="uni-select__selector-empty"><text>加载中…</text></view>
						<view v-else-if="remote && remoteHasMore" class="uni-select__selector-empty" @click.stop="loadMore"><text>加载更多</text></view>
					</scroll-view>
				</view>
			</view>
		</view>
	</view>
</template>

<script>
	import { buildDropdownPinyinIndex, filterDropdownOptions } from '@/common/yzp_runtime/dropdownPinyin.mjs';

	/**
	 * DataChecklist 数据选择器
	 * @description 通过数据渲染的下拉框组件
	 * @tutorial https://uniapp.dcloud.io/component/uniui/uni-data-select
	 * @property {String} collapseTagsNum 多选时选中值按文字的形式展示的数量
	 * @property {String} collapseTags 多选时是否将选中值按文字的形式展示
	 * @property {String} dataKey 作为 key 唯一标识的键名
	 * @property {String} dataValue 作为 value 唯一标识的键名
	 * @property {Array} multiple 是否多选
	 * @property {Array} filterable 是否开启搜索
	 * @property {Array} localdata 本地数据 ，格式 [{text:'',value:''}]
	 * @property {Boolean} clear 是否可以清空已选项
	 * @property {Boolean} emptyText 没有数据时显示的文字 ，本地数据无效
	 * @property {String} label 左侧标题
	 * @property {String} placeholder 输入框的提示文字
	 * @property {Boolean} disabled 是否禁用
	 * @event {Function} change  选中发生变化触发
	 */

	export default {
		name: "uni-stat-select",
		mixins: [uniCloud.mixinDatacom || {}],
		props: {
			// 受控远程模式只交给外层加载数据；默认 false 保持原本地搜索和事件。
			remote: { type: Boolean, default: false },
			remoteSelected: { type: Array, default: () => [] },
			remoteLoading: { type: Boolean, default: false },
			remoteHasMore: { type: Boolean, default: false },
			// 辅助文本只出现在展开项，原名称继续用于搜索和收起回显。
			showOptionDetail: { type: Boolean, default: false },
			collapseTagsNum: {
				type: Number,
				default: 1
			},
			collapseTags: {
				type: Boolean,
				default: false
			},
			dataKey: {
				type: [String],
				default: 'text'
			},
			dataValue: {
				type: [String],
				default: 'value'
			},
			multiple: {
				type: Boolean,
				default: false
			},
			filterable: {
				type: Boolean,
				default: false
			},
			localdata: {
				type: Array,
				default () {
					return []
				}
			},
			// #ifndef VUE3
			value: {
				type: [String, Number, Array],
				default: ''
			},
			// #endif
			// #ifdef VUE3
			modelValue: {
				type: [String, Number, Array],
				default: ''
			},
			// #endif
			label: {
				type: String,
				default: ''
			},
			placeholder: {
				type: String,
				default: '请选择'
			},
			emptyTips: {
				type: String,
				default: '无选项'
			},
			clear: {
				type: Boolean,
				default: true
			},
			defItem: {
				type: Number,
				default: 0
			},
			disabled: {
				type: Boolean,
				default: false
			},
			// 格式化输出 用法 field="_id as value, version as text, uni_platform as label" format="{label} - {text}"
			format: {
				type: String,
				default: ''
			},
		},
		data() {
			return {
				showSelector: false,
				current: [],
				mixinDatacomResData: [],
				apps: [],
				channels: [],
				cacheKey: "uni-data-select-lastSelectedValue",
				currentArr: [],
				filterInput: "",
				selectorStyle: null,
				selectorScrollStyle: null,
				isDown: true, //下拉框是否朝下
			};
		},
		created() {
			// 已选回显来自独立回读结果，首次挂载时也不能用当前候选覆盖。
			if (this.remote) {
				this.initRemoteValue()
			} else if (this.multiple) {
				// #ifndef VUE3
				this.currentArr = this.value || []
				// #endif
				// #ifdef VUE3
				this.currentArr = this.modelValue || []
				// #endif
				if (this.current.length > 0) {
					this.current = []
				}
				// #ifndef VUE3
				if (this.value && this.value.length > 0 && this.filterMixinDatacomResData.length > 0) {
					this.current = this.value.map(item => {
						let current = this.mixinDatacomResData.find(e =>
							e[this.dataValue] == item
						)
						return {
							...current
						}
					})
				}
				// #endif
				// #ifdef VUE3
				if (this.modelValue && this.modelValue.length > 0 && this.filterMixinDatacomResData.length > 0) {
					this.current = this.modelValue.map(item => {
						let current = this.mixinDatacomResData.find(e =>
							e[this.dataValue] == item
						)
						return {
							...current
						}
					})
				}
				// #endif

			} else {

				// #ifndef VUE3
				if (this.value || this.value == 0) {
					this.current = this.formatItemName(this.filterMixinDatacomResData.find(e =>
						e[this.dataValue] == this.value
					))
				}
				// #endif
				// #ifdef VUE3
				if (this.modelValue || this.value == 0) {
					this.current = this.formatItemName(this.filterMixinDatacomResData.find(e =>
						e[this.dataValue] == this.modelValue
					))
				}
				// #endif
			}
			this.debounceGet = this.debounce(() => {
				this.query();
			}, 300);
			if (this.collection && !this.localdata.length) {
				this.debounceGet();
			}
		},
		computed: {
			searchPlaceholder() {
				return this.remote || this.collection ? '输入名称' : '输入名称、拼音或首字母'
			},
			// 桌面单选展开即可输入，触屏和多选继续由用户点击搜索框。
			searchAutoFocus() {
				// #ifdef H5
				return this.showSelector && !this.multiple && typeof window !== 'undefined'
					&& window.matchMedia?.('(hover: hover) and (pointer: fine)')?.matches === true;
				// #endif
				// #ifndef H5
				return false;
				// #endif
			},
			dropdownPinyinIndex() {
				return buildDropdownPinyinIndex(this.mixinDatacomResData, this.dataKey);
			},
			filterMixinDatacomResData() {
				const options = this.mixinDatacomResData;
				if (this.remote || !this.filterable || !this.filterInput) return options;
				if (this.collection) {
					return options.filter(option => option[this.dataKey].includes(this.filterInput));
				}
				return filterDropdownOptions(options, this.dataKey, this.filterInput, () => this.dropdownPinyinIndex);
			},
			typePlaceholder() {
				const text = {
					'opendb-stat-app-versions': '版本',
					'opendb-app-channels': '渠道',
					'opendb-app-list': '应用'
				}
				const common = this.placeholder
				const placeholder = text[this.collection]
				return placeholder ?
					common + placeholder :
					common
			},
			valueCom() {
				// #ifdef VUE3
				return this.modelValue;
				// #endif
				// #ifndef VUE3
				return this.value;
				// #endif
			}
		},
		watch: {
			remoteSelected: { deep: true, handler() { if (this.remote) this.initDefVal() } },
			disabled(value) {
				if (value && this.showSelector) {
					this.showSelector = false
					this.filterInput = ""
				}
			},
			localdata: {
				immediate: true,
				handler(val, old) {
					if (Array.isArray(val) && old !== val) {
						this.mixinDatacomResData = val || []
					}

				}
			},
			valueCom: {
				handler(newVal, oldVal) {
					// console.log(newVal, oldVal);
					this.initDefVal()
				},
				deep: true,
				immediate: true
			},
			mixinDatacomResData: {
				immediate: true,
				handler(val) {
					if (this.remote || val.length) {
						this.initDefVal()
					}
				}
			},
		},
		methods: {
			/** 远程模式按文本键判断相等，保留零和长ID，默认本地模式仍用原严格匹配。 */
			selectedContains(value) { return this.remote ? this.currentArr.some(id => String(id) === String(value)) : this.currentArr.includes(value) },
			/** 底部滚动与点击只通知外层，不在原组件内部访问网络。 */
			loadMore() { if (this.remote && !this.disabled && !this.remoteLoading && this.remoteHasMore) this.$emit('loadMore') },
			/** 已选项与当前页分开回显，分页或搜索结果缺少旧值也不能删除 ID。 */
			initRemoteValue() {
				const value = this.valueCom
				const values = this.multiple ? (Array.isArray(value) ? value.slice() : []) : (value === null || value === undefined || value === '' ? [] : [value])
				const rows = [...this.remoteSelected, ...this.mixinDatacomResData]
				const selected = values.map(id => rows.find(row => String(row[this.dataValue]) === String(id)) || { [this.dataValue]: id, [this.dataKey]: String(id) })
				this.currentArr = values
				this.current = this.multiple ? selected : selected.length ? this.formatItemName(selected[0]) : ''
			},
			// 单选以绑定值为准，避免搜索时因显示文字变化或选项重名而标错。
			isOptionSelected(item) {
				const value = item[this.dataValue];
				if (this.multiple) return this.selectedContains(value);
				const selected = this.valueCom;
				return selected != null && selected !== '' && value != null && value !== ''
					&& String(value) === String(selected);
			},
			// 搜索栏占固定高度，展开时按视口为候选滚动区留出空间。
			placeSelector() {
				const {windowWidth, windowHeight} = uni.getWindowInfo ? uni.getWindowInfo() : uni.getSystemInfoSync()
				uni.createSelectorQuery().in(this).select('.uni-select').boundingClientRect((rect) => {
					if (!rect || !this.showSelector) return
					const below = windowHeight - rect.bottom
					if (!this.filterable) {
						this.isDown = windowHeight - rect.top > 200
						this.selectorStyle = this.selectorScrollStyle = null
						return
					}
					const gutter = 8
					const width = Math.min(Math.max(rect.width, 260), windowWidth - 2 * gutter)
					const left = Math.max(gutter, Math.min(rect.left, windowWidth - gutter - width))
					const offset = left - rect.left
					this.selectorStyle = {
						width: width + 'px',
						left: offset + 'px',
						'--yzp-select-arrow-left': Math.max(8, Math.min(width - 16, rect.width * 0.1 - offset)) + 'px'
					}
					const maxListHeight = 200
					const panelInsets = 70
					this.isDown = below >= maxListHeight + panelInsets || below >= rect.top
					const availableHeight = this.isDown ? below : rect.top
					const listHeight = Math.max(35, Math.min(maxListHeight, availableHeight - panelInsets))
					this.selectorScrollStyle = {maxHeight: listHeight + 'px'}
				}).exec()
			},
			debounce(fn, time = 100) {
				let timer = null
				return function(...args) {
					if (timer) clearTimeout(timer)
					timer = setTimeout(() => {
						fn.apply(this, args)
					}, time)
				}
			},
			// 执行数据库查询
			query() {
				this.mixinDatacomEasyGet();
			},
			// 监听查询条件变更事件
			onMixinDatacomPropsChange() {
				if (this.collection) {
					this.debounceGet();
				}
			},
			initDefVal() {
				if (this.remote) { this.initRemoteValue(); return }
				let defValue = ''
				if ((this.valueCom || this.valueCom === 0) && !this.isDisabled(this.valueCom)) {
					defValue = this.valueCom
				} else {
					let strogeValue
					if (this.collection) {
						strogeValue = this.getCache()
					}
					if (strogeValue || strogeValue === 0) {
						defValue = strogeValue
					} else {
						let defItem = ''
						if (this.defItem > 0 && this.defItem <= this.mixinDatacomResData.length) {
							defItem = this.mixinDatacomResData[this.defItem - 1][this.dataValue]
						}
						defValue = defItem
					}
					if (defValue || defValue === 0) {
						this.emit(defValue)
					}
				}
				if (this.multiple) {
					const mixinDatacomResData = this.mixinDatacomResData || []
					if (!defValue) defValue = []
					this.current = defValue.map(item => {
						const current = mixinDatacomResData.find(e => {
							return e[this.dataValue] == item
						})
						return {
							...current
						}
					})
					this.currentArr = this.current.map(e => e[this.dataValue])
					if (defValue.length < 1) {
						this.currentArr = []
					}
				} else {
					const def = this.mixinDatacomResData.find(item => item[this.dataValue] === defValue)
					this.current = def ? this.formatItemName(def) : ''
				}
			},
			/**
			 * @param {[String, Number]} value
			 * 判断用户给的 value 是否同时为禁用状态
			 */
			isDisabled(value) {
				let isDisabled = false;

				this.mixinDatacomResData.forEach(item => {
					if (item[this.dataValue] === value) {
						isDisabled = item.disable
					}
				})
				return isDisabled;
			},
			// 搜索词只控制候选与数量，保留原 inputChange 事件。
			inputChange(e) {
				this.filterInput = e.detail.value
				this.$emit('inputChange', this.filterInput)
			},
			clearVal() {
				if (this.disabled) {
					return
				}
				if (this.multiple) {
					this.current = []
					this.currentArr = []
					this.emit([])
				} else {
					this.current = ""
					this.currentArr = []
					this.emit('')
				}
				if (this.collection) {
					this.removeCache()
				}
				this.filterInput = ""
				if (this.remote) this.$emit('inputChange', '')
			},
			change(item) {
				if (this.disabled) return
				if (!item.disable) {
					if (this.multiple) {
						if (!this.current) {
							this.current = []
						}
						if (!this.currentArr) {
							this.currentArr = []
						}
						if (this.selectedContains(item[this.dataValue])) {
							let index = this.current.findIndex(e => {
								return e[this.dataValue] == item[this.dataValue]
							})
							this.current.splice(index, 1)
							this.currentArr.splice(index, 1)
							this.emit(this.current)
						} else {
							this.current.push(item)
							this.currentArr.push(item[this.dataValue])
							this.emit(this.current)

						}
						this.filterInput = ""
						if (this.remote) this.$emit('inputChange', '')
					} else {
						this.showSelector = false
						this.current = this.formatItemName(item)
						this.filterInput = ""
						this.emit(item[this.dataValue])
					}
				}
			},
			delItem(item) {
				if (this.disabled) {
					return
				}
				if (this.selectedContains(item[this.dataValue])) {
					let index = this.current.findIndex(e => {
						return e[this.dataValue] == item[this.dataValue]
					})
					this.current.splice(index, 1)
					this.currentArr.splice(index, 1)
					this.emit(this.current)
				}
			},
			emit(val) {
				if (this.remote) {
					if (this.disabled) return
					const rows = [...this.remoteSelected, ...this.mixinDatacomResData]
					const value = this.multiple ? this.currentArr.slice() : val
					this.$emit('input', value); this.$emit('update:modelValue', value)
					this.$emit('change', this.multiple ? this.currentArr.map(id => rows.find(row => String(row[this.dataValue]) === String(id)) || { [this.dataValue]: id, [this.dataKey]: String(id) }) : rows.find(row => String(row[this.dataValue]) === String(val)))
					return
				}
				if (this.multiple) {
					this.$emit('input', this.currentArr)
					this.$emit('update:modelValue', this.currentArr)
					const currentArr = this.mixinDatacomResData.filter(item => this.currentArr.includes(item[this
						.dataValue]))
					this.$emit('change', currentArr)
				} else {
					this.$emit('input', val)
					this.$emit('update:modelValue', val)
					const current = this.mixinDatacomResData.find(item => val == item[this.dataValue])
					console.log(current);
					this.$emit('change', current)
				}
				if (this.collection) {
					this.setCache(val);
				}
			},
			// 每次打开从完整候选开始，已选值继续在触发框中显示。
			toggleSelector() {
				if (this.disabled) return
				this.filterInput = ""
				this.showSelector = !this.showSelector
				if (this.showSelector) {
					this.placeSelector()
					if (this.remote) this.$emit('open')
				}
			},
			formatItemName(item) {
				if (!item) {
					return ""
				}
				let text = item[this.dataKey]
				let value = item[this.dataValue]
				let {
					channel_code
				} = item
				channel_code = channel_code ? `(${channel_code})` : ''
				if (this.format) {
					// 格式化输出
					let str = "";
					str = this.format;
					for (let key in item) {
						str = str.replace(new RegExp(`{${key}}`, "g"), item[key]);
					}
					return str;
				} else {
					if (this.remote) return text === null || text === undefined || text === '' ? String(value ?? '') : String(text)
					return this.collection.indexOf('app-list') > 0 ?
						`${text}(${value})` :
						(
							text ?
							text :
							`未命名${channel_code}`
						)
				}
			},
			// 获取当前加载的数据
			getLoadData() {
				return this.mixinDatacomResData;
			},
			// 获取当前缓存key
			getCurrentCacheKey() {
				return this.collection;
			},
			// 获取缓存
			getCache(name = this.getCurrentCacheKey()) {
				let cacheData = uni.getStorageSync(this.cacheKey) || {};
				return cacheData[name];
			},
			// 设置缓存
			setCache(value, name = this.getCurrentCacheKey()) {
				let cacheData = uni.getStorageSync(this.cacheKey) || {};
				cacheData[name] = value;
				uni.setStorageSync(this.cacheKey, cacheData);
			},
			// 删除缓存
			removeCache(name = this.getCurrentCacheKey()) {
				let cacheData = uni.getStorageSync(this.cacheKey) || {};
				delete cacheData[name];
				uni.setStorageSync(this.cacheKey, cacheData);
			},
		}
	}
</script>

<style lang="scss">
	$uni-base-color: #6a6a6a !default;
	$uni-main-color: #333 !default;
	$uni-secondary-color: #909399 !default;
	$uni-border-3: #e5e5e5;


	/* #ifndef APP-NVUE */
	@media screen and (max-width: 500px) {
		.hide-on-phone {
			display: none;
		}
	}

	/* #endif */
	.uni-stat__select {
		display: flex;
		align-items: center;
		// padding: 15px;
		// cursor: pointer;
		width: 100%;
		flex: 1;
		box-sizing: border-box;
	}

	.uni-stat-box {
		width: 100%;
		flex: 1;
	}

	.uni-stat__actived {
		width: 100%;
		flex: 1;
		// outline: 1px solid #2979ff;
	}

	.uni-label-text {
		font-size: 14px;
		font-weight: bold;
		color: $uni-base-color;
		margin: auto 0;
		margin-right: 5px;
	}

	.uni-select {
		font-size: 14px;
		border: 1px solid $uni-border-3;
		box-sizing: border-box;
		border-radius: 4px;
		padding: 0 5px;
		padding-left: 10px;
		position: relative;
		/* #ifndef APP-NVUE */
		display: flex;
		user-select: none;
		/* #endif */
		flex-direction: row;
		align-items: center;
		border-bottom: solid 1px $uni-border-3;
		width: 100%;
		flex: 1;
		height: 35px;
		min-height: 35px;

		&--disabled {
			background-color: #f5f7fa;
			cursor: not-allowed;
		}
	}

	.uni-select__label {
		font-size: 16px;
		// line-height: 22px;
		min-height: 35px;
		height: 35px;
		padding-right: 10px;
		color: $uni-secondary-color;
	}

	.uni-select__input-box {
		width: 100%;
		height: 35px;
		position: relative;
		/* #ifndef APP-NVUE */
		display: flex;
		/* #endif */
		flex: 1;
		flex-direction: row;
		align-items: center;

		.tag-calss {
			font-family: Helvetica Neue, Helvetica, PingFang SC, Hiragino Sans GB, Microsoft YaHei, SimSun, sans-serif;
			font-weight: 400;
			-webkit-font-smoothing: antialiased;
			-webkit-tap-highlight-color: transparent;
			font-size: 12px;
			border: 1px solid #d9ecff;
			border-radius: 4px;
			white-space: nowrap;
			height: 24px;
			padding: 0 4px 0px 8px;
			line-height: 22px;
			box-sizing: border-box;
			margin: 2px 0 2px 6px;
			display: flex;
			max-width: 100%;
			align-items: center;
			background-color: #f4f4f5;
			border-color: #e9e9eb;
			color: #909399;

			.text {
				font-family: Helvetica Neue, Helvetica, PingFang SC, Hiragino Sans GB, Microsoft YaHei, SimSun, sans-serif;
				font-weight: 400;
				-webkit-font-smoothing: antialiased;
				-webkit-tap-highlight-color: transparent;
				font-size: 12px;
				white-space: nowrap;
				line-height: 22px;
				color: #909399;
				overflow: hidden;
				text-overflow: ellipsis;
			}
		}
	}

	.uni-select__input {
		flex: 1;
		font-size: 14px;
		height: 22px;
		line-height: 22px;
	}

	.uni-select__input-plac {
		font-size: 14px;
		color: $uni-secondary-color;
	}

	.uni-select__selector__down {
		top: calc(100% + 12px);

		.uni-popper__arrow {
			transform: rotateX(0deg);
			top: -6px;
		}
	}

	.uni-select__selector__upwards {
		bottom: calc(100% + 12px);

		.uni-popper__arrow {
			transform: rotateX(180deg);
			bottom: -6px;
		}
	}

	.uni-select__selector {
		/* #ifndef APP-NVUE */
		box-sizing: border-box;
		/* #endif */
		position: absolute;

		left: 0;
		width: 100%;
		background-color: #FFFFFF;
		border: 1px solid #EBEEF5;
		border-radius: 6px;
		box-shadow: 0 2px 12px 0 rgba(0, 0, 0, 0.1);
		z-index: 3;
		padding: 4px 0;
	}

	.uni-select__search-row {
		display: flex;
		align-items: center;
		padding: 4px 8px 8px;
		border-bottom: 1px solid #EBEEF5;
	}

	.uni-select__search-input {
		flex: 1;
		min-width: 0;
		height: 32px;
		box-sizing: border-box;
		border: 1px solid $uni-border-3;
		border-radius: 4px;
		padding: 0 8px;
		font-size: 13px;
		color: $uni-main-color;

		/* #ifdef H5 */
		&:focus-within {
			border-color: var(--yzp-theme-ink, #{$uni-primary});
		}
		/* #endif */
	}

	.uni-select__search-count {
		flex-shrink: 0;
		margin-left: 8px;
		font-size: 12px;
		color: $uni-base-color;
		white-space: nowrap;
	}

	.uni-select__search-total {
		color: var(--yzp-theme-ink, #{mix(#000, $uni-primary, 30%)});
		font-weight: 600;
	}

	.uni-select__selector-scroll {
		/* #ifndef APP-NVUE */
		max-height: 200px;
		box-sizing: border-box;
		/* #endif */
	}

	.uni-select__selector-empty,
	.uni-select__selector-item {
		/* #ifndef APP-NVUE */
		display: flex;
		// cursor: pointer;
		/* #endif */
		line-height: 35px;
		font-size: 14px;
		/* border-bottom: solid 1px $uni-border-3; */
		padding: 0px 10px;
	}

	.uni-select__selector-empty {
		text-align: center;
	}

	.uni-select__selector-item {
		text-align: left;
	}

	/* 原辅助文字靠右，在窄候选区按内容换行。 */
	.uni-select__option-content {
		display: flex;
		flex: 1;
		flex-wrap: wrap;
		justify-content: space-between;
		align-items: baseline;
		column-gap: 8px;
		min-width: 0;
	}

	.uni-select__option-name,
	.uni-select__option-detail {
		max-width: 100%;
		overflow-wrap: anywhere;
	}

	.uni-select__option-detail {
		color: $uni-base-color;
		font-size: 12px;
		font-weight: normal;
	}

	.uni-select__option-content + .uni-icons {
		flex-shrink: 0;
		margin-left: 8px;
	}

	.uni-select__selector-item:hover {
		background-color: #f9f9f9;
	}

	.uni-select__selector-empty:last-child,
	.uni-select__selector-item:last-child {
		/* #ifndef APP-NVUE */
		border-bottom: none;
		/* #endif */
	}

	.uni-select__selector-item.uni-select_selector-item_active {
		color: var(--yzp-theme-ink, #{mix(#000, $uni-primary, 30%)});
		font-weight: bold;
		background-color: var(--yzp-theme-subtle, #{mix(#fff, $uni-primary, 88%)});
		border-radius: 3px;
	}

	.uni-select__selector__disabled {
		opacity: 0.4;
		cursor: default;
	}

	/* picker 弹出层通用的指示小三角 */
	.uni-popper__arrow,
	.uni-popper__arrow::after {
		position: absolute;
		display: block;
		width: 0;
		height: 0;
		border-color: transparent;
		border-style: solid;
		border-width: 6px;
	}

	.uni-popper__arrow {
		filter: drop-shadow(0 2px 12px rgba(0, 0, 0, 0.03));

		left: var(--yzp-select-arrow-left, 10%);
		margin-right: 3px;
		border-top-width: 0;
		border-bottom-color: #EBEEF5;
	}

	.uni-popper__arrow::after {
		content: " ";
		top: 1px;
		margin-left: -6px;
		border-top-width: 0;
		border-bottom-color: #fff;
	}

	.uni-select__input-text {
		// width: 280px;
		width: 90%;
		color: $uni-main-color;
		white-space: nowrap;
		text-overflow: ellipsis;
		-o-text-overflow: ellipsis;
		overflow: hidden;
	}

	.uni-select__input-placeholder {
		color: $uni-base-color;
		font-size: 12px;
	}

	.uni-select--mask {
		position: fixed;
		top: 0;
		bottom: 0;
		right: 0;
		left: 0;
		z-index: 2;
	}

	.uni-select__selector-scroll view:nth-child(even) {
		background-color: #fafafa;
	}
</style>