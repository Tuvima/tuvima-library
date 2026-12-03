using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Configuration;

/// <summary>
/// Settings for the Tuvima Cloud backup destination (spec tuvima-cloud-backup D1, D6, D10), loaded from <c>config/tuvima_cloud_backup.json</c>.
/// The values below apply when the file is missing. The limits are Tuvima ID's proposed ones; they are tuned in CB-WP6 and enforced by Tuvima ID,
/// with the Library checking them first so the person gets a plain message instead of a refusal.
/// </summary>
public sealed class TuvimaCloudBackupConfiguration
{
    /// <summary>
    /// Which storage the destination talks to. <c>none</c> (the default) means Tuvima ID's storage service is not available yet, so every attempt
    /// answers "Tuvima Cloud can't be reached right now." <c>stand_in_folder</c> keeps the sealed blobs in a folder on this computer, for testing
    /// only. The real service will be added as another value once Tuvima ID ships it.
    /// </summary>
    [JsonPropertyName("store")]
    public string Store { get; set; } = TuvimaCloudStoreKinds.None;

    /// <summary>The folder the stand-in store uses. Empty means a folder next to the backups folder.</summary>
    [JsonPropertyName("stand_in_folder")]
    public string StandInFolder { get; set; } = string.Empty;

    /// <summary>
    /// Plan features the stand-in plan proof grants. Until Tuvima ID's plan proof is read by the Engine, only a test setup puts
    /// <c>cloud_backup</c> here, so a normal install behaves like a person without a Trove plan.
    /// </summary>
    [JsonPropertyName("stand_in_plan_features")]
    public List<string> StandInPlanFeatures { get; set; } = [];

    /// <summary>How many backups Tuvima ID keeps per account; the oldest is replaced by the next (D6).</summary>
    [JsonPropertyName("keep_last")]
    public int KeepLast { get; set; } = 5;

    /// <summary>The largest sealed backup Tuvima ID accepts, in bytes (proposed 10 MB).</summary>
    [JsonPropertyName("max_backup_bytes")]
    public long MaxBackupBytes { get; set; } = 10L * 1024 * 1024;

    /// <summary>The most one account may hold in total, in bytes (proposed 50 MB).</summary>
    [JsonPropertyName("max_account_bytes")]
    public long MaxAccountBytes { get; set; } = 50L * 1024 * 1024;

    /// <summary>How often the automatic backup runs, in days (D6: weekly).</summary>
    [JsonPropertyName("every_days")]
    public int EveryDays { get; set; } = 7;

    /// <summary>After a failed attempt, how many hours before the automatic run tries again.</summary>
    [JsonPropertyName("retry_after_hours")]
    public int RetryAfterHours { get; set; } = 24;
}

/// <summary>The values <see cref="TuvimaCloudBackupConfiguration.Store"/> can take.</summary>
public static class TuvimaCloudStoreKinds
{
    public const string None = "none";

    public const string StandInFolder = "stand_in_folder";
}
