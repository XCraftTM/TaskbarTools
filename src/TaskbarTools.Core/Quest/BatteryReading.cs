using System.Globalization;
using System.Text.RegularExpressions;

namespace TaskbarTools.Core.Quest;

/// <summary>Values from <c>adb shell dumpsys battery</c>.</summary>
public sealed partial record BatteryReading
{
    /// <summary>Battery level 0–100.</summary>
    public int Level { get; init; }

    /// <summary>"status: 2" = charging.</summary>
    public bool IsCharging { get; init; }

    /// <summary>"Charge counter" in µAh (current charge), -1 if unknown.</summary>
    public long ChargeCounterMicroAmpHours { get; init; } = -1;

    /// <summary>"Max charging current" in µA (input current from the charger), -1 if unknown.</summary>
    public long MaxChargingCurrentMicroAmps { get; init; } = -1;

    /// <summary>"Max charging voltage" in µV (input voltage), -1 if unknown.</summary>
    public long MaxChargingVoltageMicroVolts { get; init; } = -1;

    /// <summary>Battery voltage in mV, -1 if unknown.</summary>
    public int BatteryVoltageMilliVolts { get; init; } = -1;

    /// <summary>Temperature in °C, null if unknown.</summary>
    public double? TemperatureCelsius { get; init; }

    /// <summary>Connected power source ("AC", "USB", "Wireless"), empty if none.</summary>
    public string PowerSource { get; init; } = string.Empty;

    /// <summary>Parses the output of <c>dumpsys battery</c>. Null if the level is missing.</summary>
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
            // Anchored to the line start so "Max charging voltage" is not matched as "voltage".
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
