using System.Globalization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>Local timbre comparison using the Engine's existing FFmpeg installation. No model or network access.</summary>
public sealed class LocalSongSoundAnalyser(
    SongFactsReadRepository facts,
    MusicRadioConfigurationProvider configuration,
    IFFmpegService ffmpeg) : ISongSoundAnalyser
{
    public const string Recipe = "spectral-histogram-v1";
    public string Name => Recipe;
    internal bool Promoted => configuration.Current.Analysis.PromoteSound;
    public bool IsAvailable => configuration.Current.Analysis.LocalSound && ffmpeg.IsAvailable;

    public async Task<float[]?> AnalyseAsync(Guid assetId, CancellationToken ct)
    {
        if (!IsAvailable)
        {
            return null;
        }

        var path = await facts.GetAssetFilePathAsync(assetId, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            return null;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            // Bound both decoded duration and filter output. Only numeric statistics cross the process boundary.
            var result = await ffmpeg.RunBackgroundAsync(new[]
            {
                "-nostdin", "-v", "error", "-threads", "1", "-filter_threads", "1", "-protocol_whitelist", "file",
                "-readrate", "4", "-t", "30", "-i", path, "-map", "0:a:0", "-vn", "-af",
                "aformat=sample_rates=16000:channel_layouts=mono,aspectralstats=win_size=1024:overlap=0,ametadata=print:file=-",
                "-f", "null", "-",
            }, budget.Token).ConfigureAwait(false);
            return result.ExitCode == 0 ? FromStatistics(result.Output) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    // Histograms keep changes over time that a single average loses. Centre each distribution
    // around a uniform one so unrelated sounds do not all have a large positive cosine.
    internal static float[]? FromStatistics(string output)
    {
        const int bins = 12;
        const string prefix = "lavfi.aspectralstats.1.";
        var vector = new float[4 * bins];
        var counts = new int[4];
        var audible = false;
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("frame:", StringComparison.Ordinal))
            {
                audible = false;
            }

            if (!line.StartsWith(prefix, StringComparison.Ordinal) || line.IndexOf('=') is not > 0)
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (!double.TryParse(line.AsSpan(separator + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.IsFinite(value) || value < 0)
            {
                continue;
            }

            var key = line[prefix.Length..separator];
            if (key == "mean")
            {
                audible = value > 1e-7;
            }

            if (!audible)
            {
                continue;
            }

            var (band, scale) = key switch
            {
                "centroid" => (0, 4000d),
                "spread" => (1, 3000d),
                "flatness" => (2, 0.6d),
                "rolloff" => (3, 8000d),
                _ => (-1, 1d),
            };
            if (band >= 0)
            {
                vector[band * bins + (int)Math.Min(bins - 1, value * bins / scale)]++;
                counts[band]++;
            }
        }

        if (counts.Min() < 8)
        {
            return null;
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = vector[i] / counts[i / bins] - 1f / bins;
        }

        return vector;
    }
}
