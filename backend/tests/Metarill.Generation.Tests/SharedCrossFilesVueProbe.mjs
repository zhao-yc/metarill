import assert from 'node:assert/strict'
import {readFile} from 'node:fs/promises'
import {join} from 'node:path'
import {mountGenerated,plain} from './GeneratedOriginalVueHarness.mjs'
const instances=[]
// 文件控件宿主替身只发原v-model事件；本探针验证包内原页面上下文，不代替真实浏览器或上传。
const FileHost={props:['modelValue','configColumnId','pageId','tableId','recordId','parentId','parentPageSn','accessMode','readonly'],emits:['update:modelValue'],mounted(){instances.push(this)},methods:{choose(value){if(!this.readonly)this.$emit('update:modelValue',value)}},render(){return null}}
const root=process.argv[2],independent=process.argv[3]==='independent',dependentList=process.argv[4]==='dependent-list'
const pageId=independent?'206':'202'
const source=await readFile(join(root,`pages/yzp/shared_parent_source-detail-${pageId}.vue`),'utf8')
const id='9007199254741001',parent='9007199254742001',fileId='9007199254740993'
const f=mountGenerated(source,{},{id,parent_id:parent},{runtimeDirectory:join(root,'common/yzp_runtime'),components:{'yzp-file-library':FileHost}})
try{
 const otherParent=independent?{ownerCountryId:parent}:{warehouseId:'9007199254745001'}
 const form=dependentList?{entryDivisionId:'9007199254746001',entryZone:'9007199254747001'}:{}
 f.respond(f.requests.find(r=>r.options.url.includes('/detail/')),{
  id,name:'父范围文件',countryId:parent,areaId:'9007199254743001',placeId:'9007199254744001',
  ...otherParent,...form,attachments:[fileId]
 })
 await f.flush()
 if(dependentList) {
  // 原候选同时发送业务路由父键、独立上级和本详情已开放的表单值。
  f.state.openOriginalRemoteOptions('91')
  await f.flush()
  const endpoint='/findNameIdOwnerCountry91'
  const candidate=f.requests.filter(item=>item.options.url.endsWith(endpoint+'/page')).at(-1)
  assert(candidate)
  assert.equal(candidate.options.method,'POST')
  assert.equal(candidate.options.data.parentId,parent)
  assert.equal(candidate.options.data.targetParentId,form.entryDivisionId)
  assert.deepEqual(plain(candidate.options.data.formParameters),{sharedParentSource:{entryZone:form.entryZone}})
  const selected=f.requests.filter(item=>item.options.url.endsWith(endpoint+'/selected')).at(-1)
  assert(selected)
  assert.deepEqual(plain(selected.options.data.selectedIds),[parent])
  assert.equal(selected.options.data.targetParentId,form.entryDivisionId)
 }
 const file=instances.at(-1);assert(file);assert.equal(file.configColumnId,'9001');assert.equal(file.pageId,pageId);assert.equal(file.tableId,'2');assert.equal(file.parentId,parent);assert.equal(file.recordId,id);assert.equal(file.accessMode,'PROTECTED');assert.equal(file.readonly,false);assert.deepEqual(plain(file.modelValue),[fileId])
 file.choose([]);await f.flush();assert.deepEqual(plain(f.state.entity.attachments),[]);f.state.saveEntity();await f.flush()
 const write=f.writes().at(-1);assert(write);assert.strictEqual(write.options.data,f.state.entity);assert.deepEqual(plain(write.options.data.attachments),[]);assert.match(write.options.url,new RegExp('parentId='+parent))
 for(const [field,value] of Object.entries({...otherParent,...form})) assert.equal(write.options.data[field],value)
 const count=f.writes().length;f.setPermission(false);await f.flush();assert.equal(file.readonly,true);file.choose([fileId]);await f.flush();f.state.saveEntity();await f.flush();assert.deepEqual(plain(f.state.entity.attachments),[]);assert.equal(f.writes().length,count)
}finally{f.app.unmount()}
console.log('通过：完整包原文件字段父上下文、字符串ID、整entity数组清空与原权限只读；文件控件宿主替身，非浏览器验收')
