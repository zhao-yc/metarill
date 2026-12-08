import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import { runInNewContext } from 'node:vm'

const read = relative => readFile(new URL(relative, import.meta.url), 'utf8')
async function localModule(relative) {
  return import('data:text/javascript;base64,' + Buffer.from(await read(relative)).toString('base64'))
}
const menus = await localModule('../common/menuWorkbench.js')
const columns = await localModule('../common/metadataWorkbenchPayload.js')
const root = '9007199254747993', project = '9007199254747994', admin = '9007199254747995'

/** 执行实际 Vue 选项及请求方法；仅替换页面宿主和网络。 */
async function view(relative, globals) {
  const source = await read(relative)
  const script = source.split('<script>')[1].split('</script>')[0]
  const options = runInNewContext(script.replace(/^\s*import\b[\s\S]*?\bfrom\s+(['"])[^\r\n]+?\1[ \t]*;?/gm, '').replace('export default', 'globalThis.options ='), globals) || globals.options
  const instance = { ...options.data(), ...options.methods }
  for (const [name, callback] of Object.entries(options.computed || {}))
    Object.defineProperty(instance, name, { get: callback.bind(instance) })
  return { instance, options }
}

test('原排序页只提交变化项，成功后刷新，身份变化拒绝旧草稿', async () => {
  const calls = [], events = [], errors = []
  let login = 'web-login-a', returns = 0
  const uni = { getStorageSync: key => key === 'loginStateId' ? login : null,
    $emit: (...args) => events.push(args), navigateBack() { returns++ } }
  const yzp = { request(options) { calls.push(options); return { abort() {} } },
    showErrorModal: message => errors.push(message), showSuccessToast() {} }
  const { instance: page, options } = await view('../pages/custom/config_columns_sort.vue', { ...menus, ...columns, uni, yzp })
  page.getOpenerEventChannel = () => ({ emit: (...args) => events.push(args) })
  options.onLoad.call(page, { first_menu_id: root, project_id: project, admin_type_id: admin })
  const query = `?id=${root}&projectId=${project}&adminTypeId=${admin}`
  assert.equal(calls[0].url, menus.MENU_SORT_API + query + '&action=list')
  const rows = [{ id: '9007199254747998', name: '目录下的页面', sortNo: null, parentName: '目录' },
    { id: '9007199254747999', name: '保持顺序', sortNo: 3 }]
  calls[0].success({ code: 200, data: rows })
  await new Promise(resolve => setImmediate(resolve))
  page.list[0].sortNo = '-2147483648'
  const first = page.save()
  assert.equal(calls[1].url, menus.MENU_SORT_API + query + '&action=save')
  assert.deepEqual(JSON.parse(JSON.stringify(calls[1].data)), [{ id: rows[0].id, previousSortNo: null, sortNo: '-2147483648' }])
  page.save()
  assert.equal(calls.length, 2)
  calls[1].success({ code: 500, msg: '排序号已变化' })
  await first
  assert.equal(returns, 0)
  assert.deepEqual(errors, ['排序号已变化'])
  const second = page.save()
  calls[2].success({ code: 200, data: { projectId: project, adminTypeId: admin } })
  await second
  assert.deepEqual(events, [['onChange'], ['onMenuConfigurationChanged', { projectId: project, adminTypeId: admin }]])
  assert.equal(returns, 1)
  login = 'web-login-b'
  await page.save()
  assert.equal(calls.length, 3)
  assert.match(errors.at(-1), /项目上下文已变化/)
})

test('菜单排序保存期间继续编辑，后续提交采用前一笔已写入的旧值', async () => {
  const calls = [], events = []
  let returns = 0
  const uni = { getStorageSync: key => key === 'loginStateId' ? 'web-login-a' : null,
    $emit: (...args) => events.push(args), navigateBack() { returns++ } }
  const yzp = { request(options) { calls.push(options); return { abort() {} } },
    showErrorModal: message => assert.fail(message), showSuccessToast() {} }
  const { instance: page, options } = await view('../pages/custom/config_columns_sort.vue', { ...menus, ...columns, uni, yzp })
  page.getOpenerEventChannel = () => ({ emit: (...args) => events.push(args) })
  options.onLoad.call(page, { first_menu_id: root, project_id: project, admin_type_id: admin })
  const firstId = '9007199254747998', secondId = '9007199254747999'
  calls[0].success({ code: 200, data: [{ id: firstId, name: '菜单一', sortNo: null },
    { id: secondId, name: '菜单二', sortNo: 3 }] })
  await new Promise(resolve => setImmediate(resolve))
  page.list[0].sortNo = '10'
  const first = page.save()
  page.list[0].sortNo = '20'
  page.list[1].sortNo = '30'
  calls[1].success({ code: 200, data: { projectId: project, adminTypeId: admin } })
  await first
  assert.equal(returns, 0)
  assert.equal(page.list[0].sortNo, '20')
  assert.equal(page.list[0].previousSortNo, 10)
  assert.equal(page.list[1].sortNo, '30')
  assert.equal(page.list[1].previousSortNo, 3)

  const second = page.save()
  assert.deepEqual(JSON.parse(JSON.stringify(calls[2].data)), [
    { id: firstId, previousSortNo: 10, sortNo: '20' },
    { id: secondId, previousSortNo: 3, sortNo: '30' }
  ])
  calls[2].success({ code: 200, data: { projectId: project, adminTypeId: admin } })
  await second
  assert.equal(returns, 1)
  assert.deepEqual(events.map(event => event[0]), ['onChange', 'onMenuConfigurationChanged', 'onChange', 'onMenuConfigurationChanged'])
})

test('工作台打开原菜单排序，返回更新快照并保留一级菜单输入', async () => {
  const calls = [], nav = []
  const { instance: panel } = await view('../components/yzp-menu-workbench/yzp-menu-workbench.vue', {
    ...menus, uni: { navigateTo: request => nav.push(request) }, yzp: {},
  })
  const snapshot = (name, revision) => ({ projectId: project, adminTypeId: admin, revision,
    canWrite: true, isV8: true, capabilities: { first: { update: true } },
    tree: [{ id: root, name, kind: 'DIRECTORY', sortNo: 10, parentId: null, children: [] }] })
  panel.projectId = project; panel.adminTypeId = admin; panel.loading = false; panel._loadVersion = 4
  panel.ensureIdentity = () => true; panel.persistDraft = () => {}
  panel.applySnapshot(snapshot('业务分组', '初始版本'), root)
  panel.draft.name = '未保存名称'
  panel._sortLane = { run: async query => {
    calls.push(query); return { current: true, data: { path: '/pages/custom/config_columns_sort?first_menu_id=' + root } }
  } }
  panel._snapshotLane = { run: async () => ({ current: true, data: snapshot('业务分组', '排序后版本') }) }
  assert.equal(panel.canSort, true)
  await panel.openMenuSort()
  assert.deepEqual(calls, [`?id=${root}&projectId=${project}&adminTypeId=${admin}`])
  assert.equal(nav[0].url, '/pages/custom/config_columns_sort?first_menu_id=' + root)
  await nav[0].events.onChange()
  assert.equal(panel.draft.name, '未保存名称')
  assert.equal(panel.snapshot.revision, '排序后版本')
  assert.equal(panel.staleDraft, false)
  panel._snapshotLane = { run: async () => ({ current: true, data: snapshot('别处已改名', '新版本') }) }
  await nav[0].events.onChange()
  assert.equal(panel.draft.name, '未保存名称')
  assert.equal(panel.staleDraft, true)
})
