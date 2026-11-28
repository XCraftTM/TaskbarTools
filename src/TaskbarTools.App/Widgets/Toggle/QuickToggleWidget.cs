using Microsoft.UI.Xaml;
using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets.Toggle;

/// <summary>Ein kleiner Knopf in der Taskbar, der eine Windows-Einstellung umschaltet.</summary>
public sealed class QuickToggleWidget(string id, QuickToggle toggle) : ITaskbarWidget
{
    public string Id => id;

    public string DisplayName => toggle.Name;

    public double PreferredWidth => 40;

    public bool IsVisible => true;

    public QuickToggle Toggle => toggle;

    public event EventHandler? VisibilityChanged { add { } remove { } }

    public FrameworkElement CreateCompactView() => new QuickToggleView(toggle);

    public FrameworkElement? CreateDetailView() => null;

    public IReadOnlyList<WidgetAction> GetActions() =>
    [
        new(toggle.IsOn == true ? "Ausschalten" : "Einschalten", toggle.Glyph, async () => await toggle.ToggleAsync()),
        WidgetAction.Create("Zugehörige Windows-Einstellungen", "", () => DeviceBatteryWidget.OpenSettings(SettingsUri(toggle.Kind))),
    ];

    private static string SettingsUri(QuickToggleKind kind) => kind switch
    {
        QuickToggleKind.TaskbarAutoHide => "ms-settings:taskbar",
        QuickToggleKind.DarkMode => "ms-settings:colors",
        QuickToggleKind.Bluetooth => "ms-settings:bluetooth",
        QuickToggleKind.Wifi => "ms-settings:network-wifi",
        QuickToggleKind.MicrophoneMute => "ms-settings:sound",
        QuickToggleKind.KeepAwake or QuickToggleKind.HighPerformance => "ms-settings:powersleep",
        QuickToggleKind.WindowsUpdatePause => "ms-settings:windowsupdate",
        _ => "ms-settings:developers", // Versteckte Dateien / Dateiendungen: "Für Entwickler" → Datei-Explorer
    };

    public void Dispose() { }
}
