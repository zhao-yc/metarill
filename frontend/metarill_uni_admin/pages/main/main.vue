<template>
	<view class="list-page main-home-page">
		<!-- 原有按钮 -->
		<view class="action-buttons">
			<button @click="generateProjectConfig" size="mini">生成项目配置</button>
			<button @click="syncRuntime" size="mini">同步运行时</button>
			<button @click="generateAllView" size="mini">生成全部页面</button>
		</view>
		<!-- 聚焦搜索 -->
		<view class="search-box">
			<view class="search-input-wrapper">
				<uni-easyinput v-model="keyword" placeholder="搜索配置表或配置页面（ID、名称、表名）" confirm-type="search"
					@confirm="doSearch" prefixIcon="search" />
			</view>
			<button size="mini" type="primary" @click="doSearch" class="search-btn">搜索</button>
		</view>

		<!-- 首页待回款只在未搜索时显示，金额与合计均由后端精确计算。 -->
		<view v-if="showReceivables && receivablesAllowed !== false" class="pending-receivables">
			<view class="receivables-heading">
				<text class="receivables-title">待回款清单</text>
				<view v-if="receivablesAllowed && !receivablesError" class="receivables-summary">
					<text>{{ receivablesTotal }} 份合同 · {{ receivablesPlanTotal }} 笔付款计划</text>
					<text>待回款合计 <text class="receivables-total">¥{{ formatReceivableAmount(receivablesAmounts?.pending) }}</text></text>
				</view>
			</view>
			<view v-if="receivablesLoading" class="receivables-message">正在加载待回款清单…</view>
			<view v-else-if="receivablesError" class="receivables-message">
				<text>{{ receivablesError }}</text>
				<button size="mini" @click="loadReceivables(receivablesPageNo)">重试</button>
			</view>
			<view v-else-if="!receivables.length" class="receivables-message">暂无待回款</view>
			<template v-else>
				<view class="receivables-desktop">
					<uni-table class="list-page-pc-body-table" border>
						<uni-tr>
							<uni-th>合同 / 项目及客户</uni-th><uni-th width="165">计划付款</uni-th>
							<uni-th align="right">计划金额</uni-th><uni-th align="right">已回款</uni-th><uni-th align="right">待回款</uni-th>
						</uni-tr>
						<template v-for="item in receivables" :key="item.projectContractId">
							<uni-tr :class="{ 'receivables-expanded': item.plans.length > 1 && isReceivableExpanded(item) }">
								<uni-td>
									<navigator class="receivables-contract-link list-action-link" :url="receivableContractUrl(item)">
										{{ item.contractName || '未命名合同' }}
									</navigator>
									<view class="receivables-secondary">{{ receivableContext(item) }}</view>
								</uni-td>
								<uni-td>
									<button v-if="item.plans.length > 1" class="receivables-toggle list-action-link" size="mini"
										:aria-expanded="isReceivableExpanded(item)" @click="toggleReceivable(item)">
										{{ isReceivableExpanded(item) ? '收起' : '展开' }} {{ item.plans.length }} 期
										<uni-icons :type="isReceivableExpanded(item) ? 'up' : 'down'" size="12" color="currentColor" />
									</button>
									<view v-else>{{ item.plans[0].planName || '未命名计划' }}</view>
									<view class="receivables-secondary" :class="{ 'receivables-overdue': item.dueStatus === '已逾期' }">
										{{ receivableSchedule(item, item.plans.length > 1) }}
									</view>
								</uni-td>
								<uni-td align="right"><text class="receivables-money">{{ formatReceivableAmount(item.planAmount) }}</text></uni-td>
								<uni-td align="right"><text class="receivables-money">{{ formatReceivableAmount(item.receivedAmount) }}</text></uni-td>
								<uni-td align="right"><text class="receivables-money receivables-pending">{{ formatReceivableAmount(item.pendingAmount) }}</text></uni-td>
							</uni-tr>
							<template v-if="item.plans.length > 1 && isReceivableExpanded(item)">
								<uni-tr v-for="plan in item.plans" :key="plan.id" class="receivables-expanded">
									<uni-td><view class="receivables-phase-name">{{ plan.planName || '未命名计划' }}</view></uni-td>
									<uni-td><text class="receivables-secondary" :class="{ 'receivables-overdue': plan.dueStatus === '已逾期' }">{{ receivableSchedule(plan) }}</text></uni-td>
									<uni-td align="right"><text class="receivables-money">{{ formatReceivableAmount(plan.planAmount) }}</text></uni-td>
									<uni-td align="right"><text class="receivables-money">{{ formatReceivableAmount(plan.receivedAmount) }}</text></uni-td>
									<uni-td align="right"><text class="receivables-money receivables-pending">{{ formatReceivableAmount(plan.pendingAmount) }}</text></uni-td>
								</uni-tr>
							</template>
						</template>
						<uni-tr v-if="hasReceivablesTotals">
							<uni-td colspan="2"><text class="receivables-pending">合计</text></uni-td>
							<uni-td align="right"><text class="receivables-money receivables-pending">{{ formatReceivableAmount(receivablesAmounts.plan) }}</text></uni-td>
							<uni-td align="right"><text class="receivables-money receivables-pending">{{ formatReceivableAmount(receivablesAmounts.received) }}</text></uni-td>
							<uni-td align="right"><text class="receivables-money receivables-pending">{{ formatReceivableAmount(receivablesAmounts.pending) }}</text></uni-td>
						</uni-tr>
					</uni-table>
				</view>
				<!-- 窄屏延用同一收展状态，保留合同下的缩进分期及三列金额。 -->
				<view class="receivables-mobile">
					<view v-for="item in receivables" :key="item.projectContractId" class="receivables-mobile-group"
						:class="{ 'receivables-expanded': item.plans.length > 1 && isReceivableExpanded(item) }">
						<view class="receivables-mobile-row">
							<navigator class="receivables-contract-link list-action-link" :url="receivableContractUrl(item)">
								{{ item.contractName || '未命名合同' }}
							</navigator>
							<view class="receivables-secondary">{{ receivableContext(item) }}</view>
							<view class="receivables-mobile-schedule">
								<button v-if="item.plans.length > 1" class="receivables-toggle list-action-link" size="mini"
									:aria-expanded="isReceivableExpanded(item)" @click="toggleReceivable(item)">
									{{ isReceivableExpanded(item) ? '收起' : '展开' }} {{ item.plans.length }} 期
									<uni-icons :type="isReceivableExpanded(item) ? 'up' : 'down'" size="12" color="currentColor" />
								</button>
								<text v-else>{{ item.plans[0].planName || '未命名计划' }}</text>
								<text class="receivables-secondary" :class="{ 'receivables-overdue': item.dueStatus === '已逾期' }">
									{{ receivableSchedule(item, item.plans.length > 1) }}
								</text>
							</view>
							<view class="receivables-mobile-amounts">
								<view><view class="receivables-secondary">计划金额</view>{{ formatReceivableAmount(item.planAmount) }}</view>
								<view><view class="receivables-secondary">已回款</view>{{ formatReceivableAmount(item.receivedAmount) }}</view>
								<view><view class="receivables-secondary">待回款</view><text class="receivables-pending">{{ formatReceivableAmount(item.pendingAmount) }}</text></view>
							</view>
						</view>
						<template v-if="item.plans.length > 1 && isReceivableExpanded(item)">
							<view v-for="plan in item.plans" :key="plan.id" class="receivables-mobile-row receivables-mobile-phase">
								<view class="list-column-important">{{ plan.planName || '未命名计划' }}</view>
								<view class="receivables-secondary" :class="{ 'receivables-overdue': plan.dueStatus === '已逾期' }">{{ receivableSchedule(plan) }}</view>
								<view class="receivables-mobile-amounts">
									<view><view class="receivables-secondary">计划金额</view>{{ formatReceivableAmount(plan.planAmount) }}</view>
									<view><view class="receivables-secondary">已回款</view>{{ formatReceivableAmount(plan.receivedAmount) }}</view>
									<view><view class="receivables-secondary">待回款</view><text class="receivables-pending">{{ formatReceivableAmount(plan.pendingAmount) }}</text></view>
								</view>
							</view>
						</template>
					</view>
					<view v-if="hasReceivablesTotals" class="receivables-mobile-row">
						<text class="receivables-pending">合计</text>
						<view class="receivables-mobile-amounts">
							<view><view class="receivables-secondary">计划金额</view>{{ formatReceivableAmount(receivablesAmounts.plan) }}</view>
							<view><view class="receivables-secondary">已回款</view>{{ formatReceivableAmount(receivablesAmounts.received) }}</view>
							<view><view class="receivables-secondary">待回款</view><text class="receivables-pending">{{ formatReceivableAmount(receivablesAmounts.pending) }}</text></view>
						</view>
					</view>
				</view>
			</template>
			<view v-if="!receivablesLoading && !receivablesError && receivablesTotal > receivablesPageSize" class="receivables-pagination">
				<uni-pagination show-icon :page-size="receivablesPageSize" :current="receivablesPageNo" :total="receivablesTotal" @change="changeReceivablesPage" />
			</view>
		</view>

		<!-- 搜索结果 -->
		<view class="search-results" v-if="hasSearched">
			<!-- 配置表结果 -->
			<uni-section title="配置表" type="line" v-if="configTables.length > 0">
				<uni-table class="list-page-pc-body-table" border stripe emptyText="暂无更多数据">
					<uni-tr>
						<uni-th align="center" width="">操作</uni-th>
						<uni-th>id</uni-th>
						<uni-th>后台类型</uni-th>
						<uni-th>名称</uni-th>
						<uni-th>表名</uni-th>
						<uni-th>默认冗余</uni-th>
						<uni-th>功能表</uni-th>
					</uni-tr>
					<uni-tr :class="clicked_id == item.id ? 'uni-table-tr-clicked' : ''"
						v-for="(item, index) in configTables" :key="item.id">
						<uni-td class="buttons">
							<view>
								<view class="list-action-link" @click="toConfigTableDetail(item.id)">查看</view>
								<view class="list-action-link" @click="configTableColumnSort(item)">列排序</view>
								<view class="list-action-link" @click="configTableGenerateAll(item)">一键生成</view>
							</view>
						</uni-td>
						<uni-td><text>{{ item.id }}</text></uni-td>
						<uni-td><text>{{ item.yzAdminTypeName }}</text></uni-td>
						<uni-td><text class="list-column-important">{{ item.name }}</text></uni-td>
						<uni-td><text>{{ item.tableName }}</text></uni-td>
						<uni-td>{{ $checkboxRange[item.isRongyu == null ? 0 : item.isRongyu].text }}</uni-td>
						<uni-td>{{ $checkboxRange[item.isFunctionTable == null ? 0 : item.isFunctionTable].text
							}}</uni-td>
					</uni-tr>
				</uni-table>
			</uni-section>

			<!-- 配置页面结果 -->
			<uni-section title="配置页面" type="line" v-if="configPages.length > 0">
				<uni-table class="list-page-pc-body-table" border stripe emptyText="暂无更多数据">
					<uni-tr>
						<uni-th align="center" width="">操作</uni-th>
						<uni-th>id</uni-th>
						<uni-th>后台类型</uni-th>
						<uni-th>名称</uni-th>
						<uni-th>表名</uni-th>
						<uni-th>页面类型</uni-th>
					</uni-tr>
					<uni-tr :class="clicked_id == item.id ? 'uni-table-tr-clicked' : ''"
						v-for="(item, index) in configPages" :key="item.id">
						<uni-td class="buttons">
							<view>
								<view class="list-action-link" @click="toConfigPageDetail(item.id)">查看</view>
								<view class="list-action-link" @click="configPageGenerateAll(item)">生成代码</view>
								<view class="list-action-link" @click="configPageColumns(item)">列权限</view>
								<view class="list-action-link" @click="configPageToTable(item)">配置表</view>
							</view>
						</uni-td>
						<uni-td><text>{{ item.id }}</text></uni-td>
						<uni-td><text>{{ item.yzAdminTypeName }}</text></uni-td>
						<uni-td><text class="list-column-important">{{ item.name }}</text></uni-td>
						<uni-td><text>{{ item.configTableTableName }}</text></uni-td>
						<uni-td>{{ item.typeShow }}</uni-td>
					</uni-tr>
				</uni-table>
			</uni-section>

			<!-- 无结果 -->
			<view v-if="configTables.length === 0 && configPages.length === 0" class="no-result">
				<text>未找到匹配的结果</text>
			</view>
		</view>
	</view>
</template>

<script>
import utils from "@/common/utils.js";
import yzp from "@/common/yzp.js";
import { createGenerationAssistantBridge } from "@/common/generationAssistantBridge.js";
export default {
	props: {
		// 首页容器负责传递页面显隐，兼容异步组件首次挂载及详情返回。
		homeVisible: { type: Boolean, default: false }
	},
	data() {
		return {
			keyword: '',
			hasSearched: false,
			configTables: [],
			configPages: [],
			clicked_id: '',
			showReceivables: false,
			receivablesAllowed: null,
			receivablesLoading: false,
			receivablesError: '',
			receivables: [],
			receivablesTotal: 0,
			receivablesPlanTotal: 0,
			expandedReceivableIds: [],
			receivablesAmounts: null,
			receivablesPageNo: 1,
			receivablesPageSize: 10,
			receivablesRequestVersion: 0,
			searchRequestVersion: 0,
			homeContext: null,
			generationAssistant: null
		}
	},
	computed: {
		// 新旧前后端混合运行时，旧接口缺少的汇总金额不能显示为零。
		hasReceivablesTotals() {
			return this.receivablesAmounts?.plan != null && this.receivablesAmounts?.received != null;
		}
	},
	watch: {
		homeVisible: {
			immediate: true,
			handler(visible) {
				if (visible) this.enterHome();
				else this.leaveHome();
			}
		}
	},
	beforeUnmount() {
		this.leaveHome();
	},
	methods: {
		/** 搜索结果只在当前登录会话、设备和项目内复用。 */
		getHomeContext() {
			const params = uni.getStorageSync('sysParams') || {};
			return JSON.stringify([
				uni.getStorageSync('loginStateId'),
				String(params.yzManagerDevicesId ?? ''),
				String(params.yzProjectId ?? '')
			]);
		},
		/** 同一上下文返回时保留已完成的搜索，其余情况恢复待回款清单。 */
		enterHome() {
			this.ensureGenerationAssistant().resume(task => task.action !== 'generate-single-page' && task.action !== 'generate-table-pages');
			yzp.resumeScopedGenerationAssistant?.();
			this.searchRequestVersion++;
			const context = this.getHomeContext();
			if (this.homeContext === context && this.hasSearched) return;
			this.homeContext = context;
			this.keyword = '';
			this.hasSearched = false;
			this.configTables = [];
			this.configPages = [];
			this.clicked_id = '';
			this.showReceivables = true;
			this.receivablesAllowed = null;
			this.receivables = [];
			this.receivablesTotal = 0;
			this.receivablesPlanTotal = 0;
			this.expandedReceivableIds = [];
			this.receivablesAmounts = null;
			this.loadReceivables(1);
		},
		/** 离开时递增版本，旧请求即使随后完成也不能更新首页。 */
		leaveHome() {
			this.generationAssistant?.stop();
			this.generationAssistant = null;
			this.searchRequestVersion++;
			this.receivablesRequestVersion++;
			this.showReceivables = false;
			this.receivablesLoading = false;
		},
		/** 清单请求使用局部加载状态，首页搜索始终可用。 */
		loadReceivables(pageNo = 1) {
			if (!this.homeVisible || !this.showReceivables) return;
			const version = ++this.receivablesRequestVersion;
			const context = this.getHomeContext();
			let hasResponse = false;
			const isCurrent = () => this.homeVisible && this.showReceivables && version === this.receivablesRequestVersion &&
				context === this.getHomeContext();
			this.receivablesPageNo = pageNo;
			this.receivablesLoading = true;
			this.receivablesError = '';
			yzp.request({
				url: '/admin/custom/index/pending_receivables_by_contract',
				method: 'POST',
				data: { pageNo, pageSize: this.receivablesPageSize },
				sendSessionId: true,
				showLoading: false,
				success: (res) => {
					if (!isCurrent()) return;
					hasResponse = true;
					if (res.code === 200 && res.data) {
						this.receivablesAllowed = true;
						this.receivables = res.data.records || [];
						this.receivablesTotal = res.data.total;
						this.receivablesPlanTotal = res.data.totalPlans;
						this.receivablesAmounts = {
							plan: res.data.totalPlanAmount,
							received: res.data.totalReceivedAmount,
							pending: res.data.totalPendingAmount
						};
						this.receivablesPageNo = res.data.pageNo;
					} else if (res.map && res.map.permissionDenied) {
						this.receivablesAllowed = false;
						this.receivables = [];
						this.receivablesTotal = 0;
						this.receivablesPlanTotal = 0;
						this.receivablesAmounts = null;
					} else {
						this.receivablesError = res.msg || '待回款清单加载失败，请重试';
					}
				},
				fail: () => {
					if (!isCurrent()) return;
					hasResponse = true;
					this.receivablesError = '待回款清单加载失败，请重试';
				},
				complete: () => {
					if (!isCurrent()) return;
					this.receivablesLoading = false;
					if (!hasResponse) {
						this.receivablesError = '待回款清单加载失败，请重试';
					}
				}
			});
		},
		/** 切页后服务端会校正超出范围的页码，同时返回全量合计。 */
		changeReceivablesPage(event) {
			this.loadReceivables(event.current);
		},
		/** 每次进入清单默认收起，仅记录用户主动展开的合同，桌面和窄屏共用。 */
		isReceivableExpanded(item) {
			return this.expandedReceivableIds.includes(item.projectContractId);
		},
		toggleReceivable(item) {
			const id = item.projectContractId;
			this.expandedReceivableIds = this.isReceivableExpanded(item)
				? this.expandedReceivableIds.filter(contractId => contractId !== id)
				: [...this.expandedReceivableIds, id];
		},
		/** 没有关联项目的合同保留客户信息，省略空项目占位。 */
		receivableContext(item) {
			return [item.yzProjectName, item.projectCustomerName].filter(Boolean).join(' · ') || '—';
		},
		/** 汇总行展示最早一笔计划日期，各期仍独立展示原有日期与到期情况。 */
		receivableSchedule(item, grouped = false) {
			if (!item.plannedPayDate) return grouped ? '均未设置日期' : '未设置日期';
			return (grouped ? '最早 ' : '') + item.plannedPayDate + ' · ' + item.dueStatus;
		},
		/** 直接格式化后端金额字符串，保留小数精度。 */
		formatReceivableAmount(value) {
			const [integer, fraction = '00'] = String(value == null ? '0.00' : value).split('.');
			return integer.replace(/\B(?=(\d{3})+(?!\d))/g, ',') + '.' + fraction.padEnd(2, '0').slice(0, 2);
		},
		/** 合同名称链接沿用商务合同详情页，按合同 ID 定位原记录。 */
		receivableContractUrl(item) {
			return '/pages/yzp/project_contract-detail-2064211306860253185?id=' + encodeURIComponent(item.projectContractId);
		},
		doSearch: function () {
			var that = this;
			// 搜索动作发生即隐藏，与关键词、请求成功与否相互独立。
			this.showReceivables = false;
			this.receivablesRequestVersion++;
			this.receivablesLoading = false;
			const searchVersion = ++this.searchRequestVersion;
			if (utils.isBlank(this.keyword)) {
				that.hasSearched = false;
				that.configTables = [];
				that.configPages = [];
				return;
			}
			const context = this.homeContext;
			yzp.request({
				url: '/admin/custom/index/search',
				data: {
					keyword: this.keyword
				},
				sendSessionId: true,
				method: 'POST',
				success: function (res) {
					if (!that.homeVisible || searchVersion !== that.searchRequestVersion || context !== that.getHomeContext()) return;
					if (res.code == 200) {
						that.hasSearched = true;
						that.configTables = res.data.configTables || [];
						that.configPages = res.data.configPages || [];
					} else {
						uni.showModal({
							showCancel: false,
							content: res.msg
						})
					}
				}
			});
		},
		// 配置表 - 查看详情
		toConfigTableDetail: function (id) {
			this.clicked_id = id;
			uni.navigateTo({
				url: '/pages/yzp/config_table-detail-6191083005411328?id=' + id
			})
		},
		// 配置表 - 列排序
		configTableColumnSort: function (item) {
			var that = this;
			this.clicked_id = item.id;
			yzp.request({
				url: "/admin/custom/config_table/config_columns_sort?id=" + item.id,
				sendSessionId: true,
				method: "POST",
				success: function (res) {
					yzp.customButtonHandler(res, that, false, 'list');
				}
			})
		},
		// 配置表 - 一键生成
		configTableGenerateAll: function (item) {
			var that = this;
			this.clicked_id = item.id;
			yzp.request({
				url: "/admin/custom/config_table/generate_all?id=" + item.id,
				sendSessionId: true,
				method: "POST",
				success: function (res) {
					yzp.customButtonHandler(res, that, false, 'list');
				}
			})
		},
		// 配置页面 - 查看详情
		toConfigPageDetail: function (id) {
			this.clicked_id = id;
			uni.navigateTo({
				url: '/pages/yzp/config_page-detail-6191175925956608?id=' + id
			})
		},
		// 配置页面 - 生成代码
		configPageGenerateAll: function (item) {
			var that = this;
			this.clicked_id = item.id;
			yzp.request({
				url: "/admin/custom/config_page/generate_all?id=" + item.id,
				sendSessionId: true,
				method: "POST",
				success: function (res) {
					yzp.customButtonHandler(res, that, false, 'list');
				}
			})
		},
		// 配置页面 - 列权限
		configPageColumns: function (item) {
			var that = this;
			this.clicked_id = item.id;
			yzp.request({
				url: "/admin/custom/config_page/config_page_columns?id=" + item.id,
				sendSessionId: true,
				method: "POST",
				success: function (res) {
					yzp.customButtonHandler(res, that, false, 'list');
				}
			})
		},
		// 配置页面 - 跳转配置表
		configPageToTable: function (item) {
			var that = this;
			this.clicked_id = item.id;
			yzp.request({
				url: "/admin/custom/config_page/to_config_table?id=" + item.id,
				sendSessionId: true,
				method: "POST",
				success: function (res) {
					yzp.customButtonHandler(res, that, false, 'list');
				}
			})
		},
		/** 每次首页会话固定账号/项目上下文，原按钮只向已授权本机助手排队。 */
		ensureGenerationAssistant() {
			if (this.generationAssistant) return this.generationAssistant;
			const context = () => JSON.stringify([uni.getStorageSync('loginStateId'), uni.getStorageSync('sysParams')]);
			const original = context();
			// HBuilderX只转换明确的uni.方法调用，不能把原始全局uni对象直接传入桥接。
			const assistantApi = {
				getStorageSync: key => uni.getStorageSync(key),
				setStorageSync: (key, value) => uni.setStorageSync(key, value),
				showModal: options => uni.showModal(options),
				showToast: options => uni.showToast(options),
				showActionSheet: options => uni.showActionSheet(options)
			};
			this.generationAssistant = createGenerationAssistantBridge({ yzp, uni: assistantApi,
				projectId: String((uni.getStorageSync('sysParams') || {}).yzProjectId || ''),
				isCurrent: () => this.homeVisible && context() === original });
			return this.generationAssistant;
		},
		/** 原确认通过后投递固定单action，不下载文件、不调用通用生成成功处理器。 */
		enqueueGenerationAction(action) { this.ensureGenerationAssistant().start(action); },
		// 生成项目配置
		generateProjectConfig: function () {
			const that = this;
			uni.showModal({
				title: "您确定要生成项目配置吗？",
				success(modalRes) {
					if (modalRes.confirm) {
						that.enqueueGenerationAction('generate-project-config');
					}
				}
			})
		},
		// 同步运行时
		syncRuntime: function () {
			const that = this;
			uni.showModal({
				title: "您确定要同步运行时吗？",
				success(modalRes) {
					if (modalRes.confirm) {
						that.enqueueGenerationAction('sync-runtime');
					}
				}
			})
		},
		// 生成全部页面
		generateAllView: function () {
			const that = this;
			uni.showModal({
				title: "您确定要生成全部页面吗？",
				success(modalRes) {
					if (modalRes.confirm) {
						that.enqueueGenerationAction('generate-all-page');
					}
				}
			})
		}
	}
}
</script>

<style lang="scss">
.search-box {
	display: flex;
	align-items: center;
	padding: 15px;
	gap: 10px;
}

.search-input-wrapper {
	flex: 1;
}

.search-btn {
	flex-shrink: 0;
}

/* #ifdef H5 */
.main-home-page .search-input-wrapper {
	/* 由右侧按钮决定搜索栏行高，输入框填满同一行并计入边框。 */
	position: relative;
	align-self: stretch;
	min-width: 0;

	.uni-easyinput {
		position: absolute;
		inset: 0;
	}

	.uni-easyinput__content {
		height: 100%;
		min-height: 0;

		> .uni-easyinput__content-input {
			height: 100%;
			margin-block: 0;
		}

		> .content-clear-icon {
			display: inline-flex;
			align-items: center;
			height: 100%;
			min-height: 0;
		}
	}
}
/* #endif */

.search-results {
	padding: 0 15px 15px;
}

.no-result {
	text-align: center;
	padding: 30px 0;
	color: #999;
	font-size: 14px;
}

.action-buttons {
	display: flex;
	gap: 10px;
	padding: 15px;
	border-top: 1px solid #eee;

	uni-button {
		margin: 0;
	}
}




/* 待回款沿用后台表格与主题色，金额对齐，窄屏改为可换行的条目。 */
.pending-receivables { padding: 0 15px 15px; }
.receivables-heading { display: flex; align-items: center; flex-wrap: wrap; gap: 12px 24px; padding: 18px 0; }
.receivables-title { padding-left: 10px; border-left: 3px solid $uni-primary; font-size: 16px; font-weight: 600; }
.receivables-summary { display: flex; flex-wrap: wrap; gap: 8px 20px; color: #666; font-size: 13px; }
.receivables-total { margin-left: 6px; color: $uni-primary; font-size: 18px; font-weight: 600; font-variant-numeric: tabular-nums; }
.receivables-message { display: flex; justify-content: center; align-items: center; flex-wrap: wrap; gap: 16px; padding: 36px 12px; color: #888; font-size: 14px; }
.receivables-message button { margin: 0; }
.receivables-secondary { margin-top: 5px; color: #888; font-size: 12px; overflow-wrap: anywhere; }
.receivables-money { white-space: nowrap; font-variant-numeric: tabular-nums; }
.receivables-pending { font-weight: 600; }
.receivables-overdue { color: #d64949; }
.list-page .pending-receivables .receivables-contract-link {
	display: inline-block;
	max-width: 100%;
	font-weight: 600;
	white-space: normal;
	overflow-wrap: anywhere;
}
.receivables-expanded { background-color: mix($uni-white, $uni-primary, 94%); }
.receivables-phase-name { padding-left: $uni-spacing-base; font-size: 13px; overflow-wrap: anywhere; }
.receivables-toggle {
	display: inline-flex;
	align-items: center;
	gap: $uni-spacing-sm;
	margin: 0;
	padding: 0;
	background: transparent;
	font-size: 13px;
}
.receivables-toggle::after { border: 0; }
.receivables-pagination { display: flex; justify-content: flex-end; padding-top: 16px; }
.receivables-mobile { display: none; }
@media (max-width: 900px) {
	.receivables-desktop { display: none; }
	.receivables-mobile { display: block; background: $uni-white; border: 1px solid $uni-border-2; border-radius: $uni-border-radius; overflow: hidden; }
	.receivables-mobile-row { border-bottom: 1px solid $uni-border-2; padding: 10px 12px; font-size: 13px; }
	.receivables-mobile > .receivables-mobile-row:last-child { border-bottom: 0; }
	.receivables-mobile-schedule { display: flex; flex-wrap: wrap; gap: 0 $uni-spacing-sm; align-items: baseline; }
	.receivables-mobile-schedule .receivables-secondary { margin-top: 0; }
	.receivables-mobile-phase { padding-left: 22px; overflow-wrap: anywhere; }
	.receivables-mobile-amounts {
		display: grid;
		grid-template-columns: repeat(3, minmax(0, 1fr));
		gap: $uni-spacing-sm;
		color: #666;
		font-variant-numeric: tabular-nums;
		overflow-wrap: anywhere;
	}
	.receivables-pagination { justify-content: center; }
}
</style>
