<template>
  <view ref="trigger" class="yzp-action-menu-trigger"
    role="button" tabindex="0" aria-haspopup="menu" :aria-label="label" :aria-expanded="open ? 'true' : 'false'"
    @click="toggle()" @keydown="onTriggerKeydown">
    <slot name="trigger" />
    <Teleport to="body">
      <view v-if="open" ref="panel" class="yzp-action-menu-panel" role="menu" tabindex="-1" :aria-label="label"
        :style="position" @keydown="onMenuKeydown">
        <view v-for="item in items" :key="item.id" class="yzp-action-menu-item" role="menuitem" tabindex="-1"
          @click="select(item.id)">
          <uni-icons v-if="item.icon" class="yzp-action-menu-icon" :type="item.icon" :size="17" aria-hidden="true" />
          <text>{{ item.name }}</text>
        </view>
      </view>
    </Teleport>
  </view>
</template>

<script>
const PANEL_WIDTH = 208;
const VIEWPORT_GUTTER = 12;
const TRIGGER_GAP = 7;

export default {
  props: {
    open: Boolean,
    items: { type: Array, required: true },
    label: { type: String, default: '账号菜单' }
  },
  emits: ['update:open', 'open', 'select'],
  data() { return { position: {}, openedWithKeyboard: false }; },
  watch: {
    open: 'updateVisibility',
    '$route.fullPath'() { this.close(); }
  },
  mounted() { if (this.open) this.updateVisibility(true); },
  beforeUnmount() { this.listen(false); },
  methods: {
    element(name) {
      const ref = this.$refs[name];
      return ref?.$el || ref;
    },
    updateVisibility(open) {
      this.listen(open);
      if (!open) return;
      this.$nextTick(() => {
        if (!this.open) return;
        this.updatePosition();
        // 鼠标打开时焦点落在面板，避免首项和悬停项同时高亮。
        if (this.openedWithKeyboard) this.focusItem(0);
        else this.element('panel')?.focus({ preventScroll: true });
      });
    },
    toggle(openedWithKeyboard = false) {
      if (this.open) this.close(true);
      else {
        this.openedWithKeyboard = openedWithKeyboard;
        this.$emit('update:open', true);
        this.$emit('open');
      }
    },
    close(restoreFocus = false) {
      if (!this.open) return;
      if (restoreFocus) this.element('trigger')?.focus({ preventScroll: true });
      this.$emit('update:open', false);
    },
    select(id) {
      if (!this.open) return;
      // 宿主先核对本次打开的会话，关闭后立即释放上下文。
      this.$emit('select', id);
      this.close(true);
    },
    /** 浮层位于 body，按触发器的实时视口坐标定位，避免顶栏裁切。 */
    updatePosition() {
      const anchor = this.element('trigger')?.getBoundingClientRect();
      if (!anchor?.width || !anchor.height) {
        this.close();
        return;
      }
      const { clientWidth, clientHeight } = document.documentElement;
      const width = Math.min(PANEL_WIDTH, clientWidth - VIEWPORT_GUTTER * 2);
      const left = Math.max(VIEWPORT_GUTTER, Math.min(anchor.right - width, clientWidth - width - VIEWPORT_GUTTER));
      const top = anchor.bottom + TRIGGER_GAP;
      this.position = { width: `${width}px`, left: `${left}px`, top: `${top}px`,
        maxHeight: `${Math.max(0, clientHeight - top - VIEWPORT_GUTTER)}px` };
    },
    listen(add) {
      const method = add ? 'addEventListener' : 'removeEventListener';
      document[method]('pointerdown', this.onOutsidePointer, true);
      window[method]('resize', this.updatePosition);
      window[method]('scroll', this.updatePosition, true);
    },
    onOutsidePointer(event) {
      if (!this.element('trigger')?.contains(event.target) && !this.element('panel')?.contains(event.target)) this.close();
    },
    menuItems() { return Array.from(this.element('panel')?.querySelectorAll('[role="menuitem"]') || []); },
    focusItem(index, items = this.menuItems()) { items[index]?.focus(); },
    onTriggerKeydown(event) {
      if (event.key === 'Escape' && this.open) this.close(true);
      else if (this.open && event.key === 'ArrowDown') this.focusItem(0);
      else if (['Enter', ' ', 'ArrowDown'].includes(event.key)) this.toggle(true);
      else return;
      event.preventDefault();
    },
    onMenuKeydown(event) {
      if (event.key === 'Tab') {
        // 菜单在 body 末尾，先回到触发器，浏览器再从原顶栏位置继续 Tab 顺序。
        this.close(true);
        return;
      }
      const items = this.menuItems();
      const index = items.indexOf(document.activeElement);
      switch (event.key) {
        case 'Escape': this.close(true); break;
        case 'ArrowDown': this.focusItem((index + 1) % items.length, items); break;
        case 'ArrowUp': this.focusItem(index > 0 ? index - 1 : items.length - 1, items); break;
        case 'Home': this.focusItem(0, items); break;
        case 'End': this.focusItem(items.length - 1, items); break;
        case 'Enter':
        case ' ': items[index]?.click(); break;
        default: return;
      }
      event.preventDefault();
      event.stopPropagation();
    }
  }
};
</script>

<style lang="scss" scoped>
.yzp-action-menu-trigger {
  cursor: pointer;
  border-radius: $uni-border-radius;
}

.yzp-action-menu-trigger:focus-visible {
  outline: 2px solid $uni-primary;
  outline-offset: 3px;
}

.yzp-action-menu-panel {
  position: fixed;
  z-index: 10001;
  display: grid;
  gap: 2px;
  box-sizing: border-box;
  overflow: auto;
  padding: $uni-spacing-sm;
  border: 1px solid $uni-border-1;
  border-radius: 8px;
  background: $uni-white;
  box-shadow: $uni-shadow-base;
  color: $uni-main-color;
}

.yzp-action-menu-item {
  display: flex;
  align-items: center;
  gap: 10px;
  min-height: 36px;
  box-sizing: border-box;
  padding: 4px 10px;
  border-radius: 6px;
  font-size: 14px;
  line-height: 20px;
  text-align: left;
  overflow-wrap: anywhere;
  cursor: pointer;
}

.yzp-action-menu-panel:focus {
  outline: none;
}

.yzp-action-menu-item:hover,
.yzp-action-menu-item:focus-visible {
  outline: none;
  background: mix($uni-primary, $uni-white, 7%);
}

.yzp-action-menu-icon {
  flex: none;
  color: $uni-base-color;
}
</style>
