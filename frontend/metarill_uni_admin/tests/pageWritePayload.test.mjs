import assert from 'node:assert/strict';
import test from 'node:test';
import { readFile, mkdtemp, mkdir, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { mergePageWriteSchemas, writeMergedSchema } from '../scripts/merge-page-write-schemas.mjs';

const source = await readFile(new URL('../common/yzp_runtime/pageWritePayload.js', import.meta.url), 'utf8');
const { captureOriginalDetailContext, confirmOriginalDetailAction, createPageWriteFilter, requestOriginalDetail, resetOriginalDetailRequests, submitOriginalDetailSave, validateOriginalDetail } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
const page = { route: '/admin/auto/sample/42', createFields: ['name','notes'], updateFields: ['id','name','notes'] };
const schema = { schemaVersion: 1, pages: { 42: page } };

/** 直接验证字段存在性及对象隔离；白名单不从实体当前值猜测。 */
test('创建去掉ID、只读、审计及辅助字段，不为缺失字段补null', () => {
 const filter = createPageWriteFilter(schema);
 const entity = Object.freeze({ id: '不能自定主键', name: '对象', amount: 88, insertTime: '系统值', deleteNo: null, displayName: '展示' });
 assert.deepEqual(filter(page.route + '/add', 'POST', entity), { name: '对象' });
 assert.equal(Object.hasOwn(filter(page.route + '/add', 'POST', entity), 'notes'), false);
 assert.equal(entity.amount, 88);
});

test('更新只复制自有字段，显式null、false、零与空字符串不被吞掉', () => {
 const filter = createPageWriteFilter(schema);
 for (const value of [null, false, 0, '']) assert.deepEqual(filter(page.route + '/update?parentId=8', 'post', { id: '9', name: value }), { id: '9', name: value });
 const inherited = Object.create({ notes: '原型上的值' }); inherited.id='9'; inherited.name='实际值';
 assert.deepEqual(filter(page.route + '/update', 'POST', inherited), { id: '9', name: '实际值' });
});

test('未知路由、相似路径和未登记方法不作裁剪，非对象请求体交服务端拒绝', () => {
 const filter = createPageWriteFilter(schema), entity={ id:'9', unknown:'保留' };
 for (const [url,method] of [['/admin/custom/sample/update','POST'], ['/admin/auto/other/42/add','POST'], [page.route+'/add/extra','POST'], [page.route+'/add','GET'], [page.route+'/add','DELETE'],[page.route,'POST'],['/admin/sys/file-library/42','DELETE']]) assert.equal(filter(url,method,entity), entity);
 for (const body of [null, [], '正文', 0]) assert.equal(filter(page.route+'/add','POST',body),body);
});

test('合并清单按页面和字段排序，来源顺序不影响结果，冲突或损坏定义直接失败', () => {
 const one={source:'平台',schema}, two={source:'示例',schema:{schemaVersion:1,pages:{7:{route:'/admin/auto/other/7',createFields:['z','a'],updateFields:['id','a','z']}}}};
 assert.deepEqual(mergePageWriteSchemas([one,two]),mergePageWriteSchemas([two,one]));
 assert.deepEqual(mergePageWriteSchemas([one,one]).pages['42'].createFields,['name','notes']);
 assert.throws(()=>mergePageWriteSchemas([one,{source:'冲突',schema:{schemaVersion:1,pages:{42:{...page,createFields:['name']}}}}]),/冲突/);
 assert.throws(()=>mergePageWriteSchemas([{source:'损坏',schema:{schemaVersion:2,pages:{}}}]),/版本/);
 assert.throws(()=>mergePageWriteSchemas([{source:'损坏',schema:{schemaVersion:1,pages:{42:{...page,route:'/admin/custom/sample/42'}}}}]),/路由/);
});

/** 使用临时生成目录验证命令真实读写与重复执行稳定性。 */
test('可复现脚本同时读取platform/demo，重复执行不重写相同字节', async () => {
 const root = await mkdtemp(join(tmpdir(),'metarill-write-schema-'));
 try {
  for (const project of ['platform','demo']) { const directory=join(root,'backend/generated',project,'frontend/common/yzp_runtime'); await mkdir(directory,{recursive:true}); await writeFile(join(directory,'page-write-schema.generated.json'),JSON.stringify(schema)); }
  const output=join(root,'merged.json');
  const first=await writeMergedSchema({sourceRoot:root,output}), body=await readFile(output,'utf8'), second=await writeMergedSchema({sourceRoot:root,output});
  assert.equal(first.pages,1); assert.equal(first.changed,true); assert.equal(second.changed,false); assert.equal(second.sha256,first.sha256); assert.equal(await readFile(output,'utf8'),body);
  await rm(join(root,'backend/generated/demo'),{recursive:true,force:true});
  await assert.rejects(writeMergedSchema({sourceRoot:root,output}),/先生成/);
 } finally { await rm(root,{recursive:true,force:true}); }
});

/** 删除延续原界面交互，载荷在标准请求边界转换为严格标识 DTO。 */
test('标准删除只保留自有ID，移除实体、常量展示和系统字段且不修改原对象', () => {
 const filter = createPageWriteFilter(schema);
 const entity = Object.freeze({ id:'9007199254740993', name:'记录', statusShow:'启用', insertManagerId:'系统账号' });
 assert.deepEqual(filter(page.route+'?parentId=8', 'delete', entity), { id:'9007199254740993' });
 assert.equal(entity.statusShow,'启用');
 assert.deepEqual(filter(page.route,'DELETE',{name:'缺失ID'}),{});
 assert.deepEqual(filter(page.route,'DELETE',Object.create({id:'原型ID'})),{});
 for (const id of [null,0,'']) assert.deepEqual(filter(page.route,'DELETE',{id,name:'记录'}),{id});
 for (const data of [null,[],'正文']) assert.equal(filter(page.route,'DELETE',data),data);
});

/** 使用同一写入清单及可控回执，核对端内状态与原保存操作。 */
function detailFixture({ id = '9007199254740993', isProps = false } = {}) {
 const requests = [], changes = [], errors = [], ticks = [], dialogs = [];
 let identity = '会话甲', closed = 0, permission = true;
 const detail = {
  id, parent_id: '9007199254740995', entity: { id, name: '已提交', notes: ['首次'], insertTime: '旧审计' },
  page_sn: '42', page_is_delete: true, page_is_copy: true,
  is_props: isProps, emitDetailChange: (...args) => changes.push(args), closeDetail: () => closed++,
  refreshSonsData() {}, $nextTick: callback => ticks.push(callback)
 };
 const dependencies = {
  request: value => { requests.push(value); return {} }, filterPageWriteData: createPageWriteFilter(schema),
  getIdentity: () => identity, showMessage: value => errors.push(value),
  showModal: options => dialogs.push(options), hasPagePermission: () => permission
 };
 detail.saveEntity = (successFunction, close) => {
  const operation = detail.id ? 'update' : 'add';
  return submitOriginalDetailSave(detail, { url: page.route + '/' + operation + '?parentId=' + detail.parent_id,
   operation, successFunction, close }, dependencies);
 };
 const confirm = (operation, allowReadOnly = false) => {
  const route = operation === 'delete' ? page.route : page.route + '/copy/' + detail.id;
  return confirmOriginalDetailAction(detail, { operation, url: route + '?parentId=' + detail.parent_id, allowReadOnly }, dependencies);
 };
 return { detail, requests, changes, errors, ticks, dialogs, dependencies, confirm, closed: () => closed,
  changeIdentity: () => { identity = '会话乙'; }, removePermission: () => { permission = false; } };
}

test('原自定义页面详情校验当前草稿，旧结果和重复保存均不会先发请求', async () => {
 const f = detailFixture(), calls = [], actions = [];
 const vue = await readFile(new URL('../pages/yzp/config_custom_page-detail-2062361618137833473.vue', import.meta.url), 'utf8');
 const start = vue.indexOf('    saveEntity: function (successFunction, close) {');
 const end = vue.indexOf('\n    },', start);
 assert(start >= 0 && end > start);
 const runtime = {
  captureOriginalDetailContext: detail => captureOriginalDetailContext(detail, f.dependencies.getIdentity),
  validateOriginalDetail: (detail, valid, failed) => validateOriginalDetail(detail, valid, failed, f.dependencies.getIdentity),
  saveOriginalDetail: (detail, options) => submitOriginalDetailSave(detail, options, f.dependencies)
 };
 const flush = () => new Promise(resolve => setImmediate(resolve));
 f.detail.saveEntity = new Function('yzp', 'utils', 'return ({' + vue.slice(start, end + 6) + '}).saveEntity;')(
  runtime, { isBlank: value => !value });
 f.detail.buildParentIdQuery = () => '?parentId=' + f.detail.parent_id;
 f.detail.$nextTick = callback => Promise.resolve().then(callback);
 f.detail.$refs = { entityForm: { validate: () => new Promise((resolve, reject) => {
  calls.push({ name: f.detail.entity.name, resolve, reject });
 }) } };

 f.detail.saveEntity(result => actions.push(result.data.name));
 await flush();
 assert.equal(calls[0].name, '已提交');
 f.detail.saveEntity();
 f.detail.entity.name = '';
 calls[0].resolve();
 await flush();
 assert.equal(f.requests.length, 0, '当前空值不能用旧校验结果提交');
 assert.equal(calls.length, 2);
 assert.equal(calls[1].name, '');

 f.detail.entity.name = '最新草稿';
 calls[1].reject(new Error('旧的必填错误'));
 await flush();
 assert.equal(calls[2].name, '最新草稿');
 assert.equal(f.requests.length, 0);
 calls[2].resolve();
 await flush();
 assert.equal(f.requests.length, 1);
 assert.match(f.requests[0].url, /config_custom_page\/2062361618137833473\/update\?parentId=/);
 assert.equal(f.requests[0].data.name, '最新草稿');
 assert.equal(actions.length, 0);
 f.requests[0].success({ code: 200, data: { ...f.detail.entity } });
 f.requests[0].complete();
 assert.deepEqual(actions, ['最新草稿']);

 f.detail.saveEntity();
 await flush();
 f.changeIdentity();
 f.detail.saveEntity();
 await flush();
 assert.equal(calls.length, 5, '新会话可以发起自己的校验');
 calls[3].resolve();
 await flush();
 assert.equal(f.requests.length, 1);
 f.detail.readOnlyCondition = true;
 calls[4].resolve();
 await flush();
 assert.equal(f.requests.length, 1, '最新表单转为只读时也不能保存');
});

test('原详情保存期间只提交一笔，留住后续编辑和服务端只读回显', () => {
 const f = detailFixture({ isProps: true });
 f.detail.saveEntity();
 f.detail.entity.notes.push('在途新增');
 f.detail.entity.name = null;
 f.detail.entity.insertTime = '迟到的本地审计值';
 f.detail.saveEntity();
 assert.equal(f.requests.length, 1);
 assert.deepEqual(f.requests[0].data.notes, ['首次']);
 const saved = { id: f.detail.id, name: '服务器确认', notes: ['首次'], insertTime: '最新审计' };
 f.requests[0].success({ code: 200, data: saved });
 f.requests[0].complete();
 assert.deepEqual(f.detail.entity, { ...saved, name: null, notes: ['首次', '在途新增'] });
 assert.deepEqual(f.changes, [['save', saved, 'update']]);
 assert.equal(f.closed(), 0);
 assert.equal(f.ticks.length, 0);
});

test('原先保存再执行等待新增记录及后续草稿的确认回执', () => {
 const f = detailFixture({ id: '' }), actions = [];
 f.detail.saveEntity(result => actions.push(result.data.id));
 f.detail.entity.name = '后续草稿';
 f.requests[0].success({ code: 200, data: { id: '9007199254740997', name: '首笔保存' } });
 f.requests[0].complete();
 assert.deepEqual(actions, []);
 f.ticks[0]();
 assert.match(f.requests[1].url, /\/update\?parentId=9007199254740995$/);
 assert.equal(f.requests[1].data.id, '9007199254740997');
 assert.equal(f.requests[1].data.name, '后续草稿');
 f.requests[1].success({ code: 200, data: { id: '9007199254740997', name: '已确认' } });
 f.requests[1].complete();
 assert.deepEqual(actions, ['9007199254740997']);
});

test('重新打开详情或更换会话时，旧保存的回执和续发均失效', () => {
 const f = detailFixture();
 f.detail.saveEntity(null, true);
 f.detail.entity.name = '排队草稿';
 f.requests[0].success({ code: 200, data: { id: f.detail.id, name: '首笔保存' } });
 f.requests[0].complete();
 resetOriginalDetailRequests(f.detail);
 f.ticks[0]();
 assert.equal(f.requests.length, 1);
 f.detail.saveEntity();
 f.changeIdentity();
 assert.equal(f.requests[1].isCurrent(), false);
 f.requests[1].success({ code: 200, data: { id: f.detail.id, name: '旧会话返回' } });
 f.requests[1].complete();
 assert.equal(f.detail.entity.name, '排队草稿');
 assert.equal(f.closed(), 0);
 assert.equal(f.changes.length, 1);
});

test('保存失败或回错记录时保留草稿并允许原按钮重试', () => {
 const f = detailFixture();
 f.detail.saveEntity();
 f.detail.entity.name = '待重试草稿';
 f.requests[0].success({ code: 500, msg: '保存失败' });
 f.requests[0].complete();
 f.detail.saveEntity();
 f.requests[1].success({ code: 200, data: { id: '9007199254740997', name: '另一条记录' } });
 f.requests[1].complete();
 assert.deepEqual(f.errors, ['保存失败', '保存返回记录与当前页面不一致，请重新读取后确认']);
 assert.equal(f.detail.entity.name, '待重试草稿');
 assert.deepEqual(f.changes, []);
 assert.equal(f.ticks.length, 0);
 f.detail.saveEntity();
 assert.equal(f.requests[2].data.name, '待重试草稿');
});

test('详情只接受同一记录最新回执，原定时处理在刷新或换会话后失效', () => {
 const f = detailFixture(), responses = [];
 const read = () => requestOriginalDetail(f.detail, { success: (...args) => responses.push(args) }, f.dependencies);
 read();
 read();
 f.requests[0].success({ code: 200, data: { id: f.detail.id, name: '旧回应' } });
 assert.deepEqual(responses, []);
 f.requests[1].success({ code: 200, data: { id: Number(f.detail.id), name: '失真长 ID' } });
 assert.equal(responses[0][0].code, 500);
 assert.match(responses[0][0].msg, /记录与当前页面不一致/);
 assert.equal(responses[0][1](), true);
 f.changeIdentity();
 assert.equal(responses[0][1](), false);
});

test('离开同一记录或开始保存时，未完成的初始化及旧读取不能应用', () => {
 const f = detailFixture(), results = [];
 const init = () => captureOriginalDetailContext(f.detail, f.dependencies.getIdentity);
 const prior = init();
 resetOriginalDetailRequests(f.detail);
 assert.equal(prior(), false);
 assert.equal(init()(), true);
 requestOriginalDetail(f.detail, { success: result => results.push(result) }, f.dependencies);
 f.detail.saveEntity();
 f.requests[0].success({ code: 200, data: { id: f.detail.id, name: '保存前的读取' } });
 assert.deepEqual(results, []);
 f.requests[1].success({ code: 200, data: { id: f.detail.id, name: '保存完成' } });
 f.requests[1].complete();
 assert.equal(f.detail.entity.name, '保存完成');
});

test('新确认替代旧提示，原复制只发一次并关闭当前详情', () => {
 const f = detailFixture({ isProps: true });
 f.confirm('delete');
 f.confirm('copy');
 assert.equal(f.dialogs[0].title, '确定要删除吗？');
 assert.equal(f.dialogs[0].confirmColor, '#007aff');
 assert.equal(f.dialogs[1].title, '确定要复制吗？');
 f.dialogs[0].success({ confirm: true });
 assert.equal(f.requests.length, 0);
 f.dialogs[1].success({ confirm: true });
 f.dialogs[1].success({ confirm: true });
 assert.equal(f.requests.length, 1);
 assert.equal(f.requests[0].method, 'POST');
 assert.equal(f.requests[0].url, page.route + '/copy/9007199254740993?parentId=9007199254740995');
 assert.equal(Object.hasOwn(f.requests[0], 'data'), false);
 f.requests[0].success({ code: 200 });
 f.requests[0].complete();
 assert.deepEqual(f.changes, [['copy']]);
 assert.equal(f.closed(), 1);
});

test('确认后复核权限、记录 ID 和父级，旧弹窗不发出变更请求', () => {
 const f = detailFixture();
 f.confirm('delete');
 f.removePermission();
 f.dialogs[0].success({ confirm: true });
 assert.equal(f.dialogs[1].content, '无权执行此操作。');
 assert.equal(f.requests.length, 0);

 const g = detailFixture();
 g.confirm('delete');
 g.detail.entity.id = '9007199254740997';
 g.dialogs[0].success({ confirm: true });
 assert.equal(g.requests.length, 0);
 g.detail.entity.id = g.detail.id;
 g.confirm('copy');
 g.detail.parent_id = '9007199254740999';
 g.dialogs[1].success({ confirm: true });
 assert.equal(g.requests.length, 0);
});

test('原页允许只读时复制的独立授权仍有效，删除继续受只读限制', () => {
 const f = detailFixture();
 f.detail.readOnlyCondition = true;
 f.confirm('delete', true);
 f.confirm('copy');
 assert.equal(f.dialogs.length, 0);
 f.confirm('copy', true);
 f.dialogs[0].success({ confirm: true });
 assert.equal(f.requests.length, 1);
 assert.equal(f.requests[0].method, 'POST');
});

test('原删除使用确认记录的字符串 ID，在途期间隔离其他写入与迟到回执', () => {
 const f = detailFixture(), reads = [];
 requestOriginalDetail(f.detail, { success: result => reads.push(result) }, f.dependencies);
 f.confirm('delete');
 f.dialogs[0].success({ confirm: true });
 assert.equal(f.requests[1].method, 'DELETE');
 assert.equal(f.requests[1].data.id, '9007199254740993');
 f.detail.saveEntity();
 f.requests[0].success({ code: 200, data: { id: f.detail.id } });
 assert.equal(f.requests.length, 2);
 assert.deepEqual(reads, []);
 f.changeIdentity();
 assert.equal(f.requests[1].isCurrent(), false);
 f.requests[1].success({ code: 200 });
 f.requests[1].complete();
 assert.equal(f.closed(), 0);
 assert.deepEqual(f.changes, []);
 f.detail.saveEntity();
 assert.equal(f.requests.length, 3);
});
