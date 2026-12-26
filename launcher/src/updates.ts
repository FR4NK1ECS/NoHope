import { el } from './render'

export const LAUNCHER_DISPLAY_VERSION = '0.1.0'

function dismissUpdate(): void {}

function updateMenu(): string {
  return `<span class="rail-update-btn is-offline" id="rail-update-btn"><bdi dir="ltr" class="rail-update-ver">v${LAUNCHER_DISPLAY_VERSION}</bdi></span>`
}

export function positionUpdateMenu(): void {}

function drawUpdateUi(): void {
  const close = document.querySelector<HTMLButtonElement>('[data-action="win-close"]')
  if (close) close.disabled = false
  const rail = el<HTMLElement>('rail-update-btn')
  if (rail) {
    rail.innerHTML = `<bdi dir="ltr" class="rail-update-ver">v${LAUNCHER_DISPLAY_VERSION}</bdi>`
  }
}

async function checkForUpdates(_manual: boolean): Promise<void> {}

function guardRepeat(event: KeyboardEvent): void {
  if (event.repeat && (event.key === 'Enter' || event.key === ' ')) event.preventDefault()
}

function showUpdate(): void {}

function updateLocksClose(): boolean {
  return false
}

async function showPreviousVersions(): Promise<void> {}

export { checkForUpdates, dismissUpdate, drawUpdateUi, guardRepeat, showPreviousVersions, showUpdate, updateLocksClose, updateMenu }
