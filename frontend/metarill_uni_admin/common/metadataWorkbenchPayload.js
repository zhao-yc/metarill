/** 仅序列化工作台明确可写标志；名称、归属和审计字段只用于显示。 */
export function pageFieldPatchPayload(rows) {
 const fields=['id','isInGrid','isInEdit','isMust','isReadOnly','isInFilter','isImportant','isPrint'];
 return rows.map(row=>Object.fromEntries(fields.filter(key=>Object.prototype.hasOwnProperty.call(row,key)).map(key=>[key,row[key]])));
}
/** 顺序提交只携带原记录ID与输入值，合法整数及项目范围仍由服务端校验。 */
export function columnOrderPatchPayload(rows) {
 return rows.map(row=>Object.fromEntries(['id','sortNo'].filter(key=>Object.prototype.hasOwnProperty.call(row,key)).map(key=>[key,row[key]])));
}

/** 两份白名单载荷使用同一序列化顺序，便于识别提交后新增的编辑。 */
export function metadataWorkbenchDraftChanged(submitted, draft) {
 return JSON.stringify(submitted) !== JSON.stringify(draft);
}

/** 保存期间有新编辑时保留整份草稿。只从字段身份齐全的回执接受新的并发版本。 */
export function metadataWorkbenchSaveResult(response, submitted, draft) {
 if (!metadataWorkbenchDraftChanged(submitted, draft)) return { hasPendingEdits: false };

 const revision = response.map?.revision;
 const rows = response.data;
 const ids = new Set(submitted.map(row => row.id));
 if (typeof revision !== 'string' || !/^[a-f0-9]{64}$/.test(revision) ||
     !Array.isArray(rows) || ids.size !== submitted.length ||
     rows.length !== ids.size || !rows.every(row => ids.delete(row?.id))) {
  return { hasPendingEdits: true };
 }
 return { hasPendingEdits: true, revision };
}

/** 整批新建只接受完整且不重复的字符串主键，避免把缺行或数值舍入当作成功。 */
export function metadataWorkbenchHasCreatedIds(ids, expectedCount) {
 return expectedCount > 0 && Array.isArray(ids) && ids.length === expectedCount &&
  new Set(ids).size === expectedCount && ids.every(id =>
   typeof id === 'string' && /^[1-9][0-9]{0,18}$/.test(id) && (id.length < 19 || id <= '9223372036854775807'));
}

/** 一份工作台快照只服务打开它的登录和项目，上个实例的回执由请求层在全局提示前拦截。 */
export function createMetadataWorkbenchRequests(request, readIdentity) {
 const identity = readIdentity();
 let active = null;
 let closed = false;
 const isCurrent = () => !closed && readIdentity() === identity;
 return {
  isCurrent,
  close(abortPending = true) {
   closed = true;
   const previous = active;
   active = null;
   if (abortPending) previous?.task?.abort?.();
  },
  run(options) {
   if (active || !isCurrent()) return;
   const call = { task: null };
   active = call;
   const current = () => active === call && isCurrent();
   const finish = response => {
    if (active !== call) return;
    active = null;
    options.complete?.(response);
   };
   try {
    call.task = request({
     ...options,
     isCurrent: current,
     success: response => { if (current()) options.success?.(response); },
     ...(typeof options.fail === 'function' && { fail: error => { if (current()) options.fail(error); } }),
     complete: finish
    });
   } finally {
    // 登录失效等情况可能未创建任务，仍须释放本页保存状态。
    if (!call.task) finish();
   }
  }
 };
}
