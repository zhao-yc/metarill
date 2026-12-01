/** 预设 ID 是跨设备持久化契约，色值用于 H5 渲染。 */
export const appearancePresets = Object.freeze([
  { key: 'red', name: '珊瑚红', color: '#ff5557' },
  { key: 'pink', name: '玫瑰粉', color: '#ff4d88' },
  { key: 'orange', name: '活力橙', color: '#f69817' },
  { key: 'yellow', name: '金黄色', color: '#ffd600' },
  { key: 'lime', name: '青柠绿', color: '#91c950' },
  { key: 'green', name: '草木绿', color: '#2da632' },
  { key: 'teal', name: '青绿色', color: '#00a8ae' },
  { key: 'cyan', name: '湖蓝色', color: '#2aaed1' },
  { key: 'blue', name: '亮蓝色', color: '#007aff' },
  { key: 'indigo', name: '靛蓝色', color: '#5865b7' },
  { key: 'purple', name: '葡萄紫', color: '#824ed8' },
  { key: 'black', name: '墨黑色', color: '#171717' }
])

export function normalizeAppearanceColor(value) {
  if (typeof value !== 'string') return null
  const color = value.trim().toLowerCase()
  if (/^#[a-f0-9]{6}$/.test(color)) return color
  if (/^#[a-f0-9]{3}$/.test(color)) return '#' + [...color.slice(1)].map(c => c + c).join('')
  return null
}

export function getAppearancePreset(key) {
  return appearancePresets.find(preset => preset.key === key)
}

function channels(color) {
  return color.slice(1).match(/../g).map(part => Number.parseInt(part, 16))
}

function mix(color, other, weight) {
  const target = channels(other)
  return '#' + channels(color).map((channel, index) =>
    Math.round(channel * (1 - weight) + target[index] * weight).toString(16).padStart(2, '0')
  ).join('')
}

function luminance(color) {
  const linear = channels(color).map(value => {
    const channel = value / 255
    return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4
  })
  return linear[0] * 0.2126 + linear[1] * 0.7152 + linear[2] * 0.0722
}

export function appearanceContrast(first, second) {
  const a = luminance(first), b = luminance(second)
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05)
}

export function appearanceForeground(color) {
  return appearanceContrast(color, '#ffffff') >= 4.5 ? '#ffffff' : '#000000'
}

/** 保留原色用于色板和强调色，必要时单独压暗有文字的实心底色。 */
function darkenForContrast(color, surface) {
  let shade = color
  for (let step = 1; appearanceContrast(shade, surface) < 4.5; step++) {
    shade = mix(color, '#000000', step / 20)
  }
  return shade
}

/** 派生浅底强调文字和实心按钮的交互颜色。 */
export function appearanceTokens(value) {
  const primary = normalizeAppearanceColor(value) || '#007aff'
  const subtle = mix(primary, '#ffffff', 0.91)
  const ink = darkenForContrast(primary, subtle)
  // 金黄和青柠绿使用黑字，其余预设压暗实心底色以保证白字可读。
  const preset = appearancePresets.find(item => item.color === primary)
  const useWhiteForeground = preset
    ? preset.key !== 'yellow' && preset.key !== 'lime'
    : appearanceContrast(primary, '#ffffff') >= 4
  const button = useWhiteForeground ? darkenForContrast(primary, '#ffffff') : primary
  // 黑色主题的交互态需要提亮才有可见差异。
  const target = luminance(button) < 0.045 ? '#ffffff' : '#000000'
  const hover = mix(button, target, 0.08)
  const active = mix(button, target, 0.16)
  return {
    primary, ink, subtle, button, hover, active,
    foreground: appearanceForeground(button),
    'hover-foreground': appearanceForeground(hover),
    'active-foreground': appearanceForeground(active)
  }
}
