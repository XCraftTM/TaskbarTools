using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Widgets.Battery;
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
        SubText.Text = state.IsUnauthorized ? "Allow?"
            : state.Wireless == WirelessAdbStatus.Working ? "Wi-Fi …"
            : charging && battery!.Level >= 100 ? "full"
            : charging && battery!.TimeToFull is { } eta ? QuestFormat.Duration(eta)
            : charging ? "charging"
            : QuestFormat.Connection(state);

        var color = charging ? null : BatteryColors.For(percent, state.IsConnected, ActualTheme == ElementTheme.Dark);
        if (color is { } c) PercentText.Foreground = new SolidColorBrush(c);
        else PercentText.ClearValue(TextBlock.ForegroundProperty);

        ToolTipService.SetToolTip(Root, BuildTooltip(state));
    }

    private static string BuildTooltip(QuestState state)
    {
        if (state.IsUnauthorized) return $"{state.Model}: allow USB debugging in the headset";
        var lines = new List<string> { $"{state.Model} · {QuestFormat.Connection(state)}" };
        if (state.Battery is { } battery)
        {
            lines.Add(battery.IsCharging && battery.Level >= 100 ? "Battery 100 % · fully charged"
                : battery.IsCharging && battery.TimeToFull is { } eta
                ? $"Battery {battery.Level} % · full in ~{QuestFormat.Duration(eta)}"
                : $"Battery {battery.Level} %");
        }
        if (!string.IsNullOrEmpty(state.StatusMessage)) lines.Add(state.StatusMessage);
        return string.Join(Environment.NewLine, lines);
    }
}
