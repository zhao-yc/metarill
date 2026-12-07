/** 图片仍使用原公开上传协议；会话只在请求头发送，失效页面不接收迟到的上传地址。 */
export function uploadRichTextImage(blob, filename, progress, context) {
 return new Promise((resolve, reject) => {
  if (!context.isCurrent() || !context.headers.loginStateId) { reject(new Error('登录或编辑页面已失效，请重新进入。')); return }
  if (typeof File === 'undefined') { reject(new Error('当前环境不支持此富文本图片上传。')); return }
  const file = new File([blob], filename, { type: blob.type })
  let task, completed = false
  task = context.uploadFile({ url: context.baseUrl.replace(/\/$/, '') + '/admin/sys/upload/uploadImage', name: 'file', file, header: context.headers,
   success: response => {
    if (!context.isCurrent()) { reject(new Error('编辑页面已失效。')); return }
    let body
    try { body = typeof response.data === 'string' ? JSON.parse(response.data) : response.data } catch { reject(new Error('图片上传响应无效。')); return }
    if (response.statusCode !== 200 || body?.code !== 200 || typeof body.location !== 'string') { reject(new Error(body?.msg || '图片上传失败。')); return }
    try {
     const location = new URL(body.location, context.baseUrl.replace(/\/$/, '') + '/')
     if (!['http:', 'https:'].includes(location.protocol) || location.username || location.password) throw new Error()
     resolve(location.href)
    } catch { reject(new Error('图片上传地址无效。')) }
   }, fail: () => reject(new Error('图片上传失败，请重新选择。')),
   complete: () => { completed = true; if (task) context.onComplete(task) } })
  if (!completed) context.onStart(task)
  if (task && typeof task.onProgressUpdate === 'function') task.onProgressUpdate(event => { if (context.isCurrent()) progress(event.progress) })
 })
}
