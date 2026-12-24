using MediaEngine.Domain.Configuration;

namespace MediaEngine.Application.Music;

/// <summary>Why a song was picked. The Dashboard turns each code into a short chip.</summary>
public static class SimilarityReasons
{
    public const string SameMood = "same-mood";
    public const string SimilarSound = "similar-sound";
    public const string SameArtist = "same-artist";
    public const string SameGenre = "same-genre";
    public const string SameEra = "same-era";
    public const string SameAlbum = "same-album";
}

/// <summary>A fingerprint with its tags lower-cased once, so thousands of comparisons stay cheap.</summary>
public sealed class PreparedFingerprint
{
    public PreparedFingerprint(SongFingerprint fingerprint)
    {
        Fingerprint = fingerprint;
        Genres = Normalise(fingerprint.Tags.Genres);
        Moods = Normalise(fingerprint.Tags.Moods);
        Artists = Normalise(fingerprint.Tags.Artists.Concat(fingerprint.Tags.AlbumArtists));
        Album = string.IsNullOrWhiteSpace(fingerprint.Tags.Album) ? null : fingerprint.Tags.Album.Trim().ToLowerInvariant();
        Year = fingerprint.Tags.Year;
        SoundNorm = fingerprint.Sound is { Length: > 0 } sound ? Math.Sqrt(sound.Sum(value => (double)value * value)) : 0;
    }

    public SongFingerprint Fingerprint { get; }
    public Guid WorkId => Fingerprint.WorkId;
    public IReadOnlySet<string> Genres { get; }
    public IReadOnlySet<string> Moods { get; }
    public IReadOnlySet<string> Artists { get; }
    public string? Album { get; }
    public int? Year { get; }
    public double SoundNorm { get; }

    private static HashSet<string> Normalise(IEnumerable<string> values) =>
        new(values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim().ToLowerInvariant()), StringComparer.Ordinal);
}

/// <summary>A comparison of two songs: a score from 0 to 1 and the reasons behind it, strongest first.</summary>
public sealed record SongSimilarityResult(double Score, IReadOnlyList<string> Reasons);

/// <summary>
/// Compares two song fingerprints (spec music-similar-songs-and-radio D1). Tags give the base score: shared genres, shared mood words, shared
/// credited artists, nearby years and the same album, each weighted from <c>config/music-radio.json</c>. When both songs carry a sound vector
/// from the same analyser, the sound similarity takes its configured share of the score. Everything is computed on this machine.
/// </summary>
public sealed class SongSimilarityScorer(SongSimilarityConfiguration configuration, bool useSound = true)
{
    private const int EraWindowYears = 10;

    public SongSimilarityResult Compare(PreparedFingerprint seed, PreparedFingerprint other)
    {
        var weights = configuration.Weights;
        var parts = new List<(string Reason, double Contribution)>();
        var tagScore = 0d;

        var genre = Jaccard(seed.Genres, other.Genres);
        var mood = Jaccard(seed.Moods, other.Moods);
        var artist = Overlap(seed.Artists, other.Artists);
        var era = EraScore(seed.Year, other.Year);
        var album = seed.Album is not null && string.Equals(seed.Album, other.Album, StringComparison.Ordinal) ? 1d : 0d;

        Add(parts, ref tagScore, SimilarityReasons.SameGenre, genre, weights.Genre);
        Add(parts, ref tagScore, SimilarityReasons.SameMood, mood, weights.Mood);
        Add(parts, ref tagScore, SimilarityReasons.SameArtist, artist, weights.Artist);
        Add(parts, ref tagScore, SimilarityReasons.SameEra, era, weights.Era);
        Add(parts, ref tagScore, SimilarityReasons.SameAlbum, album, weights.Album);
        tagScore /= Math.Max(weights.Total, double.Epsilon);

        var score = tagScore;
        if (useSound && configuration.SoundWeight > 0 && CosineSound(seed, other) is { } cosine)
        {
            var sound = seed.Fingerprint.SoundAnalyser == LocalSongSoundAnalyser.Recipe
                ? Math.Clamp(cosine, 0, 1)
                : Math.Clamp((cosine + 1) / 2, 0, 1);
            score = (1 - configuration.SoundWeight) * tagScore + configuration.SoundWeight * sound;
            if (cosine >= 0.8 && score > tagScore + 0.000001)
            {
                parts.Add((SimilarityReasons.SimilarSound, configuration.SoundWeight * sound));
            }
        }

        var reasons = parts.Where(part => part.Contribution > 0).OrderByDescending(part => part.Contribution).Select(part => part.Reason).ToList();
        return new SongSimilarityResult(Math.Clamp(score, 0, 1), reasons);
    }

    private static void Add(List<(string, double)> parts, ref double tagScore, string reason, double similarity, double weight)
    {
        var contribution = similarity * weight;
        tagScore += contribution;
        if (contribution > 0)
        {
            parts.Add((reason, contribution));
        }
    }

    private static double Jaccard(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0;
        }

        var shared = a.Count(b.Contains);
        return shared == 0 ? 0 : (double)shared / (a.Count + b.Count - shared);
    }

    // For artists one shared name is a strong signal however many other names each song credits, so it is not diluted by the union.
    private static double Overlap(IReadOnlySet<string> a, IReadOnlySet<string> b) =>
        a.Count == 0 || b.Count == 0 ? 0 : (double)a.Count(b.Contains) / Math.Min(a.Count, b.Count);

    private static double EraScore(int? a, int? b)
    {
        if (a is null || b is null)
        {
            return 0;
        }

        var distance = Math.Abs(a.Value - b.Value);
        return distance >= EraWindowYears ? 0 : 1 - (double)distance / EraWindowYears;
    }

    internal static double? CosineSound(PreparedFingerprint a, PreparedFingerprint b)
    {
        if (a.Fingerprint.Sound is not { Length: > 0 } x || b.Fingerprint.Sound is not { Length: > 0 } y
            || x.Length != y.Length || a.SoundNorm <= 0 || b.SoundNorm <= 0
            || !string.Equals(a.Fingerprint.SoundAnalyser, b.Fingerprint.SoundAnalyser, StringComparison.Ordinal))
        {
            return null;
        }

        double dot = 0;
        for (var i = 0; i < x.Length; i++)
        {
            dot += (double)x[i] * y[i];
        }

        var similarity = dot / (a.SoundNorm * b.SoundNorm);
        return double.IsFinite(similarity) ? similarity : null;
    }
}
