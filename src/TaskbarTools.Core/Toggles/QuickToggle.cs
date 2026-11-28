using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Toggles;

/// <summary>Verfügbare Schnellschalter. Der Name wird in den Einstellungen gespeichert – nicht umbenennen.</summary>
public enum QuickToggleKind
{
    TaskbarAutoHide,
    DarkMode,
    Bluetooth,
    Wifi,
    MicrophoneMute,
    KeepAwake,
    HiddenFiles,
    FileExtensions,
    HighPerformance,
    WindowsUpdatePause,
}

/// <summary>Ein Schalter für eine Windows-Einstellung, z. B. "Taskbar automatisch ausblenden".</summary>
public abstract class QuickToggle
{
    private bool? _isOn;

    public abstract QuickToggleKind Kind { get; }

    /// <summary>Kurzer Name, z. B. "Dunkler Modus".</summary>
    public abstract string Name { get; }

    /// <summary>Was "an" bedeutet, für Tooltip und Editor.</summary>
    public abstract string Description { get; }

    /// <summary>Segoe-Fluent-Icons-Zeichen.</summary>
    public abstract string Glyph { get; }

    /// <summary>Ob das Umschalten eine Admin-Bestätigung (UAC) braucht.</summary>
    public virtual bool RequiresElevation => false;

    /// <summary>Aktueller Zustand, null = unbekannt / nicht verfügbar.</summary>
    public bool? IsOn => _isOn;

    /// <summary>Wird auf einem beliebigen Thread ausgelöst.</summary>
    public event EventHandler? Changed;

    /// <summary>Zustand neu lesen (wird regelmäßig aufgerufen, weil er sich auch außerhalb ändern kann).</summary>
    public async Task RefreshAsync()
    {
        try
        {
            SetState(await ReadAsync());
        }
        catch (Exception ex)
        {
            Log.Warn($"Schnellschalter '{Name}': Zustand nicht lesbar", ex);
            SetState(null);
        }
    }

    /// <summary>Umschalten. Gibt false zurück, wenn es nicht geklappt hat (z. B. UAC abgelehnt).</summary>
    public async Task<bool> ToggleAsync()
    {
        var target = !(IsOn ?? false);
        try
        {
            var ok = await WriteAsync(target);
            Log.Info($"Schnellschalter '{Name}' → {(target ? "an" : "aus")}{(ok ? string.Empty : " (fehlgeschlagen)")}");
            await RefreshAsync();
            return ok;
        }
        catch (Exception ex)
        {
            Log.Warn($"Schnellschalter '{Name}' konnte nicht umgeschaltet werden", ex);
            await RefreshAsync();
            return false;
        }
    }

    protected abstract Task<bool?> ReadAsync();

    protected abstract Task<bool> WriteAsync(bool on);

    protected void SetState(bool? isOn)
    {
        if (_isOn == isOn) return;
        _isOn = isOn;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Hält je einen Schalter pro Art (mehrere Widgets mit demselben Schalter teilen sich den Zustand)
/// und liest die benutzten Schalter alle 5 s neu.
/// </summary>
public sealed class QuickToggleService : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    private readonly Dictionary<QuickToggleKind, QuickToggle> _toggles = [];
    private readonly Lock _lock = new();
    private readonly Timer _timer;

    public QuickToggleService()
    {
        _timer = new Timer(_ => _ = RefreshAllAsync(), null, RefreshInterval, RefreshInterval);
    }

    /// <summary>Alle Arten mit Name/Beschreibung, für den Editor.</summary>
    public static IReadOnlyList<QuickToggle> Catalog { get; } = Enum.GetValues<QuickToggleKind>().Select(Create).ToList();

    public QuickToggle Get(QuickToggleKind kind)
    {
        lock (_lock)
        {
            if (_toggles.TryGetValue(kind, out var existing)) return existing;
            var toggle = Create(kind);
            _toggles[kind] = toggle;
            _ = toggle.RefreshAsync();
            return toggle;
        }
    }

    private async Task RefreshAllAsync()
    {
        List<QuickToggle> toggles;
        lock (_lock) toggles = [.. _toggles.Values];
        foreach (var toggle in toggles) await toggle.RefreshAsync();
    }

    private static QuickToggle Create(QuickToggleKind kind) => kind switch
    {
        QuickToggleKind.TaskbarAutoHide => new TaskbarAutoHideToggle(),
        QuickToggleKind.DarkMode => new DarkModeToggle(),
        QuickToggleKind.Bluetooth => new RadioToggle(kind),
        QuickToggleKind.Wifi => new RadioToggle(kind),
        QuickToggleKind.MicrophoneMute => new MicrophoneMuteToggle(),
        QuickToggleKind.KeepAwake => new KeepAwakeToggle(),
        QuickToggleKind.HiddenFiles => new ExplorerViewToggle(kind),
        QuickToggleKind.FileExtensions => new ExplorerViewToggle(kind),
        QuickToggleKind.HighPerformance => new HighPerformanceToggle(),
        QuickToggleKind.WindowsUpdatePause => new WindowsUpdatePauseToggle(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public void Dispose()
    {
        _timer.Dispose();
        lock (_lock)
        {
            foreach (var toggle in _toggles.Values.OfType<IDisposable>()) toggle.Dispose();
            _toggles.Clear();
        }
    }
}
