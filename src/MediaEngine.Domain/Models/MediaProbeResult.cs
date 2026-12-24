namespace MediaEngine.Domain.Models;

/// <summary>
/// Structured metadata extracted from a media file via ffprobe.
/// </summary>
public sealed record MediaProbeResult
{
    // ── Duration & size ──────────────────────────────────────────────────────

    public TimeSpan Duration { get; init; }
    public long FileSizeBytes { get; init; }

    // ── Embedded metadata tags ───────────────────────────────────────────────

    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Genre { get; init; }
    public string? Date { get; init; }
    public string? Comment { get; init; }
    public string? Narrator { get; init; }
    public int? TrackNumber { get; init; }
    public string? Publisher { get; init; }
    public string? Description { get; init; }
    public DateTimeOffset? CapturedAt { get; init; }
    public string? DeviceMake { get; init; }
    public string? DeviceModel { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public string? ContentIdentifier { get; init; }
    public bool IsLivePhoto { get; init; }

    // ── Audio stream ─────────────────────────────────────────────────────────

    public IReadOnlyList<MediaProbeAudioStream> AudioStreams { get; init; } = [];
    public double? TrackGainDb { get; init; }
    public double? AlbumGainDb { get; init; }
    public string? AudioCodec { get; init; }
    public string? AudioLanguage { get; init; }
    public int? AudioBitrate { get; init; }   // kbps
    public int? SampleRate { get; init; }   // Hz
    public int? Channels { get; init; }
    public int? BitDepth { get; init; }   // bits per sample of the first audio stream (16, 24, ...); null when the file does not say

    /// <summary>The first audio stream's profile as ffprobe names it (for example "Dolby TrueHD + Dolby Atmos" or "DTS-HD MA + DTS:X"); null when it has none.</summary>
    public string? AudioProfile { get; init; }

    /// <summary>
    /// The first audio stream's format as the Library names it ("Dolby Atmos", "DTS:X", "DTS-HD Master Audio", "Dolby TrueHD", "Dolby Digital Plus", ...),
    /// from its codec and profile; null for a codec with no special name (hdr-and-surround spec WP1). Absent in facts stored before this field existed until the file is scanned again.
    /// </summary>
    public string? AudioFormat { get; init; }

    /// <summary>The first audio stream's channel layout as a plain number group ("2.0", "5.1", "7.1", "7.1.4"); null when the file does not say.</summary>
    public string? AudioChannelLayout { get; init; }

    // ── Video stream (if present) ────────────────────────────────────────────

    public string? VideoCodec { get; init; }
    public string? VideoProfile { get; init; }

    /// <summary>The four-letter label the container gives the picture ("hvc1" or "hev1" for HEVC in an MP4); null when the file has none (an MKV) or it was not read.</summary>
    public string? VideoCodecTag { get; init; }
    public string? PixelFormat { get; init; }
    public string? ColorTransfer { get; init; }
    public string? ColorPrimaries { get; init; }

    /// <summary>
    /// The picture's dynamic range: one of <see cref="HdrFormats"/> ("SDR", "HDR10", "HDR10+", "HLG", "Dolby Vision"); null when the file does not say.
    /// Absent in facts stored before this field existed until the file is scanned again; read it through <see cref="MediaFormatDetection.HdrFormatOf"/>.
    /// </summary>
    public string? HdrFormat { get; init; }

    /// <summary>The Dolby Vision profile number (5, 7, 8, ...) when the picture carries Dolby Vision; null otherwise.</summary>
    public int? DolbyVisionProfile { get; init; }

    /// <summary>
    /// The Dolby Vision base-layer compatibility id: 0 none, 1 HDR10, 2 SDR, 4 HLG, 6 Blu-ray HDR10 (profile 7).
    /// Null when the picture has no Dolby Vision or the file does not say. Profile 5 has no compatible base layer.
    /// </summary>
    public int? DolbyVisionBaseCompatibility { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FrameRate { get; init; }

    // ── Cover art & chapters ─────────────────────────────────────────────────

    public bool HasEmbeddedCover { get; init; }
    public int ChapterCount { get; init; }
    public IReadOnlyList<MediaProbeChapter> Chapters { get; init; } = [];
    public IReadOnlyList<string> SubtitleLanguages { get; init; } = [];

    /// <summary>Every subtitle stream in the container, with the absolute stream index ffmpeg maps it by.</summary>
    public IReadOnlyList<EmbeddedSubtitleStream> SubtitleStreams { get; init; } = [];
}

public sealed record MediaProbeChapter(
    int Index,
    string? Title,
    double StartSeconds,
    double? EndSeconds);

/// <param name="Channels">How many channels this stream has; null when the file does not say (and in facts stored before this field existed).</param>
public sealed record MediaProbeAudioStream(int Index, string? Codec, string? Language, bool IsDefault, int? Channels = null, string? Title = null, bool IsCommentary = false, bool IsDescriptive = false);
