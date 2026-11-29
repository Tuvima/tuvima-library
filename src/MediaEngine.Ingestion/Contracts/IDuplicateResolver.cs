using MediaEngine.Domain.Aggregates;
using MediaEngine.Ingestion.Models;

namespace MediaEngine.Ingestion.Contracts;

/// <summary>
/// Determines whether a hashed ingestion candidate is new, a same-path echo,
/// a true duplicate, or a replacement for an orphaned asset row.
/// </summary>
public interface IDuplicateResolver
{
    Task<DuplicateResolution> ResolveAsync(
        IngestionCandidate candidate,
        string contentHash,
        CancellationToken ct = default);
}

public enum DuplicateResolutionKind
{
    NewAsset,
    OrphanedExisting,

    /// <summary>The record's file is gone from a reachable place and the same file is here: the record follows it.</summary>
    MovedExisting,

    /// <summary>The record's file is not where it was but its drive or folder cannot be reached (or a move is under way): nothing changes.</summary>
    ExistingUnreachable,
    SamePathRedetected,
    DuplicateDifferentPath,
}

public sealed record DuplicateResolution(
    DuplicateResolutionKind Kind,
    MediaAsset? ExistingAsset,
    string? Reason = null);
