using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Playback;

// Automatic mobile versions of films (spec mobile-versions-of-films): the Settings page, the status row and the film's versions list.
// Everything here is plain words and numbers; the Dashboard and the apps draw them as they are.

/// <summary>The fixed words for a version's label and state on the wire.</summary>
public static class MobileVersionWire
{
    public const string LabelMobile = "mobile";
    public const string LabelHigh = "high";

    public const string StateWaiting = "waiting";
    public const string StatePreparing = "preparing";
    public const string StateReady = "ready";
    public const string StateFailed = "failed";
    public const string StateRemoved = "removed";

    // The plain-words queue states of a version that is not finished (FilmVersionDto.QueueState), the same words the Dashboard and the apps show.
    public const string QueueQueuedForTonight = "queued_for_tonight";
    public const string QueuePreparing = "preparing";
    public const string QueuePaused = "paused";
    public const string QueueNotEnoughSpace = "not_enough_space";
    public const string QueueCheckingComputer = "checking_computer";
    public const string QueueTryingAgain = "trying_again";
    public const string QueueReadOnlyFolder = "read_only_folder";
    public const string QueueReady = "ready";
}

/// <summary>One day of the active-hours grid: <see cref="Hours"/> are the hours (0 to 23) switched on that day.</summary>
public sealed class MobileVersionActiveDayDto
{
    /// <summary>"sunday" to "saturday".</summary>
    [JsonPropertyName("day")]
    public string Day { get; set; } = "";

    [JsonPropertyName("hours")]
    public List<int> Hours { get; set; } = [];
}

/// <summary>One filter of the "Also make High for films that match" rule; all filters of a rule must match.</summary>
public sealed class MobileVersionHighFilterDto
{
    /// <summary>"library", "folder", "genre", "tag", "rating", "added_in_last_days", "on_my_list" or "resolution_above_1080".</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    /// <summary>The library, folder, genre, tag or rating the filter looks for; null for the other kinds.</summary>
    [JsonPropertyName("value")]
    public string? Value { get; set; }

    /// <summary>The day count of "added_in_last_days"; null for the other kinds.</summary>
    [JsonPropertyName("days")]
    public int? Days { get; set; }
}

/// <summary>The rule that decides which films also get a High version.</summary>
public sealed class MobileVersionHighRulesDto
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("filters")]
    public List<MobileVersionHighFilterDto> Filters { get; set; } = [];
}

/// <summary>When unused extra versions are removed (percentages of the storage limit, days).</summary>
public sealed class MobileVersionCleanupSettingsDto
{
    [JsonPropertyName("unused_days")]
    public int UnusedDays { get; set; } = 30;

    [JsonPropertyName("storage_percent_to_remove")]
    public int StoragePercentToRemove { get; set; } = 90;

    [JsonPropertyName("warn_percent")]
    public int WarnPercent { get; set; } = 85;

    [JsonPropertyName("target_percent")]
    public int TargetPercent { get; set; } = 80;

    [JsonPropertyName("warn_days_before")]
    public int WarnDaysBefore { get; set; } = 3;
}

/// <summary>Everything Settings &gt; Playback &gt; Mobile versions saves. Defaults match the spec: on, 1 AM to 5 AM every night, not when idle, half the computer.</summary>
public sealed class MobileVersionSettingsDto
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>The weekly grid of hours conversion may run, one entry per day (a missing day has no active hours).</summary>
    [JsonPropertyName("active_hours")]
    public List<MobileVersionActiveDayDto> ActiveHours { get; set; } = [];

    [JsonPropertyName("also_when_idle")]
    public bool AlsoWhenIdle { get; set; }

    /// <summary>When a pause ends; null when not paused. Ignored when <see cref="PausedUntilResumed"/> is true. Pause and resume have their own actions.</summary>
    [JsonPropertyName("paused_until")]
    public DateTimeOffset? PausedUntil { get; set; }

    /// <summary>True while paused until the person resumes.</summary>
    [JsonPropertyName("paused_until_resumed")]
    public bool PausedUntilResumed { get; set; }

    /// <summary>The share (more than 0, at most 1) of the measured slots background conversions may use.</summary>
    [JsonPropertyName("background_slot_share")]
    public double BackgroundSlotShare { get; set; } = 0.5;

    [JsonPropertyName("high")]
    public MobileVersionHighRulesDto High { get; set; } = new();

    [JsonPropertyName("cleanup")]
    public MobileVersionCleanupSettingsDto Cleanup { get; set; } = new();
}

/// <summary>The last speed measured for one quality: how many times faster than the film's running time one conversion ran.</summary>
public sealed class MobileVersionMeasurementDto
{
    /// <summary>"mobile" or "high".</summary>
    [JsonPropertyName("quality")]
    public string Quality { get; set; } = MobileVersionWire.LabelMobile;

    [JsonPropertyName("encoder")]
    public string Encoder { get; set; } = "";

    [JsonPropertyName("times_real_time")]
    public double TimesRealTime { get; set; }

    [JsonPropertyName("measured_at")]
    public DateTimeOffset MeasuredAt { get; set; }

    /// <summary>How many conversions of this quality background work may run together at the current share setting (from the measured speed).</summary>
    [JsonPropertyName("slots")]
    public int Slots { get; set; }
}

/// <summary>One library and whether mobile versions are made for it. Off has a plain reason, for example "folder is read-only".</summary>
public sealed class MobileVersionLibraryDto
{
    [JsonPropertyName("library_id")]
    public string LibraryId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>One extra version the clean-up plans to remove.</summary>
public sealed class MobileVersionPlannedRemovalDto
{
    [JsonPropertyName("work_id")]
    public Guid WorkId { get; set; }

    [JsonPropertyName("asset_id")]
    public Guid AssetId { get; set; }

    /// <summary>The film's title, so the planned removals read as films, not ids; empty when the film has no title.</summary>
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("label")]
    public string Label { get; set; } = MobileVersionWire.LabelHigh;

    [JsonPropertyName("size_bytes")]
    public long SizeBytes { get; set; }

    /// <summary>When it was last streamed or downloaded (or made).</summary>
    [JsonPropertyName("last_activity_at")]
    public DateTimeOffset LastActivityAt { get; set; }

    /// <summary>When its warning period ends and it may be removed.</summary>
    [JsonPropertyName("remove_after")]
    public DateTimeOffset RemoveAfter { get; set; }
}

/// <summary>The clean-up warning ("Library will start removing unused extra versions in 3 days. 37 versions, 62 GB.").</summary>
public sealed class MobileVersionCleanupWarningDto
{
    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("bytes_to_free")]
    public long BytesToFree { get; set; }

    /// <summary>The earliest time any planned removal may happen.</summary>
    [JsonPropertyName("starts_at")]
    public DateTimeOffset? StartsAt { get; set; }

    [JsonPropertyName("planned_removals")]
    public List<MobileVersionPlannedRemovalDto> PlannedRemovals { get; set; } = [];
}

/// <summary>
/// The status Settings and the status row show. <see cref="State"/> is a code (off, paused, measuring, not_measured, running, waiting, idle,
/// up_to_date); <see cref="StateText"/> is the sentence ("Waiting for 1:00 AM").
/// </summary>
public sealed class MobileVersionStatusDto
{
    [JsonPropertyName("state")]
    public string State { get; set; } = "off";

    [JsonPropertyName("state_text")]
    public string StateText { get; set; } = "";

    /// <summary>Films with a ready Mobile version.</summary>
    [JsonPropertyName("done_count")]
    public int DoneCount { get; set; }

    /// <summary>Versions waiting or being prepared.</summary>
    [JsonPropertyName("waiting_count")]
    public int WaitingCount { get; set; }

    [JsonPropertyName("failed_count")]
    public int FailedCount { get; set; }

    /// <summary>About how many minutes the waiting versions need at the measured speed; null until measured or when no film length is known.</summary>
    [JsonPropertyName("estimate_minutes")]
    public int? EstimateMinutes { get; set; }

    /// <summary>The space the ready versions take.</summary>
    [JsonPropertyName("storage_used_bytes")]
    public long StorageUsedBytes { get; set; }

    /// <summary>The storage cap for automatic copies (the existing shadow storage limit).</summary>
    [JsonPropertyName("storage_limit_bytes")]
    public long StorageLimitBytes { get; set; }

    [JsonPropertyName("paused_until")]
    public DateTimeOffset? PausedUntil { get; set; }

    [JsonPropertyName("paused_until_resumed")]
    public bool PausedUntilResumed { get; set; }

    /// <summary>True while the speed of this computer is being measured ("Checking this computer").</summary>
    [JsonPropertyName("measuring")]
    public bool Measuring { get; set; }

    /// <summary>True when this computer has no current speed measurement (never measured, or the encoder or hardware changed since).</summary>
    [JsonPropertyName("needs_measuring")]
    public bool NeedsMeasuring { get; set; }

    /// <summary>The last measurement per quality for this computer as it is now; empty until it has been measured.</summary>
    [JsonPropertyName("measurements")]
    public List<MobileVersionMeasurementDto> Measurements { get; set; } = [];

    /// <summary>Each library that holds films, On or Off.</summary>
    [JsonPropertyName("libraries")]
    public List<MobileVersionLibraryDto> Libraries { get; set; } = [];

    /// <summary>True while "Run now" is in force: waiting automatic work runs outside the active hours until a pause or until the work is done.</summary>
    [JsonPropertyName("run_now_active")]
    public bool RunNowActive { get; set; }

    /// <summary>Present at the warning level (85% by default) when unused extra versions are planned for removal; null otherwise.</summary>
    [JsonPropertyName("cleanup_warning")]
    public MobileVersionCleanupWarningDto? CleanupWarning { get; set; }
}

/// <summary>One version of a film as the editor's Mobile version tab, the "..." menu row and the apps show it.</summary>
public sealed class FilmVersionDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    /// <summary>"mobile" or "high".</summary>
    [JsonPropertyName("label")]
    public string Label { get; set; } = MobileVersionWire.LabelMobile;

    /// <summary>"waiting", "preparing", "ready", "failed" or "removed".</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = MobileVersionWire.StateWaiting;

    [JsonPropertyName("size_bytes")]
    public long SizeBytes { get; set; }

    /// <summary>0 to 100.</summary>
    [JsonPropertyName("progress_pct")]
    public int ProgressPct { get; set; }

    /// <summary>
    /// Why a version that is not finished is where it is, in one code: "queued_for_tonight", "preparing", "paused", "not_enough_space", "checking_computer",
    /// "trying_again", "read_only_folder" or "ready". Null for a failed or removed version (its state says it). Not admin-only: any signed-in viewer sees it.
    /// </summary>
    [JsonPropertyName("queue_state")]
    public string? QueueState { get; set; }

    /// <summary>About how many minutes are left to make this version at the measured speed; null when it is finished, or this computer is not measured, or the film's length is not known.</summary>
    [JsonPropertyName("estimate_minutes")]
    public int? EstimateMinutes { get; set; }

    /// <summary>What the copy holds, in words: picture, sound and subtitles.</summary>
    [JsonPropertyName("picture")]
    public string? Picture { get; set; }

    [JsonPropertyName("audio")]
    public string? Audio { get; set; }

    [JsonPropertyName("subtitles")]
    public string? Subtitles { get; set; }

    [JsonPropertyName("audio_language")]
    public string? AudioLanguage { get; set; }

    [JsonPropertyName("last_used_at")]
    public DateTimeOffset? LastUsedAt { get; set; }

    [JsonPropertyName("keep_for_good")]
    public bool KeepForGood { get; set; }

    /// <summary>True when a person removed it, so rules do not make it again.</summary>
    [JsonPropertyName("removed_on_purpose")]
    public bool RemovedOnPurpose { get; set; }

    /// <summary>The plain reason a failed version failed.</summary>
    [JsonPropertyName("last_error")]
    public string? LastError { get; set; }
}

/// <summary>A film's versions, Mobile first, with whether any can be made for it.</summary>
public sealed class FilmVersionsDto
{
    [JsonPropertyName("work_id")]
    public Guid WorkId { get; set; }

    /// <summary>The film's file the versions belong to; null when the film has none.</summary>
    [JsonPropertyName("asset_id")]
    public Guid? AssetId { get; set; }

    [JsonPropertyName("versions")]
    public List<FilmVersionDto> Versions { get; set; } = [];

    /// <summary>
    /// Set when no version is made for this film because of where it lives ("Not available · folder is read-only" shows this reason: "folder is read-only"
    /// or "file write-back is off"); null when versions are made.
    /// </summary>
    [JsonPropertyName("read_only_reason")]
    public string? ReadOnlyReason { get; set; }

    /// <summary>True when a High version would add nothing for this film (it is already 1080p or lower and plays on every device Library knows about): the Add High row is hidden.</summary>
    [JsonPropertyName("high_adds_nothing")]
    public bool HighAddsNothing { get; set; }

    /// <summary>The plain reason High is not offered; null when it adds something.</summary>
    [JsonPropertyName("high_adds_nothing_reason")]
    public string? HighAddsNothingReason { get; set; }

    /// <summary>About how big a High version of this film would be (about 2.5 GB per hour of running time); null when the film's length is not known.</summary>
    [JsonPropertyName("high_size_estimate_bytes")]
    public long? HighSizeEstimateBytes { get; set; }

    /// <summary>About how many minutes making High for this film takes at the measured speed; null until this computer is measured or when the film's length is not known.</summary>
    [JsonPropertyName("high_time_estimate_minutes")]
    public int? HighTimeEstimateMinutes { get; set; }
}

/// <summary>Pause all conversions for <see cref="Hours"/> hours, or until the person resumes.</summary>
public sealed class MobileVersionPauseRequest
{
    /// <summary>1 to 168; ignored when <see cref="UntilResumed"/> is true.</summary>
    [JsonPropertyName("hours")]
    public int? Hours { get; set; }

    [JsonPropertyName("until_resumed")]
    public bool UntilResumed { get; set; }
}

/// <summary>"Make now": put a film's version at the front of the queue. Mobile when the label is left out.</summary>
public sealed class MakeMobileVersionNowRequest
{
    [JsonPropertyName("label")]
    public string? Label { get; set; }
}

/// <summary>Add an extra version (High) for one film.</summary>
public sealed class AddFilmVersionRequest
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = MobileVersionWire.LabelHigh;
}

/// <summary>Remove one version of a film; it is not made again by rules.</summary>
public sealed class RemoveFilmVersionRequest
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";
}

/// <summary>Cancel one version of a film that is waiting or being made: the copy in progress is stopped and the version is not made until a person asks again.</summary>
public sealed class CancelFilmVersionRequest
{
    /// <summary>"mobile" or "high"; Mobile when left out.</summary>
    [JsonPropertyName("label")]
    public string? Label { get; set; }
}

/// <summary>Keep one version of a film for now (the warning's "Keep"): it counts as used today, so clean-up leaves it for the whole unused period again.</summary>
public sealed class KeepFilmVersionForNowRequest
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = MobileVersionWire.LabelHigh;
}

/// <summary>The rule to estimate before saving: the same filters as the High rule.</summary>
public sealed class MobileVersionEstimateRequest
{
    [JsonPropertyName("filters")]
    public List<MobileVersionHighFilterDto> Filters { get; set; } = [];
}

/// <summary>What a High rule would make, before it is saved.</summary>
public sealed class MobileVersionEstimateDto
{
    /// <summary>Films that match every filter and for which High adds something (in a folder Library manages).</summary>
    [JsonPropertyName("film_count")]
    public int FilmCount { get; set; }

    /// <summary>Of those, the films that still need a High version made (the others already have one or a person removed it).</summary>
    [JsonPropertyName("to_make_count")]
    public int ToMakeCount { get; set; }

    /// <summary>Matching films skipped because High would add nothing for them.</summary>
    [JsonPropertyName("skipped_adds_nothing_count")]
    public int SkippedAddsNothingCount { get; set; }

    /// <summary>About how much room the versions still to be made take (about 2.5 GB per hour of running time).</summary>
    [JsonPropertyName("total_size_bytes")]
    public long TotalSizeBytes { get; set; }

    /// <summary>About how many minutes making them takes at the measured speed; null until this computer is measured.</summary>
    [JsonPropertyName("estimate_minutes")]
    public int? EstimateMinutes { get; set; }
}

/// <summary>Keep for good (or stop keeping) one version of a film.</summary>
public sealed class KeepFilmVersionRequest
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("keep")]
    public bool Keep { get; set; } = true;
}
