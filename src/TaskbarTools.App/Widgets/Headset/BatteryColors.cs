using Windows.UI;

namespace TaskbarTools.App.Widgets.Headset;

/// <summary>Warnfarben für Akkustände (Werte von SystemFillColorCritical/Caution aus WinUI).</summary>
internal static class BatteryColors
{
    public const int LowThreshold = 20;
    public const int CautionThreshold = 40;

    private static readonly Color CriticalLight = Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
    private static readonly Color CriticalDark = Color.FromArgb(255, 0xFF, 0x99, 0xA4);
    private static readonly Color CautionLight = Color.FromArgb(255, 0x9D, 0x5D, 0x00);
    private static readonly Color CautionDark = Color.FromArgb(255, 0xFC, 0xE1, 0x00);

    /// <summary>Warnfarbe oder null (= normale Textfarbe).</summary>
    public static Color? For(int? percent, bool isActive, bool isDark)
    {
        if (!isActive || percent is null) return null;
        if (percent <= LowThreshold) return isDark ? CriticalDark : CriticalLight;
        if (percent <= CautionThreshold) return isDark ? CautionDark : CautionLight;
        return null;
    }
}
