import { cpSync, mkdirSync, readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const source = new URL('../node_modules/tinymce/', import.meta.url)
const output = new URL('../static/rich-text/tinymce/', import.meta.url)
const version = JSON.parse(readFileSync(new URL('package.json', source), 'utf8')).version
if (version !== '8.10.2') throw new Error('本地 TinyMCE 需要固定版本 8.10.2，请重新执行 npm ci。')
// 保留上游原始目录结构和许可，H5 编译按静态资源复制，不把核心打入主应用 JS。
mkdirSync(output, { recursive: true })
for (const asset of ['tinymce.min.js', 'license.md', 'notices.txt', 'icons', 'models', 'plugins', 'skins', 'themes']) {
 cpSync(fileURLToPath(new URL(asset, source)), fileURLToPath(new URL(asset, output)), { recursive: true })
}
