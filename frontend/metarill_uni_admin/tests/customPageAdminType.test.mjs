import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { mountGenerated } from '../../../backend/tests/Metarill.Generation.Tests/GeneratedOriginalVueHarness.mjs'
const detail=await readFile(process.env.METARILL_CUSTOM_PAGE_DETAIL ??
 new URL('../pages/yzp/config_custom_page-detail-2062361618137833473.vue',import.meta.url),'utf8')
const list=await readFile(new URL('../pages/yzp/config_custom_page-list-2062361618137833473.vue',import.meta.url),'utf8')
const generatedList=await readFile(new URL('../../../backend/generated/platform/frontend/pages/yzp/config_custom_page-list-2062361618137833473.vue',import.meta.url),'utf8')
const field='2200000000000101010',endpoint='/admin/auto/config_custom_page/2062361618137833473/findNameIdYzAdminType'+field
/** 编译并挂载真实原详情及分页mixin，复用现有Vue宿主，不复制生产状态或替代候选控件。 */
function fixture(){return mountGenerated(detail,{}, {})}
/** 平台保留页与重新生成页使用各自的实际 change 绑定。 */
function selectorChange(page, field, item) {
 const selector = detail.match(new RegExp("<zxz-uni-data-select[^>]*='entity\\." + field + "'[^>]*>"))?.[0]
 const handler = selector?.match(/@change='(\w+)'/)?.[1]
 assert.ok(handler, field)
 page[handler](item)
}

test('自定义页后台List选择器保留搜索、ID/name回调和原组件接口',()=>{
 const selector=detail.match(/<zxz-uni-data-select[^>]*(?::model-value|v-model)='entity.yzAdminTypeId'[^>]*>/)?.[0]
 assert.ok(selector)
 assert.match(selector,/\s:model-value='entity.yzAdminTypeId'/)
 assert.match(selector,/\bfilterable\b/)
 assert.match(selector,/dataKey='name'[^>]*dataValue='id'/)
 assert.match(selector,/@change='yz_admin_typeSelectChange'/)
 assert.match(detail,/readonlyDisplayText\(entity.yzAdminTypeName\)/);assert.doesNotMatch(detail,/<picker\b|<uni-data-select\b/)
 const f=fixture();try{
 assert.equal(f.state.entity.yzAdminTypeId,'');assert.equal(f.state.entity.yzAdminTypeName,'')
 f.state.yz_admin_typeSelectChange({id:'9007199254740993',name:'管理后台'});assert.equal(f.state.entity.yzAdminTypeId,'9007199254740993');assert.equal(f.state.entity.yzAdminTypeName,'管理后台')
 f.state.yz_admin_typeSelectChange(null);assert.equal(f.state.entity.yzAdminTypeId,'');assert.equal(f.state.entity.yzAdminTypeName,'')
 }finally{f.app.unmount()}
})

test('切换所属后台同时更新名称和一级菜单候选范围',async()=>{
 const f=fixture()
 const menuField='2122976771870691328'
 const menuRequest=entry=>entry.options.url.endsWith(menuField+'/page')
 const first={id:'9007199254740993',name:'甲后台'}
 const second={id:'9007199254740995',name:'乙后台'}
 try{
  selectorChange(f.state,'yzAdminTypeId',first)
  assert.equal(f.state.entity.yzAdminTypeName,first.name)
  selectorChange(f.state,'configFirstMenuId',{id:'9007199254740994',name:'原目录'})
  f.state.openOriginalRemoteOptions(menuField)
  const old=f.requests.find(menuRequest)
  assert.equal(old.options.data.formParameters.configCustomPage.yzAdminTypeId,first.id)

  // 同一后台重选不清理现有目录。
  selectorChange(f.state,'yzAdminTypeId',first)
  assert.equal(f.state.entity.configFirstMenuId,'9007199254740994')
  selectorChange(f.state,'yzAdminTypeId',second)
  assert.equal(f.state.entity.yzAdminTypeId,second.id)
  assert.equal(f.state.entity.yzAdminTypeName,second.name)
  assert.equal(f.state.entity.configFirstMenuId,null)
  assert.equal(f.state.entity.configFirstMenuName,'')
  assert.equal(old.aborted,true)
  f.state.openOriginalRemoteOptions(menuField)
  const current=f.requests.at(-1)
  assert.ok(menuRequest(current))
  assert.equal(current.options.data.formParameters.configCustomPage.yzAdminTypeId,second.id)
  assert.equal(current.options.data.includeOptionDetail,true)
  assert.match(detail, /<zxz-uni-data-select[^>]*='entity\.configFirstMenuId'[^>]*\bshow-option-detail\b/)
  const selected={id:'22',value:'22',name:'乙目录',text:'乙目录',optionDetail:'所属后台：乙后台'}
  f.respond(current,{records:[selected],pages:'1'})
  f.respond(old,{records:[{id:'11',value:'11',name:'旧目录',text:'旧目录'}],pages:'1'})
  assert.equal(f.state.config_first_menu_list[0].name,selected.name)
  assert.equal(f.state.config_first_menu_list[0].optionDetail,selected.optionDetail)
  f.setProps({parentReadOnlyCondition:true})
  await f.flush()
  assert.match(f.text(),/乙后台/)
 }finally{f.app.unmount()}
})

test('原自定义页候选按固定字段分页，旧formParameters不进入严格分页协议',async()=>{
 const f=fixture();try{
 f.state.initLists();assert.equal(f.requests.length,0)
 f.state.openOriginalRemoteOptions(field)
 const request=f.requests.at(-1);assert.equal(request.options.url,endpoint+'/page');assert.equal(request.options.method,'POST');assert.equal(request.options.sendSessionId,true);assert.equal(request.options.data.formParameters,undefined);assert.equal(request.options.data.pageNo,1)
 f.respond(request,{records:[{id:'1',value:'1',name:'后台',text:'后台'}],pages:'1'});assert.equal(f.state.yz_admin_type_list[0].name,'后台')
 f.state.searchOriginalRemoteOptions(field,'无权限');await new Promise(resolve=>setTimeout(resolve,330))
 const denied=f.requests.at(-1);denied.options.success({code:500,msg:'无权限'});denied.options.complete?.()
 assert.equal(f.state.yz_admin_type_list.length,0);assert.match(f.dialogs.at(-1).content,/候选读取失败/);assert.equal(f.state.entity.yzAdminTypeId,'')
 }finally{f.app.unmount()}
})

test('整页及列级只读仍展示服务端名称，不触发编辑候选分页',async()=>{
 const f=fixture();try{
 f.setProps({parentReadOnlyCondition:true});await f.flush();assert.equal(f.state.readOnlyCondition,true);f.state.initLists();f.state.openOriginalRemoteOptions(field);assert.equal(f.requests.length,0);assert.equal(f.state.yzAdminTypeIdReadOnly,true)
 f.setProps({parentReadOnlyCondition:false});await f.flush();f.state.entity_column_readonly.yzAdminTypeId=true;assert.equal(f.state.yzAdminTypeIdReadOnly,true)
 f.state.entity_column_readonly.yzAdminTypeId=false;assert.equal(f.state.yzAdminTypeIdReadOnly,false)
 }finally{f.app.unmount()}
})

test('PC与移动列表都展示后台名称并复用原一级菜单筛选控件',()=>{
 assert.equal((list.match(/relationDisplayText\(item.yzAdminTypeName\)/g)||[]).length,2)
 assert.match(list,/<uni-th >所属后台<\/uni-th>/);assert.match(list,/<view class='row-item'><text>所属后台<\/text>/)
 assert.match(list,/page_is_filter: true/);assert.doesNotMatch(list,/item.yzAdminTypeId\s*}}/)
 const selectors=[...list.matchAll(/<zxz-uni-data-select[^>]*v-model='filters\.configFirstMenuId'[^>]*>/g)]
 assert.equal(selectors.length,2)
 for(const field of ['id','name','pagePath']){
  const inputs=[...list.matchAll(/<uni-easyinput[^>]*>/g)].map(match=>match[0])
   .filter(input=>input.includes("v-model='filters."+field+"'"))
  assert.equal(inputs.length,2,field)
  assert.ok(inputs.every(input=>input.includes("@confirm='filterList'")))
 }
 for(const [selector] of selectors){
  assert.match(selector,/:localdata='config_first_menu_list' filterable/)
  assert.match(selector,/show-option-detail/)
  assert.match(selector,/@loadMore="moreOriginalRemoteOptions/)
 }
})

test('桌面列、移动卡片及详情沿用原一级菜单和页面信息顺序',async()=>{
 const generatedDetail=await readFile(new URL('../../../backend/generated/platform/frontend/pages/yzp/config_custom_page-detail-2062361618137833473.vue',import.meta.url),'utf8')
 const listFields=['一级菜单','页面名称','页面路径','显示左侧','显示顶部','排序号']
 const addedFields=['查看','新建','修改','删除','导出','所属后台']
 for(const current of [list,generatedList]){
  assert.deepEqual([...current.matchAll(/<uni-th\b[^>]*>([^<]+)<\/uni-th>/g)].map(match=>match[1]),['操作',...listFields,...addedFields])
  assert.deepEqual([...current.matchAll(/<view class='row-item'><text>([^<]+)<\/text>/g)].map(match=>match[1]),[...listFields,...addedFields])
  assert.match(current,/<uni-td><text>\{\{\$yzp.relationDisplayText\(item.configFirstMenuName\)\}\}<\/text><\/uni-td>\s*<uni-td><text[^>]*>\{\{item.name\}\}/)
 }
 for(const current of [detail,generatedDetail]){
  const fields=[...current.matchAll(/<uni-forms-item label='[^']+' name='([^']+)'/g)].map(match=>match[1])
  assert.deepEqual(fields.slice(0,7),['configFirstMenuId','name','pagePath','navigationStyle','enablePullDownRefresh','isShowLeft','isShowTop'])
 }
})

test('导航样式和下拉刷新沿用原详情控件，不出现在桌面和移动列表',()=>{
 for (const currentList of [list, generatedList]) {
  assert.doesNotMatch(currentList,/item\.(navigationStyle|enablePullDownRefresh)|<text>(导航样式|下拉刷新)<\/text>|<uni-th[^>]*>(导航样式|下拉刷新)<\/uni-th>/)
 }
 for (const [label, field] of [['导航样式','navigationStyle'],['下拉刷新','enablePullDownRefresh']]) {
  assert.ok(detail.includes("label='"+label+"' name='"+field+"'"))
  assert.ok(detail.includes("v-model='entity."+field+"'"))
 }
})

test('列表一级菜单远程读取跨后台候选，筛选请求沿用原字符串ID',async()=>{
 const f=mountGenerated(list,{}, {})
 try{
  const column='2122976771870691328'
  const filterEndpoint='/admin/auto/config_custom_page/2062361618137833473/findNameIdConfigFirstMenu'+column+'Filter'
  const listEndpoint='/admin/auto/config_custom_page/2062361618137833473/page'
  const id='9007199254740993'
  f.state.openOriginalRemoteOptions(column)
  const first=f.requests.at(-1)
  assert.equal(first.options.url,filterEndpoint+'/page')
  assert.equal(first.options.data.formParameters,undefined)
  assert.equal(first.options.data.includeOptionDetail,true)
  const option={id,name:'甲目录',text:'甲目录',value:id,optionDetail:'所属后台：甲后台'}
  f.respond(first,{records:[option],pages:'2'})
  assert.equal(f.state.config_first_menu_list[0].id,id)
  f.state.moreOriginalRemoteOptions(column)
  const next=f.requests.at(-1)
  assert.equal(next.options.url,filterEndpoint+'/page')
  assert.equal(next.options.data.pageNo,2)
  f.respond(next,{records:[],pages:'2'})
  for(const request of f.requests.filter(item=>item.options.url===listEndpoint))
   f.respond(request,{records:[],total:'0',pages:'0'})
  Object.assign(f.state.filters,{id:'900719925474099_',configFirstMenuId:id,name:'页面',pagePath:'pages/custom'})
  await f.flush()
  f.state.filterList()
  const query=f.requests.at(-1)
  assert.equal(query.options.url,listEndpoint)
  assert.deepEqual(query.options.data.filters,
   {id:'900719925474099_',configFirstMenuId:id,name:'页面',pagePath:'pages/custom'})
  f.state.resetFilter()
  assert.deepEqual(f.state.filters,{})
 }finally{f.app.unmount()}
})
