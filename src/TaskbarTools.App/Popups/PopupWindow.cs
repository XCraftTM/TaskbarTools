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
/// Borderless flyout window styled like the Windows 11 taskbar popups (acrylic, rounded, always on top,
/// not in Alt+Tab/taskbar). Anchored to a widget; closes when it loses focus or on Esc.
/// </summary>
/// <remarks>
/// A real top-level window instead of a XAML flyout, because the widget is a child window of the taskbar
/// clipped via SetWindowRgn – a flyout inside it would be cut off.
/// </remarks>
public sealed class PopupWindow : Window
{
    private const double DefaultWidth = 320;
    private const double DefaultHeight = 240;
    private const double GapDip = 12;

    private readonly ContentControl _root;
    private readonly nint _hwnd;
    private bool _wasActivated;
    private bool _isClosed;
    private bool _managedResourcesDetached;

    public PopupWindow(FrameworkElement content, ElementTheme theme)
    {
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "TaskbarTools";
        SystemBackdrop = new DesktopAcrylicBackdrop();

        // ContentControl instead of Grid so the window can receive keyboard focus (Esc).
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
        Closed += OnClosed;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        DetachManagedResources();
    }

    private void DetachManagedResources()
    {
        if (_managedResourcesDetached) return;
        _managedResourcesDetached = true;
        Activated -= OnActivated;
        Closed -= OnClosed;
        _root.KeyDown -= OnKeyDown;
        _root.Content = null;
    }

    public double ContentWidth { get; }

    public double ContentHeight { get; }

    public bool IsClosed => _isClosed;

    /// <summary>
    /// Positions the popup at the taskbar next to the widget and shows it.
    /// </summary>
    /// <param name="widgetHwnd">The widget's window (a child window of the taskbar).</param>
    /// <param name="edge">The screen edge the taskbar is on.</param>
    /// <param name="anchorScreen">Optional anchor point in screen pixels (e.g. the pointer); otherwise the center of the widget.</param>
    public void ShowAt(nint widgetHwnd, TaskbarEdge edge, PointInt32? anchorScreen = null)
    {
        var scale = Math.Max(1, GetDpiForWindow(widgetHwnd)) / 96.0;
        var gap = (int)Math.Round(GapDip * scale);

        // The client area (without border) must be exactly the size of the content – otherwise the right/bottom gets cut off.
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
        DetachManagedResources();
        if (_hwnd == 0 || !IsWindow(_hwnd)) return;
        try
        {
            Content = null;
            SystemBackdrop = null;
            Close();
        }
        catch
        {
            // Window is already gone.
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            // Only close once the popup has been active – otherwise it would close immediately on opening.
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
