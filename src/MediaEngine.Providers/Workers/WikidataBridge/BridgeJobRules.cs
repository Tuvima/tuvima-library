using MediaEngine.Domain;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>The checks and claim edits that look only at one job's working state (pure functions).</summary>
internal static class BridgeJobRules
{
    internal static bool ShouldCreateReviewForBridgeNoMatch(BridgeJobContext ctx) =>
        string.Equals(
            ctx.Job.State,
            IdentityJobState.RetailMatchedNeedsReview.ToString(),
            StringComparison.OrdinalIgnoreCase);

    internal static bool ShouldAttemptSiblingVariantQid(BridgeJobContext ctx)
    {
        return string.IsNullOrWhiteSpace(ctx.ResolvedQid)
            && !string.IsNullOrWhiteSpace(ctx.TitleHint)
            && (string.Equals(ctx.Job.State, IdentityJobState.RetailMatched.ToString(), StringComparison.OrdinalIgnoreCase)
                || (BookEvidence.CanVerifyAmbiguousBook(ctx) && ctx.SeriesPosition is null
                    && ctx.BridgeIds.Any(e => e.IdType is BridgeIdKeys.Isbn10 or BridgeIdKeys.Isbn13)))
            && ctx.MediaType is MediaType.Books or MediaType.Audiobooks;
    }

    internal static IReadOnlyList<MediaType> GetSiblingVariantCandidateMediaTypes(MediaType mediaType) =>
        mediaType switch
        {
            MediaType.Audiobooks => [MediaType.Books],
            MediaType.Books => [MediaType.Audiobooks],
            _ => [],
        };

    /// <summary>The ComicVine run when the issue has one, otherwise the series name, plus the file language.</summary>
    internal static string ComicSeriesRollupKey(BridgeJobContext ctx)
    {
        var volume = ctx.BridgeIds.FirstOrDefault(entry =>
            string.Equals(entry.IdType, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase));
        if (ctx.ComicVolume is { } typed)
        {
            return $"volume:{typed}|{ctx.ComicStartYear}|{ctx.ComicPublisher}|{ctx.LanguageHint?.ToLowerInvariant()}";
        }

        var run = volume is not null
            ? $"volume:{volume.IdValue}"
            : $"series:{ctx.SeriesHint!.Trim().ToLowerInvariant()}";
        return $"{run}|{ctx.LanguageHint?.Trim().ToLowerInvariant()}";
    }

    internal static bool ShouldAttemptComicSeriesRollup(BridgeJobContext ctx)
    {
        if (ctx.MediaType != MediaType.Comics
            || !string.IsNullOrWhiteSpace(ctx.ResolvedQid)
            || string.IsNullOrWhiteSpace(ctx.SeriesHint)
            || !string.Equals(ctx.Job.State, IdentityJobState.RetailMatched.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return ctx.BridgeIds.Any(entry =>
            string.Equals(entry.IdType, BridgeIdKeys.ComicVineId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.IdType, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool MatchesComicRun(WikidataResolveResult result, string? series)
    {
        if (string.IsNullOrWhiteSpace(series))
        {
            return false;
        }

        var qid = result.WorkQid ?? result.Qid;
        var label = result.RankedBridgeCandidates.FirstOrDefault(c => c.Qid == qid)?.Label;
        label ??= result.Claims.FirstOrDefault(c => c.Key == MetadataFieldConstants.Title)?.Value;
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }
        // A subtitle can denote a different run. Token overlap cannot establish a shared series.
        return label.Trim().Equals(series.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsRunFact(ProviderClaim claim) => claim.Key is
        "series" or "series_qid" or "fictional_universe" or "fictional_universe_qid"
        or "franchise" or "franchise_qid" or "wikidata_qid" or "wikidata_qid_scope" or "qid_resolution_method";

    internal static void MarkComicTextResolvedQidAsSeriesScope(BridgeJobContext ctx, WikidataResolveResult result)
    {
        if (ctx.MediaType != MediaType.Comics
            || !string.Equals(ctx.MatchedBy, "retail_text", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(ctx.ResolvedQid)
            || string.IsNullOrWhiteSpace(ctx.SeriesHint)
            || !ctx.BridgeIds.Any(entry =>
                string.Equals(entry.IdType, BridgeIdKeys.ComicVineId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.IdType, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (!MatchesComicRun(result, ctx.SeriesHint))
        {
            ctx.ResolvedQid = null;
            ctx.MatchedBy = null;
            ctx.PrimaryBridgeIdType = null;
            ctx.AdditionalClaims.Clear();
            ctx.CollectedBridgeIds = null;
            return;
        }
        ctx.AdditionalClaims.RemoveAll(claim => !IsRunFact(claim));
        ctx.CollectedBridgeIds = null;
        ctx.MatchedBy = "comic_series_rollup";
        ctx.PrimaryBridgeIdType ??=
            ctx.BridgeIds.FirstOrDefault(entry =>
                string.Equals(entry.IdType, BridgeIdKeys.ComicVineVolumeId, StringComparison.OrdinalIgnoreCase))?.IdType
            ?? ctx.BridgeIds.FirstOrDefault(entry =>
                string.Equals(entry.IdType, BridgeIdKeys.ComicVineId, StringComparison.OrdinalIgnoreCase))?.IdType;

        ctx.AdditionalClaims.RemoveAll(claim =>
            string.Equals(claim.Key, MetadataFieldConstants.QidResolutionMethod, StringComparison.OrdinalIgnoreCase));
        AddDistinctAdditionalClaim(ctx, BridgeIdKeys.WikidataQid, ctx.ResolvedQid, 0.95);
        AddDistinctAdditionalClaim(ctx, MetadataFieldConstants.WikidataQidScope, "series", 0.95);
        AddDistinctAdditionalClaim(ctx, MetadataFieldConstants.QidResolutionMethod, "comic_series_rollup", 1.0);
    }

    internal static void AddDistinctAdditionalClaim(
        BridgeJobContext ctx,
        string key,
        string value,
        double confidence)
    {
        if (ctx.AdditionalClaims.Any(claim =>
            string.Equals(claim.Key, key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(claim.Value, value, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        ctx.AdditionalClaims.Add(new ProviderClaim(key, value, confidence));
    }

    internal static void MarkContainerRollupQidScope(BridgeJobContext ctx)
    {
        var scope = ctx.MediaType switch
        {
            MediaType.TV => "show",
            MediaType.Music => "album",
            _ => null,
        };

        if (scope is not null)
        {
            AddDistinctAdditionalClaim(ctx, MetadataFieldConstants.WikidataQidScope, scope, 1.0);
        }
    }
}

