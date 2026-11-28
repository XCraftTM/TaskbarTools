# TaskbarTools

Small widgets right inside the Windows 11 taskbar, built with [Deskband11Lib](https://github.com/airtaxi/Deskband11Lib) (WinUI 3, .NET 10).

| Widget | Shows | Left click | Right click |
|---|---|---|---|
| **Spotify** | Cover, title, progress, ⏮ ⏯ ⏭ | Large cover, time, shuffle/repeat | Open Spotify, controls, copy title |
| **Device battery** (any number) | Icon per device kind (headphones, mouse, keyboard, controller, …), battery in % | Name, kind, status, battery | Bluetooth settings, choose another device |
| **Meta Quest** | Battery, remaining charge time while charging | Power, mAh, temperature, connection | Wireless ADB, disconnect Wi-Fi, copy IP, scrcpy |
| **Quick toggle** (any number) | Round button, accent color = on | – (click toggles) | Toggle, related Windows settings page |

Quick toggles: auto-hide taskbar, dark mode, Bluetooth, Wi-Fi, mute microphone, keep awake, hidden files, file extensions, high performance power plan, pause Windows Update for 7 days (asks for admin rights).

**Widget editor** (tray icon → "Widget editor …" or right-click a widget): a mock taskbar with three areas: far left, next to the Start button, and next to the notification area. Drag & drop widgets to rearrange them, add new ones from the palette, click one to configure or remove it. Each widget can appear on all monitors, only the primary monitor or only secondary monitors. Windows offers no room for third-party content to the right of the notification area.

Also included is the **taskbar guard**: it brings the (auto-hidden) taskbar back to the front when Windows wrongly puts it behind normal windows.

## Installation

Download one of these from [Releases](https://github.com/XCraftTM/TaskbarTools/releases):

| File | What it is |
|---|---|
| `TaskbarTools-<version>-setup-x64.exe` | **Recommended.** Setup wizard with options for autostart, desktop icon and launching after install. |
| `TaskbarTools-<version>-x64.msi` | Windows Installer package, e.g. for deployment. Autostart is on by default; turn it off with `msiexec /i TaskbarTools-<version>-x64.msi AUTOSTART=0`. |
| `TaskbarTools-<version>-win-x64.zip` | Portable: extract to a permanent folder and run `TaskbarTools.exe`. |

Both installers install for the current user only, without admin rights, to `%LOCALAPPDATA%\Programs\TaskbarTools`, add a Start menu entry and can be removed via Settings → Apps. Updating closes a running TaskbarTools automatically. Your settings are kept on uninstall.

Everything is self-contained: no .NET or Windows App SDK runtime needs to be installed. The files are not code-signed, so SmartScreen may warn on first start ("More info" → "Run anyway").

## Requirements

- Windows 11 24H2 or later (build 26100+, tested on 26300)
- For the Quest widget: `adb` (e.g. `winget install Google.PlatformTools`), developer mode on the Quest, USB debugging allowed once
- Optional: `scrcpy` for screen mirroring
- To build: .NET 10 SDK

## Building

```powershell
# Development
dotnet build TaskbarTools.slnx -p:Platform=x64
dotnet test --project tests/TaskbarTools.Core.Tests/TaskbarTools.Core.Tests.csproj -p:Platform=x64

# Release build (self-contained folder in publish\win-x64)
.\scripts\publish.ps1

# Release build, install to %LOCALAPPDATA%\Programs\TaskbarTools, register autostart, start
.\scripts\publish.ps1 -Install

# ... without autostart
.\scripts\publish.ps1 -Install -NoAutostart

# Release artifacts (zip, EXE installer, MSI) in publish\installers
# EXE installer needs Inno Setup 6: winget install JRSoftware.InnoSetup; the MSI uses WiX via NuGet
.\scripts\build-installers.ps1
```

`TaskbarTools.exe --exit` closes a running instance and waits until it has exited (used by the installers).

> **Terminals inside MSIX apps:** A process started from a packaged app (Store terminal, Claude Desktop, …) sees a virtualized `AppData` and `HKCU`. That's why `publish.ps1 -Install` starts TaskbarTools via Task Scheduler, and TaskbarTools registers its own autostart (`--enable-autostart`). If you start the exe by hand, double-click it in Explorer rather than launching it from such a terminal. Open settings: tray icon → "Settings …" or start the exe a second time.

## How it works

- **Widgets:** Each widget is a small window that Deskband11Lib attaches to the taskbar as a child window. After an Explorer restart or DPI change, all of them are reattached. On a left or right taskbar (Windows 11 26H2+) the widgets switch to a compact vertical layout, and popups open next to the taskbar. Popups are separate borderless windows, because XAML flyouts would be clipped by the taskbar window.
- **Spotify:** Windows media API (Global System Media Transport Controls), no Spotify login needed.
- **Device battery:** Device properties via cfgmgr32. The battery level comes from the "Hands-Free AG" node (`{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2`) or the `BTHLE` node for Bluetooth LE, the connection state from the device node. The device kind comes from the Class of Device, BLE appearance or name.
- **Quest:** The app uses the existing `adb.exe` (device events via `adb track-devices`) and reads the battery via `dumpsys battery`. The remaining charge time is measured from the change of the "charge counter" (otherwise estimated from the charger data), combined with a CC/CV model (full rate up to 85 %, half rate after that).
  When plugged in via USB: read the Wi-Fi IP → `tcpip 5555` → `connect` → notification "cable can be unplugged". If the Wi-Fi connection drops, the app reconnects with backoff. After the Quest reboots, USB is needed once.
- **Taskbar guard:** Explorer drops "always on top" from the taskbar when it thinks a fullscreen app is running. Invisible fullscreen overlays or a timing bug when restoring windows trigger this by mistake. The guard checks on every foreground change and every 2 s. If no real fullscreen app is running, it first lets Explorer recalculate (approach from [RudeWindowFixer](https://github.com/dechamps/RudeWindowFixer)) and otherwise forces it via `SetWindowPos`. Every correction is logged together with the likely culprit.

## Files

| What | Where |
|---|---|
| Settings | `%AppData%\TaskbarTools\settings.json` |
| Logs (14 days) | `%LocalAppData%\TaskbarTools\logs` |
| Installation (`-Install`) | `%LocalAppData%\Programs\TaskbarTools` |

The original plan and research notes are in [PLAN.md](PLAN.md).

## License

[MIT](LICENSE). Uses [Deskband11Lib](https://github.com/airtaxi/Deskband11Lib), [WinUIEx](https://github.com/dotMorten/WinUIEx) and the [Windows App SDK](https://github.com/microsoft/WindowsAppSDK), all MIT licensed.
