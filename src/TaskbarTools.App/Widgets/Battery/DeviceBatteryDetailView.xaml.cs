using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace TaskbarTools.App.Widgets.Battery;

/// <summary>Left-click popup for a Bluetooth device: name, kind, status, large battery display.</summary>
public sealed partial class DeviceBatteryDetailView : UserControl
{
    private static readonly Color Gray = Color.FromArgb(255, 0x80, 0x80, 0x80);
    private static readonly Color GreenDark = Color.FromArgb(255, 0x6C, 0xCB, 0x5F);
    private static readonly Color GreenLight = Color.FromArgb(255, 0x0F, 0x7B, 0x0F);

    private readonly DeviceBatteryWidget _widget;

    public DeviceBatteryDetailView(DeviceBatteryWidget widget)
    {
        _widget = widget;
        InitializeComponent();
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
        var isDark = ActualTheme == ElementTheme.Dark;
        var device = _widget.Device;

        if (device is null)
        {
            NameText.Text = "No device found";
            StatusText.Text = _widget.Address is null ? "No paired devices with battery reporting" : "The selected device is no longer paired";
            StatusDot.Fill = new SolidColorBrush(Gray);
            PercentText.Text = "–";
            HintText.Text = string.Empty;
            BatteryBar.Value = 0;
            DetailsText.Text = string.Empty;
            return;
        }

        DeviceIcon.Glyph = DeviceGlyphs.For(device.Kind);
        NameText.Text = device.Name;
        StatusText.Text = device.IsConnected ? "Connected" : "Disconnected";
        StatusDot.Fill = new SolidColorBrush(device.IsConnected ? (isDark ? GreenDark : GreenLight) : Gray);

        var percent = device.BatteryPercent;
        PercentText.Text = percent is { } p ? $"{p} %" : "–";
        HintText.Text = !device.IsConnected && percent is not null ? "last known" : string.Empty;
        BatteryBar.Value = percent ?? 0;

        if (BatteryColors.For(percent, device.IsConnected, isDark) is { } c)
        {
            BatteryBar.Foreground = new SolidColorBrush(c);
            PercentText.Foreground = new SolidColorBrush(c);
        }
        else
        {
            BatteryBar.ClearValue(ProgressBar.ForegroundProperty);
            PercentText.ClearValue(TextBlock.ForegroundProperty);
        }

        var address = string.Join(':', Enumerable.Range(0, device.Address.Length / 2).Select(i => device.Address.Substring(i * 2, 2)));
        DetailsText.Text = $"{DeviceGlyphs.Label(device.Kind)} · {address} · {(device.IsLowEnergy ? "Bluetooth LE" : "Bluetooth (hands-free profile)")}"
                           + (_widget.Address is null ? " · selected automatically" : string.Empty);
    }

    private void OnBluetoothSettingsClick(object sender, RoutedEventArgs e) => DeviceBatteryWidget.OpenSettings("ms-settings:bluetooth");

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = Task.Run(_widget.Monitor.Refresh);
}
