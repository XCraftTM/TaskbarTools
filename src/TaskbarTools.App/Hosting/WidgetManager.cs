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
using WinUIEx;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// Manages all widgets and their taskbar windows – one window per widget instance and monitor:
/// <list type="bullet">
/// <item>creates widgets from the instances in the settings (a type can appear more than once),</item>
/// <item>shows/hides them based on <see cref="ITaskbarWidget.IsVisible"/> and "Enabled",</item>
/// <item>applies order, placement and monitors,</item>
/// <item>updates added/removed monitors without tearing down unaffected taskbars,</item>
/// <item>rebuilds everything on Explorer restart, DPI/orientation changes or changes in the editor,</item>
/// <item>passes on the taskbar's light/dark mode.</item>
/// </list>
/// </summary>
public sealed class WidgetManager : IDisposable
{
    private static readonly TimeSpan RecreateDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MonitorCheckInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RebuildDebounce = TimeSpan.FromMilliseconds(400);
    // Deskband11Lib defaults to 500 ms per widget and instantiates a fresh UIA COM object on each poll
    // whose release relies on GC finalization (Marshal.IsComObject is false for [GeneratedComInterface]).
    // A 2 s interval cuts UIA churn 4x, and a periodic non-blocking Gen2 GC finalizes wrappers before
    // native UIAutomationCore.dll heap fragmentation builds up.
    private static readonly TimeSpan LayoutRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ComCleanupInterval = TimeSpan.FromSeconds(30);

    private readonly WidgetServices _services;
    private readonly Action _openSettings;
    private readonly Action _openEditor;
    private readonly Dictionary<string, ITaskbarWidget> _widgets = [];
    private readonly Dictionary<string, string> _widgetSignatures = [];
    private readonly Dictionary<string, WidgetWindow> _windows = [];
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _monitorTimer;
    private readonly DispatcherQueueTimer _rebuildTimer;
    private readonly Timer _comCleanupTimer;
    private readonly TaskbarAutoHideVisibility _autoHideVisibility;
    private readonly UISettings _uiSettings = new();
    private readonly PopupService _popups = new();
    private ElementTheme _theme;
    private int _monitorCount;
    private bool _isRebuilding;
    private bool _rebuildPending;
    private string _pendingReason = string.Empty;
    private bool _disposed;

    public WidgetManager(WidgetServices services, Action openSettings, Action openEditor)
    {
        _services = services;
        _openSettings = openSettings;
        _openEditor = openEditor;
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("WidgetManager must be created on the UI thread.");
        _theme = CurrentTheme();
        _monitorCount = TaskbarLocator.CountTaskbars();
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;

        // Monitor plugged in/unplugged: the library only reports taskbars disappearing, not new ones.
        _monitorTimer = _dispatcher.CreateTimer();
        _monitorTimer.Interval = MonitorCheckInterval;
        _monitorTimer.Tick += OnMonitorTimerTick;

        // Several changes in quick succession (e.g. dragging in the editor or multiple windows
        // reporting TaskbarWindowRecreationRequired at once) → one rebuild.
        _rebuildTimer = _dispatcher.CreateTimer();
        _rebuildTimer.Interval = RebuildDebounce;
        _rebuildTimer.IsRepeating = false;
        _rebuildTimer.Tick += (_, _) => _ = RunSafelyAsync(() => RebuildAsync(_pendingReason), "scheduled rebuild");

        // Finalize Deskband11Lib's [GeneratedComInterface] UIA wrappers on a background thread so native
        // UIAutomationCore.dll memory does not accumulate between rare managed Gen2 collections.
        _comCleanupTimer = new Timer(_ => ReclaimNativeWrappers(), null, ComCleanupInterval, ComCleanupInterval);

        // Hide widgets while their auto-hidden taskbar is collapsed to its 2 px edge strip so hovering
        // over a widget still wakes the taskbar natively.
        _autoHideVisibility = new TaskbarAutoHideVisibility(() => _windows.Values);
    }

    /// <summary>Raised after every change to widgets/arrangement (UI thread). Used by the editor.</summary>
    public event EventHandler? LayoutChanged;

    public WidgetServices Services => _services;

    public int MonitorCount => _monitorCount;

    /// <summary>All widget instances in left → right order.</summary>
    public IReadOnlyList<WidgetInstanceSettings> Instances => Settings.Widgets;

    private AppSettings Settings => _services.Settings.Current;

    public Task StartAsync()
    {
        Log.Info($"Found {_monitorCount} taskbar(s), {Instances.Count} widget(s) configured.");
        _autoHideVisibility.EnsureHook();
        SyncWidgets();
        _monitorTimer.Start();
        return ShowAllVisibleAsync();
    }

    // ── Changes (editor, context menu, settings) ─────────────────────────────

    public void Add(WidgetInstanceSettings instance)
    {
        Change(s =>
        {
            // Insert at the end of the area so it appears at its far right.
            var lastInZone = s.Widgets.FindLastIndex(w => w.Placement == instance.Placement);
            s.Widgets.Insert(lastInZone + 1, instance);
        }, $"widget added: {WidgetCatalog.Describe(instance, _services)}");
    }

    public void Remove(string id) =>
        Change(s => s.Widgets.RemoveAll(w => w.Id == id), "widget removed");

    public void Update(string id, Action<WidgetInstanceSettings> change, string reason) =>
        Change(s =>
        {
            if (s.Widgets.FirstOrDefault(w => w.Id == id) is { } instance) change(instance);
        }, reason);

    /// <summary>New order and placement from the editor: list of (Id, area) from left to right.</summary>
    public void ApplyArrangement(IReadOnlyList<(string Id, WidgetPlacement Placement)> arrangement) =>
        Change(s =>
        {
            var byId = s.Widgets.ToDictionary(w => w.Id);
            var ordered = new List<WidgetInstanceSettings>();
            foreach (var (id, placement) in arrangement)
            {
                if (!byId.Remove(id, out var instance)) continue;
                instance.Placement = placement;
                ordered.Add(instance);
            }
            ordered.AddRange(byId.Values); // keep any not shown in the editor
            s.Widgets = ordered;
        }, "arrangement changed");

    /// <summary>On/off without a full rebuild.</summary>
    public async Task SetEnabledAsync(string id, bool enabled)
    {
        _services.Settings.Update(s =>
        {
            if (s.Widgets.FirstOrDefault(w => w.Id == id) is { } instance) instance.Enabled = enabled;
        });
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        if (_isRebuilding || _disposed || !_widgets.TryGetValue(id, out var widget)) return;
        if (ShouldShow(widget)) await ShowAsync(widget);
        else Hide(widget);
    }

    /// <summary>Whether the widget can be moved left (-1) or right (+1) within its area.</summary>
    public bool CanMove(string id, int direction)
    {
        var group = PlacementGroup(id);
        var index = group.FindIndex(w => w.Id == id);
        return index >= 0 && index + direction >= 0 && index + direction < group.Count;
    }

    /// <summary>Swaps the widget with its left (-1) or right (+1) neighbor in the same area.</summary>
    public void Move(string id, int direction)
    {
        var group = PlacementGroup(id);
        var index = group.FindIndex(w => w.Id == id);
        if (index < 0 || index + direction < 0 || index + direction >= group.Count) return;
        var neighbor = group[index + direction].Id;
        Change(s =>
        {
            var a = s.Widgets.FindIndex(w => w.Id == id);
            var b = s.Widgets.FindIndex(w => w.Id == neighbor);
            (s.Widgets[a], s.Widgets[b]) = (s.Widgets[b], s.Widgets[a]);
        }, $"widget moved {(direction < 0 ? "left" : "right")}");
    }

    private void Change(Action<AppSettings> change, string reason)
    {
        _services.Settings.Update(change);
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        ScheduleRebuild(reason);
    }

    private List<WidgetInstanceSettings> PlacementGroup(string id)
    {
        var placement = Instance(id)?.Placement;
        return Instances.Where(w => w.Enabled && w.Placement == placement).ToList();
    }

    private WidgetInstanceSettings? Instance(string id) => Instances.FirstOrDefault(w => w.Id == id);

    // ── Creating widgets ─────────────────────────────────────────────────────

    /// <summary>Syncs widget objects with the instances: creates new ones, replaces removed and changed ones.</summary>
    private void SyncWidgets()
    {
        var wanted = Instances.ToDictionary(i => i.Id, Signature);

        foreach (var id in _widgets.Keys.ToList())
        {
            if (wanted.TryGetValue(id, out var signature) && _widgetSignatures[id] == signature) continue;
            Hide(_widgets[id]);
            _widgets[id].VisibilityChanged -= OnWidgetVisibilityChanged;
            _widgets[id].Dispose();
            _widgets.Remove(id);
            _widgetSignatures.Remove(id);
        }

        foreach (var instance in Instances)
        {
            if (_widgets.ContainsKey(instance.Id)) continue;
            var widget = WidgetCatalog.Create(instance, _services);
            if (widget is null)
            {
                Log.Warn($"Widget '{instance.Type}' ({instance.Id}) is not available here.");
                continue;
            }
            widget.VisibilityChanged += OnWidgetVisibilityChanged;
            _widgets[instance.Id] = widget;
            _widgetSignatures[instance.Id] = Signature(instance);
        }
    }

    /// <summary>Type + configuration: if this changes, the widget is recreated.</summary>
    private static string Signature(WidgetInstanceSettings instance) =>
        instance.Type + "|" + string.Join(";", instance.Config.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));

    // ── Layout for the library ───────────────────────────────────────────────

    private bool ShouldShow(ITaskbarWidget widget) => widget.IsVisible && Instance(widget.Id)?.Enabled == true;

    /// <summary>
    /// Priority for the library. It lines widgets up by ascending priority starting from the area's "anchor":
    /// far left goes from the left edge to the right, but next to Start and next to the tray it goes right to left.
    /// The order is reversed there so that the order in the settings always means "left → right".
    /// </summary>
    private ushort SlotPriority(WidgetInstanceSettings instance)
    {
        var index = Settings.Widgets.IndexOf(instance);
        return instance.Placement == WidgetPlacement.Left ? (ushort)(100 + index) : (ushort)(1000 - index);
    }

    private static TaskbarContentPlacement ToLibraryPlacement(WidgetPlacement placement) => placement switch
    {
        WidgetPlacement.NextToStart => TaskbarContentPlacement.BeforeStartButton,
        WidgetPlacement.NextToTray => TaskbarContentPlacement.BeforeNotificationArea,
        _ => TaskbarContentPlacement.LeftEdge,
    };

    private IEnumerable<int> MonitorsFor(WidgetInstanceSettings instance) => instance.Monitors switch
    {
        WidgetMonitors.PrimaryOnly => (int[])[0],
        WidgetMonitors.SecondaryOnly => Enumerable.Range(1, Math.Max(0, _monitorCount - 1)),
        _ => Enumerable.Range(0, _monitorCount),
    };

    // ── Windows ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Attach in parallel: the library waits up to 15 s per window for the taskbar's button measurements
    /// (practically always when the taskbar auto-hides). Done sequentially, this would add up per window.
    /// </summary>
    private Task ShowAllVisibleAsync() => Task.WhenAll(_widgets.Values.Where(ShouldShow).Select(ShowAsync));

    private void ScheduleRebuild(string reason)
    {
        if (_disposed) return;
        _pendingReason = reason;
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    /// <summary>Discards all widget windows and attaches them to the taskbar again.</summary>
    public async Task RebuildAsync(string reason)
    {
        if (_disposed) return;
        if (_isRebuilding)
        {
            // Another change arrived during the rebuild – run again afterwards.
            _rebuildPending = true;
            _pendingReason = reason;
            return;
        }

        _isRebuilding = true;
        Log.Info($"Rebuilding widgets ({reason}).");
        try
        {
            _popups.CloseCurrent();
            var oldWindows = _windows.Values.ToList();
            _windows.Clear();
            foreach (var window in oldWindows) CloseWindow(window);

            // Give the taskbar time to become ready again after an Explorer restart.
            await Task.Delay(RecreateDelay);
            if (_disposed) return;

            var newCount = TaskbarLocator.CountTaskbars();
            var countChanged = newCount != _monitorCount;
            _monitorCount = newCount;
            if (countChanged) LayoutChanged?.Invoke(this, EventArgs.Empty);

            _autoHideVisibility.EnsureHook();
            SyncWidgets();
            await ShowAllVisibleAsync();
            ThreadPool.QueueUserWorkItem(_ => ReclaimNativeWrappers());
        }
        catch (Exception ex)
        {
            Log.Error("Rebuilding widgets failed", ex);
        }
        finally
        {
            _isRebuilding = false;
        }

        if (_rebuildPending && !_disposed)
        {
            _rebuildPending = false;
            await RebuildAsync(_pendingReason);
        }
    }

    private Task ShowAsync(ITaskbarWidget widget) =>
        Instance(widget.Id) is { } instance
            ? Task.WhenAll(MonitorsFor(instance).Select(monitor => ShowOnMonitorAsync(widget, instance, monitor)))
            : Task.CompletedTask;

    private async Task ShowOnMonitorAsync(ITaskbarWidget widget, WidgetInstanceSettings instance, int monitor)
    {
        var key = WindowKey(widget.Id, monitor);
        if (_disposed || _windows.ContainsKey(key)) return;

        WidgetWindow? window = null;
        try
        {
            // PreferredWidth is the length along the taskbar. The library reads it only when attaching,
            // so a switch between horizontal and vertical taskbar rebuilds the widgets (see below).
            var vertical = TaskbarLocator.IsTaskbarVertical();
            var options = new TaskbarContentHostOptions
            {
                PreferredWidth = vertical ? widget.PreferredVerticalLength : widget.PreferredWidth,
                PreferredHeight = 48,
                Placement = ToLibraryPlacement(instance.Placement),
                PreferredMonitorIdentity = monitor,
                ManualSlotPriority = SlotPriority(instance),
                LayoutRefreshInterval = LayoutRefreshInterval,
            };
            window = new WidgetWindow(widget, widget.CreateCompactView(), _theme, options, monitor);
            window.Host.TaskbarWindowRecreationRequired += OnRecreationRequired;
            window.Host.TaskbarEdgeChanged += (_, _) =>
            {
                if (window.Host.IsTaskbarVertical != vertical) ScheduleRebuild("taskbar orientation changed");
            };
            window.DetailsRequested += (_, _) => _popups.ToggleDetails(widget, window.Hwnd, window.Host.TaskbarEdge, _theme);
            window.MenuRequested += (_, anchor) => _popups.ToggleMenu(widget, (WidgetAction[])[.. widget.GetActions(), .. LayoutActions(widget)], window.Hwnd, window.Host.TaskbarEdge, _theme, anchor);
            _windows[key] = window;

            await window.Host.AttachWhenLayoutReadyAsync();

            // The widget may have been hidden, rebuilt, or the monitor removed while waiting for layout.
            if (_disposed || !_windows.TryGetValue(key, out var current) || !ReferenceEquals(current, window) || !window.IsAlive)
            {
                CloseWindow(window);
                return;
            }

            window.Activate();
            _autoHideVisibility.SyncWindow(window);
            Log.Info($"Widget '{widget.DisplayName}' ({widget.Id}) attached on monitor {monitor}.");
        }
        catch (Exception ex)
        {
            // If Hide() or RebuildAsync() already removed and closed this window while AttachWhenLayoutReadyAsync()
            // was awaiting, the resulting COMException ("Window object has already been closed") is expected.
            var stillActive = window is not null && _windows.TryGetValue(key, out var current) && ReferenceEquals(current, window);
            if (stillActive) _windows.Remove(key);
            if (window is not null) CloseWindow(window);
            if (stillActive && !_disposed) Log.Error($"Could not attach widget '{widget.Id}' on monitor {monitor}", ex);
        }
    }

    private void Hide(ITaskbarWidget widget)
    {
        var keys = _windows.Keys.Where(k => k.StartsWith(widget.Id + "@", StringComparison.Ordinal)).ToList();
        foreach (var key in keys)
        {
            if (!_windows.Remove(key, out var window)) continue;
            CloseWindow(window);
        }
    }

    private void RemoveWindowsFromMonitor(int minMonitorInclusive)
    {
        var keys = _windows
            .Where(kv => kv.Value.Monitor >= minMonitorInclusive)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in keys)
        {
            if (!_windows.Remove(key, out var window)) continue;
            CloseWindow(window);
        }
    }

    private static string WindowKey(string id, int monitor) => $"{id}@{monitor}";

    /// <summary>Common entries in every widget's context menu.</summary>
    private IReadOnlyList<WidgetAction> LayoutActions(ITaskbarWidget widget)
    {
        var instance = Instance(widget.Id);
        if (instance is null) return [];
        var id = widget.Id;
        return (WidgetAction[])
        [
            WidgetAction.Separator,
            WidgetAction.Create("Move left", "", () => Move(id, -1), CanMove(id, -1)),
            WidgetAction.Create("Move right", "", () => Move(id, +1), CanMove(id, +1)),
            WidgetAction.Create("On all monitors", "",
                () => Update(id, i => i.Monitors = i.Monitors == WidgetMonitors.All ? WidgetMonitors.PrimaryOnly : WidgetMonitors.All, "monitors changed"),
                isChecked: instance.Monitors == WidgetMonitors.All),
            WidgetAction.Create("Remove", "", () => Remove(id)),
            WidgetAction.Separator,
            WidgetAction.Create("Widget editor …", "", _openEditor),
            WidgetAction.Create("Settings …", "", _openSettings),
        ];
    }

    private void CloseWindow(WidgetWindow window)
    {
        window.Host.TaskbarWindowRecreationRequired -= OnRecreationRequired;
        window.CloseAndDisposeHost();
    }

    private void OnMonitorTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_isRebuilding || _disposed) return;
        _autoHideVisibility.SyncAll();
        var count = TaskbarLocator.CountTaskbars();
        if (count == _monitorCount) return;

        var previous = _monitorCount;
        _monitorCount = count;
        Log.Info($"Taskbar count changed: {previous} → {count}");
        LayoutChanged?.Invoke(this, EventArgs.Empty);

        if (count < previous)
        {
            // Secondary monitor(s) disappeared: only clean up their windows and leave the remaining taskbar(s) untouched.
            _popups.CloseCurrent();
            RemoveWindowsFromMonitor(count);
            ThreadPool.QueueUserWorkItem(_ => ReclaimNativeWrappers());
        }
        else
        {
            // New monitor(s) appeared: attach visible widgets to the new taskbar(s) without disturbing existing ones.
            _ = RunSafelyAsync(ShowAllVisibleAsync, "attach widgets to new monitors");
        }
    }

    private void OnRecreationRequired(object? sender, EventArgs e) =>
        _dispatcher.TryEnqueue(() => ScheduleRebuild("taskbar recreated / DPI / monitor"));

    private void OnWidgetVisibilityChanged(object? sender, EventArgs e)
    {
        if (sender is not ITaskbarWidget widget) return;
        _dispatcher.TryEnqueue(() => _ = RunSafelyAsync(async () =>
        {
            if (_disposed || _isRebuilding || !_widgets.ContainsValue(widget)) return;
            if (ShouldShow(widget)) await ShowAsync(widget);
            else Hide(widget);
        }, $"visibility change for '{widget.Id}'"));
    }

    // Raised on a background thread, e.g. when switching between light and dark.
    private void OnColorValuesChanged(UISettings sender, object args) => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed) return;
        var theme = CurrentTheme();
        if (theme == _theme) return;
        _theme = theme;
        foreach (var window in _windows.Values)
        {
            if (window.IsAlive) window.ApplyTheme(theme);
        }
        Log.Info($"Taskbar color mode: {theme}");
    });

    private static async Task RunSafelyAsync(Func<Task> action, string context)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Error($"WidgetManager error ({context})", ex);
        }
    }

    private void ReclaimNativeWrappers()
    {
        if (_disposed) return;
        GC.Collect(2, GCCollectionMode.Forced, blocking: false);
    }

    private static ElementTheme CurrentTheme() => TaskbarTheme.IsLight() ? ElementTheme.Light : ElementTheme.Dark;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _autoHideVisibility.Dispose();
        _comCleanupTimer.Dispose();
        _monitorTimer.Stop();
        _rebuildTimer.Stop();
        _popups.CloseCurrent();
        _uiSettings.ColorValuesChanged -= OnColorValuesChanged;
        var openWindows = _windows.Values.ToList();
        _windows.Clear();
        foreach (var window in openWindows) CloseWindow(window);
        foreach (var widget in _widgets.Values)
        {
            widget.VisibilityChanged -= OnWidgetVisibilityChanged;
            widget.Dispose();
        }
        _widgets.Clear();
    }
}
