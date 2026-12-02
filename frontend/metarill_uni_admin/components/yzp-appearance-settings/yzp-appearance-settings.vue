<template>
  <div v-if="state.open" class="yzp-appearance-overlay" @click.self="close">
    <section ref="dialog" class="yzp-appearance-panel" role="dialog" aria-modal="true"
      aria-labelledby="yzp-appearance-title" tabindex="-1" @keydown="handleKey">
      <header class="yzp-appearance-header">
        <h2 id="yzp-appearance-title">外观设置</h2>
        <button class="yzp-appearance-close" role="button" tabindex="0" aria-label="关闭外观设置"
          @click="close" @keydown.enter.prevent="close" @keydown.space.prevent="close"><uni-icons type="closeempty" size="20" color="#283447" aria-hidden="true" /></button>
      </header>
      <p class="yzp-appearance-intro">选择后台主题色，设置会随当前账号同步。</p>
      <yzp-theme-swatches :selected="state.key" :disabled="state.saving" @select="choose($event.key)" />
      <button class="yzp-appearance-default" role="button" :tabindex="state.saving ? -1 : 0"
        :aria-pressed="state.key === null" :aria-disabled="state.saving" :disabled="state.saving"
        @click="choose(null)" @keydown.enter.prevent="choose(null)" @keydown.space.prevent="choose(null)">
        <span class="yzp-appearance-chip" :style="{ backgroundColor: defaultColor }" aria-hidden="true"></span>
        恢复默认
        <span v-if="state.key === null" aria-hidden="true">✓</span>
      </button>
      <p v-if="state.saving" class="yzp-appearance-status" role="status">正在保存…</p>
      <p v-if="state.error" class="yzp-appearance-error" role="alert">{{ state.error }}</p>
    </section>
  </div>
</template>

<script>
import YzpThemeSwatches from '../yzp-theme-swatches/yzp-theme-swatches.vue'
import { appearanceState, chooseAppearance, defaultAppearanceColor } from '@/common/yzp_runtime/appearanceRuntime'

export default {
  components: { YzpThemeSwatches },
  data: () => ({ state: appearanceState, defaultColor: defaultAppearanceColor }),
  watch: {
    'state.open'(open) {
      if (open) {
        this.previousFocus = document.activeElement
        this.previousOverflow = document.body.style.overflow
        document.body.style.overflow = 'hidden'
        this.$nextTick(() => this.$refs.dialog?.focus())
      } else {
        document.body.style.overflow = this.previousOverflow || ''
        this.$nextTick(() => {
          const target = this.previousFocus?.isConnected && this.previousFocus !== document.body
            ? this.previousFocus : document.querySelector('[aria-label="账号菜单"]')
          target?.focus()
        })
      }
    }
  },
  methods: {
    choose: chooseAppearance,
    close() { this.state.open = false },
    /** 焦点留在抽屉内，色块保存期间仍可使用关闭按钮。 */
    handleKey(event) {
      if (event.key === 'Escape') {
        event.stopPropagation()
        this.close()
      }
      if (event.key !== 'Tab') return
      const buttons = [...this.$refs.dialog.querySelectorAll('[role="button"][tabindex="0"]')]
      const first = buttons[0], last = buttons.at(-1)
      if (event.shiftKey && (document.activeElement === first || document.activeElement === this.$refs.dialog)) {
        event.preventDefault()
        last?.focus()
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault()
        first?.focus()
      }
    }
  }
}
</script>

<style scoped>
.yzp-appearance-overlay{position:fixed;inset:0;z-index:12000;display:flex;justify-content:flex-end;background:rgba(21,31,45,.38)}
.yzp-appearance-panel{box-sizing:border-box;width:min(440px,100vw);height:100%;overflow:auto;padding:24px;background:#fff;color:#283447;box-shadow:0 12px 32px rgba(21,31,45,.18);outline:0}
.yzp-appearance-header{display:flex;justify-content:space-between;align-items:center;gap:12px}
.yzp-appearance-header h2{margin:0;font-size:22px;font-weight:700}
.yzp-appearance-close{border:1px solid #dce3ed;background:#fff;border-radius:8px;color:#283447;cursor:pointer}
.yzp-appearance-close{display:inline-flex;align-items:center;justify-content:center;flex:0 0 36px;width:36px;height:36px;margin:0 0 0 auto;padding:0;line-height:1}
.yzp-appearance-close::after,.yzp-appearance-default::after{border:0}
.yzp-appearance-close:hover,.yzp-appearance-close:active{background:#f5f7fa}
.yzp-appearance-close:focus-visible,.yzp-appearance-default:focus-visible{outline:2px solid var(--yzp-theme-ink,#007aff);outline-offset:2px}
.yzp-appearance-intro,.yzp-appearance-status,.yzp-appearance-error{font-size:14px;line-height:1.5;margin:12px 0;color:#586679}
.yzp-appearance-error{color:#b24350}
.yzp-appearance-default{display:flex;align-items:center;gap:8px;width:fit-content;padding:3px 4px;margin:18px 0 0;border:0;border-radius:8px;background:transparent;color:#283447;font-size:14px;line-height:1.5;cursor:pointer}
.yzp-appearance-default[aria-pressed="true"]{color:var(--yzp-theme-ink,#007aff)}
.yzp-appearance-chip{flex:none;width:42px;height:42px;border-radius:9px}
@media(max-width:767px){
  .yzp-appearance-overlay{align-items:flex-end}
  .yzp-appearance-panel{width:100%;height:auto;max-height:90vh;border-radius:16px 16px 0 0;padding:18px 16px calc(18px + env(safe-area-inset-bottom))}
}
</style>
