import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import vm from 'node:vm'
import { parse } from '@vue/compiler-sfc'
import { createRenderer, h, nextTick, reactive } from 'vue'

const source = await readFile(new URL('../components/yzp-file-library/yzp-file-library.vue', import.meta.url), 'utf8')
const script = parse(source).descriptor.script.content
  .replace(/^import\s+[\s\S]+? from '[^']+'\s*$/gm, '').replace('export default {', '({') + ')'
const tick = () => new Promise(resolve => setImmediate(resolve))
const oldRecord = '9007199254740993', newRecord = '9007199254740994'
const file = { path: 'synthetic-file', name: 'sample.pdf', mimeType: 'application/pdf', size: 123 }
const plan = { fileId: '9007199254741200', plan: { uploadUrl: '/admin/sys/file-library/upload' } }

/** 挂载实际组件选项，网络与原生选择器使用可控回调。 */
function fixture({ cropImageFile = async value => value } = {}) {
 const requests = [], transfers = [], choosers = [], alerts = [], events = [], loading = []
 const listeners = new Map(), storage = { loginStateId: '合成会话', sysParams: { yzProjectId: '100' } }
 const uni = {
  getStorageSync: key => storage[key],
  showModal: options => alerts.push(options),
  hideLoading: () => loading.push('关闭'),
  uploadFile: options => transfers.push(options),
  chooseImage: options => choosers.push(options),
  $on(event, fn) { if (!listeners.has(event)) listeners.set(event, new Set()); listeners.get(event).add(fn) },
  $off(event, fn) { listeners.get(event)?.delete(fn) },
  $emit(event) { for (const fn of listeners.get(event) || []) fn() }
 }
 const yzp = {
  request: options => requests.push(options),
  showUploadToast: () => loading.push('开始'),
  showUploadSuccess: () => loading.push('成功')
 }
 const options = vm.runInNewContext(script, {
  uni, yzp, cropImageFile,
  getApp: () => ({ globalData: { environment: { base_url: '/api' } } })
 })
 const props = reactive({ configColumnId: '15', pageId: '25', tableId: '35', recordId: oldRecord, parentId: '45' })
 const renderer = createRenderer({
  createElement: () => ({}), createComment: () => ({}), insert() {}, remove() {},
  parentNode: () => null, nextSibling: () => null
 })
 const component = { ...options, render: () => null }
 const app = renderer.createApp({ render: () => h(component, {
  ...props, ref: 'fileLibrary', 'onUpdate:modelValue': value => events.push(value)
 }) })
 const host = app.mount({})
 const calls = name => requests.filter(request => request.url.endsWith('/' + name))
 const respond = (request, data) => {
  if (request.isCurrent?.() !== false) request.success({ code: 200, data })
  request.complete?.()
 }
 return { app, state: host.$refs.fileLibrary, props, calls, transfers, choosers, alerts, events, loading, storage, uni, respond }
}

test('旧弹窗的选择结果不能进入重新打开的同一文件库', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.chooseFilesByType('image')
  f.state.cancelManagerDialog()
  f.state.openManagerDialog()
  f.choosers[0].success({ tempFiles: [file] })
  await tick()
  assert.equal(f.calls('upload-plan').length, 0)
 } finally { f.app.unmount() }
})

test('切换记录后的旧计划回执不能开始传输或留住上传状态', async () => {
 const f = fixture()
 try {
  const upload = f.state.uploadChosenFiles([file])
  await tick()
  const request = f.calls('upload-plan')[0]
  assert(request)
  f.props.recordId = newRecord
  await nextTick()
  f.respond(request, plan)
  await tick()
  assert.equal(f.transfers.length, 0)
  await upload
  assert.equal(f.state.uploading, false)
  assert.deepEqual(f.alerts, [])
 } finally { f.app.unmount() }
})

test('切换项目后旧传输不会用新会话确认，也不会发出上传成功', async () => {
 const f = fixture()
 try {
  const upload = f.state.uploadChosenFiles([file])
  await tick()
  f.respond(f.calls('upload-plan')[0], plan)
  await tick()
  assert.equal(f.transfers.length, 1)
  f.storage.sysParams = { yzProjectId: '101' }
  f.transfers[0].success({ data: { code: 200 } })
  await tick()
  assert.equal(f.calls('complete').length, 0)
  await upload
  assert.deepEqual(f.loading, ['开始', '关闭'])
 } finally { f.app.unmount() }
})

test('旧确认响应不能写入新记录，当前弹窗仍能确认并绑定原文件', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  const oldUpload = f.state.uploadChosenFiles([file])
  await tick()
  f.respond(f.calls('upload-plan')[0], plan)
  await tick()
  f.transfers[0].success({ data: { code: 200 } })
  await tick()
  const oldComplete = f.calls('complete')[0]
  assert(oldComplete)
  f.props.recordId = newRecord
  await nextTick()
  f.respond(oldComplete, { ...file, fileId: plan.fileId })
  await oldUpload
  assert.equal(f.state.dialogVisible, false)
  assert.equal(f.state.files.length, 0)
  assert.equal(f.events.length, 0)

  f.state.openManagerDialog()
  f.state.currentFolderId = 'folder-original'
  const upload = f.state.uploadChosenFiles([file])
  f.state.currentFolderId = 'folder-other'
  await tick()
  const currentPlan = f.calls('upload-plan')[1]
  assert.equal(currentPlan.data.folderId, 'folder-original')
  f.respond(currentPlan, plan)
  await tick()
  f.transfers[1].success({ data: { code: 200 } })
  await tick()
  f.respond(f.calls('complete')[1], { ...file, fileId: plan.fileId })
  await upload
  assert.equal(f.events.length, 0)
  assert.equal(f.state.dialogFiles[0].fileId, plan.fileId)
  f.state.confirmManagerDialog()
  assert.equal(f.events[0][0].fileId, plan.fileId)
  assert.equal(f.alerts.length, 0)
 } finally { f.app.unmount() }
})

test('退出事件丢弃裁切中的旧选择与弹窗草稿', async () => {
 let finishCrop
 const f = fixture({ cropImageFile: value => new Promise(resolve => { finishCrop = () => resolve(value) }) })
 try {
  f.state.openManagerDialog()
  const upload = f.state.uploadChosenFiles([file])
  f.storage.loginStateId = ''
  f.uni.$emit('onLogout')
  assert.equal(f.state.dialogVisible, false)
  assert.equal(f.state.uploading, false)
  finishCrop()
  await upload
  assert.equal(f.calls('upload-plan').length, 0)
  assert.equal(f.events.length, 0)
  assert.deepEqual(f.loading, [])
 } finally { f.app.unmount() }
})

test('公共请求已处理认证时，上传批次可以收尾并重新选文件', async () => {
 const f = fixture()
 try {
  const upload = f.state.uploadChosenFiles([file])
  await tick()
  f.calls('upload-plan')[0].complete()
  await upload
  assert.equal(f.state.uploading, false)
  assert.equal(f.transfers.length, 0)
  assert.deepEqual(f.loading, ['开始', '关闭'])
  f.state.chooseFilesByType('image')
  assert.equal(f.choosers.length, 1)
 } finally { f.app.unmount() }
})
