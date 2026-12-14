using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// What the conversion queue (and the status) need to know about the speed measurement (spec D1, A1): the current measurement per quality,
/// whether this computer needs measuring, and whether it is being checked right now.
/// </summary>
public interface IMeasurementReadiness
{
    /// <summary>True while a speed measurement is running ("Checking this computer").</summary>
    bool IsMeasuring { get; }

    /// <summary>The fingerprint a measurement taken now would carry: the encoder in use and the hardware it runs on.</summary>
    string CurrentFingerprint { get; }

    /// <summary>The current state, read from the stored measurements.</summary>
    Task<MeasurementReadinessSnapshot> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The measurements that belong to this computer as it is now (same encoder and hardware), per quality. A measurement taken on other hardware
/// is not listed: it no longer says how fast this computer converts.
/// </summary>
public sealed record MeasurementReadinessSnapshot(
    bool IsMeasuring,
    string HardwareFingerprint,
    ConversionSpeedMeasurement? Mobile,
    ConversionSpeedMeasurement? High)
{
    /// <summary>True when no usable measurement of Mobile or High exists for this computer as it is now.</summary>
    public bool NeedsMeasuring =>
        MeasurementGate.NeedsMeasuring(Mobile, HardwareFingerprint) || MeasurementGate.NeedsMeasuring(High, HardwareFingerprint);

    /// <summary>True when automatic (background) conversion may start: Mobile is made first and needs its own measurement (spec A1).</summary>
    public bool CanStartAutomatic => MeasurementGate.CanStartAutomatic(Mobile);

    public ConversionSpeedMeasurement? For(VersionLabel quality) => quality == VersionLabel.High ? High : Mobile;

    /// <summary>
    /// How many conversions of this quality background work may run together: from the measured speed and the share setting, never from core
    /// counts. Zero without a measurement.
    /// </summary>
    public int SlotsFor(VersionLabel quality, double shareSetting) => MeasurementGate.Slots(For(quality), shareSetting);

    /// <summary>The newest stored measurement per quality that matches <paramref name="fingerprint"/>. <paramref name="rows"/> are newest first.</summary>
    public static MeasurementReadinessSnapshot From(IReadOnlyList<ConversionSpeedMeasurementRow> rows, string fingerprint, bool isMeasuring)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new MeasurementReadinessSnapshot(isMeasuring, fingerprint, Latest(rows, fingerprint, MediaVersionLabels.Mobile, VersionLabel.Mobile),
            Latest(rows, fingerprint, MediaVersionLabels.High, VersionLabel.High));
    }

    private static ConversionSpeedMeasurement? Latest(
        IReadOnlyList<ConversionSpeedMeasurementRow> rows, string fingerprint, string quality, VersionLabel label)
    {
        var row = rows.FirstOrDefault(candidate => candidate.Quality == quality
            && string.Equals(candidate.HardwareFingerprint, fingerprint, StringComparison.Ordinal));
        return row is null ? null : new ConversionSpeedMeasurement(row.Encoder, label, row.TimesRealTime, row.MeasuredAt, row.HardwareFingerprint);
    }
}
