using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.Core.Bluetooth;

namespace TaskbarTools.App.Widgets.Headset;

/// <summary>Linksklick-Popup für den Kopfhörer: Name, Status, Akku groß.</summary>
public sealed partial class HeadsetDetailView : UserControl
{
    private readonly BluetoothBatteryService _service;

    public HeadsetDetailView(BluetoothBatteryService service)
    {
        _service = service;
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _service.StateChanged += OnServiceStateChanged;
        ActualThemeChanged += OnActualThemeChanged;
        ApplyState(_service.State);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _service.StateChanged -= OnServiceStateChanged;
        ActualThemeChanged -= OnActualThemeChanged;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => ApplyState(_service.State);

    private void OnServiceStateChanged(object? sender, EventArgs e)
    {
        var state = _service.State;
        DispatcherQueue.TryEnqueue(() => ApplyState(state));
    }

    private void ApplyState(HeadsetState state)
    {
        var isDark = ActualTheme == ElementTheme.Dark;

        if (!state.HasDevice)
        {
            NameText.Text = "Kein Kopfhörer gefunden";
            StatusText.Text = "Gekoppelte Geräte mit Akkuanzeige: keine";
            StatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x80, 0x80, 0x80));
            PercentText.Text = "–";
            HintText.Text = string.Empty;
            BatteryBar.Value = 0;
            DetailsText.Text = string.Empty;
            return;
        }

        NameText.Text = state.Name;
        StatusText.Text = state.IsConnected ? "Verbunden" : "Getrennt";
        StatusDot.Fill = new SolidColorBrush(state.IsConnected
            ? (isDark ? Windows.UI.Color.FromArgb(255, 0x6C, 0xCB, 0x5F) : Windows.UI.Color.FromArgb(255, 0x0F, 0x7B, 0x0F))
            : Windows.UI.Color.FromArgb(255, 0x80, 0x80, 0x80));

        var percent = state.BatteryPercent;
        PercentText.Text = percent is { } p ? $"{p} %" : "–";
        HintText.Text = !state.IsConnected && percent is not null ? "zuletzt bekannt" : string.Empty;
        BatteryBar.Value = percent ?? 0;

        var color = BatteryColors.For(percent, state.IsConnected, isDark);
        if (color is { } c)
        {
            BatteryBar.Foreground = new SolidColorBrush(c);
            PercentText.Foreground = new SolidColorBrush(c);
        }
        else
        {
            BatteryBar.ClearValue(ProgressBar.ForegroundProperty);
            PercentText.ClearValue(TextBlock.ForegroundProperty);
        }

        DetailsText.Text = $"{FormatAddress(state.Address)} · {(state.IsLowEnergy ? "Bluetooth LE" : "Bluetooth (Freisprechprofil)")}";
    }

    private static string FormatAddress(string address) =>
        address.Length == 12 ? string.Join(':', Enumerable.Range(0, 6).Select(i => address.Substring(i * 2, 2))) : address;

    private void OnBluetoothSettingsClick(object sender, RoutedEventArgs e) => HeadsetWidget.OpenSettings("ms-settings:bluetooth");

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = Task.Run(_service.Refresh);
}
