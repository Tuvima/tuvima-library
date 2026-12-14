using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeLookupHints;
using static MediaEngine.Providers.Workers.WikidataBridge.BridgeResolutionRules;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>What the matcher reads from the pipeline snapshot and the Wikidata reconciliation settings: batch size, bridge-ID order, and the lookup request for a job.</summary>
public sealed class BridgeResolutionSettings
{
    private readonly IPipelineExecutionSnapshotProvider _configurationSnapshots;
    private readonly IConfigurationLoader _configLoader;

    private readonly IRetailCandidateRepository _retail;
    private readonly IMetadataClaimRepository _claims;

    public BridgeResolutionSettings(
        IPipelineExecutionSnapshotProvider configurationSnapshots,
        IConfigurationLoader configLoader,
        IRetailCandidateRepository retail,
        IMetadataClaimRepository claims)
    {
        _configurationSnapshots = configurationSnapshots;
        _configLoader = configLoader;
        _retail = retail;
        _claims = claims;
    }

    // A retailer's own byline must not corroborate a conflicting author from the file.
    internal async Task CheckBookSourcesAsync(IReadOnlyList<BridgeJobContext> contexts, CancellationToken ct)
    {
        var unsure = contexts.Where(c => BookEvidence.RequiresIndependentCheck(c)
            && c.ResolvedQid is null && !c.LookupSkipped).ToList();
        if (unsure.Count == 0)
        {
            return;
        }

        var claims = await _claims.GetByEntitiesAsync(unsure.Select(c => c.Job.EntityId).Distinct().ToArray(), ct);
        foreach (var ctx in unsure)
        {
            ctx.BookSourceConflict = BookEvidence.ConflictsWithFile(ctx.TitleHint, ctx.SeriesHint, ctx.AuthorHint,
                claims.GetValueOrDefault(ctx.Job.EntityId) ?? []);
        }
    }

    // A generic embedded title can win canonical scoring over a more specific retail subtitle.
    // Use only this job's accepted retail result and only when it explicitly names the same series.
    internal async Task<string?> ResolveBookTitleAsync(IdentityJob job, MediaType type, string? title, string? series, CancellationToken ct)
    {
        if (type is not (MediaType.Books or MediaType.Audiobooks)
            || !ReconciliationAdapter.SameSeriesLabel(title, series)
            || job.SelectedCandidateId is not { } id)
        {
            return title;
        }

        var selected = await _retail.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (selected is null || selected.JobId != job.Id)
        {
            return title;
        }

        var specific = ReconciliationAdapter.IndividualBookTitle(selected.Title, series);
        return specific != selected.Title ? specific : title;
    }

    internal PipelineExecutionSnapshot GetExecutionSnapshot() =>
        _configurationSnapshots.Current;

    internal int GetBatchSize() =>
        Math.Max(1, GetExecutionSnapshot().Core.Pipeline.LeaseSizes.Wikidata);

    internal WikidataResolveRequest BuildResolveRequest(BridgeJobContext ctx, string correlationKey) => new()
    {
        CorrelationKey = correlationKey,
        MediaType = ctx.MediaType,
        ResolutionScope = ResolveBridgeResolutionScope(ctx.MediaType),
        Strategy = ResolveStrategy.Auto,
        BridgeIds = ctx.BridgeDict,
        WikidataProperties = ctx.WikidataProps,
        IsEditionAware = ctx.MediaType is MediaType.Books or MediaType.Audiobooks or MediaType.Music,
        AllowConstrainedTextFallback = ShouldAllowConstrainedTextFallback(ctx),
        ComicStartYear = ctx.ComicStartYear,
        ComicWriter = ctx.ComicWriter,
        ComicPublisher = ctx.ComicPublisher,
        ComicVolume = ctx.ComicVolume,
        RequireBookEvidence = BookEvidence.RequiresIndependentCheck(ctx),
        AlbumTitle = ctx.AlbumHint,
        Artist = ctx.ArtistHint,
        Title = ctx.TitleHint,
        Author = ctx.AuthorHint,
        Year = BuildBridgeYearHint(ctx.MediaType, ctx.SeriesHint, ctx.YearHint),
        FileLanguage = ctx.LanguageHint,
        SeriesTitle = ctx.SeriesHint,
        SeriesPosition = ctx.SeriesPosition,
        SeasonNumber = ctx.MediaType == MediaType.TV ? null : ctx.SeasonNumber,
        EpisodeNumber = ctx.MediaType == MediaType.TV ? null : ctx.EpisodeNumber,
        IssueNumber = ctx.IssueNumber,
    };

    private bool ShouldAllowConstrainedTextFallback(BridgeJobContext ctx)
    {
        if (!string.Equals(ctx.Job.State, IdentityJobState.RetailMatched.ToString(), StringComparison.OrdinalIgnoreCase)
            && !BookEvidence.CanVerifyAmbiguousBook(ctx))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(ctx.TitleHint))
        {
            return false;
        }

        var policy = LoadBridgeResolutionScope(ResolveBridgeResolutionScope(ctx.MediaType));
        if (policy?.AllowConstrainedTextFallback != true)
        {
            return false;
        }

        return ctx.MediaType switch
        {
            MediaType.Books or MediaType.Audiobooks =>
                !string.IsNullOrWhiteSpace(ctx.AuthorHint)
                || !string.IsNullOrWhiteSpace(ctx.SeriesHint),
            MediaType.Comics => !string.IsNullOrWhiteSpace(ctx.SeriesHint),
            _ => false,
        };
    }

    internal IReadOnlyList<BridgeIdEntry> OrderBridgeIdsForResolution(
        MediaType mediaType,
        string resolutionScope,
        IReadOnlyList<BridgeIdEntry> bridgeIds)
    {
        var configuredScope = LoadBridgeResolutionScope(resolutionScope);
        if (configuredScope is { TargetIds.Count: > 0 })
        {
            var targetIds = configuredScope.TargetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return bridgeIds
                .Where(entry => targetIds.Contains(entry.IdType))
                .Select((entry, index) => (Entry: entry, Index: index))
                .OrderBy(item => configuredScope.TargetIds.FindIndex(key =>
                    string.Equals(key, item.Entry.IdType, StringComparison.OrdinalIgnoreCase)))
                .ThenBy(item => item.Index)
                .Select(item => item.Entry)
                .ToList();
        }

        if (bridgeIds.Count <= 1)
        {
            return bridgeIds;
        }

        var priority = BuildBridgeIdPriority(mediaType);
        if (priority.Count == 0)
        {
            return bridgeIds;
        }

        return bridgeIds
            .Select((entry, index) => (Entry: entry, Index: index))
            .OrderBy(item => priority.TryGetValue(item.Entry.IdType, out var rank) ? rank : int.MaxValue)
            .ThenBy(item => item.Index)
            .Select(item => item.Entry)
            .ToList();
    }

    private BridgeResolutionScopeConfiguration? LoadBridgeResolutionScope(string scope) =>
        _configLoader
            .LoadConfig<ReconciliationProviderConfig>("providers", "wikidata_reconciliation")
            ?.BridgeResolution
            .GetScope(scope);

    private Dictionary<string, int> BuildBridgeIdPriority(MediaType mediaType)
    {
        var priority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in GetExecutionSnapshot().Providers)
        {
            if (provider.PreferredBridgeIds is null)
            {
                continue;
            }

            var keys = ResolvePreferredBridgeIds(provider.PreferredBridgeIds, mediaType);
            foreach (var key in keys)
            {
                if (!string.IsNullOrWhiteSpace(key) && !priority.ContainsKey(key))
                {
                    priority[key] = priority.Count;
                }
            }
        }

        return priority;
    }
}
