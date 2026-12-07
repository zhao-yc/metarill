import { CliError } from './errors.mjs';
const hash=value=>typeof value==='string'&&/^[a-f0-9]{64}$/.test(value);
const id=value=>typeof value==='string'&&/^[1-9][0-9]{0,18}$/.test(value)&&BigInt(value)<=9223372036854775807n;
export const SINGLE_PAGE = 'generate-single-page';
export const validConfigPageId = id;
export const UNIAPP_PATHS_PROTOCOL = 4;
export const TABLE_MODEL_PROTOCOL = 5;

/** 本机固定生成器复核发布清单。助手额外保持已确认路径的顺序和范围。 */
export function validUniappPaths(paths) {
 return Array.isArray(paths) && paths.length > 0 && paths.length <= 1024 && paths.every((path, index) =>
  typeof path === 'string' && !/[\\:\u0000-\u001f*?]/.test(path) &&
  path.split('/').every(segment => segment && segment !== '.' && segment !== '..') &&
  (index === 0 || paths[index - 1] < path));
}
export const sameUniappPaths = (left,right) => JSON.stringify(left ?? null) === JSON.stringify(right ?? null);
export const scopeVersion = (scope) => scope.configTableId != null ? TABLE_MODEL_PROTOCOL : scope.uniappPaths != null ? UNIAPP_PATHS_PROTOCOL : scope.configPageId != null ? 3 : scope.runtimeOrigin ? 2 : 1;
const keys=(value,names)=>value&&typeof value==='object'&&!Array.isArray(value)&&Object.keys(value).sort().join(',')===[...names].sort().join(',');
/** 两端必须明确bool，不把缺省值、未知字段或真值转换解释成范围。 */
export function runtimePartsEqual(left,right){return [left,right].every(value=>keys(value,['backend','frontend'])&&typeof value.backend==='boolean'&&typeof value.frontend==='boolean'&&(value.backend||value.frontend))&&left.backend===right.backend&&left.frontend===right.frontend}
/** 来源只接受当前本机核心绑定的账号/项目和固定字段；不是网络授予本机路径的接口。 */
export function validateRuntimeOrigin(origin,binding){
 const device=origin?.device;
 if(!keys(origin,['device','associationSha256'])||!hash(origin.associationSha256)||!keys(device,['accountId','deviceId','projectId','configurationId','deviceSha256','configurationSha256','parts','backendPathSha256','frontendPathSha256'])||![device.accountId,device.deviceId,device.projectId,device.configurationId].every(id)||device.accountId!==binding.accountId||device.projectId!==binding.projectId||![device.deviceSha256,device.configurationSha256].every(hash)||!runtimePartsEqual(device.parts,device.parts)||device.parts.backend&&!hash(device.backendPathSha256)||!device.parts.backend&&device.backendPathSha256!==null||device.parts.frontend&&!hash(device.frontendPathSha256)||!device.parts.frontend&&device.frontendPathSha256!==null)
  throw new CliError('分端任务来源与本机绑定或固定范围不一致。','helper_invalid_runtime_origin');
 return origin;
}
/** 范围专用于对应协议，不能混入不同种类的确认。 */
export function validateRuntimeSnapshot(snapshot,origin,binding){
 if (snapshot?.schemaVersion === TABLE_MODEL_PROTOCOL) {
  if (origin != null || snapshot.runtimeParts != null || snapshot.configPageId != null ||
      snapshot.uniappPaths != null || snapshot.action !== SINGLE_PAGE || !id(snapshot.configTableId))
   throw new CliError('表级生成需要明确的表和独立范围。','helper_invalid_work');
  return null;
 }
 if (snapshot?.configTableId != null) throw new CliError('表级生成需要配套的表级协议。','helper_invalid_work');
 if(snapshot?.schemaVersion===UNIAPP_PATHS_PROTOCOL){
  if(origin!=null||snapshot.runtimeParts!=null||snapshot.configPageId!=null||snapshot.action!=='sync-runtime'||!validUniappPaths(snapshot.uniappPaths))
   throw new CliError('定向同步需要明确的前端运行时路径。','helper_invalid_work');
  return null;
 }
 if(snapshot?.uniappPaths!=null)throw new CliError('定向同步需要配套的前端路径协议。','helper_invalid_work');
 if(snapshot?.schemaVersion===3){
  if(origin!=null||snapshot.runtimeParts!=null||snapshot.action!==SINGLE_PAGE||!validConfigPageId(snapshot.configPageId))
   throw new CliError('单页任务需要明确的页面和独立范围。','helper_invalid_work');
  return null;
 }
 if(snapshot?.configPageId!=null||snapshot?.action===SINGLE_PAGE)
  throw new CliError('单页范围需要v3任务。','helper_invalid_work');
 if(snapshot?.schemaVersion===1){if(origin!=null||snapshot.runtimeParts!=null)throw new CliError('普通任务不能带分端来源或范围。','helper_invalid_runtime_origin');return null}
 validateRuntimeOrigin(origin,binding);
 if(snapshot?.schemaVersion!==2||snapshot.action!=='sync-runtime'||!runtimePartsEqual(snapshot.runtimeParts,origin.device.parts))throw new CliError('v2任务只允许原设备启用端的运行时范围。','helper_invalid_runtime_origin');
 return origin;
}
/** 固定准备计划必须保留v2单范围；无来源计划沿原v1，禁止降级后重新做全端preview。 */
export function validateRuntimePlan(plan,origin,configPageId=null,uniappPaths=null,configTableId=null){
 if (configTableId != null) {
  if (origin != null || configPageId != null || uniappPaths != null || !id(configTableId) ||
      plan?.schemaVersion !== TABLE_MODEL_PROTOCOL || plan.configTableId !== configTableId ||
      plan.configPageId != null || plan.runtimeParts != null || plan.uniappPaths != null ||
      !Array.isArray(plan.actions) || plan.actions.length !== 1 || plan.actions[0] !== SINGLE_PAGE)
   throw new CliError('表级应用必须沿用已预览的表和计划。','helper_invalid_plan');
  return;
 }
 if (plan?.configTableId != null) throw new CliError('其他应用计划不能混入表级范围。','helper_invalid_plan');
 if(uniappPaths!=null){
  if(origin!=null||configPageId!=null||plan?.configPageId!=null||plan?.runtimeParts!=null||
     plan?.schemaVersion!==UNIAPP_PATHS_PROTOCOL||!validUniappPaths(uniappPaths)||!sameUniappPaths(plan.uniappPaths,uniappPaths)||
     !Array.isArray(plan.actions)||plan.actions.length!==1||plan.actions[0]!=='sync-runtime')
   throw new CliError('定向同步必须沿用已预览的前端运行时路径。','helper_invalid_plan');
  return;
 }
 if(plan?.uniappPaths!=null)throw new CliError('普通应用计划不能混入定向同步。','helper_invalid_plan');
 if(configPageId!=null){
  if(origin!=null||!validConfigPageId(configPageId)||plan?.configPageId!==configPageId||plan.schemaVersion!==3||
     plan.runtimeParts!=null||!Array.isArray(plan.actions)||plan.actions.length!==1||plan.actions[0]!==SINGLE_PAGE)
   throw new CliError('单页应用必须沿用已预览的页面和计划。','helper_invalid_plan');
  return;
 }
 if(plan?.configPageId!=null)throw new CliError('普通应用计划不能混入单页范围。','helper_invalid_plan');
 if(origin==null){if(plan?.schemaVersion!==1||plan.runtimeParts!=null)throw new CliError('普通应用计划版本或范围无效。','helper_invalid_plan');return}
 if(plan?.schemaVersion!==2||!Array.isArray(plan.actions)||plan.actions.length!==1||plan.actions[0]!=='sync-runtime'||!runtimePartsEqual(plan.runtimeParts,origin.device.parts))throw new CliError('分端应用必须沿原v2计划，不能扩大端范围。','helper_invalid_plan');
}
