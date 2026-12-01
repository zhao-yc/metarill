import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { runInNewContext } from 'node:vm'
import { appearancePresets, appearanceTokens, normalizeAppearanceColor } from '../common/yzp_runtime/appearanceTheme.mjs'

const read = relative => readFile(new URL(relative, import.meta.url), 'utf8')

/** 加载实际组件方法，保留模板供绑定核对。 */
async function component(relative) {
  const source = await read(relative)
  const script = source.split('<script>')[1].split('</script>')[0]
  const options = runInNewContext(script.replace(/^import .*$/gm, '').replace('export default', '(') + ')', {
    appearancePresets, appearanceTokens, normalizeAppearanceColor,
  })
  return { source, options }
}

test('原主题色组件回传选择或输入，由原项目表单保存', async () => {
  const theme = await component('../components/yzp-project-theme-color/yzp-project-theme-color.vue')
  const swatches = await component('../components/yzp-theme-swatches/yzp-theme-swatches.vue')
  const detail = await read('../pages/yzp/yz_project-detail-6186303424888832.vue')
  const event = detail.match(/receive1861241747829444610\(newEntity\) \{[^}]+\}/)[0]
  const page = runInNewContext('({' + event + '})')
  page.entity = { id: '9007199254740993', name: '合成项目', primaryColor: '#007aff' }
  const initial = page.entity
  const form = { get entity() { return page.entity }, $emit(name, value) {
    assert.equal(name, 'receive')
    page.receive1861241747829444610(value)
  } }
  const select = { $emit(name, item) {
    assert.equal(name, 'select')
    theme.options.methods.change.call(form, item.color)
  } }
  const preset = appearancePresets.find(item => item.key === 'purple')
  swatches.options.methods.select.call(select, preset)
  assert.equal(page.entity.primaryColor, preset.color)
  assert.equal(page.entity.id, initial.id)
  assert.equal(initial.primaryColor, '#007aff')
  theme.options.methods.change.call(form, '#AbC')
  assert.equal(theme.options.computed.normalized.call(form), '#aabbcc')
  page.primaryColorReadOnly = true
  theme.options.methods.change.call(form, '#112233')
  select.disabled = true
  swatches.options.methods.select.call(select, preset)
  assert.equal(page.entity.primaryColor, '#AbC')
  assert.match(detail, /<yzp-project-theme-color[^>]+@receive="receive1861241747829444610"/)
  assert.match(theme.source, /@input="change\(\$event.detail.value\)"/)
  assert.match(theme.source, /请输入有效的十六进制颜色/)
})
