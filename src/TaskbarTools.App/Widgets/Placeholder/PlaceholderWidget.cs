using Microsoft.UI.Xaml;

namespace TaskbarTools.App.Widgets.Placeholder;

/// <summary>Platzhalter für Phase 1: zeigt, dass Host, Theme und Neuaufbau funktionieren.</summary>
public sealed class PlaceholderWidget : ITaskbarWidget
{
    public string Id => "placeholder";

    public string DisplayName => "TaskbarTools";

    public double PreferredWidth => 150;

    public ushort Order => 100;

    public bool IsVisible => true;

    public event EventHandler? VisibilityChanged { add { } remove { } }

    public FrameworkElement CreateCompactView() => new PlaceholderView();

    public void Dispose() { }
}
