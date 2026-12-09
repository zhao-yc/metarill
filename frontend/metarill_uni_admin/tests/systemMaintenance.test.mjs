import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const read = relative => readFile(new URL(relative, import.meta.url), 'utf8');
const runtime = await read('../common/yzp_runtime/systemMaintenance.js');
const contextSource = await read('../common/yzp_runtime/pageWritePayload.js');
const context = await import('data:text/javascript;base64,' + Buffer.from(contextSource).toString('base64'));
const platform = await read('../pages/main/system_maintenance.vue');
const oldRoute = await read('../pages/custom/system_maintenance.vue');
const reload = await read('../components/yzp-project-config-reload/yzp-project-config-reload.vue');
const standalone = await read('../../../backend/templates/standalone-frontend/frontend-system-maintenance.vue.tpl');
const first = '9007199254740993';
const second = '9007199254740995';
const resultFor = (configTableId, affectedRows = 0) => ({
  configTableId, name: '原配置表', tableName: 'sample_source', joinColumnCount: 1, affectedRows,
  details: [{ columnName: 'target_name', columnFullName: 'target.name',
    relationColumnName: 'target_id', targetTableName: 'sample_target', targetColumnName: 'name', affectedRows }]
});
const execute = (script, globals) => vm.runInNewContext(
  script.replace(/^\s*import .*$/gm, '').replace('export default', 'const options =') + '\noptions', globals);
const pageScript = source => source.match(/<script>([\s\S]*?)<\/script>/)[1];

/** 执行两套真实页面脚本与共享运行时。只替换请求传输和确认框。 */
function fixture(source) {
  const requests = [], modals = [], errors = [], redirects = [], events = new Map();
  const storage = { loginStateId: '甲', sysParams: { yzProjectId: '101' } };
  let successes = 0, startAvailable = true;
  const uni = {
    getStorageSync: key => storage[key],
    redirectTo: options => redirects.push(options.url),
    showModal: options => modals.push(options),
    $on: (event, listener) => events.set(event, listener),
    $off: (event, listener) => { if (events.get(event) === listener) events.delete(event); }
  };
  const getIdentity = () => JSON.stringify([storage.loginStateId, storage.sysParams]);
  const yzp = {
    request: options => {
      requests.push(options);
      return startAvailable ? {} : undefined;
    },
    captureOriginalDetailContext: page => context.captureOriginalDetailContext(page, getIdentity),
    resetOriginalDetailRequests: context.resetOriginalDetailRequests,
    showErrorModal: message => errors.push(message),
    showSuccessToast: () => { successes++; }
  };
  const mixin = execute(runtime, { uni, yzp });
  const page = execute(pageScript(source), { uni, yzp, systemMaintenance: mixin, YzpProjectConfigReload: {} });
  const state = { ...mixin.data(), ...page.data?.(), $refs: {} };
  for (const [name, method] of Object.entries({ ...mixin.methods, ...page.methods })) state[name] = method.bind(state);
  mixin.created.call(state);
  const select = id => { state.configTableId = id; state.handleTableChange(id ? { id } : null); };
  const load = (options = {}) => page.onLoad.call(state, options);
  const reply = (request, res) => { request.success(res); request.complete?.(); };
  const confirm = modal => { modal.success({ confirm: true }); modal.complete?.(); };
  return { state, requests, modals, errors, redirects, events, storage, select, load, reply, confirm,
    successes: () => successes, setStartAvailable: value => { startAvailable = value; }, unload: () => mixin.onUnload.call(state) };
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
    f.reply(f.requests[0], { code: 200, data: resultFor(first, 2) });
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
    f.reply(original, { code: 200, data: resultFor(first, 2) });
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
    f.reply(latest, { code: 200, data: resultFor(first) });
    assert.equal(f.state.backfilling, false);
    assert.equal(f.state.result.affectedRows, 0);
    assert.equal(f.successes(), 1);
  });

  test(`${name} 回填只以完整回执确认成功，缺字段、缺行和无效计数都可重试`, () => {
    const f = fixture(source);
    f.select(first);
    for (const data of [
      { configTableId: first },
      { ...resultFor(first), affectedRows: -1 },
      { ...resultFor(first), details: [] },
      { ...resultFor(first), details: [{ columnName: 'target_name', affectedRows: 0 }] }
    ]) {
      f.state.confirmBackfill();
      f.confirm(f.modals.at(-1));
      f.reply(f.requests.at(-1), { code: 200, data });
      assert.equal(f.state.result, null);
      assert.equal(f.successes(), 0);
      assert.match(f.errors.at(-1), /回填结果不完整/);
      assert.equal(f.state.backfilling, false);
    }
    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    f.reply(f.requests.at(-1), { code: 200, data: resultFor(first) });
    assert.equal(f.state.result.affectedRows, 0);
    assert.equal(f.successes(), 1);

    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    // 辅助显示列贡献到总数，主字段的可见明细可以是零行。
    f.reply(f.requests.at(-1), { code: 200, data: { ...resultFor(first), affectedRows: 2 } });
    assert.equal(f.state.result.affectedRows, 2);
    assert.equal(f.successes(), 2);
  });

  test(`${name} 回填请求未发出时释放按钮并可重新确认`, () => {
    const f = fixture(source);
    f.select(first);
    f.setStartAvailable(false);
    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    assert.equal(f.state.backfilling, false);
    assert.equal(f.successes(), 0);

    f.setStartAvailable(true);
    f.state.confirmBackfill();
    f.confirm(f.modals.at(-1));
    assert.equal(f.requests.length, 2);
    f.reply(f.requests.at(-1), { code: 200, data: resultFor(first, 2) });
    assert.equal(f.state.result.affectedRows, 2);
    assert.equal(f.successes(), 1);
  });
}

test('维护列表收到非数组数据时保留上次可用候选，也允许重新读取', () => {
  const f = fixture(platform);
  f.load();
  f.reply(f.requests.at(-1), { code: 200, data: { tables: [] } });
  assert.equal(f.state.tablesLoaded, false);
  assert.match(f.errors.at(-1), /配置表列表/);

  f.state.loadTables();
  f.reply(f.requests.at(-1), { code: 200, data: [{ id: first }] });
  f.select(first);
  f.state.loadTables();
  f.reply(f.requests.at(-1), { code: 200, data: null });
  assert.equal(f.state.tableList[0].id, first);
  assert.equal(f.state.configTableId, first);
});

test('旧书签保留原菜单参数，原菜单页签直接进入工作台', () => {
  const f = fixture(platform), redirects = [];
  execute(pageScript(oldRoute), { uni: { redirectTo: task => redirects.push(task.url) } })
    .onLoad({ tab: 'menus', menuId: first, keyword: '甲 & 乙' });
  assert.deepEqual(redirects, ['/pages/main/system_maintenance?tab=menus&menuId=' + first + '&keyword=%E7%94%B2%20%26%20%E4%B9%99']);
  f.load({ tab: 'menus', menuId: first });
  assert.deepEqual(f.redirects, ['/pages/custom/menu_workbench']);
  assert.equal(f.requests.length, 0);
});

test('原平台数据维护不使用旧字典列表或过期登录确认', () => {
  const f = fixture(platform);
  f.load();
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

test('拒绝回填时保留原页面提示，清除上一字典并使旧确认失效', () => {
  const f = fixture(platform);
  f.load();
  f.reply(f.requests.at(-1), { code: 200, data: [{ id: first }] });
  f.select(first);
  f.state.confirmBackfill();
  f.state.loadTables();
  f.reply(f.requests.at(-1), { code: 500, msg: '无权执行此操作。' });
  assert.equal(f.state.backfillUnavailable, true);
  assert.equal(f.state.configTableId, '');
  assert.equal(f.state.tableList.length, 0);
  f.confirm(f.modals[0]);
  assert.equal(f.requests.length, 2);
  assert.match(platform, /v-if="backfillUnavailable"[^>]*>当前账号没有联接字段回填权限/);
});

test('原配置重载按钮保持一次异步提交，只显示当前会话的受理结果', () => {
  const requests = [], storage = { loginStateId: '当前' };
  const options = execute(pageScript(reload), {
    uni: { getStorageSync: key => storage[key] }, yzp: { request: request => requests.push(request) }
  });
  const state = options.data(), click = () => options.methods.reload.call(state);
  click();
  click();
  assert.equal(requests.length, 1);
  const first = requests[0];
  assert.equal(first.method, 'POST');
  assert.equal(first.url, '/admin/sys/system_maintenance/project_config/reload');
  assert.equal(first.data, undefined);
  first.success({ code: 200, data: { taskId: '123' } });
  first.complete();
  assert.equal(state.message, '已提交项目配置加载任务');
  click();
  storage.loginStateId = '新登录';
  assert.equal(requests[1].isCurrent(), false);
  requests[1].complete();
  assert.equal(state.message, '');
});
