namespace TaskbarTools.Core.Quest;

/// <summary>Ergebnis einer Schätzung.</summary>
public sealed record ChargeEstimate
{
    public int Level { get; init; }

    public bool IsCharging { get; init; }

    /// <summary>Ladestrom auf Akkuseite in µA (≈ µAh/h), null solange unbekannt.</summary>
    public double? ChargeRateMicroAmps { get; init; }

    /// <summary>Ob <see cref="ChargeRateMicroAmps"/> gemessen (true) oder aus den Netzteildaten geschätzt ist (false).</summary>
    public bool IsRateMeasured { get; init; }

    /// <summary>Vom Netzteil ausgehandelte Eingangsleistung in Watt.</summary>
    public double? InputWatts { get; init; }

    /// <summary>Geschätzte Restzeit bis voll, null wenn nicht ladend oder unbekannt.</summary>
    public TimeSpan? TimeToFull { get; init; }

    /// <summary>Aktuelle Ladung in mAh.</summary>
    public double? ChargeMilliAmpHours { get; init; }

    /// <summary>Hochgerechnete Gesamtkapazität in mAh.</summary>
    public double? FullCapacityMilliAmpHours { get; init; }
}

/// <summary>
/// Schätzt die Restladezeit der Quest. Port der Logik aus dem früheren Java-Tool <c>ChargeTimer</c>:
/// <list type="bullet">
/// <item>Laderate bevorzugt gemessen aus der Änderung des "Charge counter" über die Zeit, exponentiell geglättet (0,65 / 0,35).</item>
/// <item>Sonst geschätzt: Eingangsleistung (Vin × Iin) × 91 % Wirkungsgrad ÷ Akkuspannung.</item>
/// <item>CC/CV-Modell: bis 85 % volle Rate, die letzten 15 % mit halber Rate.</item>
/// </list>
/// Korrektur gegenüber dem Java-Tool: Dort wurde der Vergleichswert bei <i>jeder</i> Abfrage (alle 10 s) ersetzt,
/// die Mindest-Messdauer von ~30 s also nie erreicht – es wurde immer nur geschätzt. Hier bleibt der
/// Vergleichswert stehen, bis genug Zeit vergangen ist.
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

        // ── Gemessene Rate ───────────────────────────────────────────────────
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
    /// "Max charging current" ist der Eingangsstrom bei Eingangsspannung (z. B. 9 V / 2 A).
    /// Der Laderegler setzt das auf Akkuspannung mit höherem Strom um: I_akku = Vin × Iin × η ÷ V_akku.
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
