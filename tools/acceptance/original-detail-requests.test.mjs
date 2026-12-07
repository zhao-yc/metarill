import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { createRequire } from 'node:module'
import { definition, inventoryDetails, loadOriginalDetailSave, verifyRequest } from './original-detail-requests.mjs'
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..')
const require = createRequire(path.join(root, 'frontend/metarill_uni_admin/package.json'))
const parser = require('@babel/parser')

/** imports、顶层代码、生命周期均不在本验证范围，不能意外执行网络或页面初始化。 */
test('方法装载只取原data与methods，保留局部方法闭包而不执行模块顶层', () => {
  const source = "import missing from 'not-installed';throw new Error('不得执行');export default {data(){return {id:''}},created(){throw new Error('不得执行')},methods:{route(){const action=this.id?'update':'add';return '/admin/a/'+action}}}"
  const component = definition(source, parser, {}, '边界.vue')
  const page = { ...component.data(), ...component.methods }
  assert.equal(page.route(), '/admin/a/add'); page.id='9007199254740993'; assert.equal(page.route(), '/admin/a/update')
  assert.equal(component.created, undefined); assert.ok(component.methodLines.route > 0)
})

test('自定义页面原操作仅提交长 ID 和所选目录，切换后台时清除旧目录', async () => {
  const { captureOriginalDetailContext } = await loadOriginalDetailSave(path.join(root, 'frontend/metarill_uni_admin'))
  const file = path.join(root, 'frontend/metarill_uni_admin/pages/yzp/config_custom_page-detail-2062361618137833473.vue')
  const source = readFileSync(file, 'utf8').match(/<script>([\s\S]+?)<\/script>/)[1]
  const requests = [], replies = []
  const component = definition(source, parser, { yzp: {
    request: options => requests.push(options),
    customButtonHandler: (...args) => replies.push(args),
    captureOriginalDetailContext: page => captureOriginalDetailContext(page, () => '会话')
  }}, file)
  const page = {...component.data(), ...component.methods, id: '9007199254740993'}
  page.saveEntity = () => assert.fail('快捷按钮应保持 NotSave')
  page.customerButtonHandler2122980145554919424()
  assert.equal(requests.length, 0)
  page.customerButtonShow2122980145554919424 = true
  page.entity.yzAdminTypeId = '9007199254740994'
  page.config_first_menuSelectChange({id: '9007199254740995', name: '原一级目录'})
  page.customerButtonHandler2122980145554919424()
  const {success, ...request} = requests[0]
  assert.equal(request.url, '/admin/sys/config_button/execute')
  assert.equal(request.method, 'POST')
  assert.equal(request.sendSessionId, true)
  assert.equal(JSON.stringify(request.data), JSON.stringify({
    buttonId: '2122980145554919424', entityId: page.id, entity: {configFirstMenuId:'9007199254740995'}
  }))
  success({code: 200})
  assert.deepEqual(replies[0].slice(2, 4), [false, 'detail'])
  assert.equal(replies[0][4](), true)
  page.yz_admin_typeSelectChange({id: '9007199254740994', name: '原后台'})
  assert.equal(page.entity.configFirstMenuName, '原一级目录')
  page.yz_admin_typeSelectChange({id: '9007199254740996', name: '新后台'})
  assert.equal(page.entity.configFirstMenuId, null)
  assert.equal(page.entity.configFirstMenuName, '')
})

test('自定义页面动作走原新增和更新，明确的关闭值也随原表单提交', async () => {
  const file = path.join(root, 'frontend/metarill_uni_admin/pages/yzp/config_custom_page-detail-2062361618137833473.vue')
  const original = readFileSync(file, 'utf8')
  const source = original.match(/<script>([\s\S]+?)<\/script>/)[1]
  const requests = []
  const { submitOriginalDetailSave, captureOriginalDetailContext, validateOriginalDetail, filterPageWriteData } = await loadOriginalDetailSave(path.join(root, 'frontend/metarill_uni_admin'))
  const component = definition(source, parser, {
    yzp: {
      captureOriginalDetailContext: page => captureOriginalDetailContext(page, () => '当前会话'),
      validateOriginalDetail: (page, onValid, onError) => validateOriginalDetail(page, onValid, onError, () => '当前会话'),
      saveOriginalDetail: (page, options) => submitOriginalDetailSave(page, options, {
        request: options => { requests.push(options); return {} },
        filterPageWriteData, getIdentity: () => '当前会话',
        showMessage: message => assert.fail(message)
      })
    },
    utils: {isBlank: value => !value}
  }, file)
  const page = {...component.data(), ...component.methods, emitDetailChange() {}, refreshSonsData() {},
    $nextTick: async () => {}, $refs:{entityForm:{validate: async () => {}}}}
  const names = ['isQuery','isNew','isUpdate','isDelete','isExport']
  for (const field of names) {
    assert.ok(original.includes("v-model='entity."+field+"'"))
    assert.equal(page.entity[field], 0)
  }
  page.entity.isQuery = 1
  await page.saveEntity()
  assert.equal(requests[0].url, '/admin/auto/config_custom_page/2062361618137833473/add')
  requests[0].success({code: 200, data: {...requests[0].data, id: '9007199254740993'}})
  requests[0].complete()
  page.entity = {...page.entity, id:page.id, isQuery:0, isNew:1, isUpdate:0, isDelete:1, isExport:1}
  await page.saveEntity()
  assert.equal(requests[1].url, '/admin/auto/config_custom_page/2062361618137833473/update')
  assert.equal(requests[1].data.id, page.id)
  assert.deepEqual(names.map(name => requests[1].data[name]), [0,1,0,1,1])
})

test('缺失、重复或动态组件和methods明确失败，不静默减少覆盖', () => {
  for (const source of [
    'export default factory()',
    'export default {data(){return {}}}',
    'export default {data(){return {}},data(){return {}},methods:{}}',
    'export default {data(){return {}},methods:externalMethods}'
  ]) assert.throws(() => definition(source, parser, {}, '非法.vue'))
  let calls = 0
  for (const source of ['export default {data:danger(),methods:{}}', 'export default {data(){return {}},methods:danger()}', 'export default {data(){return {}},methods:{[danger()](){}}}', 'export default {data(){return {}},methods:{...danger()}}']) assert.throws(() => definition(source, parser, { danger: () => { calls++; return {} } }, '初始化表达式.vue'))
  assert.equal(calls, 0, '拒绝之前不能执行任何初始化表达式')
})

/** 读取真实18页源码，四种父值分别走原方法，取消和校验失败分支必须实际执行。 */
test('全部原详情页三端动态请求保持方法、长ID、父范围与零请求分支', async () => {
  const result = await inventoryDetails(path.join(root, 'frontend/metarill_uni_admin'))
  assert.ok(result.scannedFiles >= 18); assert.equal(result.errors.length, 0); assert.equal(result.unresolved.length, 0)
  assert.deepEqual([...new Set(result.fixed.map(x => x.platform))].sort(), ['APP','H5','WEIXIN'])
  for (const action of ['detail','add','update','delete','copy']) assert.ok(result.fixed.some(x => x.action === action))
  assert.ok(result.cases.some(x => x.blocked && x.action === 'add'))
  assert.ok(result.cases.some(x => x.blocked && x.action === 'delete'))
  assert.ok(result.cases.some(x => x.blocked && x.action === 'copy'))
  assert.ok(result.cases.filter(x => x.blocked).every(x => x.requestCount === 0))
  const history = result.fixed.filter(item => item.file.endsWith('project_payment_record-detail-2116392805189423104.vue'))
  assert.equal(history.length, 12)
  assert.ok(history.every(item => item.action === 'detail' && item.method === 'GET'))
  const disabledDeletes = result.cases.filter(item => item.deletionDisabled)
  assert.deepEqual([...new Set(disabledDeletes.map(item => item.file))].sort(), [
    'pages/yzp/config_index-detail-2076977531071803393.vue',
    'pages/yzp/config_index_column-detail-2076977554350190593.vue'
  ])
  assert.equal(disabledDeletes.length, 24)
  assert.ok(disabledDeletes.every(item => item.action === 'delete' && item.requestCount === 0))
  assert.ok(result.fixed.every(item => item.action !== 'delete' || !disabledDeletes.some(disabled => disabled.file === item.file)))
  assert.ok(result.fixed.every(x => x.line > 1 && !x.route.includes('?') && !x.route.includes('undefined')))
  assert.equal(result.cases.filter(x => x.action === 'copy-table' && x.requestCount === 4).length, 3)
  assert.equal(result.cases.filter(x => x.action === 'update-draft' && x.requestCount === 1).length, 3)
  assert.equal(result.cases.filter(x => x.action === 'read-order' && x.requestCount === 4).length, 3)
  assert.equal(result.cases.filter(x => x.action === 'validation-order' && x.requestCount === 0).length, 3)
  assert.equal(result.cases.filter(x => x.action === 'delete-stale-confirm' && x.requestCount === 0).length, 57)
  assert.equal(result.cases.filter(x => x.action === 'copy-stale-confirm' && x.requestCount === 0).length, 12)
  assert.equal(result.cases.filter(x => x.action === 'copy-readonly' && x.requestCount === 1).length, 9)
  assert.equal(result.fixed.filter(x => x.route === '/admin/sys/config_button/execute').length, 3)
  const plain = result.fixed.filter(x => !x.url.includes('?')), children = result.fixed.filter(x => x.url.includes('?'))
  assert.ok(plain.length > children.length); assert.ok(children.length > 0)
  assert.ok(children.every(x => x.url.endsWith('?parentId=9007199254740995')))
})

/** 阴性样本刻意使用另一条合法形态地址，不能因为MVC里恰有动作就通过原页面合同。 */
test('跨表跨页、操作混淆和长ID数值化在路由核对前拒绝', () => {
  const file = 'pages/yzp/example-detail-42.vue'
  const request = { url: '/admin/auto/example/42/update?parentId=9007199254740995', method: 'POST', sendSessionId: true, data: { id: '9007199254740993' } }
  verifyRequest(request, file, 'update', '9007199254740995')
  for (const url of ['/admin/auto/other/42/update', '/admin/auto/example/43/update', '/admin/auto/example/42/add', '/admin/auto/example/42/update?parentId=9007199254740994', '/admin/auto/example/42/update?parentId=9007199254740995&projectId=8']) assert.throws(() => verifyRequest({ ...request, url }, file, 'update', '9007199254740995'))
  assert.throws(() => verifyRequest({ ...request, data: { id: 9007199254740993 } }, file, 'update', '9007199254740995'))
  assert.throws(() => verifyRequest({ ...request, method: 'GET' }, file, 'update', '9007199254740995'))
})

test('原后台账号初始化的确认、行标识和回执属于发起范围', async () => {
  const frontend = path.join(root, 'frontend/metarill_uni_admin')
  const { captureOriginalDetailContext } = await loadOriginalDetailSave(frontend)
  const { createListPageMixin } = await import(new URL('../../frontend/metarill_uni_admin/common/yzp_runtime/listPageRuntime.js', import.meta.url))
  const method = 'customerButtonHandler1696805746482847746'
  const id = '9007199254740993', nextId = '9007199254740995'
  for (const type of ['list', 'detail']) {
    const file = path.join(frontend, 'pages/yzp', 'yz_admin_type-' + type + '-1696799309006348290.vue')
    const requests = [], receipts = [], modals = []
    const component = definition(readFileSync(file, 'utf8').match(/<script>([\s\S]+?)<\/script>/)[1], parser, {
      uni: { getStorageSync: () => null, showModal: options => modals.push(options) },
      yzp: { request: options => requests.push(options), customButtonHandler: (...args) => receipts.push(args),
        captureOriginalDetailContext: page => captureOriginalDetailContext(page, () => '会话') }
    }, file)
    const page = { ...component.data(), ...createListPageMixin({}).methods, ...component.methods, id, entity: { id } }
    const item = { id }
    page[method](item)
    page.parent_id = '新父级'
    modals[0].success({ confirm: true })
    assert.equal(requests.length, 0, type + ' 旧确认不能发起请求')

    page[method](item)
    item.id = nextId
    modals[1].success({ confirm: true })
    modals[1].success({ confirm: true })
    assert.equal(requests.length, 1, type + ' 重复确认只发起一次')
    assert.equal(requests[0].data.entityId, id)
    assert.equal(requests[0].isCurrent(), true)
    requests[0].success({ code: 200 })
    assert.equal(receipts.length, 1)
    assert.equal(receipts[0][4](), true)
    if (type === 'list') assert.equal(receipts[0][5], id)
    if (type === 'list') page.menu_id = '新菜单'; else page.id = nextId
    assert.equal(requests[0].isCurrent(), false)
    requests[0].success({ code: 500 })
    assert.equal(receipts.length, 1, type + ' 迟到回执不得进入新页面')
  }
})

test('原列详情的旧操作菜单失效，先保存再执行采用新记录标识', async () => {
  const frontend = path.join(root, 'frontend/metarill_uni_admin')
  const file = path.join(frontend, 'pages/yzp/config_column-detail-6217715532627968.vue')
  const source = readFileSync(file, 'utf8').match(/<script>([\s\S]+?)<\/script>/)[1]
  const { captureOriginalDetailContext, resetOriginalDetailRequests, submitOriginalDetailSave } = await loadOriginalDetailSave(frontend)
  const requests = [], sheets = [], modals = [], receipts = []
  const getIdentity = () => '当前会话'
  const request = options => { requests.push(options); return {} }
  const component = definition(source, parser, {
    uni: { showModal: options => modals.push(options), showActionSheet: options => sheets.push(options) },
    yzp: { request, captureOriginalDetailContext: page => captureOriginalDetailContext(page, getIdentity),
      customButtonHandler: (...args) => receipts.push(args) }
  }, file)
  const page = { ...component.data(), ...component.methods, id: '', entity: { name: '样本' },
    customerButtonShow2040725488384864258: true, refreshSonsData() {}, emitDetailChange() {},
    saveEntity(successFunction) {
      submitOriginalDetailSave(this, { operation: 'add', url: '/add', successFunction },
        { request, filterPageWriteData: (_, __, data) => data, getIdentity, showMessage: assert.fail })
    }
  }
  page.showCustomerButtons()
  resetOriginalDetailRequests(page)
  sheets[0].success({ tapIndex: 0 })
  assert.equal(modals.length, 0)
  page.showCustomerButtons()
  sheets[1].success({ tapIndex: 0 })
  assert.match(modals[0].content, /清空视图控件明细配置/)
  modals[0].success({ confirm: true })
  const id = '9007199254740993'
  assert.equal(requests[0].url, '/add')
  requests[0].success({ code: 200, data: { id, name: '样本' } })
  requests[0].complete()
  assert.equal(requests[1].url, '/admin/sys/config_button/execute')
  assert.equal(requests[1].data.entityId, id)
  assert.equal(requests[1].isCurrent(), true)
  requests[1].success({ code: 200 })
  assert.equal(receipts.length, 1)
  resetOriginalDetailRequests(page)
  requests[1].success({ code: 500 })
  assert.equal(receipts.length, 1)
})
