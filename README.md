# TaskbarTools

Kleine Widgets direkt in der Windows-11-Taskbar, gebaut mit [Deskband11Lib](https://github.com/airtaxi/Deskband11Lib) (WinUI 3, .NET 10).

| Widget | Anzeige | Linksklick | Rechtsklick |
|---|---|---|---|
| **Spotify** | Cover, Titel, Fortschritt, ⏮ ⏯ ⏭ | großes Cover, Zeit, Zufall/Wiederholen | Spotify öffnen, Steuerung, Titel kopieren |
| **Geräte-Akku** (beliebig oft) | Symbol je Geräteart (Kopfhörer, Maus, Tastatur, Controller, …), Akku in % | Name, Art, Status, Akku | Bluetooth-Einstellungen, anderes Gerät wählen |
| **Meta Quest** | Akku, beim Laden Restzeit | Leistung, mAh, Temperatur, Verbindung | Wireless ADB, WLAN trennen, IP kopieren, scrcpy |
| **Schnellschalter** (beliebig oft) | runder Knopf, Akzentfarbe = an | – (Klick schaltet um) | umschalten, zugehörige Windows-Einstellungen |

Schnellschalter: Taskbar automatisch ausblenden, dunkler Modus, Bluetooth, WLAN, Mikrofon stumm, Wachhalten, versteckte Dateien, Dateiendungen, Energieplan Höchstleistung, Windows Update 7 Tage pausieren (mit UAC-Abfrage).

**Widget-Editor** (Tray → „Widget-Editor …“ oder Rechtsklick auf ein Widget): nachgebaute Taskbar mit den drei Bereichen „ganz links“, „neben dem Startknopf“ und „neben dem Infobereich“. Widgets per Drag & Drop verschieben, über die Palette hinzufügen, per Klick konfigurieren oder entfernen. Jedes Widget erscheint wahlweise auf allen Monitoren, nur auf dem Hauptmonitor oder nur auf den Nebenmonitoren. Rechts vom Infobereich ist in Windows kein Platz für fremde Inhalte.

Dazu kommt der **Taskbar-Wächter**: Er holt die (automatisch ausgeblendete) Taskbar zurück nach vorne, wenn Windows sie fälschlich hinter normale Fenster legt.

## Voraussetzungen

- Windows 11 (getestet mit Build 26300), .NET 10 SDK zum Bauen
- Für die Quest: `adb` (z. B. `winget install Google.PlatformTools`), Entwicklermodus an der Quest, USB-Debugging einmal erlaubt
- Optional: `scrcpy` für die Bildschirmspiegelung

## Bauen und Installieren

```powershell
# Entwickeln
dotnet build TaskbarTools.slnx -p:Platform=x64
dotnet test --project tests/TaskbarTools.Core.Tests/TaskbarTools.Core.Tests.csproj -p:Platform=x64

# Release bauen (eigenständiger Ordner unter publish\win-x64)
.\scripts\publish.ps1

# Release bauen, nach %LOCALAPPDATA%\Programs\TaskbarTools installieren, Autostart eintragen, starten
.\scripts\publish.ps1 -Install

# … ohne Autostart
.\scripts\publish.ps1 -Install -NoAutostart
```

Autostart lässt sich jederzeit in den Einstellungen umschalten („Mit Windows starten“). Ob er aktiv ist, steht beim Start im Log.

> **Hinweis zu Terminals aus MSIX-Apps:** Ein Prozess, der aus einer paketierten App heraus startet (Store-Terminal, Claude Desktop, …), sieht ein virtualisiertes `AppData` und `HKCU`. Deshalb startet `publish.ps1 -Install` TaskbarTools über die Aufgabenplanung, und TaskbarTools trägt seinen Autostart selbst ein (`--enable-autostart`). Startest du die exe von Hand, dann per Doppelklick im Explorer und nicht aus so einem Terminal. Einstellungen öffnen: Tray-Icon → „Einstellungen …“ oder die exe ein zweites Mal starten.

## Wie es funktioniert

- **Widgets:** Jedes Widget ist ein eigenes kleines Fenster, das Deskband11Lib als Kindfenster in die Taskbar hängt. Nach einem Explorer-Neustart oder DPI-Wechsel werden alle neu angehängt. Popups sind eigene randlose Fenster, weil XAML-Flyouts im beschnittenen Taskbar-Fenster abgeschnitten würden.
- **Spotify:** Windows-Medien-API (Global System Media Transport Controls), kein Spotify-Login nötig.
- **Kopfhörer:** Geräte-Eigenschaften über cfgmgr32. Den Akku liefert der „Hands-Free AG“-Knoten (`{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2`), die Verbindung kommt vom Geräteknoten. Ein Verbindungswechsel wird per WinRT-Event sofort erkannt.
- **Quest:** Die App nutzt direkt die vorhandene `adb.exe` (Geräte-Events über `adb track-devices`) und liest den Akku per `dumpsys battery`. Die Restzeit stammt aus dem früheren Java-Tool `ChargeTimer`: Die Laderate wird über die Änderung des „Charge counter“ gemessen (sonst aus den Netzteildaten geschätzt), dazu das CC/CV-Modell (bis 85 % volle Rate, danach halbe).
  Beim Anstecken per USB: WLAN-IP lesen → `tcpip 5555` → `connect` → Benachrichtigung „Kabel kann ab“. Bricht die WLAN-Verbindung ab, verbindet sich die App mit Backoff neu. Nach einem Neustart der Quest muss einmal USB dran.
- **Taskbar-Wächter:** Explorer nimmt der Taskbar „immer im Vordergrund“, wenn er eine Vollbild-App vermutet. Unsichtbare Vollbild-Overlays oder ein Timing-Fehler beim Wiederherstellen von Fenstern lösen das fälschlich aus. Der Wächter prüft bei jedem Fensterwechsel und alle 2 s. Läuft keine echte Vollbild-App, lässt er Explorer zuerst neu rechnen (Ansatz von [RudeWindowFixer](https://github.com/dechamps/RudeWindowFixer)) und erzwingt es sonst per `SetWindowPos`. Jede Korrektur landet mit dem vermutlichen Verursacher im Log.

## Dateien

| Was | Wo |
|---|---|
| Einstellungen | `%AppData%\TaskbarTools\settings.json` |
| Logs (14 Tage) | `%LocalAppData%\TaskbarTools\logs` |
| Installation (`-Install`) | `%LocalAppData%\Programs\TaskbarTools` |

Der ursprüngliche Plan und die Recherche stehen in [PLAN.md](PLAN.md).
