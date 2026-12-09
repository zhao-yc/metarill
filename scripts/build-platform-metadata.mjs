import fs from 'node:fs';
import path from 'node:path';
import { mapLegacyMenus, retiredRolePermissionPageId } from '../tools/metadata/yzp-legacy-menu.mjs';
const root = path.resolve(import.meta.dirname, '..');
// 开源重建只读仓库内受控结构声明，不再从外部旧仓库可选补列。
const schemaReference = JSON.parse(fs.readFileSync(path.join(root, 'backend/metadata/platform-schema-reference.json'),'utf8'));
if(schemaReference.schemaVersion!==1||!Array.isArray(schemaReference.tables)||new Set(schemaReference.tables.map(t=>t.tableName)).size!==schemaReference.tables.length)throw new Error('平台结构参考版本或表声明重复。');
const input = JSON.parse(fs.readFileSync(path.join(root, 'backend/metadata/platform-source.json'),'utf8'));
const projectId = input.yzProjectId || '1608097412978577409';
const adminId = input.yzAdminTypes[0].id;
// 维护固定标识清单，增加列或索引不能使已发布种子的其余标识漂移。
const identifiersPath=path.join(root,'backend/metadata/identifiers.json');
const identifiers=fs.existsSync(identifiersPath)?JSON.parse(fs.readFileSync(identifiersPath,'utf8')):{};
// 原后台初始化密码控件已由原YZP元数据核对；只登记原别名，不分配新ID。
const adminPasswordKey='pagefield:1696799309006348290:1696799603148693506';
if(identifiers[adminPasswordKey]!==undefined&&identifiers[adminPasswordKey]!=='1696799603148693507')throw new Error('原初始化密码页面字段标识不一致。');
identifiers[adminPasswordKey]='1696799603148693507';
for(const target of ['platform','demo']){
 const filename=path.join(root,'backend/metadata',target+'.json');if(!fs.existsSync(filename))continue;
 const previous=JSON.parse(fs.readFileSync(filename,'utf8'));
 const tableNames=new Map(previous.configTables.map(t=>[t.id,t.tableName]));
 for(const t of previous.configTables)identifiers['table:'+t.tableName]??=t.id;
 for(const c of previous.configColumns)identifiers['column:'+tableNames.get(c.configTableId)+':'+c.columnName]??=c.id;
 for(const f of previous.configPageColumns)identifiers['pagefield:'+f.configPageId+':'+f.configColumnId]??=f.id;
 for(const i of previous.configIndexes||[])identifiers['index:'+tableNames.get(i.configTableId)+':'+i.indexName]??=i.id;
 for(const c of previous.configIndexColumns||[])identifiers['indexfield:'+c.configIndexId+':'+c.configColumnId]??=c.id;
 const menu=previous.configMenus?.find(m=>m.configPageId==='2200000000000099000');if(menu)identifiers['menu:workbench']??=menu.id;
}
// 文件期限是已经发布的内部字段，固定身份必须进入重建源和标识清单。
const uploadDeadlineKey='column:yz_file_library:upload_expires_at',uploadDeadlineId='2300000000000000401';
if(identifiers[uploadDeadlineKey]!==undefined&&identifiers[uploadDeadlineKey]!==uploadDeadlineId)throw new Error('上传期限字段标识不一致。');
if(Object.entries(identifiers).some(([key,value])=>key!==uploadDeadlineKey&&value===uploadDeadlineId))throw new Error('上传期限字段标识被其他对象占用。');
identifiers[uploadDeadlineKey]=uploadDeadlineId;
let nextId=Object.values(identifiers).reduce((max,value)=>BigInt(value)>max?BigInt(value):max,2200000000000101000n)+1n;
const id = key => {if(!key)throw new Error('新增元数据必须声明稳定标识键');return identifiers[key]??=(nextId++).toString();};
const snake = value => value.replace(/[A-Z]/g, c => '_' + c.toLowerCase());
const camel = value => value.replace(/_([a-z])/g, (_, c) => c.toUpperCase());
const standard = [
 ['id','标识','int64',false],['insert_time','创建时间','datetime',true],['update_time','修改时间','datetime',true],
 ['insert_manager_id','创建账号','int64',true],['update_manager_id','修改账号','int64',true],
 ['insert_user_name','创建账号名','string',true],['update_user_name','修改账号名','string',true],
 ['insert_manager_real_name','创建姓名','string',true],['update_manager_real_name','修改姓名','string',true],
 ['delete_no','删除时间','datetime',true]
];
const appearanceThemeId='2119765246326476800';
const excludedTables = new Set(['config_first_menu','config_second_menu']);
const legacyVersionTableId='6186338421112832',legacyVersionPageId='6186339797041152';
// 原商务及监控页保持原列映射。恢复的旧表不改变既有基础模块的排序。
const restoredLegacyTables=new Set(['2071000000000000001','2071000000000000002','2071000000000000003','2071000000000000004','2071000000000000005','2096805747525554176','2096805771093348352','2060627324461780992','2060627352249044992']);
const restoredLegacyPages=new Set(input.configPages.filter(page=>restoredLegacyTables.has(page.configTableId)).map(page=>page.id));
const copyTableId='1762697476550234114',copyTableMenuPageId='2092484830187962370',copyTableMenuFieldId='1762697713180282881';
let tables = input.configTables.filter(t=>!excludedTables.has(t.tableName)).map(t=>({...t, yzProjectId:projectId, configFirstMenuId:undefined, configFirstMenuName:undefined}));
const allowedTables=new Set(tables.map(t=>t.id));
const functionTables=new Set(tables.filter(t=>Number(t.isFunctionTable)===1).map(t=>t.id));
let columns=input.configColumns.filter(c=>c.isVirtualColumn!==1 && allowedTables.has(c.configTableId) && c.columnName!=='config_first_menu_id' && c.columnName!=='config_first_menu_name').map(c=>({...c}));
// 旧角色权限明细由权限工作台取代，保留权限表及业务授权。
// 原列表未设置时每页 15 条，显式零继续关闭分页。功能表只有表单。
let pages=input.configPages.filter(p=>allowedTables.has(p.configTableId)&&p.id!==retiredRolePermissionPageId).map(p=>({...p, yzAdminTypeId:adminId, configFirstMenuId:undefined, configFirstMenuName:undefined, pageSize:Number(String(p.pageSize??'').trim()||(functionTables.has(p.configTableId)?20:15)), sortNo:Number(p.sortNo||0)}));
const allowedPages=new Set(pages.map(p=>p.id));
const oldPageColumns=input.configPageColumns.filter(p=>allowedPages.has(p.configPageId));
let menus=mapLegacyMenus(input.configFirstMenus,input.configSecondMenus.filter(menu=>!menu.configPageId||allowedPages.has(menu.configPageId)),adminId);
function logical(c) {
 if(c.columnName==='id'||(/^(config_|yz_|parent_|insert_manager_|update_manager_)/.test(c.columnName)&&c.columnName.endsWith('_id'))) return 'int64';
 const type=(c.columnType||'').toLowerCase();
 if(type.includes('bigint'))return 'int64';
 if(['int','integer','smallint','tinyint'].includes(type)||c.columnName==='sort_no'||c.columnName==='page_size')return 'int32';
 if(/decimal|numeric|money|float|double/.test(type))return 'decimal';
 if(type==='date')return 'date';
 if(type==='time')return 'time';
 if(/date|time/.test(type))return 'datetime';
 if(/binary|blob/.test(type))return 'binary';
 if(type==='json')return 'json';
 return 'string';
}
function addColumn(table,name,label,type='string',nullable=true,length='255',physicalType=null) {
 let c=columns.find(c=>c.configTableId===table.id&&c.columnName===name);
 if(!c){
  // 保留已发布主题字段和已移除的页面开关所占的排序位置，避免其余控件换位。
  const retiredSlots=table.tableName==='config_page'?1:0;
  const sortNo=(columns.filter(x=>x.configTableId===table.id&&x.id!==appearanceThemeId).length+retiredSlots)*10;
  c={id:id('column:'+table.tableName+':'+name),configTableId:table.id,configTableName:table.name,columnName:name,name:label,yzProjectId:projectId,sortNo};columns.push(c);
 }
 c.logicalType=type;
 if(physicalType)c.columnType=physicalType;
 c.isDbNotNull=nullable?0:1;c.columnLength=String(length);c.defaultValue='';return c;
}
for(const t of tables) {
 // 复制表是原无记录功能页，四个输入来自原配置，无需建立实体表或附加系统列。
 if(t.id===copyTableId&&t.isFunctionTable===1)continue;
 const structure=schemaReference.tables.find(reference=>reference.tableName===t.tableName);
 if(!structure||!Array.isArray(structure.columns)||new Set(structure.columns.map(c=>c.name)).size!==structure.columns.length)throw new Error('平台结构参考缺表或字段声明重复：'+t.tableName);
 for(const spec of structure.columns){
  if(typeof spec.name!=='string'||typeof spec.type!=='string'||!/^[a-zA-Z_][a-zA-Z0-9_]*$/.test(spec.name)||!/^[a-zA-Z]+$/.test(spec.type)||(spec.length!==null&&typeof spec.length!=='string'))throw new Error('平台结构参考字段不合法。');
  if(['config_first_menu_id','config_first_menu_name','parent_menu_id','parent_menu_name','name_2','name_3','name2','name3'].includes(spec.name))continue;
  // 保留原导入位置、字段顺序与addColumn/standard默认策略，不迁移或重解释已发布元数据类型。
  if(!columns.some(c=>c.configTableId===t.id&&c.columnName===spec.name)){
   const c=addColumn(t,spec.name,spec.name,logical({columnName:spec.name,columnType:spec.type}),spec.name!=='id',spec.length?.split(',')[0]||(/text/.test(spec.type)?'max':'255'));
   c.columnType=spec.type;
  }
 }
 for(const [name,label,type,nullable] of standard)addColumn(t,name,label,type,nullable,type==='string'?'100':'');
 // 原商务客户和回款为平台共享表，按平台账号授权，旧表没有项目分区列。
 if(t.scopeKind!=='global'&&!columns.some(c=>c.configTableId===t.id&&c.columnName==='yz_project_id'))addColumn(t,'yz_project_id','项目','int64',true,'');
 if(['config_page','config_table','config_custom_page'].includes(t.tableName)){const c=addColumn(t,'yz_admin_type_id','所属后台','int64',true,'');const target=tables.find(x=>x.tableName==='yz_admin_type');c.controlKind='List';c.linkConfigTableId=target.id;c.linkConfigPageId=pages.find(p=>p.configTableId===target.id)?.id||'';c.controlDetail=JSON.stringify({table:'yz_admin_type',tableId:target.id,nameField:'name'});}
 if(t.tableName==='config_table')addColumn(t,'scope_kind','数据归属模式','string',true,'30');
 if(t.tableName==='yz_role_permission'){addColumn(t,'config_page_id','页面','int64',true,'');addColumn(t,'config_menu_id','菜单','int64',true,'');addColumn(t,'config_button_id','按钮','int64',true,'');}
 if(t.tableName==='config_index')addColumn(t,'is_unique','唯一索引','int32',true,'');
 if(t.tableName==='config_column'){
  addColumn(t,'logical_type','逻辑类型','string',false,'30');
  addColumn(t,'precision','数值精度','int32',true,'');
  addColumn(t,'scale','小数位数','int32',true,'');
  addColumn(t,'is_empty_string_default','显式空串默认值','int32',false,'','int').sortNo=1000;
 }
 if(t.tableName==='yz_manager') {const p=columns.find(c=>c.configTableId===t.id&&c.columnName==='password');p.columnLength='255';}
}
function newTable(tableName,name,specs,pageId=null) {
 const t={id:id('table:'+tableName),name,tableName,yzProjectId:projectId,sortNo:tables.filter(table=>table.id!==copyTableId&&table.id!==legacyVersionTableId&&!restoredLegacyTables.has(table.id)).length*10,isFunctionTable:0,isView:0,isRongyu:1};tables.push(t);
 for(const [cn,label,type='string',nullable=true,len='255'] of [...standard,...specs])addColumn(t,cn,label,type,nullable,len);
 if(pageId){pages.push({id:pageId,name,configTableId:t.id,yzAdminTypeId:adminId,yzProjectId:projectId,sortNo:100,isNew:1,isSave:1,isDelete:1,pageSize:20,whereSql:'yz_project_id=@current_yz_project_id'});}
 return t;
}
const menuTable=newTable('config_menu','菜单',[['name','名称','string',false,'50'],['parent_menu_id','父菜单','int64'],['yz_project_id','项目','int64',false],['yz_admin_type_id','所属后台','int64',false],['kind','菜单类型','string',false,'30'],['config_page_id','目标页面','int64'],['config_custom_page_id','自定义页面','int64'],['navigate_url','页面地址','string',true,'500'],['icon_name','图标','string',true,'50'],['sort_no','排序','int32'],['is_hidden','隐藏','int32'],['is_show_count','数量角标','int32'],['visible_scheme','可见方案','string',true,'50']],'2200000000000099000');
Object.assign(pages.find(p=>p.id==='2200000000000099000'),{isNew:0,isSave:0,isUpdate:0,isDelete:0});
// 自定义页面保留原一级菜单快捷配置，目录引用指向合并后的菜单表，后台归属仍独立保存。
const customPageId='2062361618137833473',customMenuColumnId='2122976771870691328',customMenuFieldId='2122976772110958593';
const customPageTable=tables.find(t=>t.tableName==='config_custom_page');
const customPageAdmin=columns.find(c=>c.configTableId===customPageTable.id&&c.columnName==='yz_admin_type_id');
customPageAdmin.isAutoPostBack=1;
const customRootKey='column:config_custom_page:config_first_menu_id',customRootFieldKey='pagefield:'+customPageId+':'+customMenuColumnId;
const customTextFilters=new Map([
 ['2062361842071769088','2062361842159804417'],
 ['2062361842289872896','2062361842319187970'],
 ['2062361842394730496','2062361842424045569']
]);
for(const [key,value] of [[customRootKey,customMenuColumnId],[customRootFieldKey,customMenuFieldId],
 ...Array.from(customTextFilters,([column,field])=>['pagefield:'+customPageId+':'+column,field])]){
 if(identifiers[key]!==undefined&&identifiers[key]!==value||Object.entries(identifiers).some(([other,existing])=>other!==key&&existing===value))throw new Error('自定义页面原一级菜单标识不一致。');
 identifiers[key]=value;
}
const customRoot=addColumn(customPageTable,'config_first_menu_id','一级菜单','int64',true,'');
Object.assign(customRoot,{columnType:'bigint',sortNo:90,controlKind:'List',joinTable:menuTable.tableName,isAutoPostBackQuery:1,
 linkConfigTableId:menuTable.id,linkConfigPageId:'2200000000000099000',
 controlDetail:JSON.stringify({table:menuTable.tableName,tableId:menuTable.id,nameField:'name',
  whereSql:"yz_project_id=@current_yz_project_id AND kind='DIRECTORY' AND parent_menu_id IS NULL AND yz_admin_type_id=@formParameters.yzAdminTypeId",
  orderBy:'sort_no asc,id asc',optionDetailInFilter:true})});
const customAdminField=oldPageColumns.find(field=>field.configPageId===customPageId&&field.configColumnId===customPageAdmin.id);
if(customAdminField)customAdminField.isAutoPostBack=1;
else oldPageColumns.push({configPageId:customPageId,configColumnId:customPageAdmin.id,isAutoPostBack:1});
// 页内顺序沿用原版。菜单在隐藏主键（10）与名称（20）之间，表列定义仍使用单表菜单引用。
oldPageColumns.push({id:customMenuFieldId,configPageId:customPageId,configColumnId:customMenuColumnId,
 controlDetail:JSON.stringify({optionDetailField:'yz_admin_type_id'}),sortNo:15,isInEdit:1,isInGrid:1,isInFilter:1});
// 旧一级菜单选择页继续采用原单选列表模板，数据来自合并后同项目的一级目录。
const copyMenuPage=input.configPages.find(p=>p.id===copyTableMenuPageId);
const copyMenuField=columns.find(c=>c.id===copyTableMenuFieldId&&c.configTableId===copyTableId);
if(!copyMenuPage||!copyMenuField)throw new Error('缺少原复制表菜单选择配置。');
pages.push({...copyMenuPage,configTableId:menuTable.id,configTableName:menuTable.name,configTableTableName:menuTable.tableName,
 yzAdminTypeId:adminId,isNew:0,isSave:0,isUpdate:0,isDelete:0,isNotGenerateDetailPage:1,
 configFirstMenuId:undefined,configFirstMenuName:undefined});
copyMenuField.joinTable=menuTable.tableName;
copyMenuField.linkConfigTableId=menuTable.id;
copyMenuField.linkConfigPageId=copyTableMenuPageId;
for(const [oldId,columnName] of [
 ['1670722131416223746','yz_project_id'],['1764267320265498625','yz_admin_type_id'],['1670722375038177282','name'],
 ['1670722375289835521','sort_no'],['1670722375809929217','icon_name'],['1670722376132890626','is_hidden']]){
 const old=input.configPageColumns.find(f=>f.configPageId===copyTableMenuPageId&&f.configColumnId===oldId);
 const column=columns.find(c=>c.configTableId===menuTable.id&&c.columnName===columnName);
 if(!old||!column)throw new Error('原复制表菜单候选字段缺失：'+columnName);
 oldPageColumns.push({...old,configColumnId:column.id,isInEdit:0,sortNo:oldPageColumns.filter(f=>f.configPageId===copyTableMenuPageId).length*10});
}
for(const p of pages)if(['yz_role_permission','config_index','config_index_column'].includes(tables.find(t=>t.id===p.configTableId)?.tableName))Object.assign(p,{isNew:0,isSave:0,isUpdate:0,isDelete:0});
menus.push({id:id('menu:workbench'),name:'菜单',parentMenuId:input.configFirstMenus[0].id,kind:'GENERATED_PAGE',configPageId:'2200000000000099000',yzAdminTypeId:adminId,yzProjectId:projectId,sortNo:35});
const sessionTable=newTable('sys_session','登录会话',[['account_id','账号','int64',false],['token_hash','令牌摘要','string',false,'64'],['expires_at','过期时间','datetime',false],['kind','授权类型','string',false,'20'],['grant_id','设备授权','int64'],['project_id','授权项目','int64']]);
const grantTable=newTable('sys_agent_grant','Agent设备授权',[['account_id','账号','int64'],['project_id','项目','int64',false],['device_code_hash','设备码摘要','string',false,'64'],['user_code','用户码','string',false,'16'],['client_name','设备名称','string',false,'100'],['status','授权状态','string',false,'20'],['expires_at','过期时间','datetime',false],['refresh_hash','刷新摘要','string',true,'64'],['client_id','客户端','string',true,'100'],['last_poll_at','上次轮询','datetime'],['poll_interval_seconds','轮询间隔秒','int32'],['device_redeemed_at','设备兑换时间','datetime'],['refresh_expires_at','刷新有效期','datetime']]);
// 账号访问摘要沿用已发布的字段顺序和排序值，与各自的令牌摘要分列保存。
for(const [table,previous] of [[sessionTable,'token_hash'],[grantTable,'refresh_hash']]){
 const digest=addColumn(table,'account_access_digest','账号访问版本摘要','string',true,'64');
 columns.splice(columns.indexOf(digest),1);
 columns.splice(columns.findIndex(c=>c.configTableId===table.id&&c.columnName===previous)+1,0,digest);
}
newTable('sys_agent_task','Agent请求任务',[['account_id','账号','int64',false],['project_id','项目','int64',false],['request_id','请求标识','string',false,'36'],['capability','能力','string',false,'150'],['request_hash','请求摘要','string',false,'64'],['status','状态','string',false,'20'],['outcome','结果状态','string',false,'20'],['result_id','结果标识','int64'],['http_status','HTTP状态','int32'],['business_code','业务状态','int32'],['expires_at','过期时间','datetime',false]]);
// 旧 YZP 分步上传的显示名可写满 original_name 的 500 字符，接管后继续按原值保存。
newTable('yz_file_library','文件库',[['name','名称','string',false,'500'],['content_type','文件类型','string',false,'150'],['size','文件大小','int64',false],['storage_key','存储标识','string',false,'100'],['access_mode','访问模式','string',false,'20'],['status','文件状态','string',false,'20'],['owner_id','所有者','int64',false],['folder_id','文件夹','int64'],['yz_project_id','项目','int64',false],['sha256','校验摘要','string',true,'64']]);
newTable('yz_file_library_folder','文件夹',[['name','名称','string',false,'100'],['parent_folder_id','上级','int64'],['owner_id','所有者','int64',false],['yz_project_id','项目','int64',false]]);
newTable('yz_file_ref','文件引用',[['file_id','文件','int64',false],['page_id','页面','int64',false],['record_id','记录','int64',false],['field_name','字段','string',false,'100'],['yz_project_id','项目','int64',false]]);
for(const c of columns) {
 c.yzProjectId=projectId;c.logicalType=c.logicalType||logical(c);
 c.columnLength=String(c.columnLength??'255');c.sortNo=Number(c.sortNo||0);c.defaultValue='';
 if(c.columnName==='id'){c.logicalType='int64';c.isDbNotNull=1;}
 if(c.columnName==='logical_type')c.defaultValue='string';
 if(c.columnName==='detail_page_buttons_position')c.defaultValue='0';
 if(c.columnName.startsWith('is_')&&c.logicalType==='int32'&&c.isDbNotNull===1)c.defaultValue='0';
 if(c.logicalType==='int64'||c.logicalType==='int32')c.columnLength='';
 if(c.columnName==='sort_no'||c.columnName==='page_size')c.logicalType='int32';
 if(c.logicalType==='string'&&!c.columnLength)c.columnLength='255';
 if(restoredLegacyTables.has(c.configTableId)&&c.logicalType==='decimal') {
  const size=/^(\d+),(\d+)$/.exec(c.columnLength);
  if(size){c.precision=Number(size[1]);c.scale=Number(size[2]);}
 }
 // 虚拟布局字段已经在来源过滤，不进入物理结构。
}
// 旧 List 仅指定表名时沿用对应的独立列表，物理名称副本保持其原来的列名及读取目标。
for(const [owner,foreign,cache,path,page] of [
 ['project_contract','yz_project_id','yz_project_name','yz_project.name','6186303424888832'],
 ['project_contract','project_customer_id','project_customer_name','project_customer.name','2071000000000001005'],
 ['project_payment_plan','project_contract_id','project_contract_name','project_contract.name','2064211306860253185'],
 ['project_invoice_record','project_contract_id','project_contract_name','project_contract.name','2064211306860253185'],
 ['project_payment_record','project_contract_id','project_contract_name','project_contract.name','2064211306860253185'],
 ['project_payment_record','project_customer_id','project_customer_name','project_customer.name','2071000000000001005'],
 ['project_payment_record','bank_transaction_id','bank_transaction_transaction_no','bank_transaction.transaction_no','2097212842947252224'],
 ['bank_transaction','bank_account_id','bank_account_name','bank_account.name','2096805747772825601'],
 ['project_monitor_target','target_yz_project_id','target_yz_project_name','target_yz_project.name','6186303424888832'],
 ['project_monitor_record','project_monitor_target_id','project_monitor_target_name','project_monitor_target.name','2060627326382751746']
]) {
 const table=tables.find(item=>item.tableName===owner);
 const link=columns.find(column=>column.configTableId===table?.id&&column.columnName===foreign);
 const label=columns.find(column=>column.configTableId===table?.id&&column.columnName===cache);
 if(!link||!label||!pages.some(item=>item.id===page))throw new Error('原平台关系缺少声明：'+owner+'.'+foreign);
 link.linkConfigPageId=page;
 Object.assign(label,{isJoinColumn:1,columnFullName:path});
}
// 固定配置关联ID统一到int64；原整数下拉仍使用int，实际物理方言由逻辑类型映射。
// 只匹配六个稳定表/字段身份，不按_id后缀改写OAuth client_id或请求UUID等不透明标识。
const configurationRelationIds = [
 ['config_child','1679390851269271554','child_config_page_id','1679391146044956674','config_page'],
 ['config_column','6217714881724416','link_config_table_id','1670726646479638529','config_table'],
 ['config_column','6217714881724416','link_config_page_id','1670726646546747393','config_page'],
 ['config_page_column','6218035521716224','link_config_table_id','2200000000000000135','config_table'],
 ['config_page_column','6218035521716224','link_config_page_id','2200000000000000137','config_page'],
 ['config_page_column','6218035521716224','combine_super_column_id','2200000000000000139','config_column'],
];
for(const [tableName,tableId,columnName,columnId,targetName] of configurationRelationIds) {
 const owner=tables.find(table=>table.id===tableId&&table.tableName===tableName);
 const matches=columns.filter(column=>column.configTableId===tableId&&column.columnName===columnName);
 const target=tables.find(table=>table.tableName===targetName);
 const key=target&&columns.find(column=>column.configTableId===target.id&&column.columnName==='id');
 if(!owner||matches.length!==1||matches[0].id!==columnId||!key||key.logicalType!=='int64'||matches[0].joinTable&&matches[0].joinTable!==targetName)
  throw new Error('固定配置关联ID身份或目标声明变化：'+tableName+'.'+columnName);
 const column=matches[0];column.logicalType='int64';column.columnType='int';column.columnLength='';
 if(Object.hasOwn(column,'columnTypeShow'))column.columnTypeShow='整数';
}
for(const c of columns)if(c.columnName==='config_second_menu_id')c.columnName='config_menu_id';
columns=columns.filter((c,i,all)=>all.findIndex(x=>x.configTableId===c.configTableId&&x.columnName===c.columnName)===i);
for(const t of tables)if(t.tableName==='yz_project')t.scopeKind='global';
const byTable=new Map(tables.map(t=>[t.id,columns.filter(c=>c.configTableId===t.id)]));
const oldFields=new Map(oldPageColumns.map(f=>[f.configPageId+':'+f.configColumnId,f]));
const originalPageIds=new Set(input.configPages.map(page=>page.id));
// 原目录归属已换成后台类型，这些已恢复的列表列有明确的发布映射。
const originalAdminListFields=new Map([
 ['2062361618137833473','2200000000000101010'],
 ['6191083005411328','2200000000000000087'],
 ...['6191175925956608','1868973685063311361','1869016706289577986'].map(page=>[page,'2200000000000000105']),
]);
for(const c of columns){if(c.columnName==='config_second_menu_id'){c.columnName='config_menu_id';c.name='菜单';c.logicalType='int64';}if(c.joinTable==='config_second_menu'){c.joinTable='config_menu';c.linkConfigTableId=menuTable.id;c.linkConfigPageId='2200000000000099000';c.controlDetail=JSON.stringify({table:'config_menu',tableId:menuTable.id,nameField:'name'});}if(c.linkConfigTableId&&!tables.some(t=>t.id===c.linkConfigTableId)){c.linkConfigTableId='';c.linkConfigPageId='';c.controlKind='';c.controlDetail='';}}
let pageColumns=[];
const restoredManagerFields=[];
const restoredAdminFields=[];
for(const p of pages){
 const t=tables.find(t=>t.id===p.configTableId);
 p.yzProjectId=projectId;p.yzAdminTypeId=adminId;p.pageSize=Number(p.pageSize??20);
 p.isSave=Number(p.isEdit??1)===1&&Number(p.isUpdate??p.isSave??1)===1?1:0;
 // 原页的正数收入及父级条件交由固定条件编译器核验。
 if(p.whereSql && !restoredLegacyPages.has(p.id) && !/^[a-z_]+\s*=\s*@(?:current_yz_project_id|parent_id|parentId)(?:\s+and\s+[a-z_]+\s*=\s*@(?:current_yz_project_id|parent_id|parentId))*$/i.test(p.whereSql))p.whereSql='yz_project_id=@current_yz_project_id';
 for(const c of byTable.get(t.id)||[]){
  // 外观由个人设置写入，显式空串由原结构编辑器维护。二者沿用已发布页面范围。
  if(c.id===appearanceThemeId||c.id==='2200000000000000913')continue;
  const old=oldFields.get(p.id+':'+c.id);
  if((p.id===copyTableMenuPageId||p.id===legacyVersionPageId||restoredLegacyPages.has(p.id))&&!old)continue;
  // 仅恢复原账号三凭据控件；后端固定协议只写新口令，绝不回显摘要或允许客户端盐。
  const managerCredential=t.id==='6031906809708544'&&p.id==='6031906822946816'&&['1679698326770069505','1679698328187744257','1679698328317767681'].includes(c.id);
  // 原后台类型密码是初始化配置输入；仅恢复原表/页/列/页字段，不泛化公开其它秘密列。
  const adminPassword=t.id==='1696799308939239425'&&p.id==='1696799309006348290'&&c.id==='1696799603148693506'&&c.columnName==='password';
  if(adminPassword&&(!old||old.id!=='1696799603148693507'||[old.defaultValue,old.initValue].some(value=>value!==undefined&&value!==null&&value!=='')))throw new Error('原初始化密码页面字段缺失、身份或空初值声明不符。');
  // 仅保留原表头明确配置的编号及已发布的自定义页面编号查询。
  const customTextField=p.id===customPageId?customTextFilters.get(c.id):undefined;
  const originalListedId=c.columnName==='id'&&old?.isInGrid===1;
  if(customTextField&&old?.id!==customTextField)throw new Error('原自定义页面文本筛选标识不一致。');
  if(c.columnName==='id'&&!customTextField&&!originalListedId||c.columnName==='delete_no'||(!managerCredential&&!adminPassword&&(c.columnName.includes('password')||c.columnName==='salt')))continue;
  if(originalListedId){
   const key='pagefield:'+p.id+':'+c.id;
   if(identifiers[key]!==undefined&&identifiers[key]!==old.id)throw new Error('原列表编号字段标识不一致：'+p.id);
   identifiers[key]=old.id;
  }
  // 原页面字段缺省必填表示关闭。只有新建页面字段才以物理列的不可空标记初始化。
  const required=old?(old.isRequired??old.isMust??0):c.isDbNotNull;
  // 留用列表仅显示原配置列；补齐的物理列和关联列继续供各自详情使用。
  const showByDefault=Number(!originalPageIds.has(p.id)||originalAdminListFields.get(p.id)===c.id);
  const field={...old,id:old?.id||id('pagefield:'+p.id+':'+c.id),name:c.name,configPageId:p.id,configColumnId:c.id,columnName:c.columnName,yzProjectId:projectId,sortNo:Number(old?.sortNo||c.sortNo||0),isShow:old?.isShow??old?.isInGrid??showByDefault,isEdit:old?.isEdit??old?.isInEdit??(standard.some(s=>s[0]===c.columnName)?0:1),isRequired:required};
  if(originalListedId)field.isReadOnly=1;
  // 四个原配置列表的后台类型替代原一级菜单，沿用编号之后的原位置。
  if(p.id!==customPageId&&originalAdminListFields.get(p.id)===c.id)field.sortNo=20;
  // 原页面字段的「名称」和「着重显示」共用排序 10，按原发布顺序显式区分。
  if(p.id==='6218036784398336'&&c.id==='1697194471872204801'&&old?.sortNo==null&&field.sortNo===10)field.sortNo=11;
  if(customTextField)field.isInFilter=1;
  if(c.id===copyTableMenuFieldId)delete field.controlDetail;
  if(managerCredential)restoredManagerFields.push(field);else if(adminPassword)restoredAdminFields.push(field);else pageColumns.push(field);
 }
}
// 这三个原账号控件恢复时追加到已发布目录尾部；保留原662项的发布顺序，不按页面重排整个数组。
if(restoredAdminFields.length!==1)throw new Error('原后台初始化密码页面字段未完整恢复。');
// 已发布的动作列保留物理定义和标识，原详情和列表使用独立的稳定页字段。
function preserveCustomPermissionColumn(tableName,columnName,fieldId,label,sortNo,anchor,logicalType,columnType) {
 const table=tables.find(t=>t.tableName===tableName),index=columns.findIndex(c=>c.configTableId===table.id&&c.columnName===anchor);
 const key='column:'+tableName+':'+columnName;
 if(index<0||identifiers[key]!==undefined&&identifiers[key]!==fieldId||columns.some(c=>c.id===fieldId))throw new Error('已发布自定义页权限字段不一致：'+columnName);
 identifiers[key]=fieldId;
 const flag=logicalType==='int32';
 const field={id:fieldId,configTableId:table.id,configTableName:table.name,columnName,name:label,yzProjectId:projectId,sortNo,
  logicalType,columnType,isDbNotNull:flag?1:0,columnLength:'',defaultValue:flag?'0':''};
 if(flag)field.controlKind='CheckBox';
 columns.splice(index+1,0,field);
 return field;
}
const buttonCustomPage=preserveCustomPermissionColumn('config_button','config_custom_page_id','2300000000013020001',
 '自定义页面',85,'config_page_id','int64','bigint');
Object.assign(buttonCustomPage,{controlKind:'List',joinTable:customPageTable.tableName,
 linkConfigTableId:customPageTable.id,linkConfigPageId:customPageId,
 controlDetail:JSON.stringify({table:customPageTable.tableName,tableId:customPageTable.id,nameField:'name',
  whereSql:'yz_project_id=@current_yz_project_id',orderBy:'sort_no asc,id asc'})});
for(const [pageId,fieldId] of [['7097193256583168','2122976756965326849'],['1870796062470516738','2122976756994686977']]){
 const key='pagefield:'+pageId+':'+buttonCustomPage.id;
 if(identifiers[key]!==undefined&&identifiers[key]!==fieldId||
  Object.entries(identifiers).some(([other,value])=>other!==key&&value===fieldId))
  throw new Error('原按钮页自定义页面控件标识不一致。');
 identifiers[key]=fieldId;
 pageColumns.push({id:fieldId,name:buttonCustomPage.name,configPageId:pageId,configColumnId:buttonCustomPage.id,
  columnName:buttonCustomPage.columnName,yzProjectId:projectId,sortNo:25,
  isInEdit:1,isInGrid:1,isEdit:1,isShow:1,isRequired:0});
}
const customActions=[
 ['is_query','查看','2122976772341645313'],['is_new','新建','2122976772647829505'],
 ['is_update','修改','2122976772874321921'],['is_delete','删除','2122976773155340289'],
 ['is_export','导出','2122976773369249794']
];
customActions.forEach(([columnName,name,fieldId],i)=>{
 const columnId='230000000001301000'+(i+1);
 preserveCustomPermissionColumn('config_custom_page',columnName,columnId,name,190+i*10,
  i===0?'delete_no':customActions[i-1][0],'int32','int');
 const key='pagefield:'+customPageId+':'+columnId;
 if(identifiers[key]!==undefined&&identifiers[key]!==fieldId||
  Object.entries(identifiers).some(([other,value])=>other!==key&&value===fieldId))
  throw new Error('自定义页面原动作控件标识不一致：'+columnName);
 identifiers[key]=fieldId;
 pageColumns.push({id:fieldId,name,configPageId:customPageId,configColumnId:columnId,columnName,yzProjectId:projectId,
  sortNo:100+i*10,isInEdit:1,isInGrid:1,isEdit:1,isShow:1,isRequired:0,defaultValue:'0'});
});
// 自定义页的按钮子表沿用原页、原宿主和原字段 ID，只把关联映射到已发布的 bigint 列。
const customButtonPageId='2123324900609867777',buttonTable=tables.find(t=>t.tableName==='config_button');
pages.push({id:customButtonPageId,configTableId:buttonTable.id,configTableName:buttonTable.name,
 configTableTableName:buttonTable.tableName,name:'按钮',yzProjectId:projectId,yzAdminTypeId:adminId,
 type:0,cols:2,pageSize:15,isEdit:1,isSave:1,isNew:1,isUpdate:1,isDelete:1,isCopy:1,isSearch:1,
 isUpdateEditColumnsOnly:1,whereSql:'config_custom_page_id=@parent_id and yz_project_id=@current_yz_project_id',
 orderBy:'sort_no asc, id asc'});
const customButtonFields=[
 ['id','2123324901792661505'],
 ['name','2123324900882497538'],
 ['sort_no','2123324900949606401'],
 ['config_custom_page_id','2123324902006571010'],
 ['action_type','2123324901973016578','4'],
 ['sql','2123324900916051969'],
 ['insert_time','2123324901826215937'],
 ['place','2123324901717164034','Edit'],
 ['config_table_id','2123324900807000065'],
 ['config_page_id','2123324900853137410'],
 ['visible_scheme','2123324901054464001','Normal'],
 ['visible_rule_json','2123324901859770370'],
 ['save_option','2123324901083824129','NotSave'],
 ['is_need_confirm','2123324901016715266','0'],
 ['confirm_msg','2123324901125767170'],
 ['after_action','2123324901675220993'],
 ['type','2123324901746524161','0'],
 ['yz_project_id','2123324901897519105','current_yz_project_id'],
 ['is_batch_select_button','2123324901939462146','0'],
 ['is_auto_close_after_action','2123324900769251330','0']
];
customButtonFields.forEach(([columnName,fieldId,initValue],i)=>{
 const column=columns.find(c=>c.configTableId===buttonTable.id&&c.columnName===columnName);
 const key='pagefield:'+customButtonPageId+':'+column.id;
 if(identifiers[key]!==undefined&&identifiers[key]!==fieldId||
  Object.entries(identifiers).some(([other,value])=>other!==key&&value===fieldId))
  throw new Error('自定义按钮原页字段标识不一致：'+columnName);
 identifiers[key]=fieldId;
 const visible=Number(i<3),required=Number(columnName==='name'||columnName==='sort_no');
 pageColumns.push({id:fieldId,name:column.name,configPageId:customButtonPageId,configColumnId:column.id,columnName,
  yzProjectId:projectId,sortNo:(i+1)*10,isShow:visible,isEdit:visible,isInGrid:visible,isInEdit:visible,
  isReadOnly:Number(columnName==='id'),isInFilter:Number(columnName==='name'),isRequired:required,
  defaultValue:columnName==='sort_no'?'99':'',initValue});
});
// 新恢复字段追加于原三个账号控件前，既有数组相对顺序及三项尾部保持。
pageColumns.push(...restoredAdminFields,...restoredManagerFields);
const finalPageIds=new Set(pages.map(p=>p.id));
menus=menus.filter(m=>!m.configPageId||finalPageIds.has(m.configPageId));
menus=menus.map(m=>({...m,yzProjectId:projectId}));
// 仅追加内部物理列，不生成页字段；保留原目录顺序与原UTC期限合同。
const fileLibrary=tables.find(table=>table.tableName==='yz_file_library');
if(!fileLibrary||columns.some(column=>column.id===uploadDeadlineId))throw new Error('文件库期限定义重复或所属表缺失。');
columns.push({id:uploadDeadlineId,configTableId:fileLibrary.id,configTableName:fileLibrary.name,columnName:'upload_expires_at',name:'上传截止时间',yzProjectId:projectId,sortNo:200,logicalType:'datetime',columnType:'datetime(6)',isDbNotNull:0,columnLength:'',defaultValue:''});
const catalog={schemaVersion:1,backendTarget:'csharp',yzProjectId:projectId,yzProjectName:'Metarill',databaseProvider:'mysql',configTables:tables,configColumns:columns,configPages:pages,configPageColumns:pageColumns,yzAdminTypes:input.yzAdminTypes,configMenus:menus,configCustomPages:input.menuCustomPages.map(p=>({id:p.id,name:p.pagePath.split('/').at(-1),pagePath:p.pagePath,yzProjectId:projectId,yzAdminTypeId:adminId})),configButtons:input.configButtons.filter(b=>!b.configPageId||finalPageIds.has(b.configPageId)).map(b=>({...b,yzProjectId:projectId})),configChildren:input.configChildren.filter(c=>(!c.configPageId||finalPageIds.has(c.configPageId))&&(!c.childConfigPageId||finalPageIds.has(c.childConfigPageId))).map(c=>({...c,yzProjectId:projectId})),configIndexes:[],configIndexColumns:[]};
catalog.configButtons.push({id:'2122980145554919424',configPageId:customPageId,configTableId:customPageTable.id,
 yzProjectId:projectId,name:'创建菜单',place:'Edit',actionType:1,sortNo:60,type:0,isNeedConfirm:0,
 isAutoCloseAfterAction:0,isBatchSelectButton:0,saveOption:'NotSave',visibleScheme:'Normal',sql:'/admin/custom/config_custom_page/create_menu'});
catalog.configChildren.push({id:'2123325227747381248',parentConfigPageId:customPageId,childConfigPageId:customButtonPageId,
 parentConfigPageName:'自定义页面',childConfigPageName:'按钮',childPageOpenType:1,sortNo:'1',yzProjectId:projectId});
const indexes=[],indexColumns=[];
function index(tableName,name,fields,unique=false) {
 const t=tables.find(t=>t.tableName===tableName); if(!t)return;
 const cols=fields.map(f=>columns.find(c=>c.configTableId===t.id&&c.columnName===f)); if(cols.some(c=>!c))return;
 const idx={id:id('index:'+t.tableName+':'+name),configTableId:t.id,indexName:name,isUnique:unique?1:0,indexType:unique?'UNIQUE':'INDEX',isEnabled:1,yzProjectId:projectId};indexes.push(idx);
 cols.forEach((c,i)=>indexColumns.push({id:id('indexfield:'+idx.id+':'+c.id),configIndexId:idx.id,configColumnId:c.id,columnName:c.columnName,sortNo:i*10,sortDirection:'ASC',yzProjectId:projectId}));
}
index('yz_manager','ux_manager_name',['name'],true);
// 安全当前读与删除引用按角色/后台和活动标记定位；不重复追加MySQL二级索引已携带的主键。
index('yz_role_permission','yzp_idx_role_permission_role_active',['yz_role_id','delete_no']);
index('yz_role','yzp_idx_role_admin_active',['yz_admin_type_id','delete_no']);
index('yz_manager','yzp_idx_manager_admin_active',['yz_admin_type_id','delete_no']);
index('sys_session','ux_session_token',['token_hash'],true);
// 账号初始化按账号撤销活动会话，避免锁查询扫描并阻塞无关账号。
index('sys_session','ix_session_account_active',['account_id','delete_no']);
index('sys_agent_grant','ux_grant_device',['device_code_hash'],true);
index('sys_agent_grant','ux_grant_user',['user_code'],true);
index('sys_agent_task','ux_task_request',['account_id','project_id','request_id'],true);
index('config_menu','ix_menu_parent',['yz_project_id','yz_admin_type_id','parent_menu_id','delete_no','sort_no']);
index('config_table','ix_table_project',['yz_project_id','delete_no']);
index('config_column','ix_column_table',['config_table_id','delete_no','sort_no']);
index('config_page','ix_page_table',['config_table_id','delete_no']);
index('config_page_column','ix_page_field',['config_page_id','config_column_id','delete_no']);
index('yz_file_ref','ix_file_record',['page_id','record_id','delete_no']);
index('yz_file_ref','ix_file_scope_record',['yz_project_id','record_id','page_id','delete_no']);
index('yz_file_ref','ix_file_delete',['file_id','delete_no']);
index('yz_file_library','ix_file_folder',['yz_project_id','folder_id','delete_no']);
index('yz_file_library_folder','ix_folder_parent',['yz_project_id','parent_folder_id','delete_no']);
// 保留已发布索引工作台的物理索引；稳定ID由identifiers清单维护，完整重建不能丢失。
index('config_index','ix_index_table',['config_table_id','delete_no']);
index('config_index','ix_index_project',['yz_project_id','delete_no']);
index('config_index_column','ix_index_column_parent',['config_index_id','delete_no','sort_no']);
index('config_index_column','ix_index_column_project',['yz_project_id','delete_no']);
// 原银行索引连同索引配置ID发布，接管时以原身份及顺序核对。
for(const source of input.configIndexes??[]) {
 const table=tables.find(item=>item.id===source.configTableId);
 if(!table||!['bank_account','bank_transaction'].includes(table.tableName))throw new Error('银行索引目标表不匹配：'+source.indexName);
 const fields=(input.configIndexColumns??[]).filter(item=>item.configIndexId===source.id).sort((a,b)=>Number(a.sortNo)-Number(b.sortNo));
 if(!fields.length||fields.some(field=>!columns.some(column=>column.configTableId===table.id&&column.id===field.configColumnId&&column.columnName===field.columnName)))throw new Error('原银行索引列定义不完整：'+source.indexName);
 const key='index:'+table.tableName+':'+source.indexName;
 if(identifiers[key]&&identifiers[key]!==source.id)throw new Error('原银行索引标识变化：'+source.indexName);
 identifiers[key]=source.id;
 const unique=source.indexType==='UNIQUE';
 indexes.push({id:source.id,configTableId:table.id,indexName:source.indexName,isUnique:unique?1:0,indexType:unique?'UNIQUE':'INDEX',isEnabled:Number(source.isEnabled),yzProjectId:projectId});
 for(const field of fields){
  const fieldKey='indexfield:'+source.id+':'+field.configColumnId;
  if(identifiers[fieldKey]&&identifiers[fieldKey]!==field.id)throw new Error('原银行索引字段标识变化：'+field.columnName);
  identifiers[fieldKey]=field.id;
  indexColumns.push({id:field.id,configIndexId:source.id,configColumnId:field.configColumnId,columnName:field.columnName,sortNo:Number(field.sortNo),sortDirection:field.sortDirection,yzProjectId:projectId});
 }
}
catalog.configIndexes=indexes;catalog.configIndexColumns=indexColumns;
fs.writeFileSync(path.join(root,'backend/metadata/platform.json'),JSON.stringify(catalog,null,2)+'\n');
const demoProject='2200000000000100000', demoAdmin='2200000000000100001';
const demoTable={id:'2200000000000100010',name:'示例客户',tableName:'demo_customer',yzProjectId:demoProject,sortNo:10};
const demoColumns=[...standard,['yz_project_id','项目','int64',false],['name','名称','string',false],['notes','备注','string',true,'max'],['amount','金额','decimal',true],['is_enabled','启用','int32',true]].map(([cn,label,type,nullable,length],i)=>({id:String(2200000000000100100n+BigInt(i)),name:label,configTableId:demoTable.id,columnName:cn,logicalType:type,columnType:type,columnLength:length|| (type==='string'?'255':''),isDbNotNull:nullable?0:1,sortNo:i*10,defaultValue:'',yzProjectId:demoProject}));
const demoPage={id:'2200000000000100020',name:'示例客户',configTableId:demoTable.id,yzAdminTypeId:demoAdmin,yzProjectId:demoProject,isNew:1,isSave:1,isUpdate:1,isEdit:1,isDelete:1,isCopy:1,isImport:1,isExport:1,importMethod:'insert',exportMethod:'list',pageSize:20,whereSql:'yz_project_id=@current_yz_project_id'};
const demo={schemaVersion:1,backendTarget:'csharp',yzProjectId:demoProject,yzProjectName:'示例项目',databaseProvider:'mysql',configTables:[demoTable],configColumns:demoColumns,configPages:[demoPage],configPageColumns:demoColumns.filter(c=>!standard.some(s=>s[0]===c.columnName)).map(c=>({id:id('pagefield:'+demoPage.id+':'+c.id),name:c.name,configPageId:demoPage.id,yzProjectId:demoProject,configColumnId:c.id,columnName:c.columnName,isShow:1,isEdit:c.columnName==='yz_project_id'?0:1,isRequired:c.isDbNotNull,isInFilter:c.columnName==='name'?1:0,isSort:['name','amount'].includes(c.columnName)?1:0,sortNo:c.sortNo})),yzAdminTypes:[{id:demoAdmin,name:'示例后台',yzProjectId:demoProject}],configMenus:[{id:'2200000000000100030',name:'示例',kind:'DIRECTORY',parentMenuId:null,yzAdminTypeId:demoAdmin,yzProjectId:demoProject,sortNo:10},{id:'2200000000000100031',name:'客户',kind:'GENERATED_PAGE',parentMenuId:'2200000000000100030',configPageId:demoPage.id,yzAdminTypeId:demoAdmin,yzProjectId:demoProject,sortNo:10}],configButtons:[],configChildren:[],configIndexes:[],configIndexColumns:[]};
fs.writeFileSync(path.join(root,'backend/metadata/demo.json'),JSON.stringify(demo,null,2)+'\n');
fs.writeFileSync(identifiersPath,JSON.stringify(Object.fromEntries(Object.entries(identifiers).sort(([a],[b])=>a.localeCompare(b))),null,2)+'\n');
console.log(JSON.stringify({表:tables.length,字段:columns.length,页面:pages.length,页面字段:pageColumns.length,菜单:menus.length}));
