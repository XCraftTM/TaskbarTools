using System.Globalization;
using System.Text.RegularExpressions;

namespace TaskbarTools.Core.Quest;

/// <summary>Werte aus <c>adb shell dumpsys battery</c>.</summary>
public sealed partial record BatteryReading
{
    /// <summary>Akkustand 0–100.</summary>
    public int Level { get; init; }

    /// <summary>"status: 2" = lädt.</summary>
    public bool IsCharging { get; init; }

    /// <summary>"Charge counter" in µAh (aktuelle Ladung), -1 wenn unbekannt.</summary>
    public long ChargeCounterMicroAmpHours { get; init; } = -1;

    /// <summary>"Max charging current" in µA (Eingangsstrom vom Netzteil), -1 wenn unbekannt.</summary>
    public long MaxChargingCurrentMicroAmps { get; init; } = -1;

    /// <summary>"Max charging voltage" in µV (Eingangsspannung), -1 wenn unbekannt.</summary>
    public long MaxChargingVoltageMicroVolts { get; init; } = -1;

    /// <summary>Akkuspannung in mV, -1 wenn unbekannt.</summary>
    public int BatteryVoltageMilliVolts { get; init; } = -1;

    /// <summary>Temperatur in °C, null wenn unbekannt.</summary>
    public double? TemperatureCelsius { get; init; }

    /// <summary>Welche Stromquelle angeschlossen ist ("AC", "USB", "Wireless"), leer wenn keine.</summary>
    public string PowerSource { get; init; } = string.Empty;

    /// <summary>Parst die Ausgabe von <c>dumpsys battery</c>. Null, wenn Level fehlt.</summary>
    public static BatteryReading? Parse(string raw)
    {
        var level = ReadLong(raw, "level");
        if (level is null or < 0 or > 100) return null;

        var temperature = ReadLong(raw, "temperature");
        var source = ReadBool(raw, "AC powered") ? "AC"
            : ReadBool(raw, "USB powered") ? "USB"
            : ReadBool(raw, "Wireless powered") ? "Wireless"
            : ReadBool(raw, "Dock powered") ? "Dock"
            : string.Empty;

        return new BatteryReading
        {
            Level = (int)level.Value,
            IsCharging = ReadLong(raw, "status") == 2,
            ChargeCounterMicroAmpHours = ReadLong(raw, "Charge counter") ?? -1,
            MaxChargingCurrentMicroAmps = ReadLong(raw, "Max charging current") ?? -1,
            MaxChargingVoltageMicroVolts = ReadLong(raw, "Max charging voltage") ?? -1,
            // Zeilenanfang verankern, damit "Max charging voltage" nicht als "voltage" erkannt wird.
            BatteryVoltageMilliVolts = (int)(ReadLong(raw, "voltage") ?? -1),
            TemperatureCelsius = temperature is { } t ? t / 10.0 : null,
            PowerSource = source,
        };
    }

    private static long? ReadLong(string raw, string key)
    {
        var match = Regex.Match(raw, $@"^\s*{Regex.Escape(key)}:\s*(-?\d+)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static bool ReadBool(string raw, string key)
    {
        var match = Regex.Match(raw, $@"^\s*{Regex.Escape(key)}:\s*(true|false)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return match.Success && match.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }
}
