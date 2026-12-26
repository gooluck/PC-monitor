param(
    [string]$Dotnet,
    [string]$Output,
    [string]$PresentMon = '.build-tools\PresentMon.exe',
    [string]$PawnIoInstaller = '.build-tools\PawnIO_setup.exe',
    [switch]$SingleFile
)

$ErrorActionPreference = 'Stop'
$monitorRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $monitorRoot
if (-not $Dotnet) {
    $monitorLocalDotnet = Join-Path $monitorRoot '.build-tools\dotnet\dotnet.exe'
    $Dotnet = if (Test-Path -LiteralPath $monitorLocalDotnet) { $monitorLocalDotnet } else { 'dotnet' }
}
$monitorTools = Join-Path $monitorRoot '.build-tools'
$monitorRelease = Join-Path $monitorRoot 'release'
if ($Output) {
    $monitorOutput = [IO.Path]::GetFullPath($Output)
} elseif ($SingleFile) {
    $monitorOutput = Join-Path $monitorRelease 'HardwareMonitor-single-win-x64'
} else {
    $monitorOutput = Join-Path $monitorRoot 'artifacts\HardwareMonitor-desktop-win-x64'
}
if (-not (Test-Path -LiteralPath $PresentMon -PathType Leaf)) { throw 'Supply the PresentMon x64 console executable with -PresentMon.' }
$PresentMon = (Resolve-Path -LiteralPath $PresentMon).Path
if ($SingleFile -and (Get-FileHash -LiteralPath $PresentMon).Hash -ne '9BEC3083069F58F911E6A512F4806DB51A27BD096103087BC1D05EF54C80A191') {
    throw 'Use the official PresentMon 2.5.1 x64 console executable for single-file packaging.'
}
if ($SingleFile) {
    if (!(Test-Path -LiteralPath $PawnIoInstaller -PathType Leaf) -or
        (Get-FileHash -LiteralPath $PawnIoInstaller).Hash -ne '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032') {
        throw 'Supply the unmodified official PawnIO 2.2.0 installer with -PawnIoInstaller.'
    }
    $PawnIoInstaller = (Resolve-Path -LiteralPath $PawnIoInstaller).Path
}
$env:DOTNET_CLI_HOME = $monitorTools
$env:NUGET_PACKAGES = Join-Path $monitorTools 'nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

function Copy-Notices([string]$Destination) {
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Copy-Item -LiteralPath 'THIRD-PARTY.md' -Destination $Destination -Force
    $monitorLicenseSources = Join-Path $monitorTools 'licenses'
    if (Test-Path -LiteralPath $monitorLicenseSources) {
        Get-ChildItem -LiteralPath $monitorLicenseSources -File | Copy-Item -Destination $Destination -Force
    }
    $monitorHidSharpNotice = Join-Path $env:NUGET_PACKAGES 'hidsharp\2.6.4\LICENSE.txt'
    if (Test-Path -LiteralPath $monitorHidSharpNotice -PathType Leaf) {
        Copy-Item -LiteralPath $monitorHidSharpNotice -Destination (Join-Path $Destination 'HidSharp-LICENSE.txt') -Force
    }
    $monitorDotnetRoot = Split-Path -Parent (Get-Command $Dotnet -CommandType Application).Source
    foreach ($monitorNotice in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
        $monitorNoticePath = Join-Path $monitorDotnetRoot $monitorNotice
        if (Test-Path -LiteralPath $monitorNoticePath -PathType Leaf) {
            Copy-Item -LiteralPath $monitorNoticePath -Destination (Join-Path $Destination ('.NET-' + $monitorNotice)) -Force
        }
    }
}

if ($SingleFile) {
    if (Test-Path -LiteralPath $monitorOutput) {
        $monitorOtherFiles = @(Get-ChildItem -LiteralPath $monitorOutput -Force | Where-Object {
            $_.PSIsContainer -or $_.Name -ne 'HardwareMonitor.exe'
        })
        if ($monitorOtherFiles.Count -gt 0) { throw 'Choose an empty output directory or an existing single-file release directory.' }
    }
    $monitorStageRoot = Join-Path $monitorRoot 'artifacts'
    $monitorStage = Join-Path $monitorStageRoot ('.single-file-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $monitorStage | Out-Null
    try {
        $monitorLicenseZip = Join-Path $monitorStage 'Licenses.zip'
        $monitorBundleProperties = @(
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=false', '-p:EnableCompressionInSingleFile=true',
            '-p:DebugType=embedded', "-p:SingleFilePresentMon=$PresentMon",
            "-p:SingleFileNotices=$monitorLicenseZip", "-p:SingleFilePawnIo=$PawnIoInstaller"
        )
        & $Dotnet restore Monitoring.csproj -r win-x64 -p:SelfContained=true @monitorBundleProperties
        if ($LASTEXITCODE -ne 0) { throw 'Restoring the Windows single-file dependencies failed.' }

        $monitorNotices = Join-Path $monitorStage 'Licenses'
        Copy-Notices $monitorNotices
        foreach ($monitorName in @('LibreHardwareMonitor-LICENSE', 'LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt',
            'PresentMon-LICENSE.txt', 'PresentMon-THIRD_PARTY.txt', '.NET-LICENSE.txt', '.NET-ThirdPartyNotices.txt',
            'HidSharp-LICENSE.txt')) {
            if (-not (Test-Path -LiteralPath (Join-Path $monitorNotices $monitorName) -PathType Leaf)) {
                throw "Missing license notice $monitorName. See THIRD-PARTY.md and place dependency notices in .build-tools\licenses."
            }
        }
        Compress-Archive -LiteralPath $monitorNotices -DestinationPath $monitorLicenseZip
        $monitorPublish = Join-Path $monitorStage 'publish'
        & $Dotnet publish Monitoring.csproj -c Release -r win-x64 --self-contained true --no-restore -o $monitorPublish @monitorBundleProperties
        if ($LASTEXITCODE -ne 0) { throw 'Publishing the Windows single-file program failed.' }
        $monitorPublished = @(Get-ChildItem -LiteralPath $monitorPublish -Force)
        if ($monitorPublished.Count -ne 1 -or $monitorPublished[0].PSIsContainer -or $monitorPublished[0].Name -ne 'HardwareMonitor.exe') {
            throw 'Single-file publishing emitted unexpected files.'
        }
        if ($monitorOutput -eq $monitorRelease -or
            $monitorOutput.StartsWith($monitorRelease + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            & (Join-Path $PSScriptRoot 'Test-SingleFile.ps1') -Package $monitorPublish | Out-Host
        }
        New-Item -ItemType Directory -Path $monitorOutput -Force | Out-Null
        Move-Item -LiteralPath $monitorPublished[0].FullName -Destination (Join-Path $monitorOutput 'HardwareMonitor.exe') -Force
        Write-Output (Join-Path $monitorOutput 'HardwareMonitor.exe')
    } finally {
        $monitorResolved = (Resolve-Path -LiteralPath $monitorStage).Path
        if ((Split-Path -Parent $monitorResolved) -eq $monitorStageRoot -and
            (Split-Path -Leaf $monitorResolved) -match '^\.single-file-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $monitorResolved -Recurse -Force
        }
    }
    return
}

& $Dotnet publish Monitoring.csproj -c Release -r win-x64 --self-contained true -o $monitorOutput
if ($LASTEXITCODE -ne 0) { throw 'Publishing the Windows desktop program failed.' }
Copy-Item -LiteralPath $PresentMon -Destination (Join-Path $monitorOutput 'PresentMon.exe') -Force
Copy-Item -LiteralPath 'README.md' -Destination $monitorOutput -Force
Copy-Notices (Join-Path $monitorOutput 'Licenses')
Write-Output $monitorOutput
