import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const frontend = join(process.argv[2], 'frontend')
const [control, mode] = process.argv[3].split('-')
const list = control === 'list'
const field = list ? 'reviewCountryLabel' : 'reviewName'
const source = await readFile(join(frontend, 'pages/yzp/summary_form-detail-102.vue'), 'utf8')
const form = mountGenerated(source, {}, {}, { runtimeDirectory: join(frontend, 'common/yzp_runtime') })
const parent = '9007199254742001'
const option = (id, name) => ({ id, value: id, name, text: name })
const candidate = option('9007199254741011', '候选客户')
const calls = ending => form.requests.filter(entry => entry.options.url.endsWith(ending))
const listPages = () => calls('/findNameIdCustomer24/page')
const selected = () => calls('/findNameIdCustomer24/selected')
const checkboxes = () => calls('/findNameIdApproved26')
const expected = name => ({ summaryForm: { [field]: name } })

// 用原弹窗确认或下拉 change 回填，业务联动完全由生成页面和包内运行时执行。
async function selectReview(id, name) {
 if (list) {
  form.state.openOriginalRemoteOptions('39')
  form.respond(calls('/findNameIdReview39/page').at(-1), { records: [option(id, name)], total: 1, pages: 1 })
  form.state.reviewDetailChange(option(id, name))
 } else {
  form.state.openSelect39()
  await form.flush()
  const target = form.targets.at(-1)
  assert.equal(target.parent_id, parent)
  target.confirm({ id, name })
 }
 await form.flush()
 assert.equal(form.state.entity[field], name)
}
// 发布同名输入后，候选和页面只读规则从当前详情读取它。
async function verifyDirectInput() {
 assert.ok(source.includes("v-model='entity." + field + "'"))
 await form.flush()
 form.state.entity[field] = '独立输入'
 await form.flush()
 form.state.openOriginalRemoteOptions('24')
 for (const request of [listPages().at(-1), checkboxes().at(-1)])
  assert.deepEqual(plain(request.options.data.formParameters), expected('独立输入'))
 assert.equal(form.state.readOnlyCondition, false)
 form.state.entity[field] = '锁定输入'
 await form.flush()
 assert.equal(form.state.readOnlyCondition, true)
}

async function verifySelection() {
 await form.flush()
 // 同页旧缓存里的名称不能让尚未选择的当前实例发请求。
 form.uni.setStorageSync(form.state.formParametersName, expected('旧名称'))
 form.state.openOriginalRemoteOptions('24')
 assert.equal(listPages().length, 0)
 assert.equal(checkboxes().length, 0)
 form.state.entity.reviewCountryId = parent
 await form.flush()

 await selectReview('9007199254740997', '甲名称')
 form.state.openOriginalRemoteOptions('24')
 const firstPage = listPages().at(-1)
 const firstCheckbox = checkboxes().at(-1)
 for (const request of [firstPage, firstCheckbox]) assert.deepEqual(plain(request.options.data.formParameters), expected('甲名称'))

 // 修改来源名称后，旧范围结果及带旧名称的已选回读全部失效。
 form.respond(firstPage, { records: [candidate], total: 1, pages: 1 })
 form.state.customerIdDetailChange(candidate)
 await form.flush()
 const firstSelected = selected().at(-1)
 assert.deepEqual(plain(firstSelected.options.data.formParameters), expected('甲名称'))
 await selectReview('9007199254740998', '乙名称')
 assert.equal(firstSelected.aborted, true)
 form.respond(firstSelected, [candidate])
 form.respond(firstCheckbox, [candidate])
 assert.deepEqual(plain(form.state.customer_list), [])
 assert.deepEqual(plain(form.state.approvedIdsList), [])
 assert.equal(form.state.entity.customerId, candidate.id)

 form.state.openOriginalRemoteOptions('24')
 for (const request of [listPages().at(-1), selected().at(-1), checkboxes().at(-1)])
  assert.deepEqual(plain(request.options.data.formParameters), expected('乙名称'))

 // 原清除动作会同时清空 ID 和名称，两个候选等待有效值。
 if (list) form.state.reviewDetailChange(null)
 else {
  const clear = node => node.props.onClick &&
   (node.text === '清除' || node.children.some(child => child.tag === '#text' && child.text === '清除'))
   ? node : node.children.map(clear).find(Boolean)
  const button = clear(form.tree)
  assert.ok(button)
  button.props.onClick()
 }
 await form.flush()
 assert.equal(form.state.entity[field], '')
 const pageCount = listPages().length, checkboxCount = checkboxes().length
 form.state.openOriginalRemoteOptions('24')
 assert.equal(listPages().length, pageCount)
 assert.equal(checkboxes().length, checkboxCount)
 assert.equal(form.state.entity.customerId, candidate.id)
}

try {
 if (mode === 'direct') await verifyDirectInput()
 else await verifySelection()
} finally {
 form.app.unmount()
}