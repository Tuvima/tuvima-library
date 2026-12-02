namespace MediaEngine.Application.Music;

/// <summary>The stand-in until a local sound analyser is installed: it is never available, so similar songs and radio use tags only.</summary>
public sealed class NoSongSoundAnalyser : ISongSoundAnalyser
{
    public bool IsAvailable => false;

    public string Name => "none";

    public Task<float[]?> AnalyseAsync(Guid assetId, CancellationToken ct) => Task.FromResult<float[]?>(null);
}
