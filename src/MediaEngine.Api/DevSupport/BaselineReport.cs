using System.Globalization;
using System.Text;
using MediaEngine.Storage;

namespace MediaEngine.Api.DevSupport;

/// <summary>Human-readable companion to the full local JSON record. Never embeds source URLs or credentials.</summary>
public static class BaselineReport
{
    private static string Seconds(double? value) => value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "—";

    private static string Cell(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : System.Net.WebUtility.HtmlEncode(value)
            .Replace("|", "&#124;").ReplaceLineEndings(" ").Replace("[", "&#91;").Replace("]", "&#93;");

    private static string Quantile(double[] values, double quantile) =>
        values.Length == 0 ? "—" : Seconds(values[(int)Math.Ceiling(values.Length * quantile) - 1]);

    public sealed record Pending(string Operation, string State, string? Outcome, long Count, string? EarliestRetry);

    public static List<Pending> OutstandingOperations(string configDirectory)
    {
        using var db = BaselineWait.OpenReadOnly(TuvimaDataPathResolver.ResolveDatabasePath(configDirectory, null, null));
        var rows = IngestionSettleQueries.IdentityWaits(db);
        rows.AddRange(MediaOperationRepository.ReadOutstandingCounts(db)
            .Select(p => new Pending(p.Operation, p.State, p.Outcome, p.Count, p.EarliestRetry)));
        return rows;
    }

    public static string ReplayCounts(string run)
    {
        var path = Path.Combine(run, ProviderAnswerStore.ReplayCountsFile);
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        var rows = File.ReadLines(path).Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 3 && parts[2].Length == 64 && parts[2].All(char.IsAsciiHexDigit))
            .GroupBy(parts => (Host: parts[0], Operation: parts[1]))
            .OrderBy(group => group.Key.Host, StringComparer.Ordinal).ThenBy(group => group.Key.Operation, StringComparer.Ordinal);
        var md = new StringBuilder("\n## Replay requests\n\n");
        md.AppendLine("Counts measure requests reaching the offline handler. Repeats include retries. No network sends are implied.\n");
        md.AppendLine("| Host | Operation | Requests | Distinct | Repeats |");
        md.AppendLine("|---|---|---:|---:|---:|");
        foreach (var row in rows)
        {
            var distinct = row.Select(parts => parts[2]).Distinct(StringComparer.Ordinal).Count();
            md.AppendLine($"| {Cell(row.Key.Host)} | {Cell(row.Key.Operation)} | {row.Count()} | {distinct} | {row.Count() - distinct} |");
        }
        return md.ToString();
    }

    public static string Render(BaselineRecord record, int exitCode, bool replay, bool unchanged,
        IReadOnlyList<Pending>? pending = null, bool generated = false, int seeded = 0, string? restart = null)
    {
        var md = new StringBuilder("# Tuvima Library ingestion report\n\n");
        var meta = record.Metadata;
        var ready = record.Timings.StartToReady;
        md.AppendLine($"**{(replay ? "Recorded answers" : "Live providers")} · {Cell(meta.Label)} · exit {exitCode}**");
        md.AppendLine();
        md.AppendLine($"Started {Cell(meta.StartedAt)}. Elapsed {Seconds(record.Timings.TotalSeconds)} seconds. " +
            $"Input inventory unchanged: {(unchanged ? "yes" : "no")}. Replay misses: {meta.ProviderAnswersNotRecorded.Count}.");
        md.AppendLine();
        if (seeded > 0)
        {
            md.AppendLine($"Reused {seeded} unexpired provider responses in a fresh catalogue.\n");
        }

        if (restart is not null)
        {
            md.AppendLine(Cell(restart) + "\n");
        }

        md.AppendLine($"Registered {record.Items.Count} catalogue files and {record.ViewItems.Count} View files. " +
            $"{ready.Count} catalogue files have a stored Ready timestamp from this run. " +
            $"Held files: {meta.HeldKinds.Sum(k => k.Files.Count)}. Unattached reviews: {record.UnattachedReview.Count}.");
        md.AppendLine();
        md.AppendLine("Ready times are seconds since run start, using nearest-rank percentiles for files with a Ready mark only. " +
            "A dash indicates no measurement. Coverage does not establish a correct match. Artwork counts require a stored content hash.");
        md.AppendLine();
        md.AppendLine("| Kind | Files | Ready | Median s | P95 s | Last s | QID | Artwork | People | Text tracks | Pending review |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var group in record.Items.GroupBy(i => i.MediaType).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var times = group.Where(i => ready.ContainsKey(i.Path)).Select(i => ready[i.Path]).Order().ToArray();
            md.AppendLine($"| {Cell(group.Key)} | {group.Count()} | {times.Length} | {Quantile(times, .5)} | {Quantile(times, .95)} | {Quantile(times, 1)} | " +
                $"{group.Count(i => Qid(i) is not null)} | {group.Count(i => i.Artwork.Values.Any(a => !string.IsNullOrEmpty(a.ContentHash)))} | " +
                $"{group.Count(i => i.People.Count != 0)} | {group.Count(i => i.TextTracks.Count != 0)} | {group.Count(i => i.Review.Any(r => r.Status == "Pending"))} |");
        }

        md.AppendLine("\n## Identity, picture and credit checks\n");
        md.AppendLine("Counts are files with a value. Recording links come from another part of the same recording. A linked contributor has a person QID. A portrait counts a saved local headshot reference for at least one credited person.\n");
        md.AppendLine("| Kind | Job QID | Inherited recording | Primary | Background | Logo | Episode still | Linked contributor | Portrait |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var group in record.Items.GroupBy(i => i.MediaType).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            int Pictures(string role) => group.Count(i => i.Artwork.Any(a =>
                a.Key.EndsWith("/" + role, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(a.Value.ContentHash)));
            md.AppendLine($"| {Cell(group.Key)} | {group.Count(i => i.Identity.ResolvedQid is not null)} | " +
                $"{group.Count(i => i.Identity.RecordingQid is not null)} | {Pictures("Primary")} | {Pictures("Background")} | " +
                $"{Pictures("Logo")} | {group.Count(i => i.Values.TryGetValue("work", out var work)
                    && work.Scalars.TryGetValue("episode_still", out var still) && !string.IsNullOrWhiteSpace(still.Value))} | " +
                $"{group.Count(i => i.People.Any(p => p.Qid is not null))} | {group.Count(i => i.People.Any(p => p.HasPortrait))} |");
        }

        if (generated)
        {
            md.AppendLine("\nSynthetic MP4s have no frames. Playback preview generation was disabled in this run's configuration.");
        }

        if (pending is not null)
        {
            md.AppendLine($"\n## Outstanding work ({pending.Sum(p => p.Count)})\n");
            if (pending.Count != 0)
            {
                md.AppendLine("| Operation | State | Outcome | Count | Earliest retry |");
                md.AppendLine("|---|---|---|---:|---|");
                foreach (var row in pending)
                {
                    md.AppendLine($"| {Cell(row.Operation)} | {Cell(row.State)} | {Cell(row.Outcome)} | {row.Count} | {Cell(row.EarliestRetry)} |");
                }
            }
        }

        md.AppendLine("\n## Provider activity\n");
        md.AppendLine("Recorded HTTP sends by host and claims by source measure different things. Replay uses recorded responses.");
        md.AppendLine("\n| Metric | Source | Count |\n|---|---|---:|");
        foreach (var pair in meta.HttpHosts)
        {
            md.AppendLine($"| HTTP | {Cell(pair.Key)} | {pair.Value} |");
        }
        foreach (var pair in meta.ProviderClaims)
        {
            md.AppendLine($"| Claims | {Cell(pair.Key)} | {pair.Value} |");
        }
        md.AppendLine("\n## Catalogue files\n");
        md.AppendLine("| Relative file | Title | Last job state | Ready s | QID | Parent or group | Stored art | Credits | Text tracks | Review |");
        md.AppendLine("|---|---|---|---:|---|---|---|---:|---|---|");
        foreach (var item in record.Items.OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            var art = item.Artwork.Where(p => !string.IsNullOrEmpty(p.Value.ContentHash)).Select(p => p.Key + " " + p.Value.Provider);
            var reviews = item.Review.Select(r => r.Status + " " + r.Trigger).Distinct();
            var tracks = item.TextTracks.Select(t => t.Kind + " " + t.Language);
            md.AppendLine($"| {Cell(item.Path)} | {Cell(item.Identity.Title ?? item.Work.Title)} | {Cell(item.Identity.JobState)} | " +
                $"{(ready.TryGetValue(item.Path, out var elapsed) ? Seconds(elapsed) : "—")} | {Cell(Qid(item))} | " +
                $"{Cell(item.ParentWork?.Title ?? item.Groups.FirstOrDefault()?.Name)} | {Cell(string.Join(", ", art))} | " +
                $"{item.People.Count} | {Cell(string.Join(", ", tracks))} | {Cell(string.Join(", ", reviews))} |");
        }
        md.AppendLine("\nSee the adjacent baseline-record.json for individual field sources, names, roles, editions, sequences and View results.");
        return md.ToString();
    }

    private static string? Qid(BaselineItem item) =>
        item.Identity.WikidataQid ?? item.Identity.ResolvedQid ?? item.Work.Qid;
}
