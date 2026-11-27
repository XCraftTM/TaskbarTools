using Deskband11Lib.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using static TaskbarTools.App.Native.NativeMethods;

namespace TaskbarTools.App.Popups;

/// <summary>
/// Randloses Flyout-Fenster im Stil der Windows-11-Taskbar-Popups (Acrylic, abgerundet, immer oben,
/// nicht in Alt+Tab/Taskbar). Wird an einem Widget verankert und schließt sich bei Fokusverlust oder Esc.
/// </summary>
/// <remarks>
/// Ein echtes Top-Level-Fenster statt eines XAML-Flyouts, weil das Widget ein per SetWindowRgn
/// beschnittenes Kindfenster der Taskbar ist – ein Flyout darin würde abgeschnitten.
/// </remarks>
public sealed class PopupWindow : Window
{
    private const double DefaultWidth = 320;
    private const double DefaultHeight = 240;
    private const double GapDip = 12;

    private readonly ContentControl _root;
    private bool _wasActivated;
    private bool _isClosed;

    public PopupWindow(FrameworkElement content, ElementTheme theme)
    {
        Title = "TaskbarTools";
        SystemBackdrop = new DesktopAcrylicBackdrop();

        // ContentControl statt Grid, damit das Fenster Tastaturfokus (Esc) bekommen kann.
        _root = new ContentControl
        {
            Content = content,
            RequestedTheme = theme,
            IsTabStop = true,
            UseSystemFocusVisuals = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _root.KeyDown += OnKeyDown;
        Content = _root;

        ContentWidth = double.IsNaN(content.Width) ? DefaultWidth : content.Width;
        ContentHeight = double.IsNaN(content.Height) ? DefaultHeight : content.Height;

        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        Activated += OnActivated;
        Closed += (_, _) => _isClosed = true;
    }

    public double ContentWidth { get; }

    public double ContentHeight { get; }

    public bool IsClosed => _isClosed;

    /// <summary>
    /// Positioniert das Popup an der Taskbar neben dem Widget und zeigt es an.
    /// </summary>
    /// <param name="widgetHwnd">Fenster des Widgets (Kindfenster der Taskbar).</param>
    /// <param name="edge">An welcher Bildschirmkante die Taskbar liegt.</param>
    /// <param name="anchorScreen">Optionaler Ankerpunkt in Bildschirm-Pixeln (z. B. Mauszeiger); sonst Mitte des Widgets.</param>
    public void ShowAt(nint widgetHwnd, TaskbarEdge edge, PointInt32? anchorScreen = null)
    {
        var scale = Math.Max(1, GetDpiForWindow(widgetHwnd)) / 96.0;
        var gap = (int)Math.Round(GapDip * scale);

        // Die Inhaltsfläche (ohne Rahmen) muss genau so groß sein wie der Inhalt – sonst wird rechts/unten abgeschnitten.
        AppWindow.ResizeClient(new SizeInt32((int)Math.Ceiling(ContentWidth * scale), (int)Math.Ceiling(ContentHeight * scale)));
        var width = AppWindow.Size.Width;
        var height = AppWindow.Size.Height;

        GetWindowRect(widgetHwnd, out var widget);
        var taskbarHwnd = GetParent(widgetHwnd);
        if (taskbarHwnd == 0 || !GetWindowRect(taskbarHwnd, out var taskbar)) taskbar = widget;

        var monitorInfo = new MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(widgetHwnd, MONITOR_DEFAULTTONEAREST), ref monitorInfo);
        var monitor = monitorInfo.rcMonitor;

        var anchorX = anchorScreen?.X ?? widget.Left + widget.Width / 2;
        var anchorY = anchorScreen?.Y ?? widget.Top + widget.Height / 2;

        int x, y;
        switch (edge)
        {
            case TaskbarEdge.Top:
                x = anchorX - width / 2;
                y = taskbar.Bottom + gap;
                break;
            case TaskbarEdge.Left:
                x = taskbar.Right + gap;
                y = anchorY - height / 2;
                break;
            case TaskbarEdge.Right:
                x = taskbar.Left - width - gap;
                y = anchorY - height / 2;
                break;
            default: // Bottom / Unknown
                x = anchorX - width / 2;
                y = taskbar.Top - height - gap;
                break;
        }

        x = Math.Clamp(x, monitor.Left + gap, Math.Max(monitor.Left + gap, monitor.Right - width - gap));
        y = Math.Clamp(y, monitor.Top + gap, Math.Max(monitor.Top + gap, monitor.Bottom - height - gap));

        AppWindow.Move(new PointInt32(x, y));
        Activate();
    }

    public void CloseSafely()
    {
        if (_isClosed) return;
        _isClosed = true;
        try
        {
            Close();
        }
        catch
        {
            // Fenster ist schon weg.
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            // Erst schließen, wenn das Popup einmal aktiv war – sonst schließt es sich beim Öffnen sofort.
            if (_wasActivated) CloseSafely();
            return;
        }

        if (!_wasActivated)
        {
            _wasActivated = true;
            _root.Focus(FocusState.Programmatic);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        CloseSafely();
    }
}
