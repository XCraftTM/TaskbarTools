<#
.SYNOPSIS
    Builds a release of TaskbarTools and optionally installs it.

.DESCRIPTION
    Creates a self-contained folder (no .NET or Windows App SDK required on the target machine)
    under publish\<Runtime>. With -Install it is copied to %LOCALAPPDATA%\Programs\TaskbarTools
    (a running instance is stopped first) and started via Task Scheduler; TaskbarTools then
    registers itself for autostart (unless -NoAutostart is given).

.EXAMPLE
    .\scripts\publish.ps1
    .\scripts\publish.ps1 -Install
#>
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [switch]$Install,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\TaskbarTools"),
    # With -Install, autostart is registered by default; -NoAutostart skips it.
    [switch]$NoAutostart
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$platform = if ($Runtime -eq "win-arm64") { "ARM64" } else { "x64" }
$output = Join-Path $root "publish\$Runtime"

# A running instance locks its files: stop it before building if it runs from the output folder
# or is going to be installed (and therefore restarted) anyway.
$running = Get-Process TaskbarTools -ErrorAction SilentlyContinue |
    Where-Object { $Install -or ($_.Path -and $_.Path.StartsWith($output, [StringComparison]::OrdinalIgnoreCase)) }
if ($running) {
    Write-Host "Stopping running TaskbarTools ..."
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

Write-Host "Building release ($Runtime) to $output ..."
dotnet publish (Join-Path $root "src\TaskbarTools.App\TaskbarTools.App.csproj") -c Release -r $Runtime -p:Platform=$platform -o $output --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

if (-not $Install) {
    Write-Host "Done: $(Join-Path $output 'TaskbarTools.exe')"
    return
}

Write-Host "Installing to $InstallDir ..."
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
robocopy $output $InstallDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying failed (robocopy $LASTEXITCODE)." }

$exe = Join-Path $InstallDir "TaskbarTools.exe"
$arguments = if ($NoAutostart) { "" } else { "--enable-autostart" }

# Start via Task Scheduler instead of as a child of this script:
# If the script runs in a terminal that belongs to an MSIX app (Store terminal, Claude, ...), TaskbarTools would
# inherit its virtualized AppData and HKCU. Explorer would then not find the logs, Spotify would not start,
# and the autostart entry would end up in a registry that Windows does not see at sign-in.
$taskName = "TaskbarTools-Start-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$action = New-ScheduledTaskAction -Execute $exe -Argument $arguments
$principal = New-ScheduledTaskPrincipal -UserId ([System.Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
$started = $false
try {
    Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Force | Out-Null
    Start-ScheduledTask -TaskName $taskName
    Start-Sleep -Seconds 2
    $started = $true
}
catch {
    Write-Warning "Starting via Task Scheduler failed ($($_.Exception.Message)) - starting directly."
}
finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
}
if (-not $started) { Start-Process $exe -ArgumentList $arguments }

if (-not $NoAutostart) { Write-Host "Autostart is registered by TaskbarTools itself." }
Write-Host "Installed and started: $exe"
# robocopy reports 1 = "files copied"; that is success.
exit 0
