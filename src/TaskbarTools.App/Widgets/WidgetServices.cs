using TaskbarTools.Core.Bluetooth;
using TaskbarTools.Core.Media;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets;

/// <summary>
/// Gemeinsame Dienste, die mehrere Widget-Instanzen teilen (z. B. ein Bluetooth-Monitor für alle Akku-Widgets).
/// Gehören der App, nicht den Widgets – Widgets werden bei jeder Änderung im Editor neu erzeugt.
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

    /// <summary>Null, wenn adb.exe nicht gefunden wurde.</summary>
    public QuestService? Quest { get; } = quest;
}
