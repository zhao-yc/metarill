// SPDX-License-Identifier: GPL-2.0-or-later
// 独立 TinyMCE 文档只接收 HTML 和文件，通过浏览器消息接入宿主。
const origin = location.origin
const session = location.hash.slice(1)
const uploads = new Map()
let editor
let sequence = 0
let mounted = false
let applying = false
let pendingHtml = ''

function notify(type, data = {}) {
 parent.postMessage({ session, type, ...data }, origin)
}

function publishDraft() {
 if (!editor || applying || !editor.isDirty()) return
 // 浏览器返回时宿主可同步读取最近一次草稿，避免最后一个 input 消息尚未投递。
 const html = editor.getContent()
 window.name = JSON.stringify({ session, html })
 notify('draft', { html })
}

function upload(blobInfo, progress) {
 const id = ++sequence
 return new Promise((resolve, reject) => {
  uploads.set(id, { resolve, reject, progress })
  notify('upload', { id, file: blobInfo.blob(), filename: blobInfo.filename() })
 })
}

async function start() {
 if (mounted) return
 mounted = true
 try {
  if (!globalThis.tinymce) throw new Error('TinyMCE 资源未就绪')
  ;[editor] = await globalThis.tinymce.init({
   target: document.getElementById('editor'),
   base_url: new URL('./tinymce', location.href).href,
   suffix: '.min', license_key: 'gpl',
   height: 600, branding: false, promotion: false,
   language: 'zh-CN', language_url: new URL('./zh-CN.js', location.href).href,
   contextmenu: 'copy paste | link image inserttable | cell row column deletetable',
   style_formats: [{ title: '首行缩进', block: 'p', styles: { 'text-indent': '2em' } }],
   style_formats_merge: true,
   plugins: 'preview anchor autolink charmap codesample emoticons image link lists media searchreplace table visualblocks wordcount fullscreen code',
   toolbar: 'undo redo | styles | fontfamily | fontsize | bold italic underline strikethrough forecolor backcolor | link image media table | align lineheight | numlist bullist indent outdent | emoticons charmap | removeformat fullscreen code preview',
   font_family_formats: "微软雅黑='微软雅黑';宋体='宋体';黑体='黑体';仿宋='仿宋';楷体='楷体';隶书='隶书';幼圆='幼圆';Andale Mono=andale mono,times;Arial=arial,helvetica,sans-serif;Arial Black=arial black,avant garde;Book Antiqua=book antiqua,palatino;Comic Sans MS=comic sans ms,sans-serif;Courier New=courier new,courier;Georgia=georgia,palatino;Helvetica=helvetica;Impact=impact,chicago;Symbol=symbol;Tahoma=tahoma,arial,helvetica,sans-serif;Terminal=terminal,monaco;Times New Roman=times new roman,times;Trebuchet MS=trebuchet ms,geneva;Verdana=verdana,geneva;Webdings=webdings;Wingdings=wingdings",
   convert_urls: false, images_upload_handler: upload,
  })
  applyContent(pendingHtml)
  editor.on('input change Undo Redo SetContent ExecCommand', publishDraft)
  editor.on('FullscreenStateChanged', event => notify('fullscreen', { enabled: event.state }))
  notify('ready')
 } catch {
  notify('error')
 }
}

function applyContent(html) {
 if (!editor) return
 applying = true
 try {
  editor.resetContent(html)
  window.name = ''
 } finally {
  applying = false
 }
}

window.addEventListener('message', event => {
 if (event.source !== parent || event.origin !== origin || event.data?.session !== session) return
 const message = event.data
 if (message.type === 'load' && typeof message.html === 'string') {
  pendingHtml = message.html
  if (editor) applyContent(pendingHtml)
  else if (!mounted) start()
  return
 }

 const request = uploads.get(message.id)
 if (!request) return
 if (message.type === 'upload-progress') request.progress(message.progress)
 if (message.type === 'upload-result') {
  uploads.delete(message.id)
  if (message.error) request.reject(new Error(message.error))
  else request.resolve(message.url)
 }
})
