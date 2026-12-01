import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated } from './GeneratedOriginalVueHarness.mjs'

const [root, targetPageId, label, wireValue] = process.argv.slice(2)
const runtimeDirectory = join(root, 'frontend/common/yzp_runtime')
const view = name => readFile(join(root, 'frontend/pages/yzp', name), 'utf8')
const candidateId = '9007199254740995'
const candidate = mountGenerated(await view('mt_single_page_label_party-list-' + targetPageId + '.vue'),
  { parent_id: '71' }, undefined, { runtimeDirectory })

try {
  await candidate.flush()
  candidate.state.refreshData()
  const request = candidate.pages().at(-1)
  const response = { code: 200, data: { records: [{ id: candidateId, shortName: JSON.parse(wireValue) }],
    total: 1, pages: 1 }, map: { selectionLabels: { [candidateId]: { shortName: label } } } }
  candidate.respondDecimalJson(request, JSON.stringify(response))
  await candidate.flush()
  const record = candidate.state.list[0]
  assert.notEqual(String(record.shortName), label)
  assert.deepEqual(Object.keys(record).sort(), ['id', 'shortName'])
  candidate.state.selectThis(record)
  const [, emitted] = candidate.events.find(([event]) => event === 'onPopSelect')
  assert.equal(emitted.id, candidateId)

  const detailId = '9007199254741001'
  const detail = mountGenerated(await view('mt_single_page_label_order-detail-104.vue'),
    {}, { id: detailId, parent_id: '71' }, { runtimeDirectory })
  try {
    detail.respond(detail.requests.find(item => item.options.url.includes('/detail/')),
      { id: detailId, name: '原记录', customerId: '101', customerName: '原名称' })
    await detail.flush()
    detail.state.openSelect15()
    await detail.flush()
    detail.targets.at(-1).confirm(emitted)
    await detail.flush()
    assert.equal(detail.state.entity.customerId, candidateId)
    assert.equal(detail.state.entity.customerName, label)
  } finally {
    detail.app.unmount()
  }
} finally {
  candidate.app.unmount()
}
