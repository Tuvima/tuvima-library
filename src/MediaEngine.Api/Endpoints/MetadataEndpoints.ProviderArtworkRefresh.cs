using MediaEngine.Api.Services.Metadata;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Services;
using static MediaEngine.Api.Services.Metadata.EditorScopeRules;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Endpoints;

public static partial class MetadataEndpoints
{
    /// <summary>
    /// The TheTVDB step of a provider artwork refresh: null when the scope is not matched to TheTVDB (the refresh carries on),
    /// otherwise the refresh from TheTVDB, or the plain refusal when TheTVDB is not connected.
    /// </summary>
    private static async Task<MetadataOutcome<ProviderArtworkRefreshEnvelope>?> RefreshTvdbScopeAsync(
        EditorScopeContext context,
        EditorScopeResolution scope,
        ICanonicalValueRepository canonicalRepo,
        ProviderApiClient tvdb,
        ImageEnrichmentService images,
        CancellationToken ct)
    {
        if (await ResolveTvdbArtworkIdAsync(scope, canonicalRepo, ct,
                context.Scopes.FirstOrDefault(candidate => candidate.ScopeId == "series"), tvdb,
                context.Scopes.FirstOrDefault(candidate => candidate.ScopeId == "season")) is not { } tvdbId)
        {
            return null;
        }

        if (!tvdb.IsConfigured("tvdb"))
        {
            return MetadataOutcome.BadRequest("TheTVDB is the confirmed source for this scope. Connect it in Settings to refresh artwork.");
        }

        return await RefreshTvdbArtworkAsync(scope, tvdbId, images, ct);
    }
}
