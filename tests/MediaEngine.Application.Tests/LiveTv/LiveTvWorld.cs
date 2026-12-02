using Dapper;
using MediaEngine.Application.LiveTv;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Organise;
using MediaEngine.Storage;
using MediaEngine.Storage.LiveTv;
using MediaEngine.Storage.Secrets;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.LiveTv;

/// <summary>A clock the test moves by hand, so "the program is over" takes no time.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Encrypts by marking, so a test can tell the stored form from the address without a real key.</summary>
internal sealed class MarkingSecretStore : ISecretStore
{
    public string Encrypt(string plaintext) => "enc:" + plaintext;

    public string Decrypt(string ciphertext) => ciphertext.StartsWith("enc:", StringComparison.Ordinal) ? ciphertext[4..] : string.Empty;
}

/// <summary>Reports the free space a test sets, wherever it is asked.</summary>
internal sealed class FakeDiskSpace : IDiskSpaceProbe
{
    public const long Gigabyte = 1024L * 1024 * 1024;

    public long? Free { get; set; } = 500 * Gigabyte;

    public long? FreeBytes(string path) => Free;
}

/// <summary>Answers what a stream holds without opening one.</summary>
internal sealed class FakeLiveStreamProbe : ILiveStreamProbe
{
    public MediaProbeResult? Result { get; set; } = new() { VideoCodec = "h264", AudioCodec = "aac", Height = 1080, Channels = 2 };

    public List<string> Asked { get; } = [];

    public Task<MediaProbeResult?> ProbeAsync(string address, TimeSpan timeout, CancellationToken ct)
    {
        Asked.Add(address);
        return Task.FromResult(Result);
    }
}

/// <summary>Writes a playlist and one piece the way the packager would, then waits to be stopped; or fails, when told to.</summary>
internal sealed class FakeLiveStreamPackager : ILiveStreamPackager
{
    public bool Fail { get; set; }

    public List<LiveStreamRun> Runs { get; } = [];

    public async Task<LiveStreamEnd> RunAsync(LiveStreamRun run, CancellationToken ct)
    {
        Runs.Add(run);
        if (Fail)
        {
            return new LiveStreamEnd(false, "The tuner did not answer.");
        }

        Directory.CreateDirectory(run.Directory);
        await File.WriteAllTextAsync(Path.Combine(run.Directory, ILiveStreamPackager.PlaylistName), "#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4.0,\nseg00001.ts\n", ct);
        await File.WriteAllBytesAsync(Path.Combine(run.Directory, "seg00001.ts"), [1, 2, 3], ct);
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
            // Stopped, as a packager is when the viewer leaves.
        }

        return new LiveStreamEnd(true, null);
    }
}

/// <summary>
/// Stands in for FFmpeg's recorder. By default each call writes some bytes and then waits until stopped; a script may end a call early
/// (a dropped stream) or write nothing.
/// </summary>
internal sealed class FakeStreamRecorder : IStreamRecorder
{
    public int BytesPerCall { get; set; } = 64;

    /// <summary>Called with the call number (from 1); return true to end the call at once as a dropped stream does.</summary>
    public Func<int, bool> EndsAtOnce { get; set; } = _ => false;

    public List<StreamRecordingRequest> Requests { get; } = [];

    public async Task<StreamRecordingResult> RecordAsync(StreamRecordingRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        var call = Requests.Count;
        Directory.CreateDirectory(Path.GetDirectoryName(request.FilePath)!);
        await using (var file = new FileStream(request.FilePath, request.Append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            await file.WriteAsync(new byte[BytesPerCall], CancellationToken.None);
        }

        if (EndsAtOnce(call))
        {
            return new StreamRecordingResult(false, "The stream ended.");
        }

        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose.
        }

        return new StreamRecordingResult(true, null);
    }
}

/// <summary>Keeps the files the Engine hands to ingestion.</summary>
internal sealed class SpyFileIntake : IFileIntake
{
    public bool Fail { get; set; }

    public List<(string Path, string LibraryId, string SourceId)> Queued { get; } = [];

    public Task EnqueueAsync(string path, string libraryId, string sourceId, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new IOException("Ingestion is busy.");
        }

        Queued.Add((path, libraryId, sourceId));
        return Task.CompletedTask;
    }
}

/// <summary>One TV library with one Managed, writable folder; everything outside it belongs to no library.</summary>
internal sealed class FakeLibraryResolver(string folder, bool managed = true, MediaType mediaType = MediaType.TV) : ILibraryFolderResolver
{
    private readonly LibraryFolderEntry _library = new()
    {
        Id = "tv-library",
        Name = "TV Shows",
        MediaTypes = [mediaType],
        Area = LibraryAreas.Watch,
    };

    private readonly LibrarySourceEntry _source = new()
    {
        Id = "tv-source",
        Path = folder,
        ManagementMode = managed ? LibrarySourceManagementModes.ManagedByTuvima : LibrarySourceManagementModes.ExistingLibrary,
        AccessMode = managed ? LibrarySourceAccessModes.Writable : LibrarySourceAccessModes.ReadOnly,
    };

    public LibraryFolderEntry? ResolveById(string libraryId) => libraryId == _library.Id ? _library : null;

    public LibraryFolderEntry? ResolveForPath(string absolutePath) => Covers(absolutePath) ? _library : null;

    public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath) => Covers(absolutePath) ? new ResolvedLibrarySource(_library, _source) : null;

    public string? ResolveSourcePath(string absolutePath) => Covers(absolutePath) ? folder : null;

    private bool Covers(string path) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder), StringComparison.Ordinal);
}

/// <summary>
/// A real temporary data store and the Live TV services wired together with fakes for the tuner, the stream, the disk and ingestion. The
/// only things that are not real are the hardware and the clock.
/// </summary>
internal sealed class LiveTvWorld : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    public const string Address = "http://192.168.1.40:5004/auto/v7.1?token=secret-token-123";

    public LiveTvWorld(string? liveTvJson = null, bool setUp = true)
    {
        Root = Path.Combine(Path.GetTempPath(), $"tuvima-live-tv-app-{Guid.NewGuid():N}");
        var config = Path.Combine(Root, "config");
        Directory.CreateDirectory(config);
        RecordingsFolder = Path.Combine(Root, "tv", "recordings");
        Directory.CreateDirectory(RecordingsFolder);
        File.WriteAllText(
            Path.Combine(config, "live_tv.json"),
            liveTvJson ?? "{\"recording_tick_seconds\":1,\"recording_reconnect_seconds\":0,\"recording_min_file_bytes\":10,\"recording_max_reconnects\":2,\"live_start_timeout_seconds\":5,\"live_probe_timeout_seconds\":1}");
        DapperConfiguration.Configure();
        Database = new DatabaseConnection(Path.Combine(Root, "library.db"));
        Database.InitializeSchema();
        Database.RunStartupChecks();
        Configuration = new ConfigurationDirectoryLoader(config, new ConfigFolderSecretsStore(config, new FileSecretsRootKey(Path.Combine(Root, "data", "root.key"))));
        Clock = new ManualClock(Start);
        Sources = new LiveTvSourceRepository(Database);
        Channels = new LiveTvChannelRepository(Database);
        Guide = new LiveTvGuideRepository(Database);
        Recordings = new LiveTvRecordingRepository(Database);
        Profiles = new ProfileRepository(Database);
        Libraries = new FakeLibraryResolver(Path.Combine(Root, "tv"));
        Paths = new AssetPathService(Path.Combine(Root, "library"), dataRoot: Path.Combine(Root, "data"));
        Ledger = new LiveTvTunerLedger();
        Permissions = new LiveTvRecordingPermissions(Recordings);
        Streams = CreateStreams();
        SettingsService = new LiveTvRecordingSettingsService(Recordings, Libraries, Clock);
        Handoff = new RecordingLibraryHandoff(Intake, SettingsService, Recordings, Clock, NullLogger<RecordingLibraryHandoff>.Instance);
        Booker = new LiveTvRecordingBooker(Recordings, Channels, Sources, Guide, Configuration, Clock);
        Engine = CreateEngine();
        Service = new LiveTvRecordingService(
            Recordings, Channels, Sources, Guide, Permissions, SettingsService, Booker, Engine, Ledger, Profiles, Disk, Configuration, Clock);
        if (setUp)
        {
            SetUpRecordingsAsync().GetAwaiter().GetResult();
        }
    }

    public string Root { get; }

    public string RecordingsFolder { get; }

    public DatabaseConnection Database { get; }

    public IConfigurationLoader Configuration { get; }

    public ManualClock Clock { get; }

    public LiveTvSourceRepository Sources { get; }

    public LiveTvChannelRepository Channels { get; }

    public LiveTvGuideRepository Guide { get; }

    public LiveTvRecordingRepository Recordings { get; }

    public ProfileRepository Profiles { get; }

    public ISecretStore Secrets { get; } = new MarkingSecretStore();

    public FakeDiskSpace Disk { get; } = new();

    public FakeLiveStreamProbe Probe { get; } = new();

    public FakeLiveStreamPackager Packager { get; } = new();

    public FakeStreamRecorder Recorder { get; } = new();

    public SpyFileIntake Intake { get; } = new();

    public FakeLibraryResolver Libraries { get; }

    public AssetPathService Paths { get; }

    public LiveTvTunerLedger Ledger { get; }

    public LiveTvRecordingPermissions Permissions { get; }

    public LiveStreamService Streams { get; }

    public LiveTvRecordingSettingsService SettingsService { get; }

    public RecordingLibraryHandoff Handoff { get; }

    public LiveTvRecordingBooker Booker { get; }

    public LiveTvRecordingEngine Engine { get; private set; }

    public LiveTvRecordingService Service { get; }

    private LiveStreamService CreateStreams() => new(
        Channels, Sources, Guide, Recordings, Permissions, Secrets, Ledger, Probe, Packager, Configuration, Paths, Clock, NullLogger<LiveStreamService>.Instance);

    private LiveTvRecordingEngine CreateEngine() => new(
        Recordings, Channels, Sources, Ledger, Streams, Booker, SettingsService, Handoff, Recorder, Disk, Secrets, Configuration, Clock,
        NullLogger<LiveTvRecordingEngine>.Instance);

    /// <summary>A second engine over the same data store, as after the Engine restarts: nothing in memory, everything on disk.</summary>
    public LiveTvRecordingEngine RestartEngine()
    {
        Engine = CreateEngine();
        return Engine;
    }

    public async Task SetUpRecordingsAsync() => await SettingsService.SetFolderAsync(RecordingsFolder, default);

    public async Task<LiveTvSource> AddSourceAsync(int maxStreams = 1, string name = "Tuner", string kind = LiveTvSourceKinds.NetworkTuner)
    {
        var source = new LiveTvSource
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Name = name,
            DeviceId = kind == LiveTvSourceKinds.NetworkTuner ? Guid.NewGuid().ToString("N")[..8] : null,
            TunerCount = kind == LiveTvSourceKinds.NetworkTuner ? maxStreams : 0,
            MaxStreams = maxStreams,
            PlaylistLocationKind = kind == LiveTvSourceKinds.Iptv ? LiveTvLocationKinds.Address : null,
            CreatedAt = Start,
            UpdatedAt = Start,
        };
        await Sources.AddAsync(source);
        return source;
    }

    private readonly Dictionary<Guid, List<RefreshedChannel>> _feeds = [];

    public async Task<LiveTvChannel> AddChannelAsync(LiveTvSource source, string name = "KABC", string? address = null)
    {
        // A refresh replaces the whole list, so each channel added is applied together with the ones before it.
        if (!_feeds.TryGetValue(source.Id, out var feed))
        {
            _feeds[source.Id] = feed = [];
        }

        feed.Add(new RefreshedChannel("key-" + name, null, null, name, "News", Secrets.Encrypt(address ?? Address)));
        await Channels.ApplyRefreshAsync(source.Id, feed, false, Start, 30);
        return (await Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id, WatchableOnly = true })).Items.Single(channel => channel.OriginalName == name);
    }

    private readonly Dictionary<Guid, List<LiveTvGuideEntry>> _guides = [];

    public async Task AddGuideAsync(LiveTvChannel channel, params LiveTvGuideEntry[] entries)
    {
        // Importing a guide replaces the source's whole guide, so each program added is imported together with the ones before it.
        if (!_guides.TryGetValue(channel.SourceId, out var all))
        {
            _guides[channel.SourceId] = all = [];
        }

        foreach (var entry in entries)
        {
            entry.ChannelId = channel.Id;
            entry.SourceId = channel.SourceId;
            all.Add(entry);
        }

        await Guide.ReplaceAsync(channel.SourceId, LiveTvGuideOrigins.Xmltv, all);
    }

    public static LiveTvGuideEntry Program(string title, DateTimeOffset starts, TimeSpan length, int? season = null, int? episode = null, string? rating = null) => new()
    {
        Origin = LiveTvGuideOrigins.Xmltv,
        Title = title,
        StartsAt = starts,
        EndsAt = starts + length,
        SeasonNumber = season,
        EpisodeNumber = episode,
        ContentRating = rating,
    };

    public Guid AddProfile(string name, bool kids = false, bool administrator = false)
    {
        var id = Guid.NewGuid();
        using var connection = Database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles (id, display_name, role, created_at, is_server_admin) VALUES (@id, @name, @role, datetime('now'), @admin);",
            new { id, name, role = kids ? "RestrictedProfile" : administrator ? "Administrator" : "StandardUser", admin = administrator ? 1 : 0 });
        return id;
    }

    public LiveTvCaller Caller(string name, bool kids = false, bool administrator = false, Func<string?, bool>? allows = null) =>
        new(AddProfile(name, kids, administrator), name, administrator, kids, allows);

    /// <summary>Waits for something that happens on another thread (a recording starting or finishing), up to five seconds.</summary>
    public static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the Engine.");
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        Database.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // A leftover temporary folder is harmless.
        }
    }
}
