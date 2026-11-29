import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const [frontend, endpoint, mode] = process.argv.slice(2)
const runtimeDirectory = join(frontend, 'common/yzp_runtime')
const parent = '0007-Ab+字段&值#北% '
const nextParent = '0007-ab+字段&值#北% '
const selected = '9007199254740993'
const option = name => ({ id: selected, value: selected, name, text: name })
const scope = parentId => mode === 'shared' ? { parentId, targetParentId: parentId } : { parentId }
const bodyScope = data => Object.fromEntries(Object.entries(data).filter(([key]) =>
  key === 'parentId' || key === 'targetParentId'))
const calls = (view, action) => view.requests.filter(request => request.options.url.endsWith('/' + endpoint + '/' + action))
const read = kind => readFile(join(frontend, `pages/yzp/textrel_source-${kind}-201.vue`), 'utf8')

const list = mountGenerated(await read('list'), { parent_id: parent, is_son_page: true }, {}, { runtimeDirectory })
try {
  await list.flush()
  const firstSelected = calls(list, 'selected').at(-1)
  assert(firstSelected, '已发布文本父键允许回读原下拉默认选项')
  assert.deepEqual(plain(firstSelected.options.data), { ...scope(parent), selectedIds: [selected] })
  list.respond(firstSelected, [option('当前字典已选')])
  list.state.openOriginalRemoteOptions('700')
  const firstPage = calls(list, 'page').at(-1)
  assert(firstPage, '已发布文本父键允许加载下拉候选')
  assert.deepEqual(bodyScope(firstPage.options.data), scope(parent))

  list.setProps({ parent_id: nextParent })
  await list.flush()
  assert.equal(firstPage.aborted, true)
  list.respond(firstPage, { records: [option('旧父迟到')], pages: 1 })
  assert.deepEqual(plain(list.state.listitem_list), [])
  assert.equal(list.state.filters.listitemId, selected)
  const nextSelected = calls(list, 'selected').at(-1)
  assert.notEqual(nextSelected, firstSelected)
  assert.deepEqual(bodyScope(nextSelected.options.data), scope(nextParent))
  list.state.openOriginalRemoteOptions('700')
  assert.deepEqual(bodyScope(calls(list, 'page').at(-1).options.data), scope(nextParent))
  list.setProps({ parent_id: ' \t ' })
  await list.flush()
  const count = list.requests.length
  list.state.openOriginalRemoteOptions('700')
  assert.equal(list.requests.length, count, '纯空白父键不得读取候选')
} finally {
  list.app.unmount()
}

const detail = mountGenerated(await read('detail'), {}, { id: '', parent_id: parent }, { runtimeDirectory })
try {
  await detail.flush()
  detail.state.openOriginalRemoteOptions('700')
  const candidate = calls(detail, 'page').at(-1)
  assert(candidate, '原详情使用同一文本父键读取候选')
  assert.deepEqual(bodyScope(candidate.options.data), scope(parent))
} finally {
  detail.app.unmount()
}
