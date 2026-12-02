namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>The two kinds of extra copy Library makes beside a film (spec D14, D15). The words are fixed.</summary>
public enum VersionLabel
{
    Mobile,
    High,
}

/// <summary>
/// One speed measurement (spec D1, WP1): how many times faster than the film's running time one conversion ran on the encoder
/// Library would use, for one quality, with the date and a fingerprint of the hardware it ran on.
/// </summary>
public sealed record ConversionSpeedMeasurement(
    string Encoder,
    VersionLabel Quality,
    double TimesRealTime,
    DateTimeOffset MeasuredAt,
    string HardwareFingerprint)
{
    /// <summary>True when the speed is a real, positive number (an unusable result counts as no measurement).</summary>
    public bool IsUsable => double.IsFinite(TimesRealTime) && TimesRealTime > 0;
}

/// <summary>
/// "Measure first, never guess" (spec D1, A1): no automatic conversion starts without a usable measurement, and the number of
/// conversions run together comes from it, never from core counts.
/// </summary>
public static class MeasurementGate
{
    /// <summary>True when automatic (background) conversion may start at all.</summary>
    public static bool CanStartAutomatic(ConversionSpeedMeasurement? measurement) => measurement is { IsUsable: true };

    /// <summary>True when there is no usable measurement for this computer, or the hardware changed since it was taken.</summary>
    public static bool NeedsMeasuring(ConversionSpeedMeasurement? measurement, string currentHardwareFingerprint)
        => measurement is not { IsUsable: true }
           || !string.Equals(measurement.HardwareFingerprint, currentHardwareFingerprint, StringComparison.Ordinal);

    /// <summary>
    /// The conversions this computer can carry at once: the whole-number part of the measured speed (a computer that converts at
    /// 6 times real time carries six real-time conversions), at least one for any usable measurement, none without one.
    /// </summary>
    public static int TotalSlots(ConversionSpeedMeasurement? measurement)
    {
        if (measurement is not { IsUsable: true })
        {
            return 0;
        }
        var whole = measurement.TimesRealTime >= int.MaxValue ? int.MaxValue : (int)Math.Floor(measurement.TimesRealTime);
        return Math.Max(1, whole);
    }

    /// <summary>
    /// How many conversions background work may run together: the share setting (0 to 1, default half) of the measured slots,
    /// rounded down but never below one while there is a measurement and a share above zero; zero without a measurement.
    /// </summary>
    public static int Slots(ConversionSpeedMeasurement? measurement, double shareSetting)
    {
        var total = TotalSlots(measurement);
        if (total == 0 || double.IsNaN(shareSetting) || shareSetting <= 0)
        {
            return 0;
        }
        var share = Math.Min(shareSetting, 1.0);
        return Math.Max(1, (int)Math.Floor(total * share));
    }
}
