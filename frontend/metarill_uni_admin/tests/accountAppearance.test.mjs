import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'
import { appearanceContrast, appearancePresets, appearanceTokens, getAppearancePreset,
  normalizeAppearanceColor } from '../common/yzp_runtime/appearanceTheme.mjs'

const runtimeUrl = new URL('../common/yzp_runtime/appearanceRuntime.js', import.meta.url)

test('预设主色及交互态具有可读前景，浅底上的文字使用可读强调色', () => {
  assert.equal(new Set(appearancePresets.map(item => item.key)).size, 12)
  for (const { key, color } of appearancePresets) {
    const tokens = appearanceTokens(color)
    const expected = ['yellow', 'lime'].includes(key) ? '#000000' : '#ffffff'
    assert.equal(tokens.primary, color, key)
    assert.equal(tokens.foreground, expected, key)
    assert.equal(tokens['hover-foreground'], expected, key)
    assert.equal(tokens['active-foreground'], expected, key)
    assert.ok(appearanceContrast(tokens.button, tokens.foreground) >= 4.5)
    assert.ok(appearanceContrast(tokens.hover, tokens['hover-foreground']) >= 4.5)
    assert.ok(appearanceContrast(tokens.active, tokens['active-foreground']) >= 4.5)
    assert.ok(appearanceContrast(tokens.ink, tokens.subtle) >= 4.5)
    assert.notEqual(tokens.hover, tokens.primary)
  }
  assert.equal(appearanceTokens('#ffcc99').foreground, '#000000')
  assert.equal(normalizeAppearanceColor(' #AbC '), '#aabbcc')
  assert.equal(normalizeAppearanceColor('var(--foo)'), null)
})

function runtime() {
  const callbacks = new Map(), requests = [], colors = {}
  let session = 'account-A'
  const source = readFileSync(runtimeUrl, 'utf8')
    .replace(/^import .*\n/gm, '').replace(/^export /gm, '')
  const box = {
    reactive: value => value, createApp: () => ({ mount() {} }), projectDefault: '#007aff',
    appearanceTokens, getAppearancePreset, yzp: { request: item => requests.push(item), clearLoginStorage() {} },
    uni: { getStorageSync: () => session, $on: (event, action) => callbacks.set(event, action) },
    document: Object.assign(new EventTarget(), {
      documentElement: { setAttribute() {}, style: { setProperty: (key, value) => { colors[key] = value } } },
      body: { appendChild() {} }, createElement() {}
    })
  }
  vm.runInNewContext(source + '\nthis.api = { startAppearance, refreshAppearance, appearanceState, chooseAppearance }', box)
  return { ...box.api, colors, requests, callbacks, document: box.document, switchAccount(next) { session = next } }
}

function success(request, themeKey) {
  request.success({ code: 200, data: { enabled: true, themeKey } })
  request.complete()
}

test('启动读取账号主题，切回标签页时不再请求', async () => {
  const value = runtime()
  value.startAppearance({})
  await Promise.resolve()
  const ready = value.refreshAppearance()
  const initial = value.requests.shift()
  assert.equal(initial.method, 'GET')
  success(initial, 'pink')
  await ready

  value.document.visibilityState = 'hidden'
  value.document.dispatchEvent(new Event('visibilitychange'))
  value.document.visibilityState = 'visible'
  value.document.dispatchEvent(new Event('visibilitychange'))
  assert.equal(value.requests.length, 0)
  assert.equal(value.appearanceState.key, 'pink')
})

test('个人选色即时预览，失败还原，显式清空后跟随项目默认', async () => {
  const value = runtime()
  value.startAppearance({})
  await Promise.resolve()
  const ready = value.refreshAppearance()
  success(value.requests.shift(), 'pink')
  await ready
  const saving = value.chooseAppearance('yellow')
  assert.equal(value.colors['--yzp-theme-primary'], '#ffd600')
  const firstSave = value.requests.shift()
  assert.equal(firstSave.method, 'PUT')
  firstSave.fail()
  await saving
  assert.equal(value.appearanceState.key, 'pink')
  assert.match(value.appearanceState.error, /重试/)
  const resetting = value.chooseAppearance(null)
  const reset = value.requests.shift()
  assert.equal(reset.data.themeKey, null)
  success(reset, null)
  await resetting
  assert.equal(value.colors['--yzp-theme-primary'], '#007aff')
})

test('退出和换账号后，旧请求与旧主题无法覆盖当前账号', async () => {
  const value = runtime()
  value.startAppearance({})
  await Promise.resolve()
  const first = value.refreshAppearance()
  const oldLoad = value.requests.shift()
  value.switchAccount('')
  value.callbacks.get('onLogout')()
  value.switchAccount('account-B')
  const second = value.callbacks.get('onLoginLoadMenu')()
  const newLoad = value.requests.shift()
  assert.equal(newLoad.method, 'GET')
  success(newLoad, 'green')
  await second
  assert.equal(oldLoad.isCurrent(), false)
  success(oldLoad, 'yellow')
  await first
  assert.equal(value.appearanceState.key, 'green')
  const saving = value.chooseAppearance('black')
  const oldSave = value.requests.shift()
  value.switchAccount('')
  value.callbacks.get('onLogout')()
  success(oldSave, 'black')
  await saving
  assert.equal(value.appearanceState.enabled, false)
  assert.equal(value.colors['--yzp-theme-primary'], '#007aff')
})
