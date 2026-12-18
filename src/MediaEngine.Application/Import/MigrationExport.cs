using System.Text.Json;
using System.Text.RegularExpressions;
using MediaEngine.Domain;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Detection;

namespace MediaEngine.Application.Import;

/// <summary>
/// A deliberately small interchange subset. The envelope names one source user, never
/// a destination profile. Paths are treated as text, never resolved against the host.
/// </summary>
internal sealed record MigrationExport(string Source, int ProfileCount, bool Cloud, IReadOnlyList<MigrationExport.Row> Rows)
{
    public const string Format = "tuvima-migration-preview-v1";
    public const int MaximumRows = 500;

    internal enum Status { Matched, Ambiguous, Skipped, Denied }

    internal sealed record Row(string? Key, string? Title = null, int? Year = null, string? Imdb = null,
        string? Tmdb = null, Status? Hold = null, string? Reason = null, TimeSpan? Resume = null, bool Watched = false);

    // Explicit file suffixes keep unrelated JSON lists out of this handler. Native
    // responses have no reliable user binding. Only an envelope can supply one.
    public static string? NativeSource(string name) =>
        name.EndsWith(".plex.json", StringComparison.OrdinalIgnoreCase) ? "Plex" :
        name.EndsWith(".jellyfin.json", StringComparison.OrdinalIgnoreCase) ? "Jellyfin" : null;

    public static MigrationExport Read(ImportSource source)
    {
        using var document = JsonDocument.Parse(source.Text, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 32 });
        var root = document.RootElement;
        var native = NativeSource(source.FileName);
        if (root.ValueKind != JsonValueKind.Object || IsPrivate(root))
        {
            throw new JsonException();
        }

        var marked = root.TryGetProperty("format", out _);
        if (marked ? Text(root, "format") != Format
            : native is null || root.TryGetProperty("sourceUser", out _) || root.TryGetProperty("profiles", out _))
        {
            throw new JsonException();
        }

        var user = marked ? Identifier(root, "sourceUser") ?? throw new JsonException() : null;
        var profileCount = user is null ? 0 : ReadProfiles(root, user);
        var wrapped = marked && root.TryGetProperty("response", out _);
        var payload = wrapped ? root.GetProperty("response") : root;
        if (payload.ValueKind != JsonValueKind.Object || IsPrivate(payload) || (wrapped &&
            (root.TryGetProperty("Items", out _) || root.TryGetProperty("MediaContainer", out _) || payload.TryGetProperty("sourceUser", out _))))
        {
            throw new JsonException();
        }

        var plex = payload.TryGetProperty("MediaContainer", out var container);
        var jellyfin = payload.TryGetProperty("Items", out var items);
        var name = plex ? "Plex" : "Jellyfin";
        var origin = root.TryGetProperty("origin", out _) ? Identifier(root, "origin") : "local";
        var cloud = origin == "cloud";
        if (plex == jellyfin || (native is not null && native != name)
            || (origin != "local" && !(cloud && marked && plex))
            || (plex && (container.ValueKind != JsonValueKind.Object || IsPrivate(container)
                || !container.TryGetProperty("Metadata", out items))))
        {
            throw new JsonException();
        }

        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is 0 or > MaximumRows)
        {
            throw new JsonException();
        }

        var rows = new List<Row>();
        foreach (var item in items.EnumerateArray())
        {
            var row = ReadRow(item, plex, user, marked && !wrapped);
            rows.Add(row.Hold is null ? WithPlayback(row, item, plex, cloud) : row);
        }

        return new MigrationExport(name, profileCount, cloud, rows);
    }

    private static int ReadProfiles(JsonElement root, string selected)
    {
        if (!root.TryGetProperty("profiles", out var profiles))
        {
            return 1;
        }

        if (profiles.ValueKind != JsonValueKind.Array || profiles.GetArrayLength() > MaximumRows)
        {
            throw new JsonException();
        }

        // Display names and email addresses may be shared, changed or absent.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in profiles.EnumerateArray())
        {
            if (Identifier(profile, "id") is not { } id || !ids.Add(id))
            {
                throw new JsonException();
            }
        }

        return ids.Contains(selected) ? ids.Count : throw new JsonException();
    }

    private static bool IsPrivate(JsonElement item) =>
        item.TryGetProperty("vault", out var vault) && vault.ValueKind != JsonValueKind.False;

    private static string? Identifier(JsonElement item, string name) =>
        Text(item, name) is { } value && item.GetProperty(name).ValueEquals(value) ? value : null;

    private static Row WithPlayback(Row row, JsonElement item, bool plex, bool cloud)
    {
        Row Invalid() => row with { Hold = Status.Ambiguous, Reason = "Check source playback data" };
        var data = item;
        if (!plex && !item.TryGetProperty("UserData", out data))
        {
            return row;
        }

        if (data.ValueKind != JsonValueKind.Object
            || (!plex && data.TryGetProperty("ItemId", out _) && Identifier(data, "ItemId") != row.Key))
        {
            return Invalid();
        }

        if (data.TryGetProperty(plex ? "viewCount" : "Played", out var watched))
        {
            if (plex)
            {
                if (watched.ValueKind != JsonValueKind.Number || !watched.TryGetInt32(out var count) || count < 0)
                {
                    return Invalid();
                }

                row = row with { Watched = count > 0 };
            }
            else if (watched.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                row = row with { Watched = watched.GetBoolean() };
            }
            else
            {
                return Invalid();
            }
        }

        if (!data.TryGetProperty(plex ? "viewOffset" : "PlaybackPositionTicks", out var offset))
        {
            return row;
        }

        if (offset.ValueKind != JsonValueKind.Number || !offset.TryGetInt64(out var value) || value < 0)
        {
            return Invalid();
        }

        if (value == 0)
        {
            return row;
        }

        // Plex cloud watch state cannot establish an in-progress local position.
        if (cloud || (plex && value > int.MaxValue) ||
            !item.TryGetProperty(plex ? "duration" : "RunTimeTicks", out var duration) ||
            duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt64(out var length) || value >= length)
        {
            return Invalid();
        }

        return row with { Resume = TimeSpan.FromTicks(plex ? value * TimeSpan.TicksPerMillisecond : value) };
    }

    private static Row ReadRow(JsonElement item, bool plex, string? user, bool requireRowUser)
    {
        if (item.ValueKind != JsonValueKind.Object
            || ((requireRowUser || item.TryGetProperty("sourceUser", out _)) && (user is null || Identifier(item, "sourceUser") != user))
            || IsPrivate(item))
        {
            return new(null, Hold: Status.Denied, Reason: "Outside this source user’s shared catalogue");
        }

        var key = Identifier(item, plex ? "ratingKey" : "Id");
        if (key is null)
        {
            return new(null, Hold: Status.Skipped, Reason: "Missing source item ID");
        }

        Row Review(string reason) => new(key, Hold: Status.Ambiguous, Reason: reason);
        switch (Text(item, plex ? "type" : "Type")?.ToLowerInvariant())
        {
            case "episode":
                return Review("Check episode order and file coverage in Match");
            case "book":
            case "audiobook":
                return Review(IsbnValidation.NormalizeValid(Text(item, "isbn")) is null
                    ? "Missing or invalid ISBN"
                    : "Check author, language, narrator and edition");
            case "movie":
                break;
            default:
                return new(key, Hold: Status.Skipped, Reason: "Unsupported item type");
        }

        var title = Text(item, plex ? "title" : "Name");
        if (title is null || FilmEditionLabels.IdentityKey(title).Length == 0)
        {
            return Review("Missing film title");
        }

        int? year = null;
        if (item.TryGetProperty(plex ? "year" : "ProductionYear", out var date))
        {
            if (date.ValueKind != JsonValueKind.Number || !date.TryGetInt32(out var number) || number is < 1000 or > 9999)
            {
                return Review("Invalid year");
            }

            year = number;
        }

        if (!plex && (Multiple("PartCount") || Multiple("MediaSourceCount")
            || (item.TryGetProperty("MediaSources", out var sources)
                && (sources.ValueKind != JsonValueKind.Array || sources.GetArrayLength() > 1))))
        {
            return Review("Check film versions and parts separately");
        }

        bool Multiple(string property) => item.TryGetProperty(property, out var count)
            && (count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out var n) || n != 1);

        var pathField = plex ? "file" : "Path";
        var file = item;
        if (plex && item.TryGetProperty("Media", out var media))
        {
            if (item.TryGetProperty("file", out _) || media.ValueKind != JsonValueKind.Array || media.GetArrayLength() != 1
                || media[0].ValueKind != JsonValueKind.Object || !media[0].TryGetProperty("Part", out var parts)
                || parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() != 1 || parts[0].ValueKind != JsonValueKind.Object)
            {
                return Review("Check film versions and parts separately");
            }

            file = parts[0];
        }

        var path = Text(file, pathField)?.Replace('\\', '/');
        if (path is null && file.TryGetProperty(pathField, out _))
        {
            return Review("Invalid file path");
        }

        var hints = OrganizationHintParser.Parse(path ?? string.Empty);
        if (hints.IsExtras)
        {
            return new(key, Hold: Status.Skipped, Reason: "Extra file");
        }

        if (item.TryGetProperty(plex ? "editionTitle" : "Edition", out _) || hints.EditionLabel is not null
            || (path is not null && FilenameCleaner.Rules.FindEdition(Path.GetFileName(path)) is not null))
        {
            return Review("Check the film cut separately");
        }

        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        bool Add(string name, string? value)
        {
            if (value is null || value.Length > 24 || (name == BridgeIdKeys.ImdbId && !value.StartsWith("tt", StringComparison.Ordinal)))
            {
                return false;
            }

            var digits = name == BridgeIdKeys.ImdbId ? value[2..] : value;
            return digits.Length > 0 && digits.All(char.IsAsciiDigit) && digits.Any(c => c != '0')
                && (ids.TryAdd(name, value) || ids[name] == value);
        }

        const string conflict = "Invalid or conflicting provider IDs";
        if (plex && item.TryGetProperty("Guid", out var guids))
        {
            if (guids.ValueKind != JsonValueKind.Array || guids.GetArrayLength() > 8)
            {
                return Review(conflict);
            }

            foreach (var guid in guids.EnumerateArray())
            {
                var id = Text(guid, "id");
                if (id is null || !(id.StartsWith("imdb://", StringComparison.Ordinal) && Add(BridgeIdKeys.ImdbId, id[7..])
                    || id.StartsWith("tmdb://", StringComparison.Ordinal) && Add(BridgeIdKeys.TmdbId, id[7..])))
                {
                    return Review(conflict);
                }
            }
        }
        else if (!plex && item.TryGetProperty("ProviderIds", out var providers))
        {
            if (providers.ValueKind != JsonValueKind.Object)
            {
                return Review(conflict);
            }

            foreach (var property in providers.EnumerateObject())
            {
                var name = property.NameEquals("Imdb") ? BridgeIdKeys.ImdbId : property.NameEquals("Tmdb") ? BridgeIdKeys.TmdbId : null;
                if (name is null || !Add(name, Text(providers, property.Name)))
                {
                    return Review(conflict);
                }
            }
        }

        // Parse each bracket separately. The normal folder parser takes the first ID
        // per provider, whereas a preview must hold conflicting tags for review.
        if (path is not null)
        {
            foreach (Match tag in Regex.Matches(path, @"\{[^{}]*\}|\[[^\[\]]*\]", RegexOptions.NonBacktracking))
            {
                var tagged = OrganizationHintParser.Parse(tag.Value);
                foreach (var (name, value) in tagged.BridgeIds)
                {
                    if (name is not (BridgeIdKeys.ImdbId or BridgeIdKeys.TmdbId) || !Add(name, value))
                    {
                        return Review(conflict);
                    }
                }
            }
        }

        return ids.Count == 0
            ? Review("A title or untagged path alone cannot identify a film")
            : new Row(key, title, year, ids.GetValueOrDefault(BridgeIdKeys.ImdbId), ids.GetValueOrDefault(BridgeIdKeys.TmdbId));
    }

    private static string? Text(JsonElement item, string property)
    {
        try
        {
            return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var field)
                && field.ValueKind == JsonValueKind.String && field.GetString()?.Trim() is { Length: > 0 and <= 1024 } value
                ? value : null;
        }
        catch (InvalidOperationException ex)
        {
            // Unpaired UTF-16 escapes are rejected when the string is read.
            throw new JsonException("Invalid text in migration file.", ex);
        }
    }
}
