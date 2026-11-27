using Microsoft.UI.Xaml;

namespace TaskbarTools.App.Widgets;

/// <summary>
/// Ein Widget in der Taskbar. Jedes Widget bekommt ein eigenes Taskbar-Fenster (eigener Slot der Library),
/// damit es unabhängig ein- und ausgeblendet werden kann.
/// </summary>
/// <remarks>
/// Nach einem Explorer-Neustart oder DPI-Wechsel wird das Fenster neu erzeugt, daher liefert
/// <see cref="CreateCompactView"/> jedes Mal eine <b>neue</b> Ansicht. Daten und Dienste bleiben im Widget.
/// Detail-Popup (Linksklick) und Aktionsmenü (Rechtsklick) folgen in Phase 3b.
/// </remarks>
public interface ITaskbarWidget : IDisposable
{
    /// <summary>Eindeutige Kennung, z. B. "spotify".</summary>
    string Id { get; }

    /// <summary>Anzeigename für Tray-Menü und Fenstertitel.</summary>
    string DisplayName { get; }

    /// <summary>Breite in der Taskbar (DIP).</summary>
    double PreferredWidth { get; }

    /// <summary>Reihenfolge innerhalb gleicher Platzierung, kleiner = weiter vorne.</summary>
    ushort Order { get; }

    /// <summary>Ob das Widget gerade angezeigt werden soll (z. B. Quest nur, wenn bekannt).</summary>
    bool IsVisible { get; }

    /// <summary>Wird ausgelöst, wenn sich <see cref="IsVisible"/> ändert.</summary>
    event EventHandler? VisibilityChanged;

    /// <summary>Erzeugt die kompakte Ansicht für die Taskbar.</summary>
    FrameworkElement CreateCompactView();
}

/// <summary>Optional für Ansichten, die bei vertikaler Taskbar ein anderes Layout brauchen.</summary>
public interface IOrientationAware
{
    void ApplyOrientation(bool isVertical);
}
