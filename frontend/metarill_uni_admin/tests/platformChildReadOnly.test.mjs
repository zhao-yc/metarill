import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import { mountGenerated } from '../../../backend/tests/Metarill.Generation.Tests/GeneratedOriginalVueHarness.mjs'

const pages = [
  ['config_page', '1868973685063311361'],
  ['config_index_column', '2076977554350190593'],
  ['config_button', '2123324900609867777'],
  ['config_column', '6217715532627968'],
  ['config_page_column', '6218036784398336'],
  ['yz_manager_devices_project', '6220608155484160'],
  ['config_button', '7097193256583168']
]
const parentId = '9007199254740993'
const childId = '9007199254741001'

// 通过保留版实际子列表进入详情，使用真实 onLoad 与只读计算属性。
for (const [table, pageId] of pages) {
  test(`${table} ${pageId} 新页面继承父级只读并可重新从可写入口进入`, async () => {
    const page = kind => readFile(new URL(`../pages/yzp/${table}-${kind}-${pageId}.vue`, import.meta.url), 'utf8')
    const [listSource, detailSource] = await Promise.all([page('list'), page('detail')])
    const list = mountGenerated(listSource, {
      parent_id: parentId, parent_page_sn: '101', is_son_page: true, child_page_open_type: 1,
      parentReadOnlyCondition: true
    })
    let detail
    try {
      list.state.toDetail(childId)
      const params = new URL('https://example.test' + list.navigations.at(-1).url).searchParams
      assert.equal(params.get('parent_id'), parentId)
      assert.equal(params.get('parentReadOnly'), '1')
      detail = mountGenerated(detailSource, {}, Object.fromEntries(params), {
        components: { ButtonVisibleRuleEditor: { render: () => null } }
      })
      await detail.flush()
      assert.equal(detail.state.routeReadOnly, true)
      assert.equal(detail.state.readOnlyCondition, true)
      assert.equal(detail.state.id, childId)

      list.setProps({parentReadOnlyCondition: false})
      await list.flush()
      list.state.toDetail(childId)
      const writable = new URL('https://example.test' + list.navigations.at(-1).url).searchParams
      assert.equal(writable.has('parentReadOnly'), false)
      detail.options.onLoad.call(detail.state, Object.fromEntries(writable))
      await detail.flush()
      assert.equal(detail.state.routeReadOnly, false)
    } finally {
      detail?.app.unmount()
      list.app.unmount()
    }
  })
}

const fixedCandidates = [
  { table: 'yz_role_permission', pageId: '2063264600601714690',
    endpoint: 'findNameIdConfigSecondMenu2063264600681406465',
    list: 'config_second_menu_list', entity: { configSecondMenuId: '801', configSecondMenuName: '原菜单' } },
  { table: 'yz_manager', pageId: '6031906822946816',
    endpoint: 'findNameIdYzRole1692528723801219073',
    list: 'yzRoleIdsList', entity: { yzRoleIds: ['801'], yzRoleNames: ['原角色'] } },
  { table: 'yz_project', pageId: '6186303424888832',
    endpoint: 'findNameIdYzYzpVersion1669606903854936065',
    list: 'yz_yzp_version_list', entity: { yzYzpVersionId: '801', yzYzpVersionName: '原版本' } }
]

for (const { table, pageId, endpoint, list, entity } of fixedCandidates) {
  test(`${table} 保留版详情恢复编辑后补载固定候选并隔离迟到响应`, async () => {
    const source = await readFile(new URL(`../pages/yzp/${table}-detail-${pageId}.vue`, import.meta.url), 'utf8')
    const detail = mountGenerated(source, {
      is_props: true, props_id: childId, props_parent_id: parentId,
      props_parent_page_sn: '101', parentReadOnlyCondition: true
    })
    const url = `/admin/auto/${table}/${pageId}`
    const candidateRequests = () => detail.requests.filter(({ options }) => options.url === `${url}/${endpoint}`)
    const detailRequests = () => detail.requests.filter(({ options }) => options.url.startsWith(`${url}/detail/`))
    try {
      await detail.flush()
      assert.equal(detail.state.readOnlyCondition, true)
      assert.equal(detailRequests().length, 1)
      detail.respond(detailRequests()[0], { id: childId, ...entity })
      await detail.flush()
      assert.equal(candidateRequests().length, 0)

      detail.setProps({ parentReadOnlyCondition: false })
      await detail.flush()
      assert.equal(candidateRequests().length, 1)
      const pending = candidateRequests()[0]
      assert.equal(pending.options.method, 'POST')
      assert.equal(pending.options.sendSessionId, true)

      detail.setProps({ parentReadOnlyCondition: true })
      await detail.flush()
      pending.options.success({ code: 500, msg: '已失效的错误' })
      assert.equal(detail.dialogs.length, 0)
      assert.deepEqual(detail.state[list], [])

      detail.storage[detail.state.formParametersName] = { currentValue: '当前草稿' }
      detail.setProps({ parentReadOnlyCondition: false })
      await detail.flush()
      assert.equal(candidateRequests().length, 2)
      const current = candidateRequests()[1]
      assert.deepEqual(current.options.data, { formParameters: { currentValue: '当前草稿' } })
      detail.respond(current, [{ id: '801', name: '当前候选' }])
      detail.respond(pending, [{ id: '802', name: '已失效的候选' }])
      assert.deepEqual(detail.state[list], [{ id: '801', name: '当前候选' }])
      for (const [key, value] of Object.entries(entity)) assert.deepEqual(detail.state.entity[key], value)
      if (table === 'yz_manager') assert.deepEqual(detail.state.yzRoleIdsSelectAll, [1])
      assert.equal(detailRequests().length, 1)
    } finally {
      detail.app.unmount()
    }
  })
}

test('保留版详情解除只读时等待记录回读，会话和记录切换后丢弃旧候选', async () => {
  const { table, pageId, endpoint, list, entity } = fixedCandidates[0]
  const source = await readFile(new URL(`../pages/yzp/${table}-detail-${pageId}.vue`, import.meta.url), 'utf8')
  const detail = mountGenerated(source, {
    is_props: true, props_id: childId, props_parent_id: parentId,
    props_parent_page_sn: '101', parentReadOnlyCondition: true
  })
  const candidates = () => detail.requests.filter(({ options }) => options.url.endsWith('/' + endpoint))
  const records = () => detail.requests.filter(({ options }) => options.url.includes('/detail/'))
  try {
    detail.setProps({ parentReadOnlyCondition: false })
    await detail.flush()
    assert.equal(candidates().length, 0)
    detail.respond(records()[0], { id: childId, ...entity })
    await detail.flush()
    assert.equal(candidates().length, 1)

    const old = candidates()[0]
    detail.storage.loginStateId = '第二个测试会话'
    detail.respond(old, [{ id: '802', name: '旧会话的候选' }])
    assert.deepEqual(detail.state[list], [])

    const nextId = '9007199254741002'
    detail.state.initPage({ id: nextId, parent_id: '9007199254740994', parent_page_sn: '101' })
    detail.respond(records()[1], { id: nextId, ...entity })
    await detail.flush()
    assert.equal(candidates().length, 2)
    detail.respond(candidates()[1], [{ id: '803', name: '新记录的候选' }])
    detail.respond(old, [{ id: '802', name: '旧记录的候选' }])
    assert.deepEqual(detail.state[list], [{ id: '803', name: '新记录的候选' }])
    assert.equal(detail.state.entity.id, nextId)
  } finally {
    detail.app.unmount()
  }
})

const copyOptionsPath = '/admin/auto/copy_table/1762697476680257537/findNameId'

async function mountCopyTable(route = {}) {
  const source = await readFile(new URL('../pages/yzp/copy_table-detail-1762697476680257537.vue', import.meta.url), 'utf8')
  return mountGenerated(source, {}, route)
}

test('原复制表从只读恢复后读取两个项目及当前源表，旧权限期间的回执失效', async () => {
  const form = await mountCopyTable({ parentReadOnly: '1' })
  const options = () => form.requests.filter(({ options }) => options.url.startsWith(copyOptionsPath))
  try {
    await form.flush()
    assert.equal(form.state.readOnlyCondition, true)
    assert.equal(options().length, 0)
    form.state.routeReadOnly = false
    await form.flush()
    assert.equal(options().length, 2)
    const firstProjectOptions = options()[0]
    form.state.fromYzProjectIdDetailChange({ id: parentId, name: '原源项目' })
    await form.flush()
    assert.equal(options().length, 3)
    const firstTables = options()[2]
    assert.equal(firstTables.options.data.formParameters.copyTable.fromYzProjectId, parentId)

    form.setPermission(false)
    await form.flush()
    firstProjectOptions.options.success({ code: 500, msg: '失效的提示' })
    assert.equal(form.dialogs.length, 0)
    form.setPermission(true)
    await form.flush()
    assert.equal(options().length, 6)
    const tables = options()[5]
    assert.equal(tables.options.data.formParameters.copyTable.fromYzProjectId, parentId)
    form.respond(tables, [{ id: childId, name: '当前源表' }])
    form.respond(firstTables, [{ id: '9007199254741002', name: '失效的旧候选' }])
    assert.deepEqual(form.state.from_config_table_list, [{ id: childId, name: '当前源表' }])
    assert.equal(form.state.entity.fromYzProjectId, parentId)
    assert.equal(form.state.entity.fromYzProjectName, '原源项目')
    assert.equal(form.requests.some(({ options }) => options.url.includes('/detail/')), false)
  } finally {
    form.app.unmount()
  }
})

test('原复制表源表候选跟随源项目，目标项目改变不使源项目请求失效', async () => {
  const form = await mountCopyTable()
  const tables = () => form.requests.filter(({ options }) => options.url.startsWith(copyOptionsPath + 'FromConfigTable'))
  try {
    form.state.fromYzProjectIdDetailChange({ id: parentId, name: '源项目甲' })
    await form.flush()
    assert.equal(tables().length, 1)
    const first = tables()[0]

    form.state.fromYzProjectIdDetailChange({ id: '9007199254740995', name: '源项目乙' })
    form.respond(first, [{ id: childId, name: '甲项目的迟到结果' }])
    assert.deepEqual(form.state.from_config_table_list, [])
    await form.flush()
    assert.equal(tables().length, 2)
    const second = tables()[1]
    assert.equal(second.options.data.formParameters.copyTable.fromYzProjectId, '9007199254740995')

    form.state.toYzProjectIdDetailChange({ id: '9007199254740996', name: '目标项目' })
    await form.flush()
    assert.equal(tables().length, 2)
    form.respond(second, [{ id: '9007199254741002', name: '乙项目的表' }])
    assert.deepEqual(form.state.from_config_table_list, [{ id: '9007199254741002', name: '乙项目的表' }])
    form.state.fromYzProjectIdDetailChange(null)
    await form.flush()
    assert.equal(tables().length, 2)
    assert.deepEqual(form.state.from_config_table_list, [])
  } finally {
    form.app.unmount()
  }
})
