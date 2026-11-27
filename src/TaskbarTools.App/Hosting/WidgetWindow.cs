using Deskband11Lib.Core;
using Deskband11Lib.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Widgets;
using Windows.Graphics;
using WinUIEx;
using static TaskbarTools.App.Native.NativeMethods;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// Ein randloses, transparentes Fenster, das die Library als Kindfenster in die Taskbar hängt.
/// Pro Widget gibt es genau ein solches Fenster. Meldet Links-/Rechtsklicks für die Popups
/// und zeigt beim Überfahren eine dezente Hervorhebung wie die Taskbar-Buttons.
/// </summary>
public sealed class WidgetWindow : Window
{
    // Werte von SubtleFillColorSecondary/Tertiary aus WinUI.
    private static readonly Windows.UI.Color HoverDark = Windows.UI.Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF);
    private static readonly Windows.UI.Color HoverLight = Windows.UI.Color.FromArgb(0x09, 0x00, 0x00, 0x00);
    private static readonly Windows.UI.Color PressedDark = Windows.UI.Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF);
    private static readonly Windows.UI.Color PressedLight = Windows.UI.Color.FromArgb(0x06, 0x00, 0x00, 0x00);

    private readonly Grid _root;
    private readonly Border _hoverLayer;

    public WidgetWindow(ITaskbarWidget widget, FrameworkElement view, ElementTheme theme)
    {
        Widget = widget;
        View = view;
        Title = $"TaskbarTools – {widget.DisplayName}";
        SystemBackdrop = new TransparentTintBackdrop();

        _hoverLayer = new Border { Margin = new Thickness(1, 4, 1, 4), CornerRadius = new CornerRadius(4) };
        // Transparenter Hintergrund ist nötig, damit auch "leere" Flächen Klicks bekommen.
        _root = new Grid { RequestedTheme = theme, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _root.Children.Add(_hoverLayer);
        _root.Children.Add(view);
        _root.PointerEntered += (_, _) => SetHover(HoverDark, HoverLight);
        _root.PointerExited += (_, _) => _hoverLayer.Background = null;
        _root.PointerCanceled += (_, _) => _hoverLayer.Background = null;
        _root.PointerPressed += (_, _) => SetHover(PressedDark, PressedLight);
        _root.PointerReleased += (_, _) => SetHover(HoverDark, HoverLight);
        _root.Tapped += OnTapped;
        _root.RightTapped += OnRightTapped;
        Content = _root;

        Host = new TaskbarContentHost(this, _root, new TaskbarContentHostOptions
        {
            PreferredWidth = widget.PreferredWidth,
            PreferredHeight = 48,
            Placement = TaskbarContentPlacement.Auto,
            ManualSlotPriority = widget.Order,
        });
        Host.TaskbarEdgeChanged += OnTaskbarEdgeChanged;
        Closed += (_, _) => Host.Dispose();
    }

    public ITaskbarWidget Widget { get; }

    public FrameworkElement View { get; }

    public TaskbarContentHost Host { get; }

    public nint Hwnd => this.GetWindowHandle();

    public ElementTheme Theme => _root.RequestedTheme;

    /// <summary>Linksklick auf eine Fläche, die kein Knopf ist.</summary>
    public event EventHandler? DetailsRequested;

    /// <summary>Rechtsklick; Argument ist die Mausposition in Bildschirm-Pixeln.</summary>
    public event EventHandler<PointInt32>? MenuRequested;

    public void ApplyTheme(ElementTheme theme) => _root.RequestedTheme = theme;

    private void SetHover(Windows.UI.Color dark, Windows.UI.Color light) =>
        _hoverLayer.Background = new SolidColorBrush(_root.ActualTheme == ElementTheme.Light ? light : dark);

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        // Klicks auf Knöpfe im Widget (z. B. Play/Pause) lösen kein Popup aus.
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
