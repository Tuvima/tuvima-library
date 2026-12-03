using MediaEngine.Application.LiveTv;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.Tests.LiveTv;

/// <summary>The tuner and stream count (spec live-tv-and-dvr D7, D12): refuses past the limit, in plain words, and counts recordings like viewers.</summary>
public sealed class LiveTvTunerLedgerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private static LiveTvSource Source(int streams, string kind = LiveTvSourceKinds.NetworkTuner, string name = "HDHomeRun") => new() { Id = Guid.NewGuid(), Name = name, Kind = kind, MaxStreams = streams };

    private static TunerUse Watching(LiveTvSource source, string person, string channel) =>
        new(Guid.NewGuid(), TunerUseKind.Live, source.Id, channel, null, Guid.NewGuid(), person, Now);

    private static TunerUse Recording(LiveTvSource source, string show, string channel) =>
        new(Guid.NewGuid(), TunerUseKind.Recording, source.Id, channel, show, Guid.NewGuid(), null, Now);

    [Fact]
    public void ABusyTunerBox_NamesWhatUsesEachTuner_AndEndsWithTheChoiceToStopOne()
    {
        var source = Source(2);
        var ledger = new LiveTvTunerLedger();
        Assert.True(ledger.TryReserve(source, Watching(source, "Alex", "KABC"), out _));
        Assert.True(ledger.TryReserve(source, Recording(source, "News at Ten", "KNBC"), out _));

        var refused = ledger.TryReserve(source, Watching(source, "Sam", "KCBS"), out var busy);

        Assert.False(refused);
        Assert.Equal("Both tuners on HDHomeRun are busy: Alex is watching KABC and News at Ten is recording on KNBC. Stop one to continue.", busy!.Message);
        Assert.Equal(2, busy.Limit);
        Assert.Equal(2, busy.InUse.Count);
    }

    [Fact]
    public void AnIptvSource_CountsARecordingLikeATuner_AgainstItsStreamsAtOnce()
    {
        var source = Source(1, LiveTvSourceKinds.Iptv, "Provider");
        var ledger = new LiveTvTunerLedger();
        Assert.True(ledger.TryReserve(source, Recording(source, "Match", "Sport"), out _));

        Assert.False(ledger.TryReserve(source, Watching(source, "Alex", "Sport"), out var busy));

        Assert.Equal("The one stream Provider allows is in use: Match is recording on Sport. Stop one to continue.", busy!.Message);
    }

    [Fact]
    public void AReleasedStream_IsFree_AgainAndReleasingTwiceIsHarmless()
    {
        var source = Source(1);
        var ledger = new LiveTvTunerLedger();
        var use = Watching(source, "Alex", "KABC");
        ledger.TryReserve(source, use, out _);

        Assert.True(ledger.Release(use.Id));
        Assert.False(ledger.Release(use.Id));

        Assert.True(ledger.TryReserve(source, Watching(source, "Sam", "KABC"), out _));
    }

    [Fact]
    public void ReservingTheSameUseTwice_IsOneUse_AndOneSourceNeverBlocksAnother()
    {
        var first = Source(1);
        var second = Source(1);
        var ledger = new LiveTvTunerLedger();
        var use = Recording(first, "Show", "KABC");

        Assert.True(ledger.TryReserve(first, use, out _));
        Assert.True(ledger.TryReserve(first, use, out _));
        Assert.True(ledger.TryReserve(second, Watching(second, "Alex", "KNBC"), out _));

        Assert.Single(ledger.InUse(first.Id));
    }
}
