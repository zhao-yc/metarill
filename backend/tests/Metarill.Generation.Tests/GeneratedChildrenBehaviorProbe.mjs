import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated, plain } from './GeneratedOriginalVueHarness.mjs'
const root=process.argv[2],parentId='9007199254740993',childId='9007199254741001'
const read=name=>readFile(join(root,'frontend/pages/yzp/'+name),'utf8')
const parentSource=await read('customer-detail-101.vue'),listSource=await read('customer_note-list-201.vue'),detailSource=await read('customer_note-detail-201.vue'),createListSource=await read('customer_note-list-204.vue'),createDetailSource=await read('customer_note-detail-204.vue')
const lastPage=f=>f.pages().at(-1),lastWrite=f=>f.writes().at(-1)
const finishPage=(f,entry=lastPage(f),rows=[{id:childId,name:'当前子记录'}])=>f.respond(entry,{records:rows,pages:3,total:6})
/** 用原saveEntity和完整entity创建父记录，不能用手动赋id冒充保存闭环。 */
async function createParent(options){const f=mountGenerated(parentSource,{},{},options);assert.equal(f.state.originalChildrenReady,false);f.state.change('name','新父记录');f.state.saveEntity();await f.flush();assert.ok(lastWrite(f));assert.strictEqual(lastWrite(f).options.data,f.state.entity);f.respond(lastWrite(f),{id:parentId,name:'新父记录',locked:false});await f.flush();assert.equal(f.state.originalChildrenReady,true);return f}
const childList=(parent,extra={})=>mountGenerated(listSource,{parent_id:parent.state.id,parent_page_sn:'101',is_son_page:true,child_page_open_type:2,parentReadOnlyCondition:parent.state.readOnlyCondition,...extra})

{
 const parent=await createParent();try{
  assert.deepEqual(plain(parent.state.sonItems),['子页203','子页202','子页201']);assert.equal(parent.targets.length,3)
  parent.state.change('name','父表未保存字段');let refreshes=0;for(const target of parent.targets)target.refreshData=()=>refreshes++
  const before=parent.writes().length;parent.state.onClickSonItem({currentIndex:2});parent.state.refreshSonsData();await parent.flush()
  assert.equal(parent.state.currentSonItem,2);assert.equal(parent.writes().length,before);assert.equal(parent.state.entity.name,'父表未保存字段');assert.equal(refreshes,3)
 }finally{parent.app.unmount()}
 console.log('通过：原父表单实际保存、子页排序/Tab与刷新不写父脏字段')
}
{
 const project={detailPageMixins:{
  '101':{
   data(){return{projectHiddenChildPages:['203']}},
   computed:{hiddenChildPageIds(){return this.projectHiddenChildPages}}
  },
  '201':{created(){throw new Error('不能加载其他详情页的项目扩展')}}
 }}
 const parent=await createParent({project})
 try{
  const {state}=parent
  assert.ok(Array.isArray(state.sonPageIds),'原详情必须公布子页 ID 顺序')
  assert.deepEqual(plain(state.sonPageIds),['203','202','201'])
  assert.deepEqual(plain(state.visibleSonIndices),[1,2]);assert.equal(state.activeSonItem,1)
  assert.ok(!parent.text().includes('子页203'));assert.ok(parent.text().includes('子页202'))
  assert.equal(parent.targets.length,2);assert.equal(state.$refs.ChildListcZ.parent_id,parentId)
  state.entity.locked=true;await parent.flush();assert.equal(state.$refs.ChildListcZ.parentReadOnlyCondition,true)
  state.onClickSonItem({currentIndex:2});await parent.flush();assert.equal(state.activeSonItem,2)
  state.projectHiddenChildPages=['203','201'];await parent.flush()
  assert.equal(state.activeSonItem,1);assert.ok(!state.$refs.ChildListcB)
  let refreshes=0;state.$refs.ChildListcZ.refreshData=()=>refreshes++
  state.refreshSonsData();await parent.flush();assert.equal(refreshes,1)
  state.projectHiddenChildPages=['203','202','201'];await parent.flush()
  assert.deepEqual(plain(state.visibleSonIndices),[]);assert.equal(state.activeSonItem,undefined)
  assert.ok(!parent.text().includes('子页202'));state.refreshSonsData();assert.equal(refreshes,1)
  state.projectHiddenChildPages=[];await parent.flush()
  assert.equal(state.activeSonItem,2);assert.equal(state.$refs.ChildListcB.parent_id,parentId)
  assert.equal(parent.writes().length,1)
 }finally{parent.app.unmount()}
 console.log('通过：原项目扩展按子页 ID 隐藏、恢复和选择页签，父键与只读状态保留')
}
{
 const child=mountGenerated(listSource,{parent_id:'',parent_page_sn:'101',is_son_page:true,child_page_open_type:2})
 try{
  assert.equal(child.pages().length,0);child.state.toDetail('');assert.equal(child.dialogs.length,1);assert.equal(child.navigations.length,0)
  child.setProps({parent_id:parentId});await child.flush();const old=lastPage(child);assert.equal(old.options.data.parentId,parentId)
  child.setProps({parent_id:'9007199254740995'});await child.flush();assert.equal(old.aborted,true);finishPage(child,old,[{id:childId,name:'旧父记录'}]);assert.equal(child.state.list.length,0)
  finishPage(child);await child.flush();assert.equal(child.state.list[0].name,'当前子记录')
 }finally{child.app.unmount()}
 console.log('通过：真实props换父、空父无请求/导航、旧父回执拒绝')
}
{
 const parent=await createParent(),child=childList(parent);let detail
 try{
  finishPage(child);parent.state.change('name','父表保留脏值');child.state.toDetail('');await child.flush();assert.equal(child.state.childDetailPopupVisible,true);assert.equal(child.navigations.length,0)
  detail=mountGenerated(detailSource,{is_props:true,props_id:'',props_parent_id:parentId,props_parent_page_sn:'101',parentReadOnlyCondition:false})
  detail.state.change('name','新增子项');detail.state.saveEntity();await detail.flush();const write=lastWrite(detail)
  assert.equal(write.options.url,'/admin/auto/customer_note/201/add?parentId='+parentId);if(detailSource.includes("@blur='saveOriginalListEdit()'")) assert.deepEqual(write.options.data,detail.state.entity);else assert.strictEqual(write.options.data,detail.state.entity);assert.equal(write.options.data.customerId,parentId)
  detail.respond(write,{id:childId,name:'新增子项',customerId:parentId,remark:null});await detail.flush()
  const changed=detail.events.find(event=>event[0]==='onChange');assert.equal(changed[1],'save');assert.ok(detail.events.some(event=>event[0]==='onPopClose'))
  child.state.handleChildDetailChange(changed[1]);child.state.closeChildDetailPopup();assert.equal(lastPage(child).options.data.parentId,parentId);assert.equal(parent.state.entity.name,'父表保留脏值');assert.equal(parent.writes().length,1)
 }finally{detail?.app.unmount();child.app.unmount();parent.app.unmount()}
 console.log('通过：原PC弹窗props/完整entity/父键/保存和关闭事件，只刷新子页')
}
{
 const parent=await createParent(),child=childList(parent)
 try{
  child.state.$deviceInfo.is_pc=false;child.state.filters.name='固定条件';child.state.filterList();finishPage(child)
  child.state.toDetail(childId);const navigation=child.navigations.at(-1),url=new URL('https://example.test'+navigation.url)
  assert.equal(url.pathname,'/pages/yzp/customer_note-detail-201');assert.equal(url.searchParams.get('parent_id'),parentId);assert.equal(url.searchParams.get('parent_page_sn'),'101')
  navigation.events.onChange('delete');assert.equal(lastPage(child).options.data.filters.name,'固定条件')
  const before=child.pages().length;child.setProps({parent_id:'9007199254740995'});await child.flush();const changedCount=child.pages().length;assert.ok(changedCount>before);navigation.events.onChange('delete');assert.equal(child.pages().length,changedCount)
  child.state.toDetail('子 &?/#');const encoded=new URL('https://example.test'+child.navigations.at(-1).url);assert.equal(encoded.searchParams.get('id'),'子 &?/#')
 }finally{child.app.unmount();parent.app.unmount()}
 console.log('通过：移动端保持原新页路由、筛选快照和URL编码、换父后旧返回事件失效')
}
{
 const parent=await createParent()
 try{
  parent.state.entity.locked=true
  await parent.flush()
  assert.equal(parent.state.readOnlyCondition,true)
  for(const [desktop,openType] of [[true,1],[false,1],[false,2]]){
   const child=childList(parent,{child_page_open_type:openType})
   let detail,writable
   try{
    child.state.$deviceInfo.is_pc=desktop
    finishPage(child)
    child.state.toDetail('')
    assert.equal(child.navigations.length,0)
    child.state.toDetail(childId)
    const params=new URL('https://example.test'+child.navigations.at(-1).url).searchParams
    assert.equal(params.get('parentReadOnly'),'1','打开新页面须携带父页只读状态')
    assert.equal(params.get('parent_id'),parentId)
    detail=mountGenerated(detailSource,{},Object.fromEntries(params))
    detail.respond(detail.requests.at(-1),{id:childId,name:'只读子项',customerId:parentId})
    await detail.flush()
    assert.equal(detail.state.readOnlyCondition,true)
    const requestCount=detail.requests.length
    detail.state.change('name','不应写入');detail.state.saveEntity();detail.state.deleteEntity()
    await detail.flush()
    assert.equal(detail.requests.length,requestCount)
    assert.equal(detail.dialogs.length,0)
    assert.equal(detail.state.entity.name,'只读子项')

    child.setProps({parentReadOnlyCondition:false});await child.flush()
    child.state.toDetail(childId)
    const editableParams=new URL('https://example.test'+child.navigations.at(-1).url).searchParams
    assert.equal(editableParams.has('parentReadOnly'),false)
    writable=mountGenerated(detailSource,{},Object.fromEntries(editableParams))
    writable.respond(writable.requests.at(-1),{id:childId,name:'可修改子项',customerId:parentId})
    await writable.flush()
    assert.equal(writable.state.readOnlyCondition,false)
   }finally{writable?.app.unmount();detail?.app.unmount();child.app.unmount()}
  }
 }finally{parent.app.unmount()}
 console.log('通过：桌面独立页与移动子详情继承父页只读，重新从可写父页进入可编辑')
}
{
 const detail=mountGenerated(detailSource,{is_props:true,props_id:childId,props_parent_id:parentId,props_parent_page_sn:'101',parentReadOnlyCondition:true})
 try{
  detail.respond(detail.requests.at(-1),{id:childId,name:'只读子项',remark:'<p>原文</p>'});await detail.flush();assert.equal(detail.state.readOnlyCondition,true)
  detail.state.change('name','不应写入');detail.state.saveEntity();detail.state.deleteEntity();await detail.flush();assert.equal(detail.writes().length,0);assert.equal(detail.state.entity.name,'只读子项');assert.equal(detail.dialogs.length,0)
  // 复制有独立页权。只读详情仍可打开已有授权的复制确认，取消不发送请求。
  const beforeCopy=detail.requests.length
  detail.state.copyEntity();assert.equal(detail.dialogs.length,1)
  const copy=detail.dialogs.pop();assert.equal(copy.title,'确定要复制吗？');copy.success({confirm:false})
  assert.equal(detail.requests.length,beforeCopy)
  detail.state.remarkRtfDo('edit');assert.equal(detail.navigations.length,0);detail.state.remarkRtfDo('review');assert.equal(detail.navigations.length,1)
  detail.setPermission(false);detail.state.copyEntity();assert.equal(detail.dialogs.length,0)
 }finally{detail.app.unmount()}
 console.log('通过：原只读子页允许预览，保存和删除受限，复制独立鉴权')
}
{
 // 用实际生成子页确认授权复制和删除，核对父级、字符串 ID 及一次性回执。
 const openChild=async (readOnly=false)=>{
  const detail=mountGenerated(detailSource,{is_props:true,props_id:childId,props_parent_id:parentId,props_parent_page_sn:'101',parentReadOnlyCondition:readOnly})
  detail.respond(detail.requests.at(-1),{id:childId,name:'当前子记录',customerId:parentId})
  await detail.flush()
  return detail
 }
 const copies=detail=>detail.requests.filter(item=>item.options.method==='POST'&&item.options.url.includes('/copy/'))
 const deletions=detail=>detail.requests.filter(item=>item.options.method==='DELETE')
 const copy=await openChild(true)
 try {
  assert.equal(copy.state.readOnlyCondition,true)
  assert.equal(copy.state.canCopyOriginalRecord,true)
  let canCopy=true
  copy.yzp.hasPagePermission=(_,permission)=>permission!=='is_copy'||canCopy
  copy.state.copyEntity()
  canCopy=false
  copy.dialogs.at(-1).success({confirm:true})
  assert.equal(copies(copy).length,0,'确认时须复核独立复制权')
  canCopy=true
  copy.state.copyEntity()
  const confirmation=copy.dialogs.at(-1)
  confirmation.success({confirm:true})
  assert.equal(copies(copy).length,1,'已有独立复制权的只读子页应发出复制请求')
  const request=copies(copy)[0]
  assert.equal(request.options.url,'/admin/auto/customer_note/201/copy/'+childId+'?parentId='+parentId)
  assert.equal(request.options.data,undefined)
  copy.respond(request,{id:'9007199254741002'})
  confirmation.success({confirm:true})
  assert.equal(copies(copy).length,1,'首笔完成后同一确认仍只能使用一次')
  assert.deepEqual(copy.events.filter(event=>['onChange','onPopClose'].includes(event[0])),[['onChange','copy'],['onPopClose']])
 } finally { copy.app.unmount() }

 const removing=await openChild()
 try {
  let canDelete=true
  removing.yzp.hasPagePermission=(_,permission)=>permission!=='is_delete'||canDelete
  removing.state.deleteEntity()
  canDelete=false
  removing.dialogs.at(-1).success({confirm:true})
  assert.equal(deletions(removing).length,0,'确认时须复核独立删除权')
  canDelete=true
  removing.state.deleteEntity()
  const stale=removing.dialogs.at(-1)
  removing.state.deleteEntity()
  const current=removing.dialogs.at(-1)
  stale.success({confirm:true})
  assert.equal(deletions(removing).length,0,'已替换的旧确认不能先执行')
  current.success({confirm:true})
  const request=deletions(removing)[0]
  assert.equal(request.options.url,'/admin/auto/customer_note/201?parentId='+parentId)
  assert.equal(request.options.data.id,childId)
  removing.respond(request,'删除成功')
  current.success({confirm:true})
  assert.equal(deletions(removing).length,1)
  assert.deepEqual(removing.events.filter(event=>['onChange','onPopClose'].includes(event[0])),[['onChange','delete'],['onPopClose']])
 } finally { removing.app.unmount() }

 for(const confirmed of [false,true]){
  const changing=await openChild()
  try {
   changing.state.copyEntity()
   const confirmation=changing.dialogs.at(-1)
   if(confirmed)confirmation.success({confirm:true})
   changing.setProps({props_id:'9007199254741002',props_parent_id:'9007199254740998'})
   await changing.flush()
   if(confirmed)changing.respond(copies(changing)[0],{id:'9007199254741009'})
   else confirmation.success({confirm:true})
   assert.equal(copies(changing).length,confirmed?1:0,'切换记录和父级使旧确认失效')
   assert.equal(changing.events.some(event=>['onChange','onPopClose'].includes(event[0])),false,'旧复制回执不能刷新或关闭新详情')
  } finally { changing.app.unmount() }
 }
}
if(detailSource.includes("@blur='saveOriginalListEdit()'")){
 // 原行内详情的失焦保存仍必须带当前父记录，并禁止继承只读时发写入请求。
 const detail=mountGenerated(detailSource,{is_props:true,props_id:childId,props_parent_id:parentId,props_parent_page_sn:'101',parentReadOnlyCondition:false})
 try{
  const loaded=detail.requests.at(-1)
  assert.ok(loaded.options.url.includes('parentId='+parentId))
  detail.respond(loaded,{id:childId,name:'原子记录',customerId:parentId})
  await detail.flush()
  detail.state.change('name','行内修改');detail.state.saveOriginalListEdit();await detail.flush()
  const write=lastWrite(detail)
  assert.equal(write.options.url,'/admin/auto/customer_note/201/update?parentId='+parentId)
  assert.equal(write.options.data.customerId,parentId)
  assert.equal(write.options.data.name,'行内修改')
  detail.respond(write,{id:childId,name:'行内修改',customerId:parentId});await detail.flush()
  detail.setProps({parentReadOnlyCondition:true});await detail.flush()
  detail.state.change('name','禁止行内写');detail.state.saveOriginalListEdit();await detail.flush()
  assert.equal(detail.writes().length,1)
 }finally{detail.app.unmount()}
 console.log('通过：原嵌入列表行内保存绑定当前父范围并继承只读')
}
{
 const create=mountGenerated(createDetailSource,{}, {parent_id:parentId,parent_page_sn:'101'}),list=mountGenerated(createListSource,{parent_id:parentId,parent_page_sn:'101',is_son_page:true})
 try{
  assert.equal(list.state.page_is_update,false);assert.equal(list.state.page_is_new,true);assert.equal(list.state.readOnlyCondition,false)
  assert.equal(create.state.readOnlyCondition,false);create.state.change('name','只允许新增');create.state.saveEntity();await create.flush();assert.equal(lastWrite(create).options.url,'/admin/auto/customer_note/204/add?parentId='+parentId)
  create.respond(lastWrite(create),{id:childId,name:'只允许新增',customerId:parentId});await create.flush();assert.equal(create.state.readOnlyCondition,true)
  const before=create.writes().length;create.state.change('name','不能更新');create.state.saveEntity();await create.flush();assert.equal(create.writes().length,before)
 }finally{create.app.unmount();list.app.unmount()}
 console.log('通过：原仅新增子页保留入口，保存后禁止更新')
}
{
 const detail=mountGenerated(detailSource,{is_props:true,props_id:'',props_parent_id:parentId,props_parent_page_sn:'101'})
 detail.state.change('name','迟到写入');detail.state.saveEntity();await detail.flush();const pending=lastWrite(detail);detail.app.unmount();detail.respond(pending,{id:childId,name:'迟到结果'});assert.equal(pending.aborted,true);assert.equal(detail.state.id,'');assert.equal(detail.events.length,0)
 console.log('通过：原详情卸载后写回执失效，不发送父事件')
}
