import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

const helperSource = await readFile(new URL('../common/pageDetailLayoutWorkbench.js', import.meta.url), 'utf8');
const pageSource = await readFile(new URL('../pages/custom/page_detail_layout.vue', import.meta.url), 'utf8');
const helper = await import('data:text/javascript;base64,' + Buffer.from(helperSource).toString('base64'));
async function readHelper(path) {
	const source = await readFile(new URL(path, import.meta.url), 'utf8');
	return import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
}
const requests = await readHelper('../common/metadataWorkbenchPayload.js');
const menus = await readHelper('../common/menuWorkbench.js');

/** 快照故意交错归属及隐藏字段，用于验证分组不会改变字段顺序。 */
function snapshot(revision = '版本一') {
	return { pageId: '页面甲', pageName: '订单', revision,
		detailLayout: { version: 1, mode: 'tabs', groups: [{ key: 'group_a', name: '基础' }, { key: 'group_b', name: '扩展' }] },
		fields: [
			{ pageColumnId: '字段甲', columnId: '列甲', columnName: 'a', name: '甲', isInEdit: 1, detailGroupKey: 'group_b' },
			{ pageColumnId: '字段乙', columnId: '列乙', columnName: 'b', name: '乙', isInEdit: '1', detailGroupKey: '' },
			{ pageColumnId: '字段丙', columnId: '列丙', columnName: 'c', name: '丙', isInEdit: 0, detailGroupKey: 'group_a' },
			{ pageColumnId: '字段丁', columnId: '列丁', columnName: 'd', name: '丁', isInEdit: 1, detailGroupKey: 'group_b' }
		] };
}

/** 用真实页面方法和计算属性模拟网络回调，只替换宿主组件与请求。 */
function fixture() {
	const calls = [], dialogs = [];
	const storage = { loginStateId: '会话甲', userInfo: { id: '账号甲' }, sysParams: { yzProjectId: '项目甲', deviceId: '设备甲' } };
	let backed = 0;
	const context = vm.createContext({ ...requests, ...menus, uni: { showModal: options => dialogs.push(options), getStorageSync: key => storage[key] },
		yzp: { request: options => {
			const task = { aborted: false, abort() { this.aborted = true; options.complete(); } };
			calls.push({ ...options, task });
			return task;
		}, back: () => backed++ } });
	vm.runInContext(helperSource.replace(/export /g, ''), context);
	vm.runInContext(pageSource.match(/<script>([\s\S]*?)<\/script>/)[1].replace(/^import .*$/gm, '').replace('export default', 'globalThis.definition ='), context);
	const definition = context.definition, page = definition.data();
	Object.entries(definition.methods).forEach(([name, method]) => { page[name] = method.bind(page); });
	Object.entries(definition.computed).forEach(([name, getter]) => { Object.defineProperty(page, name, { get: getter.bind(page) }); });
	const respond = (index, response) => { if (calls[index].isCurrent()) calls[index].success(response); calls[index].complete(); };
	return { page, calls, dialogs, storage, respond, load: options => definition.onLoad.call(page, options), unload: () => definition.onUnload.call(page), backed: () => backed };
}

test('新增或未知归属默认常显，预览过滤不展示字段并保持原有顺序', () => {
	const value = snapshot(); value.fields.push({ pageColumnId: '字段戊', isInEdit: 1, detailGroupKey: '已删除标签' });
	const draft = helper.detailLayoutDraft(value);
	assert.equal(draft.fields[4].detailGroupKey, '');
	assert.deepEqual(helper.detailLayoutPreview(draft).common.map(field => field.pageColumnId), ['字段乙', '字段戊']);
	assert.deepEqual(helper.detailLayoutPreview(draft).groups[1].fields.map(field => field.pageColumnId), ['字段甲', '字段丁']);
	assert.deepEqual(helper.detailLayoutPreview(draft).groups[0].fields, []);
	assert.equal(value.fields[4].detailGroupKey, '已删除标签');
});

test('停用保留定义和归属，再启用恢复分组；删除标签字段回常显', () => {
	const draft = helper.detailLayoutDraft(snapshot());
	draft.detailLayout.mode = 'none';
	assert.deepEqual(helper.detailLayoutPreview(draft).common.map(field => field.pageColumnId), ['字段甲', '字段乙', '字段丁']);
	assert.equal(draft.fields[0].detailGroupKey, 'group_b');
	draft.detailLayout.mode = 'tabs';
	helper.removeDetailGroup(draft, 'group_b');
	assert.deepEqual(draft.fields.map(field => field.pageColumnId), ['字段甲', '字段乙', '字段丙', '字段丁']);
	assert.equal(draft.fields[0].detailGroupKey, '');
	assert.equal(draft.fields[3].detailGroupKey, '');
});

test('批量分配不重排，保存只包含布局与页面字段归属，名称校验生效', () => {
	const draft = helper.detailLayoutDraft(snapshot());
	helper.assignDetailFields(draft, ['字段甲', '字段丙'], 'group_a');
	helper.assignDetailFields(draft, ['字段丁'], '不存在');
	const payload = helper.detailLayoutPayload('页面甲', '版本一', draft);
	assert.deepEqual(payload.fields, [
		{ pageColumnId: '字段甲', detailGroupKey: 'group_a' }, { pageColumnId: '字段乙', detailGroupKey: '' },
		{ pageColumnId: '字段丙', detailGroupKey: 'group_a' }, { pageColumnId: '字段丁', detailGroupKey: 'group_b' }
	]);
	assert.equal(helper.detailLayoutIssue(draft), '');
	draft.detailLayout.groups[0].name = ' 扩展 ';
	assert.match(helper.detailLayoutIssue(draft), /重复/);
	draft.detailLayout.groups[0].name = ' ';
	assert.match(helper.detailLayoutIssue(draft), /填写/);
	draft.detailLayout.groups[0].name = '字'.repeat(101);
	assert.match(helper.detailLayoutIssue(draft), /100/);
	assert.match(helper.createDetailGroupKey(draft.detailLayout.groups), /^[A-Za-z][A-Za-z0-9_-]{0,63}$/);
});

test('页面拒绝缺失标识与不支持版本，加载失败不覆盖已有草稿', () => {
	const f = fixture(); f.load({}); assert.equal(f.calls.length, 0); assert.match(f.page.error, /缺少/);
	f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '草稿名';
	f.page.confirmRefresh(); assert.equal(f.dialogs.length, 1); f.dialogs[0].success({ confirm: true });
	f.respond(1, { code: 200, data: { ...snapshot(), detailLayout: { version: 2, mode: 'tabs', groups: [] } } });
	assert.equal(f.page.draft.detailLayout.groups[0].name, '草稿名');
	assert.match(f.page.error, /暂不支持/);
});

test('版本冲突保留草稿并阻止重复保存，显式刷新确认后使用最新版本', () => {
	const f = fixture(); f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '草稿名'; f.page.save();
	assert.equal(f.calls[1].data.revision, '版本一');
	f.respond(1, { code: 500, msg: '布局已变化，请刷新后重试' });
	assert.equal(f.page.draft.detailLayout.groups[0].name, '草稿名');
	assert.equal(f.page.conflicted, true); assert.match(f.page.error, /草稿已保留/);
	f.page.save(); assert.equal(f.calls.length, 2);
	f.page.confirmRefresh(); f.dialogs[0].success({ confirm: true }); f.respond(2, { code: 200, data: snapshot('版本二') });
	assert.equal(f.page.revision, '版本二'); assert.equal(f.page.conflicted, false); assert.equal(f.page.dirty, false);
});

test('普通失败保留草稿；成功采用新快照并提示重新生成，不触发生成请求', () => {
	const f = fixture(); f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '新名称'; f.page.save();
	f.respond(1, { code: 500, msg: '没有权限' });
	assert.equal(f.page.dirty, true); assert.equal(f.page.conflicted, false);
	f.page.save(); const saved = snapshot('版本二'); saved.detailLayout.groups[0].name = '新名称';
	f.respond(2, { code: 200, data: saved });
	assert.equal(f.page.dirty, false); assert.equal(f.page.revision, '版本二'); assert.match(f.page.savedMessage, /重新生成/);
	assert.deepEqual(f.calls.map(call => call.url), ['/admin/custom/page_detail_layout/snapshot', '/admin/custom/page_detail_layout/save', '/admin/custom/page_detail_layout/save']);
});

test('网络结果不明需刷新核对，卸载后的迟到回调不写入页面', () => {
	const f = fixture(); f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '新名称'; f.page.save(); f.calls[1].fail(); f.calls[1].complete();
	assert.equal(f.page.conflicted, true); assert.equal(f.page.dirty, true);
	f.page.confirmRefresh(); f.dialogs[0].success({ confirm: true }); f.unload();
	f.respond(2, { code: 200, data: snapshot('迟到版本') });
	assert.equal(f.page.revision, '版本一'); assert.equal(f.page.draft.detailLayout.groups[0].name, '新名称');
});

test('项目已切换的初始读取不会载入旧布局，重新打开只载入本次页面', () => {
	const f = fixture();
	f.load({ pageId: '页面甲' });
	f.storage.sysParams.yzProjectId = '项目乙';
	assert.equal(f.calls[0].isCurrent(), false);
	f.calls[0].success({ code: 200, data: snapshot() });
	f.calls[0].complete();
	assert.equal(f.page.ready, false);
	assert.equal(f.page.revision, '');
	assert.equal(f.page.loading, false);
	f.load({ pageId: '页面乙' });
	f.respond(1, { code: 200, data: { ...snapshot('版本乙'), pageId: '页面乙' } });
	assert.equal(f.page.revision, '版本乙');
});

test('旧账号草稿在切换后禁止提交，即使服务端快照版本未改变', () => {
	const f = fixture();
	f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '旧账号草稿';
	f.storage.loginStateId = '会话乙';
	f.page.save();
	assert.equal(f.calls.length, 1);
	assert.match(f.page.error, /项目上下文已变化/);
	assert.equal(f.page.dirty, true);
});

for (const phase of ['success', 'fail']) {
	test('切换设备后忽略旧保存的' + (phase === 'success' ? '成功' : '失败') + '回执', () => {
		const f = fixture();
		f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
		f.page.draft.detailLayout.groups[0].name = '保留草稿';
		f.page.save();
		f.storage.sysParams.deviceId = '设备乙';
		assert.equal(f.calls[1].isCurrent(), false);
		f.calls[1][phase]({ code: 200, data: snapshot('迟到的版本') });
		f.calls[1].complete();
		assert.equal(f.page.saving, false);
		assert.equal(f.page.revision, '版本一');
		assert.equal(f.page.draft.detailLayout.groups[0].name, '保留草稿');
		assert.equal(f.page.savedMessage, '');
		assert.equal(f.page.conflicted, false);
	});
}

test('切换登录后旧刷新、删除和返回确认关闭，用户可重新确认离开', () => {
	const f = fixture();
	f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	const group = f.page.draft.detailLayout.groups[0];
	group.name = '原草稿标签';
	f.page.confirmRefresh();
	f.page.confirmRemove(group);
	f.page.back();
	assert.equal(f.dialogs.length, 3);
	f.storage.userInfo.id = '账号乙';
	f.dialogs.slice().forEach(dialog => dialog.success({ confirm: true }));
	assert.equal(f.calls.length, 1);
	assert.equal(f.page.draft.detailLayout.groups.length, 2);
	assert.equal(f.backed(), 0);
	f.page.back();
	f.dialogs[3].success({ confirm: true });
	assert.equal(f.backed(), 1);
});

test('已刷新草稿不会响应旧删除确认中的同名标签', () => {
	const f = fixture();
	f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.confirmRemove(f.page.draft.detailLayout.groups[0]);
	f.page.loadSnapshot();
	f.respond(1, { code: 200, data: snapshot('版本二') });
	f.dialogs[0].success({ confirm: true });
	assert.equal(f.page.draft.detailLayout.groups.length, 2);
	assert.equal(f.page.revision, '版本二');
	assert.equal(f.page.dirty, false);
});

test('回执的页面标识不匹配时，不替换当前页草稿或显示保存成功', () => {
	const f = fixture(), foreign = { ...snapshot('别页版本'), pageId: '其他页面' };
	f.load({ pageId: '页面甲' });
	f.respond(0, { code: 200, data: foreign });
	assert.equal(f.page.ready, false);
	assert.match(f.page.error, /返回页面与当前页面不一致/);
	f.page.loadSnapshot();
	f.respond(1, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '当前页草稿';
	f.page.save();
	f.respond(2, { code: 200, data: foreign });
	assert.equal(f.page.draft.detailLayout.groups[0].name, '当前页草稿');
	assert.equal(f.page.revision, '版本一');
	assert.equal(f.page.conflicted, true);
	assert.equal(f.page.savedMessage, '');
	assert.match(f.page.error, /返回页面与当前页面不一致/);
});

test('新快照无法形成保存草稿时，当前版本和编辑内容原子保留', () => {
	const f = fixture();
	f.load({ pageId: '页面甲' }); f.respond(0, { code: 200, data: snapshot() });
	f.page.draft.detailLayout.groups[0].name = '当前页草稿';
	f.page.loadSnapshot();
	const invalid = snapshot('无效版本');
	invalid.detailLayout.groups[0].name = null;
	f.respond(1, { code: 200, data: invalid });
	assert.equal(f.page.revision, '版本一');
	assert.equal(f.page.draft.detailLayout.groups[0].name, '当前页草稿');
	assert.equal(f.page.dirty, true);
});
