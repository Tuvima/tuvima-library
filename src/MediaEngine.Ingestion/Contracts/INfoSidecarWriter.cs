namespace MediaEngine.Ingestion.Contracts;

/// <summary>How writing the NFO file for one media file ended.</summary>
public enum NfoWriteKind
{
    /// <summary>Nothing to do: the switch is off, the folder may not be changed, the title is not matched or is not a film or episode.</summary>
    NotApplicable,

    /// <summary>A new file was written.</summary>
    Written,

    /// <summary>Library's own earlier file was updated.</summary>
    Updated,

    /// <summary>The file is already what it should be.</summary>
    Unchanged,

    /// <summary>Another app's NFO file is there; it was left alone (spec "Write NFO files" D4).</summary>
    LeftAlone,

    /// <summary>The file could not be written.</summary>
    Failed,
}

public sealed record NfoWriteResult(NfoWriteKind Kind, string? Reason = null);

/// <summary>Writes Library's own NFO files beside a matched film or episode, and a show's <c>tvshow.nfo</c> (spec "Write NFO files").</summary>
public interface INfoSidecarWriter
{
    Task<NfoWriteResult> WriteForAssetAsync(Guid assetId, CancellationToken ct = default);
}
