import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const source = await readFile(new URL('../pages/custom/bank_transaction_import.vue', import.meta.url), 'utf8');
const helper = await readFile(new URL('../common/yzp_runtime/pageWritePayload.js', import.meta.url), 'utf8');
const { captureOriginalDetailContext, resetOriginalDetailRequests } = await import('data:text/javascript;base64,' + Buffer.from(helper).toString('base64'));
const file = name => ({ name, size: 1024 });
const receipt = (files, options = {}) => ({
  files: files.map(file => ({ fileName: file.name, account: {}, count: 1 })),
  totalCount: files.length, newCount: files.length, duplicateCount: 0, debit: 11, credit: 12,
  errors: [], warnings: [], imported: false, ...options
});
const flush = () => new Promise(resolve => setImmediate(resolve));

/** 执行原 Vue 页面脚本，通过浏览器文件输入、确认框及 multipart 传输替身检查原入口。 */
function fixture() {
  const activity = [];
  const requests = [], modals = [], events = new Map();
  const storage = { loginStateId: '甲', sysParams: { yzProjectId: '101', yzManagerDevicesId: '1' } };
  let input;
  const globals = {
    getApp: () => ({ globalData: { environment: { base_url: '/api' } } }),
    uni: {
      getStorageSync: key => storage[key], showModal: modal => modals.push(modal),
      $on: (event, callback) => events.set(event, callback),
      $off: (event, callback) => { if (events.get(event) === callback) events.delete(event); }
    },
    document: {
      body: { appendChild: element => { input = element; } },
      createElement: () => ({ style: {}, addEventListener() {}, click() {}, remove() {} })
    },
    FormData: class {
      entries = [];
      append(...entry) { this.entries.push(entry); }
    },
    fetch: (url, options) => new Promise(resolve => requests.push({ url, options, resolve }))
  };
  const script = source.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/\/\/ #ifndef H5[\s\S]*?\/\/ #endif/g, '');
  const page = vm.runInNewContext(script.replace('export default', 'const options =') + '\noptions', globals);
  const getIdentity = () => JSON.stringify([storage.loginStateId, storage.sysParams]);
  const state = { ...page.data(), $yzp: {
    captureOriginalDetailContext: page => captureOriginalDetailContext(page, getIdentity),
    resetOriginalDetailRequests, goLoginWithRedirect: () => activity.push('goLogin')
  } };
  for (const [name, method] of Object.entries(page.methods)) state[name] = method.bind(state);
  page.created?.call(state);
  const choose = files => { state.chooseFiles(); input.files = files; return input.onchange(); };
  const reply = async (request, payload) => {
    request.resolve({ ok: true, json: async () => payload });
    await flush();
  };
  return { state, storage, requests, modals, events, activity, choose, reply, unload: () => page.onUnload?.call(state) };
}

test('旧文件确认不提交新文件，新确认只上传已预览的原始文件一次', async () => {
  const f = fixture();
  const older = [file('同名.xlsx')];
  const current = [file('同名.xlsx'), file('另一份.xlsx')];
  f.choose(older);
  await f.reply(f.requests[0], { code: 200, data: receipt(older) });
  f.state.confirmImport();
  f.choose(current);
  await f.reply(f.requests[1], { code: 200, data: receipt(current) });
  f.state.confirmImport();
  f.modals[0].success({ confirm: true });
  assert.equal(f.requests.length, 2);
  f.modals[1].success({ confirm: true });
  assert.equal(f.requests.length, 3);
  assert.match(f.requests[2].url, /\/import$/);
  assert.equal(f.requests[2].options.headers.loginStateId, '甲');
  assert.deepEqual(f.requests[2].options.body.entries, current.map(file => ['files', file, file.name]));
  await f.reply(f.requests[2], { code: 200, data: receipt(current, { imported: true }) });
  f.modals[1].success({ confirm: true });
  assert.equal(f.requests.length, 3);
  assert.equal(f.state.result.imported, true);
});

test('打开确认后存储中的会话或项目变化，旧确认不上传', async () => {
  for (const switchScope of [f => { f.storage.loginStateId = '乙'; }, f => { f.storage.sysParams.yzProjectId = '102'; }]) {
    const f = fixture(), files = [file('预览.xlsx')];
    f.choose(files);
    await f.reply(f.requests[0], { code: 200, data: receipt(files) });
    f.state.confirmImport();
    switchScope(f);
    f.modals[0].success({ confirm: true });
    assert.equal(f.requests.length, 1);
    assert.equal(f.state.result, null);
  }
});

test('退出账号时清除原预览，迟到回执不能覆盖新会话的文件和成功结果', async () => {
  const f = fixture(), first = [file('旧账号.xlsx')], current = [file('新账号.xlsx')];
  f.choose(first);
  f.storage.loginStateId = '乙';
  f.events.get('onLoginLoadTop')?.();
  assert.equal(f.state.busy, false);
  f.choose(current);
  await f.reply(f.requests[0], { code: 200, data: receipt(first) });
  assert.equal(f.state.busy, true);
  assert.equal(f.state.result, null);
  await f.reply(f.requests[1], { code: 200, data: receipt(current) });
  assert.equal(f.state.result.files[0].fileName, current[0].name);
  f.state.confirmImport();
  f.unload();
  f.modals[0].success({ confirm: true });
  assert.equal(f.requests.length, 2);
  assert.equal(f.events.size, 0);
});

test('重新校验使原确认失效，确认失败仍显示原错误明细', async () => {
  const f = fixture(), files = [file('原文件.xlsx')];
  f.choose(files);
  await f.reply(f.requests[0], { code: 200, data: receipt(files) });
  f.state.confirmImport();
  f.state.preview();
  await f.reply(f.requests[1], { code: 200, data: receipt(files, { newCount: 0, duplicateCount: 1 }) });
  f.modals[0].success({ confirm: true });
  assert.equal(f.requests.length, 2);
  f.state.confirmImport();
  assert.equal(f.modals.length, 2);
  f.modals[1].success({ confirm: true });
  assert.equal(f.requests.length, 3);
  await f.reply(f.requests[2], { code: 500, msg: '导入校验失败，请检查错误明细',
    data: receipt(files, { errors: ['原文件.xlsx：第 3 行缺少金额'] }) });
  assert.equal(f.state.result.imported, false);
  assert.equal(f.state.result.errors[0], '原文件.xlsx：第 3 行缺少金额');
  assert.equal(f.state.error, '导入校验失败，请检查错误明细');
});

test('失败的预览和未经确认的导入回执都不能开放重复提交，原重新校验可用', async () => {
  const f = fixture(), files = [file('待核对.xlsx')];
  f.choose(files);
  await f.reply(f.requests[0], { code: 200, data: { files: receipt(files).files } });
  f.state.confirmImport();
  assert.equal(f.modals.length, 0);
  assert.equal(f.state.result, null);
  assert.match(f.state.error, /预览结果不完整/);

  f.state.preview();
  await f.reply(f.requests[1], { code: 200, data: receipt(files) });
  f.state.confirmImport();
  f.state.confirmImport();
  assert.equal(f.modals.length, 1);
  f.modals[0].success({ confirm: true });
  await f.reply(f.requests[2], { code: 200, data: receipt(files) });
  assert.match(f.state.error, /导入结果未确认/);
  f.state.confirmImport();
  assert.equal(f.modals.length, 1);

  f.state.preview();
  await f.reply(f.requests[3], { code: 200, data: receipt(files, { newCount: 0, duplicateCount: 1 }) });
  f.state.confirmImport();
  assert.match(f.modals[1].content, /将导入 0 笔/);
  f.modals[1].success({ confirm: false });
  f.state.confirmImport();
  assert.equal(f.modals.length, 3);
  assert.equal(f.requests.length, 4);
});
