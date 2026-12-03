using MediaEngine.Domain.Services;

namespace MediaEngine.Storage.Backup;

/// <summary>
/// Finds, in the live catalogue, the title or Series a kept fix names (backup and restore spec D22, D23). It never guesses: a target is
/// found only when exactly one row fits, so a fix is never pinned to the wrong title. A title is found by its Wikidata id first, then by its
/// other ids; an episode or track is also found by its parent's ids and its own numbers, and when both ways find something they must agree.
/// </summary>
internal sealed class KeptFixTargetFinder
{
    private readonly TitleRecognitionReader _reader;

    public KeptFixTargetFinder(TitleRecognitionReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    /// <summary>The one work the target names, or null when none or more than one fits.</summary>
    public byte[]? FindWork(KeptFixTarget target)
    {
        var byId = WorksByIds(target.Ids);
        var byPosition = target.ParentIds.Count > 0 && target.Ordinal is { } ordinal
            ? WorksAtPosition(WorksByIds(target.ParentIds), target.ParentOrdinal, ordinal)
            : [];

        var found = byId.Count > 0 && byPosition.Count > 0
            ? byId.Where(id => byPosition.Any(other => other.AsSpan().SequenceEqual(id))).ToList()
            : byId.Count > 0 ? byId : byPosition;
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>
    /// The one Series shelf (a ContentGroup collection) the target names, or null. Found by the Wikidata id first, then by the other ids
    /// (D22); the first id that finds any shelf of the work's media family decides. Shelves of another media family are left out first, so a
    /// book Series and an audiobook Series that share an id are not ambiguous for a book.
    /// </summary>
    public byte[]? FindSeries(KeptFixTarget target, string? workMediaType)
    {
        foreach (var (type, value) in target.Ids
                     .OrderBy(pair => pair.Key == KeptFixTarget.WikidataIdType ? 0 : 1)
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var rows = type == KeptFixTarget.WikidataIdType
                ? _reader.Query(
                    "SELECT id, media_type FROM collections WHERE collection_type = 'ContentGroup' AND wikidata_qid = $value ORDER BY id",
                    ("$value", value))
                : _reader.Query(
                    """
                    SELECT c.id, c.media_type FROM bridge_ids b JOIN collections c ON c.id = b.entity_id
                    WHERE c.collection_type = 'ContentGroup' AND b.id_type = $type AND b.id_value = $value ORDER BY c.id
                    """,
                    ("$type", type.Trim().ToLowerInvariant()),
                    ("$value", value));
            var shelves = rows
                .Where(row => workMediaType is null || SeriesPlacementRule.MediaMatches(TitleRecognitionReader.Text(row[1]), workMediaType))
                .Select(row => row[0])
                .OfType<byte[]>()
                .ToList();
            if (shelves.Count > 0)
            {
                return shelves.Count == 1 ? shelves[0] : null;
            }
        }

        return null;
    }

    /// <summary>
    /// The works found by the first id that finds any: the Wikidata id, then the other ids in a fixed order. Moving on to the next id only
    /// when one finds nothing keeps a title with one stale id from being lost, and a title that one id finds twice stays ambiguous.
    /// </summary>
    private List<byte[]> WorksByIds(IReadOnlyDictionary<string, string> ids)
    {
        foreach (var (type, value) in ids
                     .OrderBy(pair => pair.Key == KeptFixTarget.WikidataIdType ? 0 : 1)
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var rows = type == KeptFixTarget.WikidataIdType
                ? _reader.Query("SELECT id FROM works WHERE wikidata_qid = $value ORDER BY id", ("$value", value))
                : _reader.Query(LiveTitleResolver.WorksByBridgeIdSql, ("$type", type.Trim().ToLowerInvariant()), ("$value", value));
            var found = Distinct(rows);
            if (found.Count > 0)
            {
                return found;
            }
        }

        return [];
    }

    /// <summary>The works at a position under the given top parents: an episode of a season of a show, or a child numbered directly under its parent.</summary>
    private List<byte[]> WorksAtPosition(List<byte[]> parents, int? parentOrdinal, int ordinal)
    {
        var level = parents;
        if (parentOrdinal is { } season)
        {
            level = [];
            foreach (var parent in parents)
            {
                level.AddRange(Distinct(_reader.Query(
                    "SELECT id FROM works WHERE parent_work_id = $parent AND ordinal = $ordinal ORDER BY id",
                    ("$parent", parent),
                    ("$ordinal", (long)season))));
            }
        }

        var found = new List<byte[]>();
        foreach (var parent in level)
        {
            found.AddRange(Distinct(_reader.Query(
                "SELECT id FROM works WHERE parent_work_id = $parent AND ordinal = $ordinal ORDER BY id",
                ("$parent", parent),
                ("$ordinal", (long)ordinal))));
        }

        return found;
    }

    private static List<byte[]> Distinct(IEnumerable<object?[]> rows)
    {
        var found = new List<byte[]>();
        foreach (var row in rows)
        {
            if (row[0] is byte[] id && !found.Any(known => known.AsSpan().SequenceEqual(id)))
            {
                found.Add(id);
            }
        }

        return found;
    }
}
