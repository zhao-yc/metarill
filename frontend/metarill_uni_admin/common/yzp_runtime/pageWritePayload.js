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

const detailSaves = new WeakMap();

/** 原详情重新进入或关闭时，释放本实例的保存上下文和待续操作。 */
export function resetOriginalDetailSave(page) {
  detailSaves.delete(page);
}

/** 保存原整表单，并按实际写入清单保留请求发出后新增的编辑。 */
export function submitOriginalDetailSave(page, { url, operation, successFunction, close, notifyMenu, markReady },
  { request, filterPageWriteData, getIdentity, showMessage }) {
  if (page.readOnlyCondition || detailSaves.get(page)?.pending) return;
  const state = { id: page.id, parent: page.parent_id, identity: getIdentity(), pending: true, resume: false };
  const belongs = () => detailSaves.get(page) === state && page.id === state.id &&
    page.parent_id === state.parent && getIdentity() === state.identity;
  const current = () => state.pending && belongs();
  const body = JSON.parse(JSON.stringify(page.entity));
  const submitted = filterPageWriteData(url, 'POST', body);
  detailSaves.set(page, state);

  function complete() {
    if (detailSaves.get(page) !== state) return;
    state.pending = false;
    if (state.resume && belongs() && !page.readOnlyCondition) {
      page.$nextTick(() => {
        if (belongs() && !page.readOnlyCondition) page.saveEntity(successFunction, close);
      });
    } else {
      detailSaves.delete(page);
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
          successFunction?.(result);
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
