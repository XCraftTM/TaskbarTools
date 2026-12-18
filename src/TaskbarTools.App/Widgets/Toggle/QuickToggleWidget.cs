using Microsoft.UI.Xaml;
using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets.Toggle;

/// <summary>A small button in the taskbar that toggles a Windows setting.</summary>
public sealed class QuickToggleWidget(string id, QuickToggle toggle) : ITaskbarWidget
{
    public string Id => id;

    public string DisplayName => toggle.Name;

    public double PreferredWidth => 40;

    public double PreferredVerticalLength => 40;

    public bool IsVisible => true;

    public QuickToggle Toggle => toggle;

    public event EventHandler? VisibilityChanged { add { } remove { } }

    public FrameworkElement CreateCompactView() => new QuickToggleView(toggle);

    public FrameworkElement? CreateDetailView() => null;

    public IReadOnlyList<WidgetAction> GetActions() => (WidgetAction[])
    [
        new(toggle.IsOn == true ? "Turn off" : "Turn on", toggle.Glyph, async () => await toggle.ToggleAsync()),
        WidgetAction.Create("Related Windows settings", "", () => DeviceBatteryWidget.OpenSettings(SettingsUri(toggle.Kind))),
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
        _ => "ms-settings:developers", // Hidden files / file extensions: "For developers" → File Explorer
    };

    public void Dispose() { }
}
