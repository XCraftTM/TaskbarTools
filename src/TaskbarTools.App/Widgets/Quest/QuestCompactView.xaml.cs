using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Widgets.Headset;
using TaskbarTools.Core.Quest;

namespace TaskbarTools.App.Widgets.Quest;

public sealed partial class QuestCompactView : UserControl, IOrientationAware
{
    private readonly QuestService _service;

    public QuestCompactView(QuestService service)
    {
        _service = service;
        InitializeComponent();
    }

    public void ApplyOrientation(bool isVertical)
    {
        HorizontalLayout.Visibility = isVertical ? Visibility.Collapsed : Visibility.Visible;
        VerticalPercentText.Visibility = isVertical ? Visibility.Visible : Visibility.Collapsed;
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
        var battery = state.Battery;
        var percent = battery?.Level;

        PercentText.Text = percent is { } p ? $"{p} %" : "…";
        VerticalPercentText.Text = percent is { } vp ? $"{vp}" : "…";

        var charging = battery?.IsCharging == true;
        ChargingIcon.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
        SubText.Text = state.IsUnauthorized ? "Erlauben?"
            : state.Wireless == WirelessAdbStatus.Working ? "WLAN …"
            : charging && battery!.Level >= 100 ? "voll"
            : charging && battery!.TimeToFull is { } eta ? QuestFormat.Duration(eta)
            : charging ? "lädt"
            : QuestFormat.Connection(state);

        var color = charging ? null : BatteryColors.For(percent, state.IsConnected, ActualTheme == ElementTheme.Dark);
        if (color is { } c) PercentText.Foreground = new SolidColorBrush(c);
        else PercentText.ClearValue(TextBlock.ForegroundProperty);

        ToolTipService.SetToolTip(Root, BuildTooltip(state));
    }

    private static string BuildTooltip(QuestState state)
    {
        if (state.IsUnauthorized) return $"{state.Model}: USB-Debugging in der Brille erlauben";
        var lines = new List<string> { $"{state.Model} · {QuestFormat.Connection(state)}" };
        if (state.Battery is { } battery)
        {
            lines.Add(battery.IsCharging && battery.Level >= 100 ? "Akku 100 % · voll geladen"
                : battery.IsCharging && battery.TimeToFull is { } eta
                ? $"Akku {battery.Level} % · voll in ~{QuestFormat.Duration(eta)}"
                : $"Akku {battery.Level} %");
        }
        if (!string.IsNullOrEmpty(state.StatusMessage)) lines.Add(state.StatusMessage);
        return string.Join(Environment.NewLine, lines);
    }
}
