using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.Core.Bluetooth;

namespace TaskbarTools.App.Widgets.Headset;

public sealed partial class HeadsetCompactView : UserControl, IOrientationAware
{
    private const int LowThreshold = 20;
    private const int CautionThreshold = 40;

    private readonly BluetoothBatteryService _service;

    public HeadsetCompactView(BluetoothBatteryService service)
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

    private void ApplyState(HeadsetState state)
    {
        var percent = state.BatteryPercent;
        var percentText = percent is { } p ? $"{p} %" : "–";
        PercentText.Text = percentText;
        VerticalPercentText.Text = percent is { } vp ? $"{vp}" : "–";
        BatteryIcon.Glyph = BatteryGlyph(percent);

        // Getrennt: ausgegraut, Wert ist nur der zuletzt bekannte.
        Root.Opacity = state.IsConnected ? 1.0 : 0.45;

        var isDark = ActualTheme == ElementTheme.Dark;
        var brush = !state.IsConnected || percent is null ? null
            : percent <= LowThreshold ? new SolidColorBrush(isDark ? CriticalDark : CriticalLight)
            : percent <= CautionThreshold ? new SolidColorBrush(isDark ? CautionDark : CautionLight)
            : null;
        if (brush is null)
        {
            BatteryIcon.ClearValue(IconElement.ForegroundProperty);
            PercentText.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            BatteryIcon.Foreground = brush;
            PercentText.Foreground = brush;
        }

        var status = state.IsConnected ? $"Verbunden · Akku {percentText}" : $"Getrennt · zuletzt {percentText}";
        ToolTipService.SetToolTip(Root, state.HasDevice ? $"{state.Name}{Environment.NewLine}{status}" : "Kein Bluetooth-Kopfhörer gefunden");
    }

    /// <summary>Segoe-Fluent-Akku-Symbole: Battery0 (E850) … Battery9 (E859), Battery10 (E83F).</summary>
    private static string BatteryGlyph(int? percent)
    {
        if (percent is null) return "";
        var step = (int)Math.Round(Math.Clamp(percent.Value, 0, 100) / 10.0);
        return step >= 10 ? "" : ((char)(0xE850 + step)).ToString();
    }

    // Werte von SystemFillColorCritical/Caution aus WinUI, je Farbmodus.
    private static readonly Windows.UI.Color CriticalLight = Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
    private static readonly Windows.UI.Color CriticalDark = Windows.UI.Color.FromArgb(255, 0xFF, 0x99, 0xA4);
    private static readonly Windows.UI.Color CautionLight = Windows.UI.Color.FromArgb(255, 0x9D, 0x5D, 0x00);
    private static readonly Windows.UI.Color CautionDark = Windows.UI.Color.FromArgb(255, 0xFC, 0xE1, 0x00);
}
