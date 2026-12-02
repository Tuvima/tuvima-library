using System.Net;
using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests.LiveTv;

/// <summary>Refreshing sources: channels, groups, guide matching, a failed refresh keeping the last good list, the schedule and the worker (spec live-tv-and-dvr WP1, WP1b, WP2).</summary>
public sealed class LiveTvRefreshTests : IDisposable
{
    private readonly LiveTvTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task AnIptvRefresh_ReadsTheChannels_JoinsThemToTheGuide_AndReportsWhatItCouldNotMatch()
    {
        var source = await AddIptvAsync(withGuide: true);

        var outcome = await _kit.RefreshService().RefreshAsync(source.Id, CancellationToken.None);

        Assert.True(outcome!.Ok);
        Assert.True(outcome.GuideImported);
        Assert.Contains("5 channels read", outcome.Note, StringComparison.Ordinal);
        Assert.Contains("3 groups", outcome.Note, StringComparison.Ordinal);
        Assert.Contains("2 channels have no guide match", outcome.Note, StringComparison.Ordinal);
        var channels = (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.ToDictionary(channel => channel.OriginalName);
        Assert.Equal(LiveTvGuideMatches.Id, channels["News One HD"].GuideMatch);
        Assert.Equal(LiveTvGuideMatches.Id, channels["News One Backup"].GuideMatch);
        Assert.Equal(LiveTvGuideMatches.Name, channels["Sport Two"].GuideMatch);
        Assert.Equal(LiveTvGuideMatches.Unmatched, channels["Sport One"].GuideMatch);
        Assert.Equal(["Odd Channel", "Sport One"], (await _kit.Channels.ListUnmatchedAsync(source.Id, 50, 0)).Select(channel => channel.OriginalName).Order());
        Assert.Equal(5, await _kit.Guide.CountAsync(source.Id, LiveTvGuideOrigins.Xmltv));
        var saved = (await _kit.Sources.FindAsync(source.Id))!;
        Assert.True(saved.LastRefreshOk);
        Assert.NotNull(saved.LastGoodRefreshAt);
        Assert.NotNull(saved.GuideLastImportAt);
    }

    [Fact]
    public async Task AChannelsStreamAddress_IsKeptMachineEncrypted_NeverReadable()
    {
        var source = await AddIptvAsync(withGuide: false);
        await _kit.RefreshService().RefreshAsync(source.Id, CancellationToken.None);

        var channel = (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.First();

        Assert.NotNull(channel.StreamUrlProtected);
        Assert.DoesNotContain("stream.example", channel.StreamUrlProtected, StringComparison.Ordinal);
        Assert.StartsWith("https://stream.example/live/", _kit.Protector.Decrypt(channel.StreamUrlProtected!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABigPlaylist_OpensWithEveryGroupHidden_NoChannelIsListed_AndTickingAGroupBringsItsChannelsAndGuide()
    {
        using var kit = new LiveTvTestKit(bigPlaylistThreshold: 3);
        kit.Http.Answer(LiveTvTestKit.PlaylistAddress, LiveTvSamples.Playlist);
        kit.Http.Answer(LiveTvTestKit.GuideAddress, LiveTvSamples.Xmltv(LiveTvTestKit.Start));
        var view = await kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = "Big", PlaylistLocation = LiveTvTestKit.PlaylistAddress, GuideLocation = LiveTvTestKit.GuideAddress, StreamsAtOnce = 2 }, CancellationToken.None);
        var id = view.Source.Id;

        var first = await kit.RefreshService().RefreshAsync(id, CancellationToken.None);

        Assert.True(first!.Ok);
        Assert.Empty((await kit.Channels.ListAsync(new LiveTvChannelQuery { WatchableOnly = true })).Items);
        Assert.All(await kit.Sources.ListGroupsAsync(id, null, 50, 0), group => Assert.False(group.IsEnabled));
        Assert.Equal(0, await kit.Guide.CountAsync(id, LiveTvGuideOrigins.Xmltv));
        var afterRead = (await kit.SourceService.GetAsync(id, CancellationToken.None))!;
        Assert.Equal(0, afterRead.Counts.Channels);
        Assert.Equal(3, afterRead.Counts.Groups);

        Assert.Equal(1, await kit.SourceService.SetGroupsAsync(id, new Dictionary<string, bool> { ["News"] = true }, CancellationToken.None));
        Assert.NotNull(await kit.Operations.GetNewestUnfinishedByEntityAsync(id, MediaOperationType.LiveTvSourceRefresh));
        await kit.RefreshService().RefreshAsync(id, CancellationToken.None);

        Assert.Equal(["News One Backup", "News One HD"], (await kit.Channels.ListAsync(new LiveTvChannelQuery { WatchableOnly = true })).Items.Select(channel => channel.OriginalName).Order());
        Assert.Equal(4, await kit.Guide.CountAsync(id, LiveTvGuideOrigins.Xmltv));
    }

    [Fact]
    public async Task AFailedRefresh_KeepsTheLastGoodList_SaysSoInPlainWords_AndNeverRepeatsTheAddress()
    {
        var source = await AddIptvAsync(withGuide: true);
        var service = _kit.RefreshService();
        await service.RefreshAsync(source.Id, CancellationToken.None);
        var good = (await _kit.Sources.FindAsync(source.Id))!.LastGoodRefreshAt;
        await _kit.Channels.EditAsync([new LiveTvChannelEdit((await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items[0].Id, "My name", null)], _kit.Clock.GetUtcNow());
        _kit.Clock.Advance(TimeSpan.FromHours(1));
        _kit.Http.Remove(LiveTvTestKit.PlaylistAddress);

        var unreachable = await service.RefreshAsync(source.Id, CancellationToken.None);

        Assert.False(unreachable!.Ok);
        Assert.Contains("could not be reached", unreachable.Note, StringComparison.Ordinal);
        Assert.Contains("last good list was kept", unreachable.Note, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2secret", unreachable.Note, StringComparison.Ordinal);
        Assert.DoesNotContain("provider.example", unreachable.Note, StringComparison.Ordinal);

        _kit.Http.Answer(LiveTvTestKit.PlaylistAddress, "denied", HttpStatusCode.Forbidden);
        var refused = await service.RefreshAsync(source.Id, CancellationToken.None);

        Assert.Contains("refused the login", refused!.Note, StringComparison.Ordinal);
        var saved = (await _kit.Sources.FindAsync(source.Id))!;
        Assert.False(saved.LastRefreshOk);
        Assert.Equal(good, saved.LastGoodRefreshAt);
        Assert.Equal(refused.Note, saved.LastRefreshNote);
        var channels = (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items;
        Assert.Equal(5, channels.Count);
        Assert.Contains(channels, channel => channel.DisplayName == "My name");
        Assert.Equal(5, await _kit.Guide.CountAsync(source.Id, LiveTvGuideOrigins.Xmltv));
        Assert.All(_kit.RefreshLog.Messages, message =>
        {
            Assert.DoesNotContain("hunter2secret", message, StringComparison.Ordinal);
            Assert.DoesNotContain("provider.example", message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task APlaylistThatIsNotOne_FailsWithoutTouchingTheList_AndTheNextTryIsSoonerThanTheSchedule()
    {
        var source = await AddIptvAsync(withGuide: false, refreshMinutes: 1440);
        var service = _kit.RefreshService();
        await service.RefreshAsync(source.Id, CancellationToken.None);
        _kit.Http.Answer(LiveTvTestKit.PlaylistAddress, "<html>maintenance</html>");

        var outcome = await service.RefreshAsync(source.Id, CancellationToken.None);

        Assert.False(outcome!.Ok);
        Assert.Contains("does not look like a playlist", outcome.Note, StringComparison.Ordinal);
        Assert.Equal(5, (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Total);
        var saved = (await _kit.Sources.FindAsync(source.Id))!;
        Assert.Equal(_kit.Clock.GetUtcNow().AddMinutes(30), saved.NextRefreshAt);
    }

    [Fact]
    public async Task AGuideThatCannotBeRead_KeepsTheLastGoodGuide_WhileTheChannelsStillUpdate()
    {
        var source = await AddIptvAsync(withGuide: true);
        var service = _kit.RefreshService();
        await service.RefreshAsync(source.Id, CancellationToken.None);
        _kit.Http.Answer(LiveTvTestKit.GuideAddress, "this is not xml");

        var outcome = await service.RefreshAsync(source.Id, CancellationToken.None);

        Assert.False(outcome!.Ok);
        Assert.Contains("The guide could not be read", outcome.Note, StringComparison.Ordinal);
        Assert.Contains("last good guide was kept", outcome.Note, StringComparison.Ordinal);
        Assert.Equal(5, await _kit.Guide.CountAsync(source.Id, LiveTvGuideOrigins.Xmltv));
        Assert.Equal(5, (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Total);
    }

    [Fact]
    public async Task APlaylistAndGuideThatAreFilesOnThisComputer_AreReadLikeAddresses()
    {
        var playlist = Path.Combine(_kit.Root, "list.m3u");
        var guide = Path.Combine(_kit.Root, "guide.xml");
        await File.WriteAllTextAsync(playlist, LiveTvSamples.Playlist);
        await File.WriteAllTextAsync(guide, LiveTvSamples.Xmltv(LiveTvTestKit.Start));
        var view = await _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest { Name = "Files", PlaylistLocation = playlist, PlaylistIsFile = true, GuideLocation = guide, GuideIsFile = true, StreamsAtOnce = 1 }, CancellationToken.None);

        var outcome = await _kit.RefreshService().RefreshAsync(view.Source.Id, CancellationToken.None);

        Assert.True(outcome!.Ok);
        Assert.Equal(5, (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = view.Source.Id })).Total);
        Assert.Empty(_kit.Http.Asked);

        File.Delete(playlist);
        var gone = await _kit.RefreshService().RefreshAsync(view.Source.Id, CancellationToken.None);
        Assert.Contains("playlist file could not be opened", gone!.Note, StringComparison.Ordinal);
        Assert.DoesNotContain(playlist, gone.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATunerRefresh_ReadsItsLineup_LeavesOutProtectedChannels_AndSaysWhenItHasNoGuide()
    {
        _kit.AddTunerOnTheNetwork();
        var tuner = await _kit.SourceService.ConfirmTunerAsync("192.168.1.40", null, CancellationToken.None);

        var outcome = await _kit.RefreshService().RefreshAsync(tuner.Source.Id, CancellationToken.None);

        Assert.True(outcome!.Ok);
        Assert.Contains("2 channels read", outcome.Note, StringComparison.Ordinal);
        Assert.Contains("1 copy-protected", outcome.Note, StringComparison.Ordinal);
        Assert.Contains("not available yet", outcome.Note, StringComparison.Ordinal);
        var channels = (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = tuner.Source.Id })).Items;
        Assert.Equal(["5.1", "7.1"], channels.Select(channel => channel.GuideNumber).Order());
        Assert.Equal("http://192.168.1.40:5004/auto/v7.1", _kit.Protector.Decrypt(channels.Single(channel => channel.GuideNumber == "7.1").StreamUrlProtected!));
    }

    [Fact]
    public async Task ALineupChannelPointingOutsideTheHomeNetwork_IsDropped_AndAnEmptyLineupFailsWithoutLosingTheLastList()
    {
        _kit.AddTunerOnTheNetwork();
        var tuner = await _kit.SourceService.ConfirmTunerAsync("192.168.1.40", null, CancellationToken.None);
        _kit.Http.Answer("http://192.168.1.40/lineup.json",
            "[{\"GuideNumber\":\"7.1\",\"GuideName\":\"KABC\",\"URL\":\"http://192.168.1.40:5004/auto/v7.1\"},{\"GuideNumber\":\"8.1\",\"GuideName\":\"Elsewhere\",\"URL\":\"http://198.51.100.7/stream\"}]");
        var service = _kit.RefreshService();

        await service.RefreshAsync(tuner.Source.Id, CancellationToken.None);

        Assert.Equal(["KABC"], (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = tuner.Source.Id })).Items.Select(channel => channel.OriginalName));

        _kit.Http.Answer("http://192.168.1.40/lineup.json", "[]");
        var empty = await service.RefreshAsync(tuner.Source.Id, CancellationToken.None);

        Assert.False(empty!.Ok);
        Assert.Contains("has not found any channels", empty.Note, StringComparison.Ordinal);
        Assert.Single((await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = tuner.Source.Id })).Items);
    }

    [Fact]
    public async Task TheTunersOwnGuide_IsUsedForNowAndNext_AheadOfAGuideFile_AndAFileFillsInForChannelsTheTunerHasNothingFor()
    {
        _kit.AddTunerOnTheNetwork();
        var tuner = await _kit.SourceService.ConfirmTunerAsync("192.168.1.40", null, CancellationToken.None);
        _kit.Http.Answer(LiveTvTestKit.GuideAddress,
            "<tv><channel id=\"g7\"><display-name>KABC</display-name></channel><channel id=\"g5\"><display-name>KNBC</display-name></channel>"
            + $"<programme start=\"{LiveTvSamples.Stamp(LiveTvTestKit.Start.AddHours(-1))}\" stop=\"{LiveTvSamples.Stamp(LiveTvTestKit.Start.AddHours(1))}\" channel=\"g7\"><title>File show on 7</title></programme>"
            + $"<programme start=\"{LiveTvSamples.Stamp(LiveTvTestKit.Start.AddHours(-1))}\" stop=\"{LiveTvSamples.Stamp(LiveTvTestKit.Start.AddHours(1))}\" channel=\"g5\"><title>File show on 5</title></programme></tv>");
        await _kit.SourceService.UpdateAsync(tuner.Source.Id, new UpdateLiveTvSourceRequest { GuideLocation = LiveTvTestKit.GuideAddress }, CancellationToken.None);
        var onAir = new FakeOnAirGuideReader(channels =>
        [
            new OnAirProgram(channels.Single(channel => channel.GuideNumber == "7.1").Id, LiveTvTestKit.Start.AddMinutes(-20), LiveTvTestKit.Start.AddMinutes(40), "On-air news", null, null, null, "TV-PG", null, null),
            new OnAirProgram(channels.Single(channel => channel.GuideNumber == "7.1").Id, LiveTvTestKit.Start.AddMinutes(40), LiveTvTestKit.Start.AddMinutes(100), "On-air drama", null, null, null, null, null, null),
        ]);
        await _kit.RefreshService(onAir).RefreshAsync(tuner.Source.Id, CancellationToken.None);

        var read = new LiveTvGuideReadService(_kit.Channels, _kit.Guide, _kit.Clock);
        var (_, page) = await read.NowAndNextAsync(null, null, null, 50, 0, CancellationToken.None);

        var seven = page.Items.Single(item => item.Channel.GuideNumber == "7.1");
        Assert.Equal("On-air news", seven.Now!.Title);
        Assert.Equal(LiveTvGuideOrigins.Tuner, seven.Now.Origin);
        Assert.Equal("TV-PG", seven.Now.ContentRating);
        Assert.Equal("On-air drama", seven.Next!.Title);
        var five = page.Items.Single(item => item.Channel.GuideNumber == "5.1");
        Assert.Equal("File show on 5", five.Now!.Title);
        Assert.Equal(LiveTvGuideOrigins.Xmltv, five.Now.Origin);
        Assert.Null(five.Next);
    }

    [Fact]
    public async Task NowAndNext_NamesTheProgramOnAndTheOneAfter_LeavesAChannelWithNoGuideEmpty_AndHidesWhatIsNotWatchable()
    {
        var source = await AddIptvAsync(withGuide: true);
        await _kit.RefreshService().RefreshAsync(source.Id, CancellationToken.None);
        var hidden = (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Single(channel => channel.OriginalName == "News One Backup");
        await _kit.Channels.EditAsync([new LiveTvChannelEdit(hidden.Id, null, true)], _kit.Clock.GetUtcNow());
        var read = new LiveTvGuideReadService(_kit.Channels, _kit.Guide, _kit.Clock);

        var (at, page) = await read.NowAndNextAsync(null, null, null, 50, 0, CancellationToken.None);

        Assert.Equal(LiveTvTestKit.Start, at);
        Assert.Equal(4, page.Total);
        var news = page.Items.Single(item => item.Channel.OriginalName == "News One HD");
        Assert.Equal("Evening News", news.Now!.Title);
        Assert.Equal("Weather", news.Next!.Title);
        Assert.Equal(3, news.Now.SeasonNumber);
        Assert.Equal(5, news.Now.EpisodeNumber);
        var none = page.Items.Single(item => item.Channel.OriginalName == "Sport One");
        Assert.Null(none.Now);
        Assert.Null(none.Next);

        var (_, later) = await read.NowAndNextAsync(null, "news", LiveTvTestKit.Start.AddMinutes(90), 50, 0, CancellationToken.None);
        var weather = Assert.Single(later.Items);
        Assert.Equal("Weather", weather.Now!.Title);
        Assert.Null(weather.Next);
    }

    [Fact]
    public async Task TheScheduler_QueuesAnOverdueSourceOnce_AndTheWorkerRefreshesItFromTheSharedTaskList()
    {
        var source = await AddIptvAsync(withGuide: false, refreshMinutes: 60);
        await _kit.Operations.MarkSucceededAsync((await _kit.Operations.GetNewestUnfinishedByEntityAsync(source.Id, MediaOperationType.LiveTvSourceRefresh))!.Id);
        var scheduler = new LiveTvRefreshScheduler(_kit.Sources, _kit.Queue, _kit.Configuration, _kit.Clock, NullLogger<LiveTvRefreshScheduler>.Instance);

        Assert.Equal(0, await scheduler.QueueDueAsync(CancellationToken.None));
        _kit.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(1, await scheduler.QueueDueAsync(CancellationToken.None));
        Assert.Equal(0, await scheduler.QueueDueAsync(CancellationToken.None));

        var queued = (await _kit.Operations.GetNewestUnfinishedByEntityAsync(source.Id, MediaOperationType.LiveTvSourceRefresh))!;
        var worker = new LiveTvRefreshOperationWorker(_kit.Operations, _kit.Signals, _kit.RefreshService(), NullLogger<LiveTvRefreshOperationWorker>.Instance);
        await worker.ProcessAsync(queued, CancellationToken.None);

        Assert.Equal(MediaOperationStatus.Succeeded, (await _kit.Operations.GetByIdAsync(queued.Id))!.Status);
        Assert.Equal(5, (await _kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Total);
        Assert.Equal(_kit.Clock.GetUtcNow().AddMinutes(60), (await _kit.Sources.FindAsync(source.Id))!.NextRefreshAt);
    }

    [Fact]
    public async Task APausedSource_IsNotRefreshedByTheSchedule_AndARefreshQueuedTwiceIsKeptOnce()
    {
        var source = await AddIptvAsync(withGuide: false, refreshMinutes: 60);
        await _kit.SourceService.UpdateAsync(source.Id, new UpdateLiveTvSourceRequest { Status = "paused" }, CancellationToken.None);
        _kit.Clock.Advance(TimeSpan.FromDays(2));
        var scheduler = new LiveTvRefreshScheduler(_kit.Sources, _kit.Queue, _kit.Configuration, _kit.Clock, NullLogger<LiveTvRefreshScheduler>.Instance);

        Assert.Equal(0, await scheduler.QueueDueAsync(CancellationToken.None));

        var first = await _kit.SourceService.RefreshAsync(source.Id, CancellationToken.None);
        var second = await _kit.SourceService.RefreshAsync(source.Id, CancellationToken.None);
        Assert.Equal(first!.Value.OperationId, second!.Value.OperationId);
        Assert.True(second.Value.AlreadyQueued);
        Assert.Null(await _kit.SourceService.RefreshAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task AWorkerRefreshOfARemovedSource_EndsWithoutAnError()
    {
        var source = await AddIptvAsync(withGuide: false);
        var queued = (await _kit.Operations.GetNewestUnfinishedByEntityAsync(source.Id, MediaOperationType.LiveTvSourceRefresh))!;
        await _kit.SourceService.DeleteAsync(source.Id, CancellationToken.None);
        var worker = new LiveTvRefreshOperationWorker(_kit.Operations, _kit.Signals, _kit.RefreshService(), NullLogger<LiveTvRefreshOperationWorker>.Instance);

        await worker.ProcessAsync(queued, CancellationToken.None);

        Assert.Equal(MediaOperationStatus.NoResult, (await _kit.Operations.GetByIdAsync(queued.Id))!.Status);
    }

    private async Task<LiveTvSource> AddIptvAsync(bool withGuide, int refreshMinutes = 0)
    {
        _kit.Http.Answer(LiveTvTestKit.PlaylistAddress, LiveTvSamples.Playlist);
        if (withGuide)
        {
            _kit.Http.Answer(LiveTvTestKit.GuideAddress, LiveTvSamples.Xmltv(LiveTvTestKit.Start));
        }

        var view = await _kit.SourceService.AddIptvAsync(
            new AddIptvSourceRequest
            {
                Name = "My provider",
                PlaylistLocation = LiveTvTestKit.PlaylistAddress,
                GuideLocation = withGuide ? LiveTvTestKit.GuideAddress : null,
                StreamsAtOnce = 2,
                RefreshIntervalMinutes = refreshMinutes,
            },
            CancellationToken.None);
        return view.Source;
    }
}
