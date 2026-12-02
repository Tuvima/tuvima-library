namespace MediaEngine.Storage.LiveTv;

/// <summary>How a series rule picks what to record (spec live-tv-and-dvr D6).</summary>
public static class LiveTvRuleScopes
{
    /// <summary>Every new episode: an episode already recorded or booked is never recorded again.</summary>
    public const string SeriesNew = "series_new";

    /// <summary>Every showing of the show on the channel.</summary>
    public const string SeriesAll = "series_all";

    public static bool IsKnown(string? scope) => scope is SeriesNew or SeriesAll;
}

public static class LiveTvRuleStatuses
{
    public const string Active = "active";
    public const string Paused = "paused";
}

/// <summary>The states of a recording row, the durable job (spec live-tv-and-dvr WP4).</summary>
public static class LiveTvRecordingStatuses
{
    /// <summary>Waiting for its time.</summary>
    public const string Scheduled = "scheduled";

    /// <summary>The tuners are booked at that time; looked at again until the time comes, and never dropped without a note.</summary>
    public const string Conflict = "conflict";

    public const string Recording = "recording";

    /// <summary>Finished with a usable file.</summary>
    public const string Recorded = "recorded";

    /// <summary>Ended before its end time (the stream dropped, the disk filled, the Engine was off); the file is kept.</summary>
    public const string Partial = "partial";

    /// <summary>Nothing usable was written.</summary>
    public const string Failed = "failed";

    /// <summary>It could not start; <see cref="LiveTvRecording.StatusNote"/> says why.</summary>
    public const string Missed = "missed";

    public const string Cancelled = "cancelled";

    /// <summary>A recording that still holds, or will hold, a tuner stream.</summary>
    public static bool IsBooked(string status) => status is Scheduled or Recording;

    public static bool IsFinished(string status) => status is Recorded or Partial or Failed or Missed or Cancelled;

    public static bool HasFile(string status) => status is Recorded or Partial;
}

/// <summary>Where recordings are saved and which TV library they are filed into. Null folder means recording is not set up.</summary>
public sealed class LiveTvRecordingSettings
{
    public string? RecordingsFolder { get; set; }
    public string? DestinationLibraryId { get; set; }
    public string? DestinationSourceId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One profile's recording permission as stored. A profile with no row follows the default.</summary>
public sealed record LiveTvRecordingPermission(Guid ProfileId, bool Allowed);

/// <summary>A series rule.</summary>
public sealed class LiveTvRecordingRule
{
    public Guid Id { get; set; }
    public Guid ProfileId { get; set; }
    public string Scope { get; set; } = LiveTvRuleScopes.SeriesNew;
    public string Title { get; set; } = string.Empty;
    public string TitleKey { get; set; } = string.Empty;
    public Guid ChannelId { get; set; }
    public string ChannelName { get; set; } = string.Empty;
    public int? KeepLast { get; set; }
    public int StartEarlySeconds { get; set; }
    public int EndLateSeconds { get; set; }
    public string Status { get; set; } = LiveTvRuleStatuses.Active;
    public string? LastNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A recording row. The channel and source are copied by name so the row outlives them.</summary>
public sealed class LiveTvRecording
{
    public Guid Id { get; set; }
    public Guid? RuleId { get; set; }
    public Guid? ProfileId { get; set; }
    public Guid ChannelId { get; set; }
    public string ChannelName { get; set; } = string.Empty;
    public Guid SourceId { get; set; }
    public string SourceName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string TitleKey { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public string? Description { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
    public string? ContentRating { get; set; }

    /// <summary>What tells one episode from another when a rule records only new ones.</summary>
    public string ProgramKey { get; set; } = string.Empty;

    public DateTimeOffset ProgramStartsAt { get; set; }
    public DateTimeOffset ProgramEndsAt { get; set; }

    /// <summary>When the stream is opened: the program's start less the start-early padding.</summary>
    public DateTimeOffset StartsAt { get; set; }

    /// <summary>When the stream is closed: the program's end plus the end-late padding.</summary>
    public DateTimeOffset EndsAt { get; set; }

    public string Status { get; set; } = LiveTvRecordingStatuses.Scheduled;
    public string? StatusNote { get; set; }
    public int Attempts { get; set; }
    public string? FilePath { get; set; }
    public long FileBytes { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? HandedToLibraryAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Which recordings a list asks for.</summary>
public sealed class LiveTvRecordingQuery
{
    public IReadOnlyList<string>? Statuses { get; init; }
    public Guid? ProfileId { get; init; }
    public string? TitleKey { get; init; }
    public Guid? RuleId { get; init; }
    public bool NewestFirst { get; init; }
    public int Limit { get; init; } = 100;
    public int Offset { get; init; }
}

public sealed record LiveTvRecordingPage(IReadOnlyList<LiveTvRecording> Items, int Total);

/// <summary>One show among the finished recordings, for the Recorded list grouped by show.</summary>
public sealed record LiveTvRecordedShow(string TitleKey, string Title, int Recordings, long TotalBytes, DateTimeOffset LatestProgramStartsAt);
