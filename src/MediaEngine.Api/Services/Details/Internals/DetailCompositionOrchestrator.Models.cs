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
    private sealed record WorkContributorResult(IReadOnlyList<CastCreditDto> CastCredits);
    private sealed record WorkArtworkFallback
    {
        public string? CoverUrl { get; init; }
        public string? SquareUrl { get; init; }
        public string? BackgroundUrl { get; init; }
        public string? BannerUrl { get; init; }
    }
    private sealed record DescriptionSelection(string? Text, string? SourceKey, bool IsGeneratedFallback);
    private sealed record CollectionDetailRow(Guid Id, string? DisplayName, string? CollectionType, string? WikidataQid, string? Description, string? Tagline, string? CoverUrl, string? BackgroundUrl, string? BannerUrl, string? LogoUrl, string? HeroBrandLabel, string? HeroBrandImageUrl);
    private sealed record SequenceLabels(string ContainerLabel, string ItemLabel, string ItemPluralLabel, string? GroupLabel);
    private sealed record SequenceContainerMetadataRow(string? Description, string? WikipediaUrl);

    private sealed record CollectionWorkSummary(
        string Id,
        string MediaType,
        int? Ordinal,
        string Title,
        string? Description,
        string? Season,
        string? Episode,
        string? TrackNumber,
        int? DiscNumber,
        string? Duration,
        string? Year,
        string? Artist,
        bool IsExplicit,
        string? Quality,
        double? ProgressPercent,
        bool HasAsset,
        string? Ownership,
        bool IsCatalogOnly,
        string? ArtworkUrl,
        string? BackgroundUrl,
        string? AssetId)
    {
        public double? PositionSeconds { get; init; }
        public string? EpisodeStillUrl { get; init; }
        public int? EpisodeStillWidthPx { get; init; }
        public int? EpisodeStillHeightPx { get; init; }
        /// <summary>Date Library checks TheTVDB again for this episode's missing picture; null when it has none missing.</summary>
        public string? StandInRetryAfter { get; init; }
        public double? DurationSeconds { get; init; }
        public string? LastAccessed { get; init; }
        public double? SequenceSort { get; init; }
        public string? SequenceLabel { get; init; }
        public string? MembershipScope { get; init; }

        /// <summary>The work's own decimal position (<c>works.ordinal_sort</c>); <see cref="Ordinal"/> drops decimals.</summary>
        public double? OrdinalSort { get; init; }

        /// <summary>The retail Series position as the source wrote it ("1.5").</summary>
        public string? RetailSeriesPosition { get; init; }
        public string? DetailRoute { get; init; }

        /// <summary>The folder a video sits in inside its Videos series (the section work), as a stable key; null for a video straight under the series or for any other media.</summary>
        public string? SectionKey { get; init; }
        public string? SectionTitle { get; init; }

        /// <summary>The section's own place among its siblings (<c>works.ordinal</c>), the order the editor lists folders in.</summary>
        public int? SectionOrdinal { get; init; }

        /// <summary>The name of the folder a sub-folder sits in, when that folder is itself a section ("Parent / Child").</summary>
        public string? SectionParentTitle { get; init; }

        public bool IsOwned =>
            HasAsset
            && !IsCatalogOnly
            && !string.Equals(Ownership, "Unowned", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Ownership, "Missing", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record SeasonArtworkPresentation(
        string EntityId,
        string? ArtworkSmallUrl,
        string? ArtworkUrl,
        string? BackgroundArtworkUrl);

    private sealed record ContributorEntry(string Name, string? Qid, int SortOrder);

}
