import {createHash} from 'node:crypto'
import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import {readFile} from 'node:fs/promises'
import {createListPageMixin} from '../common/yzp_runtime/listPageRuntime.js'
import {captureOriginalDetailContext} from '../common/yzp_runtime/pageWritePayload.js'
import {createGenerationAssistantBridge,generationAssistantActions,getOriginalGenerationId} from '../common/generationAssistantBridge.js'

const binding='11111111-1111-4111-8111-111111111111', id='22222222-2222-4222-8222-222222222222'
const turn=async()=>{for(let i=0;i<8;i++) await Promise.resolve()}
function view(action='sync-runtime', status='queued', extra={}) {return {requestId:id,bindingId:binding,projectId:'777',action,status,requestSha256:'a'.repeat(64),applied:status==='applied',outcome:status==='applied'?'applied':'not_applied',...extra}}
/** 执行真实共享handler并手动调度真实回调，传输合约替身不冒充浏览器验收。 */
function fixture(mode='apply') {
 const storage={loginStateId:'只在现有会话缓存',sysParams:{yzProjectId:'777'}},requests=[],dialogs=[],errors=[],toasts=[],timers=[]; let current=true
 const uni={getStorageSync:key=>storage[key],setStorageSync:(key,value)=>storage[key]=value,showModal:value=>dialogs.push(value),showToast:value=>toasts.push(value),showActionSheet:value=>value.success({tapIndex:0})}
 const yzp={request:value=>requests.push(value),showErrorModal:value=>errors.push(value)}
 const options={uni,yzp,projectId:'777',isCurrent:()=>current,schedule:callback=>{timers.push(callback);return timers.length},cancelSchedule:()=>{},newRequestId:()=>id}
 const helper=createGenerationAssistantBridge(options)
 return {storage,requests,dialogs,errors,toasts,timers,uni,yzp,options,helper,leave:()=>current=false,bindings:()=>requests.at(-1).success({code:200,data:[{bindingId:binding,projectId:'777',rootNamespace:'Example.Assistant',mode,allowedActions:mode==='apply'?[...Object.keys(generationAssistantActions),'generate-single-page']:[]} ]})}
}

test('原三个按钮保留原确认和各自GET，仅应用回执显示完成',async()=>{
 const source=await readFile(new URL('../pages/main/main.vue',import.meta.url),'utf8')
 for(const [method,action] of [['generateProjectConfig','generate-project-config'],['syncRuntime','sync-runtime'],['generateAllView','generate-all-page']]) {
  const f=fixture(); const context={uni:f.uni,yzp:f.yzp,createGenerationAssistantBridge:options=>createGenerationAssistantBridge({...options,schedule:f.options.schedule,cancelSchedule:f.options.cancelSchedule,newRequestId:()=>id})}
  vm.runInNewContext(source.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\s*$/gm,'').replace('export default','globalThis.component='),context)
  const component=Object.assign(context.component.data(),context.component.methods,{homeVisible:true}); component[method](); assert.equal(f.requests.length,0); assert.match(f.dialogs[0].title,/确定/); f.dialogs[0].success({confirm:false}); assert.equal(f.requests.length,0); f.dialogs[0].success({confirm:true}); assert.equal(f.requests[0].url,'/admin/sys/generation-assistant/bindings'); f.bindings(); await turn()
  const queued=f.requests.at(-1); assert.equal(queued.url,generationAssistantActions[action]); assert.equal(queued.method,'GET'); assert.equal(queued.header['X-Yzp-Agent-Confirm'],'true'); assert.equal(queued.header['X-Metarill-Assistant-Binding'],binding); assert.equal(queued.header['X-Yzp-Agent-Request-Id'],id)
  queued.success({code:200,data:view(action)}); await turn(); assert.equal(f.toasts.filter(item=>item.icon==='success').length,0); f.timers.shift()(); await turn(); assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id); f.requests.at(-1).success({code:200,data:view(action,'applied')}); await turn(); assert.equal(f.toasts.filter(item=>item.icon==='success').length,1); assert.match(f.toasts.find(item=>item.icon==='success').title,/完成/); assert.ok(!JSON.stringify(f.storage['metarill-generation-pending-v1']).includes('只在现有会话缓存'))
 }
})

test('只预览绑定明确无法写入；缺依赖提示原按钮补做而非扩大all',async()=>{
 for(const mode of ['preview','apply']) { const f=fixture(mode); f.helper.start('sync-runtime'); f.bindings(); await turn(); f.requests.at(-1).success({code:200,data:view('sync-runtime','dependencies_required',{preview:{requiredActions:['generate-project-config']}})}); await turn(); assert.equal(f.toasts.filter(item=>item.icon==='success').length,0); assert.match(f.dialogs[0].content,mode==='preview'?/无法写入/:/原按钮补做/); assert.equal(f.requests.filter(item=>item.url===generationAssistantActions['generate-project-config']).length,0) }
})

test('响应丢失只查询已登记UUID，首页恢复不重发三个生成GET',async()=>{
 const f=fixture(); f.helper.start('sync-runtime'); f.bindings(); await turn(); const original=f.requests.at(-1); original.fail(); await turn(); assert.equal(f.requests.filter(item=>item.url===generationAssistantActions['sync-runtime']).length,1); assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id)
 f.requests.at(-1).success({code:200,data:view('sync-runtime','applied')}); await turn(); assert.equal(f.toasts.filter(item=>item.icon==='success').length,1)
 f.storage['metarill-generation-pending-v1']=[{requestId:id,bindingId:binding,projectId:'777',action:'sync-runtime',mode:'apply'}]; f.helper.stop(); const next=createGenerationAssistantBridge(f.options); next.resume(); await turn(); assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id); assert.equal(f.requests.filter(item=>item.url===generationAssistantActions['sync-runtime']).length,1)
})

test('离开当前项目后迟到回执不显示成功，错误项目和伪applied拒绝',async()=>{
 for(const scenario of ['stale','project','fake']) { const f=fixture(); f.helper.start('sync-runtime'); f.bindings(); await turn(); const response=f.requests.at(-1); if(scenario==='stale')f.leave(); response.success({code:200,data:view('sync-runtime','applied',scenario==='project'?{projectId:'778'}:scenario==='fake'?{applied:false}:{})}); await turn(); assert.equal(f.toasts.filter(item=>item.icon==='success').length,0); if(scenario!=='stale') assert.equal(f.errors.length,1) }
})

test('空绑定、未知状态和BackendOnly失败都不能显示生成成功或要求日常手动JSON',async()=>{
 const f=fixture(); f.helper.start('sync-runtime'); f.requests[0].success({code:200,data:[]}); await turn(); assert.match(f.errors[0],/一次|先完成/); assert.equal(f.requests.length,1); assert.equal(f.toasts.filter(item=>item.icon==='success').length,0)
 const second=fixture(); second.helper.start('sync-runtime'); second.bindings(); await turn(); second.requests.at(-1).success({code:500,msg:'平台BackendOnly未写入源码'}); await turn(); assert.equal(second.toasts.filter(item=>item.icon==='success').length,0); assert.match(second.errors[0],/BackendOnly/); assert.equal(second.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id)
})

test('确认未入队的配置错误只提示一次，普通失败仍保留原编号回读',async()=>{
 const action='generate-all-page', message='页面 201 的字段 checked_ids 须开放 segment 的标量筛选'
 for(const rejected of [true,false]){
  const f=fixture()
  f.helper.start(action); f.bindings(); await turn()
  const submit=f.requests.at(-1)
  submit.success({code:500,msg:message,map:rejected?{generationRejectedBeforeQueue:true}:{}})
  await turn()
  assert.equal(f.toasts.length,0)
  if(rejected){
   assert.deepEqual(f.errors,[message])
   assert.equal(f.requests.at(-1),submit)
   assert.deepEqual(f.storage['metarill-generation-pending-v1'],[])
   f.helper.resume(); await turn()
   assert.equal(f.requests.at(-1),submit)
  }else{
   assert.match(f.errors[0],/只查询原任务/)
   assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id)
   assert.equal(f.storage['metarill-generation-pending-v1'][0].requestId,id)
  }
 }
})

/** 原按钮和搜索区保留既有模板字节，搜索栏等高样式与待回款区块分别核对。 */
test('在线接线保留原首页按钮和搜索，待回款区块与原版样式一致',async()=>{
 const source=await readFile(new URL('../pages/main/main.vue',import.meta.url),'utf8'); const digest=text=>createHash('sha256').update(text).digest('hex');
 const template=source.slice(source.indexOf('<template>'),source.indexOf('\n</template>')+'\n</template>'.length);
 const start=template.indexOf('\t\t<!-- 首页待回款只在未搜索时显示');
 const end=template.indexOf('\t\t<!-- 搜索结果 -->',start);
 assert.equal(digest(template.slice(start,end)),'52ad8cc2f5074848e6d61be32cfb2a2cd09b5c4540eace7c5ce6250274637094');
 assert.equal(digest(template.slice(0,start)+template.slice(end)),'1ef8c7d17c6be09567640af5c08e16a77ed7b91793bf05224591dc9fbf277379');
 const style=source.slice(source.indexOf('<style'));
 const styleStart=style.indexOf('\n/* 待回款沿用后台表格与主题色');
 const styleEnd=style.indexOf('</style>',styleStart);
 assert.equal(digest(style.slice(styleStart+1,styleEnd)),'ffa0a2c86809518be0499020fa8ddc2b9572ee21dba2ae4e73dc2a23a27fb04d');
 const shellStyle=style.slice(0,styleStart)+style.slice(styleEnd);
 // 仅取本次 H5 搜索框等高样式，其余样式仍与原冻结版本逐字节比较。
 const searchStyle=shellStyle.match(/\/\* #ifdef H5 \*\/\n\.main-home-page \.search-input-wrapper \{[\s\S]*?\n\/\* #endif \*\/\n\n/)?.[0];
 assert.ok(searchStyle,'首页缺少 H5 搜索栏等高样式');
 assert.equal(digest(searchStyle),'eff2e907ff9a852ed029c4ed3ffcd40974899ecc5d497eb3af97584c43ba4378');
 assert.equal(digest(shellStyle.replace(searchStyle,'')),'37c10b5c6ecdca8436199becfe769590384a71153d059a8a91c8dc3ee07ef7b5');
});

/** HBuilderX按uni.方法按需导入；对象简写uni不会被转换，须验证桥接不依赖空全局对象。 */
test('首页在HBuilderX按需API编译后仍可恢复和投递原按钮',async()=>{
 const source=await readFile(new URL('../pages/main/main.vue',import.meta.url),'utf8')
 for(const [method,action] of [['generateProjectConfig','generate-project-config'],['syncRuntime','sync-runtime'],['generateAllView','generate-all-page']]) {
  const f=fixture()
  const context={uni:{},compiledUni:f.uni,yzp:f.yzp,createGenerationAssistantBridge:options=>createGenerationAssistantBridge({...options,schedule:f.options.schedule,cancelSchedule:f.options.cancelSchedule,newRequestId:()=>id})}
  const script=source.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^import .*;\s*$/gm,'').replace('export default','globalThis.component=').replace(/\buni\.(getStorageSync|setStorageSync|showModal|showToast|showActionSheet)\b/g,'compiledUni.$1')
  vm.runInNewContext(script,context)
  const component=Object.assign(context.component.data(),context.component.methods,{homeVisible:true})
  assert.doesNotThrow(()=>component.enterHome())
  component[method]();f.dialogs.at(-1).success({confirm:true});f.bindings();await turn()
  assert.equal(f.requests.at(-1).url,generationAssistantActions[action])
  f.requests.at(-1).success({code:200,data:view(action,'applied')});await turn()
  assert.equal(f.errors.length,0);assert.equal(f.toasts.filter(item=>item.icon==='success').length,1)
 }
})

test('原首页和详情的生成代码请求按点击页面投递，应用前不显示成功',async()=>{
 const source=await readFile(new URL('../common/yzp.js',import.meta.url),'utf8')
 const page='9007199254740993'
 for(const original of [
  {method:'POST',url:'/admin/custom/config_page/generate_all?id='+page},
  {method:'POST',url:'/admin/sys/config_button/execute',data:{buttonId:'1675705392114606082',entityId:page,entity:{id:'2'}}}
 ]) {
  const f=fixture()
  const yzp={...f.yzp,customButtonHandler:()=>assert.fail('助手任务不能交给通用成功回调')}
  vm.runInNewContext(source.replace(/^import .*;?\s*$/gm,'').replace('export default yzp',''),{
   yzp,uni:f.uni,clearLoginStorageWithWorkspaceSelection(){},getOriginalGenerationId,
   createGenerationAssistantBridge:options=>createGenerationAssistantBridge({
    ...options,schedule:f.options.schedule,cancelSchedule:f.options.cancelSchedule,newRequestId:()=>id
   })
  })
  assert.equal(getOriginalGenerationId(original),page)
  yzp.request(original)
  assert.equal(f.requests[0].url,'/admin/sys/generation-assistant/bindings')
  if(original.data)original.data.entityId='42'
  f.bindings(); await turn()
  const submitted=f.requests.at(-1)
  assert.equal(submitted.url,original.url)
  assert.equal(submitted.method,'POST')
  assert.equal(submitted.header['X-Yzp-Agent-Request-Id'],id)
  if(original.data)assert.deepEqual(submitted.data,{buttonId:'1675705392114606082',entityId:page})
  submitted.success({code:200,data:view('generate-single-page','queued',{configPageId:page})})
  await turn()
  assert.equal(f.toasts.some(item=>item.icon==='success'),false)
  f.timers.shift()(); await turn()
  assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id)
  f.requests.at(-1).success({code:200,data:view('generate-single-page','applied',{configPageId:page})})
  await turn()
  assert.equal(f.toasts.filter(item=>item.icon==='success').length,1)
 }
})

test('单页响应丢失保留原页和请求号，恢复时拒绝错误页面回执',async()=>{
 const f=fixture(), page='9007199254740993'
 f.helper.start('generate-single-page',{method:'POST',url:'/admin/custom/config_page/generate_all?id='+page})
 f.bindings(); await turn(); f.requests.at(-1).fail(); await turn()
 assert.equal(f.storage['metarill-generation-pending-v1'][0].configPageId,page)
 assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/requests/'+id)
 f.helper.stop()
 const resumed=createGenerationAssistantBridge(f.options)
 resumed.resume(task=>task.action==='generate-single-page'); await turn()
 assert.equal(f.requests.filter(item=>item.method==='POST').length,1)
 f.requests.at(-1).success({code:200,data:view('generate-single-page','applied',{configPageId:'42'})})
 await turn()
 assert.equal(f.toasts.some(item=>item.icon==='success'),false)
 assert.match(f.errors.at(-1),/回执与当前任务不一致/)
})

/** 表批次的真假应用状态必须与每一页回执一致。 */
function tableView(table, status, pageStatuses) {
 const pages = pageStatuses.map((state, index) => ({
  configPageId: String(101 + index),
  requestId: state === 'not_started' ? null : '00000000-0000-4000-8000-00000000000' + index,
  status: state,
  applied: state === 'applied'
 }))
 return {requestId:id,bindingId:binding,projectId:'777',configTableId:table,status,applied:status==='applied',pages}
}

test('原首页、表列表和表详情按同一表投递，所有页面应用后才提示完成',async()=>{
 const table='9007199254740993', action='generate-table-pages'
 const adapter=await readFile(new URL('../common/yzp.js',import.meta.url),'utf8')
 const sources=['main/main.vue','yzp/config_table-list-6191083005411328.vue','yzp/config_table-detail-6191083005411328.vue']
 for(const [index,file] of sources.entries()) {
  const f=fixture()
  const yzp={...f.yzp,captureOriginalDetailContext:page=>captureOriginalDetailContext(page,()=>f.storage.loginStateId),
   customButtonHandler:()=>assert.fail('按表回执不能走通用下载或成功回调')}
  const context={yzp,uni:f.uni,clearLoginStorageWithWorkspaceSelection(){},getOriginalGenerationId,
   createGenerationAssistantBridge:options=>createGenerationAssistantBridge({...options,
    schedule:f.options.schedule,cancelSchedule:f.options.cancelSchedule,newRequestId:()=>id})}
  vm.runInNewContext(adapter.replace(/^import .*;?\s*$/gm,'').replace('export default yzp',''),context)
  const source=await readFile(new URL('../pages/'+file,import.meta.url),'utf8')
  const method=index===0?'configTableGenerateAll':'customerButtonHandler1861242035055382529'
  const end=index===2?'(?=,customerButtonHandler[0-9]+:)':'\\n\\s*\\}(?=,)'
  const handler=source.match(new RegExp(method+': (function *\\((?:item)?\\) \\{[\\s\\S]*?'+end+')'))
  assert.ok(handler,file)
  const exec=vm.runInNewContext('('+handler[1]+')',context)
  exec.call({...createListPageMixin({}).methods,entity:{id:table},id:table},{id:table})
  assert.equal(f.requests[0].url,'/admin/sys/generation-assistant/bindings')
  f.bindings();await turn()
  const submitted=f.requests.at(-1)
  assert.equal(submitted.method,'POST')
  assert.equal(submitted.header['X-Yzp-Agent-Request-Id'],id)
  assert.equal(submitted.header['X-Yzp-Agent-Confirm'],'true')
  assert.equal(getOriginalGenerationId(submitted,action),table)
  submitted.success({code:200,data:tableView(table,'queued',['not_started','not_started'])})
  await turn()
  f.timers.shift()();await turn()
  assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/table-requests/'+id)
  f.requests.at(-1).success({code:200,data:tableView(table,'in_progress',['applied','leased'])})
  await turn()
  assert.equal(f.toasts.some(item=>item.icon==='success'),false)
  f.timers.shift()();await turn()
  f.requests.at(-1).success({code:200,data:tableView(table,'applied',['applied','applied'])})
  await turn()
  assert.equal(f.toasts.filter(item=>item.icon==='success').length,1)
  assert.equal(f.requests.filter(item=>item.method==='POST').length,1)
 }
})

test('零配置页表继续等待模型回执，实际应用后才显示完成', async () => {
 const f = fixture(), table = '9007199254740993';
 f.helper.start('generate-table-pages', { method: 'POST', url: '/admin/custom/config_table/generate_all?id=' + table });
 f.bindings();
 await turn();
 const queued = { ...tableView(table, 'queued', []), model: { requestId: null, status: 'not_started', applied: false } };
 f.requests.at(-1).success({ code: 200, data: queued });
 await turn();
 assert.equal(f.toasts.some(item => item.icon === 'success'), false);
 f.timers.shift()();
 await turn();
 assert.equal(f.requests.at(-1).url, '/admin/sys/generation-assistant/table-requests/' + id);
 f.requests.at(-1).success({ code: 200, data: { ...queued, status: 'applied', applied: true,
  model: { requestId: id, status: 'applied', applied: true } } });
 await turn();
 assert.equal(f.toasts.filter(item => item.icon === 'success').length, 1);
 assert.equal(f.requests.filter(item => item.method === 'POST').length, 1);
});

test('按表提交结果未知仍只回读，拒绝错表并显示部分失败',async()=>{
 const table='9007199254740993', action='generate-table-pages'
 for(const wrong of [false,true]) {
  const f=fixture()
  f.helper.start(action,{method:'POST',url:'/admin/custom/config_table/generate_all?id='+table})
  f.bindings();await turn();f.requests.at(-1).fail();await turn()
  f.helper.stop()
  const restored=createGenerationAssistantBridge(f.options)
  restored.resume();await turn()
  assert.equal(f.requests.filter(item=>item.method==='POST').length,1)
  assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/table-requests/'+id)
  f.requests.at(-1).success({code:200,data:wrong?tableView('42','applied',['applied','applied']):
   tableView(table,'failed',['applied','failed','not_started'])})
  await turn()
  assert.equal(f.toasts.some(item=>item.icon==='success'),false)
  if(wrong) assert.match(f.errors.at(-1),/回执与当前表/)
  else assert.match(f.dialogs.at(-1).content,/已应用 1\/3 页.*页 ID：102/)
 }
})

test('单页和按表生成都显示本机预览缺少的筛选字段', async () => {
 const message = '页面 102 的字段 checked_ids 须开放 segment 的标量筛选。'
 for (const scenario of ['single', 'applied', 'preview_ready']) {
  const table = scenario !== 'single'
  const f = fixture(scenario === 'preview_ready' ? 'preview' : 'apply')
  const action = table ? 'generate-table-pages' : 'generate-single-page'
  const url = table ? '/admin/custom/config_table/generate_all?id=201' : '/admin/custom/config_page/generate_all?id=102'
  f.helper.start(action, { method: 'POST', url })
  f.bindings()
  await turn()
  const failed = table ? tableView('201', 'failed', [scenario, 'failed', 'not_started']) :
   view(action, 'failed', { configPageId: '102', configurationMessage: message })
  if (table) failed.pages[1].configurationMessage = message
  f.requests.at(-1).success({ code: 200, data: failed })
  await turn()
  assert.ok(f.dialogs.at(-1).content.includes(message))
  if (table) {
   assert.ok(f.dialogs.at(-1).content.includes(`已应用 ${scenario === 'applied' ? 1 : 0}/3 页`))
   assert.match(f.dialogs.at(-1).content, /页 ID：102/)
  }
  assert.equal(f.toasts.some(item => item.icon === 'success'), false)
 }
})

test('原生成按钮离开记录后不显示助手选择或旧回执，已提交任务可回读',async()=>{
 const url='/admin/custom/config_table/generate_all?id=9007199254740993'
 const action='generate-table-pages', key='metarill-generation-pending-v1'
 for(const posted of [false,true]) {
  const f=fixture()
  let active=true
  f.uni.showActionSheet=()=>assert.fail('已切换记录时不显示原助手选择')
  const pending=f.helper.start(action,{url,method:'POST',isCurrent:()=>active})
  if (!posted) {
   active=false
   f.requests[0].success({code:200,data:[]})
   await pending
   assert.equal(f.requests.length,1)
  } else {
   f.bindings()
   await turn()
   assert.equal(f.requests.at(-1).method,'POST')
   active=false
   f.requests.at(-1).success({code:200,data:tableView('9007199254740993','applied',['applied'])})
   await pending
   assert.equal(f.storage[key].length,1)
   f.helper.resume()
   assert.equal(f.requests.at(-1).url,'/admin/sys/generation-assistant/table-requests/'+id)
   assert.equal(f.requests.at(-1).method,'GET')
  }
  assert.deepEqual(f.dialogs,[])
  assert.deepEqual(f.toasts,[])
  assert.deepEqual(f.errors,[])
 }
})

test('首页接管离开详情后仍在途的助手任务，旧轮询不能回执或释放新查询',async()=>{
 const f=fixture(),table='9007199254740993'
 const action='generate-table-pages',url='/admin/custom/config_table/generate_all?id='+table
 let active=true
 const pending=f.helper.start(action,{url,method:'POST',isCurrent:()=>active})
 f.bindings()
 await turn()
 f.requests.at(-1).success({code:200,data:tableView(table,'queued',['not_started'])})
 await pending
 f.timers.shift()()
 const oldPoll=f.requests.at(-1)
 active=false
 f.helper.resume()
 const homePoll=f.requests.at(-1)
 assert.notEqual(oldPoll,homePoll)
 assert.equal(oldPoll.url,homePoll.url)
 oldPoll.success({code:200,data:tableView(table,'applied',['applied'])})
 await turn()
 assert.equal(f.toasts.filter(item=>item.icon==='success').length,0)
 f.helper.resume()
 assert.equal(f.requests.at(-1),homePoll)
 homePoll.success({code:200,data:tableView(table,'applied',['applied'])})
 await turn()
 assert.equal(f.toasts.filter(item=>item.icon==='success').length,1)
 assert.equal(f.requests.filter(item=>item.method==='POST').length,1)
})

test('生成提交未发起时释放当前操作，允许再次确认', async () => {
 const f = fixture()
 const action = 'generate-all-page'
 let canSubmit = false
 f.yzp.request = options => {
  f.requests.push(options)
  return options.url !== generationAssistantActions[action] || canSubmit ? { abort() {} } : undefined
 }
 let finished = false
 const first = f.helper.start(action).then(() => { finished = true })
 f.bindings()
 await turn()
 assert.equal(finished, true)
 assert.match(f.errors.at(-1), /请求未发起/)
 assert.deepEqual(f.storage['metarill-generation-pending-v1'], [])
 await first

 canSubmit = true
 const second = f.helper.start(action)
 f.bindings()
 await turn()
 const sent = f.requests.at(-1)
 sent.success({code:200, data:view(action, 'applied')})
 sent.complete()
 await second
 assert.equal(f.toasts.filter(item => item.icon === 'success').length, 1)
})

test('仅收到 complete 或状态请求未发起时保留原任务，重回首页只查询', async () => {
 const f = fixture()
 const action = 'generate-all-page'
 const statusUrl = '/admin/sys/generation-assistant/requests/' + id
 let canRead = false
 f.yzp.request = options => {
  f.requests.push(options)
  return options.url !== statusUrl || canRead ? { abort() {} } : undefined
 }
 const start = f.helper.start(action)
 f.bindings()
 await turn()
 assert.equal(typeof f.requests.at(-1).complete, 'function')
 f.requests.at(-1).complete()
 await turn()
 assert.equal(f.requests.at(-1).url, statusUrl)
 assert.equal(f.storage['metarill-generation-pending-v1'][0].requestId, id)
 await start

 canRead = true
 f.helper.resume()
 assert.equal(f.requests.at(-1).url, statusUrl)
 f.requests.at(-1).success({code:200, data:view(action, 'applied')})
 await turn()
 assert.equal(f.requests.filter(request => request.url === generationAssistantActions[action]).length, 1)
 assert.equal(f.toasts.filter(item => item.icon === 'success').length, 1)
})

test('同一个表选择助手时重复确认只投递一次，回执未知时复用原编号', async () => {
 const f = fixture()
 const action = 'generate-table-pages'
 const table = '9007199254740993'
 const original = { method: 'POST', url: '/admin/custom/config_table/generate_all?id=' + table }
 const statusUrl = '/admin/sys/generation-assistant/table-requests/' + id
 const first = f.helper.start(action, original)
 const duplicate = f.helper.start(action, original)
 assert.equal(f.requests.length, 1)
 f.bindings()
 await turn()
 f.requests.at(-1).fail()
 await turn()
 assert.equal(f.requests.at(-1).url, statusUrl)
 f.requests.at(-1).fail()
 await Promise.all([first, duplicate])

 // 列表及详情可重建桥接层；回查来自同一份原任务缓存。
 const restored = createGenerationAssistantBridge(f.options)
 const retry = restored.start(action, original)
 assert.equal(f.requests.at(-1).url, statusUrl)
 f.requests.at(-1).success({code:200, data:tableView(table, 'applied', ['applied'])})
 await retry
 assert.equal(f.requests.filter(request => request.method === 'POST').length, 1)
 assert.equal(f.toasts.filter(item => item.icon === 'success').length, 1)
})

test('同一动作的不同页面可以各自投递，已结束页面可按原操作再次生成', async () => {
 const f = fixture()
 const action = 'generate-single-page'
 const firstPage = '9007199254740993'
 const secondPage = '9007199254740994'
 const nextId = '33333333-3333-4333-8333-333333333333'
 const laterId = '44444444-4444-4444-8444-444444444444'
 const ids = [id, nextId, laterId]
 const helper = createGenerationAssistantBridge({...f.options, newRequestId: () => ids.shift()})
 const original = pageId => ({method:'POST', url:'/admin/custom/config_page/generate_all?id=' + pageId})
 const start = pageId => {
  const run = helper.start(action, original(pageId))
  f.bindings()
  return run
 }
 const first = start(firstPage)
 await turn()
 const firstSubmit = f.requests.at(-1)
 const second = start(secondPage)
 await turn()
 const calls = f.requests.filter(request => request.method === 'POST')
 assert.deepEqual(calls.map(request => request.header['X-Yzp-Agent-Request-Id']), [id, nextId])
 firstSubmit.success({code:200, data:view(action, 'applied', {configPageId:firstPage})})
 calls[1].success({code:200, data:view(action, 'applied', {configPageId:secondPage, requestId:nextId})})
 await Promise.all([first, second])

 const again = start(firstPage)
 await turn()
 assert.equal(f.requests.at(-1).header['X-Yzp-Agent-Request-Id'], laterId)
 f.requests.at(-1).success({code:200, data:view(action, 'applied', {configPageId:firstPage, requestId:laterId})})
 await again
 assert.equal(f.toasts.filter(item => item.icon === 'success').length, 3)
})
