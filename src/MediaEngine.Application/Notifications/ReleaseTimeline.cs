using System.Globalization;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Notifications;

/// <summary>Build the viewer's discovery set before looking at preferences, wishes or prior alerts.</summary>
internal static class ReleaseTimeline
{
    internal static ReleaseFeed Empty() => new([], [], Events.LibraryEvents.ReleaseDefaults);

    private sealed class Topic(string key, string kind, string name)
    {
        public string Key => key;
        public string Kind => kind;
        public string Name => name;
        public HashSet<string> Roles { get; } = [];
        public HashSet<Guid> Works { get; } = [];
        public bool Started { get; set; }
    }

    private static double? Number(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture,
        out var value) && double.IsFinite(value) ? value : null;

    internal static (string Stage, bool Uncertain) Stage(string? raw, DateOnly today)
    {
        if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return (date <= today ? "Released" : "Dated", false);
        }
        if (raw is { Length: 4 or 7 } && int.TryParse(raw.AsSpan(0, 4), out var year) && year is > 0 and <= 9999)
        {
            if (raw.Length == 4)
            {
                return (year < today.Year ? "Released" : "Dated", true);
            }

            if (raw[4] == '-' && int.TryParse(raw.AsSpan(5), out var month) && month is > 0 and <= 12)
            {
                return (new DateOnly(year, month, DateTime.DaysInMonth(year, month)) < today ? "Released" : "Dated", true);
            }
        }
        return ("Announced", true);
    }

    internal static ReleaseFeed Build(IReadOnlyList<DisplayWorkRow> works,
        IReadOnlyList<CollectionManagementCatalogDto> collections, ReleaseSources sources,
        bool child, SpoilerLevel level, DateOnly today)
    {
        var groups = collections.Where(group => !group.Hidden).DistinctBy(group => group.Id).ToDictionary(group => group.Id);
        var credits = sources.Credits.ToLookup(c => c.Asset);
        var facts = sources.Facts.ToDictionary(row => row.Asset);
        var topics = new Dictionary<string, Topic>();
        var titles = new List<ReleaseItem>();
        var series = new Dictionary<Guid, HashSet<string>>();
        var areas = new Dictionary<Guid, HashSet<string>>();
        var byWork = sources.Manifest.Where(m => m.Linked.HasValue && m.Ownership == "Owned").ToLookup(m => m.Linked!.Value);
        var order = GuideOrder(sources.Guides, groups.Keys.ToHashSet(), works.Select(row => row.WorkId).ToHashSet());

        foreach (var work in works)
        {
            if (!facts.TryGetValue(work.AssetId, out var data) || SeriesMissingItemVisibility.PolicyKey(work.MediaType) is not { } area)
            {
                continue;
            }

            var started = data.Progress > 0 || data.Plays > 0;
            var finished = data.Progress >= 99.5 || data.Plays > 0;
            var subjects = new HashSet<string>();
            void Include(string key, string kind, string? label, string? role = null)
            {
                if (string.IsNullOrWhiteSpace(label))
                {
                    return;
                }

                if (!topics.TryGetValue(key, out var topic))
                {
                    topics.Add(key, topic = new(key, kind, label));
                }

                topic.Works.Add(work.WorkId);
                topic.Started |= started;
                if (role != null)
                {
                    topic.Roles.Add(role);
                }

                subjects.Add(key);
            }
            if (work.CollectionId is Guid id && groups.TryGetValue(id, out var group) &&
                (group.GroupType is "series" or "show" || work.CollectionType is "Series" or "ContentGroup"))
            {
                var topic = $"series:{id:D}";
                Include(topic, "Series", group.Name);
                if (!series.ContainsKey(id))
                {
                    series.Add(id, [topic]);
                }

                if (!areas.ContainsKey(id))
                {
                    areas.Add(id, []);
                }

                areas[id].Add(area);
            }
            else if (work.MediaType == "TV" && work.RootWorkId != Guid.Empty)
            {
                Include($"show:{work.RootWorkId:D}", "Series", work.ShowName);
            }
            if (work.UniverseQid is { Length: > 0 } root && (work.CollectionId is null || groups.ContainsKey(work.CollectionId.Value)))
            {
                Include("universe:" + root, "Universe", sources.Roots.GetValueOrDefault(root, root));
            }
            if (!string.IsNullOrWhiteSpace(work.Franchise))
            {
                Include("franchise:" + Hashing.Sha256Hex(work.Franchise.Trim().ToUpperInvariant()), "Franchise", work.Franchise);
            }
            foreach (var credit in credits[work.AssetId])
            {
                Include($"person:{credit.Person:D}", "Creator", credit.Name, credit.Role);
            }

            var manifest = byWork[work.WorkId].FirstOrDefault(m => m.Collection == work.CollectionId && groups.ContainsKey(m.Collection));
            var date = data.Date ?? manifest?.Date ?? work.Year;
            var status = Stage(date, today);
            var key = ItemKey(manifest?.Qid ?? work.IdentityQid, area, work.WorkId);
            titles.Add(new(key, work.Title, area, data.Date == null && manifest?.Date != null ? Source(manifest) : "Library",
                data.Region, date, status.Uncertain, date == null ? "Unknown" : status.Stage, work.WorkId,
                finished ? "Finished" : started ? "InProgress" : "NotStarted", subjects.ToArray(),
                Number(data.Chronology), Number(data.Recommendation) ?? order.GetValueOrDefault(work.WorkId),
                manifest?.Scope == "Supplementary", data.Adaptation && (level == SpoilerLevel.Everything || finished)));
        }

        // Only an independently published missing entry for a visible series, under the profile's own Show missing choice.
        // Never project metadata, counts or ownership from a linked but inaccessible work.
        foreach (var entry in sources.Manifest)
        {
            if (child || !series.TryGetValue(entry.Collection, out var subjects) || entry.Ownership != "Missing" ||
                entry.Linked != null || string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Qid))
            {
                continue;
            }

            var area = SeriesMissingItemVisibility.PolicyKey(entry.Media);
            if (area == null && areas[entry.Collection].Count == 1)
            {
                area = areas[entry.Collection].Single();
            }

            if (area == null || !areas[entry.Collection].Contains(area))
            {
                continue;
            }

            var show = SeriesMissingItemVisibility.OverrideKeys(entry.Collection, entry.Series)
                .Select(key => sources.Missing.TryGetValue((area, key), out var allowed) ? allowed : (bool?)null)
                .FirstOrDefault(value => value.HasValue);
            if (show != true)
            {
                continue;
            }

            var status = Stage(entry.Date, today);
            titles.Add(new(ItemKey(entry.Qid, area, Guid.Empty), entry.Title, area, Source(entry), null, entry.Date,
                status.Uncertain, status.Stage, null, "NotStarted", subjects.ToArray(),
                entry.OrderSource == "Chronological" ? entry.Ordinal : null,
                entry.OrderSource == "Recommended" ? entry.Ordinal : null, entry.Scope == "Supplementary"));
        }

        var items = titles.GroupBy(item => item.Key).Select(group =>
        {
            var first = group.OrderByDescending(item => item.Work.HasValue).ThenByDescending(item => item.Date?.Length).First();
            return first with { Topics = group.SelectMany(item => item.Topics).Distinct().ToArray() };
        }).ToArray();
        return new(topics.Values.Select(t => new ReleaseTopic(t.Key, t.Kind, t.Name, t.Roles.Order().ToArray(),
            false, t.Started || t.Works.Count > 1, false)).OrderBy(t => t.Name).ToArray(), items, Events.LibraryEvents.ReleaseDefaults);
    }

    private static string Source(ReleaseManifest item) => item.OrderSource == "ProviderOrdinal" ? "Provider" : "Manifest";

    private static string ItemKey(string? qid, string area, Guid work) =>
        area + ":" + (!string.IsNullOrWhiteSpace(qid) ? qid : work.ToString("D"));

    // Only unambiguous, acyclic personal guide paths can supply a recommended sequence.
    private static Dictionary<Guid, double?> GuideOrder(ReleaseGuide[] guides, HashSet<Guid> collections, HashSet<Guid> allowed)
    {
        var result = new Dictionary<Guid, double?>();
        foreach (var group in guides.Where(g => allowed.Contains(g.Source) && allowed.Contains(g.Target) &&
                     collections.Contains(g.Collection)).GroupBy(g => g.Collection))
        {
            var edges = group.ToArray();
            if (edges.DistinctBy(e => e.Source).Count() != edges.Length || edges.DistinctBy(e => e.Target).Count() != edges.Length)
            {
                continue;
            }

            var starts = edges.Select(e => e.Source).Except(edges.Select(e => e.Target)).ToArray();
            if (starts.Length != 1)
            {
                continue;
            }

            var path = new List<Guid> { starts[0] };
            var next = edges.ToDictionary(e => e.Source, e => e.Target);
            while (path.Count <= edges.Length && next.TryGetValue(path[^1], out var id))
            {
                path.Add(id);
            }

            if (path.Count != edges.Length + 1)
            {
                continue;
            }

            for (var i = 0; i < path.Count; i++)
            {
                if (!result.TryAdd(path[i], i + 1))
                {
                    result[path[i]] = null;
                }
            }
        }
        return result;
    }
}
