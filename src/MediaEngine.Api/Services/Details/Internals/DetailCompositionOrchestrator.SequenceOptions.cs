using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Models;
using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Persons;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;
using static MediaEngine.Api.Services.Details.Internals.DetailPresentationPolicy;
using SeriesManifestItemDto = MediaEngine.Domain.Models.SeriesManifestItemDto;
using SeriesManifestViewDto = MediaEngine.Domain.Models.SeriesManifestViewDto;

namespace MediaEngine.Api.Services.Details.Internals;

internal sealed partial class DetailCompositionOrchestrator
{
    private async Task<List<SequenceContainerOptionViewModel>> ResolveLinkedManifestSequenceContainerOptionsAsync(
        Guid workId,
        DetailEntityType entityType,
        string mediaType,
        CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var rows = await DetailSequenceReadRepository.QueryLinkedManifestContainersAsync(conn, workId, ct);

        var mediaScope = SeriesMediaFilter(entityType, mediaType);
        var options = new List<SequenceContainerOptionViewModel>();
        foreach (var row in rows)
        {
            var collectionId = StringValue(row.CollectionId);
            var containerId = StringValue(row.ContainerId);
            IReadOnlyList<SeriesManifestItemRecord> manifestItems = string.IsNullOrWhiteSpace(containerId)
                ? Array.Empty<SeriesManifestItemRecord>()
                : await _seriesManifests.GetItemsBySeriesQidAsync(containerId, ct);
            var memberFingerprint = BuildManifestMemberFingerprint(manifestItems);
            IReadOnlyList<string> collectionAliases = new[] { collectionId, memberFingerprint }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Cast<string>()
                .ToList();
            AddSequenceContainerOption(
                options,
                containerId,
                FormatSequenceContainerTitle(StringValue(row.ContainerTitle)),
                mediaScope,
                sourceContainerId: StringValue(row.ContainerId),
                equivalentContainerIds: collectionAliases);
        }

        return options;
    }

    private static string? BuildManifestMemberFingerprint(IReadOnlyList<SeriesManifestItemRecord> items)
    {
        var positionedMainMembers = items
            .Where(item => string.Equals(item.MembershipScope, SeriesMembershipScopeNames.MainSequence, StringComparison.OrdinalIgnoreCase))
            .Select(item => new
            {
                Title = NormalizeSeriesTitle(item.ItemLabel),
                Position = ManifestSourcePosition(item),
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Title) && item.Position.HasValue)
            .OrderBy(item => item.Position)
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (positionedMainMembers.Count < 2)
        {
            return null;
        }

        var identity = string.Join('|', positionedMainMembers.Select(item =>
            $"{item.Position!.Value.ToString("0.####", CultureInfo.InvariantCulture)}:{item.Title}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        return $"sequence-fingerprint:{hash}";
    }

    private static IReadOnlyList<SequenceContainerOptionViewModel> ResolveSequenceContainerOptions(LibraryItemDetail detail, DetailEntityType entityType)
    {
        var mediaScope = SeriesMediaFilter(entityType, detail.MediaType);
        var options = new List<SequenceContainerOptionViewModel>();
        var seriesTitle = FirstText(detail.Series, GetDetailCanonicalValue(detail, MetadataFieldConstants.Series));
        var defaultContainerId = NormalizeSequenceContainerId(GetDetailCanonicalValue(detail, "default_sequence_container_id"));
        var defaultContainerTitle = GetDetailCanonicalValue(detail, "default_sequence_container_label");

        AddSequenceContainerOption(options, defaultContainerId, defaultContainerTitle, mediaScope, sourceContainerId: defaultContainerId);
        AddSequenceContainerOptionFromCanonicalQid(options, GetDetailCanonicalValue(detail, "series_qid"), seriesTitle, mediaScope);
        AddSequenceContainerOptionFromCanonicalQid(options, GetDetailCanonicalValue(detail, "part_of_the_series_qid"), seriesTitle, mediaScope);
        AddSequenceContainerOptionFromCanonicalQid(options, GetDetailCanonicalValue(detail, "part_of_series_qid"), seriesTitle, mediaScope);

        if (options.Count == 0 && !string.IsNullOrWhiteSpace(seriesTitle))
        {
            AddSequenceContainerOption(options, seriesTitle, seriesTitle, mediaScope, sourceContainerId: null);
        }

        return options;
    }

    private static void AddSequenceContainerOptionFromCanonicalQid(List<SequenceContainerOptionViewModel> options, string? rawQidValue, string? title, string mediaScope)
    {
        var parsed = ParseQidLabel(rawQidValue);
        AddSequenceContainerOption(options, parsed.Qid, FirstText(title, parsed.Label), mediaScope, sourceContainerId: parsed.Qid);
    }

    private static void AddSequenceContainerOption(
        List<SequenceContainerOptionViewModel> options,
        string? containerId,
        string? title,
        string mediaScope,
        string? sourceContainerId = null,
        IReadOnlyList<string>? equivalentContainerIds = null)
    {
        if (string.IsNullOrWhiteSpace(containerId))
        {
            return;
        }

        var normalizedContainerId = NormalizeSequenceContainerId(containerId) ?? containerId.Trim();
        var normalizedSourceContainerId = NormalizeSequenceContainerId(sourceContainerId) ?? sourceContainerId?.Trim();
        var candidate = new SequenceContainerOptionViewModel
        {
            ContainerId = normalizedContainerId,
            SourceContainerId = normalizedSourceContainerId,
            ContainerTitle = FormatSequenceContainerTitle(FirstText(title, containerId)) ?? "Series",
            MediaScope = mediaScope,
            EquivalentContainerIds = BuildSequenceContainerAliases(
                normalizedContainerId,
                normalizedSourceContainerId,
                equivalentContainerIds),
        };

        var existingIndex = options.FindIndex(option => ShouldMergeSequenceContainerOptions(option, candidate));
        if (existingIndex >= 0)
        {
            options[existingIndex] = MergeSequenceContainerOptions(options[existingIndex], candidate);
            return;
        }

        options.Add(candidate);
    }

    private static IReadOnlyList<SequenceContainerOptionViewModel> DeduplicateSequenceContainerOptions(
        IReadOnlyList<SequenceContainerOptionViewModel> options)
    {
        if (options.Count <= 1)
        {
            return options;
        }

        var distinct = new List<SequenceContainerOptionViewModel>();
        foreach (var option in options)
        {
            var existingIndex = distinct.FindIndex(existing => ShouldMergeSequenceContainerOptions(existing, option));
            if (existingIndex >= 0)
            {
                distinct[existingIndex] = MergeSequenceContainerOptions(distinct[existingIndex], option);
                continue;
            }

            distinct.Add(option);
        }

        return distinct;
    }

    private static IReadOnlyList<string> BuildSequenceContainerAliases(
        string? containerId,
        string? sourceContainerId,
        IReadOnlyList<string>? extraIds)
    {
        var aliases = new List<string>();
        AddSequenceContainerAlias(aliases, containerId);
        AddSequenceContainerAlias(aliases, sourceContainerId);
        if (extraIds is not null)
        {
            foreach (var id in extraIds)
            {
                AddSequenceContainerAlias(aliases, id);
            }
        }

        return aliases;
    }

    private static void AddSequenceContainerAlias(List<string> aliases, string? value)
    {
        var normalized = NormalizeSequenceContainerId(value) ?? value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized)
            || aliases.Any(alias => SequenceContainerIdEquals(alias, normalized)))
        {
            return;
        }

        aliases.Add(normalized);
    }

    private static bool ShouldMergeSequenceContainerOptions(
        SequenceContainerOptionViewModel existing,
        SequenceContainerOptionViewModel candidate)
    {
        if (SequenceContainerOptionMatches(existing, candidate.ContainerId)
            || SequenceContainerOptionMatches(existing, candidate.SourceContainerId)
            || candidate.EquivalentContainerIds.Any(alias => SequenceContainerOptionMatches(existing, alias)))
        {
            return true;
        }

        return false;
    }

    private static SequenceContainerOptionViewModel MergeSequenceContainerOptions(
        SequenceContainerOptionViewModel existing,
        SequenceContainerOptionViewModel candidate)
    {
        var aliases = BuildSequenceContainerAliases(
            PreferRoutableContainerId(existing.ContainerId, candidate.ContainerId),
            PreferSourceContainerId(existing, candidate),
            existing.EquivalentContainerIds.Concat(candidate.EquivalentContainerIds).ToList());

        return new SequenceContainerOptionViewModel
        {
            ContainerId = PreferRoutableContainerId(existing.ContainerId, candidate.ContainerId),
            SourceContainerId = PreferSourceContainerId(existing, candidate),
            ContainerTitle = PreferSequenceContainerTitle(existing, candidate),
            MediaScope = FirstText(existing.MediaScope, candidate.MediaScope),
            IsSelected = existing.IsSelected || candidate.IsSelected,
            IsDefault = existing.IsDefault || candidate.IsDefault,
            EquivalentContainerIds = aliases,
        };
    }

    private static string PreferRoutableContainerId(string existingId, string candidateId)
        => Guid.TryParse(existingId, out _)
            ? existingId
            : Guid.TryParse(candidateId, out _)
                ? candidateId
                : existingId;

    private static string? PreferSourceContainerId(
        SequenceContainerOptionViewModel existing,
        SequenceContainerOptionViewModel candidate)
    {
        var ids = new[]
        {
            existing.SourceContainerId,
            candidate.SourceContainerId,
            existing.ContainerId,
            candidate.ContainerId,
        };

        return ids.FirstOrDefault(IsWikidataQid)
            ?? ids.FirstOrDefault(IsProviderSequenceContainerId)
            ?? ids.FirstOrDefault(id => !Guid.TryParse(id, out _));
    }

    private static string PreferSequenceContainerTitle(
        SequenceContainerOptionViewModel existing,
        SequenceContainerOptionViewModel candidate)
    {
        if (IsWikidataQid(candidate.ContainerId)
            && IsProviderSequenceContainerId(existing.ContainerId)
            && !string.IsNullOrWhiteSpace(candidate.ContainerTitle))
        {
            return candidate.ContainerTitle;
        }

        if (Guid.TryParse(existing.ContainerId, out _)
            && IsManifestBackedSequenceContainerId(candidate.ContainerId)
            && !string.IsNullOrWhiteSpace(candidate.ContainerTitle))
        {
            return candidate.ContainerTitle;
        }

        if (string.IsNullOrWhiteSpace(existing.ContainerTitle) || IsSequenceContainerIdLike(existing.ContainerTitle))
        {
            return candidate.ContainerTitle;
        }

        return existing.ContainerTitle;
    }

    private static bool SequenceContainerOptionMatches(SequenceContainerOptionViewModel? option, string? containerId)
    {
        if (option is null || string.IsNullOrWhiteSpace(containerId))
        {
            return false;
        }

        return SequenceContainerIdEquals(option.ContainerId, containerId)
            || SequenceContainerIdEquals(option.SourceContainerId, containerId)
            || option.EquivalentContainerIds.Any(alias => SequenceContainerIdEquals(alias, containerId));
    }

    private static bool IsLocalOrProviderBackedSequenceContainer(SequenceContainerOptionViewModel option)
        => Guid.TryParse(option.ContainerId, out _)
           || Guid.TryParse(option.SourceContainerId, out _)
           || IsProviderSequenceContainerId(option.ContainerId)
           || IsProviderSequenceContainerId(option.SourceContainerId)
           || option.EquivalentContainerIds.Any(alias => Guid.TryParse(alias, out _) || IsProviderSequenceContainerId(alias));

    private static bool IsProviderBackedSequenceContainer(SequenceContainerOptionViewModel option)
        => IsProviderSequenceContainerId(option.ContainerId)
           || IsProviderSequenceContainerId(option.SourceContainerId)
           || option.EquivalentContainerIds.Any(IsProviderSequenceContainerId);

    private static bool IsComicSequenceEntity(DetailEntityType entityType)
        => entityType is DetailEntityType.ComicIssue or DetailEntityType.ComicSeries;

    private static bool IsWikidataOnlySequenceContainer(SequenceContainerOptionViewModel option)
    {
        var identities = new[] { option.ContainerId, option.SourceContainerId }
            .Concat(option.EquivalentContainerIds)
            .Where(identity => !string.IsNullOrWhiteSpace(identity))
            .ToList();
        return identities.Any(IsWikidataQid)
            && !identities.Any(identity => Guid.TryParse(identity, out _) || IsProviderSequenceContainerId(identity));
    }

    private static List<SequenceContainerOptionViewModel> PreferWikidataLinkedSequenceContainers(
        IReadOnlyList<SequenceContainerOptionViewModel> options)
    {
        var wikidataOptions = options
            .Where(option => IsWikidataQid(option.SourceContainerId) || IsWikidataQid(option.ContainerId))
            .ToList();
        if (wikidataOptions.Count == 0)
        {
            return options.ToList();
        }

        return options
            .Where(option =>
                IsWikidataQid(option.SourceContainerId)
                || IsWikidataQid(option.ContainerId)
                || wikidataOptions.Any(wikidata => ShouldMergeSequenceContainerOptions(option, wikidata)))
            .ToList();
    }

    private static bool IsTitleOnlySequenceContainerOption(SequenceContainerOptionViewModel option)
        => string.IsNullOrWhiteSpace(option.SourceContainerId)
           && !Guid.TryParse(option.ContainerId, out _)
           && !IsManifestBackedSequenceContainerId(option.ContainerId);

    private static bool IsManifestBackedSequenceContainerId(string? containerId)
        => IsWikidataQid(containerId) || IsProviderSequenceContainerId(containerId);

    private static bool IsProviderSequenceContainerId(string? containerId)
        => !string.IsNullOrWhiteSpace(containerId)
           && containerId.Contains(':', StringComparison.Ordinal)
           && !IsWikidataQid(containerId);

    private static bool IsSequenceContainerIdLike(string? value)
        => IsWikidataQid(value)
           || Guid.TryParse(value, out _)
           || IsProviderSequenceContainerId(value);

    private async Task<SequenceContainerOptionViewModel?> ResolveLocalSequenceContainerOptionAsync(Guid workId, DetailEntityType entityType, string mediaType, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var row = await DetailSequenceReadRepository.FindLocalSequenceContainerAsync(conn, workId, ct);

        var title = StringValue(row?.SeriesTitle);
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var qid = ExtractQid(StringValue(row?.SeriesQid));
        var providerKey = StringValue(row?.ProviderKey);
        var collectionId = StringValue(row?.CollectionId);
        return new SequenceContainerOptionViewModel
        {
            ContainerId = collectionId ?? qid ?? title,
            SourceContainerId = FirstText(qid, providerKey),
            ContainerTitle = title,
            MediaScope = SeriesMediaFilter(entityType, mediaType),
            EquivalentContainerIds = BuildSequenceContainerAliases(
                collectionId,
                qid,
                string.IsNullOrWhiteSpace(providerKey) ? Array.Empty<string>() : [providerKey]),
        };
    }

    private static string? GetDetailCanonicalValue(LibraryItemDetail detail, string key)
        => detail.CanonicalValues.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;

    private static DateTimeOffset? GetCanonicalLastScoredAt(LibraryItemDetail detail, string key)
        => detail.CanonicalValues.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.LastScoredAt;

    private static string? GetCanonicalProviderId(LibraryItemDetail detail, string key)
        => detail.CanonicalValues.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.WinningProviderId;

}
