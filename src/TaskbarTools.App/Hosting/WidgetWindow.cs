using Deskband11Lib.Core;
using Deskband11Lib.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaskbarTools.App.Widgets;
using WinUIEx;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// Ein randloses, transparentes Fenster, das die Library als Kindfenster in die Taskbar hängt.
/// Pro Widget gibt es genau ein solches Fenster.
/// </summary>
public sealed class WidgetWindow : Window
{
    private readonly Grid _root;

    public WidgetWindow(ITaskbarWidget widget, FrameworkElement view, ElementTheme theme)
    {
        Widget = widget;
        View = view;
        Title = $"TaskbarTools – {widget.DisplayName}";
        SystemBackdrop = new TransparentTintBackdrop();

        _root = new Grid { RequestedTheme = theme };
        _root.Children.Add(view);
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

    public void ApplyTheme(ElementTheme theme) => _root.RequestedTheme = theme;

    private void OnTaskbarEdgeChanged(object? sender, EventArgs e) => (View as IOrientationAware)?.ApplyOrientation(Host.IsTaskbarVertical);
}
