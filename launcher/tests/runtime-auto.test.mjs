import assert from 'node:assert/strict'
import test from 'node:test'
import { Script } from 'node:vm'
import ts from 'typescript'
import { runtimeHighlights, segmentedTitleControls } from '../src/controls.ts'
import { runtimePlan } from '../src/runtimePlan.ts'
import { launcherScript, statements } from './launcher-source.mjs'

// Exercise the real plan, scheduler, status/install IPC handlers and Play path.
// No launcher, network, file writes or wall-clock timers are used.
const names = ['eligible', 'candidates', 'automaticRuntimeIds', 'createRuntimeAuto', 'selectedRuntimes', 'settingValue',
  'isNvidiaGpu', 'vendor', 'installRuntimeIds', 'finishRuntimeInstall', 'refreshRuntimes', 'runRuntimeAction',
  'launchProcess', 'isBusyProcess', 'requiredSetupFailure', 'saveConfig', 'isLaunchModified']
const functions = statements.filter(node => ts.isFunctionDeclaration(node) && names.includes(node.name?.text))
assert.equal(functions.length, names.length)
const script = new Script(launcherScript(functions.map(node => node.getText().replace(/^export /, '')).join('\n')))
const tick = () => new Promise(resolve => setImmediate(resolve))

function fixture(missing = ['streamline']) {
  const timers = new Map()
  let serial = 0
  const launch = { dlssInt8: 'off', useMfgUnlocker: true, mfgUnlocker: '', autoRuntimes: true }
  const s = {
    calls: [], warnings: [], progress: [], batches: [], runtimeBusy: false, backendText: String, runtimeHighlights, runtimePlan,
    config: { launch, paths: { larpExe: 'fixture.exe' }, activeProfile: 'Default' },
    boot: { defaultLaunch: { ...launch }, platform: { agility: true, core: 'fixture.exe', runtimeDir: 'fixture' } },
    hardware: { vendorId: 0x10de, arch: 'ada' }, hardwarePending: false,
    runtimesChecked: true, runtimeRequest: 0, tab: 'Play', settingsLoaded: true,
    packages: ['agility', 'sdl', 'dlss', 'dlss-rr', 'dlss-latewarp', 'dlss-int8', 'dlss-nr', 'dlss-nr-compat',
      'fsr', 'xess', 'streamline', 'mfg'].map(id => ({ id, title: id, status: missing.includes(id) ? 'Missing' : 'Verified' })),
    values: { frame_generation: '2x' }, pendingSettingWrites: {}, configQueue: Promise.resolve(), savingCount: 0,
    structuredClone, updateSyncPill() {}, pathsReady: () => true, flushPendingWrites: async () => {}, telemetry: {},
    updateChrome() { s.progress.push(s.runtimeProgress?.id) },
    drawRuntimeProgress() {}, updateQuickGraphics() {}, updateFactsBar() {},
    t: (key, value) => key.replace('{0}', value),
    setNotice(text, error) {
      s.notice = text && { text, error }
      if (error) s.warnings.push(text)
    },
    window: {
      clearTimeout(id) { timers.delete(id) },
      setTimeout(fn, delay) { assert.ok(delay >= 1000 && delay <= 30000); timers.set(++serial, fn); return serial },
    },
    async fire() {
      assert.ok(timers.size <= 1)
      for (const [id, fn] of [...timers]) { timers.delete(id); fn() }
      await tick()
    },
    async invoke(command, args) {
      if (command === 'begin_runtime_batch') {
        assert.equal(args.automatic, !s.runtimeBusy)
        return ++serial
      }
      if (command === 'cancel_runtime_batch') {
        assert.equal(args.batch, s.batches.at(-1))
        s.cancel?.()
        return
      }
      s.calls.push(command === 'install_runtimes' ? args.id : command)
      if (command === 'runtime_status') return { packages: s.packages, mismatch: null }
      if (command === 'install_runtimes') {
        assert.equal(s.runtimeBusy, !args.automatic)
        if (args.automatic) {
          assert.ok(s.runtimeAuto.active)
          assert.ok(args.batch > 0)
          s.batches.push(args.batch)
        }
        assert.equal(s.runtimeProgress.id, args.id)
        await s.download?.(args)
        return s.packages.map(pkg => pkg.id === args.id ? { ...pkg, status: 'Verified' } : pkg)
      }
      if (command === 'save_config') { s.saved = args.config; return }
      assert.equal(command, 'start_process')
      assert.equal(s.runtimeBusy, false)
    },
  }
  script.runInNewContext(s)
  s.runtimeAuto = s.createRuntimeAuto()
  s.start = async () => { s.runtimeAuto.start(Promise.resolve()); await tick() }
  s.ids = trigger => Array.from(s.automaticRuntimeIds(trigger, s, s.selectedRuntimes().pending))
  return s
}

test('Play looks at the setup again after waiting for the last writes', async () => {
  for (const failed of [false, true]) {
    const s = fixture([])
    s.boot.platform.requiredChecks = ['setup']
    s.setupChecks = []
    await s.start()
    let waits = 0
    s.flushPendingWrites = async () => {
      if (++waits === 2 && failed) s.setupChecks.push({ id: 'setup', status: 'bad' })
    }
    await s.launchProcess('play')
    assert.equal(waits, 2)
    assert.deepEqual(s.calls, failed ? [] : ['start_process'])
  }
})

test('nothing is ever chosen for an automatic download', () => {
  const s = fixture(['agility', 'sdl', 'dlss', 'fsr', 'xess', 'streamline', 'mfg'])
  for (const trigger of ['startup', 'change', 'play']) assert.deepEqual(s.ids(trigger), [])
})

test('manual installs remain available after opt-out and a late reply cannot replace a new folder’s status', async () => {
  const s = fixture(['streamline', 'dlss-nr'])
  s.config.launch.autoRuntimes = false
  await s.start()
  let release
  s.download = ({ automatic }) => {
    assert.equal(automatic, false)
    return new Promise(resolve => { release = resolve })
  }
  const manual = s.runRuntimeAction('dlss-nr')
  s.config.paths.larpExe = 'another.exe'
  s.runtimeRequest++
  release()
  await manual
  assert.deepEqual(s.calls, ['dlss-nr'])
  assert.equal(s.packages.find(pkg => pkg.id === 'dlss-nr').status, 'Missing')
  assert.equal(s.runtimeProgress, undefined)
})

test('a package the player replaced (installed but unverified) is never installed automatically', async () => {
  const s = fixture([])
  s.packages.find(pkg => pkg.id === 'streamline').status = 'Installed'
  for (const trigger of ['startup', 'change', 'play']) assert.deepEqual(s.ids(trigger), [])
  await s.start()
  await s.runtimeAuto.beforePlay()
  assert.ok(!s.calls.includes('streamline'))
})

test('manual install all shares one manual deadline across IPC calls', async () => {
  const s = fixture(['dlss', 'streamline'])
  s.config.launch.autoRuntimes = false
  const batches = []
  s.download = ({ batch }) => batches.push(batch)
  await s.runRuntimeAction('all')
  assert.deepEqual(s.calls, ['dlss', 'streamline'])
  assert.ok(batches[0] > 0)
  assert.equal(batches[0], batches[1])
})
