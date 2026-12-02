using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.LiveTv;

/// <summary>The states of a recording.</summary>
public static class LiveTvRecordingStates
{
    public const string Scheduled = "scheduled";

    /// <summary>The tuners are booked at that time; it will not record unless one is freed.</summary>
    public const string Conflict = "conflict";

    public const string Recording = "recording";
    public const string Recorded = "recorded";

    /// <summary>Ended early; what was recorded is kept. The note says why.</summary>
    public const string Partial = "partial";

    public const string Failed = "failed";
    public const string Missed = "missed";
    public const string Cancelled = "cancelled";
}

/// <summary>Which showings a rule records.</summary>
public static class LiveTvRuleScopeNames
{
    /// <summary>Only this showing; not a rule.</summary>
    public const string Once = "once";

    /// <summary>Every new episode (one already recorded or booked is skipped).</summary>
    public const string SeriesNew = "series_new";

    /// <summary>Every showing.</summary>
    public const string SeriesAll = "series_all";
}

/// <summary>
/// The scheduling window (spec D6): this showing or a rule, with start early, end late and keep how many. A program is named by its channel and
/// the time it starts, as the guide shows it.
/// </summary>
public sealed class ScheduleLiveTvRecordingRequest
{
    [JsonPropertyName("channel_id")]
    public Guid ChannelId { get; set; }

    /// <summary>When the program starts, as the guide gave it.</summary>
    [JsonPropertyName("program_starts_at")]
    public DateTimeOffset ProgramStartsAt { get; set; }

    /// <summary>One of <see cref="LiveTvRuleScopeNames"/>.</summary>
    [JsonPropertyName("scope")]
    public string Scope { get; set; } = LiveTvRuleScopeNames.Once;

    [JsonPropertyName("start_early_minutes")]
    public int StartEarlyMinutes { get; set; }

    [JsonPropertyName("end_late_minutes")]
    public int EndLateMinutes { get; set; }

    /// <summary>For a rule: keep this many of the newest recordings; null keeps all.</summary>
    [JsonPropertyName("keep_last")]
    public int? KeepLast { get; set; }
}

/// <summary>"Record this" while watching: record the channel now.</summary>
public sealed class RecordLiveTvNowRequest
{
    [JsonPropertyName("channel_id")]
    public Guid ChannelId { get; set; }

    /// <summary>How long to record, for a channel the guide has nothing for; the program's own end is used when the guide knows it.</summary>
    [JsonPropertyName("minutes")]
    public int? Minutes { get; set; }

    [JsonPropertyName("end_late_minutes")]
    public int EndLateMinutes { get; set; }
}

public sealed class LiveTvRecordingDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("rule_id")]
    public Guid? RuleId { get; set; }

    [JsonPropertyName("channel_id")]
    public Guid ChannelId { get; set; }

    [JsonPropertyName("channel_name")]
    public string ChannelName { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("subtitle")]
    public string? Subtitle { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("season_number")]
    public int? SeasonNumber { get; set; }

    [JsonPropertyName("episode_number")]
    public int? EpisodeNumber { get; set; }

    [JsonPropertyName("program_starts_at")]
    public DateTimeOffset ProgramStartsAt { get; set; }

    [JsonPropertyName("program_ends_at")]
    public DateTimeOffset ProgramEndsAt { get; set; }

    /// <summary>When the recording opens the stream (the program start less start early).</summary>
    [JsonPropertyName("starts_at")]
    public DateTimeOffset StartsAt { get; set; }

    /// <summary>When it closes the stream (the program end plus end late).</summary>
    [JsonPropertyName("ends_at")]
    public DateTimeOffset EndsAt { get; set; }

    /// <summary>One of <see cref="LiveTvRecordingStates"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = LiveTvRecordingStates.Scheduled;

    /// <summary>A plain sentence about what happened, for a recording that ended early, was missed or failed. Null when nothing needs saying.</summary>
    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("file_bytes")]
    public long FileBytes { get; set; }

    /// <summary>Who asked for it. Null for a profile that was removed.</summary>
    [JsonPropertyName("profile_id")]
    public Guid? ProfileId { get; set; }

    [JsonPropertyName("profile_name")]
    public string? ProfileName { get; set; }

    /// <summary>True when the caller may stop or cancel it (their own, or any when they are an administrator).</summary>
    [JsonPropertyName("can_manage")]
    public bool CanManage { get; set; }

    /// <summary>True once the file was handed to the library to be filed as TV.</summary>
    [JsonPropertyName("in_library")]
    public bool InLibrary { get; set; }
}

public sealed class LiveTvRecordingsResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvRecordingDto> Items { get; set; } = [];

    [JsonPropertyName("total")]
    public int Total { get; set; }
}

/// <summary>One show among the recorded programs, for the list grouped by show.</summary>
public sealed class LiveTvRecordedShowDto
{
    /// <summary>The key to ask the recordings list for this show's episodes.</summary>
    [JsonPropertyName("show_key")]
    public string ShowKey { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("recordings")]
    public int Recordings { get; set; }

    [JsonPropertyName("total_bytes")]
    public long TotalBytes { get; set; }

    [JsonPropertyName("latest_program_starts_at")]
    public DateTimeOffset LatestProgramStartsAt { get; set; }
}

public sealed class LiveTvRecordedShowsResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvRecordedShowDto> Items { get; set; } = [];
}

/// <summary>What the scheduling window answers: the recording or rule made, and what it could not book.</summary>
public sealed class ScheduleLiveTvRecordingResponse
{
    /// <summary>The recording for this showing, when one was booked (also when it was already booked).</summary>
    [JsonPropertyName("recording")]
    public LiveTvRecordingDto? Recording { get; set; }

    /// <summary>The rule made, for a series scope.</summary>
    [JsonPropertyName("rule")]
    public LiveTvRecordingRuleDto? Rule { get; set; }

    /// <summary>How many upcoming showings the new rule booked straight away.</summary>
    [JsonPropertyName("booked")]
    public int Booked { get; set; }

    /// <summary>How many upcoming showings the rule found that the tuners cannot take; they are listed as conflicts, never dropped.</summary>
    [JsonPropertyName("conflicts")]
    public int Conflicts { get; set; }

    /// <summary>A plain sentence about anything the person should know ("It was already booked").</summary>
    [JsonPropertyName("note")]
    public string? Note { get; set; }
}

public sealed class LiveTvRecordingRuleDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("channel_id")]
    public Guid ChannelId { get; set; }

    [JsonPropertyName("channel_name")]
    public string ChannelName { get; set; } = "";

    /// <summary><c>series_new</c> or <c>series_all</c>.</summary>
    [JsonPropertyName("scope")]
    public string Scope { get; set; } = LiveTvRuleScopeNames.SeriesNew;

    [JsonPropertyName("keep_last")]
    public int? KeepLast { get; set; }

    [JsonPropertyName("start_early_minutes")]
    public int StartEarlyMinutes { get; set; }

    [JsonPropertyName("end_late_minutes")]
    public int EndLateMinutes { get; set; }

    /// <summary><c>active</c> or <c>paused</c>.</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = "active";

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("profile_id")]
    public Guid ProfileId { get; set; }

    [JsonPropertyName("profile_name")]
    public string? ProfileName { get; set; }

    [JsonPropertyName("can_manage")]
    public bool CanManage { get; set; }
}

public sealed class LiveTvRecordingRulesResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvRecordingRuleDto> Items { get; set; } = [];
}

/// <summary>A person's change to a rule. Anything left out stays as it was.</summary>
public sealed class UpdateLiveTvRecordingRuleRequest
{
    [JsonPropertyName("scope")]
    public string? Scope { get; set; }

    /// <summary>Set with <see cref="ClearKeepLast"/> false to change; true removes the limit.</summary>
    [JsonPropertyName("keep_last")]
    public int? KeepLast { get; set; }

    [JsonPropertyName("clear_keep_last")]
    public bool ClearKeepLast { get; set; }

    [JsonPropertyName("start_early_minutes")]
    public int? StartEarlyMinutes { get; set; }

    [JsonPropertyName("end_late_minutes")]
    public int? EndLateMinutes { get; set; }

    /// <summary><c>active</c> or <c>paused</c>.</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }
}

/// <summary>The Recordings page's numbers and warnings.</summary>
public sealed class LiveTvRecordingSummaryDto
{
    /// <summary>True when the caller may record (the administrator's permission for this profile).</summary>
    [JsonPropertyName("can_record")]
    public bool CanRecord { get; set; }

    /// <summary>True once an administrator chose where recordings go.</summary>
    [JsonPropertyName("is_set_up")]
    public bool IsSetUp { get; set; }

    [JsonPropertyName("upcoming")]
    public int Upcoming { get; set; }

    [JsonPropertyName("recording_now")]
    public int RecordingNow { get; set; }

    [JsonPropertyName("recorded")]
    public int Recorded { get; set; }

    /// <summary>Recordings that did not happen or ended early, or have a conflict: the ones to look at.</summary>
    [JsonPropertyName("needs_attention")]
    public int NeedsAttention { get; set; }

    /// <summary>Bytes the recordings use.</summary>
    [JsonPropertyName("space_used_bytes")]
    public long SpaceUsedBytes { get; set; }

    /// <summary>Free bytes on the recordings drive; null when there is no folder yet or the drive could not be read.</summary>
    [JsonPropertyName("free_bytes")]
    public long? FreeBytes { get; set; }

    /// <summary>True while new recordings are paused because the drive is nearly full. Nothing already recorded is deleted.</summary>
    [JsonPropertyName("recordings_paused")]
    public bool RecordingsPaused { get; set; }

    /// <summary>The plain sentence for the warning shown on the Recordings page, or null when there is none.</summary>
    [JsonPropertyName("warning")]
    public string? Warning { get; set; }
}

/// <summary>Where recordings are saved and which TV library they go into. Administrators only.</summary>
public sealed class LiveTvRecordingSettingsDto
{
    [JsonPropertyName("recordings_folder")]
    public string? RecordingsFolder { get; set; }

    [JsonPropertyName("destination_library_id")]
    public string? DestinationLibraryId { get; set; }

    [JsonPropertyName("destination_library_name")]
    public string? DestinationLibraryName { get; set; }
}

public sealed class SetLiveTvRecordingSettingsRequest
{
    /// <summary>A folder inside a Managed folder of a TV library, so the Engine files the recordings there by itself.</summary>
    [JsonPropertyName("recordings_folder")]
    public string RecordingsFolder { get; set; } = "";
}

/// <summary>One profile and whether it may record.</summary>
public sealed class LiveTvRecordingPermissionDto
{
    [JsonPropertyName("profile_id")]
    public Guid ProfileId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("is_kids")]
    public bool IsKids { get; set; }

    [JsonPropertyName("is_administrator")]
    public bool IsAdministrator { get; set; }

    [JsonPropertyName("can_record")]
    public bool CanRecord { get; set; }

    /// <summary>True when the administrator never chose (the default applies: allowed, except for a Kids profile).</summary>
    [JsonPropertyName("is_default")]
    public bool IsDefault { get; set; }
}

public sealed class LiveTvRecordingPermissionsResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvRecordingPermissionDto> Items { get; set; } = [];
}

public sealed class SetLiveTvRecordingPermissionRequest
{
    /// <summary>True allows, false stops; null goes back to the default.</summary>
    [JsonPropertyName("can_record")]
    public bool? CanRecord { get; set; }
}
