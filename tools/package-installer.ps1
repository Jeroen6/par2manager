# Builds the Windows installer from a win-x64 publish folder: Par2Manager-<version>-win-x64-setup.exe.
# Usage: tools/package-installer.ps1 <publish folder> <version> <output folder>
# Needs Inno Setup 6.6 or later (winget install JRSoftware.InnoSetup); ISCC_EXE points at another ISCC.exe.
param(
    [Parameter(Mandatory)][string]$Publish,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Out
)
$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^(\d+\.\d+\.\d+)(-[0-9A-Za-z.-]+)?$') { throw "Not a version: $Version (expected e.g. 0.3.0 or 0.3.0-1)" }
$numeric = $Matches[1]

$publishDir = (Resolve-Path $Publish).ProviderPath
foreach ($file in 'Par2Manager.exe', 'par2\par2.exe') {
    if (-not (Test-Path (Join-Path $publishDir $file))) { throw "$file not found in ${publishDir}: publish the app for win-x64 first." }
}
$outDir = (New-Item -ItemType Directory -Force $Out).FullName

$iscc = @(
    $env:ISCC_EXE
    (Get-Command iscc.exe -ErrorAction SilentlyContinue).Source
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup not found: winget install JRSoftware.InnoSetup, or set ISCC_EXE.' }

& $iscc /Qp "/DVersion=$Version" "/DNumericVersion=$numeric" "/DPublishDir=$publishDir" "/DOutputDir=$outDir" (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }
Write-Host (Join-Path $outDir "Par2Manager-$Version-win-x64-setup.exe")
