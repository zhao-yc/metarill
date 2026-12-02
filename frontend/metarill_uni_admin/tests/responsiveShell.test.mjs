
import assert from 'node:assert/strict'
import test from 'node:test'
import { readFile } from 'node:fs/promises'

const source = new URL('../', import.meta.url)

async function component(path, h5, globals) {
	const vue = await readFile(new URL(path, source), 'utf8')
	const script = vue.split('<script>')[1].split('</script>')[0]
		.replace(/^\s*\/\/ #if(n?)def H5\r?\n([\s\S]*?)^\s*\/\/ #endif\r?\n/gm,
			(match, inverse, body) => h5 !== Boolean(inverse) ? body : '')
		.replace(/^\s*import[\s\S]*?from ['"][^'"]+['"]\s*$/gm, '')
		.replace('export default', 'return')
	return new Function(...Object.keys(globals), script)(...Object.values(globals))
}

async function startApp({ h5 = true, width = 390, contentWidth = 390, legacy = false } = {}) {
	const events = new Map(), urls = []
	let viewportChange, windowResize
	const query = { matches: width >= 768,
		[legacy ? 'addListener' : 'addEventListener'](...args) { viewportChange = args.at(-1) } }
	const uni = {
		getWindowInfo: () => ({ windowWidth: contentWidth, windowHeight: 800 }),
		getSystemInfo({ success }) { success(this.getWindowInfo()) },
		onWindowResize(callback) { windowResize = callback },
		$on(name, callback) { events.set(name, callback) },
		navigateTo({ url }) { urls.push(url) }
	}
	const options = await component('App.vue', h5, {
		uni, window: { matchMedia(condition) { assert.ok(h5); assert.equal(condition, '(min-width: 768px)'); return query } },
		console: { log() {} }, createAppEnvironment: () => ({}),
		AppearanceSettings: {}, startAppearance() { assert.ok(h5) }
	})
	const app = { globalData: options.globalData, $deviceInfo: { is_pc: true }, $imageStyles: { width: 100, height: 100 } }
	options.onLaunch.call(app)
	return { app, urls, events, resize(width) { viewportChange?.({ matches: width >= 768 }) }, resizeContent: windowResize }
}

test('同一 H5 页面跨 767／768 还原设备状态及图片布局', async () => {
	const fixture = await startApp()
	assert.equal(fixture.app.$deviceInfo.is_pc, false)
	assert.deepEqual(fixture.app.$imageStyles, {})
	fixture.resize(767)
	assert.equal(fixture.app.$deviceInfo.is_pc, false)
	fixture.resize(768)
	assert.equal(fixture.app.$deviceInfo.is_pc, true)
	assert.deepEqual(fixture.app.$imageStyles, { width: 100, height: 100 })
	fixture.resize(390)
	assert.equal(fixture.app.$deviceInfo.is_pc, false)
	assert.deepEqual(fixture.app.$imageStyles, {})
	fixture.events.get('navigateToChangePassword')()
	assert.deepEqual(fixture.urls, ['/pages/main/change_password'])
})

test('H5 使用浏览器完整视口，窗口内容宽度独立更新', async () => {
	const fixture = await startApp({ width: 768, contentWidth: 528, legacy: true })
	assert.equal(fixture.app.$deviceInfo.is_pc, true)
	fixture.resizeContent({ size: { windowWidth: 700, windowHeight: 780 } })
	assert.deepEqual(fixture.app.globalData.windowInfo, { windowWidth: 700, windowHeight: 780 })
	fixture.resize(767)
	assert.equal(fixture.app.$deviceInfo.is_pc, false)
})

test('只在前台的独立菜单切回桌面工作台', async () => {
	const urls = []
	const menu = await component('pages/main/menu.vue', true, {
		YzpMenu: {}, uni: { switchTab({ url }) { urls.push(url) } }
	})
	const page = { ...menu.data(), ...menu.methods, $deviceInfo: { is_pc: false } }
	menu.onShow.call(page)
	assert.deepEqual(urls, [])
	page.$deviceInfo.is_pc = true
	menu.watch['$deviceInfo.is_pc'].call(page)
	assert.deepEqual(urls, ['/pages/main/index'])
	menu.onHide.call(page)
	menu.watch['$deviceInfo.is_pc'].call(page)
	assert.equal(urls.length, 1)
})

test('非 Web 启动按原宽度选择布局且不访问浏览器媒体查询', async () => {
	const small = await startApp({ h5: false, width: 390 })
	const wide = await startApp({ h5: false, width: 900, contentWidth: 900 })
	assert.equal(small.app.$deviceInfo.is_pc, false)
	assert.equal(wide.app.$deviceInfo.is_pc, true)
})
