using System.Text.RegularExpressions;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Playback;

/// <summary>Only the active player can use the scoped labels. Never copy them into the shared queue.</summary>
public sealed record ReadingChapterDisplay(Guid Profile, Guid Audio, IReadOnlyList<ReadingChapterLabelDto> Labels)
{
    private static readonly Regex Placeholder = new(@"^(?:(?:track|chapter)\s*#?\s*)?[0-9]+$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public string? Label(Guid? profile, Guid? audio, PlaybackChapterDto? chapter)
    {
        if (profile != Profile || audio != Audio || chapter?.TitleSource == PlaybackChapterTitleSources.Override)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(chapter?.Title) && chapter.Title != "Full audiobook"
            && !Placeholder.IsMatch(chapter.Title.Trim()))
        {
            return null;
        }

        var id = chapter?.AssetId ?? Audio;
        var start = (long)((chapter?.StartSeconds ?? 0) * 1000);
        return Labels.FirstOrDefault(c => c.AudioId == id && c.StartMs == start)?.Title;
    }

    public string? At(Guid? profile, ListenQueueItem? item, double seconds)
    {
        if (item == null)
        {
            return null;
        }

        var current = item.Chapters.LastOrDefault(c => (c.AssetId == null || c.AssetId == item.AssetId)
            && c.StartSeconds <= seconds && (c.EndSeconds == null || seconds < c.EndSeconds));
        return current == null && item.Chapters.Count > 0 ? null : Label(profile, item.AssetId, current);
    }
}
