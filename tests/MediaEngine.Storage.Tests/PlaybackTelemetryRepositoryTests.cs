using Dapper;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Playback;
using MediaEngine.Storage.Playback;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests;

public sealed class PlaybackTelemetryRepositoryTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima-telemetry-{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly PlaybackTelemetryRepository _repository;
    private readonly ApplicationEventRepository _events;
    private readonly DateTimeOffset _start = new(2026, 9, 9, 12, 0, 0, TimeSpan.Zero);

    public PlaybackTelemetryRepositoryTests()
    {
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _repository = new PlaybackTelemetryRepository(_database, new ApplicationEventOutboxWriter());
        _events = new ApplicationEventRepository(_database);
    }

    [Fact]
    public async Task Lifecycle_DeduplicatesSequencesSeparatesSeeksAndAtomicallyEmitsTransitions()
    {
        var identity = Seed("Movies");
        var session = Guid.NewGuid();
        var started = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start, 0, sequence: 1)));
        Assert.True(started.WasCreated);

        var duplicate = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(5), 8, sequence: 1)));
        Assert.True(duplicate.WasIgnored);

        var paused = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(10), 10, sequence: 2,
                state: PlaybackTelemetryStates.Paused)));
        Assert.Equal(10, paused.Session.PlayedDurationSeconds, 3);
        Assert.Equal(10, paused.CreditedSeconds);
        var resumed = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(11), 10, sequence: 3)));
        Assert.Equal(10, resumed.Session.PlayedDurationSeconds, 3);

        var sought = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(12), 590, sequence: 4, explicitSeek: true)));
        Assert.Equal(10, sought.Session.PlayedDurationSeconds, 3);
        Assert.Equal(0, sought.CreditedSeconds);
        var completed = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(22), 600, sequence: 5,
                duration: 600, ended: true)));
        Assert.Equal(PlaybackTelemetryStates.Completed, completed.Session.State);
        Assert.Equal(20, completed.Session.PlayedDurationSeconds, 3);

        var events = await _events.ReadAfterAsync(0, 20);
        Assert.Equal(
            ["playback.started", "playback.paused", "playback.started", "playback.completed"],
            events.Select(value => value.EventType));
        Assert.All(events, value =>
        {
            Assert.Equal(identity.LibraryId, value.Subject.LibraryId);
            Assert.Equal(identity.ProfileId, value.Subject.ProfileId);
            Assert.Equal(identity.Feature, value.Subject.FeatureId);
            Assert.Equal(completed.Session.Id.ToString("D"), value.Subject.Id);
        });
    }

    [Fact]
    public async Task NoSequenceReplay_DoesNotCreditStationaryOrOutOfOrderObservations()
    {
        var identity = Seed("Music");
        var session = Guid.NewGuid();
        await _repository.ObserveAsync(Observation(identity, session, _start, 50));
        var sameTime = Assert.Single(await _repository.ObserveAsync(Observation(identity, session, _start, 55)));
        Assert.True(sameTime.WasIgnored);
        var stationary = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(10), 50)));
        Assert.Equal(0, stationary.Session.PlayedDurationSeconds);
        var progressed = Assert.Single(await _repository.ObserveAsync(
            Observation(identity, session, _start.AddSeconds(20), 60)));
        Assert.Equal(10, progressed.Session.PlayedDurationSeconds, 3);
    }

    [Fact]
    public async Task StaleClosureUsesLastObservationAndKeepsBothTheClosedAndTheActiveRows()
    {
        var old = Seed("Movies");
        var active = Seed("Movies");
        await _repository.ObserveAsync(Observation(old, Guid.NewGuid(), _start, 0));
        await _repository.ObserveAsync(Observation(active, Guid.NewGuid(), _start.AddDays(2), 0));

        var closed = Assert.Single(await _repository.CloseStaleAsync(_start.AddMinutes(2)));
        Assert.Equal(PlaybackCompletionReasons.Stale, closed.Session.CompletionReason);
        Assert.Equal(_start, closed.Session.EndedAt);

        using var connection = _database.CreateConnection();
        Assert.Equal(1, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM playback_telemetry_sessions WHERE ended_at IS NULL;"));
        Assert.Equal(1, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM playback_telemetry_sessions WHERE ended_at IS NOT NULL;"));
    }

    [Fact]
    public async Task ExplicitTakeoverClosesActiveSessionAndWritesStoppedEventInSameTransaction()
    {
        var identity = Seed("Movies");
        var playerSession = Guid.NewGuid();
        await _repository.ObserveAsync(Observation(identity, playerSession, _start, 12));

        var closed = await _repository.CloseAsync(
            playerSession, _start.AddSeconds(1), PlaybackCompletionReasons.Takeover);

        Assert.NotNull(closed);
        Assert.Equal(PlaybackCompletionReasons.Takeover, closed.Session.CompletionReason);
        Assert.Equal(PlaybackTelemetryStates.Stopped, closed.Session.State);
        Assert.Equal(["playback.started", "playback.stopped"],
            (await _events.ReadAfterAsync(0, 10)).Select(value => value.EventType));
    }

    [Fact]
    public async Task InvalidFloatingPointValuesAreRejectedBeforeSqlite()
    {
        var identity = Seed("Movies");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _repository.ObserveAsync(
            Observation(identity, Guid.NewGuid(), _start, double.NaN)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _repository.ObserveAsync(
            Observation(identity, Guid.NewGuid(), _start, 0, duration: double.PositiveInfinity)));
    }

    private PlaybackTelemetryObservation Observation(
        SeededIdentity value,
        Guid session,
        DateTimeOffset at,
        double position,
        long? sequence = null,
        string state = PlaybackTelemetryStates.Playing,
        double? duration = null,
        bool explicitSeek = false,
        bool ended = false) => new(
            session, value.AccountId, value.ProfileId, null, null, Guid.NewGuid(), value.AssetId,
            value.LibraryId, value.Feature, value.MediaType, state, at, position, duration, sequence,
            1d, explicitSeek, ended, null, new(PlaybackTelemetryDeliveryModes.DirectPlay), new("web"));

    [Fact]
    public async Task DeliveryHistory_FollowsPersonalDeletionAndVaultAndNeverReplaysAnOldQueueAfterOff()
    {
        var identity = Seed("Movies");
        var session = Assert.Single(await _repository.ObserveAsync(Observation(identity, Guid.NewGuid(), _start, 0, 1))).Session;
        var store = new DeliveryHistoryStore(_database);
        using var db = _database.CreateConnection();
        var now = _start.ToUnixTimeMilliseconds();
        var interval = new DeliveryInterval(session.Id, now, now + 1000, true, "unknown");
        var parameters = new { session.Id, session.ProfileId, session.AssetId, library = session.LibraryId.ToString("D") };
        void SeedActivity() => db.Execute("""
            INSERT INTO personal_activity(id,profile_id,asset_id,kind,telemetry_session_id,started_at,media_type,title)
            VALUES(@Id,@ProfileId,@AssetId,'watch',@Id,'2026-09-09','Movies','Test title');
            """, parameters);
        List<DeliveryRow> Rows() => store.Read(now, now + 30000, now + 30000, "watch", default).Rows;
        SeedActivity();
        Assert.Empty(Rows());
        await store.AppendAsync([interval, interval], now + 1000, true, default);
        var row = Assert.Single(Rows());
        Assert.Equal("Test title", row.Title);
        Assert.True(row.IsStart);
        Assert.Equal(session.ProfileId, row.ProfileId);
        db.Execute("DELETE FROM personal_activity WHERE id=@Id;", parameters);
        Assert.Equal(0, db.ExecuteScalar<int>("SELECT COUNT(*) FROM delivery_intervals"));
        SeedActivity();
        await store.AppendAsync([interval], now + 1000, false, default);
        await store.SetRetentionAsync(0, now + 2000, default);
        await store.SetRetentionAsync(7, now + 3000, default);
        await store.AppendAsync([interval], now + 4000, false, default);
        Assert.Empty(Rows());
        await store.AppendAsync([interval with { StartMs = now + 4000, EndMs = now + 5000 }], now + 5000, false, default);
        Assert.Single(Rows());
        await store.SetRetentionAsync(1, now + 86410000, default);
        Assert.Empty(Rows());
        await store.SetRetentionAsync(30, now + 86410000, default);
        await store.AppendAsync([interval with { StartMs = now + 86411000, EndMs = now + 86412000 }], now + 86412000, false, default);
        List<DeliveryRow> Latest() => store.Read(now, now + 86500000, now + 86500000, "watch", default).Rows;
        Assert.Single(Latest());
        db.Execute("""
            INSERT INTO vault_libraries(library_id,adults_confirmed_at,created_at,updated_at)
            VALUES(@library,'2026-09-09','2026-09-09','2026-09-09');
            """, parameters);
        Assert.Empty(Latest());
    }

    private SeededIdentity Seed(
        string mediaType,
        Guid? accountId = null,
        Guid? profileId = null,
        Guid? libraryId = null)
    {
        var account = accountId ?? Guid.NewGuid();
        var profile = profileId ?? Guid.NewGuid();
        var library = libraryId ?? Guid.NewGuid();
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("""
            INSERT OR IGNORE INTO profiles(id,display_name,avatar_color,role,created_at)
            VALUES(@profile,'Viewer','#000000','RestrictedProfile',@now);
            INSERT OR IGNORE INTO accounts(id,sign_in_name,normalized_sign_in_name,is_enabled,authorization_version,created_at,updated_at,profile_id)
            VALUES(@account,@email,@normalized,1,1,@now,@now,@profile);
            INSERT INTO works(id,media_type,work_kind,is_catalog_only,ownership)
            VALUES(@work,@mediaType,'standalone',0,'Owned');
            INSERT INTO editions(id,work_id) VALUES(@edition,@work);
            INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,library_id)
            VALUES(@asset,@edition,@hash,@path,@libraryText);
            """, new
        {
            account,
            profile,
            work,
            edition,
            asset,
            mediaType,
            email = $"{account:N}@example.test",
            normalized = $"{account:N}@EXAMPLE.TEST",
            now = _start.ToString("O"),
            hash = asset.ToString("N"),
            path = $"C:/fixtures/{asset:N}.media",
            libraryText = library.ToString("D"),
        });
        var feature = mediaType == "Music" ? AccountFeatureId.Listen : AccountFeatureId.Watch;
        return new(account, profile, asset, library, feature, mediaType);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.ReleaseSqlitePool(_path);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            if (File.Exists(_path + suffix))
            {
                File.Delete(_path + suffix);
            }
        }
    }

    private sealed record SeededIdentity(
        Guid AccountId,
        Guid ProfileId,
        Guid AssetId,
        Guid LibraryId,
        AccountFeatureId Feature,
        string MediaType);
}
