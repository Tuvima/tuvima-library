using System.Globalization;
using Dapper;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>The devices Library knows about, as a test says they are: each one's last reported abilities.</summary>
internal sealed class StubKnownDevices : IKnownDevicePlayback
{
    public List<ClientCapabilitiesDto> Devices { get; } = [];

    public Task<IReadOnlyList<ClientCapabilitiesDto>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ClientCapabilitiesDto>>([.. Devices]);
}

/// <summary>Remembers which copies were asked to stop.</summary>
internal sealed class SpyJobControl : IMobileVersionJobControl
{
    public List<(Guid AssetId, string Label)> Cancelled { get; } = [];

    public bool CancelRunning(Guid assetId, string label)
    {
        Cancelled.Add((assetId, label));
        return true;
    }
}

/// <summary>Nobody is watching, nothing is being scanned, and "Run now" is just a switch the test can read.</summary>
internal sealed class NobodyBusyActivity : IMobileVersionActivity
{
    public bool IsSomeonePlaying => false;

    public bool IsIngesting => false;

    public int RunningCount => 0;

    public bool RunNowActive { get; private set; }

    public void SetRunNow(bool active) => RunNowActive = active;
}

/// <summary>No profiles: nobody has anything on My List.</summary>
internal sealed class EmptyProfiles : IProfileRepository
{
    public Task<IReadOnlyList<Profile>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Profile>>([]);

    public Task<Profile?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Profile?>(null);

    public Task<bool> UpdateAsync(Profile profile, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>Remembers every notification the clean-up published.</summary>
internal sealed class SpyNotifications : INotificationPublisher
{
    public List<NotificationRequest> Published { get; } = [];

    /// <summary>Runs when a notification is published, so a test can change things between a plan and its removals.</summary>
    public Action<NotificationRequest>? OnPublish { get; set; }

    public void Publish(NotificationRequest request)
    {
        Published.Add(request);
        OnPublish?.Invoke(request);
    }
}

/// <summary>Remembers every activity line the clean-up wrote.</summary>
internal sealed class SpyActivityLog : ISystemActivityRepository
{
    public List<SystemActivityEntry> Entries { get; } = [];

    public Task LogAsync(SystemActivityEntry entry, CancellationToken ct = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SystemActivityEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SystemActivityEntry>>([.. Entries]);

    public Task<int> PruneOlderThanAsync(int retentionDays, CancellationToken ct = default) => Task.FromResult(0);

    public Task<long> CountAsync(CancellationToken ct = default) => Task.FromResult((long)Entries.Count);

    public Task<IReadOnlyList<SystemActivityEntry>> GetRecentByTypesAsync(IReadOnlyList<string> actionTypes, int limit = 50, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SystemActivityEntry>>([.. Entries.Where(entry => actionTypes.Contains(entry.ActionType))]);

    public Task<IReadOnlyList<SystemActivityEntry>> GetRecentByProfileAsync(Guid profileId, int limit = 50, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SystemActivityEntry>>([]);

    public Task<(IReadOnlyList<SystemActivityEntry> Items, int Total)> QueryAsync(
        IReadOnlyList<string> actionTypes, string? search, int offset, int limit, string? mediaType = null, CancellationToken ct = default) =>
        Task.FromResult<(IReadOnlyList<SystemActivityEntry>, int)>(([.. Entries], Entries.Count));
}

internal sealed class WorldClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Set(DateTimeOffset moment) => _now = moment;
}

/// <summary>A film under "films" is in a Managed folder; one under "old-films" is in a Read-only folder.</summary>
internal sealed class WorldFolders : ILibraryFolderResolver
{
    public LibraryFolderEntry? ResolveById(string libraryId) => null;

    public LibraryFolderEntry? ResolveForPath(string absolutePath) => ResolveSourceForPath(absolutePath)?.Library;

    public string? ResolveSourcePath(string absolutePath) => ResolveSourceForPath(absolutePath)?.Source.Path;

    public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath)
    {
        var separator = Path.DirectorySeparatorChar;
        var readOnly = absolutePath.Contains($"{separator}old-films{separator}", StringComparison.OrdinalIgnoreCase);
        var managed = !readOnly && absolutePath.Contains($"{separator}films{separator}", StringComparison.OrdinalIgnoreCase);
        if (!managed && !readOnly)
        {
            return null;
        }

        return new ResolvedLibrarySource(
            new LibraryFolderEntry { Id = "films", Name = "Films" },
            new LibrarySourceEntry
            {
                Id = "source",
                Path = Path.GetDirectoryName(absolutePath) ?? string.Empty,
                ManagementMode = managed ? LibrarySourceManagementModes.ManagedByTuvima : LibrarySourceManagementModes.ExistingLibrary,
                AccessMode = managed ? LibrarySourceAccessModes.Writable : LibrarySourceAccessModes.ReadOnly,
            });
    }
}

/// <summary>This computer is "box"; the measured speeds are whatever the test saved.</summary>
internal sealed class WorldReadiness(ConversionSpeedMeasurementRepository measurements) : IMobileVersionMeasurementRunner, IMeasurementReadiness
{
    public bool IsMeasuring => false;

    public string CurrentFingerprint => "box";

    public Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<MeasurementOutcome> MeasureAsync(CancellationToken cancellationToken) => Task.FromResult(MeasurementOutcome.Failed("spy"));

    public Task<bool> RemeasureIfHardwareChangedAsync(CancellationToken cancellationToken) => Task.FromResult(false);

    public async Task<MeasurementReadinessSnapshot> GetAsync(CancellationToken cancellationToken) =>
        MeasurementReadinessSnapshot.From(await measurements.ListAsync(cancellationToken), CurrentFingerprint, IsMeasuring);
}

/// <summary>A real temp data store and config folder holding films, for the extra versions (High, rules, clean-up) tests.</summary>
internal sealed class ExtrasWorld : IDisposable
{
    public static readonly DateTimeOffset InWindow = new(2026, 12, 2, 2, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Daytime = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    public const string ActionGenre = "Action";
    public const string ComedyGenre = "Comedy";

    private static readonly Guid TestProvider = Guid.Parse("00000000-0000-0000-0000-0000000000aa");

    private int _films;

    public ExtrasWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), $"tuvima_mobile_extras_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(Root, "config"));
        Directory.CreateDirectory(Path.Combine(Root, "films"));
        Directory.CreateDirectory(Path.Combine(Root, "old-films"));
        DapperConfiguration.Configure();
        Database = new DatabaseConnection(Path.Combine(Root, "library.db"));
        Database.InitializeSchema();
        Database.RunStartupChecks();
        Configuration = new ConfigurationDirectoryLoader(Path.Combine(Root, "config"));
        Configuration.SaveCore(new CoreConfiguration { LibraryRoot = Root });
        Versions = new MediaVersionRepository(Database);
        Measurements = new ConversionSpeedMeasurementRepository(Database);
        Store = new MobileVersionSettingsService(Configuration, NullLogger<MobileVersionSettingsService>.Instance);
        Readiness = new WorldReadiness(Measurements);
        Clock = new WorldClock(Daytime);
    }

    public string Root { get; }

    public DatabaseConnection Database { get; }

    public ConfigurationDirectoryLoader Configuration { get; }

    public MediaVersionRepository Versions { get; }

    public ConversionSpeedMeasurementRepository Measurements { get; }

    public MobileVersionSettingsService Store { get; }

    public WorldReadiness Readiness { get; }

    public WorldClock Clock { get; }

    public WorldFolders Folders { get; } = new();

    public StubKnownDevices Devices { get; } = new();

    public NobodyBusyActivity Activity { get; } = new();

    public MobileVersionFolderPolicy Policy() => new(Folders, Configuration);

    public HighVersionRuleMatcher Matcher() => new(Database, new EmptyProfiles(), Clock);

    public MobileVersionQueueingService Queueing() => new(
        Versions, Store, Policy(), Matcher(), Devices, Clock, NullLogger<MobileVersionQueueingService>.Instance);

    public MobileVersionStatusService Status(IMobileVersionJobControl? jobs = null, IMobileVersionActivity? activity = null) => new(
        Store, Versions, Readiness, Readiness, Configuration, Folders, Clock, activity ?? Activity, Devices, Matcher(),
        jobs ?? new SpyJobControl(), new MobileVersionCleanupReader(Versions, Configuration));

    public MobileVersionCleanupService Cleanup(SpyNotifications notifications, SpyActivityLog log) => new(
        Versions, Store, new MobileVersionCleanupReader(Versions, Configuration), Policy(), notifications, log, Clock,
        NullLogger<MobileVersionCleanupService>.Instance);

    /// <summary>This computer converts both qualities at the given times real time.</summary>
    public void Measured(double timesRealTime = 4)
    {
        Measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.Mobile, timesRealTime, InWindow)).GetAwaiter().GetResult();
        Measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.High, timesRealTime, InWindow)).GetAwaiter().GetResult();
    }

    /// <summary>The storage limit for copies, in whole gigabytes.</summary>
    public void LimitGb(int gigabytes) =>
        Configuration.SaveTranscoding(new TranscodingSettings { ShadowStorageLimitGb = gigabytes });

    public static MediaVersionRow Row(Guid assetId, string label, string state, DateTimeOffset? createdAt = null) => new(
        Guid.NewGuid(), assetId, label, state, null, 0, 0, null, null, null, null, createdAt ?? Daytime, null, null, false, false, null, null, 0);

    /// <summary>A shown film with its picture facts, in a Managed folder unless <paramref name="managed"/> is false.</summary>
    public (Guid WorkId, Guid AssetId, string Path) SeedFilm(
        string? title = null, bool managed = true, int height = 2160, string codec = "hevc", double durationSeconds = 7200,
        DateTimeOffset? presentedAt = null, string? genre = null, bool createFile = false)
    {
        title ??= $"Film {++_films}";
        var path = Path.Combine(Root, managed ? "films" : "old-films", $"{title} (2020).mkv");
        if (createFile)
        {
            File.WriteAllText(path, "film");
        }

        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        var added = (presentedAt ?? Daytime).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        using var connection = Database.CreateConnection();
        connection.Execute(
            "INSERT INTO works(id, media_type, work_kind, ready_at) VALUES (@work, 'Movies', 'standalone', @added);", new { work, added });
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status, presented_at) VALUES (@asset, @edition, @hash, @path, 'Normal', @added);",
            new { asset, edition, hash = asset.ToString("N"), path, added });
        Canonical(connection, work, "title", title);
        Canonical(connection, asset, "video_height", height.ToString(CultureInfo.InvariantCulture));
        Canonical(connection, asset, "video_codec", codec);
        connection.Execute(
            "INSERT INTO playback_inspection_cache(asset_id, source_hash, inspected_at, duration_secs) VALUES (@asset, 'h', @added, @durationSeconds);",
            new { asset, added, durationSeconds });

        // The claim that dates "added in the last N days": the Collections rule reads the first claim of the film's file.
        connection.Execute(
            "INSERT OR IGNORE INTO metadata_providers(id, name, version, is_enabled) VALUES (@provider, 'extras-test', '1', 1);", new { provider = TestProvider });
        connection.Execute(
            "INSERT INTO metadata_claims(id, entity_id, provider_id, claim_key, claim_value, claimed_at) VALUES (@id, @asset, @provider, 'title', @title, @added);",
            new { id = Guid.NewGuid(), asset, provider = TestProvider, title, added });
        if (genre is not null)
        {
            connection.Execute(
                "INSERT INTO canonical_value_arrays(entity_id, key, ordinal, value) VALUES (@work, 'genre', 0, @genre);",
                new { work, genre });
        }

        return (work, asset, path);
    }

    private static void Canonical(System.Data.IDbConnection connection, Guid entity, string key, string value) =>
        connection.Execute(
            "INSERT INTO canonical_values(entity_id, key, value, last_scored_at) VALUES (@entity, @key, @value, '2026-01-01T00:00:00Z');",
            new { entity, key, value });

    public void Dispose()
    {
        Database.Dispose();
        Configuration.Dispose();
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
            // A temp folder that cannot be removed is cleaned up by the operating system later.
        }
    }
}
