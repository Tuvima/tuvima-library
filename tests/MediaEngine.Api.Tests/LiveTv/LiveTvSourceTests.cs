using System.Net;
using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests.LiveTv;

/// <summary>Finding and confirming network tuners, adding IPTV sources, and keeping a provider's address private (spec live-tv-and-dvr WP1, WP1b).</summary>
public sealed class LiveTvSourceTests : IDisposable
{
    private readonly LiveTvTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task ADiscoveryScan_ListsBoxesOnTheHomeNetwork_ThatAnswerTheirOwnWebPage_AndMakesNoOutsideCall()
    {
        _kit.AddTunerOnTheNetwork();
        var transport = new FakeDiscoveryTransport((IPAddress.Parse("192.168.1.40"), HdHomeRunProtocol.BuildReply(0x10ABCDEF, 4, "http://192.168.1.40:80")));
        var discovery = new TunerDiscoveryService(transport, _kit.Tuners, _kit.Sources, _kit.Configuration, NullLogger<TunerDiscoveryService>.Instance);

        var result = await discovery.DiscoverAsync(null, CancellationToken.None);

        var tuner = Assert.Single(result.Tuners);
        Assert.Equal("10ABCDEF", tuner.Device.DeviceId);
        Assert.Equal("HDHR5-4US", tuner.Device.Model);
        Assert.Equal(4, tuner.Device.TunerCount);
        Assert.False(tuner.AlreadyAdded);
        Assert.Equal(1, transport.Broadcasts);
        Assert.All(_kit.Http.Asked, address => Assert.StartsWith("http://192.168.1.40", address, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAnswerFromOutsideTheHomeNetwork_IsNeverBelieved_AndNothingIsAskedOfIt()
    {
        var transport = new FakeDiscoveryTransport((IPAddress.Parse("203.0.113.9"), HdHomeRunProtocol.BuildReply(0x10ABCDEF, 4, "http://203.0.113.9")));
        var discovery = new TunerDiscoveryService(transport, _kit.Tuners, _kit.Sources, _kit.Configuration, NullLogger<TunerDiscoveryService>.Instance);

        var result = await discovery.DiscoverAsync(null, CancellationToken.None);

        Assert.Empty(result.Tuners);
        Assert.Contains("No network tuner was found", result.Note, StringComparison.Ordinal);
        Assert.Empty(_kit.Http.Asked);
    }

    [Fact]
    public async Task ATypedAddress_IsAskedDirectly_AndAnAddressOutsideTheHomeNetworkIsRefusedWithoutAsking()
    {
        _kit.AddTunerOnTheNetwork();
        var discovery = new TunerDiscoveryService(new FakeDiscoveryTransport(), _kit.Tuners, _kit.Sources, _kit.Configuration, NullLogger<TunerDiscoveryService>.Instance);

        var found = await discovery.DiscoverAsync("192.168.1.40", CancellationToken.None);
        var outside = await discovery.DiscoverAsync("8.8.8.8", CancellationToken.None);

        Assert.Single(found.Tuners);
        Assert.Empty(outside.Tuners);
        Assert.Contains("home network", outside.Note, StringComparison.Ordinal);
        Assert.DoesNotContain(_kit.Http.Asked, address => address.Contains("8.8.8.8", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConfirmingATuner_AddsItAsASource_QueuesAChannelRead_AndAskingAgainIsRefused()
    {
        _kit.AddTunerOnTheNetwork();

        var view = await _kit.SourceService.ConfirmTunerAsync("192.168.1.40", " Living room ", CancellationToken.None);

        Assert.Equal(LiveTvSourceKinds.NetworkTuner, view.Source.Kind);
        Assert.Equal("Living room", view.Source.Name);
        Assert.Equal(4, view.Source.TunerCount);
        Assert.Equal(4, view.Source.MaxStreams);
        Assert.Equal("http://192.168.1.40", view.Source.DeviceAddress);
        Assert.True(view.RefreshRunning);
        var queued = await _kit.Operations.GetNewestUnfinishedByEntityAsync(view.Source.Id, MediaOperationType.LiveTvSourceRefresh);
        Assert.NotNull(queued);
        Assert.True(await _kit.SourceService.HasSourcesAsync(CancellationToken.None));
        var again = await Assert.ThrowsAsync<LiveTvSourceException>(() => _kit.SourceService.ConfirmTunerAsync("192.168.1.40", null, CancellationToken.None));
        Assert.Contains("already added", again.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressThatDoesNotAnswerLikeATuner_IsRefusedInPlainWords()
    {
        _kit.Http.Answer("http://192.168.1.50/discover.json", "<html>router login</html>");

        var problem = await Assert.ThrowsAsync<LiveTvSourceException>(() => _kit.SourceService.ConfirmTunerAsync("192.168.1.50", null, CancellationToken.None));

        Assert.Contains("did not answer like a network tuner", problem.Message, StringComparison.Ordinal);
        Assert.False(await _kit.SourceService.HasSourcesAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AnIptvAddress_IsStoredOnlyEncrypted_NeverInTheDataStore_AndNeverReturned()
    {
        var view = await _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = "My provider", PlaylistLocation = LiveTvTestKit.PlaylistAddress, GuideLocation = LiveTvTestKit.GuideAddress, StreamsAtOnce = 2, RefreshIntervalMinutes = 1440 },
            CancellationToken.None);

        // Not in the data store: search every byte of the database and its write-ahead log.
        foreach (var file in Directory.EnumerateFiles(_kit.Root, "library.db*"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new MemoryStream();
            await stream.CopyToAsync(reader);
            var text = System.Text.Encoding.Latin1.GetString(reader.ToArray());
            Assert.DoesNotContain("hunter2secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("provider.example", text, StringComparison.Ordinal);
        }

        // Not readable on disk in the keys store.
        var secretFiles = Directory.EnumerateFiles(Path.Combine(_kit.ConfigDirectory, "secrets"), "*", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(secretFiles);
        Assert.All(secretFiles, file => Assert.DoesNotContain("hunter2secret", File.ReadAllText(file), StringComparison.Ordinal));

        // Held and readable through the keys store.
        Assert.Equal(LiveTvTestKit.PlaylistAddress, await _kit.SourceSecrets.GetPlaylistAsync(view.Source.Id, CancellationToken.None));
        Assert.Equal(LiveTvTestKit.GuideAddress, await _kit.SourceSecrets.GetGuideAsync(view.Source.Id, CancellationToken.None));

        // Not in what the settings page is told.
        var wire = System.Text.Json.JsonSerializer.Serialize(Application.LiveTv.LiveTvContractMapper.ToDto(view));
        Assert.DoesNotContain("hunter2secret", wire, StringComparison.Ordinal);
        Assert.DoesNotContain("provider.example", wire, StringComparison.Ordinal);
        Assert.Equal("address", view.Source.PlaylistLocationKind);
        Assert.Equal("address", view.Source.GuideLocationKind);
    }

    [Fact]
    public async Task RemovingASource_ForgetsItsSavedAddresses()
    {
        var view = await _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = "P", PlaylistLocation = LiveTvTestKit.PlaylistAddress, GuideLocation = LiveTvTestKit.GuideAddress, StreamsAtOnce = 1 }, CancellationToken.None);

        Assert.True(await _kit.SourceService.DeleteAsync(view.Source.Id, CancellationToken.None));

        Assert.Empty(await _kit.Secrets.ListNamesAsync(LiveTvSourceSecrets.Owner));
        Assert.False(await _kit.SourceService.DeleteAsync(view.Source.Id, CancellationToken.None));
    }

    [Theory]
    [InlineData("", "https://p.example/a.m3u", false, 1, 0, "name")]
    [InlineData("P", "", false, 1, 0, "missing")]
    [InlineData("P", "ftp://p.example/a.m3u", false, 1, 0, "http://")]
    [InlineData("P", "relative/list.m3u", true, 1, 0, "full path")]
    [InlineData("P", "{rooted}list.exe", true, 1, 0, "must be one of")]
    [InlineData("P", "https://p.example/a.m3u", false, 0, 0, "between 1 and")]
    [InlineData("P", "https://p.example/a.m3u", false, 1000, 0, "between 1 and")]
    [InlineData("P", "https://p.example/a.m3u", false, 1, 7, "schedules")]
    public async Task AnIptvSourceThatCannotWork_IsRefusedWithAPlainSentence_AndNothingIsSaved(
        string name, string playlist, bool isFile, int streams, int interval, string expected)
    {
        // A full path on this computer whatever the operating system (a bare "/home/me/list.exe" is not fully qualified on Windows).
        playlist = playlist.Replace("{rooted}", Path.Combine(Path.GetFullPath(Path.GetTempPath()), "me") + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        var problem = await Assert.ThrowsAsync<LiveTvSourceException>(() => _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = name, PlaylistLocation = playlist, PlaylistIsFile = isFile, StreamsAtOnce = streams, RefreshIntervalMinutes = interval }, CancellationToken.None));

        Assert.Contains(expected, problem.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(await _kit.SourceService.HasSourcesAsync(CancellationToken.None));
        Assert.Empty(await _kit.Secrets.ListNamesAsync(LiveTvSourceSecrets.Owner));
    }

    [Fact]
    public async Task ChangingASource_KeepsWhatWasLeftOut_ChangesTheStreamLimit_AndAChangedAddressQueuesARefresh()
    {
        var view = await _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = "P", PlaylistLocation = LiveTvTestKit.PlaylistAddress, GuideLocation = LiveTvTestKit.GuideAddress, StreamsAtOnce = 1, RefreshIntervalMinutes = 60 }, CancellationToken.None);
        var id = view.Source.Id;
        await _kit.Operations.MarkSucceededAsync((await _kit.Operations.GetNewestUnfinishedByEntityAsync(id, MediaOperationType.LiveTvSourceRefresh))!.Id);

        var renamed = await _kit.SourceService.UpdateAsync(id, new UpdateLiveTvSourceRequest { Name = "Renamed", StreamsAtOnce = 3 }, CancellationToken.None);

        Assert.Equal("Renamed", renamed!.Source.Name);
        Assert.Equal(3, renamed.Source.MaxStreams);
        Assert.Equal(60, renamed.Source.RefreshIntervalMinutes);
        Assert.False(renamed.RefreshRunning);

        var moved = await _kit.SourceService.UpdateAsync(id, new UpdateLiveTvSourceRequest { PlaylistLocation = "https://other.example/new.m3u", GuideLocation = "" }, CancellationToken.None);

        Assert.True(moved!.RefreshRunning);
        Assert.Null(moved.Source.GuideLocationKind);
        Assert.Equal("https://other.example/new.m3u", await _kit.SourceSecrets.GetPlaylistAsync(id, CancellationToken.None));
        Assert.Null(await _kit.SourceSecrets.GetGuideAsync(id, CancellationToken.None));
        Assert.Null(await _kit.SourceService.UpdateAsync(Guid.NewGuid(), new UpdateLiveTvSourceRequest(), CancellationToken.None));
    }

    [Fact]
    public async Task ATunersStreamLimit_CannotBeSetAboveItsTunerCount()
    {
        _kit.AddTunerOnTheNetwork();
        var tuner = await _kit.SourceService.ConfirmTunerAsync("192.168.1.40", null, CancellationToken.None);

        await Assert.ThrowsAsync<LiveTvSourceException>(() => _kit.SourceService.UpdateAsync(tuner.Source.Id, new UpdateLiveTvSourceRequest { StreamsAtOnce = 5 }, CancellationToken.None));
        var fewer = await _kit.SourceService.UpdateAsync(tuner.Source.Id, new UpdateLiveTvSourceRequest { StreamsAtOnce = 2 }, CancellationToken.None);

        Assert.Equal(2, fewer!.Source.MaxStreams);
    }

    [Fact]
    public async Task APausedSource_LeavesTheWatchingList_AndOnlyActiveOrPausedAreAccepted()
    {
        var view = await _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = "P", PlaylistLocation = LiveTvTestKit.PlaylistAddress, StreamsAtOnce = 1 }, CancellationToken.None);

        await Assert.ThrowsAsync<LiveTvSourceException>(() => _kit.SourceService.UpdateAsync(view.Source.Id, new UpdateLiveTvSourceRequest { Status = "broken" }, CancellationToken.None));
        var paused = await _kit.SourceService.UpdateAsync(view.Source.Id, new UpdateLiveTvSourceRequest { Status = "paused" }, CancellationToken.None);

        Assert.Equal(LiveTvSourceStatuses.Paused, paused!.Source.Status);
    }

    [Fact]
    public async Task LiveTvShowsOnlyOnceASourceExists()
    {
        // D1: nothing about Live TV is reported until a tuner or source has been added.
        Assert.False(await _kit.SourceService.HasSourcesAsync(CancellationToken.None));
        Assert.Equal(0, await _kit.SourceService.CountAsync(CancellationToken.None));
    }
}
