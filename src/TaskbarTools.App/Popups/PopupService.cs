using Deskband11Lib.Core;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core.Diagnostics;
using Windows.Graphics;

namespace TaskbarTools.App.Popups;

/// <summary>
/// Hält höchstens ein offenes Popup (Details oder Menü). Ein zweiter Klick auf dasselbe Widget schließt es wieder.
/// </summary>
public sealed class PopupService
{
    /// <summary>
    /// Ein Klick aufs Widget lässt das offene Popup schon beim Drücken den Fokus verlieren (und schließen).
    /// Das Loslassen kommt kurz danach – in diesem Fenster wird nicht sofort neu geöffnet.
    /// </summary>
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(500);

    private PopupWindow? _current;
    private string? _currentKey;
    private string? _lastClosedKey;
    private DateTime _lastClosedAt;

    public void ToggleDetails(ITaskbarWidget widget, nint widgetHwnd, TaskbarEdge edge, ElementTheme theme) =>
        Toggle($"{widget.Id}:details", widget.CreateDetailView, widgetHwnd, edge, theme, anchor: null);

    public void ToggleMenu(ITaskbarWidget widget, nint widgetHwnd, TaskbarEdge edge, ElementTheme theme, PointInt32 anchor)
    {
        var actions = widget.GetActions();
        if (actions.Count == 0) return;
        Toggle($"{widget.Id}:menu", () => new ActionMenuView(actions, OnActionInvoked), widgetHwnd, edge, theme, anchor);
    }

    public void CloseCurrent() => _current?.CloseSafely();

    private void Toggle(string key, Func<FrameworkElement?> contentFactory, nint widgetHwnd, TaskbarEdge edge, ElementTheme theme, PointInt32? anchor)
    {
        if (_current is { IsClosed: false } && _currentKey == key)
        {
            _current.CloseSafely();
            return;
        }

        if (_lastClosedKey == key && DateTime.UtcNow - _lastClosedAt < ReopenGuard) return;

        _current?.CloseSafely();

        try
        {
            var content = contentFactory();
            if (content is null) return;

            var window = new PopupWindow(content, theme);
            window.Closed += (_, _) =>
            {
                _lastClosedKey = key;
                _lastClosedAt = DateTime.UtcNow;
                if (ReferenceEquals(_current, window))
                {
                    _current = null;
                    _currentKey = null;
                }
            };

            _current = window;
            _currentKey = key;
            window.ShowAt(widgetHwnd, edge, anchor);
        }
        catch (Exception ex)
        {
            Log.Error($"Popup '{key}' konnte nicht geöffnet werden", ex);
        }
    }

    private async void OnActionInvoked(WidgetAction action)
    {
        CloseCurrent();
        if (action.Execute is null) return;
        try
        {
            await action.Execute();
        }
        catch (Exception ex)
        {
            Log.Error($"Aktion '{action.Text}' fehlgeschlagen", ex);
        }
    }
}
