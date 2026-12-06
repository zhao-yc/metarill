<template>
  <!-- #ifdef H5 -->
  <view ref="control" class="month-picker" :class="{ 'is-open': open, 'is-disabled': disabled }" :style="theme">
    <view ref="trigger" class="month-picker__trigger" role="button" :tabindex="disabled ? -1 : 0"
      aria-haspopup="dialog" :aria-label="month ? '已选月份 ' + display : display" :aria-expanded="open" :aria-disabled="disabled"
      @click.stop="togglePanel" @keydown.enter.space.prevent="togglePanel">
      <uni-icons type="calendar" :size="16" color="currentColor" aria-hidden="true" />
      <text :class="{ 'month-picker__value': month }">{{ display }}</text>
    </view>
    <view v-if="month && !disabled" class="month-picker__clear" role="button" tabindex="0" aria-label="清空月份"
      @click.stop="changeMonth('')" @keydown.enter.space.prevent="changeMonth('')">
      <uni-icons type="closeempty" :size="16" color="currentColor" aria-hidden="true" />
    </view>
  </view>

  <teleport to="body">
    <view v-if="open" ref="panel" class="month-picker__popup" role="dialog" aria-label="选择月份"
      :class="{ 'is-above': above }" :style="[theme, placement]">
      <view class="month-picker__panel">
        <view class="month-picker__header">
          <view class="month-picker__nav" role="button" aria-label="上一年" :aria-disabled="year <= 1"
            :tabindex="year <= 1 ? -1 : 0" @click="moveYear(-1)" @keydown.enter.space.prevent="moveYear(-1)">
            <uni-icons type="left" :size="16" color="currentColor" aria-hidden="true" />
          </view>
          <text class="month-picker__year" aria-live="polite">{{ year }}年</text>
          <view class="month-picker__nav" role="button" aria-label="下一年" :aria-disabled="year >= 9999"
            :tabindex="year >= 9999 ? -1 : 0" @click="moveYear(1)" @keydown.enter.space.prevent="moveYear(1)">
            <uni-icons type="right" :size="16" color="currentColor" aria-hidden="true" />
          </view>
        </view>
        <view class="month-picker__months">
          <view v-for="option in options" :key="option.value" class="month-picker__month" role="button"
            tabindex="0" :data-month="option.value" :aria-pressed="month === option.value"
            :aria-current="today === option.value ? 'date' : undefined"
            @click="changeMonth(option.value)" @keydown.enter.space.prevent="changeMonth(option.value)">
            {{ option.label }}
          </view>
        </view>
      </view>
    </view>
  </teleport>
  <!-- #endif -->

  <!-- #ifndef H5 -->
  <picker mode="date" fields="month" :value="month" :disabled="disabled" @change="changeMonth($event.detail.value)">
    <uni-easyinput disabled :class="disabled ? '' : 'can-read'" :value="month ? display : ''"
      placeholder="请选择月份" prefixIcon="calendar" :primaryColor="primaryColor" />
  </picker>
  <!-- #endif -->
</template>

<script>
const monthLabels = ['一月', '二月', '三月', '四月', '五月', '六月', '七月', '八月', '九月', '十月', '十一月', '十二月']

// 使用本地日历年月，避免 UTC 月界和日期解析影响默认显示。
function currentMonth() {
  const now = new Date()
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`
}

export default {
  name: 'YzpMonthPicker',
  props: {
    value: { type: String, default: '' },
    disabled: Boolean,
    primaryColor: { type: String, default: '' }
  },
  emits: ['change'],
  computed: {
    month() {
      // 接受年月文本和已保存的完整日期，不对带时区的值做转换。
      const month = /^\d{4}-(0[1-9]|1[0-2])(?=$|-)/.exec(this.value)?.[0]
      return month && Number(month.slice(0, 4)) > 0 ? month : ''
    },
    display() {
      return this.month ? `${Number(this.month.slice(0, 4))}年${Number(this.month.slice(5))}月` : '请选择月份'
    },
    // #ifdef H5
    options() {
      const year = String(this.year).padStart(4, '0')
      return monthLabels.map((label, index) => ({ label, value: `${year}-${String(index + 1).padStart(2, '0')}` }))
    },
    theme() {
      return this.primaryColor ? { '--month-primary': this.primaryColor } : {}
    }
    // #endif
  },
  // #ifdef H5
  data() {
    return { open: false, above: false, placement: null, today: '', year: 0 }
  },
  watch: {
    disabled(value) {
      if (value) this.closePanel()
    }
  },
  beforeUnmount() {
    this.removePanelListeners()
  },
  // #endif
  methods: {
    // 保持原 picker 的 change 形状，日期字段及整月查询仍由生成页转换。
    changeMonth(value) {
      if (this.disabled) return
      // #ifdef H5
      this.closePanel(true)
      // #endif
      this.$emit('change', { detail: { value } })
    },
    // #ifdef H5
    async togglePanel() {
      if (this.disabled) return
      if (this.open) {
        this.closePanel()
        return
      }
      this.today = currentMonth()
      this.year = Number((this.month || this.today).slice(0, 4))
      this.placement = { visibility: 'hidden' }
      this.open = true
      await this.$nextTick()
      if (!this.open) return
      this.positionPanel()
      if (!this.open) return
      document.addEventListener('pointerdown', this.closeOutside, true)
      document.addEventListener('focusin', this.closeOutside, true)
      document.addEventListener('keydown', this.handleEscape, true)
      window.addEventListener('resize', this.positionPanel)
      window.addEventListener('scroll', this.positionPanel, true)
      window.addEventListener('popstate', this.closePanel)
      await this.$nextTick()
      if (!this.open) return
      const panel = this.$refs.panel.$el
      const initial = panel.querySelector(`[data-month="${this.month || this.today}"]`) ?? panel.querySelector('[data-month]')
      initial?.focus({ preventScroll: true })
    },
    moveYear(offset) {
      this.year = Math.min(9999, Math.max(1, this.year + offset))
    },
    // 面板挂到 body 以跨过筛选栏和详情卡片的裁剪；贴近边缘时收窄或向上展开。
    positionPanel() {
      const trigger = this.$refs.control.$el.getBoundingClientRect()
      const panel = this.$refs.panel.$el
      const { clientWidth, clientHeight } = document.documentElement
      if (!trigger.width || trigger.top >= clientHeight || trigger.bottom <= 0) {
        this.closePanel()
        return
      }
      const inset = 8
      const gap = 10
      const width = Math.min(322, clientWidth - inset * 2)
      const center = trigger.left + trigger.width / 2
      const left = Math.max(inset, Math.min(center - width / 2, clientWidth - width - inset))
      const below = clientHeight - trigger.bottom - gap - inset
      const above = trigger.top - gap - inset
      this.above = panel.firstElementChild.scrollHeight > below && above > below
      this.placement = {
        width: `${width}px`,
        left: `${left}px`,
        top: this.above ? 'auto' : `${trigger.bottom + gap}px`,
        bottom: this.above ? `${clientHeight - trigger.top + gap}px` : 'auto',
        '--month-panel-height': `${Math.max(0, this.above ? above : below)}px`,
        '--month-arrow-left': `${Math.max(12, Math.min(center - left, width - 12))}px`
      }
    },
    closeOutside(event) {
      if (!this.$refs.control.$el.contains(event.target) && !this.$refs.panel.$el.contains(event.target)) this.closePanel()
    },
    handleEscape(event) {
      if (event.key !== 'Escape') return
      event.preventDefault()
      // 移动筛选和详情弹窗内先收起月份面板，保留外层弹窗。
      event.stopPropagation()
      this.closePanel(true)
    },
    closePanel(restoreFocus = false) {
      this.open = false
      this.removePanelListeners()
      if (restoreFocus === true) this.$refs.trigger.$el.focus({ preventScroll: true })
    },
    removePanelListeners() {
      document.removeEventListener('pointerdown', this.closeOutside, true)
      document.removeEventListener('focusin', this.closeOutside, true)
      document.removeEventListener('keydown', this.handleEscape, true)
      window.removeEventListener('resize', this.positionPanel)
      window.removeEventListener('scroll', this.positionPanel, true)
      window.removeEventListener('popstate', this.closePanel)
    }
    // #endif
  }
}
</script>

<style lang="scss" scoped>
/* #ifdef H5 */
.month-picker,
.month-picker__popup {
  --month-accent: var(--yzp-theme-ink, var(--month-primary, #{$uni-primary}));
  box-sizing: border-box;
  color: $uni-main-color;
  font-size: 14px;
}

.month-picker {
  display: flex;
  min-width: 0;
  min-height: 36px;
  align-items: stretch;
  background: $uni-white;
  border: 1px solid $uni-border-3;
  border-radius: $uni-border-radius;
}

.month-picker:not(.is-disabled):focus-within,
.month-picker.is-open {
  border-color: var(--month-accent);
}

.month-picker.is-disabled {
  background: $uni-border-1;
}

.month-picker__trigger,
.month-picker__clear,
.month-picker__nav,
.month-picker__month {
  display: flex;
  align-items: center;
  cursor: pointer;
  outline-offset: -2px;
}

.month-picker__trigger {
  flex: 1;
  min-width: 0;
  gap: $uni-spacing-sm;
  padding: 0 10px;
  color: $uni-base-color;
  white-space: nowrap;
}

.month-picker__trigger text,
.month-picker__trigger uni-text {
  overflow: hidden;
  text-overflow: ellipsis;
}

.month-picker__value {
  color: $uni-main-color;
}

.month-picker__clear,
.month-picker__nav,
.month-picker__month {
  justify-content: center;
  border-radius: $uni-border-radius;
}

.month-picker__clear {
  width: 32px;
  color: $uni-base-color;
}

.month-picker__popup {
  position: fixed;
  z-index: 1100;
  border: 1px solid $uni-border-3;
  border-radius: $uni-border-radius;
  background: $uni-white;
  box-shadow: 0 4px 18px rgba(0, 0, 0, .12);
}

.month-picker__popup::before {
  content: '';
  position: absolute;
  left: var(--month-arrow-left);
  top: -5px;
  width: 8px;
  height: 8px;
  background: inherit;
  border-top: 1px solid $uni-border-3;
  border-left: 1px solid $uni-border-3;
  transform: translateX(-50%) rotate(45deg);
}

.month-picker__popup.is-above::before {
  top: auto;
  bottom: -5px;
  transform: translateX(-50%) rotate(225deg);
}

.month-picker__panel {
  position: relative;
  max-height: var(--month-panel-height, none);
  overflow: auto;
}

.month-picker__header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 6px $uni-spacing-sm;
  border-bottom: 1px solid $uni-border-2;
}

.month-picker__year {
  font-size: 16px;
  font-weight: 600;
}

.month-picker__nav {
  width: 40px;
  height: 40px;
}

.month-picker__months {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 2px;
  padding: $uni-spacing-sm $uni-spacing-base;
}

.month-picker__month {
  min-height: 60px;
  white-space: nowrap;
}

.month-picker__nav[aria-disabled='true'],
.is-disabled .month-picker__trigger {
  color: $uni-secondary-color;
  cursor: default;
}

.month-picker__month[aria-current='date'],
.month-picker__month[aria-pressed='true'] {
  color: var(--month-accent);
  font-weight: 600;
}

.month-picker__month[aria-pressed='true'] {
  background: var(--yzp-theme-subtle, #{mix($uni-white, $uni-primary, 88%)});
}

@media (hover: hover) {
  .month-picker__clear:hover,
  .month-picker__nav:not([aria-disabled='true']):hover,
  .month-picker__month:hover {
    color: var(--month-accent);
  }
}

.month-picker [role='button']:focus-visible,
.month-picker__popup [role='button']:focus-visible {
  outline: 2px solid var(--month-accent);
}
/* #endif */
</style>
