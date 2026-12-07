import { lstat, readFile, writeFile } from 'node:fs/promises'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { resolve } from 'node:path'
import { babelParse, parse } from '@vue/compiler-sfc'

const pages = [
  ['config_index', '2076977531071803393'],
  ['config_index_column', '2076977554350190593']
]

/** 只修改普通 data 返回对象中的删除开关，保留原模板及事件。 */
export function syncReadOnlyIndexDeleteFlag(source) {
  const { descriptor, errors } = parse(source)
  const script = descriptor.script
  if (errors.length || !script || script.src || descriptor.scriptSetup) throw new Error('索引详情脚本结构未知')
  const ast = babelParse(script.content, { sourceType: 'module' })
  const options = ast.program.body.find(node => node.type === 'ExportDefaultDeclaration')?.declaration
  const data = options?.properties?.find(node => node.type === 'ObjectMethod' && node.key.name === 'data')
  const returned = data?.body.body.filter(node => node.type === 'ReturnStatement') ?? []
  const properties = returned.length === 1 && returned[0].argument?.type === 'ObjectExpression'
    ? returned[0].argument.properties : []
  const flag = name => {
    const matches = properties.filter(node => (node.key?.name ?? node.key?.value) === name)
    return matches.length === 1 && matches[0].type === 'ObjectProperty' && matches[0].value.type === 'BooleanLiteral'
      ? matches[0].value : null
  }
  const deletion = flag('page_is_delete')
  if (flag('page_is_new')?.value !== false || flag('page_is_update')?.value !== false || !deletion)
    throw new Error('索引详情不是已确认的只读结构')
  const start = script.loc.start.offset + deletion.start
  const end = script.loc.start.offset + deletion.end
  if (source.slice(start, end) !== String(deletion.value)) throw new Error('索引详情开关位置与源文件不一致')
  return source.slice(0, start) + 'false' + source.slice(end)
}

/** 按固定的两张索引页预检元数据和页面。可写页需要单独核对交互。 */
export async function syncOriginalIndexDetails(root, { check = false } = {}) {
  const metadata = JSON.parse(await readFile(resolve(root, 'backend/metadata/platform.json'), 'utf8'))
  const plans = []
  for (const [tableName, id] of pages) {
    const table = metadata.configTables.find(table => table.tableName === tableName)
    const page = metadata.configPages.find(page => page.id === id && page.configTableId === table?.id)
    if (!page || page.isNew !== 0 || page.isUpdate !== 0 || page.isDelete !== 0)
      throw new Error('索引详情元数据不再是已确认的只读范围：' + id)
    const file = resolve(root, 'frontend/metarill_uni_admin/pages/yzp', tableName + '-detail-' + id + '.vue')
    if (!(await lstat(file)).isFile()) throw new Error('索引详情不是普通文件：' + id)
    const before = await readFile(file, 'utf8')
    const after = syncReadOnlyIndexDeleteFlag(before)
    if (before !== after) plans.push({ file, before, after })
  }
  if (!check) {
    for (const { file, before } of plans) {
      if (await readFile(file, 'utf8') !== before) throw new Error('索引详情在同步期间发生变化')
    }
    for (const { file, after } of plans) await writeFile(file, after, 'utf8')
  }
  return plans.length
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const args = process.argv.slice(2)
  if (args.length && (args.length !== 1 || args[0] !== '--check')) throw new Error('仅支持 --check')
  const root = fileURLToPath(new URL('../../..', import.meta.url))
  const changed = await syncOriginalIndexDetails(root, { check: args.length === 1 })
  console.log('索引详情删除开关需要同步的页面数：' + changed)
  if (args.length && changed) process.exitCode = 1
}
