using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What a finished copy holds, in the words the editor shows.</summary>
public sealed record MobileVersionContents(string Picture, string Audio, string Subtitles, string? AudioLanguage);

/// <summary>
/// Checks and describes copies that live beside a film (spec D15, A8). A copy belongs to its film when it is as long as the film, give or take
/// a few seconds; one that is not is remade rather than trusted.
/// </summary>
public static class MobileVersionCopyCheck
{
    /// <summary>How far a copy's running time may differ from the film's and still count as that film.</summary>
    public static readonly TimeSpan DurationTolerance = TimeSpan.FromSeconds(3);

    /// <summary>True when the copy is as long as the film within <see cref="DurationTolerance"/>. A film or copy with no known length never matches.</summary>
    public static bool Matches(TimeSpan filmDuration, TimeSpan copyDuration) =>
        filmDuration > TimeSpan.Zero && copyDuration > TimeSpan.Zero && (filmDuration - copyDuration).Duration() <= DurationTolerance;

    /// <summary>What a copy made from <paramref name="source"/> holds: the picture size, the one stereo audio track and the subtitles kept as side files.</summary>
    public static MobileVersionContents Describe(VersionLabel label, MediaProbeResult? source, EncodeLanguages languages)
    {
        var plan = EncodeTrackSelector.Plan(source, languages);
        var audio = source is null ? null : EncodeTrackSelector.ChooseAudio(source.AudioStreams, languages);
        var height = label == VersionLabel.High ? 1080 : 480;
        var subtitles = plan.SideSubtitles.Count > 0
            ? string.Join(", ", plan.SideSubtitles.Select(subtitle => subtitle.Language))
            : plan.BurnedSubtitleStreamIndex is not null ? "Burned into the picture" : "None";
        return new MobileVersionContents(
            $"{height}p H.264",
            audio is null ? "No sound" : string.IsNullOrWhiteSpace(audio.Language) ? "Stereo" : $"{audio.Language}, stereo",
            subtitles,
            string.IsNullOrWhiteSpace(audio?.Language) ? null : audio.Language);
    }

    /// <summary>What an existing copy holds, read from the copy itself (used when a copy found beside a film is attached rather than made).</summary>
    public static MobileVersionContents DescribeExisting(VersionLabel label, MediaProbeResult copy)
    {
        var audio = copy.AudioStreams.FirstOrDefault();
        var language = string.IsNullOrWhiteSpace(audio?.Language) ? null : audio.Language;
        var height = copy.Height > 0 ? copy.Height : label == VersionLabel.High ? 1080 : 480;
        return new MobileVersionContents(
            $"{height}p {(string.IsNullOrWhiteSpace(copy.VideoCodec) ? "H.264" : copy.VideoCodec!.ToUpperInvariant())}",
            audio is null ? "No sound" : language is null ? "Stereo" : $"{language}, stereo",
            "Unknown",
            language);
    }
}
