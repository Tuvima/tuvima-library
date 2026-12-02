using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

/// <summary>
/// Two pure facts about a file's streams that the playback capabilities, the conversion ladder and the adaptive streaming service all
/// need: the one name a codec goes by, and the subtitle tracks a file carries. They sat on the web-bound capabilities service and were
/// moved here unchanged so the streaming and conversion code can live in this module (health pass WP26).
/// </summary>
public static class PlaybackStreamFacts
{
    /// <summary>One entry per subtitle stream of the file, in the file's order: its name, forced and hearing-impaired flags, and where a text track is read from.</summary>
    internal static IReadOnlyList<PlaybackSubtitleTrackDto> BuildEmbeddedSubtitleTracks(Guid assetId, IReadOnlyList<EmbeddedSubtitleStream> streams) =>
        streams.OrderBy(stream => stream.StreamIndex).Select((stream, index) =>
        {
            var named = !string.IsNullOrWhiteSpace(stream.Title);
            var sdh = stream.IsHearingImpaired
                || named && (stream.Title!.Contains("SDH", StringComparison.OrdinalIgnoreCase) || stream.Title.Contains("hearing", StringComparison.OrdinalIgnoreCase));
            return new PlaybackSubtitleTrackDto
            {
                Index = index,
                Language = stream.Language,
                Codec = stream.Codec,
                Title = named ? stream.Title!.Trim() : null,
                DisplayName = named ? stream.Title!.Trim() : string.Equals(stream.Language, "und", StringComparison.OrdinalIgnoreCase) ? "Subtitles" : $"Subtitles ({stream.Language.ToUpperInvariant()})",
                IsDefault = false,
                IsForced = stream.IsForced,
                IsHearingImpaired = sdh,
                IsPicture = stream.IsPicture,
                IsEmbedded = true,
                StreamIndex = stream.StreamIndex,
                DeliveryUrl = stream.IsText ? $"/stream/{assetId}/subtitles/embedded/{stream.StreamIndex}" : null,
            };
        }).ToList();

    internal static string NormalizeCodecName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim().ToLowerInvariant().Replace("_", string.Empty).Replace("-", string.Empty);
        return normalized switch
        {
            "avc" or "mpeg4avc" or "h264" => "h264",
            "hevc" or "h265" => "hevc",
            "aaclc" or "aac" => "aac",
            "mpeg1audiolayer3" or "mp3" => "mp3",
            "pcm" or "pcms16le" => "pcm_s16le",
            "vorbis" => "vorbis",
            "opus" => "opus",
            "flac" => "flac",
            "vp8" => "vp8",
            "vp9" => "vp9",
            "av1" => "av1",
            _ => value.Trim().ToLowerInvariant(),
        };
    }
}
