import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmdirSync, unlinkSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { planYzpCutover } from './plan-yzp-cutover.mjs';
import { retiredRolePermissionPageId } from './yzp-legacy-menu.mjs';

const key = number => (9007199254740992n + BigInt(number)).toString();
const [project, admin, otherAdmin, root, hiddenRoot, directory, listMenu, secondEntry, customMenu,
  listPage, standardButton, customPage, customButton, inheritedMenu, childPage, selectionPage,
  editor, editorDoc, limited, limitedDoc, oldDoc, otherRoot, otherTable, table] = Array.from({ length: 24 }, (_, index) => key(index));

function document({ menus = [], pages = {}, buttons = [], children } = {}) {
  return JSON.stringify({ schema: 'yzp.permission.v8', version: 1, menuIds: menus,
    pagePermissions: pages, buttonIds: buttons, ...(children ? { childPagePermissions: children } : {}) });
}

function snapshot() {
  return {
    schemaVersion: 1, permissionMode: 'RESOURCE', yzProjectId: project,
    permissionFlags: { supplementalEnabled: true, childPageGrantsEnabled: false, registeredMenuUsesPagePermission: true },
    yzAdminTypes: [{ id: admin, yzProjectId: project }, { id: otherAdmin, yzProjectId: project }],
    configFirstMenus: [
      { id: root, name: '业务目录', yzAdminTypeId: admin, yzProjectId: project, sortNo: '2', iconName: 'home' },
      { id: hiddenRoot, name: '隐藏目录', yzAdminTypeId: admin, isHidden: 1, sortNo: '-3' },
      { id: otherRoot, name: '其他后台目录', yzAdminTypeId: otherAdmin },
    ],
    configSecondMenus: [
      { id: directory, name: '客户分组', configFirstMenuId: root, sortNo: 1 },
      { id: listMenu, name: '客户列表', configFirstMenuId: root, parentConfigSecondMenuId: directory,
        configPageId: listPage, configTableId: table, navigateUrl: `customer-list-${listPage}?mode=active#tab`, isShowCount: 1 },
      { id: secondEntry, name: '同页另一入口', configFirstMenuId: hiddenRoot, configPageId: listPage },
      { id: customMenu, name: '工作台', configFirstMenuId: root, configCustomPageId: customPage, navigateUrl: '/pages/custom/workbench?tab=1' },
      { id: inheritedMenu, name: '子页独立入口', configFirstMenuId: root, configPageId: childPage },
      { id: key(40), name: '已删除菜单', configFirstMenuId: root, deleteNo: '2026-12-07T08:00:01' },
    ],
    configTables: [{ id: table, tableName: 'customer', yzProjectId: project }, { id: otherTable, tableName: 'child_item', yzProjectId: project }],
    configPages: [
      { id: listPage, configFirstMenuId: root, configTableId: table, isUpdate: 1 },
      { id: childPage, configFirstMenuId: root, configTableId: otherTable },
      { id: selectionPage, configFirstMenuId: root, configTableId: table, type: 1 },
    ],
    configCustomPages: [{ id: customPage, configFirstMenuId: root, pagePath: 'pages/custom/workbench', isUpdate: 1 },
      { id: key(41), pagePath: 'pages/custom/unused' }],
    configButtons: [{ id: standardButton, configPageId: listPage }, { id: customButton, configCustomPageId: customPage }],
    configChildren: [{ id: key(42), parentConfigPageId: listPage, childConfigPageId: childPage }],
    yzRoles: [{ id: editor, yzAdminTypeId: admin, isScope: 1 }, { id: limited, yzAdminTypeId: admin }],
    yzRolePermissions: [
      { id: editorDoc, yzRoleId: editor, permissionValues: document({
        menus: [directory], pages: { [listPage]: ['is_update', 'is_query', 'is_query'] }, buttons: [standardButton],
      }) },
      { id: limitedDoc, yzRoleId: limited, permissionValues: document({ menus: [listMenu], pages: { [listPage]: ['is_update'] } }) },
      { id: oldDoc, yzRoleId: limited, configSecondMenuId: customMenu, permissionValues: '["is_all"]' },
      { id: key(43), yzRoleId: limited, permissionValues: '坏墓碑', deleteNo: '2026-12-07T08:00:01' },
    ],
    yzRolePageGrants: [{ yzRoleId: editor,
      permissionValues: document({ pages: { [customPage]: ['is_query', 'is_update'] }, buttons: [customButton] }) }],
  };
}

test('合并两级菜单表并保留三个层级、稳定标识和原路由参数', () => {
  const input = snapshot();
  const original = JSON.stringify(input);
  const result = planYzpCutover(input);
  const menus = new Map(result.configMenus.map(menu => [menu.id, menu]));
  assert.equal(result.readyForApply, false);
  assert.equal(menus.size, 8);
  assert.equal(menus.get(root).sortNo, 2);
  assert.equal(menus.get(root).iconName, 'home');
  assert.equal(menus.get(hiddenRoot).isHidden, 1);
  assert.equal(menus.get(hiddenRoot).sortNo, -3);
  assert.equal(menus.get(directory).parentMenuId, root);
  assert.equal(menus.get(listMenu).parentMenuId, directory);
  assert.equal(menus.get(listMenu).navigateUrl, `/pages/yzp/customer-list-${listPage}?mode=active#tab`);
  assert.equal(menus.get(listMenu).isShowCount, 1);
  assert.equal(menus.get(secondEntry).parentMenuId, hiddenRoot);
  assert.equal(menus.get(customMenu).navigateUrl, '/pages/custom/workbench?tab=1');
  assert.deepEqual(result.pageOwners.find(page => page.id === customPage),
    { id: customPage, kind: 'CUSTOM_PAGE', yzAdminTypeId: admin, isQuery: 1 });
  assert.deepEqual(result.unassignedCustomPageIds, [key(41)]);
  assert.equal(JSON.stringify(input), original);
  assert.deepEqual(planYzpCutover(input), result);
  for (const value of Object.values(input)) if (Array.isArray(value)) value.reverse();
  assert.deepEqual(planYzpCutover(input), result);
});

test('按实际查看权转换同页入口，旧数组和孤立菜单许可均不新增动作', () => {
  const result = planYzpCutover(snapshot());
  assert.deepEqual(result.roleGrants, [
    { roleId: editor, yzAdminTypeId: admin, menuIds: [directory, listMenu, secondEntry, customMenu].sort(),
      pagePermissions: { [listPage]: ['is_query', 'is_update'], [customPage]: ['is_query', 'is_update'] },
      buttonIds: [standardButton, customButton].sort() },
    { roleId: limited, yzAdminTypeId: admin, menuIds: [], pagePermissions: { [listPage]: ['is_update'] }, buttonIds: [] },
  ]);
  assert.deepEqual(result.ignoredLegacyPermissionIds, [oldDoc]);
});

test('从表的旧一级目录搬迁后台归属，保留未归属表及表和页面各自的后台', () => {
  const input = snapshot();
  input.configTables[0].configFirstMenuId = otherRoot;
  input.configTables[1].configFirstMenuId = ' ';
  const result = planYzpCutover(input);
  assert.deepEqual(result.tableOwners, [
    { id: otherTable, yzAdminTypeId: null },
    { id: table, yzAdminTypeId: otherAdmin },
  ]);
  assert.equal(result.pageOwners.find(page => page.id === listPage).yzAdminTypeId, admin);
});

test('只在原宿主启用子页授权时为父级继承保留菜单入口', () => {
  const input = snapshot();
  input.permissionFlags.childPageGrantsEnabled = true;
  input.permissionFlags.supplementalEnabled = false;
  const { roleGrants, pageOwners } = planYzpCutover(input);
  assert.ok(roleGrants[0].menuIds.includes(inheritedMenu));
  assert.ok(!roleGrants[0].menuIds.includes(customMenu));
  assert.deepEqual(roleGrants[0].pagePermissions, { [listPage]: ['is_query', 'is_update'] });
  assert.deepEqual(roleGrants[0].buttonIds, [standardButton]);
  assert.deepEqual(roleGrants[1].menuIds, []);
  assert.equal(pageOwners.find(page => page.id === customPage).isQuery, 0);
});

test('源宿主采用独立菜单时，保留勾选入口且不从页面动作新增标准菜单', () => {
  const input = snapshot();
  input.permissionFlags.registeredMenuUsesPagePermission = false;
  const { roleGrants } = planYzpCutover(input);
  assert.deepEqual(roleGrants[0].menuIds, [directory, customMenu]);
  assert.deepEqual(roleGrants[1].menuIds, [listMenu]);
  assert.deepEqual(roleGrants[1].pagePermissions, { [listPage]: ['is_update'] });
});

test('显式空子页覆盖原直授和父级继承，并保留空规则供写入', () => {
  const input = snapshot();
  input.permissionFlags.childPageGrantsEnabled = true;
  input.yzRolePermissions[0].permissionValues = document({ pages: {
    [listPage]: ['is_query'], [childPage]: ['is_query'],
  } });
  input.yzRolePageGrants[0].permissionValues = document({ children: { [childPage]: [] } });
  const { roleGrants: [role] } = planYzpCutover(input);
  assert.deepEqual(role.pagePermissions[childPage], []);
  assert.ok(!role.menuIds.includes(inheritedMenu));
  assert.deepEqual(role.pageGrantDocuments[childPage],
    { schema: 'metarill.yzp-page.v1', actions: [], childOverride: true });
});

test('显式允许子页查看时补齐原菜单，未启用显式子页功能时忽略该文档', () => {
  const input = snapshot();
  input.permissionFlags.childPageGrantsEnabled = true;
  input.yzRolePermissions[0].permissionValues = document();
  input.yzRolePageGrants[0].permissionValues = document({ children: { [childPage]: ['is_query'] } });
  const enabled = planYzpCutover(input).roleGrants[0];
  assert.ok(enabled.menuIds.includes(inheritedMenu));
  assert.deepEqual(enabled.pageGrantDocuments[childPage],
    { schema: 'metarill.yzp-page.v1', actions: ['is_query'], childOverride: true });
  input.permissionFlags.childPageGrantsEnabled = false;
  const disabled = planYzpCutover(input).roleGrants[0];
  assert.ok(!disabled.menuIds.includes(inheritedMenu));
  assert.equal(disabled.pageGrantDocuments, undefined);
});

test('标准页的补充查看动作保留直接授权，只有主授权参与父级继承及菜单推导', () => {
  const input = snapshot();
  input.permissionFlags.childPageGrantsEnabled = true;
  input.yzRolePermissions[0].permissionValues = document({ pages: { [listPage]: ['is_update'] } });
  input.yzRolePageGrants[0].permissionValues = document({ pages: { [listPage]: ['is_query'] } });
  const { roleGrants: [role] } = planYzpCutover(input);
  assert.ok(role.menuIds.includes(listMenu));
  assert.ok(!role.menuIds.includes(inheritedMenu));
  assert.deepEqual(role.pageGrantDocuments[listPage], {
    schema: 'metarill.yzp-page.v1', actions: ['is_query', 'is_update'], childSourceActions: ['is_update'],
  });
});

const rejected = [
  ['拒绝数值 ID 精度丢失', input => { input.configFirstMenus[0].id = Number(root); }, /字符串标识/],
  ['拒绝两表标识冲突', input => { input.configSecondMenus[0].id = root; }, /共用标识/],
  ['拒绝跨一级目录引用', input => { input.configSecondMenus[1].configFirstMenuId = hiddenRoot; }, /同一一级分组/],
  ['拒绝循环和过深层级', input => { input.configSecondMenus[0].parentConfigSecondMenuId = listMenu; }, /超过 V8 的三级/],
  ['拒绝页面作者归属不一致', input => { input.configPages[0].configFirstMenuId = otherRoot; }, /后台不匹配/],
  ['拒绝配置表引用快照之外的一级目录', input => { input.configTables[0].configFirstMenuId = key(199); }, /表 .* 的一级菜单/],
  ['拒绝旧路由指向其他页面', input => { input.configSecondMenus[1].navigateUrl = 'customer-list-123'; }, /与目标页面不一致/],
  ['拒绝未登记的旧跳转地址', input => { input.configSecondMenus[0].navigateUrl = '/pages/custom/unknown'; }, /只有旧跳转地址/],
  ['拒绝恢复已下线的权限页', input => { input.configPages.at(-1).id = retiredRolePermissionPageId; }, /已下线的旧角色权限页/],
  ['拒绝重复资源授权文档', input => { input.yzRolePermissions[2].configSecondMenuId = null; }, /重复独立授权文档/],
  ['不把旧数组识别成 V8 文档', input => { input.yzRolePermissions[0].permissionValues = '["is_all"]'; }, /协议不支持/],
  ['拒绝跨后台授权', input => { input.yzRoles[0].yzAdminTypeId = otherAdmin; }, /授权跨后台/],
  ['拒绝超出原页有效配置的授权', input => { input.yzRolePermissions[0].permissionValues = document({ pages: { [listPage]: ['is_delete'] } }); }, /未开放或无法转换/],
  ['禁止将选择页变成直接授权页面', input => { input.yzRolePermissions[0].permissionValues = document({ pages: { [selectionPage]: ['is_query'] } }); }, /未开放或无法转换/],
  ['拒绝没有真实父子关系的显式子页授权', input => {
    input.permissionFlags.childPageGrantsEnabled = true;
    input.yzRolePageGrants[0].permissionValues = document({ children: { [listPage]: [] } });
  }, /没有有效父子关系/],
  ['拒绝显式子页文档授予未开放的动作', input => {
    input.permissionFlags.childPageGrantsEnabled = true;
    input.yzRolePageGrants[0].permissionValues = document({ children: { [childPage]: ['is_all'] } });
  }, /包含未开放动作/],
  ['拒绝缺少查看权的自定义按钮', input => { input.yzRolePageGrants[0].permissionValues = document({ buttons: [customButton] }); }, /缺同角色页面查看权/],
  ['拒绝未指定宿主授权规则', input => { delete input.permissionFlags.registeredMenuUsesPagePermission; }, /授权规则/],
  ['拒绝对旧权限模式套用 V8 算法', input => { input.permissionMode = 'LEGACY'; }, /只接受明确标记 RESOURCE/],
];
for (const [label, change, message] of rejected) {
  test(label, () => { const input = snapshot(); change(input); assert.throws(() => planYzpCutover(input), message); });
}

test('命令实际读取快照，重复输出一致，错误时不输出执行计划', () => {
  const temp = mkdtempSync(join(tmpdir(), 'metarill-cutover-plan-'));
  const file = join(temp, 'snapshot.json');
  const runnable = fileURLToPath(new URL('./plan-yzp-cutover.mjs', import.meta.url));
  try {
    writeFileSync(file, JSON.stringify(snapshot()));
    const invoke = () => spawnSync(process.execPath, [runnable, file], { encoding: 'utf8' });
    const first = invoke();
    assert.equal(first.status, 0, first.stderr);
    assert.equal(JSON.parse(first.stdout).sourceSha256, createHash('sha256').update(readFileSync(file)).digest('hex'));
    assert.equal(invoke().stdout, first.stdout);
    writeFileSync(file, '{invalid}');
    const invalid = invoke();
    assert.equal(invalid.status, 1);
    assert.equal(invalid.stdout, '');
  } finally {
    unlinkSync(file);
    rmdirSync(temp);
  }
});
