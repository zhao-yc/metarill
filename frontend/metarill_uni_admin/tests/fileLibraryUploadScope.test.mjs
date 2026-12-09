import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import vm from 'node:vm'
import { parse } from '@vue/compiler-sfc'
import { createRenderer, h, nextTick, reactive } from 'vue'

const source = await readFile(new URL('../components/yzp-file-library/yzp-file-library.vue', import.meta.url), 'utf8')
const script = parse(source).descriptor.script.content
  .replace(/^import\s+[\s\S]+? from '[^']+'\s*$/gm, '').replace('export default {', '({') + ')'
const folderTreeSource = await readFile(new URL('../common/yzp_runtime/fileLibraryFolderTree.js', import.meta.url))
const folderTree = await import('data:text/javascript;base64,' + folderTreeSource.toString('base64'))
const tick = () => new Promise(resolve => setImmediate(resolve))
const oldRecord = '9007199254740993', newRecord = '9007199254740994'
const file = { path: 'synthetic-file', name: 'sample.pdf', mimeType: 'application/pdf', size: 123 }
const plan = { fileId: '9007199254741200', plan: { uploadUrl: '/admin/sys/file-library/upload' } }

/** 挂载实际组件选项，网络与原生选择器使用可控回调。 */
function fixture({ cropImageFile = async value => value } = {}) {
 const requests = [], transfers = [], choosers = [], alerts = [], events = [], loading = [], downloads = [], toasts = [], previews = [], opened = [], fallbackUrls = []
 const listeners = new Map(), storage = { loginStateId: '合成会话', sysParams: { yzProjectId: '100' } }
 const uni = {
  getStorageSync: key => storage[key],
  showModal: options => alerts.push(options),
  showToast: options => toasts.push(options),
  hideLoading: () => loading.push('关闭'),
  uploadFile: options => transfers.push(options),
  downloadFile: options => downloads.push(options),
  previewImage: options => previews.push(options),
  openDocument: options => opened.push(options),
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
  uni, yzp, cropImageFile, ...folderTree,
  window: { open: url => fallbackUrls.push(url) }, plus: { runtime: { openURL: url => fallbackUrls.push(url) } },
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
 return { app, state: host.$refs.fileLibrary, props, requests, calls, transfers, choosers, alerts, events, loading, storage, uni, respond, downloads, toasts, previews, opened, fallbackUrls }
}

test('换记录后立即解析新附件，旧解析与新解析可以乱序结束', async () => {
 const f = fixture()
 try {
  f.props.modelValue = [{ fileId: '90', name: '旧附件.pdf' }]
  await nextTick()
  const old = f.calls('resolve').at(-1)
  assert.equal(old.data.fileIds[0], '90')
  f.props.recordId = newRecord
  f.props.modelValue = [{ fileId: '91', name: '新附件.pdf' }]
  await nextTick()
  await tick()
  const current = f.calls('resolve').at(-1)
  assert(current !== old)
  assert.deepEqual(Array.from(current.data.fileIds), ['91'])
  old.success({ code: 200, data: [{ fileId: '90', url: '/old' }] })
  await tick()
  assert.equal(f.state.resolving, true)
  f.respond(current, [{ fileId: '91', url: '/current', mode: 'LOCAL_STREAM', mimeType: 'application/pdf' }])
  await tick()
  assert.equal(f.state.files[0].url, '/api/current')
  assert.equal(f.state.resolving, false)
 } finally { f.app.unmount() }
})

test('同一记录更换附件时，旧解析不能阻止新的缩略图解析', async () => {
 const f = fixture()
 try {
  f.props.modelValue = [{ fileId: '90', name: '旧附件.png' }]
  await nextTick()
  const old = f.calls('resolve').at(-1)
  f.props.modelValue = [{ fileId: '91', name: '新附件.png' }]
  await nextTick()
  const current = f.calls('resolve').at(-1)
  assert(current !== old)
  f.respond(current, [{ fileId: '91', url: '/image.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }])
  old.success({ code: 200, data: [{ fileId: '90', url: '/old.png' }] })
  await tick()
  assert.equal(f.state.files[0].previewUrl, '/api/image.png')
 } finally { f.app.unmount() }
})

test('只读已保存附件仍可预览，退出登录时移除旧项目签名和缩略图', async () => {
 const f = fixture()
 try {
  f.props.readonly = true
  f.props.modelValue = [{ fileId: '90', name: '历史照片.png' }]
  await nextTick()
  await tick()
  f.respond(f.calls('resolve').at(-1), [{ fileId: '90', url: '/signed-old.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }])
  await tick()
  f.state.openFile(f.state.files[0])
  assert.equal(f.previews.length, 1)
  assert.equal(f.previews[0].urls[0], '/api/signed-old.png')
  f.storage.loginStateId = ''
  f.uni.$emit('onLogout')
  await tick()
  assert.equal(f.state.files[0].fileId, '90')
  assert.equal(f.state.files[0].url, '')
  assert.equal(f.state.thumbnailUrl(f.state.files[0]), '')
 } finally { f.app.unmount() }
})

test('关闭原管理窗口后，旧预览解析即使成功也不开启下载', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.previewLibraryFile({ id: '90', originalName: '原附件.pdf' })
  const old = f.calls('resolve').at(-1)
  assert.equal(old.data.fileIds[0], '90')
  old.success({ code: 200, data: [{ fileId: '90', url: '/protected', mode: 'LOCAL_STREAM', mimeType: 'application/pdf' }] })
  f.state.openManagerDialog()
  await tick()
  assert.equal(f.downloads.length, 0)
  f.state.previewLibraryFile({ id: '91', originalName: '当前附件.pdf' })
  f.respond(f.calls('resolve').at(-1), [{ fileId: '91', url: '/current', mode: 'LOCAL_STREAM', mimeType: 'application/pdf' }])
  await tick()
  assert.equal(f.downloads[0].url, '/api/current')
  f.downloads[0].success({ statusCode: 200, tempFilePath: 'current-file' })
  assert.equal(f.opened[0].filePath, 'current-file')
 } finally { f.app.unmount() }
})

test('已经发出的受保护下载在换项目后不能打开旧文件或显示过期错误', async () => {
 const f = fixture()
 try {
  f.state.openFile({ fileId: '90', url: '/protected', mode: 'PROXY_STREAM', mimeType: 'application/pdf' })
  f.state.openFile({ fileId: '91', url: '/protected', mode: 'LOCAL_STREAM', mimeType: 'image/png' })
  const [fileDownload, imageDownload] = f.downloads
  assert.equal(fileDownload.header.sysParams, encodeURIComponent('{"yzProjectId":"100"}'))
  f.storage.sysParams = { yzProjectId: '200' }
  f.uni.$emit('onChangeProject')
  fileDownload.success({ statusCode: 200, tempFilePath: 'old-file' })
  imageDownload.success({ statusCode: 200, tempFilePath: 'old-image' })
  fileDownload.fail()
  assert.equal(f.opened.length, 0)
  assert.equal(f.previews.length, 0)
  assert.equal(f.toasts.length, 0)
 } finally { f.app.unmount() }
})

test('已保存附件的旧受保护缩略图在换记录后不会写到同一文件的新卡片', async () => {
 const f = fixture()
 try {
  f.props.modelValue = [{ fileId: '90', name: '照片.png' }]
  await nextTick()
  f.respond(f.calls('resolve').at(-1), [{ fileId: '90', url: '/protected', mode: 'LOCAL_STREAM', mimeType: 'image/png' }])
  await tick()
  assert.equal(f.downloads.length, 1)
  f.props.recordId = newRecord
  await nextTick()
  await tick()
  f.downloads[0].success({ statusCode: 200, tempFilePath: 'old-thumbnail' })
  assert.equal(f.state.thumbnailUrl(f.state.files[0]), '')
  const fresh = f.calls('resolve').at(-1)
  f.respond(fresh, [{ fileId: '90', url: '/current.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }])
  await tick()
  assert.equal(f.state.thumbnailUrl(f.state.files[0]), '/api/current.png')
 } finally { f.app.unmount() }
})

test('切换项目保留附件标识并按新会话重新取得预览地址', async () => {
 const f = fixture()
 try {
  f.props.modelValue = [{ fileId: '90', name: '照片.png' }]
  await nextTick()
  const old = f.calls('resolve').at(-1)
  f.storage.sysParams = { yzProjectId: '200' }
  f.uni.$emit('onChangeProject')
  await tick()
  const current = f.calls('resolve').at(-1)
  assert(current !== old)
  assert.deepEqual(Array.from(current.data.fileIds), ['90'])
  old.success({ code: 200, data: [{ fileId: '90', url: '/signed-old.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }] })
  await tick()
  assert.equal(f.state.thumbnailUrl(f.state.files[0]), '')
  f.respond(current, [{ fileId: '90', url: '/signed-current.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }])
  await tick()
  assert.equal(f.state.thumbnailUrl(f.state.files[0]), '/api/signed-current.png')
 } finally { f.app.unmount() }
})

test('系统预览失败的旧回调不会在切换记录后打开上一个已下载文件', async () => {
 const f = fixture()
 try {
  f.state.openFile({ fileId: '90', url: '/protected', mode: 'PROXY_STREAM', mimeType: 'application/pdf' })
  f.downloads[0].success({ statusCode: 200, tempFilePath: 'previous-pdf' })
  assert.equal(f.opened[0].filePath, 'previous-pdf')
  f.props.recordId = newRecord
  await nextTick()
  f.opened[0].fail()
  assert.deepEqual(f.fallbackUrls, [])
  assert.deepEqual(f.toasts, [])
 } finally { f.app.unmount() }
})

for (const kind of ['文件', '文件夹']) {
 test(`切换项目后原${kind}删除确认失效，新确认只提交一次`, async () => {
  const f = fixture()
  try {
   const openDelete = kind === '文件' ? f.state.confirmDeleteLibraryFile : f.state.confirmDeleteCurrentFolder
   const oldItem = { id: '9007199254741980', name: '旧项目对象' }
   const newItem = { id: '9007199254741981', name: '当前项目对象' }
   f.state.openManagerDialog()
   openDelete(oldItem)
   const old = f.alerts.at(-1)
   f.storage.sysParams = { yzProjectId: '200' }
   f.uni.$emit('onChangeProject')
   f.state.openManagerDialog()
   old.success({ confirm: true })
   assert.equal(f.requests.filter(request => request.method === 'DELETE').length, 0)
   openDelete(newItem)
   const current = f.alerts.at(-1)
   current.success({ confirm: true })
   current.success({ confirm: true })
   const deletions = f.requests.filter(request => request.method === 'DELETE')
   assert.equal(deletions.length, 1)
   assert.equal(deletions[0].url, `/admin/sys/file-library/${kind === '文件夹' ? 'folders/' : ''}${newItem.id}`)
   f.respond(deletions[0], '删除成功')
   await tick()
  } finally { f.app.unmount() }
 })
}

test('已提交的旧文件删除成功不移除新窗口的附件或触发业务字段更新', async () => {
 const f = fixture()
 try {
  const item = { id: '9007199254741980', fileId: '9007199254741980', name: '原附件.pdf' }
  f.state.files = [item]
  f.state.openManagerDialog()
  f.state.confirmDeleteLibraryFile(item)
  f.alerts.at(-1).success({ confirm: true })
  const deletion = f.requests.at(-1)
  assert.equal(deletion.method, 'DELETE')
  // 回执先被接收，业务后续逻辑在新窗口打开之后才执行。
  deletion.success({ code: 200, data: '删除成功' })
  f.state.openManagerDialog()
  const total = f.requests.length
  await tick()
  assert.equal(f.state.files[0].fileId, item.fileId)
  assert.equal(f.state.dialogFiles[0].fileId, item.fileId)
  assert.deepEqual(f.events, [])
  assert.equal(f.requests.length, total)
 } finally { f.app.unmount() }
})

test('重开后的名称弹窗不会被旧新建回执关掉或释放其提交状态', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.openCreateFolderDialog()
  f.state.folderNameDialogValue = '旧目录'
  f.state.confirmFolderNameDialog()
  const old = f.requests.at(-1)
  assert.equal(old.data.name, '旧目录')
  f.state.openManagerDialog()
  assert.equal(f.state.folderNameDialogVisible, false)
  f.state.openRenameFolderDialog({ id: '47', name: '原名称' })
  f.state.folderNameDialogValue = '当前名称'
  f.state.confirmFolderNameDialog()
  const current = f.requests.at(-1)
  assert.equal(current.url, '/admin/sys/file-library/folders/47')
  old.success({ code: 200, data: { id: '46', name: '旧目录' } })
  await tick()
  assert.equal(f.state.folderNameDialogVisible, true)
  assert.equal(f.state.folderNameDialogSubmitting, true)
  assert.equal(f.state.currentFolderId, '')
  f.respond(current, { id: '47', name: '当前名称' })
  await tick()
  assert.equal(f.state.folderNameDialogVisible, false)
  assert.equal(f.state.folderNameDialogSubmitting, false)
 } finally { f.app.unmount() }
})

test('名称输入回车和按钮只提交一次，空回执允许原弹窗继续填写', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.openRenameFileDialog({ id: '9007199254741980', name: '原文件.pdf' })
  f.state.folderNameDialogValue = '新文件.pdf'
  f.state.confirmFolderNameDialog()
  f.state.confirmFolderNameDialog()
  assert.equal(f.calls('name').length, 1)
  f.calls('name')[0].complete?.()
  await tick()
  assert.equal(f.state.folderNameDialogVisible, true)
  assert.equal(f.state.folderNameDialogSubmitting, false)
  assert.equal(f.state.folderNameDialogValue, '新文件.pdf')
  f.state.confirmFolderNameDialog()
  assert.equal(f.calls('name').length, 2)
  f.respond(f.calls('name')[1], { originalName: '新文件.pdf' })
  await tick()
  assert.equal(f.state.folderNameDialogVisible, false)
 } finally { f.app.unmount() }
})

test('当前新建成功按选择的父目录提交并打开服务端返回的目录', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.currentFolderId = '9007199254741979'
  f.state.openCreateFolderDialog()
  f.state.folderNameDialogValue = '当前子目录'
  f.state.confirmFolderNameDialog()
  const create = f.requests.at(-1)
  assert.equal(create.url, '/admin/sys/file-library/folders')
  assert.equal(create.data.parentId, '9007199254741979')
  assert.equal(create.data.configColumnId, '15')
  f.respond(create, { id: '9007199254741980', name: '当前子目录' })
  await tick()
  assert.equal(f.state.currentFolderId, '9007199254741980')
  assert.equal(f.state.folderNameDialogVisible, false)
  assert.equal(f.calls('list').at(-1).data.folderId, '9007199254741980')
 } finally { f.app.unmount() }
})

for (const kind of ['文件', '文件夹']) {
 test(`原${kind}移动只使用发起窗口，过期回执不刷新新项目`, async () => {
  const f = fixture()
  try {
   const openMove = kind === '文件' ? f.state.chooseMoveTarget : f.state.chooseMoveFolderTarget
   const item = { id: '9007199254741980', name: '移动对象' }
   f.state.openManagerDialog()
   openMove(item)
   f.state.selectMoveTarget('47')
   f.state.openManagerDialog()
   f.state.confirmMoveTarget()
   assert.equal(f.calls('move').length, 0)
   openMove(item)
   f.state.selectMoveTarget('48')
   f.state.confirmMoveTarget()
   const move = f.calls('move')[0]
   assert.equal(move.method, kind === '文件' ? 'POST' : 'PUT')
   assert.equal(move.data[kind === '文件' ? 'targetFolderId' : 'targetParentId'], '48')
   f.storage.sysParams = { yzProjectId: '200' }
   f.uni.$emit('onChangeProject')
   f.state.openManagerDialog()
   f.state.libraryKeyword = '当前搜索'
   const total = f.requests.length
   move.success({ code: 200, data: kind === '文件' ? '移动成功' : { id: item.id } })
   await tick()
   assert.equal(f.requests.length, total)
   assert.equal(f.state.libraryKeyword, '当前搜索')
   openMove(item)
   f.state.selectMoveTarget('49')
   f.state.confirmMoveTarget()
   const current = f.calls('move').at(-1)
   assert.equal(current.data[kind === '文件' ? 'targetFolderId' : 'targetParentId'], '49')
   f.respond(current, kind === '文件' ? '移动成功' : { id: item.id })
   await tick()
   assert.equal(f.requests.length, total + 3)
  } finally { f.app.unmount() }
 })
}

for (const target of ['9007199254741971', '']) {
 test(`文件移动后已选附件可定位到${target ? '新目录' : '根目录'}，旧解析不能恢复旧位置`, async () => {
  const f = fixture()
  try {
   const fileId = '9007199254741980'
   const oldFolder = '9007199254741970'
   const item = { fileId, name: '已选附件.pdf', folderId: oldFolder }
   f.state.openManagerDialog()
   f.state.folders = [{ id: oldFolder, name: '原目录' }, { id: '9007199254741971', name: '新目录' }]
   f.state.dialogFiles = [item, { fileId: '93', name: '其它附件.pdf', folderId: oldFolder }]
   f.state.resolveDialogFiles()
   const stale = f.calls('resolve').at(-1)
   f.state.chooseMoveTarget(item)
   f.state.selectMoveTarget(target)
   f.state.confirmMoveTarget()
   f.respond(f.calls('move').at(-1), '移动成功')
   await tick()
   assert.equal(f.state.dialogFiles[0].folderId, target)
   assert.equal(f.state.dialogFiles[1].folderId, oldFolder)
   const current = f.calls('resolve').at(-1)
   assert.notEqual(current, stale)
   stale.success({ code: 200, data: [{ fileId, folderId: oldFolder, url: '/old' }] })
   f.respond(current, [{ fileId, folderId: target || null, url: '/current' }])
   await tick()
   assert.equal(f.state.dialogFiles[0].folderId, target)
   f.state.locateDialogFileFolder(f.state.dialogFiles[0])
   assert.equal(f.calls('list').at(-1).data.folderId, target)
   assert.equal(f.events.length, 0)
  } finally { f.app.unmount() }
 })
}

for (const finalFolder of ['49', '47']) {
 test(`两次移动回执乱序时按实际目录定位已选附件（${finalFolder}）`, async () => {
  const f = fixture()
  try {
   f.state.openManagerDialog()
   const item = { fileId: '91', name: '已选附件.pdf', folderId: '47' }
   f.state.dialogFiles = [item]
   for (const folderId of ['48', finalFolder]) {
    f.state.chooseMoveTarget(item)
    f.state.selectMoveTarget(folderId)
    f.state.confirmMoveTarget()
   }
   const [older, newer] = f.calls('move')
   f.respond(newer, '移动成功')
   await tick()
   assert.equal(f.state.dialogFiles[0].folderId, finalFolder)
   const superseded = f.calls('resolve').at(-1)
   f.respond(older, '移动成功')
   await tick()
   assert.equal(f.state.dialogFiles[0].folderId, finalFolder)
   const current = f.calls('resolve').at(-1)
   assert.notEqual(current, superseded)
   f.respond(current, [{ fileId: '91', folderId: finalFolder, url: '/current' }])
   superseded.success({ code: 200, data: [{ fileId: '91', folderId: '47', url: '/old' }] })
   await tick()
   assert.equal(f.state.dialogFiles[0].folderId, finalFolder)
   assert.equal(f.events.length, 0)
  } finally { f.app.unmount() }
 })
}

test('重新解析已选附件时，明确的空目录表示已移动到根目录', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.dialogFiles = [
   { fileId: '91', name: '根目录附件.pdf', folderId: '47' },
   { fileId: '92', name: '原目录附件.pdf', folderId: '47' }
  ]
  f.state.resolveDialogFiles()
  f.respond(f.calls('resolve').at(-1), [
   { fileId: '91', folderId: null, url: '/first' },
   { fileId: '92', url: '/second' }
  ])
  await tick()
  assert.equal(f.state.dialogFiles[0].folderId, '')
  assert.equal(f.state.dialogFiles[1].folderId, '47')
  assert.equal(f.events.length, 0)
 } finally { f.app.unmount() }
})

test('当前删除拒绝仍保留后端业务提示和目录', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.currentFolderId = '47'
  f.state.confirmDeleteCurrentFolder({ id: '47', name: '非空目录' })
  f.alerts.at(-1).success({ confirm: true })
  f.requests.at(-1).success({ code: 500, msg: '只能删除空文件夹' })
  await tick()
  assert.equal(f.state.currentFolderId, '47')
  assert.equal(f.toasts.at(-1).title, '只能删除空文件夹')
 } finally { f.app.unmount() }
})

test('先发的目录列表不能覆盖后来打开的目录或把计数转写到该目录', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  const folders = f.calls('list').find(request => request.url.endsWith('/folders/list'))
  const root = f.calls('list').find(request => !request.url.endsWith('/folders/list'))
  f.respond(folders, [{ id: '45', name: '当前目录' }])
  await tick()
  f.state.selectFolder('45')
  const current = f.calls('list').at(-1)
  assert.equal(current.data.folderId, '45')
  f.respond(current, [{ id: '82', originalName: '当前文件.pdf' }])
  await tick()
  f.respond(root, [{ id: '91' }, { id: '92' }])
  await tick()
  assert.deepEqual(Array.from(f.state.libraryFiles, item => item.id), ['82'])
  assert.equal(f.state.folders[0].directFileCount, 1)
  assert.equal(f.state.currentFolderId, '45')
 } finally { f.app.unmount() }
})

test('旧搜索失败不会隐藏当前加载状态或提示当前结果失败', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.libraryKeyword = '旧关键词'
  f.state.loadLibraryFiles()
  const first = f.calls('list').at(-1)
  f.state.libraryKeyword = '新关键词'
  f.state.loadLibraryFiles()
  const second = f.calls('list').at(-1)
  assert.equal(second.data.folderId, null)
  first.fail({ msg: '旧搜索失败' })
  first.complete?.()
  await tick()
  assert.equal(f.state.libraryLoading, true)
  assert.equal(f.state.libraryFilesLoadError, '')
  assert.equal(f.toasts.length, 0)
  f.respond(second, [{ id: '83', originalName: '新结果.pdf' }])
  await tick()
  assert.equal(f.state.libraryLoading, false)
  assert.equal(f.state.libraryFiles[0].id, '83')
 } finally { f.app.unmount() }
})

test('换项目后只使用新窗口的根目录和最近一次目录树计数', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  const oldTree = f.calls('list').find(request => request.url.endsWith('/folders/list'))
  f.respond(oldTree, [{ id: '46', name: '旧项目目录' }])
  await tick()
  const oldCount = f.calls('list').find(request => request.data.folderId === '46')
  const oldRootCount = f.calls('list').at(-2)
  f.state.selectFolder('46')
  f.storage.sysParams = { yzProjectId: '200' }
  f.uni.$emit('onChangeProject')
  f.state.openManagerDialog()
  const newRoot = f.calls('list').at(-1)
  assert.equal(newRoot.data.folderId, '')
  const newTree = f.calls('list').filter(request => request.url.endsWith('/folders/list')).at(-1)
  f.respond(newTree, [{ id: '47', name: '新项目目录' }])
  await tick()
  const [newRootCount, newFolderCount] = f.calls('list').slice(-2)
  f.respond(newRootCount, [{ id: '98' }])
  f.respond(newFolderCount, [{ id: '99' }])
  await tick()
  f.respond(oldRootCount, [{ id: '92' }, { id: '93' }])
  f.respond(oldCount, [{ id: '91' }])
  await tick()
  assert.deepEqual(Array.from(f.state.folders, item => item.id), ['47'])
  assert.equal(f.state.rootDirectFolderFileCount, 1)
  assert.equal(f.state.rootFolderFileCount, 2)
  assert.equal(f.state.foldersLoading, false)
 } finally { f.app.unmount() }
})

test('后台缩略图回执只用于发起请求的列表', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  const first = f.calls('list').at(-1)
  f.respond(first, [{ id: '90', originalName: '照片.png' }])
  await tick()
  f.respond(f.calls('resolve').at(-1), [{ fileId: '90', url: '/protected', mode: 'LOCAL_STREAM', mimeType: 'image/png' }])
  await tick()
  assert.equal(f.downloads.length, 1)
  f.state.libraryKeyword = '照片'
  f.state.loadLibraryFiles()
  f.respond(f.calls('list').at(-1), [{ id: '90', originalName: '当前照片.png' }])
  await tick()
  f.downloads[0].success({ statusCode: 200, tempFilePath: 'old-preview-address' })
  assert.equal(f.state.libraryFiles[0].previewUrl, undefined)
  f.respond(f.calls('resolve').at(-1), [{ fileId: '90', url: '/public/current.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }])
  await tick()
  assert.equal(f.state.libraryFiles[0].previewUrl, '/api/public/current.png')
 } finally { f.app.unmount() }
})

test('重新打开时目录已不存在会从真实根目录重新读取', async () => {
 const f = fixture()
 try {
  f.state.currentFolderId = '46'
  f.state.openManagerDialog()
  const unavailable = f.calls('list').at(-1)
  assert.equal(unavailable.data.folderId, '46')
  f.respond(f.calls('list').find(request => request.url.endsWith('/folders/list')), [{ id: '47', name: '保留目录' }])
  await tick()
  const roots = f.calls('list').filter(request => request.data.folderId === '')
  assert.equal(roots.length, 2) // 一次读取列表，一次刷新目录计数。
  f.respond(roots[0], [{ id: '95', originalName: '根目录文件.pdf' }])
  f.respond(unavailable, [{ id: '96' }])
  await tick()
  assert.equal(f.state.currentFolderId, '')
  assert.equal(f.state.libraryFiles[0].id, '95')
 } finally { f.app.unmount() }
})

test('同一个文件在新窗口重新选中时只使用新窗口的预览回执', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  f.state.toggleDialogFile({ id: '90', originalName: '旧回显.png' })
  const old = f.calls('resolve').at(-1)
  // 公共请求先交付回执，新窗口打开后才运行 Promise 后续逻辑。
  old.success({ code: 200, data: [{ fileId: '90', originalName: '过期名称.png', url: '/old.png' }] })
  f.state.openManagerDialog()
  f.state.toggleDialogFile({ id: '90', originalName: '当前回显.png' })
  const current = f.calls('resolve').at(-1)
  await tick()
  assert.equal(f.state.dialogFiles[0].name, '当前回显.png')
  assert.equal(f.state.dialogFiles[0].previewUrl, '')
  f.respond(current, [{ fileId: '90', originalName: '当前回显.png', url: '/current.png', mode: 'PUBLIC_URL', mimeType: 'image/png' }])
  await tick()
  assert.equal(f.state.dialogFiles[0].previewUrl, '/api/current.png')
 } finally { f.app.unmount() }
})

test('旧目录树回执不能重置当前目录或发出一批过期计数查询', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  const old = f.calls('list').find(request => request.url.endsWith('/folders/list'))
  f.state.loadFolders()
  const current = f.calls('list').at(-1)
  f.respond(current, [{ id: '47', name: '实际目录' }])
  await tick()
  f.state.selectFolder('47')
  const requestCount = f.calls('list').length
  old.success({ code: 200, data: [{ id: '46', name: '旧目录' }] })
  await tick()
  assert.equal(f.state.currentFolderId, '47')
  assert.deepEqual(Array.from(f.state.folders, item => item.id), ['47'])
  assert.equal(f.calls('list').length, requestCount)
 } finally { f.app.unmount() }
})

test('迟到的批量计数不会盖掉已打开目录的数量，其他目录仍更新', async () => {
 const f = fixture()
 try {
  f.state.openManagerDialog()
  const tree = f.calls('list').find(request => request.url.endsWith('/folders/list'))
  f.respond(tree, [
   { id: '46', name: '父目录', fileCount: 1 },
   { id: '47', parentId: '46', name: '子目录', fileCount: 0 },
   { id: '48', name: '其他目录', fileCount: 0 }
  ])
  await tick()
  const [rootCount, parentCount, childCount, otherCount] = f.calls('list').slice(-4)
  f.state.selectFolder('47')
  const openedChild = f.calls('list').at(-1)
  f.respond(openedChild, [{ id: '90' }, { id: '91' }])
  await tick()
  assert.equal(f.state.folders.find(folder => folder.id === '47').directFileCount, 2)
  f.respond(rootCount, [{ id: '92' }])
  f.respond(parentCount, [{ id: '93' }])
  f.respond(childCount, [])
  f.respond(otherCount, [{ id: '94' }])
  await tick()
  assert.deepEqual(Array.from(f.state.folders, folder => [folder.id, folder.fileCount]), [['46', 3], ['47', 2], ['48', 1]])
  assert.equal(f.state.rootFolderFileCount, 5)
  assert.equal(f.state.libraryFiles.length, 2)
 } finally { f.app.unmount() }
})

test('目录列表先返回时保留已确认的文件数，后续目录计数可以刷新', async () => {
 const f = fixture()
 try {
  f.state.currentFolderId = '46'
  f.state.openManagerDialog()
  const tree = f.calls('list').find(request => request.url.endsWith('/folders/list'))
  f.respond(f.calls('list').at(-1), [{ id: '90' }, { id: '91' }])
  await tick()
  f.respond(tree, [{ id: '46', name: '当前目录', fileCount: 0 }])
  await tick()
  assert.equal(f.state.folders[0].directFileCount, 2)
  const [rootCount, folderCount] = f.calls('list').slice(-2)
  f.respond(rootCount, [])
  f.respond(folderCount, [{ id: '90' }])
  await tick()
  assert.equal(f.state.folders[0].directFileCount, 1)
  assert.equal(f.state.rootFolderFileCount, 1)
 } finally { f.app.unmount() }
})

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

test('上传占用剩余名额，复用文件和上传结果合计不能超过字段上限', async () => {
 const f = fixture()
 try {
  f.props.maxCount = 2
  await nextTick()
  f.state.openManagerDialog()
  const upload = f.state.uploadChosenFiles([file])
  await tick()
  f.state.toggleDialogFile({ fileId: '81', name: '先选.pdf' })
  f.state.toggleDialogFile({ fileId: '82', name: '超出上限.pdf' })
  f.respond(f.calls('upload-plan')[0], plan)
  await tick()
  f.transfers[0].success({ data: { code: 200 } })
  await tick()
  f.respond(f.calls('complete')[0], { fileId: plan.fileId, name: file.name })
  await upload
  f.state.confirmManagerDialog()
  assert.equal(f.events.length, 1)
  assert.deepEqual(Array.from(f.events[0], item => item.fileId), ['81', plan.fileId])
  assert.equal(f.toasts.at(-1)?.title, '已达到文件数量上限')
 } finally { f.app.unmount() }
})

test('部分文件取消裁切后，释放的名额可以继续从文件库选择', async () => {
 let finishSecondCrop
 const secondFile = { ...file, name: '第二个文件.pdf' }
 const f = fixture({ cropImageFile: value => value === file
  ? Promise.resolve(null)
  : new Promise(resolve => { finishSecondCrop = () => resolve(value) }) })
 try {
  f.props.maxCount = 2
  await nextTick()
  f.state.openManagerDialog()
  const upload = f.state.uploadChosenFiles([file, secondFile])
  await tick()
  f.state.toggleDialogFile({ fileId: '81', name: '复用.pdf' })
  f.state.toggleDialogFile({ fileId: '82', name: '超出上限.pdf' })
  assert.deepEqual(Array.from(f.state.dialogFiles, item => item.fileId), ['81'])
  finishSecondCrop()
  await tick()
  f.calls('upload-plan')[0].complete()
  await upload
  f.state.toggleDialogFile({ fileId: '82', name: '继续复用.pdf' })
  assert.deepEqual(Array.from(f.state.dialogFiles, item => item.fileId), ['81', '82'])
 } finally { f.app.unmount() }
})

test('上传完成回执慢于文件库刷新时，相同文件只保留一份选择', async () => {
 const f = fixture()
 try {
  f.props.maxCount = 2
  await nextTick()
  f.state.openManagerDialog()
  const upload = f.state.uploadChosenFiles([file])
  await tick()
  f.respond(f.calls('upload-plan')[0], plan)
  await tick()
  f.transfers[0].success({ data: { code: 200 } })
  await tick()
  const libraryItem = { fileId: plan.fileId, name: file.name }
  f.state.toggleDialogFile(libraryItem)
  f.respond(f.calls('complete')[0], libraryItem)
  await upload
  assert.deepEqual(Array.from(f.state.dialogFiles, item => item.fileId), [plan.fileId])
  assert.equal(f.state.dialogRemainingCount, 1)
 } finally { f.app.unmount() }
})

test('上传过程中字段上限缩小时，迟到的回执不会追加超限附件', async () => {
 const f = fixture()
 try {
  f.props.maxCount = 2
  await nextTick()
  f.state.openManagerDialog()
  f.state.toggleDialogFile({ fileId: '81', name: '保留.pdf' })
  const upload = f.state.uploadChosenFiles([file])
  await tick()
  f.respond(f.calls('upload-plan')[0], plan)
  await tick()
  f.transfers[0].success({ data: { code: 200 } })
  await tick()
  f.props.maxCount = 1
  await nextTick()
  f.respond(f.calls('complete')[0], { fileId: plan.fileId, name: file.name })
  await upload
  f.state.confirmManagerDialog()
  assert.equal(f.events.length, 1)
  assert.deepEqual(Array.from(f.events[0], item => item.fileId), ['81'])
  assert.equal(f.alerts.at(-1)?.content, '已达到文件数量上限')
  assert.equal(f.loading.includes('成功'), false)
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
