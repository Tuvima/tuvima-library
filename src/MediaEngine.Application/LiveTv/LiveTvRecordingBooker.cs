using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>What a show is called when titles are compared: the same wherever it comes from.</summary>
public static class LiveTvKeys
{
    public static string TitleKey(string title) =>
        string.Join(' ', title.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>What tells one episode from another: season and episode, else the episode title, else the synopsis, else the day it airs.</summary>
    public static string ProgramKey(LiveTvGuideEntry entry)
    {
        if (entry is { SeasonNumber: { } season, EpisodeNumber: { } episode })
        {
            return string.Create(CultureInfo.InvariantCulture, $"s{season}e{episode}");
        }

        if (!string.IsNullOrWhiteSpace(entry.Subtitle))
        {
            return "sub:" + TitleKey(entry.Subtitle);
        }

        if (!string.IsNullOrWhiteSpace(entry.Description))
        {
            return "desc:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(TitleKey(entry.Description))))[..16];
        }

        return "at:" + entry.StartsAt.ToUniversalTime().ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
    }
}

/// <summary>What applying a rule to the guide did.</summary>
public sealed record RuleApplication(int Booked, int Conflicts);

/// <summary>
/// The booking rules of recording (spec live-tv-and-dvr D6, D7): building a recording from a guide program with its start-early and end-late
/// padding, checking that the source has a stream free for the whole time (never booking past the limit), and turning a series rule into the
/// upcoming recordings it asks for. A program the tuners cannot take is kept as a visible conflict with a plain note, never skipped silently.
/// </summary>
public sealed class LiveTvRecordingBooker(
    LiveTvRecordingRepository recordings, LiveTvChannelRepository channels, LiveTvSourceRepository sources, LiveTvGuideRepository guide,
    IConfigurationLoader configuration, TimeProvider clock)
{
    /// <summary>A recording for a program, ready to store. Padding is in seconds. A program already on starts recording now.</summary>
    public LiveTvRecording Build(
        LiveTvGuideEntry entry, LiveTvChannel channel, LiveTvSource source, Guid? profileId, Guid? ruleId, int startEarlySeconds, int endLateSeconds)
    {
        var now = clock.GetUtcNow();
        var starts = entry.StartsAt.AddSeconds(-startEarlySeconds);
        return new LiveTvRecording
        {
            Id = Guid.NewGuid(),
            RuleId = ruleId,
            ProfileId = profileId,
            ChannelId = channel.Id,
            ChannelName = channel.DisplayName,
            SourceId = source.Id,
            SourceName = source.Name,
            Title = entry.Title,
            TitleKey = LiveTvKeys.TitleKey(entry.Title),
            Subtitle = entry.Subtitle,
            Description = entry.Description,
            SeasonNumber = entry.SeasonNumber,
            EpisodeNumber = entry.EpisodeNumber,
            ContentRating = entry.ContentRating,
            ProgramKey = LiveTvKeys.ProgramKey(entry),
            ProgramStartsAt = entry.StartsAt,
            ProgramEndsAt = entry.EndsAt,
            StartsAt = starts < now ? now : starts,
            EndsAt = entry.EndsAt.AddSeconds(endLateSeconds),
            Status = LiveTvRecordingStatuses.Scheduled,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Whether a recording for a span fits: at no moment of it are more recordings booked on the source than it has streams. When it does not, the
    /// recordings in the way at the worst moment are returned so the sentence can name them. <paramref name="reserved"/> streams are already held by
    /// something that is not a booking (people watching live), so they count against the limit for the whole span.
    /// </summary>
    public async Task<(bool Fits, IReadOnlyList<LiveTvRecording> Blocking)> FitAsync(
        LiveTvSource source, DateTimeOffset starts, DateTimeOffset ends, Guid? exceptId, CancellationToken ct, int reserved = 0)
    {
        var booked = await recordings.ListBookedOverlappingAsync(source.Id, starts, ends, exceptId, ct).ConfigureAwait(false);
        var limit = Math.Max(1, source.MaxStreams);
        var moments = booked.Select(recording => recording.StartsAt).Where(moment => moment > starts).Append(starts).Distinct().ToList();
        foreach (var moment in moments.OrderBy(moment => moment))
        {
            var active = booked.Where(recording => recording.StartsAt <= moment && recording.EndsAt > moment).ToList();
            if (active.Count + reserved + 1 > limit)
            {
                return (false, active);
            }
        }

        return (true, []);
    }

    /// <summary>The plain sentence for a booking the tuners cannot take, naming what is already booked then.</summary>
    public static string ConflictMessage(LiveTvSource source, IReadOnlyList<LiveTvRecording> blocking)
    {
        var limit = Math.Max(1, source.MaxStreams);
        var subject = (source.Kind, limit) switch
        {
            (LiveTvSourceKinds.NetworkTuner, 1) => $"The tuner on {source.Name} is booked then",
            (LiveTvSourceKinds.NetworkTuner, 2) => $"Both tuners on {source.Name} are booked then",
            (LiveTvSourceKinds.NetworkTuner, _) => $"All {limit} tuners on {source.Name} are booked then",
            _ => $"All {limit} streams {source.Name} allows are booked then",
        };
        var parts = blocking.Select(recording =>
            $"{recording.Title} ({Time(recording.StartsAt)} to {Time(recording.EndsAt)})").ToList();
        var named = parts.Count switch
        {
            0 => string.Empty,
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
        };
        return named.Length == 0 ? subject + "." : $"{subject}: {named}. Cancel one to book this.";
    }

    public static string Time(DateTimeOffset moment) => moment.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>
    /// Books what an active rule asks for in the coming days: each program of the show on the rule's channel that is not already booked or (for new
    /// episodes only) already recorded. One that does not fit is stored as a conflict, so it is seen and can still be resolved.
    /// </summary>
    public async Task<RuleApplication> ApplyRuleAsync(LiveTvRecordingRule rule, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (rule.Status != LiveTvRuleStatuses.Active)
        {
            return new RuleApplication(0, 0);
        }

        var channel = await channels.FindAsync(rule.ChannelId, ct).ConfigureAwait(false);
        var source = channel is null ? null : await sources.FindAsync(channel.SourceId, ct).ConfigureAwait(false);
        if (channel is null || channel.MissingSince is not null || source is null)
        {
            await recordings.SetRuleNoteAsync(rule.Id, "This channel is no longer in the channel list, so nothing new can be booked.", now, ct).ConfigureAwait(false);
            return new RuleApplication(0, 0);
        }

        if (source.Status != LiveTvSourceStatuses.Active)
        {
            await recordings.SetRuleNoteAsync(rule.Id, $"{source.Name} is paused, so nothing new is booked.", now, ct).ConfigureAwait(false);
            return new RuleApplication(0, 0);
        }

        var horizon = TimeSpan.FromDays(Math.Max(1, configuration.LoadLiveTv().RecordingRuleHorizonDays));
        var upcoming = await guide.ListStartingBetweenAsync([rule.ChannelId], now, now + horizon, ct).ConfigureAwait(false);
        var chosen = upcoming
            .Where(entry => LiveTvKeys.TitleKey(entry.Title) == rule.TitleKey)
            .GroupBy(entry => entry.StartsAt)
            .Select(group => group.OrderBy(entry => entry.Origin == LiveTvGuideOrigins.Tuner ? 0 : 1).First())
            .OrderBy(entry => entry.StartsAt)
            .ToList();

        var booked = 0;
        var conflicts = 0;
        foreach (var entry in chosen)
        {
            var key = LiveTvKeys.ProgramKey(entry);
            var onlyNew = rule.Scope == LiveTvRuleScopes.SeriesNew;
            if (await recordings.ExistsAsync(channel.Id, entry.StartsAt, onlyNew ? rule.TitleKey : null, onlyNew ? key : null, ct).ConfigureAwait(false))
            {
                continue;
            }

            var recording = Build(entry, channel, source, rule.ProfileId, rule.Id, rule.StartEarlySeconds, rule.EndLateSeconds);
            var (fits, blocking) = await FitAsync(source, recording.StartsAt, recording.EndsAt, null, ct).ConfigureAwait(false);
            if (!fits)
            {
                recording.Status = LiveTvRecordingStatuses.Conflict;
                recording.StatusNote = ConflictMessage(source, blocking);
                conflicts++;
            }
            else
            {
                booked++;
            }

            await recordings.AddAsync(recording, ct).ConfigureAwait(false);
        }

        await recordings.SetRuleNoteAsync(rule.Id, conflicts > 0 ? $"{conflicts} showing(s) could not be booked because the tuners are busy then." : null, now, ct).ConfigureAwait(false);
        return new RuleApplication(booked, conflicts);
    }
}
