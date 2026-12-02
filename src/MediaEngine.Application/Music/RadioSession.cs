namespace MediaEngine.Application.Music;

/// <summary>What a radio starts from.</summary>
public static class RadioSeedKinds
{
    public const string Song = "song";
    public const string Album = "album";
    public const string Artist = "artist";
    public const string Playlist = "playlist";
    public const string Genre = "genre";
    public const string Mood = "mood";

    public static bool IsKnown(string? kind) =>
        kind is Song or Album or Artist or Playlist or Genre or Mood;
}

/// <summary>
/// What the person asked a radio to start from: a song or album by id, or an artist, genre or mood by name. A playlist arrives already opened:
/// <see cref="Label"/> is its name and <see cref="SeedWorkIds"/> its songs in order, read by a caller that checked this person may open it.
/// </summary>
public sealed record RadioSeedRequest(string Kind, Guid? Id, string? Text, string? Label = null, IReadOnlyList<Guid>? SeedWorkIds = null);

/// <summary>A radio's batch of songs: the first batch starts with the seed, every next batch is the next songs to keep ready.</summary>
public sealed record RadioBatch(
    Guid SessionId,
    string SeedKind,
    string SeedLabel,
    string Variety,
    IReadOnlyList<MusicSongItem> Items,
    SongAnalysisProgress Progress);

/// <summary>
/// One running radio (spec music-similar-songs-and-radio D4). It lives in the Engine's memory, not the data store: a radio is a queue that
/// refills itself, and starting a new one is cheap, so an Engine restart simply ends it. It remembers what it has already played so a song
/// is not repeated within the session.
/// </summary>
public sealed class RadioSession(Guid id, Guid profileId, string seedKind, string seedLabel, IReadOnlyList<PreparedFingerprint> seeds, DateTimeOffset startedAt)
{
    private readonly List<Guid> _played = [];
    private readonly HashSet<Guid> _playedSet = [];

    public Guid Id { get; } = id;
    public Guid ProfileId { get; } = profileId;
    public string SeedKind { get; } = seedKind;
    public string SeedLabel { get; } = seedLabel;

    /// <summary>The songs (or tag stand-ins, for a genre or mood) every pick is compared with.</summary>
    public IReadOnlyList<PreparedFingerprint> Seeds { get; } = seeds;

    public DateTimeOffset StartedAt { get; } = startedAt;
    public DateTimeOffset LastUsedAt { get; private set; } = startedAt;

    /// <summary>One batch is picked at a time per radio, so two quick refills never pick the same songs.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public void Touch(DateTimeOffset now) => LastUsedAt = now;

    public bool HasPlayed(Guid workId) => _playedSet.Contains(workId);

    public int PlayedCount => _played.Count;

    public IReadOnlyList<Guid> Last => _played;

    public void MarkPlayed(Guid workId)
    {
        if (_playedSet.Add(workId))
        {
            _played.Add(workId);
        }
    }

    /// <summary>Forgets the oldest played songs so the radio can start over, keeping the latest <paramref name="keepLast"/> from repeating.</summary>
    public void ForgetOlderThanLast(int keepLast)
    {
        var keep = _played.Skip(Math.Max(0, _played.Count - keepLast)).ToList();
        _played.Clear();
        _playedSet.Clear();
        foreach (var id in keep)
        {
            _played.Add(id);
            _playedSet.Add(id);
        }
    }
}
