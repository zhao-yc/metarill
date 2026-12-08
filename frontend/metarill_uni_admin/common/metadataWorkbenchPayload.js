/** 仅序列化工作台明确可写标志；名称、归属和审计字段只用于显示。 */
export function pageFieldPatchPayload(rows) {
 const fields=['id','isInGrid','isInEdit','isMust','isReadOnly','isInFilter','isImportant','isPrint'];
 return rows.map(row=>Object.fromEntries(fields.filter(key=>Object.prototype.hasOwnProperty.call(row,key)).map(key=>[key,row[key]])));
}
/** 顺序提交只携带原记录ID与输入值，合法整数及项目范围仍由服务端校验。 */
export function columnOrderPatchPayload(rows) {
 return rows.map(row=>Object.fromEntries(['id','sortNo'].filter(key=>Object.prototype.hasOwnProperty.call(row,key)).map(key=>[key,row[key]])));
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
