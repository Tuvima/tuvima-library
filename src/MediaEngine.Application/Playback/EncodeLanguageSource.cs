using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Playback;

/// <summary>Where a film copy learns the languages that decide which audio and subtitles it keeps.</summary>
public interface IEncodeLanguageSource
{
    /// <summary>The requesting profile's audio language (none for an automatic copy nobody asked for) and the film's original language; either is null when unknown.</summary>
    Task<EncodeLanguages> ForAsync(Guid assetId, Guid? ownerProfileId, CancellationToken ct = default);
}

/// <summary>Reads the profile's audio language from its playback settings and the original language from the film's stored facts.</summary>
public sealed class EncodeLanguageSource : IEncodeLanguageSource
{
    private readonly IUserPlaybackSettingsService _playbackSettings;
    private readonly IWorkRepository _works;
    private readonly ICanonicalValueRepository _canonicalValues;
    private readonly ILogger<EncodeLanguageSource> _logger;

    public EncodeLanguageSource(
        IUserPlaybackSettingsService playbackSettings,
        IWorkRepository works,
        ICanonicalValueRepository canonicalValues,
        ILogger<EncodeLanguageSource> logger)
    {
        _playbackSettings = playbackSettings;
        _works = works;
        _canonicalValues = canonicalValues;
        _logger = logger;
    }

    public async Task<EncodeLanguages> ForAsync(Guid assetId, Guid? ownerProfileId, CancellationToken ct = default)
    {
        string? preferred = null;
        string? original = null;
        try
        {
            if (ownerProfileId is { } owner)
            {
                preferred = (await _playbackSettings.GetAsync(owner, ct)).Subtitles.AudioLanguage;
            }

            if (await _works.GetLineageByAssetAsync(assetId, ct) is { } lineage)
            {
                original = (await _canonicalValues.GetByEntityAsync(lineage.WorkId, ct))
                    .FirstOrDefault(value => value.Key == MetadataFieldConstants.OriginalLanguage)?.Value;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A copy is still made without the languages: it keeps the first ordinary audio track.
            _logger.LogWarning(ex, "The languages for the copy of asset {AssetId} could not be read", assetId);
        }

        return new EncodeLanguages(preferred, original);
    }
}
