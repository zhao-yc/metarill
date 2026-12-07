// 逐条角色权限页已由工作台替代，旧快照只保留其历史标识。
export const retiredRolePermissionPageId = '2063264600601714690';

// 平台首次构建和接管预检共用旧两表的父键、后台归属与节点类型映射。
export function mapLegacyMenus(firstMenus, secondMenus, defaultAdminId) {
  const roots = new Map(firstMenus.map(menu => [menu.id, menu]));
  return [
    ...firstMenus.map(menu => ({
      ...menu, kind: 'DIRECTORY', parentMenuId: null,
      yzAdminTypeId: menu.yzAdminTypeId || defaultAdminId, sortNo: Number(menu.sortNo || 0),
    })),
    ...secondMenus.map(menu => ({
      ...menu, kind: menu.configPageId ? 'GENERATED_PAGE' : menu.configCustomPageId ? 'CUSTOM_PAGE' : 'DIRECTORY',
      parentMenuId: menu.parentConfigSecondMenuId || menu.configFirstMenuId,
      yzAdminTypeId: roots.get(menu.configFirstMenuId)?.yzAdminTypeId || defaultAdminId, sortNo: Number(menu.sortNo || 0),
      configFirstMenuId: undefined, configFirstMenuName: undefined,
      parentConfigSecondMenuId: undefined, parentConfigSecondMenuName: undefined,
    })),
  ];
}
