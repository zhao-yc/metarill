const clone = value => JSON.parse(JSON.stringify(value))
const busy = new Set(['previewing', 'confirming', 'applying', 'verifying'])
const operations = new Set(['createTable', 'addColumn', 'modifyColumn', 'dropTable', 'dropColumn'])
const hasText = value => typeof value === 'string' && value.trim().length > 0

/** 只登记属于原计划的执行记录。失败记录可以包含已经执行的部分语句。 */
function matchesJournal(journal, plan) {
  return journal?.planId === plan.id && journal.database === plan.database &&
    Number.isSafeInteger(journal.appliedStatements) && journal.appliedStatements >= 0 &&
    journal.appliedStatements <= plan.changes.length &&
    (journal.succeeded === false || journal.succeeded === true && journal.appliedStatements === plan.changes.length)
}

/** 结构工作台只发送服务器原计划；每次确认最多执行一次，执行后预览仅核验，不自动重试 DDL。 */
export function createSchemaSyncWorkbench({ projectId, tableId, operation, objectId, request, confirm, isCurrent = () => true, onChange = () => {} }) {
  if (!/^[1-9][0-9]*$/.test(projectId || '') || (tableId && !/^[1-9][0-9]*$/.test(tableId))) throw new Error('项目或配置表标识无效')
  const scoped = Boolean(operation || objectId)
  if (scoped && (!operations.has(operation) || !/^[1-9][0-9]*$/.test(objectId || ''))) throw new Error('定向结构操作或配置标识无效')
  const scope = scoped ? { projectId, operation, objectId } : { projectId, ...(tableId ? { tableId } : {}) }
  const endpoint = scoped ? '/admin/sys/database/operation' : '/admin/sys/database'
  let disposed = false, plan = null
  const state = { phase: 'idle', plan: null, journal: null, verification: null, message: '', error: '' }
  const current = () => !disposed && isCurrent()
  const emit = () => { if (current()) onChange(clone(state)) }
  const transition = phase => { state.phase = phase; emit() }
  const data = response => {
    if (!response || response.code !== 200) throw new Error(response && response.msg || '结构接口请求失败')
    return response.data
  }
  const readPreview = async () => {
    const value = data(await request(endpoint + '/preview', clone(scope)))
    const candidate = scoped ? value?.plan : value
    if (!candidate || ![candidate.id, candidate.provider, candidate.database, candidate.beforeFingerprint, candidate.desiredFingerprint].every(hasText) ||
      !Array.isArray(candidate.changes) || candidate.changes.some(change => !hasText(change?.sql)))
      throw new Error('结构计划响应无效，请重新预览')
    if (scoped && (!/^[0-9a-f]{32}$/.test(candidate.id) || typeof value.confirmation !== 'string' ||
      !/^[A-F0-9]{64}$/.test(value.confirmation))) throw new Error('定向结构计划的确认信息无效，请重新预览')
    return { plan: clone(candidate), confirmation: scoped ? value.confirmation : null }
  }
  return {
    getState: () => clone(state),
    dispose() { disposed = true; plan = null },
    async preview() {
      if (!current() || busy.has(state.phase)) return
      plan = null; Object.assign(state, { plan: null, journal: null, verification: null, error: '', message: '' }); transition('previewing')
      try {
        const value = await readPreview()
        if (!current()) return
        plan = value; state.plan = clone(value.plan)
        state.message = value.plan.changes.length ? '请核对目标数据库、差异和 SQL，再确认执行。' :
          scoped ? '所选操作无差异，无需执行。' : '当前受管结构与配置一致，无需执行。'
        transition('ready')
      } catch (error) { if (current()) { state.error = error.message; transition('error') } }
    },
    async apply() {
      if (!current() || state.phase !== 'ready' || !plan || !plan.plan.changes.length) return
      const { plan: original, confirmation } = clone(plan); transition('confirming')
      let approved
      try { approved = await confirm(clone(original)) } catch (error) { if (current()) { state.error = error.message; transition('ready') }; return }
      if (!current()) return
      if (!approved) { transition('ready'); return }
      // 提交前消费当前计划，迟到回调和连点不会再次执行；失败也必须先重新预览。
      plan = null; state.error = ''; state.message = ''; transition('applying')
      let succeeded = false
      try {
        const body = scoped ? { ...scope, planId: original.id, confirmation } : { projectId, plan: clone(original) }
        const response = await request(endpoint + '/apply', body)
        if (!current()) return
        const journal = response?.data ?? response?.map?.result ?? response?.map?.journal
        if (journal != null) {
          if (!matchesJournal(journal, original)) throw new Error('执行记录与已确认的结构计划不一致，请查看日志')
          state.journal = clone(journal)
        }
        if (!response || response.code !== 200) throw new Error(response && response.msg || '执行结果未知，请查看日志及核验结果')
        if (!state.journal || state.journal.succeeded !== true) throw new Error('结构执行未成功，请查看执行记录')
        succeeded = true
      } catch (error) { if (current()) state.error = error.message + '；DDL 可能已部分生效，不会自动重试。' }
      if (!current()) return
      transition('verifying')
      try {
        const verified = await readPreview()
        if (!current()) return
        const result = verified.plan
        // 新预览仍须核对原目标和原配置，配置漂移可能让其它范围的零差异看似成功。
        if (result.id === original.id || result.database !== original.database || result.provider !== original.provider ||
          result.desiredFingerprint !== original.desiredFingerprint)
          throw new Error('核验计划与原目标或配置不一致，请手动重新预览')
        state.verification = result
        const remaining = result.changes.length
        state.message = remaining ? '核验仍有 ' + remaining + ' 项差异。请检查执行记录后手动重新预览。' :
          !succeeded ? '已读取原范围结构，当前无差异。请核对执行日志。' :
          scoped ? '再次读取数据库后，所选操作已无差异。' : '再次读取数据库后，当前受管结构与配置一致。'
        transition(succeeded && remaining === 0 ? 'complete' : 'error')
      } catch (error) {
        if (current()) { state.error += (state.error ? ' ' : '') + '执行后核验失败：' + error.message; transition('error') }
      }
    }
  }
}
