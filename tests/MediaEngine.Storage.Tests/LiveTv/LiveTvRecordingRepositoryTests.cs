using Dapper;
using MediaEngine.Storage.LiveTv;
using MediaEngine.TestSupport;

namespace MediaEngine.Storage.Tests.LiveTv;

/// <summary>Live TV recordings, series rules, the recordings folder and who may record (spec live-tv-and-dvr WP4, WP5) against a real temporary data store.</summary>
public sealed class LiveTvRecordingRepositoryTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_live_tv_rec_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly LiveTvRecordingRepository _recordings;
    private readonly DateTimeOffset _now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
    private readonly Guid _profileId = Guid.NewGuid();
    private readonly Guid _sourceId = Guid.NewGuid();
    private readonly Guid _channelId = Guid.NewGuid();

    public LiveTvRecordingRepositoryTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _recordings = new LiveTvRecordingRepository(_database);
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO profiles (id, display_name, role, created_at) VALUES (@id, 'Alex', 'Administrator', datetime('now'));", new { id = _profileId });
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    [Fact]
    public async Task TheRecordingsFolder_IsNotSetUpUntilSaved_AndSavingAgainReplacesIt()
    {
        Assert.Null(await _recordings.GetSettingsAsync());

        await _recordings.SaveSettingsAsync(new LiveTvRecordingSettings { RecordingsFolder = "/tv/recordings", DestinationLibraryId = "lib-1", DestinationSourceId = "src-1", UpdatedAt = _now });
        await _recordings.SaveSettingsAsync(new LiveTvRecordingSettings { RecordingsFolder = "/tv/more", DestinationLibraryId = "lib-1", DestinationSourceId = "src-1", UpdatedAt = _now });

        var saved = await _recordings.GetSettingsAsync();
        Assert.Equal("/tv/more", saved!.RecordingsFolder);
    }

    [Fact]
    public async Task APermission_IsStoredPerProfile_AndSettingItToNullGoesBackToTheDefault()
    {
        Assert.Null(await _recordings.FindPermissionAsync(_profileId));

        await _recordings.SetPermissionAsync(_profileId, false, _now);
        Assert.False(await _recordings.FindPermissionAsync(_profileId));

        await _recordings.SetPermissionAsync(_profileId, true, _now);
        Assert.True(await _recordings.FindPermissionAsync(_profileId));
        Assert.Single(await _recordings.ListPermissionsAsync());

        await _recordings.SetPermissionAsync(_profileId, null, _now);
        Assert.Null(await _recordings.FindPermissionAsync(_profileId));
        Assert.Empty(await _recordings.ListPermissionsAsync());
    }

    [Fact]
    public async Task ARecording_CanBeClaimedOnlyOnce_SoItIsNeverStartedTwice()
    {
        var recording = Recording("News", _now.AddMinutes(-1), _now.AddMinutes(30));
        await _recordings.AddAsync(recording);

        Assert.True(await _recordings.TryClaimAsync(recording.Id, _now));
        Assert.False(await _recordings.TryClaimAsync(recording.Id, _now));

        var claimed = await _recordings.FindAsync(recording.Id);
        Assert.Equal(LiveTvRecordingStatuses.Recording, claimed!.Status);
        Assert.Equal(1, claimed.Attempts);
        Assert.Equal(_now, claimed.StartedAt);
    }

    [Fact]
    public async Task TheBookedRecordings_OfASource_AreThoseThatOverlapTheSpan_AndNotCancelledOnesOrTheOneExcepted()
    {
        var overlapping = Recording("A", _now, _now.AddHours(1));
        var after = Recording("B", _now.AddHours(2), _now.AddHours(3));
        var cancelled = Recording("C", _now, _now.AddHours(1), LiveTvRecordingStatuses.Cancelled);
        var excepted = Recording("D", _now, _now.AddHours(1));
        foreach (var recording in new[] { overlapping, after, cancelled, excepted })
        {
            await _recordings.AddAsync(recording);
        }

        var booked = await _recordings.ListBookedOverlappingAsync(_sourceId, _now.AddMinutes(30), _now.AddMinutes(90), excepted.Id);

        Assert.Equal([overlapping.Id], booked.Select(item => item.Id));
    }

    [Fact]
    public async Task AProgramIsAlreadyBooked_ByTheSameChannelAndTime_OrBytTheSameEpisodeOfTheShow_ButNotWhenTheEarlierTryFailed()
    {
        var booked = Recording("Show", _now.AddDays(1), _now.AddDays(1).AddHours(1));
        booked.ProgramKey = "s1e2";
        await _recordings.AddAsync(booked);
        var failed = Recording("Other", _now.AddDays(2), _now.AddDays(2).AddHours(1), LiveTvRecordingStatuses.Failed);
        failed.ProgramKey = "s1e1";
        await _recordings.AddAsync(failed);

        Assert.True(await _recordings.ExistsAsync(_channelId, booked.ProgramStartsAt, booked.TitleKey, booked.ProgramKey));
        Assert.True(await _recordings.ExistsAsync(Guid.NewGuid(), _now.AddDays(5), booked.TitleKey, "s1e2"));
        Assert.False(await _recordings.ExistsAsync(Guid.NewGuid(), _now.AddDays(5), booked.TitleKey, "s1e3"));
        Assert.False(await _recordings.ExistsAsync(_channelId, failed.ProgramStartsAt, failed.TitleKey, failed.ProgramKey));
        Assert.Equal(booked.Id, (await _recordings.FindForProgramAsync(_channelId, booked.ProgramStartsAt))!.Id);
        Assert.Null(await _recordings.FindForProgramAsync(_channelId, failed.ProgramStartsAt));
    }

    [Fact]
    public async Task TheList_FiltersByState_ShowAndProfile_AndPagesInTheOrderAsked()
    {
        var first = Recording("Show", _now.AddHours(1), _now.AddHours(2));
        var second = Recording("Show", _now.AddHours(3), _now.AddHours(4));
        var other = Recording("Other", _now.AddHours(5), _now.AddHours(6), LiveTvRecordingStatuses.Recorded);
        other.ProfileId = null;
        foreach (var recording in new[] { first, second, other })
        {
            await _recordings.AddAsync(recording);
        }

        var upcoming = await _recordings.ListAsync(new LiveTvRecordingQuery { Statuses = [LiveTvRecordingStatuses.Scheduled] });
        var newestFirst = await _recordings.ListAsync(new LiveTvRecordingQuery { TitleKey = first.TitleKey, NewestFirst = true, Limit = 1 });
        var mine = await _recordings.ListAsync(new LiveTvRecordingQuery { ProfileId = _profileId });

        Assert.Equal([first.Id, second.Id], upcoming.Items.Select(item => item.Id));
        Assert.Equal(2, newestFirst.Total);
        Assert.Equal(second.Id, newestFirst.Items.Single().Id);
        Assert.Equal(2, mine.Total);
    }

    [Fact]
    public async Task TheRecordedShows_GroupTheFinishedRecordings_AndCountTheirSpace()
    {
        var one = Recording("Show", _now.AddDays(-2), _now.AddDays(-2).AddHours(1), LiveTvRecordingStatuses.Recorded);
        one.FileBytes = 100;
        var two = Recording("Show", _now.AddDays(-1), _now.AddDays(-1).AddHours(1), LiveTvRecordingStatuses.Partial);
        two.FileBytes = 50;
        var upcoming = Recording("Show", _now.AddDays(1), _now.AddDays(1).AddHours(1));
        foreach (var recording in new[] { one, two, upcoming })
        {
            await _recordings.AddAsync(recording);
        }

        var shows = await _recordings.ListRecordedShowsAsync(null);

        var show = Assert.Single(shows);
        Assert.Equal(2, show.Recordings);
        Assert.Equal(150, show.TotalBytes);
        Assert.Equal(150, await _recordings.SumBytesAsync());
        Assert.Equal(2, await _recordings.CountAsync([LiveTvRecordingStatuses.Recorded, LiveTvRecordingStatuses.Partial]));
    }

    [Fact]
    public async Task OnlyAFinishedRowCanBeCleared_ABookedOrRunningOneNever()
    {
        var booked = Recording("Booked", _now.AddHours(1), _now.AddHours(2));
        var missed = Recording("Missed", _now.AddHours(1), _now.AddHours(2), LiveTvRecordingStatuses.Missed);
        await _recordings.AddAsync(booked);
        await _recordings.AddAsync(missed);

        Assert.False(await _recordings.DeleteFinishedAsync(booked.Id));
        Assert.True(await _recordings.DeleteFinishedAsync(missed.Id));
        Assert.NotNull(await _recordings.FindAsync(booked.Id));
        Assert.Null(await _recordings.FindAsync(missed.Id));
    }

    [Fact]
    public async Task DeletingARule_KeepsItsRecordings_NoLongerTiedToIt()
    {
        var rule = new LiveTvRecordingRule
        {
            Id = Guid.NewGuid(),
            ProfileId = _profileId,
            Scope = LiveTvRuleScopes.SeriesNew,
            Title = "Show",
            TitleKey = "show",
            ChannelId = _channelId,
            ChannelName = "KABC",
            KeepLast = 3,
            StartEarlySeconds = 60,
            EndLateSeconds = 120,
            CreatedAt = _now,
            UpdatedAt = _now,
        };
        await _recordings.AddRuleAsync(rule);
        var recording = Recording("Show", _now.AddHours(1), _now.AddHours(2));
        recording.RuleId = rule.Id;
        await _recordings.AddAsync(recording);

        Assert.True(await _recordings.DeleteRuleAsync(rule.Id));

        Assert.Null(await _recordings.FindRuleAsync(rule.Id));
        Assert.Null((await _recordings.FindAsync(recording.Id))!.RuleId);
    }

    [Fact]
    public async Task ARulesNote_IsOnlyWrittenWhenItChanges_AndTheRuleListFollowsTheProfileAndStatus()
    {
        var active = Rule("Active", LiveTvRuleStatuses.Active);
        var paused = Rule("Paused", LiveTvRuleStatuses.Paused);
        await _recordings.AddRuleAsync(active);
        await _recordings.AddRuleAsync(paused);
        await _recordings.SetRuleNoteAsync(active.Id, "Keeping the newest 3.", _now);

        Assert.Equal("Keeping the newest 3.", (await _recordings.FindRuleAsync(active.Id))!.LastNote);
        Assert.Equal([active.Id], (await _recordings.ListRulesAsync(_profileId, activeOnly: true)).Select(rule => rule.Id));
        Assert.Equal(2, await _recordings.CountRulesAsync());
        Assert.Empty(await _recordings.ListRulesAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task AFinishedRecordingWithAFile_IsWaitingForTheLibrary_UntilItIsHandedOver()
    {
        var recording = Recording("Show", _now.AddDays(-1), _now.AddDays(-1).AddHours(1), LiveTvRecordingStatuses.Recorded);
        recording.FilePath = "/tv/recordings/Show/Show.ts";
        recording.FinishedAt = _now;
        await _recordings.AddAsync(recording);

        Assert.Single(await _recordings.ListNotHandedToLibraryAsync());

        recording.HandedToLibraryAt = _now;
        Assert.True(await _recordings.UpdateAsync(recording));
        Assert.Empty(await _recordings.ListNotHandedToLibraryAsync());
    }

    private LiveTvRecordingRule Rule(string title, string status) => new()
    {
        Id = Guid.NewGuid(),
        ProfileId = _profileId,
        Scope = LiveTvRuleScopes.SeriesAll,
        Title = title,
        TitleKey = title.ToLowerInvariant(),
        ChannelId = _channelId,
        ChannelName = "KABC",
        Status = status,
        CreatedAt = _now,
        UpdatedAt = _now,
    };

    private LiveTvRecording Recording(string title, DateTimeOffset starts, DateTimeOffset ends, string status = LiveTvRecordingStatuses.Scheduled) => new()
    {
        Id = Guid.NewGuid(),
        ProfileId = _profileId,
        ChannelId = _channelId,
        ChannelName = "KABC",
        SourceId = _sourceId,
        SourceName = "Tuner",
        Title = title,
        TitleKey = title.ToLowerInvariant(),
        ProgramKey = starts.ToString("O"),
        ProgramStartsAt = starts,
        ProgramEndsAt = ends,
        StartsAt = starts,
        EndsAt = ends,
        Status = status,
        CreatedAt = _now,
        UpdatedAt = _now,
    };
}
