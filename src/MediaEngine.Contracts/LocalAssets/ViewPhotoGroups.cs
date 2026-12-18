using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.LocalAssets;

public sealed record ViewPhotoGroupMemberDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("library_id")] Guid LibraryId,
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("byte_size")] long ByteSize);

public sealed record ViewPhotoGroupDto(
    [property: JsonPropertyName("stack_id")] Guid? StackId,
    [property: JsonPropertyName("same_original")] bool SameOriginal,
    [property: JsonPropertyName("members")] IReadOnlyList<ViewPhotoGroupMemberDto> Members);

public sealed record ViewPhotoGroupChange(
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("items")] IReadOnlyList<Guid> Items,
    [property: JsonPropertyName("stack_id")] Guid? StackId = null);
