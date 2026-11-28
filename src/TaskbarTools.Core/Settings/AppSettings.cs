using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Settings;

/// <summary>Einstellungen der App. Wird als JSON in %AppData%\TaskbarTools\settings.json gespeichert.</summary>
public sealed class AppSettings
{
    /// <summary>Bluetooth-Adresse (12 Hex-Zeichen, z. B. "AABBCCDDEEFF") des überwachten Kopfhörers. Null = automatisch.</summary>
    public string? HeadsetAddress { get; set; }

    /// <summary>Pfad zu adb.exe. Null = automatisch suchen (PATH, winget, Android SDK).</summary>
    public string? AdbPath { get; set; }

    /// <summary>Beim Anstecken der Quest per USB automatisch Wireless ADB aktivieren und verbinden.</summary>
    public bool AutoWirelessAdb { get; set; } = true;

    /// <summary>Seriennummer (ro.serialno) der zuletzt gesehenen Quest.</summary>
    public string? QuestSerial { get; set; }

    /// <summary>Zuletzt bekannte WLAN-IP der Quest, für das automatische Wiederverbinden.</summary>
    public string? QuestLastIp { get; set; }

    /// <summary>Taskbar-Wächter: hält die Taskbar im Vordergrund, wenn Explorer das fälschlich aufhebt.</summary>
    public bool TaskbarFixEnabled { get; set; } = true;

    /// <summary>Prozessnamen (ohne .exe), bei denen die Taskbar nie nach vorne geholt wird (z. B. Spiele im randlosen Fenster).</summary>
    public List<string> TaskbarFixExcludedProcesses { get; set; } = [];

    /// <summary>Ausgeschaltete Widgets (Ids wie "spotify", "headset", "quest").</summary>
    public List<string> DisabledWidgets { get; set; } = [];

    /// <summary>Reihenfolge der Widgets von links nach rechts (Ids). Fehlende Widgets kommen ans Ende.</summary>
    public List<string> WidgetOrder { get; set; } = [];

    /// <summary>Platzierung und Monitore pro Widget-Id. Fehlende Einträge = Standardwerte.</summary>
    public Dictionary<string, WidgetLayoutSettings> WidgetLayouts { get; set; } = [];
}

/// <summary>Wo in der Taskbar ein Widget sitzt.</summary>
public enum WidgetPlacement
{
    /// <summary>Ganz links in der Taskbar.</summary>
    Left,

    /// <summary>Links, direkt neben dem Startknopf (bei zentrierter Taskbar).</summary>
    NextToStart,

    /// <summary>Rechts, direkt links vom Infobereich (Tray). Rechts vom Tray ist kein Platz.</summary>
    NextToTray,
}

/// <summary>Auf welchen Monitoren ein Widget erscheint.</summary>
public enum WidgetMonitors
{
    All,
    PrimaryOnly,
    SecondaryOnly,
}

public sealed class WidgetLayoutSettings
{
    public WidgetPlacement Placement { get; set; } = WidgetPlacement.Left;

    public WidgetMonitors Monitors { get; set; } = WidgetMonitors.All;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

/// <summary>Lädt und speichert <see cref="AppSettings"/>. Fehlerhafte Dateien werden gesichert und durch Standardwerte ersetzt.</summary>
public sealed class SettingsStore
{
    private readonly string _path;
    private readonly Lock _lock = new();

    public SettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.ConfigDirectory, "settings.json");
        Current = Load();
    }

    public AppSettings Current { get; }

    /// <summary>Ändert die Einstellungen und speichert sie sofort.</summary>
    public void Update(Action<AppSettings> change)
    {
        lock (_lock)
        {
            change(Current);
            Save();
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Warn($"Einstellungen ungültig, Standardwerte werden verwendet: {_path}", ex);
            TryBackupBrokenFile();
            return new AppSettings();
        }
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(Current, AppSettingsJsonContext.Default.AppSettings);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
        }
    }

    private void TryBackupBrokenFile()
    {
        try
        {
            File.Copy(_path, _path + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
        }
        catch
        {
            // ignorieren
        }
    }
}
