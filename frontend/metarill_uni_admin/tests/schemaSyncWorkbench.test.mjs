import test from 'node:test'
import assert from 'node:assert/strict'
import { createSchemaSyncWorkbench } from '../common/schemaSyncWorkbench.js'
const copy=value=>JSON.parse(JSON.stringify(value))
const plan={id:'original',provider:'mysql',database:'metarill_test',beforeFingerprint:'a',desiredFingerprint:'b',changes:[{kind:'AddColumn',table:'test',column:'name',sql:'ALTER TABLE test ADD name varchar(50)'}],future:{keep:true}}
const ok=data=>({code:200,data})
const journal={planId:plan.id,database:plan.database,succeeded:true,appliedStatements:1}
function fixture({confirm=async()=>true,apply=async()=>ok(journal),verify=async()=>ok({...plan,id:'verification',changes:[]}),isCurrent=()=>true}={}){
 const calls=[];let previews=0
 const workbench=createSchemaSyncWorkbench({projectId:'777',tableId:'888',confirm,isCurrent,request:async(url,body)=>{
  calls.push({url,body:copy(body)})
  if(url.endsWith('/apply'))return apply(body)
  return ++previews===1?ok(copy(plan)):verify()
 }})
 return {workbench,calls}
}
test('执行前须预览并确认，完整计划原样传输，执行后只核验一次且不能重复提交',async()=>{
 const {workbench,calls}=fixture({confirm:async shown=>{shown.changes[0].sql='不能污染计划';return true}})
 await workbench.apply();assert.equal(calls.length,0)
 await workbench.preview();workbench.getState().plan.changes[0].sql='展示不能污染计划'
 await Promise.all([workbench.apply(),workbench.apply()])
 assert.deepEqual(calls.map(c=>c.url),['/admin/sys/database/preview','/admin/sys/database/apply','/admin/sys/database/preview'])
 assert.deepEqual(calls[1].body,{projectId:'777',plan})
 assert.deepEqual(calls[0].body,{projectId:'777',tableId:'888'})
 assert.equal(workbench.getState().phase,'complete');assert.deepEqual(workbench.getState().journal,journal)
 await workbench.apply();assert.equal(calls.length,3)
})
test('取消确认不提交，零差异也不能提交',async()=>{
 const {workbench,calls}=fixture({confirm:async()=>false});await workbench.preview();await workbench.apply();assert.equal(calls.length,1);assert.equal(workbench.getState().phase,'ready')
 const empty=createSchemaSyncWorkbench({projectId:'777',request:async()=>ok({...plan,changes:[]}),confirm:()=>assert.fail('零差异无需确认')});await empty.preview();await empty.apply();assert.equal(empty.getState().phase,'ready')
})
test('业务失败保存执行记录并重新预览，剩余差异不能自动重试',async()=>{
 const failed={...journal,succeeded:false,appliedStatements:1,error:'执行失败'}
 const {workbench,calls}=fixture({apply:async()=>({code:500,msg:'部分DDL失败',map:{result:failed}}),verify:async()=>ok({...plan,id:'remaining'})})
 await workbench.preview();await workbench.apply();await workbench.apply()
 assert.equal(calls.length,3);assert.equal(workbench.getState().phase,'error');assert.deepEqual(workbench.getState().journal,failed);assert.match(workbench.getState().error,/不会自动重试/)
})
test('失败记录可以保留实际执行数，零差异核验仍保留失败状态', async () => {
 const failed = { ...journal, succeeded: false, error: '读取核验失败' }
 const { workbench, calls } = fixture({ apply: async () => ({ code: 500, msg: '核验失败', map: { result: failed } }) })
 await workbench.preview()
 await workbench.apply()
 const state = workbench.getState()
 assert.equal(state.phase, 'error')
 assert.deepEqual(state.journal, failed)
 assert.deepEqual(state.verification.changes, [])
 assert.match(state.message, /请核对执行日志/)
 assert.equal(calls.length, 3)
})

test('网络结果未知同样再预览一次，核验失败也不重试执行',async()=>{
 const {workbench,calls}=fixture({apply:async()=>{throw new Error('网络断开')},verify:async()=>{throw new Error('读取失败')}})
 await workbench.preview();await workbench.apply();assert.equal(calls.length,3);assert.equal(workbench.getState().phase,'error');assert.match(workbench.getState().error,/核验失败/)
})
test('登录/项目变化与离开页面后不再确认执行或提交迟到响应',async()=>{
 let current=true,release;const {workbench,calls}=fixture({isCurrent:()=>current,confirm:()=>new Promise(resolve=>{release=resolve})})
 await workbench.preview();const applying=workbench.apply();current=false;release(true);await applying;assert.equal(calls.length,1)
 const other=fixture();await other.workbench.preview();other.workbench.dispose();await other.workbench.apply();assert.equal(other.calls.length,1)
})
test('执行中的预览/重复点击被隔离，核验有差异必须显式重新预览',async()=>{
 let finish;const {workbench,calls}=fixture({apply:()=>new Promise(resolve=>{finish=resolve}),verify:async()=>ok({...plan,id:'verification'})})
 await workbench.preview();const applying=workbench.apply();await Promise.resolve();await workbench.preview();await workbench.apply();finish(ok(journal));await applying
 assert.equal(calls.length,3);assert.equal(workbench.getState().phase,'error');await workbench.apply();assert.equal(calls.length,3)
})

test('定向删除只确认所选字段的原计划，执行后按相同范围核验',async()=>{
 const requests=[]
 const scope={projectId:'777',operation:'dropColumn',objectId:'9007199254740993'}
 const drop={...plan,id:'8'.repeat(32),changes:[{kind:'dropColumn',table:'test',column:'name',sql:'ALTER TABLE test DROP COLUMN name'}]}
 const confirmation='0A'.repeat(32)
 const workbench=createSchemaSyncWorkbench({...scope,tableId:'888',
  confirm:async shown=>{shown.id='9'.repeat(32);shown.changes[0].sql='展示副本';return true},
  request:async(url,body)=>{
   requests.push({url,body:copy(body)})
   if(url.endsWith('/apply'))return ok({...journal,planId:drop.id})
   return ok({plan:requests.length===1?drop:{...drop,id:'9'.repeat(32),changes:[]},confirmation})
  }})
 await workbench.preview()
 assert.deepEqual(workbench.getState().plan,drop)
 assert.equal(JSON.stringify(workbench.getState()).includes(confirmation),false)
 await Promise.all([workbench.apply(),workbench.apply()])
 assert.deepEqual(requests,[
  {url:'/admin/sys/database/operation/preview',body:scope},
  {url:'/admin/sys/database/operation/apply',body:{...scope,planId:drop.id,confirmation}},
  {url:'/admin/sys/database/operation/preview',body:scope}
 ])
 assert.equal(workbench.getState().phase,'complete')
 assert.match(workbench.getState().message,/所选操作已无差异/)
})

test('缺少定向范围或服务端确认信息时不退回整表同步',async()=>{
 assert.throws(()=>createSchemaSyncWorkbench({projectId:'777',operation:'dropTable'}),/定向结构操作/)
 assert.throws(()=>createSchemaSyncWorkbench({projectId:'777',objectId:'8'}),/定向结构操作/)
 assert.throws(()=>createSchemaSyncWorkbench({projectId:'777',operation:'unknown',objectId:'8'}),/定向结构操作/)
 const calls=[]
 const workbench=createSchemaSyncWorkbench({projectId:'777',operation:'dropTable',objectId:'8',
  confirm:()=>assert.fail('无合法确认信息，不允许弹确认'),
  request:async url=>{calls.push(url);return ok({plan:{...plan,id:'8'.repeat(32)}})}})
 await workbench.preview();await workbench.apply()
 assert.deepEqual(calls,['/admin/sys/database/operation/preview'])
 assert.equal(workbench.getState().phase,'error')
})


test('只认可本次计划和数据库的完整执行回执，仍读取同范围核验', async () => {
 for (const invalid of [
  { ...journal, planId: 'other' },
  { ...journal, database: 'other' },
  { ...journal, appliedStatements: 0 },
  { ...journal, appliedStatements: 2 },
  { ...journal, appliedStatements: '1' }
 ]) {
  const { workbench, calls } = fixture({ apply: async () => ok(invalid) })
  await workbench.preview()
  await workbench.apply()
  const state = workbench.getState()
  assert.equal(state.phase, 'error')
  assert.equal(state.journal, null)
  assert.equal(state.verification.database, plan.database)
  assert.match(state.error, /执行记录与已确认的结构计划不一致/)
  await workbench.apply()
  assert.equal(calls.length, 3)
 }
})

test('目标、配置变化或重复回放的核验计划不会证明原结构同步成功', async () => {
 for (const drift of [
  { database: 'other' }, { provider: 'other' }, { desiredFingerprint: 'updated' }, { id: plan.id }
 ]) {
  const { workbench, calls } = fixture({ verify: async () => ok({ ...plan, id: 'verification', changes: [], ...drift }) })
  await workbench.preview()
  await workbench.apply()
  const state = workbench.getState()
  assert.equal(state.phase, 'error')
  assert.deepEqual(state.journal, journal)
  assert.equal(state.verification, null)
  assert.equal(state.message, '')
  assert.match(state.error, /执行后核验失败/)
  assert.equal(calls.length, 3)
 }
})

test('预览缺少数据库、配置摘要或 SQL 时不能弹出确认', async () => {
 for (const invalid of [
  { ...plan, database: undefined },
  { ...plan, provider: '' },
  { ...plan, desiredFingerprint: undefined },
  { ...plan, changes: [{ ...plan.changes[0], sql: ' ' }] }
 ]) {
  const workbench = createSchemaSyncWorkbench({ projectId: '777',
   request: async url => { assert.match(url, /\/preview$/); return ok(invalid) },
   confirm: () => assert.fail('无效预览不能弹出确认')
  })
  await workbench.preview()
  assert.equal(workbench.getState().phase, 'error')
  assert.equal(workbench.getState().plan, null)
  await workbench.apply()
 }
})
