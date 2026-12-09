<template>
	<view class="sort-page">
		<uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false" :title="firstMenuId ? '菜单排序' : '列排序'"></uni-nav-bar>
		<view class="sort-card">
			<view class="sort-heading">
				<text>{{ firstMenuId ? '菜单名称' : '列名称' }}</text>
				<text>排序号</text>
			</view>
			<view v-if="listLoaded && !list.length" class="sort-empty">{{ firstMenuId ? '暂无二级菜单' : '暂无列' }}</view>
			<view class="sort-row" v-for="item in list" :key="item.id">
				<view>
					<text>{{ item.name }} {{ firstMenuId ? item.parentName : '' }}</text>
					<text v-if="!firstMenuId && item.columnName" class="sort-column-code">{{ item.columnName }}</text>
				</view>
				<uni-easyinput v-model="item.sortNo" type="number" :clearable="false"></uni-easyinput>
			</view>
			<view class="sort-actions">
				<button size="mini" type="default" :disabled="savingSort" @click="$yzp.back">返回</button>
				<button size="mini" type="primary" :disabled="savingSort || !list.length" @click="save">保存</button>
			</view>
		</view>
	</view>
</template>

<script>
	import yzp from "@/common/yzp";
	import { columnOrderPatchPayload, createMetadataWorkbenchRequests, metadataWorkbenchDraftChanged, metadataWorkbenchSaveResult } from '@/common/metadataWorkbenchPayload';
	import { MENU_SORT_API, menuSortQuery, createWorkbenchRequestLane, readWorkbenchIdentity } from '@/common/menuWorkbench';

	export default {
		data() {
			return {
				firstMenuId: '',
				revision: '',
				listLoaded: false,
				savingSort: false,
				list: []
			}
		},
		onLoad: function(e) {
			this._columnRequests?.close();
			this._columnRequests = null;
			this._menuSortLane?.invalidate();
			this._menuSortLane = null;
			this.firstMenuId = '';
			this.list = [];
			this.revision = '';
			this.listLoaded = false;
			this.savingSort = false;
			if (e.first_menu_id) {
				this.firstMenuId = e.first_menu_id;
				this._menuSortScope = { id: e.first_menu_id, projectId: e.project_id, adminTypeId: e.admin_type_id };
				this._readSortIdentity = () => readWorkbenchIdentity(key => uni.getStorageSync(key));
				this._sortIdentity = this._readSortIdentity();
				this._menuSortLane = createWorkbenchRequestLane(options => yzp.request(options), {
					basePath: MENU_SORT_API, getContext: this._readSortIdentity,
					onContextChanged: () => { this.list = []; this.listLoaded = false; }
				});
				this.loadMenuSort();
				return;
			}
			this._columnRequests = createMetadataWorkbenchRequests(options => yzp.request(options),
				() => readWorkbenchIdentity(key => uni.getStorageSync(key)));
			this._columnRequests.run({
				url: '/admin/custom/index/config_columns?configTableId=' + encodeURIComponent(e.config_table_id),
				sendSessionId: true,
				success: res => {
					if (res.code == 200) {
						this.list = res.data || [];
						this.revision = res.map && res.map.revision || '';
						this.listLoaded = true;
					} else {
						uni.showModal({
							showCancel: false,
							content: res.msg
						})
					}
				},
			})
		},
		onUnload() {
			this._columnRequests?.close();
			this._menuSortLane?.invalidate();
			this._menuSortLane = null;
		},
		methods: {
			// 异步回执返回后再次确认原入口与登录范围，页面复用时不能写入新表单。
			isCurrentMenuSort(lane) {
				return lane === this._menuSortLane && this._readSortIdentity() === this._sortIdentity;
			},
			// 按一级菜单读取完整批次，记录原排序号以识别并发修改。
			async loadMenuSort() {
				const lane = this._menuSortLane;
				try {
					const result = await lane.run(menuSortQuery(this._menuSortScope, 'list'));
					if (!result.current || !this.isCurrentMenuSort(lane)) return;
					if (!Array.isArray(result.data)) {
						yzp.showErrorModal('未取得有效的菜单排序列表，请重新打开。');
						return;
					}
					this.list = result.data.map(item => ({ ...item, previousSortNo: item.sortNo }));
					this.listLoaded = true;
				} catch (error) {
					if (this.isCurrentMenuSort(lane)) yzp.showErrorModal(error.message);
				}
			},
			// 只提交改变的排序号。成功后通知来源页重载子表，保留一级菜单表单的输入。
			async saveMenuSort() {
				if (this._readSortIdentity() !== this._sortIdentity) {
					this.list = [];
					yzp.showErrorModal('登录状态或项目上下文已变化，请重新打开菜单排序。');
					return;
				}
				const changes = [];
				for (const item of this.list) {
					const sortNo = String(item.sortNo ?? '').trim();
					if (sortNo === String(item.previousSortNo ?? '')) continue;
					const number = Number(sortNo);
					if (!/^[+-]?\d+$/.test(sortNo) || number < -2147483648 || number > 2147483647) {
						yzp.showErrorModal(`「${item.name}」的排序号须为有效整数`);
						return;
					}
					if (number !== item.previousSortNo) changes.push({ id: item.id, previousSortNo: item.previousSortNo, sortNo });
				}
				if (!changes.length) {
					uni.navigateBack();
					return;
				}
				const submitted = columnOrderPatchPayload(this.list);
				const lane = this._menuSortLane;
				const scope = this._menuSortScope;
				this.savingSort = true;
				try {
					const result = await lane.run(menuSortQuery(scope, 'save'), changes);
					if (!result.current || !this.isCurrentMenuSort(lane)) return;
					// 原入口允许成功空回执，显式工作台须核对本次项目和后台再刷新导航。
					if (scope.projectId && (result.data?.projectId !== scope.projectId || result.data.adminTypeId !== scope.adminTypeId)) {
						yzp.showErrorModal('无法核对菜单排序回执，当前编辑已保留。');
						return;
					}
					const hasPendingEdits = metadataWorkbenchDraftChanged(submitted, columnOrderPatchPayload(this.list));
					// 服务器保存请求值，更新下一次比较的旧值，保留用户这期间输入的新排序。
					const savedSort = new Map(changes.map(change => [change.id, Number(change.sortNo)]));
					for (const item of this.list) {
						const sortNo = savedSort.get(item.id);
						if (sortNo !== undefined) item.previousSortNo = sortNo;
					}
					this.getOpenerEventChannel?.()?.emit('onChange');
					if (scope.projectId) uni.$emit('onMenuConfigurationChanged', result.data);
					yzp.showSuccessToast();
					if (!hasPendingEdits) uni.navigateBack();
				} catch (error) {
					if (this.isCurrentMenuSort(lane)) yzp.showErrorModal(error.message);
				} finally {
					if (lane === this._menuSortLane) this.savingSort = false;
				}
			},
			// 两种排序都防止重复提交，列排序仍按原接口传入完整列定义。
			save() {
				if (this.savingSort) return;
				if (this.firstMenuId) {
					return this.list.length ? this.saveMenuSort() : undefined;
				}
				if (this._columnRequests && !this._columnRequests.isCurrent()) {
					yzp.showErrorModal('登录状态或项目上下文已变化，请重新打开列排序。');
					return;
				}
				// 列排序继续使用 Metarill 的并发版本和精确排序补丁。
				if (!this.revision) { yzp.showErrorModal('请重新进入此页面读取最新配置后保存'); return; }
				const submitted = columnOrderPatchPayload(this.list);
				this.savingSort = true;
				this._columnRequests.run({
					url: '/admin/custom/index/save_config_columns',
					sendSessionId: true,
					data: submitted,
					header: { 'X-Metarill-Metadata-Revision': this.revision },
					method: "POST",
					complete: () => { this.savingSort = false; },
					success: res => {
						if (res.code != 200) { yzp.showErrorModal(res.msg); return; }
						const saved = metadataWorkbenchSaveResult(res, submitted, columnOrderPatchPayload(this.list));
						if (!saved.revision) { yzp.showErrorModal('无法核对保存回执，当前编辑已保留。'); return; }
						this.revision = saved.revision;
						yzp.showSuccessToast();
						if (!saved.hasPendingEdits) uni.navigateBack();
					},
				})
			}
		}
	}
</script>

<style lang="scss" scoped>
.sort-page {
	min-height: 100%;
	padding-bottom: 1px;
	background-color: var(--yzp-page-bg, #f3f3f4);
}

.sort-card {
	--sort-input-width: 140px;
	--sort-row-inset: 30px;
	box-sizing: border-box;
	width: calc(100% - 40px);
	max-width: 860px;
	margin: 20px auto 24px;
	padding: 18px;
	border: 1px solid $uni-border-2;
	border-radius: $uni-border-radius;
	background-color: $uni-bg-color;
	color: $uni-main-color;
	font-size: 18px;
}

/* 表头与每行使用同一列宽，名称换行时也不会推移排序号。 */
.sort-heading,
.sort-row {
	display: grid;
	grid-template-columns: minmax(0, 1fr) minmax(var(--sort-input-width), 26%);
	align-items: center;
	column-gap: 16px;
	padding: 0 var(--sort-row-inset);
}

.sort-heading {
	min-height: 48px;
	border-radius: $uni-border-radius;
	background-color: var(--yzp-page-bg, #f3f3f4);
	font-weight: 600;
}

.sort-row {
	box-sizing: border-box;
	min-height: 53px;
	padding-top: 7px;
	padding-bottom: 7px;
	border-bottom: 1px solid mix($uni-border-2, $uni-border-3);
	line-height: 1.5;
	overflow-wrap: anywhere;
}

.sort-column-code {
	margin-left: 8px;
	color: $uni-base-color;
	font-size: 0.8em;
}

.sort-card :deep(.uni-easyinput) {
	justify-self: end;
	width: var(--sort-input-width);
}

.sort-card :deep(.uni-easyinput__content-input) {
	font-size: 16px;
	text-align: right;
	font-variant-numeric: tabular-nums;
}

.sort-empty {
	padding: 28px 12px;
	border-bottom: 1px solid $uni-border-2;
	color: $uni-base-color;
	text-align: center;
}

.sort-actions {
	display: flex;
	justify-content: flex-end;
	gap: 20px;
	padding-top: 26px;
}

.sort-actions button {
	min-width: 94px;
	margin: 0;
	font-size: 16px;
	line-height: 40px;
}

@media (max-width: 767px) {
	.sort-card {
		--sort-input-width: 96px;
		--sort-row-inset: 10px;
		width: calc(100% - 24px);
		margin-top: 12px;
		padding: 12px;
		font-size: 14px;
	}

	.sort-actions {
		gap: 12px;
		padding-top: 18px;
	}
}
</style>
