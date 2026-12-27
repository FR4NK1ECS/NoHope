$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$src  = Join-Path $PSScriptRoot 'vodka-loader.cs'
$ico  = Join-Path $root 'launcher\src-tauri\icons\icon.ico'
$dest = Join-Path $root 'runtime\vodka-loader.exe'
$csc  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw "No se encontro $csc (.NET Framework 4.6+)."
}
if (-not (Test-Path (Split-Path -Parent $dest))) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
}

$running = Get-Process -Name 'vodka-loader' -ErrorAction SilentlyContinue
if ($running) {
    throw "vodka-loader.exe esta ejecutandose (PID $($running.Id -join ', ')). Cierralo antes de recompilar."
}

$cscArgs = @(
    '/nologo',
    '/codepage:65001',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/warn:4',
    '/warnaserror+',
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll',
    '/r:System.Web.Extensions.dll',
    "/out:$dest"
)
if (Test-Path $ico) { $cscArgs += "/win32icon:$ico" }
$cscArgs += $src

Write-Host "==> Compilando NoHope Main Loader ($src)..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$sizeKb = [Math]::Round((Get-Item $dest).Length / 1KB, 1)
$hash = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
Write-Host "==> Desplegado: $dest ($sizeKb KB)"
Write-Host "==> SHA-256 vodka-loader.cs: $hash"

$dbSrc = Join-Path $PSScriptRoot 'benchmarks-db.json'
$dbDst = Join-Path (Split-Path -Parent $dest) 'benchmarks-db.json'
if (Test-Path $dbSrc) {
    Copy-Item -LiteralPath $dbSrc -Destination $dbDst -Force
    Write-Host "==> Catálogo copiado: $dbDst"
}
