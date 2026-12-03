namespace MediaEngine.Application.Music;

/// <summary>
/// The seam for a local sound analyser (spec music-similar-songs-and-radio D1, Q1 A). An analyser turns a song's audio into a small vector
/// that is stored with the song's tags and compared by cosine. It runs on this computer only. No analyser ships yet: a model or library
/// may be added only after its licence is checked (AGPLv3-compatible only), so <see cref="NoSongSoundAnalyser"/> is the one registered
/// implementation and similar songs use tags alone. A real analyser replaces that registration and changes nothing else.
/// </summary>
public interface ISongSoundAnalyser
{
    /// <summary>True when this analyser can produce vectors on this computer (its tools and model are present).</summary>
    bool IsAvailable { get; }

    /// <summary>A short stable name stored with each vector, so vectors from a different analyser are never compared.</summary>
    string Name { get; }

    /// <summary>The song's sound vector, or null when this song could not be analysed. Every vector from one analyser has the same length.</summary>
    Task<float[]?> AnalyseAsync(Guid assetId, CancellationToken ct);
}
