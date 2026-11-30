using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Models;

// ── Universe Search ───────────────────────────────────────────────────────────

/// <summary>Request to search Wikidata for identity candidates.</summary>
public sealed record SearchUniverseRequest(
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("max_candidates")] int MaxCandidates = 5,
    [property: JsonPropertyName("local_title")] string? LocalTitle = null,
    [property: JsonPropertyName("local_author")] string? LocalAuthor = null,
    [property: JsonPropertyName("local_year")] string? LocalYear = null);

/// <summary>A single enriched Wikidata candidate with cover art and description chained from retail.</summary>
public sealed class UniverseCandidate
{
    [JsonPropertyName("qid")]
    public required string Qid { get; init; }

    [JsonPropertyName("label")]
    public required string Label { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("instance_of")]
    public string? InstanceOf { get; init; }

    [JsonPropertyName("year")]
    public string? Year { get; init; }

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("director")]
    public string? Director { get; init; }

    /// <summary>Cover art URL sourced from the chained retail provider (Apple Books, TMDB, etc.).</summary>
    [JsonPropertyName("cover_url")]
    public string? CoverUrl { get; init; }

    /// <summary>Wikipedia extract (first paragraph) fetched via QID sitelink.</summary>
    [JsonPropertyName("wikipedia_extract")]
    public string? WikipediaExtract { get; init; }

    /// <summary>How this candidate was resolved: "bridge", "structured_sparql", or "title_search".</summary>
    [JsonPropertyName("resolution_tier")]
    public string? ResolutionTier { get; init; }

    [JsonPropertyName("confidence")]
    public double Confidence { get; init; }

    /// <summary>Bridge IDs harvested from Wikidata SPARQL (e.g. tmdb_id, isbn, imdb_id).</summary>
    [JsonPropertyName("bridge_ids")]
    public IReadOnlyDictionary<string, string> BridgeIds { get; init; } = new Dictionary<string, string>();

    /// <summary>Detected or confirmed media type for this candidate (e.g. "Epub", "Movies").</summary>
    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }

    /// <summary>Additional media-type-specific metadata (e.g. author for books, director for films).</summary>
    [JsonPropertyName("media_type_metadata")]
    public IReadOnlyDictionary<string, string>? MediaTypeMetadata { get; init; }

    /// <summary>Per-field match scores when compared against local file metadata. Null if no local context provided.</summary>
    [JsonPropertyName("match_scores")]
    public FieldMatchResult? MatchScores { get; set; }
}

/// <summary>Result of a universe search — list of enriched candidates.</summary>
public sealed record SearchUniverseResult(
    [property: JsonPropertyName("candidates")] IReadOnlyList<UniverseCandidate> Candidates,
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("media_type")] string MediaType);

// ── Retail Search ─────────────────────────────────────────────────────────────

/// <summary>
/// Request to search retail providers for a media item.
/// When <c>FileHints</c> is provided (narrator, series, publisher, etc.), the Engine scores
/// candidates against file-embedded hints and blends the result into
/// <c>RetailCandidate.CompositeScore</c> for improved ranking.
/// </summary>
public sealed record SearchRetailRequest(
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("max_candidates")] int MaxCandidates = 5,
    [property: JsonPropertyName("local_title")] string? LocalTitle = null,
    [property: JsonPropertyName("local_author")] string? LocalAuthor = null,
    [property: JsonPropertyName("local_year")] string? LocalYear = null,
    [property: JsonPropertyName("file_hints")] IReadOnlyDictionary<string, string>? FileHints = null,
    [property: JsonPropertyName("search_fields")] IReadOnlyDictionary<string, string>? SearchFields = null,
    [property: JsonPropertyName("provider_name")] string? ProviderName = null);

/// <summary>A single retail provider candidate with cover art and basic metadata.</summary>
public sealed class RetailCandidate
{
    [JsonPropertyName("provider_id")]
    public required string ProviderId { get; init; }

    [JsonPropertyName("provider_name")]
    public required string ProviderName { get; init; }

    [JsonPropertyName("provider_item_id")]
    public string? ProviderItemId { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("year")]
    public string? Year { get; init; }

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("director")]
    public string? Director { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("cover_url")]
    public string? CoverUrl { get; init; }

    [JsonPropertyName("confidence")]
    public double Confidence { get; init; }

    /// <summary>Additional media-type-specific fields not covered by typed properties (e.g. album, track_number, duration).</summary>
    [JsonPropertyName("extra_fields")]
    public IReadOnlyDictionary<string, string> ExtraFields { get; init; } = new Dictionary<string, string>();

    /// <summary>Per-field match scores when compared against local file metadata. Null if no local context provided.</summary>
    [JsonPropertyName("match_scores")]
    public FieldMatchResult? MatchScores { get; set; }

    /// <summary>
    /// Composite ranking score combining retail fuzzy match (60%) and description match (40%).
    /// Used for sorting when FileHints were provided; equals Confidence otherwise.
    /// </summary>
    [JsonPropertyName("composite_score")]
    public double CompositeScore { get; set; }
}

/// <summary>Result of a retail search — list of candidates from relevant providers.</summary>
public sealed record SearchRetailResult(
    [property: JsonPropertyName("candidates")] IReadOnlyList<RetailCandidate> Candidates,
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("media_type")] string MediaType)
{
    public IReadOnlyList<string> ProviderErrors { get; init; } = [];

    /// <summary>Every retail provider that could answer this search, whether or not <see cref="SearchRetailRequest.ProviderName"/> narrowed it to one. Lets the editor offer a "Search in" choice.</summary>
    public IReadOnlyList<RetailSearchProvider> Providers { get; init; } = [];
}

/// <summary>A retail provider that can take a search: its internal name and the name a person reads.</summary>
public sealed record RetailSearchProvider(string Name, string DisplayName);

/// <summary>
/// A retail provider that fits a kind of item, whether or not it can be asked right now (universal editor v5, D8): the Match tab lists
/// every one with its state, the default first.
/// </summary>
/// <param name="Name">The provider's internal name.</param>
/// <param name="DisplayName">The name a person reads.</param>
/// <param name="Enabled">False when the provider is switched off in Settings.</param>
/// <param name="NeedsKey">True when the provider needs a key and none is saved.</param>
/// <param name="DefaultForKinds">The editor kinds this provider is the default for (from <c>editor_match.default_for</c>).</param>
/// <param name="Order">Where the provider registers among the others; the tie-break after the default.</param>
/// <param name="Kinds">The editor kinds it may be offered for (from <c>editor_match.kinds</c>); empty means every kind of its media types.</param>
/// <param name="IdLookup">The identifier kinds it can look up directly, by the search field its lookup needs (from <c>editor_match.id_lookup</c>).</param>
public sealed record RetailProviderInfo(
    string Name,
    string DisplayName,
    bool Enabled,
    bool NeedsKey,
    IReadOnlyList<string> DefaultForKinds,
    int Order,
    IReadOnlyList<string>? Kinds = null,
    IReadOnlyDictionary<string, string>? IdLookup = null);

// ── Apply Match ───────────────────────────────────────────────────────────────

/// <summary>Request to apply a manually selected match to a libraryItem item.</summary>
/// <summary>A single field's match result for display in the resolve tab.</summary>
internal sealed class FieldMatchDetail
{
    [JsonPropertyName("field_key")]
    public string FieldKey { get; set; } = "";

    [JsonPropertyName("file_value")]
    public string FileValue { get; set; } = "";

    [JsonPropertyName("matched")]
    public bool Matched { get; set; }

    [JsonPropertyName("raw_score")]
    public int RawScore { get; set; }

    [JsonPropertyName("weight")]
    public double Weight { get; set; }
}

// ── Create Manual Entry ───────────────────────────────────────────────────────

/// <summary>Request to manually create metadata for a libraryItem item with no provider match.</summary>
