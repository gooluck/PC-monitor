param([string]$Package = 'artifacts\HardwareMonitor-win-x64-r5')

$ErrorActionPreference = 'Stop'
$monitorRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $monitorRoot
$monitorChecks = Join-Path $monitorRoot 'artifacts\checks'
$monitorProbe = Join-Path $monitorChecks 'WindowChecks.exe'
$monitorBinary = Join-Path ([IO.Path]::GetFullPath($Package)) 'HardwareMonitor.exe'
$monitorGame = Join-Path $monitorRoot 'artifacts\native\Dx11Smoke.exe'
New-Item -ItemType Directory -Path $monitorChecks -Force | Out-Null
$monitorCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $monitorCompiler /nologo /target:exe "/out:$monitorProbe" /r:System.Drawing.dll tests\WindowChecks.cs
if ($LASTEXITCODE -ne 0) { throw 'Window test probe build failed.' }
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class MonitorTestForeground
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    public static int ProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return pid;
    }
}
'@
$env:HARDWARE_MONITOR_SETTINGS_DIR = Join-Path $monitorChecks ('startup-profile-' + [Guid]::NewGuid().ToString('N'))
$monitorApp = Start-Process -FilePath $monitorBinary -PassThru
try {
    $monitorLabels = @()
    for ($monitorAttempt = 0; $monitorAttempt -lt 50; $monitorAttempt++) {
        Start-Sleep -Milliseconds 450
        $monitorLabels = @(& $monitorProbe labels $monitorApp.Id)
        if ($monitorLabels -contains '采集已启用') { break }
        if ($monitorLabels -match '授权已取消|采集连接不可用') { break }
    }
    if ($monitorLabels -notcontains '采集已启用') {
        $monitorLabels | Where-Object { $_ -match '采集|PawnIO' } | Write-Output
        throw 'The capture companion did not connect on startup.'
    }
    if ($monitorLabels -notcontains '启动时启用完整采集' -or $monitorLabels -notcontains '字体配色') {
        throw 'The display settings are missing the startup capture or font color control.'
    }
    if ($monitorLabels -match '左上吸附|右上吸附|默认展开') { throw 'Obsolete display controls are still visible.' }
    & $monitorProbe screenshot $monitorApp.Id (Join-Path $monitorChecks 'r5-display-settings.png')
    if ($LASTEXITCODE -ne 0) { throw 'Display settings screenshot failed.' }
    & $monitorProbe overlay-lock $monitorApp.Id
    if ($LASTEXITCODE -ne 0) { throw 'Overlay lock or click-through check failed.' }
    & $monitorProbe click $monitorApp.Id '传感器'
    $monitorWindowLog = Join-Path $monitorChecks 'r5-ui-windowed-game.txt'
    $monitorSample = Start-Process -FilePath $monitorGame -ArgumentList @('--probe-windowed',$monitorWindowLog) -PassThru
    try {
        $monitorFps = $null
        $monitorForegroundSamples = 0
        $monitorWindowActivator = New-Object -ComObject WScript.Shell
        for ($monitorAttempt = 0; $monitorAttempt -lt 28; $monitorAttempt++) {
            if ([MonitorTestForeground]::ProcessId() -ne $monitorSample.Id) {
                $null = $monitorWindowActivator.AppActivate($monitorSample.Id)
            }
            Start-Sleep -Milliseconds 250
            if ([MonitorTestForeground]::ProcessId() -eq $monitorSample.Id) { ++$monitorForegroundSamples }
            $monitorLabels = @(& $monitorProbe labels $monitorApp.Id)
            $monitorFps = $monitorLabels | Where-Object { $_ -match '^[1-9][0-9]{0,3}$' } | Select-Object -First 1
            if ($monitorFps) { break }
        }
        $monitorLabels | Set-Content -LiteralPath (Join-Path $monitorChecks 'r5-ui-windowed-fps.txt') -Encoding utf8
        if (-not $monitorFps) {
            Write-Output ('DX11 sample foreground polls: ' + $monitorForegroundSamples)
            if ($monitorSample.WaitForExit(3000)) { Get-Content -LiteralPath $monitorWindowLog }
            $monitorLabels
            if ($monitorForegroundSamples -eq 0) { throw 'The DX11 test window did not remain in the foreground.' }
            throw 'No numeric FPS in the unregistered windowed DX11 test.'
        }
        Write-Output ('Windowed FPS in standard-user window: ' + $monitorFps)
        & $monitorProbe screenshot $monitorApp.Id (Join-Path $monitorChecks 'r5-sensors.png')
        if ($LASTEXITCODE -ne 0) { throw 'Sensors screenshot failed.' }
    } finally {
        if (-not $monitorSample.HasExited) { Stop-Process -InputObject $monitorSample }
    }
} finally {
    if (-not $monitorApp.HasExited) { Stop-Process -InputObject $monitorApp }
}
