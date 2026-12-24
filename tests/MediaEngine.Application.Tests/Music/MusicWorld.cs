using Dapper;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Music;
using MediaEngine.Storage;
using MediaEngine.Storage.Music;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests.Music;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class MusicClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>An analyser a test controls: a fixed vector per asset, and a count of how often it was asked.</summary>
internal sealed class FakeSoundAnalyser(string name = "fake") : ISongSoundAnalyser
{
    public Dictionary<Guid, float[]> Vectors { get; } = [];

    public int Asked { get; private set; }

    public bool IsAvailable => true;

    public string Name => name;

    public Task<float[]?> AnalyseAsync(Guid assetId, CancellationToken ct)
    {
        Asked++;
        return Task.FromResult(Vectors.TryGetValue(assetId, out var vector) ? vector : null);
    }
}

/// <summary>A real temp data store with a small music library, and the real similar-songs and radio services over it.</summary>
internal sealed class MusicWorld : IDisposable
{
    // The real time at the start of the test run: thumbs are stamped with the real clock by the data store.
    public static readonly DateTimeOffset Start = DateTimeOffset.UtcNow;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-music-radio-{Guid.NewGuid():N}");

    public MusicWorld(ISongSoundAnalyser? sound = null, int seed = 7, string? musicRadioJson = null)
    {
        var config = Path.Combine(_root, "config");
        Directory.CreateDirectory(config);
        if (musicRadioJson is not null)
        {
            File.WriteAllText(Path.Combine(config, "music-radio.json"), musicRadioJson);
        }

        DapperConfiguration.Configure();
        Database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        Database.InitializeSchema();
        Database.RunStartupChecks();
        Clock = new MusicClock(Start);
        Configuration = new MusicRadioConfigurationProvider(() => config);
        Fingerprints = new SongFingerprintRepository(Database);
        Facts = new SongFactsReadRepository(Database);
        Sound = sound ?? new NoSongSoundAnalyser();
        Index = new SongFingerprintIndex(Fingerprints, Sound);
        Analysis = new SongAnalysisService(Fingerprints, Facts, Sound, Index, Clock);
        Similar = new SimilarSongsService(Index, Facts, Analysis, Configuration);
        RadioSettings = new RadioSettingsRepository(Database);
        ProfileState = new ProfileStateRepository(Database);
        PlayStats = new MusicPlayStatsRepository(Database);
        Collections = new CollectionRepository(Database);
        Profiles = new ProfileRepository(Database);
        Sessions = new RunningRadios(Configuration, Clock);
        Radio = new RadioService(Index, Facts, Analysis, RadioSettings, ProfileState, PlayStats, Sessions, Configuration, Clock, new Random(seed));
        Playlists = new PlaylistSongLookup(Collections, Profiles);
    }

    public string Root => _root;
    public DatabaseConnection Database { get; }
    public MusicClock Clock { get; }
    public MusicRadioConfigurationProvider Configuration { get; }
    public SongFingerprintRepository Fingerprints { get; }
    public SongFactsReadRepository Facts { get; }
    public SongFingerprintIndex Index { get; }
    public ISongSoundAnalyser Sound { get; }
    public SongAnalysisService Analysis { get; }
    public SimilarSongsService Similar { get; }
    public RadioSettingsRepository RadioSettings { get; }
    public ProfileStateRepository ProfileState { get; }
    public MusicPlayStatsRepository PlayStats { get; }
    public CollectionRepository Collections { get; }
    public ProfileRepository Profiles { get; }
    public RunningRadios Sessions { get; }
    public RadioService Radio { get; }
    public PlaylistSongLookup Playlists { get; }

    private readonly Dictionary<Guid, Guid> _assets = [];

    public Guid AssetOf(Guid workId) => _assets[workId];

    public Guid AddProfile(string name = "Mary")
    {
        var id = Guid.NewGuid();
        using var connection = Database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id, display_name, role, created_at) VALUES (@id, @name, 'StandardUser', @at);",
            new { id, name, at = Start.ToString("O") });
        return id;
    }

    public Guid AddAlbum(string title)
    {
        var id = Guid.NewGuid();
        using var connection = Database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@id, 'Music', 'parent');", new { id });
        Scalar(id, "title", title);
        return id;
    }

    public Guid AddSong(
        string title,
        string[]? artists = null,
        string[]? genres = null,
        string[]? moods = null,
        int? year = null,
        Guid? album = null,
        string? albumName = null,
        int ordinal = 1,
        bool ready = true,
        string? path = null)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using (var connection = Database.CreateConnection())
        {
            connection.Execute(
                """
                INSERT INTO works(id, media_type, work_kind, parent_work_id, ordinal, ordinal_sort, ready_at)
                    VALUES (@workId, 'Music', 'child', @album, @ordinal, @ordinal, @readyAt);
                INSERT INTO editions(id, work_id) VALUES (@editionId, @workId);
                INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status, library_id)
                    VALUES (@assetId, @editionId, @hash, @path, 'Normal', 'lib-music');
                """,
                new
                {
                    workId,
                    editionId,
                    assetId,
                    album,
                    ordinal,
                    readyAt = ready ? "2026-01-01T00:00:00.0000000+00:00" : null,
                    hash = $"hash_{workId:N}",
                    path = path ?? $"/music/{title}.flac",
                });
        }

        _assets[workId] = assetId;
        Scalar(workId, "title", title);
        if (year is not null)
        {
            Scalar(workId, "year", year.Value.ToString());
        }

        if (albumName is not null)
        {
            Scalar(workId, "album", albumName);
        }

        Array(workId, "artist", artists);
        Array(workId, "genre", genres);
        Array(workId, "mood", moods);
        return workId;
    }

    public void AddPlays(Guid profileId, Guid workId, int count)
    {
        using var connection = Database.CreateConnection();
        connection.Execute(
            "INSERT OR REPLACE INTO music_play_stats(profile_id, work_id, play_count, last_played_at) VALUES (@profileId, @workId, @count, @at);",
            new { profileId, workId, count, at = Start.ToString("O") });
    }

    public async Task AnalyseEverythingAsync()
    {
        while (await Analysis.RunBatchAsync(50, default) > 0)
        {
        }
    }

    private void Scalar(Guid entityId, string key, string value)
    {
        using var connection = Database.CreateConnection();
        connection.Execute(
            "INSERT OR REPLACE INTO canonical_values(entity_id, key, value, last_scored_at) VALUES (@entityId, @key, @value, @at);",
            new { entityId, key, value, at = Start.ToString("O") });
    }

    private void Array(Guid entityId, string key, string[]? values)
    {
        if (values is null)
        {
            return;
        }

        using var connection = Database.CreateConnection();
        for (var i = 0; i < values.Length; i++)
        {
            connection.Execute(
                "INSERT INTO canonical_value_arrays(entity_id, key, ordinal, value) VALUES (@entityId, @key, @i, @value);",
                new { entityId, key, i, value = values[i] });
        }
    }

    public void Dispose()
    {
        Database.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
