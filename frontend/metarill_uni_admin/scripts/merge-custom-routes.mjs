import { readFile, writeFile } from 'node:fs/promises'
import { pathToFileURL } from 'node:url'
import { resolve } from 'node:path'

/** 在生成路由基础上确定性合并专用手写页面；重复执行不会重复添加或改写其他路由。 */
export function mergeCustomRoutes(document, routes) {
  if (!document || !Array.isArray(document.pages) || !Array.isArray(routes)) throw new Error('路由清单无效')
  const result=structuredClone(document), names=new Set()
  for (const route of routes) {
    // 原维护页迁回主目录，保留这一明确例外及旧书签入口。
    if (!route || typeof route.path!=='string' ||
        (!/^pages\/custom\/[a-z_]+$/.test(route.path) && route.path!=='pages/main/system_maintenance') ||
        names.has(route.path)) throw new Error('专用路由无效或重复')
    names.add(route.path)
    const existing=result.pages.findIndex(item=>item.path===route.path)
    if(existing>=0) result.pages[existing]=structuredClone(route)
    else result.pages.push(structuredClone(route))
  }
  return result
}
/** 从原壳模板只恢复固定三页签的图标，页面集合、布局、主题及其它配置逐字值保留。 */
export function mergePlatformShellNavigation(document, shell) {
  const paths=['pages/main/index','pages/main/menu','pages/main/my']
  if (!document || !Array.isArray(document.pages) || !Array.isArray(document.tabBar?.list) || !Array.isArray(shell?.tabBar?.list)) throw new Error('平台导航壳配置无效')
  const source=shell.tabBar.list
  if(source.length!==paths.length || source.some(tab=>!paths.includes(tab?.pagePath)) || new Set(source.map(tab=>tab.pagePath)).size!==paths.length) throw new Error('原壳页签声明无效或重复')
  const result=structuredClone(document)
  for(const path of paths) {
    const original=source.find(tab=>tab.pagePath===path), targets=result.tabBar.list.filter(tab=>tab?.pagePath===path)
    if(targets.length!==1 || !result.pages.some(page=>page?.path===path)) throw new Error('平台页签缺少唯一已注册页面：'+path)
    for(const key of ['iconPath','selectedIconPath']) {
      const icon=original[key]
      if(typeof icon!=='string' || !/^static\/images\/[a-z-]+\.png$/.test(icon)) throw new Error('原壳页签图标路径无效：'+path)
      targets[0][key]=icon
    }
  }
  return result
}
/** 平台生成同步入口复用原壳模板，只落盘专用路由和固定图标的确定性合并结果。 */
export async function syncCustomRoutes() {
  const target=new URL('../pages.json',import.meta.url)
  const previous=await readFile(target,'utf8'), routes=JSON.parse(await readFile(new URL('./custom-routes.json',import.meta.url),'utf8'))
  const shell=JSON.parse(await readFile(new URL('../../../backend/templates/standalone-frontend/frontend-pages.json.tpl',import.meta.url),'utf8'))
  const document=mergePlatformShellNavigation(mergeCustomRoutes(JSON.parse(previous),routes),shell)
  await syncCopyTablePages(document)
  await syncPlatformGeneratedPages(document)
  const output=JSON.stringify(document,null,2)+'\n'
  if(output!==previous) await writeFile(target,output)
  return {changed:output!==previous,routes:routes.length}
}
/** 平台复制表及弹层保留原页面的项目联动和筛选实现，路由同步只核对这两个平台页面。 */
async function syncCopyTablePages(document) {
  const pages=[
    ['copy_table-detail-1762697476680257537','复制表'],
    ['config_menu-list-2092484830187962370','选择一级菜单-全部项目']
  ]
  const managed=new URL('../pages/yzp/',import.meta.url)
  await Promise.all(pages.map(([page])=>readFile(new URL(page+'.vue',managed),'utf8')))
  for(const [page,title] of pages) {
    const path='pages/yzp/'+page
    const route={path,style:{navigationBarTitleText:title}}
    const index=document.pages.findIndex(item=>item.path===path)
    if(index<0)document.pages.push(route)
    else document.pages[index]=route
  }
}

/** 按同一版生成清单恢复原商务、版本和监控页，保留原选择页路由。 */
async function syncPlatformGeneratedPages(document) {
  const pageIds=new Set(['2071000000000001005','2116392805189423104','2064211306860253185','2071000000000001001',
    '2071000000000001002','2071000000000001003','2064229779845943298','2071000000000001004','2097212944302608384',
    '2096805747772825601','2096805771277705217','2096806070709260288','2097212842947252224','6186339797041152',
    '2060627326382751746','2060627352286773250','2060723920222425088'])
  const generated=new URL('../../../backend/generated/platform/frontend/',import.meta.url)
  const published=JSON.parse(await readFile(new URL('pages.generated.json',generated),'utf8'))
  const managed=new URL('../',import.meta.url)
  const routes=published.pages.filter(item=>/^pages\/yzp\/[a-z0-9_]+-(?:detail|list)-(\d+)$/.test(item.path)&&pageIds.has(item.path.split('-').at(-1)))
  for(const id of pageIds)
    if(routes.filter(route=>route.path.endsWith('-list-'+id)).length!==1)throw Error('缺少唯一的原平台列表路由：'+id)
  const plan=await Promise.all(routes.map(async route=>{
    const path=route.path
    const content=await readFile(new URL(path+'.vue',generated),'utf8')
    const target=new URL(path+'.vue',managed)
    const current=await readFile(target,'utf8').catch(error=>{
      if(error.code==='ENOENT')return null
      throw error
    })
    return {path,route,target,content,changed:current!==content}
  }))
  for(const item of plan) {
    if(item.changed)await writeFile(item.target,item.content)
    const index=document.pages.findIndex(route=>route.path===item.path)
    if(index<0) document.pages.push(item.route)
    else document.pages[index]=item.route
  }
}
if(process.argv[1] && import.meta.url===pathToFileURL(resolve(process.argv[1])).href) console.log(JSON.stringify(await syncCustomRoutes()))
