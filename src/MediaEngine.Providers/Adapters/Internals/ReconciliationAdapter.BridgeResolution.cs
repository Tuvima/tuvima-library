using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers.WikidataBridge;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Adapters;

public sealed partial class ReconciliationAdapter
{
    private async Task<(IReadOnlyList<ProviderClaim> Claims, IReadOnlyDictionary<string, string> CollectedBridgeIds, IReadOnlyList<string> InstanceOfQids)>
        BuildClaimsForResolvedQidAsync(
            string resolvedQid,
            bool isEdition,
            string? workQid,
            string? editionQid,
            string? fileLanguage,
            CancellationToken ct,
            bool isMusic = false,
            bool isBook = false)
    {
        var collectedBridgeIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var claims = new List<ProviderClaim>();
        var instanceOfQids = new List<string>();
        var language = ResolveDisplayLanguage(TryGetMetadataLanguage(), fileLanguage);

        try
        {
            // A soundtrack album is credited to its composer (P86) as well as its performers (P175); the film's cast (P161) is never asked for.
            IReadOnlyList<string> requestedPCodes = isMusic ? [.. BridgeResolutionPCodes, "P86"]
                : isBook ? [.. BridgeResolutionPCodes, "P50", "P1476", "P179"]
                : BridgeResolutionPCodes;
            var resolvedProps = await BridgeEvidenceReader.ReadAsync(_reconciler!, resolvedQid,
                requestedPCodes, _configLoader?.LoadCore().Language.Metadata ?? "en", ct).ConfigureAwait(false);

            if (resolvedProps is not null)
            {
                if (resolvedProps.TryGetValue("P31", out var p31Values))
                {
                    foreach (var p31 in p31Values)
                    {
                        var qid = p31.Value?.EntityId ?? p31.Value?.RawValue;
                        if (!string.IsNullOrWhiteSpace(qid) && qid.StartsWith('Q'))
                        {
                            instanceOfQids.Add(qid);
                        }
                    }
                }

                foreach (var pCode in BridgeResolutionPCodes)
                {
                    if (!resolvedProps.TryGetValue(pCode, out var pValues) || pValues.Count == 0)
                    {
                        continue;
                    }

                    var firstVal = pValues[0].Value;
                    if (firstVal is null)
                    {
                        continue;
                    }

                    var rawVal = firstVal.RawValue ?? firstVal.EntityId;
                    if (string.IsNullOrWhiteSpace(rawVal))
                    {
                        continue;
                    }

                    var normalized = IdentifierNormalizationService.NormalizeRaw(pCode, rawVal);
                    if (string.IsNullOrWhiteSpace(normalized))
                    {
                        continue;
                    }

                    // Convert P-code → bridge claim key (e.g. "P212" → "isbn_13") so the
                    // dictionary stores the same keys that bridge_ids.id_type uses.
                    // P-codes without a label mapping (e.g. P1085 LibraryThing) are
                    // stored as the raw P-code, which BridgeIdHelper.IsBridgeId rejects
                    // — those are not Stage 2 bridge identifiers we care about.
                    var claimKey = pCode;
                    if (_config.DataExtension.PropertyLabels.TryGetValue(pCode, out var label)
                        && !string.IsNullOrWhiteSpace(label))
                    {
                        claimKey = label;
                    }

                    if (!BridgeIdHelper.IsBridgeId(claimKey))
                    {
                        continue;
                    }

                    collectedBridgeIds[claimKey] = normalized;
                }

                claims.AddRange(ExtensionToClaims(
                    resolvedQid,
                    resolvedProps,
                    _config.DataExtension.PropertyLabels,
                    isWork: true,
                    castMemberLimit: _config.Reconciliation.CastMemberLimit,
                    metadataLanguage: language,
                    editionScopedDates: isEdition));

                if (resolvedProps.TryGetValue("P175", out var performers))
                {
                    var artistQids = performers.Select(p => p.Value?.EntityId).Where(q => !string.IsNullOrWhiteSpace(q)).Cast<string>().Distinct().ToArray();
                    if (artistQids.Length > 0)
                    {
                        var artistProperties = await ExtendAsync(artistQids, ["P434"], ct).ConfigureAwait(false);
                        foreach (var properties in artistProperties.Values)
                        {
                            if (properties.TryGetValue("P434", out var artistIds))
                            {
                                foreach (var artistId in artistIds)
                                {
                                    if (!string.IsNullOrWhiteSpace(artistId.Value?.RawValue))
                                    {
                                        claims.Add(new ProviderClaim("musicbrainz_artist_id", artistId.Value.RawValue, 1));
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (isEdition
                && !string.IsNullOrWhiteSpace(workQid)
                && !string.Equals(workQid, resolvedQid, StringComparison.OrdinalIgnoreCase))
            {
                var workDateExtensions = await ExtendAsync([workQid], ["P577"], ct).ConfigureAwait(false);
                if (workDateExtensions.TryGetValue(workQid, out var workDateProps))
                {
                    claims.AddRange(ExtensionToClaims(
                        workQid,
                        workDateProps,
                        _config.DataExtension.PropertyLabels,
                        isWork: true,
                        castMemberLimit: 0,
                        metadataLanguage: language));
                }
            }
        }
        catch (WikidataProviderException ex) when (ex.Kind == WikidataFailureKind.NotFound)
        {
            _logger.LogDebug("{Provider}: entity {QID} no longer exists", Name, resolvedQid);
        }

        // Always emit the wikidata_qid claim for the work; matches the legacy
        // path's "Insert(0, ...)" behaviour.
        var effectiveWorkQid = workQid ?? resolvedQid;
        claims.Insert(0, new ProviderClaim(BridgeIdKeys.WikidataQid, effectiveWorkQid, 1.0));

        if (isEdition && !string.IsNullOrWhiteSpace(editionQid))
        {
            claims.Add(new ProviderClaim("edition_qid", editionQid, 1.0));
        }

        if (isBook && !isEdition)
        {
            // Master works can list ISBNs for unrelated translations and formats.
            claims.RemoveAll(c => c.Key is BridgeIdKeys.Isbn or BridgeIdKeys.Isbn10 or BridgeIdKeys.Isbn13);
            foreach (var key in new[] { BridgeIdKeys.Isbn, BridgeIdKeys.Isbn10, BridgeIdKeys.Isbn13 })
            {
                collectedBridgeIds.Remove(key);
            }
        }

        return (claims, collectedBridgeIds, instanceOfQids);
    }

    /// <summary>
    /// Single-request entry point for the library-backed path. Wraps a single
    /// <see cref="WikidataResolveRequest"/> in a one-element list and delegates
    /// to <see cref="ResolveBatchAsyncViaLibraryAsync"/> so both code paths
    /// share the same mapping + telemetry logic.
    /// </summary>
    private async Task<WikidataResolveResult> ResolveAsyncViaLibraryAsync(
        WikidataResolveRequest request,
        CancellationToken ct)
    {
        var batched = await ResolveBatchAsyncViaLibraryAsync([request], ct).ConfigureAwait(false);
        return batched.TryGetValue(request.CorrelationKey, out var r) ? r : WikidataResolveResult.NotFound;
    }

    /// <summary>
    /// Batched library-backed Wikidata identity resolution.
    /// 1) Builds a <see cref="BridgeResolutionRequest"/> per input via <see cref="BuildBridgeResolutionRequest"/>.
    /// 2) Dispatches the whole list to <c>_reconciler.Bridge.ResolveBatchAsync</c>
    ///    (which natively groups by natural key so one unique ISBN/album/text hint shares one provider lookup).
    /// 3) For each resolved entry, calls <see cref="BuildClaimsForResolvedQidAsync"/>
    ///    to populate the <c>Claims</c> + <c>CollectedBridgeIds</c> the consumer
    ///    contract requires.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, WikidataResolveResult>> ResolveBatchAsyncViaLibraryAsync(
        IReadOnlyList<WikidataResolveRequest> requests,
        CancellationToken ct)
    {
        var results = new Dictionary<string, WikidataResolveResult>(StringComparer.Ordinal);
        if (requests is null || requests.Count == 0 || _reconciler is null)
        {
            return results;
        }

        // Initialise every correlation key to NotFound so callers always get an entry.
        foreach (var r in requests)
        {
            results[r.CorrelationKey] = WikidataResolveResult.NotFound;
        }

        // Build the library request set + remember which input each library request
        // came from so resolved QIDs can be mapped back to their job context.
        var inputByCorrelationKey = requests.ToDictionary(r => r.CorrelationKey, StringComparer.Ordinal);
        var libRequests = new List<BridgeResolutionRequest>(requests.Count);
        foreach (var r in requests)
        {
            var libReq = BuildBridgeResolutionRequest(r);
            if (libReq is not null)
            {
                libRequests.Add(libReq);
            }
        }

        if (libRequests.Count == 0)
        {
            return results;
        }

        // ── Pass 1: dispatch built requests to the library ──────────────────
        var libResults = await CollectBridgeStreamAsync(libRequests, ct).ConfigureAwait(false);
        await PopulateResultsAsync(libResults, results, inputByCorrelationKey, ct).ConfigureAwait(false);

        var fallbackRequests = requests
            .Where(r => r.AllowConstrainedTextFallback
                        && HasRealBridgeIds(r)
                        && results.TryGetValue(r.CorrelationKey, out var result) && !result.Found
                        && result.LookupFailure() is null
                        && libResults.TryGetValue(r.CorrelationKey, out var original)
                        && original.MatchedBy == BridgeResolutionStrategy.BridgeId)
            .Select(r => BuildConstrainedTextFallbackRequest(r, BuildBridgeResolutionRequest))
            .Where(r => r is not null)
            .Select(r => r!)
            .ToList();

        if (fallbackRequests.Count > 0)
        {
            var fallbackResults = await CollectBridgeStreamAsync(fallbackRequests, ct).ConfigureAwait(false);
            await PopulateResultsAsync(fallbackResults, results, inputByCorrelationKey, ct).ConfigureAwait(false);
        }

        return results;
    }

    /// <summary>
    /// Walks the result of a <c>Stage2.ResolveBatchAsync</c> call, fetches
    /// claims for every resolved QID, and writes the mapped
    /// <see cref="WikidataResolveResult"/> into the shared results dictionary.
    /// Existing Found entries are NOT overwritten so callers can run a
    /// pass 1 + pass 2 sequence safely.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, BridgeResolutionResult>> CollectBridgeStreamAsync(
        IReadOnlyList<BridgeResolutionRequest> requests,
        CancellationToken ct)
    {
        var results = new Dictionary<string, BridgeResolutionResult>(StringComparer.Ordinal);
        try
        {
            await foreach (var result in _reconciler!.Bridge.ResolveBatchStreamAsync(requests, ct).ConfigureAwait(false))
            {
                results[result.CorrelationKey] = result;
            }
        }
        catch (WikidataProviderException ex)
        {
            foreach (var request in requests)
            {
                results.TryAdd(request.CorrelationKey, new BridgeResolutionResult
                {
                    CorrelationKey = request.CorrelationKey,
                    Status = BridgeResolutionStatus.Failed,
                    FailureKind = ex.Kind,
                    RetryAtUtc = ex.RetryAtUtc,
                });
            }
        }

        foreach (var request in requests)
        {
            results.TryAdd(request.CorrelationKey, new BridgeResolutionResult
            {
                CorrelationKey = request.CorrelationKey,
                Status = BridgeResolutionStatus.Failed,
                FailureKind = WikidataFailureKind.TransientNetworkFailure,
            });
        }

        return results;
    }

    private async Task PopulateResultsAsync(
        IReadOnlyDictionary<string, BridgeResolutionResult> libResults,
        Dictionary<string, WikidataResolveResult> results,
        IReadOnlyDictionary<string, WikidataResolveRequest>? inputByCorrelationKey,
        CancellationToken ct)
    {
        foreach (var (correlationKey, libResult) in libResults)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await PopulateOneAsync(correlationKey, libResult).ConfigureAwait(false);
            }
            catch (WikidataProviderException ex)
            {
                ct.ThrowIfCancellationRequested();
                // Only this candidate's validation failed. Preserve the deadline and allow
                // independently matched siblings to finish in the same batch.
                results[correlationKey] = new WikidataResolveResult
                {
                    Status = BridgeResolutionStatus.Failed,
                    FailureKind = ex.Kind,
                    RetryAtUtc = ex.RetryAtUtc
                };
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                                       ex is HttpRequestException or OperationCanceledException or TimeoutException)
            {
                results[correlationKey] = new WikidataResolveResult
                {
                    Status = BridgeResolutionStatus.Failed,
                    FailureKind = WikidataFailureKind.TransientNetworkFailure
                };
            }
        }

        async Task PopulateOneAsync(string correlationKey, BridgeResolutionResult libResult)
        {
            if (results.TryGetValue(correlationKey, out var existing) && existing.Found)
            {
                return;
            }

            if (!libResult.Found || string.IsNullOrWhiteSpace(libResult.ResolvedEntityQid))
            {
                _logger.LogInformation(
                    "{Provider}: Stage2 — {Key} not resolved", Name, correlationKey);
                results[correlationKey] = BuildUnresolvedResult(libResult);
                return;
            }

            WikidataResolveRequest? input = null;
            if (inputByCorrelationKey is not null)
            {
                inputByCorrelationKey.TryGetValue(correlationKey, out input);
            }

            if (libResult.MatchedBy == BridgeResolutionStrategy.TextSearch
                && input?.AllowConstrainedTextFallback != true)
            {
                _logger.LogWarning("{Provider}: rejected disallowed text fallback for {Key}", Name, correlationKey);
                results[correlationKey] = BuildUnresolvedResult(libResult);
                return;
            }

            var accepted = await SelectAcceptedBridgeCandidateAsync(
                correlationKey,
                libResult,
                input,
                ct).ConfigureAwait(false);

            if (accepted is null)
            {
                results[correlationKey] = BuildUnresolvedResult(libResult);
                return;
            }

            var finalQid = accepted.FinalQid;
            var finalWorkQid = accepted.FinalWorkQid;
            var finalIsEdition = accepted.FinalIsEdition;
            var finalEditionQid = accepted.FinalEditionQid;
            var claims = accepted.Claims;
            var collectedBridgeIds = accepted.CollectedBridgeIds;
            var selectedCandidate = accepted.SelectedCandidate;
            var bridgeRollup = accepted.BridgeRollup;
            var bridgeSeries = accepted.BridgeSeries;
            var bridgeRelationships = accepted.BridgeRelationships;
            claims = AddImmediateBridgeSeriesClaims(claims, bridgeSeries);

            if (input is { MediaType: MediaType.Comics } && libResult.MatchedBy != BridgeResolutionStrategy.BridgeId)
            {
                var preferredComicSeriesQid = GetPreferredComicSeriesQid(input, finalQid, claims);
                if (!string.IsNullOrWhiteSpace(preferredComicSeriesQid))
                {
                    var childQid = finalQid;
                    finalQid = preferredComicSeriesQid;
                    finalIsEdition = false;
                    finalWorkQid = preferredComicSeriesQid;
                    finalEditionQid = null;

                    var (parentClaims, parentCollectedBridgeIds, parentInstanceOfQids) = await BuildClaimsForResolvedQidAsync(
                        finalQid,
                        finalIsEdition,
                        finalWorkQid,
                        finalEditionQid,
                        input.FileLanguage,
                        ct).ConfigureAwait(false);
                    // The claims now describe the Series, so its label is the Series name ("Batman"), never the title of
                    // the issue in the file ("Batman #1").
                    claims = string.IsNullOrWhiteSpace(input.IssueNumber) ? parentClaims : SeriesLabelAsSeriesClaim(parentClaims);
                    collectedBridgeIds = parentCollectedBridgeIds;

                    if (!ValidateP31ForMediaType(parentInstanceOfQids, finalWorkQid, input.MediaType, input.ResolutionScope))
                    {
                        _logger.LogInformation(
                            "{Provider}: Stage2 — rejected normalized comics parent {Key} → {QID}: P31 does not match {MediaType}",
                            Name, correlationKey, finalWorkQid, input.MediaType);
                        return;
                    }

                    _logger.LogInformation(
                        "{Provider}: Stage2 — normalized comics result {Key} from {ChildQid} to parent series {ParentQid}",
                        Name, correlationKey, childQid, finalQid);
                }
            }

            if (input is { MediaType: MediaType.Comics, ComicVolume: not null }
                && (libResult.MatchedBy != BridgeResolutionStrategy.BridgeId || input.IssueNumber is null)
                && !await VerifyComicRunAsync(input, finalWorkQid, ct).ConfigureAwait(false))
            {
                return;
            }

            results[correlationKey] = new WikidataResolveResult
            {
                Found = true,
                Status = BridgeResolutionStatus.Resolved,
                Qid = finalQid,
                IsEdition = finalIsEdition,
                WorkQid = finalWorkQid,
                EditionQid = finalEditionQid,
                Claims = claims,
                CollectedBridgeIds = collectedBridgeIds,
                MatchedBy = MapBridgeResolutionStrategy(libResult.MatchedBy),
                PrimaryBridgeIdType = selectedCandidate?.MatchedBridgeIdType,
                BridgeDiagnostics = libResult.Diagnostics,
                RankedBridgeCandidates = libResult.Candidates,
                BridgeRollup = bridgeRollup,
                BridgeSeries = bridgeSeries,
                BridgeRelationships = bridgeRelationships,
            };

            _logger.LogInformation(
                "{Provider}: Stage2 — resolved {Key} → {QID} via {Strategy} " +
                "(isEdition={IsEdition}, claims={ClaimCount}, bridgeIds={BridgeCount})",
                Name, correlationKey, finalQid, libResult.MatchedBy,
                finalIsEdition, claims.Count, collectedBridgeIds.Count);
        }
    }

    private static WikidataResolveResult BuildUnresolvedResult(BridgeResolutionResult result) => new()
    {
        Found = false,
        Status = result.Status,
        FailureKind = result.FailureKind,
        RetryAtUtc = result.RetryAtUtc,
        MatchedBy = MapBridgeResolutionStrategy(result.MatchedBy),
        BridgeDiagnostics = result.Diagnostics,
        RankedBridgeCandidates = result.Candidates,
        BridgeRollup = result.Rollup,
        BridgeSeries = result.Series,
        BridgeRelationships = result.Relationships,
    };

    private async Task<AcceptedBridgeCandidate?> SelectAcceptedBridgeCandidateAsync(
        string correlationKey,
        BridgeResolutionResult libResult,
        WikidataResolveRequest? input,
        CancellationToken ct)
    {
        var ranked = BuildBridgeCandidateAttempts(libResult);
        for (var i = 0; i <= ranked.Count; i++)
        {
            var recovery = i == ranked.Count;
            (BridgeCandidate? Candidate, string Qid, bool UsePrimaryRollup) attempt;
            if (recovery)
            {
                // Type-filtered search can omit a volume even when the exact label exists.
                // Try one unseen exact label, then require independent work and author evidence.
                if (libResult.MatchedBy != BridgeResolutionStrategy.TextSearch ||
                    input is not { MediaType: MediaType.Audiobooks, AllowConstrainedTextFallback: true } ||
                    string.IsNullOrWhiteSpace(input.Title) || string.IsNullOrWhiteSpace(input.Author))
                {
                    break;
                }

                var matches = await ReconcileAsync(input.Title, null, ct, fileLanguage: input.FileLanguage).ConfigureAwait(false);
                var match = matches.FirstOrDefault(m => m.Name.Equals(input.Title, StringComparison.OrdinalIgnoreCase)
                    && !ranked.Any(r => r.Qid == m.Id));
                if (match == null)
                {
                    break;
                }

                attempt = (null, match.Id, false);
            }
            else
            {
                attempt = ranked[i];
            }

            var finalQid = attempt.UsePrimaryRollup
                ? libResult.ResolvedEntityQid!
                : attempt.Qid;
            var finalWorkQid = attempt.UsePrimaryRollup
                ? libResult.CanonicalWorkQid ?? finalQid
                : finalQid;
            var finalIsEdition = attempt.UsePrimaryRollup
                && libResult.Rollup?.RelationshipPath.Any(step =>
                    string.Equals(step.PropertyId, "P629", StringComparison.OrdinalIgnoreCase)) == true
                && string.Equals(finalQid, libResult.SelectedCandidate?.Qid, StringComparison.OrdinalIgnoreCase);
            var finalEditionQid = finalIsEdition ? finalQid : null;

            var (claims, collectedBridgeIds, instanceOfQids) = await BuildClaimsForResolvedQidAsync(
                finalQid,
                finalIsEdition,
                finalWorkQid,
                finalEditionQid,
                input?.FileLanguage,
                ct,
                isMusic: input?.MediaType == MediaType.Music,
                isBook: input is not null && IsBookLike(input.MediaType)).ConfigureAwait(false);

            if (input is not null && input.MediaType != MediaType.Unknown)
            {
                if (input.MediaType == MediaType.Comics && libResult.MatchedBy == BridgeResolutionStrategy.BridgeId
                    && !(input.ComicVolume is { } volume && input.IssueNumber is null
                        && input.IsComicRunLookup
                            ? collectedBridgeIds.GetValueOrDefault(BridgeIdKeys.ComicVineId) == volume
                            : ComicIssueEvidence.Matches(input.BridgeIds, collectedBridgeIds)))
                {
                    continue;
                }

                if (input.MediaType == MediaType.Music
                    && !MusicAlbumIdentityEvidence.Corroborates(input.Artist, input.BridgeIds ?? new Dictionary<string, string>(), claims))
                {
                    _logger.LogWarning("{Provider}: rejected album {Qid} for {Key}: conflicting or insufficient artist/release evidence",
                        Name, finalQid, correlationKey);
                    continue;
                }

                // Ongoing comic runs are a subclass of comic series. Only an exact, typed volume
                // lookup can use this relationship. The existing exclusions still apply.
                if (IsExactOngoingRun(input, instanceOfQids, collectedBridgeIds))
                {
                    instanceOfQids = [.. instanceOfQids, "Q14406742"];
                }

                if (!ValidateP31ForMediaType(instanceOfQids, finalWorkQid, input.MediaType, input.ResolutionScope))
                {
                    _logger.LogInformation(
                        "{Provider}: Stage2 - rejected {Key} -> {QID}: P31 does not match {MediaType}",
                        Name, correlationKey, finalWorkQid, input.MediaType);
                    continue;
                }

                if (IsBookLike(input.MediaType))
                {
                    // An edition or translation record is never a book's identity: it must roll up to the
                    // book itself (P629), otherwise the next candidate or the title search is tried.
                    if (IsBareEditionRecord(instanceOfQids) && string.Equals(finalWorkQid, finalQid, StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation(
                            "{Provider}: Stage2 - rejected {Key} -> {QID}: edition or translation record with no parent work",
                            Name, correlationKey, finalWorkQid);
                        continue;
                    }

                    // The bridge can find the wrong edition by an exact ISBN. Check its parent before any
                    // of the candidate's claims, external IDs or sequence memberships can reach the library.
                    var workClaims = claims;
                    if (!string.Equals(finalWorkQid, finalQid, StringComparison.OrdinalIgnoreCase))
                    {
                        var (parentClaims, _, parentTypes) = await BuildClaimsForResolvedQidAsync(
                            finalWorkQid, false, finalWorkQid, null, input.FileLanguage, ct, isBook: true).ConfigureAwait(false);
                        if (!ValidateP31ForMediaType(parentTypes, finalWorkQid, input.MediaType, input.ResolutionScope)
                            || IsBareEditionRecord(parentTypes))
                        {
                            continue;
                        }

                        workClaims = parentClaims;
                        // The publisher's line on an edition is not the underlying work's series.
                        claims = claims.Where(c => !IsSeriesClaimKey(c.Key))
                            .Concat(workClaims.Where(c => IsSeriesClaimKey(c.Key))).ToList();
                    }

                    var names = claims.Concat(workClaims)
                        .Where(c => c.Key == MetadataFieldConstants.Title)
                        .Select(c => c.Value)
                        .Append(attempt.Candidate?.Label);
                    if (recovery || input.RequireBookEvidence)
                    {
                        var entity = (await _reconciler!.GetEntitiesAsync([finalWorkQid], resolveEntityLabels: false,
                            input.FileLanguage ?? "en", ct).ConfigureAwait(false)).GetValueOrDefault(finalWorkQid);
                        if (entity is null)
                        {
                            continue;
                        }

                        var titles = names.Concat(entity.Aliases).Append(entity.Label)
                            .Concat(entity.Claims.GetValueOrDefault("P1476")?.Select(c => c.Value?.RawValue) ?? []);
                        var authors = workClaims.Where(c => c.Key == MetadataFieldConstants.Author).Select(c => c.Value);
                        if (!BookEvidence.Confirms(input.Title, input.SeriesTitle, input.Author, titles, authors))
                        {
                            continue;
                        }

                        names = titles;
                    }
                    if (!BookTitleMatches(input.Title, input.SeriesTitle, names)
                        || !AuthorAgreesWithFile(input.Author, workClaims)
                        || !BookPositionAgrees(input, workClaims, attempt.UsePrimaryRollup && finalWorkQid == finalQid ? libResult.Series : []))
                    {
                        _logger.LogInformation("{Provider}: rejected book {Key} -> {Qid} due to conflicting title, creator or series position",
                            Name, correlationKey, finalWorkQid);
                        continue;
                    }
                }

                if (!IsResolvedYearCompatible(input.Year, claims, input.MediaType)
                    // A verified release may be a reissue; its date is not the original album date.
                    && !(input.MediaType == MediaType.Music
                        && input.BridgeIds?.TryGetValue("musicbrainz_release_id", out var releaseId) == true
                        && claims.Any(claim => claim.Key == "musicbrainz_release_id"
                            && string.Equals(claim.Value, releaseId, StringComparison.OrdinalIgnoreCase))))
                {
                    _logger.LogInformation(
                        "{Provider}: Stage2 - rejected {Key} -> {QID}: year mismatch for {MediaType} (hint={HintYear}, resolved={ResolvedYear})",
                        Name,
                        correlationKey,
                        finalWorkQid,
                        input.MediaType,
                        input.Year,
                        GetResolvedClaimsYear(claims));
                    continue;
                }
            }

            if (!attempt.UsePrimaryRollup)
            {
                _logger.LogInformation(
                    "{Provider}: Stage2 - accepted ranked fallback {Key} -> {QID} after rejecting higher candidate(s)",
                    Name, correlationKey, finalWorkQid);
            }

            var rolledUpBook = input is not null
                && IsBookLike(input.MediaType)
                && !string.Equals(finalWorkQid, finalQid, StringComparison.OrdinalIgnoreCase);

            return new AcceptedBridgeCandidate(
                finalQid,
                finalWorkQid,
                finalIsEdition,
                finalEditionQid,
                claims,
                collectedBridgeIds,
                attempt.Candidate,
                attempt.UsePrimaryRollup ? libResult.Rollup : null,
                attempt.UsePrimaryRollup && !rolledUpBook ? libResult.Series : [],
                attempt.UsePrimaryRollup ? libResult.Relationships : []);
        }

        return null;
    }

    private static IReadOnlyList<(BridgeCandidate? Candidate, string Qid, bool UsePrimaryRollup)> BuildBridgeCandidateAttempts(
        BridgeResolutionResult libResult)
    {
        var attempts = new List<(BridgeCandidate? Candidate, string Qid, bool UsePrimaryRollup)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(libResult.ResolvedEntityQid)
            && seen.Add(libResult.ResolvedEntityQid!))
        {
            attempts.Add((libResult.SelectedCandidate, libResult.ResolvedEntityQid!, true));
        }

        foreach (var candidate in libResult.Candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.Qid) || !seen.Add(candidate.Qid))
            {
                continue;
            }

            attempts.Add((candidate, candidate.Qid, false));
        }

        return attempts;
    }

    private static IReadOnlyList<ProviderClaim> AddImmediateBridgeSeriesClaims(
        IReadOnlyList<ProviderClaim> claims,
        IReadOnlyList<BridgeSeriesInfo> bridgeSeries)
    {
        var merged = claims.ToList();
        foreach (var series in bridgeSeries.Where(series =>
                     series.IsImmediateSeries
                     && !string.IsNullOrWhiteSpace(series.SeriesQid)))
        {
            var qid = series.SeriesQid!;
            var label = string.IsNullOrWhiteSpace(series.SeriesLabel) ? qid : series.SeriesLabel!;
            AddDistinctClaim(merged, MetadataFieldConstants.Series, label, series.Confidence);
            AddDistinctClaim(merged, "series_qid", $"{qid}::{label}", series.Confidence);

            if (!string.IsNullOrWhiteSpace(series.Position))
            {
                AddDistinctClaim(merged, MetadataFieldConstants.SeriesPosition, series.Position!, series.Confidence);

                var pairedPosition = series.Position!.Trim();
                AddDistinctClaim(merged, MetadataFieldConstants.SeriesPlacement, pairedPosition, series.Confidence);
                AddDistinctClaim(
                    merged,
                    MetadataFieldConstants.SeriesPlacement + MetadataFieldConstants.CompanionQidSuffix,
                    $"{qid}::{pairedPosition}",
                    series.Confidence);
            }

            if (!string.IsNullOrWhiteSpace(series.SourcePropertyId))
            {
                AddDistinctClaim(merged, MetadataFieldConstants.SeriesMembershipSource, series.SourcePropertyId!, 1.0);
            }
        }

        return merged;
    }

    private static void AddDistinctClaim(
        List<ProviderClaim> claims,
        string key,
        string value,
        double confidence)
    {
        if (!claims.Any(claim => string.Equals(claim.Key, key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(claim.Value, value, StringComparison.OrdinalIgnoreCase)))
        {
            claims.Add(new ProviderClaim(key, value, confidence));
        }
    }

    private sealed record AcceptedBridgeCandidate(
        string FinalQid,
        string FinalWorkQid,
        bool FinalIsEdition,
        string? FinalEditionQid,
        IReadOnlyList<ProviderClaim> Claims,
        IReadOnlyDictionary<string, string> CollectedBridgeIds,
        BridgeCandidate? SelectedCandidate,
        CanonicalRollup? BridgeRollup,
        IReadOnlyList<BridgeSeriesInfo> BridgeSeries,
        IReadOnlyList<BridgeRelationshipEdge> BridgeRelationships);

    internal static string? GetPreferredComicSeriesQid(
        WikidataResolveRequest request,
        string resolvedQid,
        IReadOnlyList<ProviderClaim> claims)
    {
        if (request.MediaType != MediaType.Comics
            || string.IsNullOrWhiteSpace(request.SeriesTitle)
            || string.IsNullOrWhiteSpace(resolvedQid)
            || claims.Count == 0)
        {
            return null;
        }

        var seriesCandidates = claims
            .Where(c => string.Equals(c.Key, "series_qid", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(c.Value))
            .Select(claim => ParseEntityReferenceClaim(claim.Value))
            .Where(c => c is not null)
            .Select(c => c!.Value)
            .Where(c => !string.IsNullOrWhiteSpace(c.Qid)
                        && !string.Equals(c.Qid, resolvedQid, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (seriesCandidates.Count == 0)
        {
            return null;
        }

        var normalizedSeriesTitle = NormalizeComicSeriesLookupText(request.SeriesTitle!);
        if (!string.IsNullOrWhiteSpace(normalizedSeriesTitle))
        {
            var exactMatch = seriesCandidates.FirstOrDefault(candidate =>
                string.Equals(
                    NormalizeComicSeriesLookupText(candidate.Label),
                    normalizedSeriesTitle,
                    StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(exactMatch.Qid))
            {
                return exactMatch.Qid;
            }
        }

        return seriesCandidates.Count == 1 ? seriesCandidates[0].Qid : null;
    }

    private static (string Qid, string Label)? ParseEntityReferenceClaim(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split("::", 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]))
        {
            return null;
        }

        return (parts[0], parts.Length > 1 ? parts[1] : string.Empty);
    }

    private static string NormalizeComicSeriesLookupText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = Regex.Replace(value, @"[^\p{L}\p{N}]+", " ");
        return normalized.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Checks whether the resolved entity's P31 (instance_of) values are compatible
    /// with the requested media type. Returns <c>true</c> when at least one P31 value
    /// is in the configured <c>instance_of_classes</c> and none are in <c>exclude_classes</c>.
    /// Returns <c>false</c> when P31 data is unavailable. Canonical media identity
    /// matching must fail closed; otherwise short or ambiguous titles like "1984"
    /// can auto-accept unrelated people, games, or organizations.
    /// </summary>
    private bool ValidateP31ForMediaType(
        IReadOnlyList<string> instanceOfQids,
        string qid,
        MediaType mediaType,
        string? resolutionScope = null)
    {
        if (instanceOfQids.Count == 0)
        {
            _logger.LogDebug(
                "{Provider}: P31 validation — {QID} has no P31 data for {MediaType}",
                Name, qid, mediaType);
            return false;
        }

        // An older provider config or bridge candidate may still accept comic characters as issues.
        if (mediaType == MediaType.Comics && instanceOfQids.Contains("Q1114461", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var mediaTypeKey = string.IsNullOrWhiteSpace(resolutionScope)
            ? mediaType.ToString()
            : resolutionScope;

        // Read the live config (not the startup snapshot) so allow-list edits hot reload.
        var config = CurrentConfig;

        // Check exclude list first — if ANY P31 is excluded, reject immediately.
        if (config.ExcludeClasses.TryGetValue(mediaTypeKey, out var excludedClasses)
            && excludedClasses.Count > 0)
        {
            var excludedSet = new HashSet<string>(excludedClasses, StringComparer.OrdinalIgnoreCase);
            if (instanceOfQids.Any(q => excludedSet.Contains(q)))
            {
                _logger.LogDebug(
                    "{Provider}: P31 validation — {QID} has excluded P31 [{P31}] for {MediaType}",
                    Name, qid, string.Join(", ", instanceOfQids), mediaTypeKey);
                return false;
            }
        }

        // Check include list — at least one P31 must be in instance_of_classes.
        if (config.InstanceOfClasses.TryGetValue(mediaTypeKey, out var expectedClasses)
            && expectedClasses.Count > 0)
        {
            var expectedSet = new HashSet<string>(expectedClasses, StringComparer.OrdinalIgnoreCase);
            if (!instanceOfQids.Any(q => expectedSet.Contains(q)))
            {
                _logger.LogDebug(
                    "{Provider}: P31 validation — {QID} P31 [{P31}] not in {MediaType} expected classes",
                    Name, qid, string.Join(", ", instanceOfQids), mediaTypeKey);
                return false;
            }
        }

        return true;
    }

    // ── Public Stage 2 facade ────────────────────────────────────────────────

    /// <summary>
    /// Single-request Wikidata identity resolution. Pure pass-through to
    /// <see cref="ResolveAsyncViaLibraryAsync"/>, which delegates to
    /// <c>Tuvima.Wikidata.BridgeResolutionService.ResolveAsync</c> and follows up with
    /// a Data Extension call to populate <c>Claims</c> + <c>CollectedBridgeIds</c>.
    /// <para>
    /// The hand-rolled <c>ResolveBridgeAsync</c> / <c>ResolveMusicAlbumAsync</c>
    /// / <c>ResolveByTextAsync</c> / <c>AutoDetectStrategy</c> / group-key
    /// helpers / sentinel detection were removed in Commit F2 of the adapter
    /// slimdown remediation. The library now owns all of this logic.
    /// </para>
    /// </summary>
    public async Task<WikidataResolveResult> ResolveAsync(
        WikidataResolveRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_reconciler is null)
        {
            return WikidataResolveResult.NotFound;
        }

        return await ResolveAsyncViaLibraryAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Batched Wikidata identity resolution. Pure pass-through to
    /// <see cref="ResolveBatchAsyncViaLibraryAsync"/>, which delegates to
    /// <c>Tuvima.Wikidata.BridgeResolutionService.ResolveBatchAsync</c> (the library
    /// natively groups requests by natural key — music album, bridge ID,
    /// text signature — so N callers asking for the same ISBN share a
    /// single Wikidata round-trip).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, WikidataResolveResult>> ResolveBatchAsync(
        IReadOnlyList<WikidataResolveRequest> requests,
        CancellationToken ct = default)
    {
        if (_reconciler is null || requests is null || requests.Count == 0)
        {
            return new Dictionary<string, WikidataResolveResult>(StringComparer.Ordinal);
        }

        return await ResolveBatchAsyncViaLibraryAsync(requests, ct).ConfigureAwait(false);
    }


    // ── Private: FetchWork / FetchPerson ─────────────────────────────────────

}
