/** 在模块初始化时建立精确路由索引，普通请求不扫描全部页面定义。 */
export function createPageWriteFilter(schema) {
  if (schema?.schemaVersion !== 1 || !schema.pages || typeof schema.pages !== 'object' || Array.isArray(schema.pages)) throw new Error('页面写入清单格式无效，请重新生成');
  const routes = new Map();
  Object.values(schema.pages).forEach(page => {
    routes.set('POST ' + page.route + '/add', page.createFields);
    routes.set('POST ' + page.route + '/update', page.updateFields);
    // 原详情页删除会提交完整实体；严格删除 DTO 只接收标识。
    routes.set('DELETE ' + page.route, ['id']);
  });
  /** 只裁剪已登记标准写请求；不修改调用者实体，不为缺失字段补值。 */
  return function filterPageWriteData(url, method, data) {
    const key = String(method || 'GET').toUpperCase() + ' ' + String(url || '').split(/[?#]/)[0];
    const fields = routes.get(key);
    if (!fields || data === null || typeof data !== 'object' || Array.isArray(data)) return data;
    return Object.fromEntries(fields.filter(field => Object.prototype.hasOwnProperty.call(data, field)).map(field => [field, data[field]]));
  };
}

const detailRequests = new WeakMap();

/** 同一详情实例的读写和回执共用视图状态，重新进入后重新建立。 */
function originalDetailState(page) {
  if (!detailRequests.has(page)) detailRequests.set(page, {});
  return detailRequests.get(page);
}

/** 原详情重新进入或关闭时，废弃旧读取、保存回执和待续操作。 */
export function resetOriginalDetailRequests(page) {
  detailRequests.delete(page);
}

/** 保证权限刷新、表单校验和读取回调仍绑定原记录、父级及会话。 */
export function captureOriginalDetailContext(page, getIdentity) {
  const state = originalDetailState(page);
  const { id, parent_id: parent } = page;
  const identity = getIdentity();
  return () => detailRequests.get(page) === state && page.id === id && page.parent_id === parent && getIdentity() === identity;
}

/** 同一详情只校验一份当前草稿，过期值的成功或失败均不能触发当前保存。 */
export async function validateOriginalDetail(page, onValid, onError, getIdentity) {
  const detail = originalDetailState(page);
  const current = captureOriginalDetailContext(page, getIdentity);
  if (detail.validation?.()) return;
  detail.validation = current;
  const available = () => detail.validation === current && current() &&
    !page.readOnlyCondition && !detail.save?.pending && !detail.action;
  try {
    while (available()) {
      // 原控件先同步显隐及模型，结果返回后再检查这次校验读取的值。
      await page.$nextTick();
      const form = page.$refs?.entityForm;
      if (!available() || !form) return;
      const values = JSON.stringify(page.entity);
      let failure;
      try { await form.validate(); } catch (error) { failure = { error }; }
      if (!available() || page.$refs?.entityForm !== form) return;
      if (values !== JSON.stringify(page.entity)) continue;
      if (failure) throw failure.error;
      return onValid();
    }
  } catch (error) {
    if (detail.validation === current && current()) onError(error);
  } finally {
    if (detail.validation === current) delete detail.validation;
  }
}

/** 保留原请求配置，只把同一视图的最新详情回执交给表单。 */
export function requestOriginalDetail(page, options, { request, getIdentity }) {
  const state = originalDetailState(page);
  const inContext = captureOriginalDetailContext(page, getIdentity);
  const id = page.id;
  const read = Symbol();
  state.read = read;
  const current = () => state.read === read && inContext() && !state.save?.pending && !state.action &&
    (typeof options.isCurrent !== 'function' || options.isCurrent());
  return request({
    ...options,
    isCurrent: current,
    success(result) {
      if (!current()) return;
      const response = result.code == 200 && (typeof result.data?.id !== 'string' || result.data.id !== id)
        ? { code: 500, msg: '详情返回记录与当前页面不一致，请刷新后重试' }
        : result;
      options.success?.(response, current);
    },
    fail(error) { if (current()) options.fail?.(error); },
    complete(result) { if (current()) options.complete?.(result); }
  });
}

/** 删除和复制确认、发起与回执使用相同的记录、父级及会话。 */
export function confirmOriginalDetailAction(page, { operation, url, notifyMenu, allowReadOnly = false },
  { getIdentity, request, showModal, hasPagePermission }) {
  const state = originalDetailState(page);
  const context = captureOriginalDetailContext(page, getIdentity);
  const id = page.id;
  const deleting = operation === 'delete';
  const permission = deleting ? 'is_delete' : 'is_copy';
  const available = () => context() && typeof id === 'string' && id.length > 0 && page.entity?.id === id &&
    (!page.readOnlyCondition || !deleting && allowReadOnly) && page['page_is_' + operation] &&
    !state.save?.pending && !state.action;
  const permitted = () => {
    if (hasPagePermission(page.page_sn, permission)) return true;
    showModal({ showCancel: false, content: '无权执行此操作。' });
    return false;
  };
  if (!available() || !permitted()) return;

  const action = Symbol();
  state.confirmation = action;
  showModal({
    title: deleting ? '确定要删除吗？' : '确定要复制吗？',
    ...(deleting ? { confirmColor: '#007aff' } : {}),
    success(result) {
      if (state.confirmation !== action) return;
      delete state.confirmation;
      if (!result.confirm || !available() || !permitted()) return;
      state.action = action;
      state.read = null;
      const current = () => context() && state.action === action;
      const complete = () => { if (state.action === action) delete state.action; };
      try {
        const task = request({
          url, method: deleting ? 'DELETE' : 'POST',
          ...(deleting ? { data: { ...page.entity, id } } : {}),
          sendSessionId: true, isCurrent: current, complete,
          success(response) {
            if (!current()) return;
            if (response.code != 200) { showModal({ showCancel: false, content: response.msg }); return; }
            if (notifyMenu) page.notifyMenuMutation();
            if (!current()) return;
            page.emitDetailChange(operation);
            if (current()) page.closeDetail();
          }
        });
        if (!task) complete();
      } catch (error) {
        complete();
        throw error;
      }
    }
  });
}

/** 保存原整表单，并按实际写入清单保留请求发出后新增的编辑。 */
export function submitOriginalDetailSave(page, { url, operation, successFunction, close, notifyMenu, markReady },
  { request, filterPageWriteData, getIdentity, showMessage }) {
  const detail = originalDetailState(page);
  if (page.readOnlyCondition || detail.save?.pending || detail.action) return;
  const state = { id: page.id, parent: page.parent_id, identity: getIdentity(), pending: true, resume: false };
  const belongs = () => detailRequests.get(page) === detail && detail.save === state && page.id === state.id &&
    page.parent_id === state.parent && getIdentity() === state.identity;
  const current = () => state.pending && belongs();
  const body = JSON.parse(JSON.stringify(page.entity));
  const submitted = filterPageWriteData(url, 'POST', body);
  detail.save = state;
  detail.read = null;

  function complete() {
    if (detailRequests.get(page) !== detail || detail.save !== state) return;
    state.pending = false;
    if (state.resume && belongs() && !page.readOnlyCondition) {
      page.$nextTick(() => {
        if (belongs() && !page.readOnlyCondition) page.saveEntity(successFunction, close);
      });
    } else {
      delete detail.save;
    }
  }

  try {
    const task = request({ url, data: body, sendSessionId: true, method: 'POST', isCurrent: current, complete,
      success(result) {
        if (!current()) return;
        if (result.code != 200) { showMessage(result.msg); return; }
        const saved = result.data;
        const id = typeof saved?.id === 'string' ? saved.id.trim() : '';
        if (!id || id === 'null' || id === 'undefined' || operation === 'update' && id !== state.id) {
          showMessage('保存返回记录与当前页面不一致，请重新读取后确认');
          return;
        }

        const live = filterPageWriteData(url, 'POST', page.entity);
        const draft = Object.create(null);
        if (!page.readOnlyCondition) {
          for (const field of new Set([...Object.keys(submitted), ...Object.keys(live)])) {
            if (field === 'id') continue;
            const value = JSON.stringify(live[field]);
            if (value !== JSON.stringify(submitted[field]) && value !== JSON.stringify(saved[field])) draft[field] = live[field];
          }
        }
        const hasDraft = Object.keys(draft).length > 0;
        detail.read = null;
        state.id = id;
        page.id = id;
        page.entity = hasDraft ? { ...saved, ...draft } : saved;
        if (markReady) page.loadEntitySuccess = true;
        if (notifyMenu) page.notifyMenuMutation();
        if (!current()) return;
        if (hasDraft) {
          // 普通编辑留待下次显式保存。先保存再执行及保存并关闭需要有效的新回执。
          state.resume = Boolean(successFunction || close);
        } else {
          // 先保存再执行要使用本次保存确认的标识，新建时也读到真实 ID。
          successFunction?.(result, captureOriginalDetailContext(page, getIdentity));
          if (!current()) return;
        }
        page.emitDetailChange('save', saved, operation);
        if (hasDraft || !current()) return;
        if (page.is_props || close) page.closeDetail();
        else page.refreshSonsData();
      }
    });
    if (!task) complete();
    return task;
  } catch (error) {
    complete();
    throw error;
  }
}
