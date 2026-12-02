using System.Globalization;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>What the scheduling window did.</summary>
public sealed record ScheduleOutcome(LiveTvRecording? Recording, LiveTvRecordingRule? Rule, int Booked, int Conflicts, string? Note);

/// <summary>
/// What a person does with recording (spec live-tv-and-dvr WP4): book one showing, make a series rule, record what they are watching, stop or cancel,
/// and read the lists. The recording permission (D8), the tuner limit (D7, D12) and the disk guard are all checked here, and every refusal is a
/// plain sentence.
/// </summary>
public sealed class LiveTvRecordingService(
    LiveTvRecordingRepository recordings,
    LiveTvChannelRepository channels,
    LiveTvSourceRepository sources,
    LiveTvGuideRepository guide,
    LiveTvRecordingPermissions permissions,
    LiveTvRecordingSettingsService settingsService,
    LiveTvRecordingBooker booker,
    LiveTvRecordingEngine engine,
    LiveTvTunerLedger ledger,
    IProfileRepository profiles,
    IDiskSpaceProbe disk,
    IConfigurationLoader configuration,
    TimeProvider clock)
{
    private const int MaxKeepLast = 1000;

    // ---- Booking ----

    /// <summary>Books one showing or makes a series rule for it (the scheduling window: this show or all new episodes, start early, end late, keep how many).</summary>
    public async Task<ScheduleOutcome> ScheduleAsync(LiveTvCaller caller, ScheduleLiveTvRecordingRequest request, CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        await permissions.RequireAsync(caller, ct).ConfigureAwait(false);
        if (request.Scope is not (LiveTvRuleScopeNames.Once or LiveTvRuleScopeNames.SeriesNew or LiveTvRuleScopeNames.SeriesAll))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "Choose this show only, all new episodes or all episodes.");
        }

        var early = Padding(request.StartEarlyMinutes, settings, "start early");
        var late = Padding(request.EndLateMinutes, settings, "end late");
        if (request.KeepLast is { } keep && (keep < 1 || keep > MaxKeepLast))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, $"Keep between 1 and {MaxKeepLast} recordings, or leave it empty to keep them all.");
        }

        var destination = await RequireSetUpAsync(settings, ct).ConfigureAwait(false);
        var (channel, source) = await RequireChannelAsync(request.ChannelId, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var entry = await guide.FindOnAtAsync(channel.Id, request.ProgramStartsAt, ct).ConfigureAwait(false);
        if (entry is null || Math.Abs((entry.StartsAt - request.ProgramStartsAt).TotalSeconds) > 1)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "The guide has nothing on that channel at that time. Choose a program from the guide.");
        }

        if (entry.EndsAt <= now)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "That program has already finished.");
        }

        if (!caller.AllowsContentRating(entry.ContentRating))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.Forbidden, "That program is rated above this profile's limit.");
        }

        _ = destination;
        if (request.Scope == LiveTvRuleScopeNames.Once)
        {
            if (await recordings.FindForProgramAsync(channel.Id, entry.StartsAt, ct).ConfigureAwait(false) is { } already)
            {
                return new ScheduleOutcome(already, null, 0, 0, "It was already booked.");
            }

            var recording = booker.Build(entry, channel, source, caller.ProfileId, null, early, late);
            await RequireFitAsync(source, recording, ct).ConfigureAwait(false);
            await recordings.AddAsync(recording, ct).ConfigureAwait(false);
            return new ScheduleOutcome(recording, null, 1, 0, null);
        }

        var rule = await MakeRuleAsync(caller, entry, channel, request, early, late, settings, ct).ConfigureAwait(false);
        var applied = await booker.ApplyRuleAsync(rule, ct).ConfigureAwait(false);
        var note = applied.Conflicts > 0
            ? $"{applied.Conflicts} upcoming showing(s) could not be booked because the tuners are busy then. They are listed as conflicts; nothing was dropped."
            : null;
        return new ScheduleOutcome(null, await recordings.FindRuleAsync(rule.Id, ct).ConfigureAwait(false), applied.Booked, applied.Conflicts, note);
    }

    /// <summary>"Record this": records the channel from now until its program ends (and a little longer if asked), using a second stream of its source.</summary>
    public async Task<LiveTvRecording> RecordNowAsync(LiveTvCaller caller, RecordLiveTvNowRequest request, CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        await permissions.RequireAsync(caller, ct).ConfigureAwait(false);
        await RequireSetUpAsync(settings, ct).ConfigureAwait(false);
        var (channel, source) = await RequireChannelAsync(request.ChannelId, ct).ConfigureAwait(false);
        var late = Padding(request.EndLateMinutes, settings, "end late");
        var now = clock.GetUtcNow();
        var onNow = await guide.FindOnAtAsync(channel.Id, now, ct).ConfigureAwait(false);
        if (onNow is not null && !caller.AllowsContentRating(onNow.ContentRating))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.Forbidden, "What is on this channel is rated above this profile's limit.");
        }

        var minutes = Math.Clamp(request.Minutes ?? settings.RecordNowDefaultMinutes, 1, 12 * 60);
        var entry = new LiveTvGuideEntry
        {
            ChannelId = channel.Id,
            SourceId = source.Id,
            Origin = onNow?.Origin ?? LiveTvGuideOrigins.Tuner,
            Title = onNow?.Title ?? channel.DisplayName,
            Subtitle = onNow?.Subtitle,
            Description = onNow?.Description,
            ContentRating = onNow?.ContentRating,
            SeasonNumber = onNow?.SeasonNumber,
            EpisodeNumber = onNow?.EpisodeNumber,
            StartsAt = now,
            EndsAt = onNow?.EndsAt ?? now.AddMinutes(minutes),
        };
        var recording = booker.Build(entry, channel, source, caller.ProfileId, null, 0, late);
        recording.ProgramStartsAt = onNow?.StartsAt ?? now;

        // Watching and recording each take a stream, so a source with none left refuses with what is using them, as it does anywhere else.
        var viewers = ledger.InUse(source.Id).Where(use => use.Kind == TunerUseKind.Live).ToList();
        var (fits, blocking) = await booker.FitAsync(source, recording.StartsAt, recording.EndsAt, null, ct, viewers.Count).ConfigureAwait(false);
        if (!fits || viewers.Count >= Math.Max(1, source.MaxStreams))
        {
            var uses = viewers.Concat(blocking.Select(booked =>
                new TunerUse(booked.Id, TunerUseKind.Recording, source.Id, booked.ChannelName, booked.Title, booked.ProfileId, null, booked.StartsAt))).ToList();
            throw new LiveTvBusyException(new LiveTvBusy(source.Id, source.Name, Math.Max(1, source.MaxStreams), LiveTvTunerLedger.BuildMessage(source, uses), uses));
        }

        await recordings.AddAsync(recording, ct).ConfigureAwait(false);
        await engine.StartDueNowAsync(ct).ConfigureAwait(false);
        return await recordings.FindAsync(recording.Id, ct).ConfigureAwait(false) ?? recording;
    }

    /// <summary>
    /// Stops what the caller owns (an administrator may stop anyone's). A booked recording is cancelled; a running one stops and keeps what it
    /// has; a missed, failed or cancelled row is cleared from the list. A recording already in the library is removed there, not here.
    /// </summary>
    public async Task<bool> RemoveAsync(LiveTvCaller caller, Guid id, CancellationToken ct)
    {
        var recording = await recordings.FindAsync(id, ct).ConfigureAwait(false);
        if (recording is null)
        {
            return false;
        }

        RequireOwnerOrAdmin(caller, recording.ProfileId);
        switch (recording.Status)
        {
            case LiveTvRecordingStatuses.Scheduled or LiveTvRecordingStatuses.Conflict:
                recording.Status = LiveTvRecordingStatuses.Cancelled;
                recording.StatusNote = "You cancelled this.";
                recording.FinishedAt = clock.GetUtcNow();
                recording.UpdatedAt = recording.FinishedAt.Value;
                await recordings.UpdateAsync(recording, ct).ConfigureAwait(false);
                return true;
            case LiveTvRecordingStatuses.Recording:
                return await engine.StopAsync(id).ConfigureAwait(false);
            case LiveTvRecordingStatuses.Recorded or LiveTvRecordingStatuses.Partial:
                throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "This recording is in your library now. Remove it there.");
            default:
                return await recordings.DeleteFinishedAsync(id, ct).ConfigureAwait(false);
        }
    }

    // ---- Rules ----

    public async Task<IReadOnlyList<LiveTvRecordingRule>> ListRulesAsync(LiveTvCaller caller, CancellationToken ct) =>
        await recordings.ListRulesAsync(caller.IsAdministrator ? null : caller.ProfileId, activeOnly: false, ct).ConfigureAwait(false);

    public async Task<LiveTvRecordingRule?> UpdateRuleAsync(LiveTvCaller caller, Guid id, UpdateLiveTvRecordingRuleRequest request, CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        var rule = await recordings.FindRuleAsync(id, ct).ConfigureAwait(false);
        if (rule is null)
        {
            return null;
        }

        RequireOwnerOrAdmin(caller, rule.ProfileId);
        if (request.Scope is not null)
        {
            rule.Scope = request.Scope switch
            {
                LiveTvRuleScopeNames.SeriesNew => LiveTvRuleScopes.SeriesNew,
                LiveTvRuleScopeNames.SeriesAll => LiveTvRuleScopes.SeriesAll,
                _ => throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "A rule records all new episodes or all episodes."),
            };
        }

        if (request.ClearKeepLast)
        {
            rule.KeepLast = null;
        }
        else if (request.KeepLast is { } keep)
        {
            rule.KeepLast = keep is >= 1 and <= MaxKeepLast
                ? keep
                : throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, $"Keep between 1 and {MaxKeepLast} recordings.");
        }

        rule.StartEarlySeconds = request.StartEarlyMinutes is { } early ? Padding(early, settings, "start early") : rule.StartEarlySeconds;
        rule.EndLateSeconds = request.EndLateMinutes is { } late ? Padding(late, settings, "end late") : rule.EndLateSeconds;
        if (request.Status is not null)
        {
            rule.Status = request.Status is LiveTvRuleStatuses.Active or LiveTvRuleStatuses.Paused
                ? request.Status
                : throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, "A rule is active or paused.");
        }

        rule.UpdatedAt = clock.GetUtcNow();
        await recordings.UpdateRuleAsync(rule, ct).ConfigureAwait(false);
        await booker.ApplyRuleAsync(rule, ct).ConfigureAwait(false);
        return await recordings.FindRuleAsync(id, ct).ConfigureAwait(false);
    }

    /// <summary>Removes a rule and cancels the showings it booked that have not started. What is running or recorded stays.</summary>
    public async Task<bool> DeleteRuleAsync(LiveTvCaller caller, Guid id, CancellationToken ct)
    {
        var rule = await recordings.FindRuleAsync(id, ct).ConfigureAwait(false);
        if (rule is null)
        {
            return false;
        }

        RequireOwnerOrAdmin(caller, rule.ProfileId);
        var now = clock.GetUtcNow();
        var waiting = await recordings.ListAsync(new LiveTvRecordingQuery
        {
            RuleId = id,
            Statuses = [LiveTvRecordingStatuses.Scheduled, LiveTvRecordingStatuses.Conflict],
            Limit = 10_000,
        }, ct).ConfigureAwait(false);
        foreach (var recording in waiting.Items)
        {
            recording.Status = LiveTvRecordingStatuses.Cancelled;
            recording.StatusNote = "Its rule was removed.";
            recording.FinishedAt = now;
            recording.UpdatedAt = now;
            await recordings.UpdateAsync(recording, ct).ConfigureAwait(false);
        }

        return await recordings.DeleteRuleAsync(id, ct).ConfigureAwait(false);
    }

    // ---- Reading ----

    /// <summary>The recordings for a list. A profile with a content limit never sees a program above it, counted before paging.</summary>
    public async Task<LiveTvRecordingPage> ListAsync(LiveTvCaller caller, IReadOnlyList<string>? statuses, string? showKey, bool mineOnly, int limit, int offset, bool newestFirst, CancellationToken ct)
    {
        var query = new LiveTvRecordingQuery
        {
            Statuses = statuses,
            TitleKey = showKey,
            ProfileId = mineOnly ? caller.ProfileId : null,
            NewestFirst = newestFirst,
            Limit = limit,
            Offset = offset,
        };
        if (caller.AllowsRating is null || caller.IsAdministrator)
        {
            return await recordings.ListAsync(query, ct).ConfigureAwait(false);
        }

        var all = await recordings.ListAsync(new LiveTvRecordingQuery
        {
            Statuses = statuses,
            TitleKey = showKey,
            ProfileId = query.ProfileId,
            NewestFirst = newestFirst,
            Limit = 10_000,
        }, ct).ConfigureAwait(false);
        var allowed = all.Items.Where(recording => caller.AllowsContentRating(recording.ContentRating)).ToList();
        return new LiveTvRecordingPage([.. allowed.Skip(offset).Take(limit)], allowed.Count);
    }

    public async Task<IReadOnlyList<LiveTvRecordedShow>> ShowsAsync(LiveTvCaller caller, CancellationToken ct)
    {
        var shows = await recordings.ListRecordedShowsAsync(null, ct).ConfigureAwait(false);
        if (caller.AllowsRating is null || caller.IsAdministrator)
        {
            return shows;
        }

        // A show is listed only when the caller may see at least one of its recordings.
        var visible = new List<LiveTvRecordedShow>();
        foreach (var show in shows)
        {
            var items = await recordings.ListAsync(new LiveTvRecordingQuery { TitleKey = show.TitleKey, Statuses = [LiveTvRecordingStatuses.Recorded, LiveTvRecordingStatuses.Partial], Limit = 10_000 }, ct).ConfigureAwait(false);
            var allowed = items.Items.Where(recording => caller.AllowsContentRating(recording.ContentRating)).ToList();
            if (allowed.Count > 0)
            {
                visible.Add(show with { Recordings = allowed.Count, TotalBytes = allowed.Sum(recording => recording.FileBytes) });
            }
        }

        return visible;
    }

    public async Task<LiveTvRecordingSummaryDto> SummaryAsync(LiveTvCaller caller, CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        var destination = await settingsService.GetAsync(ct).ConfigureAwait(false);
        long? free = destination is null ? null : disk.FreeBytes(destination.Folder);
        var low = (long)(settings.RecordingLowSpaceGigabytes * 1024 * 1024 * 1024);
        var paused = free is { } space && space < low;
        string? warning = null;
        if (paused)
        {
            warning = $"New recordings are paused: only {Gigabytes(free!.Value)} is free where recordings are saved (Library pauses below {Gigabytes(low)}). Nothing already recorded is deleted. Free some space and recording starts again by itself.";
        }
        else if (free is { } soon && soon < low * 2)
        {
            warning = $"Disk space is getting low: {Gigabytes(soon)} is free where recordings are saved.";
        }

        return new LiveTvRecordingSummaryDto
        {
            CanRecord = await permissions.CanRecordAsync(caller, ct).ConfigureAwait(false),
            IsSetUp = destination is not null,
            Upcoming = await recordings.CountAsync([LiveTvRecordingStatuses.Scheduled], ct).ConfigureAwait(false),
            RecordingNow = await recordings.CountAsync([LiveTvRecordingStatuses.Recording], ct).ConfigureAwait(false),
            Recorded = await recordings.CountAsync([LiveTvRecordingStatuses.Recorded, LiveTvRecordingStatuses.Partial], ct).ConfigureAwait(false),
            NeedsAttention = await recordings.CountAsync(
                [LiveTvRecordingStatuses.Conflict, LiveTvRecordingStatuses.Partial, LiveTvRecordingStatuses.Failed, LiveTvRecordingStatuses.Missed], ct).ConfigureAwait(false),
            SpaceUsedBytes = await recordings.SumBytesAsync(ct).ConfigureAwait(false),
            FreeBytes = free,
            RecordingsPaused = paused,
            Warning = warning,
        };
    }

    /// <summary>Names for profile ids, for "who asked for it".</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> ProfileNamesAsync(CancellationToken ct) =>
        (await profiles.GetAllAsync(ct).ConfigureAwait(false)).ToDictionary(profile => profile.Id, profile => profile.DisplayName);

    // ---- Administrator choices ----

    public async Task<IReadOnlyList<(Guid ProfileId, string Name, bool IsKids, bool IsAdministrator, bool CanRecord, bool IsDefault)>> ListPermissionsAsync(CancellationToken ct)
    {
        var stored = (await recordings.ListPermissionsAsync(ct).ConfigureAwait(false)).ToDictionary(item => item.ProfileId, item => item.Allowed);
        return [.. (await profiles.GetAllAsync(ct).ConfigureAwait(false)).Select(profile =>
        {
            var chosen = stored.TryGetValue(profile.Id, out var allowed) ? allowed : (bool?)null;
            var effective = profile.IsServerAdministrator || (chosen ?? LiveTvRecordingPermissions.DefaultFor(profile.IsKidsProfile));
            return (profile.Id, profile.DisplayName, profile.IsKidsProfile, profile.IsServerAdministrator, effective, chosen is null);
        })];
    }

    /// <summary>Allows or stops a profile from recording; null goes back to the default. False when the profile does not exist.</summary>
    public async Task<bool> SetPermissionAsync(Guid profileId, bool? canRecord, CancellationToken ct)
    {
        if (await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false) is null)
        {
            return false;
        }

        await recordings.SetPermissionAsync(profileId, canRecord, clock.GetUtcNow(), ct).ConfigureAwait(false);
        return true;
    }

    // ---- Checks ----

    private async Task<RecordingDestination> RequireSetUpAsync(LiveTvSettings settings, CancellationToken ct)
    {
        var destination = await settingsService.GetAsync(ct).ConfigureAwait(false)
            ?? throw new LiveTvRefusedException(
                LiveTvRefusal.Unavailable, "Recording is not set up yet. An administrator chooses where recordings are saved in Settings.", "recording_not_set_up");
        if (disk.FreeBytes(destination.Folder) is { } free && free < (long)(settings.RecordingLowSpaceGigabytes * 1024 * 1024 * 1024))
        {
            throw new LiveTvRefusedException(
                LiveTvRefusal.Unavailable,
                $"New recordings are paused: only {Gigabytes(free)} is free where recordings are saved. Free some space and try again. Nothing already recorded is deleted.",
                "disk_low");
        }

        return destination;
    }

    private async Task<(LiveTvChannel Channel, LiveTvSource Source)> RequireChannelAsync(Guid channelId, CancellationToken ct)
    {
        var page = await channels.ListAsync(new LiveTvChannelQuery { ChannelIds = [channelId], WatchableOnly = true, Limit = 1 }, ct).ConfigureAwait(false);
        var channel = page.Items.FirstOrDefault() ?? throw new LiveTvRefusedException(LiveTvRefusal.NotFound, "That channel is not available.");
        var source = await sources.FindAsync(channel.SourceId, ct).ConfigureAwait(false)
            ?? throw new LiveTvRefusedException(LiveTvRefusal.NotFound, "That channel's source was not found.");
        return (channel, source);
    }

    private async Task RequireFitAsync(LiveTvSource source, LiveTvRecording recording, CancellationToken ct)
    {
        var (fits, blocking) = await booker.FitAsync(source, recording.StartsAt, recording.EndsAt, null, ct).ConfigureAwait(false);
        if (fits)
        {
            return;
        }

        var uses = blocking.Select(booked => new TunerUse(booked.Id, TunerUseKind.Recording, source.Id, booked.ChannelName, booked.Title, booked.ProfileId, null, booked.StartsAt)).ToList();
        throw new LiveTvBusyException(new LiveTvBusy(source.Id, source.Name, Math.Max(1, source.MaxStreams), LiveTvRecordingBooker.ConflictMessage(source, blocking), uses));
    }

    private async Task<LiveTvRecordingRule> MakeRuleAsync(
        LiveTvCaller caller, LiveTvGuideEntry entry, LiveTvChannel channel, ScheduleLiveTvRecordingRequest request, int early, int late, LiveTvSettings settings, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var titleKey = LiveTvKeys.TitleKey(entry.Title);
        var scope = request.Scope == LiveTvRuleScopeNames.SeriesNew ? LiveTvRuleScopes.SeriesNew : LiveTvRuleScopes.SeriesAll;
        var existing = (await recordings.ListRulesAsync(caller.ProfileId, activeOnly: false, ct).ConfigureAwait(false))
            .FirstOrDefault(rule => rule.TitleKey == titleKey && rule.ChannelId == channel.Id);
        if (existing is not null)
        {
            existing.Scope = scope;
            existing.KeepLast = request.KeepLast;
            existing.StartEarlySeconds = early;
            existing.EndLateSeconds = late;
            existing.Status = LiveTvRuleStatuses.Active;
            existing.UpdatedAt = now;
            await recordings.UpdateRuleAsync(existing, ct).ConfigureAwait(false);
            return existing;
        }

        if (await recordings.CountRulesAsync(ct).ConfigureAwait(false) >= settings.MaxRecordingRules)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, $"There are already {settings.MaxRecordingRules} recording rules. Remove one first.");
        }

        var rule = new LiveTvRecordingRule
        {
            Id = Guid.NewGuid(),
            ProfileId = caller.ProfileId,
            Scope = scope,
            Title = entry.Title,
            TitleKey = titleKey,
            ChannelId = channel.Id,
            ChannelName = channel.DisplayName,
            KeepLast = request.KeepLast,
            StartEarlySeconds = early,
            EndLateSeconds = late,
            Status = LiveTvRuleStatuses.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await recordings.AddRuleAsync(rule, ct).ConfigureAwait(false);
        return rule;
    }

    private static int Padding(int minutes, LiveTvSettings settings, string what)
    {
        if (minutes < 0 || minutes > settings.RecordingMaxPaddingMinutes)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.BadRequest, $"{char.ToUpperInvariant(what[0])}{what[1..]} can be 0 to {settings.RecordingMaxPaddingMinutes} minutes.");
        }

        return minutes * 60;
    }

    private static void RequireOwnerOrAdmin(LiveTvCaller caller, Guid? ownerId)
    {
        if (!caller.IsAdministrator && ownerId != caller.ProfileId)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.Forbidden, "Only the person who set this up, or an administrator, can change it.");
        }
    }

    private static string Gigabytes(long bytes) => (bytes / 1024d / 1024d / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " GB";

    /// <summary>The statuses a list state stands for; null for all, an empty list for a state that is not known.</summary>
    public static IReadOnlyList<string>? StatusesFor(string? state) => state?.Trim().ToLowerInvariant() switch
    {
        null or "" or "all" => null,
        "upcoming" => [LiveTvRecordingStatuses.Scheduled, LiveTvRecordingStatuses.Conflict],
        "now" => [LiveTvRecordingStatuses.Recording],
        "recorded" => [LiveTvRecordingStatuses.Recorded, LiveTvRecordingStatuses.Partial],
        "problems" => [LiveTvRecordingStatuses.Conflict, LiveTvRecordingStatuses.Partial, LiveTvRecordingStatuses.Failed, LiveTvRecordingStatuses.Missed],
        _ => [],
    };
}
