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
