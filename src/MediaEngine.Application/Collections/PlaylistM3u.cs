using System.Text;
using MediaEngine.Application.Display;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Collections;

/// <summary>
/// Compare entries only to the request's authorized catalogue. A playlist is
/// text, never a source of paths to open, network requests or bearer URLs.
/// </summary>
public static class PlaylistM3u
{
    private const string Prefix = "tuvima://work/";
    private const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxEntries = 10000;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public sealed record ImportResult(int added, int already_there, int repeated, List<int> unresolved_lines);
    public sealed record Matches(List<Guid> WorkIds, int Repeated, List<int> UnresolvedLines);

    public static async Task<string> ReadAsync(Stream stream, CancellationToken ct)
    {
        using var data = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (data.Length + count > MaxBytes)
            {
                throw new InvalidDataException("Playlist exceeds 4 MiB.");
            }
            data.Write(buffer, 0, count);
        }

        try
        {
            var text = Utf8.GetString(data.GetBuffer(), 0, (int)data.Length).TrimStart('\uFEFF');
            if (text.Contains('\0'))
            {
                throw new InvalidDataException("Expected a UTF-8 playlist.");
            }
            return text;
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Expected a UTF-8 playlist.", ex);
        }
    }

    public static async Task<Dictionary<Guid, string>> SongsAsync(
        IDisplayProjectionReadService display,
        IVaultLibraryRepository vault,
        CancellationToken ct)
    {
        var vaultIds = await vault.GetIdsAsync(ct);
        var songs = new Dictionary<Guid, string>();
        foreach (var row in await display.LoadWorksAsync(ct))
        {
            if (row.MediaType != "Music" || row.WorkKind == "parent"
                || string.IsNullOrWhiteSpace(row.LibraryId) || vaultIds.Contains(row.LibraryId))
            {
                continue;
            }
            var label = string.IsNullOrWhiteSpace(row.Artist) ? row.Title : $"{row.Artist} - {row.Title}";
            // Do not let a corrupt title create a directive or another entry.
            songs[row.WorkId] = label.Length <= 256 && !label.Any(char.IsControl)
                && !label.Contains("://", StringComparison.Ordinal) && !label.Contains('\\') && !label.StartsWith('/')
                ? label.Trim() : string.Empty;
        }
        return songs;
    }

    public static byte[] Export(IEnumerable<Guid> orderedIds, Dictionary<Guid, string> songs)
    {
        var result = new StringBuilder("#EXTM3U\n");
        foreach (var id in orderedIds)
        {
            if (songs.TryGetValue(id, out var label))
            {
                if (label.Length > 0)
                {
                    result.Append("#EXTINF:-1,").Append(label).Append('\n');
                }
                result.Append(Prefix).Append(id.ToString("D")).Append('\n');
            }
        }
        return Utf8.GetBytes(result.ToString());
    }

    public static Matches Resolve(string text, Dictionary<Guid, string> songs)
    {
        var byLabel = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, label) in songs)
        {
            if (label.Length > 0 && !byLabel.TryAdd(label, id))
            {
                byLabel[label] = Guid.Empty; // Multiple releases with the same name need review.
            }
        }

        var ids = new List<Guid>();
        var seen = new HashSet<Guid>();
        var unresolved = new List<int>();
        var repeated = 0;
        var number = 0;
        string? description = null;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            if (line.StartsWith('#'))
            {
                if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                {
                    var comma = line.IndexOf(',');
                    description = comma < 0 ? null : line[(comma + 1)..].Trim();
                }
                continue;
            }
            if (ids.Count + repeated + unresolved.Count >= MaxEntries)
            {
                throw new InvalidDataException("A playlist import can contain at most 10,000 entries.");
            }

            var id = Guid.Empty;
            if (line.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                Guid.TryParseExact(line.AsSpan(Prefix.Length), "D", out id);
            }
            else if (!line.StartsWith('/') && !line.StartsWith('\\') && !line.Contains(':')
                && !line.Any(char.IsControl) && !line.Split('/', '\\').Contains(".."))
            {
                var name = line[(Math.Max(line.LastIndexOf('/'), line.LastIndexOf('\\')) + 1)..];
                var label = string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(name) : description;
                byLabel.TryGetValue(label, out id);
            }
            description = null;
            if (id == Guid.Empty || !songs.ContainsKey(id))
            {
                unresolved.Add(number);
            }
            else if (seen.Add(id))
            {
                ids.Add(id);
            }
            else
            {
                repeated++;
            }
        }
        return new Matches(ids, repeated, unresolved);
    }
}
