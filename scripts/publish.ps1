<#
.SYNOPSIS
    Baut TaskbarTools als Release und installiert es optional.

.DESCRIPTION
    Erstellt einen eigenständigen Ordner (kein .NET oder Windows App SDK auf dem Zielrechner nötig)
    unter publish\<Runtime>. Mit -Install wird er nach %LOCALAPPDATA%\Programs\TaskbarTools kopiert
    (laufende Instanz wird vorher beendet) und über die Aufgabenplanung gestartet; TaskbarTools trägt
    sich dabei selbst als Autostart ein (außer mit -NoAutostart).

.EXAMPLE
    .\scripts\publish.ps1
    .\scripts\publish.ps1 -Install
#>
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [switch]$Install,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\TaskbarTools"),
    # Mit -Install wird der Autostart standardmäßig eingetragen; mit -NoAutostart nicht.
    [switch]$NoAutostart
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$platform = if ($Runtime -eq "win-arm64") { "ARM64" } else { "x64" }
$output = Join-Path $root "publish\$Runtime"

# Eine laufende Instanz sperrt ihre Dateien: vor dem Bauen beenden, wenn sie aus dem Ausgabeordner läuft
# oder ohnehin installiert (und damit neu gestartet) wird.
$running = Get-Process TaskbarTools -ErrorAction SilentlyContinue |
    Where-Object { $Install -or ($_.Path -and $_.Path.StartsWith($output, [StringComparison]::OrdinalIgnoreCase)) }
if ($running) {
    Write-Host "Beende laufendes TaskbarTools ..."
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

Write-Host "Baue Release ($Runtime) nach $output ..."
dotnet publish (Join-Path $root "src\TaskbarTools.App\TaskbarTools.App.csproj") -c Release -r $Runtime -p:Platform=$platform -o $output --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish ist fehlgeschlagen." }

if (-not $Install) {
    Write-Host "Fertig: $(Join-Path $output 'TaskbarTools.exe')"
    return
}

Write-Host "Installiere nach $InstallDir ..."
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
robocopy $output $InstallDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Kopieren ist fehlgeschlagen (robocopy $LASTEXITCODE)." }

$exe = Join-Path $InstallDir "TaskbarTools.exe"
$arguments = if ($NoAutostart) { "" } else { "--enable-autostart" }

# Über die Aufgabenplanung starten statt als Kind dieses Skripts:
# Läuft das Skript in einem Terminal, das zu einer MSIX-App gehört (Store-Terminal, Claude, …), würde TaskbarTools
# deren virtualisiertes AppData und HKCU erben. Dann fände der Explorer die Logs nicht, Spotify startete nicht,
# und der Autostart-Eintrag läge in einer Registry, die Windows beim Anmelden nicht sieht.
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
    Write-Warning "Start über die Aufgabenplanung fehlgeschlagen ($($_.Exception.Message)) - starte direkt."
}
finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
}
if (-not $started) { Start-Process $exe -ArgumentList $arguments }

if (-not $NoAutostart) { Write-Host "Autostart wird von TaskbarTools selbst eingetragen." }
Write-Host "Installiert und gestartet: $exe"
# robocopy meldet 1 = "Dateien kopiert"; das ist Erfolg.
exit 0
