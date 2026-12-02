using Dapper;
using MediaEngine.Storage.LiveTv;
using MediaEngine.TestSupport;

namespace MediaEngine.Storage.Tests.LiveTv;

/// <summary>Live TV sources, channels and the guide (spec live-tv-and-dvr WP1, WP1b, WP2) against a real temporary data store.</summary>
public sealed class LiveTvRepositoryTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_live_tv_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly LiveTvSourceRepository _sources;
    private readonly LiveTvChannelRepository _channels;
    private readonly LiveTvGuideRepository _guide;
    private readonly DateTimeOffset _now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    public LiveTvRepositoryTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _sources = new LiveTvSourceRepository(_database);
        _channels = new LiveTvChannelRepository(_database);
        _guide = new LiveTvGuideRepository(_database);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    [Fact]
    public async Task ARefresh_AddsChannelsInListOrder_AndAKnownChannelKeepsThePersonsNameOrderAndHiddenChoice()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha"), Channel("b", "Beta"), Channel("c", "Gamma")], false, _now, 30);
        var page = await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id });
        var beta = page.Items.Single(channel => channel.OriginalName == "Beta");
        await _channels.EditAsync([new LiveTvChannelEdit(beta.Id, "My Beta", true)], _now);
        await _channels.SetOrderAsync(source.Id, [page.Items.Single(channel => channel.OriginalName == "Gamma").Id], _now);

        var result = await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha HD"), Channel("b", "Beta"), Channel("c", "Gamma"), Channel("d", "Delta")], false, _now.AddDays(1), 30);

        Assert.Equal(1, result.Added);
        Assert.Equal(3, result.Updated);
        var after = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items;
        Assert.Equal(["Gamma", "Alpha HD", "Beta", "Delta"], after.Select(channel => channel.OriginalName));
        var keptBeta = after.Single(channel => channel.OriginalName == "Beta");
        Assert.Equal("My Beta", keptBeta.DisplayName);
        Assert.True(keptBeta.IsHidden);
    }

    [Fact]
    public async Task AChannelTheListNoLongerHolds_IsHiddenAtOnce_AndRemovedOnlyAfterTheRetentionPeriod()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha"), Channel("b", "Beta")], false, _now, 30);

        var gone = await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha")], false, _now.AddDays(1), 30);

        Assert.Equal(1, gone.NoLongerListed);
        Assert.Equal(["Alpha"], (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Select(channel => channel.OriginalName));
        Assert.Equal(2, CountRows("live_tv_channels"));

        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha")], false, _now.AddDays(40), 30);

        Assert.Equal(1, CountRows("live_tv_channels"));
    }

    [Fact]
    public async Task ABigPlaylistsGroups_StartUnticked_SoNoChannelIsListedUntilThePersonTicksAGroup()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha", "News"), Channel("b", "Beta", "Sports"), Channel("c", "Gamma", "Sports")], newGroupsStartHidden: true, _now, 30);

        Assert.Empty((await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items);
        var groups = await _sources.ListGroupsAsync(source.Id, null, 50, 0);
        Assert.All(groups, group => Assert.False(group.IsEnabled));
        Assert.Equal(2, groups.Single(group => group.Name == "Sports").ChannelCount);

        await _sources.SetGroupsEnabledAsync(source.Id, new Dictionary<string, bool> { ["Sports"] = true });

        Assert.Equal(["Beta", "Gamma"], (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id, WatchableOnly = true })).Items.Select(channel => channel.OriginalName));
        Assert.Equal(new LiveTvSourceCounts(2, 2, 0, 2, 1, 0), await _channels.CountsAsync(source.Id));
    }

    [Fact]
    public async Task AGroupsSavedChoice_SurvivesARefresh_AndAGroupTheListDroppedIsForgotten()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha", "News"), Channel("b", "Beta", "Old")], true, _now, 30);
        await _sources.SetGroupsEnabledAsync(source.Id, new Dictionary<string, bool> { ["News"] = true });

        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha", "News"), Channel("c", "Gamma", "Fresh")], true, _now.AddDays(1), 30);

        var groups = await _sources.ListGroupsAsync(source.Id, null, 50, 0);
        Assert.Equal(["Fresh", "News"], groups.Select(group => group.Name));
        Assert.True(groups.Single(group => group.Name == "News").IsEnabled);
        Assert.False(groups.Single(group => group.Name == "Fresh").IsEnabled);
    }

    [Fact]
    public async Task TheWatchingList_LeavesOutHiddenChannels_AndAPausedSource_ButTheManagingListKeepsHiddenOnes()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha"), Channel("b", "Beta")], false, _now, 30);
        var beta = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Single(channel => channel.OriginalName == "Beta");
        await _channels.EditAsync([new LiveTvChannelEdit(beta.Id, null, true)], _now);

        Assert.Equal(["Alpha"], (await _channels.ListAsync(new LiveTvChannelQuery { WatchableOnly = true })).Items.Select(channel => channel.OriginalName));
        Assert.Equal(2, (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Total);

        source.Status = LiveTvSourceStatuses.Paused;
        await _sources.UpdateAsync(source);

        Assert.Empty((await _channels.ListAsync(new LiveTvChannelQuery { WatchableOnly = true })).Items);
    }

    [Fact]
    public async Task APersonsEmptyNameGoesBackToTheChannelsOwn_AndASearchFindsByEitherName()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha"), Channel("b", "Beta_100%")], false, _now, 30);
        var alpha = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Single(channel => channel.OriginalName == "Alpha");
        await _channels.EditAsync([new LiveTvChannelEdit(alpha.Id, "Evening news", null)], _now);

        Assert.Equal("Evening news", (await _channels.FindAsync(alpha.Id))!.DisplayName);
        Assert.Single((await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id, Search = "evening" })).Items);
        Assert.Single((await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id, Search = "_100%" })).Items);

        await _channels.EditAsync([new LiveTvChannelEdit(alpha.Id, "  ", null)], _now);

        Assert.Equal("Alpha", (await _channels.FindAsync(alpha.Id))!.DisplayName);
    }

    [Fact]
    public async Task Reordering_PutsTheNamedChannelsFirst_IgnoresStrangers_AndKeepsTheRestInTheirOrder()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "A"), Channel("b", "B"), Channel("c", "C"), Channel("d", "D")], false, _now, 30);
        var ids = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.ToDictionary(channel => channel.OriginalName, channel => channel.Id);

        await _channels.SetOrderAsync(source.Id, [ids["C"], Guid.NewGuid(), ids["A"]], _now);

        Assert.Equal(["C", "A", "B", "D"], (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Select(channel => channel.OriginalName));
    }

    [Fact]
    public async Task GuideMatches_AreReplacedAsAWhole_AndTheUnmatchedListHoldsOnlyChannelsInTickedGroups()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha", "News"), Channel("b", "Beta", "News"), Channel("c", "Gamma", "Off")], false, _now, 30);
        await _sources.SetGroupsEnabledAsync(source.Id, new Dictionary<string, bool> { ["Off"] = false });
        var all = (await _channels.ListForGuideAsync(source.Id)).ToList();
        Assert.Equal(2, all.Count);

        await _channels.SetGuideMatchesAsync(source.Id, [(all[0].Id, "alpha.guide", LiveTvGuideMatches.Id), (all[1].Id, null, LiveTvGuideMatches.Unmatched)]);

        Assert.Equal(["Beta"], (await _channels.ListUnmatchedAsync(source.Id, 10, 0)).Select(channel => channel.OriginalName));

        await _channels.SetGuideMatchesAsync(source.Id, []);

        Assert.Empty(await _channels.ListUnmatchedAsync(source.Id, 10, 0));
    }

    [Fact]
    public async Task TheGuide_ReplacesOneOriginOfOneSourceAtATime_AndDropsWhatLeftTheWindow()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha")], false, _now, 30);
        var channel = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Single();
        await _guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Tuner, [Entry(channel, LiveTvGuideOrigins.Tuner, "Tuner show", _now.AddHours(-1), _now.AddHours(1))]);
        await _guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Xmltv,
        [
            Entry(channel, LiveTvGuideOrigins.Xmltv, "Long gone", _now.AddDays(-3), _now.AddDays(-3).AddHours(1)),
            Entry(channel, LiveTvGuideOrigins.Xmltv, "Now", _now.AddHours(-1), _now.AddHours(1)),
            Entry(channel, LiveTvGuideOrigins.Xmltv, "Next", _now.AddHours(1), _now.AddHours(2)),
            Entry(channel, LiveTvGuideOrigins.Xmltv, "Far away", _now.AddDays(30), _now.AddDays(30).AddHours(1)),
        ]);

        var removed = await _guide.PruneAsync(_now.AddHours(-3), _now.AddDays(14));

        Assert.Equal(2, removed);
        Assert.Equal(1, await _guide.CountAsync(source.Id, LiveTvGuideOrigins.Tuner));
        Assert.Equal(2, await _guide.CountAsync(source.Id, LiveTvGuideOrigins.Xmltv));

        await _guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Xmltv, []);

        Assert.Equal(0, await _guide.CountAsync(source.Id, LiveTvGuideOrigins.Xmltv));
        Assert.Equal(1, await _guide.CountAsync(source.Id, LiveTvGuideOrigins.Tuner));
    }

    [Fact]
    public async Task NowAndNext_GivesEachChannelAndOriginItsFirstTwoProgramsThatHaveNotEnded()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha"), Channel("b", "Beta")], false, _now, 30);
        var channels = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items;
        var alpha = channels.Single(channel => channel.OriginalName == "Alpha");
        await _guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Xmltv,
        [
            Entry(alpha, LiveTvGuideOrigins.Xmltv, "Over", _now.AddHours(-2), _now.AddMinutes(-30)),
            Entry(alpha, LiveTvGuideOrigins.Xmltv, "Now", _now.AddMinutes(-30), _now.AddMinutes(30)),
            Entry(alpha, LiveTvGuideOrigins.Xmltv, "Next", _now.AddMinutes(30), _now.AddMinutes(90)),
            Entry(alpha, LiveTvGuideOrigins.Xmltv, "Later", _now.AddMinutes(90), _now.AddMinutes(150)),
        ]);

        var rows = await _guide.ListNowAndNextAsync([.. channels.Select(channel => channel.Id)], _now);

        Assert.Equal(["Now", "Next"], rows.Select(row => row.Title));
        Assert.All(rows, row => Assert.Equal(alpha.Id, row.ChannelId));
    }

    [Fact]
    public async Task RemovingASource_TakesItsGroupsChannelsAndGuideWithIt()
    {
        var source = await AddSourceAsync();
        await _channels.ApplyRefreshAsync(source.Id, [Channel("a", "Alpha", "News")], false, _now, 30);
        var channel = (await _channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id })).Items.Single();
        await _guide.ReplaceAsync(source.Id, LiveTvGuideOrigins.Xmltv, [Entry(channel, LiveTvGuideOrigins.Xmltv, "Show", _now, _now.AddHours(1))]);

        Assert.True(await _sources.DeleteAsync(source.Id));

        Assert.Equal(0, CountRows("live_tv_channels") + CountRows("live_tv_source_groups") + CountRows("live_tv_guide_entries"));
        Assert.False(await _sources.DeleteAsync(source.Id));
    }

    [Fact]
    public async Task AFailedRefreshNote_KeepsTheLastGoodTime_AndOnlyASourceOnAScheduleThatIsDueIsListedAsDue()
    {
        var source = await AddSourceAsync(refreshMinutes: 60);
        await _sources.RecordRefreshAsync(source.Id, _now, true, "ok", _now.AddHours(1), true);
        await _sources.RecordRefreshAsync(source.Id, _now.AddHours(1), false, "The playlist could not be reached.", _now.AddHours(1.5), false);

        var saved = (await _sources.FindAsync(source.Id))!;

        Assert.False(saved.LastRefreshOk);
        Assert.Equal("The playlist could not be reached.", saved.LastRefreshNote);
        Assert.Equal(_now, saved.LastGoodRefreshAt);
        Assert.Equal(_now, saved.GuideLastImportAt);
        Assert.Empty(await _sources.ListDueAsync(_now.AddHours(1.2)));
        Assert.Single(await _sources.ListDueAsync(_now.AddHours(1.6)));

        var manual = await AddSourceAsync(refreshMinutes: 0);
        Assert.DoesNotContain(await _sources.ListDueAsync(_now.AddYears(1)), due => due.Id == manual.Id);
    }

    [Fact]
    public async Task ATunerDeviceIsAddedOnlyOnce()
    {
        var first = await AddSourceAsync(deviceId: "10ABCDEF");

        Assert.Equal(first.Id, (await _sources.FindByDeviceIdAsync("10ABCDEF"))!.Id);
        await Assert.ThrowsAnyAsync<Exception>(() => AddSourceAsync(deviceId: "10ABCDEF"));
    }

    private async Task<LiveTvSource> AddSourceAsync(int refreshMinutes = 0, string? deviceId = null)
    {
        var source = new LiveTvSource
        {
            Id = Guid.NewGuid(),
            Kind = deviceId is null ? LiveTvSourceKinds.Iptv : LiveTvSourceKinds.NetworkTuner,
            Name = "Source",
            DeviceId = deviceId,
            MaxStreams = 2,
            PlaylistLocationKind = deviceId is null ? LiveTvLocationKinds.Address : null,
            RefreshIntervalMinutes = refreshMinutes,
            NextRefreshAt = refreshMinutes > 0 ? _now : null,
            CreatedAt = _now,
            UpdatedAt = _now,
        };
        await _sources.AddAsync(source);
        return source;
    }

    private static RefreshedChannel Channel(string key, string name, string? group = null) => new(key, null, null, name, group, "protected-" + key);

    private static LiveTvGuideEntry Entry(LiveTvChannel channel, string origin, string title, DateTimeOffset start, DateTimeOffset end) => new()
    {
        ChannelId = channel.Id,
        SourceId = channel.SourceId,
        Origin = origin,
        Title = title,
        StartsAt = start,
        EndsAt = end,
    };

    private int CountRows(string table)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table};");
    }
}
