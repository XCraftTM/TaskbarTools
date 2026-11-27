using System.Globalization;
using TaskbarTools.Core.Quest;

namespace TaskbarTools.App.Widgets.Quest;

/// <summary>Gemeinsame Texte für kompakte Ansicht, Details und Tooltip.</summary>
internal static class QuestFormat
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string Duration(TimeSpan time)
    {
        if (time.TotalMinutes < 1) return "< 1 min";
        var hours = (int)time.TotalHours;
        return hours > 0 ? $"{hours} h {time.Minutes:00} min" : $"{(int)Math.Ceiling(time.TotalMinutes)} min";
    }

    public static string Connection(QuestState state) => (state.ViaUsb, state.ViaWireless) switch
    {
        (true, true) => "USB + WLAN",
        (true, false) => "USB",
        (false, true) => "WLAN",
        _ => "Nicht verbunden",
    };

    public static string Number(double value, string format) => value.ToString(format, German);

    /// <summary>"18,0 W · 3819 mA (gemessen)"</summary>
    public static string Power(ChargeEstimate battery)
    {
        if (!battery.IsCharging) return "Entlädt";
        var parts = new List<string>();
        if (battery.InputWatts is { } watts) parts.Add($"{Number(watts, "0.0")} W");
        if (battery.ChargeRateMicroAmps is { } rate) parts.Add($"{Number(rate / 1000, "0")} mA");
        if (parts.Count == 0) return "Wird berechnet …";
        return $"{string.Join(" · ", parts)} ({(battery.IsRateMeasured ? "gemessen" : "geschätzt")})";
    }

    public static string Capacity(ChargeEstimate battery) =>
        battery.ChargeMilliAmpHours is { } now && battery.FullCapacityMilliAmpHours is { } full
            ? $"{Number(now, "0")} / {Number(full, "0")} mAh"
            : "–";
}
