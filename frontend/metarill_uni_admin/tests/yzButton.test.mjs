import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

const componentUrl = new URL('../components/yz-button/yz-button.vue', import.meta.url);

/** 执行真实组件方法和计算属性，不在测试里重写颜色、图标或事件规则。 */
async function buttonHarness(props = {}) {
	const source = await readFile(componentUrl, 'utf8');
	const context = {};
	vm.runInNewContext(source.match(/<script>([\s\S]*?)<\/script>/)[1]
		.replace('export default', 'globalThis.component ='), context);
	const component = context.component;
	const events = [];
	const button = Object.fromEntries(Object.entries(component.props).map(([key, definition]) => [key, definition.default]));
	Object.assign(button, props, { $emit: (name, event) => events.push({ name, event }) });
	for (const [key, getter] of Object.entries(component.computed)) {
		Object.defineProperty(button, key, { get: () => getter.call(button) });
	}
	button.handleClick = component.methods.handleClick.bind(button);
	return { button, events };
}

test('H5 普通按钮原生支持键盘且不会误提交表单', async () => {
	for (const [nativeType, expected] of [['', 'button'], ['submit', 'submit'], ['reset', 'reset'], ['button', 'button'], ['invalid', 'button']]) {
		const { button } = await buttonHarness({ nativeType });
		assert.equal(button.nativeButtonType, expected);
	}
	const source = await readFile(componentUrl, 'utf8');
	assert.match(source, /<!-- #ifdef H5 -->\s*<!--[^]*?-->\s*<component :is="'button'"[\s\S]*?:type="nativeButtonType" :disabled="isDisabled"/);
	assert.match(source, /&:focus-visible\s*{/);
});

test('普通按钮转发原点击事件，禁用及运行时切换禁用后均不触发', async () => {
	const { button, events } = await buttonHarness();
	const event = { stopPropagation() {} };
	button.handleClick(event);
	assert.equal(events[0].name, 'click');
	assert.equal(events[0].event, event);
	button.disabled = true;
	button.handleClick(event);
	assert.equal(events.length, 1);
	button.disabled = false;
	button.handleClick(event);
	assert.equal(events.length, 2);
	const disabled = await buttonHarness({ disabled: true });
	disabled.button.handleClick();
	assert.equal(disabled.events.length, 0);
});

test('加载期间拦截重复点击，结束后恢复并保留刷新图标', async () => {
	const { button, events } = await buttonHarness({ refreshIcon: true });
	assert.equal(button.isDisabled, false);
	button.handleClick({});
	button.loading = true;
	assert.equal(button.isDisabled, true);
	button.handleClick({});
	assert.equal(events.length, 1);
	button.loading = false;
	button.handleClick({});
	assert.equal(events.length, 2);
	assert.equal(button.refreshIcon, true);
	const source = await readFile(componentUrl, 'utf8');
	assert.equal([...source.matchAll(/v-if="refreshIcon" type="refreshempty"/g)].length, 2);
	assert.equal([...source.matchAll(/'yz-button__refresh-icon--spinning': loading/g)].length, 2);
});

test('uni-icons 与完整 Iconfont 类名保持兼容，空图标不占位', async () => {
	for (const icon of [undefined, null, '', '   ']) {
		const { button } = await buttonHarness(icon === undefined ? {} : { icon });
		assert.equal(button.hasIcon, false);
		assert.equal(button.isIconfont, false);
	}
	const uni = await buttonHarness({ icon: 'plusempty' });
	assert.equal(uni.button.hasIcon, true);
	assert.equal(uni.button.isIconfont, false);
	const custom = await buttonHarness({ icon: 'iconfont icon-shuaxin' });
	assert.equal(custom.button.hasIcon, true);
	assert.equal(custom.button.isIconfont, true);
});

test('非 H5 默认颜色跟随类型和禁用状态，显式颜色优先并支持动态恢复', async () => {
	for (const type of ['default', 'primary', 'warn']) {
		const { button } = await buttonHarness({ type });
		assert.equal(button.textColor, type === 'default' ? '#000' : '#fff');
		button.disabled = true;
		assert.equal(button.textColor, type === 'default' ? 'rgba(0, 0, 0, 0.3)' : '#fff');
		button.color = '#1258ab';
		assert.equal(button.textColor, '#1258ab');
		button.disabled = false;
		assert.equal(button.textColor, '#1258ab');
		button.color = '';
		assert.equal(button.textColor, type === 'default' ? '#000' : '#fff');
	}
});

test('H5 暴露原变体属性，默认颜色由主题控制且图标跟随前景色', async () => {
	const source = await readFile(componentUrl, 'utf8');
	assert.match(source, /:data-variant="type"[^\n]*:style="color \? \{ color \} : null"/);
	assert.match(source, /:type="icon" :size="iconSize" color="currentColor"/);
});

test('两种图标尺寸跟随按钮尺寸，保持普通 16 和 mini 13', async () => {
	const { button } = await buttonHarness();
	assert.equal(button.iconSize, 16);
	button.size = 'mini';
	assert.equal(button.iconSize, 13);
});
