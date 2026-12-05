import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const read = relative => readFile(new URL(relative, import.meta.url), 'utf8');
const runtime = await read('../common/yzp_runtime/systemMaintenance.js');
const contextSource = await read('../common/yzp_runtime/pageWritePayload.js');
const context = await import('data:text/javascript;base64,' + Buffer.from(contextSource).toString('base64'));
const platform = await read('../pages/custom/system_maintenance.vue');
const standalone = await read('../../../backend/templates/standalone-frontend/frontend-system-maintenance.vue.tpl');
const first = '9007199254740993';
const second = '9007199254740995';

/** 执行两套真实页面脚本与共享运行时。只替换请求传输和确认框。 */
function fixture(source) {
  const requests = [], modals = [], errors = [], events = new Map();
  const storage = { loginStateId: '甲', sysParams: { yzProjectId: '101' } };
  let successes = 0;
  const uni = {
    getStorageSync: key => storage[key],
    showModal: options => modals.push(options),
    $on: (event, listener) => events.set(event, listener),
    $off: (event, listener) => { if (events.get(event) === listener) events.delete(event); }
  };
  const getIdentity = () => JSON.stringify([storage.loginStateId, storage.sysParams]);
  const yzp = {
    request: options => requests.push(options),
    captureOriginalDetailContext: page => context.captureOriginalDetailContext(page, getIdentity),
    resetOriginalDetailRequests: context.resetOriginalDetailRequests,
    showErrorModal: message => errors.push(message),
    showSuccessToast: () => { successes++; }
  };
  const execute = (script, globals) => vm.runInNewContext(
    script.replace(/^\s*import .*$/gm, '').replace('export default', 'const options =') + '\noptions', globals);
  const mixin = execute(runtime, { uni, yzp });
  const page = execute(source.match(/<script>([\s\S]*?)<\/script>/)[1], { uni, yzp, systemMaintenance: mixin, YzpMenuWorkbench: {} });
  const state = { ...mixin.data(), ...page.data?.(), $refs: {} };
  for (const [name, method] of Object.entries({ ...mixin.methods, ...page.methods })) state[name] = method.bind(state);
  mixin.created.call(state);
  const select = id => { state.configTableId = id; state.handleTableChange(id ? { id } : null); };
  const load = (options = {}) => page.onLoad.call(state, options);
  const reply = (request, res) => { request.success(res); request.complete?.(); };
  const confirm = modal => { modal.success({ confirm: true }); modal.complete?.(); };
  return { state, requests, modals, errors, events, storage, select, load, reply, confirm,
    successes: () => successes, unload: () => mixin.onUnload.call(state) };
}

for (const [name, source] of [['平台', platform], ['独立应用', standalone]]) {
  test(`${name} 回填确认后换表或离开时旧确认失效，同表只提交一次`, () => {
    const f = fixture(source);
    f.select(first);
    f.state.confirmBackfill();
    f.state.confirmBackfill();
    assert.equal(f.modals.length, 1);
    const beforeSwitch = f.modals[0];
    f.select(second);
    f.select(first);
    f.state.confirmBackfill();
    f.confirm(beforeSwitch);
    assert.equal(f.requests.length, 0);
    const valid = f.modals[1];
    f.confirm(valid);
    f.confirm(valid);
    assert.equal(f.requests.length, 1);
    assert.equal(f.requests[0].data.configTableId, first);
    f.reply(f.requests[0], { code: 200, data: { configTableId: first, affectedRows: 2 } });
    assert.equal(f.state.result.affectedRows, 2);
    assert.equal(f.successes(), 1);

    f.state.confirmBackfill();
    f.unload();
    f.confirm(f.modals[2]);
    assert.equal(f.events.size, 0);
    assert.equal(f.requests.length, 1);
  });

  test(`${name} 回填回执只更新确认的表，旧会话的完成通知不会释放新请求`, () => {
    const f = fixture(source);
    f.select(first);
    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    const original = f.requests.at(-1);
    f.select(second);
    assert.equal(original.isCurrent(), false);
    f.reply(original, { code: 200, data: { configTableId: first, affectedRows: 2 } });
    assert.equal(f.state.result, null);
    assert.equal(f.successes(), 0);

    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    const oldScope = f.requests.at(-1);
    f.storage.sysParams = { yzProjectId: '202' };
    f.events.get('onChangeProject')();
    assert.equal(f.state.configTableId, '');
    f.select(first);
    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    const latest = f.requests.at(-1);
    f.reply(oldScope, { code: 500, msg: '旧项目错误' });
    assert.equal(f.state.backfilling, true);
    assert.equal(f.errors.length, 0);
    f.reply(latest, { code: 200, data: { configTableId: first, affectedRows: 0 } });
    assert.equal(f.state.backfilling, false);
    assert.equal(f.state.result.affectedRows, 0);
    assert.equal(f.successes(), 1);
  });
}

test('原平台菜单页签仍由工作台处理，旧字典列表和过期登录确认不进入回填', async () => {
  const f = fixture(platform);
  f.load({ tab: 'menus' });
  assert.equal(f.requests.length, 0);
  await f.state.changeTab('data');
  const original = f.requests.at(-1);
  f.storage.sysParams = { yzProjectId: '202' };
  f.events.get('onChangeProject')();
  const latest = f.requests.at(-1);
  f.reply(latest, { code: 200, data: [{ id: second }] });
  f.reply(original, { code: 200, data: [{ id: first }] });
  assert.equal(f.state.tableList[0].id, second);

  f.select(second);
  f.state.confirmBackfill();
  f.storage.loginStateId = '乙';
  f.confirm(f.modals[0]);
  assert.equal(f.requests.length, 2);
});
