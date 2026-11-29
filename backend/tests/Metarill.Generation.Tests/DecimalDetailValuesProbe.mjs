import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { mountGenerated,plain } from './GeneratedOriginalVueHarness.mjs'
const root=process.argv[2],longId='9007199254740993',parentId='9007199254742000'
const detail=await readFile(join(root,'frontend/pages/yzp/customer-detail-101.vue'),'utf8')
const decimalFields={amount:false,fee:true,price:true}

{
 const f=mountGenerated(detail,{}, {parent_id:parentId});try{
  const amount='12345678901234567890.12345678'
  assert.equal(f.state.entity.amount,amount)
  assert.equal(f.state.entity.price,'-9007199254740993.51')
  assert.deepEqual(plain(f.state.feeRange).map(option=>option.value),['1','1','9007199254740993.5','9007199254740993.51'])
  assert.deepEqual(plain(f.state.priceRange).map(option=>option.value),['-9007199254740993.5','-9007199254740993.51'])
  f.state.entity.fee=f.state.feeRange[3].value
  f.state.saveEntity();await f.flush()
  const add=f.writes().at(-1)
  assert.match(add.options.url,/\/add\?/)
  assert.deepEqual(plain(add.options.decimalResponseFields),decimalFields)
  assert.equal(add.options.data.amount,amount)
  assert.equal(add.options.data.fee,'9007199254740993.51')
  assert.equal(add.options.data.price,'-9007199254740993.51')
  f.respondDecimalJson(add,`{"code":200,"data":{"id":"${longId}","amount":${amount},"fee":9007199254740993.510,"price":-9007199254740993.5100}}`)
  assert.equal(f.state.recordReady,true)
  assert.equal(f.state.entity.amount,amount)
  assert.equal(f.state.entity.fee,f.state.feeRange[3].value)
  assert.equal(f.state.entity.price,f.state.priceRange[1].value)
 }finally{f.app.unmount()}
}
{
 const f=mountGenerated(detail,{}, {id:longId,parent_id:parentId});try{
  const get=f.requests.find(item=>item.options.url.includes('/detail/'))
  assert.deepEqual(plain(get.options.decimalResponseFields),decimalFields)
  f.respondDecimalJson(get,`{"code":200,"data":{"id":"${longId}","amount":12345678901234567890.12345678,"fee":1.00,"price":null,"nested":{"fee":2},"enabled":false}}`)
  assert.equal(f.state.entity.amount,'12345678901234567890.12345678')
  assert.equal(f.state.entity.fee,f.state.feeRange[0].value)
  f.state.saveEntity();await f.flush()
  const update=f.writes().at(-1)
  assert.match(update.options.url,/\/update\?/)
  assert.deepEqual(plain(update.options.decimalResponseFields),decimalFields)
  assert.equal(update.options.data.amount,'12345678901234567890.12345678')
  assert.equal(update.options.data.fee,'1')
  assert.equal(update.options.data.price,null)
  assert.equal(update.options.data.nested.fee,2)
  assert.equal(update.options.data.enabled,false)
  f.respondDecimalJson(update,`{"code":200,"data":{"id":"${longId}","amount":1.25,"fee":9007199254740993.50,"price":-9007199254740993.5100}}`)
  assert.equal(f.state.entity.amount,1.25)
  assert.equal(f.state.entity.fee,f.state.feeRange[2].value)
  assert.equal(f.state.entity.price,f.state.priceRange[1].value)
 }finally{f.app.unmount()}
}
