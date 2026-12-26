$ErrorActionPreference = 'Stop'
$monitorRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $monitorRoot
$monitorOutput = Join-Path $monitorRoot 'artifacts\checks'
New-Item -ItemType Directory -Path $monitorOutput -Force | Out-Null
$monitorCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$monitorChecks = Join-Path $monitorOutput 'CoreChecks.exe'
& $monitorCompiler /nologo /target:exe "/out:$monitorChecks" /r:System.Drawing.dll tests\CoreChecks.cs src\Core\MonitoringCore.cs
if ($LASTEXITCODE -ne 0) { throw 'Core test build failed.' }
& $monitorChecks
if ($LASTEXITCODE -ne 0) { throw 'Core checks failed.' }
