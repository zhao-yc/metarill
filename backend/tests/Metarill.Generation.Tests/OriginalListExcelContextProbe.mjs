import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated } from './GeneratedOriginalVueHarness.mjs'

const [pagePath, root, mode] = process.argv.slice(2)
const source = await readFile(pagePath, 'utf8')
assert(source.includes("@click='initImport'>导入"))
assert(source.includes("@click='initExport'>导出"))
const firstParent = '9007199254740993'
const secondParent = '9007199254740994'
const page = mountGenerated(source, { parent_id: firstParent, is_son_page: true }, {}, {
  globalData: { readOnly: false, environment: { base_url: 'http://localhost/api' } }
})
const chooser = []
page.yzp.chooseImportFile = (...args) => chooser.push(args)
// 使用实际的导入成功确认方法，避免夹具掩盖确认回调里的换页问题。
const runtime = await readFile(join(root, 'frontend/metarill_uni_admin/common/yzp_runtime/yzp-runtime.js'), 'utf8')
const successMethod = runtime.slice(runtime.indexOf('\n\timportSuccessAction('), runtime.indexOf('\n\tchooseImportFile('))
page.yzp.importSuccessAction = new Function('uni', `return ({${successMethod}}).importSuccessAction`)(page.uni)
const requests = suffix => page.requests.filter(request => request.options.url.endsWith(suffix))
const rows = [{ 记录名: '当前父级的记录' }]
let mounted = true

async function switchParent(parent_id) {
  page.setProps({ parent_id })
  await page.flush()
}

try {
  await page.flush()
  page.state.initImport()
  await switchParent(secondParent)
  chooser.shift()[0](rows)
  assert.equal(requests('/importDatas101').length, 0, '切到另一父级后，旧文件回调不能提交')

  page.state.initImport()
  await switchParent(firstParent)
  await switchParent(secondParent)
  chooser.shift()[0](rows)
  assert.equal(requests('/importDatas101').length, 0, '离开再返回后，旧选择已经失效')

  page.state.initImport()
  page.storage.sysParams = { yzProjectId: '101' }
  chooser.shift()[0](rows)
  assert.equal(requests('/importDatas101').length, 0, '实际项目已变时，无需等待切换事件即可阻止旧文件提交')

  page.state.initImport()
  const selection = chooser.shift()
  assert.equal(selection[4], mode === 'custom')
  assert.equal(selection[5], mode === 'standard')
  assert.equal(selection[6](), true)
  selection[0](rows, parentId => JSON.stringify({ parentId, requestJson: rows }))
  const [imported] = requests('/importDatas101')
  assert.ok(imported)
  assert.deepEqual(JSON.parse(imported.options.data), { parentId: secondParent, requestJson: rows })
  page.respond(imported, '1 条记录')
  const receipt = page.dialogs.at(-1)
  assert.equal(receipt.title, '导入成功')
  await switchParent(firstParent)
  const reads = page.pages().length
  receipt.success({ confirm: true })
  assert.equal(page.pages().length, reads, '旧导入回执不能刷新另一父级')

  page.state.initImport()
  chooser.shift()[0](rows)
  const pending = requests('/importDatas101').at(-1)
  assert.deepEqual(pending.options.data, { parentId: firstParent, requestJson: rows })
  await switchParent(secondParent)
  const dialogs = page.dialogs.length
  page.respond(pending, '旧结果')
  assert.equal(page.dialogs.length, dialogs, '旧父级的导入回执不会弹到新父级')

  page.state.initExport()
  const firstExport = requests('/initExport').at(-1)
  assert.equal(firstExport.options.data.parentId, secondParent)
  page.storage.loginStateId = '新会话'
  page.respond(firstExport, '旧范围')
  assert.deepEqual(page.navigations, [], '切换身份后不会打开旧导出回执')

  page.state.initExport()
  const secondExport = requests('/initExport').at(-1)
  page.respond(secondExport, 'current-ticket')
  assert.deepEqual(page.navigations, ['http://localhost/api/admin/sys/export/export?exportId=current-ticket'])

  page.state.initImport()
  const closingSelection = chooser.shift()
  page.options.onUnload?.call(page.state)
  page.app.unmount()
  mounted = false
  closingSelection[0](rows)
  assert.equal(requests('/importDatas101').length, 2, '卸载后的旧选择不会提交')
} finally {
  if (mounted) page.app.unmount()
}
