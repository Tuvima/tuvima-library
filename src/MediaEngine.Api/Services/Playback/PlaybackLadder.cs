using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Services.Playback;

/// <summary>What the ladder needs to decide one start. Everything comes from stored facts and what the player reported.</summary>
/// <param name="Extension">The file's extension, with or without the dot.</param>
/// <param name="Profile">What this player can play (measured or fixed).</param>
/// <param name="Probe">The stored technical facts of the file; null when ingestion has not inspected it yet.</param>
/// <param name="ForceStreamableCopy">True when the player needs a prepared stream even for a file it could play as it is (an alternate audio track it cannot switch itself).</param>
/// <param name="ForceEncodePicture">True when the connection needs a smaller picture (remote quality cap or bandwidth budget).</param>
/// <param name="EncodeReason">The plain reason that goes with <paramref name="ForceEncodePicture"/>.</param>
/// <param name="MinimumRung">The lightest rung this start may use, when the device has failed a lighter one for this kind of file (playback-path spec D13); null for no limit.</param>
/// <param name="TenBitVideoCodecs">Video codecs the player reported it plays at 10 bits per color; null when the player did not measure it (a fixed list), so nothing is assumed.</param>
/// <param name="StereoOnly">True when the device chose "Stereo only" (playback-path spec D15): surround sound is never copied, so the sound is converted.</param>
/// <param name="StreamableCopyReason">The plain reason that goes with <paramref name="ForceStreamableCopy"/>; null uses the alternate-audio-track wording.</param>
/// <param name="MaxAudioChannels">The most sound channels the player reported it plays; null when it did not report it, so no surround is assumed for a format it has not listed.</param>
/// <param name="ToneMap">Set when the screen cannot show the picture's HDR range (or HDR is turned off): the picture is encoded and its colours converted to SDR (hdr-and-surround spec D2).</param>
public sealed record PlaybackLadderInput(
    string Extension,
    PlaybackProfileDto Profile,
    MediaProbeResult? Probe,
    bool ForceStreamableCopy = false,
    bool ForceEncodePicture = false,
    string? EncodeReason = null,
    string? MinimumRung = null,
    IReadOnlyList<string>? TenBitVideoCodecs = null,
    bool StereoOnly = false,
    string? StreamableCopyReason = null,
    int? MaxAudioChannels = null,
    HdrToneMapNeed? ToneMap = null);

/// <summary>
/// How sound that is not copied is converted (hdr-and-surround spec D3). Surround is never downmixed when the player can play it: the sound goes to the best
/// format the player accepts (Dolby Digital Plus, then Dolby Digital) with its channels kept, and only a player with neither gets AAC, in surround when it
/// reported it plays that many channels and in stereo otherwise.
/// </summary>
/// <param name="Codec">The FFmpeg encoder name: "eac3", "ac3" or "aac".</param>
/// <param name="MaxChannels">The most channels the converted sound keeps; a source with more is mixed down to this, a source with fewer keeps its own.</param>
public sealed record AudioConversion(string Codec, int MaxChannels)
{
    /// <summary>The most channels Dolby Digital and Dolby Digital Plus carry here (5.1).</summary>
    public const int SurroundChannels = 6;

    /// <summary>The conversion every sound track used before surround was kept: AAC in stereo.</summary>
    public static AudioConversion StereoAac { get; } = new("aac", 2);

    /// <summary>True when the converted sound keeps more than two channels.</summary>
    public bool KeepsSurround => MaxChannels > 2;

    /// <summary>The plain name of the converted sound, for the reason text ("Dolby Digital Plus 5.1").</summary>
    public string Label => Codec switch
    {
        "eac3" => "Dolby Digital Plus 5.1",
        "ac3" => "Dolby Digital 5.1",
        _ => MaxChannels > 2 ? "AAC 5.1" : "AAC stereo",
    };

    /// <summary>
    /// The best conversion for a player. Stereo only (or a source with no more than two channels) is AAC stereo; otherwise the first of Dolby Digital Plus
    /// and Dolby Digital the player accepts; otherwise AAC, in surround only when the player reported six or more channels.
    /// </summary>
    public static AudioConversion Choose(PlaybackProfileDto profile, int? sourceChannels, int? deviceMaxChannels, bool stereoOnly)
    {
        if (stereoOnly || sourceChannels is <= 2)
        {
            return StereoAac;
        }

        var accepted = profile.SupportedAudioCodecs.Select(PlaybackCapabilitiesService.NormalizeCodecName).ToArray();
        if (accepted.Contains("eac3", StringComparer.OrdinalIgnoreCase))
        {
            return new AudioConversion("eac3", SurroundChannels);
        }

        if (accepted.Contains("ac3", StringComparer.OrdinalIgnoreCase))
        {
            return new AudioConversion("ac3", SurroundChannels);
        }

        return deviceMaxChannels is >= SurroundChannels ? new AudioConversion("aac", SurroundChannels) : StereoAac;
    }

    /// <summary>How many channels the first sound track of the file has, or for track <paramref name="index"/> when the file's facts name it; null when unknown.</summary>
    public static int? SourceChannels(MediaProbeResult probe, int index)
    {
        var stream = probe.AudioStreams.FirstOrDefault(candidate => candidate.Index == index);
        return stream?.Channels is > 0 ? stream.Channels : index == 0 && probe.Channels is > 0 ? probe.Channels : null;
    }

    /// <summary>The conversion for one track: this one, or AAC stereo when the track itself has no more than two channels.</summary>
    public AudioConversion ForTrack(int? sourceChannels) => sourceChannels is <= 2 ? StereoAac : this;

    /// <summary>The FFmpeg arguments that convert one sound track; a track with more channels than <see cref="MaxChannels"/> is mixed down to it.</summary>
    public string[] Arguments(int? sourceChannels)
    {
        var channels = MaxChannels <= 2 ? 2 : Math.Min(sourceChannels is > 0 ? sourceChannels.Value : MaxChannels, MaxChannels);
        // A track of unknown width is left to FFmpeg unless the conversion is stereo, so surround is never squeezed by a guess.
        var bitrate = Codec switch
        {
            "eac3" => channels > 2 ? 768 : 224,
            "ac3" => channels > 2 ? 640 : 192,
            _ => channels > 2 ? 384 : 160,
        };
        return sourceChannels is null && MaxChannels > 2
            ? ["-c:a", Codec, "-b:a", $"{bitrate}k"]
            : ["-c:a", Codec, "-b:a", $"{bitrate}k", "-ac", channels.ToString(System.Globalization.CultureInfo.InvariantCulture)];
    }
}

/// <summary>The ladder's answer for one start (playback-path spec D1 to D3).</summary>
/// <param name="Rung">One of <see cref="PlaybackRungs"/>.</param>
/// <param name="Reason">The plain reason, without the trailing copy/convert summary.</param>
/// <param name="CopyVideo">True when the picture is copied, never re-encoded.</param>
/// <param name="Code">A short fixed word for why, safe to write to the Engine log (the reason text carries file and player names).</param>
/// <param name="CopyAudioCodecs">Audio codecs the prepared stream keeps as they are; any other audio track is converted as <paramref name="AudioConversionPlan"/> says.</param>
/// <param name="AudioConversionPlan">How sound that is not kept is converted; null is AAC stereo.</param>
/// <param name="ToneMap">Set when the picture's HDR colours are converted to SDR for this start; null when they are not.</param>
public sealed record PlaybackDecision(
    string Rung,
    string Reason,
    bool CopyVideo,
    IReadOnlyList<string> CopyAudioCodecs,
    string Code = "player-needs-stream",
    AudioConversion? AudioConversionPlan = null,
    HdrToneMapNeed? ToneMap = null)
{
    /// <summary>How sound that is not copied is converted.</summary>
    public AudioConversion Conversion => AudioConversionPlan ?? AudioConversion.StereoAac;

    /// <summary>What happens to the picture and sound, for the log line and the reason text.</summary>
    public string Summary => Rung switch
    {
        PlaybackRungs.Direct => "played as it is",
        PlaybackRungs.Repackage => "video copied, audio copied",
        PlaybackRungs.ConvertSound => $"video copied, audio converted{ConversionTarget}",
        _ => $"video encoded{(ToneMap is null ? string.Empty : ", colours converted")}, audio converted{ConversionTarget}",
    };

    // Stereo AAC stays unnamed; surround is named so the label shows what the player gets ("audio converted to Dolby Digital Plus 5.1").
    private string ConversionTarget => Conversion.KeepsSurround ? $" to {Conversion.Label}" : string.Empty;

    /// <summary>The full reason shown in the log, the manifest and Playing now.</summary>
    public string FullReason => Rung == PlaybackRungs.Direct ? Reason : $"{Reason}; {Summary}";
}

/// <summary>
/// The decision ladder. The Engine alone decides how a title starts, and the first rung that works wins:
/// direct play, repackage (copy), convert the sound only, encode the picture. A rung is never skipped to "play it safe".
/// </summary>
public static class PlaybackLadder
{
    /// <summary>Audio the HLS segments (MPEG-TS) can carry without conversion.</summary>
    private static readonly string[] TransportAudio = ["aac", "mp3", "ac3", "eac3"];

    /// <summary>Lightest first: direct play, repackage, convert the sound, encode the picture.</summary>
    public static int Rank(string? rung) => rung switch
    {
        PlaybackRungs.Direct => 0,
        PlaybackRungs.Repackage => 1,
        PlaybackRungs.ConvertSound => 2,
        PlaybackRungs.EncodePicture => 3,
        _ => 0,
    };

    /// <summary>The rung after <paramref name="failedRung"/>; the heaviest rung stays itself.</summary>
    public static string NextRung(string failedRung) => Rank(failedRung) switch
    {
        0 => PlaybackRungs.Repackage,
        1 => PlaybackRungs.ConvertSound,
        _ => PlaybackRungs.EncodePicture,
    };

    public static PlaybackDecision Decide(PlaybackLadderInput input)
    {
        var decision = ApplyStereoOnly(input, ApplyToneMap(input, DecideCore(input)));
        return decision with { AudioConversionPlan = AudioConversion.Choose(input.Profile, input.Probe?.Channels, input.MaxAudioChannels, input.StereoOnly) };
    }

    /// <summary>
    /// A screen that cannot show the picture's HDR range gets the picture encoded with its colours converted to SDR, never copied or played as it is. A start that
    /// already encodes the picture for another reason keeps that reason and is marked as converting the colours too.
    /// </summary>
    private static PlaybackDecision ApplyToneMap(PlaybackLadderInput input, PlaybackDecision decision)
    {
        if (input.ToneMap is not { } need)
        {
            return decision;
        }

        return decision.Rung == PlaybackRungs.EncodePicture
            ? decision with { ToneMap = need }
            : new PlaybackDecision(PlaybackRungs.EncodePicture, need.Reason(input.Profile.DisplayName), CopyVideo: false, CopyAudioFor(input.Profile), "tone-map-hdr", ToneMap: need);
    }

    /// <summary>
    /// "Stereo only" never copies surround: a start that would have kept multi-channel sound as it is converts the sound instead (or
    /// encodes the picture when it could not be copied either). Stereo sound is left alone.
    /// </summary>
    private static PlaybackDecision ApplyStereoOnly(PlaybackLadderInput input, PlaybackDecision decision)
    {
        if (!input.StereoOnly || input.Probe is null || input.Probe.Channels is <= 2)
        {
            return decision;
        }

        const string why = "Stereo only is on for this device";
        if (decision.Rung is PlaybackRungs.ConvertSound or PlaybackRungs.EncodePicture)
        {
            // The sound is already converted here, or the picture is encoded; no sound is copied either way.
            return decision with { CopyAudioCodecs = [] };
        }

        var video = PlaybackCapabilitiesService.NormalizeCodecName(input.Probe.VideoCodec);
        var tenBit = input.Probe.PixelFormat?.Contains("10", StringComparison.Ordinal) == true;
        return CanCopyPicture(video, tenBit, input.Profile, input.TenBitVideoCodecs)
            ? new PlaybackDecision(PlaybackRungs.ConvertSound, why, CopyVideo: true, [])
            : new PlaybackDecision(PlaybackRungs.EncodePicture, why, CopyVideo: false, []);
    }

    private static PlaybackDecision DecideCore(PlaybackLadderInput input)
    {
        var decision = DecideFirstRung(input);
        if (input.MinimumRung is null || Rank(decision.Rung) >= Rank(input.MinimumRung))
        {
            return decision;
        }

        // The device failed a lighter rung for this kind of file, so start at the next one it can still use.
        var profile = input.Profile;
        var player = profile.DisplayName;
        var video = PlaybackCapabilitiesService.NormalizeCodecName(input.Probe?.VideoCodec);
        var tenBit = input.Probe?.PixelFormat?.Contains("10", StringComparison.Ordinal) == true;
        var copyAudio = CopyAudioFor(profile);
        var learned = $"Last time this kind of file would not play {(decision.Rung == PlaybackRungs.Direct ? "as it is" : "from a copied stream")} on {player}";
        var copyable = decision.Rung != PlaybackRungs.EncodePicture && CanCopyPicture(video, tenBit, profile, input.TenBitVideoCodecs);
        return copyable && input.MinimumRung != PlaybackRungs.EncodePicture
            ? new PlaybackDecision(input.MinimumRung, learned, CopyVideo: true, copyAudio)
            : new PlaybackDecision(PlaybackRungs.EncodePicture, learned, CopyVideo: false, copyAudio);
    }

    private static string[] CopyAudioFor(PlaybackProfileDto profile) => profile.SupportedAudioCodecs
        .Select(PlaybackCapabilitiesService.NormalizeCodecName)
        .Where(codec => TransportAudio.Contains(codec, StringComparer.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>
    /// A picture can be copied into a stream when a streamable copy can carry the codec and the player plays it. 10-bit H.264 is not played
    /// by browsers or most TVs unless the player measured that it does.
    /// </summary>
    private static bool CanCopyPicture(string video, bool tenBit, PlaybackProfileDto profile, IReadOnlyList<string>? tenBitCodecs)
    {
        if (video is not ("h264" or "hevc"))
        {
            return false;
        }

        if (video == "hevc" && !profile.SupportedVideoCodecs.Contains("hevc", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!tenBit)
        {
            return true;
        }

        return tenBitCodecs is not null
            ? tenBitCodecs.Contains(video, StringComparer.OrdinalIgnoreCase)
            : video == "hevc";
    }

    private static PlaybackDecision DecideFirstRung(PlaybackLadderInput input)
    {
        var profile = input.Profile;
        var container = input.Extension.TrimStart('.').ToLowerInvariant();
        var video = PlaybackCapabilitiesService.NormalizeCodecName(input.Probe?.VideoCodec);
        var audio = PlaybackCapabilitiesService.NormalizeCodecName(input.Probe?.AudioCodec);
        var height = input.Probe?.Height;
        var player = profile.DisplayName;

        var copyAudio = CopyAudioFor(profile);
        var tenBit = input.Probe?.PixelFormat?.Contains("10", StringComparison.Ordinal) == true;

        var containerOk = profile.SupportedContainers.Contains(container, StringComparer.OrdinalIgnoreCase);
        var videoListed = video.Length == 0 || profile.SupportedVideoCodecs.Count == 0
            || profile.SupportedVideoCodecs.Contains(video, StringComparer.OrdinalIgnoreCase);
        var sizeOk = !(profile.MaxHeight.HasValue && height > profile.MaxHeight.Value);

        // A player that measured itself says which codecs it plays at 10 bits; a codec it did not list there is not played as it is.
        // A player that did not measure is never sent 10-bit H.264 as it is: televisions and phones show no picture for it (issue 1504).
        var tenBitOk = !tenBit || video.Length == 0
            || (input.TenBitVideoCodecs?.Contains(video, StringComparer.OrdinalIgnoreCase) ?? video != "h264");
        var pictureOk = videoListed && sizeOk && tenBitOk;
        var audioOk = audio.Length == 0 || profile.SupportedAudioCodecs.Count == 0
            || profile.SupportedAudioCodecs.Contains(audio, StringComparer.OrdinalIgnoreCase);

        if (input.ForceEncodePicture)
        {
            return new PlaybackDecision(
                PlaybackRungs.EncodePicture,
                input.EncodeReason ?? "The connection needs a smaller picture",
                CopyVideo: false,
                copyAudio);
        }

        // HEVC in an MP4 that carries the "hev1" label shows sound with no picture in Apple players, which only accept "hvc1" (issue 1507).
        // A repackage writes the label they accept, so such a file is never sent as it is. Files not inspected for the label are unaffected.
        var labelOk = !(video == "hevc" && container is "mp4" or "m4v" or "mov"
            && string.Equals(input.Probe?.VideoCodecTag, "hev1", StringComparison.OrdinalIgnoreCase));

        if (containerOk && pictureOk && audioOk && labelOk && !input.ForceStreamableCopy)
        {
            return new PlaybackDecision(PlaybackRungs.Direct, "The file already plays in this player", CopyVideo: false, [], "plays-as-it-is");
        }

        // The picture can be copied into a stream when this player accepts the codec and size, and the codec is one a
        // streamable copy can carry. 10-bit H.264 is not played by browsers or most TVs, so it is encoded instead.
        var copyablePicture = pictureOk && CanCopyPicture(video, tenBit, profile, input.TenBitVideoCodecs);
        if (copyablePicture)
        {
            var audioKept = audio.Length == 0 || (audioOk && TransportAudio.Contains(audio, StringComparer.OrdinalIgnoreCase));
            if (audioKept)
            {
                var why = input.ForceStreamableCopy && containerOk
                    ? input.StreamableCopyReason ?? "An alternate audio track needs a streamable copy"
                    : containerOk && !labelOk
                        ? "The picture's HEVC label (hev1) is not accepted by every player"
                        : $"{container.ToUpperInvariant()} is not a {player} container";
                return new PlaybackDecision(PlaybackRungs.Repackage, why, CopyVideo: true, copyAudio,
                    input.ForceStreamableCopy && containerOk ? "alternate-audio-track" : containerOk && !labelOk ? "picture-label" : "container-not-supported");
            }

            return new PlaybackDecision(
                PlaybackRungs.ConvertSound,
                $"{audio.ToUpperInvariant()} sound cannot be played in {player}",
                CopyVideo: true,
                copyAudio);
        }

        var cause = !videoListed
            ? $"{player} does not play {(video.Length == 0 ? "this" : video.ToUpperInvariant())} video"
            : !sizeOk
                ? $"{player} is limited to {profile.MaxHeight}p"
                : tenBit
                    ? $"{player} cannot play 10-bit {video.ToUpperInvariant()} video"
                    : $"{video.ToUpperInvariant()} video cannot be copied into a stream";
        return new PlaybackDecision(PlaybackRungs.EncodePicture, cause, CopyVideo: false, copyAudio, !videoListed ? "picture-codec-not-supported" : !sizeOk ? "picture-too-large" : tenBit ? "ten-bit-picture" : "picture-cannot-be-copied");
    }
}
