using System.Text.Json;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The third step: reads the file, adds what its path and any NFO file say, cleans the title and quarantines a corrupt file.</summary>
public sealed class ProcessStage
{
    private readonly IProcessorRouter _processors;
    private readonly IIngestionLogRepository _ingestionLog;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly ISmartLabeler _smartLabeler;
    private readonly IItemExtrasScanner _extrasScanner;
    private readonly IngestionOperations _ops;

    public ProcessStage(
        IProcessorRouter processors,
        IIngestionLogRepository ingestionLog,
        ILogger<IngestionEngine> logger,
        ISmartLabeler smartLabeler,
        IItemExtrasScanner extrasScanner,
        IngestionOperations ops)
    {
        _processors = processors;
        _ingestionLog = ingestionLog;
        _logger = logger;
        _smartLabeler = smartLabeler;
        _extrasScanner = extrasScanner;
        _ops = ops;
    }

    // Which NFO reading applies: Movies or TV libraries only. The plain Videos kind keeps its own NFO reading.
    internal static NfoTitleKind? NfoKindFor(IngestionPipelineContext context, Processors.Models.ProcessorResult result)
    {
        var types = context.Library?.MediaTypes;
        if (types is { Count: > 0 })
        {
            if (types.Contains(MediaType.TV) && (!types.Contains(MediaType.Movies) || HasEpisodeClaims(result)))
            {
                return NfoTitleKind.Episode;
            }

            return types.Contains(MediaType.Movies) ? NfoTitleKind.Film : null;
        }

        return result.DetectedType switch
        {
            MediaType.TV => NfoTitleKind.Episode,
            MediaType.Movies => NfoTitleKind.Film,
            _ => null,
        };
    }

    internal static bool HasEpisodeClaims(Processors.Models.ProcessorResult result) =>
        result.Claims.Any(c => c.Key is MetadataFieldConstants.ShowName or MetadataFieldConstants.EpisodeNumber or MetadataFieldConstants.SeasonNumber);

    internal async Task RunProcessStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var durableOperation = context.DurableOperation;
        var logEntryId = context.LogEntryId;
        var hash = context.Hash!;
        // Step 6: process.
        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Parsing, 25, "Parsing media file.", ct).ConfigureAwait(false);
        var result = await _processors.ProcessAsync(candidate.Path, ct).ConfigureAwait(false);

        // Step 6a: organisation-hint prescan.
        // Side-by-side-with-Plex plan §G. Pulls Plex / Jellyfin bridge ID
        // brackets (`{imdb-tt...}`, `[tvdbid-...]`, etc.) and the Tuvima
        // legacy `(Q12345)` marker straight out of the path and injects
        // them as high-confidence claims. When the library is curated,
        // retail Stage 1 and Wikidata Stage 2 can short-circuit external
        // lookups using the seeded IDs.
        var pathHints = OrganizationHintParser.Parse(candidate.Path);
        if (pathHints.HasHints && pathHints.BridgeIds.Count > 0)
        {
            var hintedClaims = new List<Processors.Models.ExtractedClaim>(result.Claims);
            foreach (var (key, value) in pathHints.BridgeIds)
            {
                // Don't overwrite a bridge ID the processor already extracted
                // from embedded tags — embedded data is at least as reliable.
                if (hintedClaims.Any(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                hintedClaims.Add(new Processors.Models.ExtractedClaim
                {
                    Key = key,
                    Value = value,
                    Confidence = ClaimConfidence.BridgeId,
                });
            }

            result = new Processors.Models.ProcessorResult
            {
                FilePath = result.FilePath,
                DetectedType = result.DetectedType,
                Claims = hintedClaims,
                CoverImage = result.CoverImage,
                CoverImageMimeType = result.CoverImageMimeType,
                IsCorrupt = result.IsCorrupt,
                CorruptReason = result.CorruptReason,
                MediaTypeCandidates = result.MediaTypeCandidates,
            };

            _logger.LogInformation(
                "OrganizationHintParser: seeded {Count} bridge ID claim(s) from path for {File} — {Keys}",
                pathHints.BridgeIds.Count, Path.GetFileName(candidate.Path),
                string.Join(", ", pathHints.BridgeIds.Keys));
        }

        // Step 6a-2: NFO files beside films and shows (spec "NFO IDs as match evidence"). Movies and TV libraries only; the IDs are
        // treated like IDs in a folder name, and a disagreement with one is never settled silently.
        if (!context.IsVault && NfoKindFor(context, result) is { } nfoKind)
        {
            var nfo = NfoHintReader.Read(candidate.Path, nfoKind);
            if (nfo.HasAnything)
            {
                var seeded = NfoClaimSeeder.Apply(result.Claims, nfo);
                result = new Processors.Models.ProcessorResult
                {
                    FilePath = result.FilePath,
                    DetectedType = result.DetectedType,
                    Claims = seeded.Claims,
                    CoverImage = result.CoverImage,
                    CoverImageMimeType = result.CoverImageMimeType,
                    IsCorrupt = result.IsCorrupt,
                    CorruptReason = result.CorruptReason,
                    MediaTypeCandidates = result.MediaTypeCandidates,
                };
                if (seeded.Added.Count > 0)
                {
                    _logger.LogInformation("NFO file seeded {Keys} for {File}", string.Join(", ", seeded.Added), Path.GetFileName(candidate.Path));
                }

                if (seeded.Conflicts.Count > 0)
                {
                    _logger.LogWarning("NFO file disagrees with another ID source on {Keys} for {File}; none of them is trusted as exact", string.Join(", ", seeded.Conflicts), Path.GetFileName(candidate.Path));
                }
            }
        }

        // A Plex-style {edition-Director's Cut} in the path is the person's own word for the cut, so it wins over a guess from the name.
        if (pathHints.EditionLabel is { Length: > 0 } plexCut)
        {
            result = new Processors.Models.ProcessorResult
            {
                FilePath = result.FilePath,
                DetectedType = result.DetectedType,
                Claims = result.Claims
                    .Where(c => !c.Key.Equals(FilmEditionLabels.CutKey, StringComparison.OrdinalIgnoreCase))
                    .Append(new Processors.Models.ExtractedClaim
                    {
                        Key = FilmEditionLabels.CutKey,
                        Value = FilmEditionLabels.CutDisplay(plexCut),
                        Confidence = ClaimConfidence.BridgeId,
                    })
                    .ToList(),
                CoverImage = result.CoverImage,
                CoverImageMimeType = result.CoverImageMimeType,
                IsCorrupt = result.IsCorrupt,
                CorruptReason = result.CorruptReason,
                MediaTypeCandidates = result.MediaTypeCandidates,
            };
        }

        // Step 6b: a person moved this file from Extras to an episode (Extras spec WP4). Their season and episode win over anything
        // the file name says, so the file is identified as that episode of its show.
        if (!context.IsVault
            && await _extrasScanner.GetEpisodePlacementAsync(candidate.Path, ct).ConfigureAwait(false) is { } placement)
        {
            result = WithPlacement(result, placement);
            _logger.LogInformation(
                "Placed \"{FileName}\" as season {Season}, episode {Episode} of its show, as chosen in the editor",
                Path.GetFileName(candidate.Path), placement.Season, placement.Episode);
        }

        {
            var extractedTitle = result.Claims
                .FirstOrDefault(c => c.Key.Equals(MetadataFieldConstants.Title, StringComparison.OrdinalIgnoreCase))?.Value;
            _logger.LogInformation(
                "Processed \"{FileName}\" via {ProcessorType} — {ClaimCount} claims extracted (title='{Title}')",
                Path.GetFileName(candidate.Path),
                result.DetectedType,
                result.Claims.Count,
                extractedTitle ?? "(none)");
        }

        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.FileProcessed,
            EntityType = "MediaAsset",
            Detail = $"Scanned {Path.GetFileName(candidate.Path)}: {result.DetectedType} - {result.Claims.Count} fields, cover {(result.CoverImage?.Length > 0 ? "found" : "absent")}",
            ChangesJson = JsonSerializer.Serialize(new
            {
                detected_type = result.DetectedType.ToString(),
                claims_count = result.Claims.Count,
                has_cover = result.CoverImage?.Length > 0,
                cover_bytes = result.CoverImage?.Length ?? 0,
                is_corrupt = result.IsCorrupt,
                corrupt_reason = result.CorruptReason,
                filename = Path.GetFileName(candidate.Path),
            }),
        }, ct).ConfigureAwait(false);

        try
        {
            await _ingestionLog.UpdateStatusAsync(
                logEntryId,
                "processed",
                mediaType: result.DetectedType.ToString(),
                ct: ct).ConfigureAwait(false);
            await _ops.PublishItemProgressAsync(candidate, logEntryId, "processed", 35, false, ct).ConfigureAwait(false);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Ingestion log update failed — continuing"); }
        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Parsing, 35, "Processor extracted metadata.", ct, new { media_type = result.DetectedType.ToString(), claims = result.Claims.Count }).ConfigureAwait(false);
        // Step 6b: AI Smart Labeling — enhance title claim using LLM.
        // The SmartLabeler understands context that regex cannot:
        // "2001 A Space Odyssey" keeps the year, "Frank Herbert - Dune" extracts the author.
        {
            var rawTitle = result.Claims.FirstOrDefault(c =>
                c.Key.Equals(MetadataFieldConstants.Title, StringComparison.OrdinalIgnoreCase));

            // A file in a Vault library is never handed to a Local AI model (Videos spec D33).
            if (rawTitle is not null && !context.IsVault && context.Library?.MediaTypes.Any(t => t is MediaType.Audiobooks or MediaType.Music) != true)
            {
                try
                {
                    var cleaned = await _smartLabeler.CleanAsync(
                        Path.GetFileNameWithoutExtension(candidate.Path), ct).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(cleaned.Title) && cleaned.Confidence > 0.5)
                    {
                        // Replace the title claim with the AI-cleaned version at higher confidence.
                        var updatedClaims = result.Claims
                            .Where(c => !c.Key.Equals(MetadataFieldConstants.Title, StringComparison.OrdinalIgnoreCase))
                            .ToList();

                        updatedClaims.Add(new Processors.Models.ExtractedClaim
                        {
                            Key = MetadataFieldConstants.Title,
                            Value = cleaned.Title,
                            Confidence = Math.Max(rawTitle.Confidence, cleaned.Confidence),
                        });

                        // Add author if extracted and not already present.
                        if (!string.IsNullOrWhiteSpace(cleaned.Author)
                            && !result.Claims.Any(c => c.Key.Equals(MetadataFieldConstants.Author, StringComparison.OrdinalIgnoreCase)))
                        {
                            updatedClaims.Add(new Processors.Models.ExtractedClaim
                            {
                                Key = MetadataFieldConstants.Author,
                                Value = cleaned.Author,
                                Confidence = cleaned.Confidence * 0.9,
                            });
                        }

                        // Add year if extracted and not already present.
                        if (cleaned.Year.HasValue
                            && !result.Claims.Any(c => c.Key.Equals(MetadataFieldConstants.Year, StringComparison.OrdinalIgnoreCase)
                                                    || c.Key.Equals("release_year", StringComparison.OrdinalIgnoreCase)))
                        {
                            updatedClaims.Add(new Processors.Models.ExtractedClaim
                            {
                                Key = "release_year",
                                Value = cleaned.Year.Value.ToString(),
                                Confidence = cleaned.Confidence * 0.85,
                            });
                        }

                        // Add season number if extracted and not already present.
                        if (cleaned.Season.HasValue
                            && !updatedClaims.Any(c => c.Key.Equals(MetadataFieldConstants.SeasonNumber, StringComparison.OrdinalIgnoreCase)))
                        {
                            updatedClaims.Add(new Processors.Models.ExtractedClaim
                            {
                                Key = MetadataFieldConstants.SeasonNumber,
                                Value = cleaned.Season.Value.ToString(),
                                Confidence = cleaned.Confidence,
                            });
                        }

                        // Add episode number if extracted and not already present.
                        if (cleaned.Episode.HasValue
                            && !updatedClaims.Any(c => c.Key.Equals(MetadataFieldConstants.EpisodeNumber, StringComparison.OrdinalIgnoreCase)))
                        {
                            updatedClaims.Add(new Processors.Models.ExtractedClaim
                            {
                                Key = MetadataFieldConstants.EpisodeNumber,
                                Value = cleaned.Episode.Value.ToString(),
                                Confidence = cleaned.Confidence,
                            });
                        }

                        result = new Processors.Models.ProcessorResult
                        {
                            FilePath = result.FilePath,
                            DetectedType = result.DetectedType,
                            Claims = updatedClaims,
                            CoverImage = result.CoverImage,
                            CoverImageMimeType = result.CoverImageMimeType,
                            IsCorrupt = result.IsCorrupt,
                            CorruptReason = result.CorruptReason,
                            MediaTypeCandidates = result.MediaTypeCandidates,
                        };

                        _logger.LogInformation(
                            "SmartLabeler enhanced title: \"{OldTitle}\" ? \"{NewTitle}\" (confidence: {Conf:F2})",
                            rawTitle.Value, cleaned.Title, cleaned.Confidence);
                    }
                }
                catch (Exception ex)
                {
                    // SmartLabeler failure is non-fatal — processor claims stand.
                    _logger.LogWarning(ex, "SmartLabeler failed for {Path} — using processor title", candidate.Path);
                }
            }
        }

        // Step 7: quarantine corrupt files.
        if (result.IsCorrupt)
        {
            _logger.LogWarning("Corrupt file quarantined: {Path} — {Reason}",
                candidate.Path, result.CorruptReason);

            // Activity: media failed (replaces granular FileQuarantined).
            var failedJson = JsonSerializer.Serialize(new
            {
                source_path = candidate.Path,
                source_file = Path.GetFileName(candidate.Path),
                reason = result.CorruptReason,
                error_type = "corrupt_file",
            });
            await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
            {
                ActionType = Domain.Constants.SystemActionType.MediaFailed,
                EntityType = "MediaAsset",
                CollectionName = Path.GetFileName(candidate.Path),
                ChangesJson = failedJson,
                Detail = $"Failed — {Path.GetFileName(candidate.Path)}: {result.CorruptReason}",
            }, ct).ConfigureAwait(false);

            await _ops.SafePublishAsync(SignalREvents.IngestionFailed, new IngestionFailedEvent(
                candidate.Path,
                $"Corrupt: {result.CorruptReason}",
                DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
            try
            {
                await _ingestionLog.UpdateStatusAsync(
                    logEntryId,
                    "failed",
                    errorDetail: $"Corrupt: {result.CorruptReason}",
                    ct: ct).ConfigureAwait(false);
                await _ops.PublishItemProgressAsync(candidate, logEntryId, "failed", 100, true, ct).ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Ingestion log update failed — continuing"); }
            await _ops.NoResultOperationAsync(
                durableOperation,
                $"Corrupt media file: {result.CorruptReason ?? "processor rejected the file"}",
                ct).ConfigureAwait(false);
            context.Complete();
            return;
        }

        context.ProcessorResult = result;

    }

    // The show, season and episode a person chose replace what the file name said, at the strongest confidence there is.
    internal static Processors.Models.ProcessorResult WithPlacement(Processors.Models.ProcessorResult result, ExtraEpisodePlacement placement)
    {
        string[] placed = ["show_name", "series", "season_number", "season", "episode_number", "episode", "episode_end", "year"];
        var claims = result.Claims
            .Where(claim => !placed.Contains(claim.Key, StringComparer.OrdinalIgnoreCase)
                || (claim.Key.Equals("year", StringComparison.OrdinalIgnoreCase) && placement.Year is null))
            .ToList();

        void Add(string key, string value) => claims.Add(new Processors.Models.ExtractedClaim
        {
            Key = key,
            Value = value,
            Confidence = ClaimConfidence.UserLock,
        });

        Add("show_name", placement.ShowName);
        Add("series", placement.ShowName);
        Add("season_number", placement.Season.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("season", placement.Season.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("episode_number", placement.Episode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("episode", placement.Episode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (placement.Year is not null)
        {
            Add("year", placement.Year);
        }

        return new Processors.Models.ProcessorResult
        {
            FilePath = result.FilePath,
            DetectedType = result.DetectedType,
            Claims = claims,
            CoverImage = result.CoverImage,
            CoverImageMimeType = result.CoverImageMimeType,
            IsCorrupt = result.IsCorrupt,
            CorruptReason = result.CorruptReason,
            MediaTypeCandidates = result.MediaTypeCandidates,
        };
    }
}
