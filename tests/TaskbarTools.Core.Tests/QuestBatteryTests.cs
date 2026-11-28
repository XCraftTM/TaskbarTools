using TaskbarTools.Core.Quest;

namespace TaskbarTools.Core.Tests;

public class QuestBatteryTests
{
    /// <summary>Real output from a Quest 3 on a wall charger (2026-11-27).</summary>
    private const string ChargingSample = """
        Current Battery Service state:
          AC powered: true
          USB powered: false
          Wireless powered: false
          Dock powered: false
          Max charging current: 2000000
          Max charging voltage: 9000000
          Weak Charger: false
          Charge counter: 3061639
          status: 2
          health: 2
          present: true
          level: 66
          scale: 100
          voltage: 4289
          temperature: 270
          technology: Li-ion
        """;

    private const string DischargingSample = """
        Current Battery Service state:
          AC powered: false
          USB powered: false
          Wireless powered: false
          Max charging current: 0
          Max charging voltage: 0
          Charge counter: 2500000
          status: 3
          level: 54
          voltage: 3950
          temperature: 312
        """;

    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 21, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parse_ReadsAllFields()
    {
        var reading = BatteryReading.Parse(ChargingSample)!;

        Assert.Equal(66, reading.Level);
        Assert.True(reading.IsCharging);
        Assert.Equal(3_061_639, reading.ChargeCounterMicroAmpHours);
        Assert.Equal(2_000_000, reading.MaxChargingCurrentMicroAmps);
        Assert.Equal(9_000_000, reading.MaxChargingVoltageMicroVolts);
        Assert.Equal(4289, reading.BatteryVoltageMilliVolts); // not "Max charging voltage"
        Assert.Equal(27.0, reading.TemperatureCelsius);
        Assert.Equal("AC", reading.PowerSource);
    }

    [Fact]
    public void Parse_ReturnsNull_WithoutLevel() => Assert.Null(BatteryReading.Parse("error: device offline"));

    [Fact]
    public void FirstReading_UsesChargerEstimate_WithCcCvModel()
    {
        var estimate = new QuestChargeEstimator().Update(BatteryReading.Parse(ChargingSample)!, T0);

        // I_batt = 9 V × 2 A × 0.91 ÷ 4.289 V ≈ 3.819 A
        Assert.False(estimate.IsRateMeasured);
        Assert.Equal(3_819_072, estimate.ChargeRateMicroAmps!.Value, tolerance: 5);
        Assert.Equal(18.0, estimate.InputWatts!.Value, tolerance: 0.01);
        Assert.Equal(4638.8, estimate.FullCapacityMilliAmpHours!.Value, tolerance: 0.5);

        // up to 85 %: (0.85 × 4638.8 − 3061.6) mAh ÷ 3819 mA = 0.2308 h
        // CV part:    0.15 × 4638.8 mAh ÷ 1909.5 mA        = 0.3644 h  → total ≈ 35.7 min
        Assert.Equal(35.7, estimate.TimeToFull!.Value.TotalMinutes, tolerance: 0.2);
    }

    [Fact]
    public void ShortPollIntervals_StillProduceMeasurement()
    {
        // The Java tool replaced the reference value every 10 s and therefore never measured.
        var estimator = new QuestChargeEstimator();
        var baseReading = BatteryReading.Parse(ChargingSample)!;
        ChargeEstimate estimate = null!;

        for (var second = 0; second <= 60; second += 10)
        {
            var reading = baseReading with { ChargeCounterMicroAmpHours = baseReading.ChargeCounterMicroAmpHours + second * 1000L };
            estimate = estimator.Update(reading, T0.AddSeconds(second));
        }

        // 60,000 µAh in 60 s = 3,600,000 µA
        Assert.True(estimate.IsRateMeasured);
        Assert.Equal(3_600_000, estimate.ChargeRateMicroAmps!.Value, tolerance: 1);
    }

    [Fact]
    public void MeasuredRate_IsSmoothed()
    {
        var estimator = new QuestChargeEstimator();
        var reading = BatteryReading.Parse(ChargingSample)!;
        var counter = reading.ChargeCounterMicroAmpHours;

        estimator.Update(reading, T0);
        estimator.Update(reading with { ChargeCounterMicroAmpHours = counter + 60_000 }, T0.AddSeconds(60));   // 3.6 A
        var estimate = estimator.Update(reading with { ChargeCounterMicroAmpHours = counter + 90_000 }, T0.AddSeconds(120)); // 1.8 A

        // 0.65 × 3.6 A + 0.35 × 1.8 A = 2.97 A
        Assert.Equal(2_970_000, estimate.ChargeRateMicroAmps!.Value, tolerance: 1);
    }

    [Fact]
    public void AboveCvThreshold_UsesHalfRateOnly()
    {
        var reading = BatteryReading.Parse(ChargingSample)! with { Level = 90, ChargeCounterMicroAmpHours = 4_500_000 };
        var estimate = new QuestChargeEstimator().Update(reading, T0);

        var full = 4_500_000 / 0.90;
        var expectedHours = (full - 4_500_000) / (estimate.ChargeRateMicroAmps!.Value * 0.5);
        Assert.Equal(expectedHours * 60, estimate.TimeToFull!.Value.TotalMinutes, tolerance: 0.01);
    }

    [Fact]
    public void NotCharging_HasNoEta_AndResetsMeasurement()
    {
        var estimator = new QuestChargeEstimator();
        var charging = BatteryReading.Parse(ChargingSample)!;
        estimator.Update(charging, T0);
        estimator.Update(charging with { ChargeCounterMicroAmpHours = charging.ChargeCounterMicroAmpHours + 60_000 }, T0.AddSeconds(60));

        var estimate = estimator.Update(BatteryReading.Parse(DischargingSample)!, T0.AddSeconds(70));
        Assert.False(estimate.IsCharging);
        Assert.Null(estimate.TimeToFull);
        Assert.Null(estimate.InputWatts);
        Assert.Equal(54, estimate.Level);

        // After plugging in again, it estimates afresh instead of reusing the old measurement.
        var again = estimator.Update(charging, T0.AddSeconds(80));
        Assert.False(again.IsRateMeasured);
    }
}
