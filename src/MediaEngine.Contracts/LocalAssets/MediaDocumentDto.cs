using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.LocalAssets;

/// <summary>An authorized link to a document in Extras. It has no View item or file-system path.</summary>
public sealed record MediaDocumentDto(
    [property: JsonPropertyName("extra_id")] Guid ExtraId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("page_count")] int? PageCount,
    [property: JsonPropertyName("added")] DateTimeOffset Added,
    [property: JsonPropertyName("parent")] string Parent,
    [property: JsonPropertyName("parent_route")] string ParentRoute,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("automatic_tags")] IReadOnlyList<string> AutomaticTags,
    [property: JsonPropertyName("personal_tags")] IReadOnlyList<string> PersonalTags,
    [property: JsonPropertyName("missing")] bool Missing);

public sealed record MediaDocumentTagRequest(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("present")] bool Present);
