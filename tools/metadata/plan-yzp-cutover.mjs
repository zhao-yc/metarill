import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { mapLegacyMenus, retiredRolePermissionPageId } from './yzp-legacy-menu.mjs';

const generatedActions = ['is_all', 'is_query', 'is_new', 'is_update', 'is_delete', 'is_export', 'is_copy', 'is_import'];
const importedPageSchema = 'metarill.yzp-page.v1';
const maxId = 9223372036854775807n;
const auditFields = [
  'insertTime', 'updateTime', 'insertManagerId', 'updateManagerId', 'insertUserName',
  'updateUserName', 'insertManagerRealName', 'updateManagerRealName',
];

function require(condition, message) {
  if (!condition) throw new Error(message);
}

function isId(value) {
  return typeof value === 'string' && /^[1-9][0-9]{0,18}$/.test(value) && BigInt(value) <= maxId;
}

function rows(snapshot, name, key = 'id') {
  const list = snapshot[name];
  require(Array.isArray(list), `快照缺少 ${name} 数组。`);
  const result = new Map();
  const seen = new Set();
  for (const row of list) {
    require(row && isId(row[key]), `${name} 的 ${key} 必须为可无损保存的字符串标识。`);
    require(!seen.has(row[key]), `${name} 存在重复标识 ${row[key]}。`);
    seen.add(row[key]);
    if (row.deleteNo == null) result.set(row[key], row);
  }
  return result;
}

function lookup(index, id, label) {
  const row = index.get(id);
  require(row, `${label} 引用了不存在或已删除的标识 ${id ?? '空'}。`);
  return row;
}

function projectOf(row, projectId, label, explicit = false) {
  const project = row.yzProjectId;
  require(project === projectId || !explicit && (project == null || project === ''), `${label} ${row.id} 不属于快照项目。`);
}

function int32(value, label) {
  const integer = value == null || value === '' ? 0 :
    typeof value === 'string' && /^[+-]?\d+$/.test(value) ? Number(value) : value;
  require(Number.isInteger(integer) && integer >= -2147483648 && integer <= 2147483647, `${label} 排序必须可无损转为 INT。`);
  return integer;
}

function orderById(rows) {
  return [...rows].sort((a, b) => a.id < b.id ? -1 : a.id > b.id ? 1 : 0);
}

function pageOwner(page, projectId, roots) {
  projectOf(page, projectId, '页面');
  return lookup(roots, page.configFirstMenuId, `页面 ${page.id} 的一级菜单`).yzAdminTypeId;
}

function pageActions(page, table) {
  if (page.type === 1 || page.type === 2) return [];
  const actions = ['is_query'];
  if (page.isNew === 1) actions.push('is_new');
  if (page.isUpdate === 1) actions.push('is_update');
  if (page.isDelete === 1) actions.push('is_delete');
  if (page.exportMethod === 'list' || page.exportMethod === 'edit') actions.push('is_export');
  if (table.isFunctionTable !== 1 && page.isCopy === 1) actions.push('is_copy');
  if (table.isFunctionTable !== 1 && typeof page.importMethod === 'string' && page.importMethod.trim()) actions.push('is_import');
  return actions;
}

function customActions(page) {
  const actions = ['is_query'];
  for (const [flag, action] of [['isNew', 'is_new'], ['isUpdate', 'is_update'], ['isDelete', 'is_delete'], ['isExport', 'is_export']]) {
    if (page[flag] === 1) actions.push(action);
  }
  return actions;
}

// 保留同一已登记页面的查询参数与片段，遇到纯 URL 或不匹配的目标时停止。
function boundRoute(menu, expected) {
  if (menu.navigateUrl == null || menu.navigateUrl === '') return expected;
  require(typeof menu.navigateUrl === 'string' && !/[\u0000-\u001f\u007f]/.test(menu.navigateUrl), `菜单 ${menu.id} 跳转地址无效。`);
  const route = menu.navigateUrl.trim();
  const split = route.search(/[?#]/);
  let path = split < 0 ? route : route.slice(0, split);
  if (path.startsWith('pages/')) path = '/' + path;
  else if (menu.kind === 'GENERATED_PAGE' && !path.startsWith('/')) path = '/pages/yzp/' + path;
  require(path === expected, `菜单 ${menu.id} 跳转地址与目标页面不一致。`);
  return path + (split < 0 ? '' : route.slice(split));
}

function assembleMenus(projectId, roots, children, pages) {
  require(roots.size + children.size <= 5000, '项目菜单数量超过 Metarill 上限。');
  for (const menu of children.values()) {
    require(!roots.has(menu.id), `旧一级和二级菜单共用标识 ${menu.id}。`);
    projectOf(menu, projectId, '二级菜单');
    require(!menu.configPageId || !menu.configCustomPageId, `菜单 ${menu.id} 同时指向两种页面。`);
    const root = lookup(roots, menu.configFirstMenuId, `菜单 ${menu.id} 的一级菜单`);
    if (menu.parentConfigSecondMenuId) {
      const parent = lookup(children, menu.parentConfigSecondMenuId, `菜单 ${menu.id} 的上级`);
      require(parent.id !== menu.id && !parent.parentConfigSecondMenuId && parent.configFirstMenuId === root.id &&
        !parent.configPageId && !parent.configCustomPageId,
      `菜单 ${menu.id} 上级不属于同一一级分组、不是目录，或超过 V8 的三级。`);
    }
  }
  const mapped = mapLegacyMenus([...roots.values()], [...children.values()]);
  return orderById(mapped.map(menu => {
    require(typeof menu.name === 'string' && menu.name.trim(), `菜单 ${menu.id} 缺少名称。`);
    const standard = menu.configPageId || null;
    const custom = menu.configCustomPageId || null;
    const target = standard || custom ? lookup(pages, standard ?? custom, `菜单 ${menu.id} 的页面`) : null;
    require(!target || target.custom === Boolean(custom) && target.adminTypeId === menu.yzAdminTypeId,
      `菜单 ${menu.id} 的目标类型或后台不匹配。`);
    const original = roots.get(menu.id) ?? children.get(menu.id);
    require(!target || !original.configTableId || original.configTableId === target.tableId, `菜单 ${menu.id} 的绑定表与目标页面不一致。`);
    require(target || !menu.navigateUrl, `菜单 ${menu.id} 只有旧跳转地址，需先登记目标页面。`);
    require(menu.isShowCount !== 1 || standard && !target.functionTable, `菜单 ${menu.id} 的目标不能提供记录数量。`);
    const audit = Object.fromEntries(auditFields.filter(field => Object.hasOwn(menu, field)).map(field => [field, menu[field]]));
    return {
      id: menu.id, yzProjectId: projectId, yzAdminTypeId: menu.yzAdminTypeId, parentMenuId: menu.parentMenuId,
      name: menu.name, kind: menu.kind, configPageId: standard, configCustomPageId: custom,
      navigateUrl: target ? boundRoute(menu, target.route) : null,
      sortNo: int32(original.sortNo, `菜单 ${menu.id}`), iconName: menu.iconName ?? null,
      isHidden: roots.has(menu.id) && menu.isHidden === 1 ? 1 : 0,
      isShowCount: menu.isShowCount === 1 ? 1 : 0, visibleScheme: menu.visibleScheme ?? null, ...audit,
    };
  }));
}

function readDocument(value, label, supplemental) {
  require(typeof value === 'string' && Buffer.byteLength(value) <= 65535, `${label} 的授权文档超出原字段边界。`);
  let document;
  try { document = JSON.parse(value); } catch { throw new Error(`${label} 的授权文档 JSON 无效。`); }
  const fields = ['schema', 'version', 'menuIds', 'pagePermissions', 'buttonIds'];
  if (supplemental && document && Object.hasOwn(document, 'childPagePermissions')) fields.push('childPagePermissions');
  require(document && Object.keys(document).length === fields.length && fields.every(field => Object.hasOwn(document, field)) &&
    document.schema === 'yzp.permission.v8' && document.version === 1, `${label} 的授权文档协议不支持。`);
  for (const type of ['menuIds', 'buttonIds']) {
    require(Array.isArray(document[type]) && document[type].every(isId), `${label} 的 ${type} 含无效标识。`);
  }
  for (const type of fields.filter(field => field.endsWith('Permissions'))) {
    const permissions = document[type];
    require(permissions && typeof permissions === 'object' && !Array.isArray(permissions) && Object.entries(permissions)
      .every(([id, actions]) => isId(id) && Array.isArray(actions) && actions.every(action => generatedActions.includes(action))),
    `${label} 的 ${type} 含无效页面或动作。`);
  }
  require(!supplemental || document.menuIds.length === 0, `${label} 的补充授权不能包含菜单。`);
  return document;
}

function grantsForRole(role, exports, catalog, flags) {
  const menuIds = new Set();
  const pageGrants = new Map();
  const buttonIds = new Set();
  const { menus, pages, buttons, parents } = catalog;
  const sameRealm = (record, label) => {
    require(record.adminTypeId === role.yzAdminTypeId, `角色 ${role.id} 的${label}跨后台。`);
    return record;
  };
  const label = `角色 ${role.id}`;
  const primary = exports.primary && readDocument(exports.primary.permissionValues, label, false);
  const supplement = exports.supplement && readDocument(exports.supplement.permissionValues, `${label} 的补充授权`, true);
  const explicit = flags.childPageGrantsEnabled ? supplement?.childPagePermissions ?? {} : {};
  const pageGrantDocuments = new Map();

  function apply(document, supplemental) {
    for (const menuId of document.menuIds) {
      const menu = lookup(menus, menuId, `${label} 的菜单授权`);
      sameRealm({ adminTypeId: menu.yzAdminTypeId }, '菜单授权');
      // 同一 V8 文档协议先后采用两种导航规则，按导出宿主声明解释。
      require(menu.parentMenuId, `${label} 的授权引用了一级目录 ${menuId}。`);
      if (menu.kind === 'DIRECTORY' || flags.registeredMenuUsesPagePermission === false) menuIds.add(menuId);
    }
    for (const [pageId, actions] of Object.entries(document.pagePermissions)) {
      if (actions.length === 0) continue;
      const page = sameRealm(lookup(pages, pageId, `${label} 的页面授权`), '页面授权');
      require(page.actions.length > 0 && (!page.custom || supplemental) &&
        actions.every(action => page.actions.includes(action) || !supplemental && action === 'is_all') &&
        (!page.custom || actions.includes('is_query')), `${label} 的页面 ${pageId} 有未开放或无法转换的动作。`);
      const granted = pageGrants.get(pageId) ?? new Set();
      for (const action of actions) granted.add(action);
      pageGrants.set(pageId, granted);
    }
    for (const buttonId of document.buttonIds) {
      const button = sameRealm(lookup(buttons, buttonId, `${label} 的按钮授权`), '按钮授权');
      require(!button.custom || supplemental && document.pagePermissions[button.pageId]?.includes('is_query'),
        `${label} 的自定义按钮 ${buttonId} 缺同角色页面查看权。`);
      buttonIds.add(buttonId);
    }
  }

  if (primary) apply(primary, false);
  if (supplement && flags.supplementalEnabled) apply(supplement, true);

  // 原补充页动作可直接访问，但作为真实父页时只有主授权或显式子页动作可以继承。
  for (const [id, actions] of pageGrants) {
    if (pages.get(id).custom || Object.hasOwn(explicit, id)) continue;
    const primaryActions = [...new Set(primary?.pagePermissions[id] ?? [])].sort();
    if ([...actions].some(action => !primaryActions.includes(action)))
      pageGrantDocuments.set(id, { schema: importedPageSchema, actions: [...actions].sort(), childSourceActions: primaryActions });
  }
  for (const [id, rawActions] of Object.entries(explicit)) {
    const page = sameRealm(lookup(pages, id, `${label} 的显式子页授权`), '显式子页授权');
    require(!page.custom && parents.has(id) && rawActions.every(action => page.actions.includes(action)),
      `${label} 的显式子页 ${id} 没有有效父子关系或包含未开放动作。`);
    const actions = [...new Set(rawActions)].sort();
    pageGrants.set(id, new Set(actions));
    pageGrantDocuments.set(id, { schema: importedPageSchema, actions, childOverride: true });
  }
  const allowsQuery = actions => actions?.includes('is_query') || actions?.includes('is_all');
  for (const menu of menus.values()) {
    if (menu.yzAdminTypeId !== role.yzAdminTypeId || menu.kind === 'DIRECTORY') continue;
    if (!flags.registeredMenuUsesPagePermission && menu.kind === 'GENERATED_PAGE') continue;
    const pageId = menu.configPageId ?? menu.configCustomPageId;
    const direct = pageGrants.get(pageId);
    const inherited = flags.childPageGrantsEnabled && menu.kind === 'GENERATED_PAGE' && !Object.hasOwn(explicit, pageId) &&
      parents.get(pageId)?.some(id => allowsQuery(Object.hasOwn(explicit, id) ? explicit[id] : primary?.pagePermissions[id]));
    if (direct?.has('is_query') || direct?.has('is_all') || inherited) menuIds.add(menu.id);
  }
  return {
    roleId: role.id, yzAdminTypeId: role.yzAdminTypeId,
    menuIds: [...menuIds].sort(),
    pagePermissions: Object.fromEntries([...pageGrants.keys()].sort().map(id => [id, [...pageGrants.get(id)].sort()])),
    buttonIds: [...buttonIds].sort(),
    ...(pageGrantDocuments.size ? { pageGrantDocuments: Object.fromEntries([...pageGrantDocuments.keys()].sort()
      .map(id => [id, pageGrantDocuments.get(id)])) } : {}),
  };
}

// 输入为单项目导出的旧配置和有效授权文档。结果使用新模型的标识，调用本函数不接触数据库。
export function planYzpCutover(snapshot) {
  require(snapshot?.schemaVersion === 1 && snapshot.permissionMode === 'RESOURCE' && isId(snapshot.yzProjectId),
    '只接受明确标记 RESOURCE 的 YZP V8 单项目快照。');
  const projectId = snapshot.yzProjectId;
  const flags = snapshot.permissionFlags;
  require(typeof flags?.supplementalEnabled === 'boolean' && typeof flags?.childPageGrantsEnabled === 'boolean' &&
    typeof flags?.registeredMenuUsesPagePermission === 'boolean', '必须提供原宿主的补充、子页及菜单授权规则。');
  const admins = rows(snapshot, 'yzAdminTypes');
  for (const admin of admins.values()) projectOf(admin, projectId, '后台', true);
  const roots = rows(snapshot, 'configFirstMenus');
  for (const root of roots.values()) {
    projectOf(root, projectId, '一级菜单');
    lookup(admins, root.yzAdminTypeId, `一级菜单 ${root.id} 的后台`);
  }
  const tables = rows(snapshot, 'configTables');
  const tableOwners = orderById(tables.values()).map(table => {
    projectOf(table, projectId, '表', true);
    // 表可被不同后台的页面使用，只有它自己的旧一级目录能证明表的后台归属。
    const rootId = table.configFirstMenuId;
    if (rootId == null || typeof rootId === 'string' && rootId.trim() === '') return { id: table.id, yzAdminTypeId: null };
    return { id: table.id, yzAdminTypeId: lookup(roots, rootId, `表 ${table.id} 的一级菜单`).yzAdminTypeId };
  });
  const pages = new Map();
  for (const page of rows(snapshot, 'configPages').values()) {
    require(page.id !== retiredRolePermissionPageId, `快照仍登记已下线的旧角色权限页 ${page.id}。`);
    const table = lookup(tables, page.configTableId, `页面 ${page.id} 的表`);
    require(typeof table.tableName === 'string' && /^[a-zA-Z_][a-zA-Z0-9_]*$/.test(table.tableName), `表 ${table.id} 的名称不能用于页面路由。`);
    const functionTable = table.isFunctionTable === 1;
    pages.set(page.id, { id: page.id, custom: false, tableId: table.id, adminTypeId: pageOwner(page, projectId, roots),
      functionTable, actions: pageActions(page, table), route: `/pages/yzp/${table.tableName}-${functionTable ? 'detail' : 'list'}-${page.id}` });
  }
  const unassignedCustomPageIds = new Set();
  for (const page of rows(snapshot, 'configCustomPages').values()) {
    require(!pages.has(page.id), `配置页和自定义页共用标识 ${page.id}。`);
    projectOf(page, projectId, '自定义页面');
    if (!page.configFirstMenuId) {
      unassignedCustomPageIds.add(page.id);
      continue;
    }
    const route = typeof page.pagePath === 'string' ? page.pagePath.replace(/^\//, '') : '';
    require(/^pages\/[a-zA-Z0-9_/-]+$/.test(route) && !route.includes('//') && !route.endsWith('/'), `自定义页面 ${page.id} 路径无效。`);
    pages.set(page.id, { id: page.id, custom: true, adminTypeId: pageOwner(page, projectId, roots), route: '/' + route, actions: customActions(page) });
  }
  const configMenus = assembleMenus(projectId, roots, rows(snapshot, 'configSecondMenus'), pages);
  const menus = new Map(configMenus.map(menu => [menu.id, menu]));
  const buttons = new Map();
  for (const button of rows(snapshot, 'configButtons').values()) {
    projectOf(button, projectId, '按钮');
    const pageId = button.configPageId || button.configCustomPageId;
    if (!pageId) continue;
    if (unassignedCustomPageIds.has(pageId) && button.configCustomPageId && !button.configPageId) continue;
    const owner = lookup(pages, pageId, `按钮 ${button.id} 的页面`);
    require(owner.custom === Boolean(button.configCustomPageId) && !(button.configPageId && button.configCustomPageId), `按钮 ${button.id} 的页面类型不一致。`);
    buttons.set(button.id, { pageId, adminTypeId: owner.adminTypeId, custom: owner.custom });
  }
  const parents = new Map();
  for (const child of rows(snapshot, 'configChildren').values()) {
    projectOf(child, projectId, '主子关系');
    const parent = lookup(pages, child.parentConfigPageId, `主子关系 ${child.id} 的父页`);
    const target = lookup(pages, child.childConfigPageId, `主子关系 ${child.id} 的子页`);
    require(!parent.custom && !target.custom && parent.adminTypeId === target.adminTypeId, `主子关系 ${child.id} 的页面类型或后台不一致。`);
    if (parent.actions.length === 0 || target.actions.length === 0) continue;
    if (!parents.has(target.id)) parents.set(target.id, []);
    parents.get(target.id).push(parent.id);
  }
  const roles = rows(snapshot, 'yzRoles');
  for (const role of roles.values()) {
    projectOf(role, projectId, '角色');
    lookup(admins, role.yzAdminTypeId, `角色 ${role.id} 的后台`);
  }
  const primary = new Map();
  const ignoredLegacyPermissionIds = [];
  for (const grant of rows(snapshot, 'yzRolePermissions').values()) {
    lookup(roles, grant.yzRoleId, `权限行 ${grant.id} 的角色`);
    if (typeof grant.configSecondMenuId === 'string' && grant.configSecondMenuId.trim()) {
      ignoredLegacyPermissionIds.push(grant.id);
      continue;
    }
    require(grant.configSecondMenuId == null || typeof grant.configSecondMenuId === 'string', `权限行 ${grant.id} 的旧菜单键无效。`);
    require(!primary.has(grant.yzRoleId), `角色 ${grant.yzRoleId} 存在重复独立授权文档。`);
    primary.set(grant.yzRoleId, grant);
  }
  const supplements = rows(snapshot, 'yzRolePageGrants', 'yzRoleId');
  for (const roleId of supplements.keys()) lookup(roles, roleId, '补充授权的角色');
  return {
    schemaVersion: 1, readyForApply: false, yzProjectId: projectId,
    permissionFlags: { supplementalEnabled: flags.supplementalEnabled, childPageGrantsEnabled: flags.childPageGrantsEnabled,
      registeredMenuUsesPagePermission: flags.registeredMenuUsesPagePermission }, configMenus, tableOwners,
    // 原 V8 补充目录隐含查看动作，Metarill 自定义页需要明确的查看开关。
    pageOwners: orderById(pages.values()).map(page => ({ id: page.id, kind: page.custom ? 'CUSTOM_PAGE' : 'GENERATED_PAGE',
      yzAdminTypeId: page.adminTypeId, ...(page.custom ? { isQuery: flags.supplementalEnabled ? 1 : 0 } : {}) })),
    roleGrants: orderById(roles.values()).map(role => grantsForRole(role, { primary: primary.get(role.id), supplement: supplements.get(role.id) },
      { menus, pages, buttons, parents }, flags)),
    ignoredLegacyPermissionIds: ignoredLegacyPermissionIds.sort(), unassignedCustomPageIds: [...unassignedCustomPageIds].sort(),
  };
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  try {
    require(process.argv.length === 3, '用法：node tools/metadata/plan-yzp-cutover.mjs <YZP 单项目快照.json>');
    const bytes = readFileSync(process.argv[2]);
    let snapshot;
    try { snapshot = JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, '')); }
    catch { throw new Error('快照文件不是有效 JSON。'); }
    const plan = planYzpCutover(snapshot);
    console.log(JSON.stringify({ sourceSha256: createHash('sha256').update(bytes).digest('hex'), ...plan }, null, 2));
  } catch (error) {
    console.error(`接管预检停止：${error.message}`);
    process.exitCode = 1;
  }
}
