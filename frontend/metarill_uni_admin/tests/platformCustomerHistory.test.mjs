import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import { mountGenerated } from '../../../backend/tests/Metarill.Generation.Tests/GeneratedOriginalVueHarness.mjs'

const customer='2071000000000001005', payment='2116392805189423104'
const parent='9007199254740993', record='9007199254740995'
const customerDetail=await page('project_customer-detail-'+customer)
const paymentList=await page('project_payment_record-list-'+payment)
const paymentDetail=await page('project_payment_record-detail-'+payment)
const routes=JSON.parse(await readFile(new URL('../pages.json',import.meta.url),'utf8')).pages

function page(name) {
 const path='pages/yzp/'+name+'.vue'
 return readFile(new URL('../'+path,import.meta.url),'utf8')
}

test('客户详情保留原付款子页和弹窗接线',()=>{
 for(const [table,id] of [['project_customer',customer],['project_payment_record',payment]])
  for(const role of ['detail','list'])
   assert.equal(routes.filter(route=>route.path==='pages/yzp/'+table+'-'+role+'-'+id).length,1)
 assert.match(customerDetail,/project_payment_record-list-2116392805189423104.vue/)
 assert.match(customerDetail,/:parent_id='id'[^>]*:child_page_open_type='2'/)
 assert.deepEqual([...paymentList.matchAll(/<uni-th >(.*?)<\/uni-th>/g)].map(match=>match[1]),
  ['合同','付款日期','付款金额','付款方式','银行流水','流水号'])
})

test('客户付款列表带原字符串父 ID，完整保留金额和页脚',async()=>{
 const f=mountGenerated(paymentList,{parent_id:parent,parent_page_sn:customer,is_son_page:true,child_page_open_type:2},{})
 try {
  const first=f.pages().at(-1)
  assert.equal(first.options.url,'/admin/auto/project_payment_record/'+payment+'/page')
  assert.equal(first.options.data.parentId,parent)
  f.respondDecimalJson(first,`{"code":200,"data":{"records":[{"id":"${record}","paymentAmount":90071992547409.93,"projectContractName":"旧合同","bankTransactionTransactionNo":"流水甲"}],"total":"1","pages":"1"},"map":{"statistics":{"paymentAmount":{"currentPage":90071992547409.93,"total":90071992547409.93}}}}`)
  await f.flush()
  assert.equal(f.state.list[0].id,record)
  assert.equal(f.state.list[0].paymentAmount,'90071992547409.93')
  assert.equal(f.state.statistics.paymentAmount.total,'90071992547409.93')
  assert.match(f.text(),/旧合同/)
  assert.match(f.text(),/流水甲/)
  f.state.toDetail(record)
  await f.flush()
  assert.equal(f.state.childDetailPopupId,record)
 } finally { f.app.unmount() }
})

test('原只读付款详情回显名称与凭证，不加载编辑候选',async()=>{
 const f=mountGenerated(paymentDetail,{}, {id:record,parent_id:parent,parent_page_sn:customer})
 try {
  const req=f.requests.find(request=>request.options.url.includes('/detail/'+record))
  assert.equal(req.options.url,'/admin/auto/project_payment_record/'+payment+'/detail/'+record+'?parentId='+parent)
  const attachment={name:'合成回款凭证',url:'/fixture/voucher.pdf'}
  f.respond(req,{id:record,projectContractName:'旧合同',projectCustomerName:'旧客户',
   bankTransactionTransactionNo:'旧流水',paymentVoucher:[attachment]})
  await f.flush()
  assert.equal(f.state.readOnlyCondition,true)
  assert.deepEqual(f.state.entity.paymentVoucher,[attachment])
  assert.match(f.text(),/旧合同/)
  assert.match(f.text(),/旧客户/)
  assert.match(f.text(),/旧流水/)
  assert.ok(!f.requests.some(request=>request.options.url.includes('findNameId')))
 } finally { f.app.unmount() }
})

test('原客户详情保存沿用 add 入口和原字段',async()=>{
 const f=mountGenerated(customerDetail,{}, {})
 try {
  await f.flush()
  f.state.entity.name='合成客户'
  f.state.entity.contactPhone='00123456789'
  await f.state.saveEntity()
  await f.flush()
  const request=f.writes().at(-1)
  assert.equal(request.options.url,'/admin/auto/project_customer/'+customer+'/add')
  assert.equal(request.options.data.name,'合成客户')
  assert.equal(request.options.data.contactPhone,'00123456789')
  assert.ok(!Object.hasOwn(request.options.data,'projectPaymentRecord'))
 } finally { f.app.unmount() }
})
