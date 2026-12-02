using System.Security.Cryptography;
using System.Text;

namespace MediaEngine.Application.Playback;

/// <summary>
/// One picture of a film's multi-version stream (mobile-versions-of-films D18): the original, High or Mobile, cut into the stream as it is (never
/// re-encoded). Every version is made with a keyframe every two seconds, so the pieces of every picture start at the same moments and a player can
/// move between them without a restart.
/// </summary>
/// <param name="Name">"Original", "High" or "Mobile".</param>
/// <param name="Label">The version's stored label ("high" or "mobile"); null for the original.</param>
/// <param name="Path">The file this picture is cut from.</param>
/// <param name="HeightPx">The picture's height.</param>
/// <param name="BitrateKbps">The picture's bitrate, announced in the stream list so the player knows what each step costs.</param>
/// <param name="SizeBytes">The file's size, part of the stream's identity so a remade copy never reuses an old stream.</param>
public sealed record HlsVersionPicture(string Name, string? Label, string Path, int HeightPx, int BitrateKbps, long SizeBytes);

/// <summary>
/// The one sound track of a multi-version stream, chosen once from what the device can play and never changed with the picture (D18): the original's
/// own sound (surround when the device and its Surround sound setting allow) or the stereo track of a version.
/// </summary>
/// <param name="Name">What the track is called in the stream list.</param>
/// <param name="Path">The file the sound is read from.</param>
/// <param name="StreamIndex">The position of the track among that file's audio tracks.</param>
/// <param name="Codec">The track's codec as the file names it.</param>
/// <param name="Language">The track's language, or null.</param>
/// <param name="CopyCodecs">Codecs the stream keeps as they are; a track in any other codec is converted as <paramref name="Conversion"/> says.</param>
/// <param name="Conversion">How the sound is converted when it is not kept.</param>
/// <param name="SourceChannels">How many channels the source track has, or null when not known.</param>
/// <param name="SizeBytes">The file's size, part of the stream's identity.</param>
public sealed record HlsVersionSound(
    string Name,
    string Path,
    int StreamIndex,
    string? Codec,
    string? Language,
    IReadOnlyList<string> CopyCodecs,
    AudioConversion Conversion,
    int? SourceChannels,
    long SizeBytes);

/// <summary>
/// Everything one multi-version stream is made of: the pictures (the one to start on first, so a player begins there) and the single sound track.
/// The stream is packaged and signed by the same service as every other stream; this only says what goes into it.
/// </summary>
public sealed record HlsVersionStreams(IReadOnlyList<HlsVersionPicture> Pictures, HlsVersionSound Sound)
{
    /// <summary>A short fingerprint of the pictures and sound, so each combination keeps its own cached stream and a remade copy gets a new one.</summary>
    public string Fingerprint()
    {
        var text = string.Join('|', Pictures.Select(picture => $"{picture.Name}:{picture.HeightPx}:{picture.SizeBytes}"))
            + $"/{Sound.Name}:{Sound.StreamIndex}:{Sound.SizeBytes}:{Sound.Conversion.Codec}{Sound.Conversion.MaxChannels}:{string.Join('+', Sound.CopyCodecs)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
    }
}
