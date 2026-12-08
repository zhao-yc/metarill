import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import vm from 'node:vm'

const source = await readFile(new URL('../pages/main/main.vue', import.meta.url), 'utf8')

/** 执行首页真实方法，用可控回调覆盖搜索、返回页面和迟到响应。 */
function fixture() {
	const requests = []
	const navigations = []
	const storage = { loginStateId: '测试会话', sysParams: { yzManagerDevicesId: '设备1', yzProjectId: '项目1' } }
	const context = vm.createContext({
		createGenerationAssistantBridge: () => ({ resume() {}, stop() {} }),
		yzp: {
			request: options => requests.push(options),
			customButtonHandler: res => navigations.push({ url: res.data.path })
		},
		utils: { isBlank: value => value == null || !String(value).trim() },
		uni: {
			getStorageSync: key => storage[key],
			navigateTo: options => navigations.push(options),
			showModal() {}
		}
	})
	const script = source.match(/<script>([\s\S]*?)<\/script>/)[1]
	vm.runInContext(script.replace(/^import .+;\r?$/gm, '').replace('export default', 'globalThis.component ='), context)
	const component = context.component
	const page = { ...component.data(), homeVisible: true }
	for (const [name, method] of Object.entries(component.methods)) page[name] = method.bind(page)
	const totals = { totalPlanAmount: '1334.56', totalReceivedAmount: '100.00', totalPendingAmount: '1234.56' }
	const finish = (index, response = { code: 200, data: { records: [{ projectContractId: '合同1', plans: [{ id: '计划1' }] }], total: 11, totalPlans: 13, ...totals, pageNo: 1 } }) => {
		requests[index].success(response)
		requests[index].complete?.(response)
	}
	const setVisible = visible => {
		page.homeVisible = visible
		component.watch.homeVisible.handler.call(page, visible)
	}
	return { page, requests, finish, navigations, component, totals, storage, setVisible }
}

test('首次进入加载清单并展示全量合计，切页使用后端校正页码', () => {
	const f = fixture()
	f.component.watch.homeVisible.handler.call(f.page, true)
	assert.equal(f.requests[0].showLoading, false)
	assert.equal(f.requests[0].data.pageSize, 10)
	assert.equal(f.requests[0].url, '/admin/custom/index/pending_receivables_by_contract')
	f.finish(0)
	assert.equal(f.page.receivablesTotal, 11)
	assert.equal(f.page.receivablesPlanTotal, 13)
	assert.deepEqual({ ...f.page.receivablesAmounts }, { plan: '1334.56', received: '100.00', pending: '1234.56' })
	assert.equal(f.component.computed.hasReceivablesTotals.call(f.page), true)
	assert.equal(f.page.receivablesLoading, false)
	f.page.changeReceivablesPage({ current: 2 })
	assert.equal(f.requests[1].data.pageNo, 2)
	f.finish(1, { code: 200, data: { records: [{ projectContractId: '合同2', plans: [{ id: '计划2' }] }], total: 11, totalPlans: 13, ...f.totals, pageNo: 1 } })
	assert.equal(f.page.receivablesPageNo, 1)
	assert.equal(f.page.receivables[0].projectContractId, '合同2')
	assert.deepEqual({ ...f.page.receivablesAmounts }, { plan: '1334.56', received: '100.00', pending: '1234.56' })
})

test('汇总金额缺少字段时保留顶部待回款合计，隐藏底部合计行', () => {
	const f = fixture()
	f.page.enterHome()
	f.finish(0, { code: 200, data: { records: [{ projectContractId: '合同1', plans: [{ id: '计划1' }] }], total: 1, totalPlans: 1, totalPendingAmount: '1234.56', pageNo: 1 } })
	assert.equal(f.page.receivablesAmounts.pending, '1234.56')
	assert.equal(f.component.computed.hasReceivablesTotals.call(f.page), false)
})

test('返回首页仍显示原清单和分期展开状态，刷新页面重新取数', () => {
	const f = fixture()
	const first = { projectContractId: '合同1', contractName: '同名合同', plans: [{ id: '1' }, { id: '2' }] }
	const second = { projectContractId: '合同2', contractName: '同名合同', plans: [{ id: '3' }, { id: '4' }] }
	f.page.enterHome()
	f.finish(0, { code: 200, data: { records: [first, second], total: 2, totalPlans: 4, ...f.totals, pageNo: 1 } })
	assert.equal(f.page.isReceivableExpanded(first), false)
	assert.equal(f.page.isReceivableExpanded(second), false)
	f.page.toggleReceivable(first)
	assert.equal(f.page.isReceivableExpanded(first), true)
	assert.equal(f.page.isReceivableExpanded(second), false)
	f.page.toggleReceivable(first)
	assert.equal(f.page.isReceivableExpanded(first), false)
	f.page.toggleReceivable(first)
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.requests.length, 1)
	assert.equal(f.page.receivables[0], first)
	assert.equal(f.page.isReceivableExpanded(first), true)
	const refreshed = fixture()
	refreshed.setVisible(true)
	assert.equal(refreshed.requests.length, 1)
	assert.equal(refreshed.page.isReceivableExpanded(first), false)
	assert.equal(f.page.receivableContext({ projectCustomerName: '客户一' }), '客户一')
	assert.equal(f.page.receivableSchedule(first, true), '均未设置日期')
	assert.equal(f.page.receivableSchedule({ plannedPayDate: '2026-12-01', dueStatus: '已逾期' }, true), '最早 2026-12-01 · 已逾期')
})

test('空关键词搜索立即隐藏，清单可接收响应但不会恢复显示', () => {
	const f = fixture()
	f.page.enterHome()
	f.page.doSearch()
	assert.equal(f.page.showReceivables, false)
	assert.equal(f.requests.length, 1)
	f.finish(0)
	assert.equal(f.page.receivablesAllowed, true)
	assert.equal(f.page.showReceivables, false)
	f.page.keyword = ''
	f.page.doSearch()
	assert.equal(f.page.showReceivables, false)
})

test('有关键词搜索失败也不恢复，离开再进入复用原清单', () => {
	const f = fixture()
	f.page.enterHome()
	f.finish(0)
	f.page.keyword = '客户'
	f.page.doSearch()
	assert.equal(f.page.showReceivables, false)
	f.finish(1, { code: 500, msg: '模拟搜索失败' })
	assert.equal(f.page.showReceivables, false)
	f.page.homeVisible = false
	f.component.watch.homeVisible.handler.call(f.page, false)
	f.page.homeVisible = true
	f.component.watch.homeVisible.handler.call(f.page, true)
	assert.equal(f.page.showReceivables, true)
	assert.equal(f.page.keyword, '')
	assert.equal(f.page.receivables.length, 1)
	assert.equal(f.requests.length, 2)
})

test('首笔清单请求在首页隐藏时完成，返回时复用，已离开的搜索丢弃', () => {
	const f = fixture()
	f.page.enterHome()
	f.page.keyword = '合同'
	f.page.doSearch()
	f.setVisible(false)
	f.finish(0)
	f.finish(1, { code: 200, data: { configTables: [{ id: '旧结果' }] } })
	assert.equal(f.page.hasSearched, false)
	assert.equal(f.page.receivables.length, 1)
	f.setVisible(true)
	assert.equal(f.page.showReceivables, true)
	assert.equal(f.page.receivablesLoading, false)
	assert.equal(f.requests.length, 2)
})

test('清单正在切页时往返首页，等待原请求并保留服务端页码', () => {
	const f = fixture()
	f.setVisible(true)
	f.finish(0)
	f.page.changeReceivablesPage({ current: 2 })
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.requests.length, 2)
	assert.equal(f.page.receivablesLoading, true)
	f.finish(1, { code: 200, data: { records: [{ projectContractId: '合同2' }], total: 11, totalPlans: 13, ...f.totals, pageNo: 2 } })
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.requests.length, 2)
	assert.equal(f.page.receivablesPageNo, 2)
	assert.equal(f.page.receivables[0].projectContractId, '合同2')
})

test('从搜索结果打开配置表再返回，保留关键词、结果和高亮，不重发请求', () => {
	const f = fixture()
	const pageId = '2046216176605995010'
	const tablePath = '/pages/yzp/config_table-detail-6191083005411328?id=100'
	const configPages = [{ id: pageId }]
	const configTables = [{ id: '100' }]
	f.setVisible(true)
	f.page.keyword = pageId
	f.page.doSearch()
	f.finish(1, { code: 200, data: { configTables, configPages } })
	f.page.configPageToTable(configPages[0])
	assert.equal(f.requests[2].url, '/admin/custom/config_page/to_config_table?id=' + pageId)
	f.finish(2, { code: 200, data: { type: 'path', path: tablePath } })
	assert.equal(f.navigations[0].url, tablePath)
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.page.keyword, pageId)
	assert.equal(f.page.hasSearched, true)
	assert.equal(f.page.clicked_id, pageId)
	assert.deepEqual(f.page.configTables, configTables)
	assert.deepEqual(f.page.configPages, configPages)
	assert.equal(f.page.showReceivables, false)
	assert.equal(f.requests.length, 3)
})

test('无结果的搜索可以保留，提交空关键词后再返回会恢复待回款清单', () => {
	const f = fixture()
	f.setVisible(true)
	f.finish(0)
	f.page.keyword = '无匹配'
	f.page.doSearch()
	f.finish(1, { code: 200, data: { configTables: [], configPages: [] } })
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.page.keyword, '无匹配')
	assert.equal(f.page.hasSearched, true)
	assert.equal(f.page.configTables.length + f.page.configPages.length, 0)
	assert.equal(f.requests.length, 2)
	f.page.keyword = ''
	f.page.doSearch()
	assert.equal(f.page.hasSearched, false)
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.page.showReceivables, true)
	assert.equal(f.requests.length, 2)
	assert.equal(f.page.receivables.length, 1)
})

test('切换会话、设备或项目都清空旧结果和行高亮', () => {
	for (const changeContext of [
		storage => { storage.loginStateId = '新会话' },
		storage => { storage.sysParams.yzManagerDevicesId = '设备2' },
		storage => { storage.sysParams.yzProjectId = '项目2' }
	]) {
		const f = fixture()
		f.setVisible(true)
		f.page.keyword = '旧项目'
		f.page.doSearch()
		f.finish(1, { code: 200, data: { configPages: [{ id: '1' }] } })
		f.page.clicked_id = '1'
		f.setVisible(false)
		changeContext(f.storage)
		f.setVisible(true)
		assert.equal(f.page.keyword, '')
		assert.equal(f.page.clicked_id, '')
		assert.equal(f.page.hasSearched, false)
		assert.equal(f.page.configPages.length, 0)
		assert.equal(f.requests[2].url, '/admin/custom/index/pending_receivables_by_contract')
	}
})

test('项目已切换但显隐回调尚未执行时，拒绝旧项目的搜索响应', () => {
	const f = fixture()
	f.setVisible(true)
	f.page.keyword = '旧项目'
	f.page.doSearch()
	f.storage.sysParams.yzProjectId = '项目2'
	f.finish(1, { code: 200, data: { configPages: [{ id: '旧结果' }] } })
	assert.equal(f.page.hasSearched, false)
	assert.equal(f.page.configPages.length, 0)
})

test('会话切换后晚到的回款响应不能填入当前首页', () => {
	const f = fixture()
	f.setVisible(true)
	f.storage.loginStateId = '新测试会话'
	f.finish(0)
	assert.equal(f.page.receivablesAllowed, null)
	assert.equal(f.page.receivables.length, 0)
	f.page.enterHome()
	f.finish(1)
	assert.equal(f.page.receivablesAllowed, true)
	assert.equal(f.page.receivables.length, 1)
})

test('无权限隐藏清单，网络失败只显示局部重试，重试可恢复', () => {
	const f = fixture()
	f.page.enterHome()
	f.finish(0, { code: 500, msg: '权限不足', map: { permissionDenied: true } })
	assert.equal(f.page.receivablesAllowed, false)
	assert.equal(f.page.receivables.length, 0)
	f.setVisible(false)
	f.setVisible(true)
	assert.equal(f.page.receivablesAllowed, false)
	assert.equal(f.requests.length, 1)
	f.storage.loginStateId = '新会话'
	f.setVisible(false)
	f.setVisible(true)
	f.requests[1].fail({ errMsg: '网络失败' })
	f.requests[1].complete()
	assert.match(f.page.receivablesError, /重试/)
	assert.equal(f.page.receivablesLoading, false)
	f.setVisible(false)
	f.setVisible(true)
	assert.match(f.page.receivablesError, /重试/)
	assert.equal(f.requests.length, 2)
	f.page.loadReceivables()
	f.finish(2)
	assert.equal(f.page.receivablesError, '')
	assert.equal(f.page.receivablesAllowed, true)
})

test('金额字符串保留大数精度，合同名称链接包含正确的合同 ID', () => {
	const f = fixture()
	assert.equal(f.page.formatReceivableAmount('9007199254740993.25'), '9,007,199,254,740,993.25')
	assert.equal(f.page.formatReceivableAmount(null), '0.00')
	assert.equal(f.page.receivableContractUrl({ projectContractId: '合同1' }),
		'/pages/yzp/project_contract-detail-2064211306860253185?id=' + encodeURIComponent('合同1'))
})

test('切页遇到空响应时显示重试，不能把旧数据当作新页结果', () => {
	const f = fixture()
	f.page.enterHome()
	f.finish(0)
	f.page.loadReceivables(2)
	// 统一请求封装在响应体为空时只调用完成回调。
	f.requests[1].complete(null)
	assert.equal(f.page.receivablesLoading, false)
	assert.match(f.page.receivablesError, /重试/)
})
