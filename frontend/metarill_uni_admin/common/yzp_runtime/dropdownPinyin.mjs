import { pinyin } from './vendor/pinyin-pro/pinyin.esm.mjs';

function optionLabel(option, dataKey) {
  const value = option?.[dataKey];
  return typeof value === 'string' || typeof value === 'number' ? String(value) : '';
}

function normalizePinyin(value) {
  return value.toLowerCase().replace(/\s+/g, '').replace(/ü/g, 'v');
}

/** 同时生成常用和姓氏读音。英文与数字保留在原位置，供混排名称检索。 */
function addPinyinKeys(keys, label, surname) {
  const tokens = pinyin(label, { type: 'all', toneType: 'none', v: true, surname });
  if (!tokens.some(token => token.isZh)) return;

  keys.add(normalizePinyin(tokens.map(token => token.result).join('')));
  keys.add(normalizePinyin(tokens.map(token => token.isZh ? token.result[0] : token.origin).join('')));
}

/** 由组件的计算属性缓存，同名选项只转写一次，候选或显示名称变化时重新计算。 */
export function buildDropdownPinyinIndex(options, dataKey) {
  const index = new Map();
  for (const option of options) {
    const label = optionLabel(option, dataKey);
    if (index.has(label) || /^[\u0000-\u007f]*$/.test(label)) continue;

    const keys = new Set();
    addPinyinKeys(keys, label, 'off');
    addPinyinKeys(keys, label, 'head');
    index.set(label, [...keys]);
  }
  return index;
}

/** 只在输入拼音时读取缓存，保留原文匹配和候选对象的顺序与引用。 */
export function filterDropdownOptions(options, dataKey, input, getPinyinIndex) {
  if (!input.trim()) return options;

  const keyword = normalizePinyin(input);
  const index = /^[a-z0-9]+$/.test(keyword) ? getPinyinIndex() : null;
  return options.filter(option => {
    const label = optionLabel(option, dataKey);
    return label.includes(input) || index?.get(label)?.some(key => key.includes(keyword));
  });
}
