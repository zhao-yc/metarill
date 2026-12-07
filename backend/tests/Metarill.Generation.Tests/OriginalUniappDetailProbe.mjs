import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { createRequire } from 'node:module'
import { isInt32ParentKey, isTextParentKey } from '../../../frontend/metarill_uni_admin/common/yzp_runtime/listPageRuntime.js'
const require=createRequire(new URL('../../../frontend/metarill_uni_admin/package.json',import.meta.url))
const {createRenderer,h,nextTick,compile,reactive}=require('vue')
const {parse}=require('@vue/compiler-sfc')
const scenario=await readFile(join(process.argv[2],'scenario.txt'),'utf8').catch(()=> 'standard')
const multiSource=await readFile(new URL('../../../frontend/metarill_uni_admin/common/yzp_runtime/multiSelectFieldMixin.js',import.meta.url),'utf8')
const visibleRuleSource=scenario==='json-visibility'
 ? await readFile(new URL('../../../frontend/metarill_uni_admin/common/yzp_runtime/buttonVisibleRule.js',import.meta.url),'utf8')
 : null
const buttonSource=scenario.startsWith('button-dialog')
 ? await readFile(new URL('../../../frontend/metarill_uni_admin/components/yzp-button-input-dialog/yzp-button-input-dialog.vue',import.meta.url),'utf8')
 : null
const source=await readFile(join(process.argv[2],'detail.vue'),'utf8')
const {descriptor,errors}=parse(source);assert.deepEqual(errors,[])
const layoutSource=await readFile(new URL('../../../frontend/metarill_uni_admin/common/yzp_runtime/detailLayoutRuntime.js',import.meta.url),'utf8')
const pageId='2200000000000100020',id='9007199254740993',plain=value=>JSON.parse(JSON.stringify(value))
const element=(tag,text='')=>({tag,text,props:{},style:{},addEventListener(){},removeEventListener(){},setAttribute(){},removeAttribute(){},parent:null,children:[]})
/** 真实Vue3挂载原模板，网络与表单结果通过组件公开协议控制，不宣称浏览器或后端已验收。 */
function fixture(loadOptions={id,parent_id:'9007199254742000'}){
 const permissionReads=[]
 const requests=[],modals=[],navigations=[],events=[],buttonReceipts=[],linkedActions=[],storage={loginStateId:'当前会话',sysParams:{yzProjectId:'2200000000000100000'}};let valid=true,permission=true,validations=0,backs=0,childRefreshes=0
 const uni={getStorageSync:key=>storage[key],setStorageSync:(key,value)=>storage[key]=value,$on(){},$off(){},$emit:(...args)=>events.push(args),navigateTo:options=>navigations.push(options),showModal:options=>modals.push(options),showToast(){},showActionSheet:options=>modals.push(options),navigateBack(){backs++}}
 const yzp={back(){backs++},refreshCurrentPermissions:done=>done(),hasPagePermission:()=>permission,isColumnVisible:()=>true,isButtonVisible:()=>permission,relationArray:value=>value==null||value===''?[]:typeof value==='string'?JSON.parse(value):value,request:options=>{requests.push(options);return{abort(){}}},uploadSelectedFiles(e,options,done){done([{url:'测试上传结果'}])},customButtonHandler(...args){buttonReceipts.push(args)}}
 if(scenario==='load-retry') yzp.refreshCurrentPermissions=(success,fail,options={})=>{
  permissionReads.push({success,fail,options});return{abort(){}}
 }
 const utils={isBlank:value=>value===null||value===undefined||value===''}
 if(visibleRuleSource){
  const evaluate=new Function('utils',visibleRuleSource.replace(/^import .*$/m,'').replace(/^export\s*\{[\s\S]*?\}\s*$/m,'')+';return evaluateRule')(utils)
  yzp.isColumnVisible=(config,entity)=>evaluate(config.visibleCondition,entity,config.jsonObjectFields)
 }
 const createDetailLayoutMixin=new Function('uni',layoutSource.replace('export function','function')+';return createDetailLayoutMixin')(uni)
 const createMultiSelectFieldMixin=new Function('uni','isTextParentKey','isInt32ParentKey',multiSource.replace(/^import .*$/m,'').replace('export function','function')+';return createMultiSelectFieldMixin')(uni,isTextParentKey,isInt32ParentKey)
 const linked=Object.fromEntries([...descriptor.script.content.matchAll(/^import (\w+) from [^\n]*pages\/yzp[^\n]*$/gm)].map(match=>[match[1],{props:['parent_id','parentReadOnlyCondition','parent_page_sn','is_son_page','child_page_open_type','selectedIds','selectedNames','selectedNameField'],emits:['onPopSelect','onPopClose'],methods:{refreshData(){childRefreshes++}},render(){return h('linked-page')}}]))
 if(descriptor.script.content.includes('import YzpRtfPreview '))linked.YzpRtfPreview={props:['html'],render(){return h('rtf-preview')}}
 if(buttonSource){
  const dialog = parse(buttonSource).descriptor
  const original = dialog.script.content.replace(/^import[^\n]*\n/gm,'').replace('export default','return')
  linked.YzpButtonInputDialog = {...new Function('yzp',original)(yzp),render:compile(dialog.template.content)}
 }
 const script=descriptor.script.content.replace(/^import[^\n]*\n/gm,'').replace('export default','return')
 const project={customerButtonHandler904:entity=>linkedActions.push(entity)}
 const options=new Function('utils','yzp','project','uni','getApp','createDetailLayoutMixin','createMultiSelectFieldMixin','isTextParentKey','isInt32ParentKey',...Object.keys(linked),script)(utils,yzp,project,uni,()=>({globalData:{readOnly:false}}),createDetailLayoutMixin,createMultiSelectFieldMixin,isTextParentKey,isInt32ParentKey,...Object.values(linked))
 options.render=compile(descriptor.template.content)
 const renderer=createRenderer({createElement:tag=>element(tag),createText:text=>element('text',text),createComment:text=>element('comment',text),setElementText(node,text){node.text=text;node.children=[]},setText(node,text){node.text=text},patchProp(node,key,old,value){node.props[key]=value},insert(node,parent,anchor){if(node.parent)node.parent.children.splice(node.parent.children.indexOf(node),1);const index=anchor?parent.children.indexOf(anchor):-1;parent.children.splice(index<0?parent.children.length:index,0,node);node.parent=parent},remove(node){if(node.parent)node.parent.children.splice(node.parent.children.indexOf(node),1)},parentNode:node=>node.parent,nextSibling:node=>node.parent?.children[node.parent.children.indexOf(node)+1]||null})
 const Stub={render(){return h('view',{},this.$slots.default?.())}}
 const inputProps=reactive({parentReadOnlyCondition:false});const app=renderer.createApp({render(){return h(options,{...inputProps,ref:'detail'})}});for(const name of ['view','text','uni-nav-bar','uni-forms-item','uni-easyinput','uni-data-checkbox','zxz-uni-data-select','uni-datetime-picker','uni-file-picker','yzp-file-library','yzp-cascade-tree','yzp-multi-select-summary','yzp-original-custom','scroll-view','picker'])app.component(name,Stub)
 app.component('yzp-popup',{props:['type'],methods:{open(){},close(){}},render(){return h('popup',{},this.$slots.default?.())}})
 app.component('uni-forms',{props:['modelValue','rules'],methods:{validate(){validations++;return valid?Promise.resolve({}):Promise.reject([{key:'notes'}])}},render(){return h('form',{},this.$slots.default?.())}})
 app.config.globalProperties.$deviceInfo={is_pc:true};app.config.globalProperties.$checkboxRange=[{value:0,text:'否'},{value:1,text:'是'}];app.config.globalProperties.$imageStyles={};app.config.globalProperties.$multiCheckboxRange=[{value:1,text:'全选'}];app.config.globalProperties.$yzp=yzp
 app.config.warnHandler=message=>{if(!/Failed to resolve directive: html/.test(message))throw new Error(message)}
 const tree=element('root'),host=app.mount(tree),state=host.$refs.detail;state.getOpenerEventChannel=()=>({emit:(...args)=>events.push(args)});options.onLoad.call(state,loadOptions);
 const loads=()=>requests.filter(request=>request.url.includes('/detail/'))
 const respond=(request,data)=>{request.success({code:200,data});request.complete?.({})}
 const row={id,name:'原记录',notes:null,amount:0,isEnabled:0,rtf:null,constant:'a',constantShow:'甲',dropdown:'b',dropdownShow:'乙',relationId:null,readOnlyEcho:'服务端只读回显',protectedFiles:null}
 return{state,app,tree,requests,permissionReads,modals,navigations,events,buttonReceipts,linkedActions,storage,options,row,loads,respond,setValid:value=>valid=value,setPermission:value=>permission=value,setParentReadonly:value=>inputProps.parentReadOnlyCondition=value,validations:()=>validations,backs:()=>backs,childRefreshes:()=>childRefreshes,async loaded(){respond(loads().at(-1),plain(row));await new Promise(resolve=>setTimeout(resolve,310));await nextTick()},async flush(){await nextTick();await Promise.resolve();await nextTick()}}
}
if (scenario === 'load-retry') {
 const f = fixture()
 const [permission] = f.permissionReads
 try {
  await f.flush()
  assert.equal(f.state.detailLoadState, 'loading')
  assert.ok(find(f.tree, node => node.props.class === 'yzp-detail-skeleton'))
  assert.equal(f.loads().length, 0)
  f.state.customerButtonHandler900()
  assert.equal(f.modals.length, 0)
  assert.equal(f.requests.length, 0)
  permission.fail({ errMsg: 'request:fail timeout' })
  permission.options.complete?.({})
  await f.flush()
  assert.equal(f.state.detailLoadError, '读取超时，请重试')
  assert.equal(f.state.detailLoadState, 'error')
  assert.equal(f.state.permissionsReady, false)
  assert.equal(f.loads().length, 0)

  await retry()
  f.permissionReads.at(-1).success({})
  const missing = f.loads().at(-1)
  assert.ok(missing.url.endsWith('/' + id + '?parentId=9007199254742000'))
  missing.success({code: 500, msg: '读取记录失败'})
  missing.complete?.({})
  await f.flush()
  assert.equal(f.state.detailLoadState, 'error')
  assert.equal(f.state.detailLoadError, '读取记录失败')
  assert.equal(f.backs(), 0)

  await retry()
  f.permissionReads.at(-1).success({})
  const outdated = f.loads().at(-1)
  const nextId = '9007199254740994'
  f.options.onLoad.call(f.state, { id: nextId, parent_id: '9007199254742001' })
  f.permissionReads.at(-1).success({})
  f.respond(outdated, f.row)
  assert.equal(f.state.detailLoadState, 'loading')
  f.respond(f.loads().at(-1), {...f.row, id: nextId, name: '当前记录'})
  await f.flush()
  assert.equal(f.state.detailLoadState, 'ready')
  assert.equal(f.state.entity.name, '当前记录')
  assert.equal(f.state.recordReady, true)
  assert.equal(find(f.tree, node => node.props.class === 'yzp-detail-skeleton'), undefined)

  f.state.getEntity()
  f.loads().at(-1).fail({errMsg: 'request:fail timeout'})
  await f.flush()
  assert.equal(f.state.detailLoadState, 'ready')
  assert.equal(f.state.entity.name, '当前记录')
  assert.equal(f.modals.at(-1).content, '读取超时，请重试')
 } finally {
  f.app.unmount()
 }
 process.exit(0)
 function find(node, predicate) {
  return predicate(node) ? node : node.children.map(child => find(child, predicate)).find(Boolean)
 }
 async function retry() {
  const button = find(f.tree, node => node.props.onClick &&
   (node.text === '重新加载' || node.children.some(child => child.text === '重新加载')))
  assert.ok(button)
  button.props.onClick()
  await f.flush()
  assert.equal(f.state.detailLoadState, 'loading')
 }
}
if (scenario === 'resume-options') {
 const f = fixture()
 const fixed = () => f.requests.filter(request => /\/findNameIdRelation\d+$/.test(request.url))
 const dynamic = () => f.requests.filter(request => /\/findNameIdMulti\d+$/.test(request.url))
 try {
  f.setParentReadonly(true)
  await f.flush()
  await f.loaded()
  assert.equal(f.state.detailLoadState, 'ready')
  assert.equal(f.state.readOnlyCondition, true)
  assert.equal(fixed().length + dynamic().length, 0)

  f.setParentReadonly(false)
  await f.flush()
  assert.equal(fixed().length, 1, '父页恢复可编辑时应补载固定候选')
  assert.equal(dynamic().length, 1, '父页恢复可编辑时应补载联动候选')
  assert.equal(dynamic()[0].data.formParameters.demoCustomer.name, f.row.name)
  const stale = fixed()[0]

  f.setParentReadonly(true)
  await f.flush()
  f.respond(stale, [{value: '81', text: '旧选项'}])
  await f.flush()
  assert.deepEqual(plain(f.state.relation_list), [])

  f.setParentReadonly(false)
  await f.flush()
  assert.equal(fixed().length, 2)
  assert.equal(dynamic().length, 2)
  const current = fixed()[1]
  f.respond(stale, [{value: '82', text: '重复旧回执'}])
  f.respond(current, [{value: '83', text: '当前选项'}])
  await f.flush()
  assert.deepEqual(plain(f.state.relation_list), [{value: '83', text: '当前选项'}])

  f.state.entity.name = '新联动值'
  await f.flush()
  assert.equal(fixed().length, 2)
  assert.equal(dynamic().length, 3)
  assert.equal(dynamic()[2].data.formParameters.demoCustomer.name, '新联动值')
 } finally {
  f.app.unmount()
 }
 process.exit(0)
}
if(scenario==='integer-defaults'){
 const f=fixture({})
 try {
  await f.flush()
  assert.equal(f.state.entity.rankNo,-10)
  assert.equal(f.state.entity.batchNo,42)
  assert.equal(f.state.entity.serialNo,'9007199254740993')
  f.state.entity.name='整数默认值'
  f.state.saveEntity();await f.flush()
  const write=f.requests.find(request=>request.url.endsWith('/add'))
  assert(write,'必须发出原新增请求')
  assert.deepEqual([write.data.rankNo,write.data.batchNo,write.data.serialNo],[-10,42,'9007199254740993'])
 } finally { f.app.unmount() }
 console.log('原详情整型默认值按数值位宽及长整数协议提交')
 process.exit(0)
}
if(scenario==='json-visibility'){
 const f=fixture({id});try{
  const visiblePayload='{"flags":{"state":"approved"}}'
  Object.assign(f.row,{id,name:'客户',remark:'受条件控制的备注',payload:visiblePayload})
  await f.loaded()
  assert.equal(f.state.loadEntitySuccess,true)
  const hasRemark=node=>node.props.id==='yzp-detail-field-remark'||node.children.some(hasRemark)
  assert.deepEqual(f.state.visibleDetailGroups.map(group=>group.key),['json'])
  assert.equal(f.state.activeDetailGroupKey,'json')
  assert.equal(f.state.entity.payload,visiblePayload)
  assert.equal(hasRemark(f.tree),true)
  f.state.entity.payload='{"flags":{"state":"draft"}}';await f.flush()
  assert.equal(f.state.visibleDetailGroups.length,0)
  assert.equal(hasRemark(f.tree),false)
  f.state.entity.payload='{';await f.flush()
  assert.equal(f.state.visibleDetailGroups.length,0)
  f.state.entity.payload=visiblePayload;await f.flush()
  assert.equal(f.state.visibleDetailGroups.length,1)
  assert.equal(hasRemark(f.tree),true)
 }finally{f.app.unmount()}
}
 if(!['selection','json-visibility','button-dialog','button-parent'].includes(scenario)){
{
 const f=fixture();try{
 await f.loaded();assert.equal(f.state.originalChildrenReady,true);assert.equal(f.state.entity.rtf,null);assert.equal(f.state.entity.protectedFiles,null);f.state.receiveCascadeTree516({cascadeId:'9007199254746000',cascadeName:'原分类'});assert.equal(f.state.entity.cascadeId,'9007199254746000');assert.equal(f.state.entity.cascadeName,'原分类')
 // 同一个实际表单切换只读状态时仍展示完整文本，可再次编辑且不触发网络写入。
 const find=(node,predicate)=>predicate(node)?node:node.children.map(child=>find(child,predicate)).find(Boolean)
 const notes=()=>find(f.tree,node=>node.props.name==='notes')
 const input=()=>find(notes(),node=>node.props.type==='textarea')
 const readable=()=>find(notes(),node=>node.props.style?.['white-space']==='pre-wrap')
 const value='首行\n第二行 '+ '长文本'.repeat(40)
 const writes=()=>f.requests.filter(request=>/\/(add|update)(?:\?|$)/.test(request.url))
 const originalWriteCount=writes().length
 f.state.entity.notes=value;await f.flush()
 assert.equal(input().props.modelValue,value);assert.equal(input().props.maxlength,'-1')
 f.setParentReadonly(true);await f.flush()
 assert.equal(Boolean(input()),false,'只读时不应挂载多行输入框')
 const display=readable();assert.equal(display.props.style['overflow-wrap'],'anywhere')
 const content=()=>find(display,node=>node.text===f.state.entity.notes)
 assert(content())
 f.state.entity.notes=null;await f.flush()
 assert.equal(Boolean(find(readable(),node=>node.text.length>0)),false)
 f.setParentReadonly(false);await f.flush()
 assert.equal(input().props.modelValue,null);assert.equal(writes().length,originalWriteCount)
 f.state.saveEntity();await f.flush();const save=f.requests.find(request=>request.url.includes('/update?'));assert(save);assert.strictEqual(save.data,f.state.entity);assert.equal(save.data.readOnlyEcho,'服务端只读回显');assert.equal(save.data.notes,null);assert.equal(save.data.rtf,null);assert.equal(save.data.amount,0);assert.equal(save.data.isEnabled,0);assert.equal(save.data.id,id);assert.equal(save.data.yzProjectId,undefined);assert.equal(save.data.parentId,undefined);assert.match(save.url,/parentId=9007199254742000/);assert.equal(f.validations(),1)
 f.state.entity.notes='请求期间继续编辑的草稿'
 const writeCount=()=>f.requests.filter(request=>request.url.includes('/update?')).length
 f.respond(save,{...f.row,notes:'旧保存回显',readOnlyEcho:'最新服务端回显'});await f.flush()
 assert.equal(f.state.saving,false)
 assert.equal(f.state.entity.notes,'请求期间继续编辑的草稿','普通保存的回显应保留后续输入')
 assert.equal(f.state.entity.readOnlyEcho,'最新服务端回显')
 assert.equal(writeCount(),1,'普通输入继续保留草稿，等待显式保存')
 f.state.saveEntity();await f.flush()
 const secondSave=f.requests.at(-1);assert.equal(writeCount(),2)
 assert.equal(secondSave.data.notes,'请求期间继续编辑的草稿')
 f.respond(secondSave,{...f.row,notes:'第二次保存后的回显'});await f.flush()
 assert.equal(f.state.entity.notes,'第二次保存后的回显')
 f.state.rtfRtfDo('edit');const editor=f.navigations.at(-1);editor.events.onReceiveRtf('');assert.equal(f.state.entity.rtf,null);editor.events.onReceiveRtf('<p>修改</p>');assert.equal(f.state.entity.rtf,'<p>修改</p>')
 f.state.rtfRtfDo('edit');const late=f.navigations.at(-1);f.storage.sysParams={yzProjectId:'其他项目'};late.events.onReceiveRtf('迟到');assert.equal(f.state.entity.rtf,'<p>修改</p>')
 }finally{f.app.unmount()}
 console.log('通过：原单表单validate与整entity请求、只读回显/null/0、父键、未编辑RTF及项目迟到隔离')
}
{
 const f=fixture();try{await f.loaded();const count=f.requests.length;f.setValid(false);f.state.saveEntity();await f.flush();assert.equal(f.requests.length,count);assert.equal(f.state.activeDetailGroupKey,'other');f.setValid(true);f.state.customerButtonHandler900();assert.equal(f.modals.at(-1).content,'原确认提示');assert.equal(f.requests.length,count);f.modals.at(-1).success({confirm:true});const action=f.requests.at(-1);assert.equal(action.url,'/admin/sys/config_button/execute');assert.equal(action.data.buttonId,'900');assert.strictEqual(action.data.entity,f.state.entity)
 f.modals.at(-1).success({confirm:true});assert.equal(f.requests.length,count+1,'同一详情提示的旧确认只能执行一次')
 f.state.customerButtonHandler900();const cancelled=f.modals.at(-1);cancelled.success({confirm:false});cancelled.success({confirm:true});assert.equal(f.requests.length,count+1,'已经取消的提示不能因迟到回调执行')
 f.state.customerButtonHandler905();assert.equal(f.modals.at(-1).content,'您确定原默认确认吗？');f.modals.at(-1).success({confirm:false})
 f.state.customerButtonHandler906();assert.equal(f.modals.at(-1).content,'\u00a0');f.modals.at(-1).success({confirm:false})
 assert.equal(f.requests.length,count+1,'预览确认文案再取消不会触发业务请求')
 f.state.customerButtonHandler900();const modal=f.modals.at(-1);f.setPermission(false);modal.success({confirm:true});assert.equal(f.requests.at(-1),action)
 }finally{f.app.unmount()}
 console.log('通过：原校验失败不写/跳到错误分组，确认按钮、整entity动作和权限变化阻断迟到确认')
}
{
 const f=fixture();try {
  await f.loaded()
  f.state.customerButtonHandler904()
  f.navigations.at(-1).success()
  assert.equal(f.linkedActions[0].id,id)
  f.state.customerButtonHandler904()
  const pending=f.navigations.at(-1)
  f.state.initPage({id:'9007199254740994',parent_id:'9007199254742001'})
  f.respond(f.loads().at(-1),{...f.row,id:'9007199254740994'})
  pending.success()
  assert.equal(f.linkedActions.length,1,'旧导航回执不能把新记录交给原项目回调')

  f.state.getEntity()
  f.loads().at(-1).success({code:500,msg:'当前记录读取失败'})
  const error=f.modals.at(-1)
  f.state.initPage({id,parent_id:'9007199254742000'})
  error.success?.({confirm:true})
  assert.equal(f.backs(),0,'同记录的刷新错误提示不能关闭新详情')
 } finally { f.app.unmount() }
}
{
 const f=fixture();try{const first=f.loads()[0];f.options.onLoad.call(f.state,{id:'9007199254740994'});const second=f.loads().at(-1);f.respond(first,{id,name:'旧记录'});assert.notEqual(f.state.entity.name,'旧记录');f.respond(second,{id:'9007199254740994',name:'当前记录'});assert.equal(f.state.entity.name,'当前记录');f.app.unmount();f.respond(second,{id:'9007199254740994',name:'卸载迟到'});assert.equal(f.state.entity.name,'当前记录')
 }finally{if(f.state._alive)f.app.unmount()}
 console.log('通过：原props/页面初始化生命周期中换记录和卸载后的旧详情响应不会回填')
}

{
 const f=fixture({id:''});try{assert.equal(f.state.originalChildrenReady,false);f.state.page_is_save=false;f.state.entity.name='新建原记录';f.state.customerButtonHandler901();await f.flush();const add=f.requests.find(request=>request.url.includes('/add'));assert(add);assert.strictEqual(add.data,f.state.entity);f.respond(add,{...f.row,id:'9007199254740998',name:'新建保存后'});const action=f.requests.at(-1);assert.equal(action.url,'/admin/sys/config_button/execute');assert.equal(action.data.entityId,'9007199254740998');assert.strictEqual(action.data.entity,f.state.entity);assert.equal(f.state.id,'9007199254740998');assert.equal(f.state.originalChildrenReady,true)
 f.respond(action,{})
 const current=f.buttonReceipts.at(-1)[4]
 assert.equal(current(),true,'先保存后执行的实际回执继承新记录上下文')
 f.state.initPage({id,parent_id:'9007199254742000'})
 assert.equal(current(),false)
 }finally{f.app.unmount()}
 console.log('通过：新建先保存再执行动作使用服务端真实ID、原整entity和原validate，不发送空ID动作')
}
{
 const f=fixture();try {
  await f.loaded()
  f.state.customerButtonHandler901()
  await f.flush()
  const update=f.requests.find(request=>request.url.includes('/update?'))
  assert(update)
  f.setPermission(false)
  f.respond(update,{...f.row,name:'保存完成'})
  assert.equal(f.state.entity.name,'保存完成')
  assert.equal(f.requests.some(request=>request.url.endsWith('/config_button/execute')),false,'保存完成前撤权时不能继续请求按钮')
 } finally { f.app.unmount() }
}
}
if(scenario==='children'){
 const f=fixture({id:''});try{
 await f.flush();assert.equal(f.state.$refs.ChildList88==null,true);assert.equal(f.state.originalChildrenReady,false);const writes=f.requests.filter(request=>request.method==='POST').length;f.state.refreshSonsData();assert.equal(f.childRefreshes(),0);assert.equal(f.requests.filter(request=>request.method==='POST').length,writes)
 f.state.id=id;f.state.entity={...f.row};f.state.markOriginalRecordReady();await f.flush();const child=f.state.$refs.ChildList88;assert(child);assert.equal(child.parent_id,id);assert.equal(child.parent_page_sn,pageId);assert.equal(child.child_page_open_type,2);assert.equal(child.is_son_page,true);f.state.refreshSonsData();assert.equal(f.childRefreshes(),1);assert.equal(f.requests.filter(request=>request.method==='POST').length,writes)
 f.setParentReadonly(true);await f.flush();assert.equal(child.parentReadOnlyCondition,true);f.state.initPage({id:'9007199254740999',parent_id:'9007199254742000'});await f.flush();assert.equal(f.state.$refs.ChildList88==null,true)
 }finally{f.app.unmount()}
 console.log('通过：保存前不挂载子页，真实VO开放原子组件props，子刷新不产生父写，父只读及记录切换继承')
}
if(scenario==='selection'){
 const f=fixture({id,parent_id:'9007199254742000'});try{
 f.respond(f.loads().at(-1),{id,name:'多选原记录',targetIds:['9007199254744000'],targetNames:['原名称'],singleId:null,singleName:null});await f.flush();const initial=plain(f.state.entity),requests=f.requests.length
 f.state.openSelect25();await f.flush();assert.equal(f.state.multiSelectionField,'targetIds');assert.equal(f.state.multiTargetParent('targetIds'),'9007199254742000');const component=f.state.$refs['25'];assert(component);assert.deepEqual(plain(component.selectedIds),initial.targetIds);assert.equal(component.selectedNameField,'name');assert.equal(component.parent_id,'9007199254742000')
 f.state.onPopClose25();assert.deepEqual(plain(f.state.entity),initial);f.state.onPopSelect25([{id:'9007199254744001',name:'取消后的迟到'}]);assert.deepEqual(plain(f.state.entity),initial)
 f.state.openSelect25();await f.flush();f.state.onPopSelect25([{id:'9007199254744001'}]);assert.deepEqual(plain(f.state.entity),initial);assert(f.state.multiSelectionError)
 f.state.onPopSelect25([{id:'9007199254744001',name:'完整名称'},{id:'9007199254744002',name:null}]);assert.deepEqual(plain(f.state.entity.targetIds),['9007199254744001','9007199254744002']);assert.deepEqual(plain(f.state.entity.targetNames),['完整名称',null]);assert.equal(f.requests.length,requests);assert.equal(f.state.multiSelectionField,'')
 f.state.openSelect25();await f.flush();f.state.parent_id='9007199254742001';f.state.onPopSelect25([]);assert.equal(f.state.entity.targetIds.length,2);f.state.onPopClose25()
 f.state.openSelect28();await f.flush();f.state.onPopSelect28({id:'9007199254745001',name:'原单选名称'});assert.equal(f.state.entity.singleId,'9007199254745001');assert.equal(f.state.entity.singleName,'原单选名称');f.state.onPopClose28();f.state.onPopSelect28({id:'9007199254745002',name:'单选迟到'});assert.equal(f.state.entity.singleId,'9007199254745001')
 f.state.openSelect25();await f.flush();f.setParentReadonly(true);await f.flush();f.state.onPopSelect25([]);assert.equal(f.state.entity.targetIds.length,2);f.state.onPopClose25();f.state.openSelect28();assert.equal(f.state.originalSelection28,false)
 }finally{f.app.unmount()}
 console.log('通过：原选择页props/events、长ID、取消不写、完整row[]、父切换/父只读与迟到确认隔离')
}
if(scenario==='button-parent'){
 const parent='9007199254742000'
 const f=fixture({id,parent_id:parent});try{
  await f.loaded()
  f.state.customerButtonHandler900()
  const confirm=f.modals.at(-1).success
  confirm({confirm:true})
  const sent=f.requests.at(-1)
  assert.equal(sent.url,'/admin/sys/config_button/execute?parentId='+parent)
  assert.equal(sent.data.entityId,id)
  assert.equal(Object.hasOwn(sent.data,'parentId'),false)
  f.state.customerButtonHandler900()
  const stale=f.modals.at(-1).success
  f.state.initPage({id,parent_id:'9007199254742001'})
  const count=f.requests.length
  stale({confirm:true})
  assert.equal(f.requests.length,count,'切换父记录后，旧确认不能发送请求')
 }finally{f.app.unmount()}
}
if(scenario==='button-dialog'){
 const f=fixture();try{
  assert.equal(f.state.$refs.buttonInputDialog==null,true)
  await f.loaded()
  f.state.customerButtonHandler903()
  const prepare=f.requests.at(-1)
  assert.equal(prepare.url,'/admin/sys/config_button/prepare_input')
  assert.deepEqual(plain(prepare.data),{buttonId:'903',entityId:id,parentId:'9007199254742000'})
  const dialog=f.state.$refs.buttonInputDialog
  const prepared={dialog:{title:'填写说明',fields:[{key:'memo',label:'说明',type:'textarea',required:true,maxLength:2}]},confirmMsg:'请确认',lines:['影响一条'],previewToken:'v1'}
  f.respond(prepare,prepared);await f.flush()
  assert.equal(dialog.fields[0].label,'说明');assert.deepEqual(plain(dialog.lines),['影响一条'])
  dialog.submit();assert.equal(dialog.error,'请填写说明');assert.equal(f.requests.at(-1),prepare)
  dialog.values.memo=' 甲😀 ';assert.equal(dialog.textLength(dialog.values.memo),2);dialog.submit()
  const execute=f.requests.at(-1)
  assert.equal(execute.url,'/admin/sys/config_button/execute')
  assert.deepEqual(plain(execute.data),{...plain(prepare.data),values:{memo:'甲😀'},previewToken:'v1'})
  execute.success({code:500,msg:'业务状态已变化'});execute.complete({});assert.equal(dialog.needsPreview,true)
  dialog.prepare();const retry=f.requests.at(-1);assert.equal(retry.url,'/admin/sys/config_button/prepare_input')
  f.respond(retry,{...prepared,previewToken:'v2'});assert.equal(dialog.values.memo,' 甲😀 ')
  dialog.submit();assert.equal(f.requests.at(-1).data.previewToken,'v2');f.respond(f.requests.at(-1),{})
  assert.equal(dialog.request,null)
  const current=f.buttonReceipts.at(-1)[4]
  assert.equal(current(),true)

  // 同一记录上按钮资格变化，详情实例和父键都没有切换。
  f.state.customerButtonHandler903();const stalePrepare=f.requests.at(-1)
  assert.equal(dialog.busy,true)
  f.setPermission(false);f.state.permissionVersion++;await f.flush()
  assert.equal(stalePrepare.isCurrent(),false)
  assert.equal(f.state.$refs.buttonInputDialog,dialog)
  assert.equal(dialog.request,null,'同一详情中失效的输入弹窗应释放旧请求')
  assert.equal(dialog.busy,false)

  f.setPermission(true);f.state.permissionVersion++;await f.flush()
  f.state.customerButtonHandler903();const newPrepare=f.requests.at(-1)
  assert.notEqual(newPrepare,stalePrepare)
  assert.deepEqual(plain(newPrepare.data),plain(prepare.data))
  f.respond(stalePrepare,{...prepared,previewToken:'旧准备'})
  assert.equal(dialog.fields.length,0)
  assert.equal(dialog.busy,true)
  f.respond(newPrepare,{...prepared,previewToken:'v3'});await f.flush()
  dialog.values.memo='甲';dialog.submit()
  const staleSubmit=f.requests.at(-1)
  const receipts=f.buttonReceipts.length
  f.setPermission(false);f.state.permissionVersion++;await f.flush()
  assert.equal(staleSubmit.isCurrent(),false)
  assert.equal(dialog.request,null)
  f.setPermission(true);f.state.permissionVersion++;await f.flush()
  f.state.customerButtonHandler903();const reopened=f.requests.at(-1)
  f.respond(staleSubmit,{})
  assert.equal(f.buttonReceipts.length,receipts)
  assert.equal(reopened.isCurrent(),true)
  f.respond(reopened,{...prepared,previewToken:'v4'});await f.flush()
  dialog.close()

  f.state.customerButtonHandler903();const late=f.requests.at(-1)
  f.state.initPage({id:'9007199254740994',parent_id:'9007199254742001'});await f.flush()
  assert.equal(current(),false,'旧输入按钮的完成回执必须保留原记录范围')
  f.respond(late,prepared);assert.equal(f.state.$refs.buttonInputDialog==null,true)
 }finally{f.app.unmount()}
 console.log('通过：原输入弹窗使用父记录范围、Unicode 长度、失败后预览、迟到响应隔离')
}

if (scenario === 'button-dialog-mixed') {
 const f = fixture()
 try {
  await f.loaded()
  f.state.customerButtonHandler903()
  const dialog = f.state.$refs.buttonInputDialog
  const prepare = f.requests.at(-1)
  const options = [{label:'甲',value:'A'},{label:'乙',value:'B'}]
  const field = {key:'flags',label:'项目',type:'checkbox',required:true,options}
  const memo = {key:'memo',label:'说明',type:'textarea',required:true,maxLength:2,placeholder:'输入说明'}
  const prepared = {dialog:{title:'混合字段',fields:[field,memo]},lines:['影响一条'],previewToken:'v1'}
  f.respond(prepare, prepared)
  await f.flush()
  const find = (node, check) => check(node) ? node : node.children.map(child => find(child,check)).find(Boolean)
  const popup = find(f.tree, node => node.props.class === 'yzp-button-input-dialog')
  const choice = find(popup, node => node.props.mode === 'list')
  const text = find(popup, node => node.props.type === 'textarea')
  assert.deepEqual(plain(choice.props.localdata), options)
  assert.deepEqual(plain(choice.props.map), {text:'label',value:'value'})
  assert.equal(text.props.placeholder, '输入说明')
  dialog.submit()
  assert.equal(dialog.error, '请选择项目')
  assert.equal(f.requests.at(-1), prepare)
  choice.props['onUpdate:modelValue'](['B','A'])
  text.props['onUpdate:modelValue'](' 甲😀 ')
  dialog.submit()
  const execute = f.requests.at(-1)
  assert.equal(execute.url, '/admin/sys/config_button/execute')
  assert.deepEqual(plain(execute.data), {...plain(prepare.data),values:{flags:['B','A'],memo:'甲😀'},previewToken:'v1'})
  execute.success({code:500,msg:'原预览已失效'})
  execute.complete()
  dialog.prepare()
  const retry = f.requests.at(-1)
  assert.equal(retry.url, '/admin/sys/config_button/prepare_input')
  assert.deepEqual(plain(retry.data), plain(prepare.data))
  f.respond(retry, {...prepared,previewToken:'v2',dialog:{...prepared.dialog,fields:[{...field,options:[options[0]]},memo]}})
  await f.flush()
  assert.deepEqual(plain(dialog.values.flags), ['A'])
  assert.equal(dialog.values.memo, ' 甲😀 ')
  assert.equal(dialog.error, '可选项已更新，请重新确认勾选内容')
  dialog.submit()
  const finalRequest = f.requests.at(-1)
  assert.deepEqual(plain(finalRequest.data.values), {flags:['A'],memo:'甲😀'})
  assert.equal(finalRequest.data.previewToken, 'v2')
  f.respond(finalRequest,{})
  assert.equal(dialog.request,null)
 } finally { f.app.unmount() }
}
