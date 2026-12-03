using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class MeasurementGateTests
{
    private static ConversionSpeedMeasurement Measured(double timesRealTime, string hardware = "gpu-1")
        => new("h264_nvenc", VersionLabel.Mobile, timesRealTime, new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), hardware);

    [Fact]
    public void WithNoMeasurement_NothingAutomaticMayStart_AndThereAreNoSlots()
    {
        Assert.False(MeasurementGate.CanStartAutomatic(null));
        Assert.Equal(0, MeasurementGate.Slots(null, 0.5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AMeasurementWithoutARealSpeed_CountsAsNoMeasurement(double speed)
    {
        Assert.False(MeasurementGate.CanStartAutomatic(Measured(speed)));
        Assert.Equal(0, MeasurementGate.Slots(Measured(speed), 0.5));
    }

    [Fact]
    public void WithAMeasurement_AutomaticConversionMayStart()
    {
        Assert.True(MeasurementGate.CanStartAutomatic(Measured(3)));
    }

    [Theory]
    [InlineData(6.0, 0.5, 3)]
    [InlineData(6.0, 1.0, 6)]
    [InlineData(7.9, 0.5, 3)]
    [InlineData(1.0, 0.5, 1)]
    [InlineData(0.6, 0.5, 1)]
    [InlineData(10.0, 0.25, 2)]
    [InlineData(6.0, 2.0, 6)]
    public void Slots_AreTheShareOfTheMeasuredWholeSlots_NeverBelowOne(double speed, double share, int expected)
    {
        Assert.Equal(expected, MeasurementGate.Slots(Measured(speed), share));
    }

    [Fact]
    public void ASlotShareOfZero_GivesNoSlots()
    {
        Assert.Equal(0, MeasurementGate.Slots(Measured(6), 0));
    }

    [Fact]
    public void AChangeOfHardware_NeedsANewMeasurement()
    {
        Assert.False(MeasurementGate.NeedsMeasuring(Measured(3, "gpu-1"), "gpu-1"));
        Assert.True(MeasurementGate.NeedsMeasuring(Measured(3, "gpu-1"), "cpu-only"));
        Assert.True(MeasurementGate.NeedsMeasuring(null, "gpu-1"));
    }
}
