using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TaskbarTools.App.Widgets.Battery;

public sealed partial class DeviceBatteryCompactView : UserControl, IOrientationAware
{
    private readonly DeviceBatteryWidget _widget;

    public DeviceBatteryCompactView(DeviceBatteryWidget widget)
    {
        _widget = widget;
        InitializeComponent();
    }

    public void ApplyOrientation(bool isVertical)
    {
        HorizontalLayout.Visibility = isVertical ? Visibility.Collapsed : Visibility.Visible;
        VerticalPercentText.Visibility = isVertical ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _widget.DeviceChanged += OnDeviceChanged;
        ActualThemeChanged += OnActualThemeChanged;
        Apply();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _widget.DeviceChanged -= OnDeviceChanged;
        ActualThemeChanged -= OnActualThemeChanged;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => Apply();

    private void OnDeviceChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Apply);

    private void Apply()
    {
        var device = _widget.Device;
        var percent = device?.BatteryPercent;
        var connected = device?.IsConnected == true;

        DeviceIcon.Glyph = DeviceGlyphs.For(device?.Kind ?? Core.Bluetooth.DeviceKind.Headphones);
        BatteryIcon.Glyph = DeviceGlyphs.Battery(percent);
        PercentText.Text = percent is { } p ? $"{p} %" : "–";
        VerticalPercentText.Text = percent is { } vp ? $"{vp}" : "–";

        // Getrennt: ausgegraut, Wert ist nur der zuletzt bekannte.
        Root.Opacity = connected ? 1.0 : 0.45;

        var color = BatteryColors.For(percent, connected, ActualTheme == ElementTheme.Dark);
        if (color is { } c)
        {
            BatteryIcon.Foreground = new SolidColorBrush(c);
            PercentText.Foreground = new SolidColorBrush(c);
        }
        else
        {
            BatteryIcon.ClearValue(IconElement.ForegroundProperty);
            PercentText.ClearValue(TextBlock.ForegroundProperty);
        }

        var percentText = percent is { } tp ? $"{tp} %" : "unbekannt";
        ToolTipService.SetToolTip(Root, device is null
            ? "Kein Bluetooth-Gerät mit Akkuanzeige gefunden"
            : $"{device.Name}{Environment.NewLine}{(connected ? $"Verbunden · Akku {percentText}" : $"Getrennt · zuletzt {percentText}")}");
    }
}
