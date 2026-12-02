/** 标准顶栏和独立应用共用账号操作，按 ID 查找处理函数。 */
export function createAccountActions(host, agentEnabled) {
 return [
  { id: 'password', name: '修改密码', icon: 'locked', handler: () => host.editPwd() },
  ...(agentEnabled ? [{ id: 'agentGrants', name: 'Agent 授权管理', icon: 'link', handler: () => host.openAgentGrants() }] : []),
  { id: 'logout', name: '退出', icon: 'redo', handler: () => host.exitLogin() }
 ];
}

/** 非 H5 保留原生操作列表，复用同一组操作和开关。 */
export function showNativeAccountActions(host, agentEnabled) {
 const actions = createAccountActions(host, agentEnabled);
 uni.showActionSheet({
  itemList: actions.map(action => action.name),
  popover: { width: 180, top: Number.parseFloat(uni.getTopWindowStyle().height), left: getApp().globalData.windowInfo.windowWidth - 200 },
  success: result => actions[result.tapIndex]?.handler()
 });
}
