using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Authentication;

/// <summary>
/// A paired phone, tablet or TV as people see it on the Devices page. The device-facing
/// <see cref="ClientDeviceDto"/> is for the app itself; this one adds who it belongs to.
/// </summary>
public sealed class ManagedClientDeviceDto
{
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("device_name")] public string DeviceName { get; init; } = string.Empty;

    /// <summary>The platform: <c>mobile</c>, <c>television</c>, <c>automotive</c> or <c>web</c>.</summary>
    [JsonPropertyName("platform")] public string Platform { get; init; } = string.Empty;

    [JsonPropertyName("client_name")] public string ClientName { get; init; } = string.Empty;
    [JsonPropertyName("account_id")] public Guid AccountId { get; init; }
    [JsonPropertyName("account_display_name")] public string AccountDisplayName { get; init; } = string.Empty;
    [JsonPropertyName("profile_id")] public Guid ProfileId { get; init; }

    /// <summary>The profile the device was paired with.</summary>
    [JsonPropertyName("profile_name")] public string ProfileName { get; init; } = string.Empty;

    [JsonPropertyName("paired_at")] public DateTimeOffset PairedAt { get; init; }
    [JsonPropertyName("last_seen_at")] public DateTimeOffset LastSeenAt { get; init; }

    /// <summary>The name of the profile a phone backs its photos up to. Empty until one is chosen.</summary>
    [JsonPropertyName("backs_up_to")] public string? BacksUpTo { get; init; }

    [JsonPropertyName("backup_confirmed")] public bool BackupConfirmed { get; init; }
    [JsonPropertyName("backup_revision")] public long BackupRevision { get; init; }
    [JsonPropertyName("backup_last_verified_at")] public DateTimeOffset? BackupLastVerifiedAt { get; init; }
    [JsonPropertyName("backup_capable")] public bool BackupCapable { get; init; }
    [JsonPropertyName("backup_queue")] public DeviceBackupQueueDto? BackupQueue { get; init; }
    [JsonPropertyName("backup_status")] public string? BackupStatus { get; init; }
    [JsonPropertyName("backup_profile_id")] public Guid? BackupProfileId { get; init; }

    /// <summary>The household the phone's account belongs to; the people it can back up are the ones in it.</summary>
    [JsonPropertyName("household_id")] public Guid? HouseholdId { get; init; }

    /// <summary>What the device reported it can play, with the limits the Engine learned from failed starts. Null for a device that never reported.</summary>
    [JsonPropertyName("capabilities")] public ClientCapabilitiesDto? Capabilities { get; init; }
}

/// <summary>An administrator choosing (or clearing, with null) whose photos a phone backs up.</summary>
public sealed class SetManagedDeviceBackupProfileRequest
{
    [JsonPropertyName("profile_id")] public Guid? ProfileId { get; init; }
}

public sealed record DeviceBackupQueueDto(
    [property: JsonPropertyName("verified")] int Verified,
    [property: JsonPropertyName("pending")] int Pending,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("skipped")] int Skipped,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("reported_at")] DateTimeOffset ReportedAt);
