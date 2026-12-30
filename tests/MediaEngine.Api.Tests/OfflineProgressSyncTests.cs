using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Progress;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Paired replay keeps independent positions and uses server revision checks for resolution.
/// The heartbeat route's half of the rule is in <see cref="AuthorizedDisplayProjectionReadServiceTests"/>.
/// </summary>
public sealed class OfflineProgressSyncTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid ProfileId = MediaEngine.Domain.Aggregates.Profile.SeedProfileId;

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_offline_progress_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly UserStateRepository _states;
    private readonly MediaAssetRepository _assets;
    private readonly Guid _assetId;

    public OfflineProgressSyncTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _states = new UserStateRepository(_database);
        _assets = new MediaAssetRepository(_database);
        _assetId = SeedAsset();
    }

    [Fact]
    public void Policy_UsesTheRuleOnlyForAnOfflineReplayWithATimestamp_AndClampsTheFuture()
    {
        var past = Now.AddHours(-3);

        Assert.Null(OfflineProgressSyncPolicy.ResolveClientTimestamp(false, past, Now));
        Assert.Null(OfflineProgressSyncPolicy.ResolveClientTimestamp(true, null, Now));
        Assert.Equal(past, OfflineProgressSyncPolicy.ResolveClientTimestamp(true, past, Now));
        Assert.Equal(Now, OfflineProgressSyncPolicy.ResolveClientTimestamp(true, Now, Now));
        Assert.Equal(Now, OfflineProgressSyncPolicy.ResolveClientTimestamp(true, Now.AddMinutes(1), Now));
        Assert.Equal(Now, OfflineProgressSyncPolicy.ResolveClientTimestamp(true, Now.AddYears(5), Now));
        // Always UTC, so a client's offset never reaches storage.
        Assert.Equal(TimeSpan.Zero, OfflineProgressSyncPolicy.ResolveClientTimestamp(true, new DateTimeOffset(2030, 6, 1, 9, 0, 0, TimeSpan.FromHours(5)), Now)!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, OfflineProgressSyncPolicy.ResolveClientTimestamp(true, Now.ToOffset(TimeSpan.FromHours(-7)).AddYears(1), Now)!.Value.Offset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IndependentPositionsSurviveEitherDeliveryOrderAndRetries(bool reverse)
    {
        var other = Guid.NewGuid();
        var a = Request(85, 0, true, Now.AddDays(7));
        var b = Request(10, 0, true, Now.AddDays(-3));
        await PutAsync(reverse ? b : a, device: reverse ? other : Device);
        var replay = reverse ? a : b;
        var device = reverse ? Device : other;
        var result = Unpack(await PutAsync(replay, device: device));
        Assert.True(result.State!.ProgressConflictPending);
        Assert.Equal(reverse ? 10 : 85, result.State.ProgressPct);
        await PutAsync(replay, device: device);

        var conflict = Assert.Single(await _states.GetPendingAsync(ProfileId));
        Assert.Equal(replay.ProgressPct, conflict.Candidate.ProgressPct);
        Assert.Single(History());
        Assert.False(await _states.ResolveAsync(Guid.NewGuid(), _assetId, conflict.Id, 1, true));
        Assert.False(await _states.ResolveAsync(ProfileId, Guid.NewGuid(), conflict.Id, 1, true));
        Assert.True(await _states.ResolveAsync(ProfileId, _assetId, conflict.Id, 1, true));
        Assert.False(await _states.ResolveAsync(ProfileId, _assetId, conflict.Id, 2, true));
        await PutAsync(replay, device: device);
        Assert.Empty(await _states.GetPendingAsync(ProfileId));
        Assert.Equal(replay.ProgressPct, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);
        Assert.Equal(2, History().Count);
    }

    [Fact]
    public async Task APositionChangedDuringReviewRequiresAFreshChoice()
    {
        await SeedServerStateAsync(100, Now);
        var request = Request(80, 0, true, Now);
        await PutAsync(request);
        var conflict = Assert.Single(await _states.GetPendingAsync(ProfileId));
        await PutAsync(Request(0, 1, true, Now.AddDays(-2)));
        Assert.Equal(0, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);
        Assert.False(await _states.ResolveAsync(ProfileId, _assetId, conflict.Id, 1, true));
        Assert.True(await _states.ResolveAsync(ProfileId, _assetId, conflict.Id, 2, false));
        await PutAsync(request);
        Assert.Empty(await _states.GetPendingAsync(ProfileId));
        Assert.Empty(History());
        Assert.Equal(0, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);
    }

    [Theory]
    [InlineData("page", "10")]
    [InlineData("cfi", "epubcfi(/6/14!/4/2/6/1:21)")]
    public async Task FinishingAtTheSameLocationIsANewAction(string key, string location)
    {
        var page = Request(90, 0, true, Now) with { ExtendedProperties = new() { [key] = location } };
        await PutAsync(page);
        var finish = page with { ExpectedRevision = 1, ProgressPct = 100 };
        await PutAsync(finish);
        await PutAsync(finish);
        var saved = await _states.GetAsync(ProfileId, _assetId);
        Assert.Equal(100, saved!.ProgressPct);
        Assert.Equal(2, saved.Revision);
        Assert.Empty(await _states.GetPendingAsync(ProfileId));
    }

    [Theory]
    [InlineData("epubcfi(/6/14!/4/2/6/1:21)")]
    [InlineData("epubcfi(/6/14!/4/2/6,/1:20,/1:30)")]
    [InlineData("foreign-opaque-location")]
    public async Task SamePercentageCannotEraseAnOffsetRangeOrForeignLocation(string cfi)
    {
        var first = Request(50, 0, true, Now) with
        {
            ExtendedProperties = new() { ["cfi"] = "epubcfi(/6/14!/4/2/6/1:20)" },
        };
        await PutAsync(first);
        await PutAsync(first with { ExtendedProperties = new() { ["cfi"] = cfi } });
        var conflict = Assert.Single(await _states.GetPendingAsync(ProfileId));
        Assert.Equal(cfi, conflict.Candidate.ExtendedProperties["cfi"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyContinuationIsOnlyGrantedToTheChosenDevice(bool chooseDevice)
    {
        await SeedServerStateAsync(80, Now.AddDays(-1));
        var incoming = Request(15, 0, true, Now.AddMinutes(-3)) with { ExpectedRevision = null };
        await PutAsync(incoming);
        var pending = Assert.Single(await _states.GetPendingAsync(ProfileId));
        Assert.True(await _states.ResolveAsync(ProfileId, _assetId, pending.Id, 1, chooseDevice));

        var next = Request(20, 0, true, Now.AddMinutes(-2)) with { ExpectedRevision = null };
        var state = Unpack(await PutAsync(next)).State!;
        Assert.Equal(!chooseDevice, state.ProgressConflictPending);
        Assert.Equal(chooseDevice ? 20 : 80, state.ProgressPct);
        var other = Unpack(await PutAsync(next with { ProgressPct = 30 }, device: Guid.NewGuid())).State!;
        Assert.True(other.ProgressConflictPending);
        Assert.Equal(state.ProgressPct, other.ProgressPct);
    }

    [Fact]
    public async Task LegacyReplayCannotBorrowVersionProofFromAnotherDeviceAfterReplacement()
    {
        using (var connection = _database.CreateConnection())
        {
            foreach (var hash in new[] { "replacement", "new-file" })
            {
                connection.Execute("UPDATE media_assets SET content_hash=@hash WHERE id=@assetId",
                    new { hash, assetId = _assetId });
            }
        }
        var legacy = Request(15, 0, true, Now.AddHours(-3));
        Assert.Equal(StatusCodes.Status409Conflict, Unpack(await PutAsync(legacy)).Status);
        var unverified = Assert.Single(await _states.GetPendingAsync(ProfileId));
        Assert.False(unverified.SameVersion);
        Assert.Null(unverified.Current);
        Assert.False(await _states.ResolveAsync(ProfileId, _assetId, unverified.Id, 0, true));
        Assert.True(await _states.ResolveAsync(ProfileId, _assetId, unverified.Id, 0, false));

        var verified = Request(75, 0, true, Now.AddHours(-1)) with { ExpectedContentHash = "new-file" };
        var accepted = Unpack(await PutAsync(verified, device: Guid.NewGuid())).State!;
        Assert.False(accepted.ProgressConflictPending);
        var retried = Unpack(await PutAsync(legacy)).State!;
        Assert.False(retried.ProgressConflictPending);
        var stale = Unpack(await PutAsync(Request(25, 1, true, Now))).State!;
        Assert.True(stale.ProgressConflictPending);
        Assert.Equal(75, stale.ProgressPct);
        Assert.False(Assert.Single(await _states.GetPendingAsync(ProfileId)).SameVersion);
        Assert.Single(History());
    }

    [Theory]
    [InlineData("epubcfi(/6/14[chapter]!/4/2/6/1:21[private])", "/6/14!/4/2/6/1:21")]
    [InlineData("epubcfi(/6/14!/4/2/6,/1:20,/1:30)", "/6/14!/4/2/6,/1:20,/1:30")]
    [InlineData("foreign-opaque-location", null)]
    public void ChoiceExposesOnlyNumericTextCoordinates(string locator, string? expected)
    {
        var point = ProgressEndpoints.Point(new UserState { ExtendedProperties = new() { ["cfi"] = locator } });
        Assert.Equal(expected, point.TextPosition);
    }

    [Fact]
    public async Task DifferentVersionCannotOverwriteOrReuseAPercentage()
    {
        await SeedServerStateAsync(40, Now);
        await PutAsync(Request(40, 1, true, Now) with { ExpectedContentHash = "other-file" });
        var conflict = Assert.Single(await _states.GetPendingAsync(ProfileId));
        Assert.False(conflict.SameVersion);
        Assert.False(await _states.ResolveAsync(ProfileId, _assetId, conflict.Id, 1, true));
        Assert.Single(await _states.GetPendingAsync(ProfileId));
    }

    [Fact]
    public async Task PutProgress_ALaterServerRecord_KeepsTheServerState_AndAnswersWithIt()
    {
        var serverAt = Now.AddMinutes(-10);
        await SeedServerStateAsync(progress: 40, updatedAt: serverAt);

        var (status, state) = Unpack(await PutAsync(Request(80, expectedRevision: 0, offline: true, Now.AddHours(-1))));

        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.Equal(40, state!.ProgressPct);
        Assert.Equal(1, state.Revision);
        var stored = (await _states.GetAsync(ProfileId, _assetId))!;
        Assert.Equal(40, stored.ProgressPct);
        Assert.Equal(1, stored.Revision);
        Assert.Equal(serverAt, stored.LastAccessed);
    }

    [Fact]
    public async Task PutProgress_AnEqualTimestamp_KeepsTheServerRecord()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddMinutes(-5));

        var (_, state) = Unpack(await PutAsync(Request(80, expectedRevision: 0, offline: true, Now.AddMinutes(-5))));

        Assert.Equal(40, state!.ProgressPct);
        Assert.Equal(40, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);
    }

    [Fact]
    public async Task PutProgress_AStaleRevisionIsStillRejected_WithoutTheOfflineFlag_OrWithoutATimestamp()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddHours(-1));

        // Not offline: the timestamp is ignored, so a later one cannot be used to get around the revision check.
        var plain = Unpack(await PutAsync(Request(80, expectedRevision: 0, offline: false, Now.AddMinutes(-10))));
        // Offline but nothing to compare: nothing can decide which record is later.
        var noTimestamp = Unpack(await PutAsync(Request(80, expectedRevision: 0, offline: true, null)));

        Assert.Equal(StatusCodes.Status409Conflict, plain.Status);
        Assert.Equal(StatusCodes.Status409Conflict, noTimestamp.Status);
        Assert.Equal(40, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);
    }

    [Fact]
    public async Task PutProgress_ANormalWriteWithTheCurrentRevision_IsUnchanged_AndStampsTheServerClock()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddHours(-1));

        var (status, state) = Unpack(await PutAsync(Request(55, expectedRevision: 1, offline: false, Now.AddDays(-30))));

        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.Equal(55, state!.ProgressPct);
        Assert.Equal(Now.UtcDateTime, state.LastAccessed);
    }

    [Fact]
    public async Task PutProgress_AFutureClientTimestamp_IsClampedToTheServerClock()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddHours(-1));

        var (status, state) = Unpack(await PutAsync(Request(90, expectedRevision: 1, offline: true, Now.AddDays(3))));

        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.Equal(90, state!.ProgressPct);
        // Recorded as the server's now, not three days ahead, so a later write from another device still wins.
        Assert.Equal(Now, (await _states.GetAsync(ProfileId, _assetId))!.LastAccessed);
    }

    [Fact]
    public async Task PutProgress_AnAppliedOfflineReplay_WritesOneHistoryEntryAtTheClientTime()
    {
        var recordedAt = Now.AddHours(-2);

        await PutAsync(Request(25, expectedRevision: 0, offline: true, recordedAt));

        var entry = Assert.Single(History());
        Assert.Equal("Played", entry.Experience);
        Assert.Equal(25, entry.Progress);
        Assert.Equal(recordedAt, DateTimeOffset.Parse(entry.UpdatedAt));
        Assert.Equal(recordedAt, DateTimeOffset.Parse(entry.StartedAt));
        Assert.EndsWith("+00:00", entry.UpdatedAt);
        Assert.StartsWith("offline:", entry.Key);
    }

    [Fact]
    public async Task PutProgress_ReplayingTheIdenticalOfflineRequestThreeTimes_KeepsOneHistoryEntry()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddHours(-1));
        var request = Request(80, expectedRevision: 1, offline: true, Now.AddMinutes(-10));

        foreach (var _ in Enumerable.Range(0, 3))
        {
            Assert.Equal(StatusCodes.Status200OK, Unpack(await PutAsync(request)).Status);
        }

        Assert.Single(History());
        Assert.Equal(80, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);
    }

    [Fact]
    public async Task PutProgress_ARetryWithTheRevisionTheFirstWriteProduced_StillKeepsOneHistoryEntry()
    {
        var request = Request(30, expectedRevision: 0, offline: true, Now.AddMinutes(-30));
        await PutAsync(request);

        // A lost response: the app retries, then sends the revision the first write produced.
        await PutAsync(request);
        await PutAsync(request with { ExpectedRevision = 1 });

        Assert.Single(History());
    }

    [Fact]
    public async Task PutProgress_AFutureClientTimestamp_IsHistoryAtTheServerClock_AndARetryStaysOneEntry()
    {
        var request = Request(90, expectedRevision: 0, offline: true, Now.AddDays(3));

        await PutAsync(request);
        await PutAsync(request);

        var entry = Assert.Single(History());
        Assert.Equal(Now, DateTimeOffset.Parse(entry.UpdatedAt));
    }

    [Fact]
    public async Task PutProgress_DifferentDevicesOrSeconds_AreDifferentPlays()
    {
        var at = Now.AddMinutes(-20);
        await PutAsync(Request(10, 0, offline: true, at), device: Device);
        await PutAsync(Request(20, 1, offline: true, at.AddMilliseconds(400)), device: Device); // same second, same play
        await PutAsync(Request(30, 2, offline: true, at.AddMilliseconds(500)), device: Guid.NewGuid()); // another device
        await PutAsync(Request(40, 3, offline: true, at.AddMilliseconds(1500)), device: Device); // a later play

        Assert.Equal(3, History().Count);
    }

    [Fact]
    public async Task PutProgress_AnIgnoredOlderReplay_WritesNoHistory()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddMinutes(-10));

        await PutAsync(Request(80, expectedRevision: 0, offline: true, Now.AddHours(-1)));
        await PutAsync(Request(80, expectedRevision: 0, offline: true, Now.AddMinutes(-10)));

        Assert.Empty(History());
    }

    [Fact]
    public async Task PutProgress_OrdinaryWrites_AndAnOfflineReplayWithoutProgress_WriteNoOfflineHistory()
    {
        await PutAsync(Request(25, expectedRevision: 0, offline: false, Now.AddHours(-2)));
        await PutAsync(Request(25, expectedRevision: 1, offline: true, Now.AddHours(-2)), pairedApp: false);
        await PutAsync(Request(25, expectedRevision: 2, offline: true, null));
        var other = SeedAsset();
        await PutAsync(Request(0, expectedRevision: 0, offline: true, Now.AddHours(-1)), asset: other);

        Assert.Empty(History());
        Assert.Empty(History(other));
    }

    [Fact]
    public async Task PutProgress_AnOfflineReplayThatNamesItsOwnSession_UsesThatSessionAsTheKey()
    {
        var body = new ProgressUpdateRequest(null, 55, new Dictionary<string, string> { ["reader_session_id"] = "device-session-1" })
        { ExpectedRevision = 0, Offline = true, ClientTimestamp = Now.AddHours(-1) };

        await PutAsync(body);
        await PutAsync(body);

        var entry = Assert.Single(History());
        Assert.Equal($"offline:{Device:N}:reader_session_id:device-session-1", entry.Key);
        Assert.Equal("Read", entry.Experience);
    }

    [Fact]
    public async Task PutProgress_AFirstOfflineWrite_CreatesTheRecordAtTheDevicesTime()
    {
        var recordedAt = Now.AddHours(-2);

        var (status, state) = Unpack(await PutAsync(Request(25, expectedRevision: 0, offline: true, recordedAt)));

        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.Equal(1, state!.Revision);
        Assert.Equal(recordedAt, (await _states.GetAsync(ProfileId, _assetId))!.LastAccessed);
    }

    private Task<IResult> PutAsync(ProgressUpdateRequest body, bool pairedApp = true, Guid? asset = null, Guid? device = null) =>
        ProgressEndpoints.PutProgressAsync(asset ?? _assetId, body, ProfileId, Now, pairedApp, device ?? Device, _states, _assets, default);

    private static readonly Guid Device = Guid.Parse("00000000-0000-0000-0000-0000000000d1");

    private List<(string Key, string Experience, string StartedAt, string UpdatedAt, double Progress)> History(Guid? asset = null)
    {
        using var connection = _database.CreateConnection();
        return connection.Query<(string, string, string, string, double)>(
            "SELECT session_key, experience, started_at, updated_at, progress_pct FROM consumption_history WHERE asset_id = @asset ORDER BY updated_at;",
            new { asset = asset ?? _assetId }).AsList();
    }

    private static ProgressUpdateRequest Request(double progress, long expectedRevision, bool offline, DateTimeOffset? clientTimestamp) =>
        new(null, progress, null) { ExpectedRevision = expectedRevision, Offline = offline, ClientTimestamp = clientTimestamp };

    private static (int Status, UserStateResponse? State) Unpack(IResult result) =>
        (((IStatusCodeHttpResult)result).StatusCode ?? StatusCodes.Status200OK, (result as IValueHttpResult)?.Value as UserStateResponse);

    private async Task SeedServerStateAsync(double progress, DateTimeOffset updatedAt) =>
        await _states.SaveAsync(new UserState
        {
            Revision = 0,
            UserId = ProfileId,
            AssetId = _assetId,
            ContentHash = _assetId.ToString("N"),
            ProgressPct = progress,
            LastAccessed = updatedAt,
            ExtendedProperties = [],
        });

    private Guid SeedAsset()
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works (id, media_type) VALUES (@workId, 'Movies');", new { workId });
        connection.Execute("INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);", new { editionId, workId });
        connection.Execute("""
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status)
            VALUES (@assetId, @editionId, @hash, @path, 'Normal');
            """, new { assetId, editionId, hash = assetId.ToString("N"), path = Path.Combine(Path.GetTempPath(), "offline-source.mp4") });
        return assetId;
    }

    public void Dispose()
    {
        _database.Dispose();
        foreach (var path in new[] { _databasePath, $"{_databasePath}-wal", $"{_databasePath}-shm" })
        {
            try { File.Delete(path); } catch (IOException) { /* a pooled handle may still be closing; the temp file is disposable */ }
        }
    }

    [Fact]
    public async Task PutProgress_OfflineFromAnyoneButAPairedApp_IsAnOrdinaryRequest()
    {
        await SeedServerStateAsync(progress: 40, updatedAt: Now.AddHours(-1));

        // A stale revision is rejected as before, even with a later timestamp: the offline flag is not honoured.
        var stale = Unpack(await PutAsync(Request(80, expectedRevision: 0, offline: true, Now.AddMinutes(-10)), pairedApp: false));
        Assert.Equal(StatusCodes.Status409Conflict, stale.Status);
        Assert.Equal(40, (await _states.GetAsync(ProfileId, _assetId))!.ProgressPct);

        // A current revision is an ordinary write stamped with the server clock, not the supplied time.
        var current = Unpack(await PutAsync(Request(55, expectedRevision: 1, offline: true, Now.AddDays(-2)), pairedApp: false));
        Assert.Equal(StatusCodes.Status200OK, current.Status);
        Assert.Equal(Now, (await _states.GetAsync(ProfileId, _assetId))!.LastAccessed);
    }

    [Fact]
    public void Heartbeat_OfflineFieldsCountOnlyForAPairedApp()
    {
        var beat = new MediaEngine.Contracts.Playback.PlayerHeartbeatDto { Offline = true, ClientTimestamp = Now };
        var paired = new MediaEngine.Domain.Authorization.RequestAuthority(
            MediaEngine.Domain.Authorization.PrincipalKind.DelegatedUserClient, true, Guid.NewGuid(), ProfileId, DeviceId: Guid.NewGuid());
        var browser = new MediaEngine.Domain.Authorization.RequestAuthority(
            MediaEngine.Domain.Authorization.PrincipalKind.Human, true, Guid.NewGuid(), ProfileId, DeviceId: Guid.NewGuid());
        var service = new MediaEngine.Domain.Authorization.RequestAuthority(
            MediaEngine.Domain.Authorization.PrincipalKind.ServiceApplication, true);

        Assert.Equal(paired.DeviceId!.Value.ToString("N"), OfflineProgressSyncPolicy.ForCaller(beat with { DeviceId = "spoof" }, paired).DeviceId);
        foreach (var caller in new[] { browser, service })
        {
            var treated = OfflineProgressSyncPolicy.ForCaller(beat, caller);
            Assert.False(treated.Offline);
            Assert.Null(treated.ClientTimestamp);
        }
    }

    [Fact]
    public async Task PutProgress_AClientOffset_IsStoredAsUtc_AndSortsByTheInstant()
    {
        var other = SeedAsset();
        // 11:00 at +05:00 is 06:00Z, earlier than the 08:00Z record on the other asset, though "11:00" sorts after "08:00" as text.
        var earlier = new DateTimeOffset(2030, 6, 1, 11, 0, 0, TimeSpan.FromHours(5));
        await PutAsync(Request(30, expectedRevision: 0, offline: true, earlier));
        await _states.SaveAsync(new UserState
        {
            Revision = 0,
            UserId = ProfileId,
            AssetId = other,
            ContentHash = "hash",
            ProgressPct = 10,
            LastAccessed = new DateTimeOffset(2030, 6, 1, 8, 0, 0, TimeSpan.Zero),
            ExtendedProperties = [],
        });

        using var connection = _database.CreateConnection();
        var stored = connection.Query<string>("SELECT last_accessed FROM user_states ORDER BY last_accessed;").AsList();

        Assert.All(stored, text => Assert.EndsWith("+00:00", text));
        Assert.StartsWith("2030-06-01T06:00:00", stored[0]);
        Assert.StartsWith("2030-06-01T08:00:00", stored[1]);
        Assert.Equal(earlier, (await _states.GetAsync(ProfileId, _assetId))!.LastAccessed);
    }
}
