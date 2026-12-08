import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import vm from 'node:vm'

const read = path => readFile(new URL(path, import.meta.url), 'utf8')

/** 取指定选择器的声明，允许共享样式保留既有缩进及注释。 */
function rule(source, selector) {
 const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
 const matched = source.match(new RegExp('^' + escaped + '\\s*\\{([^}]*)}', 'm'))
 assert.ok(matched, '缺少样式规则 ' + selector)
 return matched[1]
}

test('桌面和移动端的列表与独立详情使用原 V8 浅灰画布及白色卡片', async () => {
 const styles = await read('../common/yzp.scss')
 assert.match(rule(styles, 'page'), /--yzp-page-bg:\s*#f3f3f4;/)
 const list = '.list-page.main-page > .list-page-pc:has(> .list-page-pc-body)'
 const detail = 'uni-page-body > .detail-page'
 for (const selector of ['page', list, detail, '.list-page .yz-row-container']) {
  assert.match(rule(styles, selector), /background-color:\s*var\(--yzp-page-bg\);/)
 }
 for (const selector of [list + ' > .list-page-pc-body', detail + ' > .base-info']) {
  assert.match(rule(styles, selector), /background-color:\s*\$uni-white;/)
 }
 assert.match(rule(styles, detail + ' > .base-info'), /margin:\s*\$uni-spacing-base \$uni-spacing-base 0;/)
})

test('原角色权限页桌面显示返回栏，继续等待未保存修改确认', async () => {
 const page = await read('../pages/main/set_role_permission.vue')
 assert.match(page, /<uni-nav-bar left-icon="left" @clickLeft="back" fixed statusBar :border="false" title="设置角色权限" \/>/)
 const script = page.match(/<script>([\s\S]*?)<\/script>/)[1]
 const context = vm.createContext({ YzpPermissionWorkbench: {}, YzpPermissionLegacy: {} })
 vm.runInContext(script.replace(/^import .*$/gm, '').replace('export default', 'globalThis.page ='), context)
 let returned = 0, allowLeave = false
 const host = {
  back: context.page.methods.back,
  $refs: { workbench: { canLeave: async () => allowLeave } },
  $yzp: { back: () => returned++ }
 }
 await host.back()
 assert.equal(returned, 0)
 assert.equal(host._allowBack, undefined)
 allowLeave = true
 await host.back()
 assert.equal(returned, 1)
 assert.equal(context.page.onBackPress.call(host), false)
})
