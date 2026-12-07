<template>
	<view class="system-maintenance-page" :class="{ ispc: $deviceInfo.is_pc, ismobile: !$deviceInfo.is_pc }">
		<uni-nav-bar left-icon="left" @clickLeft="leavePage" fixed statusBar :border="false" title="系统维护"></uni-nav-bar>

		<view class="system-maintenance-card">
			<yzp-project-config-reload />
		</view>

		<view class="system-maintenance-card">
			<uni-section class="base-info" title="回填联接字段值" type="line">
				<view class="section-view">
					<view v-if="backfillUnavailable" class="maintenance-summary" role="status">当前账号没有联接字段回填权限</view>
					<uni-forms label-width="96px">
						<uni-forms-item label="配置表" required>
							<zxz-uni-data-select v-model="configTableId" :localdata="tableList" filterable
								:disabled="backfillUnavailable"
								dataKey="name" dataValue="id" placeholder="请选择配置表" emptyTips="暂无冗余表"
								@change="handleTableChange" />
						</uni-forms-item>
					</uni-forms>

					<view v-if="selectedTable" class="maintenance-summary">
						<text>{{selectedTable.rawName}}</text>
						<text v-if="selectedTable.tableName"> / {{selectedTable.tableName}}</text>
					</view>

					<view v-if="result" class="maintenance-result">
						<view class="maintenance-summary">
							<text>联接字段 {{result.joinColumnCount || 0}} 个，影响行数 {{result.affectedRows || 0}}</text>
						</view>
						<uni-table border stripe emptyText="暂无回填明细">
							<uni-tr>
								<uni-th>联接字段</uni-th>
								<uni-th>来源</uni-th>
								<uni-th width="100">影响行数</uni-th>
							</uni-tr>
							<uni-tr v-for="item in resultDetails" :key="item.columnName">
								<uni-td>{{item.columnName}}</uni-td>
								<uni-td>{{item.targetTableName}}.{{item.targetColumnName}}</uni-td>
								<uni-td>{{item.affectedRows}}</uni-td>
							</uni-tr>
						</uni-table>
					</view>

					<view class="maintenance-actions">
						<button type="primary" size="mini" :disabled="backfillUnavailable || !configTableId || backfilling"
							@click="confirmBackfill">{{backfilling ? '回填中' : '回填联接字段值'}}</button>
					</view>
				</view>
			</uni-section>
		</view>
	</view>
</template>

<script>
	import yzp from "@/common/yzp_runtime/yzp-runtime";
	import systemMaintenance from "@/common/yzp_runtime/systemMaintenance";
	import YzpProjectConfigReload from "@/components/yzp-project-config-reload/yzp-project-config-reload.vue";

	export default {
		components: { YzpProjectConfigReload },
		mixins: [systemMaintenance],
		onLoad(options) {
			if (options?.tab === 'menus') {
				uni.redirectTo({ url: '/pages/custom/menu_workbench' });
				return;
			}
			this.loadTables();
		},
		methods: {
			leavePage() { yzp.back(); }
		}
	}
</script>

<style lang="scss">
	.system-maintenance-page {
		min-height: 100vh;
		background: #f5f5f5;
	}

	.system-maintenance-card {
		margin: $uni-spacing-base;
		padding: $uni-spacing-base;
		background: $uni-white;
		border-radius: $uni-border-radius;
		box-sizing: border-box;
		/* 允许配置表下拉越过卡片底部，避免裁切选项。 */
		overflow: visible;
	}

	.system-maintenance-card + .system-maintenance-card {
		margin-top: 0;
	}

	.maintenance-summary {
		margin-bottom: 12px;
		color: #606266;
		font-size: 14px;
		line-height: 24px;
	}

	.maintenance-result {
		margin-top: 12px;
	}

	.maintenance-actions {
		display: flex;
		justify-content: center;
		margin-top: 16px;
	}

	.maintenance-actions button {
		min-width: 132px;
		margin: 0;
	}
</style>
