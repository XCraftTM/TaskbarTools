namespace TaskbarTools.Core.Quest;

/// <summary>Result of an estimate.</summary>
public sealed record ChargeEstimate
{
    public int Level { get; init; }

    public bool IsCharging { get; init; }

    /// <summary>Charging current on the battery side in µA (≈ µAh/h), null while unknown.</summary>
    public double? ChargeRateMicroAmps { get; init; }

    /// <summary>Whether <see cref="ChargeRateMicroAmps"/> is measured (true) or estimated from the charger data (false).</summary>
    public bool IsRateMeasured { get; init; }

    /// <summary>Input power negotiated by the charger, in watts.</summary>
    public double? InputWatts { get; init; }

    /// <summary>Estimated time until full, null if not charging or unknown.</summary>
    public TimeSpan? TimeToFull { get; init; }

    /// <summary>Current charge in mAh.</summary>
    public double? ChargeMilliAmpHours { get; init; }

    /// <summary>Extrapolated full capacity in mAh.</summary>
    public double? FullCapacityMilliAmpHours { get; init; }
}

/// <summary>
/// Estimates the Quest's remaining charge time. Port of the logic from the earlier Java tool <c>ChargeTimer</c>:
/// <list type="bullet">
/// <item>Charge rate preferably measured from the change in "Charge counter" over time, exponentially smoothed (0.65 / 0.35).</item>
/// <item>Otherwise estimated: input power (Vin × Iin) × 91 % efficiency ÷ battery voltage.</item>
/// <item>CC/CV model: full rate up to 85 %, half rate for the last 15 %.</item>
/// </list>
/// Fix compared to the Java tool: there, the reference value was replaced on <i>every</i> poll (every 10 s),
/// so the minimum measurement window of ~30 s was never reached – it always fell back to the estimate. Here the
/// reference value is kept until enough time has passed.
/// </summary>
public sealed class QuestChargeEstimator
{
    public const double ChargerEfficiency = 0.91;
    public const double ConstantCurrentLimit = 0.85;
    public const double ConstantVoltageRateFactor = 0.50;
    public static readonly TimeSpan MinMeasurementWindow = TimeSpan.FromSeconds(60);
    private const double Smoothing = 0.65;

    private long _anchorCounter = -1;
    private DateTimeOffset _anchorTime;
    private double _smoothedRate = -1;

    public ChargeEstimate Update(BatteryReading reading, DateTimeOffset now)
    {
        var counter = reading.ChargeCounterMicroAmpHours;

        if (!reading.IsCharging || counter <= 0)
        {
            Reset();
            return BaseEstimate(reading);
        }

        // ── Measured rate ────────────────────────────────────────────────────
        var measured = false;
        if (_anchorCounter <= 0 || counter < _anchorCounter)
        {
            _anchorCounter = counter;
            _anchorTime = now;
        }
        else
        {
            var elapsed = now - _anchorTime;
            if (elapsed >= MinMeasurementWindow)
            {
                var delta = counter - _anchorCounter;
                if (delta > 0)
                {
                    var rate = delta / elapsed.TotalHours;
                    _smoothedRate = _smoothedRate < 0 ? rate : Smoothing * _smoothedRate + (1 - Smoothing) * rate;
                }
                _anchorCounter = counter;
                _anchorTime = now;
            }
        }

        double? chargeRate = null;
        if (_smoothedRate > 0)
        {
            chargeRate = _smoothedRate;
            measured = true;
        }
        else
        {
            chargeRate = EstimateRateFromCharger(reading);
        }

        var estimate = BaseEstimate(reading) with
        {
            ChargeRateMicroAmps = chargeRate,
            IsRateMeasured = measured,
        };

        if (chargeRate is not > 0 || estimate.FullCapacityMilliAmpHours is not { } fullMah) return estimate;

        var fullCapacity = fullMah * 1000.0; // µAh
        var rateValue = chargeRate.Value;
        double hours;
        if (reading.Level < ConstantCurrentLimit * 100)
        {
            var toCvStart = fullCapacity * ConstantCurrentLimit - counter;
            var cvPart = fullCapacity * (1 - ConstantCurrentLimit);
            hours = Math.Max(0, toCvStart) / rateValue + cvPart / (rateValue * ConstantVoltageRateFactor);
        }
        else
        {
            hours = Math.Max(0, fullCapacity - counter) / (rateValue * ConstantVoltageRateFactor);
        }

        return estimate with { TimeToFull = TimeSpan.FromHours(Math.Max(0, hours)) };
    }

    public void Reset()
    {
        _anchorCounter = -1;
        _anchorTime = default;
        _smoothedRate = -1;
    }

    /// <summary>
    /// "Max charging current" is the input current at the input voltage (e.g. 9 V / 2 A).
    /// The charge controller converts this to battery voltage at a higher current: I_batt = Vin × Iin × η ÷ V_batt.
    /// </summary>
    public static double? EstimateRateFromCharger(BatteryReading reading)
    {
        if (reading.MaxChargingCurrentMicroAmps <= 0) return null;
        if (reading.MaxChargingVoltageMicroVolts > 0 && reading.BatteryVoltageMilliVolts > 0)
        {
            var inputVolts = reading.MaxChargingVoltageMicroVolts / 1_000_000.0;
            var inputAmps = reading.MaxChargingCurrentMicroAmps / 1_000_000.0;
            var batteryVolts = reading.BatteryVoltageMilliVolts / 1_000.0;
            return inputVolts * inputAmps * ChargerEfficiency / batteryVolts * 1_000_000.0;
        }
        return reading.MaxChargingCurrentMicroAmps;
    }

    private static ChargeEstimate BaseEstimate(BatteryReading reading)
    {
        double? chargeMah = reading.ChargeCounterMicroAmpHours > 0 ? reading.ChargeCounterMicroAmpHours / 1000.0 : null;
        double? fullMah = chargeMah is { } c && reading.Level > 0 ? c / (reading.Level / 100.0) : null;
        double? inputWatts = reading.MaxChargingCurrentMicroAmps > 0 && reading.MaxChargingVoltageMicroVolts > 0
            ? reading.MaxChargingVoltageMicroVolts / 1_000_000.0 * (reading.MaxChargingCurrentMicroAmps / 1_000_000.0)
            : null;

        return new ChargeEstimate
        {
            Level = reading.Level,
            IsCharging = reading.IsCharging,
            ChargeMilliAmpHours = chargeMah,
            FullCapacityMilliAmpHours = fullMah,
            InputWatts = reading.IsCharging ? inputWatts : null,
        };
    }
}
