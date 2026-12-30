namespace MediaEngine.Contracts.Progress;

/// <summary>
/// Response body for the <c>/progress</c> endpoints. Property names are
/// byte-identical to the anonymous type this record replaces — no
/// <c>[JsonPropertyName]</c> needed.
/// </summary>
public sealed record UserStateResponse(
    [property: global::System.Text.Json.Serialization.JsonPropertyName("user_id")] Guid UserId,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("asset_id")] Guid AssetId,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("content_hash")] string ContentHash,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("progress_pct")] double ProgressPct,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("last_accessed")] DateTime? LastAccessed,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("extended_properties")] Dictionary<string, string> ExtendedProperties)
{
    [global::System.Text.Json.Serialization.JsonPropertyName("progress_conflict_pending")]
    public bool ProgressConflictPending { get; init; }
    public long Revision { get; init; }
}

/// <summary>Request body for creating or replacing an asset progress state.</summary>
public sealed record ProgressUpdateRequest(
    [property: global::System.Text.Json.Serialization.JsonPropertyName("user_id")] string? UserId,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("progress_pct")] double ProgressPct,
    [property: global::System.Text.Json.Serialization.JsonPropertyName("extended_properties")] Dictionary<string, string>? ExtendedProperties)
{
    [global::System.Text.Json.Serialization.JsonPropertyName("expected_revision")]
    public long? ExpectedRevision { get; init; }

    [global::System.Text.Json.Serialization.JsonPropertyName("expected_content_hash")]
    public string? ExpectedContentHash { get; init; }

    /// <summary>Paired replays with a timestamp retain divergent positions for review in Library.</summary>
    [global::System.Text.Json.Serialization.JsonPropertyName("offline")]
    public bool Offline { get; init; }

    /// <summary>
    /// When the progress was recorded on the device (ISO 8601, UTC). Only read when <see cref="Offline"/> is true.
    /// The Engine treats a time later than its own clock as its own current time.
    /// </summary>
    [global::System.Text.Json.Serialization.JsonPropertyName("client_timestamp")]
    public DateTimeOffset? ClientTimestamp { get; init; }
}
