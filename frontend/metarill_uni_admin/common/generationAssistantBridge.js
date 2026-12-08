/** 三个原按钮各自确认单一动作；常规操作仅在线排队，不下载JSON、不接收目录。 */
export const generationAssistantActions = Object.freeze({
 'generate-project-config': '/admin/custom/index/generate_project_config',
 'sync-runtime': '/admin/custom/index/sync_runtime',
 'generate-all-page': '/admin/custom/index/generate_all_page'
})
const singlePage = 'generate-single-page'
const tablePages = 'generate-table-pages'
const titles = { 'generate-project-config': '生成项目配置', 'sync-runtime': '同步运行时', 'generate-all-page': '生成全部页面', [singlePage]: '生成代码', [tablePages]: '一键生成' }
const originalPageButtons = new Set(['1675705392114606082', '1868973686766198786'])
const originalTableButton = '1861242035055382529'
const objectId = /^[1-9][0-9]{0,18}$/
const knownAction = action => Object.hasOwn(titles, action)
/** 仅识别原首页直调或已登记的中央按钮，保留字符串表和页面标识。 */
export function getOriginalGenerationId(options, action = singlePage) {
 if (options?.method !== 'POST') return null
 const isTable = action === tablePages
 const route = '/admin/custom/config_' + (isTable ? 'table' : 'page') + '/generate_all'
 const matches = isTable ? options.data?.buttonId === originalTableButton : originalPageButtons.has(options.data?.buttonId)
 if (options.url === '/admin/sys/config_button/execute' && matches)
  return typeof options.data.entityId === 'string' ? options.data.entityId : ''
 if (options.url === route) return ''
 if (options.url?.startsWith(route + '?')) {
  const query = options.url.slice(route.length)
  return query.startsWith('?id=') && objectId.test(query.slice(4)) ? query.slice(4) : ''
 }
 return null
}
const uuid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/
const hash = /^[a-f0-9]{64}$/
const key = 'metarill-generation-pending-v1'
/** UUID只标识幂等请求，不充当凭据；跨端无crypto时仍由真实会话与服务器授权。 */
function requestId() { return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, c => { const n = Math.floor(Math.random() * 16); return (c === 'x' ? n : (n & 3) | 8).toString(16) }) }
/** 缓存只保存有界任务标识，不保存token、元数据、路径或命令。 */
function pending(uni) {
 const value = uni.getStorageSync(key)
 return Array.isArray(value) ? value.filter(item => item && uuid.test(item.requestId || '') &&
  uuid.test(item.bindingId || '') && /^[1-9][0-9]*$/.test(item.projectId || '') && knownAction(item.action) &&
  (item.action === singlePage ? typeof item.configPageId === 'string' && objectId.test(item.configPageId) : item.configPageId == null) &&
  (item.action === tablePages ? typeof item.configTableId === 'string' && objectId.test(item.configTableId) : item.configTableId == null)).slice(-20) : []
}
/** 原请求编号先落本机，网络结果未知时按原编号查询回执。 */
function save(uni, task) {
 const values = pending(uni).filter(item => item.requestId !== task.requestId)
 values.push(task)
 uni.setStorageSync(key, values.slice(-20))
}
function remove(uni, task) { uni.setStorageSync(key,pending(uni).filter(item => item.requestId !== task.requestId)) }
const taskStatuses = ['queued','leased','preview_ready','dependencies_required','failed','expired','awaiting_application','applied','rolled_back','manual_recovery']
const validTableChild = child => child &&
 (child.status === 'not_started' ? child.requestId == null : taskStatuses.includes(child.status) && uuid.test(child.requestId || '')) &&
 child.applied === (child.status === 'applied')
/** 回执必须属于本次项目/绑定/动作；只有明确applied三元组能显示完成。 */
function validate(view, task) {
 if (!view || view.requestId !== task.requestId || view.bindingId !== task.bindingId || view.projectId !== task.projectId)
  throw new Error('助手回执与当前任务不一致，请保留任务编号核查')
 if (task.action === tablePages) {
  const hasModel = view.model != null
  if (view.configTableId !== task.configTableId || !['queued','in_progress','applied','preview_ready','dependencies_required','failed','expired','rolled_back','manual_recovery','empty'].includes(view.status) ||
   !Array.isArray(view.pages) || view.pages.length > 2000 ||
   (view.status === 'empty') !== (!hasModel && view.pages.length === 0) ||
   hasModel && (view.pages.length !== 0 || !validTableChild(view.model) || view.model.configPageId != null) ||
   view.pages.some(page => !validTableChild(page) || typeof page.configPageId !== 'string' || !objectId.test(page.configPageId)) ||
   new Set(view.pages.map(page => page.configPageId)).size !== view.pages.length ||
   view.applied !== (view.status === 'applied') ||
   view.applied !== (hasModel ? view.model.applied : view.pages.length > 0 && view.pages.every(page => page.applied)))
   throw new Error('按表生成回执与当前表或逐页状态不一致，请保留原编号核查')
  return view
 }
 if (view.action !== task.action ||
  (view.configPageId ?? null) !== (task.configPageId ?? null) || !hash.test(view.requestSha256 || '') ||
  !taskStatuses.includes(view.status) ||
  !['not_applied','unknown','applied','rolled_back'].includes(view.outcome) || typeof view.applied !== 'boolean' ||
  view.applied !== (view.status === 'applied' && view.outcome === 'applied')) throw new Error('助手回执与当前任务不一致，请保留任务编号核查')
 return view
}
/** 每个页面实例保留自己的轮询；离开/切换身份立即阻断迟到提示，回到首页可恢复已登记UUID。 */
export function createGenerationAssistantBridge({ yzp, uni, projectId, isCurrent, schedule = setTimeout, cancelSchedule = clearTimeout, newRequestId = requestId }) {
 let stopped = false; const timers = new Set(); const watching = new Map()
 const starting = new Set()
 const current = () => !stopped && isCurrent() && /^[1-9][0-9]*$/.test(projectId)
 const error = message => { if (current()) yzp.showErrorModal(message) }
 const modal = content => { if (current()) uni.showModal({ title: '本地生成助手', content, showCancel: false }) }
 const call = (url, header, original) => new Promise((resolve,reject) => {
  const notStarted = message => {
   const failure = new Error(message)
   failure.rejectedBeforeQueue = true
   reject(failure)
  }
  if (!current()) { notStarted('当前项目已变化'); return }
  const transport = yzp.request({ url, method: original ? 'POST' : 'GET', ...(original?.data ? { data: original.data } : {}), header, sendSessionId: true, showError: false, showLoading: false, isCurrent: current,
   success: response => {
    if (!current()) return;
    if (response.code === 200) { resolve(response.data); return; }
    const failure = new Error(response.msg || '助手请求未完成');
    failure.rejectedBeforeQueue = response.code === 500 && response.map?.generationRejectedBeforeQueue === true;
    reject(failure);
   },
   fail: () => reject(new Error('网络结果未知，原任务编号已保留；返回首页仅查询，不重发动作')),
   complete: () => reject(new Error('未收到助手完整回执')) })
  // 登录检查在传输创建前退出时，既没有任务句柄也没有回调。
  if (!transport) notStarted('请求未发起')
 })
 /** 状态查询只有固定UUID路径；预览和依赖提示不能复用普通生成成功处理器。 */
 async function watch(task, initial = null, inContext = current) {
  if (!inContext() || watching.get(task.requestId)?.()) return
  // 首页可以立即接管已离开的详情任务，迟到的旧轮询不能释放新的查询。
  const owns = () => watching.get(task.requestId) === owns && inContext()
  const release = () => { if (watching.get(task.requestId) === owns) watching.delete(task.requestId) }
  watching.set(task.requestId, owns)
  let notified = false; const deadline = Date.now() + 16 * 60 * 1000
  const poll = async view => {
   if (!owns()) { release(); return }
   try {
    const table = task.action === tablePages
    const response = view || await call('/admin/sys/generation-assistant/' + (table ? 'table-requests/' : 'requests/') + task.requestId)
    // 离开原页面后保留任务编号，回到首页仍可只读查询。
    if (!owns()) { release(); return }
    view = validate(response, task)
    if (table && view.status === 'empty') { remove(uni,task); release(); modal('当前表没有配置页面。'); return }
    if (view.status === 'applied') { remove(uni,task); release(); uni.showToast({ title: titles[task.action] + '完成', icon: 'success' }); return }
    if (table && ['preview_ready','dependencies_required'].includes(view.status) && task.mode === 'preview') {
     remove(uni,task); release()
     modal((view.model ? '表级代码已返回预览。' : view.pages.length + ' 页已返回预览。') +
      '当前绑定为只预览，无法写入工程。任务：' + task.requestId)
     return
    }
    if (table && ['failed','expired','rolled_back','manual_recovery','dependencies_required'].includes(view.status)) {
     if (view.status !== 'manual_recovery') remove(uni,task)
     release()
     if (view.model) {
      const reason = {failed:'表级代码准备失败',expired:'任务已过期',rolled_back:'本次修改已恢复',manual_recovery:'本次应用结果待核查',dependencies_required:'请先处理预览要求的依赖'}[view.status]
      modal(reason + '。任务：' + task.requestId)
      return
     }
     const count = view.pages.filter(page => page.applied).length
     const remaining = view.pages.find(page => page.status === view.status) ??
      view.pages.find(page => !page.applied && page.status !== 'not_started')
     const reason = {failed:'页面准备失败',expired:'任务已过期',rolled_back:'当前页的修改已恢复',manual_recovery:'当前页结果待核查',dependencies_required:'请先处理预览要求的依赖'}[view.status]
     modal('已应用 ' + count + '/' + view.pages.length + ' 页。' + reason +
      (remaining ? '，页 ID：' + remaining.configPageId : '') + '。' +
      (view.status === 'failed' && typeof remaining?.configurationMessage === 'string' ? remaining.configurationMessage : '') +
      '任务：' + task.requestId)
     return
    }
    if (['failed','expired','rolled_back'].includes(view.status)) {
     remove(uni,task); release();
     const reason = view.status === 'rolled_back' ? '应用失败，本次修改已恢复' :
      view.status === 'expired' ? '任务已过期，未收到应用完成回执' : '本机准备失败，未应用';
     const configuration = view.status === 'failed' && typeof view.configurationMessage === 'string' ? view.configurationMessage : '';
     modal(reason + '。' + configuration + '任务：' + task.requestId);
     return;
    }
    if (view.status === 'manual_recovery') { release(); modal('应用结果未知或需人工核对，现场已保留，不会自动重跑。任务：' + task.requestId); return }
    if (['preview_ready','dependencies_required'].includes(view.status) && task.mode === 'preview') { remove(uni,task); release(); modal('预览已返回；当前绑定为只预览，无法写入工程。请在本机一次性明确授权后使用允许写入的绑定。任务：' + task.requestId); return }
    if (view.status === 'dependencies_required' && !notified) { notified = true; const required = view.preview?.requiredActions; modal('当前预览还需要分别确认：' + (Array.isArray(required) ? required.map(action => titles[action] || action).join('、') : '相关原按钮动作') + '。请按原按钮补做；助手仅合并同一快照下已确认且本机允许的动作，本任务继续查询回执。') }
    if (Date.now() >= deadline) { release(); modal('尚未收到最终应用回执，任务编号已保留。返回首页可继续查询：' + task.requestId); return }
    const timer = schedule(() => { timers.delete(timer); poll(null) },1000); timers.add(timer)
   } catch (failure) {
    const active = owns()
    release()
    if (active) error(failure.message + '；任务：' + task.requestId)
   }
  }
  await poll(initial)
 }
 /** 保留原按钮确认后才调用，选择绑定只在多设备时出现，不增加每次命令行步骤。 */
 async function start(action, original = null) {
  const inContext = () => current() && (typeof original?.isCurrent !== 'function' || original.isCurrent());
  if (!inContext()) return;
  let activeKey = null
  try {
   const scoped = action === singlePage || action === tablePages
   if (!knownAction(action) || (!scoped && original)) throw new Error('生成动作无效')
   const selectedId = scoped ? getOriginalGenerationId(original, action) : null
   if (scoped && !objectId.test(selectedId || '')) throw new Error('生成代码需要当前页面或表的有效标识')
   const scopeKey = action + ':' + (selectedId ?? '')
   if (starting.has(scopeKey)) return
   const originalTask = () => pending(uni).find(item => item.projectId === projectId && item.action === action &&
    (item.configPageId ?? item.configTableId ?? null) === selectedId)
   const existing = originalTask()
   if (existing) { await watch(existing, null, inContext); return }
   starting.add(scopeKey)
   activeKey = scopeKey
   // 选择助手期间对象可能发生变化，提前固定原点击标识和实际按钮。
   const scopedPost = original ? {
    url: original.url,
    ...(original.url === '/admin/sys/config_button/execute' ?
     { data: { buttonId: original.data.buttonId, entityId: selectedId } } : {})
   } : null
   const bindings = await call('/admin/sys/generation-assistant/bindings')
   if (!inContext()) return
   if (!Array.isArray(bindings) || bindings.length > 1000 || bindings.some(item => !uuid.test(item.bindingId || '') || item.projectId !== projectId || !['preview','apply'].includes(item.mode) || !Array.isArray(item.allowedActions) || item.allowedActions.some(action => !knownAction(action) || action === tablePages))) throw new Error('当前项目助手绑定响应无效')
   if (!bindings.length) throw new Error('当前项目尚无有效本机助手绑定。请先完成一次设备授权和本机目录/允许动作绑定，并启动助手；日常操作仍使用这里的原按钮')
   let binding = bindings[0]
   if (bindings.length > 1) { const index = await new Promise(resolve => uni.showActionSheet({ itemList: bindings.map(item => item.rootNamespace + ' · ' + item.bindingId.slice(0,8) + (item.mode === 'preview' ? '（只预览）' : '（允许写入）')), success: value => resolve(value.tapIndex), fail: () => resolve(-1) })); if (!Number.isInteger(index) || !bindings[index]) return; binding = bindings[index] }
   if (!inContext()) return
   // 助手选择期间另一页面可能已提交同一动作，先接着查它的原编号。
   const submitted = originalTask()
   if (submitted) { await watch(submitted, null, inContext); return }
   const task = { requestId: newRequestId(), bindingId: binding.bindingId, projectId, action,
    mode: binding.mode === 'apply' && binding.allowedActions.includes(action === tablePages ? singlePage : action) ? 'apply' : 'preview',
    ...(scoped ? action === tablePages ? { configTableId: selectedId } : { configPageId: selectedId } : {}) }
   if (!uuid.test(task.requestId)) throw new Error('请求编号无效')
   save(uni,task)
   let view
   try { view = await call(scopedPost ? scopedPost.url : generationAssistantActions[action],{ 'X-Yzp-Agent-Request-Id':task.requestId,'X-Yzp-Agent-Confirm':'true','X-Metarill-Assistant-Binding':task.bindingId },scopedPost) }
   catch (failure) {
    if (failure.rejectedBeforeQueue) {
     // 确认未发起传输或服务端明确未入队后，才释放原编号供下次确认。
     remove(uni, task);
     if (inContext()) error(failure.message);
     return;
    }
    if (inContext()) {
     error(failure.message + '；只查询原任务：' + task.requestId)
     watch(task, null, inContext)
    }
    return
   }
   if (inContext() && view?.status === 'queued') uni.showToast({title:'已排队，等待本机助手',icon:'none'})
   await watch(task, view, inContext)
  } catch (failure) { if (inContext()) error(failure.message) }
  finally { if (activeKey !== null) starting.delete(activeKey) }
 }
 return { start, resume: (include = () => true) => { for (const task of pending(uni).filter(item => item.projectId === projectId && include(item))) watch(task) }, stop: () => { stopped=true; for (const timer of timers) cancelSchedule(timer); timers.clear(); watching.clear() } }
}
