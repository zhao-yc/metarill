import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { mountGenerated, plain, useOriginalVisibility } from './GeneratedOriginalVueHarness.mjs'

const frontend=join(process.argv[2],'frontend')
const runtimeDirectory=join(frontend,'common/yzp_runtime')
const load=filename=>readFile(join(frontend,'pages/yzp',filename),'utf8')
const detail=await load('summary_form-detail-102.vue')
const targetImport=detail.match(/import OriginalSelection39 from ['"]@\/pages\/yzp\/([^'"]+)['"]/)
assert.ok(targetImport)
const listing=await load(targetImport[1])
const form=mountGenerated(detail,{},{},{runtimeDirectory})
const nameRule=process.argv[3]==='name-rule'
if (nameRule) useOriginalVisibility(form, runtimeDirectory)
const textParent=process.argv[3]==='text-parent'
const int32Parent=process.argv[3]==='int32-parent'
const [parentA,parentB]=int32Parent?[2147483646,2147483647]:textParent?['\u00a0','\u202f']:['9007199254742000','9007199254742001']
const value='9007199254740997'
let target
try {
 await form.flush()
 form.state.openSelect39()
 await form.flush()
 assert.equal(form.targets.length,0)
 assert.match(form.dialogs.at(-1).content,/先选择或保存父记录/)
 // INT 父值按实际位宽检查，并且不接收会被宽松数值解析改变的值。
 for (const invalid of int32Parent?[2147483648,'0007','42\n']:textParent?['\u001c ']:['0007']) {
  form.state.entity.reviewCountryId=invalid
  form.state.openSelect39()
  await form.flush()
  assert.equal(form.targets.length,0)
  assert.match(form.dialogs.at(-1).content,/先选择或保存父记录/)
 }
 form.state.entity.reviewCountryId=parentA
 form.state.openSelect39()
 await form.flush()
 const earlier=form.targets.at(-1)
 assert.ok(earlier,'有效父键应打开原单选列表')
 assert.equal(earlier.parent_id,String(parentA))
 form.state.entity.reviewCountryId=parentB
 await form.flush()
 earlier.confirm({id:'9',name:'旧父级',countryLabel:'旧父级'})
 await form.flush()
 assert.ok(!form.state.entity.reviewId)

 form.state.openSelect39()
 await form.flush()
 const current=form.targets.at(-1)
 assert.equal(current.parent_id,String(parentB))
 const { parent_id,selectedNameField }=current.$props
 target=mountGenerated(listing,{parent_id},{},{runtimeDirectory})
 await target.flush()
 const page=target.pages().at(-1)
 assert.equal(page.options.data.parentId,String(parentB))
 const chosen={id:value,[selectedNameField]:'当前候选'}
 target.respond(page,{records:[chosen],total:1,pages:1})
 await target.flush()
 target.state.selectThis(target.state.list[0])
 const receipt=target.events.find(event=>event[0]==='onPopSelect')
 current.confirm(receipt[1])
 await form.flush()
 assert.equal(form.state.entity.reviewId,value)
 const label=({countryLabel:'reviewCountryLabel',countryName:'reviewCountryName'})[selectedNameField]||'reviewName'
 assert.equal(form.state.entity[label],'当前候选')
 if (nameRule) {
  // 等待原详情启用字段显隐，首次有效回显后分组可见且必填提示进入原表单。
  await delay(330)
  await form.flush()
  assert.deepEqual(plain(form.state.visibleDetailGroups).map(group=>group.key),['selection'])
  assert.match(detail, /name='reviewNotes' required/)
  assert.equal(form.state.customerButtonShow63,true)
  assert.equal(form.state.readOnlyCondition,false)
  form.state.openSelect39()
  await form.flush()
  form.targets.at(-1).confirm({id:value,name:'只读候选'})
  await form.flush()
  assert.equal(form.state.readOnlyCondition,true)
  assert.equal(form.state.customerButtonShow63,false)
  assert.deepEqual(plain(form.state.visibleDetailGroups),[])
  // 还原选中回显，继续原按钮请求契约检查。
  form.state.entity[label]='当前候选'
  await form.flush()
 }

 form.state.customerButtonHandler63()
 form.dialogs.at(-1).success({confirm:true})
 await form.flush()
 const command=form.requests.find(entry=>entry.options.url==='/admin/sys/config_button/execute')
 const values=plain(command.options.data.entity)
 assert.equal(values.reviewId,value)
 assert.equal(values[label],'当前候选')
 assert.equal(values.reviewCountryId,parentB)
 assert.equal(form.writes().length,0)
} finally {
 target?.app.unmount()
 form.app.unmount()
}
