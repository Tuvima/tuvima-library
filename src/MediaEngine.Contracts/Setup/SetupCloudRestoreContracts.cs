using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Setup;

// Restore from Tuvima Cloud at setup (spec tuvima-cloud-backup D7, D8, D9; CB-WP3). The person signs in with their own Tuvima ID, picks one of up to five
// backups (date and size only), types the passphrase, and the opened backup is then checked and restored exactly like an uploaded one.

/// <summary>The values of <see cref="SetupCloudSignInStatusDto.Status"/>.</summary>
public static class SetupCloudSignInStatuses
{
    /// <summary>The person has not finished signing in yet. Ask again in a few seconds.</summary>
    public const string Pending = "pending";

    public const string SignedIn = "signed_in";

    /// <summary>The person turned the sign-in down.</summary>
    public const string Declined = "declined";

    /// <summary>The sign-in ran out of time. Start again.</summary>
    public const string Expired = "expired";

    /// <summary>Tuvima Cloud could not be reached (or sign-in is not available yet). <c>message</c> says so.</summary>
    public const string Unreachable = "unreachable";
}

/// <summary>Where to send the person to sign in with Tuvima ID. A sign-in that needs no page (a test one) has no address and finishes on the first check.</summary>
public sealed record SetupCloudSignInDto(
    [property: JsonPropertyName("sign_in_id")] string SignInId,
    [property: JsonPropertyName("address")] string? Address,
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt);

/// <summary>One check of a sign-in: one of <see cref="SetupCloudSignInStatuses"/> and a plain sentence when there is something to say.</summary>
public sealed record SetupCloudSignInStatusDto(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("message")] string? Message);

/// <summary>The values of <see cref="SetupCloudBackupListDto.State"/>.</summary>
public static class SetupCloudBackupListStates
{
    /// <summary>The backups are listed, newest first.</summary>
    public const string Ready = "ready";

    /// <summary>The account's plan does not include cloud backup.</summary>
    public const string NoPlan = "no_plan";

    /// <summary>The plan paused past its grace period; the backups are kept for a while but cannot be restored.</summary>
    public const string Lapsed = "lapsed";

    /// <summary>The account is on a plan but holds no backup yet.</summary>
    public const string NoBackups = "no_backups";

    public const string Unreachable = "unreachable";

    /// <summary>The sign-in is no longer valid here; the person signs in again.</summary>
    public const string SignInNeeded = "sign_in_needed";
}

/// <summary>One backup Tuvima Cloud holds. Date and size only: Tuvima cannot see inside, so nothing else is listed.</summary>
public sealed record SetupCloudBackupDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("size_bytes")] long SizeBytes);

/// <summary>The signed-in account's backups. <c>message</c> is a plain sentence for every state except <c>ready</c>.</summary>
public sealed record SetupCloudBackupListDto(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("backups")] IReadOnlyList<SetupCloudBackupDto> Backups);

/// <summary>Which backup to open and the passphrase that opens it. The passphrase travels in this body only and is never kept or logged.</summary>
public sealed class SetupCloudOpenRequest
{
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;

    [JsonPropertyName("passphrase")] public string Passphrase { get; init; } = string.Empty;
}

/// <summary>The values of <see cref="SetupCloudOpenResultDto.Outcome"/>.</summary>
public static class SetupCloudOpenOutcomes
{
    /// <summary>The backup opened and was checked; <c>inspection</c> says what it holds and the restore is confirmed as for any backup.</summary>
    public const string Opened = "opened";

    /// <summary>"That passphrase didn't open this backup. Try again." Nothing changed; the next try is allowed after <c>retry_after_seconds</c>.</summary>
    public const string WrongPassphrase = "wrong_passphrase";

    /// <summary>Too soon after a wrong passphrase. Nothing was tried; wait <c>retry_after_seconds</c>.</summary>
    public const string TooSoon = "too_soon";

    /// <summary>The backup is damaged or from a version this Library cannot read; <c>message</c> says which.</summary>
    public const string Refused = "refused";

    public const string NoPlan = "no_plan";

    public const string Lapsed = "lapsed";

    public const string Unreachable = "unreachable";

    public const string SignInNeeded = "sign_in_needed";

    /// <summary>The backup is no longer in Tuvima Cloud.</summary>
    public const string NotFound = "not_found";
}

/// <summary>What opening a cloud backup did. <c>inspection</c> is set only with <see cref="SetupCloudOpenOutcomes.Opened"/>.</summary>
public sealed record SetupCloudOpenResultDto(
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("retry_after_seconds")] int RetryAfterSeconds,
    [property: JsonPropertyName("inspection")] SetupBackupInspectionDto? Inspection);
