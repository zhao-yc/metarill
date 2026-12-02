const pendingAgentMenu = new WeakMap();

/** 关闭菜单即废弃本次读取，立即重开时可发起新的配置请求。 */
export function cancelAgentMenuStatus(host) {
 pendingAgentMenu.delete(host);
}

/** 读取后台允许下发的运行时配置，失败时以空配置继续。 */
export function readRuntimeConfig(request, isCurrent, done) {
 let config = null;
 return request({
  url: '/admin/sys/runtime/config', method: 'GET', sendSessionId: true,
  showLoading: false, showError: false, timeout: 1500, isCurrent,
  success(result) {
   if (result?.code === 200) config = result.data;
  },
  complete() { done(config); }
 });
}

/** 同一头像菜单只等待一次查询，切换会话或卸载顶栏后丢弃旧响应。 */
export function withAgentMenuStatus(host, request, render, isActive = () => true) {
 const session = uni.getStorageSync('loginStateId');
 if (!session || pendingAgentMenu.get(host)?.session === session) return;
 const check = { session };
 pendingAgentMenu.set(host, check);
 const isCurrent = () => pendingAgentMenu.get(host) === check &&
  uni.getStorageSync('loginStateId') === session && isActive();
 return readRuntimeConfig(request, isCurrent, config => {
  const canRender = isCurrent();
  if (pendingAgentMenu.get(host) === check) pendingAgentMenu.delete(host);
  if (canRender) render(config?.agent?.enabled === true);
 });
}
