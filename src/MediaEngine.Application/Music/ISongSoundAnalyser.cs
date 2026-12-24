namespace MediaEngine.Application.Music;

/// <summary>
/// A local analyser supplies comparable sound vectors. Missing or unsupported audio falls back to tags.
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
