import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import * as relationRuntime from '../common/yzp_runtime/relationReadValues.js';
import { createListPageMixin } from '../common/yzp_runtime/listPageRuntime.js';
import { captureOriginalDetailContext, createPageWriteFilter } from '../common/yzp_runtime/pageWritePayload.js';
import { createRuntimeBatchBridge } from '../common/runtimeBatchBridge.js';
import { getOriginalGenerationId } from '../common/generationAssistantBridge.js';
const CACHE = 'metarill-runtime-batch-pending-v1';
const id = '11111111-1111-4111-8111-111111111111', task = '22222222-2222-4222-8222-222222222222';
const url = '/admin/custom/index/sync_runtime_all_projects?parentId=undefined';
const hash = value => createHash('sha256').update(value).digest('hex');
const turn = async () => { for (let i = 0; i < 15; i++) await Promise.resolve(); };
const item = (status, extra = {}) => ({ projectId: '7', projectName: '项目甲', status, errorCode: null, requestId: ['skipped', 'pending'].includes(status) ? null : task, ...extra });
const response = (items, extra = {}) => ({ code: 200, data: { batchId: id, deviceId: '11', items, ...extra } });
/** 实际执行桥接状态机和宿主适配层，网络/时钟为可控合同替身，不声称浏览器或真实OAuth验收。 */
function fixture({ cache, writeFails = false, ignoredWrites = false } = {}) {
 const storage = { loginStateId: '仅现有会话缓存的凭据', userInfo: { id: '1' }, sysParams: { yzProjectId: '7', yzManagerDevicesId: '11' } };
 if (cache !== undefined) storage[CACHE] = cache;
 const requests = [], callbacks = [], completed = [], dialogs = [], timers = new Map(), loading = [], failures = [];
 let sequence = 0, time = 100, base = 'http://test/api';
 const uni = { getStorageSync: key => storage[key], setStorageSync: (key, value) => { if (writeFails) throw new Error('模拟存储拒绝'); if (!ignoredWrites) storage[key] = structuredClone(value); }, showModal: value => dialogs.push(value), showLoading: value => loading.push(value), hideLoading: () => loading.push('结束') };
 const raw = options => { assert.ok(storage[CACHE]?.length || !options.url.includes('sync_runtime_all_projects')); const entry = { options, aborts: 0 }; requests.push(entry); return { abort() { entry.aborts++; options.fail?.({}); options.complete?.({}); } }; };
 const settings = { request: raw, uni, fingerprint: hash, environment: () => base, newBatchId: () => id, now: () => time, schedule: fn => { timers.set(++sequence, fn); return sequence; }, cancelSchedule: key => timers.delete(key) };
 const bridge = createRuntimeBatchBridge(settings);
 const options = { url, method: 'POST', sendSessionId: true, success: value => callbacks.push(value), fail: value => failures.push(value), complete: value => completed.push(value) };
 const reply = value => { const req = requests.at(-1).options; req.success(value); req.complete?.(value); };
 const tick = async (advance = 1500) => { time += advance; const timer = timers.entries().next().value; assert.ok(timer); timers.delete(timer[0]); timer[1](); await turn(); };
 return { storage, requests, callbacks, completed, dialogs, timers, loading, failures, uni, bridge, settings, options, raw, reply, tick, setBase: value => base = value };
}

test('发送前可靠保存编号；多个项目等实际应用后才沿原回调成功并汇总跳过', async () => {
 const f = fixture(); f.bridge.start(f.options);
 assert.equal(f.requests.length, 1); assert.equal(f.requests[0].options.url, url);
 assert.equal(f.requests[0].options.header['X-Yzp-Agent-Request-Id'], id); assert.equal(f.requests[0].options.header['X-Yzp-Agent-Confirm'], 'true');
 assert.deepEqual(Object.keys(f.storage[CACHE][0]).sort(), ['batchId', 'contextSha256', 'createdAt']); assert.ok(!JSON.stringify(f.storage[CACHE]).includes('凭据'));
 f.reply(response([item('queued'), item('skipped', { projectId: '8', projectName: '未配路径' })])); await turn(); assert.equal(f.callbacks.length, 0);
 await f.tick(); assert.equal(f.requests.at(-1).options.url, '/admin/sys/generation-assistant/runtime-batch/status'); assert.deepEqual(f.requests.at(-1).options.data, { batchId: id });
 f.reply(response([item('applied'), item('skipped', { projectId: '8', projectName: '未配路径' })])); await turn();
 assert.equal(f.callbacks[0].code, 200); assert.equal(f.completed.length, 1); assert.match(f.dialogs[0].content, /项目甲：已应用/); assert.match(f.dialogs[0].content, /未配路径：按原配置跳过/); assert.deepEqual(f.storage[CACHE], []);
});

test('首个响应丢失只查原编号；再次点击和重建实例均不重发同步POST', async () => {
 const f = fixture(); f.bridge.start(f.options); const first = f.requests[0].options; first.fail({}); first.complete({}); await turn();
 assert.equal(f.requests.length, 2); assert.deepEqual(f.requests[1].options.data, { batchId: id });
 f.requests[1].options.fail({}); await turn(); assert.equal(f.callbacks[0].code, 500); assert.match(f.callbacks[0].msg, /原编号已保留/);
 const restored = createRuntimeBatchBridge(f.settings); restored.start(f.options); assert.equal(f.requests.filter(x => x.options.url === url).length, 1); assert.deepEqual(f.requests.at(-1).options.data, { batchId: id });
 f.reply(response([item('applied')])); await turn(); assert.equal(f.callbacks.at(-1).code, 200);
});

test('活动批次重复点击复用等待句柄，不额外排队或提前完成', async () => {
 const f = fixture(); const first = f.bridge.start(f.options); assert.equal(f.bridge.start(f.options), first); assert.equal(f.requests.length, 1); assert.equal(f.callbacks.length, 0);
 f.reply(response([item('leased')])); await turn(); assert.equal(f.callbacks.length, 0); await f.tick(); f.reply(response([item('applied')])); await turn(); assert.equal(f.callbacks.length, 1);
});

for (const status of ['failed', 'expired', 'rolled_back', 'manual_recovery', 'skipped', 'dependencies_required', 'prepared', 'pending']) {
 test(status + '及空集合均不触发原成功UI；未知/准备态保留编号', async () => {
  const f = fixture(); f.bridge.start(f.options); f.reply(response([item(status)])); await turn();
  assert.equal(f.callbacks[0].code, 500); assert.equal(f.completed.length, 1); assert.equal(f.dialogs.length, 0);
  assert.equal(f.storage[CACHE].length, ['manual_recovery', 'dependencies_required', 'prepared', 'pending'].includes(status) ? 1 : 0);
 });
}

test('空集合明确没有可同步项目；部分成功不会覆盖其它项目失败', async () => {
 for (const items of [[], [item('applied'), item('failed', { projectId: '8', projectName: '未授权项目', errorCode: 'approved_runtime_binding_missing', requestId: null })]]) {
  const f = fixture(); f.bridge.start(f.options); f.reply(response(items)); await turn(); assert.equal(f.callbacks[0].code, 500);
  if (items.length) { assert.match(f.callbacks[0].msg, /项目甲：已应用/); assert.match(f.callbacks[0].msg, /未绑定已授权/); }
  else assert.match(f.callbacks[0].msg, /没有可同步/);
 }
});

test('全部项目同步失去某项目查询权限时保留原批次，权限恢复后只回读', async () => {
 const f = fixture();
 f.bridge.start(f.options);
 const target = { projectId: '8', projectName: '另一个项目' };
 f.reply(response([item('queued'), item('queued', target)]));
 await turn();
 await f.tick();
 f.reply(response([item('applied'), item('manual_recovery', {
  ...target, requestId: null, errorCode: 'target-project-reauthentication-required'
 })]));
 await turn();
 assert.equal(f.callbacks[0].code, 500);
 assert.match(f.callbacks[0].msg, /另一个项目：结果未知/);
 assert.deepEqual(f.storage[CACHE].map(value => value.batchId), [id]);

 f.bridge.start(f.options);
 assert.equal(f.requests.filter(entry => entry.options.url === url).length, 1);
 assert.deepEqual(f.requests.at(-1).options.data, { batchId: id });
 f.reply(response([item('applied'), item('applied', target)]));
 await turn();
 assert.equal(f.callbacks.at(-1).code, 200);
 assert.deepEqual(f.storage[CACHE], []);
});

for (const drift of ['login', 'project', 'device', 'account', 'environment']) {
 test(drift + '变化后迟到应用回执不刷新/弹成功/发起新查询', async () => {
  const f = fixture(); f.bridge.start(f.options); const req = f.requests[0].options;
  if (drift === 'login') f.storage.loginStateId = '新会话'; if (drift === 'project') f.storage.sysParams.yzProjectId = '8'; if (drift === 'device') f.storage.sysParams.yzManagerDevicesId = '12'; if (drift === 'account') f.storage.userInfo.id = '2'; if (drift === 'environment') f.setBase('http://another/api');
  assert.equal(req.isCurrent(), false); req.success(response([item('applied')])); req.complete({}); await turn(); assert.equal(f.callbacks.length, 0); assert.equal(f.completed.length, 0); assert.equal(f.dialogs.length, 0); assert.equal(f.requests.length, 1); assert.equal(f.storage[CACHE].length, 1);
 });
}

test('坏回执编号/项目/任务/状态不清索引，也不当成功', async () => {
 for (const value of [response([item('applied')], { batchId: task }), response([item('applied')], { deviceId: '12' }), response([item('applied', { requestId: null })]), response([item('applied', { projectId: 7 })]), response([item('new_state')]), response([item('queued', { requestId: null })]), response([item('applied'), item('applied')])]) {
  const f = fixture(); f.bridge.start(f.options); f.reply(value); await turn(); assert.equal(f.callbacks[0].code, 500); assert.equal(f.storage[CACHE].length, 1); assert.equal(f.requests.length, 1);
 }
});

test('存储失败/写入无效/缓存损坏时零同步请求，不覆盖原未知现场', () => {
 for (const options of [{ writeFails: true }, { ignoredWrites: true }, { cache: [{ batchId: '损坏', contextSha256: '原记录' }] }]) {
  const f = fixture(options), before = JSON.stringify(f.storage[CACHE]); f.bridge.start(f.options); assert.equal(f.requests.length, 0); assert.equal(f.callbacks[0].code, 500); if (options.cache) assert.equal(JSON.stringify(f.storage[CACHE]), before);
 }
});

test('取消及等待期限仅停止查询，原编号仍可只读恢复', async () => {
 for (const cancel of [true, false]) {
  const f = fixture(); const handle = f.bridge.start(f.options); f.reply(response([item('queued')])); await turn();
  if (cancel) handle.abort(); else { await f.tick(17 * 60 * 1000); f.reply(response([item('leased')])); await turn(); }
  assert.equal(f.callbacks[0].code, 500); assert.equal(f.storage[CACHE].length, 1); assert.equal(f.timers.size, 0); assert.equal(f.completed.length, 1);
 }
});

test('只收到complete或登录失效收尾不留下悬空等待', async () => {
 const f = fixture(); f.bridge.start(f.options); f.requests[0].options.complete({ code: 500, msg: '登录超时' }); await turn();
 assert.equal(f.requests.length, 2); f.requests[1].options.complete({ code: 500, msg: '登录超时' }); await turn(); assert.equal(f.callbacks[0].code, 500); assert.equal(f.completed.length, 1); assert.equal(f.storage[CACHE].length, 1);
});

test('首次传输未创建请求也会结束等待，下一次只查询原批次', async () => {
 const f = fixture(), attempts = [];
 const bridge = createRuntimeBatchBridge({ ...f.settings, request(options) { attempts.push(options); } });
 bridge.start(f.options);
 await turn();
 assert.deepEqual(attempts.map(options => options.url), [url, '/admin/sys/generation-assistant/runtime-batch/status']);
 assert.deepEqual(attempts[1].data, { batchId: id });
 assert.equal(f.callbacks.length, 1);
 assert.equal(f.callbacks[0].code, 500);
 assert.match(f.callbacks[0].msg, /原编号已保留/);
 assert.equal(f.completed.length, 1);
 assert.equal(f.loading.at(-1), '结束');
 assert.equal(f.storage[CACHE][0].batchId, id);
 assert.equal(f.timers.size, 0);

 f.bridge.start(f.options);
 assert.deepEqual(f.requests.map(entry => entry.options.url), ['/admin/sys/generation-assistant/runtime-batch/status']);
 f.reply(response([item('applied')]));
 await turn();
 assert.equal(f.callbacks.at(-1).code, 200);
});

test('项目详情轮询未创建请求时保留原项目批次，关闭本轮加载', async () => {
 const f = fixture(), targetProjectId = '9007199254740993', attempts = [];
 const bridge = createRuntimeBatchBridge({ ...f.settings, request(options) {
  attempts.push(options);
  if (options.url.endsWith('/status')) return;
  return f.raw(options);
 } });
 const options = { ...f.options, url: '/admin/sys/config_button/execute',
  data: { buttonId: '2069009428958547968', entityId: targetProjectId } };
 bridge.start(options, targetProjectId);
 f.reply(response([item('queued', { projectId: targetProjectId })]));
 await turn();
 await f.tick();
 assert.equal(attempts.length, 2);
 assert.equal(attempts[1].url, '/admin/sys/generation-assistant/runtime-batch/status');
 assert.deepEqual(attempts[1].data, { batchId: id });
 assert.equal(f.callbacks.length, 1);
 assert.equal(f.callbacks[0].code, 500);
 assert.match(f.callbacks[0].msg, /原编号已保留/);
 assert.equal(f.completed.length, 1);
 assert.equal(f.loading.at(-1), '结束');
 assert.deepEqual(f.storage[CACHE].map(value => value.batchId), [id]);
 assert.equal(f.timers.size, 0);
});

test('部分依赖待确认时其它项目继续轮询，不主动确认或扩大动作', async () => {
 const f = fixture(); f.bridge.start(f.options); const states = [item('dependencies_required'), item('queued', { projectId: '8' })];
 f.reply(response(states)); await turn(); assert.equal(f.dialogs.length, 1); assert.equal(f.callbacks.length, 0); await f.tick();
 f.reply(response([states[0], item('applied', { projectId: '8' })])); await turn(); assert.equal(f.callbacks[0].code, 500); assert.equal(f.requests.filter(x => x.options.url !== url && !x.options.url.endsWith('/status')).length, 0);
});

test('真实原页面方法保留一次确认、旧POST、parentId和原customButtonHandler；适配后等待实际应用', async () => {
 const f = fixture(); const platform = await readFile(new URL('../common/yzp.js', import.meta.url), 'utf8');
 const yzp = { request: f.raw, customButtonHandler: result => f.callbacks.push(result) };
 const context = { uni: f.uni, yzp, CryptoJS: { SHA256: hash }, getApp: () => ({ globalData: { environment: { base_url: 'http://test/api' } } }), clearLoginStorageWithWorkspaceSelection() {}, createRuntimeBatchBridge: options => createRuntimeBatchBridge({ ...options, schedule: f.settings.schedule, cancelSchedule: f.settings.cancelSchedule, newBatchId: () => id, now: f.settings.now }) };
 vm.runInNewContext(platform.replace(/^import[^\n]*\n/gm, '').replace('export default yzp;', ''), context);
 const source = await readFile(new URL('../pages/yzp/yz_project-list-6186303424888832.vue', import.meta.url), 'utf8');
 const method = source.match(/customerButtonHandler2069009429197623296\(\) \{[\s\S]*?\},(?=\s*\/\/)/)[0].slice(0, -1);
 vm.runInNewContext('globalThis.button={' + method + '}', context);
 Object.assign(context.button, createListPageMixin({}).methods);
 context.button.customerButtonHandler2069009429197623296();
 assert.equal(f.requests.length, 0); assert.match(f.dialogs[0].content, /同步当前设备全部项目/); f.dialogs[0].success({ confirm: false }); assert.equal(f.requests.length, 0); f.dialogs[0].success({ confirm: true });
 assert.equal(f.requests[0].options.url, url); f.reply(response([item('queued')])); await turn(); assert.equal(f.callbacks.length, 0); await f.tick(); f.reply(response([item('applied')])); await turn(); assert.equal(f.callbacks[0].code, 200);
 // 只归一已确认的手机底栏，并保持其余模板和原批次处理的冻结校验。
 assert.equal(source.split('项目主题色').length, 3);
 const newline = source.includes('\r\n') ? '\r\n' : '\n';
 const createPermission = "permissionVersion >= 0 && !readOnlyCondition && page_is_new && $yzp.hasPagePermission(page_sn, 'is_new')";
 const buttonPermission = "$yzp.hasButtonPermission('2069009429197623296')";
 const footer = [
  `      <view class='bottom-buttons' v-if="(${createPermission}) || (permissionVersion >= 0 && (${buttonPermission}))">`,
  `        <button size="mini" type="primary" v-if="${createPermission}" @click="toDetail('')">新增</button>`,
  `        <button size='mini' type='primary' v-if="permissionVersion >= 0 && ${buttonPermission}" @click='customerButtonHandler2069009429197623296'>全部项目同步运行时</button>`,
  '      </view>'
 ].join(newline);
 assert.ok(source.includes(footer));
 const originalFooter = [
  `      <view class='bottom-buttons' v-if="${createPermission}">`,
  `        <button type="primary" @click="toDetail('')">新增</button>`,
  '      </view>'
 ].join(newline);
 assert.equal(hash(source.replace(footer, originalFooter)), '2a095b4dd088b08d6cd1d01eabcfc56030309b5591f241e76e123e54906b337d');
});

test('原项目详情按钮仍确认一次并走中央路由，仅提交高位项目行ID，实际应用后沿旧字符串回调', async () => {
 const f = fixture();
 const platform = await readFile(new URL('../common/yzp.js', import.meta.url), 'utf8');
 const yzp = { request: f.raw, captureOriginalDetailContext: page => captureOriginalDetailContext(page, () => f.storage.loginStateId), customButtonHandler: (result, that) => {
  f.callbacks.push(result);
  if (result.code === 200 && result.data && typeof result.data === 'object') that.entity = result.data;
 } };
 const context = { uni: f.uni, yzp, CryptoJS: { SHA256: hash }, getApp: () => ({ globalData: { environment: { base_url: 'http://test/api' } } }),
  clearLoginStorageWithWorkspaceSelection() {}, createRuntimeBatchBridge: options => createRuntimeBatchBridge({ ...options,
   schedule: f.settings.schedule, cancelSchedule: f.settings.cancelSchedule, newBatchId: () => id, now: f.settings.now }) };
 vm.runInNewContext(platform.replace(/^import[^\n]*\n/gm, '').replace('export default yzp;', ''), context);
 const source = await readFile(new URL('../pages/yzp/yz_project-detail-6186303424888832.vue', import.meta.url), 'utf8');
 const method = source.match(/customerButtonHandler2069009428958547968: function\(\)[\s\S]*?(?=,showCustomerButtons:)/)[0];
 vm.runInNewContext('globalThis.button={' + method + '}', context);
 const project = '9007199254740993', entity = { id: '876', name: '未保存的项目字段' };
 Object.assign(context.button, { id: project, entity });
 context.button.customerButtonHandler2069009428958547968();
 assert.equal(f.requests.length, 0);
 assert.equal(f.dialogs[0].content, '您确定要同步运行时吗？');
 f.dialogs[0].success({ confirm: false });
 assert.equal(f.requests.length, 0);
 f.dialogs[0].success({ confirm: true });
 const transport = f.requests[0].options;
 assert.equal(transport.url, '/admin/sys/config_button/execute');
 assert.deepEqual(JSON.parse(JSON.stringify(transport.data)), { buttonId: '2069009428958547968', entityId: project });
 assert.equal(transport.header['X-Yzp-Agent-Confirm'], 'true');
 assert.equal(f.storage[CACHE][0].contextSha256, hash(JSON.stringify(['http://test/api', '1', '7', '11', f.storage.loginStateId, project])));
 f.reply(response([item('queued', { projectId: project })])); await turn();
 assert.equal(f.callbacks.length, 0);
 await f.tick();
 assert.deepEqual(f.requests.at(-1).options.data, { batchId: id });
 f.reply(response([item('applied', { projectId: project })])); await turn();
 assert.equal(f.callbacks[0].code, 200);
 assert.equal(f.callbacks[0].data, '同步成功');
 assert.equal(context.button.entity, entity);
 assert.equal(f.dialogs.length, 1);
 assert.deepEqual(f.storage[CACHE], []);
});

test('项目详情拒绝其它项目和多项目回执；保留单行编号且刷新只重新查询该行', async () => {
 const target = '9007199254740993';
 const optionsFor = f => ({ ...f.options, url: '/admin/sys/config_button/execute',
  data: { buttonId: '2069009428958547968', entityId: target } });
 for (const items of [[item('applied')], [item('applied', { projectId: target }), item('skipped')]]) {
  const f = fixture(), options = optionsFor(f);
  f.bridge.start(options, target);
  f.reply(response(items)); await turn();
  assert.equal(f.callbacks[0].code, 500);
  assert.match(f.callbacks[0].msg, /回执与原项目不符/);
  assert.equal(f.storage[CACHE].length, 1);
  const restored = createRuntimeBatchBridge(f.settings);
  restored.start(options, target);
  assert.equal(f.requests.filter(entry => entry.options.url === options.url).length, 1);
  assert.deepEqual(f.requests.at(-1).options.data, { batchId: id });
  f.reply(response([item('applied', { projectId: target })])); await turn();
  assert.equal(f.callbacks.at(-1).data, '同步成功');
 }
});

test('HBuilderX按需uni API替换后桥接仍工作，其它请求原样透传', async () => {
 const f = fixture(); let platform = await readFile(new URL('../common/yzp.js', import.meta.url), 'utf8');
 const yzp = { request: f.raw, customButtonHandler() {} };
 const context = { uni: {}, compiledUni: f.uni, yzp, CryptoJS: { SHA256: hash }, getApp: () => ({ globalData: { environment: { base_url: 'http://test/api' } } }), clearLoginStorageWithWorkspaceSelection() {}, getOriginalGenerationId, createRuntimeBatchBridge: options => createRuntimeBatchBridge({ ...options, ...f.settings, request: options.request, uni: options.uni }) };
 platform = platform.replace(/^import[^\n]*\n/gm, '').replace('export default yzp;', '').replace(/\buni\.(getStorageSync|setStorageSync|showModal|showLoading|hideLoading)\b/g, 'compiledUni.$1'); vm.runInNewContext(platform, context);
 yzp.request(f.options); f.reply(response([item('applied')])); await turn(); assert.equal(f.callbacks[0].code, 200);
 const ordinary = { url: '/admin/auto/source/7/page', method: 'POST', data: { pageNo: 1 } }; yzp.request(ordinary); assert.equal(f.requests.at(-1).options, ordinary);
});


test('实际共享请求保留原身份与正文，返回页面后只接续原批次查询', async () => {
 const f = fixture(), sdk = [], sdkTimers = new Map(); let timerId = 0;
 let visible = true;
 f.uni.request = options => { sdk.push(options); return { abort() { options.fail({}); options.complete({}); } }; };
 const runtimeSource = await readFile(new URL('../common/yzp_runtime/yzp-runtime.js', import.meta.url), 'utf8');
 const platform = await readFile(new URL('../common/yzp.js', import.meta.url), 'utf8');
 const schema = JSON.parse(await readFile(new URL('../common/yzp_runtime/page-write-schema.generated.json', import.meta.url), 'utf8'));
 const context = vm.createContext({ ...relationRuntime, uni: f.uni, CryptoJS: { SHA256: hash }, getApp: () => ({ globalData: { environment: { base_url: 'http://test/api' } } }), clearLoginStorageWithWorkspaceSelection() {},
  utils: { isBlank: value => value == null || value === '' }, filterPageWriteData: createPageWriteFilter(schema),
  setTimeout: callback => { sdkTimers.set(++timerId, callback); return timerId; }, clearTimeout: key => sdkTimers.delete(key), console,
  createRuntimeBatchBridge: options => createRuntimeBatchBridge({ ...options, schedule: f.settings.schedule, cancelSchedule: f.settings.cancelSchedule, newBatchId: () => id, now: f.settings.now }) });
 vm.runInContext(runtimeSource.slice(runtimeSource.indexOf('const TAB_BAR_PAGES')).replace('export default yzp;', 'globalThis.runtime=yzp;'), context);
 context.yzp = context.runtime; vm.runInContext(platform.replace(/^import[^\n]*\n/gm, '').replace('export default yzp;', ''), context);
 context.yzp.request({ ...f.options, isCurrent: () => visible }); assert.equal(sdk.length, 1); assert.equal(sdk[0].url, 'http://test/api' + url); assert.equal(JSON.stringify(sdk[0].data), '{}');
 assert.equal(sdk[0].header.loginStateId, f.storage.loginStateId); assert.equal(JSON.parse(decodeURIComponent(sdk[0].header.sysParams)).yzManagerDevicesId, '11');
 sdk[0].success({ data: response([item('queued')]) }); sdk[0].complete({}); await turn(); assert.equal(f.callbacks.length, 0); await f.tick();
 assert.equal(sdk[1].url, 'http://test/api/admin/sys/generation-assistant/runtime-batch/status'); assert.equal(JSON.stringify(sdk[1].data), JSON.stringify({ batchId: id }));
 visible = false;
 context.yzp.request(f.options);
 assert.equal(sdk.length, 3);
 assert.equal(sdk[2].url, sdk[1].url);
 assert.equal(JSON.stringify(sdk[2].data), JSON.stringify({ batchId: id }));
 sdk[1].success({ data: response([item('applied')]) }); sdk[1].complete({}); await turn();
 assert.equal(f.callbacks.length, 0);
 sdk[2].success({ data: response([item('applied')]) }); sdk[2].complete({}); await turn();
 assert.equal(f.callbacks[0].code, 200); assert.equal(f.completed.length, 1); assert.equal(sdk.filter(request => request.url === sdk[0].url).length, 1);
});

test('原缓存容量已满时不驱逐未知批次，也不发起第21个同步', () => {
 const values = Array.from({ length: 20 }, (_, i) => ({ batchId: id, contextSha256: hash('其它上下文' + i), createdAt: i }));
 const f = fixture({ cache: values }), before = JSON.stringify(f.storage[CACHE]); f.bridge.start(f.options); assert.equal(f.requests.length, 0); assert.equal(f.callbacks[0].code, 500); assert.match(f.callbacks[0].msg, /保留上限/); assert.equal(JSON.stringify(f.storage[CACHE]), before);
});

test('回到原项目页后立即接续原批次，旧在途查询不能占用结果', async () => {
 const f = fixture();
 let visible = true;
 const old = f.bridge.start({ ...f.options, isCurrent: () => visible });
 f.reply(response([item('queued')]));
 await turn();
 await f.tick();
 const oldRead = f.requests.at(-1).options;
 visible = false;
 const reopened = f.bridge.start(f.options);
 assert.notEqual(reopened, old);
 assert.equal(f.requests.length, 3);
 const newRead = f.requests.at(-1).options;
 assert.equal(newRead.url, oldRead.url);
 assert.deepEqual(newRead.data, { batchId: id });

 oldRead.success(response([item('applied')]));
 oldRead.complete({});
 old.abort();
 await turn();
 assert.deepEqual(f.callbacks, []);
 assert.equal(f.storage[CACHE][0].batchId, id);
 assert.equal(f.bridge.start(f.options), reopened);
 assert.equal(newRead.isCurrent(), true);
 assert.equal(f.loading.at(-1).title, '同步中');

 newRead.success(response([item('applied')]));
 await turn();
 assert.equal(f.requests.filter(x => x.options.url === url).length, 1);
 assert.equal(f.callbacks[0].code, 200);
 assert.equal(f.completed.length, 1);
 assert.equal(f.dialogs.length, 1);
 assert.deepEqual(f.storage[CACHE], []);
});

test('回到原项目页时首次提交尚在途，等原应答后只查询同一编号', async () => {
 const f = fixture();
 let visible = true;
 const old = f.bridge.start({ ...f.options, isCurrent: () => visible });
 const submitted = f.requests[0].options;
 visible = false;
 const reopened = f.bridge.start(f.options);
 assert.notEqual(reopened, old);
 assert.equal(f.requests.length, 1);
 assert.equal(f.requests[0].aborts, 0);
 submitted.complete({});
 await turn();
 assert.equal(f.requests.length, 2);
 assert.equal(f.requests[1].options.url, '/admin/sys/generation-assistant/runtime-batch/status');
 assert.deepEqual(f.requests[1].options.data, { batchId: id });
 f.reply(response([item('applied')]));
 await turn();
 assert.equal(f.callbacks[0].code, 200);
 assert.equal(f.completed.length, 1);
});

test('旧页面请求进桥接时失效，不建立待办或启动同步', () => {
 const f = fixture();
 const result = f.bridge.start({ ...f.options, isCurrent: () => false });
 assert.equal(result, undefined);
 assert.equal(f.storage[CACHE], undefined);
 assert.deepEqual(f.requests, []);
 assert.deepEqual(f.loading, []);
});

test('同步结果回调切换了页面后不再显示该批次汇总', async () => {
 const f = fixture();
 let visible = true;
 f.bridge.start({ ...f.options, isCurrent: () => visible, success: result => {
  f.callbacks.push(result);
  visible = false;
 } });
 f.reply(response([item('applied')]));
 await turn();
 assert.equal(f.callbacks[0].code, 200);
 assert.deepEqual(f.dialogs, []);
 assert.deepEqual(f.completed, []);
});
