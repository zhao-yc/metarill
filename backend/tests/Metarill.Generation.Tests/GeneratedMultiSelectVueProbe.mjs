import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { createRequire } from 'node:module'
import { mountGenerated,plain } from './GeneratedOriginalVueHarness.mjs'
const source=await readFile(join(process.argv[2],'frontend/pages/yzp/relation_source-detail-201.vue'),'utf8'),longId='9007199254740993',parentId='9007199254742001'
const frontend = new URL('../../../frontend/metarill_uni_admin/', import.meta.url)
const require = createRequire(new URL('package.json', frontend))
const { parse } = require('@vue/compiler-sfc')
const { compile } = require('vue')
const { appearanceTokens } = await import(new URL('common/yzp_runtime/appearanceTheme.mjs', frontend))
const { default: appearanceDefault } = await import(new URL('common/yzp_runtime/appearanceDefault.mjs', frontend))
const reader = await readFile(new URL('common/yzp_runtime/relationReadValues.js', frontend), 'utf8')
const { relationArray } = await import('data:text/javascript,' + encodeURIComponent(reader))
const summarySource = await readFile(new URL('components/yzp-multi-select-summary/yzp-multi-select-summary.vue', frontend), 'utf8')
const { descriptor, errors } = parse(summarySource)
assert.deepEqual(errors, [])
const script = descriptor.script.content.replace(/^import .*$/gm, '').replace('export default', 'return')
const summary = new Function('defaultAppearanceColor', 'appearanceTokens', 'relationArray', script)(appearanceDefault, appearanceTokens, relationArray)
summary.render = compile(descriptor.template.content)

function findButton(node) {
 if (node.props.class?.split(/\s+/).includes('yzp-multi-select-summary__button')) return node
 return node.children.map(findButton).find(Boolean)
}

/** 实际生成原详情并挂载，使用原摘要组件，目标组件提供原 props 和事件。 */
function fixture() {
 const f = mountGenerated(source, {}, { id: '9007199254748888', parent_id: parentId }, { components: { 'yzp-multi-select-summary': summary } })
 f.respond(f.requests.find(item => item.options.url.includes('/detail/')), { id: '9007199254748888', name: '源记录', targetIds: [longId], targetNames: ['历史名称'] })
 f.state.changes = {}
 return {
  ...f,
  async open(key) {
   await f.flush()
   const button = findButton(f.tree)
   assert.ok(button)
   const previous = f.targets.length
   if (key) {
    const event = { key, preventDefault() {} }
    for (const handler of [].concat(button.props.onKeydown)) handler(event)
   } else button.props.onClick()
   await f.flush()
   assert.equal(f.targets.length, previous + 1)
   return f.targets.at(-1)
  }
 }
}
{
 const f=fixture();try{
 assert.equal(f.state.readonlyDisplayText(['甲',null,'乙']),'甲、乙');assert.equal(f.state.readonlyDisplayText('["历史甲","历史乙"]'),'历史甲、历史乙');assert.equal(f.state.multiSelectionText({targetIds:[longId],targetNames:null},'targetIds'),longId)
 await f.flush();assert.match(f.text(),/已选 1 项.*历史名称/);const target=await f.open('Enter');assert.deepEqual(plain(target.selectedIds),[longId]);assert.deepEqual(plain(target.selectedNames),['历史名称']);assert.equal(target.selectedNameField,'name');assert.equal(target.parent_id,parentId);target.cancel();await f.flush();assert.deepEqual(plain(f.state.entity.targetIds),[longId]);assert.deepEqual(plain(f.state.entity.targetNames),['历史名称']);assert.deepEqual(plain(f.state.changes),{})
 const selected=await f.open();selected.confirm([{id:longId,name:'服务端当前名称',ignored:'不写任意字段'},{id:'2',name:null}]);await f.flush();assert.deepEqual(plain(f.state.entity.targetIds),[longId,'2']);assert.deepEqual(plain(f.state.entity.targetNames),['服务端当前名称',null]);assert.deepEqual(Object.keys(f.state.changes),['targetIds']);assert.equal(f.state.entity.ignored,undefined);assert.equal(f.state.multiSelectionField,'');assert.match(f.text(),/已选 2 项.*服务端当前名称.*名称暂不可用/)
 f.state.changes={};(await f.open()).confirm([{id:longId,name:'同ID实时名称'},{id:'2',name:null}]);await f.flush();assert.deepEqual(plain(f.state.changes.targetIds),[longId,'2']);assert.equal(f.state.changes.targetNames,undefined);(await f.open()).confirm([]);await f.flush();assert.deepEqual(plain(f.state.entity.targetIds),[]);assert.deepEqual(plain(f.state.entity.targetNames),[]);assert.match(f.text(),/未选择/);assert.equal(f.writes().length,0)
 }finally{f.app.unmount()}
 console.log('通过：原弹层props/events、确认关闭、取消不写、完整row[]/长ID、名称仅回显、同IDfresh与空选')
}
{
 const f=fixture();try{
 const target=await f.open();f.setProps({parentReadOnlyCondition:true});await f.flush();assert.equal(target.parentReadOnlyCondition,true);assert.equal(findButton(f.tree),undefined);target.confirm([{id:'2',name:'只读回执'}]);await f.flush();assert.deepEqual(plain(f.state.entity.targetIds),[longId]);assert.deepEqual(plain(f.state.changes),{});f.setProps({parentReadOnlyCondition:false});await f.flush()
 const late=await f.open();f.storage.sysParams={yzProjectId:'另一项目'};late.confirm([{id:'2',name:'旧项目回执'}]);await f.flush();assert.deepEqual(plain(f.state.entity.targetIds),[longId]);f.storage.sysParams={yzProjectId:'100'}
 const duplicate=await f.open();f.state.onPopSelect25([{id:'2',name:'重复甲'},{id:'2',name:'重复乙'}]);await f.flush();assert.deepEqual(plain(f.state.changes),{});assert.match(f.state.multiSelectionError,/不重复/);duplicate.cancel();await f.flush()
 await f.open();f.state.onPopSelect25([{id:'2'}]);await f.flush();assert.deepEqual(plain(f.state.changes),{});assert.match(f.state.multiSelectionError,/完整/);f.state.onPopClose25();const old=await f.open();f.app.unmount();old.confirm([{id:'2',name:'卸载回执'}]);assert.deepEqual(plain(f.state.entity.targetIds),[longId]);assert.equal(f.subscriptions.size,0)
 }finally{if(f.state._alive)f.app.unmount()}
 console.log('通过：原父只读、项目切换/卸载迟到、重复和不完整回执均不写')
}
if (process.argv[3]) {
 const f=fixture()
 try {
  const int32=process.argv[3]==='int32',label=int32?-2147483648:'-9007199254740993'
  ;(await f.open()).confirm([{id:longId,name:label},{id:'2',name:null}]);await f.flush()
  assert.deepEqual(plain(f.state.entity.targetNames),[String(label),null])
  assert.deepEqual(plain(f.state.changes),{targetIds:[longId,'2']})
  f.state.changes={}
  const reopened=await f.open()
  reopened.confirm([{id:'2',name:int32?2147483648:9007199254740992}]);await f.flush()
  assert.deepEqual(plain(f.state.changes),{})
 } finally {f.app.unmount()}
 console.log('通过：整数名称转文本，bigint 保留精度，非合同数字回执拒绝')
}
