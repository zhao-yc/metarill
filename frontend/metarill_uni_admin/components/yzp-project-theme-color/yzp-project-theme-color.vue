<template>
  <view class="project-theme-color">
    <yzp-theme-swatches :selected="selected" :disabled="readonly" label="项目默认主题色" @select="change($event.color)" />
    <input :value="entity.primaryColor" :disabled="readonly" maxlength="7" aria-label="十六进制主题色"
      placeholder="#007aff" class="project-theme-color__input" @input="change($event.detail.value)" />
    <text v-if="entity.primaryColor && !normalized" class="project-theme-color__error" role="alert">请输入有效的十六进制颜色，例如 #007aff。</text>
  </view>
</template>

<script>
import { appearancePresets, normalizeAppearanceColor } from '@/common/yzp_runtime/appearanceTheme.mjs'

export default {
  props: { entity: { type: Object, required: true }, readonly: Boolean },
  emits: ['receive'],
  computed: {
    normalized() { return normalizeAppearanceColor(this.entity.primaryColor) },
    selected() { return appearancePresets.find(item => item.color === this.normalized)?.key }
  },
  methods: {
    /** 只回传表单值，仍由项目详情页原有保存入口校验并提交。 */
    change(value) { this.$emit('receive', { ...this.entity, primaryColor: value }) }
  }
}
</script>

<style scoped>
.project-theme-color{width:100%;max-width:440px}
.project-theme-color__input{box-sizing:border-box;height:36px;margin-top:8px;padding:0 10px;border:1px solid #dce3ed;border-radius:5px;font-size:14px}
.project-theme-color__error{display:block;margin-top:6px;font-size:13px;color:#b24350}
</style>
