using Deskband11Lib.Core;
using Deskband11Lib.WinUI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Popups;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Taskbar;
using Windows.UI.ViewManagement;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// Verwaltet die Taskbar-Fenster aller Widgets – ein Fenster pro Widget und Monitor:
/// <list type="bullet">
/// <item>blendet Widgets je nach <see cref="ITaskbarWidget.IsVisible"/> und Einstellungen ein/aus,</item>
/// <item>setzt Reihenfolge, Platzierung und Monitore aus den Einstellungen um,</item>
/// <item>baut alle neu auf, wenn die Library das verlangt (Explorer-Neustart, DPI-Wechsel, Monitor getrennt)
/// oder sich die Zahl der Monitore ändert,</item>
/// <item>überträgt den Hell/Dunkel-Modus der Taskbar.</item>
/// </list>
/// </summary>
public sealed class WidgetManager : IDisposable
{
    private static readonly TimeSpan RecreateDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MonitorCheckInterval = TimeSpan.FromSeconds(3);

    private readonly IReadOnlyList<ITaskbarWidget> _widgets;
    private readonly SettingsStore _settings;
    private readonly Action _openSettings;
    private readonly Dictionary<string, WidgetWindow> _windows = [];
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _monitorTimer;
    private readonly UISettings _uiSettings = new();
    private readonly PopupService _popups = new();
    private ElementTheme _theme;
    private int _monitorCount;
    private bool _isRebuilding;
    private bool _disposed;

    public WidgetManager(IReadOnlyList<ITaskbarWidget> widgets, SettingsStore settings, Action openSettings)
    {
        _widgets = widgets;
        _settings = settings;
        _openSettings = openSettings;
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("WidgetManager muss auf dem UI-Thread erstellt werden.");
        _theme = CurrentTheme();
        _monitorCount = TaskbarLocator.CountTaskbars();
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;
        foreach (var widget in _widgets) widget.VisibilityChanged += OnWidgetVisibilityChanged;

        // Monitor angesteckt/abgezogen: Die Library meldet nur das Verschwinden, nicht neue Taskbars.
        _monitorTimer = _dispatcher.CreateTimer();
        _monitorTimer.Interval = MonitorCheckInterval;
        _monitorTimer.Tick += OnMonitorTimerTick;
    }

    /// <summary>Alle Widgets in der eingestellten Reihenfolge (links → rechts).</summary>
    public IReadOnlyList<ITaskbarWidget> Widgets
    {
        get
        {
            var order = _settings.Current.WidgetOrder;
            return _widgets
                .Select((widget, index) => (widget, rank: order.IndexOf(widget.Id) is var i and >= 0 ? i : order.Count + index))
                .OrderBy(x => x.rank)
                .Select(x => x.widget)
                .ToList();
        }
    }

    public int MonitorCount => _monitorCount;

    public Task StartAsync()
    {
        Log.Info($"{_monitorCount} Taskbar(s) gefunden.");
        _monitorTimer.Start();
        return ShowAllVisibleAsync();
    }

    // ── Layout aus den Einstellungen ─────────────────────────────────────────

    public bool IsEnabled(ITaskbarWidget widget) => !_settings.Current.DisabledWidgets.Contains(widget.Id);

    public WidgetLayoutSettings GetLayout(ITaskbarWidget widget) =>
        _settings.Current.WidgetLayouts.TryGetValue(widget.Id, out var layout) ? layout : new WidgetLayoutSettings();

    public async Task SetEnabledAsync(ITaskbarWidget widget, bool enabled)
    {
        _settings.Update(s =>
        {
            s.DisabledWidgets.Remove(widget.Id);
            if (!enabled) s.DisabledWidgets.Add(widget.Id);
        });
        if (_isRebuilding || _disposed) return;
        if (ShouldShow(widget)) await ShowAsync(widget);
        else Hide(widget);
    }

    public Task SetPlacementAsync(ITaskbarWidget widget, WidgetPlacement placement) =>
        UpdateLayoutAsync(widget, layout => layout.Placement = placement, $"{widget.DisplayName}: Platzierung {placement}");

    public Task SetMonitorsAsync(ITaskbarWidget widget, WidgetMonitors monitors) =>
        UpdateLayoutAsync(widget, layout => layout.Monitors = monitors, $"{widget.DisplayName}: Monitore {monitors}");

    /// <summary>Ob sich das Widget in seinem Bereich nach links (-1) bzw. rechts (+1) verschieben lässt.</summary>
    public bool CanMove(ITaskbarWidget widget, int direction)
    {
        var group = PlacementGroup(widget);
        var index = group.IndexOf(widget);
        return index + direction >= 0 && index + direction < group.Count;
    }

    /// <summary>Tauscht das Widget mit seinem linken (-1) bzw. rechten (+1) Nachbarn im selben Bereich.</summary>
    public async Task MoveAsync(ITaskbarWidget widget, int direction)
    {
        var group = PlacementGroup(widget);
        var index = group.IndexOf(widget);
        var targetIndex = index + direction;
        if (index < 0 || targetIndex < 0 || targetIndex >= group.Count) return;

        var order = Widgets.Select(w => w.Id).ToList();
        var a = order.IndexOf(widget.Id);
        var b = order.IndexOf(group[targetIndex].Id);
        (order[a], order[b]) = (order[b], order[a]);
        _settings.Update(s => s.WidgetOrder = order);
        await RebuildAsync($"{widget.DisplayName} nach {(direction < 0 ? "links" : "rechts")} verschoben");
    }

    private async Task UpdateLayoutAsync(ITaskbarWidget widget, Action<WidgetLayoutSettings> change, string reason)
    {
        _settings.Update(s =>
        {
            if (!s.WidgetLayouts.TryGetValue(widget.Id, out var layout))
            {
                layout = new WidgetLayoutSettings();
                s.WidgetLayouts[widget.Id] = layout;
            }
            change(layout);
        });
        await RebuildAsync(reason);
    }

    /// <summary>Eingeschaltete Widgets mit derselben Platzierung, in Reihenfolge links → rechts.</summary>
    private List<ITaskbarWidget> PlacementGroup(ITaskbarWidget widget)
    {
        var placement = GetLayout(widget).Placement;
        return Widgets.Where(w => IsEnabled(w) && GetLayout(w).Placement == placement).ToList();
    }

    /// <summary>
    /// Priorität für die Library. Sie reiht nach aufsteigender Priorität vom "Anker" des Bereichs aus:
    /// ganz links vom linken Rand nach rechts, neben Start und neben dem Tray aber von rechts nach links.
    /// Damit die Reihenfolge in den Einstellungen immer "links → rechts" bedeutet, wird dort umgedreht.
    /// </summary>
    private ushort SlotPriority(ITaskbarWidget widget)
    {
        var index = Widgets.ToList().IndexOf(widget);
        return GetLayout(widget).Placement == WidgetPlacement.Left ? (ushort)(100 + index) : (ushort)(1000 - index);
    }

    private static TaskbarContentPlacement ToLibraryPlacement(WidgetPlacement placement) => placement switch
    {
        WidgetPlacement.NextToStart => TaskbarContentPlacement.BeforeStartButton,
        WidgetPlacement.NextToTray => TaskbarContentPlacement.BeforeNotificationArea,
        _ => TaskbarContentPlacement.LeftEdge,
    };

    private IEnumerable<int> MonitorsFor(ITaskbarWidget widget) => GetLayout(widget).Monitors switch
    {
        WidgetMonitors.PrimaryOnly => [0],
        WidgetMonitors.SecondaryOnly => Enumerable.Range(1, Math.Max(0, _monitorCount - 1)),
        _ => Enumerable.Range(0, _monitorCount),
    };

    // ── Fenster ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Parallel anhängen: Die Library wartet pro Fenster bis zu 15 s auf die Button-Vermessung der Taskbar
    /// (bei automatisch ausgeblendeter Taskbar praktisch immer). Nacheinander würde das pro Fenster addieren.
    /// </summary>
    private Task ShowAllVisibleAsync() => Task.WhenAll(_widgets.Where(ShouldShow).Select(ShowAsync));

    private bool ShouldShow(ITaskbarWidget widget) => widget.IsVisible && IsEnabled(widget);

    /// <summary>Alle Widget-Fenster verwerfen und neu in die Taskbar hängen.</summary>
    public async Task RebuildAsync(string reason)
    {
        if (_isRebuilding || _disposed) return;
        _isRebuilding = true;
        Log.Info($"Widgets werden neu aufgebaut ({reason}).");
        try
        {
            _popups.CloseCurrent();
            var oldWindows = _windows.Values.ToList();
            _windows.Clear();
            foreach (var window in oldWindows) window.Host.Dispose();

            // Der Taskbar Zeit geben, bis sie nach einem Explorer-Neustart wieder bereit ist.
            await Task.Delay(RecreateDelay);
            if (_disposed) return;

            _monitorCount = TaskbarLocator.CountTaskbars();
            await ShowAllVisibleAsync();
            foreach (var window in oldWindows) CloseWindow(window);
        }
        catch (Exception ex)
        {
            Log.Error("Neuaufbau der Widgets fehlgeschlagen", ex);
        }
        finally
        {
            _isRebuilding = false;
        }
    }

    private Task ShowAsync(ITaskbarWidget widget) => Task.WhenAll(MonitorsFor(widget).Select(monitor => ShowOnMonitorAsync(widget, monitor)));

    private async Task ShowOnMonitorAsync(ITaskbarWidget widget, int monitor)
    {
        var key = WindowKey(widget, monitor);
        if (_windows.ContainsKey(key)) return;
        try
        {
            var options = new TaskbarContentHostOptions
            {
                PreferredWidth = widget.PreferredWidth,
                PreferredHeight = 48,
                Placement = ToLibraryPlacement(GetLayout(widget).Placement),
                PreferredMonitorIdentity = monitor,
                ManualSlotPriority = SlotPriority(widget),
            };
            var window = new WidgetWindow(widget, widget.CreateCompactView(), _theme, options, monitor);
            window.Host.TaskbarWindowRecreationRequired += OnRecreationRequired;
            window.DetailsRequested += (_, _) => _popups.ToggleDetails(widget, window.Hwnd, window.Host.TaskbarEdge, _theme);
            window.MenuRequested += (_, anchor) => _popups.ToggleMenu(widget, [.. widget.GetActions(), .. LayoutActions(widget)], window.Hwnd, window.Host.TaskbarEdge, _theme, anchor);
            _windows[key] = window;

            await window.Host.AttachWhenLayoutReadyAsync();
            window.Activate();
            Log.Info($"Widget '{widget.Id}' auf Monitor {monitor} angehängt (Taskbar-Kante: {window.Host.TaskbarEdge}).");
        }
        catch (Exception ex)
        {
            _windows.Remove(key);
            Log.Error($"Widget '{widget.Id}' konnte auf Monitor {monitor} nicht angehängt werden", ex);
        }
    }

    private void Hide(ITaskbarWidget widget)
    {
        var keys = _windows.Keys.Where(k => k.StartsWith(widget.Id + "@", StringComparison.Ordinal)).ToList();
        foreach (var key in keys)
        {
            if (!_windows.Remove(key, out var window)) continue;
            window.Host.Dispose();
            CloseWindow(window);
        }
        if (keys.Count > 0) Log.Info($"Widget '{widget.Id}' ausgeblendet.");
    }

    private static string WindowKey(ITaskbarWidget widget, int monitor) => $"{widget.Id}@{monitor}";

    /// <summary>Gemeinsame Einträge im Rechtsklick-Menü jedes Widgets.</summary>
    private IReadOnlyList<WidgetAction> LayoutActions(ITaskbarWidget widget)
    {
        var layout = GetLayout(widget);
        return
        [
            WidgetAction.Separator,
            new("Nach links verschieben", "", () => MoveAsync(widget, -1), CanMove(widget, -1)),
            new("Nach rechts verschieben", "", () => MoveAsync(widget, +1), CanMove(widget, +1)),
            new("Ganz links", string.Empty, () => SetPlacementAsync(widget, WidgetPlacement.Left), IsChecked: layout.Placement == WidgetPlacement.Left),
            new("Neben dem Startknopf", string.Empty, () => SetPlacementAsync(widget, WidgetPlacement.NextToStart), IsChecked: layout.Placement == WidgetPlacement.NextToStart),
            new("Neben dem Infobereich", string.Empty, () => SetPlacementAsync(widget, WidgetPlacement.NextToTray), IsChecked: layout.Placement == WidgetPlacement.NextToTray),
            new("Auf allen Monitoren", "",
                () => SetMonitorsAsync(widget, layout.Monitors == WidgetMonitors.All ? WidgetMonitors.PrimaryOnly : WidgetMonitors.All),
                IsChecked: layout.Monitors == WidgetMonitors.All),
            WidgetAction.Separator,
            WidgetAction.Create("Einstellungen …", "", _openSettings),
        ];
    }

    private static void CloseWindow(WidgetWindow window)
    {
        try
        {
            if (window.IsWindowAlive()) window.Close();
        }
        catch (Exception ex)
        {
            Log.Warn("Fenster konnte nicht geschlossen werden", ex);
        }
    }

    private void OnMonitorTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_isRebuilding || _disposed) return;
        var count = TaskbarLocator.CountTaskbars();
        if (count == _monitorCount) return;
        Log.Info($"Anzahl Taskbars geändert: {_monitorCount} → {count}");
        _ = RebuildAsync("Monitore geändert");
    }

    private void OnRecreationRequired(object? sender, EventArgs e) => _dispatcher.TryEnqueue(async () => await RebuildAsync("Taskbar neu erstellt / DPI / Monitor"));

    private void OnWidgetVisibilityChanged(object? sender, EventArgs e)
    {
        if (sender is not ITaskbarWidget widget) return;
        _dispatcher.TryEnqueue(async () =>
        {
            if (_disposed || _isRebuilding) return;
            if (ShouldShow(widget)) await ShowAsync(widget);
            else Hide(widget);
        });
    }

    // Wird auf einem Hintergrund-Thread ausgelöst, u. a. beim Wechsel von Hell/Dunkel.
    private void OnColorValuesChanged(UISettings sender, object args) => _dispatcher.TryEnqueue(() =>
    {
        var theme = CurrentTheme();
        if (theme == _theme) return;
        _theme = theme;
        foreach (var window in _windows.Values) window.ApplyTheme(theme);
        Log.Info($"Taskbar-Farbmodus: {theme}");
    });

    private static ElementTheme CurrentTheme() => TaskbarTheme.IsLight() ? ElementTheme.Light : ElementTheme.Dark;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitorTimer.Stop();
        _popups.CloseCurrent();
        _uiSettings.ColorValuesChanged -= OnColorValuesChanged;
        foreach (var widget in _widgets) widget.VisibilityChanged -= OnWidgetVisibilityChanged;
        foreach (var window in _windows.Values)
        {
            window.Host.Dispose();
            CloseWindow(window);
        }
        _windows.Clear();
        foreach (var widget in _widgets) widget.Dispose();
    }
}
