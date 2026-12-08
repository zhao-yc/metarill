import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

async function loadModule(path) {
 const source = await readFile(new URL(path, import.meta.url), 'utf8');
 return import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
}

const requestHelpers = await loadModule('../common/metadataWorkbenchPayload.js');
const identityHelpers = await loadModule('../common/menuWorkbench.js');

/** 执行实际Vue方法，确认版本随聚合传递且不改变界面编辑模型。 */
async function fixture(){
 const text=await readFile(new URL('../pages/custom/config_indexes.vue',import.meta.url),'utf8');
 const requests=[],errors=[],dialogs=[],toasts=[];
 const storage = { loginStateId: '会话甲', userInfo: { id: '账号甲' }, sysParams: { yzProjectId: '项目甲', deviceId: '设备甲' } };
 const context=vm.createContext({
  ...requestHelpers, ...identityHelpers,
  uni: { getStorageSync: key => storage[key], showModal: modal => dialogs.push(modal) },
  yzp: {
   request(options) {
    const task = { aborted: false, abort() { this.aborted = true; options.complete?.(); } };
    requests.push({ ...options, task });
    return task;
   },
   showErrorModal: message => errors.push(message),
   showSuccessToast: () => toasts.push('已保存')
  }
 });
 vm.runInContext(text.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^\s*import .*$/gm,'').replace('export default','globalThis.definition ='),context);
 const definition=context.definition,instance={...definition.data()};
 for(const [name,fn]of Object.entries(definition.methods))instance[name]=fn.bind(instance);
 const open = (id = '42') => definition.onLoad.call(instance, {config_table_id: id});
 const close = () => definition.onUnload?.call(instance);
 open();
 return {instance,requests,errors,text,storage,dialogs,toasts,open,close};
}

function snapshot(configTableId = '42', names = []) {
 return {
  configTableId,
  revision: 'a'.repeat(64),
  columnOptions: [{configColumnId: '51', columnName: 'id', label: 'ID'}],
  indexes: names.map(name => ({
   id: name, indexName: 'yzp_idx_' + name, isEnabled: 1,
   columns: [{id: name + '-id', configColumnId: '51', columnName: 'id', sortDirection: 'ASC'}]
  }))
 };
}

function respond(call, response) {
 call.success(response);
 call.complete?.(response);
}

test('索引快照版本随完整列表提交，系统列真实ID得以保留',async()=>{
 const {instance,requests}=await fixture();
 assert.equal(requests[0].url,'/admin/custom/config_table/index_config');
 respond(requests[0], {code:200,data:{configTableId:'42',revision:'a'.repeat(64),columnOptions:[{configColumnId:'51',columnName:'id',label:'ID',systemColumn:true}],indexes:[]}});
 instance.addIndex();instance.indexes[0].nameSuffix='account';instance.addColumn(instance.indexes[0]);instance.save();
 const request=requests[1];assert.equal(request.url,'/admin/custom/config_table/save_indexes');
 const body=JSON.parse(JSON.stringify(request.data));
 assert.equal(body.revision,'a'.repeat(64));assert.equal(body.configTableId,'42');
 assert.equal(body.indexes[0].indexName,'yzp_idx_account');assert.equal(body.indexes[0].columns[0].configColumnId,'51');
 assert.equal(Object.hasOwn(body.indexes[0],'clientKey'),false);assert.equal(Object.hasOwn(body.indexes[0].columns[0],'clientKey'),false);
});

test('版本冲突保留现有草稿，不误提示物理索引已删除',async()=>{
 const {instance,requests,errors,text}=await fixture();
 respond(requests[0], {code:200,data:{...snapshot(),revision:'b'.repeat(64)}});
 instance.addIndex();instance.indexes[0].nameSuffix='draft';instance.indexes[0].columns=[{id:'',configColumnId:'51',columnName:'title',sortDirection:'ASC'}];instance.save();
 respond(requests[1], {code:409,msg:'版本冲突'});
 assert.equal(errors.at(-1),'版本冲突');assert.equal(instance.indexes[0].nameSuffix,'draft');assert.equal(instance.detail.revision,'b'.repeat(64));
 assert.match(text,/保存仅删除索引配置/);assert.doesNotMatch(text,/保存后目标项目会删除对应托管索引/);
});

test('不可新选的历史字段仍能回显和提交停用', async () => {
 const {instance, requests} = await fixture();
 respond(requests[0], {code: 200, data: {
  configTableId: '42',
  revision: 'c'.repeat(64),
  columnOptions: [{configColumnId: '51', columnName: 'id', label: 'ID'}],
  indexes: [{id: '60', indexName: 'yzp_idx_notes', isEnabled: 1, columns: [
   {id: '61', configColumnId: '52', columnName: 'notes', sortDirection: 'ASC'}
  ]}]
 }});
 const index = instance.indexes[0];
 const [legacy] = index.columns;
 assert.equal(instance.availableColumnOptions(index, legacy)[0].label, 'notes');
 assert.equal(instance.availableColumnOptions(index, {}).some(option => option.columnName === 'notes'), false);
 instance.onColumnChange(legacy);
 index.isEnabled = 0;
 instance.save();
 assert.equal(requests[1].data.indexes[0].isEnabled, 0);
 assert.equal(requests[1].data.indexes[0].columns[0].configColumnId, '52');
});

test('删除确认跟随原索引对象，列表前一项删除或重新加载后都不会删错', async () => {
 const {instance, requests, dialogs} = await fixture();
 respond(requests[0], {code: 200, data: snapshot('42', ['first', 'second', 'third'])});
 instance.removeIndex(1, instance.indexes[1]);
 instance.removeIndex(0, instance.indexes[0]);
 dialogs[1].success({confirm: true});
 dialogs[0].success({confirm: true});
 assert.equal(instance.indexes.map(index => index.id).join(','), 'third');

 instance.removeIndex(0, instance.indexes[0]);
 instance.loadConfig();
 respond(requests[1], {code: 200, data: snapshot('42', ['third', 'fourth'])});
 dialogs[2].success({confirm: true});
 assert.equal(instance.indexes.map(index => index.id).join(','), 'third,fourth');
});

test('项目、账号或设备变化后拦截旧读取与提交，其他表的回执不能载入', async () => {
 const {instance, requests, storage, open, errors} = await fixture();
 storage.sysParams.yzProjectId = '项目乙';
 respond(requests[0], {code: 200, data: snapshot('42', ['stale'])});
 assert.equal(instance.indexes.length, 0);
 open('43');
 respond(requests[1], {code: 200, data: snapshot('42', ['wrong'])});
 assert.equal(instance.indexes.length, 0);
 assert.match(errors.at(-1), /与当前表不一致/);
 instance.save();
 assert.equal(requests.length, 2);
 assert.match(errors.at(-1), /先加载/);
 instance.loadConfig();
 respond(requests[2], {code: 200, data: snapshot('43', ['fresh'])});
 for (const change of [
  () => { storage.userInfo.id = '账号乙'; },
  () => { storage.sysParams.deviceId = '设备乙'; }
 ]) {
  change();
  instance.save();
  assert.equal(requests.at(-1).url, '/admin/custom/config_table/index_config');
  assert.match(errors.at(-1), /上下文已变化/);
  open('43');
  respond(requests.at(-1), {code: 200, data: snapshot('43', ['fresh'])});
 }
 assert.equal(instance.indexes[0].id, 'fresh');
});

test('只发送一次索引保存，离开时保留已发写入而忽略迟到回执', async () => {
 const {instance, requests, open, close, toasts} = await fixture();
 close();
 assert.equal(requests[0].task.aborted, true);
 open();
 respond(requests[1], {code: 200, data: snapshot('42', ['draft'])});
 instance.save();
 instance.save();
 assert.equal(requests.length, 3);
 const saving = requests[2];
 close();
 assert.equal(saving.task.aborted, false);
 open('43');
 respond(requests[3], {code: 200, data: snapshot('43', ['new'])});
 respond(saving, {code: 200, data: snapshot('42', ['old'])});
 assert.equal(instance.indexes[0].id, 'new');
 assert.equal(toasts.length, 0);

 instance.save();
 const invalid = snapshot('43', ['invalid']);
 delete invalid.revision;
 respond(requests[4], {code: 200, data: invalid});
 assert.equal(instance.indexes[0].id, 'new');
 assert.equal(toasts.length, 0);
});
