using System.Text.Json;

namespace MediaEngine.Storage.Backup;

/// <summary>
/// The one written form of a <see cref="KeptFix"/>, used by the backup's <c>data/fixes.json</c> entry and by the
/// <c>kept_fixes</c> table, so a fix reads the same wherever it is kept. A file read with <see cref="Read"/> is checked
/// closely: a doctored backup cannot put anything but a fingerprint, ids and numbers into the data store.
/// </summary>
internal static class KeptFixJson
{
    /// <summary>The most episodes one file may cover in a backup.</summary>
    public const int MaxCovers = 500;

    /// <summary>The most rejected Wikidata ids kept for one file.</summary>
    public const int MaxRejected = 200;

    /// <summary>The most ids kept for one title.</summary>
    public const int MaxIds = 12;

    private const int MaxIdTypeLength = 40;
    private const int MaxIdValueLength = 200;

    /// <summary>The wire name of a kind.</summary>
    public static string KindName(KeptFixKind kind) => kind switch
    {
        KeptFixKind.Match => "match",
        KeptFixKind.SeriesPlacement => "series_placement",
        KeptFixKind.EpisodeCoverage => "episode_coverage",
        KeptFixKind.EditionMove => "edition_move",
        KeptFixKind.ParentMatch => "parent_match",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kept fix kind."),
    };

    /// <summary>The kind for a wire name, or false when the name is not one.</summary>
    public static bool TryParseKind(string? name, out KeptFixKind kind)
    {
        switch (name)
        {
            case "match":
                kind = KeptFixKind.Match;
                return true;
            case "series_placement":
                kind = KeptFixKind.SeriesPlacement;
                return true;
            case "episode_coverage":
                kind = KeptFixKind.EpisodeCoverage;
                return true;
            case "edition_move":
                kind = KeptFixKind.EditionMove;
                return true;
            case "parent_match":
                kind = KeptFixKind.ParentMatch;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    /// <summary>A fingerprint is 64 lower-case hex characters, the SHA-256 form <c>media_assets.content_hash</c> holds.</summary>
    public static bool IsFingerprint(string? value) =>
        value is { Length: 64 } && value.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>The fix as one JSON object text.</summary>
    public static string ToJson(KeptFix fix)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, fix);
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The fix from the text <see cref="ToJson"/> wrote.</summary>
    public static KeptFix FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Read(document.RootElement);
    }

    /// <summary>Writes one fix as a JSON object.</summary>
    public static void Write(Utf8JsonWriter writer, KeptFix fix)
    {
        writer.WriteStartObject();
        writer.WriteString("fingerprint", fix.Fingerprint);
        writer.WriteString("kind", KindName(fix.Kind));
        if (fix.Target is { } target)
        {
            writer.WritePropertyName("target");
            WriteTarget(writer, target);
        }

        if (fix.Locked)
        {
            writer.WriteBoolean("locked", true);
        }

        if (fix.MatchSource is { Length: > 0 } source)
        {
            writer.WriteString("match_source", source);
        }

        if (fix.RejectedQids.Count > 0)
        {
            writer.WriteStartArray("rejected_qids");
            foreach (var qid in fix.RejectedQids)
            {
                writer.WriteStringValue(qid);
            }

            writer.WriteEndArray();
        }

        if (fix.Kind == KeptFixKind.ParentMatch && fix.ChildFingerprints.Count > 1)
        {
            // The fix's own fingerprint is the first file, so only the others are written (a backup holds up to a thousand of these).
            writer.WriteStartArray("children");
            foreach (var child in fix.ChildFingerprints.Where(child => !string.Equals(child, fix.Fingerprint, StringComparison.Ordinal)))
            {
                writer.WriteStringValue(child);
            }

            writer.WriteEndArray();
        }

        if (fix.Covers.Count > 0)
        {
            writer.WriteStartArray("covers");
            foreach (var cover in fix.Covers)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("episode");
                WriteTarget(writer, cover.Episode);
                writer.WriteNumber("position", cover.Position);
                WriteOptionalSeconds(writer, "start_seconds", cover.StartSeconds);
                WriteOptionalSeconds(writer, "end_seconds", cover.EndSeconds);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    /// <summary>Reads one fix, refusing anything that is not a well-formed fix with <see cref="InvalidDataException"/>.</summary>
    public static KeptFix Read(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("A kept fix in the backup is not an object.");
        }

        var fingerprint = RequiredString(element, "fingerprint");
        if (!IsFingerprint(fingerprint))
        {
            throw new InvalidDataException("A kept fix names a file by something that is not a fingerprint.");
        }

        if (!TryParseKind(RequiredString(element, "kind"), out var kind))
        {
            throw new InvalidDataException("A kept fix is of a kind this version does not know.");
        }

        var target = element.TryGetProperty("target", out var targetElement) ? ReadTarget(targetElement) : null;
        var locked = element.TryGetProperty("locked", out var lockedElement)
            ? lockedElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? lockedElement.GetBoolean()
                : throw new InvalidDataException("A kept fix has a 'locked' that is not true or false.")
            : false;
        var source = element.TryGetProperty("match_source", out var sourceElement)
            ? sourceElement.ValueKind == JsonValueKind.String && sourceElement.GetString() is { Length: > 0 and <= 40 } text
                ? text
                : throw new InvalidDataException("A kept fix has a match source that is not valid.")
            : null;
        var rejected = ReadRejected(element);
        var covers = ReadCovers(element);
        var children = ReadChildren(element, fingerprint);
        if (kind != KeptFixKind.ParentMatch && children.Count > 0)
        {
            throw new InvalidDataException("A kept fix names other files but is not a show or album fix.");
        }

        switch (kind)
        {
            case KeptFixKind.Match:
                if (target is null || covers.Count > 0)
                {
                    throw new InvalidDataException("A kept match fix is not in the shape this version expects.");
                }

                break;
            case KeptFixKind.SeriesPlacement:
                if (covers.Count > 0 || rejected.Count > 0 || locked || source is not null)
                {
                    throw new InvalidDataException("A kept Series placement fix is not in the shape this version expects.");
                }

                break;
            case KeptFixKind.EpisodeCoverage:
                if (target is not null || covers.Count == 0 || rejected.Count > 0 || locked || source is not null)
                {
                    throw new InvalidDataException("A kept episode coverage fix is not in the shape this version expects.");
                }

                break;
            case KeptFixKind.ParentMatch:
                // Like a match on a file, but pinned to files and with no source (a show or album lock is always the person's own choice).
                if (target is null || covers.Count > 0 || source is not null || (!locked && rejected.Count == 0))
                {
                    throw new InvalidDataException("A kept show or album fix is not in the shape this version expects.");
                }

                break;
            case KeptFixKind.EditionMove:
                if (target is null || !target.IsNamed || covers.Count > 0 || rejected.Count > 0 || locked || source is not null)
                {
                    throw new InvalidDataException("A kept edition move fix is not in the shape this version expects.");
                }

                break;
        }

        return new KeptFix(fingerprint, kind, target, locked, source, rejected, covers)
        {
            ChildFingerprints = kind == KeptFixKind.ParentMatch ? [fingerprint, .. children] : [],
        };
    }

    private static void WriteTarget(Utf8JsonWriter writer, KeptFixTarget target)
    {
        writer.WriteStartObject();
        WriteIds(writer, "ids", target.Ids);
        WriteIds(writer, "parent_ids", target.ParentIds);
        if (target.ParentOrdinal is { } parentOrdinal)
        {
            writer.WriteNumber("parent_ordinal", parentOrdinal);
        }

        if (target.Ordinal is { } ordinal)
        {
            writer.WriteNumber("ordinal", ordinal);
        }

        writer.WriteEndObject();
    }

    /// <summary>The Wikidata id goes first, so a reader that stops at the first id it knows tries it first; the rest are in order.</summary>
    private static void WriteIds(Utf8JsonWriter writer, string name, IReadOnlyDictionary<string, string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        writer.WriteStartObject(name);
        if (ids.TryGetValue(KeptFixTarget.WikidataIdType, out var qid))
        {
            writer.WriteString(KeptFixTarget.WikidataIdType, qid);
        }

        foreach (var pair in ids.Where(pair => pair.Key != KeptFixTarget.WikidataIdType).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.WriteString(pair.Key, pair.Value);
        }

        writer.WriteEndObject();
    }

    private static void WriteOptionalSeconds(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } seconds && double.IsFinite(seconds))
        {
            writer.WriteNumber(name, seconds);
        }
    }

    private static KeptFixTarget ReadTarget(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("A kept fix names a target that is not an object.");
        }

        return new KeptFixTarget(
            ReadIds(element, "ids"),
            ReadIds(element, "parent_ids"),
            OptionalNumber(element, "parent_ordinal"),
            OptionalNumber(element, "ordinal"));
    }

    private static Dictionary<string, string> ReadIds(JsonElement element, string name)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!element.TryGetProperty(name, out var value))
        {
            return ids;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"A kept fix has '{name}' that is not an object.");
        }

        foreach (var property in value.EnumerateObject())
        {
            if (ids.Count >= MaxIds
                || property.Name.Length is 0 or > MaxIdTypeLength
                || !property.Name.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
                || property.Value.ValueKind != JsonValueKind.String
                || property.Value.GetString() is not { Length: > 0 and <= MaxIdValueLength } idValue
                || !ids.TryAdd(property.Name, idValue))
            {
                throw new InvalidDataException($"A kept fix has '{name}' that is not valid.");
            }
        }

        return ids;
    }

    private static List<string> ReadRejected(JsonElement element)
    {
        var rejected = new List<string>();
        if (!element.TryGetProperty("rejected_qids", out var value))
        {
            return rejected;
        }

        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxRejected)
        {
            throw new InvalidDataException("A kept fix has rejected ids that are not valid.");
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !IsQid(item.GetString()))
            {
                throw new InvalidDataException("A kept fix has a rejected id that is not a Wikidata id.");
            }

            rejected.Add(item.GetString()!);
        }

        return rejected;
    }

    private static List<string> ReadChildren(JsonElement element, string fingerprint)
    {
        var children = new List<string>();
        if (!element.TryGetProperty("children", out var value))
        {
            return children;
        }

        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > KeptFix.MaxChildFiles - 1)
        {
            throw new InvalidDataException("A kept fix has other files that are not valid.");
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String
                || item.GetString() is not { } child
                || !IsFingerprint(child)
                || string.Equals(child, fingerprint, StringComparison.Ordinal)
                || children.Contains(child, StringComparer.Ordinal))
            {
                throw new InvalidDataException("A kept fix has another file that is not a fingerprint, or names a file twice.");
            }

            children.Add(child);
        }

        return children;
    }

    private static List<KeptFixCoverage> ReadCovers(JsonElement element)
    {
        var covers = new List<KeptFixCoverage>();
        if (!element.TryGetProperty("covers", out var value))
        {
            return covers;
        }

        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxCovers)
        {
            throw new InvalidDataException("A kept fix has covered episodes that are not valid.");
        }

        var positions = new HashSet<int>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("episode", out var episodeElement))
            {
                throw new InvalidDataException("A kept fix has a covered episode that is not valid.");
            }

            var episode = ReadTarget(episodeElement);
            var position = OptionalNumber(item, "position");
            var start = OptionalSeconds(item, "start_seconds");
            var end = OptionalSeconds(item, "end_seconds");
            if (position is null or < 1 || !positions.Add(position.Value) || !episode.IsNamed || (start is { } from && end is { } to && to < from))
            {
                throw new InvalidDataException("A kept fix has a covered episode that is not valid.");
            }

            covers.Add(new KeptFixCoverage(episode, position.Value, start, end));
        }

        return covers;
    }

    /// <summary>A Wikidata item id: <c>Q</c> and digits.</summary>
    public static bool IsQid(string? value) =>
        value is { Length: > 1 and <= 20 } && value[0] == 'Q' && value.Skip(1).All(character => character is >= '0' and <= '9');

    private static string RequiredString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidDataException($"A kept fix is missing '{name}'.");

    private static int? OptionalNumber(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 0
            ? number
            : throw new InvalidDataException($"A kept fix has a '{name}' that is not a whole number.");
    }

    private static double? OptionalSeconds(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds >= 0
            ? seconds
            : throw new InvalidDataException($"A kept fix has a '{name}' that is not a time.");
    }

    /// <summary>The fixes of a <c>data/fixes.json</c> entry: an object with a <c>fixes</c> array. A fingerprint and kind pair may appear once.</summary>
    public static List<KeptFix> ReadAll(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("fixes", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The backup's kept fixes are not in the shape this version expects.");
        }

        var fixes = new List<KeptFix>(array.GetArrayLength());
        var seen = new HashSet<(string, KeptFixKind)>();
        foreach (var element in array.EnumerateArray())
        {
            var fix = Read(element);
            if (!seen.Add((fix.Fingerprint, fix.Kind)))
            {
                throw new InvalidDataException("The backup keeps the same fix for the same file twice.");
            }

            fixes.Add(fix);
        }

        return fixes;
    }

    /// <summary>Writes the fixes as a <c>data/fixes.json</c> entry, ordered by fingerprint and kind so the same Library gives the same bytes.</summary>
    public static void WriteAll(Utf8JsonWriter writer, IReadOnlyList<KeptFix> fixes)
    {
        writer.WriteStartObject();
        writer.WriteStartArray("fixes");
        foreach (var fix in fixes.OrderBy(fix => fix.Fingerprint, StringComparer.Ordinal).ThenBy(fix => fix.Kind))
        {
            Write(writer, fix);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
