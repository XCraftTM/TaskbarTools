using Microsoft.UI.Xaml;

namespace TaskbarTools.App.Widgets;

/// <summary>
/// A widget in the taskbar. Each widget gets its own taskbar window (its own slot in the library)
/// so it can be shown and hidden independently.
/// </summary>
/// <remarks>
/// The window is recreated after an Explorer restart or a DPI change, so the Create… methods
/// return a <b>new</b> view every time. Data and services stay in the widget.
/// </remarks>
public interface ITaskbarWidget : IDisposable
{
    /// <summary>Unique identifier, e.g. "spotify".</summary>
    string Id { get; }

    /// <summary>Display name for the tray menu and window title.</summary>
    string DisplayName { get; }

    /// <summary>Width in a horizontal (bottom/top) taskbar (DIP).</summary>
    double PreferredWidth { get; }

    /// <summary>Height in a vertical (left/right) taskbar, where the compact view shows its vertical layout (DIP).</summary>
    double PreferredVerticalLength => 48;

    /// <summary>Whether the widget should currently be shown (e.g. Quest only when known).</summary>
    bool IsVisible { get; }

    /// <summary>Raised when <see cref="IsVisible"/> changes.</summary>
    event EventHandler? VisibilityChanged;

    /// <summary>Creates the compact view for the taskbar.</summary>
    FrameworkElement CreateCompactView();

    /// <summary>
    /// Creates the detail view for the left-click popup, or null if there is none.
    /// The view must have a fixed <see cref="FrameworkElement.Width"/> and <see cref="FrameworkElement.Height"/>.
    /// </summary>
    FrameworkElement? CreateDetailView();

    /// <summary>Entries for the right-click menu (queried again every time it opens).</summary>
    IReadOnlyList<WidgetAction> GetActions();
}

/// <summary>Optional, for views that need a different layout on a vertical taskbar.</summary>
public interface IOrientationAware
{
    void ApplyOrientation(bool isVertical);
}
