<#
.SYNOPSIS
    Compila NoHope Launcher (frontend + Rust release) y lo despliega en runtime\vodka-launcher.exe.
#>
param(
    [switch]$SkipDeploy
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$launcherDir = Join-Path $root 'launcher'
$tauriDir    = Join-Path $launcherDir 'src-tauri'
$runtimeDir  = Join-Path $root 'runtime'

# Fallback automatico si Rust/Node estan instalados en D:\Programas
if (-not (Get-Command cargo -ErrorAction SilentlyContinue) -and (Test-Path 'D:\Programas\rust\cargo\bin\cargo.exe')) {
    $env:RUSTUP_HOME = 'D:\Programas\rust\rustup'
    $env:CARGO_HOME  = 'D:\Programas\rust\cargo'
    $env:PATH        = "D:\Programas\rust\cargo\bin;$env:PATH"
}
if (-not (Get-Command node -ErrorAction SilentlyContinue) -and (Test-Path 'D:\Programas\nodejs\node.exe')) {
    $env:PATH = "D:\Programas\nodejs;$env:APPDATA\npm;$env:PATH"
}

# Build ID emparejado con vodka.exe 0.9.2
if (-not $env:VODKA_BUILD_ID) {
    $env:VODKA_BUILD_ID = '91e3fde53d93-20261223170129'
}

Write-Host "==> Compilando frontend (pnpm run build)..." -ForegroundColor Cyan
Push-Location $launcherDir
try {
    & pnpm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw "pnpm run build fallo ($LASTEXITCODE)" }
} finally {
    Pop-Location
}

Write-Host "==> Compilando Rust release (cargo build --release --locked)..." -ForegroundColor Cyan
Push-Location $tauriDir
try {
    & cargo build --release --locked
    if ($LASTEXITCODE -ne 0) { throw "cargo build fallo ($LASTEXITCODE)" }
} finally {
    Pop-Location
}

$builtExe = Join-Path $tauriDir 'target\release\larp-launcher.exe'
if (-not (Test-Path $builtExe)) {
    throw "No se encontro el ejecutable compilado en $builtExe"
}

if (-not $SkipDeploy -and (Test-Path $runtimeDir)) {
    $dstExe = Join-Path $runtimeDir 'vodka-launcher.exe'
    $running = Get-Process -Name 'vodka-launcher' -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "==> Cerrando vodka-launcher abierto antes de actualizar..." -ForegroundColor Yellow
        $running | Stop-Process -Force
        Start-Sleep -Milliseconds 500
    }
    Copy-Item -LiteralPath $builtExe -Destination $dstExe -Force
    $fi = Get-Item -LiteralPath $dstExe
    Write-Host "==> Desplegado: $($fi.FullName) ($([math]::Round($fi.Length / 1MB, 2)) MB)" -ForegroundColor Green
} else {
    Write-Host "==> Compilado en: $builtExe" -ForegroundColor Green
}
