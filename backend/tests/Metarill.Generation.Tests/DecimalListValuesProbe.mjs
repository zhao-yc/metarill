import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const source = await readFile(join(process.argv[2], 'frontend/pages/yzp/customer-list-101.vue'), 'utf8')
const page = mountGenerated(source)
try {
  const request = page.pages().at(-1)
  page.respondDecimalJson(request, '{"code":200,"data":{"records":[{"id":"1","amount":12345678901234567890.12345678,"fee":1.25,"price":null,"nested":{"fee":2}}],"pages":2,"total":2},"map":{"statistics":{"amount":{"currentPage":12345678901234567890.12345678,"total":12345678901234567890.12345679}}}}')
  await page.flush()
  const { id, amount, fee, price, nested } = plain(page.state.list[0])
  assert.deepEqual({ id, amount, fee, price, nested }, { id: '1', amount: '12345678901234567890.12345678', fee: 1.25, price: null, nested: { fee: 2 } })
  assert.deepEqual(plain(request.options.decimalResponse), {
    shape: 'page', fields: { amount: false, fee: false, price: false }, sums: ['amount']
  })
  assert.deepEqual(plain(page.state.statistics.amount), {
    currentPage: '12345678901234567890.12345678', total: '12345678901234567890.12345679'
  })
  assert(page.text().includes('12345678901234567890.12345678'))
  assert(page.text().includes('12345678901234567890.12345679'))

  page.state.$deviceInfo.is_pc = false
  page.state.loadNextPage()
  const next = page.pages().at(-1)
  assert.equal(next.options.data.pageNo, 2)
  page.respondDecimalJson(next, '{"code":200,"data":{"records":[{"id":"2","amount":9007199254740993.51}],"pages":2,"total":2},"map":{"statistics":{"amount":{"currentPage":9007199254740993.51,"total":0}}}}')
  assert.deepEqual(plain(page.state.list).map(row => row.amount), ['12345678901234567890.12345678', '9007199254740993.51'])
  assert.deepEqual(plain(page.state.statistics.amount), { currentPage: '9007199254740993.51', total: 0 })
} finally {
  page.app.unmount()
}

const selectionSource = await readFile(join(process.argv[2], 'selection/frontend/pages/yzp/customer-list-101.vue'), 'utf8')
const selection = mountGenerated(selectionSource, { selectedIds: ['1'] })
try {
  const readSelected = () => selection.requests.filter(request => request.options.url.endsWith('/selection/selected')).at(-1)
  const request = readSelected()
  assert.deepEqual(plain(request.options.decimalResponse), { shape: 'selection', fields: { amount: false, fee: false, price: false } })
  selection.respondDecimalJson(request, '{"code":200,"data":[{"id":"1","amount":12345678901234567890.12345678,"fee":"9007199254740993.500"}]}')
  await selection.flush()
  assert.deepEqual(plain(selection.state.selectedRows[0]), { id: '1', amount: '12345678901234567890.12345678', fee: '9007199254740993.500' })
  selection.state.sureSelect()
  const confirm = readSelected()
  assert.notEqual(confirm, request)
  selection.respondDecimalJson(confirm, '{"code":200,"data":[{"id":"1","amount":12345678901234567890.12345679}]}')
  const event = selection.events.find(([name]) => name === 'onPopSelect')
  assert.deepEqual(plain(event[1]), [{ id: '1', amount: '12345678901234567890.12345679' }])
} finally {
  selection.app.unmount()
}
