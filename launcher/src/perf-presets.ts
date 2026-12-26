import type { Hardware, LaunchOptions } from './types'

export type PerfPreset = 'cpu-disk-opt' | 'fast-drive-07' | 'vram-save' | 'factory-perf'

const GIB = 2 ** 30

/** The tuning a preset owns, at its 0.9.2 defaults. Every preset starts here. */
const factory = {
  thinCap16t: false,
  pipelineWorkers: 'auto',
  inWorldPipelineWorkers: null,
  subrenderWorkers: 0,
  queueCoalesce: false,
  reflexCpuSleep: 'auto',
  slReflexSleep: 'auto',
  subrenderWaveBoost: false,
  subrenderTargetedWake: false,
  carriers: false,
  bundleRecordCache: false,
  asyncClose: false,
  preludeUploads: false,
  presentGate: 'default',
  subrenderSkipYield: false,
  thinAdaptiveShed: false,
  thinSpinUs: null,
  inflateCacheMb: null,
  dstorageTopologyV2: false,
  dstorageWorkers: null,
  dstorageStoreZlib: 'default',
  dstorageBarrierPrio: 'default',
  dstorageShield: 'default',
  streamSpeedRule: 'title',
  adaptiveMipLimits: false,
  residencyIdleLow: false,
  rrMenuPlain: false,
  dstorageCacheGb: null,
  keptMipsMb: null,
} satisfies Partial<LaunchOptions>

/**
 * What the CPU and disk presets ask for on this PC. The thread limits are for
 * 14 to 16 threads: with more they would take threads away, and with 12 or
 * fewer Topology v2 adds readers. Without a known size of RAM or VRAM the
 * game keeps choosing its own.
 *
 * The threads that compile shaders at startup stay on auto: the game fits them
 * to the memory, while "medium" is half of the processor's threads whatever
 * the memory is, which with 16 or more and up to 32 GB is not fewer.
 *
 * The disk cache stays on: a cap of 0 also erases what is stored.
 */
function streaming(hardware: Hardware | undefined): Partial<LaunchOptions> {
  const threads = hardware?.logicalCores ?? 0
  const ram = (hardware?.ramBytes ?? 0) / GIB
  const vram = (hardware?.vramBytes ?? 0) / GIB
  const mid = threads >= 14 && threads <= 16
  return {
    console: 'series-s',
    thinCap16t: mid,
    subrenderWorkers: mid ? 6 : 0,
    dstorageTopologyV2: mid,
    inWorldPipelineWorkers: mid ? 1 : null,
    // Windows reports a little less than what is installed.
    inflateCacheMb: ram >= 30 ? 2048 : ram >= 23 ? 1024 : null,
    keptMipsMb: vram >= 11 ? 1024 : null,
    streamSpeedRule: 'soft',
  }
}

export function perfPreset(id: PerfPreset, hardware: Hardware | undefined): Partial<LaunchOptions> {
  switch (id) {
    case 'cpu-disk-opt':
      return { ...factory, ...streaming(hardware), queueCoalesce: true, closeOnLaunch: true, boostGamePriority: true }
    case 'fast-drive-07':
      return { ...factory, ...streaming(hardware), dstorageBarrierPrio: '0', dstorageShield: '0' }
    case 'vram-save':
      return { ...factory, console: 'series-s', residencyIdleLow: true, rrMenuPlain: true }
    case 'factory-perf':
      // Also what "Less CPU" turns on outside the tuning.
      return { ...factory, closeOnLaunch: false, boostGamePriority: false }
  }
}
