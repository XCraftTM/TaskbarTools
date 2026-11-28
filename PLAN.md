# TaskbarTools: Plan

A small widget directly in the Windows 11 taskbar (via **Deskband11Lib**) with:

1. **Spotify**: current track/artist/cover, play/pause, next, previous
2. **Bluetooth headphones**: battery level and connection status
3. **Meta Quest 3**: battery level when connected, and remaining charge time while charging. This is the port of the old Java tool `ChargeTimer`.
4. **Auto wireless ADB**: When the Quest is plugged in via USB, wireless ADB is enabled and connected automatically. The cable can be unplugged right after.
5. **Left click / right click** on every widget:
   - Left click opens a detail popup.
   - Right click opens a menu with quick actions.
6. **Taskbar fix**: The auto-hidden taskbar should no longer end up behind normal windows (Steam, Brave …).

Status: 2026-11-27

---

## 1. Research findings

### 1.1 Deskband11Lib (airtaxi, MIT)

- **What it does:** The app's window becomes a child window of `Shell_TrayWnd` (or `Shell_SecondaryTrayWnd` on additional monitors) via `SetParent` and is placed into the free area of the taskbar with `SetWindowPos`/`SetWindowRgn`. The button positions come from UI Automation (`StartButton`, widgets, app buttons).
- **Packages:** `Deskband11Lib.WinUI` or `Deskband11Lib.Wpf` (both pull in `Deskband11Lib.Core`). Repo version 1.5.1.
- **Requirements:** Windows 11, **.NET 10** (`net10.0-windows10.0.26100.0`), plus Windows App SDK 2.2 for WinUI.
  Tested with .NET SDK 10.0.404 ✅ and Windows build 26300 ✅.
- **Minimal code:**
  ```csharp
  var host = new TaskbarContentHost(window, rootElement, new TaskbarContentHostOptions
  {
      PreferredWidth = 360,
      PreferredHeight = 48,
      Placement = TaskbarContentPlacement.Auto,
      PreferredMonitorIdentity = 0, // 0 = primary monitor
  });
  await host.AttachWhenLayoutReadyAsync();
  window.Activate();
  ```
- **What the app has to handle itself:**
  - Handle `TaskbarWindowRecreationRequired` when Explorer restarts, the DPI changes or a monitor is disconnected: rebuild the window and re-attach the host.
  - Vertical taskbar (`IsTaskbarVertical`): more compact layout.
- **Not documented:** Behavior with auto-hide and theme (light/dark) under WinUI/WPF. Since the widget is a child window of the taskbar, it should show and hide along with it. This has to be tested in phase 1.
- **Maturity:** young project (~50 stars), no open issues.

### 1.2 Spotify control: Windows media API (no Spotify login)

- `Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager` (GSMTC) provides all media sessions. This is the same source the Windows volume flyout uses.
- The Spotify session is found via `SourceAppUserModelId` (contains "Spotify").
- Data: `TryGetMediaPropertiesAsync()` (title, artist, album, `Thumbnail` = cover), `GetPlaybackInfo()`, `GetTimelineProperties()`.
- Control: `TryTogglePlayPauseAsync()`, `TrySkipNextAsync()`, `TrySkipPreviousAsync()`.
- Events instead of polling in a loop: `SessionsChanged`, `MediaPropertiesChanged`, `PlaybackInfoChanged`.
- **Advantage:** no OAuth, no Spotify developer app, no Premium required.
- **Limits:** no like, no playlists, no device selection. That would only be possible via the Spotify Web API (OAuth, Premium required for control). That is a later option.
- **Extra (optional):** Spotify-only volume via the Core Audio session of the Spotify process (e.g. NAudio `AudioSessionManager`).

### 1.3 Bluetooth battery and connection: verified ✅

Checked with PowerShell (`Get-PnpDeviceProperty`):

| Device / node | Property | Value |
|---|---|---|
| `JBL Tune 770NC Hands-Free AG` (`BTHENUM\{0000111E-…}`) | Battery `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` | **10 %** |
| `JBL Tune 770NC` (`BTHENUM\DEV_AABBCCDDEEFF`) | Connected `{83DA6326-97A6-4088-9453-A1923F573B29} 15` | **True** |

- The **battery** is on the **Hands-Free AG node** (HFP). The **connection status** is on the main node `DEV_<MAC>`.
- When the device is disconnected, the **last known** battery value remains there. So always show it together with the connection status.
- Only works for headphones that report their battery via HFP. The JBL does. BLE devices (e.g. an Xbox controller, 97 %) report the battery under the same key on the `BTHLE` node; the GATT Battery Service is also possible later.
- **Implementation (without WMI, which is slow and leaks handles):**
  - Connection via events: `BluetoothDevice.FromBluetoothAddressAsync(addr)` → `ConnectionStatus` + `ConnectionStatusChanged`.
  - Battery: poll `DeviceInformation.CreateFromIdAsync(id, ["{104EA319-…} 2"], DeviceInformationKind.Device)` every 60 s and additionally right after every connection event. Alternative: `CM_Get_DevNode_PropertyW` via P/Invoke.
  - Device selection: the paired devices are listed, and the headphones are selected once in the settings.

### 1.4 Quest 3: old Java tool (`DisplayTimeLeftAndroid/ChargeTimer.java`)

**What it does today:** a Swing window (always on top) that runs `adb shell dumpsys battery` every 10 s and evaluates:

- `level`, `Charge counter` (µAh), `Max charging current` (µA), `Max charging voltage` (µV), `voltage` (mV), `status: 2` = charging
- **Charge rate:**
  - Preferably from the change of `Charge counter` over time (at least 30 s apart), exponentially smoothed with 0.65 / 0.35.
  - Fallback: input power Vin × Iin × 0.91 efficiency ÷ battery voltage.
- **Capacity:** `counter / (level/100)`
- **Remaining time with a CC/CV model:**
  - Full rate up to 85 %, half rate for the last 15 %.
  - If the battery is already above 85 %, everything is calculated at half rate.
- Display: remaining time, %, W · mA, mAh level

**Port to C#:** The logic is carried over 1:1 as `QuestChargeEstimator` (pure calculation, easy to cover with unit tests).

Two bugs get fixed along the way:

- `adb shell` without `-s <serial>` fails as soon as two devices are connected. That happens when the Quest is attached via USB **and** Wi-Fi, or when a phone is also connected via ADB.
- The comment says 30 s, but the code polls every 10 s.

`adb` can be installed via winget (`Google.PlatformTools`); tested with version 36.0.2.

### 1.5 ADB and auto wireless ADB

- **Library:** `AdvancedSharpAdbClient` (NuGet, supports .NET 10). It talks the adb server protocol directly instead of starting `adb.exe` and parsing its output.
  - `DeviceMonitor` reports devices via events: `DeviceConnected`, `DeviceDisconnected`, `DeviceChanged`.
  - The adb server is started on demand with `AdbServer.StartServer(path-to-adb.exe)`.
- **Auto wireless sequence (Meta docs):**
  1. Device appears via USB (serial without `:`), state `device`, model `Quest 3`.
     Detection via `getprop ro.product.model` / `ro.product.manufacturer` = Oculus.
  2. Determine the IP: `ip route`, the address after `src` in the `wlan0` line.
  3. `tcpip 5555`: adbd restarts, USB disappears briefly and comes back.
  4. `connect <ip>:5555`, then check that `<ip>:5555` shows up as `device`.
  5. "🟢 Cable can be unplugged" notice as a Windows notification and in the widget.
- **Duplicate entries:** With USB + Wi-Fi the same Quest shows up twice. It is merged via `ro.serialno`. Queries prefer USB, otherwise Wi-Fi.
- **Reconnecting:**
  - Remember the last IP. If the Wi-Fi connection drops (standby), try `connect` every 30–60 s with backoff.
  - After a **restart of the Quest, tcpip is off again**. USB has to be plugged in once; the widget shows this.
- **Requirements:** developer mode on the Quest, USB debugging allowed once ("Always allow").
- **Extras from ADB:** temperature (`dumpsys battery` → `temperature`), free storage, current app (`dumpsys activity`). Controller battery level is not documented on the Quest and needs to be tried out first.

### 1.6 Left-click and right-click popups

- A widget is a **child window of the taskbar** and clipped by `SetWindowRgn`. WinUI flyouts would be cut off or misplaced inside it.
- **Solution:** custom borderless top-level windows, just like the built-in Windows taskbar flyouts:
  - **Detail popup** (left click):
    - Acrylic/Mica background, anchored above the widget, positioned based on `TaskbarEdge`.
    - Closes on focus loss (`WM_ACTIVATE` / `Activated` → Deactivated) or with Esc.
  - **Quick action menu** (right click): either the same popup window in a compact menu style or a native `TrackPopupMenuEx`. Native is the most robust but looks less like Windows 11.
- Each widget provides a **compact view**, a **detail view** and a **list of actions** through a common interface (see 2.).

**Planned contents:**

| Widget | Left click: details | Right click: quick actions |
|---|---|---|
| Spotify | large cover, progress bar, shuffle/repeat (`TryChangeShuffleActiveAsync`, `TryChangeAutoRepeatModeAsync`), Spotify volume | open Spotify, next/previous, copy title + artist |
| Headphones | battery, connected since / last seen, device name | open Bluetooth settings (`ms-settings:bluetooth`), choose another device, *later:* connect/disconnect (undocumented, may require admin) |
| Quest 3 | battery, remaining time, W · mA, mAh, temperature, USB/Wi-Fi, IP, battery history as a mini chart | enable wireless ADB now, disconnect Wi-Fi, copy IP, start `scrcpy` (if installed), restart (with confirmation) |
| Taskbar fix | (in the tray menu) status, recent interventions, open diagnostic log | fix on/off, diagnostics on/off |

### 1.7 Taskbar disappears behind windows

**Cause:** Explorer has an internal "Rude Window Manager". If it thinks a fullscreen app is running on a monitor, it removes `WS_EX_TOPMOST` from the taskbar. It relies on shell hook messages (`HSHELL_WINDOWACTIVATED`, `HSHELL_RUDEAPPACTIVATED`, undocumented `0x35`/`0x36` for fullscreen on/off) and checks which window is on top on the monitor. Two known failure cases:

- **A) Invisible fullscreen overlays:** Windows with `WS_EX_LAYERED` + `WS_EX_TRANSPARENT`/`WS_EX_NOACTIVATE` covering the whole screen (e.g. NVIDIA overlay, game overlays) count as "fullscreen".
- **B) Race condition:** When a minimized window is activated, it is briefly still at (-32000, -32000). Explorer then evaluates the wrong window and only corrects itself on the next activation. Chromium browsers (Brave!) are prone to this.

On the test machine, `nvcontainer` (NVIDIA), `steamwebhelper` and Brave were running, all typical triggers. No transparent fullscreen overlay was visible during the test, so the bug has to be logged the next time it occurs (see phase 4a).

**Known fix (RudeWindowFixer, dechamps):**

1. Invisible message window + `RegisterShellHookWindow`.
2. On every shell hook message, start a 50 ms timer (debouncing).
3. In the timer:
   - Mark all visible layered+transparent/noactivate windows with the property `NonRudeHWND` and send `0x36` (fullscreen off) for each.
   - Then send `HSHELL_MONITORCHANGED` so Explorer recalculates its state.
   - Send via `BroadcastSystemMessage(BSF_POSTMESSAGE, BSM_APPLICATIONS, RegisterWindowMessage("SHELLHOOK"), …)`.

The author only tested this on 21H2. An issue from June 2026 reports "no longer works". **We do not rely on it alone.**

**Our approach, in stages:**

1. **Make Explorer recalculate**, as described above. This is clean; Explorer corrects itself.
2. **Guard as a fallback:**
   - Use `SetWinEventHook(EVENT_SYSTEM_FOREGROUND, …)` and a mouse-edge check (taskbar slides in) to detect whether `Shell_TrayWnd` has lost its `WS_EX_TOPMOST`.
   - If so **and no real fullscreen app is running**, call `SetWindowPos(tray, HWND_TOPMOST, 0,0,0,0, SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE)`. This applies to all `Shell_*TrayWnd`.
   - Detect real fullscreen: `SHQueryUserNotificationState` (`QUNS_RUNNING_D3D_FULL_SCREEN`, `QUNS_BUSY`, `QUNS_PRESENTATION_MODE`) and the foreground window's frame covering the whole monitor.
   - Exclusion list for processes (games, video players) in the settings.
3. **Diagnostic log:** When the guard intervenes, log which window was on top on the monitor (process, class, styles). This reveals the real culprit (e.g. Steam overlay, NVIDIA, Game Bar).

Further notes: Xbox Game Bar and "Optimizations for windowed games" are also mentioned as triggers in Microsoft forums. Testing with them turned off is worthwhile.

---

## 2. Technical decisions

| Topic | Decision | Reason |
|---|---|---|
| UI | **WinUI 3** (Windows App SDK, unpackaged) | Main target of the library, Fluent look like the taskbar, NativeAOT possible. WPF would be the simpler alternative. |
| Language | C# / .NET 10 | Required by the library |
| Tray icon | `H.NotifyIcon.WinUI` | Settings, restarting the widget, exit |
| Settings | JSON in `%AppData%\TaskbarTools\settings.json` | simple |
| Autostart | `HKCU\…\Run` | no admin required |
| Logs | File in `%LocalAppData%\TaskbarTools\logs` | for taskbar diagnostics |
| ADB | **Implemented:** the existing `adb.exe` directly (path detected automatically or configurable), device events via `adb track-devices` | Instead of `AdvancedSharpAdbClient`: no extra dependency, guaranteed to be the same adb server as on the command line |
| Popups | custom borderless top-level windows | Flyouts inside the taskbar's child window would be cut off |

**Widget interface**, so new widgets are easy to add:

```csharp
public interface ITaskbarWidget
{
    string Id { get; }
    bool IsVisible { get; }                 // e.g. Quest only when known/connected
    UIElement CreateCompactView();          // in the taskbar
    UIElement CreateDetailView();           // left-click popup
    IReadOnlyList<WidgetAction> GetActions(); // right-click menu
}
```

**Implemented (phase 1):** **One window and one `TaskbarContentHost` per widget.** Each widget thus gets its own slot in the library, ordered via `ManualSlotPriority` = `Order`.
- Reason: `PreferredWidth` is only read when attaching. With a shared host, everything would have to be rebuilt whenever a widget (e.g. Quest) is shown or hidden.
- On Explorer restart, DPI change or monitor change, `WidgetManager` rebuilds all windows.

**Project structure:**

```
TaskbarTools.slnx
src/
  TaskbarTools.App/          WinUI 3: app, tray icon, deskband host, views
    Widgets/SpotifyWidget/     Compact.xaml, Details.xaml, actions
    Widgets/HeadsetWidget/
    Widgets/QuestWidget/
    Popups/PopupWindow.cs      borderless window, anchored to the taskbar
    Views/SettingsWindow.xaml
  TaskbarTools.Core/         no UI, testable
    Media/SpotifyMediaService.cs
    Bluetooth/BluetoothBatteryService.cs
    Adb/AdbService.cs              start server, DeviceMonitor, commands with -s
    Adb/WirelessAdbAutomator.cs    USB detected → tcpip → connect, reconnecting
    Quest/QuestBatteryService.cs   query + parse dumpsys battery
    Quest/QuestChargeEstimator.cs  port of the Java logic (CC/CV)
    Taskbar/RudeWindowFixer.cs
    Taskbar/TaskbarTopmostGuard.cs
    Taskbar/FullscreenDetector.cs
    Native/User32.cs, Shell32.cs, CfgMgr32.cs
    Settings/AppSettings.cs
tests/
  TaskbarTools.Core.Tests/
```

The taskbar fix runs **independently of the widget**. So it also works while the widget is being re-attached after an Explorer restart.

---

## 3. Phases

### Phase 0: Scaffolding
- Solution, projects, NuGet packages, tray icon with "Exit"
- Verify that the library's WinUI sample runs on the target system
- **Done when:** The app starts and exits cleanly via the tray icon.

### Phase 1: Deskband host
- Empty widget (e.g. "Hello") with `TaskbarContentHost` in the taskbar
- `TaskbarWindowRecreationRequired` → rebuild the window
- Transparent background, adopt the taskbar's light/dark theme
- **Test:** auto-hide (does the widget hide too?), Explorer restart, second monitor, DPI change
- **Done when:** The widget survives `taskkill /f /im explorer.exe` and auto-hide.

### Phase 2: Spotify
- `SpotifyMediaService`: find the session, subscribe to events, load the cover as a bitmap
- UI: cover (32 px), title/artist (marquee or truncated), ⏮ ⏯ ⏭
- States: "Spotify not open", "paused", "playing"
- Optional: mouse wheel = Spotify volume, click on the cover = bring Spotify to the foreground
- **Done when:** Track changes show up immediately and all three buttons work.

### Phase 3: Bluetooth battery
- `BluetoothBatteryService`: list paired devices, monitor the selected device
- Connection via events, battery polled every 60 s and on every connect
- UI: headphone icon + percent. Grayed out when disconnected (last value in parentheses). Warning color below 20 %.
- Tooltip: device name, time of the last update
- **Done when:** Turning the headphones on and off is shown within a few seconds and the battery value matches the Windows settings.

### Phase 3b: Click interaction (possible right after phase 1)
- `PopupWindow`: borderless, acrylic, anchored above the widget, closes on focus loss
- Left click → `CreateDetailView()`, right click → action menu from `GetActions()`
- Implement for Spotify and headphones first
- **Done when:** Both popups open correctly in every taskbar position (bottom/top, auto-hide shown), close when clicking away and don't steal focus from Spotify.

### Phase 3c: Quest 3 + auto wireless ADB
- Port `QuestChargeEstimator` from Java, with unit tests based on real `dumpsys battery` outputs (charging / not charging / above 85 %)
- `AdbService` with `DeviceMonitor`. The Quest is merged via `ro.serialno` (USB + Wi-Fi = one device).
- `WirelessAdbAutomator`: USB detected → IP → `tcpip 5555` → `connect` → notification "Cable can be unplugged". Can be turned off.
- Reconnect with backoff, state "Restart detected – plug in USB once"
- Widget: only visible when the Quest is known. Shows battery %, and ⚡ + remaining time while charging. Gray when unreachable.
- Details and actions as in table 1.6
- **Done when:** Plug in the Quest via USB → "Cable can be unplugged" after a few seconds. Unplug the cable → battery keeps updating via Wi-Fi. While charging, the remaining time roughly matches the output of the old Java tool.

### Phase 4: Taskbar fix
- **4a Diagnostics first:** a logger that records the taskbar's topmost state and the top window per monitor on every foreground change. Use it normally for a few days and find the culprit.
- **4b** `RudeWindowFixer` (shell hook + `NonRudeHWND` + recalculation)
- **4c** `TaskbarTopmostGuard` as a fallback, with fullscreen detection and exclusion list
- Everything individually switchable in the settings
- **Done when:** While switching between Steam, Brave and Discord, the taskbar always comes to the front when revealed. In real fullscreen games and videos it stays behind.

### Phase 5: Polish
- Settings window: choose device, widgets on/off, monitor, width, autostart
- Single instance (mutex), crash log
- Release build (`dotnet publish -r win-x64`, possibly NativeAOT)

---

## 4. Risks and open questions

- **Auto-hide + deskband:** not documented by the library. Phase 1 clarifies this early.
- **Taskbar fix:** The cause is undocumented Explorer behavior. Windows updates can change it, hence multiple stages and a diagnostic log.
- **Guard side effect:** An overly aggressive `HWND_TOPMOST` would put the taskbar over fullscreen games. Hence fullscreen detection and an exclusion list.
- **Battery:** only devices that report their battery via HFP. Confirmed for the JBL.
- **Spotify features beyond play/pause/skip:** would require the Web API.
- **Popups from a taskbar child window:** focus and z-order need to be tested early (phase 3b). Fallback: native `TrackPopupMenuEx`.
- **Wireless ADB:**
  - It is off after a restart of the Quest; without plugging in USB once it won't work.
  - Changing routers changes the IP. A fixed IP in the router helps.
  - An open `tcpip 5555` means anyone on the Wi-Fi network whom the Quest allows can connect. Fine on a home network, turn it off on foreign networks.
- **ADB conflicts:** Other tools (Meta Quest Developer Hub, SideQuest, Android Studio) ship their own adb versions, and different server versions kick each other out. Hence use the same `adb.exe` or make the path configurable.
- **Space in the taskbar:** With centered icons and two monitors, free space is limited. Make the width configurable, possibly put Spotify and battery on different monitors.

---

## 5. Sources

- Deskband11Lib: https://db11l.kagamine-rin.com/ · https://github.com/airtaxi/Deskband11Lib
- GSMTC: https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager · https://devblogs.microsoft.com/oldnewthing/20231108-00/?p=108980
- Bluetooth battery via PnP property: https://github.com/nikvoronin/Xm4Battery
- RFCOMM alternative: https://github.com/SpartanX1/bluetooth_classic_battery_windows
- AdvancedSharpAdbClient: https://github.com/SharpAdb/AdvancedSharpAdbClient · https://www.nuget.org/packages/AdvancedSharpAdbClient
- Meta, ADB with Quest (tcpip/connect, IP via `ip route`): https://developers.meta.com/horizon/documentation/unreal/ts-adb/ · https://developers.meta.com/vr/documentation/unity/ts-adb/
- tcpip needed again after restart (community): https://anagan79.itch.io/quest-games-optimizer/devlog/518111/enable-adb-wireless
- RudeWindowFixer (cause + fix): https://github.com/dechamps/RudeWindowFixer
- Microsoft Q&A, taskbar behind windows: https://learn.microsoft.com/en-us/answers/questions/3853983/windows-11-taskbar-is-suddenly-behind-all-windows
