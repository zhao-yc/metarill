import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import vm from 'node:vm'
import { createRequire } from 'node:module'
import { pathToFileURL } from 'node:url'
import { preprocess } from './original-frontend-routes.mjs'

const platforms = { H5: ['H5','WEB','VUE3'], APP: ['APP','APP-PLUS','APP-VUE','VUE3'], WEIXIN: ['MP','MP-WEIXIN','VUE3'] }
const recordId = '9007199254740993', parentId = '9007199254740995'
const copyTableForm = 'pages/yzp/copy_table-detail-1762697476680257537.vue'
// 使用纯文本数值初值，路由探针只执行生成方法及其校验分支。
const decimalFormValue = value => String(value ?? '')
const readOnlyHistory = new Set(['pages/yzp/project_payment_record-detail-2116392805189423104.vue',
  'pages/yzp/project_monitor_record-detail-2060627352286773250.vue','pages/yzp/project_monitor_record-detail-2060723920222425088.vue'])
const generatedPlatformPageIds = new Set(['2071000000000001005','2116392805189423104','2064211306860253185','2071000000000001001',
  '2071000000000001002','2071000000000001003','2064229779845943298','2071000000000001004','2097212944302608384',
  '2096805747772825601','2096805771277705217','2096806070709260288','2097212842947252224','6186339797041152',
  '2060627326382751746','2060627352286773250','2060723920222425088'])
export function usesGeneratedPlatformRuntime(file) { return generatedPlatformPageIds.has(/-(\d+)\.vue$/.exec(file)?.[1]) }
const key = node => node?.type === 'Identifier' ? node.name : node?.type === 'StringLiteral' ? node.value : null

/** 只提取原对象的data和methods，不执行import、生命周期、顶层语句或编造地址。 */
export function definition(script, parser, context, filename) {
  const ast = parser.parse(script, { sourceType: 'module' })
  const exports = ast.program.body.filter(node => node.type === 'ExportDefaultDeclaration')
  assert.equal(exports.length, 1, '原页必须明确导出一个组件：' + filename)
  const object = exports[0].declaration
  assert.equal(object.type, 'ObjectExpression', '不能猜测动态组件定义：' + filename)
  const selected = ['data','methods'].map(name => {
    const fields = object.properties.filter(node => !node.computed && key(node.key) === name)
    assert.equal(fields.length, 1, '原页data/methods缺失或重复：' + filename)
    const field = fields[0]
    if (name === 'data') assert.ok(field.type === 'ObjectMethod' && field.kind === 'method' || field.type === 'ObjectProperty' && ['FunctionExpression','ArrowFunctionExpression'].includes(field.value?.type), 'data只能是原函数，不执行表达式')
    else {
      assert.equal(field.value?.type, 'ObjectExpression', '不能猜测动态methods对象')
      for (const method of field.value.properties) assert.ok(!method.computed && (method.type === 'ObjectMethod' && method.kind === 'method' || method.type === 'ObjectProperty' && ['FunctionExpression','ArrowFunctionExpression'].includes(method.value?.type)), 'methods只允许静态函数定义，不执行展开、计算键或初始化表达式')
    }
    return script.slice(field.start, field.end)
  })
  const component = vm.runInNewContext('({' + selected.join(',') + '})', context, { filename, timeout: 1000 })
  // 生成页复制依赖实际计算属性；只装载这一个无初始化表达式的方法。
  const computed = object.properties.find(node => !node.computed && key(node.key) === 'computed')?.value
  const copy = computed?.type === 'ObjectExpression' && computed.properties.find(node => !node.computed && key(node.key) === 'canCopyOriginalRecord')
  if (copy) {
    assert.equal(copy.type, 'ObjectMethod'); assert.equal(copy.kind,'method')
    component.canCopyOriginalRecord = vm.runInNewContext('({' + script.slice(copy.start,copy.end) + '}).canCopyOriginalRecord', context,
      { filename, timeout: 1000 })
  }
  const methods = object.properties.find(node => key(node.key) === 'methods').value
  assert.equal(methods?.type, 'ObjectExpression', '不能猜测动态methods对象')
  component.methodLines = Object.fromEntries(methods.properties.map(node => [key(node.key), node.loc.start.line]))
  return component
}

/** 原isBlank函数按AST原文装载；不为新增/更新分支另写一套空值规则。 */
export function blankFunction(frontend, parser) {
  const source = fs.readFileSync(path.join(frontend, 'common/utils.js'), 'utf8')
  const ast = parser.parse(source, { sourceType: 'module' })
  const declarations = ast.program.body.filter(node => node.type === 'VariableDeclaration').flatMap(node => node.declarations)
  const object = declarations.find(node => node.id?.name === 'utils')?.init
  assert.equal(object?.type, 'ObjectExpression')
  const fields = object.properties.filter(node => !node.computed && key(node.key) === 'isBlank')
  assert.equal(fields.length, 1)
  assert.equal(fields[0].value?.type, 'FunctionExpression')
  return vm.runInNewContext('(' + source.slice(fields[0].value.start, fields[0].value.end) + ')', {}, { timeout: 1000 })
}

/** 驱动原方法的确认/校验边界；request仅捕获，无HTTP、数据库、业务身份或浏览器。 */
async function execute(script, parser, utils, file, action, parent, blocked = false, runtime, scenario = '') {
  const requests = [], diagnostics = [], timers = [], dialogs = [], navigations = []
  const context = {
    utils,
    yzp: { request: options => { requests.push(options); return { abort() {} } }, hasPagePermission: () => true, decimalFormValue },
    originalRecordId: value => typeof value === 'string' && !['null','undefined'].includes(value.trim()) ? value.trim() : '',
    uni: {
      getStorageSync: key => key === 'loginStateId' ? 'offline-detail-token' : {},
      showModal: options => ['read-order', 'mutation-confirm'].includes(scenario) ? dialogs.push(options) : options.success?.({ confirm: !blocked, cancel: blocked }),
      navigateBack: () => navigations.push('back'), $emit() {}
    },
    console: { log: (...values) => diagnostics.push(values.map(String).join(' ')) },
    setTimeout: callback => scenario === 'read-order' ? timers.push(callback) : callback()
  }
  const component = definition(script, parser, context, file)
  const saved = [], closed = []
  let finishValidation, validationCalls = 0
  const validate = scenario === 'validation-order' ? () => new Promise(resolve => { finishValidation = resolve }) :
    () => blocked ? Promise.reject(new Error('本轮校验失败')) : Promise.resolve({})
  const instance = { ...component.data(), ...component.methods, $deviceInfo: { is_pc: true },
    $refs: { entityForm: { validate: (...args) => { validationCalls++; return validate(...args) } } } }
  assert.equal(instance.page_is_function_table, false, '功能表不能冒充普通CRUD：' + file)
  instance.parent_id = parent
  instance.id = action === 'add' ? '' : recordId
  instance.entity = { ...instance.entity, id: instance.id }
  instance.emitDetailChange = (...args) => saved.push(args)
  instance.closeDetail = () => closed.push(true)
  instance.refreshSonsData = () => {}
  instance.$nextTick = callback => callback?.()
  if (usesGeneratedPlatformRuntime(file)) {
    // 还原宿主已完成权限与详情加载后的状态，保留生成代码中的操作开关。
    if (readOnlyHistory.has(file)) for (const flag of ['page_is_new','page_is_save','page_is_delete','page_is_copy'])
      assert.equal(instance[flag], false, file + ' 只读操作开关异常 ' + flag)
    Object.assign(instance, { _alive: true, _detailTasks: [], _detailEpoch: 0, _detailRead: 0,
      permissionsReady: true, recordReady: !!instance.id, readOnlyCondition: readOnlyHistory.has(file) })
  }
  if (component.canCopyOriginalRecord)
    Object.defineProperty(instance, 'canCopyOriginalRecord', { get: () => component.canCopyOriginalRecord.call(instance) })
  if (scenario === 'save-draft') {
    instance.is_props = true
    instance.entity.name = '提交值'
  }
  if (scenario === 'read-order') instance.initLists = () => {}
  if (scenario === 'readonly-copy') instance.readOnlyCondition = true
  if (runtime) {
    const dependencies = {
      request: options => { requests.push(options); return {} },
      filterPageWriteData: runtime.filterPageWriteData,
      getIdentity: () => '当前会话',
      showMessage: message => context.uni.showModal({ content: message }),
      showModal: options => context.uni.showModal(options),
      hasPagePermission: () => true
    }
    context.yzp.resetOriginalDetailRequests = runtime.resetOriginalDetailRequests
    context.yzp.captureOriginalDetailContext = page => runtime.captureOriginalDetailContext(page, dependencies.getIdentity)
    context.yzp.validateOriginalDetail = (page, onValid, onError) => runtime.validateOriginalDetail(page, onValid, onError, dependencies.getIdentity)
    context.yzp.requestOriginalDetail = (page, options) => runtime.requestOriginalDetail(page, options, dependencies)
    context.yzp.confirmOriginalDetailAction = (page, options) => runtime.confirmOriginalDetailAction(page, options, dependencies)
    context.yzp.saveOriginalDetail = (page, options) => runtime.submitOriginalDetailSave(page, options, dependencies)
  }
  const methods = { detail: 'getEntity', add: 'saveEntity', update: 'saveEntity', delete: 'deleteEntity', copy: 'copyEntity' }
  assert.equal(typeof instance[methods[action]], 'function', '原方法缺失：' + file + ' ' + action)
  instance[methods[action]]()
  if (readOnlyHistory.has(file) && action !== 'detail') {
    await new Promise(resolve => setImmediate(resolve))
    assert.equal(requests.length, 0, '原只读历史页不能发送写请求')
    assert.equal(dialogs.length, 0)
    return { requests }
  }
  // 保留实际页面开关。关闭的删除动作不弹确认，也不应生成供路由清单匹配的请求。
  if (action === 'delete' && instance.page_is_delete === false) {
    await new Promise(resolve => setImmediate(resolve))
    assert.equal(dialogs.length, 0, file + '禁用删除不得显示确认')
    assert.equal(requests.length, 0, file + '禁用删除不得发出请求')
    return { requests, deletionDisabled: true }
  }
  if (scenario === 'mutation-confirm') {
    assert.equal(requests.length, 0)
    assert.equal(dialogs.length, 1)
    instance.id = '9007199254740997'
    instance.parent_id = '9007199254740999'
    instance.entity = { id: instance.id, name: '下一条记录' }
    dialogs[0].success({ confirm: true })
    assert.equal(requests.length, 0, file + '旧确认不能改变下一条记录')
    return { requests }
  }
  if (scenario === 'validation-order') {
    // 共享校验等待控件同步后才读取当前表单，先等校验实际发起再切换记录。
    await new Promise(resolve => setImmediate(resolve))
    assert.equal(typeof finishValidation, 'function')
    instance.id = '9007199254740997'
    instance.entity = { id: instance.id, name: '下一条记录' }
    finishValidation({})
    await new Promise(resolve => setImmediate(resolve))
    assert.deepEqual(diagnostics, [])
    assert.equal(requests.length, 0, file + '旧表单校验不能触发下一条记录保存')
    return { requests }
  }
  await new Promise(resolve => setImmediate(resolve))
  // 原保存方法会把父ID写入实体；允许原规则，只禁止捕获过程改变长主键。
  assert.equal(instance.entity.id, instance.id, '捕获过程不能改变主键')
  if (blocked) {
    assert.equal(requests.length, 0, '取消/校验失败不得发送请求：' + file + ' ' + action)
    if (action === 'add') assert.ok(validationCalls > 0, '必须实际进入原校验失败分支')
  } else {
    assert.equal(diagnostics.length, 0, '原方法执行异常：' + diagnostics.join(';'))
    assert.equal(requests.length, 1, '原动作必须捕获且仅捕获一笔请求：' + file + ' ' + action)
    const request = requests[0]
    verifyRequest(request, file, action, parent)
    if (scenario === 'save-draft') {
      instance.entity.name = '保存期间继续编辑'
      instance.entity.insertTime = '表单里已有的旧审计时间'
      const response = { id: recordId, name: '服务器保存值', insertTime: '服务端新审计时间' }
      request.success({ code: 200, data: response })
      request.complete?.()
      assert.equal(instance.entity.name, '保存期间继续编辑', file + '仍应保留后续输入')
      assert.equal(instance.entity.insertTime, '服务端新审计时间')
      assert.equal(requests.length, 1)
      assert.equal(closed.length, 0)
      assert.deepEqual(saved, [['save', response, 'update']])
    }
    if (scenario === 'read-order') {
      const first = requests[0]
      const nextId = '9007199254740997'
      instance.id = nextId
      instance.getEntity()
      assert.equal(requests.length, 2)
      assert.ok(requests[1].url.includes('/detail/' + nextId))
      const next = { id: nextId, name: '当前记录' }
      requests[1].success({ code: 200, data: next })
      first.success({ code: 200, data: { id: recordId, name: '上一条记录' } })
      assert.deepEqual(instance.entity, next, file + '迟到详情不能覆盖当前记录')
      assert.equal(timers.length, 1)
      timers[0]()
      assert.equal(instance.loadEntitySuccess, true)
      instance.getEntity()
      requests[2].success({ code: 500, msg: '原详情读取错误' })
      assert.equal(dialogs.length, 1)
      instance.id = recordId
      instance.getEntity()
      dialogs[0].success({ confirm: true })
      assert.deepEqual(navigations, [], file + '旧错误确认不能关闭当前详情')
    }
  }
  return { requests, hasCopy: typeof instance.copyEntity === 'function' }
}

/** 请求必须仍属于原文件声明的表／页面与当前动作，不能只因另一条有效路由存在就计通过。 */
export function verifyRequest(request, file, action, parent) {
  const origin = /^pages\/yzp\/([a-z0-9_]+)-detail-([0-9]+)\.vue$/.exec(file)
  assert.ok(origin, '原详情来源文件名必须明确表和页面')
  assert.equal(request.sendSessionId, true, '原请求仍须发送会话')
  assert.equal((request.method || 'GET').toUpperCase(), ({ detail: 'GET', add: 'POST', update: 'POST', delete: 'DELETE', copy: 'POST' })[action])
  assert.equal(typeof request.url, 'string')
  assert.ok(request.url.startsWith('/admin/auto/'))
  const url = new URL(request.url, 'https://offline.invalid')
  const suffix = ({ detail: '/detail/' + recordId, copy: '/copy/' + recordId, add: '/add', update: '/update', delete: '' })[action]
  assert.equal(url.pathname, '/admin/auto/' + origin[1] + '/' + origin[2] + suffix, '原操作不得串表／串页或误用新增更新路由')
  assert.equal(url.searchParams.get('parentId'), parent === parentId ? parentId : null, '原父范围及undefined/null字符串兼容')
  assert.ok([...url.searchParams.keys()].every(key => key === 'parentId'))
  assert.equal(url.hash, '')
  if (action === 'update' || action === 'delete') assert.equal(request.data.id, recordId, '正文长ID必须保持原字符串')
}

/** 执行原复制表按钮和候选方法，功能表仍不能发出标准CRUD。 */
async function executeCopyTable(script, parser, utils, file) {
  const requests = [], storage = new Map(), popups = []
  const context = {
    utils,
    originalRecordId: value => typeof value === 'string' ? value : '',
    getApp: () => ({ globalData: {} }),
    yzp: { request: options => requests.push(options), refreshCurrentPermissions: done => done() },
    uni: { getStorageSync: key => storage.get(key), setStorageSync: (key, value) => storage.set(key, value) },
    setTimeout: callback => callback()
  }
  const component = definition(script, parser, context, file)
  const page = {
    ...component.data(), ...component.methods, customerButtonShow1762710292862619650: true,
    $nextTick: callback => callback(),
    $refs: {
      entityForm: { validate: () => Promise.resolve({}) },
      selectPageDialog1762697713180282881: { open: () => popups.push('open'), close: () => popups.push('close') }
    }
  }
  assert.equal(page.page_is_function_table, true)
  page.initPage({ id: recordId })
  assert.equal(page.id, '', '功能表不能使用URL中的实体ID')
  const optionRoute = '/admin/auto/copy_table/1762697476680257537/findNameId'
  const expected = [
    [optionRoute + 'FromYzProject1762697710948913154', 'loadOriginalOptions1762697710948913154'],
    [optionRoute + 'ToYzProject1762697712580497410', 'loadOriginalOptions1762697712580497410'],
    [optionRoute + 'FromConfigTable1762697711867465729', 'loadOriginalOptions1762697711867465729'],
    ['/admin/sys/config_button/execute', 'runOriginalButton']
  ]
  assert.equal(requests.length, 2, '初始化只读取两个项目候选')
  page.fromYzProjectIdDetailChange({ id: recordId, name: '源项目' })
  storage.set(page.formParametersName, { copyTable: { fromYzProjectId: page.entity.fromYzProjectId } })
  page.initDynamicLists()
  assert.equal(requests[2].data.formParameters.copyTable.fromYzProjectId, recordId)
  page.fromConfigTableIdDetailChange({ id: '9007199254740997', name: '源表' })
  page.toYzProjectIdDetailChange({ id: parentId, name: '目标项目' })
  page.openSelect1762697713180282881()
  assert.equal(page.originalSelectionParent1762697713180282881, parentId)
  page.toYzProjectIdDetailChange({ id: recordId, name: '另一项目' })
  page.onPopSelect1762697713180282881({ id: recordId, name: '旧项目目录' })
  assert.equal(page.entity.toConfigFirstMenuId, '')
  page.onPopClose1762697713180282881()
  page.openSelect1762697713180282881()
  page.onPopSelect1762697713180282881({ id: '9007199254740999', name: '当前一级目录' })
  assert.deepEqual(popups, ['open', 'close', 'open', 'close'])
  page.saveEntity()
  page.deleteEntity()
  page.copyEntity()
  await new Promise(resolve => setImmediate(resolve))
  assert.equal(requests.length, 3, '功能表的标准保存、删除和复制不能发出请求')
  page.customerButtonHandler1762710292862619650()
  assert.deepEqual(requests.map(request => request.url), expected.map(([route]) => route))
  const button = requests.at(-1).data
  assert.equal(button.buttonId, '1762710292862619650')
  assert.equal(button.entityId, '')
  assert.deepEqual([
    button.entity.fromYzProjectId, button.entity.fromConfigTableId,
    button.entity.toYzProjectId, button.entity.toConfigFirstMenuId
  ], [recordId, '9007199254740997', recordId, '9007199254740999'])
  return requests.map((request, index) => {
    assert.equal(request.method, 'POST')
    assert.equal(request.sendSessionId, true)
    return { method: request.method, route: request.url, url: request.url, line: component.methodLines[expected[index][1]] }
  })
}

/** 直接装载共享保存模块及实际生成的写入清单，保留原 uni-app 模块格式。 */
export async function loadOriginalDetailSave(frontend) {
  const source = fs.readFileSync(path.join(frontend, 'common/yzp_runtime/pageWritePayload.js'));
  const runtime = await import('data:text/javascript;base64,' + source.toString('base64'));
  const writeSchema = JSON.parse(fs.readFileSync(path.join(frontend, 'common/yzp_runtime/page-write-schema.generated.json'), 'utf8'));
  return { ...runtime, filterPageWriteData: runtime.createPageWriteFilter(writeSchema) };
}

/** 三端分别装载全部原详情页，捕获实际动态CRUD与父范围，不以正则替换变量或构造理想路由。 */
export async function inventoryDetails(frontend) {
  const require = createRequire(path.join(frontend, 'package.json'))
  const parser = require('@babel/parser'), sfc = require('@vue/compiler-sfc')
  const directory = path.join(frontend, 'pages/yzp')
  const files = fs.readdirSync(directory, { withFileTypes: true }).filter(item => /-detail-[0-9]+\.vue$/.test(item.name)).map(item => {
    assert.ok(item.isFile() && !item.isSymbolicLink(), '原详情页不接受链接或非文件'); return item.name
  }).sort()
  assert.ok(files.length >= 10, '原详情页扫描范围异常缩小')
  const utils = { isBlank: blankFunction(frontend, parser) }, fixed = [], cases = []
  const runtime = await loadOriginalDetailSave(frontend)
  for (const name of files) for (const [platform, flags] of Object.entries(platforms)) {
    const file = 'pages/yzp/' + name
    assert.equal(fs.lstatSync(path.join(directory, name)).isSymbolicLink(), false)
    const source = preprocess(fs.readFileSync(path.join(directory, name), 'utf8'), new Set(flags))
    const parsed = sfc.parse(source, { filename: file })
    assert.equal(parsed.errors.length, 0)
    assert.ok(parsed.descriptor.script && !parsed.descriptor.scriptSetup, '原详情页脚本形态变化须重新核对')
    const script = parsed.descriptor.script.content
    if (file === copyTableForm) {
      const requests = await executeCopyTable(script, parser, utils, file)
      for (const request of requests)
        fixed.push({ ...request, file, platform, line: parsed.descriptor.script.loc.start.line - 1 + request.line })
      cases.push({ file, platform, action: 'copy-table', requestCount: requests.length })
      continue
    }
    const component = definition(script, parser, { yzp: { decimalFormValue } }, file)
    const hasCopy = typeof component.methods.copyEntity === 'function' && (!usesGeneratedPlatformRuntime(file) || component.data().page_is_copy)
    const actions = ['detail','add','update','delete', ...(hasCopy ? ['copy'] : [])]
    const actionMethods = { detail: 'getEntity', add: 'saveEntity', update: 'saveEntity', delete: 'deleteEntity', copy: 'copyEntity' }
    for (const parent of ['', 'undefined', 'null', parentId]) for (const action of actions) {
      const result = await execute(script, parser, utils, file, action, parent, false, runtime)
      for (const request of result.requests) fixed.push({ file, line: parsed.descriptor.script.loc.start.line - 1 + component.methodLines[actionMethods[action]], method: (request.method || 'GET').toUpperCase(), route: request.url.split(/[?#]/)[0], platform, action, url: request.url })
      cases.push({ file, platform, action, parent, requestCount: result.requests.length, ...(result.deletionDisabled ? { deletionDisabled: true } : {}) })
    }
    for (const action of ['add', 'delete', ...(hasCopy ? ['copy'] : [])]) {
      await execute(script, parser, utils, file, action, parentId, true, runtime)
      cases.push({ file, platform, action, blocked: true, requestCount: 0 })
    }
    for (const action of readOnlyHistory.has(file) ? [] : ['delete', ...(hasCopy ? ['copy'] : [])]) {
      const result = await execute(script, parser, utils, file, action, parentId, false, runtime, 'mutation-confirm')
      cases.push({ file, platform, action: action + '-stale-confirm', requestCount: result.requests.length })
    }
    if (hasCopy && [
      'pages/yzp/config_button-detail-1870796062470516738.vue',
      'pages/yzp/config_button-detail-7097193256583168.vue',
      'pages/yzp/yz_project-detail-6186303424888832.vue'
    ].includes(file)) {
      const result = await execute(script, parser, utils, file, 'copy', parentId, false, runtime, 'readonly-copy')
      cases.push({ file, platform, action: 'copy-readonly', requestCount: result.requests.length })
    }
    if (file === 'pages/yzp/config_page-detail-1868973685063311361.vue') {
      await execute(script, parser, utils, file, 'update', parentId, false, runtime, 'save-draft')
      cases.push({ file, platform, action: 'update-draft', requestCount: 1 })
    }
    if (file === 'pages/yzp/config_table-detail-6191083005411328.vue') {
      const result = await execute(script, parser, utils, file, 'detail', parentId, false, runtime, 'read-order')
      cases.push({ file, platform, action: 'read-order', requestCount: result.requests.length })
      const validation = await execute(script, parser, utils, file, 'update', parentId, false, runtime, 'validation-order')
      cases.push({ file, platform, action: 'validation-order', requestCount: validation.requests.length })
    }
  }
  return { scannedFiles: files.length, fixed, cases, unresolved: [], errors: [] }
}

if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  process.stdout.write(JSON.stringify(await inventoryDetails(path.resolve(process.argv[2] ?? ''))))
}
