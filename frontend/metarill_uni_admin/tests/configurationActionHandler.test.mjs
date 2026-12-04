import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import { readFile } from 'node:fs/promises'
import * as relationRuntime from '../common/yzp_runtime/relationReadValues.js'
const source=await readFile(new URL('../common/yzp_runtime/yzp-runtime.js',import.meta.url),'utf8')
/** 执行真实公共按钮处理器，隔离网络和页面宿主，验证刷新回执不会覆盖编辑实体。 */
function fixture({ deferred = false, downloadGeneration } = {}){
 const events=[],toasts=[],dialogs=[],timers=[],navigations=[]
 const storage={loginStateId:'会话',sysParams:{yzProjectId:'777'}}
 const uni={$emit:(...args)=>events.push(args),showToast:options=>toasts.push(options),showModal:options=>dialogs.push(options),
  hideToast(){},navigateBack(){},navigateTo:options=>navigations.push(options.url),getStorageSync:key=>storage[key]}
 const context={...relationRuntime,uni,setTimeout:callback=>deferred?timers.push(callback):callback(),clearTimeout(){},
  utils:{openUrl:url=>navigations.push(url)},getApp:()=>({globalData:{environment:{base_url:'http://test/api'}}}),
  generationDownloadRequest:()=>({}),downloadGeneration}
 vm.runInNewContext(source.slice(source.indexOf('const TAB_BAR_PAGES')).replace('export default yzp;','globalThis.runtime=yzp;'),context)
 return {runtime:context.runtime,events,toasts,dialogs,timers,navigations}
}
const command=action=>({code:200,data:{type:'metarillRefresh',projectId:'777',configuration:{action,pageId:'999',adminTypeId:'888',created:true}}})
test('复制和创建页面只执行原详情刷新，配置回执不污染当前实体',()=>{
 for(const action of ['copyPage','createPage']){
  const f=fixture(),entity={id:'原页面',name:'保留'},calls=[]
  const page={entity,getEntity:()=>calls.push('详情'),refreshSonsData:()=>calls.push('子表')}
  f.runtime.customButtonHandler(command(action),page,false,'detail')
  assert.equal(page.entity,entity);assert.deepEqual(calls,['详情','子表']);assert.equal(f.toasts.length,1);assert.equal(f.events.length,0)
 }
})
test('菜单创建保留列表刷新并发送现有菜单变更事件',()=>{
 const f=fixture(),entity={id:'原页面'};let refresh=0
 const page={entity,getList:()=>refresh++}
 f.runtime.customButtonHandler(command('createMenu'),page,false,'list')
 assert.equal(refresh,1);assert.equal(page.entity,entity)
 assert.equal(f.events[0][0],'onMenuConfigurationChanged');assert.equal(f.events[0][1].projectId,'777');assert.equal(f.events[0][1].adminTypeId,'888')
})
test('配置回执仍遵守原自动关闭设置，失败不刷新也不污染实体',()=>{
 const f=fixture(),entity={id:'原页面'},calls=[]
 const page={entity,emitDetailChange:()=>calls.push('保存事件'),closeDetail:()=>calls.push('关闭')}
 f.runtime.customButtonHandler(command('copyPage'),page,true,'detail');assert.deepEqual(calls,['保存事件','关闭']);assert.equal(page.entity,entity)
 f.runtime.customButtonHandler({code:500,msg:'项目不匹配'},page,false,'detail');assert.equal(page.entity,entity);assert.equal(f.dialogs[0].content,'项目不匹配')
})
test('既有普通实体响应仍保留原赋值行为',()=>{
 const f=fixture(),entity={id:'原'},saved={id:'新'};const page={entity,getEntity(){}}
 f.runtime.customButtonHandler({code:200,data:saved},page,false,'detail');assert.equal(page.entity,saved)
})
test('旧业务按钮回执和已排队的提示都不能作用到新页面',()=>{
 const f=fixture({deferred:true});let active=true, refreshes=0
 const page={id:'当前记录',getList:()=>refreshes++},isCurrent=()=>active
 f.runtime.customButtonHandler(command('createPage'),page,false,'list',isCurrent)
 assert.equal(refreshes,1)
 assert.equal(f.timers.length,1)
 active=false
 f.timers.shift()()
 f.runtime.customButtonHandler({code:200,data:{type:'path',path:'/pages/old'}},page,false,'list',isCurrent)
 f.runtime.customButtonHandler({code:200,data:{type:'url',url:'https://example.test/old'}},page,false,'list',isCurrent)
 f.runtime.customButtonHandler({code:500,msg:'旧操作失败'},page,false,'list',isCurrent)
 assert.equal(refreshes,1)
 assert.deepEqual(f.toasts,[])
 assert.deepEqual(f.dialogs,[])
 assert.deepEqual(f.navigations,[])
})
test('生成包下载与结果提示沿用发起业务按钮时的列表范围',async()=>{
 let active=true,resolve,reject,current
 const f=fixture({downloadGeneration:(_,check)=>{
  current=check
  return new Promise((pass,fail)=>{resolve=pass;reject=fail})
 }})
 const result={code:200,data:{type:'metarillGenerate',projectId:'777'}}
 f.runtime.customButtonHandler(result,{},false,'list',()=>active)
 assert.equal(current(),true)
 resolve()
 await Promise.resolve()
 assert.equal(f.toasts[0].title,'生成包已开始下载')

 f.runtime.customButtonHandler(result,{},false,'list',()=>active)
 active=false
 assert.equal(current(),false)
 reject(new Error('切换范围后的旧下载失败'))
 await Promise.resolve()
 await Promise.resolve()
 assert.equal(f.toasts.length,1)
 assert.deepEqual(f.dialogs,[])
})

test('业务按钮返回无查询路径时使用点击行的长标识，保留已带查询的路径',()=>{
 const f=fixture(),page={id:'父记录'},rowId='9007199254740993'
 const result=path=>({code:200,data:{type:'path',path}})
 f.runtime.customButtonHandler(result('/pages/target'),page,false,'list',()=>true,rowId)
 f.runtime.customButtonHandler(result('/pages/target?id=预设'),page,false,'list',()=>true,rowId)
 assert.deepEqual(f.navigations,['/pages/target?id='+rowId,'/pages/target?id=预设'])
})

test('平台设备凭据弹窗和主动复制都校验原记录范围', async () => {
 const copied=[],forwarded=[],dialogs=[]
 const yzp={request(){},customButtonHandler:(...args)=>forwarded.push(args)}
 const uni={showModal:options=>dialogs.push(options),setClipboardData:options=>copied.push(options.data)}
 const adapter=await readFile(new URL('../common/yzp.js',import.meta.url),'utf8')
 vm.runInNewContext(adapter.replace(/^import[^\n]*\n/gm,'').replace('export default yzp',''),{
  uni,yzp,clearLoginStorageWithWorkspaceSelection(){}
 })
 const value='yzpmcp_'+'a'.repeat(32)
 const response={code:200,data:value},page={},id='9007199254740993'
 let active=true
 const current=()=>active
 yzp.customButtonHandler(response,page,false,'list',current,id)
 assert.equal(forwarded[0][4],current)
 assert.equal(forwarded[0][5],id)
 assert.equal(dialogs.length,1)
 dialogs[0].success({confirm:false})
 assert.deepEqual(copied,[])
 active=false
 dialogs[0].success({confirm:true})
 yzp.customButtonHandler(response,page,false,'list',current,id)
 assert.deepEqual(copied,[])
 assert.equal(dialogs.length,1)
 assert.equal(forwarded.length,1)
 active=true
 yzp.customButtonHandler(response,page,false,'list',current,id)
 dialogs[1].success({confirm:true})
 assert.deepEqual(copied,[value])
})
