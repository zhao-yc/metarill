import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const frontend = join(process.argv[2], 'frontend')
const source = await readFile(join(frontend, 'pages/yzp/relation_source-list-201.vue'), 'utf8')
for (const key of ['billingMonth', 'eventTime', 'priority', 'referenceNo', 'isActive', 'targetIds', 'amountCheckbox', 'rankFilter', 'amountSingleCheckbox']) {
  assert(source.includes(`multiple v-model='filters.${key}' :localdata='${key}Range'`))
}
assert(!source.includes('billingMonthMonthFilterChange'))
assert(!source.includes('this.filters.targetNames='))
assert(source.includes("v-model='filters.blankPlain'"))

const page = mountGenerated(source, { parent_id: '71', is_son_page: true }, {}, {
  runtimeDirectory: join(frontend, 'common/yzp_runtime')
})
try {
  await page.flush()
  assert.deepEqual(plain(page.state.targetIdsRange), [], '关系配置明细不能变成候选标签')
  assert.deepEqual(plain(page.state.isActiveRange).map(option => option.value), [0, 1])
  assert.deepEqual(plain(page.state.isArchivedRange).map(option => option.value), [1, 0])
  assert.deepEqual(plain(page.state.enabledFlagRange).map(option => option.value), ['0', '1'])
  assert.deepEqual(plain(page.state.constantPriorityRange).map(option => option.value), [2, 1])
  assert.deepEqual(plain(page.state.rankFilterRange).map(option => option.value), [-1200, 2147483647])
  assert.deepEqual(plain(page.state.amountOptionRange).map(option => option.value), ['9007199254740993.5', '9007199254740993.51'])
  assert.deepEqual(plain(page.state.amountDropdownRange).map(option => option.value), ['-9007199254740993.5', '-9007199254740993.51'])
  assert.deepEqual(plain(page.state.amountCheckboxRange).map(option => option.value), ['9007199254740993.5', '9007199254740993.51'])
  assert.deepEqual(plain(page.state.blankRatioRange).map(option => option.value), [1.5, 2.75])
  assert.deepEqual(plain(page.state.blankBooleanRange).map(option => option.value), [0, 1])
  assert.deepEqual(plain(page.state.blankPriorityRange).map(option => option.value), [1, 2])
  assert.deepEqual(plain(page.state.blankCodeRange).map(option => option.value), ['001', '010'])
  assert.equal(page.state.literalCodeRange[0].value, ' 001 ')
  assert.equal(page.state.hardSpaceCodeRange[0].value, '\u00a0')
  assert.deepEqual(plain(page.state.doubleOptionsRange).map(option => option.value), [-1.25e-12, Number.MAX_VALUE])
  assert.deepEqual(plain(page.state.doubleDropdownRange).map(option => option.value), [-1.25e-12, Number.MAX_VALUE])
  assert(source.includes("v-model='filters.verifiedFlag' :localdata='$checkboxRange'"))
  assert(source.includes("v-model='filters.approvedFlag' :localdata='$checkboxRange'"))
  const sourcePages = () => page.requests.filter(request => request.options.url.endsWith("/relation_source/201/page"))
  const initial = sourcePages().at(-1)
  const selected = {
    targetIds: process.argv[3] === 'nonredundant' ? ['1', '9007199254740993'] : ['["1","9007199254740993"]'],
    billingMonth: ['2026-10'],
    eventTime: ['2026-10-20 09:30:00', '2026-10-20 17:15:00'],
    priority: [2],
    referenceNo: ['9007199254740993'],
    isActive: [process.argv[3] === 'nonredundant' ? 1 : 0],
    isArchived: 0,
    enabledFlag: '0',
    verifiedFlag: process.argv[3] === 'nonredundant' ? 1 : 0,
    approvedFlag: 1,
    constantPriority: 2,
    constantReference: '9007199254740993',
    exactAmount: '12345678901234567890.12345678',
    amountOption: '9007199254740993.5',
    amountDropdown: '-9007199254740993.51',
    amountCheckbox: ['9007199254740993.5', '9007199254740993.51'],
    amountSingleCheckbox: ['9007199254740993.51'],
    rankFilter: [-1200, 2147483647],
    literalCode: [' 001 '],
    hardSpaceCode: ['\u00a0'],
    doubleOptions: [-1.25e-12, Number.MAX_VALUE],
    doubleDropdown: -1.25e-12,
    doubleInput: '+1.250e-12',
    standardFlags: [1, 0],
    constantFlags: [1, 0],
    overrideFlags: [false, '1'],
    plainStringFlags: ['0', '1'],
    wideReferences: ['9007199254740993', '9007199254740994', '-9223372036854775808', '9223372036854775807'],
    wideInput: '+09007199254740993',
    textChoices: ['处理中', ' 甲|乙 '],
    literalBrackets: ['["A"]'],
    overrideTextChoices: ['A%', ' 复核 '],
    emptyTextChoices: [],
    bracketCode: ['[7]'],
    legacyBracketText: ['[暂存'],
    legacyUnlistedArray: ['["旧值","A"]'],
    eventDays: ['2026-10-20', '2026-10-19'],
    eventMoments: ['2026-10-20 09:30:00.123456', '2026-10-21 10:15:00'],
    billingMonthChoices: ['2026-10', '2026-11'],
    clockChoices: ['08:05:00.000001', '17:30'],
    durationChoices: ['-02:30:00', '26:01:00.123456']
  }
  assert.deepEqual(page.state.wideReferencesRange.map(option => option.value), selected.wideReferences)
  for (const key of ['standardFlags', 'constantFlags', 'overrideFlags', 'plainStringFlags',
    'textChoices', 'literalBrackets', 'overrideTextChoices', 'bracketCode', 'eventDays', 'eventMoments',
    'billingMonthChoices', 'clockChoices', 'durationChoices']) {
    const candidates = page.state[key + 'Range'].map(option => option.value)
    assert.ok(selected[key].every(value => candidates.includes(value)), `默认值应匹配 ${key} 的候选类型`)
  }
  assert.deepEqual(plain(page.state.filters), selected)
  assert.deepEqual(plain(initial.options.data.filters), selected)
  assert.equal(initial.options.data.parentId, '71')
  page.respond(initial, { records: [], total: 0, pages: 0 })

  page.state.resetFilter()
  await page.flush()
  assert.deepEqual(plain(page.state.filters), {})
  page.state.filterList()
  await page.flush()
  const cleared = sourcePages().at(-1)
  assert.notEqual(cleared, initial)
  assert.deepEqual(plain(cleared.options.data.filters), {})
  assert.deepEqual(plain(initial.options.data.filters), selected)
  page.respond(cleared, { records: [], total: 0, pages: 0 })

  page.state.filters.amountOption = page.state.amountOptionRange[1].value
  page.state.filters.amountDropdown = page.state.amountDropdownRange[0].value
  page.state.filters.amountCheckbox = page.state.amountCheckboxRange.map(option => option.value)
  page.state.filterList()
  await page.flush()
  assert.deepEqual(plain(sourcePages().at(-1).options.data.filters), {
    amountOption: '9007199254740993.51',
    amountDropdown: '-9007199254740993.5',
    amountCheckbox: ['9007199254740993.5', '9007199254740993.51']
  })
} finally {
  page.app.unmount()
}
