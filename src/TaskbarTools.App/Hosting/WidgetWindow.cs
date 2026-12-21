using Deskband11Lib.Core;
using Deskband11Lib.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core.Diagnostics;
using Windows.Graphics;
using WinUIEx;
using static TaskbarTools.App.Native.NativeMethods;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// A borderless, transparent window that the library attaches to the taskbar as a child window.
/// There is one such window per widget and monitor. Reports left/right clicks for the popups
/// and shows a subtle hover highlight like the taskbar buttons.
/// </summary>
public sealed class WidgetWindow : Window
{
    // Values of SubtleFillColorSecondary/Tertiary from WinUI.
    private static readonly SolidColorBrush HoverDarkBrush = new(Windows.UI.Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HoverLightBrush = new(Windows.UI.Color.FromArgb(0x09, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush PressedDarkBrush = new(Windows.UI.Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush PressedLightBrush = new(Windows.UI.Color.FromArgb(0x06, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);

    private readonly Grid _root;
    private readonly Border _hoverLayer;
    private bool _hostDisposeHandled;
    private bool _managedResourcesDetached;
    private bool _hostDisposed;
    private bool _isClosed;

    public WidgetWindow(ITaskbarWidget widget, FrameworkElement view, ElementTheme theme, TaskbarContentHostOptions options, int monitor)
    {
        Widget = widget;
        View = view;
        Monitor = monitor;
        Hwnd = this.GetWindowHandle();
        Title = $"TaskbarTools – {widget.DisplayName} (Monitor {monitor})";
        SystemBackdrop = new TransparentTintBackdrop();

        _hoverLayer = new Border { Margin = new Thickness(1, 4, 1, 4), CornerRadius = new CornerRadius(4) };
        // A transparent background is needed so "empty" areas receive clicks too.
        _root = new Grid { RequestedTheme = theme, Background = TransparentBrush };
        _root.Children.Add(_hoverLayer);
        _root.Children.Add(view);
        _root.PointerEntered += OnPointerEntered;
        _root.PointerExited += OnPointerExited;
        _root.PointerCanceled += OnPointerExited;
        _root.PointerPressed += OnPointerPressed;
        _root.PointerReleased += OnPointerEntered;
        _root.Tapped += OnTapped;
        _root.RightTapped += OnRightTapped;
        Content = _root;

        Host = new WinUITaskbarHost(this, _root, options);
        Host.TaskbarEdgeChanged += OnTaskbarEdgeChanged;
        Closed += OnClosed;
    }

    public ITaskbarWidget Widget { get; }

    public FrameworkElement View { get; }

    public int Monitor { get; }

    public WinUITaskbarHost Host { get; }

    public nint Hwnd { get; }

    public bool IsAlive => !_isClosed && Hwnd != 0 && IsWindow(Hwnd);

    public ElementTheme Theme => _root.RequestedTheme;

    /// <summary>Left click on an area that is not a button.</summary>
    public event EventHandler? DetailsRequested;

    /// <summary>Right click; the argument is the pointer position in screen pixels.</summary>
    public event EventHandler<PointInt32>? MenuRequested;

    public void ApplyTheme(ElementTheme theme) => _root.RequestedTheme = theme;

    /// <summary>
    /// Releases the XAML visual tree and DirectComposition backdrop, closes the window,
    /// and disposes the taskbar host cleanly.
    /// </summary>
    public void CloseAndDisposeHost()
    {
        _hostDisposeHandled = true;
        var alive = IsAlive;
        _isClosed = true;
        DetachManagedResources();

        if (alive)
        {
            try
            {
                // Only clear Content/SystemBackdrop while the WinUI window is still alive;
                // setting Window.Content after WM_DESTROY / Closed triggers a native 0xc0000005 AV.
                Content = null;
                SystemBackdrop = null;
                Close();
            }
            catch (Exception ex)
            {
                Log.Warn("Could not close widget window", ex);
            }
        }

        DisposeHostSafely();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        if (_hostDisposeHandled) return;
        _hostDisposeHandled = true;
        DetachManagedResources();
        if (!DispatcherQueue.TryEnqueue(DisposeHostSafely)) DisposeHostSafely();
    }

    private void DetachManagedResources()
    {
        if (_managedResourcesDetached) return;
        _managedResourcesDetached = true;
        Host.TaskbarEdgeChanged -= OnTaskbarEdgeChanged;
        Closed -= OnClosed;
        DetailsRequested = null;
        MenuRequested = null;
        _root.PointerEntered -= OnPointerEntered;
        _root.PointerExited -= OnPointerExited;
        _root.PointerCanceled -= OnPointerExited;
        _root.PointerPressed -= OnPointerPressed;
        _root.PointerReleased -= OnPointerEntered;
        _root.Tapped -= OnTapped;
        _root.RightTapped -= OnRightTapped;
        _root.Children.Clear();
    }

    private void DisposeHostSafely()
    {
        if (_hostDisposed) return;
        _hostDisposed = true;
        try
        {
            Host.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not dispose taskbar host", ex);
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e) => SetHover(HoverDarkBrush, HoverLightBrush);

    private void OnPointerExited(object sender, PointerRoutedEventArgs e) => _hoverLayer.Background = null;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e) => SetHover(PressedDarkBrush, PressedLightBrush);

    private void SetHover(SolidColorBrush dark, SolidColorBrush light) =>
        _hoverLayer.Background = _root.ActualTheme == ElementTheme.Light ? light : dark;

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        // Clicks on buttons inside the widget (e.g. play/pause) don't open a popup.
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        e.Handled = true;
        DetailsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        GetCursorPos(out var cursor);
        MenuRequested?.Invoke(this, new PointInt32(cursor.X, cursor.Y));
    }

    private bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null && !ReferenceEquals(element, _root))
        {
            if (element is ButtonBase) return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnTaskbarEdgeChanged(object? sender, EventArgs e) => (View as IOrientationAware)?.ApplyOrientation(Host.IsTaskbarVertical);
}
