using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Settings;

/// <summary>Einstellungen der App. Wird als JSON in %AppData%\TaskbarTools\settings.json gespeichert.</summary>
public sealed class AppSettings
{
    /// <summary>
    /// Alle Widgets in der Taskbar, in Reihenfolge von links nach rechts.
    /// Ein Typ kann mehrfach vorkommen (z. B. mehrere Geräte-Akkus oder Schnellschalter).
    /// </summary>
    public List<WidgetInstanceSettings> Widgets { get; set; } = [];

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

    // ── Nur noch zum Übernehmen alter Einstellungen (vor den Widget-Instanzen) ──

    [Obsolete("Nur für die Migration.")] public string? HeadsetAddress { get; set; }

    [Obsolete("Nur für die Migration.")] public List<string>? DisabledWidgets { get; set; }

    [Obsolete("Nur für die Migration.")] public List<string>? WidgetOrder { get; set; }

    [Obsolete("Nur für die Migration.")] public Dictionary<string, WidgetLayoutSettings>? WidgetLayouts { get; set; }
}

/// <summary>Bekannte Widget-Typen.</summary>
public static class WidgetTypes
{
    public const string Spotify = "spotify";
    public const string Quest = "quest";
    public const string Battery = "battery";
    public const string Toggle = "toggle";
}

/// <summary>Ein Widget in der Taskbar.</summary>
public sealed class WidgetInstanceSettings
{
    /// <summary>Eindeutige Kennung dieser Instanz.</summary>
    public string Id { get; set; } = NewId();

    /// <summary>Typ, siehe <see cref="WidgetTypes"/>.</summary>
    public string Type { get; set; } = WidgetTypes.Spotify;

    public bool Enabled { get; set; } = true;

    public WidgetPlacement Placement { get; set; } = WidgetPlacement.Left;

    public WidgetMonitors Monitors { get; set; } = WidgetMonitors.All;

    /// <summary>
    /// Typabhängige Einstellungen. Geräte-Akku: "device" = Bluetooth-Adresse oder leer (automatisch).
    /// Schnellschalter: "toggle" = Art des Schalters.
    /// </summary>
    public Dictionary<string, string> Config { get; set; } = [];

    public string? Get(string key) => Config.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) ? value : null;

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];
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

/// <summary>Altes Format (nur Migration).</summary>
public sealed class WidgetLayoutSettings
{
    public WidgetPlacement Placement { get; set; } = WidgetPlacement.Left;

    public WidgetMonitors Monitors { get; set; } = WidgetMonitors.All;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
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
        if (Migrate(Current)) Save();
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

    /// <summary>
    /// Erster Start oder alte Einstellungen: Standard-Widgets anlegen bzw. aus dem alten Format übernehmen
    /// (je ein Spotify-, Kopfhörer- und Quest-Widget mit Reihenfolge, Platzierung und Schaltern).
    /// </summary>
#pragma warning disable CS0618 // Migration liest die alten Felder absichtlich.
    public static bool Migrate(AppSettings settings)
    {
        if (settings.Widgets.Count > 0) return false;

        var legacy = new (string LegacyId, string Type)[] { ("spotify", WidgetTypes.Spotify), ("headset", WidgetTypes.Battery), ("quest", WidgetTypes.Quest) };
        var order = settings.WidgetOrder ?? [];
        foreach (var (legacyId, type) in legacy.OrderBy(l => order.IndexOf(l.LegacyId) is var i and >= 0 ? i : int.MaxValue))
        {
            var layout = settings.WidgetLayouts?.GetValueOrDefault(legacyId) ?? new WidgetLayoutSettings();
            var instance = new WidgetInstanceSettings
            {
                Id = legacyId,
                Type = type,
                Enabled = settings.DisabledWidgets?.Contains(legacyId) != true,
                Placement = layout.Placement,
                Monitors = layout.Monitors,
            };
            if (type == WidgetTypes.Battery && settings.HeadsetAddress is { } address) instance.Config["device"] = address;
            settings.Widgets.Add(instance);
        }

        settings.HeadsetAddress = null;
        settings.DisabledWidgets = null;
        settings.WidgetOrder = null;
        settings.WidgetLayouts = null;
        return true;
    }
#pragma warning restore CS0618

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
