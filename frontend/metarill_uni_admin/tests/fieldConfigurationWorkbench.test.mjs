import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

const read = path => readFile(new URL(path, import.meta.url), 'utf8');
async function module(path) {
	return import('data:text/javascript;base64,' + Buffer.from(await read(path)).toString('base64'));
}
const requests = await module('../common/metadataWorkbenchPayload.js');
const menus = await module('../common/menuWorkbench.js');
const table = '9007199254743011';
const otherTable = '9007199254743012';
const field = { id: '9007199254743015', name: '标识', columnName: 'id' };
const target = { targetColumnId: '9007199254743013', name: '客户名称', joinColumnName: 'buyer_name' };
const group = { sourceColumnId: '9007199254743014', sourceName: '客户', fields: [target] };
const candidate = { configTableId: table, groups: [group] };
const preview = { valid: true, rows: [{ rowNumber: 1, columnName: 'name', errors: [] }] };
const createdFieldId = '9007199254743016';
const joinReceipt = { createdCount: 1, createdColumns: [{ id: createdFieldId, configTableId: table, columnName: 'buyer_name' }] };
const batchReceipt = { savedCount: 1, columnIds: [createdFieldId] };

/** 实际组件方法配合可控的请求、确认与存储，分别验证页面侧及传输侧的时效检查。 */
async function mount(name) {
	const source = await read('../pages/custom/' + name + '.vue');
	const calls = [], dialogs = [], errors = [], toasts = [], returns = [];
	const storage = { loginStateId: '会话甲', userInfo: { id: '账号甲' }, sysParams: { yzProjectId: '项目甲', deviceId: '设备甲' } };
	let send = true;
	const context = vm.createContext({
		...requests, ...menus,
		uni: {
			getStorageSync: key => storage[key], showModal: modal => dialogs.push(modal), navigateBack: () => returns.push(true),
			showToast: toast => toasts.push(toast), pageScrollTo() {}
		},
		yzp: {
			request(options) {
				if (!send) return;
				const task = { aborted: false, abort() { this.aborted = true; options.complete?.(); } };
				calls.push({ ...options, task });
				return task;
			},
			showErrorModal: message => errors.push(message), showSuccessToast: () => toasts.push('已保存')
		}
	});
	vm.runInContext(source.match(/<script>([\s\S]*?)<\/script>/)[1]
		.replace(/^\s*import .*$/gm, '').replace('export default', 'globalThis.definition ='), context);
	const definition = context.definition;
	const page = { ...definition.data(), ...definition.methods, $nextTick: callback => callback() };
	for (const [key, get] of Object.entries(definition.computed)) Object.defineProperty(page, key, { get: get.bind(page) });
	return {
		page, calls, dialogs, storage, errors, toasts, returns,
		open: id => definition.onLoad.call(page, { config_table_id: id || table }),
		close: () => definition.onUnload?.call(page), disableTransport: () => { send = false; }
	};
}

function respond(call, data, code = 200) {
	const response = { code, data };
	call.success(response);
	call.complete?.(response);
}

test('联接候选只能使用当前项目和本表，错误来源不能进入勾选区', async () => {
	const f = await mount('add_join_columns');
	f.open();
	f.storage.sysParams.yzProjectId = '项目乙';
	respond(f.calls[0], candidate);
	assert.equal(f.page.groups.length, 0);
	assert.equal(f.calls[0].isCurrent(), false);
	f.open(otherTable);
	respond(f.calls[1], candidate);
	assert.equal(f.page.groups.length, 0);
	assert.match(f.errors.at(-1), /与当前配置表不一致/);
	f.page.loadCandidates();
	respond(f.calls[2], { ...candidate, configTableId: otherTable });
	assert.equal(f.page.groups.length, 1);
});

test('联接确认不能跨项目、沿用改变的勾选或重复提交', async () => {
	const f = await mount('add_join_columns');
	f.open();
	respond(f.calls[0], candidate);
	f.page.toggleField(group, target);
	f.page.save();
	f.page.save();
	assert.equal(f.dialogs.length, 1);
	f.page.toggleField(group, target);
	f.dialogs[0].success({ confirm: true });
	assert.equal(f.calls.length, 1);
	f.page.toggleField(group, target);
	f.page.save();
	f.storage.sysParams.yzProjectId = '项目乙';
	f.dialogs[1].success({ confirm: true });
	assert.equal(f.calls.length, 1);

	f.open();
	respond(f.calls[1], candidate);
	f.page.toggleGroup(group);
	f.page.save();
	f.dialogs[2].success({ confirm: true });
	f.dialogs[2].success({ confirm: true });
	assert.equal(f.calls.length, 3);
	assert.equal(f.calls[2].data.configTableId, table);
	assert.deepEqual(JSON.parse(JSON.stringify(f.calls[2].data.selections)), [
		{ sourceColumnId: group.sourceColumnId, targetColumnId: target.targetColumnId }
	]);
	respond(f.calls[2], joinReceipt);
	assert.equal(f.returns.length, 1);
	assert.equal(f.toasts.length, 1);
});

test('联接页卸载取消读取而保留已发保存，迟到成功不能返回别的页面', async () => {
	const reading = await mount('add_join_columns');
	reading.open();
	reading.close();
	assert.equal(reading.calls[0].task.aborted, true);
	respond(reading.calls[0], candidate);
	assert.equal(reading.page.groups.length, 0);

	const f = await mount('add_join_columns');
	f.open();
	respond(f.calls[0], candidate);
	f.page.toggleField(group, target);
	f.page.save();
	f.dialogs[0].success({ confirm: true });
	f.close();
	assert.equal(f.calls[1].task.aborted, false);
	respond(f.calls[1], joinReceipt);
	assert.deepEqual([...f.returns, ...f.toasts], []);
});

test('批量字段切项目后旧列表、预检和引用都不得更新原视图', async () => {
	const f = await mount('batch_create_columns');
	f.open();
	f.page.onInput({ detail: { value: '名称 name' } });
	f.page.previewFields();
	f.page.loadReferences(field);
	f.storage.sysParams.yzProjectId = '项目乙';
	respond(f.calls[0], [field]);
	respond(f.calls[1], preview);
	respond(f.calls[2], { pages: [{ pageId: '旧页面' }] });
	assert.equal(f.page.columns.length, 0);
	assert.equal(f.page.preview, null);
	assert.equal(f.page.references, null);
	assert.equal(f.page.previewing, false);
	assert.equal(f.page.referencesLoading, false);
	assert.equal(f.calls[0].isCurrent(), false);
});

test('已经通过的批量预检不能在新设备上保存，输入原文仍保留', async () => {
	const f = await mount('batch_create_columns');
	f.open();
	respond(f.calls[0], [field]);
	f.page.onInput({ detail: { value: '名称 name' } });
	f.page.previewFields();
	respond(f.calls[1], preview);
	assert.equal(f.page.canSave, true);
	f.storage.sysParams.deviceId = '设备乙';
	f.page.save();
	assert.equal(f.calls.length, 2);
	assert.equal(f.page.previewFresh, false);
	assert.equal(f.page.value, '名称 name');
	assert.match(f.page.error, /项目上下文已变化/);
});

test('离开批量字段页后旧保存不取消落库请求，重开时不更新新表或触发查询', async () => {
	const f = await mount('batch_create_columns');
	f.open();
	respond(f.calls[0], [field]);
	f.page.onInput({ detail: { value: '名称 name' } });
	f.page.previewFields();
	respond(f.calls[1], preview);
	f.page.save();
	const save = f.calls[2];
	assert.equal(save.data.config_table_id, table);
	assert.equal(save.data.content, '名称 name');
	f.close();
	assert.equal(save.task.aborted, false);
	f.open(otherTable);
	respond(f.calls[3], [{ ...field, name: '新表字段' }]);
	respond(save, batchReceipt);
	assert.equal(f.calls.length, 4);
	assert.equal(f.page.savedResult, null);
	assert.equal(f.page.saving, false);
	assert.equal(f.page.columns[0].name, '新表字段');
});

test('批量字段请求未发出时能够结束预检，重新读取再保存可回显当前结果', async () => {
	const blocked = await mount('batch_create_columns');
	blocked.open();
	respond(blocked.calls[0], [field]);
	blocked.page.onInput({ detail: { value: '名称 name' } });
	blocked.disableTransport();
	blocked.page.previewFields();
	assert.equal(blocked.page.previewing, false);
	assert.equal(blocked.page.value, '名称 name');
	assert.match(blocked.page.error, /无法完成字段检查/);

	const f = await mount('batch_create_columns');
	f.open();
	respond(f.calls[0], [field]);
	f.page.onInput({ detail: { value: '名称 name' } });
	f.page.previewFields();
	respond(f.calls[1], preview);
	f.page.save();
	f.page.save();
	assert.equal(f.calls.length, 3);
	respond(f.calls[2], batchReceipt);
	assert.equal(f.page.savedResult.savedCount, 1);
	assert.equal(f.calls[3].data.config_table_id, table);
	assert.equal(f.page.canSave, false);
});

test('联接保存只在确认创建了当前表的所选字段后关闭页面', async () => {
	const expected = joinReceipt.createdColumns[0];
	for (const data of [null, { createdCount: 1, createdColumns: [] },
		{ createdCount: 1, createdColumns: [{ ...expected, configTableId: otherTable }] },
		{ createdCount: 1, createdColumns: [{ ...expected, columnName: 'buyer_alias' }] }]) {
		const f = await mount('add_join_columns');
		f.open();
		respond(f.calls[0], candidate);
		f.page.toggleField(group, target);
		f.page.save();
		f.dialogs[0].success({ confirm: true });
		respond(f.calls[1], data);
		assert.deepEqual([...f.returns, ...f.toasts], []);
		assert.equal(f.page.selectedCount, 1);
		assert.equal(f.page.saving, false);
		assert.match(f.errors.at(-1), /保存结果未确认/);
	}
});

test('联接保存只收到收尾时保留勾选并提示核对', async () => {
	const f = await mount('add_join_columns');
	f.open();
	respond(f.calls[0], candidate);
	f.page.toggleField(group, target);
	f.page.save();
	f.dialogs[0].success({ confirm: true });
	f.calls[1].complete();
	assert.equal(f.page.saving, false);
	assert.equal(f.page.selectedCount, 1);
	assert.deepEqual([...f.returns, ...f.toasts], []);
	assert.match(f.errors.at(-1), /保存结果未确认/);
});

test('批量建字段收到零行或不完整标识时保留输入并废弃原预检', async () => {
	for (const data of [{ savedCount: 0, columnIds: [] }, { savedCount: 1, columnIds: [] },
		{ savedCount: 1, columnIds: [9007199254743016] }, { savedCount: 1, columnIds: ['9223372036854775808'] }]) {
		const f = await mount('batch_create_columns');
		f.open();
		respond(f.calls[0], [field]);
		f.page.onInput({ detail: { value: '名称 name' } });
		f.page.previewFields();
		respond(f.calls[1], preview);
		f.page.save();
		respond(f.calls[2], data);
		assert.equal(f.calls.length, 3);
		assert.equal(f.page.savedResult, null);
		assert.equal(f.page.value, '名称 name');
		assert.equal(f.page.saving, false);
		assert.equal(f.page.canSave, false);
		assert.match(f.page.error, /保存结果未确认/);
	}
});
