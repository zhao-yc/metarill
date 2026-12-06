import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const [frontend, endpoint, field, mode, parentType] = process.argv.slice(2)
const multiple = mode === 'array'
const range = multiple ? field + 'Range' : 'checkitem__list'
const source = await readFile(join(frontend, 'pages/yzp/textrel_source-list-201.vue'), 'utf8')
const parent = parentType === 'int32' ? '2147483647' : '0007-Ab+字段&值#北% '
const nextParent = parentType === 'int32' ? '7' : '001'
const page = mountGenerated(source, { parent_id: parent, is_son_page: true }, {}, {
  runtimeDirectory: join(frontend, 'common/yzp_runtime')
})
const requests = () => page.requests.filter(request => request.options.url.endsWith('/' + endpoint))
const id = '9007199254740993'
const row = { id, value: id, name: '原候选', text: '原候选' }
const selection = multiple ? [id] : id

try {
  await page.flush()
  const first = requests().at(-1)
  assert(first, '已发布的来源父应发起候选请求')
  assert.equal(first.options.method, 'POST')
  assert.deepEqual(plain(first.options.data), { parentId: parent })
  page.respond(first, [row])
  assert.deepEqual(plain(page.state[range]), multiple ? [{ text: row.text, value: id }] : [row])
  page.state.filters[field] = selection
  page.state.filterList()
  assert.deepEqual(plain(page.pages().at(-1).options.data.filters[field]), selection)

  page.setProps({ parent_id: nextParent })
  await page.flush()
  assert.equal(page.state.filters[field], undefined, '换父后清除旧候选选择')
  assert.equal(first.aborted, true)
  page.respond(first, [row])
  assert.deepEqual(plain(page.state[range]), [])
  const second = requests().at(-1)
  assert.notEqual(second, first)
  assert.deepEqual(plain(second.options.data), { parentId: nextParent })
  const count = requests().length
  page.setProps({ parent_id: ' \t ' })
  await page.flush()
  assert.equal(requests().length, count, '空白父值不发送候选请求')
  assert.equal(second.aborted, true)
  page.respond(second, [row])
  assert.deepEqual(plain(page.state[range]), [])
} finally {
  page.app.unmount()
}
