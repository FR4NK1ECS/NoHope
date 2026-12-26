import assert from 'node:assert/strict'
import test from 'node:test'
import { setImmediate as tick } from 'node:timers/promises'
import { runInNewContext } from 'node:vm'
import ts from 'typescript'
import { launcherScript, statements } from './launcher-source.mjs'

const flush = statements.find(n => ts.isFunctionDeclaration(n) && n.name?.text === 'flushPendingWrites')

function fixture() {
  const s = {
    configQueue: Promise.resolve(), settingsQueue: Promise.resolve(), bindingsQueue: Promise.resolve(),
    lastSaveFailure: null, flushSettingWrites() {},
  }
  runInNewContext(launcherScript(flush.getText()), s)
  return s
}

test('a config save queued by a bindings save is waited for too', async () => {
  const s = fixture(), bindings = Promise.withResolvers(), config = Promise.withResolvers()
  s.bindingsQueue = bindings.promise.then(() => { s.configQueue = config.promise })
  let done = false
  const waiting = s.flushPendingWrites().then(() => { done = true })
  bindings.resolve()
  await tick()
  assert.equal(done, false)
  config.resolve()
  await waiting
  assert.ok(done)
})

test('a write that fails meanwhile stops the launch, an older failure does not', async () => {
  const s = fixture()
  s.lastSaveFailure = { error: 'older' }
  await s.flushPendingWrites()
  s.settingsQueue = Promise.resolve().then(() => { s.lastSaveFailure = { error: 'disk full' } })
  await assert.rejects(s.flushPendingWrites(), error => error === 'disk full')
})
