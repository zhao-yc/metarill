import yzp from '@/common/yzp_runtime/yzp-runtime';
import { createRemoteRelationOptions } from '@/common/yzp_runtime/remoteRelationOptions';



/** 只复制发布依赖的平铺/原表名标量槽；缺失与null保留，错误容器交给后端拒绝，不发送其它缓存。 */
function originalFormParameters(source, fields) {
 const object = value => value !== null && typeof value === 'object' && !Array.isArray(value)
 const scalar = value => value === null || ['string', 'number', 'boolean'].includes(typeof value) ? value : {}
 // 先追踪当前尚不存在的筛选字段，再拒绝继承键，首次输入和清除均能使候选失效。
 const owns = (value, key) => Reflect.has(value, key) && Object.prototype.hasOwnProperty.call(value, key)
 if (!object(source)) return null
 const result = Object.create(null), flat = new Set(fields.map(item => item.field)), tables = new Map()
 for (const { field, table } of fields) {
  if (!tables.has(table)) tables.set(table, new Set())
  tables.get(table).add(field)
 }
 // 按根键合并，表名碰巧等于字段名时也保留原容器与标量语义，不依赖描述的排列。
 for (const key of new Set([...flat, ...tables.keys()])) {
  if (!owns(source, key)) continue
  if (tables.has(key) && object(source[key])) {
   const nested = Object.create(null)
   for (const field of tables.get(key)) if (owns(source[key], field)) nested[field] = scalar(source[key][field])
   result[key] = nested
  } else result[key] = flat.has(key) ? scalar(source[key]) : null
 }
 return result
}

/** 原管理端固定候选只在详情已初始化、可编辑且当前范围有效时加载。 */
export function createOriginalFixedDetailOptionsMixin({ endpoint, list, afterLoad }) {
 const views = new WeakMap()

 function loadOptions(page, view) {
  const inView = () => views.get(page) === view && view.current() && !page.readOnlyCondition
  if (!inView()) return
  const version = ++view.version
  const isCurrent = () => inView() && view.version === version
  yzp.request({
   url: endpoint,
   method: 'POST',
   sendSessionId: true,
   data: { formParameters: uni.getStorageSync(page.formParametersName) },
   isCurrent,
   success(result) {
    if (!isCurrent()) return
    if (result.code == 200) {
     page[list] = result.data || []
     afterLoad?.(page)
    } else {
     uni.showModal({ showCancel: false, content: result.msg })
    }
   }
  })
 }

 return {
  watch: {
   readOnlyCondition: {
    flush: 'sync',
    handler(readOnly) {
     const view = views.get(this)
     if (!view?.current()) return
     // 先使旧回执失效，待本轮表单和权限状态稳定后只补载一次。
     const version = ++view.version
     if (readOnly) {
      this[list] = []
      return
     }
     this.$nextTick(() => {
      if (view.version === version) loadOptions(this, view)
     })
    }
   }
  },
  methods: {
   initOriginalFixedDetailOptions() {
    // 沿用先权限、后详情的初始化顺序。恢复编辑不会重读实体或覆盖草稿。
    const view = { current: yzp.captureOriginalDetailContext(this), version: 0 }
    views.set(this, view)
    this[list] = []
    loadOptions(this, view)
   }
  }
 }
}

/** 为原zxz绑定固定候选端点；只管理视图状态，不修改实体、筛选值或页面布局。 */
export function createOriginalRemoteOptionsMixin(definitions = [], owner = 'entity', { originalHost = false } = {}) {
 const initial = () => ({ records: [], selected: [], loading: false, hasMore: true, blocked: false, message: '', revision: 0 })
 return {
  data() { return { originalRemoteOptions: Object.fromEntries(definitions.map(definition => [definition.id, initial()])) } },
  created() {
   this._originalRemoteAlive = true; this._originalRemoteControllers = new Map(); this._originalRemoteOpened = new Set(); this._originalRemoteMessages = new Map()
   // 列表的首次 initLists 负责用整组默认筛选读回，详情仍按实体变化实时读取。
   const canWatch = () => this._originalRemoteAlive && (owner !== 'filters' || !this._originalListApplyingDefaults)
   for (const definition of definitions) {
    const controller = createRemoteRelationOptions({ request: options => yzp.request(options), getContext: () => this.originalRemoteContext(definition), onChange: state => {
     if (!this._originalRemoteAlive) return
     const revision = this.originalRemoteOptions[definition.id].revision
     this.originalRemoteOptions[definition.id] = { ...state, revision }; this[definition.list] = state.records
     // 复用原错误弹窗；后台初始化不弹窗，不让失败回执清空已选值。
     if (!state.message) this._originalRemoteMessages.delete(definition.id)
     else if (this._originalRemoteOpened.has(definition.id) && this.originalRemoteContext(definition).authenticated && this._originalRemoteMessages.get(definition.id) !== state.message) {
      this._originalRemoteMessages.set(definition.id, state.message); uni.showModal({ showCancel: false, content: state.message })
     }
    } })
    this._originalRemoteControllers.set(definition.id, controller)
    this.$watch(() => this[owner]?.[definition.field], value => { if (canWatch()) controller.setValue(value) }, { deep: true, flush: 'sync' })
    this.$watch(() => JSON.stringify(this.originalRemoteContext(definition)), () => {
     if (!canWatch()) return
     this.originalRemoteOptions[definition.id].revision++; this._originalRemoteOpened.delete(definition.id); this._originalRemoteMessages.delete(definition.id)
     controller.setValue(this[owner]?.[definition.field])
    }, { flush: 'sync' })
   }
  },
  mounted() {
   this._originalRemoteIdentity = () => {
    if (!this._originalRemoteAlive) return
    for (const definition of definitions) { this.originalRemoteOptions[definition.id].revision++; this._originalRemoteOpened.delete(definition.id); this._originalRemoteMessages.delete(definition.id); this._originalRemoteControllers.get(definition.id).refresh() }
   }
   for (const event of ['onChangeProject', 'onLogin', 'onLogout']) uni.$on(event, this._originalRemoteIdentity)
  },
  onUnload() { this.disposeOriginalRemoteOptions() },
  beforeUnmount() { this.disposeOriginalRemoteOptions() },
  methods: {
   /** 所有范围均由生成时声明，身份仅用于隔离迟到响应，不能替代服务端权限。 */
   originalRemoteContext(definition) {
    const login = uni.getStorageSync('loginStateId'), permissions = this.permissionsReady, record = this.recordReady, id = this.id, loaded = this.loadEntitySuccess, entityId = this.entity?.id
    // 原平台页没有新宿主的ready字段；明确选择兼容模式，既有记录仍须实际回读同一字符串ID。
    const ready = owner !== 'entity' || Boolean(originalHost ? !id || loaded && typeof entityId === 'string' && entityId === id : this._alive && permissions && (!id || record))
    // 生成列表没有详情缓存键。联动候选使用原筛选框的草稿，仍只投影发布的依赖。
    const form = definition.formFields?.length ? {
     formParameters: originalFormParameters(
      definition.formFromEntity ? { [definition.formFields[0].table]: this[owner] }
       : owner === 'filters' && !this.formParametersName ? this.filters : uni.getStorageSync(this.formParametersName),
      definition.formFields)
    } : {}
    // 上游清空时保留已选项，候选等待当前实例再次回填。旧级联描述继续可用。
    const missingFormOutput = (definition.requiredFormOutputs ?? definition.requiredCascadeFields)?.some(field => {
     const value = this[owner]?.[field]
     return value == null || typeof value === 'string' && !value.trim()
    })
    const optionDetail = definition.includeOptionDetail === true ? { includeOptionDetail: true } : {}
    return { ...form, ...optionDetail, ...(missingFormOutput ? { missingFormOutput } : {}), endpoint: definition.endpoint, parentId: this.parent_id || null, targetParentId: definition.targetParentField ? this[owner]?.[definition.targetParentField] ?? '' : definition.sameParent ? this.parent_id || null : undefined, requireParent: definition.requireParent, requireTargetParent: definition.requireTargetParent, textParent: definition.textParent, textTargetParent: definition.textTargetParent, int32TargetParent: definition.int32TargetParent, sameParent: definition.sameParent, readonly: !!(definition.readonlyField && this[definition.readonlyField]), authenticated: !!login && ready && this._originalRemoteAlive, identity: JSON.stringify([login || '', uni.getStorageSync('sysParams') || {}, this.parent_id || '', owner === 'entity' ? [this.id || '', this._detailEpoch || 0, ready] : !!this.is_son_page]) }
   },
   /** 初始化只回读已选；展开后才分页，不预先拉完整候选集合。 */
   loadOriginalRemoteOptions(id) { const definition = definitions.find(item => item.id === id); if (this._originalRemoteAlive && definition) this._originalRemoteControllers.get(id).setValue(this[owner]?.[definition.field]) },
   /** 原展开、搜索和底部事件保持在同一个选择器内。 */
   openOriginalRemoteOptions(id) { if (!this._originalRemoteAlive) return; this.loadOriginalRemoteOptions(id); this._originalRemoteOpened.add(id); this._originalRemoteControllers.get(id)?.open() },
   searchOriginalRemoteOptions(id, value) { if (this._originalRemoteAlive) this._originalRemoteControllers.get(id)?.search(value) },
   moreOriginalRemoteOptions(id) { if (this._originalRemoteAlive) this._originalRemoteControllers.get(id)?.more() },
   /** 先失效再取消，卸载、身份与父范围改变不能让旧标签回填。 */
   disposeOriginalRemoteOptions() { if (!this._originalRemoteAlive) return; this._originalRemoteAlive = false; for (const controller of this._originalRemoteControllers.values()) controller.dispose(); this._originalRemoteControllers.clear(); for (const event of ['onChangeProject', 'onLogin', 'onLogout']) if (this._originalRemoteIdentity) uni.$off(event, this._originalRemoteIdentity) }
  }
 }
}
