using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Events;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// Decides what a Watch Together announcement says and where it goes (watch-together spec v2 D14, D15, D18, D20). One announcement becomes at
/// most two things: a plain line handed to the notification service (which sends it to the destinations the administrator routed the event to)
/// and an application event (which the signed webhooks, and plugins allowed to see what people watch, receive).
///
/// The rules, in the order they are applied:
/// <list type="number">
/// <item>The "turn all off" switch stops everything, before anything is looked up.</item>
/// <item>A Kid's profile in the session whose parent switched announcements off silences the whole session.</item>
/// <item>Only display names are named. A title is added only when the administrator allowed titles.</item>
/// <item>Nothing here knows chat: there is no field to carry it.</item>
/// </list>
/// </summary>
public sealed class WatchTogetherAnnouncementService(
    IWatchTogetherAnnouncementSettingsSource settingsSource,
    IProfileRepository profiles,
    IWatchTogetherTitleReadRepository titles,
    INotificationPublisher notifications,
    IApplicationEventProducer events,
    TimeProvider clock,
    ILogger<WatchTogetherAnnouncementService> logger)
{
    /// <summary>A display name is cut to this length in an announcement.</summary>
    public const int MaxNameLength = 40;

    /// <summary>A title is cut to this length in an announcement.</summary>
    public const int MaxTitleLength = 120;

    public async Task AnnounceAsync(WatchTogetherAnnouncement announcement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(announcement);
        if (!WatchTogetherAnnouncementEvents.All.Contains(announcement.EventType, StringComparer.Ordinal))
        {
            logger.LogWarning("Watch Together announcement {EventType} is not one of the known events and was dropped.", announcement.EventType);
            return;
        }

        var settings = await settingsSource.LoadAsync(ct).ConfigureAwait(false);
        if (settings.AllOff)
        {
            return;
        }

        if (await IsSilencedAsync(announcement, settings, ct).ConfigureAwait(false))
        {
            return;
        }

        var title = settings.AllowTitles && announcement.AssetId is { } assetId
            ? await TitleAsync(assetId, ct).ConfigureAwait(false)
            : null;

        var members = announcement.Members.Select(member => Clean(member.DisplayName, MaxNameLength)).Where(name => name.Length > 0).ToList();
        var payload = new WatchTogetherAnnouncementPayload
        {
            SessionId = announcement.SessionId,
            Actor = announcement.Actor is null ? string.Empty : Clean(announcement.Actor.DisplayName, MaxNameLength),
            Action = announcement.Action,
            Reason = announcement.Reason,
            Members = members,
            MemberCount = announcement.Members.Count,
            Title = title,
        };

        notifications.Publish(new NotificationRequest(
            announcement.EventType,
            announcement.SessionId.ToString("N"),
            Line(announcement, MentionSafe(payload.Actor), title is null ? null : MentionSafe(title)),
            DetailMayLeave: true));

        try
        {
            await events.PublishAsync(
                new ApplicationEventDraft(
                    announcement.EventType,
                    1,
                    clock.GetUtcNow(),
                    new ApplicationEventSubject(WatchTogetherAnnouncementEvents.SubjectType, announcement.SessionId.ToString("D")),
                    JsonSerializer.SerializeToElement(payload, MediaEngineJson.Web)),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A webhook problem never stops the session or the notification line that already went out.
            logger.LogWarning(ex, "Watch Together announcement {EventType} could not be offered to webhooks.", announcement.EventType);
        }
    }

    private async Task<bool> IsSilencedAsync(WatchTogetherAnnouncement announcement, WatchTogetherAnnouncementSettings settings, CancellationToken ct)
    {
        if (settings.SilencedKidProfileIds.Count == 0)
        {
            return false;
        }

        var people = announcement.Members.Concat(announcement.Actor is null ? [] : [announcement.Actor]).Select(person => person.ProfileId).Distinct();
        foreach (var profileId in people.Where(settings.IsSilenced))
        {
            // The list holds only choices a parent made for a Kid's profile; the profile is checked again in case it was changed since.
            var profile = await profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
            if (profile is { IsKidsProfile: true })
            {
                return true;
            }
        }

        return false;
    }

    private async Task<string?> TitleAsync(Guid assetId, CancellationToken ct)
    {
        try
        {
            var title = Clean(await titles.GetTitleAsync(assetId, ct).ConfigureAwait(false) ?? string.Empty, MaxTitleLength);
            return title.Length == 0 ? null : title;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without a title the announcement still goes out, as it would with titles off.
            logger.LogWarning(ex, "The title for a Watch Together announcement could not be read.");
            return null;
        }
    }

    /// <summary>The one plain line: names only, and a title only when one was allowed and found.</summary>
    internal static string Line(WatchTogetherAnnouncement announcement, string actor, string? title)
    {
        var who = actor.Length == 0 ? "Someone" : actor;
        var about = title is null ? string.Empty : $" ({title})";
        return announcement.EventType switch
        {
            WatchTogetherAnnouncementEvents.Started => title is null
                ? $"{who} started a Watch Together session."
                : $"{who} started watching {title} together.",
            WatchTogetherAnnouncementEvents.Joined => $"{who} joined a Watch Together session{about}.",
            WatchTogetherAnnouncementEvents.Left => $"{who} left a Watch Together session{about}.",
            WatchTogetherAnnouncementEvents.PlaybackChanged => announcement.Action switch
            {
                WatchTogetherAnnouncedActions.Play => $"{who} pressed play in a Watch Together session{about}.",
                WatchTogetherAnnouncedActions.Pause => $"{who} paused a Watch Together session{about}.",
                WatchTogetherAnnouncedActions.Seek => $"{who} skipped to a new place in a Watch Together session{about}.",
                WatchTogetherAnnouncedActions.Speed => $"{who} changed the speed in a Watch Together session{about}.",
                WatchTogetherAnnouncedActions.ChangeTitle => title is null
                    ? $"{who} chose something new to watch together."
                    : $"{who} chose {title} to watch together.",
                _ => $"{who} changed what a Watch Together session is doing{about}.",
            },
            _ => announcement.Reason switch
            {
                "host-left" => $"A Watch Together session ended because the host left{about}.",
                "idle" => $"A Watch Together session ended because nobody was connected{about}.",
                _ => $"A Watch Together session ended because everyone left{about}.",
            },
        };
    }

    /// <summary>A name or title with line breaks, control characters and runs of spaces removed, cut to <paramref name="max"/> characters.</summary>
    internal static string Clean(string value, int max)
    {
        var builder = new StringBuilder(Math.Min(value.Length, max));
        var lastWasSpace = true;
        foreach (var character in value)
        {
            var next = char.IsControl(character) || char.IsWhiteSpace(character) ? ' ' : character;
            if (next == ' ' && lastWasSpace)
            {
                continue;
            }

            lastWasSpace = next == ' ';
            builder.Append(next);
            if (builder.Length >= max)
            {
                break;
            }
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// A name or title as a chat destination reads it: an at sign or an angle bracket would let a profile named "@everyone" ping a whole
    /// Discord server, so they are replaced with look-alikes that mean nothing there.
    /// </summary>
    internal static string MentionSafe(string value) =>
        value.Replace('@', '＠').Replace('<', '‹').Replace('>', '›');
}
