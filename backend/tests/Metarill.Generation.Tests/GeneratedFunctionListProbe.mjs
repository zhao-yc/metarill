import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { mountGenerated, plain, useOriginalVisibility } from './GeneratedOriginalVueHarness.mjs'

const frontend = join(process.argv[2], 'frontend')
const global = process.argv[3] === 'global'
const businessText = ['logicalText', 'logicalGlobalText'].includes(process.argv[3])
const int32FormParent = ['int32-form-parent', 'int32-form-parent-layer-name'].includes(process.argv[3])
const int32Parent = int32FormParent || process.argv[3] === 'logicalGlobalInt32Business'
const businessParent = businessText || int32Parent || ['logicalIntegerBusiness', 'logicalGlobalIntegerBusiness'].includes(process.argv[3])
const label = ({
 derived: 'reviewCountryLabel',
 'name-rule-derived': 'reviewCountryLabel',
 'int32-form-parent-layer-name': 'reviewCountryName'
})[process.argv[3]] || 'reviewName'
const source = await readFile(join(frontend, 'pages/yzp/summary_form-detail-102.vue'), 'utf8')
assert.match(source, /<zxz-uni-data-select v-model='entity.reviewId'/)
const runtimeDirectory = join(frontend, 'common/yzp_runtime')
const form = mountGenerated(source, {}, {}, { runtimeDirectory })
const nameRule = process.argv[3]?.startsWith('name-rule') === true
if (nameRule) useOriginalVisibility(form, runtimeDirectory)
const [parentA, parentB] = businessText ? ['0007-Ab', '0008-aB'] :
 int32FormParent ? [2147483646, 2147483647] :
 int32Parent ? ['2147483646', '2147483647'] : ['9007199254742000', '9007199254742001']
const id = '9007199254740997'
const endpoint = '/admin/auto/summary_form/102/findNameIdReview39'
const pages = () => form.requests.filter(request => request.options.url === endpoint + '/page')
const row = (name) => ({ id, name, value: id, text: name })
try {
 await form.flush()
 form.state.openOriginalRemoteOptions('39')
 assert.equal(pages().length, 0)
 if (businessText) {
  form.state.entity.reviewCountryId = '  '
  await form.flush()
  form.state.openOriginalRemoteOptions('39')
  assert.equal(pages().length, 0)
 }
 // 只有规范且位于 INT 范围内的父值才能发起请求。
 if (int32Parent) {
  for (const invalid of [2147483648, '0007', '42\n']) {
   form.state.entity.reviewCountryId = invalid
   await form.flush()
   form.state.openOriginalRemoteOptions('39')
   assert.equal(pages().length, 0)
  }
 }
 form.state.entity.title = '第一次范围'
 form.state.entity.reviewCountryId = parentA
 await form.flush()
 form.state.openOriginalRemoteOptions('39')
 const previous = pages().at(-1)
 assert.ok(previous, '已发布的父级必须允许读取候选')
 assert.equal(previous.options.data.targetParentId, String(parentA))
 if (!global) assert.equal(previous.options.data.formParameters.summaryForm.title, '第一次范围')
 form.state.entity.title = '第二次范围'
 form.state.entity.reviewCountryId = parentB
 await form.flush()
 form.respond(previous, { records: [row('旧父级')], total: 1, pages: 1 })
 assert.deepEqual(plain(form.state.review_list), [])

 form.state.openOriginalRemoteOptions('39')
 let current = pages().at(-1)
 assert.equal(current.options.data.targetParentId, String(parentB))
 if (!global) assert.equal(current.options.data.formParameters.summaryForm.title, '第二次范围')
 if (businessParent) {
  form.state.searchOriginalRemoteOptions('39', '当前')
  await new Promise(resolve => setTimeout(resolve, 350))
  current = pages().at(-1)
  assert.equal(current.options.data.keyword, '当前')
  assert.equal(current.options.data.targetParentId, String(parentB))
 }
 form.respond(current, { records: [row('当前候选')], total: int32Parent ? 2 : 1, pages: int32Parent ? 2 : 1 })
 if (int32Parent) {
  form.state.moreOriginalRemoteOptions('39')
  const next = pages().at(-1)
  assert.notEqual(next, current)
  assert.equal(next.options.data.pageNo, 2)
  assert.equal(next.options.data.targetParentId, String(parentB))
  assert.equal(next.options.data.keyword, '当前')
  const nextId = '9007199254740998'
  form.respond(next, { records: [{ id: nextId, name: '下一页', value: nextId, text: '下一页' }], total: 2, pages: 2 })
  assert.deepEqual(plain(form.state.review_list).map(item => item.name), ['当前候选', '下一页'])
 }
 assert.equal(form.state.review_list[0].name, '当前候选')
 form.state.reviewIdDetailChange(form.state.review_list[0])
 assert.equal(form.state.entity.reviewId, id)
 assert.equal(form.state.entity[label], '当前候选')
 const selected = form.requests.findLast(request => request.options.url === endpoint + '/selected')
 assert.equal(selected.options.data.targetParentId, String(parentB))
 assert.deepEqual(plain(selected.options.data.selectedIds), [id])
 if (!global) assert.equal(selected.options.data.formParameters.summaryForm.title, '第二次范围')
 form.respond(selected, [row('当前候选')])
 if (nameRule) {
  await delay(330)
  await form.flush()
  assert.deepEqual(plain(form.state.visibleDetailGroups).map(group => group.key), ['selection'])
  assert.match(source, /name='reviewNotes' required/)
  assert.equal(form.state.customerButtonShow63, true)
  assert.equal(form.state.readOnlyCondition, false)
  form.state.reviewIdDetailChange(row('只读候选'))
  await form.flush()
  assert.equal(form.state.readOnlyCondition, true)
  assert.equal(form.state.customerButtonShow63, false)
  assert.deepEqual(plain(form.state.visibleDetailGroups), [])
  form.state.entity[label] = '当前候选'
  await form.flush()
 }

 form.state.customerButtonHandler63()
 form.dialogs.at(-1).success({ confirm: true })
 await form.flush()
 const command = form.requests.find(entry => entry.options.url === '/admin/sys/config_button/execute')
 assert.equal(command.options.data.entity.reviewId, id)
 if (int32Parent) assert.equal(command.options.data.entity.reviewCountryId, parentB)
 assert.equal(command.options.data.entity[label], '当前候选')
 assert.equal(form.writes().length, 0)
} finally {
 form.app.unmount()
}
