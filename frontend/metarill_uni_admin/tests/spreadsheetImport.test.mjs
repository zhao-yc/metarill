import test from 'node:test'
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import vm from 'node:vm'
import * as XLSX from 'xlsx'
import * as relationRuntime from '../common/yzp_runtime/relationReadValues.js'
import * as precision from '../common/yzp_runtime/spreadsheetDecimalImport.js'

const source = await readFile(new URL('../common/yzp_runtime/yzp-runtime.js', import.meta.url), 'utf8')
const rules = await readFile(new URL('../common/yzp_runtime/buttonVisibleRule.js', import.meta.url), 'utf8')
const decimalFormValue = new Function(rules.replace(/^import .*$/m, '').replace(/^export\s*\{[\s\S]*?\}\s*$/m, '') + ';return decimalFormValue')()

/** 使用升级后的真实 SheetJS，模拟浏览器选文件/读取事件并执行原共享导入方法。 */
function chooseImportFile(binary, extension, decimalHeaders = [], integerHeaders = [], preserveAllNumbers = false, rejectDuplicateHeaders = false) {
 const selections = [], bodies = [], errors = [], choices = [], modals = []
 const context = { ...relationRuntime, ...precision, decimalFormValue, XLSX, Blob, console: { error: (...args) => errors.push(args) },
  FileReader: class {
   readAsBinaryString(blob) { assert.ok(blob instanceof Blob); this.onload({ target: { result: binary } }) }
  },
  uni: {
   chooseFile: options => { choices.push(options); options.success({ tempFiles: [{ path: '模拟浏览器文件', name: '导入.' + extension }] }) },
   showModal: options => modals.push(options)
  } }
 vm.runInNewContext(source.slice(source.indexOf('const TAB_BAR_PAGES')).replace('export default yzp;', 'globalThis.runtime = yzp;'), context)
 context.runtime.chooseImportFile((rows, serialize) => {
  selections.push(rows)
  bodies.push(serialize?.('9007199254741000'))
 }, [], decimalHeaders, integerHeaders, preserveAllNumbers, rejectDuplicateHeaders)
 return { selections, bodies, errors, choices, modals }
}

test('原文件选择和读取期间上下文失效时不会解析或提交工作簿', () => {
 let current = true, chooser, reader, reads = 0, submissions = 0
 const context = {
  ...relationRuntime, ...precision, decimalFormValue,
  Blob,
  FileReader: class { readAsBinaryString() { reader = this } },
  XLSX: { read() { reads++; throw new Error('旧范围不得读取工作簿') } },
  console: { error() {} },
  uni: { chooseFile: options => { chooser = options }, showModal: () => assert.fail('旧范围不得弹出解析提示') }
 }
 vm.runInNewContext(source.slice(source.indexOf('const TAB_BAR_PAGES')).replace('export default yzp;', 'globalThis.runtime = yzp;'), context)
 const selected = { tempFiles: [{ path: '模拟浏览器文件', name: '导入.xlsx' }] }
 const open = () => context.runtime.chooseImportFile(() => { submissions++ }, [], [], [], false, true, () => current)

 open()
 current = false
 chooser.success(selected)
 assert.equal(reader, undefined, '离开原页面后，文件选择回调不应读取文件')

 current = true
 open()
 chooser.success(selected)
 assert.ok(reader, '当前页面仍按原方式读取文件')
 current = false
 reader.onload({ target: { result: '模拟数据' } })
 assert.equal(reads, 0)
 assert.equal(submissions, 0)
})

for (const [bookType, extension] of [['xlsx', 'xlsx'], ['biff8', 'xls'], ['csv', 'csv']]) {
 test(`标准${extension}导入拒绝原文件的重复标题，第二列为空也不提交`, () => {
  const book = XLSX.utils.book_new()
  XLSX.utils.book_append_sheet(book, XLSX.utils.aoa_to_sheet([['姓名', '姓名'], ['客户甲', null]]), '首表')
  const binary = XLSX.write(book, { bookType, type: 'binary' })
  const result = chooseImportFile(binary, extension, [], [], false, true)
  assert.equal(result.selections.length, 0)
  assert.deepEqual(result.errors, [])
  assert.equal(result.modals.length, 1)
  assert.equal(result.modals[0].content, '导入标题重复，请核对模板。')
  assert.equal(result.modals[0].showCancel, false)
 })
}

test('标准导入接受显式带后缀的不同标题，两个空标题不构成重复', () => {
 const book = XLSX.utils.book_new()
 XLSX.utils.book_append_sheet(book, XLSX.utils.aoa_to_sheet([['姓名', null, null, '姓名_1'], ['客户甲', null, null, '客户乙']]), '首表')
 const binary = XLSX.write(book, { bookType: 'xlsx', type: 'binary' })
 const result = chooseImportFile(binary, 'xlsx', [], [], false, true)
 assert.deepEqual(result.errors, [])
 assert.deepEqual(result.modals, [])
 assert.deepEqual(JSON.parse(JSON.stringify(result.selections[0])), [{ 姓名: '客户甲', 姓名_1: '客户乙' }])
})

test('定制导入继续把重复标题的数据按原映射交给手写业务', () => {
 const binary = Buffer.from('\ufeff编号,编号\r\n1,2\r\n', 'utf8').toString('binary')
 const result = chooseImportFile(binary, 'csv', [], [], true)
 assert.deepEqual(result.errors, [])
 assert.deepEqual(result.modals, [])
 assert.equal(result.bodies[0], '{"parentId":"9007199254741000","requestJson":[{"编号":1,"编号_1":2}]}')
})

/** 同时写入第二张工作表，验证旧协议始终只读取首张而不合并其他表。 */
function workbook() {
 const book = XLSX.utils.book_new()
 // 普通工作簿用日期序列储存日历值。直接生成序列，避免夹具写入时受运行机器时区影响。
 const excelDate = day => (Date.UTC(2026, 9, day) - Date.UTC(1899, 11, 30)) / 86_400_000
 const first = XLSX.utils.aoa_to_sheet([
  ['姓名', '金额', '启用', '日期', '备注'],
  ['客户甲', 12.5, true, excelDate(19), null],
  ['客户乙', 0, false, excelDate(20), '保留备注']
 ])
 first.D2.z = 'yyyy-mm-dd'
 first.D3.z = 'yyyy-mm-dd'
 XLSX.utils.book_append_sheet(book, first, '首张数据表')
 XLSX.utils.book_append_sheet(book, XLSX.utils.aoa_to_sheet([['姓名'], ['不应导入第二张']]), '其他数据')
 return book
}

for (const [bookType, extension] of [['xlsx', 'xlsx'], ['biff8', 'xls']]) {
 test(`实际${extension}导入保留中文、数值、布尔、日期、省略空单元格和首表选择`, () => {
  const f = chooseImportFile(XLSX.write(workbook(), { bookType, type: 'binary' }), extension, extension === 'xls' ? ['金额'] : [])
  assert.deepEqual(f.errors, []); assert.equal(f.selections.length, 1); const rows = f.selections[0]
  assert.equal(rows.length, 2); assert.equal(rows[0].姓名, '客户甲'); assert.equal(rows[0].金额, 12.5); assert.equal(rows[0].启用, true); assert.equal(Object.hasOwn(rows[0], '备注'), false)
  assert.equal(rows[1].金额, 0); assert.equal(rows[1].启用, false); assert.equal(rows[1].备注, '保留备注')
  // 上传沿用 B500 的无时区日历值，避免浏览器序列化日期对象时把午夜挪到前一天。
  assert.deepEqual(Array.from(rows, row => row.日期), ['2026-10-19T00:00:00.000', '2026-10-20T00:00:00.000'])
  assert.deepEqual(Array.from(f.choices[0].extension), ['.xls', '.xlsx', '.csv']); assert.equal(f.choices[0].count, 1)
 })
}

test('实际UTF8 CSV导入保留中文、零值、引号内逗号与原选择回调', () => {
 const book = XLSX.utils.book_new(); XLSX.utils.book_append_sheet(book, XLSX.utils.aoa_to_sheet([['姓名', '金额', '备注'], ['客户甲', 0, '包含,逗号'], ['客户乙', 12.5, '中文备注']]), '数据')
 const f = chooseImportFile(XLSX.write(book, { bookType: 'csv', type: 'binary' }), 'csv')
 assert.deepEqual(f.errors, []); assert.equal(f.selections.length, 1); assert.deepEqual(f.selections[0], [{ 姓名: '客户甲', 金额: 0, 备注: '包含,逗号' }, { 姓名: '客户乙', 金额: 12.5, 备注: '中文备注' }])
})

test('标准 CSV 小数保留高精度和下溢输入，普通数值和未授权列沿用原类型', () => {
 const text = '\ufeff姓名,金额,测量值,备注\r\n甲,"12345678901234567890.12345678",12.5,"包含,逗号"\r\n乙,1e-29,0,\r\n丙,12.5,7,普通金额\r\n丁,,2,空值\r\n戊,1e-400,3,浏览器下溢\r\n'
 const f = chooseImportFile(Buffer.from(text, 'utf8').toString('binary'), 'csv', ['金额'])
 assert.deepEqual(f.errors, [])
 assert.deepEqual(f.selections[0], [
  { 姓名: '甲', 金额: '12345678901234567890.12345678', 测量值: 12.5, 备注: '包含,逗号' },
  { 姓名: '乙', 金额: '1e-29', 测量值: 0 },
  { 姓名: '丙', 金额: 12.5, 测量值: 7, 备注: '普通金额' },
  { 姓名: '丁', 测量值: 2, 备注: '空值' },
  { 姓名: '戊', 金额: '1e-400', 测量值: 3, 备注: '浏览器下溢' }
 ])
})

test('标准 CSV 精确区分相邻整数和数值 ID，保留原请求的数字与文本类型', () => {
 const text = '\ufeff编号,关联,金额,备注\r\n9007199254740992,9007199254740993,12345678901234567890.12345678,"引号""与,逗号"\r\n9007199254740993,关系名称,1.25,\r\n9223372036854775808,1e-400,,空\r\n'
 const f = chooseImportFile(Buffer.from(text, 'utf8').toString('binary'), 'csv', ['金额'], ['编号', '关联'])
 assert.deepEqual(f.errors, [])
 assert.equal(f.bodies[0], '{"parentId":"9007199254741000","requestJson":[{"编号":9007199254740992,"关联":9007199254740993,"金额":"12345678901234567890.12345678","备注":"引号\\\"与,逗号"},{"编号":9007199254740993,"关联":"关系名称","金额":1.25},{"编号":9223372036854775808,"关联":1e-400,"备注":"空"}]}')
})

test('CSV 分组和既有数字格式不把相邻编号合并', () => {
 const csv = '\ufeff编号,单位\r\n"9,007,199,254,740,993",分组\r\n"($9,007,199,254,740,993)",括号货币\r\n900719925474099300%,百分比\r\n0x20000000000001,十六进制\r\n"1,234",普通\r\n'
 const f = chooseImportFile(Buffer.from(csv, 'utf8').toString('binary'), 'csv', [], ['编号'])
 assert.deepEqual(f.errors, [])
 assert.equal(f.bodies[0], '{"parentId":"9007199254741000","requestJson":[{"编号":9007199254740993,"单位":"分组"},{"编号":-9007199254740993,"单位":"括号货币"},{"编号":9007199254740993,"单位":"百分比"},{"编号":9007199254740993,"单位":"十六进制"},{"编号":1234,"单位":"普通"}]}')
})

test('定制 CSV 导入不依赖字段配置，保留原数字类型和高精度词元', () => {
 const csv = '\ufeff业务编号,测算金额,比例,说明,启用\r\n9007199254740993,12345678901234567890.12345678,1e-400,"列 ""甲"", 保留",TRUE\r\n9007199254740992,0,,纯文本,FALSE\r\n'
 const f = chooseImportFile(Buffer.from(csv, 'utf8').toString('binary'), 'csv', [], [], true)
 assert.deepEqual(f.errors, [])
 assert.equal(f.selections.length, 1)
 const body = f.bodies[0]
 assert.match(body, /"业务编号":9007199254740993,"测算金额":12345678901234567890\.12345678,"比例":1e-400/)
 assert.match(body, /"业务编号":9007199254740992,"测算金额":0/)
 const { parentId, requestJson: [a, b] } = JSON.parse(body)
 assert.equal(parentId, '9007199254741000')
 assert.equal(a.说明, '列 "甲", 保留')
 assert.equal(a.启用, true)
 assert.equal(b.启用, false)
 assert.equal(b.说明, '纯文本')
 assert.equal(Object.hasOwn(b, '比例'), false)
})

test('损坏的实际Excel文件不调用导入回调，错误沿用原处理流程', () => {
 const binary = XLSX.write(workbook(), { bookType: 'xlsx', type: 'binary' }).slice(0, 50)
 const f = chooseImportFile(binary, 'xlsx')
 assert.equal(f.selections.length, 0); assert.equal(f.errors.length, 1); assert.equal(f.errors[0][0], '上传失败')
})

test('官方源码归档、安装版本和锁文件完整性一致，不回退npm旧发布', async () => {
 const packageJson = JSON.parse(await readFile(new URL('../package.json', import.meta.url), 'utf8'))
 const lock = JSON.parse(await readFile(new URL('../package-lock.json', import.meta.url), 'utf8'))
 const provenance = JSON.parse(await readFile(new URL('../vendor/sheetjs-source.json', import.meta.url), 'utf8'))
 const bytes = await readFile(new URL('../vendor/xlsx-0.20.3.tgz', import.meta.url))
 const entry = lock.packages['node_modules/xlsx']
 assert.equal(XLSX.version, '0.20.3'); assert.equal(packageJson.dependencies.xlsx, 'file:vendor/xlsx-0.20.3.tgz'); assert.equal(entry.version, '0.20.3'); assert.equal(entry.resolved, 'file:vendor/xlsx-0.20.3.tgz')
 assert.equal(provenance.url, 'https://cdn.sheetjs.com/xlsx-0.20.3/xlsx-0.20.3.tgz'); assert.equal(provenance.sha256, createHash('sha256').update(bytes).digest('hex')); assert.equal(entry.integrity, 'sha512-' + createHash('sha512').update(bytes).digest('base64')); assert.equal(entry.integrity, provenance.integrity)
})
