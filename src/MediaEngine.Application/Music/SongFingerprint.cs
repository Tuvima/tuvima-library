namespace MediaEngine.Application.Music;

/// <summary>What a song's fingerprint is made of besides its sound: tags the Library already holds.</summary>
public sealed record SongTags(
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Moods,
    IReadOnlyList<string> Artists,
    IReadOnlyList<string> AlbumArtists,
    string? Album,
    int? Year,
    string? ContentHash = null);

/// <summary>
/// A song's fingerprint (spec music-similar-songs-and-radio D1): its tags, and, when a local sound analyser has run, a small vector of its
/// sound. It never leaves the machine.
/// </summary>
public sealed record SongFingerprint(Guid WorkId, SongTags Tags, float[]? Sound, string? SoundAnalyser)
{
    public bool HasSound => Sound is { Length: > 0 };
}
