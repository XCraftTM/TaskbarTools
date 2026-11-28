# Builds the release artifacts into publish\installers:
#   TaskbarTools-<version>-win-x64.zip      portable folder
#   TaskbarTools-<version>-setup-x64.exe    Inno Setup installer (needs Inno Setup 6: winget install JRSoftware.InnoSetup)
#   TaskbarTools-<version>-x64.msi          WiX installer (WiX is restored via NuGet)
#
# Usage: .\scripts\build-installers.ps1 [-SkipPublish] [-NoExe] [-NoMsi]
param(
    [switch]$SkipPublish,
    [switch]$NoExe,
    [switch]$NoMsi
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$publishDir = Join-Path $root 'publish\win-x64'
$outDir = Join-Path $root 'publish\installers'

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Version not found in Directory.Build.props' }
Write-Host "TaskbarTools $version"

if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot 'publish.ps1') -Runtime win-x64
    if ($LASTEXITCODE -ne 0) { throw 'publish.ps1 failed' }
}
if (-not (Test-Path (Join-Path $publishDir 'TaskbarTools.exe'))) { throw "No build found in $publishDir" }

Remove-Item $outDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $outDir | Out-Null

# Portable zip (without debug symbols), with a top-level "TaskbarTools" folder.
Write-Host 'Creating zip ...'
$staging = Join-Path ([IO.Path]::GetTempPath()) "TaskbarTools-zip-$([guid]::NewGuid().ToString('N'))"
try {
    $content = Join-Path $staging 'TaskbarTools'
    New-Item -ItemType Directory $content | Out-Null
    robocopy $publishDir $content /E /XF *.pdb /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $content 'LICENSE.txt')
    $zip = Join-Path $outDir "TaskbarTools-$version-win-x64.zip"
    Push-Location $staging
    try { tar.exe -a -cf $zip TaskbarTools } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
}
finally {
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $NoExe) {
    $iscc = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup), or use -NoExe' }
    Write-Host 'Building EXE installer ...'
    & $iscc /Q "/DAppVersion=$version" "/DSourceDir=$publishDir" "/DOutputDir=$outDir" (Join-Path $root 'installer\TaskbarTools.iss')
    if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
}

if (-not $NoMsi) {
    Write-Host 'Building MSI installer ...'
    $msiObj = Join-Path $root 'installer\msi\bin'
    dotnet build (Join-Path $root 'installer\msi\TaskbarTools.Installer.wixproj') -c Release -nologo -v:minimal --no-incremental `
        "-p:ProductVersion=$version" "-p:SourceDir=$publishDir" "-p:OutputPath=$msiObj/"
    if ($LASTEXITCODE -ne 0) { throw 'MSI build failed' }
    Copy-Item (Join-Path $msiObj "TaskbarTools-$version-x64.msi") $outDir
}

Write-Host ''
Get-ChildItem $outDir -File | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    '{0,-40} {1,8:N1} MB  {2}' -f $_.Name, ($_.Length / 1MB), $hash
}
exit 0
