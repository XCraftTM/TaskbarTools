using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace TaskbarTools.App.Widgets.Battery;

/// <summary>Warning colors and cached brushes for battery levels (values of SystemFillColorCritical/Caution from WinUI).</summary>
internal static class BatteryColors
{
    public const int LowThreshold = 20;
    public const int CautionThreshold = 40;

    private static readonly SolidColorBrush CriticalLightBrush = new(Color.FromArgb(255, 0xC4, 0x2B, 0x1C));
    private static readonly SolidColorBrush CriticalDarkBrush = new(Color.FromArgb(255, 0xFF, 0x99, 0xA4));
    private static readonly SolidColorBrush CautionLightBrush = new(Color.FromArgb(255, 0x9D, 0x5D, 0x00));
    private static readonly SolidColorBrush CautionDarkBrush = new(Color.FromArgb(255, 0xFC, 0xE1, 0x00));
    private static readonly SolidColorBrush GrayBrush = new(Color.FromArgb(255, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush GreenDarkBrush = new(Color.FromArgb(255, 0x6C, 0xCB, 0x5F));
    private static readonly SolidColorBrush GreenLightBrush = new(Color.FromArgb(255, 0x0F, 0x7B, 0x0F));

    /// <summary>Warning brush, or null (= normal text color). Must be called on the UI thread.</summary>
    public static SolidColorBrush? BrushFor(int? percent, bool isActive, bool isDark)
    {
        if (!isActive || percent is null) return null;
        if (percent <= LowThreshold) return isDark ? CriticalDarkBrush : CriticalLightBrush;
        if (percent <= CautionThreshold) return isDark ? CautionDarkBrush : CautionLightBrush;
        return null;
    }

    public static SolidColorBrush Critical(bool isDark) => isDark ? CriticalDarkBrush : CriticalLightBrush;

    public static SolidColorBrush ConnectedStatus(bool isConnected, bool isDark) =>
        isConnected ? (isDark ? GreenDarkBrush : GreenLightBrush) : GrayBrush;
}
