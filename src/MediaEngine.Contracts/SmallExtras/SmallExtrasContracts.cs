using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.SmallExtras;

/// <summary>One message from an administrator to the household, as the person it was sent to sees it.</summary>
public sealed class HouseholdMessageDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("body")]
    public string Body { get; set; } = "";

    [JsonPropertyName("sent_at")]
    public DateTimeOffset SentAt { get; set; }
}

/// <summary>The household messages the active profile has not closed, newest first.</summary>
public sealed class HouseholdMessageListResponse
{
    [JsonPropertyName("messages")]
    public List<HouseholdMessageDto> Messages { get; set; } = [];
}

/// <summary>
/// An administrator's message. <see cref="Everyone"/> reaches every profile, Kids included; otherwise <see cref="ProfileIds"/> names the
/// people it goes to (at least one).
/// </summary>
public sealed class SendHouseholdMessageRequest
{
    [JsonPropertyName("body")]
    public string Body { get; set; } = "";

    [JsonPropertyName("everyone")]
    public bool Everyone { get; set; } = true;

    [JsonPropertyName("profile_ids")]
    public List<Guid> ProfileIds { get; set; } = [];
}

/// <summary>An administrator the Kids digest can also be shown to.</summary>
public sealed class ProfileExtrasParentChoiceDto
{
    [JsonPropertyName("profile_id")]
    public Guid ProfileId { get; set; }

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = "";
}

/// <summary>One person's switches for theme music and the weekly digest. Both are off until the person turns them on.</summary>
public sealed class ProfileExtrasSettingsDto
{
    [JsonPropertyName("theme_music_enabled")]
    public bool ThemeMusicEnabled { get; set; }

    [JsonPropertyName("digest_enabled")]
    public bool DigestEnabled { get; set; }

    /// <summary>For a Kids profile: the administrator who also sees its weekly digest. Null when none.</summary>
    [JsonPropertyName("digest_copy_to_profile_id")]
    public Guid? DigestCopyToProfileId { get; set; }

    /// <summary>True for a Kids profile, which is the only kind whose digest can also go to a parent.</summary>
    [JsonPropertyName("is_kids_profile")]
    public bool IsKidsProfile { get; set; }

    /// <summary>Who the Kids digest may also be shown to; empty unless the caller may choose.</summary>
    [JsonPropertyName("parent_choices")]
    public List<ProfileExtrasParentChoiceDto> ParentChoices { get; set; } = [];
}

/// <summary>What the person changed. A parent choice from the Kids profile itself is ignored; only an administrator sets it.</summary>
public sealed class SaveProfileExtrasSettingsRequest
{
    [JsonPropertyName("theme_music_enabled")]
    public bool ThemeMusicEnabled { get; set; }

    [JsonPropertyName("digest_enabled")]
    public bool DigestEnabled { get; set; }

    [JsonPropertyName("digest_copy_to_profile_id")]
    public Guid? DigestCopyToProfileId { get; set; }
}

/// <summary>Whether a title has a theme tune for the active profile to play: the switch is on and the file is next to the title.</summary>
public sealed class ThemeMusicDto
{
    /// <summary>The active profile's theme music switch.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>True when a theme file sits next to the title and the profile may open the title.</summary>
    [JsonPropertyName("available")]
    public bool Available { get; set; }

    /// <summary>How loud it plays, 0 to 1.</summary>
    [JsonPropertyName("volume")]
    public double Volume { get; set; }
}

/// <summary>A person's weekly digest: counts only, built from local data.</summary>
public sealed class WeeklyDigestDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("profile_id")]
    public Guid ProfileId { get; set; }

    /// <summary>Whose week it is.</summary>
    [JsonPropertyName("profile_name")]
    public string ProfileName { get; set; } = "";

    /// <summary>False when this is a Kids profile's digest shown to its parent.</summary>
    [JsonPropertyName("is_own")]
    public bool IsOwn { get; set; }

    /// <summary>The first day of the week the digest covers (yyyy-MM-dd).</summary>
    [JsonPropertyName("week_start")]
    public string WeekStart { get; set; } = "";

    /// <summary>The last day of the week the digest covers (yyyy-MM-dd).</summary>
    [JsonPropertyName("week_end")]
    public string WeekEnd { get; set; } = "";

    [JsonPropertyName("watched_titles")]
    public int WatchedTitles { get; set; }

    [JsonPropertyName("watched_minutes")]
    public int WatchedMinutes { get; set; }

    [JsonPropertyName("listened_items")]
    public int ListenedItems { get; set; }

    [JsonPropertyName("listened_minutes")]
    public int ListenedMinutes { get; set; }

    [JsonPropertyName("read_titles")]
    public int ReadTitles { get; set; }

    [JsonPropertyName("read_minutes")]
    public int ReadMinutes { get; set; }

    [JsonPropertyName("finished_titles")]
    public int FinishedTitles { get; set; }

    /// <summary>How many titles the person may see that were added during the week (counted up to a limit).</summary>
    [JsonPropertyName("added_titles")]
    public int AddedTitles { get; set; }

    /// <summary>True when <see cref="AddedTitles"/> stopped at the limit, so the real number is higher.</summary>
    [JsonPropertyName("added_capped")]
    public bool AddedCapped { get; set; }

    [JsonPropertyName("generated_at")]
    public DateTimeOffset GeneratedAt { get; set; }
}

/// <summary>The weekly digests the active profile may show on Home, newest first.</summary>
public sealed class WeeklyDigestListResponse
{
    [JsonPropertyName("digests")]
    public List<WeeklyDigestDto> Digests { get; set; } = [];
}
