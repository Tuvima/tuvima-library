using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Playback;

/// <summary>The keys of the film copy profiles (mobile versions spec D4, D14). Old keys still arriving from a client map to <see cref="Mobile"/>.</summary>
public static class EncodeProfiles
{
    /// <summary>The one small copy of a film: 480p, about 0.36 GB an hour.</summary>
    public const string Mobile = "mobile";

    /// <summary>The larger extra copy of a film: 1080p, about 2.5 GB an hour.</summary>
    public const string High = "high";

    /// <summary>The trimmed, lower-cased key; the two retired film keys (<c>mobile-small</c>, <c>mobile-standard</c>) become <see cref="Mobile"/>. This is the only place old keys are mapped.</summary>
    public static string Normalize(string? key)
    {
        var trimmed = (key ?? string.Empty).Trim().ToLowerInvariant();
        return trimmed is "mobile-small" or "mobile-standard" ? Mobile : trimmed;
    }
}

/// <summary>The languages that decide what a copy keeps: the profile's own choice and the film's original language. Either may be unknown.</summary>
public sealed record EncodeLanguages(string? Preferred, string? Original);

/// <summary>One text subtitle stream written beside the copy as a small WebVTT file. <see cref="Language"/> is the short tag used in the file name.</summary>
public sealed record EncodeSideSubtitle(int StreamIndex, string Language);

/// <summary>
/// What a film copy keeps from the original: the one audio track (its position among the audio streams, ffmpeg's <c>0:a:N</c>), the text
/// subtitles saved as side files, and, rarely, the picture subtitle burned into the picture (its absolute stream index).
/// </summary>
public sealed record EncodeTrackPlan(int? AudioIndex, IReadOnlyList<EncodeSideSubtitle> SideSubtitles, int? BurnedSubtitleStreamIndex);

/// <summary>
/// Chooses the tracks a film copy keeps (mobile versions spec D6): one audio track (the profile's language, else the film's original
/// language, else the first that is not a commentary or an audio description), text subtitles for those two languages as side files, and no
/// picture subtitles unless the film is foreign to the profile and has no text subtitle in its language.
/// </summary>
public static class EncodeTrackSelector
{
    /// <summary>The audio track to keep; null when the file has no audio.</summary>
    public static MediaProbeAudioStream? ChooseAudio(IReadOnlyList<MediaProbeAudioStream> audio, EncodeLanguages languages)
    {
        if (audio.Count == 0)
        {
            return null;
        }

        // Commentary and audio description are skipped whenever an ordinary track exists.
        var ordinary = audio.Where(stream => !IsCommentaryOrDescription(stream)).ToList();
        var candidates = ordinary.Count > 0 ? ordinary : audio.ToList();

        foreach (var wanted in WantedLanguages(languages))
        {
            var matches = candidates.Where(stream => LanguageKey(stream.Language) == wanted).ToList();
            if (matches.Count > 0)
            {
                return matches.FirstOrDefault(stream => stream.IsDefault) ?? matches[0];
            }
        }

        return candidates[0];
    }

    /// <summary>What the copy keeps of this file's audio and subtitles.</summary>
    public static EncodeTrackPlan Plan(MediaProbeResult? probe, EncodeLanguages languages)
    {
        if (probe is null)
        {
            return new EncodeTrackPlan(null, [], null);
        }

        var audio = ChooseAudio(probe.AudioStreams, languages);
        var sideFiles = new List<EncodeSideSubtitle>();
        var keptLanguages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var wanted in WantedLanguages(languages))
        {
            var text = BestSubtitle(probe.SubtitleStreams, wanted, picture: false);
            if (text is not null && keptLanguages.Add(wanted))
            {
                sideFiles.Add(new EncodeSideSubtitle(text.StreamIndex, FileTag(text.Language)));
            }
        }

        // A picture subtitle is only burned in when the film's one spoken language is foreign to the profile and the profile's language has no text subtitle.
        int? burned = null;
        var preferred = LanguageKey(languages.Preferred);
        var spoken = LanguageKey(audio?.Language);
        if (preferred is not null && spoken is not null && spoken != preferred && !keptLanguages.Contains(preferred))
        {
            burned = BestSubtitle(probe.SubtitleStreams, preferred, picture: true)?.StreamIndex;
        }

        return new EncodeTrackPlan(audio?.Index, sideFiles, burned);
    }

    // The profile's language first, then the film's original language.
    private static IReadOnlyList<string> WantedLanguages(EncodeLanguages languages) =>
        new[] { LanguageKey(languages.Preferred), LanguageKey(languages.Original) }
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

    // A full (not forced-only) track, preferring one without hearing-impaired cues.
    private static EmbeddedSubtitleStream? BestSubtitle(IReadOnlyList<EmbeddedSubtitleStream> streams, string language, bool picture) =>
        streams
            .Where(stream => !stream.IsForced && (picture ? stream.IsPicture : stream.IsText) && LanguageKey(stream.Language) == language)
            .OrderBy(stream => stream.IsHearingImpaired)
            .FirstOrDefault();

    // "eng", "en", "en-US" and "English" are one language; null for unknown or undetermined.
    internal static string? LanguageKey(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        return LanguageCodeNormalizer.ToIso6391(language);
    }

    // Flagged by the file, or named so in its title.
    private static bool IsCommentaryOrDescription(MediaProbeAudioStream stream) =>
        stream.IsCommentary
        || stream.IsDescriptive
        || stream.Title?.Contains("commentary", StringComparison.OrdinalIgnoreCase) == true
        || stream.Title?.Contains("audio description", StringComparison.OrdinalIgnoreCase) == true
        || stream.Title?.Contains("descriptive", StringComparison.OrdinalIgnoreCase) == true
        || stream.Title?.Contains("described", StringComparison.OrdinalIgnoreCase) == true;

    // The tag in the side file's name ("eng" in "Title (2020) - Mobile.eng.vtt"): letters and digits only.
    private static string FileTag(string language)
    {
        var tag = new string(language.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return tag.Length == 0 ? "und" : tag;
    }
}
