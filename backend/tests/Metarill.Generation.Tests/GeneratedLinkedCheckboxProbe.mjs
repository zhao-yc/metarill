import assert from 'node:assert/strict'
import {readFile} from 'node:fs/promises'
import {join} from 'node:path'
import {mountGenerated,plain} from './GeneratedOriginalVueHarness.mjs'

const frontend = join(process.argv[2], 'frontend')
const runtimeDirectory = join(frontend, 'common/yzp_runtime')
const source=await readFile(join(frontend,'pages/yzp/gs_single_source-detail-201.vue'),'utf8')
const id='9007199254746001',first='9007199254745001',second='9007199254745002'
const row=(id,name)=>({id,value:id,name,text:name})
const candidates=page=>page.requests.filter(request=>request.options.url.endsWith('/findNameIdChecked2204'))

for(const existing of [true,false]){
 const f=mountGenerated(source,{},existing?{id}:{},{runtimeDirectory})
 try{
  if(existing){
   // 让自动回传和复选观察器都先运行，真实详情请求仍等待服务端返回。
   await f.flush()
   assert.equal(candidates(f).length,0,'取得实际VO前不得用新增默认值查询')
   f.respond(f.requests.find(request=>request.options.url.includes('/detail/')),{id,name:'来源',segment:9,checkedIds:[first],checkedNames:['甲']})
  }
  await f.flush()
  const [initial]=candidates(f)
  assert.equal(candidates(f).length,1,'首次应按实际记录或新增默认值只查一次')
  assert.deepEqual(plain(initial.options.data.formParameters),{gsSingleSource:{segment:existing?9:1}})

  f.state.entity.segment=''
  assert.equal(initial.options.isCurrent(),false,'清空时旧候选立即失效')
  await f.flush()
  assert.equal(candidates(f).length,1,'空数字编辑值不发请求')
  f.state.entity.segment='2'
  assert.equal(initial.options.isCurrent(),false,'字段变动即失效，早于Vue刷新队列')
  await f.flush()
  const changed=candidates(f).at(-1)
  assert.equal(candidates(f).length,2,'联动变更只查一次')
  assert.deepEqual(plain(changed.options.data.formParameters),{gsSingleSource:{segment:'2'}})
  f.respond(changed,[row(second,'乙')])
  f.respond(initial,[row(first,'旧条件迟到')])
  await f.flush()
  assert.deepEqual(plain(f.state.checkedIdsList),[row(second,'乙')])
  assert.deepEqual(plain(f.state.entity.checkedIds),existing?[first]:[])
  assert.equal(f.writes().length,0)
  assert.equal(f.dialogs.length,0)
 }finally{f.app.unmount()}
}

const f=mountGenerated(source,{},{id},{runtimeDirectory})
try{
 f.setPermission(false)
 f.respond(f.requests.find(request=>request.options.url.includes('/detail/')),{id,name:'只读',segment:1,checkedIds:[first],checkedNames:['甲']})
 await f.flush()
 assert.equal(candidates(f).length,0,'只读详情不请求编辑候选')
}finally{f.app.unmount()}

// 原列表向复选候选传递当前筛选分组，旧分组的回执不能恢复已经清除的候选。
const listSource = await readFile(join(frontend, 'pages/yzp/gs_single_source-list-201.vue'), 'utf8')
const list = mountGenerated(listSource, {}, {}, {runtimeDirectory})
try {
 await list.flush()
 assert.equal(candidates(list).length, 0)
 list.state.filters.segment = '9'
 await list.flush()
 const [initial] = candidates(list)
 assert.equal(candidates(list).length, 1)
 assert.deepEqual(plain(initial.options.data.formParameters), {gsSingleSource:{segment:'9'}})
 list.respond(initial, [row(first, '甲')])
 assert.deepEqual(plain(list.state.checked__list), [row(first, '甲')])
 list.state.filters.checkedIds = first
 list.state.filterList()
 assert.equal(list.pages().at(-1).options.data.filters.checkedIds, first)

 list.state.filters.segment = '2'
 await list.flush()
 const current = candidates(list).at(-1)
 assert.equal(candidates(list).length, 2)
 assert.equal(initial.aborted, true)
 assert.equal(list.state.filters.checkedIds, undefined)
 assert.deepEqual(plain(current.options.data.formParameters), {gsSingleSource:{segment:'2'}})
 list.respond(current, [row(second, '乙')])
 list.respond(initial, [row(first, '旧分组')])
 assert.deepEqual(plain(list.state.checked__list), [row(second, '乙')])
} finally {
 list.app.unmount()
}
