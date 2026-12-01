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
/// What the retail matcher reads from the current configuration snapshot: the snapshot itself, the configured language and country, the lease size and whether music is matched album by album.
/// </summary>
public sealed class RetailExecutionSettings
{
    private readonly IPipelineExecutionSnapshotProvider _configurationSnapshots;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;

    public RetailExecutionSettings(
        IPipelineExecutionSnapshotProvider configurationSnapshots,
        IEnumerable<IExternalMetadataProvider> providers)
    {
        _configurationSnapshots = configurationSnapshots;
        _providers = providers;
    }

    internal PipelineExecutionSnapshot GetExecutionSnapshot() =>
        _configurationSnapshots.Current;

    internal (string Language, string MusicCountry, string RegionCountry) GetConfiguredLocale()
    {
        var core = GetExecutionSnapshot().Core;
        var rawLanguage = string.IsNullOrWhiteSpace(core.Language.Metadata)
            ? "en"
            : core.Language.Metadata.Trim();
        var language = rawLanguage
            .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)[0]
            .ToLowerInvariant();
        var regionCountry = string.IsNullOrWhiteSpace(core.Country)
            ? "US"
            : core.Country.Trim().ToUpperInvariant();
        return (language, regionCountry.ToLowerInvariant(), regionCountry);
    }

    internal int GetBatchSize() =>
        Math.Max(1, GetExecutionSnapshot().Core.Pipeline.LeaseSizes.Retail);

    internal bool ShouldUseAppleMusicAlbumBatch()
    {
        var snapshot = GetExecutionSnapshot();
        var pipeline = snapshot.Pipelines.GetPipelineForMediaType(MediaType.Music);
        var providerConfigs = snapshot.Providers;
        var rankedProviders = pipeline.Providers.Count > 0
            ? pipeline.Providers.OrderBy(p => p.Rank).Select(p => p.Name).ToList()
            : providerConfigs.Select(p => p.Name).ToList();
        var firstEnabledProvider = ProviderExecutionFilter.EnabledProviderNames(
                rankedProviders,
                _providers,
                providerConfigs)
            .FirstOrDefault();
        var firstEnabledEntry = pipeline.Providers
            .OrderBy(p => p.Rank)
            .FirstOrDefault(p => string.Equals(p.Name, firstEnabledProvider, StringComparison.OrdinalIgnoreCase));

        return string.Equals(firstEnabledProvider, "apple_api", StringComparison.OrdinalIgnoreCase)
            && IsIdentityPurpose(firstEnabledEntry?.Purpose);
    }
}
