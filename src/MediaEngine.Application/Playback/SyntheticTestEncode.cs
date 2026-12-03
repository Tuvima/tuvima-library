using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Playback;

/// <summary>The generated test picture: its size and the bitrate a real conversion of that size would use.</summary>
internal readonly record struct TestPicture(int Width, int Height, int BitrateKbps);

/// <summary>
/// One short test conversion of a generated picture (no file needed), shared by the capacity test and the Mobile versions speed
/// measurement so both time the same work. It returns how many times faster than playback the conversion ran (0 when it failed).
/// </summary>
internal static class SyntheticTestEncode
{
    /// <summary>Seconds of video each test conversion makes.</summary>
    internal const int TestSeconds = 8;

    /// <summary>The Mobile version's size: 480p at 700 kbps (mobile-versions-of-films spec section 4).</summary>
    internal static readonly TestPicture Mobile = new(854, 480, 700);

    internal static readonly TestPicture Full = new(1920, 1080, 6000);
    internal static readonly TestPicture FourK = new(3840, 2160, 16000);

    private static readonly TimeSpan OneRunLimit = TimeSpan.FromSeconds(45);

    internal static async Task<double> RunAsync(IFFmpegService ffmpeg, TimeProvider clock, string encoder, TestPicture picture, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(OneRunLimit);
        var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
        if (encoder != "libx264")
        {
            arguments.AddRange(["-hwaccel", "auto"]);
        }

        arguments.AddRange(
        [
            "-f", "lavfi", "-i", $"testsrc2=size={picture.Width}x{picture.Height}:rate=30:duration={TestSeconds}",
            "-vf", "format=yuv420p", "-c:v", encoder, "-b:v", $"{picture.BitrateKbps}k",
            "-maxrate", $"{picture.BitrateKbps * 11 / 10}k", "-bufsize", $"{picture.BitrateKbps * 2}k",
        ]);
        if (encoder == "libx264")
        {
            arguments.AddRange(["-preset", "veryfast", "-profile:v", "main"]);
        }

        arguments.AddRange(["-f", "null", "-"]);
        // Timed on the injected clock (the system clock in production) so tests can drive it and not depend on how busy the machine is.
        var runStarted = clock.GetTimestamp();
        var (exitCode, _, _) = await ffmpeg.RunAsync(arguments, limit.Token).ConfigureAwait(false);
        var elapsed = clock.GetElapsedTime(runStarted);
        return exitCode == 0 && elapsed.TotalSeconds > 0 ? TestSeconds / elapsed.TotalSeconds : 0;
    }
}
