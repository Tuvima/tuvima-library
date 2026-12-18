using System.Text.RegularExpressions;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Enrichment;

public sealed partial class ConnectedTasks : IConnectedFiling
{
    // Two fixed halves of one six-second file budget. Neither task can borrow the other's time.
    private static CancellationTokenSource Deadline(CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        return limit;
    }

    public async Task<CleanedSearchQuery?> TitleAsync(string library, string stem, CancellationToken ct)
    {
        var binding = store.TaskRoute("SmartLabeling");
        if (binding.Setting.Library != library || !Clean(stem, 180) || Regex.IsMatch(stem, @"[@:\[\]{}]|\d{6,}|(?i)\b(private|password|secret)\b"))
        {
            return null;
        }

        var episode = Regex.Match(stem, @"(?i)\bS(\d{1,2})E(\d{1,3})\b");
        var text = Regex.Replace(stem, @"(?i)\b(480p|720p|1080p|2160p|4k|bluray|web[-.]?dl|x26[45]|hevc|aac|S\d{1,2}E\d{1,3})\b", " ");
        text = Regex.Replace(text, @"[._\s]+", " ").Trim();
        if (text == stem || text.Length < 3)
        {
            return null;
        }

        using var deadline = Deadline(ct);
        try
        {
            var result = await AskAsync(binding, new { words = text }, library + stem, library, null, deadline.Token);
            if (result is not { } answer)
            {
                return null;
            }

            var title = answer.Value.GetProperty("title").GetString()!.Trim();
            if (title.Length < 2 || !text.Contains(title, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new CleanedSearchQuery
            {
                Title = title,
                Confidence = 0.6,
                Season = episode.Success ? int.Parse(episode.Groups[1].Value) : null,
                Episode = episode.Success ? int.Parse(episode.Groups[2].Value) : null
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public async Task<MediaTypeCandidate?> TypeAsync(string library, string? container, double? duration, int? bitrate, bool chapters, CancellationToken ct)
    {
        var binding = store.TaskRoute("TypeLogic");
        if (binding.Setting.Library != library)
        {
            return null;
        }

        var format = container?.ToLowerInvariant();
        if (format is not ("mp3" or "m4b" or "m4a" or "flac" or "mp4" or "mkv" or "epub" or "pdf" or "ogg" or "avi"))
        {
            format = null;
        }

        if (format == null && duration == null && bitrate == null && !chapters)
        {
            return null;
        }

        using var deadline = Deadline(ct);
        try
        {
            var answer = await AskAsync(binding, new { format, duration, bitrate, chapters }, library, library, null, deadline.Token);
            if (answer is not { } result)
            {
                return null;
            }

            var type = result.Value.GetProperty("mediaType").GetString();
            if (type is not ("Movies" or "TV" or "Music" or "Audiobooks" or "Books" or "Comics"))
            {
                return null;
            }

            return new MediaTypeCandidate { Type = Enum.Parse<MediaType>(type), Confidence = 0.4, Reason = "AI suggestion for review" };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
}
