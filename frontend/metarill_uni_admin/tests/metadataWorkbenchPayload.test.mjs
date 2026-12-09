import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';
const source=await readFile(new URL('../common/metadataWorkbenchPayload.js',import.meta.url),'utf8');
const payload=await import('data:text/javascript;base64,'+Buffer.from(source).toString('base64'));
const menuSource=await readFile(new URL('../common/menuWorkbench.js',import.meta.url),'utf8');
const menu=await import('data:text/javascript;base64,'+Buffer.from(menuSource).toString('base64'));

/** 挂载实际页面选项，保留请求任务及回调，以便重放切换项目或卸载后的迟到结果。 */
async function mountWorkbench(page) {
 const text=await readFile(new URL('../pages/custom/'+page+'.vue',import.meta.url),'utf8');
 const requests=[],errors=[],modalMessages=[],toasts=[],navigation=[];
 const storage={loginStateId:'原会话',userInfo:{id:'原账号'},sysParams:{yzProjectId:'项目甲',deviceId:'设备甲'}};
 const context=vm.createContext({
  ...payload,...menu,
  uni:{
   getStorageSync:key=>storage[key],navigateBack:()=>navigation.push('返回'),
   showModal:options=>modalMessages.push(options.content)
  },
  yzp:{
   request(options){
    const task={aborted:false,abort(){this.aborted=true;options.complete?.();}};
    requests.push({...options,task});
    return task;
   },
   showErrorModal:message=>errors.push(message),showSuccessToast:()=>toasts.push('保存成功')
  }
 });
 vm.runInContext(text.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^\s*import .*$/gm,'').replace('export default','globalThis.definition ='),context);
 const definition=context.definition,instance={...definition.data(),...definition.methods};
 return {definition,instance,requests,errors,modalMessages,toasts,navigation,storage};
}

const workbenches=[
 ['config_page_columns','config_page_id','pageFieldPatchPayload'],
 ['config_columns_sort','config_table_id','columnOrderPatchPayload']
];
const revision='a'.repeat(64);
const row={id:'9007199254742009',sortNo:'10',isInEdit:0,isImportant:1};
const nextRevision='b'.repeat(64);

function settle(request,response) {
 request.success(response);
 request.complete?.(response);
}

/** 控制工作台的真实保存方法，确认只裁剪载荷，不修改原始显示实体。 */
for(const [page,query,fn]of workbenches)
 test(page+' 保留原路由/界面并提交白名单与本次读取版本',async()=>{
  const {definition,instance,requests,errors}=await mountWorkbench(page);
  instance.save();assert.equal(requests.length,0);assert.equal(errors.length,1);
  definition.onLoad.call(instance,{[query]:'42'});
  const original={id:'51',name:'显示名称',configColumnName:'标题',configPageId:'42',insertTime:'系统值',sortNo:'10',isInEdit:0,isMust:null};
  settle(requests[0],{code:200,data:[original],map:{revision}});
  instance.save();const request=requests[1];
  assert.equal(request.header['X-Metarill-Metadata-Revision'],'a'.repeat(64));
  assert.deepEqual(request.data,payload[fn]([original]));
  assert.equal(original.insertTime,'系统值');assert.equal(original.configPageId,'42');
  assert.equal(Object.hasOwn(request.data[0],'name'),false);assert.equal(Object.hasOwn(request.data[0],'insertTime'),false);
 });

test('列权限批量保存冲突时保留勾选、版本和当前页面', async () => {
 const {definition,instance,requests,errors,navigation,toasts}=await mountWorkbench('config_page_columns');
 definition.onLoad.call(instance, { config_page_id: '42' });
 settle(requests[0], { code: 200, data: [{ id: '51', isInEdit: 0 }], map: { revision } });
 instance.list[0].isInEdit = 1;
 instance.save();
 settle(requests[1], { code: 409, msg: '版本冲突' });

 assert.equal(navigation.length, 0);
 assert.equal(toasts.length, 0);
 assert.deepEqual(errors, ['版本冲突']);
 assert.equal(instance.list[0].isInEdit, 1);
 assert.equal(instance.revision, revision);
});

for (const [page, query] of workbenches) {
 const field = page === 'config_page_columns' ? 'isInEdit' : 'sortNo';
 const firstValue = page === 'config_page_columns' ? 1 : '300';
 const latestValue = page === 'config_page_columns' ? 0 : '250';

 test(page + ' 保存期间的新编辑保留，用成功回执的版本再次提交', async () => {
  const { definition, instance, requests, errors, toasts, navigation } = await mountWorkbench(page);
  definition.onLoad.call(instance, { [query]: '42' });
  const second = { ...row, id: '9007199254742010', sortNo: '200' };
  settle(requests[0], { code: 200, data: [{ ...row }, second], map: { revision } });
  instance.list[0][field] = firstValue;
  instance.save();
  instance.list[0][field] = latestValue;
  const savedRows = [{ ...second, sortNo: 10 }, { ...row, [field]: firstValue, sortNo: 20 }];
  settle(requests[1], { code: 200, data: savedRows, map: { revision: nextRevision } });
  assert.deepEqual(navigation, []);
  assert.deepEqual(errors, []);
  assert.equal(instance.revision, nextRevision);
  assert.equal(instance.list[0][field], latestValue);
  assert.equal(instance.list[1].sortNo, '200');
  assert.equal(requests[1].data[0][field], firstValue);

  instance.save();
  assert.equal(requests[2].header['X-Metarill-Metadata-Revision'], nextRevision);
  assert.equal(requests[2].data[0][field], latestValue);
  settle(requests[2], { code: 200, data: savedRows, map: { revision: 'c'.repeat(64) } });
  assert.deepEqual(navigation, ['返回']);
  assert.equal(toasts.length, 2);
 });

 test(page + ' 没有后续编辑时仍核对整批回执，缺失或错配不会关闭原页', async () => {
  const { definition, instance, requests, errors, toasts, navigation } = await mountWorkbench(page);
  definition.onLoad.call(instance, { [query]: '42' });
  const second = { ...row, id: '9007199254742010', sortNo: '200' };
  settle(requests[0], { code: 200, data: [{ ...row }, second], map: { revision } });
  instance.list[0][field] = firstValue;
  const savedRows = [{ ...second }, { ...row, [field]: firstValue }];
  for (const receipt of [
   { data: savedRows },
   { data: [], map: { revision: nextRevision } },
   { data: [second, second], map: { revision: nextRevision } }
  ]) {
   instance.save();
   settle(requests.at(-1), { code: 200, ...receipt });
   assert.deepEqual(navigation, []);
   assert.deepEqual(toasts, []);
   assert.equal(instance.revision, revision);
   assert.equal(instance.list[0][field], firstValue);
  }
  assert.equal(errors.length, 3);

  instance.save();
  settle(requests.at(-1), { code: 200, data: savedRows, map: { revision: nextRevision } });
  assert.deepEqual(navigation, ['返回']);
  assert.equal(toasts.length, 1);
 });

 test(page + ' 保存回执缺版本或字段不符时保留后续草稿', async () => {
  const { definition, instance, requests, errors, toasts, navigation } = await mountWorkbench(page);
  definition.onLoad.call(instance, { [query]: '42' });
  settle(requests[0], { code: 200, data: [{ ...row }], map: { revision } });
  instance.save();
  instance.list[0][field] = firstValue;
  settle(requests[1], { code: 200, data: [{ ...row }], map: {} });
  instance.save();
  instance.list[0][field] = latestValue;
  settle(requests[2], { code: 200, data: [{ ...row, id: '9007199254742010' }], map: { revision: nextRevision } });
  assert.deepEqual(navigation, []);
  assert.deepEqual(toasts, []);
  assert.equal(instance.revision, revision);
  assert.equal(instance.list[0][field], latestValue);
  assert.equal(errors.length, 2);
 });
}

for(const [page,query]of workbenches) {
 test(page+' 项目已切换时不载入旧读取，守卫也阻止旧登录提示',async()=>{
  const {definition,instance,requests,storage,modalMessages}=await mountWorkbench(page);
  definition.onLoad.call(instance,{[query]:'42'});
  storage.sysParams.yzProjectId='项目乙';
  settle(requests[0],{code:200,data:[{...row}],map:{revision}});
  assert.equal(instance.list.length,0);
  assert.equal(instance.revision,'');
  assert.equal(requests[0].isCurrent(),false);
  assert.deepEqual(modalMessages,[]);
 });

 test(page+' 只允许一笔保存，卸载时取消请求且忽略迟到回执',async()=>{
  const {definition,instance,requests,errors,toasts,navigation}=await mountWorkbench(page);
  definition.onLoad.call(instance,{[query]:'42'});
  settle(requests[0],{code:200,data:[{...row}],map:{revision}});
  instance.save();
  instance.save();
  assert.equal(requests.length,2);
  definition.onUnload?.call(instance);
  assert.equal(requests[1].task.aborted,true);
  settle(requests[1],{code:200,data:[]});
  settle(requests[1],{code:409,msg:'迟到失败'});
  assert.deepEqual([...navigation,...toasts,...errors],[]);
 });

 test(page+' 保存后切换设备时旧响应不会关闭仍然打开的工作台',async()=>{
  const {definition,instance,requests,errors,toasts,navigation,storage}=await mountWorkbench(page);
  definition.onLoad.call(instance,{[query]:'42'});
  settle(requests[0],{code:200,data:[{...row}],map:{revision}});
  instance.save();
  storage.sysParams.deviceId='设备乙';
  assert.equal(requests[1].isCurrent(),false);
  settle(requests[1],{code:200,data:[]});
  assert.deepEqual([...navigation,...toasts,...errors],[]);
  if(page==='config_columns_sort') assert.equal(instance.savingSort,false);
  assert.equal(instance.list[0].id,row.id);
 });

 test(page+' 登录切换禁止提交旧草稿，重新打开可成功保存',async()=>{
  const {definition,instance,requests,errors,toasts,navigation,storage}=await mountWorkbench(page);
  definition.onLoad.call(instance,{[query]:'42'});
  settle(requests[0],{code:200,data:[{...row}],map:{revision}});
  storage.loginStateId='新会话';
  instance.save();
  assert.equal(requests.length,1);
  assert.match(errors.at(-1),/项目上下文已变化/);
  definition.onLoad.call(instance,{[query]:'42'});
  assert.equal(instance.list.length,0);
  settle(requests[1],{code:200,data:[{...row}],map:{revision}});
  instance.save();
  settle(requests[2],{code:200,data:[{...row}],map:{revision:nextRevision}});
  assert.equal(toasts.length,1);
  assert.equal(navigation.length,1);
 });
}

test('列权限着重项的表头可连续取消与重新全选',async()=>{
 const {definition,instance,requests}=await mountWorkbench('config_page_columns');
 definition.onLoad.call(instance,{config_page_id:'42'});
 settle(requests[0],{code:200,data:[{...row},{...row,id:'9007199254742010'}],map:{revision}});
 instance.chkAllChange('isImportant');
 assert.equal(instance.chkAll.isImportant,0);
 assert.equal(instance.list.every(item=>item.isImportant===0),true);
 instance.chkAllChange('isImportant');
 assert.equal(instance.chkAll.isImportant,1);
 assert.equal(instance.list.every(item=>item.isImportant===1),true);
});
