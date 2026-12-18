using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TaskbarTools.App.Widgets.Battery;

public sealed partial class DeviceBatteryCompactView : UserControl, IOrientationAware
{
    private readonly DeviceBatteryWidget _widget;
    private bool _isLoaded;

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
        _isLoaded = true;
        _widget.DeviceChanged += OnDeviceChanged;
        ActualThemeChanged += OnActualThemeChanged;
        Apply();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _widget.DeviceChanged -= OnDeviceChanged;
        ActualThemeChanged -= OnActualThemeChanged;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => Apply();

    private void OnDeviceChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Apply);

    private void Apply()
    {
        if (!_isLoaded) return;
        var device = _widget.Device;
        var percent = device?.BatteryPercent;
        var connected = device?.IsConnected == true;

        DeviceIcon.Glyph = DeviceGlyphs.For(device?.Kind ?? Core.Bluetooth.DeviceKind.Headphones);
        BatteryIcon.Glyph = DeviceGlyphs.Battery(percent);
        PercentText.Text = percent is { } p ? $"{p} %" : "–";
        VerticalPercentText.Text = percent is { } vp ? $"{vp}" : "–";

        // Disconnected: grayed out, the value is only the last known one.
        Root.Opacity = connected ? 1.0 : 0.45;

        var brush = BatteryColors.BrushFor(percent, connected, ActualTheme == ElementTheme.Dark);
        if (brush is not null)
        {
            BatteryIcon.Foreground = brush;
            PercentText.Foreground = brush;
        }
        else
        {
            BatteryIcon.ClearValue(IconElement.ForegroundProperty);
            PercentText.ClearValue(TextBlock.ForegroundProperty);
        }

        var percentText = percent is { } tp ? $"{tp} %" : "unknown";
        ToolTipService.SetToolTip(Root, device is null
            ? "No Bluetooth device with battery reporting found"
            : $"{device.Name}{Environment.NewLine}{(connected ? $"Connected · battery {percentText}" : $"Disconnected · last {percentText}")}");
    }
}
