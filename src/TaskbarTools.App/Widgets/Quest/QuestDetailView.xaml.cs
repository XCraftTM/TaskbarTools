using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.Core.Quest;

namespace TaskbarTools.App.Widgets.Quest;

/// <summary>Left-click popup for the Quest: battery, remaining time, readings, connection, wireless ADB buttons.</summary>
public sealed partial class QuestDetailView : UserControl
{
    private readonly QuestService _service;
    private bool _isLoaded;

    public QuestDetailView(QuestService service)
    {
        _service = service;
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _service.StateChanged += OnServiceStateChanged;
        ActualThemeChanged += OnActualThemeChanged;
        ApplyState(_service.State);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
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
        if (!_isLoaded) return;
        var isDark = ActualTheme == ElementTheme.Dark;

        ModelText.Text = state.Model;
        ConnectionText.Text = state.ViaWireless && state.IpAddress is { } ip
            ? $"{QuestFormat.Connection(state)} · {ip}"
            : QuestFormat.Connection(state);
        StatusDot.Fill = BatteryColors.ConnectedStatus(state.IsConnected, isDark);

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

        var brush = charging ? null : BatteryColors.BrushFor(battery?.Level, state.IsConnected, isDark);
        if (brush is not null)
        {
            PercentText.Foreground = brush;
            BatteryBar.Foreground = brush;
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
        if (state.Wireless == WirelessAdbStatus.Ready && !state.IsUnauthorized) StatusText.Foreground = BatteryColors.ConnectedStatus(isConnected: true, isDark);
        else if (state.Wireless == WirelessAdbStatus.Failed || state.IsUnauthorized) StatusText.Foreground = BatteryColors.Critical(isDark);
        else StatusText.ClearValue(TextBlock.ForegroundProperty);

        EnableWirelessButton.IsEnabled = state.ViaUsb && !state.ViaWireless && state.Wireless != WirelessAdbStatus.Working;
        DisconnectButton.IsEnabled = state.ViaWireless;
    }

    private void OnEnableWirelessClick(object sender, RoutedEventArgs e) => _ = _service.EnableWirelessAsync();

    private void OnDisconnectClick(object sender, RoutedEventArgs e) => _ = _service.DisconnectWirelessAsync();
}
