using Deskband11Lib.Core;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core.Diagnostics;
using Windows.Graphics;

namespace TaskbarTools.App.Popups;

/// <summary>
/// Keeps at most one popup open (details or menu). A second click on the same widget closes it again.
/// </summary>
public sealed class PopupService
{
    /// <summary>
    /// Clicking the widget makes the open popup lose focus (and close) as soon as the button is pressed.
    /// The release follows shortly after – within this window the popup is not reopened right away.
    /// </summary>
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(500);

    private PopupWindow? _current;
    private string? _currentKey;
    private string? _lastClosedKey;
    private DateTime _lastClosedAt;

    public void ToggleDetails(ITaskbarWidget widget, nint widgetHwnd, TaskbarEdge edge, ElementTheme theme) =>
        Toggle($"{widget.Id}:details", widget.CreateDetailView, widgetHwnd, edge, theme, anchor: null);

    public void ToggleMenu(ITaskbarWidget widget, IReadOnlyList<WidgetAction> actions, nint widgetHwnd, TaskbarEdge edge, ElementTheme theme, PointInt32 anchor)
    {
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
            Log.Error($"Could not open popup '{key}'", ex);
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
            Log.Error($"Action '{action.Text}' failed", ex);
        }
    }
}
