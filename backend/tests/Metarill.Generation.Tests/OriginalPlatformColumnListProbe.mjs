import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const source = await readFile(new URL('../../../frontend/metarill_uni_admin/pages/yzp/config_column-list-6217715532627968.vue', import.meta.url), 'utf8')
assert.match(source, /@click='initExport'>导出/)

const parentA = '9007199254740993'
const parentB = '9007199254740994'
const menuEvents = 'updateMenuCount'
const options = { globalData: { readOnly: false, environment: { base_url: 'http://localhost/api' } } }
const page = mountGenerated(source, { parent_id: parentA, is_son_page: true }, { isShowCount: true }, options)
const exports = () => page.requests.filter(request => request.options.url.endsWith('/initExport'))
const finish = (request, response) => {
  request.options.success(response)
  request.options.complete?.(response)
}
const rows = (id, name) => ({ code: 200, data: { records: [{ id, name }], pages: 1, total: 1 }, map: { statistics: {} } })
const event = name => {
  for (const listener of page.subscriptions.get(name) || []) listener()
}
let mounted = true

try {
  assert.equal(page.pages()[0].options.data.parentId, parentA)
  finish(page.pages()[0], rows('1', '原父级字段'))
  await page.flush()
  assert.deepEqual(plain(page.state.list), [{ id: '1', name: '原父级字段' }])
  assert(page.events.some(([name]) => name === menuEvents), '原计数事件仍在列表成功后发出')

  page.state.refreshData()
  const lateList = page.pages().at(-1)
  page.state.initExport()
  const lateExport = exports().at(-1)
  assert.equal(lateExport.options.data.parentId, parentA)

  page.setProps({ parent_id: parentB })
  await page.flush()
  finish(lateExport, { code: 200, data: 'late-ticket' })
  assert.deepEqual(page.navigations, [], '切换父记录后，旧字段导出回执不能触发下载')
  finish(lateList, rows('2', '迟到的原父级字段'))
  assert.deepEqual(plain(page.state.list), [], '新父表不能回显旧父表字段')
  assert(lateList.aborted, '换父后原列表查询应取消')

  const currentList = page.pages().at(-1)
  assert.equal(currentList.options.data.parentId, parentB)
  finish(currentList, rows('3', '新父表字段'))
  await page.flush()
  assert.deepEqual(plain(page.state.list), [{ id: '3', name: '新父表字段' }])

  page.state.filters.name = '显示名称'
  page.state.initExport()
  const currentExport = exports().at(-1)
  assert.equal(currentExport.options.data.parentId, parentB)
  assert.equal(currentExport.options.data.filters.name, '显示名称')
  finish(currentExport, { code: 200, data: 'current-ticket' })
  assert.deepEqual(page.navigations, ['http://localhost/api/admin/sys/export/export?exportId=current-ticket'])

  page.state.initExport()
  const projectExport = exports().at(-1)
  page.storage.sysParams = { yzProjectId: '102' }
  assert.equal(projectExport.options.isCurrent(), false, '项目存储已变化时无需等到项目事件才拦截回执')
  finish(projectExport, { code: 200, data: 'old-project-ticket' })
  assert.equal(page.navigations.length, 1)
  event('onChangeProject')

  page.state.initExport()
  const expiredExport = exports().at(-1)
  page.storage.loginStateId = ''
  event('onLogout')
  assert.deepEqual(plain(page.state.list), [], '退出清除当前字段查询结果')
  assert.equal(expiredExport.options.isCurrent(), false)
  finish(expiredExport, { code: 500, msg: '过期的错误回执' })
  assert.deepEqual(page.dialogs, [])

  page.storage.loginStateId = '新会话'
  page.storage.sysParams = { yzProjectId: '101' }
  event('onLogin')
  assert.equal(page.pages().at(-1).options.data.parentId, parentB)
  assert.notEqual(page.pages().at(-1), currentList)

  page.setProps({ parent_id: '' })
  await page.flush()
  const requestCount = page.requests.length
  page.state.initExport()
  assert.equal(page.requests.length, requestCount, '空父表不能发出导出请求')
  assert.deepEqual(plain(page.state.list), [])
  page.setProps({ parent_id: parentB })
  await page.flush()

  page.state.initExport()
  const unmountedExport = exports().at(-1)
  page.app.unmount()
  mounted = false
  finish(unmountedExport, { code: 200, data: 'unmounted-ticket' })
  assert.equal(page.navigations.length, 1, '离开配置页后的回执不能下载')
} finally {
  if (mounted) page.app.unmount()
}
