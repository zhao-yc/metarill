import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, readFileSync, writeFileSync, cpSync, rmSync, realpathSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, resolve, join, basename } from 'node:path';
import { fileURLToPath } from 'node:url';

const repository = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const fixture = JSON.parse(readFileSync(join(repository, 'tools/metadata/fixtures/platform-published-declarations.json'), 'utf8'));
const canonical = JSON.parse(readFileSync(join(repository, 'backend/metadata/platform.json'), 'utf8'));
const original = JSON.parse(readFileSync(join(repository, 'backend/metadata/platform-source.json'), 'utf8'));
const normalize = value => Array.isArray(value) ? value.map(normalize) : value && typeof value === 'object'
  ? Object.fromEntries(Object.keys(value).sort().map(key => [key, normalize(value[key])])) : value;
const hash = value => createHash('sha256').update(JSON.stringify(normalize(value))).digest('hex');

// 每次只复制统一builder输入到新临时目录，旧YZP参考路径设为不存在，CI不依赖D盘源码。
function withSandbox(action) {
  const workspace = mkdtempSync(join(tmpdir(), 'metarill-platform-builder-'));
  try {
    for (const file of ['scripts/build-platform-metadata.mjs', 'tools/metadata/derive-files.mjs', 'tools/metadata/yzp-legacy-menu.mjs',
      'backend/metadata/platform-source.json', 'backend/metadata/platform-schema-reference.json', 'backend/metadata/platform.json', 'backend/metadata/identifiers.json',
      'backend/metadata/demo.json', 'backend/metadata/files.json']) {
      mkdirSync(dirname(join(workspace, file)), { recursive: true }); cpSync(join(repository, file), join(workspace, file));
    }
    return action(workspace);
  } finally {
    // 递归清理前核实绝对真实路径仍是本次具名前缀的系统临时子目录，绝不从输入计算删除路径。
    const real = realpathSync(workspace), expectedParent = realpathSync(tmpdir());
    assert.equal(dirname(real).toLowerCase(), expectedParent.toLowerCase());
    assert.ok(basename(real).startsWith('metarill-platform-builder-')); rmSync(real, { recursive: true, force: false });
  }
}

// 实际执行复制出的builder；没有数据库或应用启动入口，输出仅用于失败诊断。
function generate(workspace) {
  execFileSync(process.execPath, [join(workspace, 'scripts/build-platform-metadata.mjs')], {
    cwd: workspace, env: { ...process.env, YZP_REFERENCE_ROOT: join(workspace, 'missing-legacy-reference') }, encoding: 'utf8',
  });
  return JSON.parse(readFileSync(join(workspace, 'backend/metadata/platform.json'), 'utf8'));
}

// 从实际重建目录中提取冻结发布依赖，hash覆盖精确关系/控件声明及4索引9字段的稳定ID与顺序。
function protectedPayload(actual) {
  const records = (collection, expected) => expected.map(reference => {
    const matched = actual[collection].filter(value => value.id === reference.id); assert.equal(matched.length, 1);
    return Object.fromEntries(Object.keys(reference).map(key => [key, matched[0][key]]));
  });
  return {
    columns: records('configColumns', fixture.payload.columns), pageColumns: records('configPageColumns', fixture.payload.pageColumns),
    indexes: records('configIndexes', fixture.payload.indexes), indexColumns: records('configIndexColumns', fixture.payload.indexColumns),
  };
}
function assertProtected(actual) {
  const payload = protectedPayload(actual); assert.deepEqual(payload, fixture.payload);
  assert.equal(hash(payload), fixture.protectedDeclarationsSha256);
}

// 原目录全量重建必须保留当前canonical所有语义；第二次还必须保持UTF8/LF字节和稳定ID清单。
test('完整builder保留已发布声明且两轮稳定，不依赖原YZP目录', () => withSandbox(workspace => {
  assertProtected(canonical); const first = generate(workspace); assert.equal(hash(first), hash(canonical), '完整metadata语义摘要必须保留'); assertProtected(first);
  const files = ['platform.json', 'identifiers.json', 'demo.json'];
  const before = files.map(file => readFileSync(join(workspace, 'backend/metadata', file)));
  // 随包模块绑定平台快照的字节摘要，键顺序也必须与仓库中的发布快照一致。
  files.forEach((file, index) => assert.ok(before[index].equals(readFileSync(join(repository, 'backend/metadata', file))),
    '重建文件须与发布快照逐字一致：' + file));
  assert.deepEqual(generate(workspace), first);
  files.forEach((file, index) => assert.deepEqual(readFileSync(join(workspace, 'backend/metadata', file)), before[index]));
  execFileSync(process.execPath, [join(workspace, 'tools/metadata/derive-files.mjs'), '--check'], { cwd: workspace, encoding: 'utf8' });
}));

test('原列表只显示已配置列及明确发布的新增列，页面字段保持原表头顺序', () => withSandbox(workspace => {
  const rebuilt = generate(workspace);
  const originalPages = new Set(original.configPages.map(page => page.id));
  const originalFields = new Set(original.configPageColumns.map(field => `${field.configPageId}:${field.configColumnId}`));
  const visible = field => [1, true, '1'].includes(Object.hasOwn(field, 'isInGrid') ? field.isInGrid : field.isShow);
  const implicit = rebuilt.configPageColumns.filter(field => originalPages.has(field.configPageId) &&
    !originalFields.has(`${field.configPageId}:${field.configColumnId}`) && field.isInGrid === undefined && visible(field));
  assert.deepEqual(implicit.map(field => `${field.configPageId}:${field.columnName}`).sort(), [
    '1868973685063311361:yz_admin_type_id', '1869016706289577986:yz_admin_type_id',
    '2062361618137833473:yz_admin_type_id', '6191083005411328:yz_admin_type_id', '6191175925956608:yz_admin_type_id',
  ]);

  const pageFields = rebuilt.configPageColumns.filter(field => field.configPageId === '6218036784398336' && visible(field));
  pageFields.sort((left, right) => left.sortNo - right.sortNo || left.columnName.localeCompare(right.columnName));
  assert.deepEqual(pageFields.map(field => field.columnName), [
    'name', 'is_important', 'is_in_grid', 'is_in_filter', 'is_in_edit', 'is_auto_save_after_change',
  ]);
}));

test('保留已配置的原列表主键映射和后台类型的位置', () => withSandbox(workspace => {
  const rebuilt = generate(workspace);
  const pages = new Set(rebuilt.configPages.map(page => page.id));
  const originalIds = new Set(original.configColumns.filter(column => column.columnName === 'id').map(column => column.id));
  const originalVisibleIds = original.configPageColumns.filter(field => pages.has(field.configPageId) &&
    originalIds.has(field.configColumnId) && field.isInGrid === 1);
  const identifiers = JSON.parse(readFileSync(join(workspace, 'backend/metadata/identifiers.json'), 'utf8'));
  assert.equal(originalVisibleIds.length, 8);
  for (const field of originalVisibleIds) {
    const published = rebuilt.configPageColumns.find(candidate => candidate.id === field.id);
    assert.ok(published, `原编号映射 ${field.id} 必须保留`);
    assert.equal(published.isInGrid, 1);
    assert.equal(published.isReadOnly, 1);
    assert.equal(published.isInFilter, field.isInFilter);
    assert.equal(identifiers[`pagefield:${field.configPageId}:${field.configColumnId}`], field.id);
  }
  for (const page of ['6191083005411328', '6191175925956608', '1868973685063311361', '1869016706289577986']) {
    const field = rebuilt.configPageColumns.find(candidate => candidate.configPageId === page && candidate.columnName === 'yz_admin_type_id');
    assert.equal(field.sortNo, 20);
  }
}));

test('缺少已发布快照时仍准确重建原四列和稳定标识', () => withSandbox(workspace => {
  rmSync(join(workspace, 'backend/metadata/platform.json'));
  const rebuilt = generate(workspace);
  const identifiers = JSON.parse(readFileSync(join(workspace, 'backend/metadata/identifiers.json'), 'utf8'));
  const columns = [
    ['yz_manager', 'appearance_theme_key', '2119765246326476800'],
    ['config_column', 'is_empty_string_default', '2200000000000000913'],
    ['sys_session', 'account_access_digest', '2300000000000000651'],
    ['sys_agent_grant', 'account_access_digest', '2300000000000000652']
  ];
  for (const [table, name, id] of columns) {
    const before = canonical.configColumns.find(column => column.id === id);
    const after = rebuilt.configColumns.find(column => column.id === id);
    assert.equal(identifiers['column:' + table + ':' + name], id);
    assert.deepEqual(after, before);
    assert.ok(!rebuilt.configPageColumns.some(field => field.configColumnId === id));
  }
  assert.equal(hash(rebuilt), hash(canonical));
}));

test('发布的配置文本列保留原 YZP 结构容量', () => withSandbox(workspace => {
  const rebuilt = generate(workspace);
  const reference = JSON.parse(readFileSync(join(workspace, 'backend/metadata/platform-schema-reference.json'), 'utf8'));
  const fields = [
    ['config_button', 'confirm_msg', '100'], ['config_column', 'column_full_name', '200'],
    ['config_page_column', 'hint', '100'], ['config_page_column', 'developer_remarks', '500'],
    ['config_page_column', 'description', '500']
  ];
  for (const [tableName, name, length] of fields) {
    const table = rebuilt.configTables.find(record => record.tableName === tableName);
    const column = rebuilt.configColumns.find(record => record.configTableId === table.id && record.columnName === name);
    assert.equal(reference.tables.find(record => record.tableName === tableName).columns.find(record => record.name === name).length, length);
    assert.equal(column.columnLength, length, `${tableName}.${name} 容量`);
  }
  const buttons = rebuilt.configTables.find(record => record.tableName === 'config_button');
  const buttonReference = reference.tables.find(record => record.tableName === 'config_button');
  for (const name of ['sql', 'visible_rule_json']) {
    assert.equal(buttonReference.columns.find(record => record.name === name).type, 'text');
    const column = rebuilt.configColumns.find(record => record.configTableId === buttons.id && record.columnName === name);
    assert.equal(column.columnLength, 'text', `config_button.${name} 存储类型`);
  }
}));

// 负证明都真实执行错误source生成；冻结合同应捕获回退，不用字符串断言冒充生成行为。
test('丢失固定父owner声明会被发布合同发现', () => withSandbox(workspace => {
  const path = join(workspace, 'backend/metadata/platform-source.json'), source = JSON.parse(readFileSync(path, 'utf8'));
  const column = source.configColumns.find(value => value.id === '1676901024774926338');
  const detail = JSON.parse(column.controlDetail); delete detail.sourceParentOwnerColumnId; column.controlDetail = JSON.stringify(detail);
  writeFileSync(path, JSON.stringify(source, null, 2) + '\n'); assert.throws(() => assertProtected(generate(workspace)), assert.AssertionError);
}));

test('退回旧Custom标签会被发布合同发现', () => withSandbox(workspace => {
  const path = join(workspace, 'backend/metadata/platform-source.json'), source = JSON.parse(readFileSync(path, 'utf8'));
  source.configPageColumns.find(value => value.id === '1774021578289803000').controlDetail = 'ButtonVisibleRuleEditor';
  writeFileSync(path, JSON.stringify(source, null, 2) + '\n'); assert.throws(() => assertProtected(generate(workspace)), assert.AssertionError);
}));

test('全量builder丢弃既有索引会被发布合同发现', () => withSandbox(workspace => {
  const path = join(workspace, 'scripts/build-platform-metadata.mjs'), source = readFileSync(path, 'utf8');
  const declaration = "index('config_index','ix_index_table',['config_table_id','delete_no']);";
  assert.equal(source.split(declaration).length, 2); writeFileSync(path, source.replace(declaration, ''));
  assert.throws(() => assertProtected(generate(workspace)), assert.AssertionError);
}));
// 原物理补充源漏一列也必须被全目录摘要发现，不能仅保护少数关系后宣称完整自举。
test('缺失受控结构字段会被完整目录合同发现', () => withSandbox(workspace => {
  const path = join(workspace, 'backend/metadata/platform-schema-reference.json'), source = JSON.parse(readFileSync(path, 'utf8'));
  const table = source.tables.find(value => value.tableName === 'config_table');
  assert.equal(table.columns.filter(value => value.name === 'sql').length, 1);
  table.columns = table.columns.filter(value => value.name !== 'sql'); writeFileSync(path, JSON.stringify(source, null, 2) + '\n');
  assert.throws(() => assert.equal(hash(generate(workspace)), hash(canonical)), assert.AssertionError);
}));

// 缺失name/type不能被JavaScript正则隐式转成字符串后接受，结构源损坏必须在builder中明确拒绝。
test('结构声明缺字段名或类型时由builder明确拒绝', () => {
  for (const key of ['name', 'type']) withSandbox(workspace => {
    const path = join(workspace, 'backend/metadata/platform-schema-reference.json'), source = JSON.parse(readFileSync(path, 'utf8'));
    const table = source.tables.find(value => value.columns.length > 0); delete table.columns[0][key];
    writeFileSync(path, JSON.stringify(source, null, 2) + '\n');
    assert.throws(() => generate(workspace), error => error.status === 1 && String(error.stderr).includes('平台结构参考字段不合法。'));
  });
});

test('原复制表的功能页、目标菜单单选和按钮保持固定标识', () => withSandbox(workspace => {
  const rebuilt = generate(workspace);
  const table = rebuilt.configTables.find(t => t.id === '1762697476550234114');
  assert.equal(table.isFunctionTable, 1);
  assert.deepEqual(rebuilt.configColumns.filter(c => c.configTableId === table.id).map(c => c.columnName),
    ['from_yz_project_id', 'from_config_table_id', 'to_yz_project_id', 'to_config_first_menu_id']);
  const picker = rebuilt.configPages.find(p => p.id === '2092484830187962370');
  assert.equal(picker.type, 1);
  assert.equal(picker.configTableId, rebuilt.configTables.find(t => t.tableName === 'config_menu').id);
  const menu = rebuilt.configMenus.find(m => m.id === '1762706147669708801');
  const button = rebuilt.configButtons.find(b => b.id === '1762710292862619650');
  assert.equal(menu.configPageId, '1762697476680257537');
  assert.equal(button.configPageId, menu.configPageId);
  assert.equal(button.sql, '/admin/custom/copy_table/copy');
}));

test('商务入口保留客户管理和原只读付款记录配置', () => withSandbox(workspace => {
  const model=generate(workspace);
  const root=model.configMenus.find(menu=>menu.id==='2064123652068085762');
  const menu=model.configMenus.find(menu=>menu.id==='2071000000000050001');
  assert.deepEqual([root.kind,root.name,menu.parentMenuId,menu.configPageId],
    ['DIRECTORY','商务',root.id,'2071000000000001005']);
  const detail=model.configPages.find(page=>page.id==='2116392805189423104');
  assert.deepEqual([detail.isNew,detail.isSave,detail.isUpdate,detail.isDelete,detail.whereSql,detail.orderBy],
    [0,0,0,0,'project_customer_id=@parent_id','payment_date desc,id desc']);
  const child=model.configChildren.find(row=>row.id==='2116393009644965888');
  assert.deepEqual([child.parentConfigPageId,child.childConfigPageId,child.childPageOpenType],
    [menu.configPageId,detail.id,2]);
  const fields=model.configPageColumns.filter(field=>field.configPageId===detail.id);
  assert.equal(fields.length,9);
  assert.ok(fields.every(field=>field.isReadOnly===1));
  assert.equal(fields.find(field=>field.columnName==='payment_amount').sumKind,1);
  const owners=model.configTables.filter(table=>['project_customer','project_payment_record'].includes(table.tableName));
  assert.ok(owners.every(table=>table.scopeKind==='global'));
  assert.ok(!model.configColumns.some(column=>owners.some(table=>table.id===column.configTableId)&&column.columnName==='yz_project_id'));
}));

test('原自定义页面快捷菜单使用单表根目录和固定按钮标识', () => withSandbox(workspace => {
  const rebuilt = generate(workspace);
  const page = rebuilt.configPages.find(item => item.id === '2062361618137833473');
  const source = rebuilt.configColumns.find(item => item.id === '2122976771870691328');
  const field = rebuilt.configPageColumns.find(item => item.id === '2122976772110958593');
  const button = rebuilt.configButtons.find(item => item.id === '2122980145554919424');
  const target = rebuilt.configTables.find(item => item.tableName === 'config_menu');
  assert.equal(source.configTableId, page.configTableId);
  assert.equal(source.logicalType, 'int64');
  assert.equal(source.linkConfigTableId, target.id);
  assert.equal(JSON.parse(source.controlDetail).whereSql,
    "yz_project_id=@current_yz_project_id AND kind='DIRECTORY' AND parent_menu_id IS NULL AND yz_admin_type_id=@formParameters.yzAdminTypeId");
  assert.equal(JSON.parse(source.controlDetail).optionDetailInFilter, true);
  assert.deepEqual([field.configPageId, field.configColumnId, field.isInEdit, field.isInGrid, field.isInFilter],
    [page.id, source.id, 1, 1, 1]);
  assert.deepEqual(JSON.parse(field.controlDetail), { optionDetailField: 'yz_admin_type_id' });
  const filters = rebuilt.configPageColumns.filter(item => item.configPageId === page.id && item.isInFilter === 1);
  assert.deepEqual(new Set(filters.map(item => item.id)), new Set([
    '2062361842159804417', '2122976772110958593', '2062361842319187970', '2062361842424045569'
  ]));
  const id = filters.find(item => item.columnName === 'id');
  assert.deepEqual([id.isInGrid, id.isInEdit], [0, 0]);
  assert.deepEqual([button.configPageId, button.place, button.saveOption, button.sql],
    [page.id, 'Edit', 'NotSave', '/admin/custom/config_custom_page/create_menu']);
}));

test('原自定义页面五项动作恢复页级编辑和列表，沿用已发布整数列', () => withSandbox(workspace => {
  const rebuilt = generate(workspace), pageId = '2062361618137833473';
  const actions = [
    ['is_query','查看','2122976772341645313'], ['is_new','新建','2122976772647829505'],
    ['is_update','修改','2122976772874321921'], ['is_delete','删除','2122976773155340289'],
    ['is_export','导出','2122976773369249794']
  ];
  actions.forEach(([name, label, fieldId], index) => {
    const column = rebuilt.configColumns.find(item => item.id === '230000000001301000' + (index+1));
    const field = rebuilt.configPageColumns.find(item => item.id === fieldId);
    assert.deepEqual([column.columnName,column.name,column.logicalType,column.isDbNotNull,column.defaultValue,column.controlKind],
      [name,label,'int32',1,'0','CheckBox']);
    assert.deepEqual([field.configPageId,field.configColumnId,field.isInEdit,field.isInGrid,field.sortNo],
      [pageId,column.id,1,1,100+10*index]);
    assert.equal(rebuilt.configPageColumns.filter(item => item.configPageId===pageId && item.configColumnId===column.id).length,1);
  });
}));

test('自定义按钮原子表保持双范围、原字段和手写动作初值', () => withSandbox(workspace => {
  const rebuilt = generate(workspace), pageId = '2123324900609867777';
  const page = rebuilt.configPages.find(item => item.id === pageId);
  const relation = rebuilt.configChildren.find(item => item.id === '2123325227747381248');
  const fields = rebuilt.configPageColumns.filter(item => item.configPageId === pageId);
  assert.equal(page.whereSql, 'config_custom_page_id=@parent_id and yz_project_id=@current_yz_project_id');
  assert.deepEqual([page.isNew,page.isUpdate,page.isCopy,page.isDelete], [1,1,1,1]);
  assert.deepEqual([relation.parentConfigPageId,relation.childConfigPageId,relation.childPageOpenType],
    ['2062361618137833473',pageId,1]);
  assert.equal(fields.length, 20);
  assert.deepEqual(fields.filter(item => item.isInEdit && !item.isReadOnly).map(item => item.columnName), ['name','sort_no']);
  assert.deepEqual(Object.fromEntries(fields.filter(item=>['place','action_type','save_option','visible_scheme'].includes(item.columnName))
    .map(item=>[item.columnName,item.initValue])), {place:'Edit',action_type:'4',save_option:'NotSave',visible_scheme:'Normal'});
  assert.equal(fields.find(item=>item.columnName==='config_custom_page_id').configColumnId,'2300000000013020001');
}));

test('两张原按钮页使用已发布关联列及原自定义页面字段', () => withSandbox(workspace => {
  const rebuilt = generate(workspace);
  const column = rebuilt.configColumns.find(item=>item.id==='2300000000013020001');
  assert.deepEqual([column.columnName,column.logicalType,column.columnType,column.controlKind,column.linkConfigPageId],
    ['config_custom_page_id','int64','bigint','List','2062361618137833473']);
  assert.equal(JSON.parse(column.controlDetail).whereSql, 'yz_project_id=@current_yz_project_id');
  for(const [pageId,fieldId] of [['7097193256583168','2122976756965326849'],['1870796062470516738','2122976756994686977']]){
    const field=rebuilt.configPageColumns.find(item=>item.id===fieldId);
    assert.deepEqual([field.configPageId,field.configColumnId,field.isInEdit,field.isInGrid],
      [pageId,column.id,1,1]);
  }
  const child=rebuilt.configPageColumns.find(item=>item.id==='2123324902006571010');
  assert.equal(child.isInEdit,0);
  assert.equal(child.isInGrid,0);
}));

// 恢复控件以追加方式进入已发布目录，既有数组顺序、三个完整对象和所有固定标识都不能漂移。
test('原账号三凭据按已发布尾部顺序重建，保留完整对象和固定标识', () => withSandbox(workspace => {
  const restoredIds = ['1679698326770069506', '1679698328187744258', '1679698328317767682'];
  const identifiersPath = join(workspace, 'backend/metadata/identifiers.json');
  const beforeIdentifiers = JSON.parse(readFileSync(identifiersPath, 'utf8'));
  // 新增八项原编号映射注册，原商务、物理名称副本和银行索引标识仍逐项核对。
  assert.equal(Object.keys(beforeIdentifiers).length, 1955);
  const rebuilt = generate(workspace);
  assert.deepEqual(rebuilt.configPageColumns.map(field => field.id), canonical.configPageColumns.map(field => field.id), '全目录页字段ID数组顺序必须保持');
  assert.deepEqual(rebuilt.configPageColumns.slice(-3).map(field => field.id), restoredIds);
  for (const id of restoredIds) {
    const actual = rebuilt.configPageColumns.filter(field => field.id === id);
    const expected = canonical.configPageColumns.filter(field => field.id === id);
    assert.equal(actual.length, 1); assert.equal(expected.length, 1);
    assert.deepEqual(actual[0], expected[0], '恢复的原控件必须保留完整声明：' + id);
  }
  for (const collection of ['configTables', 'configColumns', 'configIndexes', 'configIndexColumns']) {
    assert.deepEqual(rebuilt[collection], canonical[collection], '恢复原控件不能改变物理模型：' + collection);
  }
  const afterIdentifiers = JSON.parse(readFileSync(identifiersPath, 'utf8'));
  for (const [key, value] of Object.entries(beforeIdentifiers)) {
    assert.equal(afterIdentifiers[key], value, '既有固定标识逐值保持：' + key);
  }
  // 已登记全部四个恢复控件的原别名，重复重建不再补隐式别名或分配任何新ID。
  const added = Object.fromEntries(Object.entries(afterIdentifiers).filter(([key]) => !Object.hasOwn(beforeIdentifiers, key)));
  assert.deepEqual(added, {});
  for(const [key,id] of Object.entries({
    'pagefield:6031906822946816:1679698326770069505':'1679698326770069506',
    'pagefield:6031906822946816:1679698328187744257':'1679698328187744258',
    'pagefield:6031906822946816:1679698328317767681':'1679698328317767682',
    'pagefield:1696799309006348290:1696799603148693506':'1696799603148693507'
  }))assert.equal(afterIdentifiers[key],id);
}));

// 只修发布顺序，字段内容仍从source推导；禁止为凑摘要而从canonical复制三个对象或忽略差异。
test('原凭据声明变更仍由source生成且完整目录合同拒绝漂移', () => {
  for (const id of ['1679698326770069506', '1679698328187744258', '1679698328317767682']) withSandbox(workspace => {
    const filename = join(workspace, 'backend/metadata/platform-source.json');
    const source = JSON.parse(readFileSync(filename, 'utf8'));
    const field = source.configPageColumns.find(field => field.id === id);
    assert.equal(field.isInEdit, 1); field.isInEdit = 0;
    writeFileSync(filename, JSON.stringify(source, null, 2) + '\n');
    const rebuilt = generate(workspace);
    assert.equal(rebuilt.configPageColumns.find(field => field.id === id).isEdit, 0, '实际消费改变后的原声明');
    assert.deepEqual(rebuilt.configPageColumns.map(field => field.id), canonical.configPageColumns.map(field => field.id));
    assert.throws(() => assert.deepEqual(rebuilt.configPageColumns, canonical.configPageColumns), assert.AssertionError);
  });
});

// 原后台初始化账号的密码是配置输入控件，不是已保存登录摘要；不能被通用password名称过滤误删。
test('完整builder保留原后台初始化密码页字段及旧标识和空初值', () => withSandbox(workspace => {
  const actual=generate(workspace), field=actual.configPageColumns.filter(value=>value.id==='1696799603148693507');
  assert.equal(field.length,1,'原密码控件不能只留在旧页面，重建后必须仍有元数据');
  assert.equal(field[0].configPageId,'1696799309006348290');assert.equal(field[0].configColumnId,'1696799603148693506');
  assert.equal(field[0].name,'密码');assert.equal(field[0].isShow,1);assert.equal(field[0].isEdit,1);assert.equal(field[0].defaultValue,'');
  assert.deepEqual(actual.configPageColumns.slice(-4).map(value=>value.id),['1696799603148693507','1679698326770069506','1679698328187744258','1679698328317767682']);
  assert.deepEqual(actual.configPageColumns.filter(value=>value.id!==field[0].id).map(value=>value.id),canonical.configPageColumns.filter(value=>value.id!==field[0].id).map(value=>value.id));
  for(const key of ['configTables','configColumns','configIndexes','configIndexColumns'])assert.deepEqual(actual[key],canonical[key],'恢复页面声明不能改变物理模型');
}));

test('原初始化密码页字段缺失或身份及秘密初值漂移不能补成任意新控件', () => {
  for(const kind of ['missing','id','default'])withSandbox(workspace=>{
    const path=join(workspace,'backend/metadata/platform-source.json'),source=JSON.parse(readFileSync(path,'utf8'));
    const field=source.configPageColumns.find(value=>value.id==='1696799603148693507');assert.ok(field);
    if(kind==='missing')source.configPageColumns=source.configPageColumns.filter(value=>value!==field);
    if(kind==='id')field.id='9007199254740993';if(kind==='default')field.defaultValue='不得公开的初值';
    writeFileSync(path,JSON.stringify(source,null,2)+'\n');assert.throws(()=>generate(workspace));
  });
});

// 实际重建后数据库关联与目标主键同型；原控件和稳定ID不随类型优化改变。
test('固定六个配置关联使用int64且不改写不透明字符串标识', () => withSandbox(workspace => {
 const rebuilt=generate(workspace);
 for(const [table,name,id,target] of [
  ['config_child','child_config_page_id','1679391146044956674','config_page'],
  ['config_column','link_config_table_id','1670726646479638529','config_table'],
  ['config_column','link_config_page_id','1670726646546747393','config_page'],
  ['config_page_column','link_config_table_id','2200000000000000135','config_table'],
  ['config_page_column','link_config_page_id','2200000000000000137','config_page'],
  ['config_page_column','combine_super_column_id','2200000000000000139','config_column'],
 ]) {
  const owner=rebuilt.configTables.find(row=>row.tableName===table);const field=rebuilt.configColumns.find(row=>row.id===id);
  const targetTable=rebuilt.configTables.find(row=>row.tableName===target);const key=rebuilt.configColumns.find(row=>row.configTableId===targetTable.id&&row.columnName==='id');
  assert.equal(field.configTableId,owner.id);assert.equal(field.columnName,name);assert.equal(field.logicalType,key.logicalType);assert.equal(field.logicalType,'int64');assert.equal(field.columnType,'int');assert.equal(field.columnLength,'');
 }
 for(const name of ['client_id','request_id'])assert.equal(rebuilt.configColumns.find(row=>row.columnName===name).logicalType,'string');
 assert.deepEqual(rebuilt.configPageColumns,canonical.configPageColumns);assert.deepEqual(rebuilt.configMenus,canonical.configMenus);
}));

// 不能把被挪用的字段身份或错误目标自动归一成可信关联，必须在写出之前拒绝。
test('固定配置关联身份或目标漂移在builder中明确拒绝', () => {
 for(const change of ['identity','target'])withSandbox(workspace=>{
  const filename=join(workspace,'backend/metadata/platform-source.json'),source=JSON.parse(readFileSync(filename,'utf8'));
  const field=source.configColumns.find(row=>row.id==='1679391146044956674');assert.ok(field);
  if(change==='identity')field.id='9007199254740993';else field.joinTable='yz_manager';
  writeFileSync(filename,JSON.stringify(source,null,2)+'\n');
  assert.throws(()=>generate(workspace),error=>error.status===1&&String(error.stderr).includes('固定配置关联ID身份或目标声明变化'));
 });
});

// 实际重建和文件派生必须保留同一内部UTC期限，不能只修一份JSON或让页面暴露它。
test('上传期限由统一builder重建并与文件基础目录逐字一致', () => withSandbox(workspace=>{
 const actual=generate(workspace),id='2300000000000000401';
 const field=actual.configColumns.find(column=>column.id===id);
 assert.deepEqual(field,canonical.configColumns.find(column=>column.id===id));
 assert.equal(field.columnName,'upload_expires_at');assert.equal(field.columnType,'datetime(6)');assert.equal(field.isDbNotNull,0);assert.equal(field.defaultValue,'');
 assert.equal(actual.configPageColumns.some(row=>row.configColumnId===id),false);
 execFileSync(process.execPath,[join(workspace,'tools/metadata/derive-files.mjs'),'--check'],{cwd:workspace,encoding:'utf8'});
 const ids=JSON.parse(readFileSync(join(workspace,'backend/metadata/identifiers.json'),'utf8'));
 assert.equal(ids['column:yz_file_library:upload_expires_at'],id);
}));
// 已发布身份不能通过旧标识清单或他人占用被静默接受。
test('上传期限身份漂移或标识挪用在写出前拒绝',()=>{
 for(const change of ['identity','occupied'])withSandbox(workspace=>{
  const filename=join(workspace,'backend/metadata/identifiers.json'),ids=JSON.parse(readFileSync(filename,'utf8'));
  if(change==='identity')ids['column:yz_file_library:upload_expires_at']='2300000000000000402';else ids['column:other:foreign']='2300000000000000401';
  writeFileSync(filename,JSON.stringify(ids,null,2)+'\n');
  assert.throws(()=>generate(workspace),error=>error.status===1&&String(error.stderr).includes('上传期限字段标识'));
 });
});
