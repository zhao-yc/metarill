import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import { mountGenerated } from '../../../backend/tests/Metarill.Generation.Tests/GeneratedOriginalVueHarness.mjs'
import { syncOriginalIndexDetails, syncReadOnlyIndexDeleteFlag } from '../scripts/sync-original-index-detail-capabilities.mjs'

const pages = [
  'config_index-detail-2076977531071803393.vue',
  'config_index_column-detail-2076977554350190593.vue'
]

test('两个索引详情的删除开关与当前平台元数据一致', async () => {
  const root = fileURLToPath(new URL('../../..', import.meta.url))
  assert.equal(await syncOriginalIndexDetails(root, { check: true }), 0)
})

const renderedText = node => node.tag === '#comment' ? '' : node.text + node.children.map(renderedText).join('')

for (const filename of pages) {
  test(filename + ' 同步只读开关前后保存与删除始终隐藏', async () => {
    const current = await readFile(new URL('../pages/yzp/' + filename, import.meta.url), 'utf8')
    const old = current.replace(/\b(page_is_delete\s*:\s*)false\b/, '$1true')
    assert.notEqual(old, current)
    assert.equal(syncReadOnlyIndexDeleteFlag(old), current)
    assert.equal(syncReadOnlyIndexDeleteFlag(current), current)
    assert.throws(() => syncReadOnlyIndexDeleteFlag(current.replace(/\b(page_is_update\s*:\s*)false\b/, '$1true')), /只读/)

    for (const source of [old, current]) {
      const detail = mountGenerated(source, { parentReadOnlyCondition: false },
        { id: '9007199254741001', parent_id: '9007199254740993', parent_page_sn: '101' })
      try {
        await detail.flush()
        assert.equal(detail.state.readOnlyCondition, true)
        assert.match(renderedText(detail.tree), /关闭/)
        assert.doesNotMatch(renderedText(detail.tree), /保存|删除/)
        detail.state.deleteEntity()
        assert.equal(detail.dialogs.length, 0)
        assert.ok(detail.requests.every(request => request.options.method !== 'DELETE'))
      } finally {
        detail.app.unmount()
      }
    }
  })
}
