# TaskbarTools: Plan

Ein kleines Widget direkt in der Windows-11-Taskbar (über **Deskband11Lib**) mit:

1. **Spotify**: aktueller Titel/Interpret/Cover, Play/Pause, Vor, Zurück
2. **Bluetooth-Kopfhörer**: Akkustand und Verbindungsstatus
3. **Meta Quest 3**: Akkustand, wenn verbunden, und Restladezeit, wenn sie lädt. Das ist der Port des alten Java-Tools `ChargeTimer`.
4. **Auto-Wireless-ADB**: Steckt die Quest per USB, wird automatisch Wireless ADB aktiviert und verbunden. Danach kann das Kabel sofort ab.
5. **Linksklick / Rechtsklick** auf jedes Widget:
   - Linksklick öffnet ein Detail-Popup.
   - Rechtsklick öffnet ein Menü mit Schnellaktionen.
6. **Taskbar-Fix**: Die automatisch ausgeblendete Taskbar soll nicht mehr hinter normalen Fenstern (Steam, Brave …) landen.

Stand: 27.11.2026

---

## 1. Rechercheergebnisse

### 1.1 Deskband11Lib (airtaxi, MIT)

- **Was sie macht:** Das Fenster deiner App wird per `SetParent` zum Kindfenster von `Shell_TrayWnd` (bzw. `Shell_SecondaryTrayWnd` auf weiteren Monitoren) und wird mit `SetWindowPos`/`SetWindowRgn` in die freie Fläche der Taskbar gesetzt. Die Positionen der Buttons kommen über UI Automation (`StartButton`, Widgets, App-Buttons).
- **Pakete:** `Deskband11Lib.WinUI` oder `Deskband11Lib.Wpf` (beide ziehen `Deskband11Lib.Core` mit). Repo-Version 1.5.1.
- **Voraussetzungen:** Windows 11, **.NET 10** (`net10.0-windows10.0.26100.0`), für WinUI zusätzlich Windows App SDK 2.2.
  Auf deinem PC: .NET SDK 10.0.404 ✅, Windows Build 26300 ✅.
- **Minimaler Code:**
  ```csharp
  var host = new TaskbarContentHost(window, rootElement, new TaskbarContentHostOptions
  {
      PreferredWidth = 360,
      PreferredHeight = 48,
      Placement = TaskbarContentPlacement.Auto,
      PreferredMonitorIdentity = 0, // 0 = Hauptmonitor
  });
  await host.AttachWhenLayoutReadyAsync();
  window.Activate();
  ```
- **Was die App selbst erledigen muss:**
  - `TaskbarWindowRecreationRequired` behandeln, wenn Explorer neu startet, sich die DPI ändert oder ein Monitor getrennt wird: Fenster neu bauen und den Host neu anhängen.
  - Vertikale Taskbar (`IsTaskbarVertical`): kompakteres Layout.
- **Nicht dokumentiert:** Verhalten bei Auto-Hide und Theme (hell/dunkel) unter WinUI/WPF. Weil das Widget ein Kindfenster der Taskbar ist, sollte es mit ihr ein- und ausblenden. Das muss in Phase 1 getestet werden.
- **Reife:** junges Projekt (~50 Sterne), keine offenen Issues.

### 1.2 Spotify-Steuerung: Windows-Medien-API (ohne Spotify-Login)

- `Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager` (GSMTC) liefert alle Mediensitzungen. Das ist dieselbe Quelle, die auch das Lautstärke-Popup von Windows nutzt.
- Die Spotify-Sitzung wird über `SourceAppUserModelId` gefunden (enthält „Spotify“).
- Daten: `TryGetMediaPropertiesAsync()` (Titel, Interpret, Album, `Thumbnail` = Cover), `GetPlaybackInfo()`, `GetTimelineProperties()`.
- Steuerung: `TryTogglePlayPauseAsync()`, `TrySkipNextAsync()`, `TrySkipPreviousAsync()`.
- Events statt Abfragen in Schleife: `SessionsChanged`, `MediaPropertiesChanged`, `PlaybackInfoChanged`.
- **Vorteil:** kein OAuth, keine Spotify-Developer-App, kein Premium nötig.
- **Grenzen:** kein Like, keine Playlists, keine Geräteauswahl. Das ginge nur über die Spotify Web API (OAuth, für Steuerung Premium nötig). Das ist eine spätere Option.
- **Extra (optional):** Lautstärke nur für Spotify über die Core-Audio-Sitzung des Spotify-Prozesses (z. B. NAudio `AudioSessionManager`).

### 1.3 Bluetooth-Akku und Verbindung: auf deinem PC getestet ✅

Mit PowerShell geprüft (`Get-PnpDeviceProperty`):

| Gerät / Knoten | Eigenschaft | Wert |
|---|---|---|
| `JBL Tune 770NC Hands-Free AG` (`BTHENUM\{0000111E-…}`) | Akku `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` | **10 %** |
| `JBL Tune 770NC` (`BTHENUM\DEV_AABBCCDDEEFF`) | Verbunden `{83DA6326-97A6-4088-9453-A1923F573B29} 15` | **True** |

- Der **Akku** hängt am **Hands-Free-AG-Knoten** (HFP). Der **Verbindungsstatus** hängt am Hauptknoten `DEV_<MAC>`.
- Ist das Gerät getrennt, steht dort der **letzte bekannte** Akkuwert. Darum immer zusammen mit dem Verbindungsstatus anzeigen.
- Funktioniert nur bei Kopfhörern mit HFP-Akkumeldung. Die JBL kann das. BLE-Geräte (z. B. der Xbox-Controller, 97 %) melden den Akku auf demselben Schlüssel am `BTHLE`-Knoten, später auch über den GATT Battery Service möglich.
- **Umsetzung (ohne WMI, das ist langsam und hat Handle-Lecks):**
  - Verbindung über Events: `BluetoothDevice.FromBluetoothAddressAsync(addr)` → `ConnectionStatus` + `ConnectionStatusChanged`.
  - Akku: `DeviceInformation.CreateFromIdAsync(id, ["{104EA319-…} 2"], DeviceInformationKind.Device)` alle 60 s abfragen und zusätzlich direkt nach jedem Verbindungsereignis. Alternative: `CM_Get_DevNode_PropertyW` per P/Invoke.
  - Geräteauswahl: Die gekoppelten Geräte werden aufgelistet, du wählst die Kopfhörer einmal in den Einstellungen aus.

### 1.4 Quest 3: altes Java-Tool (`DisplayTimeLeftAndroid/ChargeTimer.java`)

**Was es heute macht:** ein Swing-Fenster (immer im Vordergrund), das alle 10 s `adb shell dumpsys battery` ausführt und Folgendes auswertet:

- `level`, `Charge counter` (µAh), `Max charging current` (µA), `Max charging voltage` (µV), `voltage` (mV), `status: 2` = lädt
- **Laderate:**
  - Bevorzugt aus der Änderung von `Charge counter` über die Zeit (mindestens 30 s Abstand), exponentiell geglättet mit 0,65 / 0,35.
  - Rückfall: Eingangsleistung Vin × Iin × 0,91 Wirkungsgrad ÷ Akkuspannung.
- **Kapazität:** `counter / (level/100)`
- **Restzeit mit CC/CV-Modell:**
  - Bis 85 % mit voller Rate, die letzten 15 % mit halber Rate.
  - Liegt der Akku schon über 85 %, wird alles mit halber Rate gerechnet.
- Anzeige: Restzeit, %, W · mA, mAh-Stand

**Port nach C#:** Die Logik wird 1:1 als `QuestChargeEstimator` übernommen (reine Rechnung, gut mit Unit-Tests abzusichern).

Zwei Fehler werden dabei mit behoben:

- `adb shell` ohne `-s <serial>` scheitert, sobald zwei Geräte verbunden sind. Das passiert, wenn die Quest per USB **und** WLAN dranhängt, oder wenn dein S25 auch per ADB verbunden ist.
- Der Kommentar sagt 30 s, der Code fragt alle 10 s ab.

`adb` ist bei dir installiert: winget `Google.PlatformTools`, Version 36.0.2.

### 1.5 ADB und Auto-Wireless-ADB

- **Bibliothek:** `AdvancedSharpAdbClient` (NuGet, unterstützt .NET 10). Sie spricht direkt mit dem adb-Server-Protokoll, statt `adb.exe` zu starten und die Ausgabe zu parsen.
  - `DeviceMonitor` meldet Geräte per Event: `DeviceConnected`, `DeviceDisconnected`, `DeviceChanged`.
  - Der adb-Server wird bei Bedarf mit `AdbServer.StartServer(pfad-zu-adb.exe)` gestartet.
- **Ablauf Auto-Wireless (Meta-Doku):**
  1. Gerät taucht per USB auf (Seriennummer ohne `:`), Status `device`, Modell `Quest 3`.
     Erkennung über `getprop ro.product.model` / `ro.product.manufacturer` = Oculus.
  2. IP ermitteln: `ip route`, die Adresse hinter `src` in der `wlan0`-Zeile.
  3. `tcpip 5555`: adbd startet neu, USB ist kurz weg und kommt wieder.
  4. `connect <ip>:5555`, dann prüfen, ob `<ip>:5555` als `device` erscheint.
  5. Hinweis „🟢 Kabel kann ab“ als Windows-Benachrichtigung und im Widget.
- **Doppelte Einträge:** Bei USB + WLAN taucht dieselbe Quest zweimal auf. Zusammengeführt wird sie über `ro.serialno`. Für Abfragen wird USB bevorzugt, sonst WLAN.
- **Wiederverbinden:**
  - Letzte IP merken. Bricht die WLAN-Verbindung ab (Standby), wird alle 30–60 s `connect` versucht, mit Backoff.
  - Nach einem **Neustart der Quest ist tcpip wieder aus**. Dann muss einmal USB dran, das Widget zeigt das an.
- **Voraussetzungen:** Entwicklermodus an der Quest, USB-Debugging einmal erlaubt („Immer erlauben“).
- **Extra aus ADB:** Temperatur (`dumpsys battery` → `temperature`), Speicher frei, aktuelle App (`dumpsys activity`). Akkustand der Controller ist auf der Quest nicht dokumentiert und muss erst ausprobiert werden.

### 1.6 Linksklick- und Rechtsklick-Popups

- Ein Widget ist ein **Kindfenster der Taskbar** und durch `SetWindowRgn` beschnitten. WinUI-Flyouts würden darin abgeschnitten oder falsch platziert.
- **Lösung:** eigene, randlose Top-Level-Fenster, genau wie die Windows-eigenen Taskbar-Flyouts:
  - **Detail-Popup** (Linksklick):
    - Acrylic/Mica-Hintergrund, über dem Widget verankert, rechnet ab `TaskbarEdge`.
    - Schließt sich bei Fokusverlust (`WM_ACTIVATE` / `Activated` → Deactivated) oder mit Esc.
  - **Schnellaktionsmenü** (Rechtsklick): entweder dasselbe Popup-Fenster im kompakten Menü-Stil oder ein natives `TrackPopupMenuEx`. Native ist am robustesten, sieht aber weniger nach Windows 11 aus.
- Jedes Widget liefert dafür über eine gemeinsame Schnittstelle (siehe 2.) eine **kompakte Ansicht**, eine **Detailansicht** und eine **Liste von Aktionen**.

**Geplante Inhalte:**

| Widget | Linksklick: Details | Rechtsklick: Schnellaktionen |
|---|---|---|
| Spotify | großes Cover, Fortschrittsbalken, Shuffle/Repeat (`TryChangeShuffleActiveAsync`, `TryChangeAutoRepeatModeAsync`), Spotify-Lautstärke | Spotify öffnen, Vor/Zurück, Titel + Interpret kopieren |
| Kopfhörer | Akku, verbunden seit / zuletzt gesehen, Gerätename | Bluetooth-Einstellungen öffnen (`ms-settings:bluetooth`), anderes Gerät wählen, *später:* verbinden/trennen (undokumentiert, evtl. Admin nötig) |
| Quest 3 | Akku, Restzeit, W · mA, mAh, Temperatur, USB/WLAN, IP, Akkuverlauf als Mini-Diagramm | Wireless ADB jetzt aktivieren, WLAN trennen, IP kopieren, `scrcpy` starten (falls installiert), Neustart (mit Rückfrage) |
| Taskbar-Fix | (im Tray-Menü) Status, letzte Eingriffe, Diagnose-Log öffnen | Fix an/aus, Diagnose an/aus |

### 1.7 Taskbar verschwindet hinter Fenstern

**Ursache:** Explorer hat einen internen „Rude Window Manager“. Meint er, auf einem Monitor läuft eine Vollbild-App, nimmt er der Taskbar das `WS_EX_TOPMOST`. Er stützt sich auf Shell-Hook-Meldungen (`HSHELL_WINDOWACTIVATED`, `HSHELL_RUDEAPPACTIVATED`, undokumentiert `0x35`/`0x36` für Vollbild an/aus) und schaut nach, welches Fenster auf dem Monitor oben liegt. Zwei bekannte Fehlerfälle:

- **A) Unsichtbare Vollbild-Overlays:** Fenster mit `WS_EX_LAYERED` + `WS_EX_TRANSPARENT`/`WS_EX_NOACTIVATE` über den ganzen Bildschirm (z. B. NVIDIA-Overlay, Game-Overlays) gelten als „Vollbild“.
- **B) Race Condition:** Wird ein minimiertes Fenster aktiviert, steht es kurz noch bei (-32000, -32000). Explorer wertet dann das falsche Fenster aus und korrigiert sich erst bei der nächsten Aktivierung. Chromium-Browser (Brave!) sind dafür anfällig.

Auf deinem PC laufen gerade `nvcontainer` (NVIDIA), `steamwebhelper` und Brave, also typische Auslöser. Beim Test war kein transparentes Vollbild-Overlay sichtbar. Der Fehler muss also beim nächsten Auftreten mitgeloggt werden (siehe Phase 4a).

**Bekannter Fix (RudeWindowFixer, dechamps):**

1. Unsichtbares Message-Fenster + `RegisterShellHookWindow`.
2. Bei jeder Shell-Hook-Meldung einen 50-ms-Timer starten (Entprellung).
3. Im Timer:
   - Alle sichtbaren Layered+Transparent/NoActivate-Fenster mit der Property `NonRudeHWND` markieren und für jedes `0x36` (Vollbild aus) senden.
   - Danach `HSHELL_MONITORCHANGED` senden, damit Explorer den Zustand neu berechnet.
   - Senden über `BroadcastSystemMessage(BSF_POSTMESSAGE, BSM_APPLICATIONS, RegisterWindowMessage("SHELLHOOK"), …)`.

Getestet hat der Autor das nur unter 21H2. Ein Issue vom Juni 2026 meldet „funktioniert nicht mehr“. **Darauf allein verlassen wir uns nicht.**

**Unser Ansatz, mehrstufig:**

1. **Explorer neu rechnen lassen**, wie oben beschrieben. Das ist sauber, Explorer korrigiert sich selbst.
2. **Wächter als Rückfallebene:**
   - Über `SetWinEventHook(EVENT_SYSTEM_FOREGROUND, …)` und einen Mausrand-Check (Taskbar fährt ein) prüfen, ob `Shell_TrayWnd` sein `WS_EX_TOPMOST` verloren hat.
   - Wenn ja **und keine echte Vollbild-App läuft**, `SetWindowPos(tray, HWND_TOPMOST, 0,0,0,0, SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE)`. Das gilt für alle `Shell_*TrayWnd`.
   - Echtes Vollbild erkennen: `SHQueryUserNotificationState` (`QUNS_RUNNING_D3D_FULL_SCREEN`, `QUNS_BUSY`, `QUNS_PRESENTATION_MODE`) und der Vordergrund-Fensterrahmen deckt den ganzen Monitor ab.
   - Ausnahmeliste für Prozesse (Spiele, Videoplayer) in den Einstellungen.
3. **Diagnose-Log:** Wenn der Wächter eingreift, protokollieren, welches Fenster auf dem Monitor oben lag (Prozess, Klasse, Stile). So findest du den echten Übeltäter (z. B. Steam-Overlay, NVIDIA, Game Bar).

Weitere Hinweise: Xbox Game Bar und „Optimierungen für Spiele im Fenstermodus“ werden in Microsoft-Foren ebenfalls als Auslöser genannt. Ein Abschalten-Test lohnt sich.

---

## 2. Technische Entscheidungen

| Thema | Entscheidung | Begründung |
|---|---|---|
| UI | **WinUI 3** (Windows App SDK, unpackaged) | Hauptziel der Library, Fluent-Optik wie die Taskbar, NativeAOT möglich. WPF wäre die einfachere Alternative. |
| Sprache | C# / .NET 10 | Vorgabe der Library |
| Tray-Icon | `H.NotifyIcon.WinUI` | Einstellungen, Neustart des Widgets, Beenden |
| Einstellungen | JSON in `%AppData%\TaskbarTools\settings.json` | einfach |
| Autostart | `HKCU\…\Run` | kein Admin nötig |
| Logs | Datei in `%LocalAppData%\TaskbarTools\logs` | für Taskbar-Diagnose |
| ADB | **Umgesetzt:** direkt die vorhandene `adb.exe` (Pfad automatisch suchen oder einstellbar), Geräte-Events über `adb track-devices` | Statt `AdvancedSharpAdbClient`: keine Zusatzabhängigkeit, garantiert derselbe adb-Server wie auf der Kommandozeile |
| Popups | eigene randlose Top-Level-Fenster | Flyouts im Kindfenster der Taskbar würden abgeschnitten |

**Widget-Schnittstelle**, damit neue Widgets einfach dazukommen:

```csharp
public interface ITaskbarWidget
{
    string Id { get; }
    bool IsVisible { get; }                 // z. B. Quest nur, wenn bekannt/verbunden
    UIElement CreateCompactView();          // in der Taskbar
    UIElement CreateDetailView();           // Linksklick-Popup
    IReadOnlyList<WidgetAction> GetActions(); // Rechtsklick-Menü
}
```

**Umgesetzt (Phase 1):** **Ein Fenster und ein `TaskbarContentHost` pro Widget.** Jedes Widget hat damit einen eigenen Slot der Library, Reihenfolge über `ManualSlotPriority` = `Order`.
- Grund: `PreferredWidth` wird nur beim Anhängen gelesen. Mit einem gemeinsamen Host müsste bei jedem Ein- oder Ausblenden eines Widgets (z. B. Quest) alles neu aufgebaut werden.
- Bei Explorer-Neustart, DPI-Wechsel oder Monitorwechsel baut `WidgetManager` alle Fenster neu auf.

**Projektstruktur:**

```
TaskbarTools.slnx
src/
  TaskbarTools.App/          WinUI 3: App, Tray-Icon, Deskband-Host, Views
    Widgets/SpotifyWidget/     Compact.xaml, Details.xaml, Aktionen
    Widgets/HeadsetWidget/
    Widgets/QuestWidget/
    Popups/PopupWindow.cs      randloses Fenster, Verankerung an der Taskbar
    Views/SettingsWindow.xaml
  TaskbarTools.Core/         ohne UI, testbar
    Media/SpotifyMediaService.cs
    Bluetooth/BluetoothBatteryService.cs
    Adb/AdbService.cs              Server starten, DeviceMonitor, Befehle mit -s
    Adb/WirelessAdbAutomator.cs    USB erkannt → tcpip → connect, Wiederverbinden
    Quest/QuestBatteryService.cs   dumpsys battery abfragen + parsen
    Quest/QuestChargeEstimator.cs  Port der Java-Logik (CC/CV)
    Taskbar/RudeWindowFixer.cs
    Taskbar/TaskbarTopmostGuard.cs
    Taskbar/FullscreenDetector.cs
    Native/User32.cs, Shell32.cs, CfgMgr32.cs
    Settings/AppSettings.cs
tests/
  TaskbarTools.Core.Tests/
```

Der Taskbar-Fix läuft **unabhängig vom Widget**. Er funktioniert also auch, wenn das Widget wegen eines Explorer-Neustarts gerade neu angehängt wird.

---

## 3. Phasen

### Phase 0: Gerüst
- Solution, Projekte, NuGet-Pakete, Tray-Icon mit „Beenden“
- Prüfen, dass das WinUI-Beispiel der Library auf deinem System läuft
- **Fertig wenn:** App startet und beendet sich sauber über das Tray-Icon.

### Phase 1: Deskband-Host
- Leeres Widget (z. B. „Hallo“) mit `TaskbarContentHost` in der Taskbar
- `TaskbarWindowRecreationRequired` → Fenster neu aufbauen
- Transparenter Hintergrund, Hell/Dunkel-Theme der Taskbar übernehmen
- **Testen:** Auto-Hide (blendet das Widget mit aus?), Explorer-Neustart, zweiter Monitor, DPI-Wechsel
- **Fertig wenn:** Das Widget überlebt `taskkill /f /im explorer.exe` und Auto-Hide.

### Phase 2: Spotify
- `SpotifyMediaService`: Sitzung finden, Events abonnieren, Cover als Bitmap laden
- UI: Cover (32 px), Titel/Interpret (Lauftext oder abgeschnitten), ⏮ ⏯ ⏭
- Zustände: „Spotify nicht offen“, „pausiert“, „spielt“
- Optional: Mausrad = Spotify-Lautstärke, Klick aufs Cover = Spotify in den Vordergrund holen
- **Fertig wenn:** Titelwechsel erscheint sofort und alle drei Knöpfe funktionieren.

### Phase 3: Bluetooth-Akku
- `BluetoothBatteryService`: gekoppelte Geräte auflisten, gewähltes Gerät überwachen
- Verbindung per Event, Akku alle 60 s abfragen und bei jedem Verbinden
- UI: Kopfhörer-Symbol + Prozent. Ausgegraut, wenn getrennt (letzter Wert in Klammern). Warnfarbe unter 20 %.
- Tooltip: Gerätename, Zeitpunkt der letzten Aktualisierung
- **Fertig wenn:** Ein- und Ausschalten der JBL wird innerhalb weniger Sekunden angezeigt und der Akkuwert stimmt mit den Windows-Einstellungen überein.

### Phase 3b: Klick-Interaktion (direkt nach Phase 1 möglich)
- `PopupWindow`: randlos, Acrylic, über dem Widget verankert, schließt bei Fokusverlust
- Linksklick → `CreateDetailView()`, Rechtsklick → Aktionsmenü aus `GetActions()`
- Erst für Spotify und Kopfhörer umsetzen
- **Fertig wenn:** Beide Popups öffnen bei jeder Taskbar-Lage richtig (unten/oben, Auto-Hide eingeblendet), schließen beim Wegklicken und klauen Spotify nicht den Fokus.

### Phase 3c: Quest 3 + Auto-Wireless-ADB
- `QuestChargeEstimator` aus Java portieren, dazu Unit-Tests mit echten `dumpsys battery`-Ausgaben (lädt / lädt nicht / über 85 %)
- `AdbService` mit `DeviceMonitor`. Die Quest wird über `ro.serialno` zusammengeführt (USB + WLAN = ein Gerät).
- `WirelessAdbAutomator`: USB erkannt → IP → `tcpip 5555` → `connect` → Benachrichtigung „Kabel kann ab“. Abschaltbar.
- Wiederverbinden mit Backoff, Zustand „Neustart erkannt – einmal USB anstecken“
- Widget: nur sichtbar, wenn die Quest bekannt ist. Zeigt Akku %, beim Laden ⚡ + Restzeit. Grau, wenn nicht erreichbar.
- Details und Aktionen wie in Tabelle 1.6
- **Fertig wenn:** Quest per USB anstecken → nach wenigen Sekunden „Kabel kann ab“. Kabel ziehen → Akku läuft per WLAN weiter. Beim Laden stimmt die Restzeit grob mit der Ausgabe des alten Java-Tools überein.

### Phase 4: Taskbar-Fix
- **4a Diagnose zuerst:** Logger, der bei jedem Vordergrundwechsel den Topmost-Zustand der Taskbar und das oberste Fenster je Monitor protokolliert. Ein paar Tage normal nutzen und den Übeltäter finden.
- **4b** `RudeWindowFixer` (Shell-Hook + `NonRudeHWND` + Neuberechnung)
- **4c** `TaskbarTopmostGuard` als Rückfallebene, mit Vollbild-Erkennung und Ausnahmeliste
- Alles einzeln in den Einstellungen schaltbar
- **Fertig wenn:** Mit Steam, Brave und Discord im Wechsel kommt die Taskbar beim Ranfahren immer nach vorne. In echten Vollbild-Spielen und Videos bleibt sie unten.

### Phase 5: Feinschliff
- Einstellungsfenster: Gerät wählen, Widgets ein/aus, Monitor, Breite, Autostart
- Single-Instance (Mutex), Absturz-Log
- Release-Build (`dotnet publish -r win-x64`, ggf. NativeAOT)

---

## 4. Risiken und offene Fragen

- **Auto-Hide + Deskband:** von der Library nicht dokumentiert. Phase 1 klärt das früh.
- **Taskbar-Fix:** Ursache ist undokumentiertes Explorer-Verhalten. Windows-Updates können es ändern, deshalb mehrere Stufen und Diagnose-Log.
- **Wächter-Nebenwirkung:** Ein zu aggressives `HWND_TOPMOST` würde die Taskbar über Vollbild-Spiele legen. Darum Vollbild-Erkennung und Ausnahmeliste.
- **Akku:** nur Geräte mit HFP-Akkumeldung. Bei der JBL bestätigt.
- **Spotify-Funktionen jenseits von Play/Pause/Skip:** bräuchten die Web API.
- **Popups aus einem Kindfenster der Taskbar:** Fokus und Z-Order müssen früh getestet werden (Phase 3b). Rückfall: natives `TrackPopupMenuEx`.
- **Wireless ADB:**
  - Nach einem Neustart der Quest ist es aus, ohne einmal USB geht es dann nicht.
  - Ein Router-Wechsel ändert die IP. Dagegen hilft eine feste IP im Router.
  - Offenes `tcpip 5555` heißt: Jeder im WLAN, den die Quest erlaubt, kann sich verbinden. Im Heimnetz okay, in fremden WLANs aus.
- **ADB-Konflikte:** Andere Tools (Meta Quest Developer Hub, SideQuest, Android Studio) bringen eigene adb-Versionen mit, und verschiedene Server-Versionen werfen sich gegenseitig raus. Darum dieselbe `adb.exe` nutzen oder den Pfad einstellbar machen.
- **Platz in der Taskbar:** Mit zentrierten Icons und zwei Monitoren ist der freie Platz begrenzt. Breite einstellbar machen, eventuell Spotify und Akku auf verschiedene Monitore legen.

---

## 5. Quellen

- Deskband11Lib: https://db11l.kagamine-rin.com/ · https://github.com/airtaxi/Deskband11Lib
- GSMTC: https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager · https://devblogs.microsoft.com/oldnewthing/20231108-00/?p=108980
- Bluetooth-Akku über PnP-Property: https://github.com/nikvoronin/Xm4Battery
- RFCOMM-Alternative: https://github.com/SpartanX1/bluetooth_classic_battery_windows
- AdvancedSharpAdbClient: https://github.com/SharpAdb/AdvancedSharpAdbClient · https://www.nuget.org/packages/AdvancedSharpAdbClient
- Meta, ADB mit Quest (tcpip/connect, IP über `ip route`): https://developers.meta.com/horizon/documentation/unreal/ts-adb/ · https://developers.meta.com/vr/documentation/unity/ts-adb/
- tcpip nach Neustart erneut nötig (Community): https://anagan79.itch.io/quest-games-optimizer/devlog/518111/enable-adb-wireless
- RudeWindowFixer (Ursache + Fix): https://github.com/dechamps/RudeWindowFixer
- Microsoft Q&A, Taskbar hinter Fenstern: https://learn.microsoft.com/en-us/answers/questions/3853983/windows-11-taskbar-is-suddenly-behind-all-windows
