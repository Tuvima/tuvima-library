using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Models;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>
/// One ordered unit in the local file-ingestion pipeline.
/// A stage may mark the context complete when processing has reached a terminal outcome.
/// </summary>
internal interface IIngestionStage
{
    string Name { get; }

    Task ExecuteAsync(IngestionPipelineContext context, CancellationToken ct);
}

internal sealed class DelegateIngestionStage(
    string name,
    Func<IngestionPipelineContext, CancellationToken, Task> execute) : IIngestionStage
{
    public string Name { get; } = name;

    public Task ExecuteAsync(IngestionPipelineContext context, CancellationToken ct) =>
        execute(context, ct);
}

internal sealed class IngestionPipelineContext(IngestionCandidate candidate)
{
    public IngestionCandidate Candidate { get; } = candidate;
    public LibraryFolderEntry? Library { get; set; }
    public bool LocalFallback { get; set; }
    public bool BypassesExternalIdentity => LocalFallback || Library?.BypassesExternalIdentity == true;
    public MediaOperation? DurableOperation { get; set; }
    public Guid LogEntryId { get; set; }
    public System.Diagnostics.Stopwatch? PipelineStopwatch { get; set; }
    public HashResult? Hash { get; set; }
    public IDisposable? HashLock { get; set; }
    public ProcessorResult? ProcessorResult { get; set; }
    /// <summary>Sibling cover image (cover.jpg, folder.jpg, …) used only when the file has no embedded cover.</summary>
    public FolderCoverImage? FolderCover { get; set; }
    /// <summary>True when <see cref="FolderCover"/> is a frame taken from the video itself, which is also kept as the video's own picture.</summary>
    public bool FolderCoverIsGeneratedFrame { get; set; }

    /// <summary>The thumbnail an online lookup returned, used when the video has no picture of its own.</summary>
    public FolderCoverImage? LookupThumbnail { get; set; }
    /// <summary>True when the file is in a Vault library (Videos spec WP12). Its artwork never reaches the shared artwork tables.</summary>
    public bool IsVault { get; set; }

    /// <summary>The picture a Vault file has (embedded, in its folder, or a still frame), kept with the Vault's own artwork.</summary>
    public FolderCoverImage? VaultStill { get; set; }
    public Guid AssetId { get; set; }
    public IReadOnlyList<MetadataClaim> Claims { get; set; } = [];
    public ScoringResult? Scored { get; set; }
    public MediaType ResolvedMediaType { get; set; }
    public bool MediaTypeNeedsReview { get; set; }
    public IReadOnlyList<MediaTypeCandidate> MediaTypeCandidates { get; set; } = [];
    public string ResolvedTitle { get; set; } = "Unknown";
    public string ResolvedAuthor { get; set; } = string.Empty;
    public string CurrentPath { get; set; } = candidate.Path;
    public bool FileIsInLibrary { get; set; }
    public List<string> TagsWritten { get; set; } = [];
    public bool CoverWritten { get; set; }
    public Exception? DeferredWriteBackFailure { get; set; }
    public List<CanonicalValue> Canonicals { get; set; } = [];
    public MediaTypeResolution? MediaTypeResolution { get; set; }
    public bool IsComplete { get; private set; }

    public void Complete() => IsComplete = true;
}
