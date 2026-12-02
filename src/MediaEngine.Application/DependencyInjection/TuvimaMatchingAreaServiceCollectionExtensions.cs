using MediaEngine.Application.Matching;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaMatchingAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaMatchingArea(this IServiceCollection services)
    {
        // The Match tab's search: the providers and boxes for an item, and results judged against the file (config/scoring.json match_verdict).
        services.AddScoped(sp => new EditorMatchVerdictCalculator(
            sp.GetRequiredService<MediaEngine.Domain.Contracts.IConfigurationLoader>().LoadScoring().MatchVerdict));
        services.AddScoped(sp => sp.GetRequiredService<MediaEngine.Domain.Contracts.IConfigurationLoader>().LoadScoring().MusicMatch);
        services.AddScoped<EditorMatchLocalEvidenceReader>();
        services.AddScoped<IVideoIdentifyWriter, VideoIdentifyWriter>();
        services.AddScoped<IEditorMatchKindResolver, HeaderEditorMatchKindResolver>();
        services.AddScoped<IEditorMatchProviderCatalog, RetailEditorMatchProviderCatalog>();
        services.AddScoped<IEditorMatchCandidateSearch, CanonicalEditorMatchCandidateSearch>();
        services.AddScoped<EditorMatchSearchService>();
        services.AddScoped<EditorMusicMatchService>();
        // The Match tab's Wikidata side: search, pasted link, evidence and conflict (config/wikidata_match.json), and the link's own write.
        services.AddSingleton<WikidataMatchConfigurationProvider>();
        services.AddScoped<EditorWikidataMatchService>();
        services.AddScoped<IWikidataIdentityWriter, WikidataIdentityWriter>();
        services.AddSingleton<PairingAssetReadService>();
        services.AddSingleton<TvPairingLocalTargetReadService>();
        services.AddSingleton<EpisodeStillReviewReadService>();
        return services;
    }
}
