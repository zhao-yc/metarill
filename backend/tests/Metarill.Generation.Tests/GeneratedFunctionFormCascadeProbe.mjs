import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { createRequire } from 'node:module'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { mountGenerated, plain, useOriginalVisibility } from './GeneratedOriginalVueHarness.mjs'

const require = createRequire(new URL('../../../frontend/metarill_uni_admin/package.json', import.meta.url))
const Vue = require('vue')
const { parse } = require('@vue/compiler-sfc')
const frontend = join(process.argv[2], 'frontend')
const source = await readFile(join(frontend, 'pages/yzp/summary_form-detail-102.vue'), 'utf8')
const componentSource = await readFile(join(frontend, 'components/yzp-cascade-tree/yzp-cascade-tree.vue'), 'utf8')
const { descriptor, errors } = parse(componentSource)
assert.deepEqual(errors, [])
const calls = [], trees = []
const zypRequest = { request(options) { calls.push(options); return { abort() {} } } }
const cascade = new Function('yzp', descriptor.script.content.replace(/^import[^\n]*\n/gm, '').replace('export default', 'return'))(zypRequest)
cascade.render = Vue.compile(descriptor.template.content)
cascade.mounted = function () { trees.push(this) }
const Stub = { render() { return Vue.h('host', {}, this.$slots.default?.()) } }
const runtimeDirectory = join(frontend, 'common/yzp_runtime')
const form = mountGenerated(source, {}, {}, {
 runtimeDirectory,
 components: { 'yzp-cascade-tree': cascade, 'uni-icons': Stub, 'uni-load-more': Stub, 'scroll-view': Stub }
})
const crossText = process.argv[3] === 'crossText'
const int32Path = process.argv[3] === 'int32Path'
const nameRule = process.argv[3] === 'name-rule'
const candidateRule = process.argv[3] === 'candidate-rule'
if (nameRule) useOriginalVisibility(form, runtimeDirectory)
const tree = int32Path ? '101' : crossText || nameRule || candidateRule ? '9007199254740993' : process.argv[3] ?? '9007199254740993'
const lockedTree = '9007199254740999'
const country = int32Path ? '201' : crossText ? '001' : '9007199254740994'
const area = int32Path ? '301' : '9007199254740995'
const place = int32Path ? '2147483647' : crossText ? 'Ab-A' : '9007199254740996'
const country2 = int32Path ? '202' : crossText ? '1' : '9007199254740997'
const area2 = int32Path ? '302' : '9007199254740998'
const answered = new Set()
const listCalls = part => form.requests.filter(entry => entry.options.url.endsWith('/findNameIdCustomer24/' + part))
const checkboxCalls = () => form.requests.filter(entry => entry.options.url.endsWith('/findNameIdApproved26'))
const customer = { id: '9007199254741011', value: '9007199254741011', name: '当前客户', text: '当前客户' }
const scopedParams = (countryId, areaName) => ({ summaryForm: { countryId, areaName, treeNodeName: '原树叶' } })
let oldSelected, oldCheckbox

/** 只应答固定原接口。路径、全字段交接和共享变更运行原组件。 */
async function pump() {
 for (let i = 0; i < 10; i++) {
  for (const call of calls.filter(request => !answered.has(request))) {
   answered.add(call)
   assert.equal(call.method, 'POST')
   if (call.url.endsWith('/cascadeTreePath27')) {
    const id = call.data.leafId
    assert.ok(id === tree || nameRule && id === lockedTree)
    const name = id === lockedTree ? '只读树叶' : '原树叶'
    call.success({ code: 200, data: { path: [{ id, name }], displayText: name } })
   } else if (call.url.endsWith('/cascadeTreeOptions27')) {
    call.success({ code: 200, data: [{ id: tree, name: '原树叶', hasChildren: false }] })
   } else {
    assert.match(call.url, /\/cascadeTree(Options|Path)(28|29)$/)
    const rows = call.data.levelKey === 'country' ? [{ id: country, name: '甲国' }, { id: country2, name: '乙国' }]
     : call.data.levelKey === 'area' ? [{ id: area, name: '甲区' }, { id: area2, name: '乙区' }]
     : [{ id: place, name: '甲城' }]
    call.success({ code: 200, data: rows })
   }
   call.complete?.({})
  }
  await form.flush()
 }
}

let failure
try {
 await form.flush()
 await pump()
 const self = trees.find(item => item.leafIdProperty === 'treeNodeId')
 const short = trees.find(item => item.leafIdProperty === 'areaId')
 const long = trees.find(item => item.leafIdProperty === 'placeId')
 assert.ok(self && short && long)
 if (candidateRule) {
  // 同页旧参数不能替代当前实例尚未选择的级联层位。
  form.uni.setStorageSync(form.state.formParametersName, scopedParams('1', '旧地区'))
  form.state.openOriginalRemoteOptions('24')
  await form.flush()
  assert.equal(listCalls('page').length, 0)
  assert.equal(checkboxCalls().length, 0)
 }
 if (nameRule) {
  await delay(330)
  await form.flush()
  assert.equal(form.state.readOnlyCondition, false)
  assert.equal(form.state.customerButtonShow63, false)
  assert.deepEqual(plain(form.state.visibleDetailGroups), [])
 }
 self.handleInput()
 await pump()
 assert.ok(calls.some(call => call.url.endsWith('/cascadeTreePath27')))
 assert.equal(self.displayText, '原树叶')
 self.activeLevelIndex = 0
 self.handleOptionSelect({ id: tree, name: '原树叶', hasChildren: false }, 0)
 await pump()
 long.handleInput()
 await pump()
 long.activeLevelIndex = 0
 long.handleOptionSelect({ id: country, name: '甲国' }, 0)
 await pump()
 long.activeLevelIndex = 1
 long.handleOptionSelect({ id: area, name: '甲区' }, 0)
 await pump()
 long.activeLevelIndex = 2
 long.handleOptionSelect({ id: place, name: '甲城' }, 0)
 await pump()
 assert.equal(form.state.entity.placeId, place)
 assert.equal(short.internalValue.areaId, area)
 if (candidateRule) {
  form.state.openOriginalRemoteOptions('24')
  const page = listCalls('page').at(-1)
  oldCheckbox = checkboxCalls().at(-1)
  assert.deepEqual(plain(page.options.data.formParameters), scopedParams(country, '甲区'))
  assert.deepEqual(plain(oldCheckbox.options.data.formParameters), scopedParams(country, '甲区'))
  form.respond(page, { records: [customer], total: 1, pages: 1 })
  form.state.customerIdDetailChange(customer)
  await form.flush()
  oldSelected = listCalls('selected').at(-1)
  assert.deepEqual(plain(oldSelected.options.data.formParameters), scopedParams(country, '甲区'))
 }
 if (nameRule) {
  assert.deepEqual(plain(form.state.visibleDetailGroups).map(group => group.key), ['place'])
  assert.match(source, /name='placeNotes' required/)
  assert.equal(form.state.customerButtonShow63, true)
 }
 if (crossText || int32Path) {
  assert.ok(calls.some(call => call.data.selectedPath?.countryId === country))
  form.state.customerButtonHandler63()
  form.dialogs.at(-1).success({ confirm: true })
  await form.flush()
  const initial = form.requests.find(entry => entry.options.url === '/admin/sys/config_button/execute')
  assert.equal(plain(initial.options.data.entity).countryId, country)
  assert.equal(plain(initial.options.data.entity).placeId, place)
 }
 short.activeLevelIndex = 0
 short.handleOptionSelect({ id: country2, name: '乙国' }, 1)
 await pump()
 assert.equal(form.state.entity.countryId, country2)
 assert.equal(form.state.entity.areaId, '')
 assert.equal(form.state.entity.placeId, '')
 assert.equal(form.state.entity.placeName, '')
 if (candidateRule) {
  const previousList = listCalls('page').length, previousCheckbox = checkboxCalls().length
  form.state.openOriginalRemoteOptions('24')
  assert.equal(listCalls('page').length, previousList)
  assert.equal(checkboxCalls().length, previousCheckbox)
  assert.equal(oldSelected.aborted, true)
  form.respond(oldCheckbox, [customer])
  form.respond(oldSelected, [customer])
  await form.flush()
  assert.deepEqual(plain(form.state.customer_list), [])
  assert.deepEqual(plain(form.state.approvedIdsList), [])
  assert.equal(form.state.entity.customerId, customer.id)
 }
 if (nameRule) {
  assert.equal(form.state.customerButtonShow63, false)
  assert.deepEqual(plain(form.state.visibleDetailGroups), [])
 }
 short.activeLevelIndex = 1
 short.handleOptionSelect({ id: area2, name: '乙区' }, 1)
 await pump()
 assert.equal(long.internalValue.areaId, area2)
 if (candidateRule) {
  form.state.openOriginalRemoteOptions('24')
  const page = listCalls('page').at(-1), selected = listCalls('selected').at(-1), checkbox = checkboxCalls().at(-1)
  for (const next of [page, selected, checkbox])
   assert.deepEqual(plain(next.options.data.formParameters), scopedParams(country2, '乙区'))
  form.respond(page, { records: [customer], total: 1, pages: 1 })
  form.respond(selected, [customer])
  form.respond(checkbox, [customer])
  await form.flush()
  assert.equal(form.state.approvedIdsList[0].id, customer.id)
 }
 if (nameRule) assert.equal(form.state.customerButtonShow63, true)

 form.state.customerButtonHandler63()
 form.dialogs.at(-1).success({ confirm: true })
 await form.flush()
 const execute = form.requests.filter(entry => entry.options.url === '/admin/sys/config_button/execute').at(-1)
 assert.ok(execute)
 const entity = plain(execute.options.data.entity)
 assert.equal(entity.treeNodeId, tree)
 assert.equal(entity.treeNodeName, '原树叶')
 assert.equal(entity.countryId, country2)
 assert.equal(entity.areaId, area2)
 assert.equal(entity.areaName, '乙区')
 assert.equal(entity.placeId, '')
 assert.equal(form.writes().length, 0)
 if (nameRule) {
  // 当前页面接收的原叶名和跨表 ID 同时满足条件，此时进入只读并收起可写按钮。
  self.activeLevelIndex = 0
  self.handleOptionSelect({ id: lockedTree, name: '只读树叶', hasChildren: false }, 0)
  await pump()
  assert.equal(form.state.entity.treeNodeName, '只读树叶')
  assert.equal(form.state.readOnlyCondition, true)
  assert.equal(form.state.customerButtonShow63, false)
 }
} catch (error) {
 failure = error
 throw error
} finally {
 try { form.app.unmount() } catch (error) { if (!failure) throw error }
}
