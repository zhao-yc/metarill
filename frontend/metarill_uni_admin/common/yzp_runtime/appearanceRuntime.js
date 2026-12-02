import { createApp, reactive } from 'vue'
import yzp from '@/common/yzp'
import projectDefault from './appearanceDefault.mjs'
import { appearanceTokens, getAppearancePreset } from './appearanceTheme.mjs'

export const appearanceState = reactive({
  enabled: false, open: false, key: null, saving: false, error: ''
})
export const defaultAppearanceColor = projectDefault
const LOGIN_THEME_CACHE = 'yzpLoginAppearanceTheme'

let started = false
let session = ''
let revision = 0
let loading = null

function currentSession() {
  return uni.getStorageSync('loginStateId') || ''
}

function readLoginTheme() {
  try {
    return getAppearancePreset(uni.getStorageSync(LOGIN_THEME_CACHE))?.key || null
  } catch {
    return null
  }
}

/** 只缓存已确认的色板 ID，跟随项目默认时移除缓存。 */
function rememberLoginTheme(key) {
  try {
    if (key) uni.setStorageSync(LOGIN_THEME_CACHE, key)
    else uni.removeStorageSync(LOGIN_THEME_CACHE)
  } catch {
    // 浏览器禁止持久化时仍可正常登录和使用服务端主题。
  }
}

function applyTheme(key) {
  const color = getAppearancePreset(key)?.color || projectDefault
  const root = document.documentElement
  root.setAttribute('data-yzp-appearance', '')
  for (const [name, value] of Object.entries(appearanceTokens(color))) {
    root.style.setProperty('--yzp-theme-' + name, value)
  }
}

function resetSession(next = '') {
  revision++
  session = next
  loading = null
  // 等待已登录账号的偏好时使用项目默认色，避免沿用上一账号的颜色。
  const key = next ? null : readLoginTheme()
  Object.assign(appearanceState, { enabled: false, open: false, key, saving: false, error: '' })
  applyTheme(key)
}

function request(method, data, isCurrent) {
  return new Promise((resolve, reject) => yzp.request({
    url: '/admin/sys/runtime/appearance', method, data, sendSessionId: true, showLoading: false, showError: false,
    header: { 'Content-Type': 'application/json' }, timeout: 10000, isCurrent,
    success: response => response.code === 200 ? resolve(response.data) : reject(new Error(response.msg || '主题设置暂时不可用')),
    fail: () => reject(new Error('主题设置服务连接失败，请重试')),
    complete: () => reject(new Error('主题设置暂时不可用'))
  }))
}

/** 启动和登录时读取账号偏好，登录态变化后旧请求立即失效。 */
export function refreshAppearance() {
  const next = currentSession()
  if (next !== session) resetSession(next)
  if (!next || appearanceState.saving) return Promise.resolve()
  if (loading) return loading
  const id = revision
  const isCurrent = () => id === revision && currentSession() === next
  const pending = request('GET', undefined, isCurrent).then(result => {
    if (!isCurrent()) return
    appearanceState.enabled = result?.enabled === true
    if (!appearanceState.enabled) appearanceState.open = false
    appearanceState.key = appearanceState.enabled && getAppearancePreset(result?.themeKey) ? result.themeKey : null
    rememberLoginTheme(appearanceState.key)
    applyTheme(appearanceState.key)
  }).catch(() => {
    // 后端暂未启用或网络不可用时，保持当前主题及账号隔离。
  }).finally(() => {
    if (loading === pending) loading = null
  })
  loading = pending
  return pending
}

/** 只由 H5 宿主调用，登录页使用本机上次确认的颜色。 */
export function startAppearance(Panel) {
  if (started) return
  started = true
  resetSession(currentSession())
  // 沿用宿主的登录清理，兼容平台保留工作区偏好的实现。
  const clearLoginStorage = yzp.clearLoginStorage.bind(yzp)
  yzp.clearLoginStorage = () => {
    const key = readLoginTheme()
    clearLoginStorage()
    if (key) rememberLoginTheme(key)
    if (session) resetSession()
  }
  const host = document.createElement('div')
  document.body.appendChild(host)
  createApp(Panel).mount(host)
  uni.$on('onLoginLoadMenu', refreshAppearance)
  uni.$on('onLogout', () => { if (session) resetSession() })
  Promise.resolve().then(refreshAppearance)
}

export function openAppearance() {
  if (appearanceState.enabled) {
    appearanceState.error = ''
    appearanceState.open = true
  }
}

/** 保存与预览共用同一个账号代次，失败时回到最近确认的值。 */
export async function chooseAppearance(key) {
  if (!appearanceState.enabled || appearanceState.saving || currentSession() !== session ||
      (key !== null && !getAppearancePreset(key)) || key === appearanceState.key) return
  const account = session
  const id = ++revision
  loading = null
  const isCurrent = () => id === revision && currentSession() === account
  const previous = appearanceState.key
  Object.assign(appearanceState, { key, saving: true, error: '' })
  applyTheme(key)
  try {
    const result = await request('PUT', { themeKey: key }, isCurrent)
    if (!isCurrent()) return
    appearanceState.key = getAppearancePreset(result?.themeKey) ? result.themeKey : null
    rememberLoginTheme(appearanceState.key)
    applyTheme(appearanceState.key)
  } catch (error) {
    if (!isCurrent()) return
    appearanceState.key = previous
    appearanceState.error = error.message
    applyTheme(previous)
  } finally {
    if (isCurrent()) appearanceState.saving = false
  }
}
