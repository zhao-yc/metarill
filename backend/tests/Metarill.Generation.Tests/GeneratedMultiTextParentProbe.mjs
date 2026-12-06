import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { pathToFileURL } from 'node:url'

const directory = process.argv[2]
const { isInt32ParentKey, isTextParentKey } = await import(pathToFileURL(join(directory, 'common/yzp_runtime/listPageRuntime.js')))
const runtime = await readFile(join(directory, 'common/yzp_runtime/multiSelectFieldMixin.js'), 'utf8')
const detail = await readFile(join(directory, 'pages/yzp/textrel_source-detail-201.vue'), 'utf8')
const call = detail.match(/createMultiSelectFieldMixin\(\[[^\n]+?\]\s*,\s*\["multiitemIds"\]\)/)?.[0]
assert.ok(call, '生成页必须显式声明使用文本父键的字段')

const messages = []
const uni = { showModal: ({content}) => messages.push(content) }
const mixin = new Function('uni', 'isTextParentKey', 'isInt32ParentKey', `${runtime.replace(/^import .*$/m, '').replace('export function', 'function')}\nreturn ${call}`)(uni, isTextParentKey, isInt32ParentKey)
const selectedId = '9007199254740997'
let opened = 0
const view = Object.assign(mixin.data(), mixin.methods, {
 _alive: true, readOnlyCondition: false, parentId: '001', id: '100', changes: {},
 entity: { multiitemIds: [selectedId] },
 currentIdentity: () => 'demo-user',
 change(field, value) { this.entity[field] = value },
 $nextTick: callback => callback(),
 $refs: { selectPageDialog704: { open: () => { opened++ }, close() {} } }
})
view.openMultiSelection('multiitemIds')
assert.equal(view.multiTargetParent('multiitemIds'), '001')
assert.equal(opened, 1)
assert.deepEqual(messages, [])
view.parentId = '1'
view.receiveMultiSelection('multiitemIds', [{id: '42', name: '旧父候选'}])
assert.deepEqual(view.entity.multiitemIds, [selectedId])
view.parentId = '  '
view.openMultiSelection('multiitemIds')
assert.equal(opened, 1)
assert.equal(messages.length, 1)
view.parentId = '\u00a0'
view.openMultiSelection('multiitemIds')
assert.equal(view.multiTargetParent('multiitemIds'), '\u00a0')
assert.equal(opened, 2)
view.parentId = '\u001c '
view.openMultiSelection('multiitemIds')
assert.equal(opened, 2)

const list = await readFile(join(directory, 'pages/yzp/textrel_source-list-201.vue'), 'utf8')
const definitions = Array.from(list.matchAll(/loadOriginalArrayCheckboxOptions\(\s*(\{[^\r\n]+?\})\s*\)/g), match => JSON.parse(match[1]))
const definition = definitions.find(candidate => candidate.field === 'checkitemIds' && candidate.textParent === true)
assert.ok(definition, '复选筛选候选必须沿已发布文本父加载')
const listRuntime = await readFile(join(directory, 'common/yzp_runtime/originalListOptionsMixin.js'), 'utf8')
const listMixin = new Function('isTextParentKey', `${listRuntime.replace(/^import .*$/gm, '').replace('export function', 'function')}\nreturn createOriginalListOptionsMixin()`)(isTextParentKey)
const requests = []
const search = { parent_id: '\u202f', originalOptionRequest: request => requests.push(request) }
listMixin.methods.loadOriginalArrayCheckboxOptions.call(search, definition)
assert.deepEqual(requests.pop()?.data, { parentId: '\u202f' })
search.parent_id = '\u001c '
listMixin.methods.loadOriginalArrayCheckboxOptions.call(search, definition)
assert.equal(requests.length, 0)
search.parent_id = '001'
listMixin.methods.loadOriginalArrayCheckboxOptions.call(search, definition)
assert.deepEqual(requests[0].data, { parentId: '001' })
search.parent_id = '1'
listMixin.methods.loadOriginalArrayCheckboxOptions.call(search, definition)
assert.deepEqual(requests[1].data, { parentId: '1' })

if (process.argv[3] === 'sparse') {
 const selection = Array.from(list.matchAll(/loadOriginalSelectionCheckboxOptions\(\s*(\{[^\r\n]+?\})\s*,/g), match => JSON.parse(match[1]))
  .find(candidate => candidate.field === 'multiitemIds' && candidate.textParent === true)
 assert.ok(selection, '原多选项筛选沿已发布文本父加载目标页面')
 listMixin.methods.loadOriginalSelectionCheckboxOptions.call(search, selection, '\u2007')
 assert.equal(requests.pop()?.data.parentId, '\u2007')
 listMixin.methods.loadOriginalSelectionCheckboxOptions.call(search, selection, '\u001c ')
 assert.equal(requests.length, 2)
 listMixin.methods.loadOriginalSelectionCheckboxOptions.call(search, selection, '001')
 assert.equal(requests[2].data.parentId, '001')
 listMixin.methods.loadOriginalSelectionCheckboxOptions.call(search, selection, '1')
 assert.equal(requests[3].data.parentId, '1')

 if (process.argv[4] === 'defaults') {
  const { mountGenerated, plain } = await import('./GeneratedOriginalVueHarness.mjs')
  const page = mountGenerated(list, { parent_id: '001', is_son_page: true }, {}, {
   runtimeDirectory: join(directory, 'common/yzp_runtime')
  })
  try {
   await page.flush()
   const initial = page.pages().find(request => request.options.url.endsWith('/textrel_source/201/page'))
   assert.ok(initial, '挂载原列表后必须发送首次查询')
   assert.equal(initial.options.data.parentId, '001')
   const expected = {
    multiitemIds: ['9007199254740993', '9223372036854775807'],
    checkitemIds: ['9007199254740995', '9007199254740997']
   }
   for (const [field, ids] of Object.entries(expected)) {
    assert.deepEqual(plain(initial.options.data.filters[field]), ids, `首次查询必须逐项提交 ${field} 默认值`)
    assert.deepEqual(plain(page.state.filters[field]), ids)
   }
   const selectionRequest = page.pages().find(request => request.options.url.endsWith(`${selection.url}/page`))
   const checkboxRequest = page.requests.find(request => request.options.url.endsWith(definition.url))
   assert.ok(selectionRequest, '原多选必须按发布页加载候选')
   assert.ok(checkboxRequest, '数据库复选必须按已发布端点加载候选')
   assert.equal(selectionRequest.options.data.parentId, '001')
   assert.equal(checkboxRequest.options.data.parentId, '001')
   const records = expected.multiitemIds.map((id, index) => ({ id, [selection.nameField]: `候选${index + 1}` }))
   page.respond(selectionRequest, { records, total: 2, current: 1, size: 1000, pages: 1 })
   if (selection.textNames) {
    const labels = page.requests.find(request => request.options.url.endsWith(`${selection.url}/selection/selected`))
    assert.ok(labels)
    assert.deepEqual(plain(labels.options.data.selectedIds), expected.multiitemIds)
    page.respond(labels, records)
   }
   page.respond(checkboxRequest, expected.checkitemIds.map((id, index) => ({ id, value: id, text: `复选${index + 1}` })))
   await page.flush()
   for (const [field, ids] of Object.entries(expected)) {
    const selected = page.state[`${field}Range`].filter(option => page.state.filters[field].includes(option.value))
    assert.deepEqual(selected.map(option => option.value), ids, `原选项必须匹配 ${field} 默认值`)
   }
  } finally {
   page.app.unmount()
  }
 }
}
