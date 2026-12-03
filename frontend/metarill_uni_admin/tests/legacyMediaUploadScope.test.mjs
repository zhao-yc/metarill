import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import vm from 'node:vm'
import * as relationRuntime from '../common/yzp_runtime/relationReadValues.js'

const source = await readFile(new URL('../common/yzp_runtime/yzp-runtime.js', import.meta.url), 'utf8')
const runtime = source.slice(source.indexOf('const TAB_BAR_PAGES')).replace('export default yzp;', 'globalThis.runtime=yzp;')
const tick = () => new Promise(resolve => setImmediate(resolve))
const event = (...paths) => ({ tempFilePaths: paths })

/** 使用实际上传运行时，只替换裁切、会话存储和 uni 上传回调。 */
function fixture(cropImageFile = async value => value) {
 const requests = [], notices = [], modals = [], revoked = []
 const storage = { loginStateId: '合成会话', sysParams: { yzProjectId: '101' } }
 let blob = 0
 const uni = {
  getStorageSync: key => storage[key],
  uploadFile: options => requests.push(options),
  showModal: value => modals.push(value),
  showToast: value => notices.push(value),
  showLoading() {}, hideLoading() {}
 }
 const context = { ...relationRuntime, uni, cropImageFile, setTimeout, clearTimeout,
  getApp: () => ({ globalData: { environment: { base_url: '/api' } } }),
  URL: { createObjectURL: () => 'blob:source-' + ++blob, revokeObjectURL: url => revoked.push(url) } }
 vm.runInNewContext(runtime, context)
 const success = (request, data) => {
  request.success({ data: JSON.stringify({ code: 200, data }) })
  request.complete?.()
 }
 return { yzp: context.runtime, storage, requests, notices, modals, revoked, success }
}

test('旧记录的裁切回执不会开始上传并会清理临时地址', async () => {
 let finishCrop, current = true
 const f = fixture(() => new Promise(resolve => { finishCrop = resolve }))
 const upload = f.yzp.uploadSelectedFiles({ tempFiles: [{ rawFile: { name: 'sample.png' } }] },
  { cropImages: true, isCurrent: () => current }, () => assert.fail('旧裁切不能回写'))
 current = false
 finishCrop({ path: 'blob:cropped', nativeObjectUrl: 'blob:cropped', isCroppedUploadFile: true })
 await tick()
 assert.equal(f.requests.length, 0)
 assert.equal((await upload).length, 0)
 assert.deepEqual(f.revoked.sort(), ['blob:cropped', 'blob:source-1'])
 assert.equal(f.yzp.getRequestLoadingState().pending.length, 0)
 assert.equal(f.notices.length, 0)
})

test('项目切换后批次中的下一文件不能使用新项目继续上传', async () => {
 const f = fixture()
 const upload = f.yzp.uploadSelectedFiles(event('/one', '/two'), () => assert.fail('旧项目回执不能回写'))
 assert.equal(f.requests.length, 1)
 assert.equal(JSON.parse(decodeURIComponent(f.requests[0].header.sysParams)).yzProjectId, '101')
 f.storage.sysParams = { yzProjectId: '102' }
 f.success(f.requests[0], { url: '/old' })
 await tick()
 assert.equal(f.requests.length, 1)
 assert.equal((await upload).length, 0)
 assert.equal(f.yzp.getRequestLoadingState().pending.length, 0)
 assert.equal(f.notices.length, 0)
})

test('失效的上传错误不打断当前页，有效批次仍按原顺序回写', async () => {
 const f = fixture()
 let current = true
 const stale = f.yzp.uploadSelectedFiles(event('/expired'), { isCurrent: () => current },
  () => assert.fail('旧批次不能回写'))
 current = false
 f.requests[0].fail({ errMsg: '旧错误' })
 f.requests[0].complete?.()
 await stale
 assert.equal(f.modals.length, 0)

 const completed = []
 const active = f.yzp.uploadSelectedFiles(event('/first', '/second'), value => completed.push(...value.map(item => item.url)))
 f.success(f.requests[1], { url: '/first-result' })
 await tick()
 assert.equal(f.requests[2].filePath, '/second')
 f.success(f.requests[2], { url: '/second-result' })
 assert.equal((await active).length, 2)
 assert.deepEqual(completed, ['/first-result', '/second-result'])
 assert.deepEqual(f.notices.map(value => value.title), ['上传成功'])
})
