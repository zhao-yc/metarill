import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import vm from 'node:vm'

const read = path => readFile(new URL(path, import.meta.url), 'utf8')

/** 执行实际顶栏和公共请求，避免菜单的结构快照掩盖操作分派断线。 */
async function fixture({ template = false, capability = true, h5 = true } = {}) {
 const source = await read(template ? '../../../backend/templates/standalone-frontend/frontend-top.vue.tpl' : '../pages/main/top.vue')
 const sheets = [], navigation = [], toasts = [], dispatched = [], requests = [], handlers = new Map()
 let logout = 0, appearance = 0, session = 'session-a'
 const context = {
  application: { capabilities: { agentGrants: capability } }, appearanceState: { enabled: true }, YzpActionMenu: {},
  openAppearance: () => appearance++,
  uni: { getStorageSync: key => key === 'loginStateId' ? session : {}, showActionSheet: options => sheets.push(options),
   getTopWindowStyle: () => ({ height: '60px' }), navigateTo: options => navigation.push(options),
   showToast: options => toasts.push(options), $emit: name => dispatched.push(name),
   $on: (name, callback) => handlers.set(name, callback),
   $off: (name, callback) => { assert.equal(handlers.get(name), callback); handlers.delete(name) } },
  getApp: () => ({ globalData: { environment: { name: '测试' }, windowInfo: { windowWidth: 1366 } } }),
  yzp: { checkLogin: () => !!session, request: options => requests.push(options), exitLogin: () => logout++ }
 }
 for (const script of ['runtimeConfig', 'accountMenuActions']) {
  const module = await read('../common/yzp_runtime/' + script + '.js')
  vm.runInNewContext(module.replace(/^export /gm, ''), context)
 }
 const menu = await read('../components/yzp-action-menu/yzp-action-menu.vue')
 vm.runInNewContext(menu.match(/<script>([\s\S]*?)<\/script>/)[1]
  .replace('export default', 'globalThis.menuOptions ='), context)
 const script = source.match(/<script>([\s\S]*?)<\/script>/)[1]
  .replace(/^ *\t*\/\/ #if(n?)def H5\r?\n([\s\S]*?)^[\t ]*\/\/ #endif\r?\n/gm, (_, inverse, body) => h5 !== Boolean(inverse) ? body : '')
  .replace(/^[\t ]*import .*\r?$/gm, '').replace('export default', 'globalThis.options =')
 vm.runInNewContext(script, context)
 const options = context.options, state = { ...options.data(), ...options.methods }
 for (const [name, getter] of Object.entries(options.computed)) Object.defineProperty(state, name, { get: () => getter.call(state) })
 let menuOpen = false
 Object.defineProperty(state, 'accountMenuOpen', { get: () => menuOpen, set: value => {
  if (menuOpen !== value) { menuOpen = value; options.watch.accountMenuOpen.handler.call(state, value) }
 } })
 options.mounted.call(state)
 return { source, state, sheets, navigation, toasts, dispatched, requests, handlers,
  open: () => { state.accountMenuOpen = h5; state.showActions() },
  close: () => { state.accountMenuOpen = false },
  items: () => Array.from(state.accountActionItems, item => item.name),
  select: id => context.menuOptions.methods.select.call({
   open: state.accountMenuOpen,
   close: () => { state.accountMenuOpen = false },
   $emit: (event, value) => { assert.equal(event, 'select'); state.runAccountAction(value) }
  }, id),
  setSession: token => { session = token; handlers.get('onLoginLoadTop')() },
  setSharedSession: token => { session = token },
  setAppearance: enabled => { context.appearanceState.enabled = enabled },
  reply: (enabled, request = requests.at(-1), code = 200) => {
   request.success({ code, data: { agent: { enabled } } }); request.complete()
  },
  unmount: () => options.beforeUnmount.call(state),
  logout: () => logout, appearance: () => appearance
 }
}

for (const [name, template] of [['平台', false], ['独立应用', true]]) {
 test(`${name}的原浮层根据开关展示并正确分派账号操作`, async () => {
  const f = await fixture({ template })
  assert.match(f.source, /<yzp-action-menu v-model:open="accountMenuOpen" :items="accountActionItems"/)
  f.open()
  assert.deepEqual(f.items(), ['修改密码', '外观设置', '退出'])
  assert.equal(f.requests[0].url, '/admin/sys/runtime/config')
  assert.equal(f.requests[0].sendSessionId, true)
  f.reply(true)
  assert.deepEqual(f.items(), ['修改密码', 'Agent 授权管理', '外观设置', '退出'])
  assert.equal(f.sheets.length, 0)
  for (const id of ['password', 'agentGrants', 'appearance', 'unknown', 'logout']) {
   if (!f.state.accountMenuOpen) { f.open(); f.reply(true) }
   f.select(id)
  }
  f.navigation[0].fail()
  assert.deepEqual(f.dispatched, ['navigateToChangePassword'])
  assert.equal(f.navigation[0].url, '/pages/custom/agent_grants')
  assert.equal(f.toasts[0].title, '授权管理页暂时无法打开，请刷新后重试')
  assert.equal(f.appearance(), 1)
  assert.equal(f.logout(), 1)

  f.setAppearance(false)
  f.open()
  f.reply(false)
  assert.deepEqual(f.items(), ['修改密码', '退出'])
 })

 test(`${name}头像菜单操作只属于打开时的网页登录会话`, async () => {
  const f = await fixture({ template })
  f.open()
  f.reply(true)
  // 同站其它标签页写入共享登录状态，本页收不到 uni 的本地登录事件。
  f.setSharedSession('session-b')
  f.select('agentGrants')
  assert.equal(f.navigation.length, 0)

  f.open()
  f.reply(true)
  f.select('password')
  f.select('password')
  assert.deepEqual(f.dispatched, ['navigateToChangePassword'])

  f.open()
  f.close()
  f.select('logout')
  assert.equal(f.logout(), 0)

  f.open()
  f.unmount()
  f.select('appearance')
  assert.equal(f.appearance(), 0)
 })
}

test('关闭、换账号和卸载让旧配置失效，拒绝及失败保留基础选项', async () => {
 const f = await fixture()
 f.setAppearance(false)
 f.open()
 const first = f.requests[0]
 f.close()
 f.open()
 const second = f.requests[1]
 f.setSession('session-b')
 f.open()
 const third = f.requests[2]
 assert.equal(first.isCurrent(), false)
 assert.equal(second.isCurrent(), false)
 assert.equal(third.isCurrent(), true)
 f.reply(true, first)
 f.reply(true, second)
 f.reply(true, third, 404)
 assert.deepEqual(f.items(), ['修改密码', '退出'])
 f.close()
 f.open()
 f.unmount()
 assert.equal(f.requests[3].isCurrent(), false)
 assert.equal(f.handlers.size, 0)
})

test('无会话与未包含 Agent 的工程不会查询运行时，非 Web 保留原生列表', async () => {
 const f = await fixture({ template: true, capability: false })
 f.open()
 assert.deepEqual(f.items(), ['修改密码', '外观设置', '退出'])
 assert.equal(f.requests.length, 0)
 f.setSession('')
 f.open()
 assert.equal(f.state.accountMenuOpen, false)
 const native = await fixture({ h5: false })
 native.open()
 native.reply(true)
 assert.deepEqual(Array.from(native.sheets[0].itemList), ['修改密码', 'Agent 授权管理', '退出'])
 native.sheets[0].success({ tapIndex: 2 })
 assert.equal(native.logout(), 1)
})

test('左侧菜单移除授权入口，授权管理页仍使用原返回操作', async () => {
 const menu = await readFile(new URL('../components/yzp-menu/yzp-menu.vue', import.meta.url), 'utf8')
 assert.doesNotMatch(menu, /agent-entry|openAgentGrants|agent_grants/)
 const page = await readFile(new URL('../pages/custom/agent_grants.vue', import.meta.url), 'utf8')
 let returned = 0
 const context = { yzp: { back: () => returned++ } }
 vm.runInNewContext(page.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^\s*import .*;\s*$/gm, '').replace('export default', 'globalThis.options ='), context)
 context.options.methods.back()
 assert.equal(returned, 1)
})
