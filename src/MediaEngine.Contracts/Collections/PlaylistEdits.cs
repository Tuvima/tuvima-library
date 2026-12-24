using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Collections;

public sealed record PlaylistCondition(
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("op")] string Op,
    [property: JsonPropertyName("value")] string Value);

public sealed record PlaylistClientChoice(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("label")] string Label);

/// <summary>The profile is a stale-session guard. Create uses a stable caller-generated UUID across retries.</summary>
public sealed record PlaylistEditRequest(
    [property: JsonPropertyName("profile_id")] Guid ProfileId,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("revision")] string? Revision = null,
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("work_ids")] IReadOnlyList<Guid>? WorkIds = null,
    [property: JsonPropertyName("rules")] IReadOnlyList<PlaylistCondition>? Rules = null,
    [property: JsonPropertyName("asset_ids")] IReadOnlyList<Guid>? AssetIds = null,
    [property: JsonPropertyName("search")] string? Search = null);

public sealed record PlaylistEditResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("revision")] string Revision,
    [property: JsonPropertyName("deleted")] bool Deleted,
    [property: JsonPropertyName("songs")] IReadOnlyList<PlaylistClientChoice> Songs,
    [property: JsonPropertyName("rules")] IReadOnlyList<PlaylistCondition> Rules);
