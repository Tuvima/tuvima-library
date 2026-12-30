using System.Globalization;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Storage;

namespace MediaEngine.Application.Notifications;

/// <summary>Never publish a person's follows to the administrator inbox or global plugin routes.</summary>
internal static class ReleaseAlerts
{
    private static bool Valid(string cadence) => cadence is "Immediate" or "Daily" or "Weekly" or "Off";

    internal static ReleasePreference[]? Validate(ReleaseFeed source, ReleaseAction action)
    {
        if (action.Operation == "Refresh")
        {
            return [];
        }

        if (action.Operation == "Settings" && action.Settings is { } settings &&
            Valid(settings.Following) && Valid(settings.Creators) && Valid(settings.Wishes))
        {
            return [new("cadence", "following", settings.Following), new("cadence", "creators", settings.Creators),
                new("cadence", "wishes", settings.Wishes)];
        }
        if (action.Key is not { Length: > 0 and <= 512 } key)
        {
            return null;
        }

        if (source.Topics.Any(t => t.Key == key))
        {
            return action.Operation switch
            {
                "Follow" => [new("topic", key, "Follow")],
                "Dismiss" => [new("topic", key, "Dismiss")],
                "Unfollow" => [new("topic", key, "")],
                _ => null,
            };
        }
        if (source.Items.FirstOrDefault(item => item.Key == key) is not { } title)
        {
            return null;
        }

        return action.Operation switch
        {
            "Wish" when title.Work is null => [new("wish", key, "Wish")],
            "RemoveWish" => [new("wish", key, "")],
            "Read" => [],
            _ => null,
        };
    }

    internal static (ReleaseFeed Feed, ReleaseStatus[] Changed) Project(ReleaseFeed source, ReleaseAction action,
        ReleasePreference[] changes, ReleasePreference[] stored, ReleaseStatus[] previous, DateTimeOffset now,
        NotificationSettingsDocument preferences)
    {
        var before = stored.ToDictionary(p => (p.Category, p.Subject), p => p.Choice);
        var choices = new Dictionary<(string, string), string>(before);
        foreach (var change in changes)
        {
            choices[(change.Category, change.Subject)] = change.Choice;
        }

        var settings = new ReleaseSettings(
            choices.GetValueOrDefault(("cadence", "following"), source.Settings.Following),
            choices.GetValueOrDefault(("cadence", "creators"), source.Settings.Creators),
            choices.GetValueOrDefault(("cadence", "wishes"), source.Settings.Wishes));
        var topics = source.Topics.Select(t => t with
        {
            Following = choices.GetValueOrDefault(("topic", t.Key)) == "Follow",
            Dismissed = choices.GetValueOrDefault(("topic", t.Key)) == "Dismiss",
        }).ToArray();
        var followed = topics.Where(t => t.Following).ToDictionary(t => t.Key);
        var prior = previous.ToDictionary(row => row.ItemKey);
        var changed = new List<ReleaseStatus>();
        var items = new List<ReleaseItem>();
        foreach (var title in source.Items)
        {
            var wish = choices.GetValueOrDefault(("wish", title.Key)) == "Wish";
            var active = title.Topics.Where(followed.ContainsKey).Select(key => followed[key]).ToArray();
            var existing = active.Any(t => before.GetValueOrDefault(("topic", t.Key)) == "Follow");
            var previousWish = before.GetValueOrDefault(("wish", title.Key)) == "Wish";
            var old = prior.GetValueOrDefault(title.Key);
            var released = title.Stage == "Released";
            var available = title.Work.HasValue;
            if (active.Length == 0 && !wish)
            {
                if (old?.Alert != null)
                {
                    changed.Add(old with { Alert = null, ChangedAt = null });
                }

                items.Add(title);
                continue;
            }

            // The first explicit follow establishes a baseline. New material after that can alert.
            var since = existing || (wish && previousWish);
            var priorDate = since ? old?.PreviousDate : null;
            string? alert = since ? old?.Alert : null;
            var at = since ? old?.ChangedAt : null;
            string? reason = null;
            if (since)
            {
                if (old != null && old.Date != title.Date)
                {
                    priorDate = old.Date;
                    if (existing)
                    {
                        reason = "Changed";
                    }
                }
                if (existing && old == null)
                {
                    reason = "New";
                }

                if (existing && old is { Released: false } && released)
                {
                    reason = "Released";
                }

                if (old is { Available: false } && available)
                {
                    reason = "Available";
                }

                if (!available && alert == "Available")
                {
                    alert = null;
                }
            }
            if (reason != null)
            {
                alert = reason;
                at = now.ToUniversalTime().ToString("O");
            }
            var cadence = wish && alert == "Available" ? settings.Wishes :
                active.Any(t => t.Kind != "Creator") ? settings.Following : settings.Creators;
            if (cadence == "Off" || action.Operation == "Read" && action.Key == title.Key ||
                active.Length == 0 && alert != "Available")
            {
                alert = null;
                at = null;
            }
            var current = new ReleaseStatus(title.Key, title.Date, priorDate, available, released, alert, at);
            if (current != old)
            {
                changed.Add(current);
            }

            var visible = alert != null && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var observed) && Due(cadence, observed, now, preferences);
            items.Add(title with { Wished = wish, PreviousDate = priorDate, Alert = visible ? alert : null });
        }
        return (new(topics, items.ToArray(), settings), changed.ToArray());
    }

    private static bool Due(string cadence, DateTimeOffset observed, DateTimeOffset now, NotificationSettingsDocument preferences)
    {
        if (preferences.IsQuiet(now))
        {
            return false;
        }

        if (cadence == "Immediate")
        {
            return true;
        }

        var start = observed.ToOffset(now.Offset);
        if (!TimeOnly.TryParseExact(preferences.DailySummaryTime, "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var clock))
        {
            clock = new(8, 0);
        }

        var next = start.Date + clock.ToTimeSpan();
        if (next <= start.DateTime)
        {
            next = next.AddDays(1);
        }

        if (cadence == "Weekly")
        {
            next = next.AddDays(((int)DayOfWeek.Monday - (int)next.DayOfWeek + 7) % 7);
        }

        return now.DateTime >= next;
    }
}
