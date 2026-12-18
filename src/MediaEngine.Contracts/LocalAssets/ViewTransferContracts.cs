using System.Text.Json.Serialization;
using MediaEngine.Contracts.Authentication;

namespace MediaEngine.Contracts.LocalAssets;

public sealed record BackupChoiceRequest(
    [property: JsonPropertyName("profile_id")] Guid ProfileId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("pin")] string? Pin);

public sealed record BackupChoiceDto(
    [property: JsonPropertyName("device_id")] Guid DeviceId,
    [property: JsonPropertyName("profiles")] IReadOnlyList<DeviceProfileDto> Profiles,
    [property: JsonPropertyName("profile_id")] Guid? ProfileId,
    [property: JsonPropertyName("default_profile_id")] Guid? DefaultProfileId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("confirmed")] bool Confirmed);

public sealed record ViewTransferRequest(
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("total_bytes")] long TotalBytes,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("revision")] long Revision = 0,
    [property: JsonPropertyName("profile_id")] Guid? ProfileId = null,
    [property: JsonPropertyName("companion_of"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CompanionOf = null);

public sealed record BackupProgressRequest(
    [property: JsonPropertyName("profile_id")] Guid ProfileId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("verified")] int Verified,
    [property: JsonPropertyName("pending")] int Pending,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("skipped")] int Skipped,
    [property: JsonPropertyName("state")] string State);

public sealed record ViewTransferDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("offset")] long Offset,
    [property: JsonPropertyName("complete")] bool Complete,
    [property: JsonPropertyName("result")] ViewUploadResponseDto? Result,
    [property: JsonPropertyName("sha256")] string? Sha256 = null);
