using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Backup;

/// <summary>
/// Reads the kept fixes of a Library (backup and restore spec D21, D22): the structural fixes a person made, each keyed by the
/// file's fingerprint (<c>media_assets.content_hash</c>) and naming its target by canonical id, never by a catalogue row id. It
/// reads five places: a locked or rejected match and a locked Series placement on a work, the episodes a file covers
/// (<c>media_asset_coverage</c> rows a person set by hand), an edition moved to another title (the editor's save record) and a locked or
/// rejected match on a show or album, which has no file of its own and so is kept by a few of the files under it (D27, D28). Only
/// original files are kept, and never a file in a Vault library. A fix that cannot be named without a row id (its target has no id)
/// is counted as left out rather than written. Fixes that came in with a restore and whose file has not returned are carried on, so
/// a backup taken before they apply does not lose them.
/// </summary>
internal sealed class KeptFixExporter
{
    /// <summary>The most ids kept for one title besides its Wikidata id, so a fix stays small.</summary>
    private const int OtherIdsKept = 3;

    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly TitleRecognitionReader _reader;
    private readonly Dictionary<string, KeptFixTarget> _episodeTargets = new(StringComparer.Ordinal);
    private int _leftOut;

    public KeptFixExporter(SqliteConnection connection, SqliteTransaction transaction, TitleRecognitionReader reader)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    /// <summary>Fixes left out because the file is in a Vault library, or its target has no id to name it by.</summary>
    public int LeftOut => _leftOut;

    /// <summary>Every kept fix in the Library, ordered by fingerprint and kind.</summary>
    public List<KeptFix> Read(CancellationToken ct)
    {
        var fixes = new List<KeptFix>();
        ReadMatches(fixes, ct);
        ReadSeriesPlacements(fixes, ct);
        ReadCoverage(fixes, ct);
        ReadEditionMoves(fixes, ct);
        ReadParentMatches(fixes, ct);
        ReadPending(fixes, ct);
        return [.. fixes.OrderBy(fix => fix.Fingerprint, StringComparer.Ordinal).ThenBy(fix => fix.Kind)];
    }

    private void ReadMatches(List<KeptFix> fixes, CancellationToken ct)
    {
        var rows = _reader.Query(
            """
            SELECT ma.content_hash, ma.id, w.wikidata_qid, w.wikidata_match_source, w.wikidata_match_locked, w.wikidata_rejected_qids_json
            FROM works w
            JOIN editions e ON e.work_id = w.id
            JOIN media_assets ma ON ma.edition_id = e.id
            WHERE ma.rendition_purpose = 'Original'
              AND (w.wikidata_match_locked = 1
                   OR COALESCE(TRIM(w.wikidata_rejected_qids_json), '') NOT IN ('', '[]', 'null'))
            ORDER BY ma.content_hash
            """);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (!Admit(row[0], row[1], out var fingerprint))
            {
                continue;
            }

            var rejected = ParseRejected(TitleRecognitionReader.Text(row[5]));
            if (rejected is null)
            {
                // The stored list is not readable, so the choice cannot be kept as it was; it is counted, not guessed.
                _leftOut++;
                continue;
            }

            var isLocked = row[4] is long lockedFlag && lockedFlag == 1;
            if (!isLocked && rejected.Count == 0)
            {
                continue; // nothing a person chose is left in the stored list
            }

            var qid = TitleRecognitionReader.NullIfBlank(TitleRecognitionReader.Text(row[2]));
            var ids = qid is not null && KeptFixJson.IsQid(qid)
                ? new Dictionary<string, string>(StringComparer.Ordinal) { [KeptFixTarget.WikidataIdType] = qid }
                : new Dictionary<string, string>(StringComparer.Ordinal);
            var source = TitleRecognitionReader.NullIfBlank(TitleRecognitionReader.Text(row[3]));
            fixes.Add(KeptFix.ForMatch(
                fingerprint,
                KeptFixTarget.FromIds(ids),
                isLocked,
                source is { Length: <= 40 } ? source : null,
                rejected));
        }
    }

    private void ReadSeriesPlacements(List<KeptFix> fixes, CancellationToken ct)
    {
        var rows = _reader.Query(
            """
            SELECT ma.content_hash, ma.id, w.collection_id
            FROM works w
            JOIN editions e ON e.work_id = w.id
            JOIN media_assets ma ON ma.edition_id = e.id
            WHERE ma.rendition_purpose = 'Original' AND w.series_placement_locked = 1
            ORDER BY ma.content_hash
            """);
        var seriesTargets = new Dictionary<string, KeptFixTarget?>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (!Admit(row[0], row[1], out var fingerprint))
            {
                continue;
            }

            // A person who chose "not in a Series" locks a work with no Series: that choice has no target to name.
            KeptFixTarget? series = null;
            if (row[2] is byte[] collectionId)
            {
                var key = Convert.ToHexString(collectionId);
                if (!seriesTargets.TryGetValue(key, out series))
                {
                    var ids = _reader.ReadIdsOfCollection(collectionId);
                    series = ids is { Count: > 0 } ? KeptFixTarget.FromIds(CapIds(ids)) : null;
                    seriesTargets[key] = series;
                }

                if (series is null)
                {
                    _leftOut++;
                    continue;
                }
            }

            fixes.Add(KeptFix.ForSeriesPlacement(fingerprint, series));
        }
    }

    private void ReadCoverage(List<KeptFix> fixes, CancellationToken ct)
    {
        // A file whose coverage a person set by hand keeps every row of it (the rows the Engine added next to theirs too),
        // because the set is what they chose; a file the Engine alone worked out is rebuilt by a rescan.
        var rows = _reader.Query(
            """
            SELECT ma.content_hash, ma.id, c.work_id, c.position, c.start_seconds, c.end_seconds
            FROM media_asset_coverage c
            JOIN media_assets ma ON ma.id = c.asset_id
            WHERE ma.rendition_purpose = 'Original'
              AND c.asset_id IN (SELECT asset_id FROM media_asset_coverage WHERE source = 'manual')
            ORDER BY ma.content_hash, c.position
            """);
        foreach (var group in rows.GroupBy(row => TitleRecognitionReader.Text(row[0]), StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var first = group.First();
            if (!Admit(first[0], first[1], out var fingerprint))
            {
                continue;
            }

            var covers = new List<KeptFixCoverage>();
            var nameable = true;
            foreach (var row in group)
            {
                var episode = row[2] is byte[] workId ? EpisodeTarget(workId) : null;
                if (episode is null || !episode.IsNamed || TitleRecognitionReader.Int(row[3]) is not { } position)
                {
                    nameable = false;
                    break;
                }

                covers.Add(new KeptFixCoverage(episode, position, TitleRecognitionReader.Real(row[4]), TitleRecognitionReader.Real(row[5])));
            }

            if (!nameable || covers.Count > KeptFixJson.MaxCovers)
            {
                _leftOut++;
                continue;
            }

            fixes.Add(KeptFix.ForEpisodeCoverage(fingerprint, covers));
        }
    }

    private void ReadEditionMoves(List<KeptFix> fixes, CancellationToken ct)
    {
        // The editor keeps a record of each move it saved. Only the latest move of a file counts, and only while the file is still
        // where that move put it (a later change of any other kind has since made the record stale).
        var rows = _reader.Query(
            """
            SELECT ma.content_hash, ma.id, item.target_work_id, item.source_work_id, e.work_id
            FROM media_editor_commit_items item
            JOIN media_editor_commits receipt ON receipt.operation_token = item.operation_token
            JOIN media_assets ma ON ma.id = item.asset_id
            JOIN editions e ON e.id = ma.edition_id
            WHERE ma.rendition_purpose = 'Original'
            ORDER BY ma.content_hash, receipt.committed_at DESC, item.operation_token DESC
            """);
        string? lastHash = null;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var hash = TitleRecognitionReader.Text(row[0]);
            if (string.Equals(hash, lastHash, StringComparison.Ordinal))
            {
                continue; // an older move of the same file
            }

            lastHash = hash;
            if (row[2] is not byte[] target || row[3] is not byte[] source || row[4] is not byte[] current
                || !target.AsSpan().SequenceEqual(current) || target.AsSpan().SequenceEqual(source))
            {
                continue;
            }

            if (!Admit(row[0], row[1], out var fingerprint))
            {
                continue;
            }

            var destination = EpisodeTarget(target);
            if (destination is null || !destination.IsNamed)
            {
                _leftOut++;
                continue;
            }

            fixes.Add(KeptFix.ForEditionMove(fingerprint, destination));
        }
    }

    /// <summary>
    /// A show or album (a top work with works under it) whose match a person locked or whose rejected ids they kept. It has no file of its own,
    /// so it is kept by up to <see cref="KeptFix.MaxChildFiles"/> of the files under it, spread from the first to the last in their order (D27).
    /// Only the Wikidata id is kept as the target: that id is what the lock chose. Placement and covers are not kept at this level (D28).
    /// </summary>
    private void ReadParentMatches(List<KeptFix> fixes, CancellationToken ct)
    {
        var parents = _reader.Query(
            """
            SELECT w.id, w.wikidata_qid, w.wikidata_match_locked, w.wikidata_rejected_qids_json
            FROM works w
            WHERE w.parent_work_id IS NULL
              AND EXISTS (SELECT 1 FROM works child WHERE child.parent_work_id = w.id)
              AND (w.wikidata_match_locked = 1
                   OR COALESCE(TRIM(w.wikidata_rejected_qids_json), '') NOT IN ('', '[]', 'null'))
            ORDER BY w.id
            """);
        foreach (var parent in parents)
        {
            ct.ThrowIfCancellationRequested();
            if (parent[0] is not byte[] parentId)
            {
                continue;
            }

            var rejected = ParseRejected(TitleRecognitionReader.Text(parent[3]));
            if (rejected is null)
            {
                _leftOut++;
                continue;
            }

            var isLocked = parent[2] is long lockedFlag && lockedFlag == 1;
            if (!isLocked && rejected.Count == 0)
            {
                continue;
            }

            var files = ReadFilesUnder(parentId);
            if (files.Count == 0 || _reader.IsWithheld(CatalogueTarget.Work, parentId))
            {
                // No file to pin the fix to, or a Vault title: a show or album is never named without a file in a backup.
                _leftOut++;
                continue;
            }

            var qid = TitleRecognitionReader.NullIfBlank(TitleRecognitionReader.Text(parent[1]));
            var ids = qid is not null && KeptFixJson.IsQid(qid)
                ? new Dictionary<string, string>(StringComparer.Ordinal) { [KeptFixTarget.WikidataIdType] = qid }
                : new Dictionary<string, string>(StringComparer.Ordinal);
            fixes.Add(KeptFix.ForParentMatch(KeptFixTarget.FromIds(ids), isLocked, rejected, Spread(files)));
        }
    }

    /// <summary>
    /// The fingerprints of the original files under a show or album (an episode of a season of a show, a track of an album), in the order a person
    /// reads them: season, then number. A file in a Vault library, or with no valid fingerprint, is left out.
    /// </summary>
    private List<string> ReadFilesUnder(byte[] parentId)
    {
        var rows = _reader.Query(
            """
            SELECT ma.content_hash, ma.id
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            WHERE ma.rendition_purpose = 'Original'
              AND (w.parent_work_id = $parent OR p.parent_work_id = $parent)
            ORDER BY CASE WHEN p.parent_work_id = $parent THEN COALESCE(p.ordinal, 0) ELSE 0 END, COALESCE(w.ordinal, 0), ma.content_hash
            """,
            ("$parent", parentId));
        var files = new List<string>();
        foreach (var row in rows)
        {
            var fingerprint = (TitleRecognitionReader.Text(row[0]) ?? string.Empty).ToLowerInvariant();
            if (KeptFixJson.IsFingerprint(fingerprint)
                && row[1] is byte[] assetId
                && !_reader.IsWithheld(CatalogueTarget.MediaAsset, assetId)
                && !files.Contains(fingerprint, StringComparer.Ordinal))
            {
                files.Add(fingerprint);
            }
        }

        return files;
    }

    /// <summary>Up to five files spread over the list: the first, the middle, the last, and one between each, so one lost or changed file rarely loses the fix.</summary>
    private static IEnumerable<string> Spread(List<string> files)
    {
        if (files.Count <= KeptFix.MaxChildFiles)
        {
            return files;
        }

        var last = files.Count - 1;
        return Enumerable.Range(0, KeptFix.MaxChildFiles)
            .Select(slot => (int)Math.Round(slot * last / (double)(KeptFix.MaxChildFiles - 1), MidpointRounding.AwayFromZero))
            .Distinct()
            .Select(index => files[index]);
    }

    private void ReadPending(List<KeptFix> fixes, CancellationToken ct)
    {
        // Fixes brought in by a restore whose file is not in the Library yet, and fixes put off because what they name is not in the Library
        // yet (deferred_at: WP8 tries them again after the file's hydration). Once the file is back and a fix is applied, the catalogue
        // itself says what it is (and whether the person has since changed it), so only these two sorts are carried on.
        var rows = _reader.Query(
            """
            SELECT k.fix_json FROM kept_fixes k
            WHERE k.deferred_at IS NOT NULL
               OR NOT EXISTS (SELECT 1 FROM media_assets ma WHERE ma.content_hash = k.fingerprint)
            ORDER BY k.fingerprint, k.kind
            """);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var pending = KeptFixJson.FromJson(TitleRecognitionReader.Text(row[0]) ?? string.Empty);

            // The catalogue's own reading of the same file and kind wins: a backup never names one fix twice.
            if (!fixes.Any(fix => fix.Fingerprint == pending.Fingerprint && fix.Kind == pending.Kind))
            {
                fixes.Add(pending);
            }
        }
    }

    /// <summary>True when the file may have a fix kept: it has a fingerprint and is not in a Vault library.</summary>
    private bool Admit(object? hash, object? assetId, out string fingerprint)
    {
        fingerprint = (TitleRecognitionReader.Text(hash) ?? string.Empty).ToLowerInvariant();
        if (!KeptFixJson.IsFingerprint(fingerprint) || assetId is not byte[] id)
        {
            _leftOut++;
            return false;
        }

        if (_reader.IsWithheld(CatalogueTarget.MediaAsset, id))
        {
            // A Vault title is never named in a backup, not even by a fingerprint.
            _leftOut++;
            return false;
        }

        return true;
    }

    /// <summary>
    /// An episode or any other work named by its ids, its top parent's ids and its numbers. A show's season is the position of the
    /// episode's own parent when that parent has a parent of its own.
    /// </summary>
    private KeptFixTarget? EpisodeTarget(byte[] workId)
    {
        var key = Convert.ToHexString(workId);
        if (_episodeTargets.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var own = _reader.ReadIdsOfWork(workId);
        if (own is null)
        {
            return null;
        }

        var ordinal = (int?)null;
        var chain = new List<(byte[] Id, int? Ordinal)>();
        byte[]? next = workId;
        for (var depth = 0; next is not null && depth < 4; depth++)
        {
            var rows = _reader.Query("SELECT ordinal, parent_work_id FROM works WHERE id = $id", ("$id", next));
            if (rows.Count == 0)
            {
                break;
            }

            var position = TitleRecognitionReader.Int(rows[0][0]);
            if (depth == 0)
            {
                ordinal = position;
            }

            chain.Add((next, position));
            next = rows[0][1] as byte[];
        }

        var parentIds = new Dictionary<string, string>(StringComparer.Ordinal);
        int? parentOrdinal = null;
        if (chain.Count > 1)
        {
            parentIds = _reader.ReadIdsOfWork(chain[^1].Id) ?? parentIds;
            parentOrdinal = chain.Count > 2 ? chain[1].Ordinal : null;
        }

        // An episode or track is named by its parent's ids and its numbers ("show + numbers"); its own Wikidata id is kept as a second
        // way in, but its other ids add size and no recognition. A title with no parent, or no number, keeps all its ids.
        var named = chain.Count > 1 && parentIds.Count > 0 && ordinal is not null;
        var ownIds = CapIds(own);
        if (named)
        {
            ownIds = ownIds.Where(pair => pair.Key == KeptFixTarget.WikidataIdType).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }

        var target = new KeptFixTarget(ownIds, CapIds(parentIds), parentOrdinal, ordinal);
        _episodeTargets[key] = target;
        return target;
    }

    /// <summary>The Wikidata id and at most a few other ids, in a fixed order, so a fix stays small and the same Library gives the same bytes.</summary>
    private static Dictionary<string, string> CapIds(IReadOnlyDictionary<string, string> ids)
    {
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ids.TryGetValue(KeptFixTarget.WikidataIdType, out var qid) && KeptFixJson.IsQid(qid))
        {
            kept[KeptFixTarget.WikidataIdType] = qid;
        }

        foreach (var pair in ids
                     .Where(pair => pair.Key != KeptFixTarget.WikidataIdType
                         && pair.Key.Length is > 0 and <= 40
                         && pair.Key.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
                         && pair.Value.Length is > 0 and <= 200)
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                     .Take(OtherIdsKept))
        {
            kept[pair.Key] = pair.Value;
        }

        return kept;
    }

    /// <summary>The Wikidata ids in a stored rejected list (a JSON array of text); null when the stored text is not such a list.</summary>
    private static List<string>? ParseRejected(string? json)
    {
        var rejected = new List<string>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return rejected;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Null)
            {
                return rejected;
            }

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } qid && KeptFixJson.IsQid(qid) && !rejected.Contains(qid, StringComparer.Ordinal))
                {
                    rejected.Add(qid);
                }
            }
        }
        catch (JsonException)
        {
            // Not a list: the caller counts the fix as left out instead of keeping a guess.
            return null;
        }

        return [.. rejected.Take(KeptFixJson.MaxRejected)];
    }
}
