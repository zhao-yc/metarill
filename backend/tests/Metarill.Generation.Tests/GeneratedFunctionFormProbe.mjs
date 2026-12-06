import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { mountGenerated, plain, useOriginalVisibility } from './GeneratedOriginalVueHarness.mjs'

const frontend = join(process.argv[2], 'frontend')
const source = await readFile(join(frontend, 'pages/yzp/summary_form-detail-102.vue'), 'utf8')
const require = createRequire(new URL('../../../frontend/metarill_uni_admin/package.json', import.meta.url))
const Vue = require('vue')
const { parse } = require('@vue/compiler-sfc')
const checkboxSource = await readFile(join(frontend, 'uni_modules/uni-data-checkbox/components/uni-data-checkbox/uni-data-checkbox.vue'), 'utf8')
const { descriptor, errors } = parse(checkboxSource)
assert.deepEqual(errors, [])
const checkbox = new Function('uniCloud', descriptor.script.content.replace('export default', 'return'))({ mixinDatacom: { props: { collection: String } } })
const boxes = []
checkbox.mounted = function () { boxes.push(this) }
checkbox.render = Vue.compile(descriptor.template.content, {
 isCustomElement: tag => ['view', 'text', 'checkbox', 'checkbox-group', 'radio', 'radio-group', 'label'].includes(tag)
})
const app = mountGenerated(source, {}, {}, {
 runtimeDirectory: join(frontend, 'common/yzp_runtime'),
 components: { 'uni-data-checkbox': checkbox, 'uni-load-more': { render() { return Vue.h('loading') } } }
})
const ids = ['9007199254740993', '9007199254740994']
const names = ['客户甲', '客户乙']
const nameRule = process.argv[3] === 'name-rule'
const notesPresent = node => node.props.name === 'derivedNotes' || node.children.some(notesPresent)
if (nameRule) useOriginalVisibility(app, join(frontend, 'common/yzp_runtime'))
const textParent = process.argv[3] === 'text-parent'
const int32Parent = process.argv[3] === 'int32-parent'
const businessParent = textParent || int32Parent || process.argv[3] === 'business-parent'
const parents = int32Parent ? [2147483647, 2147483646] : textParent ? ['\u00a0', '\u202f'] :
 businessParent ? ['9007199254742000', '9007199254742001'] : ids

let failure
try {
 await app.flush()
 assert.equal(app.state.readOnlyCondition, false)
 const checkboxRequests = () => app.requests.filter(entry => entry.options.url.endsWith('/findNameIdApproved26'))
 const firstRequest = checkboxRequests().at(-1)
 assert.deepEqual(plain(firstRequest.options.data.formParameters), { summaryForm: { title: '业务汇总' } })
 app.state.entity.title = '新条件'
 await app.flush()
 const filteredRequest = checkboxRequests().at(-1)
 assert.notEqual(firstRequest, filteredRequest)
 assert.deepEqual(plain(filteredRequest.options.data.formParameters), { summaryForm: { title: '新条件' } })
 const candidates = ids.map((id, index) => ({ id, value: id, name: names[index], text: names[index] }))
 app.respond(firstRequest, [{ id: '7', value: '7', name: '旧条件', text: '旧条件' }])
 assert.deepEqual(plain(app.state.approvedIdsList), [])
 app.respond(filteredRequest, candidates)
 await app.flush()
 const all = boxes.find(box => box.localdata[0]?.text === '全选')
 const items = boxes.find(box => box.localdata[0]?.value === ids[0])
 assert.ok(all && items)
 all.change({ detail: { value: ['1'] } })
 await app.flush()
 assert.deepEqual(plain(app.state.entity.approvedIds), ids)
 assert.deepEqual(plain(app.state.entity.approvedNames), names)
 items.change({ detail: { value: [ids[1]] } })
 await app.flush()
 assert.deepEqual(plain(app.state.approvedIdsSelectAll), [])
 assert.deepEqual(plain(app.state.entity.approvedNames), [names[1]])
 if (nameRule) {
  // 等待原详情模板完成初始渲染后启用字段显隐。
  await delay(330)
  await app.flush()
  assert.equal(app.state.loadEntitySuccess, true)
  assert.equal(app.state.customerButtonShow63, false, '尚未选客户时按钮隐藏')
  assert.equal(notesPresent(app.tree), false, '名称不足时原字段隐藏')
 }

 // 独立父字段只使用旧 parentId。旧请求迟到时不能把新范围的候选覆盖回去。
 const scopedRequests = () => app.requests.filter(entry => entry.options.url.endsWith('/findNameIdScoped38'))
 assert.equal(scopedRequests().length, 0)
 app.state.entity.reviewCountryId = int32Parent ? 2147483648 : textParent ? '\u001c ' : '0007'
 await app.flush()
 assert.equal(scopedRequests().length, 0)
 app.state.entity.reviewCountryId = parents[0]
 await app.flush()
 const oldScope = scopedRequests().at(-1)
 assert.ok(oldScope, '有效父键应加载原数据库复选候选')
 assert.equal(oldScope.options.data.parentId, String(parents[0]))
 assert.equal(Object.hasOwn(oldScope.options.data, 'targetParentId'), false)
 app.state.entity.reviewCountryId = parents[1]
 await app.flush()
 const newScope = scopedRequests().at(-1)
 assert.equal(scopedRequests().length, 2)
 assert.equal(newScope.options.data.parentId, String(parents[1]))
 assert.deepEqual(plain(newScope.options.data.formParameters), { summaryForm: { title: '新条件' } })
 app.respond(newScope, [candidates[1]])
 app.respond(oldScope, [candidates[0]])
 await app.flush()
 assert.deepEqual(plain(app.state.scopedIdsList), [candidates[1]])
 const scopedItems = boxes.find(box => box.localdata[0]?.value === ids[1] && box !== items)
 assert.ok(scopedItems)
 scopedItems.change({ detail: { value: [ids[1]] } })
 await app.flush()
 app.state.entity.reviewCountryId = ''
 await app.flush()
 assert.equal(scopedRequests().length, 2)
 assert.deepEqual(plain(app.state.scopedIdsList), [])
 assert.deepEqual(plain(app.state.entity.scopedIds), [ids[1]])
 const label = ['scopedNames', 'scopedCountryLabels', 'scopedCountryNames']
  .find(name => source.includes('readonlyDisplayText(entity.' + name + ')'))
 assert.ok(label)
 const scopedNames = app.state.entity[label]
 assert.deepEqual(plain(scopedNames), [names[1]])

 app.state.openSelect25()
 await app.flush()
 app.targets.at(-1).confirm(ids.map((id, index) => ({ id, name: names[index] })))
 await app.flush()
 assert.deepEqual(plain(app.state.entity.customerIds), ids)
 assert.deepEqual(plain(app.state.entity.customerNames), names)
 if (nameRule) {
  assert.equal(app.state.customerButtonShow63, true)
  assert.equal(notesPresent(app.tree), true)
  all.change({ detail: { value: ['1'] } })
  await app.flush()
  assert.equal(app.state.customerButtonShow63, false, '复选名称数量变化会收起按钮')
  items.change({ detail: { value: [ids[1]] } })
  await app.flush()
  assert.equal(app.state.customerButtonShow63, true)
  app.state.openSelect25()
  await app.flush()
  app.targets.at(-1).confirm([...ids.map((id, index) => ({ id, name: names[index] })), { id: '7', name: '客户丙' }])
  await app.flush()
  assert.equal(app.state.readOnlyCondition, true, '实际名称数量满足条件后进入只读')
  app.state.entity.customerIds = ids
  app.state.entity.customerNames = names
  await app.flush()
  assert.equal(app.state.readOnlyCondition, false)
 }

 app.state.openSelect25()
 await app.flush()
 assert.deepEqual(plain(app.targets.at(-1).selectedIds), ids)
 assert.deepEqual(plain(app.targets.at(-1).selectedNames), names)
 app.targets.at(-1).cancel()

 if (businessParent) {
  app.state.entity.reviewCountryId = parents[1]
  await app.flush()
 }
 app.state.customerButtonHandler63()
 app.dialogs.at(-1).success({ confirm: true })
 app.dialogs.at(-1).success({ confirm: true })
 await app.flush()
 const request = app.requests.find(entry => entry.options.url === '/admin/sys/config_button/execute')
 assert.ok(request)
 assert.deepEqual(plain(request.options.data.entity.customerIds), ids)
 assert.deepEqual(plain(request.options.data.entity.customerNames), names)
 assert.deepEqual(plain(request.options.data.entity.approvedIds), [ids[1]])
 assert.deepEqual(plain(request.options.data.entity.approvedNames), [names[1]])
 if (businessParent) {
  assert.equal(request.options.data.entity.reviewCountryId, parents[1])
  assert.deepEqual(plain(request.options.data.entity.scopedIds), [ids[1]])
  assert.deepEqual(plain(request.options.data.entity[label]), [names[1]])
 }
 assert.equal(app.validations(), 1)
 assert.equal(app.writes().length, 0)

 // 原 uni-forms 在开始校验时读取字段副本。校验途中改变必填值，旧结果不能放行业务请求。
 const buttonCalls = () => app.requests.filter(entry => entry.options.url === '/admin/sys/config_button/execute')
 const validations = []
 app.state.$refs.entityForm.validate = () => new Promise((resolve, reject) => {
  validations.push({ title: app.state.entity.title, resolve, reject })
 })
 const confirmButton = async () => {
  app.state.customerButtonHandler63()
  app.dialogs.at(-1).success({ confirm: true })
  await app.flush()
 }
 app.state.entity.title = '校验开始时有效'
 await confirmButton()
 assert.equal(validations.at(-1).title, '校验开始时有效')
 app.state.entity.title = ''
 validations.at(-1).resolve({})
 await app.flush()
 assert.equal(buttonCalls().length, 1, '不能把校验期间清空的必填值交给业务按钮')
 assert.equal(validations.length, 2)
 assert.equal(validations.at(-1).title, '')
 app.state.entity.title = '修正后的名称'
 validations.at(-1).reject([{ key: 'title' }])
 await app.flush()
 assert.equal(validations.length, 3)
 assert.equal(validations.at(-1).title, '修正后的名称')
 validations.at(-1).resolve({})
 await app.flush()
 assert.equal(buttonCalls().length, 2)
 assert.equal(buttonCalls().at(-1).options.data.entity.title, '修正后的名称')
 assert.equal(app.writes().length, 0)

 // 两次确认等待同一表单校验时，只允许一个业务动作。
 const start = validations.length
 await confirmButton()
 await confirmButton()
 validations[start].resolve({})
 await app.flush()
 validations[start + 1]?.resolve({})
 await app.flush()
 assert.equal(buttonCalls().length, 3)
 assert.equal(validations.length, start + 1)
} catch (error) {
 failure = error
 throw error
} finally {
 try { app.app.unmount() } catch (error) { if (!failure) throw error }
}
