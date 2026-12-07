import test, { before, after } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdtemp, mkdir, readFile, writeFile, readdir, rm, cp, stat, access, realpath } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve, dirname, delimiter, isAbsolute, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawn } from 'node:child_process';
import { randomUUID, createHash } from 'node:crypto';
import { main } from '../lib/cli.mjs';
import { ConfigStore } from '../lib/config.mjs';
import { deviceProjectPathFingerprint } from '../lib/device-project-path.mjs';

const source = fileURLToPath(new URL('../../../', import.meta.url));
let shared, dotnet, cli, probe;
/** 测试只构建固定C#CLI和离线夹具，不安装依赖或启动产品服务。 */
async function processRun(executable, args) {
 return new Promise((accept, reject) => { const child = spawn(executable, args, { cwd: source, shell: false, windowsHide: true }); let out = ''; child.stdout.on('data', x => out += x); child.stderr.on('data', x => out += x); child.on('error', reject); child.on('close', code => code === 0 ? accept(out) : reject(new Error('固定测试进程失败：' + out.slice(-2000)))); });
}
async function dotnetPath() {
 const values = [process.env.METARILL_DOTNET_PATH, process.env.DOTNET_HOST_PATH, ...(process.env.PATH || '').split(delimiter).map(path => join(path, process.platform === 'win32' ? 'dotnet.exe' : 'dotnet'))].filter(Boolean);
 for (const value of values) { try { await access(value); return await realpath(resolve(value)); } catch {} } throw new Error('真实本机助手测试需要已安装dotnet；未将缺失视为通过。');
}
before(async () => {
 dotnet = await dotnetPath(); shared = await mkdtemp(join(tmpdir(), 'metarill-helper-build-')); const binaries = join(shared, 'cli');
 await processRun(dotnet, ['build', join(source, 'backend/src/Metarill.Cli/Metarill.Cli.csproj'), '--nologo', '--disable-build-servers', '-m:1', '--verbosity', 'quiet', '--output', binaries]); cli = binaries;
 const folder = join(shared, 'probe'); await mkdir(folder); const escape = text => text.replaceAll('&', '&amp;').replaceAll('"', '&quot;');
 await writeFile(join(folder, 'Probe.csproj'), `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include="${escape(join(source, 'backend/src/Metarill.Generation/Metarill.Generation.csproj'))}"/><Compile Include="${escape(join(source, 'backend/tests/Metarill.Api.Tests/LinkedCheckboxCatalogFixture.cs'))}"/></ItemGroup></Project>`);
 await writeFile(join(folder, 'Program.cs'), `using System.Text.Json; using Metarill.Core.Metadata; using Metarill.Generation; using Metarill.Testing;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var managed=args[0]=="managed";
var checkbox=args[0]=="checkbox";
if(managed||checkbox)args=args.Skip(1).ToArray();
// 独占测试包用原Updater在实际替换后注入异常，生产CLI没有故障参数。
if(args.Length>2) {
 var plan=LocalGenerationUpdater.ReadPlan(args[2]); var updater=new LocalGenerationUpdater(); string changed=null;
 if(args[3]=="shell-unconfirmed") {
  typeof(LocalGenerationUpdater).GetProperty("AfterCreatePublication",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(updater,(Action<string>)(path=>{changed=path;throw new InvalidOperationException("原壳已发布但归属确认未刷盘");}));
  try {updater.Apply(plan,plan.PlanSha256);} catch(InvalidOperationException) {}
  if(changed!="frontend/common/project.js")throw new InvalidOperationException("必须在真实原壳发布后确认前切断");return;
 }

 typeof(LocalGenerationUpdater).GetProperty("AfterWrite",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(updater,(Action<string>)(path=>{changed=path;File.WriteAllText(Path.Combine(plan.TargetDirectory,path),"本次故障注入留下的第三种字节");throw new InvalidOperationException("实际替换后测试中断");}));
 try {updater.Apply(plan,plan.PlanSha256);} catch(InvalidOperationException) {}
 if(changed is null)throw new InvalidOperationException("没有产生实际写入，不能当恢复通过");
 if(args[3]=="recoverable") {
  var active=JsonDocument.Parse(File.ReadAllText(Path.Combine(plan.TargetDirectory,".local/metarill-updates/active.json"))).RootElement;
  var tx=active.GetProperty("transactionId").GetString()!; var folder=Path.Combine(plan.TargetDirectory,".local/metarill-updates/transactions",tx);
  var files=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"journal.json"))).RootElement.GetProperty("files").EnumerateArray().ToArray(); var index=Array.FindIndex(files,file=>file.GetProperty("path").GetString()==changed);
  File.WriteAllBytes(Path.Combine(plan.TargetDirectory,changed),File.ReadAllBytes(Path.Combine(folder,"staged",index.ToString("D5")+".bin")));
 }
 return;
}
var demo = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.Combine(args[1], "backend/metadata/demo.json")), json)!;
var catalog = checkbox ? LinkedCheckboxCatalogFixture.Create(demo.YzProjectId,demo.YzAdminTypes[0].Id) : demo;
// 先生成已启用筛选的可用安装包，再用关闭依赖筛选的真实选页快照更新它。
var filter = checkbox ? catalog.ConfigPageColumns.Single(field => field.ConfigPageId=="201" && field.ConfigColumnId=="2103") : null;
if(filter is not null)filter.Extra["isInFilter"]=JsonSerializer.SerializeToElement(1);
if(managed)new ApplicationPackager().CreateManagement(catalog,Path.Combine(args[0],"target"),"Example.Assistant",args[1],catalog.YzAdminTypes[0].Id);
else new ApplicationPackager().Create(catalog, Path.Combine(args[0], "target"), "Example.Assistant", args[1]);
File.WriteAllText(Path.Combine(args[0],"runtime-snapshots.json"),JsonSerializer.Serialize(new[]{new GenerationRuntimeParts(true,false),new GenerationRuntimeParts(false,true),new GenerationRuntimeParts(true,true)}.Select(parts=>LocalGenerationUpdater.CreateRequest(catalog,"sync-runtime",parts)),json));
var page=checkbox ? catalog.ConfigPages.Single(item=>item.Id=="201") : catalog.ConfigPages.Single();
page.Name="指定页面助手验收";page.PageSize=73;
File.WriteAllText(Path.Combine(args[0],"single-page-snapshot.json"),JsonSerializer.Serialize(
 LocalGenerationUpdater.CreateRequest(catalog,"generate-single-page",configPageId:page.Id),json));
page.Name="示例客户";page.PageSize=20;
catalog.YzProjectName = "在线助手预览"; catalog.ConfigColumns.First(c => c.ColumnName == "name").Name = "助手验收名称";
File.WriteAllText(Path.Combine(args[0],"targeted-runtime-snapshot.json"),JsonSerializer.Serialize(
 LocalGenerationUpdater.CreateRequest(catalog,"sync-runtime",uniappPaths:["common/utils.js"]),json));
File.WriteAllText(Path.Combine(args[0],"snapshots.json"),JsonSerializer.Serialize(new[]{"generate-project-config","sync-runtime","generate-all-page"}.Select(action => LocalGenerationUpdater.CreateRequest(catalog,action)),json));
File.WriteAllText(Path.Combine(args[0], "snapshot.json"), JsonSerializer.Serialize(LocalGenerationUpdater.CreateRequest(catalog, "generate-project-config"), json));
if(!managed && !checkbox) {
 const string table="2200000000090000200";
 catalog.ConfigTables.Add(new() { Id=table, Name="助手表级验收", TableName="assistant_model", YzProjectId=catalog.YzProjectId });
 catalog.ConfigColumns.Add(new() { Id="2200000000090000201", ConfigTableId=table, ColumnName="id", LogicalType="bigint", YzProjectId=catalog.YzProjectId });
 File.WriteAllText(Path.Combine(args[0],"table-model-snapshot.json"),JsonSerializer.Serialize(
  LocalGenerationUpdater.CreateRequest(catalog,"generate-single-page",configTableId:table),json));
}
if(filter is not null) {
 filter.Extra["isInFilter"]=JsonSerializer.SerializeToElement(0);
 File.WriteAllText(Path.Combine(args[0],"checkbox-failure-snapshot.json"),JsonSerializer.Serialize(
  LocalGenerationUpdater.CreateRequest(catalog,"generate-single-page",configPageId:page.Id),json));
}`);
 await processRun(dotnet, ['build', join(folder, 'Probe.csproj'), '--nologo', '--disable-build-servers', '-m:1', '--verbosity', 'quiet', '--output', join(shared, 'fixture')]); probe = join(shared, 'fixture/Probe.dll');
});
after(async () => { if (shared) { assert.ok(shared.startsWith(tmpdir())); await rm(shared, { recursive: true }); } });

/** 本地真实HTTP通道配合真实C#离线程序；网络认证是合约替身，实际grant另由后端MySQL用例验证。 */
async function fixture(t, managed=false, checkbox=false) {
 const root = await mkdtemp(join(tmpdir(), 'metarill-helper-node-'));
 t.after(async () => { assert.ok(root.startsWith(tmpdir())); await rm(root, { recursive: true }); });
 const scenario = managed ? ['managed'] : checkbox ? ['checkbox'] : [];
 await processRun(dotnet, [probe,...scenario,root,source]); await cp(cli, join(root, 'cli'), { recursive: true });
 const store = new ConfigStore(join(root, 'config/config.json')); const snapshot = JSON.parse(await readFile(join(root, 'snapshot.json'), 'utf8'));
 const snapshots=JSON.parse(await readFile(join(root,'snapshots.json'),'utf8'));
 const runtimeSnapshots=JSON.parse(await readFile(join(root,'runtime-snapshots.json'),'utf8'));
 const state = { runtimeSnapshots,snapshots, approvals: [], requests: [], binding: null, reports: [], requestId: randomUUID(), leaseId: randomUUID(), snapshot, failReport: false, failBind: false, failApplicationReport: false, applications: [], accountId: '1', projectId: snapshot.projectId, grantId: '11', foreign: false };
 state.deviceConfiguration={deviceId:'11',projectId:state.projectId,deviceSha256:'2'.repeat(64),configurationSha256:'3'.repeat(64),parts:{backend:true,frontend:true},backendPathSha256:deviceProjectPathFingerprint(join(root,'target')),frontendPathSha256:deviceProjectPathFingerprint(join(root,'target/frontend'))};
 state.deviceAssociation=null;state.failDeviceBefore=false;state.failDeviceAfter=false;
 const server = createServer(async (request, response) => {
  const chunks = []; for await (const chunk of request) chunks.push(chunk); const body = chunks.length ? JSON.parse(Buffer.concat(chunks).toString()) : null; state.requests.push({ path: request.url, body });
  const send = (data, code = 200, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify({ code, data, msg: code === 200 ? null : '测试模拟回执响应丢失' })); };
  if (request.headers.authorization !== 'Bearer helper-test-access') return send(null, 500, 401);
  if (request.url === '/api/admin/sys/agent/me') return send({ projectId: state.projectId, accountId: state.accountId, grantId: state.grantId });
  if (request.url === '/api/admin/sys/generation-assistant/helper/bind') { assert.deepEqual(Object.keys(body).sort(), ['allowedActions','bindingId','localBindingSha256','mode','rootNamespace']); state.binding = body; if (state.failBind) { state.failBind = false; return send(null, 500, 503); } return send({ ...body, projectId: state.projectId }); }
  if(request.url==='/api/admin/sys/generation-assistant/helper/device-configuration'){assert.deepEqual(body,{deviceId:'11'});return send(state.deviceConfiguration)}
  if(request.url==='/api/admin/sys/generation-assistant/helper/device-binding'){assert.deepEqual(body,{deviceId:'11'});return send(state.deviceAssociation)}
  if(request.url==='/api/admin/sys/generation-assistant/helper/bind-device'){
   assert.deepEqual(Object.keys(body).sort(),['bindingId','deviceId','backendPathSha256','frontendPathSha256','runtimePartsProtocol','expectedDeviceSha256','expectedConfigurationSha256','expectedAssociationSha256'].sort());
   assert.equal(body.runtimePartsProtocol,2);assert.equal(body.backendPathSha256,deviceProjectPathFingerprint(join(root,'target')));assert.equal(body.frontendPathSha256,deviceProjectPathFingerprint(join(root,'target/frontend')));
   if(state.failDeviceBefore)return send(null,500,503);
   if(body.expectedDeviceSha256!==state.deviceConfiguration.deviceSha256||body.expectedConfigurationSha256!==state.deviceConfiguration.configurationSha256)return send(null,500);
   if(state.deviceAssociation&&(state.deviceAssociation.bindingId!==body.bindingId||!state.deviceAssociation.matchesCurrentConfiguration)&&body.expectedAssociationSha256!==state.deviceAssociation.associationSha256)return send(null,500);
   state.deviceAssociation={deviceId:'11',projectId:state.projectId,bindingId:body.bindingId,associationSha256:'d'.repeat(64),matchesCurrentConfiguration:true,deviceSha256:state.deviceConfiguration.deviceSha256,configurationSha256:state.deviceConfiguration.configurationSha256};
   if(state.failDeviceAfter)return send(null,500,503);return send(state.deviceAssociation);
  }
  if (request.url === '/api/admin/sys/generation-assistant/helper/claim') return send(state.done ? null : { requestId: state.requestId, bindingId: state.binding.bindingId, projectId: state.foreign ? '999' : state.projectId, rootNamespace: state.binding.rootNamespace, localBindingSha256: state.binding.localBindingSha256, leaseId: state.leaseId, leaseExpiresAt: new Date(Date.now() + 300000).toISOString(), snapshot: state.snapshot, applied: false,...(state.runtimeOrigin?{runtimeOrigin:state.runtimeOrigin}:{}),...(state.supportsConfigurationIssue?{supportsConfigurationIssue:true}:{}) });
  if (request.url === '/api/admin/sys/generation-assistant/helper/report') { state.reports.push(body); state.done = true; if (state.failReport) { state.failReport = false; return send(null, 500, 503); } return send({ requestId: state.requestId, status: body.status.replaceAll('-', '_'), applied: false, outcome: 'not_applied' }); }
  if (request.url === '/api/admin/sys/generation-assistant/helper/approvals') return send(state.approvals);
  if (request.url === '/api/admin/sys/generation-assistant/helper/authorize') { state.ticket={groupId:body.groupId,bindingId:body.bindingId,metadataSha256:body.metadataSha256,approvals:state.approvals.filter(item=>body.requestIds.includes(item.requestId)).sort((a,b)=>a.action.localeCompare(b.action)),actions:body.actions,planSha256:body.planSha256,issuedAt:new Date().toISOString(),expiresAt:new Date(Date.now()+90000).toISOString(),ticketSha256:'c'.repeat(64),...(state.runtimeOrigin?{runtimeOrigin:state.runtimeOrigin}:{})}; return send(state.ticket); }
  if (request.url === '/api/admin/sys/generation-assistant/helper/verify-ticket') { if(state.revokeBeforeVerify) return send(null,500,401); return send(state.ticket); }
  if (request.url === '/api/admin/sys/generation-assistant/helper/application-report') { state.applications.push(body); state.applicationDone=true; if(state.failApplicationReport) {state.failApplicationReport=false;return send(null,500,503)} return send(body); }
  send(null, 500, 404);
 });
 await new Promise(done => server.listen(0, '127.0.0.1', done)); const url = `http://127.0.0.1:${server.address().port}/api`;
 await store.write({ version: 1, activeProfile: 'helper', profiles: { helper: { url, projectId: state.projectId, credentials: { boundUrl: url, projectId: state.projectId, accessToken: 'helper-test-access', refreshToken: 'helper-test-refresh', expiresAt: Date.now() + 3600000 } } } });
 const run = async args => { let stdout = '', stderr = ''; const code = await main(args, { store, stdout: { write: text => stdout += text }, stderr: { write: text => stderr += text } }); return { code, stdout, stderr, data: stdout ? JSON.parse(stdout) : null }; };
 const bind = (policy=[]) => run(['helper', 'bind', '--target', join(root, 'target'), '--source-root', source, '--work-root', join(root, 'work'), '--cli', join(root, 'cli/Metarill.Cli.dll'), '--dotnet', dotnet,...policy]);
 t.after(async () => { await new Promise(done => server.close(done)); });
 return { root, state, store, run, bind };
}
test('真实CLI v3确认和续传固定在原页面计划', { timeout: 300000 }, async t => {
 const f=await fixture(t);
 f.state.snapshot=JSON.parse(await readFile(join(f.root,'single-page-snapshot.json'),'utf8'));
 const page=f.state.snapshot.configPageId, action='generate-single-page', target=join(f.root,'target');
 assert.equal((await f.bind(['--mode','apply','--allow-actions',action,'--confirm'])).code,0);
 f.state.approvals=[{requestId:f.state.requestId,action,requestSha256:f.state.snapshot.requestSha256,
  metadataSha256:f.state.snapshot.metadataSha256,configPageId:page}];
 f.state.failApplicationReport=true;
 const first=await f.run(['helper','poll','--once']);assert.equal(first.code,1,first.stderr);
 const folder=join(f.root,'work',f.state.requestId), planPath=join(folder,'plan.json');
 const plan=JSON.parse(await readFile(planPath,'utf8'));
 assert.equal(plan.configPageId,page);assert.deepEqual(plan.actions,[action]);assert.equal(plan.schemaVersion,3);
 const applied=await fingerprint(target);
 const second=await f.run(['helper','poll','--once']);assert.equal(second.code,0,second.stderr);assert.equal(second.data.applied,true);
 assert.equal(await fingerprint(target),applied);
 assert.deepEqual(f.state.applications[0],f.state.applications[1]);
 assert.equal(f.state.applications[0].planSha256,plan.planSha256);
 const released=JSON.parse(await readFile(join(target,'backend/metadata/project.json'),'utf8'));
 assert.equal(released.configPages.find(row=>row.id===page).name,'指定页面助手验收');
 assert.equal(released.yzProjectName,'示例项目');
 assert.ok(f.state.requests.some(request=>request.path.endsWith('/helper/claim')&&request.body.supportsSinglePage===true));
 assert.ok(f.state.requests.some(request=>request.path.endsWith('/helper/verify-ticket')&&request.body.configPageId===page));
 assert.equal(f.state.requests.filter(request=>request.path.endsWith('/helper/approvals')).length,0);
 await assert.rejects(stat(join(folder,'application-plan.json')),{code:'ENOENT'});
});

test('真实CLI应用零配置页表并在回执丢失后恢复原任务', { timeout: 300000 }, async t => {
 const f = await fixture(t);
 f.state.snapshot = JSON.parse(await readFile(join(f.root, 'table-model-snapshot.json'), 'utf8'));
 const { configTableId, action, requestSha256, metadataSha256 } = f.state.snapshot;
 assert.equal((await f.bind(['--mode', 'apply', '--allow-actions', action, '--confirm'])).code, 0);
 f.state.approvals = [{ requestId: f.state.requestId, action, requestSha256, metadataSha256, configTableId }];
 const target = join(f.root, 'target');
 const routes = await readFile(join(target, 'frontend/pages.json'));
 f.state.failApplicationReport = true;
 const first = await f.run(['helper', 'poll', '--once']);
 assert.equal(first.code, 1, first.stderr);
 const plan = JSON.parse(await readFile(join(f.root, 'work', f.state.requestId, 'plan.json'), 'utf8'));
 assert.equal(plan.schemaVersion, 5);
 assert.equal(plan.configTableId, configTableId);
 assert.deepEqual(await readFile(join(target, 'frontend/pages.json')), routes);
 assert.ok(await stat(join(target, 'backend/generated/Services/AssistantModelService.cs')));
 const applied = await fingerprint(target);
 const retry = await f.run(['helper', 'poll', '--once']);
 assert.equal(retry.code, 0, retry.stderr);
 assert.equal(retry.data.applied, true);
 assert.equal(await fingerprint(target), applied);
 assert.deepEqual(f.state.applications[0], f.state.applications[1]);
 assert.ok(f.state.requests.some(request => request.path.endsWith('/helper/claim') && request.body.supportsTableModel));
 assert.ok(f.state.requests.some(request => request.path.endsWith('/helper/verify-ticket') && request.body.configTableId === configTableId));
 assert.ok(!f.state.requests.some(request => request.path.endsWith('/helper/approvals')));
});

async function fingerprint(root) {
 const files = []; async function walk(path) { for (const item of await readdir(path, { withFileTypes: true })) { const full = join(path, item.name); if (item.isDirectory()) await walk(full); else files.push(full + ':' + createHash('sha256').update(await readFile(full)).digest('hex')); } } await walk(root); return files.sort().join('\n');
}

test('真实本机绑定和固定prepare只形成候选/预览，回执丢失重传不重新生成', { timeout: 180000 }, async t => {
 const f = await fixture(t); const before = await fingerprint(join(f.root, 'target')); f.state.failBind = true; assert.equal((await f.bind()).code, 1); const pending = (await f.store.read()).profiles.helper.generationAssistant; assert.equal(pending.registrationStatus, 'pending'); f.state.failReport = true;
 const first = await f.run(['helper','poll','--once']); assert.equal(first.code, 1); assert.equal(f.state.done, true, '服务端已持久终态，后续Claim必须为空'); assert.equal((await f.store.read()).profiles.helper.generationAssistant.bindingId, pending.bindingId); assert.equal((await f.store.read()).profiles.helper.generationAssistant.registrationStatus, 'bound'); assert.equal(await fingerprint(join(f.root, 'target')), before); const task = join(f.root, 'work', f.state.requestId); const planBefore = await stat(join(task, 'plan.json'));
 const second = await f.run(['helper','poll','--once']); assert.equal(second.code, 0, second.stderr); assert.equal(second.data.status, 'dependencies_required'); assert.equal(second.data.applied, false); assert.equal((await stat(join(task, 'plan.json'))).mtimeMs, planBefore.mtimeMs); assert.equal(f.state.reports.length, 2); assert.deepEqual(f.state.reports[0], f.state.reports[1]); assert.equal(await fingerprint(join(f.root, 'target')), before);
 const state = JSON.parse(await readFile(join(task, 'helper-task.json'), 'utf8')); assert.equal(state.status, 'reported'); assert.ok(!JSON.stringify(f.state.requests).includes('helper-test-access')); assert.ok(!JSON.stringify(f.state.requests.map(x => x.body)).includes('targetDirectory'));
 const bindCalls = f.state.requests.filter(item => item.path.endsWith('/helper/bind')).length; assert.equal((await f.bind()).code, 1); assert.equal(f.state.requests.filter(item => item.path.endsWith('/helper/bind')).length, bindCalls); assert.equal((await f.run(['helper','poll','--once','--apply'])).code, 1);
});

test('重启发现preparing只报告中断，不覆盖候选或重新执行本机命令', { timeout: 180000 }, async t => {
 const f = await fixture(t); assert.equal((await f.bind()).code, 0); const before = await fingerprint(join(f.root, 'target')); const folder = join(f.root, 'work', f.state.requestId); await mkdir(folder);
 await writeFile(join(f.root, 'work', 'helper-' + f.state.binding.bindingId + '.lock'), JSON.stringify({ schemaVersion: 1, pid: 2147483647, bindingId: f.state.binding.bindingId }));
 await writeFile(join(folder, 'helper-task.json'), JSON.stringify({ schemaVersion: 1, bindingId: f.state.binding.bindingId, requestId: f.state.requestId, requestSha256: f.state.snapshot.requestSha256, leaseId: f.state.leaseId, status: 'preparing' }));
 const result = await f.run(['helper','poll','--once']); assert.equal(result.code, 0, result.stderr); assert.equal(result.data.status, 'failed'); assert.equal(result.data.applied, false); assert.equal(f.state.reports[0].errorCode, 'local_prepare_interrupted'); assert.equal(await fingerprint(join(f.root, 'target')), before); await assert.rejects(stat(join(folder, 'candidate')), { code: 'ENOENT' });
});

test('跨项目工作与CLI字节漂移都拒绝，本机归属和目录不上传', { timeout: 180000 }, async t => {
 const f = await fixture(t); assert.equal((await f.bind()).code, 0); const before = await fingerprint(join(f.root, 'target')); f.state.foreign = true;
 const invalid = await f.run(['helper','poll','--once']); assert.equal(invalid.code, 1); assert.match(invalid.stderr, /helper_invalid_work/); assert.equal(f.state.reports.length, 0); assert.equal(await fingerprint(join(f.root, 'target')), before);
 await writeFile(join(f.root, 'cli/Metarill.Cli.dll'), '固定CLI测试漂移'); const count = f.state.requests.length; const changed = await f.run(['helper','poll','--once']); assert.equal(changed.code, 1); assert.match(changed.stderr, /helper_binding_changed/); assert.equal(f.state.requests.slice(count).filter(x => x.path.includes('helper/claim')).length, 0);
 const bodies = f.state.requests.filter(x => x.body).map(x => x.body); for (const body of bodies) assert.ok(!Object.keys(body).some(key => ['target','sourceRoot','cli','dotnet','workRoot'].includes(key)));
});


test('真实CLI拒绝篡改快照时保留本机失败诊断，只上报稳定失败代码', { timeout: 180000 }, async t => {
 const f = await fixture(t); assert.equal((await f.bind()).code, 0); const before = await fingerprint(join(f.root, 'target')); f.state.snapshot.metadata.yzProjectName = '哈希后被篡改';
 const result = await f.run(['helper','poll','--once']); assert.equal(result.code, 0, result.stderr); assert.equal(result.data.status, 'failed'); assert.equal(result.data.applied, false); assert.equal(f.state.reports[0].errorCode, 'prepare_failed'); assert.equal(await fingerprint(join(f.root, 'target')), before);
 const task = join(f.root, 'work', f.state.requestId); const diagnostic = JSON.parse(await readFile(join(task, 'diagnostic.json'), 'utf8')); assert.equal(diagnostic.exitCode, 1); assert.ok(diagnostic.stderrTail.length > 0); assert.ok(!JSON.stringify(f.state.reports).includes('stderrTail')); await assert.rejects(stat(join(task, 'candidate')), { code: 'ENOENT' });
});

test('真实CLI 选页配置失败回执按服务端能力传输，原工程和回执续传保持稳定', { timeout: 180000 }, async t => {
 const f = await fixture(t, false, true);
 const target = join(f.root, 'target');
 const binding = await f.bind();
 assert.equal(binding.code, 0, binding.stderr);
 const before = await fingerprint(target);
 f.state.snapshot = JSON.parse(await readFile(join(f.root, 'checkbox-failure-snapshot.json'), 'utf8'));

 for (const supportsConfigurationIssue of [false, true]) {
  Object.assign(f.state, { supportsConfigurationIssue, requestId: randomUUID(), leaseId: randomUUID(), done: false,
   failReport: supportsConfigurationIssue });
  const task = join(f.root, 'work', f.state.requestId);
  const result = await f.run(['helper', 'poll', '--once']);
  assert.equal(result.code, supportsConfigurationIssue ? 1 : 0, result.stderr);
  const report = f.state.reports.at(-1);
  assert.equal(report.status, 'failed');
  assert.equal(report.errorCode, supportsConfigurationIssue ? 'checkbox_filter_configuration' : 'prepare_failed');
  if (supportsConfigurationIssue) {
   assert.deepEqual(report.configurationIssue, {configPageId: '201', configColumnId: '2104', missingColumnIds: ['2103']});
   const retry = await f.run(['helper', 'poll', '--once']);
   assert.equal(retry.code, 0, retry.stderr);
   assert.equal(retry.data.status, 'failed');
   assert.equal(retry.data.applied, false);
   assert.deepEqual(f.state.reports.at(-1), report);
  } else {
   assert.equal(Object.hasOwn(report, 'configurationIssue'), false);
   assert.equal(result.data.applied, false);
  }
  const diagnostic = JSON.parse(await readFile(join(task, 'diagnostic.json'), 'utf8'));
  assert.equal(diagnostic.exitCode, 4);
  assert.match(diagnostic.stderrTail, /segment/);
  assert.doesNotMatch(JSON.stringify(report), /Tail|segment|targetDirectory/);
  await assert.rejects(stat(join(task, 'plan.json')), {code: 'ENOENT'});
  assert.equal(await fingerprint(target), before);
 }
});

/** 此处网络用实际HTTP合约替身；源码应用与后续回执恢复均调用真实C#CLI。 */
test('本机显式允许后仅合并同快照分别确认的动作，真实应用保留AppID和partial，终态ack丢失重传', {timeout:180000}, async t => {
 const f=await fixture(t); const configAction='generate-project-config',pagesAction='generate-all-page';
 assert.equal((await f.bind(['--mode','apply','--allow-actions',configAction+','+pagesAction,'--confirm'])).code,0);
 const appid=join(f.root,'target/frontend/manifest.json'); const manifest=JSON.parse(await readFile(appid,'utf8')); manifest.appid='__UNI__TEST_ASSISTANT'; await writeFile(appid,JSON.stringify(manifest));
 const service=join(f.root,'target/backend/generated/Services/DemoCustomerService.cs'); await writeFile(service,(await readFile(service,'utf8'))+'\n// 本机手写扩展必须保持\n'); const manual=await readFile(service,'utf8');
 const firstProof={requestId:f.state.requestId,action:configAction,requestSha256:f.state.snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256}; f.state.approvals=[firstProof];
 const before=await fingerprint(join(f.root,'target')); const missing=await f.run(['helper','poll','--once']); assert.equal(missing.code,0,missing.stderr); assert.equal(missing.data.applied,false); assert.ok(missing.data.requiredActions.includes(pagesAction)); assert.equal(await fingerprint(join(f.root,'target')),before); assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/authorize')).length,0);
 f.state.snapshot=f.state.snapshots.find(item=>item.action===pagesAction); f.state.requestId=randomUUID(); f.state.leaseId=randomUUID(); f.state.done=false; f.state.approvals.push({requestId:f.state.requestId,action:pagesAction,requestSha256:f.state.snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256}); f.state.failApplicationReport=true;
 const apply=await f.run(['helper','poll','--once']); assert.equal(apply.code,1,apply.stderr); assert.equal(f.state.applicationDone,true); assert.notEqual(await fingerprint(join(f.root,'target')),before); assert.deepEqual(f.state.ticket.actions,[pagesAction,configAction].sort()); assert.ok(!f.state.ticket.actions.includes('sync-runtime'));
 const task=join(f.root,'work',f.state.requestId); const stamp=(await stat(join(task,'application-plan.json'))).mtimeMs; f.state.failApplicationReport=true; const replay=await f.run(['helper','poll','--once']); assert.equal(replay.code,1); assert.equal(f.state.applications.length,2); assert.deepEqual(f.state.applications[0],f.state.applications[1]);
 // 已实际提交的同一日志，回放持久applying切点，必须只读核验committed而不重跑apply。
 const applicationPath=join(task,'application.json'); const interrupted=JSON.parse(await readFile(applicationPath,'utf8')); interrupted.phase='applying'; delete interrupted.receipt; await writeFile(applicationPath,JSON.stringify(interrupted));
 const result=await f.run(['helper','poll','--once']); assert.equal(result.code,0,result.stderr); assert.equal(result.data.status,'applied'); assert.equal(result.data.applied,true); assert.equal(f.state.applications.length,3); assert.deepEqual(f.state.applications[0],f.state.applications[2]); assert.equal((await stat(join(task,'application-plan.json'))).mtimeMs,stamp); assert.equal(JSON.parse(await readFile(appid,'utf8')).appid,'__UNI__TEST_ASSISTANT'); assert.equal(await readFile(service,'utf8'),manual);
});

test('管理完整包沿真实CLI助手合并原确认动作，应用及回执重放保留管理来源和手写扩展', {timeout:360000}, async t => {
 const f=await fixture(t,true); const configAction='generate-project-config',pagesAction='generate-all-page';
 assert.equal((await f.bind(['--mode','apply','--allow-actions',configAction+','+pagesAction,'--confirm'])).code,0);
 const appid=join(f.root,'target/frontend/manifest.json'); const manifest=JSON.parse(await readFile(appid,'utf8')); manifest.appid='__UNI__TEST_ASSISTANT'; await writeFile(appid,JSON.stringify(manifest));
 const service=join(f.root,'target/backend/generated/Services/YzRoleService.cs'); await writeFile(service,(await readFile(service,'utf8'))+'\n// 本机手写扩展必须保持\n'); const manual=await readFile(service,'utf8');
 const firstProof={requestId:f.state.requestId,action:configAction,requestSha256:f.state.snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256}; f.state.approvals=[firstProof];
 const before=await fingerprint(join(f.root,'target')); const missing=await f.run(['helper','poll','--once']); assert.equal(missing.code,0,missing.stderr); assert.equal(missing.data.applied,false); assert.ok(missing.data.requiredActions.includes(pagesAction)); assert.equal(await fingerprint(join(f.root,'target')),before); assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/authorize')).length,0);
 f.state.snapshot=f.state.snapshots.find(item=>item.action===pagesAction); f.state.requestId=randomUUID(); f.state.leaseId=randomUUID(); f.state.done=false; f.state.approvals.push({requestId:f.state.requestId,action:pagesAction,requestSha256:f.state.snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256}); f.state.failApplicationReport=true;
 const apply=await f.run(['helper','poll','--once']); assert.equal(apply.code,1,apply.stderr); assert.equal(f.state.applicationDone,true); assert.notEqual(await fingerprint(join(f.root,'target')),before); assert.deepEqual(f.state.ticket.actions,[pagesAction,configAction].sort()); assert.ok(!f.state.ticket.actions.includes('sync-runtime'));
 const task=join(f.root,'work',f.state.requestId); const stamp=(await stat(join(task,'application-plan.json'))).mtimeMs; f.state.failApplicationReport=true; const replay=await f.run(['helper','poll','--once']); assert.equal(replay.code,1); assert.equal(f.state.applications.length,2); assert.deepEqual(f.state.applications[0],f.state.applications[1]);
 // 已实际提交的同一日志，回放持久applying切点，必须只读核验committed而不重跑apply。
 const applicationPath=join(task,'application.json'); const interrupted=JSON.parse(await readFile(applicationPath,'utf8')); interrupted.phase='applying'; delete interrupted.receipt; await writeFile(applicationPath,JSON.stringify(interrupted));
 const result=await f.run(['helper','poll','--once']); assert.equal(result.code,0,result.stderr); assert.equal(result.data.status,'applied'); assert.equal(result.data.applied,true); assert.equal(f.state.applications.length,3); assert.deepEqual(f.state.applications[0],f.state.applications[2]); assert.equal((await stat(join(task,'application-plan.json'))).mtimeMs,stamp); assert.equal(JSON.parse(await readFile(appid,'utf8')).appid,'__UNI__TEST_ASSISTANT'); assert.equal(await readFile(service,'utf8'),manual);
 const packageJson=JSON.parse(await readFile(join(f.root,'target/.metarill-package.json'),'utf8')); assert.equal(packageJson.packageMode,'FullManagementApplication'); assert.equal(packageJson.managementModule.managementAdminTypeId,'2200000000000100001'); assert.ok(packageJson.files.some(file=>file.path==='backend/metadata/application-source.json')); const identity=JSON.parse(await processRun(dotnet,[join(f.root,'cli/Metarill.Cli.dll'),'update','target-identity','--target',join(f.root,'target')])); assert.equal(identity.rootNamespace,'Example.Assistant'); assert.equal(identity.projectId,f.state.projectId);
});

test('已领取且准备完成后撤权复核失败，实际目标仍保持原字节，不运行apply', {timeout:180000}, async t => {
 const f=await fixture(t); assert.equal((await f.bind(['--mode','apply','--allow-actions','generate-project-config,generate-all-page','--confirm'])).code,0);
 f.state.approvals=f.state.snapshots.filter(item=>['generate-project-config','generate-all-page'].includes(item.action)).map(item=>({requestId:item.action===f.state.snapshot.action?f.state.requestId:randomUUID(),action:item.action,requestSha256:item.requestSha256,metadataSha256:item.metadataSha256})); f.state.revokeBeforeVerify=true;
 const before=await fingerprint(join(f.root,'target')); const result=await f.run(['helper','poll','--once']); assert.equal(result.code,1); assert.equal(await fingerprint(join(f.root,'target')),before); assert.equal(f.state.applications.length,0); const state=JSON.parse(await readFile(join(f.root,'work',f.state.requestId,'application.json'),'utf8')); assert.equal(state.phase,'authorized');
});

for(const scenario of ['recoverable','third-state']) test('真实原事务重启恢复：'+scenario+'不重跑apply且不覆盖后来字节',{timeout:180000},async t=>{
 const f=await fixture(t); assert.equal((await f.bind(['--mode','apply','--allow-actions','generate-project-config,generate-all-page','--confirm'])).code,0);
 f.state.approvals=f.state.snapshots.filter(item=>['generate-project-config','generate-all-page'].includes(item.action)).map(item=>({requestId:item.action===f.state.snapshot.action?f.state.requestId:randomUUID(),action:item.action,requestSha256:item.requestSha256,metadataSha256:item.metadataSha256})); f.state.revokeBeforeVerify=true;
 const prepared=await f.run(['helper','poll','--once']); assert.equal(prepared.code,1); const task=join(f.root,'work',f.state.requestId); const appPath=join(task,'application.json'); const app=JSON.parse(await readFile(appPath,'utf8')); assert.equal(app.phase,'authorized');
 await processRun(dotnet,[probe,f.root,source,join(task,'application-plan.json'),scenario]); app.phase='applying'; await writeFile(appPath,JSON.stringify(app));
 const activePath=join(f.root,'target/.local/metarill-updates/active.json'); const active=JSON.parse(await readFile(activePath,'utf8')); const journalPath=join(f.root,'target/.local/metarill-updates/transactions',active.transactionId,'journal.json'); const journal=JSON.parse(await readFile(journalPath,'utf8')); assert.equal(journal.status,'manual-recovery'); const changed=journal.files[0].path; const full=join(f.root,'target',changed); const later=await readFile(full,'utf8');
 const result=await f.run(['helper','poll','--once']); assert.equal(result.code,0,result.stderr); assert.equal(result.data.applied,false); assert.equal(result.data.status,scenario==='recoverable'?'rolled_back':'manual_recovery');
 assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/verify-ticket')).length,1,'恢复不应请求新的apply授权');
 if(scenario==='recoverable') {await assert.rejects(stat(activePath),{code:'ENOENT'}); assert.equal(JSON.parse(await readFile(journalPath,'utf8')).status,'rolled-back');}
 else {assert.equal(await readFile(full,'utf8'),later); assert.match(later,/第三种字节/); assert.equal(JSON.parse(await readFile(journalPath,'utf8')).status,'manual-recovery');}
});

test('本机apply绑定必须再次明确授权动作，非空工作区和旧策略不静默升级',{timeout:180000},async t=>{
 const f=await fixture(t); const invalid=[['--mode','apply','--allow-actions','sync-runtime'],['--allow-actions','sync-runtime'],['--mode','apply','--allow-actions','sync-runtime,sync-runtime','--confirm']];
 for(const options of invalid) {assert.equal((await f.bind(options)).code,1); assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/bind')).length,0);}
 await mkdir(join(f.root,'work')); await writeFile(join(f.root,'work/evidence.txt'),'旧证据保持'); const failed=await f.bind(['--mode','apply','--allow-actions','sync-runtime','--confirm']); assert.equal(failed.code,1); assert.match(failed.stderr,/新的空工作目录/); assert.equal(await readFile(join(f.root,'work/evidence.txt'),'utf8'),'旧证据保持'); assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/bind')).length,0);
});

/** v3原壳发布中断使用真实Updater生成严格日志，助手只能保留人工恢复状态，不能凭同字节重apply。 */
test('原壳已发布但未确认的v3事务回放不误报applied且保留同字节文件',{timeout:180000},async t=>{
 const f=await fixture(t); const actions=['generate-project-config','sync-runtime','generate-all-page']; assert.equal((await f.bind(['--mode','apply','--allow-actions',actions.join(','),'--confirm'])).code,0);
 const shell=join(f.root,'target/frontend/common/project.js'); await rm(shell);
 f.state.approvals=f.state.snapshots.map(item=>({requestId:item.action===f.state.snapshot.action?f.state.requestId:randomUUID(),action:item.action,requestSha256:item.requestSha256,metadataSha256:item.metadataSha256})); f.state.revokeBeforeVerify=true;
 const prepared=await f.run(['helper','poll','--once']); assert.equal(prepared.code,1); const task=join(f.root,'work',f.state.requestId); const appPath=join(task,'application.json'); const app=JSON.parse(await readFile(appPath,'utf8')); assert.equal(app.phase,'authorized');
 const planPath=join(task,'application-plan.json'); const plan=JSON.parse(await readFile(planPath,'utf8')); assert.ok(plan.files.some(file=>file.path==='frontend/common/project.js'&&file.action==='create'&&file.beforeSha256===null));
 await processRun(dotnet,[probe,f.root,source,planPath,'shell-unconfirmed']); app.phase='applying'; await writeFile(appPath,JSON.stringify(app)); const bytes=await readFile(shell); const stamp=(await stat(planPath)).mtimeMs;
 const activePath=join(f.root,'target/.local/metarill-updates/active.json'); const active=JSON.parse(await readFile(activePath,'utf8')); const journalPath=join(f.root,'target/.local/metarill-updates/transactions',active.transactionId,'journal.json'); const journal=JSON.parse(await readFile(journalPath,'utf8')); assert.equal(journal.schemaVersion,3); assert.deepEqual(journal.confirmedFrontendCreates,[]); assert.equal(journal.status,'manual-recovery');
 const result=await f.run(['helper','poll','--once']); assert.equal(result.code,0,result.stderr); assert.equal(result.data.status,'manual_recovery'); assert.equal(result.data.applied,false); assert.deepEqual(await readFile(shell),bytes); assert.equal((await stat(planPath)).mtimeMs,stamp); assert.equal(f.state.applications[0].status,'manual-recovery'); assert.equal(f.state.applications[0].writtenFiles,0); assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/verify-ticket')).length,1); assert.equal(JSON.parse(await readFile(journalPath,'utf8')).status,'manual-recovery'); assert.ok(await stat(activePath));
});

const deviceApply=['--mode','apply','--allow-actions','sync-runtime','--confirm'];
/** 实际C#CLI提供能力和工程归属，本地HTTP替身只确认设备注册协议；不是实际OAuth或源码应用验收。 */
test('真实CLI设备一次关联保持原v1绑定且目标源码逐字不变',{timeout:180000},async t=>{
 const f=await fixture(t);const before=await fingerprint(join(f.root,'target'));const result=await f.bind([...deviceApply,'--device-id','11']);assert.equal(result.code,0,result.stderr);assert.equal(result.data.deviceAssociation.applied,false);assert.equal(result.data.deviceAssociation.matchesCurrentConfiguration,true);
 const profile=(await f.store.read()).profiles.helper.generationAssistant;assert.equal(profile.version,1);assert.ok(!Object.hasOwn(profile,'deviceId'));const intent=JSON.parse(await readFile(join(f.root,'work/device-binding.json'),'utf8'));assert.equal(intent.status,'bound');assert.equal(intent.localBindingSha256,profile.localBindingSha256);
 assert.equal(await fingerprint(join(f.root,'target')),before);const status=await f.run(['helper','device-status','--device-id','11']);assert.equal(status.code,0,status.stderr);assert.equal(status.data.association.bindingId,profile.bindingId);assert.equal(status.data.applied,false);
 const capabilities=JSON.parse(await processRun(dotnet,[join(f.root,'cli/Metarill.Cli.dll'),'update','capabilities']));
 // 单页生成已发布 v3 更新协议，设备关联仍使用上方核对的 v1 绑定结构。
 assert.equal(capabilities.runtimePartsProtocol,2);
 assert.equal(capabilities.uniappPathsProtocol,4);
 assert.equal(capabilities.tableModelProtocol,5);
 assert.deepEqual(capabilities.requestSchemaVersions,[1,2,3,4,5]);
 assert.deepEqual(capabilities.planSchemaVersions,[1,2,3,4,5]);
 const bodies=f.state.requests.filter(item=>item.path.endsWith('/bind-device')).map(item=>item.body);assert.equal(bodies.length,1);for(const body of bodies)assert.ok(Object.values(body).every(value=>value!==f.root&&value!==join(f.root,'target')));
});
test('真实CLI设备请求未知后固定原快照，配置改变不自动登记新范围',{timeout:180000},async t=>{
 const f=await fixture(t);const before=await fingerprint(join(f.root,'target'));f.state.failDeviceBefore=true;const first=await f.bind([...deviceApply,'--device-id','11']);assert.equal(first.code,1);const intentPath=join(f.root,'work/device-binding.json');const original=await readFile(intentPath,'utf8');assert.equal(JSON.parse(original).status,'pending');
 f.state.failDeviceBefore=false;f.state.deviceConfiguration.configurationSha256='e'.repeat(64);const retry=await f.run(['helper','poll','--once']);assert.equal(retry.code,1);const bodies=f.state.requests.filter(item=>item.path.endsWith('/bind-device')).map(item=>item.body);assert.equal(bodies.length,2);assert.deepEqual(bodies[0],bodies[1]);assert.equal(await readFile(intentPath,'utf8'),original);assert.equal(f.state.deviceAssociation,null);assert.equal(await fingerprint(join(f.root,'target')),before);
});
test('真实CLI明确回读旧摘要后换绑，不由新授权自动接管旧设备关联',{timeout:180000},async t=>{
 const f=await fixture(t);assert.equal((await f.bind(deviceApply)).code,0);const before=await fingerprint(join(f.root,'target'));f.state.deviceAssociation={deviceId:'11',projectId:f.state.projectId,bindingId:randomUUID(),associationSha256:'f'.repeat(64),matchesCurrentConfiguration:false};
 const denied=await f.run(['helper','device-bind','--device-id','11','--confirm']);assert.equal(denied.code,1);assert.match(denied.stderr,/helper_device_conflict/);assert.equal(f.state.requests.filter(item=>item.path.endsWith('/bind-device')).length,0);
 const status=await f.run(['helper','device-status','--device-id','11']);assert.equal(status.code,0);assert.equal(status.data.association.matchesCurrentConfiguration,false);
 const replaced=await f.run(['helper','device-bind','--device-id','11','--replace-device-binding',status.data.association.associationSha256,'--confirm']);assert.equal(replaced.code,0,replaced.stderr);assert.equal(replaced.data.bindingId,f.state.binding.bindingId);assert.equal(replaced.data.applied,false);assert.equal(await fingerprint(join(f.root,'target')),before);
});

/** 仅修改独占目标包并按真实字节登记旧运行时，生产源码与共享模板在测试期间保持不变。 */
async function stageOlderRuntime(target){
 const expected={};const packagePath=join(target,'.metarill-package.json');const pack=JSON.parse(await readFile(packagePath,'utf8'));
 const digest=bytes=>createHash('sha256').update(bytes).digest('hex');
 for(const path of ['src/Metarill.Core/Contracts/R.cs','frontend/common/utils.js']){
  const full=join(target,path);expected[path]=await readFile(full);await writeFile(full,Buffer.concat([expected[path],Buffer.from('\n// 独占目标中的原运行时版本。\n')]));pack.files.find(file=>file.path===path).sha256=digest(await readFile(full));
  if(path.startsWith('frontend/')){const markerPath=join(target,'frontend/.metarill-frontend.json');const marker=JSON.parse(await readFile(markerPath,'utf8'));marker.files.find(file=>file.path===path.slice('frontend/'.length)).sha256=digest(await readFile(full));await writeFile(markerPath,JSON.stringify(marker,null,2)+'\n');pack.files.find(file=>file.path==='frontend/.metarill-frontend.json').sha256=digest(await readFile(markerPath))}
 }
 await writeFile(packagePath,JSON.stringify(pack,null,2)+'\n');
 return expected;
}
async function runtimeFixture(t,parts,managed=false){
 const f=await fixture(t,managed);const expected=await stageOlderRuntime(join(f.root,'target'));
 f.state.snapshot=f.state.runtimeSnapshots.find(snapshot=>snapshot.runtimeParts.backend===parts.backend&&snapshot.runtimeParts.frontend===parts.frontend);
 f.state.deviceConfiguration.parts=parts;if(!parts.backend)f.state.deviceConfiguration.backendPathSha256=null;if(!parts.frontend)f.state.deviceConfiguration.frontendPathSha256=null;
 const bound=await f.bind([...deviceApply,'--device-id','11']);assert.equal(bound.code,0,bound.stderr);const config=f.state.deviceConfiguration;
 f.state.runtimeOrigin={device:{accountId:f.state.accountId,deviceId:'11',projectId:f.state.projectId,configurationId:'21',deviceSha256:config.deviceSha256,configurationSha256:config.configurationSha256,parts,backendPathSha256:config.backendPathSha256,frontendPathSha256:config.frontendPathSha256},associationSha256:f.state.deviceAssociation.associationSha256};
 f.state.approvals=[{requestId:f.state.requestId,action:'sync-runtime',requestSha256:f.state.snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256},...f.state.snapshots.filter(snapshot=>snapshot.action!=='sync-runtime').map(snapshot=>({requestId:randomUUID(),action:snapshot.action,requestSha256:snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256}))];
 return {...f,expected};
}
for (const managed of [false,true]) test(`真实CLI v4只应用已确认的前端文件，回执可续传（管理=${managed}）`,{timeout:300000},async t=>{
 const f=await fixture(t,managed),target=join(f.root,'target'),path='frontend/common/utils.js';
 const expected=await stageOlderRuntime(target);
 const otherPaths=['src/Metarill.Core/Contracts/R.cs','backend/metadata/project.json','backend/generated/.metarill-generation.json'];
 const others=await Promise.all(otherPaths.map(file=>readFile(join(target,file))));
 f.state.snapshot=JSON.parse(await readFile(join(f.root,'targeted-runtime-snapshot.json'),'utf8'));
 assert.equal((await f.bind(deviceApply)).code,0);
 f.state.approvals=[{requestId:f.state.requestId,action:'sync-runtime',requestSha256:f.state.snapshot.requestSha256,metadataSha256:f.state.snapshot.metadataSha256}];
 f.state.failApplicationReport=true;
 const first=await f.run(['helper','poll','--once']);assert.equal(first.code,1,first.stderr);
 const folder=join(f.root,'work',f.state.requestId),plan=JSON.parse(await readFile(join(folder,'plan.json'),'utf8'));
 assert.equal(plan.schemaVersion,4);assert.deepEqual(plan.uniappPaths,['common/utils.js']);
 assert.deepEqual(plan.files.filter(file=>file.action!=='preserve'&&file.scope!=='manifest').map(file=>file.path),[path]);
 assert.deepEqual(await readFile(join(target,path)),expected[path]);
 assert.deepEqual(await Promise.all(otherPaths.map(file=>readFile(join(target,file)))),others);
 const applied=await fingerprint(target);
 const retry=await f.run(['helper','poll','--once']);assert.equal(retry.code,0,retry.stderr);assert.equal(retry.data.applied,true);
 assert.equal(await fingerprint(target),applied);assert.deepEqual(f.state.applications[0],f.state.applications[1]);
 assert.equal(f.state.applications[0].planSha256,plan.planSha256);
 assert.ok(f.state.requests.some(request=>request.path.endsWith('/helper/claim')&&request.body.supportsUniappPaths===true));
 assert.ok(f.state.requests.every(request=>!request.path.endsWith('/helper/approvals')));
 await assert.rejects(stat(join(folder,'application-plan.json')),{code:'ENOENT'});
});
/** 比较未选端全部源码及旧归属记录；四份清单允许内部记账，不能替代源码/归属保持断言。 */
async function runtimeUnselected(target,parts){
 const files={};const markers=new Set(['.metarill-package.json','.metarill-management-source.json','frontend/.metarill-frontend.json','backend/generated/.metarill-generation.json']);
 async function walk(path){for(const item of await readdir(path,{withFileTypes:true})){const full=join(path,item.name),name=relative(target,full).replaceAll('\\','/');if(name==='.local'||name.startsWith('.local/'))continue;if(item.isDirectory())await walk(full);else if(!markers.has(name)&&!(name.startsWith('frontend/')?parts.frontend:parts.backend))files[name]=createHash('sha256').update(await readFile(full)).digest('hex')}}
 await walk(target);const pack=JSON.parse(await readFile(join(target,'.metarill-package.json'),'utf8'));const front=JSON.parse(await readFile(join(target,'frontend/.metarill-frontend.json'),'utf8'));
 return {files,packageOwners:pack.files.filter(file=>!markers.has(file.path)&&!(file.path.startsWith('frontend/')?parts.frontend:parts.backend)).sort((a,b)=>a.path.localeCompare(b.path)),frontendOwners:parts.frontend?[]:front.files.sort((a,b)=>a.path.localeCompare(b.path))};
}
for(const managed of [false,true])for(const parts of [{backend:true,frontend:false},{backend:false,frontend:true},{backend:true,frontend:true}])test(`真实CLI v2沿原计划应用：管理=${managed} 后端=${parts.backend} 前端=${parts.frontend}`,{timeout:300000},async t=>{
 const f=await runtimeFixture(t,parts,managed),target=join(f.root,'target');const excluded=await runtimeUnselected(target,parts);const intent=await readFile(join(f.root,'work/device-binding.json'),'utf8');
 const result=await f.run(['helper','poll','--once']);assert.equal(result.code,0,result.stderr);assert.equal(result.data.applied,true);assert.equal(f.state.applications.length,1);
 const task=join(f.root,'work',f.state.requestId),plan=JSON.parse(await readFile(join(task,'plan.json'),'utf8')),application=JSON.parse(await readFile(join(task,'application.json'),'utf8'));
 assert.equal(plan.schemaVersion,2);assert.deepEqual(plan.runtimeParts,parts);assert.equal(application.planPath,join(task,'plan.json'));assert.equal(application.schemaVersion,2);assert.equal(application.authorization.planSha256,f.state.reports[0].planSha256);assert.equal(application.authorization.planSha256,plan.planSha256);assert.deepEqual(application.authorization.actions,['sync-runtime']);assert.deepEqual(application.authorization.requestIds,[f.state.requestId]);await assert.rejects(stat(join(task,'application-plan.json')),{code:'ENOENT'});
 assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/approvals')).length,0);assert.deepEqual(await runtimeUnselected(target,parts),excluded);assert.equal(await readFile(join(f.root,'work/device-binding.json'),'utf8'),intent);
 for(const [path,bytes] of Object.entries(f.expected))if(path.startsWith('frontend/')?parts.frontend:parts.backend)assert.deepEqual(await readFile(join(target,path)),bytes);
});
test('真实CLI v2回执未知后沿原plan恢复，不重新预览或应用',{timeout:300000},async t=>{
 const f=await runtimeFixture(t,{backend:true,frontend:false}),target=join(f.root,'target');f.state.failApplicationReport=true;const first=await f.run(['helper','poll','--once']);assert.equal(first.code,1);
 const task=join(f.root,'work',f.state.requestId),planPath=join(task,'plan.json'),statePath=join(task,'application.json'),stamp=(await stat(planPath)).mtimeMs;const applied=await fingerprint(target);
 const state=JSON.parse(await readFile(statePath,'utf8'));state.phase='applying';delete state.receipt;await writeFile(statePath,JSON.stringify(state));
 const result=await f.run(['helper','poll','--once']);assert.equal(result.code,0,result.stderr);assert.equal(result.data.applied,true);assert.equal(await fingerprint(target),applied);assert.equal((await stat(planPath)).mtimeMs,stamp);assert.equal(f.state.requests.filter(item=>item.path.endsWith('/helper/verify-ticket')).length,1);assert.deepEqual(f.state.applications[0],f.state.applications[1]);
});
test('真实CLI v2设备意图不匹配时不准备、不应用、不自动换绑',{timeout:300000},async t=>{
 const f=await runtimeFixture(t,{backend:false,frontend:true}),before=await fingerprint(join(f.root,'target'));f.state.runtimeOrigin.associationSha256='e'.repeat(64);
 const count=f.state.requests.filter(item=>item.path.endsWith('/bind-device')).length;const result=await f.run(['helper','poll','--once']);assert.equal(result.code,1);assert.match(result.stderr,/helper_runtime_device_changed/);assert.equal(await fingerprint(join(f.root,'target')),before);assert.equal(f.state.reports.length,0);assert.equal(f.state.applications.length,0);assert.equal(f.state.requests.filter(item=>item.path.endsWith('/bind-device')).length,count);await assert.rejects(stat(join(f.root,'work',f.state.requestId)),{code:'ENOENT'});
});
