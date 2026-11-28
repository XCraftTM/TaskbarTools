using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Settings;

/// <summary>App settings. Stored as JSON in %AppData%\TaskbarTools\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>
    /// All widgets in the taskbar, ordered left to right.
    /// A type can appear more than once (e.g. several device batteries or quick toggles).
    /// </summary>
    public List<WidgetInstanceSettings> Widgets { get; set; } = [];

    /// <summary>Path to adb.exe. Null = search automatically (PATH, winget, Android SDK).</summary>
    public string? AdbPath { get; set; }

    /// <summary>Automatically enable and connect wireless ADB when the Quest is plugged in via USB.</summary>
    public bool AutoWirelessAdb { get; set; } = true;

    /// <summary>Serial number (ro.serialno) of the last seen Quest.</summary>
    public string? QuestSerial { get; set; }

    /// <summary>Last known Wi-Fi IP of the Quest, for automatic reconnecting.</summary>
    public string? QuestLastIp { get; set; }

    /// <summary>Taskbar guard: keeps the taskbar in front when Explorer wrongly drops it.</summary>
    public bool TaskbarFixEnabled { get; set; } = true;

    /// <summary>Process names (without .exe) for which the taskbar is never brought to the front (e.g. games in borderless windows).</summary>
    public List<string> TaskbarFixExcludedProcesses { get; set; } = [];

    // ── Only used to carry over old settings (from before widget instances) ──

    [Obsolete("Migration only.")] public string? HeadsetAddress { get; set; }

    [Obsolete("Migration only.")] public List<string>? DisabledWidgets { get; set; }

    [Obsolete("Migration only.")] public List<string>? WidgetOrder { get; set; }

    [Obsolete("Migration only.")] public Dictionary<string, WidgetLayoutSettings>? WidgetLayouts { get; set; }
}

/// <summary>Known widget types.</summary>
public static class WidgetTypes
{
    public const string Spotify = "spotify";
    public const string Quest = "quest";
    public const string Battery = "battery";
    public const string Toggle = "toggle";
}

/// <summary>A widget in the taskbar.</summary>
public sealed class WidgetInstanceSettings
{
    /// <summary>Unique ID of this instance.</summary>
    public string Id { get; set; } = NewId();

    /// <summary>Type, see <see cref="WidgetTypes"/>.</summary>
    public string Type { get; set; } = WidgetTypes.Spotify;

    public bool Enabled { get; set; } = true;

    public WidgetPlacement Placement { get; set; } = WidgetPlacement.Left;

    public WidgetMonitors Monitors { get; set; } = WidgetMonitors.All;

    /// <summary>
    /// Type-specific settings. Device battery: "device" = Bluetooth address, or empty (automatic).
    /// Quick toggle: "toggle" = kind of toggle.
    /// </summary>
    public Dictionary<string, string> Config { get; set; } = [];

    public string? Get(string key) => Config.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value) ? value : null;

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];
}

/// <summary>Where in the taskbar a widget sits.</summary>
public enum WidgetPlacement
{
    /// <summary>Far left of the taskbar.</summary>
    Left,

    /// <summary>Left, right next to the Start button (with a centered taskbar).</summary>
    NextToStart,

    /// <summary>Right, just left of the notification area (tray). There is no room to the right of the tray.</summary>
    NextToTray,
}

/// <summary>Which monitors a widget appears on.</summary>
public enum WidgetMonitors
{
    All,
    PrimaryOnly,
    SecondaryOnly,
}

/// <summary>Old format (migration only).</summary>
public sealed class WidgetLayoutSettings
{
    public WidgetPlacement Placement { get; set; } = WidgetPlacement.Left;

    public WidgetMonitors Monitors { get; set; } = WidgetMonitors.All;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

/// <summary>Loads and saves <see cref="AppSettings"/>. Broken files are backed up and replaced with defaults.</summary>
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

    /// <summary>Changes the settings and saves them immediately.</summary>
    public void Update(Action<AppSettings> change)
    {
        lock (_lock)
        {
            change(Current);
            Save();
        }
    }

    /// <summary>
    /// First start or old settings: create the default widgets, or carry them over from the old format
    /// (one Spotify, headphones and Quest widget each, with order, placement and on/off state).
    /// </summary>
#pragma warning disable CS0618 // Migration reads the old fields on purpose.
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
            Log.Warn($"Settings invalid, using defaults: {_path}", ex);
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
            Log.Error("Could not save settings", ex);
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
            // ignore
        }
    }
}
