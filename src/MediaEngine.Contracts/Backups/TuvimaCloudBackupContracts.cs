using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Backups;

/// <summary>The values of <see cref="TuvimaCloudBackupStatusResponse.PassphraseState"/>.</summary>
public static class TuvimaCloudPassphraseStates
{
    /// <summary>No passphrase has been set.</summary>
    public const string NotSet = "not_set";

    public const string Set = "set";

    /// <summary>A passphrase was set but this computer cannot open the saved key (for example after a move). The owner types it again.</summary>
    public const string NeedsAgain = "needs_again";
}

/// <summary>One sealed backup Tuvima Cloud holds. Date and size only: Tuvima cannot see inside.</summary>
public sealed class TuvimaCloudBackupEntryDto
{
    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [JsonPropertyName("size_bytes")]
    public long SizeBytes { get; set; }
}

/// <summary>What the Tuvima Cloud card on Settings > Backup shows (spec tuvima-cloud-backup section 4).</summary>
public sealed class TuvimaCloudBackupStatusResponse
{
    /// <summary>True when the owner switched Tuvima Cloud on.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>False when the account's plan does not include cloud backup; the card then explains and offers nothing else.</summary>
    [JsonPropertyName("plan_available")]
    public bool PlanAvailable { get; set; }

    /// <summary>One of <see cref="TuvimaCloudPassphraseStates"/>. The passphrase itself is never stored or sent back.</summary>
    [JsonPropertyName("passphrase_state")]
    public string PassphraseState { get; set; } = TuvimaCloudPassphraseStates.NotSet;

    /// <summary><c>ok</c>, <c>needs_attention</c> or <c>off</c>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = "off";

    [JsonPropertyName("state_label")]
    public string StateLabel { get; set; } = "";

    [JsonPropertyName("last_backup_at")]
    public DateTimeOffset? LastBackupAt { get; set; }

    [JsonPropertyName("last_backup_size_bytes")]
    public long? LastBackupSizeBytes { get; set; }

    /// <summary>When the automatic backup is next due, or null when it is due as soon as the next check.</summary>
    [JsonPropertyName("next_backup_at")]
    public DateTimeOffset? NextBackupAt { get; set; }

    /// <summary>False when Tuvima Cloud could not be asked just now; <see cref="Message"/> then says so in plain words.</summary>
    [JsonPropertyName("reachable")]
    public bool Reachable { get; set; } = true;

    /// <summary>Plain words about what needs the owner's attention, or null.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>How many backups Tuvima Cloud keeps per account (the oldest is replaced).</summary>
    [JsonPropertyName("keep_last")]
    public int KeepLast { get; set; }

    [JsonPropertyName("max_backup_bytes")]
    public long MaxBackupBytes { get; set; }

    [JsonPropertyName("max_account_bytes")]
    public long MaxAccountBytes { get; set; }

    /// <summary>The backups Tuvima Cloud holds, newest first. Empty when none, or when it could not be asked.</summary>
    [JsonPropertyName("backups")]
    public List<TuvimaCloudBackupEntryDto> Backups { get; set; } = [];
}

public sealed class SetTuvimaCloudBackupEnabledRequest
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
}

/// <summary>Sets (or changes) the passphrase. It is used once to make a key on this computer and is not stored.</summary>
public sealed class SetTuvimaCloudPassphraseRequest
{
    [JsonPropertyName("passphrase")]
    public string Passphrase { get; set; } = "";

    /// <summary>The owner confirmed that a forgotten passphrase cannot be recovered (spec tuvima-cloud-backup D3). Required.</summary>
    [JsonPropertyName("understands_no_recovery")]
    public bool UnderstandsNoRecovery { get; set; }
}

public sealed class TuvimaCloudPassphraseStrengthRequest
{
    [JsonPropertyName("passphrase")]
    public string Passphrase { get; set; } = "";
}

/// <summary>A hint for the passphrase box. It is advice, not a guarantee.</summary>
public sealed class TuvimaCloudPassphraseStrengthResponse
{
    /// <summary><c>too_short</c>, <c>weak</c>, <c>fair</c> or <c>strong</c>.</summary>
    [JsonPropertyName("level")]
    public string Level { get; set; } = "too_short";

    [JsonPropertyName("hint")]
    public string Hint { get; set; } = "";

    /// <summary>True when the passphrase is long enough to be used at all.</summary>
    [JsonPropertyName("meets_minimum")]
    public bool MeetsMinimum { get; set; }
}
