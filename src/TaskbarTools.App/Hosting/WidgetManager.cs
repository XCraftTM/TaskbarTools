using Deskband11Lib.WinUI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Popups;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Taskbar;
using Windows.UI.ViewManagement;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// Verwaltet die Taskbar-Fenster aller Widgets:
/// erstellt sie, blendet sie je nach <see cref="ITaskbarWidget.IsVisible"/> ein/aus,
/// baut alle neu auf, wenn die Library das verlangt (Explorer-Neustart, DPI-Wechsel, Monitor getrennt),
/// und überträgt den Hell/Dunkel-Modus der Taskbar.
/// </summary>
public sealed class WidgetManager : IDisposable
{
    private static readonly TimeSpan RecreateDelay = TimeSpan.FromSeconds(1);

    private readonly IReadOnlyList<ITaskbarWidget> _widgets;
    private readonly Dictionary<string, WidgetWindow> _windows = [];
    private readonly DispatcherQueue _dispatcher;
    private readonly UISettings _uiSettings = new();
    private readonly PopupService _popups = new();
    private ElementTheme _theme;
    private bool _isRebuilding;
    private bool _disposed;

    private readonly Func<ITaskbarWidget, bool> _isEnabled;

    /// <param name="isEnabled">Ob der Nutzer das Widget eingeschaltet hat (Einstellungen).</param>
    public WidgetManager(IReadOnlyList<ITaskbarWidget> widgets, Func<ITaskbarWidget, bool> isEnabled)
    {
        _widgets = widgets;
        _isEnabled = isEnabled;
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("WidgetManager muss auf dem UI-Thread erstellt werden.");
        _theme = CurrentTheme();
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;
        foreach (var widget in _widgets) widget.VisibilityChanged += OnWidgetVisibilityChanged;
    }

    public IReadOnlyList<ITaskbarWidget> Widgets => _widgets;

    public Task StartAsync() => ShowAllVisibleAsync();

    /// <summary>
    /// Parallel anhängen: Die Library wartet pro Fenster bis zu 15 s auf die Button-Vermessung der Taskbar
    /// (bei automatisch ausgeblendeter Taskbar praktisch immer). Nacheinander würde das pro Widget addieren.
    /// </summary>
    private Task ShowAllVisibleAsync() => Task.WhenAll(_widgets.Where(ShouldShow).Select(ShowAsync));

    private bool ShouldShow(ITaskbarWidget widget) => widget.IsVisible && _isEnabled(widget);

    /// <summary>Nach Änderung der Widget-Schalter in den Einstellungen aufrufen.</summary>
    public async Task ApplyEnabledAsync()
    {
        if (_isRebuilding || _disposed) return;
        foreach (var widget in _widgets.Where(w => !ShouldShow(w))) Hide(widget);
        await Task.WhenAll(_widgets.Where(ShouldShow).Select(ShowAsync));
    }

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

    private async Task ShowAsync(ITaskbarWidget widget)
    {
        if (_windows.ContainsKey(widget.Id)) return;
        try
        {
            var window = new WidgetWindow(widget, widget.CreateCompactView(), _theme);
            window.Host.TaskbarWindowRecreationRequired += OnRecreationRequired;
            window.DetailsRequested += (_, _) => _popups.ToggleDetails(widget, window.Hwnd, window.Host.TaskbarEdge, _theme);
            window.MenuRequested += (_, anchor) => _popups.ToggleMenu(widget, window.Hwnd, window.Host.TaskbarEdge, _theme, anchor);
            _windows[widget.Id] = window;

            await window.Host.AttachWhenLayoutReadyAsync();
            window.Activate();
            Log.Info($"Widget '{widget.Id}' angehängt (Taskbar-Kante: {window.Host.TaskbarEdge}).");
        }
        catch (Exception ex)
        {
            _windows.Remove(widget.Id);
            Log.Error($"Widget '{widget.Id}' konnte nicht angehängt werden", ex);
        }
    }

    private void Hide(ITaskbarWidget widget)
    {
        if (!_windows.Remove(widget.Id, out var window)) return;
        window.Host.Dispose();
        CloseWindow(window);
        Log.Info($"Widget '{widget.Id}' ausgeblendet.");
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
