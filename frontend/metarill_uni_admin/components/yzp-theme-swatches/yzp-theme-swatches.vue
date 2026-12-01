<template>
  <view class="yzp-theme-swatches" role="group" :aria-label="label">
    <button v-for="item in presets" :key="item.key" class="yzp-theme-swatch"
      role="button" :tabindex="disabled ? -1 : 0" :disabled="disabled" :aria-disabled="disabled"
      :aria-label="item.name" :aria-pressed="item.key === selected"
      @click="select(item)" @keydown.enter.prevent="select(item)" @keydown.space.prevent="select(item)">
      <view class="yzp-theme-swatch__color" :style="swatchStyle(item)">
        <text v-if="item.key === selected" aria-hidden="true">✓</text>
      </view>
    </button>
  </view>
</template>

<script>
import { appearancePresets, appearanceTokens } from '@/common/yzp_runtime/appearanceTheme.mjs'

export default {
  props: { selected: String, disabled: Boolean, label: { type: String, default: '预设主题色' } },
  emits: ['select'],
  data: () => ({ presets: appearancePresets }),
  methods: {
    swatchStyle(item) {
      if (item.key !== this.selected) return { backgroundColor: item.color }
      // 对号和实心按钮共用可读的底色与前景色。
      const { button, foreground } = appearanceTokens(item.color)
      return { backgroundColor: button, color: foreground }
    },
    select(item) { if (!this.disabled) this.$emit('select', item) }
  }
}
</script>

<style scoped>
.yzp-theme-swatches{display:grid;grid-template-columns:repeat(auto-fit,minmax(48px,1fr));gap:8px}
.yzp-theme-swatch{display:grid;place-items:center;width:100%;margin:0;padding:3px 0;background:#fff;border:1px solid transparent;border-radius:8px;font-size:12px;line-height:1.3;color:#283447}
.yzp-theme-swatch::after{border:0}
.yzp-theme-swatch:focus-visible{outline:2px solid var(--yzp-theme-ink,#007aff);outline-offset:2px}
.yzp-theme-swatch:disabled{opacity:.7;cursor:wait}
.yzp-theme-swatch__color{display:grid;place-items:center;width:42px;height:42px;border-radius:9px;font-size:22px;font-weight:700}
</style>
