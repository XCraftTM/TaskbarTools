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
/// Verwaltet alle Widgets und ihre Taskbar-Fenster – ein Fenster pro Widget-Instanz und Monitor:
/// <list type="bullet">
/// <item>erzeugt Widgets aus den Instanzen in den Einstellungen (ein Typ kann mehrfach vorkommen),</item>
/// <item>blendet sie je nach <see cref="ITaskbarWidget.IsVisible"/> und "Enabled" ein/aus,</item>
/// <item>setzt Reihenfolge, Platzierung und Monitore um,</item>
/// <item>baut alle neu auf bei Explorer-Neustart, DPI-/Monitorwechsel oder Änderungen im Editor,</item>
/// <item>überträgt den Hell/Dunkel-Modus der Taskbar.</item>
/// </list>
/// </summary>
public sealed class WidgetManager : IDisposable
{
    private static readonly TimeSpan RecreateDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MonitorCheckInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RebuildDebounce = TimeSpan.FromMilliseconds(400);

    private readonly WidgetServices _services;
    private readonly Action _openSettings;
    private readonly Action _openEditor;
    private readonly Dictionary<string, ITaskbarWidget> _widgets = [];
    private readonly Dictionary<string, string> _widgetSignatures = [];
    private readonly Dictionary<string, WidgetWindow> _windows = [];
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _monitorTimer;
    private readonly DispatcherQueueTimer _rebuildTimer;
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
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("WidgetManager muss auf dem UI-Thread erstellt werden.");
        _theme = CurrentTheme();
        _monitorCount = TaskbarLocator.CountTaskbars();
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;

        // Monitor angesteckt/abgezogen: Die Library meldet nur das Verschwinden, nicht neue Taskbars.
        _monitorTimer = _dispatcher.CreateTimer();
        _monitorTimer.Interval = MonitorCheckInterval;
        _monitorTimer.Tick += OnMonitorTimerTick;

        // Mehrere Änderungen kurz hintereinander (z. B. Ziehen im Editor) → ein Neuaufbau.
        _rebuildTimer = _dispatcher.CreateTimer();
        _rebuildTimer.Interval = RebuildDebounce;
        _rebuildTimer.IsRepeating = false;
        _rebuildTimer.Tick += (_, _) => _ = RebuildAsync(_pendingReason);
    }

    /// <summary>Nach jeder Änderung an Widgets/Anordnung (UI-Thread). Für den Editor.</summary>
    public event EventHandler? LayoutChanged;

    public WidgetServices Services => _services;

    public int MonitorCount => _monitorCount;

    /// <summary>Alle Widget-Instanzen in Reihenfolge links → rechts.</summary>
    public IReadOnlyList<WidgetInstanceSettings> Instances => Settings.Widgets;

    private AppSettings Settings => _services.Settings.Current;

    public Task StartAsync()
    {
        Log.Info($"{_monitorCount} Taskbar(s) gefunden, {Instances.Count} Widget(s) eingerichtet.");
        SyncWidgets();
        _monitorTimer.Start();
        return ShowAllVisibleAsync();
    }

    // ── Änderungen (Editor, Rechtsklick-Menü, Einstellungen) ─────────────────

    public void Add(WidgetInstanceSettings instance)
    {
        Change(s =>
        {
            // Ans Ende des Bereichs einfügen, damit es dort rechts außen erscheint.
            var lastInZone = s.Widgets.FindLastIndex(w => w.Placement == instance.Placement);
            s.Widgets.Insert(lastInZone + 1, instance);
        }, $"Widget hinzugefügt: {WidgetCatalog.Describe(instance, _services)}");
    }

    public void Remove(string id) =>
        Change(s => s.Widgets.RemoveAll(w => w.Id == id), "Widget entfernt");

    public void Update(string id, Action<WidgetInstanceSettings> change, string reason) =>
        Change(s =>
        {
            if (s.Widgets.FirstOrDefault(w => w.Id == id) is { } instance) change(instance);
        }, reason);

    /// <summary>Neue Reihenfolge und Platzierung aus dem Editor: Liste (Id, Bereich) von links nach rechts.</summary>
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
            ordered.AddRange(byId.Values); // nicht im Editor gezeigte bleiben erhalten
            s.Widgets = ordered;
        }, "Anordnung geändert");

    /// <summary>Ein/aus ohne kompletten Neuaufbau.</summary>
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

    /// <summary>Ob sich das Widget in seinem Bereich nach links (-1) bzw. rechts (+1) verschieben lässt.</summary>
    public bool CanMove(string id, int direction)
    {
        var group = PlacementGroup(id);
        var index = group.FindIndex(w => w.Id == id);
        return index >= 0 && index + direction >= 0 && index + direction < group.Count;
    }

    /// <summary>Tauscht das Widget mit seinem linken (-1) bzw. rechten (+1) Nachbarn im selben Bereich.</summary>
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
        }, $"Widget nach {(direction < 0 ? "links" : "rechts")} verschoben");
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

    // ── Widgets erzeugen ─────────────────────────────────────────────────────

    /// <summary>Widget-Objekte an die Instanzen anpassen: neue erzeugen, entfernte und geänderte ersetzen.</summary>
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
                Log.Warn($"Widget '{instance.Type}' ({instance.Id}) ist hier nicht verfügbar.");
                continue;
            }
            widget.VisibilityChanged += OnWidgetVisibilityChanged;
            _widgets[instance.Id] = widget;
            _widgetSignatures[instance.Id] = Signature(instance);
        }
    }

    /// <summary>Typ + Konfiguration: Ändert sich das, wird das Widget neu erzeugt.</summary>
    private static string Signature(WidgetInstanceSettings instance) =>
        instance.Type + "|" + string.Join(";", instance.Config.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));

    // ── Layout für die Library ───────────────────────────────────────────────

    private bool ShouldShow(ITaskbarWidget widget) => widget.IsVisible && Instance(widget.Id)?.Enabled == true;

    /// <summary>
    /// Priorität für die Library. Sie reiht nach aufsteigender Priorität vom "Anker" des Bereichs aus:
    /// ganz links vom linken Rand nach rechts, neben Start und neben dem Tray aber von rechts nach links.
    /// Damit die Reihenfolge in den Einstellungen immer "links → rechts" bedeutet, wird dort umgedreht.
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
        WidgetMonitors.PrimaryOnly => [0],
        WidgetMonitors.SecondaryOnly => Enumerable.Range(1, Math.Max(0, _monitorCount - 1)),
        _ => Enumerable.Range(0, _monitorCount),
    };

    // ── Fenster ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Parallel anhängen: Die Library wartet pro Fenster bis zu 15 s auf die Button-Vermessung der Taskbar
    /// (bei automatisch ausgeblendeter Taskbar praktisch immer). Nacheinander würde das pro Fenster addieren.
    /// </summary>
    private Task ShowAllVisibleAsync() => Task.WhenAll(_widgets.Values.Where(ShouldShow).Select(ShowAsync));

    private void ScheduleRebuild(string reason)
    {
        _pendingReason = reason;
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    /// <summary>Alle Widget-Fenster verwerfen und neu in die Taskbar hängen.</summary>
    public async Task RebuildAsync(string reason)
    {
        if (_disposed) return;
        if (_isRebuilding)
        {
            // Während des Neuaufbaus kam eine weitere Änderung – danach nochmal.
            _rebuildPending = true;
            _pendingReason = reason;
            return;
        }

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
            SyncWidgets();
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
        if (_windows.ContainsKey(key)) return;
        try
        {
            var options = new TaskbarContentHostOptions
            {
                PreferredWidth = widget.PreferredWidth,
                PreferredHeight = 48,
                Placement = ToLibraryPlacement(instance.Placement),
                PreferredMonitorIdentity = monitor,
                ManualSlotPriority = SlotPriority(instance),
            };
            var window = new WidgetWindow(widget, widget.CreateCompactView(), _theme, options, monitor);
            window.Host.TaskbarWindowRecreationRequired += OnRecreationRequired;
            window.DetailsRequested += (_, _) => _popups.ToggleDetails(widget, window.Hwnd, window.Host.TaskbarEdge, _theme);
            window.MenuRequested += (_, anchor) => _popups.ToggleMenu(widget, [.. widget.GetActions(), .. LayoutActions(widget)], window.Hwnd, window.Host.TaskbarEdge, _theme, anchor);
            _windows[key] = window;

            await window.Host.AttachWhenLayoutReadyAsync();
            window.Activate();
            Log.Info($"Widget '{widget.DisplayName}' ({widget.Id}) auf Monitor {monitor} angehängt.");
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
    }

    private static string WindowKey(string id, int monitor) => $"{id}@{monitor}";

    /// <summary>Gemeinsame Einträge im Rechtsklick-Menü jedes Widgets.</summary>
    private IReadOnlyList<WidgetAction> LayoutActions(ITaskbarWidget widget)
    {
        var instance = Instance(widget.Id);
        if (instance is null) return [];
        var id = widget.Id;
        return
        [
            WidgetAction.Separator,
            WidgetAction.Create("Nach links verschieben", "", () => Move(id, -1), CanMove(id, -1)),
            WidgetAction.Create("Nach rechts verschieben", "", () => Move(id, +1), CanMove(id, +1)),
            WidgetAction.Create("Auf allen Monitoren", "",
                () => Update(id, i => i.Monitors = i.Monitors == WidgetMonitors.All ? WidgetMonitors.PrimaryOnly : WidgetMonitors.All, "Monitore geändert"),
                isChecked: instance.Monitors == WidgetMonitors.All),
            WidgetAction.Create("Entfernen", "", () => Remove(id)),
            WidgetAction.Separator,
            WidgetAction.Create("Widget-Editor …", "", _openEditor),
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
            if (_disposed || _isRebuilding || !_widgets.ContainsValue(widget)) return;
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
        _rebuildTimer.Stop();
        _popups.CloseCurrent();
        _uiSettings.ColorValuesChanged -= OnColorValuesChanged;
        foreach (var window in _windows.Values)
        {
            window.Host.Dispose();
            CloseWindow(window);
        }
        _windows.Clear();
        foreach (var widget in _widgets.Values)
        {
            widget.VisibilityChanged -= OnWidgetVisibilityChanged;
            widget.Dispose();
        }
        _widgets.Clear();
    }
}
