import assert from 'node:assert/strict'
import test from 'node:test'
import { launchFields } from '../src/controls.ts'
import { perfPreset } from '../src/perf-presets.ts'

const GIB = 2 ** 30
const pc = (logicalCores, ram, vram) => ({ logicalCores, ramBytes: ram * GIB, vramBytes: vram * GIB })
const ids = ['vram-12gb-opt', 'cpu-disk-opt', 'fast-drive-07', 'vram-save', 'factory-perf']

test('no preset turns the disk cache off, which would also erase it', () => {
  for (const id of ids) for (const hw of [undefined, pc(8, 15.7, 4), pc(16, 31.7, 12), pc(28, 31.7, 8)]) {
    assert.equal(perfPreset(id, hw).dstorageCacheGb, null, id)
  }
})

test('the thread limits are for 14 to 16 threads only', () => {
  for (const [threads, limited] of [[8, false], [12, false], [14, true], [16, true], [20, false], [28, false]]) {
    for (const id of ['vram-12gb-opt', 'cpu-disk-opt', 'fast-drive-07']) {
      const launch = perfPreset(id, pc(threads, 31.7, 8))
      assert.deepEqual([launch.thinCap16t, launch.dstorageTopologyV2, launch.inWorldPipelineWorkers],
        [limited, limited, limited ? 1 : null], `${id} ${threads}`)
      assert.equal(launch.subrenderWorkers, 0, `${id} ${threads}`)
      // "medium" is half of the threads: more than the game's own 6 to 8 from 16 on.
      assert.equal(launch.pipelineWorkers, 'auto', `${id} ${threads}`)
    }
  }
})

test('memory is only given away where there is plenty', () => {
  const chosen = hw => perfPreset('cpu-disk-opt', hw).inflateCacheMb
  assert.equal(chosen(pc(16, 31.7, 12)), 2048)
  assert.equal(chosen(pc(8, 23.7, 4)), 2048)
  assert.equal(chosen(pc(16, 15.7, 8)), null)
  assert.equal(chosen({ logicalCores: 16, vramBytes: null }), null)
  assert.equal(chosen(undefined), null)
})

test('each preset replaces the one before it and the reset undoes them all', () => {
  const reset = perfPreset('factory-perf', undefined)
  for (const id of ids) assert.deepEqual(Object.keys(perfPreset(id, pc(16, 31.7, 12))).sort(), Object.keys(reset).sort(), id)
  assert.deepEqual([reset.closeOnLaunch, reset.boostGamePriority, reset.steadierSound, reset.console], [false, false, false, 'series-s'])
})

test('no preset fixes the sizes in video memory or slReflexSleep', () => {
  for (const id of ids) for (const vram of [8, 11.9, 15.9]) {
    const { texBlockMb, keptMipsMb, copyAdmitReserveMb, slReflexSleep } = perfPreset(id, pc(16, 31.7, vram))
    assert.deepEqual([texBlockMb, keptMipsMb, copyAdmitReserveMb, slReflexSleep], ['auto', null, 'auto', 'auto'], id)
  }
})

test('every value is one its own control accepts', () => {
  for (const id of ids) for (const [key, value] of Object.entries(perfPreset(id, pc(16, 31.7, 12)))) {
    const field = launchFields.find(f => f.key === key)
    assert.ok(field, key)
    if (field.choices) assert.ok(field.choices.some(([choice]) => choice === String(value)), `${key}=${value}`)
    else if (typeof value === 'number') assert.ok(value >= (field.min ?? value) && value <= (field.max ?? value), key)
  }
})
