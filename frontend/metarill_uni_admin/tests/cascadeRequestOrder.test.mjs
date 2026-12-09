import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'

const source = await readFile(new URL('../components/yzp-cascade-tree/yzp-cascade-tree.vue', import.meta.url), 'utf8')
const script = source.match(/<script>([\s\S]*?)<\/script>/)[1]
  .replace(/^import[^\n]*\n/gm, '').replace('export default', 'return')

const rootA = { id: '001', name: '甲组' }
const rootB = { id: '9007199254740993', name: '乙组' }
const childA = { id: '11', name: '甲子项' }
const childB = { id: '22', name: '乙子项' }

/** 执行原 SFC 的方法和计算属性，只替换网络与 uni-app 宿主。 */
function fixture(selfTree = false) {
  const calls = []
  const events = []
  const options = new Function('yzp', script)({
    request(options) {
      const task = { aborted: false, abort() { this.aborted = true } }
      calls.push({ ...options, task })
      return task
    }
  })
  const definition = selfTree ? { sourceMode: 'selfTree', selfTree: { table: 'node' } } : {
    levels: [{ table: 'group' }, { table: 'item' }]
  }
  const state = {
    ...options.data(),
    definition, value: {}, requestUrl: '/cascadeTreeOptions', pathRequestUrl: '/cascadeTreePath',
    leafIdProperty: selfTree ? 'nodeId' : '', leafNameProperty: selfTree ? 'nodeName' : '',
    $emit: (...args) => events.push(args)
  }
  for (const [name, method] of Object.entries(options.methods)) state[name] = method.bind(state)
  for (const [name, getter] of Object.entries(options.computed)) {
    Object.defineProperty(state, name, { get: getter.bind(state) })
  }
  state.setupDefinition()
  return { state, calls, events }
}

/** 与生产请求相同，先调用结果回调，再调用 complete。 */
async function answer(call, data, code = 200) {
  call.success({ code, data, msg: '旧候选失败' })
  call.complete()
  await new Promise(resolve => setImmediate(resolve))
}

for (const selfTree of [false, true]) {
  test(`${selfTree ? '自树' : '跨表级联'}：切换上级后旧候选和旧完成事件不影响当前分支`, async () => {
    const { state, calls } = fixture(selfTree)
    state.show()
    await new Promise(resolve => setImmediate(resolve))
    await answer(calls[0], [rootA, rootB])
    state.handleOptionSelect(rootA, 0)
    state.setActiveLevel(0)
    state.handleOptionSelect(rootB, 1)
    assert.equal(calls.length, 3)
    assert.equal(calls[1].data.selectedPath[selfTree ? 'parentId' : 'groupId'], rootA.id)
    assert.equal(calls[2].data.selectedPath[selfTree ? 'parentId' : 'groupId'], rootB.id)
    assert.equal(calls[1].task.aborted, true)
    assert.equal(calls[1].isCurrent(), false)
    assert.equal(calls[2].isCurrent(), true)
    await answer(calls[1], null, 500)
    assert.equal(state.loading, true)
    assert.equal(state.isOpened, true)
    assert.equal(state.errorMessage, '')
    await answer(calls[2], [childB])
    assert.deepEqual(state.currentOptions, [childB])
    assert.equal(state.loading, false)

    // 再次反向切换，并让旧的成功回调最后到达。
    state.setActiveLevel(0)
    state.handleOptionSelect(rootA, 0)
    state.setActiveLevel(0)
    state.handleOptionSelect(rootB, 1)
    await answer(calls[4], [childB])
    await answer(calls[3], [childA])
    assert.deepEqual(state.currentOptions, [childB])
    assert.equal(state.isOpened, true)
  })
}

test('自树切换业务记录后只接受当前叶节点的路径', async () => {
  const { state, calls } = fixture(true)
  state.value = { nodeId: rootA.id, nodeName: rootA.name }
  state.syncFromValue()
  state.value = { nodeId: rootB.id, nodeName: rootB.name }
  state.syncFromValue()
  assert.deepEqual(calls.map(call => call.data.leafId), [rootA.id, rootB.id])
  await answer(calls[1], { path: [rootB] })
  await answer(calls[0], { path: [rootA] })
  assert.deepEqual(state.selfTreePath, [rootB])
  assert.equal(state.selfTreePathLeafId, rootB.id)
  assert.equal(state.displayText, rootB.name)
})

test('已关闭弹层的旧请求不覆盖重新打开的候选，也不重复发送打开事件', async () => {
  const { state, calls, events } = fixture()
  state.show()
  state.hide()
  state.show()
  assert.equal(calls.length, 2)
  await answer(calls[1], [rootB])
  await answer(calls[0], [rootA])
  assert.deepEqual(state.currentOptions, [rootB])
  assert.equal(events.filter(([event]) => event === 'popupopened').length, 1)
})


for (const selfTree of [false, true]) {
  const mode = selfTree ? '自树' : '跨表级联'

  for (const failure of ['业务', '网络']) {
    test(`${mode}：子级${failure}失败保留原弹层，可从当前层重试`, async () => {
      const { state, calls, events } = fixture(selfTree)
      state.show()
      await new Promise(resolve => setImmediate(resolve))
      await answer(calls[0], [rootB])
      state.handleOptionSelect(rootB, 0)
      const failed = calls[1]
      if (failure === '业务') {
        await answer(failed, null, 500)
      } else {
        failed.fail({ errMsg: 'request:fail timeout' })
        failed.complete()
        await new Promise(resolve => setImmediate(resolve))
      }

      assert.equal(state.isOpened, true)
      assert.equal(state.activeLevelIndex, 1)
      assert.equal(state.loading, false)
      assert.equal(state.errorMessage, failure === '业务' ? '旧候选失败' : '加载失败')
      assert.equal(events.some(([event]) => event === 'popupclosed'), false)

      state.setActiveLevel(1)
      const retry = calls[2]
      assert.deepEqual(retry.data, failed.data)
      await answer(retry, [childB])
      assert.deepEqual(state.currentOptions, [childB])
      assert.equal(state.errorMessage, '')
      assert.equal(state.isOpened, true)
    })
  }

  test(`${mode}：确认没有子级时仍按原操作收起弹层`, async () => {
    const { state, calls, events } = fixture(selfTree)
    state.show()
    await new Promise(resolve => setImmediate(resolve))
    await answer(calls[0], [rootB])
    state.handleOptionSelect(rootB, 0)
    await answer(calls[1], [])

    assert.equal(state.isOpened, false)
    assert.equal(events.filter(([event]) => event === 'popupclosed').length, 1)
    if (selfTree) assert.deepEqual(state.selfTreePath, [rootB])
    const [, lastValue] = events.findLast(([event]) => event === 'input')
    assert.equal(lastValue[selfTree ? 'nodeId' : 'groupId'], rootB.id)
  })
}


test('自树：回显已保存路径时，祖先候选请求失败停在该层', async () => {
  const { state, calls, events } = fixture(true)
  state.value = { nodeId: childB.id, nodeName: childB.name }
  state.syncFromValue()
  await answer(calls[0], { path: [rootB, childB] })
  state.show()
  await answer(calls[1], { path: [rootB, childB] })
  await answer(calls[2], null, 500)

  assert.equal(calls.length, 3)
  assert.equal(state.activeLevelIndex, 0)
  assert.equal(state.errorMessage, '旧候选失败')
  assert.equal(events.filter(([event]) => event === 'popupopened').length, 1)
  assert.deepEqual(state.selfTreePath, [rootB, childB])

  state.setActiveLevel(0)
  await answer(calls[3], [rootB])
  state.setActiveLevel(1)
  assert.deepEqual(calls[4].data.selectedPath, { parentId: rootB.id })
  await answer(calls[4], [childB])
  assert.equal(state.errorMessage, '')
  assert.equal(state.isCurrentSelected(childB), true)
})

test('自树：回显已保存路径时，末端子级请求失败保留当前标签', async () => {
  const { state, calls, events } = fixture(true)
  state.value = { nodeId: rootB.id, nodeName: rootB.name }
  state.syncFromValue()
  await answer(calls[0], { path: [rootB] })
  state.show()
  await answer(calls[1], { path: [rootB] })
  await answer(calls[2], [rootB])
  calls[3].fail({ errMsg: 'request:fail timeout' })
  calls[3].complete()
  await new Promise(resolve => setImmediate(resolve))

  assert.equal(state.levels.length, 2)
  assert.equal(state.activeLevelIndex, 1)
  assert.equal(state.errorMessage, '加载失败')
  assert.equal(state.loading, false)
  assert.equal(events.filter(([event]) => event === 'popupopened').length, 1)
  assert.equal(state.displayText, rootB.name)

  state.setActiveLevel(1)
  await answer(calls[4], [childB])
  assert.deepEqual(state.currentOptions, [childB])
  assert.equal(state.errorMessage, '')
  assert.equal(events.some(([event]) => event === 'input'), false)
})

test('自树：回显已保存路径时，确认末端没有子级才隐藏下一级标签', async () => {
  const { state, calls } = fixture(true)
  state.value = { nodeId: rootB.id, nodeName: rootB.name }
  state.syncFromValue()
  await answer(calls[0], { path: [rootB] })
  state.show()
  await answer(calls[1], { path: [rootB] })
  await answer(calls[2], [rootB])
  await answer(calls[3], [])

  assert.equal(state.levels.length, 1)
  assert.equal(state.activeLevelIndex, 0)
  assert.equal(state.isOpened, true)
  assert.equal(state.errorMessage, '')
  assert.equal(state.isCurrentSelected(rootB), true)
})

test('自树：已开弹层切换记录后保留该记录失败的祖先层', async () => {
  const { state, calls } = fixture(true)
  state.show()
  await new Promise(resolve => setImmediate(resolve))
  await answer(calls[0], [rootB])

  state.value = { nodeId: childB.id, nodeName: childB.name }
  state.syncFromValue()
  await answer(calls[1], { path: [rootB, childB] })
  await answer(calls[2], null, 500)

  assert.equal(calls.length, 3)
  assert.equal(state.isOpened, true)
  assert.equal(state.activeLevelIndex, 0)
  assert.equal(state.errorMessage, '旧候选失败')
  assert.deepEqual(state.selfTreePath, [rootB, childB])
})


test('跨表级联：打开已有选择时，祖先候选出错停在该层', async () => {
  const { state, calls, events } = fixture()
  state.value = { groupId: rootB.id, groupName: rootB.name, itemId: childB.id, itemName: childB.name }
  state.syncFromValue()
  state.show()
  await answer(calls[0], null, 500)

  assert.equal(calls.length, 1)
  assert.equal(state.activeLevelIndex, 0)
  assert.equal(state.loading, false)
  assert.equal(state.errorMessage, '旧候选失败')
  assert.equal(events.filter(([event]) => event === 'popupopened').length, 1)

  state.setActiveLevel(0)
  await answer(calls[1], [rootB])
  state.setActiveLevel(1)
  assert.equal(calls[2].data.selectedPath.groupId, rootB.id)
  await answer(calls[2], [childB])
  assert.equal(state.isCurrentSelected(childB), true)
  assert.equal(state.errorMessage, '')
  assert.equal(events.some(([event]) => event === 'input'), false)
})

test('跨表级联：当前层成功返回空候选时，打开弹层只查询一次', async () => {
  const { state, calls, events } = fixture()
  state.value = { groupId: rootB.id, groupName: rootB.name }
  state.syncFromValue()
  state.show()
  await answer(calls[0], [rootB])
  await answer(calls[1], [])

  assert.equal(calls.length, 2)
  assert.equal(state.activeLevelIndex, 1)
  assert.equal(state.loading, false)
  assert.deepEqual(state.currentOptions, [])
  assert.equal(state.errorMessage, '')
  assert.equal(events.filter(([event]) => event === 'popupopened').length, 1)
})

test('跨表级联：已开弹层切换记录失败后，保留新记录本次错误', async () => {
  const { state, calls, events } = fixture()
  state.value = { groupId: rootA.id, groupName: rootA.name, itemId: childA.id, itemName: childA.name }
  state.syncFromValue()
  state.show()
  await answer(calls[0], [rootA, rootB])
  const oldChildRequest = calls[1]
  state.value = { groupId: rootB.id, groupName: rootB.name, itemId: childB.id, itemName: childB.name }
  state.syncFromValue()
  const currentRootRequest = calls[2]
  currentRootRequest.fail({ errMsg: 'request:fail timeout' })
  currentRootRequest.complete()
  await answer(oldChildRequest, [childA])

  assert.equal(calls.length, 3)
  assert.equal(state.activeLevelIndex, 0)
  assert.equal(state.errorMessage, '加载失败')
  assert.equal(oldChildRequest.task.aborted, true)
  assert.deepEqual(state.currentOptions, [])
  assert.equal(state.internalValue.itemId, childB.id)
  assert.equal(events.some(([event]) => event === 'input'), false)
})
