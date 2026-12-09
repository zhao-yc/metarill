import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../..')
const require = createRequire(path.join(root, 'frontend/metarill_uni_admin/package.json'))
const Vue = require('vue'), { parse } = require('@vue/compiler-sfc'), { compile } = require('@vue/compiler-dom')
const runtime = path.join(root, 'frontend/metarill_uni_admin/common/yzp_runtime')
const output = process.argv[2], longId = '9007199254740993'
const expectedFilters = JSON.parse(process.argv[3] ?? '{}')
const plain = value => JSON.parse(JSON.stringify(value))

/** 从实际源码建立运行时，只替换宿主网络，不复制生成逻辑。 */
function exported(name, symbol, globals = {}) {
 const source = readFileSync(path.join(runtime, name), 'utf8').replace(/^import .*;?\s*$/gm, '').replace(/export function /g, 'function ')
 return new Function(...Object.keys(globals), source + ';return ' + symbol)(...Object.values(globals))
}

/** 原完整template由Vue编译并挂载；uni组件仅替换底层渲染宿主。 */
function fixture(page, props = {}, isPc = true, { canCreate = true, buttonIds, browser = false } = {}) {
 const requests = [], events = [], dialogs = [], subscriptions = new Map(), navigations = [], filterPopupCalls = [], windows = []
 const uni = { getStorageSync: key => key === 'loginStateId' ? '真实测试会话' : {}, $on(name,fn) { if(!subscriptions.has(name))subscriptions.set(name,new Set());subscriptions.get(name).add(fn) }, $off(name,fn) {subscriptions.get(name)?.delete(fn)}, $emit: (...args)=>events.push(args), showModal: value=>dialogs.push(value), navigateTo: value=>navigations.push(value), stopPullDownRefresh() {} }
 const yzp = { request(options){const request={options,aborted:false};requests.push(request);return{abort(){request.aborted=true}}}, hasPagePermission(_, right){return right !== 'is_new' || canCreate}, refreshCurrentPermissions(success){success()}, back(){}, showDetailPageSuccessToast(){}, hasButtonPermission(id){return !buttonIds || buttonIds.includes(id)} }
 const utils={isBlank:v=>v===undefined||v===null||v==='',getTodayDateAry:()=>['2026-10-20','2026-10-20']}
 const {createListPageMixin,isTextParentKey}=exported('listPageRuntime.js','{createListPageMixin,isTextParentKey}',{uni})
 const createOriginalListOptionsMixin=exported('originalListOptionsMixin.js','createOriginalListOptionsMixin',{uni,yzp,isTextParentKey})
 const createSelectionPageMixin=exported('selectionPageMixin.js','createSelectionPageMixin',{uni,yzp})
 const createOriginalSelectionPageMixin=exported('originalSelectionPageMixin.js','createOriginalSelectionPageMixin',{uni,createSelectionPageMixin})
 const imports={'@/common/yzp_runtime/originalListOptionsMixin':{createOriginalListOptionsMixin},'@/common/utils':utils,'@/common/project':{},'@/common/yzp_runtime/yzp-runtime':yzp,'@/common/yzp_runtime/menuRuntime':{menuBoolean:v=>v===true||v==='true'},'@/common/yzp_runtime/listPageRuntime':{createListPageMixin,isTextParentKey},'@/common/yzp_runtime/originalSelectionPageMixin':{createOriginalSelectionPageMixin}}
 const sourcePath=path.isAbsolute(page)?page:path.join(output,`frontend/pages/yzp/customer-list-${page}.vue`)
 const source=readFileSync(sourcePath,'utf8'), {descriptor,errors}=parse(source)
 assert.deepEqual(errors,[])
 // 行内详情作为真实 Vue 子组件挂载，只替换详情内部渲染。
 for (const match of descriptor.script.content.matchAll(/from\s+['"](@\/pages\/yzp\/[^'"]+\.vue)['"]/g))
  imports[match[1]] = {render(){return Vue.h('inline-detail')}}
 const template=compile(descriptor.template.content,{mode:'function',onError:error=>{throw error}})
 let script=descriptor.script.content.replace(/import\s+(.+?)\s+from\s+(['"])([^'"]+)\2\s*;/g,(_,name,q,id)=>`const ${name}=imports[${JSON.stringify(id)}]||{};`).replace('export default','return')
 const window = browser ? { open: (...args) => windows.push(args) } : undefined
 const component=new Function('imports','uni','getApp','window',`'use strict';\n${script}`)(imports,uni,()=>({globalData:{readOnly:false}}),window)
 component.render=new Function('Vue',template.code)(Vue)
 const element=(tag,text='')=>({tag,text,props:{},children:[],parent:null})
 const renderer=Vue.createRenderer({createElement:tag=>element(tag),createText:text=>element('#text',text),createComment:text=>element('#comment',text),setElementText(node,text){node.text=text;node.children=[]},setText(node,text){node.text=text},patchProp(node,key,previous,value){node.props[key]=value},insert(node,parent,anchor){if(node.parent)node.parent.children.splice(node.parent.children.indexOf(node),1);const i=anchor?parent.children.indexOf(anchor):-1;parent.children.splice(i<0?parent.children.length:i,0,node);node.parent=parent},remove(node){if(node.parent)node.parent.children.splice(node.parent.children.indexOf(node),1);node.parent=null},parentNode:node=>node.parent,nextSibling:node=>node.parent?.children[node.parent.children.indexOf(node)+1]||null})
 const input=Vue.shallowReactive({...props}),instance=Vue.shallowRef(null)
 const app=renderer.createApp({render(){return Vue.h(component,{...input,ref:instance})}});app.config.warnHandler=message=>{if(!message.includes('Property undefined')&&!message.includes('Failed to resolve component')&&!message.includes('is not defined on instance'))throw new Error(message)}
 app.component('yzp-popup',{setup(props,{slots,expose}){expose({open(type){filterPopupCalls.push(['open',type])},close(){filterPopupCalls.push(['close'])}});return()=>Vue.h('yzp-popup',{},slots.default?.())}});
 app.config.globalProperties.$deviceInfo={is_pc:isPc};app.config.globalProperties.$yzp=yzp
 const host=element('root');app.mount(host)
 return{vm:instance.value,app,input,requests,events,dialogs,navigations,filterPopupCalls,host,source,windows}
}
const success=(request,data)=>{request.options.success({code:200,data,map:{}});request.options.complete?.()}
const pageRequests=f=>f.requests.filter(r=>r.options.url.endsWith('/page')||r.options.url.endsWith('/menu_options'))
const findElement=(node,match)=>match(node)?node:node.children.map(child=>findElement(child,match)).find(Boolean)

/** 编译并点击生成的原生底栏，分别覆盖按钮授权、确认取消、站内跳转及 H5 新窗口。 */
async function verifyMobileActions() {
 const cases = [
  { canCreate: false, buttonIds: ['api','route','newWindow','batch'], browser: true, labels: ['调接口','打开内部页','打开新页面'] },
  { canCreate: false, buttonIds: ['newWindow'], labels: [] },
  { canCreate: false, buttonIds: ['batch'], browser: true, labels: [] },
  { canCreate: true, buttonIds: [], browser: true, labels: ['新增'] }
 ]
 for (const { labels, ...options } of cases) {
  const f = fixture('101', {}, false, options)
  try {
   await Vue.nextTick()
   const footer = findElement(f.host, node => node.props.class === 'bottom-buttons')
   assert.equal(Boolean(footer), labels.length > 0)
   const buttons = footer?.children.filter(node => node.tag === 'button') ?? []
   assert.deepEqual(buttons.map(node => node.text), labels)
   assert.ok(buttons.every(node => node.props.size === 'mini'))
   if (labels.includes('打开内部页')) {
    buttons[0].props.onClick()
    assert.equal(f.requests.at(-1).options.method, 'POST')
    assert.match(f.requests.at(-1).options.url, /^\/admin\/custom\/example\?parentId=/)
    buttons[1].props.onClick()
    f.dialogs.at(-1).success({ confirm: false })
    assert.equal(f.navigations.length, 0)
    buttons[1].props.onClick()
    f.dialogs.at(-1).success({ confirm: true })
    const navigation = f.navigations[0]
    assert.equal(navigation.url, '/pages/custom/example')
    navigation.success()
    buttons[2].props.onClick()
    assert.deepEqual(f.windows, [['https://example.test/portal','_blank']])
   }
  } finally { f.app.unmount() }
 }
}

if (expectedFilters?.mobileActions === true) {
 await verifyMobileActions()
 process.exit(0)
}

/** 使用原桌面表格和原移动操作，确认列表只在没有已确认记录时显示占位。 */
async function verifyLoading(isPc, kind) {
 const f = fixture('101', {}, isPc)
 const find = match => findElement(f.host, match)
 const skeletonClass = isPc && kind === 'table' ? 'yzp-list-skeleton__row' : 'yzp-list-skeleton__card'
 const skeleton = () => find(node => node.props.class === skeletonClass)
 const loadMore = () => find(node => node.tag === 'uni-load-more')
 try {
  await Vue.nextTick()
  const first = pageRequests(f)[0]
  assert.equal(first.options.showLoading, false)
  assert.equal(f.vm.listSkeletonRowCount, 2)
  assert.ok(skeleton())
  if (isPc && kind === 'table') {
   const header = find(node => node.tag === 'uni-tr' && node.children.some(child => child.tag === 'uni-th'))
   assert.equal(skeleton().children.filter(node => node.tag === 'uni-td').length,
    header.children.filter(node => node.tag === 'uni-th').length)
   assert.equal(find(node => node.text.includes('合计:')), undefined)
  }
  if (!isPc) assert.equal(loadMore(), undefined)

  first.options.success({code: 500, msg: '原列表读取失败'})
  first.options.complete()
  await Vue.nextTick()
  assert.equal(skeleton(), undefined)
  assert.equal(f.vm.list_error, '原列表读取失败')
  if (isPc) {
   const retry = find(node => node.tag === 'button' && (node.text === '重试加载' ||
    node.children.some(child => child.text === '重试加载')))
   assert.ok(retry)
   retry.props.onClick()
  } else loadMore().props.onClickLoadMore()
  const retry = pageRequests(f).at(-1)
  assert.deepEqual(plain(retry.options.data), plain(first.options.data))
  await Vue.nextTick()
  assert.ok(skeleton())
  success(retry, {records: [], total: 0, pages: 0})
  await Vue.nextTick()
  assert.equal(f.vm.list_error, '')
  assert.equal(f.vm.load_more_status, 'no-more')
  assert.equal(skeleton(), undefined)

  f.vm.refreshData()
  const loaded = pageRequests(f).at(-1)
  loaded.options.success({code: 200, data: {records: [{id: longId, name: '已确认记录'}], total: 3, pages: 2},
   map: {statistics: {totalAmount: {total: '12'}}}})
  loaded.options.complete()
  await Vue.nextTick()
  if (isPc && kind === 'table') assert.ok(find(node => node.text.includes('合计:')))
  if (isPc) f.vm.paginationChange({current: 2})
  else loadMore().props.onClickLoadMore()
  const next = pageRequests(f).at(-1)
  assert.equal(next.options.data.pageNo, 2)
  assert.equal(next.options.showLoading, isPc)
  await Vue.nextTick()
  assert.equal(skeleton(), undefined)
  assert.equal(f.vm.list[0].name, '已确认记录')
 } finally { f.app.unmount() }
}
if (typeof expectedFilters === 'string') {
 await verifyLoading(true, expectedFilters)
 await verifyLoading(false, expectedFilters)
 const selection = fixture('103')
 try {
  await Vue.nextTick()
  assert.equal(pageRequests(selection)[0].options.showLoading, undefined)
  assert.equal(findElement(selection.host, node => node.props.class === 'yzp-list-skeleton__row'), undefined)
 } finally { selection.app.unmount() }
 process.exit(0)
}

const normal=fixture('101')
try{
 assert.equal(normal.vm.page_is_update,false);assert.equal(normal.vm.page_is_new,true);assert.equal(normal.vm.readOnlyCondition,false)
 assert.equal(pageRequests(normal).length,1)
 const first=pageRequests(normal)[0];assert.equal(first.options.data.pageNo,1);assert.deepEqual(plain(first.options.data.filters),expectedFilters)
 // 单值常量控件按严格相等回显，默认值和实际候选必须使用同一类型。
 for(const [field,value] of Object.entries(expectedFilters)){
  const options=normal.vm[field+'Range']
  if(Array.isArray(options))assert.ok(options.some(option=>option.value===value),field+' 的默认值应匹配原候选')
 }
 normal.vm.billingMonthMonthFilterChange({detail:{value:'2024-02'}});assert.deepEqual(plain(normal.vm.filters.billingMonth),['2024-02-01','2024-02-29']);normal.vm.billingMonthMonthFilterChange({detail:{value:''}});assert.deepEqual(plain(normal.vm.filters.billingMonth),[])
 normal.vm.filters.name='未提交';assert.deepEqual(plain(first.options.data.filters),expectedFilters)
 success(first,{records:[{id:longId,name:'原名称'}],total:41,pages:3});await Vue.nextTick();assert.equal(normal.vm.list[0].name,'原名称')
 normal.vm.filterList();const filtered=pageRequests(normal).at(-1);assert.equal(filtered.options.data.filters.name,'未提交')
 success(filtered,{records:[{id:longId,name:'筛选结果'}],total:41,pages:3})
 normal.vm.paginationChange({current:2});const second=pageRequests(normal).at(-1);assert.equal(second.options.data.pageNo,2)
 success(second,{records:[{id:'9007199254740994',name:'第二页'}],total:41,pages:3});await Vue.nextTick();assert.equal(normal.vm.list[0].name,'第二页')
 normal.vm.nameSortChange({order:null});assert.equal(pageRequests(normal).at(-1).options.data.orderBy.order,null)
 normal.vm.toDetail(longId);assert.match(normal.navigations.at(-1).url,/customer-detail-101\?id=9007199254740993/)
 normal.vm.selectThis({id:longId,name:'原选择'});await Vue.nextTick()
 console.log('通过：原完整Vue模板编译挂载、冻结筛选、PC翻页、取消排序与原详情导航')
}finally{normal.app.unmount()}

/** 点击原移动端筛选和确定，再点击实际结果行回填。 */
async function verifyMobileSelection(page, record) {
 const single = fixture(page, {onOnPopSelect: row => single.events.push(['onPopSelect',row])}, false)
 try {
  const first = pageRequests(single)[0]
  success(first, {records: [], total: 0, pages: 0})
  await Vue.nextTick()
  const mobile = findElement(single.host, node => node.props.class === 'list-page-mobile')
  assert.ok(mobile)
  const filterBar = () => findElement(mobile, node => node.props.class === 'sort-filter-view')
  assert.ok(filterBar(), '启用筛选的原移动单选页应有筛选栏')
  const filter = findElement(filterBar(), node => node.props.class === 'filter-btn')
  filter.props.onClick()
  assert.deepEqual(single.filterPopupCalls, [['open','bottom']])

  const popup = findElement(single.host, node => node.props.class === 'filter-popup')
  const nameField = findElement(popup, node => node.props.label === '名称')
  const footer = findElement(popup, node => node.props.class === 'popup-footer')
  const [reset, confirm] = footer.children.filter(node => node.tag === 'button')
  assert.deepEqual([reset.text, confirm.text], ['重置', '确定'])
  assert.equal(confirm.props.type, 'primary')
  const input = findElement(nameField, node => node.tag === 'uni-easyinput')
  input.props['onUpdate:modelValue']('待清空')
  await Vue.nextTick()
  reset.props.onClick()
  await Vue.nextTick()
  assert.deepEqual(plain(single.vm.filters), {})
  assert.equal(input.props.modelValue, undefined)
  assert.deepEqual(single.filterPopupCalls, [['open','bottom']])
  assert.equal(pageRequests(single).length, 1)
  input.props['onUpdate:modelValue'](record.name)
  confirm.props.onClick()
  assert.deepEqual(single.filterPopupCalls, [['open','bottom'],['close']])
  const filtered = pageRequests(single).at(-1)
  assert.notEqual(filtered, first)
  assert.equal(filtered.options.url, first.options.url)
  assert.equal(filtered.options.data.pageNo, 1)
  assert.equal(filtered.options.data.filters.name, record.name)
  success(filtered, {records: [record], total: 1, pages: 1})
  await Vue.nextTick()

  const row = findElement(mobile, node => node.tag === 'uni-list-item' || ['yz-row','yz-row3'].includes(node.props.class))
  assert.equal(typeof row?.props.onClick, 'function', '原移动单选行必须可点击')
  row.props.onClick()
  assert.deepEqual(plain(single.events.filter(event => event[0] === 'onPopSelect')), [['onPopSelect',record]])
  assert.deepEqual(single.navigations, [])
  single.vm.page_is_filter = false
  await Vue.nextTick()
  assert.equal(filterBar(), undefined)
 } finally { single.app.unmount() }
}
await verifyMobileSelection('103', {id:longId,name:'移动单选'})
const platformPages = path.join(root,'frontend/metarill_uni_admin/pages/yzp')
await verifyMobileSelection(path.join(platformPages,'config_page-list-1869016706289577986.vue'), {id:longId,name:'移动选择配置页'})
await verifyMobileSelection(path.join(platformPages,'config_menu-list-2092484830187962370.vue'), {id:longId,name:'移动选择一级菜单'})

const selected=fixture('102',{selectedIds:[longId],selectedNames:['过期名称'],onOnPopSelect:rows=>selected.events.push(['onPopSelect',rows])})
try{
 const read=selected.requests.find(r=>r.options.url.endsWith('/selection/selected'));assert.ok(read)
 success(read,[{id:longId,name:'实时名称'}]);success(pageRequests(selected)[0],{records:[{id:'9007199254740994',name:'另一项'}],total:41,pages:3});await Vue.nextTick()
 assert.deepEqual(plain(selected.vm.selectedList),[{id:longId,name:'实时名称'}])
 selected.vm.chkChange(0);await Vue.nextTick();assert.equal(selected.vm.selectedList.length,2)
 selected.vm.toggleSelectedOnly();let page=pageRequests(selected).at(-1);assert.deepEqual(plain(page.options.data.selectedIds),[longId,'9007199254740994'])
 success(page,{records:[{id:longId,name:'实时名称',memo:'待清空',listOnly:'保留'},{id:'9007199254740994',name:'另一项'}],total:2,pages:1});await Vue.nextTick()
 // 实际生成的多选页保存通知走共同列表状态机，禁止把详情字段并进原列表。
 const requestsBeforeSave=pageRequests(selected).length
 selected.vm.handleDetailChange({action:'save',method:'update',entity:{id:longId,name:'已保存',memo:null,detailOnly:'详情值',isSelect:false}})
 await Vue.nextTick()
 assert.equal(pageRequests(selected).length,requestsBeforeSave)
 assert.deepEqual(plain(selected.vm.list[0]),{id:longId,name:'已保存',memo:null,listOnly:'保留',isSelect:true})
 const before=pageRequests(selected).length;selected.vm.selectAll();await Vue.nextTick();assert.equal(selected.vm.selectedList.length,0);assert.equal(selected.vm.list.length,0);assert.equal(pageRequests(selected).length,before)
 selected.vm.filterList();assert.equal(pageRequests(selected).length,before)
 selected.vm.sureSelect();const confirm=selected.requests.at(-1);assert.match(confirm.options.url,/selection\/selected$/);assert.deepEqual(plain(confirm.options.data.selectedIds),[])
 success(confirm,[]);await Vue.nextTick();assert.ok(selected.events.some(event=>event[0]==='onPopSelect'&&event[1].length===0))
 console.log('通过：原多选DOM、跨页草稿、完整回读、仅看已选清空后不查询全部、原row[]确认')
}finally{selected.app.unmount()}

/** 打开原弹层期间父表单回填新选择，旧的仅看已选响应不能覆盖新的全量列表。 */
const refreshed=fixture('102',{selectedIds:[longId],selectedNames:['历史名称']})
try {
 const otherId='9007199254740994'
 const selectedRequests=()=>refreshed.requests.filter(r=>r.options.url.endsWith('/selection/selected'))
 success(selectedRequests()[0],[{id:longId,name:'原已选'}])
 success(pageRequests(refreshed)[0],{records:[{id:longId,name:'原已选'},{id:otherId,name:'新已选'}],total:2,pages:1})
 await Vue.nextTick()
 refreshed.vm.toggleSelectedOnly()
 const restricted=pageRequests(refreshed).at(-1)
 assert.deepEqual(plain(restricted.options.data.selectedIds),[longId])
 const counts=[pageRequests(refreshed).length,selectedRequests().length]
 Object.assign(refreshed.input,{selectedIds:[otherId],selectedNames:['新已选']})
 await Vue.nextTick()
 assert.equal(refreshed.vm.showSelectedOnly,false)
 assert.equal(pageRequests(refreshed).length,counts[0]+1,'退出仅看已选后应刷新全量第一页')
 assert.equal(selectedRequests().length,counts[1]+1,'父表单同时更新ID和名称只回读一次')
 assert.equal(restricted.aborted,true)
 const full=pageRequests(refreshed).at(-1),read=selectedRequests().at(-1)
 assert.equal(full.options.data.pageNo,1)
 assert.deepEqual(plain(full.options.data.selectedIds),[])
 assert.deepEqual(plain(read.options.data.selectedIds),[otherId])
 success(full,{records:[{id:longId,name:'另一候选'},{id:otherId,name:'新已选'}],total:2,pages:1})
 success(read,[{id:otherId,name:'新已选'}])
 success(restricted,{records:[{id:longId,name:'迟到的旧行'}],total:1,pages:1})
 await Vue.nextTick()
 assert.deepEqual(plain(refreshed.vm.selectedList.map(row=>[row.id,row.name])),[[otherId,'新已选']])
 assert.deepEqual(plain(refreshed.vm.list.map(row=>[row.id,row.isSelect])),[[longId,false],[otherId,true]])
 refreshed.input.selectedNames=['过期名称']
 await Vue.nextTick()
 assert.equal(pageRequests(refreshed).length,counts[0]+1,'已在全量视图时更新原值无需刷新列表')
 assert.deepEqual(plain(selectedRequests().at(-1).options.data.selectedIds),[otherId])
} finally { refreshed.app.unmount() }

for(const value of ['[', '{}', '[0]', '["9223372036854775808"]', [Number.MAX_SAFE_INTEGER+1]]) {
 const invalid=fixture('102',{selectedIds:value,onOnPopSelect:rows=>invalid.events.push(['onPopSelect',rows])})
 try {
  await Vue.nextTick();assert.ok(invalid.vm.selectionError);assert.equal(invalid.requests.filter(r=>r.options.url.endsWith('/selection/selected')).length,0)
  const count=invalid.requests.length;invalid.vm.sureSelect();await Vue.nextTick()
  assert.equal(invalid.requests.length,count);assert.equal(invalid.events.filter(event=>event[0]==='onPopSelect').length,0);assert.match(invalid.dialogs.at(-1).content,/原已选值无效/)
 }finally{invalid.app.unmount()}
}
console.log('通过：非法原已选JSON/ID不能转成空确认，仅新增页面保留原新增入口')
