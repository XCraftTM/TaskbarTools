using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.Core.Quest;
using Windows.UI;

namespace TaskbarTools.App.Widgets.Quest;

/// <summary>Left-click popup for the Quest: battery, remaining time, readings, connection, wireless ADB buttons.</summary>
public sealed partial class QuestDetailView : UserControl
{
    private static readonly Color Gray = Color.FromArgb(255, 0x80, 0x80, 0x80);
    private static readonly Color GreenDark = Color.FromArgb(255, 0x6C, 0xCB, 0x5F);
    private static readonly Color GreenLight = Color.FromArgb(255, 0x0F, 0x7B, 0x0F);

    private readonly QuestService _service;

    public QuestDetailView(QuestService service)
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

    private void ApplyState(QuestState state)
    {
        var isDark = ActualTheme == ElementTheme.Dark;

        ModelText.Text = state.Model;
        ConnectionText.Text = state.ViaWireless && state.IpAddress is { } ip
            ? $"{QuestFormat.Connection(state)} · {ip}"
            : QuestFormat.Connection(state);
        StatusDot.Fill = new SolidColorBrush(state.IsConnected ? (isDark ? GreenDark : GreenLight) : Gray);

        var battery = state.Battery;
        PercentText.Text = battery is null ? "…" : $"{battery.Level} %";
        BatteryBar.Value = battery?.Level ?? 0;

        var charging = battery?.IsCharging == true;
        ChargingIcon.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
        EtaText.Text = battery is null ? string.Empty
            : !charging ? "not charging"
            : battery.Level >= 100 ? "fully charged"
            : battery.TimeToFull is { } eta ? $"full in ~{QuestFormat.Duration(eta)} (around {DateTime.Now.Add(eta):HH:mm})"
            : "Calculating remaining time …";

        var color = charging ? null : BatteryColors.For(battery?.Level, state.IsConnected, isDark);
        if (color is { } c)
        {
            PercentText.Foreground = new SolidColorBrush(c);
            BatteryBar.Foreground = new SolidColorBrush(c);
        }
        else
        {
            PercentText.ClearValue(TextBlock.ForegroundProperty);
            BatteryBar.ClearValue(ProgressBar.ForegroundProperty);
        }

        PowerText.Text = battery is null ? "–" : QuestFormat.Power(battery);
        CapacityText.Text = battery is null ? "–" : QuestFormat.Capacity(battery);
        TemperatureText.Text = state.TemperatureCelsius is { } t ? $"{QuestFormat.Number(t, "0.0")} °C" : "–";
        UpdatedText.Text = state.UpdatedAt is { } updated ? updated.LocalDateTime.ToString("HH:mm:ss") : "–";

        StatusText.Text = state.IsUnauthorized ? "Please allow USB debugging in the headset (\"Always allow\")." : state.StatusMessage;
        if (state.Wireless == WirelessAdbStatus.Ready && !state.IsUnauthorized) StatusText.Foreground = new SolidColorBrush(isDark ? GreenDark : GreenLight);
        else if (state.Wireless == WirelessAdbStatus.Failed || state.IsUnauthorized) StatusText.Foreground = new SolidColorBrush(BatteryColors.For(0, true, isDark)!.Value);
        else StatusText.ClearValue(TextBlock.ForegroundProperty);

        EnableWirelessButton.IsEnabled = state.ViaUsb && !state.ViaWireless && state.Wireless != WirelessAdbStatus.Working;
        DisconnectButton.IsEnabled = state.ViaWireless;
    }

    private void OnEnableWirelessClick(object sender, RoutedEventArgs e) => _ = _service.EnableWirelessAsync();

    private void OnDisconnectClick(object sender, RoutedEventArgs e) => _ = _service.DisconnectWirelessAsync();
}
