using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// What a film's versions say about themselves to any signed-in viewer (the apps read this, not only the Dashboard): one queue-state word and the time
/// left for each version that is not finished. A film of two hours measured at 4 times real time takes 30 minutes.
/// </summary>
public sealed class MobileVersionQueueStateTests : IDisposable
{
    private readonly ExtrasWorld _world = new();

    public void Dispose() => _world.Dispose();

    private async Task<FilmVersionDto> VersionOfAsync(Guid workId, string label) =>
        (await _world.Status().GetFilmVersionsAsync(workId, CancellationToken.None)).Value!.Versions.Single(version => version.Label == label);

    [Fact]
    public async Task AWaitingVersionOnAComputerThatIsNotMeasuredYet_SaysCheckingComputer_WithNoTimeEstimate()
    {
        var film = _world.SeedFilm();
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var version = await VersionOfAsync(film.WorkId, "mobile");

        Assert.Equal((MobileVersionWire.QueueCheckingComputer, null), (version.QueueState, version.EstimateMinutes));
    }

    [Fact]
    public async Task AWaitingVersion_SaysQueuedForTonight_AndHowLongItWillTakeAtTheMeasuredSpeed()
    {
        var film = _world.SeedFilm(durationSeconds: 7200);
        _world.Measured(timesRealTime: 4);
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var version = await VersionOfAsync(film.WorkId, "mobile");

        Assert.Equal((MobileVersionWire.QueueQueuedForTonight, 30), (version.QueueState, version.EstimateMinutes));
    }

    [Fact]
    public async Task AVersionBeingMade_SaysPreparing_WithTheTimeLeftOfTheFilm()
    {
        var film = _world.SeedFilm(durationSeconds: 7200);
        _world.Measured(timesRealTime: 4);
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Preparing) with { ProgressPct = 50 });

        var version = await VersionOfAsync(film.WorkId, "mobile");

        Assert.Equal((MobileVersionWire.QueuePreparing, 50, 15), (version.QueueState, version.ProgressPct, version.EstimateMinutes));
    }

    [Fact]
    public async Task WhilePaused_AWaitingVersionSaysPaused()
    {
        var film = _world.SeedFilm();
        _world.Measured();
        await _world.Store.SaveAsync(new MobileVersionSettings { PausedUntil = MobileVersionSettings.PausedUntilResumed }, CancellationToken.None);
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        Assert.Equal(MobileVersionWire.QueuePaused, (await VersionOfAsync(film.WorkId, "mobile")).QueueState);
    }

    [Fact]
    public async Task WhenTheStorageLimitIsFull_AWaitingVersionSaysNotEnoughSpace()
    {
        _world.LimitGb(1);
        _world.Measured();
        var full = _world.SeedFilm("Fills the storage");
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(full.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 1100L * 1024 * 1024 });
        var film = _world.SeedFilm("Has to wait");
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        Assert.Equal(MobileVersionWire.QueueNotEnoughSpace, (await VersionOfAsync(film.WorkId, "mobile")).QueueState);
    }

    [Fact]
    public async Task AVersionThatFailedOnceAndWillBeTriedAgain_SaysTryingAgain()
    {
        var film = _world.SeedFilm();
        _world.Measured();
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting) with { RetryCount = 1, LastError = "The copy could not be made." });

        Assert.Equal(MobileVersionWire.QueueTryingAgain, (await VersionOfAsync(film.WorkId, "mobile")).QueueState);
    }

    [Fact]
    public async Task AFilmInAReadOnlyFolder_SaysReadOnlyFolder_ForItsWaitingVersion()
    {
        var film = _world.SeedFilm(managed: false);
        _world.Measured();
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var versions = (await _world.Status().GetFilmVersionsAsync(film.WorkId, CancellationToken.None)).Value!;

        Assert.NotNull(versions.ReadOnlyReason);
        Assert.Equal(MobileVersionWire.QueueReadOnlyFolder, versions.Versions.Single().QueueState);
    }

    [Fact]
    public async Task AReadyVersion_SaysReady_WithItsSize_AndNoTimeLeft_WhileAFailedOrRemovedOneHasNoQueueState()
    {
        var film = _world.SeedFilm();
        _world.Measured();
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 123456, ProgressPct = 100 });
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Failed) with { LastError = "Nope." });

        var ready = await VersionOfAsync(film.WorkId, "mobile");
        var failed = await VersionOfAsync(film.WorkId, "high");

        Assert.Equal((MobileVersionWire.QueueReady, 123456L, null), (ready.QueueState, ready.SizeBytes, ready.EstimateMinutes));
        Assert.Equal((null, null), (failed.QueueState, failed.EstimateMinutes));
    }
}
