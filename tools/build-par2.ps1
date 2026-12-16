<#
.SYNOPSIS
  Builds par2cmdline-turbo from external/par2cmdline-turbo with Visual Studio (MSBuild).

.DESCRIPTION
  Output: tools/par2/win-<arch>/par2.exe plus COPYING. The build runs on a copy of the source under
  tools/par2/obj, so the subtree folder never gets build output in it. The build is skipped when the
  existing binary was built from the same source (git tree ID of the subtree folder).

  Needs Visual Studio 2026 (or Build Tools) with "Desktop development with C++".
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release',
    # Upstream's ParPar projects target v143 (VS 2022) while the rest uses v145 (VS 2026). Forcing one
    # toolset builds everything with the same compiler and works on machines without VS 2022.
    [string] $PlatformToolset = 'v145',
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$src = Join-Path $repo 'external\par2cmdline-turbo'
$arm = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'
$platform = if ($arm) { 'ARM64' } else { 'x64' }
$rid = if ($arm) { 'win-arm64' } else { 'win-x64' }
$out = Join-Path $repo "tools\par2\$rid"
$obj = Join-Path $repo "tools\par2\obj\$rid"
$exe = Join-Path $out 'par2.exe'
$stamp = Join-Path $out '.source'

if (-not (Test-Path (Join-Path $src 'par2cmdline.vcxproj'))) {
    throw "Source not found in $src."
}

# Identify the source by the git tree ID of the folder: it changes with upstream updates and local patches.
$sourceId = (& git -C $repo rev-parse "HEAD:external/par2cmdline-turbo" 2>$null)
if ($sourceId) { $sourceId = "$sourceId $PlatformToolset" }
$dirty = (& git -C $repo status --porcelain -- external/par2cmdline-turbo 2>$null)
if ($dirty) { $sourceId = "$sourceId+dirty" }

# dotnet build runs this script once for every project that imports par2.targets, in parallel. Both
# would build in the same obj folder and lock each other's files, so one builds and the others wait
# here, then find the binary up to date. The mutex is per checkout (named after the repo path), and
# Windows releases it when a holder dies, which reaches the next waiter as AbandonedMutexException.
$sha = [System.Security.Cryptography.SHA256]::Create()
$repoHash = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($repo.ToLowerInvariant()))[0..7] |
    ForEach-Object { $_.ToString('x2') })
$mutex = New-Object System.Threading.Mutex($false, "Global\Par2Manager-build-par2-$repoHash")
try { [void]$mutex.WaitOne() } catch [System.Threading.AbandonedMutexException] { }
try {

if (-not $Force -and (Test-Path $exe) -and (Test-Path $stamp) -and $sourceId -and -not $dirty -and
    ((Get-Content $stamp -Raw).Trim() -eq $sourceId)) {
    Write-Host "par2 is up to date: $exe"
    return
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'vswhere.exe not found: install Visual Studio 2026 or the Build Tools.' }
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
    -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild with the C++ tools not found: add "Desktop development with C++" in the Visual Studio Installer.' }

Write-Host "Copying source to $obj"
New-Item -ItemType Directory -Force -Path $obj | Out-Null
& robocopy $src (Join-Path $obj 'src') /MIR /XD tests .github /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }

# When started from dotnet build/test, MSBuild variables of the .NET SDK are inherited and would
# point Visual Studio's MSBuild at the wrong targets. Clear them for the C++ build.
Get-ChildItem Env: | Where-Object { $_.Name -like 'MSBuild*' -or $_.Name -in 'MSBUILD_EXE_PATH', 'VCTargetsPath', 'VisualStudioVersion' } |
    ForEach-Object { Remove-Item "Env:$($_.Name)" }

$proj = Join-Path $obj 'src\par2cmdline.vcxproj'
Write-Host "Building $Configuration|$platform, toolset $PlatformToolset, with $msbuild"
& $msbuild $proj /m /nologo /v:minimal /p:Configuration=$Configuration /p:Platform=$platform `
    /p:PlatformToolset=$PlatformToolset "/p:SolutionDir=$(Join-Path $obj 'src')\"
if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with exit code $LASTEXITCODE" }

$built = Join-Path $obj "src\$platform\$Configuration\par2.exe"
if (-not (Test-Path $built)) { throw "Build succeeded but $built is missing." }
New-Item -ItemType Directory -Force -Path $out | Out-Null
Copy-Item $built $exe -Force
Copy-Item (Join-Path $src 'COPYING') (Join-Path $out 'COPYING') -Force
Set-Content -Path $stamp -Value $sourceId -NoNewline

$version = (& $exe -V 2>&1 | Select-Object -First 1)
Write-Host "Built $exe ($version)"

} finally {
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
