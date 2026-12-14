using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Reads what is known about a file (its stored values, multi-value lists and claims) into the hints a retail search is made from.
/// </summary>
public sealed class RetailFileHints
{
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ICanonicalValueArrayRepository _arrayRepo;

    public RetailFileHints(
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        ICanonicalValueArrayRepository arrayRepo)
    {
        _claimRepo = claimRepo;
        _canonicalRepo = canonicalRepo;
        _arrayRepo = arrayRepo;
    }

    internal async Task<Dictionary<string, string>> BuildFileHintsAsync(Guid entityId, CancellationToken ct)
    {
        var batched = await BuildFileHintsBatchAsync([entityId], ct).ConfigureAwait(false);
        return batched.GetValueOrDefault(entityId)
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    internal async Task<IReadOnlyDictionary<Guid, Dictionary<string, string>>> BuildFileHintsBatchAsync(
        IReadOnlyList<Guid> entityIds,
        CancellationToken ct)
    {
        var ids = entityIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, Dictionary<string, string>>();
        }

        var canonicalBatch = await _canonicalRepo.GetByEntitiesAsync(ids, ct).ConfigureAwait(false);
        var arrayBatch = await _arrayRepo.GetAllByEntitiesAsync(ids, ct).ConfigureAwait(false);
        var claimBatch = await _claimRepo.GetByEntitiesAsync(ids, ct).ConfigureAwait(false);

        var result = new Dictionary<Guid, Dictionary<string, string>>();
        foreach (var entityId in ids)
        {
            ct.ThrowIfCancellationRequested();
            var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            MergeFileHints(
                hints,
                canonicalBatch.GetValueOrDefault(entityId) ?? [],
                arrayBatch.GetValueOrDefault(entityId),
                claimBatch.GetValueOrDefault(entityId) ?? []);
            result[entityId] = hints;
        }

        return result;
    }

    private static void MergeFileHints(
        Dictionary<string, string> hints,
        IReadOnlyList<CanonicalValue> canonicals,
        IReadOnlyDictionary<string, IReadOnlyList<CanonicalArrayEntry>>? arrays,
        IReadOnlyList<MetadataClaim> claims)
    {
        foreach (var c in canonicals)
        {
            if (!string.IsNullOrWhiteSpace(c.Key) && !string.IsNullOrWhiteSpace(c.Value))
            {
                hints.TryAdd(c.Key, SearchValue(c, claims));
            }
        }

        if (arrays is not null)
        {
            foreach (var (key, entries) in arrays)
            {
                if (hints.ContainsKey(key))
                {
                    continue;
                }

                var values = entries
                    .OrderBy(entry => entry.Ordinal)
                    .Select(entry => TextEncodingRepair.RepairMojibake(entry.Value))
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (values.Count > 0)
                {
                    hints.TryAdd(key, JoinHintValues(key, values));
                }
            }
        }

        foreach (var group in claims
            .Where(claim => !string.IsNullOrWhiteSpace(claim.ClaimKey)
                && !string.IsNullOrWhiteSpace(claim.ClaimValue))
            .GroupBy(claim => claim.ClaimKey, StringComparer.OrdinalIgnoreCase))
        {
            if (hints.ContainsKey(group.Key))
            {
                continue;
            }

            var values = group
                .OrderByDescending(claim => claim.IsUserLocked)
                .ThenByDescending(claim => claim.Confidence)
                .ThenByDescending(claim => claim.ClaimedAt)
                .Select(claim => TextEncodingRepair.RepairMojibake(claim.ClaimValue.Trim()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (values.Count > 0)
            {
                hints.TryAdd(group.Key, JoinHintValues(group.Key, values));
            }
        }
    }

    // An interrupted provider may have published its typography before the job was committed.
    // Retain the original search spelling for equivalent quotes without changing display metadata.
    internal static string SearchValue(CanonicalValue canonical, IReadOnlyList<MetadataClaim> claims)
    {
        var value = TextEncodingRepair.RepairMojibake(canonical.Value);
        if (canonical.Key is not (MetadataFieldConstants.Title or MetadataFieldConstants.Album
                or MetadataFieldConstants.Series or MetadataFieldConstants.ShowName)
            || canonical.WinningProviderId is not { } winner || WellKnownProviders.IsFileSource(winner)
            || WellKnownProviders.IsUserSource(winner) || canonical.IsConflicted)
        {
            return value;
        }

        MetadataClaim? file = null;
        foreach (var claim in claims)
        {
            if (!claim.IsCurrent || !string.Equals(claim.ClaimKey, canonical.Key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (claim.IsUserLocked || WellKnownProviders.IsUserSource(claim.ProviderId))
            {
                return value;
            }

            if (claim.ProviderId == WellKnownProviders.LocalProcessor
                && (file is null || claim.ClaimedAt > file.ClaimedAt))
            {
                file = claim;
            }
        }
        if (file is null)
        {
            return value;
        }

        var original = TextEncodingRepair.RepairMojibake(file.ClaimValue);
        return StraightQuotes(original) == StraightQuotes(value) ? original : value;

        static string StraightQuotes(string text) => text.Replace('\u2018', '\'').Replace('\u2019', '\'')
            .Replace('\u201c', '"').Replace('\u201d', '"');
    }

    private static string JoinHintValues(string key, IReadOnlyList<string> values)
    {
        if (values.Count == 1 || !IsMultiValueCreatorHint(key))
        {
            return values[0];
        }

        return string.Join(" and ", values);
    }

    private static bool IsMultiValueCreatorHint(string key) =>
        key.Equals(MetadataFieldConstants.Author, StringComparison.OrdinalIgnoreCase)
        || key.Equals(MetadataFieldConstants.Artist, StringComparison.OrdinalIgnoreCase)
        || key.Equals(MetadataFieldConstants.Composer, StringComparison.OrdinalIgnoreCase)
        || key.Equals(MetadataFieldConstants.Director, StringComparison.OrdinalIgnoreCase)
        || key.Equals(MetadataFieldConstants.Narrator, StringComparison.OrdinalIgnoreCase)
        || key.Equals(MetadataFieldConstants.Illustrator, StringComparison.OrdinalIgnoreCase)
        || key.Equals("writer", StringComparison.OrdinalIgnoreCase);
}
