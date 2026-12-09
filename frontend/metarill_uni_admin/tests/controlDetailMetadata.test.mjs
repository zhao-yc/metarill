import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import { readFile } from 'node:fs/promises'

const source = await readFile(new URL('../components/yzp-control-detail-editor/yzp-control-detail-editor.vue', import.meta.url), 'utf8')
const ruleSource = await readFile(new URL('../common/yzp_runtime/buttonVisibleRule.js', import.meta.url), 'utf8')
const ruleScript = ruleSource.replace(/^import .*$/m, '').replace(/export\s*\{([\s\S]*?)\}/, 'globalThis.ruleExports = {$1}')
const { isBlankValue, parseJsonWithExactNumbers } = vm.runInNewContext(ruleScript)
const identitySource = await readFile(new URL('../common/menuWorkbench.js', import.meta.url), 'utf8')
const { readWorkbenchIdentity } = await import('data:text/javascript;base64,' + Buffer.from(identitySource).toString('base64'))

/** 执行真实组件方法与 computed，仅替换 uni 宿主和 HTTP 回调，不另造字段继承实现。 */
function fixture() {
	const requests = []
	const storage = new Map([['loginStateId', '当前登录'], ['sysParams', { yzProjectId: '101' }]])
	const context = { isBlankValue, parseJsonWithExactNumbers, readWorkbenchIdentity,
		uni: { getStorageSync: key => storage.get(key) }, yzp: { request: options => {
			requests.push(options)
			return storage.has('loginStateId') && storage.get('testRequestEnabled') !== false ? {} : undefined
		} } }
	const script = source.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\s*$/gm, '').replace('export default', 'globalThis.options=')
	vm.runInNewContext(script, context)
	const options = context.options
	const state = { ...options.data(), entity: { configColumnId: '字段甲', controlDetail: '' }, controlKind: '', columnName: '', columnType: '', $nextTick: callback => callback() }
	for (const [name, method] of Object.entries(options.methods)) state[name] = method.bind(state)
	for (const [name, getter] of Object.entries(options.computed)) Object.defineProperty(state, name, { get: () => getter.call(state) })
	return { state, requests, options, storage }
}

test('字段继承使用专用认证接口和明确 id，不放宽标准页面父范围', () => {
	const { state, requests } = fixture()
	state.ensureConfigColumnMeta('字段甲')
	assert.equal(requests.length, 1)
	assert.equal(requests[0].url, '/admin/custom/config_column/control_metadata')
	assert.equal(requests[0].method, 'POST')
	assert.equal(requests[0].sendSessionId, true)
	assert.deepEqual(JSON.parse(JSON.stringify(requests[0].data)), { id: '字段甲' })
	assert.doesNotMatch(source, /6217715532627968\/detail\//)
})

test('原控件明细字节保持，继承条件继续进入真实编辑表单与保存参数', () => {
	const { state, requests } = fixture()
	const definition = ' {\n "table":"mt_target", "whereSql":"is_enabled = 1", "orderBy":"sort_no asc,id desc", "futureOption":{"keep":true}\n } '
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: { controlKind: 'List', columnName: 'target_id', columnType: 'bigint', name: '目标字段', controlDetail: definition } })
	assert.equal(state.fetchedColumnMeta.controlDetail, definition)
	assert.equal(state.resolvedFieldTitle, '目标字段')
	state.syncFromEntity()
	assert.equal(state.listForm.whereSql, 'is_enabled = 1')
	assert.equal(state.listForm.orderBy, 'sort_no asc,id desc')
	assert.deepEqual(JSON.parse(state.buildListPayload()), {})
	state.ensureConfigColumnMeta('字段甲')
	// 同一字段命中缓存；syncFromEntity 只会另发已选表元信息请求。
	assert.equal(requests.filter(request => request.url.endsWith('/control_metadata')).length, 1)
})

test('页级下拉辅助字段继承目标、可保存和清除，并隔离旧候选响应', () => {
	const { state, requests } = fixture()
	state.entity.controlDetail = JSON.stringify({ optionDetailField: 'alias', pageId: '301', orderBy: '' })
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List',
		controlDetail: JSON.stringify({ tableId: '300', nameField: 'title', whereSql: 'enabled=1', orderBy: 'id desc' })
	} })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const pending = requests.at(-1)
	assert.equal(pending.url, '/admin/custom/config_column/list_option_detail_fields')
	assert.deepEqual(JSON.parse(JSON.stringify(pending.data)), {
		configColumnId: '字段甲', tableId: '300', table: '', pageControlDetail: state.entity.controlDetail
	})
	pending.success({ code: 200, data: { supported: true, fields: [{ value: 'alias', text: '别名' }] } })
	assert.equal(state.listOptionFieldsSupported, true)
	assert.equal(state.listForm.optionDetailField, 'alias')
	assert.deepEqual(JSON.parse(state.buildListPayload()), { optionDetailField: 'alias', pageId: '301', orderBy: '' })
	state.listForm.optionDetailField = ''
	assert.deepEqual(JSON.parse(state.buildListPayload()), { pageId: '301', orderBy: '', optionDetailField: '' })
	state.entity.controlDetail = '{"pageId":"301","orderBy":""}'
	state.listForm.optionDetailField = 'alias'
	assert.deepEqual(JSON.parse(state.buildListPayload()), { pageId: '301', orderBy: '', optionDetailField: 'alias' })
	state.entity.configColumnId = '字段乙'
	// 新字段先收到自己的控件类型和字典，再按新目标读取辅助字段。
	state.ensureConfigColumnMeta('字段乙')
	requests.at(-1).success({ code: 200, data: { controlKind: 'List', controlDetail: '{"tableId":"400"}' } })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const active = requests.at(-1)
	pending.success({ code: 200, data: { supported: true, fields: [{ value: 'alias', text: '旧字段' }] } })
	assert.equal(state.listOptionFieldsSupported, false)
	active.success({ code: 200, data: { supported: true, fields: [{ value: 'code', text: '编号' }] } })
	assert.equal(state.listOptionFields[0].value, 'code')
	state.entity = { id: '300', controlKind: 'List', controlDetail: '{"optionDetailField":"alias"}' }
	state.syncFromEntity()
	assert.equal(state.listOptionFieldsRequestKey, '')
	assert.equal(JSON.parse(state.buildListPayload()).optionDetailField, 'alias')
})

test('下拉辅助候选按页级目标隔离，显式空页和历史数字 ID 原样传回', () => {
	const { state, requests } = fixture()
	state.entity.controlKind = 'List'
	state.entity.controlDetail = '{"pageId":"301"}'
	state.syncFromEntity()
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const first = requests.at(-1)
	assert.equal(first.data.pageControlDetail, '{"pageId":"301"}')

	const initial = state.listOptionFieldsRequestKey
	const exact = '{"pageId":9007199254740993}'
	state.entity.controlDetail = exact
	state.syncFromEntity()
	assert.notEqual(state.listOptionFieldsRequestKey, initial)
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const second = requests.at(-1)
	assert.equal(second.data.pageControlDetail, exact)
	first.success({ code: 200, data: { supported: true, fields: [{ value: 'old' }] } })
	assert.equal(state.listOptionFields.length, 0)
	second.success({ code: 200, data: { supported: true, fields: [{ value: 'code' }] } })
	assert.equal(state.listOptionFields[0].value, 'code')

	state.entity.controlDetail = '{"pageId":""}'
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.equal(requests.at(-1).data.pageControlDetail, '{"pageId":""}')
	state.entity.controlDetail = '{}'
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.equal(Object.hasOwn(requests.at(-1).data, 'pageControlDetail'), false)
})

test('编辑原下拉辅助字段时按字符串保存历史长 ID，保留未知字段和显式空值', () => {
	const { state, requests } = fixture()
	state.entity.controlKind = 'List'
	state.entity.controlDetail = '{"pa\\u0067eId":9007199254740993,"tableId":9223372036854775807,"whereSql":"","orderBy":null,"future":{"pageId":7,"description":"\\"pageId\\":9007199254740995"}}'
	state.syncFromEntity()
	const received = []
	state.$emit = (event, entity) => received.push({ event, detail: entity.controlDetail })
	state.listForm.optionDetailField = 'code'
	state.emitEntity(state.serializedControlDetail)

	assert.equal(received.length, 1)
	assert.equal(received[0].event, 'receive')
	assert.deepEqual(JSON.parse(received[0].detail), {
		pageId: '9007199254740993', tableId: '9223372036854775807', whereSql: '', orderBy: null,
		future: { pageId: 7, description: '"pageId":9007199254740995' }, optionDetailField: 'code'
	})
	state.syncFromEntity()
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.equal(requests.at(-1).data.tableId, '9223372036854775807')
	assert.equal(JSON.parse(requests.at(-1).data.pageControlDetail).pageId, '9007199254740993')
})

test('页级下拉调整排序与条件时只保存改动，并继续跟随字段配置', () => {
	const { state, requests, options } = fixture()
	const saved = []
	state.$emit = (event, value) => {
		if (event === 'receive') saved.push(value.controlDetail)
	}
	state.entity.controlDetail = '{"pageId":9007199254740993,"optionDetailField":"alias","future":{"mode":"dynamic"}}'
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List',
		controlDetail: '{"tableId":9223372036854775807,"nameField":"title","whereSql":"enabled=1","orderBy":"id desc"}'
	} })
	state.syncFromEntity()
	const tableRequest = requests.find(request => request.url.endsWith('/detail/9223372036854775807'))
	assert.ok(tableRequest)
	tableRequest.success({ code: 200, data: { tableName: 'department' } })
	assert.equal(state.listForm.table, 'department')
	assert.equal(state.listForm.tableId, '9223372036854775807')
	assert.equal(state.listForm.whereSql, 'enabled=1')
	state.listForm.orderBy = ''
	options.watch.listForm.handler.call(state)
	const [reordered] = saved
	assert.equal(state.entity.controlDetail, reordered)
	assert.deepEqual(JSON.parse(reordered), {
		pageId: '9007199254740993', optionDetailField: 'alias', future: { mode: 'dynamic' }, orderBy: ''
	})

	state.entity.controlDetail = reordered
	state.fetchedColumnMeta.controlDetail = '{"tableId":9223372036854775807,"table":"department","nameField":"new_title","whereSql":"enabled=2","orderBy":"id asc"}'
	state.syncFromEntity()
	assert.equal(state.listForm.whereSql, 'enabled=2')
	assert.equal(state.listForm.nameField, 'new_title')
	assert.equal(state.listForm.orderBy, '')
	state.listForm.whereSql = 'enabled=3'
	assert.deepEqual(JSON.parse(state.buildListPayload()), {
		pageId: '9007199254740993', optionDetailField: 'alias', future: { mode: 'dynamic' }, orderBy: '', whereSql: 'enabled=3'
	})
})

test('页级下拉显式换表保存目标和配套表名，其他设置继续继承', () => {
	const { state, requests, options } = fixture()
	state.entity.controlDetail = '{"optionDetailField":"alias"}'
	state.$emit = () => {}
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List',
		controlDetail: '{"tableId":"300","table":"old_table","nameField":"title","whereSql":"enabled=1","orderBy":"id desc"}'
	} })
	state.syncFromEntity()
	const requestCount = requests.length
	state.onListTableChange({ id: '300' })
	assert.equal(requests.length, requestCount)
	assert.equal(state.listForm.optionDetailField, 'alias')
	assert.deepEqual(JSON.parse(state.entity.controlDetail), { optionDetailField: 'alias' })
	const oldTarget = requests.find(request => request.url.endsWith('/detail/300'))
	state.listForm.tableId = '400'
	// v-model 先于原 change 事件更新，候选在完整目标提交前仍应使用旧配置。
	assert.equal(JSON.parse(state.listOptionFieldsRequestKey)[1], '300')
	state.onListTableChange({ id: '400', name: '新字典', tableName: 'new_table' })
	options.watch.listForm.handler.call(state)
	assert.deepEqual(JSON.parse(state.entity.controlDetail), { tableId: '400', table: 'new_table' })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.deepEqual(JSON.parse(JSON.stringify(requests.at(-1).data)), {
		configColumnId: '字段甲', tableId: '400', table: 'new_table'
	})
	assert.equal(requests.some(request => request.url.endsWith('/detail/400')), false)
	oldTarget.success({ code: 200, data: { tableName: 'stale_table' } })
	assert.equal(state.listForm.table, 'new_table')
})

test('页级下拉换表继续提交原目标页声明供服务端校验', () => {
	const { state, requests } = fixture()
	state.entity.controlKind = 'List'
	state.entity.controlDetail = '{"pageId":9007199254740993,"tableId":"300","table":"old_table","optionDetailField":"alias"}'
	state.$emit = () => {}
	state.syncFromEntity()
	state.listForm.tableId = '400'
	state.onListTableChange({ id: '400', name: '新字典', tableName: 'new_table' })
	const detail = JSON.parse(state.entity.controlDetail)
	assert.deepEqual(detail, { pageId: '9007199254740993', tableId: '400', table: 'new_table' })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.deepEqual(JSON.parse(requests.at(-1).data.pageControlDetail), detail)
	assert.equal(requests.at(-1).data.table, 'new_table')
})

test('表字段可保存辅助默认值和筛选开关，删除辅助值时同时关闭开关', () => {
	const { state, requests } = fixture()
	state.entity = { id: '300', controlKind: 'List', controlDetail: '{"tableId":"800","table":"dict","nameField":"name","whereSql":"flag=1","orderBy":"id asc","optionDetailField":"alias","future":{"keep":true}}' }
	state.syncFromEntity()
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.deepEqual(JSON.parse(JSON.stringify(requests.at(-1).data)), {
		configColumnId: '300', tableId: '800', table: 'dict', columnForm: true
	})
	state.listForm.nameField = 'title'
	state.listForm.optionDetailInFilter = true
	const withoutDetail = {
		tableId: '800', table: 'dict', nameField: 'title', whereSql: 'flag=1', orderBy: 'id asc', future: { keep: true }
	}
	assert.deepEqual(JSON.parse(state.buildListPayload()), {
		...withoutDetail, optionDetailField: 'alias', optionDetailInFilter: true
	})
	state.listForm.optionDetailField = ''
	state.onListOptionDetailChange()
	assert.equal(state.listForm.optionDetailInFilter, false)
	assert.deepEqual(JSON.parse(state.buildListPayload()), withoutDetail)
})

test('原表字段显示列使用当前字典候选，保留旧名称回显并忽略旧字典回执', () => {
	const { state, requests } = fixture()
	state.entity = { id: '300', controlKind: 'List', controlDetail: '{"tableId":"800","table":"old_dict","nameField":"old_title"}' }
	state.$emit = () => {}
	state.syncFromEntity()
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const old = requests.at(-1)

	state.onListTableChange({ id: '900', tableName: 'new_dict' })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const active = requests.at(-1)
	old.success({ code: 200, data: { supported: true, displayFields: [{ value: 'old_title', text: '旧标题' }] } })
	assert.equal(state.useListDisplayFieldPicker, false)
	active.success({ code: 200, data: { supported: true, displayFields: [{ value: 'id', text: 'id' }, { value: 'title', text: '标题' }] } })
	assert.equal(state.useListDisplayFieldPicker, true)
	assert.deepEqual(JSON.parse(JSON.stringify(state.listDisplayFieldOptions)), [
		{ value: 'old_title', text: 'old_title', disable: true },
		{ value: 'id', text: 'id' }, { value: 'title', text: '标题（title）' }
	])
	state.listForm.nameField = 'title'
	assert.deepEqual(JSON.parse(state.buildListPayload()), { tableId: '900', table: 'new_dict', nameField: 'title', whereSql: '', orderBy: '' })

	state.onListTableChange({ id: '901', tableName: 'complex_dict' })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	requests.at(-1).success({ code: 200, data: {
		supported: true, displayFields: [{ value: 'id', text: 'id' }], keepDisplayFieldInput: true
	} })
	assert.equal(state.useListDisplayFieldPicker, false)
	assert.match(source, /<zxz-uni-data-select\s+v-if="useListDisplayFieldPicker"\s+v-model="listForm.nameField"/)
})

test('页级辅助字段继承、覆盖、显式清空三个状态各自保存，换表后不携带旧辅助字段', () => {
	const { state, requests } = fixture()
	state.$emit = () => {}
	state.entity.controlDetail = '{"future":{"keep":true}}'
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List', controlDetail: '{"tableId":"300","table":"old_table","optionDetailField":"alias","optionDetailInFilter":true}'
	} })
	assert.equal(state.listForm.optionDetailField, 'alias')
	assert.equal(state.listForm.optionDetailOverride, false)
	assert.equal(state.listForm.optionDetailInFilter, false)
	assert.deepEqual(JSON.parse(state.buildListPayload()), { future: { keep: true } })

	state.listForm.optionDetailField = 'code'
	state.onListOptionDetailChange()
	state.emitEntity(state.buildListPayload())
	assert.deepEqual(JSON.parse(state.entity.controlDetail), { future: { keep: true }, optionDetailField: 'code' })

	state.listForm.optionDetailField = ''
	state.onListOptionDetailChange()
	state.emitEntity(state.buildListPayload())
	state.syncFromEntity()
	assert.equal(state.listForm.optionDetailField, '')
	assert.deepEqual(JSON.parse(state.entity.controlDetail), { future: { keep: true }, optionDetailField: '' })

	state.onListTableChange({ id: '400', tableName: 'new_table' })
	state.syncFromEntity()
	assert.equal(state.listForm.optionDetailField, '')
	assert.equal(state.listForm.optionDetailOverride, false)
	assert.deepEqual(JSON.parse(state.entity.controlDetail), { future: { keep: true }, tableId: '400', table: 'new_table' })
})

test('只绑定目标页的下拉按服务端实际字典回显继承值，迟到回执不改变新页', () => {
	const { state, requests } = fixture()
	state.entity.controlDetail = '{"pageId":"42"}'
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List', controlDetail: '{"pageId":"32","optionDetailField":"code"}'
	} })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const crossTable = requests.at(-1)
	crossTable.success({ code: 200, data: { supported: true, inheritedOptionDetailField: '' } })
	assert.equal(state.listForm.optionDetailField, '')
	assert.deepEqual(JSON.parse(state.buildListPayload()), { pageId: '42' })

	state.entity.controlDetail = '{"pageId":"35"}'
	state.syncFromEntity()
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const sameTable = requests.at(-1)
	crossTable.success({ code: 200, data: { supported: true, inheritedOptionDetailField: '' } })
	sameTable.success({ code: 200, data: { supported: true, inheritedOptionDetailField: 'code' } })
	assert.equal(state.listForm.optionDetailField, 'code')
	assert.equal(state.listForm.optionDetailOverride, false)
	assert.deepEqual(JSON.parse(state.buildListPayload()), { pageId: '35' })

	state.entity.controlDetail = '{"pageId":"35","optionDetailField":""}'
	state.syncFromEntity()
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	requests.at(-1).success({ code: 200, data: { supported: true, inheritedOptionDetailField: 'code' } })
	assert.equal(state.listForm.optionDetailField, '')
	assert.deepEqual(JSON.parse(state.buildListPayload()), { pageId: '35', optionDetailField: '' })
})

test('修改页级显示字段时保留其他明确覆盖及缺省继承', () => {
	const { state, requests } = fixture()
	state.entity.controlDetail = '{"tableId":9223372036854775807,"pageId":null,"orderBy":null,"optionDetailField":null,"future":{"keep":true}}'
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List',
		controlDetail: '{"tableId":"300","table":"base_table","nameField":"title","whereSql":"enabled=1","orderBy":"id desc"}'
	} })
	state.syncFromEntity()
	state.listForm.nameField = 'code'
	assert.deepEqual(JSON.parse(state.buildListPayload()), {
		tableId: '9223372036854775807', pageId: null, orderBy: null, optionDetailField: null, future: { keep: true }, nameField: 'code'
	})
})

test('继承的历史数字表 ID 用完整字符串查询，辅助字段编辑不复制目标声明', () => {
	const { state, requests } = fixture()
	state.entity.controlDetail = '{"pageId":null}'
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'List', controlDetail: '{"tableId":9007199254740993,"pageId":32}'
	} })
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	assert.equal(requests.at(-1).data.tableId, '9007199254740993')
	assert.equal(requests.at(-1).data.pageControlDetail, '{"pageId":null}')
	state.listForm.optionDetailField = 'code'
	assert.deepEqual(JSON.parse(state.buildListPayload()), { pageId: null, optionDetailField: 'code' })
})

for (const kind of ['SelectPage', 'MultiSelectPage']) {
	test(kind + ' 页级文案继续继承目标、显示列和条件，保存只写实际改动', () => {
		const { state, requests } = fixture()
		state.entity.controlDetail = '{"buttonText":"打开字典","whereSql":"\\u3000","orderBy":null,"future":{"keep":true}}'
		const base = '{"pageId":9007199254740993,"tableId":"400","buttonText":"原文案","nameField":"short_name","whereSql":"flag=1","orderBy":"id DESC"}'
		state.ensureConfigColumnMeta('字段甲')
		requests[0].success({ code: 200, data: { controlKind: kind, controlDetail: base } })
		state.syncFromEntity()
		assert.equal(state.selectPageForm.pageId, '9007199254740993')
		assert.equal(state.selectPageForm.nameField, 'short_name')
		assert.equal(state.selectPageForm.whereSql, 'flag=1')
		assert.equal(state.selectPageForm.orderBy, 'id DESC')
		state.selectPageForm.buttonText = '选择字典'
		assert.deepEqual(JSON.parse(state.buildSelectPagePayload()), {
			buttonText: '选择字典', whereSql: '\u3000', orderBy: null, future: { keep: true }
		})

		state.entity.configColumnId = '字段乙'
		state.ensureConfigColumnMeta('字段乙')
		requests.at(-1).success({ code: 200, data: { controlKind: kind, controlDetail: '{"pageId":"502","nameField":"code"}' } })
		assert.equal(state.selectPageForm.pageId, '502')
		assert.equal(state.selectPageForm.nameField, 'code')
	})
}

test('单选字段原明细的长整数目标及未知声明在编辑时保留', () => {
	const { state } = fixture()
	state.entity = {
		controlKind: 'SelectPage',
		controlDetail: '{"pageId":9007199254740993,"tableId":9223372036854775807,"table":"departments","nameField":"short_name","future":{"pageId":7}}'
	}
	state.syncFromEntity()
	assert.equal(state.selectPageForm.pageId, '9007199254740993')
	state.selectPageForm.buttonText = '选择部门'
	assert.deepEqual(JSON.parse(state.buildSelectPagePayload()), {
		pageId: '9007199254740993', tableId: '9223372036854775807', table: 'departments', nameField: 'short_name',
		future: { pageId: 7 }, buttonText: '选择部门'
	})
})

test('页面单选只有原字段关联时回显长页 ID，编辑文案保持原继承', () => {
	const { state, requests } = fixture()
	state.entity.controlDetail = '{"buttonText":"打开","pageId":null}'
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: {
		controlKind: 'SelectPage', controlDetail: '{"nameField":"short_name"}', linkConfigPageId: '9223372036854775807'
	} })
	assert.equal(state.selectPageForm.pageId, '9223372036854775807')
	assert.equal(state.selectPageForm.nameField, 'short_name')
	state.selectPageForm.buttonText = '选择联系人'
	assert.deepEqual(JSON.parse(state.buildSelectPagePayload()), { buttonText: '选择联系人', pageId: null })

	state.entity.controlDetail = '{"pageId":"502"}'
	state.syncFromEntity()
	assert.equal(state.selectPageForm.pageId, '502')
})

test('编辑多选字段读取本记录的旧关联，切换记录后不接收前一字段回执', () => {
	const { state, requests } = fixture()
	state.recordId = '9007199254740993'
	state.entity = { controlKind: 'MultiSelectPage', controlDetail: '{"nameField":"title"}' }
	state.ensureConfigColumnMeta(state.recordId)
	assert.equal(requests[0].data.id, state.recordId)

	state.recordId = '9007199254740995'
	state.ensureConfigColumnMeta(state.recordId)
	requests[0].success({ code: 200, data: { controlKind: 'MultiSelectPage', linkConfigPageId: '600' } })
	assert.equal(state.selectPageForm.pageId, '')
	requests[1].success({ code: 200, data: {
		controlKind: 'MultiSelectPage', controlDetail: '{"pageId":"601"}', linkConfigPageId: '9007199254740997'
	} })
	assert.equal(state.selectPageForm.pageId, '9007199254740997')
	state.selectPageForm.buttonText = '选择多项'
	assert.deepEqual(JSON.parse(state.buildSelectPagePayload()), { nameField: 'title', buttonText: '选择多项' })
})

test('跨表旧层标识和标题按 Java 空白规则回显与保存', () => {
	const { state } = fixture()
	state.entity.controlKind = 'CascadeTree'
	state.entity.controlDetail = JSON.stringify({
		levels: [{ table: 'country', key: '\u00a0' }, { table: 'district', key: '\u001c', parentField: 'country_id' }],
		labels: { '\u00a0': '原国家标题', country: '旧表标题', '\u001c': '错误角色', district: '原地区标题' }
	})
	state.syncFromEntity()
	assert.equal(state.cascadeForm.levels[0].label, '原国家标题')
	assert.equal(state.cascadeForm.levels[1].label, '原地区标题')
	state.cascadeForm.levels[0].orderBy = 'name asc'
	const saved = JSON.parse(state.serializedControlDetail)
	assert.equal(saved.levels[0].key, '\u00a0')
	assert.equal(saved.levels[1].key, '\u001c')
	assert.deepEqual(saved.labels, { '\u00a0': '原国家标题', district: '原地区标题' })
})

test('迟到及失败响应不污染新字段，显式控件类型继续使用当前实体', () => {
	const { state, requests } = fixture()
	state.ensureConfigColumnMeta('字段甲')
	state.entity.configColumnId = '字段乙'
	requests[0].success({ code: 200, data: { controlKind: 'List', controlDetail: '旧条件' } })
	assert.equal(state.fetchedColumnMeta.controlKind, '')
	state.ensureConfigColumnMeta('字段乙')
	requests[1].success({ code: 500, data: { controlKind: 'List', controlDetail: '失败条件' } })
	assert.equal(state.lastFetchedConfigColumnId, '')
	state.entity.controlKind = 'Input'
	state.ensureConfigColumnMeta('字段乙')
	assert.equal(requests.length, 2)
	delete state.entity.controlKind
	state.ensureConfigColumnMeta('')
	assert.equal(state.fetchedColumnMeta.controlDetail, '')
})

for (const [kind, form, key, first, second, saved] of [
	['FileLibrary', 'fileLibraryForm', 'maxCount', 3, 4, 7],
	['Image', 'imageUploadForm', 'cropImages', false, true, false],
	['MultiImage', 'multiImageForm', 'limit', 2, 5, 8]
]) {
	test(`同类 ${kind} 字段更换时按各自明细回显，页面覆盖保留`, () => {
		const { state, requests, options } = fixture()
		const events = []
		state.$emit = (...args) => events.push(args)
		function respond(index, name, value) {
			requests[index].success({ code: 200, data: { controlKind: kind, name, controlDetail: JSON.stringify({ [key]: value }) } })
		}

		state.ensureConfigColumnMeta('字段甲')
		respond(0, '字段甲', first)
		assert.equal(state[form][key], first)

		state.entity = { configColumnId: '字段乙', controlDetail: '' }
		options.watch.controlMetadataColumnId.handler.call(state, '字段乙')
		assert.equal(state.resolvedFieldTitle, '')
		assert.notEqual(state.resolvedControlKind, kind)
		respond(1, '字段乙', second)
		assert.equal(state[form][key], second)

		state.entity = { configColumnId: '字段丙', controlDetail: JSON.stringify({ [key]: saved }) }
		options.watch.controlMetadataColumnId.handler.call(state, '字段丙')
		respond(2, '字段丙', second)
		assert.equal(state[form][key], saved)
		assert.equal(state.entity.controlDetail, JSON.stringify({ [key]: saved }))
		assert.deepEqual(events, [])
	})
}

test('继承回执绑定字段请求和当前工作区，同 ID 的迟到回执不会替换明细', () => {
	const { state, requests, storage } = fixture()
	const respond = (index, name) => requests[index].success({
		code: 200, data: { controlKind: 'FileLibrary', name, controlDetail: '{"maxCount":3}' }
	})

	state.ensureConfigColumnMeta('字段甲')
	state.entity.configColumnId = '字段乙'
	state.ensureConfigColumnMeta('字段乙')
	state.entity.configColumnId = '字段甲'
	state.ensureConfigColumnMeta('字段甲')
	respond(2, '当前字段')
	respond(0, '首次请求的旧字段')
	assert.equal(state.resolvedFieldTitle, '当前字段')

	state.entity.configColumnId = '字段乙'
	state.ensureConfigColumnMeta('字段乙')
	storage.set('sysParams', { yzProjectId: '202' })
	respond(3, '上一工作区的字段')
	assert.equal(state.resolvedFieldTitle, '')
	state.ensureConfigColumnMeta('字段乙')
	respond(4, '当前工作区的字段')
	assert.equal(state.resolvedFieldTitle, '当前工作区的字段')

	storage.set('loginStateId', '另一登录')
	state.ensureConfigColumnMeta('字段乙')
	assert.equal(requests.length, 6)
	assert.equal(state.resolvedFieldTitle, '')
	respond(5, '重新登录的字段')
	assert.equal(state.resolvedFieldTitle, '重新登录的字段')
})

test('单选和多选择页使用同一专用候选接口并显式绑定类型，迟到结果不能混用', () => {
  const { state, requests, options } = fixture()
  state.entity.controlKind = 'SelectPage'
  state.ensureConfigOptions()
  assert.equal(requests.length, 1)
  assert.equal(requests[0].url, '/admin/custom/config_column/select_page_options')
  assert.equal(requests[0].sendSessionId, true)
  assert.deepEqual(JSON.parse(JSON.stringify(requests[0].data)), { controlKind: 'SelectPage' })
  state.entity.controlKind = 'MultiSelectPage'
  options.watch.resolvedControlKind.handler.call(state)
  requests[0].success({ code: 200, data: [{ id: '单选页', name: '旧结果', value: '单选页', text: '旧结果' }] })
  assert.equal(state.configPageOptions.length, 1)
  requests[0].complete()
  assert.equal(requests.length, 2)
  assert.equal(requests[1].url, '/admin/custom/config_column/select_page_options')
  assert.deepEqual(JSON.parse(JSON.stringify(requests[1].data)), { controlKind: 'MultiSelectPage' })
  requests[1].success({ code: 200, data: [{ id: '多选页', name: '多选目标', value: '多选页', text: '多选目标' }] })
  requests[1].complete()
  assert.equal(state.configPageOptions[1].id, '多选页')
  state.ensureConfigOptions()
  assert.equal(requests.length, 2)
  assert.doesNotMatch(source, /findNameIdConfigPage1676901024972058625/)
})


test('切换选择页类型立即移除旧候选，旧请求收尾不能结束新加载', () => {
	const { state, requests, options } = fixture()
	const rows = id => ({ code: 200, data: [{ id, name: id }] })
	state.entity.controlKind = 'SelectPage'
	state.ensureConfigOptions()
	requests[0].success(rows('单选目标'))
	requests[0].complete()
	assert.equal(state.configPageOptions[1].id, '单选目标')

	state.entity.controlKind = 'MultiSelectPage'
	options.watch.resolvedControlKind.handler.call(state)
	assert.equal(state.configPageOptions.length, 1)
	assert.equal(requests.length, 2)
	state.entity.controlKind = 'SelectPage'
	options.watch.resolvedControlKind.handler.call(state)
	assert.equal(requests.length, 3)
	requests[1].success(rows('失效多选目标'))
	requests[1].complete()
	state.ensureConfigOptions()
	assert.equal(requests.length, 3)
	assert.equal(state.configPageOptions.length, 1)
	requests[2].success(rows('最新单选目标'))
	requests[2].complete()
	assert.equal(state.configPageOptions[1].id, '最新单选目标')
})

test('工作区变化后不复用旧表候选，拒绝发起的请求可以重试', () => {
	const { state, requests, storage } = fixture()
	state.entity.controlKind = 'List'
	state.ensureConfigOptions()
	requests[0].success({ code: 200, data: [{ id: '旧项目表', name: '旧项目表' }] })
	requests[0].complete()
	storage.set('sysParams', { yzProjectId: '202' })
	storage.set('testRequestEnabled', false)
	state.ensureConfigOptions()
	assert.equal(state.configTableOptions.length, 1)
	assert.equal(requests.length, 2)
	storage.set('testRequestEnabled', true)
	state.ensureConfigOptions()
	assert.equal(requests.length, 3)
	requests[2].success({ code: 200, data: [{ id: '新项目表', name: '新项目表' }] })
	requests[2].complete()
	assert.equal(state.configTableOptions[1].id, '新项目表')
})

test('切换项目后的辅助候选和表名回执不会写入当前字段', () => {
	const { state, requests, storage } = fixture()
	state.entity = { id: '300', controlKind: 'List', controlDetail: '{"tableId":"400"}' }
	state.syncFromEntity()
	const detail = requests.at(-1)
	state.loadListOptionFields(state.listOptionFieldsRequestKey)
	const fields = requests.at(-1)
	storage.set('sysParams', { yzProjectId: '202' })
	fields.success({ code: 200, data: { supported: true, fields: [{ value: 'old' }] } })
	detail.success({ code: 200, data: { tableName: 'old_table' } })
	assert.equal(state.listOptionFields.length, 0)
	assert.equal(state.listForm.table, '')
})

test('Vue3不提供$set时仍直接更新原实体并沿用receive事件，未变更不重复回传', () => {
  const { state } = fixture()
  state.entity = { id: '9007199254740993', name: '原字段', controlDetail: '', unrelated: '原回显' }
  const original = state.entity, events = []
  state.$emit = (...args) => events.push(args)
  assert.equal(state.$set, undefined)
  const next = '{"accessMode":"PROTECTED","maxCount":3}'
  state.emitEntity(next)
  assert.equal(state.entity, original)
  assert.equal(state.entity.controlDetail, next)
  assert.equal(state.entity.unrelated, '原回显')
  assert.equal(events.length, 1)
  assert.equal(events[0][0], 'receive')
  assert.equal(events[0][1], original)
  state.emitEntity(next)
  assert.equal(events.length, 1)
})

test('跨表级联编辑标题和顺序时保留原角色、属性映射及未修改的候选顺序', () => {
	const { state } = fixture()
	state.entity.controlKind = 'CascadeTree'
	state.entity.controlDetail = JSON.stringify({
		labels: { station: '发站', departure: ' \t', arrival: '到站' },
		levels: [
			{ table: 'station', key: 'departure', columnPrefix: 'start_station', idField: '', parentField: 'legacy_root_id', idPropertyName: 'startStationId', namePropertyName: 'startStationName' },
			{ table: 'station', key: 'arrival', columnPrefix: 'end_station', idPropertyName: 'endStationId', parentField: 'previous_id', orderBy: '' }
		]
	})
	state.syncFromEntity()
	assert.equal(state.cascadeForm.levels[0].label, '发站')
	assert.equal(state.cascadeForm.levels[1].label, '到站')
	state.cascadeForm.levels[1].label = '目标车站'
	state.cascadeForm.levels[1].orderBy = 'name desc'
	state.$emit = () => {}
	state.emitEntity(state.serializedControlDetail)
	const saved = JSON.parse(state.entity.controlDetail)
	assert.deepEqual(saved.labels, { departure: '发站', arrival: '目标车站' })
	assert.equal(saved.levels[0].columnPrefix, 'start_station')
	assert.equal(saved.levels[0].idPropertyName, 'startStationId')
	assert.equal(saved.levels[0].namePropertyName, 'startStationName')
	assert.equal(saved.levels[0].idField, '')
	assert.equal(saved.levels[0].parentField, 'legacy_root_id')
	assert.equal(Object.hasOwn(saved, 'sourceMode'), false)
	assert.equal(Object.hasOwn(saved.levels[0], 'orderBy'), false)
	assert.equal(saved.levels[1].key, 'arrival')
	assert.equal(saved.levels[1].parentField, 'previous_id')
	assert.equal(saved.levels[1].orderBy, 'name desc')
})

test('原页面继承级联定义后仍保持继承，首次编辑基于实际字段保存', () => {
	const { state, requests } = fixture()
	const definition = JSON.stringify({
		sourceMode: 'crossTable',
		labels: { region: '所属区域', office: '办事处' },
		levels: [
			{ table: 'area', key: 'region', columnPrefix: 'region', orderBy: null },
			{ table: 'branch', key: 'office', columnPrefix: 'office', parentField: 'area_id', orderBy: '' }
		]
	})
	const events = []
	state.$emit = (...args) => events.push(args)
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: { controlKind: 'CascadeTree', controlDetail: definition } })
	assert.equal(state.cascadeForm.levels[1].table, 'branch')
	assert.equal(state.cascadeForm.levels[0].label, '所属区域')
	assert.equal(state.entity.controlDetail, '')
	assert.equal(events.length, 0)

	state.cascadeForm.levels[0].label = '当前区域'
	state.emitEntity(state.serializedControlDetail)
	const saved = JSON.parse(state.entity.controlDetail)
	assert.deepEqual(saved.labels, { region: '当前区域', office: '办事处' })
	assert.equal(saved.levels[0].orderBy, null)
	assert.equal(saved.levels[1].orderBy, '')
	assert.equal(saved.levels[1].columnPrefix, 'office')
	assert.equal(events.length, 1)
	assert.equal(events[0][1], state.entity)
})

test('同样的可见配置替换到另一个级联角色后，保存使用新角色的字段映射', () => {
	const { state } = fixture()
	state.entity.controlKind = 'CascadeTree'
	const definition = prefix => JSON.stringify({ sourceMode: 'crossTable', levels: [
		{ table: 'location', key: 'root', columnPrefix: prefix },
		{ table: 'unit', parentField: 'location_id' }
	] })
	state.entity.controlDetail = definition('old_location')
	state.syncFromEntity()
	state.entity.controlDetail = definition('new_location')
	state.syncFromEntity()
	assert.equal(JSON.parse(state.serializedControlDetail).levels[0].columnPrefix, 'new_location')
})

test('继承的自树只修改标题和筛选时保留原业务键、父字段和缺省排序', () => {
	const { state, requests } = fixture()
	const original = {
		sourceMode: 'selfTree',
		selfTree: { table: 'department', idField: 'dept_code', parentField: 'parent_code' }
	}
	const events = []
	state.$emit = (...args) => events.push(args)
	state.ensureConfigColumnMeta('字段甲')
	requests[0].success({ code: 200, data: { controlKind: 'CascadeTree', controlDetail: JSON.stringify(original) } })
	assert.equal(state.cascadeForm.selfTree.idField, 'dept_code')
	assert.equal(state.entity.controlDetail, '')
	assert.equal(events.length, 0)

	state.cascadeForm.selfTree.label = '当前部门'
	state.cascadeForm.selfTree.filterMatchMode = 'exact'
	state.emitEntity(state.serializedControlDetail)
	assert.deepEqual(JSON.parse(state.entity.controlDetail), {
		...original, selfTree: { ...original.selfTree, label: '当前部门', filterMatchMode: 'exact' }
	})
	assert.equal(events.length, 1)

	state.syncFromEntity()
	state.cascadeForm.selfTree.orderBy = 'name desc'
	const sorted = JSON.parse(state.serializedControlDetail)
	assert.equal(sorted.selfTree.orderBy, 'name desc')
	assert.equal(sorted.selfTree.idField, 'dept_code')
	assert.equal(sorted.selfTree.filterMatchMode, 'exact')
})

test('自树重新加载使用当前保存的定义，已有空和省略设置在编辑时各自保存', () => {
	const { state } = fixture()
	state.entity.controlKind = 'CascadeTree'
	const definition = orderBy => ({
		sourceMode: 'selfTree',
		selfTree: { table: 'department', parentField: 'parent_id', orderBy }
	})
	state.entity.controlDetail = JSON.stringify(definition(null))
	state.syncFromEntity()
	state.entity.controlDetail = JSON.stringify(definition(''))
	state.syncFromEntity()
	state.cascadeForm.displayJoiner = ' > '
	const saved = JSON.parse(state.serializedControlDetail)
	assert.equal(saved.displayJoiner, ' > ')
	assert.equal(saved.selfTree.orderBy, '')
	assert.equal(Object.hasOwn(saved.selfTree, 'nameField'), false)
	assert.equal(Object.hasOwn(saved.selfTree, 'rootMode'), false)
})
