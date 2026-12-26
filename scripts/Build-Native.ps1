param(
    [string]$Zig,
    [string]$Output = 'artifacts\native'
)

$ErrorActionPreference = 'Stop'
$monitorRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $monitorRoot
if (-not $Zig) {
    $monitorLocalZig = Join-Path $monitorRoot '.build-tools\zig-x86_64-windows-0.15.2\zig.exe'
    $Zig = if (Test-Path -LiteralPath $monitorLocalZig) { $monitorLocalZig } else { 'zig' }
}
$monitorOutput = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Path $monitorOutput -Force | Out-Null
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $monitorRoot '.build-tools\zig-global'
$env:ZIG_LOCAL_CACHE_DIR = Join-Path $monitorRoot '.build-tools\zig-local'
$target = @('-target', 'x86_64-windows-gnu', '-std=c++17', '-O2', '-DUNICODE', '-D_UNICODE')
& $Zig c++ @target -shared native/DxgiProxy.cpp native/Overlay.cpp native/DxgiProxy.def -o (Join-Path $monitorOutput 'dxgi.dll') -lgdi32 -luser32
if ($LASTEXITCODE -ne 0) { throw 'DXGI overlay build failed.' }
& $Zig c++ @target native/Smoke.cpp -o (Join-Path $monitorOutput 'Dx11Smoke.exe') -ld3d11 -ldxgi -luser32
if ($LASTEXITCODE -ne 0) { throw 'DX11 test build failed.' }
