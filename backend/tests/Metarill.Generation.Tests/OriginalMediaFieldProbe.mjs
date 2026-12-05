import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { createRequire } from 'node:module'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'

const { compile } = createRequire(new URL('../../../frontend/metarill_uni_admin/package.json', import.meta.url))('vue')
const frontend = join(process.argv[2], 'frontend')
const source = await readFile(join(frontend, 'pages/yzp/customer-detail-101.vue'), 'utf8')
assert.ok(source.includes("return-type='object'"))
assert.ok(source.includes("file-mediatype='video' file-extname='mp4'"))
assert.ok(source.includes("file-mediatype='all'"))
assert.ok(source.includes("limit='9' v-model='entity.legacyGallery'"))
assert.ok(source.includes("class='base64img'"))
const pickerSource = await readFile(join(frontend, 'uni_modules/uni-file-picker/components/uni-file-picker/uni-file-picker.vue'), 'utf8')
const fileListSource = await readFile(join(frontend, 'uni_modules/uni-file-picker/components/uni-file-picker/upload-file.vue'), 'utf8')

/** 挂载完整包中的原附件列表，按 H5 条件编译并检查实际链接。 */
async function verifyAttachmentLinks() {
 const files = [
  {name:'旧附件.pdf', url:' https://legacy.example.test/old.pdf '},
  {name:'新附件.pdf', url:'/api/admin/sys/file-library/public-content/9007199254740993', status:'success'},
  {name:'待上传.pdf', url:'https://legacy.example.test/pending.pdf', status:'ready'},
  {name:'上传失败.pdf', url:'https://legacy.example.test/error.pdf', status:'error'},
  {name:'无效地址.pdf', url:'https://'},
  {name:'脚本.pdf', url:'javascript:void(0)'},
  {name:'外站地址.pdf', url:'//external.example.test/api/admin/sys/file-library/public-content/1'},
  {name:'保护文件.pdf', url:'/api/admin/sys/file-library/protected-content/1'}
 ]
 const template = fileListSource.match(/<template>([\s\S]*?)<\/template>/)[1]
 const script = fileListSource.match(/<script>([\s\S]*?)<\/script>/)[1]
 const wrapper = '<template><attachment-list :files-list="filesList" :readonly="true" /></template><script>export default {props:["filesList"]}</script>'
 for (const [h5, api, expected] of [
  [true, '/metarill/api', 'https://app.example.test/metarill/api/admin/sys/file-library/public-content/9007199254740993'],
  [true, 'http://127.0.0.1:8088/api', 'http://127.0.0.1:8088/api/admin/sys/file-library/public-content/9007199254740993'],
  [false, '/api', null]
 ]) {
  const conditional = (_, inverse, body) => h5 !== Boolean(inverse) ? body : ''
  const markup = template.replace(/<!-- #if(n?)def H5 -->([\s\S]*?)<!-- #endif -->/g, conditional)
  const source = script.replace(/^[\t ]*\/\/ #if(n?)def H5\r?\n([\s\S]*?)^[\t ]*\/\/ #endif\r?\n/gm, conditional)
  const getApp = () => ({globalData:{environment:{base_url:api}}})
  const window = {location:{href:'https://app.example.test/metarill/#/pages/customer'}}
  const component = new Function('getApp','window',source.replace('export default','return'))(getApp,window)
  component.render = compile(markup, {isCustomElement: tag => tag === 'view' || tag === 'text'})
  const mounted = mountGenerated(wrapper,{filesList:files},null,{components:{'attachment-list':component}})
  const nodes = function* (root) { yield root; for (const child of root.children) yield* nodes(child) }
  try {
   await mounted.flush()
   const elements = [...nodes(mounted.tree)]
   const links = elements.filter(node => node.tag === 'a')
   assert.deepEqual(links.map(link => link.props.href), h5 ? ['https://legacy.example.test/old.pdf',expected] : [])
   for (const link of links) {
    assert.equal(link.props.target,'_blank')
    assert.equal(link.props.rel,'noopener noreferrer')
   }
   for (const file of files) assert.ok(mounted.text().includes(file.name), file.name)
   assert.equal(elements.some(node => String(node.props.class).includes('icon-del-box')), false)
  } finally { mounted.app.unmount() }
 }
}

await verifyAttachmentLinks()
const picks = []
const pickers = []
let fileMetadata = async file => ({ name: file.name })
const uniCloud = {
 config: { provider: 'fixture' },
 chooseAndUploadFile(options) {
  return new Promise(resolve => picks.push(async (res) => {
   const output = await options.onChooseFile(res)
   resolve(output)
   return output
  }))
 }
}
const pickerScript = pickerSource.match(/<script>([\s\S]+?)<\/script>/)[1]
 .replace(/^\s*import\s+[\s\S]*?\sfrom ['"][^'"\n]+['"]/gm, '')
 .replace('export default', 'return')
const picker = new Function('uniCloud', 'uploadImage', 'uploadFile', 'get_extname', 'get_files_and_is_max', 'get_file_data', pickerScript)(
 uniCloud, {}, {}, () => [], () => ({}), file => fileMetadata(file))
picker.mounted = function () { pickers.push(this) }
picker.template = '<view />'
const form = mountGenerated(source, {}, {}, {
 runtimeDirectory: join(frontend, 'common/yzp_runtime'), components: { 'uni-file-picker': picker }
})
const uploads = []
form.yzp.uploadSelectedFiles = (event, options, finish) => uploads.push({ event, options, finish })
const file = (id, extname = 'png') => ({ url: '/api/admin/sys/file-library/public-content/' + id, name: id + '.' + extname, extname })
try {
 await form.flush()
 form.state.entity.name = '旧附件'
 const existing = file('11'), photo = file('12'), gallery = file('13'), attachment = file('14', 'pdf'), video = file('15', 'mp4')
 form.state.entity.photo = [existing]
 form.state.entity.gallery = [existing]
 const selected = { tempFiles: [{ path: 'isolated-fixture' }] }
 form.state.photoFileSelect(selected)
 assert.equal(uploads[0].options.cropImages, true)
 assert.equal(uploads[0].options.isCurrent(), true)
 uploads[0].finish([photo])
 assert.deepEqual(plain(form.state.entity.photo), [photo])
 form.state.photoPickerChange(null)
 assert.equal(form.state.entity.photo, null)
 assert.equal(uploads[0].options.isCurrent(), false)
 form.state.photoFileSelect(selected)
 uploads[1].finish([photo])
 form.state.galleryFileSelect(selected)
 uploads[2].finish([gallery])
 assert.equal(uploads[2].options.cropImages, true)
 assert.deepEqual(plain(form.state.entity.gallery), [existing, gallery])
 form.state.documentFileSelect(selected)
 uploads[3].finish([attachment])
 form.state.videoFileSelect(selected)
 uploads[4].finish([video])
 assert.equal(uploads[4].options.cropImages, false)

 await form.state.saveEntity()
 await form.flush()
 const write = form.writes().at(-1)
 assert.ok(write)
 assert.deepEqual(plain(write.options.data.photo), [photo])
 assert.deepEqual(plain(write.options.data.gallery), [existing, gallery])
 assert.deepEqual(plain(write.options.data.document), [attachment])
 assert.deepEqual(plain(write.options.data.video), [video])

 form.state.photoFileSelect(selected)
 form.state.photoFileSelect(selected)
 assert.equal(uploads[5].options.isCurrent(), false)
 assert.equal(uploads[6].options.isCurrent(), true)
 uploads[6].finish([photo])
 uploads[5].finish([file('16')])
 assert.deepEqual(plain(form.state.entity.photo), [photo])
 form.state.photoFileSelect(selected)
 form.setProps({ parentReadOnlyCondition: true })
 await form.flush()
 assert.equal(uploads[7].options.isCurrent(), false)
 uploads[7].finish([file('17')])
 assert.deepEqual(plain(form.state.entity.photo), [photo])

 // 打开真实原选择器后切换会话；晚到的文件不能落到新会话。
 form.setProps({ parentReadOnlyCondition: false })
 await form.flush()
 const documents = pickers.find(control => control.fileMediatype === 'all')
 const nativeSelection = (...names) => ({ tempFiles: names.map(name => ({ name })), tempFilePaths: names })
 documents.choose()
 form.storage.loginStateId = '新会话'
 assert.equal((await picks.shift()(nativeSelection('旧文件.pdf'))).tempFiles.length, 0)
 assert.equal(uploads.length, 8)

 // 原组件可能等待文件信息；中途失效时，之前处理好的文件也不能进入预览。
 let finishMetadata
 fileMetadata = file => file.name === '二.pdf' ? new Promise(resolve => { finishMetadata = resolve }) : { name: file.name }
 const initialNames = documents.files.map(item => item.name)
 documents.choose()
 const pending = picks.shift()(nativeSelection('一.pdf', '二.pdf'))
 await Promise.resolve()
 assert.equal(typeof finishMetadata, 'function')
 form.storage.sysParams = { yzProjectId: '101' }
 finishMetadata({ name: '二.pdf' })
 assert.equal((await pending).tempFiles.length, 0)
 assert.equal(uploads.length, 8)
 assert.deepEqual(documents.files.map(item => item.name), initialNames)

 // 当前批次仍由原详情转给 Metarill 上传。服务空间已配置时也只发一次。
 fileMetadata = async file => ({ name: file.name })
 assert.ok(pickers.length >= 4 && pickers.every(control => !control.autoUpload))
 documents.choose()
 assert.equal((await picks.shift()(nativeSelection('当前文件.pdf'))).tempFiles.length, 0)
 assert.equal(uploads.length, 9)
 assert.equal(uploads[8].event.tempFiles[0].name, '当前文件.pdf')
 assert.equal(uploads[8].options.isCurrent(), true)
} finally {
 form.app.unmount()
}
