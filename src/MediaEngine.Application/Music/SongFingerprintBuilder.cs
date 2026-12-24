using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>
/// Builds a song's fingerprint from the facts the Library holds and turns it into the stored form and back (spec
/// music-similar-songs-and-radio WP1). <see cref="CurrentVersion"/> goes up when the recipe changes, which makes the background job rebuild
/// every fingerprint.
/// </summary>
public static class SongFingerprintBuilder
{
    /// <summary>The recipe version. Version 1 is tags only (genre, mood words, credited artists, album, year).</summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static SongFingerprint Build(SongFacts facts, float[]? sound = null, string? analyser = null)
    {
        var credits = ArtistCreditParser.Parse(facts.Artists);
        var albumArtistCredits = ArtistCreditParser.Parse(facts.AlbumArtists);
        var tags = new SongTags(
            Clean(facts.Genres),
            Clean(facts.Moods),
            Clean(ArtistCreditParser.Names(credits)),
            Clean(ArtistCreditParser.Names(albumArtistCredits)),
            string.IsNullOrWhiteSpace(facts.Album) ? null : facts.Album.Trim(),
            facts.Year,
            facts.ContentHash);
        return new SongFingerprint(facts.WorkId, tags, sound is { Length: > 0 } ? sound : null, sound is { Length: > 0 } ? analyser : null);
    }

    /// <summary>The row to store for a fingerprint.</summary>
    public static SongFingerprintRow ToRow(SongFingerprint fingerprint, DateTimeOffset now) => new(
        fingerprint.WorkId,
        CurrentVersion,
        JsonSerializer.Serialize(fingerprint.Tags, Json),
        fingerprint.Sound is { } sound ? EncodeSound(sound) : null,
        fingerprint.SoundAnalyser,
        now);

    /// <summary>The fingerprint a stored row holds, or null when its tags cannot be read (it is then remade by the job).</summary>
    public static SongFingerprint? FromRow(SongFingerprintRow row)
    {
        try
        {
            var tags = JsonSerializer.Deserialize<SongTags>(row.TagsJson, Json);
            return tags is null ? null : new SongFingerprint(row.WorkId, tags, row.SoundVector is { Length: > 0 } ? DecodeSound(row.SoundVector) : null, row.SoundAnalyser);
        }
        catch (JsonException)
        {
            // A fingerprint that cannot be read is the same as no fingerprint: the analysis job writes a fresh one.
            return null;
        }
    }

    internal static byte[] EncodeSound(float[] sound)
    {
        var bytes = new byte[sound.Length * sizeof(float)];
        for (var i = 0; i < sound.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), sound[i]);
        }

        return bytes;
    }

    internal static float[] DecodeSound(byte[] bytes)
    {
        var sound = new float[bytes.Length / sizeof(float)];
        for (var i = 0; i < sound.Length; i++)
        {
            sound[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
        }

        return sound;
    }

    private static IReadOnlyList<string> Clean(IEnumerable<string> values) =>
        [.. values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
}
