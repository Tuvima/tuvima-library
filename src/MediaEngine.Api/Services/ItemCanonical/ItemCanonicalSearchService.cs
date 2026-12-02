using MediaEngine.Api.Services.Canonical;
using MediaEngine.Application.Canonical;
using MediaEngine.Contracts.Matching;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Services;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Caching.Memory;
using static MediaEngine.Api.Services.Canonical.CanonicalTargetPolicies;
using static MediaEngine.Api.Services.Canonical.RetailSearchPlanner;
using static MediaEngine.Api.Services.ItemCanonical.ItemCanonicalRefusals;

namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>
/// The canonical search behind the editor's Match tab and the older canonical-search connection point: one body so both ask the same
/// providers the same way. Answers the search response, or the refusal (not found, a library that never looks anything up, bad input).
/// Moved out of <c>ItemCanonicalEndpoints</c> unchanged (health pass WP19 file 3).
/// </summary>
internal sealed class ItemCanonicalSearchService(
    RetailMatchPreviewService retailMatchPreview,
    WikidataMatchPreviewService wikidataMatchPreview,
    IItemCanonicalRepository itemCanonicalData,
    IHttpClientFactory httpFactory,
    IMemoryCache cache,
    IExternalLookupGuard lookupGuard)
{
    public async Task<ItemCanonicalOutcome<ItemCanonicalSearchResponseDto>> SearchAsync(
        Guid entityId,
        ItemCanonicalSearchRequestDto request,
        CancellationToken ct)
    {
        var context = await itemCanonicalData.ResolveWorkAssetContextAsync(entityId, ct);
        if (context is null)
        {
            return ItemCanonicalOutcome.NotFound($"No current media asset or work target found for {entityId}.");
        }

        // The search asks retail providers and Wikidata, so it is refused where the library never looks anything up.
        if (await RefuseInLibraryThatNeverLooksAnythingUpAsync(lookupGuard, context.AssetId, ct) is { } refused)
        {
            return refused;
        }

        var mediaType = ResolveMediaType(request.MediaType, context.MediaType);
        var policy = ResolveTargetPolicy(mediaType, request.TargetKind, request.TargetFieldGroup);
        if (policy is null)
        {
            return ItemCanonicalOutcome.BadRequest($"Unsupported target field group '{request.TargetFieldGroup}' for media type '{mediaType}'.");
        }

        var draftFields = request.DraftFields
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var query = CanonicalCandidateBuilder.BuildCanonicalQuery(policy, draftFields, request.QueryOverride);
        if (string.IsNullOrWhiteSpace(query))
        {
            return ItemCanonicalOutcome.BadRequest("A search query or draft field values are required.");
        }

        var missingRequired = policy.RequiredFieldKeys
            .Where(key => !draftFields.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            .ToList();

        var retailCandidates = new List<ItemCanonicalRetailCandidateDto>();
        var linkedCandidates = new List<ItemCanonicalLinkedCandidateDto>();
        var searchProviders = new List<ItemCanonicalSearchProviderDto>();

        var searchMode = NormalizeSearchMode(request.SearchMode);
        var shouldSearchRetail = (searchMode is "retail_only" or "combined") && policy.SearchRetail;
        var shouldSearchUniverse = (searchMode is "wikidata_only" or "combined") && policy.SearchUniverse;

        var providerErrors = new List<string>();
        if (shouldSearchRetail)
        {
            // Explicit user search is allowed to discover a different
            // container. Keep the current draft as soft file hints, but do
            // not send it as structured search fields that a provider can
            // interpret as a hard show/season constraint.
            // Search and score against the identity being edited.  An editor
            // can be opened from a child (a track, issue, or episode), but a
            // container lookup must never compare that child title to an
            // album, series, or show candidate.
            var retailSearch = BuildRetailSearchContext(
                policy,
                draftFields,
                request.QueryOverride,
                context.WorkTitle,
                context.PrimaryCreator,
                context.Year);
            var retail = await retailMatchPreview.SearchAsync(
                new Domain.Models.SearchRetailRequest(
                    Query: query,
                    MediaType: mediaType,
                    MaxCandidates: Math.Clamp(request.MaxCandidates, 1, 10),
                    LocalTitle: retailSearch.LocalTitle,
                    LocalAuthor: retailSearch.LocalAuthor,
                    LocalYear: retailSearch.LocalYear,
                    FileHints: retailSearch.FileHints,
                    SearchFields: MergeLookupFields(retailSearch.SearchFields, request.LookupFields),
                    ProviderName: request.ProviderName),
                ct);

            providerErrors.AddRange(retail.ProviderErrors);
            searchProviders = retail.Providers
                .Select(provider => new ItemCanonicalSearchProviderDto { Name = provider.Name, DisplayName = provider.DisplayName })
                .ToList();
            retailCandidates = retail.Candidates
                .Select(candidate => CanonicalCandidateBuilder.BuildRetailCandidate(candidate, mediaType, policy))
                .ToList();
            // Result tiles never load provider originals directly. A small,
            // allow-listed preview keeps the editor responsive and gives all
            // supported provider results the same artwork contract.
            await Task.WhenAll(retailCandidates.Select(async candidate =>
                candidate.PreviewUrl = await RetailCandidateArtworkPreview.LoadAsync(
                    candidate.ProviderName, candidate.CoverUrl, httpFactory, cache, ct)));
        }

        if (shouldSearchUniverse)
        {
            var universe = await wikidataMatchPreview.PreviewCandidatesAsync(
                context.AssetId,
                mediaType,
                query,
                draftFields,
                Math.Clamp(request.MaxCandidates, 1, 10),
                ct);

            linkedCandidates = universe.Candidates
                .Select(candidate => CanonicalCandidateBuilder.BuildLinkedCandidate(candidate, mediaType, policy))
                .ToList();
        }

        var unlinkedFields = policy.RequiredFieldKeys
            .Concat(policy.SuggestedFieldKeys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(draftFields.ContainsKey)
            .ToDictionary(key => key, key => draftFields[key], StringComparer.OrdinalIgnoreCase);

        return new ItemCanonicalSearchResponseDto
        {
            EntityId = entityId,
            MediaType = mediaType,
            TargetKind = policy.TargetKind,
            TargetFieldGroup = policy.TargetFieldGroup,
            Query = query,
            RetailCandidates = retailCandidates,
            Providers = searchProviders,
            ProviderErrors = providerErrors,
            LinkedCandidates = linkedCandidates,
            DraftFields = draftFields,
            FallbackActions =
            [
                "Keep current canonical value",
                "Save as preference only",
                "Apply as unlinked canonical value",
            ],
            NoResultMessage = providerErrors.Count > 0 && retailCandidates.Count == 0
                ? "Retail search could not complete. Retry before treating this as no match."
                : retailCandidates.Count == 0 && linkedCandidates.Count == 0
                ? searchMode == "wikidata_only"
                    ? "No Wikidata identity was found. Keep the retail match as provider-only, mark Wikidata missing, or try a different query."
                    : "No retail results were found. Keep the current value, save the draft as a preference, or apply an unlinked canonical value when the required anchors are present."
                : null,
            CanApplyUnlinkedCanonical = policy.AllowsTextOnly && missingRequired.Count == 0 && unlinkedFields.Count > 0,
            MissingRequiredFields = missingRequired,
            UnlinkedFields = unlinkedFields,
        };
    }

    private static string ResolveMediaType(string? requestedMediaType, string fallbackMediaType) =>
        !string.IsNullOrWhiteSpace(requestedMediaType)
            ? requestedMediaType
            : (string.IsNullOrWhiteSpace(fallbackMediaType) ? MediaType.Unknown.ToString() : fallbackMediaType);

    private static string NormalizeSearchMode(string? searchMode) =>
        (searchMode ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "wikidata_only" => "wikidata_only",
            "combined" => "combined",
            _ => "retail_only",
        };
}
