<template>
  <view class="yzp-multi-select-summary" :style="defaultTheme">
    <view class="yzp-multi-select-summary__header">
      <text class="yzp-multi-select-summary__count" aria-live="polite">{{ labels.length ? '已选 ' + labels.length + ' 项' : '未选择' }}</text>
      <button class="yzp-multi-select-summary__button" size="mini" role="button" tabindex="0"
        hover-class="yzp-multi-select-summary__button--hover" @click="$emit('select')"
        @keydown.enter.prevent="$emit('select')" @keydown.space.prevent="$emit('select')">
        <text aria-hidden="true">＋</text><text>{{ buttonText }}</text>
      </button>
    </view>
    <view v-if="labels.length" class="yzp-multi-select-summary__tags">
      <text v-for="(label, index) in labels" :key="index" class="yzp-multi-select-summary__tag">{{ label }}</text>
    </view>
  </view>
</template>

<script>
import defaultAppearanceColor from '@/common/yzp_runtime/appearanceDefault.mjs'
import { appearanceTokens } from '@/common/yzp_runtime/appearanceTheme.mjs'
import { relationArray } from '@/common/yzp_runtime/relationReadValues'

const tokens = appearanceTokens(defaultAppearanceColor)
const defaultTheme = {
  '--yzp-selection-default-ink': tokens.ink,
  '--yzp-selection-default-subtle': tokens.subtle,
  '--yzp-selection-default-primary': tokens.primary
}

export default {
  props: {
    selectedIds: { type: [Array, String], default: null },
    selectedNames: { type: [Array, String], default: null },
    buttonText: { type: String, default: '选择' }
  },
  emits: ['select'],
  data() {
    return { defaultTheme }
  },
  computed: {
    /** 按关联 ID 的顺序展示名称，缺失名称不影响已选计数或后续回填。 */
    labels() {
      const ids = relationArray(this.selectedIds)
      let names = relationArray(this.selectedNames)
      if (typeof this.selectedNames === 'string' && !this.selectedNames.trim().startsWith('[')) {
        // 旧记录可能仍以普通文本保存名称，只有数量吻合时才按分隔符拆开。
        const text = this.selectedNames.trim()
        const parts = text.split('、')
        names = parts.length === ids.length ? parts : [text]
      }
      return ids.map((_, index) => String(names[index] ?? '').trim() || '名称暂不可用')
    }
  }
}
</script>

<style lang="scss" scoped>
.yzp-multi-select-summary {
  /* H5 优先采用账号当前主题，其他端使用同一项目的默认配色。 */
  --selection-ink: var(--yzp-theme-ink, var(--yzp-selection-default-ink));
  --selection-subtle: var(--yzp-theme-subtle, var(--yzp-selection-default-subtle));
  --selection-primary: var(--yzp-theme-primary, var(--yzp-selection-default-primary));
  box-sizing: border-box;
  width: 100%;
  min-width: 0;
  padding: 8px 10px;
  border: 1px solid $uni-border-3;
  border-radius: 6px;
  background-color: $uni-white;
}

.yzp-multi-select-summary__header {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 6px 12px;
}

.yzp-multi-select-summary__count {
  color: $uni-base-color;
  font-size: 13px;
  line-height: 20px;
}

.yzp-multi-select-summary__button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 4px;
  max-width: 100%;
  min-height: 28px;
  margin: 0;
  padding: 3px 9px;
  border: 1px solid var(--selection-primary);
  border-radius: 5px;
  background-color: transparent;
  color: var(--selection-ink);
  font-size: 13px;
  line-height: 20px;
  white-space: normal;
}

.yzp-multi-select-summary__button::after {
  border: 0;
}

.yzp-multi-select-summary__button--hover {
  background-color: var(--selection-subtle);
}

.yzp-multi-select-summary__button:focus-visible {
  outline: 2px solid var(--selection-ink);
  outline-offset: 2px;
}

.yzp-multi-select-summary__tags {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 8px;
}

.yzp-multi-select-summary__tag {
  box-sizing: border-box;
  max-width: 100%;
  padding: 3px 8px;
  border-radius: 4px;
  background-color: var(--selection-subtle);
  color: var(--selection-ink);
  font-size: 13px;
  line-height: 20px;
  overflow-wrap: anywhere;
}
</style>
