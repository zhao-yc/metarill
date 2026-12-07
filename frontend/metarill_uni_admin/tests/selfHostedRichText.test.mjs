import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import vm from 'node:vm'

const read = path => readFile(new URL(path, import.meta.url), 'utf8')
const uploadSource = await read('../common/yzp_runtime/richTextEditor.js')
const { uploadRichTextImage } = await import('data:text/javascript;base64,' + Buffer.from(uploadSource).toString('base64'))
const page = await read('../pages/main/rtf/rtf.vue')
const editor = await read('../static/rich-text/editor.mjs')

function fixture(action, isDirty = false) {
 const messages = [], emitted = [], callbacks = new Map()
 const frame = { name: '', postMessage: (data, origin) => messages.push([data, origin]) }
 const window = { addEventListener() {}, removeEventListener() {} }
 const channel = {
  on: (name, fn) => callbacks.set(name, fn),
  off: name => callbacks.delete(name),
  emit: (name, value) => emitted.push([name, value])
 }
 const session = { loginStateId: 'session-a', sysParams: { projectId: '1' } }
 const uni = { getStorageSync: name => session[name], setNavigationBarTitle() {} }
 const code = page.split('<script>')[1].split('</script>')[0].replace(/^import .*$/gm, '')
  .replace('export default', 'globalThis.options =').replace('import.meta.env.BASE_URL', '"/management/"')
 const context = { window, document: { getElementById: () => frameNode, baseURI: 'https://local.test/' },
  URL, Blob, uni, setTimeout: () => 1, clearTimeout() {}, crypto: { getRandomValues: array => array.fill(1) } }
 const frameNode = { contentWindow: frame }
 vm.runInNewContext(code, context)
 const { options } = context
 const state = { ...options.data(), ...options.methods, getOpenerEventChannel: () => channel }
 options.onLoad.call(state, { action })
 callbacks.get('sendRtf')({ data: '<p>保持&nbsp;原样</p>' })
 if (isDirty) frame.name = JSON.stringify({ session: state._session, html: '<p>已修改</p>' })
 return { state, frame, session, emitted, callbacks, messages, close: () => options.onUnload.call(state) }
}

test('原预览不加载编辑器，打开后不编辑则逐字回传', () => {
 const preview = fixture('review')
 assert.equal(preview.state.editorUrl, '')
 preview.close()
 assert.deepEqual(preview.emitted, [])
 const edit = fixture('edit')
 assert.match(edit.state.editorUrl, /^https:\/\/local\.test\/management\/static\/rich-text\/editor\.html#/)
 assert.equal(edit.messages[0][0].html, '<p>保持&nbsp;原样</p>')
 edit.close()
 edit.close()
 assert.deepEqual(edit.emitted, [['onReceiveRtf', '<p>保持&nbsp;原样</p>']])
 assert.equal(edit.callbacks.size, 0)
})

test('关闭时使用即时草稿，账号切换后忽略旧草稿和异域消息', () => {
 const edit = fixture('edit', true)
 edit.state.receiveEditorMessage({ origin: 'https://other.test', source: edit.frame,
  data: { session: edit.state._session, type: 'draft', html: '伪造' } })
 assert.equal(edit.state.rtf, '<p>保持&nbsp;原样</p>')
 edit.close()
 assert.deepEqual(edit.emitted, [['onReceiveRtf', '<p>已修改</p>']])
 const switched = fixture('edit', true)
 switched.session.loginStateId = 'session-b'
 switched.close()
 assert.deepEqual(switched.emitted, [['onReceiveRtf', '<p>保持&nbsp;原样</p>']])
})

test('本地编辑器固定 GPL 和中文资源，图片使用原上传接口及认证头', async () => {
 assert.match(editor, /license_key: 'gpl'/)
 assert.match(editor, /language: 'zh-CN'/)
 assert.doesNotMatch(editor + page, /cdn\.tiny\.cloud|tiny-cloud\/config/)
 let uploaded, progress
 const context = {
  baseUrl: 'https://local.test/api/', headers: { loginStateId: 'existing-session', sysParams: '%7B%7D' },
  isCurrent: () => true, onStart() {}, onComplete() {},
  uploadFile(options) { uploaded = options; return { onProgressUpdate: listener => listener({ progress: 42 }) } }
 }
 const pending = uploadRichTextImage(new Blob(['照片'], { type: 'image/png' }), 'file.png', value => { progress = value }, context)
 assert.equal(uploaded.url, 'https://local.test/api/admin/sys/upload/uploadImage')
 assert.equal(uploaded.header.loginStateId, 'existing-session')
 assert.equal(uploaded.file.name, 'file.png')
 assert.equal(progress, 42)
 uploaded.success({ statusCode: 200, data: JSON.stringify({ code: 200, location: 'uploads/image.png' }) })
 await assert.doesNotReject(async () => assert.equal(await pending, 'https://local.test/api/uploads/image.png'))
})
