const openers = new WeakSet()

/** 移动 Web 使用页面栈，原候选组件和调用方回执均通过本次导航传递。 */
export function openMobileSelection(vm, component, title, props, selected, closed) {
  // #ifdef H5
  if (vm.$deviceInfo?.is_pc === false) {
    if (openers.has(vm)) return true
    openers.add(vm)
    let active = true
    const release = () => {
      if (!active) return
      active = false
      openers.delete(vm)
      closed?.()
    }
    uni.navigateTo({
      url: '/pages/main/relation_selection',
      events: {
        relationSelected(row) { if (active) selected(row) },
        relationSelectionClosed: release
      },
      success({ eventChannel }) {
        eventChannel.emit('relationSelectionContext', { component, title, props })
      },
      fail() {
        release()
        uni.showToast({ title: '选择页暂时无法打开', icon: 'none' })
      }
    })
    return true
  }
  // #endif
  return false
}
