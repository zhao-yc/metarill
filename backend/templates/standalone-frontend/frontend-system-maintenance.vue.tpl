<template>
	<view class="system-maintenance-page" :class="{ ispc: $deviceInfo.is_pc, ismobile: !$deviceInfo.is_pc }">
		<uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar :border="false" title="系统维护"></uni-nav-bar>

		<view class="system-maintenance-content">
			<uni-section class="base-info" title="回填联接字段值" type="line">
				<view class="section-view">
					<uni-forms label-width="96px">
						<uni-forms-item label="配置表" required>
							<zxz-uni-data-select v-model="configTableId" :localdata="tableList" filterable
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
						<button type="primary" size="mini" :disabled="!configTableId || backfilling"
							@click="confirmBackfill">{{backfilling ? '回填中' : '回填联接字段值'}}</button>
					</view>
				</view>
			</uni-section>
		</view>
	</view>
</template>

<script>
	import systemMaintenance from "@/common/yzp_runtime/systemMaintenance";

	export default {
		mixins: [systemMaintenance],
		onLoad() { this.loadTables(); }
	}
</script>

<style lang="scss">
	.system-maintenance-page {
		min-height: 100vh;
		background: #f5f5f5;
	}

	.system-maintenance-content {
		/* 主内容区作为独立圆角容器，和页面背景形成清晰边界。 */
		margin: $uni-spacing-base;
		padding: $uni-spacing-base;
		background: $uni-white;
		border-radius: $uni-border-radius;
		min-height: 360px;
		box-sizing: border-box;
		/* 配置表下拉使用绝对定位，允许弹层越过卡片底部。 */
		overflow: visible;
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
