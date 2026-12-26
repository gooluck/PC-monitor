param([string]$Package = 'release\HardwareMonitor-single-win-x64', [switch]$SkipPawnIo)

$ErrorActionPreference = 'Stop'
$monitorRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $monitorRoot
$monitorFiles = @(Get-ChildItem -LiteralPath $Package -Force)
if ($monitorFiles.Count -ne 1 -or $monitorFiles[0].PSIsContainer -or $monitorFiles[0].Name -ne 'HardwareMonitor.exe') {
    throw 'The release directory must contain only HardwareMonitor.exe.'
}

$monitorCheck = Join-Path $monitorRoot ('artifacts\checks\单文件验证 ' + [Guid]::NewGuid().ToString('N'))
$monitorIsolated = Join-Path $monitorCheck 'portable'
New-Item -ItemType Directory -Path $monitorIsolated | Out-Null
$monitorBinary = Join-Path $monitorIsolated 'HardwareMonitor.exe'
Copy-Item -LiteralPath $monitorFiles[0].FullName -Destination $monitorBinary
$monitorReport = Join-Path $monitorCheck 'diagnostics.txt'
$monitorNotices = Join-Path $monitorCheck 'Licenses.zip'
$monitorRuntimeCache = Join-Path $monitorCheck 'runtime-cache'
$monitorTestSettings = Join-Path $monitorCheck 'settings'
New-Item -ItemType Directory -Path $monitorTestSettings | Out-Null
'{"AutoCapture":false,"Mode":2}' | Set-Content -LiteralPath (Join-Path $monitorTestSettings 'Settings.json')

function Invoke-Portable([string]$Option, [string]$Destination) {
    $monitorStart = [Diagnostics.ProcessStartInfo]::new($monitorBinary, $Option + ' "' + $Destination + '"')
    $monitorStart.UseShellExecute = $false
    $monitorStart.CreateNoWindow = $true
    $monitorStart.WorkingDirectory = $monitorCheck
    $monitorStart.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $monitorRuntimeCache
    $monitorStart.EnvironmentVariables['HARDWARE_MONITOR_SETTINGS_DIR'] = $monitorTestSettings
    $monitorRun = [Diagnostics.Process]::Start($monitorStart)
    try {
        if (-not $monitorRun.WaitForExit(30000)) {
            $monitorRun.Kill()
            throw "$Option timed out."
        }
        if ($monitorRun.ExitCode -ne 0) { throw "$Option exited with code $($monitorRun.ExitCode)." }
    } finally {
        $monitorRun.Dispose()
    }
}

Invoke-Portable '--diagnostics' $monitorReport
if (-not (Select-String -LiteralPath $monitorReport -Pattern '^cpuTemp\s*=' -Quiet)) {
    throw 'The portable sensor diagnostic is missing its CPU temperature row.'
}
Invoke-Portable '--export-licenses' $monitorNotices
if (!$SkipPawnIo) {
    $monitorSetup = Join-Path $monitorCheck 'PawnIO_setup.exe'
    Invoke-Portable '--export-pawnio' $monitorSetup
    if ((Get-FileHash -LiteralPath $monitorSetup).Hash -ne '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032') {
        throw 'The bundled PawnIO installer does not match the original.'
    }
    if ((Get-AuthenticodeSignature -LiteralPath $monitorSetup).Status -ne 'Valid') {
        throw 'The bundled PawnIO installer signature is not valid.'
    }
}
if (Test-Path -LiteralPath $monitorRuntimeCache) {
    throw 'The elevated app must not load native dependencies from a shared bundle cache.'
}
if (-not ('IO.Compression.ZipFile' -as [type])) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
}
$monitorArchive = [IO.Compression.ZipFile]::OpenRead($monitorNotices)
try {
    foreach ($monitorName in @('THIRD-PARTY.md', 'PresentMon-LICENSE.txt', 'LibreHardwareMonitor-LICENSE',
        '.NET-LICENSE.txt', 'HidSharp-LICENSE.txt')) {
        if (-not ($monitorArchive.Entries | Where-Object Name -eq $monitorName)) {
            throw "Missing bundled notice $monitorName."
        }
    }
} finally {
    $monitorArchive.Dispose()
}
if (@(Get-ChildItem -LiteralPath $monitorIsolated -Force).Count -ne 1) {
    throw 'The app created files next to the portable executable.'
}
Write-Output "Single-file diagnostics and exports passed: $monitorCheck"
