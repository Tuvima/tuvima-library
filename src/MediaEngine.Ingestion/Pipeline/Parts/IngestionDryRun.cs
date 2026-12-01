using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Lists what the engine would do with the files under a folder, without changing anything.</summary>
public sealed class IngestionDryRun
{
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IMediaAssetRepository _assetRepo;
    private readonly IAssetHasher _hasher;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly IngestionOptions _options;
    private readonly IFileOrganizer _organizer;
    private readonly IProcessorRouter _processors;
    private readonly IScoringEngine _scorer;
    private readonly ScoringConfiguration _scoringConfig;
    private readonly IEnumerable<IMetadataTagger> _taggers;
    private readonly IngestionVaultGuard _vaultGuard;

    public IngestionDryRun(
        ILogger<IngestionEngine> logger,
        IMediaAssetRepository assetRepo,
        IAssetHasher hasher,
        ILibraryFolderResolver libraryFolderResolver,
        IOptions<IngestionOptions> options,
        IFileOrganizer organizer,
        IProcessorRouter processors,
        IScoringEngine scorer,
        ScoringConfiguration scoringConfig,
        IEnumerable<IMetadataTagger> taggers,
        IngestionVaultGuard vaultGuard)
    {
        _logger = logger;
        _assetRepo = assetRepo;
        _hasher = hasher;
        _libraryFolderResolver = libraryFolderResolver;
        _options = options.Value;
        _organizer = organizer;
        _processors = processors;
        _scorer = scorer;
        _scoringConfig = scoringConfig;
        _taggers = taggers;
        _vaultGuard = vaultGuard;
    }

    public async Task<IReadOnlyList<PendingOperation>> DryRunAsync(
        string rootPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var operations = new List<PendingOperation>();

        var files = Directory.EnumerateFiles(rootPath, "*.*", SearchOption.AllDirectories);

        foreach (var filePath in files)
        {
            ct.ThrowIfCancellationRequested();

            // A Vault file is never listed, hashed or read by a dry run (Videos spec D17): it is absent from the answer.
            if (await _vaultGuard.IsVaultFilePathAsync(filePath, ct).ConfigureAwait(false))
            {
                continue;
            }

            try
            {
                var ops = await SimulateFileAsync(filePath, ct).ConfigureAwait(false);
                operations.AddRange(ops);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DryRun: error simulating {Path}", filePath);
            }
        }

        return operations;
    }

    internal async Task<IEnumerable<PendingOperation>> SimulateFileAsync(
        string filePath, CancellationToken ct)
    {
        var ops = new List<PendingOperation>();

        // Hash (read-only — no side effects).
        var hash = await _hasher.ComputeAsync(filePath, ct).ConfigureAwait(false);

        // Duplicate check.
        var existing = await _assetRepo.FindByHashAsync(hash.Hex, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            ops.Add(new PendingOperation
            {
                SourcePath = filePath,
                DestinationPath = filePath,
                OperationKind = "Skip",
                Reason = $"Duplicate of existing asset (hash={hash.Hex[..12]})",
            });
            return ops;
        }

        // Process.
        var result = await _processors.ProcessAsync(filePath, ct).ConfigureAwait(false);
        if (result.IsCorrupt)
        {
            ops.Add(new PendingOperation
            {
                SourcePath = filePath,
                DestinationPath = filePath,
                OperationKind = "Quarantine",
                Reason = result.CorruptReason,
            });
            return ops;
        }

        // Build a minimal candidate for path calculation.
        var assetId = Guid.NewGuid();
        var claims = IngestionClaims.BuildClaims(assetId, result);
        var scored = await _scorer.ScoreEntityAsync(new ScoringContext
        {
            EntityId = assetId,
            Claims = claims,
            ProviderWeights = new Dictionary<Guid, double> { [LocalProcessorProviderId] = 1.0 },
            Configuration = _scoringConfig,
        }, ct).ConfigureAwait(false);

        var candidate = new IngestionCandidate
        {
            Path = filePath,
            EventType = FileEventType.Created,
            DetectedAt = DateTimeOffset.UtcNow,
            ReadyAt = DateTimeOffset.UtcNow,
        };
        candidate.Metadata = IngestionClaims.BuildMetadataDict(scored);
        candidate.DetectedMediaType = result.DetectedType;

        // Simulate move.
        if (_options.AutoOrganize && !string.IsNullOrWhiteSpace(_options.LibraryRoot))
        {
            var dryRunTemplate = _options.ResolveTemplate(candidate.DetectedMediaType?.ToString());
            var dryRunLibrary = _libraryFolderResolver.ResolveForPath(filePath);
            var relative = LibraryOrganizationPath.Calculate(_organizer, candidate, dryRunLibrary, dryRunTemplate);
            // The template names the path inside the type's own folder, including the filename.
            var destPath = Path.Combine(
                LibraryOrganizationPath.TypeFolder(dryRunLibrary, _options.LibraryRoot, candidate.DetectedMediaType), relative);

            ops.Add(new PendingOperation
            {
                SourcePath = filePath,
                DestinationPath = destPath,
                OperationKind = "Move",
                Reason = $"AutoOrganize template: {dryRunTemplate}",
            });
        }

        // Simulate write-back.
        if (_options.WriteBack && candidate.Metadata is not null)
        {
            var tagger = _taggers.FirstOrDefault(t => t.CanHandle(filePath));
            if (tagger is not null)
            {
                ops.Add(new PendingOperation
                {
                    SourcePath = filePath,
                    DestinationPath = filePath,
                    OperationKind = "WriteTag",
                    Reason = $"Tagger: {tagger.GetType().Name}; " +
                                      $"{candidate.Metadata.Count} tag(s)",
                });

                if (result.CoverImage is { Length: > 0 })
                {
                    ops.Add(new PendingOperation
                    {
                        SourcePath = filePath,
                        DestinationPath = filePath,
                        OperationKind = "WriteCoverArt",
                        Reason = $"Cover image {result.CoverImage.Length} bytes",
                    });
                }
            }
        }

        return ops;
    }

    // =========================================================================
    // Initial directory scan
    // =========================================================================
}
