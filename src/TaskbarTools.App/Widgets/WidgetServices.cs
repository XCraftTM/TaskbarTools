using TaskbarTools.Core.Bluetooth;
using TaskbarTools.Core.Media;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets;

/// <summary>
/// Services shared by several widget instances (e.g. one Bluetooth monitor for all battery widgets).
/// Owned by the app, not the widgets – widgets are recreated on every change in the editor.
/// </summary>
public sealed class WidgetServices(
    SettingsStore settings,
    SpotifyMediaService spotify,
    BluetoothBatteryMonitor bluetooth,
    QuickToggleService toggles,
    QuestService? quest)
{
    public SettingsStore Settings { get; } = settings;

    public SpotifyMediaService Spotify { get; } = spotify;

    public BluetoothBatteryMonitor Bluetooth { get; } = bluetooth;

    public QuickToggleService Toggles { get; } = toggles;

    /// <summary>Null if adb.exe was not found.</summary>
    public QuestService? Quest { get; } = quest;
}
