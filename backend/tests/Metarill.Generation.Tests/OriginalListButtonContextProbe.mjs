import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const source = await readFile(process.argv[2], 'utf8')
const parentA = '9007199254740993'
const parentB = '9007199254740994'
const rowId = '9007199254741221'
const otherId = '9007199254741222'
const localActions = [], buttonReceipts = [], links = []
const page = mountGenerated(source, { parent_id: parentA, is_son_page: true }, {}, {
  project: { customerButtonHandlerpage: value => localActions.push(value) }
})
page.yzp.customButtonHandler = (...args) => buttonReceipts.push(args)
const requests = target => page.requests.filter(request => request.options.url.startsWith(target))
const confirm = () => page.dialogs.at(-1).success({ confirm: true })
const choose = (...rows) => { page.state.selectedList = rows }
const switchParent = async parent_id => {
  page.setProps({ parent_id })
  await page.flush()
}
const close = () => page.dialogs.at(-1).success({ confirm: false })
const oldWindow = globalThis.window
globalThis.window = { open: (...args) => links.push(args) }

try {
  choose({ id: rowId })
  page.state.customerButtonHandlerbatch()
  assert.equal(page.dialogs.at(-1).content, '确认这批记录？')
  await switchParent(parentB)
  confirm()
  assert.equal(requests('/admin/custom/confirm').length, 0, '切换父表后，旧批量确认不能请求新父表')

  const selected = { id: rowId, extra: { label: '确认前的内容' } }
  choose(selected)
  page.state.customerButtonHandlerbatch()
  selected.extra.label = '点击后的变化'
  choose({ id: otherId })
  confirm()
  confirm()
  assert.equal(requests('/admin/custom/confirm').length, 1, '同一批量提示只接受一次确认')
  const batch = requests('/admin/custom/confirm').at(-1)
  assert.equal(batch.options.url, '/admin/custom/confirm?parentId=' + parentB)
  assert.deepEqual(plain(batch.options.data), [{ id: rowId, extra: { label: '确认前的内容' } }])
  page.respond(batch, '批量执行成功')
  assert.equal(buttonReceipts.length, 1)
  assert.equal(buttonReceipts[0][4](), true)

  page.state.customerButtonHandlerrow({ id: rowId })
  confirm()
  confirm()
  assert.equal(requests('/admin/sys/config_button/execute').length, 1, '同一行内提示只接受一次确认')
  const direct = requests('/admin/sys/config_button/execute').at(-1)
  assert.equal(direct.options.url, '/admin/sys/config_button/execute?parentId=' + parentB)
  assert.equal(Object.hasOwn(direct.options.data, 'parentId'), false)
  page.respond(direct, { type: 'path', path: '/pages/custom/current' })
  assert.equal(buttonReceipts.at(-1)[5], rowId, '原生成行内回执用点击行标识补齐路径')

  const item = { id: rowId }
  page.state.customerButtonHandlerrow(item)
  assert.equal(page.dialogs.at(-1).content, '确认这条记录？')
  item.id = otherId
  confirm()
  const row = requests('/admin/sys/config_button/execute').at(-1)
  assert.equal(row.options.data.entityId, rowId)
  assert.equal(row.options.url, '/admin/sys/config_button/execute?parentId=' + parentB)
  await switchParent(parentA)
  assert.equal(row.options.isCurrent(), false)
  page.respond(row, { type: 'path', path: '/pages/custom/old' })
  assert.equal(buttonReceipts.length, 2, '旧行按钮回执不能触发刷新或跳转')

  page.state.customerButtonHandlerrow({ id: rowId })
  page.storage.sysParams = { yzProjectId: '101' }
  confirm()
  assert.equal(requests('/admin/sys/config_button/execute').length, 2, '项目存储已变化时直接废弃旧确认')

  page.state.customerButtonHandlerrow({ id: otherId })
  close()
  confirm()
  assert.equal(requests('/admin/sys/config_button/execute').length, 2)

  choose({ id: rowId })
  page.state.customerButtonHandlerbatch()
  const revokedBatch = page.dialogs.at(-1)
  page.state.customerButtonHandlerrow({ id: rowId })
  const revokedRow = page.dialogs.at(-1)
  page.setPermission(false)
  revokedBatch.success({ confirm: true })
  revokedRow.success({ confirm: true })
  assert.equal(requests('/admin/custom/confirm').length, 1, '批量按钮在确认时重新核对权限')
  assert.equal(requests('/admin/sys/config_button/execute').length, 2, '行按钮在确认时重新核对可见性')
  page.setPermission(true)

  page.state.customerButtonHandlerpage()
  confirm()
  assert.equal(page.navigations.at(-1).url, '/pages/custom/sample')
  const navigation = page.navigations.at(-1)
  await switchParent(parentB)
  navigation.success()
  assert.deepEqual(localActions, [], '旧站内导航回执不再执行原项目回调')
  page.state.customerButtonHandlerpage()
  confirm()
  const revokedNavigation = page.navigations.at(-1)
  page.setPermission(false)
  revokedNavigation.success()
  assert.equal(localActions.length, 0, '导航返回前撤权时终止项目回调')
  page.setPermission(true)
  page.state.customerButtonHandlerpage()
  confirm()
  page.navigations.at(-1).success()
  assert.equal(localActions.length, 1, '同一范围的站内导航继续执行原项目回调')

  page.state.customerButtonHandlerlink()
  await switchParent(parentA)
  confirm()
  assert.deepEqual(links, [], '换父表后旧确认不能打开链接')
  page.state.customerButtonHandlerlink()
  confirm()
  assert.deepEqual(links, [['https://example.test/action', '_blank']])
} finally {
  page.app.unmount()
  if (oldWindow === undefined) delete globalThis.window
  else globalThis.window = oldWindow
}
