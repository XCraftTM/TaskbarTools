using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Toggles;

/// <summary>Available quick toggles. The name is stored in the settings – do not rename.</summary>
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

/// <summary>Static metadata for a quick toggle (for the editor/catalog, without instantiating live toggles).</summary>
public sealed record QuickToggleInfo(
    QuickToggleKind Kind,
    string Name,
    string Description,
    string Glyph,
    bool RequiresElevation = false);

/// <summary>A toggle for a Windows setting, e.g. "Automatically hide the taskbar".</summary>
public abstract class QuickToggle
{
    private bool? _isOn;

    public abstract QuickToggleKind Kind { get; }

    /// <summary>Short name, e.g. "Dark mode".</summary>
    public abstract string Name { get; }

    /// <summary>What "on" means, for the tooltip and the editor.</summary>
    public abstract string Description { get; }

    /// <summary>Segoe Fluent Icons character.</summary>
    public abstract string Glyph { get; }

    /// <summary>Whether toggling requires admin confirmation (UAC).</summary>
    public virtual bool RequiresElevation => false;

    /// <summary>Whether this toggle needs periodic polling to pick up external changes.</summary>
    public virtual bool NeedsPolling => true;

    /// <summary>Current state, null = unknown / not available.</summary>
    public bool? IsOn => _isOn;

    /// <summary>Raised on an arbitrary thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Re-read the state (called regularly, since it can also change externally).</summary>
    public async Task RefreshAsync()
    {
        try
        {
            SetState(await ReadAsync());
        }
        catch (Exception ex)
        {
            Log.Warn($"Quick toggle '{Name}': could not read state", ex);
            SetState(null);
        }
    }

    /// <summary>Toggle. Returns false if it did not work (e.g. UAC declined).</summary>
    public async Task<bool> ToggleAsync()
    {
        var target = !(IsOn ?? false);
        try
        {
            var ok = await WriteAsync(target);
            Log.Info($"Quick toggle '{Name}' → {(target ? "on" : "off")}{(ok ? string.Empty : " (failed)")}");
            await RefreshAsync();
            return ok;
        }
        catch (Exception ex)
        {
            Log.Warn($"Quick toggle '{Name}' could not be toggled", ex);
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
/// Holds one toggle per kind (multiple widgets with the same toggle share its state)
/// and re-reads the polling toggles in use every 5 s.
/// </summary>
public sealed class QuickToggleService : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    private readonly Dictionary<QuickToggleKind, QuickToggle> _toggles = [];
    private readonly Lock _lock = new();
    private readonly Timer _timer;
    private int _refreshing;
    private volatile bool _disposed;

    public QuickToggleService()
    {
        _timer = new Timer(_ => _ = RefreshAllAsync(), null, RefreshInterval, RefreshInterval);
    }

    /// <summary>All kinds with name/description/icon, for the editor.</summary>
    public static IReadOnlyList<QuickToggleInfo> Catalog { get; } =
    [
        new(QuickToggleKind.TaskbarAutoHide, "Auto-hide taskbar", "Automatically hide the taskbar", ""),
        new(QuickToggleKind.DarkMode, "Dark mode", "Apps and Windows in dark mode", ""),
        new(QuickToggleKind.Bluetooth, "Bluetooth", "Turn the Bluetooth radio on/off", ""),
        new(QuickToggleKind.Wifi, "Wi-Fi", "Turn the Wi-Fi radio on/off", ""),
        new(QuickToggleKind.MicrophoneMute, "Mute microphone", "Mute the default microphone", ""),
        new(QuickToggleKind.KeepAwake, "Keep awake", "No sleep, display stays on", ""),
        new(QuickToggleKind.HiddenFiles, "Hidden files", "Show hidden files and folders in Explorer", ""),
        new(QuickToggleKind.FileExtensions, "File extensions", "Show file extensions (.txt, .exe, …) in Explorer", ""),
        new(QuickToggleKind.HighPerformance, "High performance", "High performance power plan instead of Balanced", ""),
        new(QuickToggleKind.WindowsUpdatePause, "Pause updates", $"Pause Windows Update for {WindowsUpdatePause.PauseDays} days", "", RequiresElevation: true),
    ];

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
        if (_disposed || Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try
        {
            List<QuickToggle> toggles;
            lock (_lock)
            {
                if (_disposed) return;
                toggles = _toggles.Values.Where(t => t.NeedsPolling).ToList();
            }
            foreach (var toggle in toggles)
            {
                if (_disposed) return;
                await toggle.RefreshAsync();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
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
        if (_disposed) return;
        _disposed = true;
        _timer.Dispose();
        lock (_lock)
        {
            foreach (var toggle in _toggles.Values.OfType<IDisposable>()) toggle.Dispose();
            _toggles.Clear();
        }
    }
}
