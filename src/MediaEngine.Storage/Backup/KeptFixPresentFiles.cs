using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Backup;

/// <summary>What queuing the fixes of files already in the Library did, in counts.</summary>
/// <param name="Queued">Fixes put in the queue to be applied in the background (a show or album fix counts once).</param>
/// <param name="KeptCurrent">Fixes left unapplied because the file already held a different locked choice of its own (spec D31).</param>
/// <param name="AlreadyThere">Fixes the Library already holds exactly as the backup says; nothing is left to apply.</param>
public sealed record KeptFixQueueResult(int Queued, int KeptCurrent, int AlreadyThere);

/// <summary>
/// At the end of a restore (backup and restore spec D30, D31, D32), looks at every fix whose file is already in the Library and says what
/// happens to it. Nothing is re-fingerprinted: the fingerprint is the one the Library already holds in <c>media_assets.content_hash</c>.
/// <list type="bullet">
/// <item>The file has its own locked choice that differs from the fix: the Library keeps the current choice, the fix is dropped and counted.</item>
/// <item>The Library already says what the fix says: the fix is dropped; the catalogue holds it.</item>
/// <item>Otherwise the fix is marked as put off (<c>deferred_at</c>), which is all the retry service needs: it applies each put-off fix of a
///   present file through the same path as identification, a page at a time, so a restore onto a large Library never holds the Engine up.</item>
/// </list>
/// A fix whose file is not in the Library stays where it is, waiting for the file. A "locked choice" is the same thing the editor locks: a locked
/// match, a locked Series placement, coverage set by hand, an edition moved by the editor.
/// </summary>
internal sealed class KeptFixPresentFiles
{
    private enum Verdict
    {
        Apply,
        KeepCurrent,
        AlreadyThere,
    }

    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly TitleRecognitionReader _reader;
    private readonly KeptFixTargetFinder _finder;

    public KeptFixPresentFiles(SqliteConnection connection, SqliteTransaction transaction)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
        _reader = new TitleRecognitionReader(connection, transaction);
        _finder = new KeptFixTargetFinder(_reader);
    }

    /// <summary>Decides, for each fix in <paramref name="fixes"/> (already stored in <c>kept_fixes</c>), whether it is queued, left alone or dropped.</summary>
    public KeptFixQueueResult Queue(IReadOnlyList<KeptFix> fixes, DateTimeOffset now, CancellationToken ct)
    {
        var queuedAt = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        int queued = 0, keptCurrent = 0, alreadyThere = 0;
        foreach (var fix in fixes)
        {
            ct.ThrowIfCancellationRequested();
            var files = FilesOf(fix);
            var present = files.Where(IsPresent).ToList();
            if (present.Count == 0)
            {
                continue; // the file has not returned: the fix waits for it
            }

            var verdict = Judge(fix, present[0]);
            switch (verdict)
            {
                case Verdict.Apply:
                    foreach (var file in present)
                    {
                        Defer(file, fix.Kind, queuedAt);
                    }

                    queued++;
                    break;
                case Verdict.KeepCurrent:
                    DropAll(fix, files);
                    keptCurrent++;
                    break;
                default:
                    DropAll(fix, files);
                    alreadyThere++;
                    break;
            }
        }

        return new KeptFixQueueResult(queued, keptCurrent, alreadyThere);
    }

    private static IReadOnlyList<string> FilesOf(KeptFix fix) =>
        fix.Kind == KeptFixKind.ParentMatch && fix.ChildFingerprints.Count > 0 ? fix.ChildFingerprints : [fix.Fingerprint];

    private bool IsPresent(string fingerprint) =>
        _reader.Query("SELECT 1 FROM media_assets WHERE content_hash = $hash LIMIT 1", ("$hash", fingerprint)).Count > 0;

    private void Defer(string fingerprint, KeptFixKind kind, string queuedAt) =>
        Execute(
            "UPDATE kept_fixes SET deferred_at = COALESCE(deferred_at, $at) WHERE fingerprint = $hash AND kind = $kind",
            ("$at", queuedAt),
            ("$hash", fingerprint),
            ("$kind", KeptFixJson.KindName(kind)));

    private void DropAll(KeptFix fix, IReadOnlyList<string> files)
    {
        foreach (var file in files)
        {
            Execute(
                "DELETE FROM kept_fixes WHERE fingerprint = $hash AND kind = $kind",
                ("$hash", file),
                ("$kind", KeptFixJson.KindName(fix.Kind)));
        }
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private Verdict Judge(KeptFix fix, string fingerprint)
    {
        var asset = _reader.Query(
            """
            SELECT ma.id, e.work_id, w.parent_work_id, p.parent_work_id, w.media_type, w.wikidata_qid, w.wikidata_match_locked,
                   w.series_placement_locked, w.collection_id
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            WHERE ma.content_hash = $hash
            ORDER BY ma.id
            LIMIT 1
            """,
            ("$hash", fingerprint));
        if (asset.Count == 0 || asset[0][0] is not byte[] assetId || asset[0][1] is not byte[] workId)
        {
            return Verdict.Apply;
        }

        var row = asset[0];
        return fix.Kind switch
        {
            KeptFixKind.Match => JudgeMatch(fix, TitleRecognitionReader.Text(row[5]), row[6] is long locked && locked == 1),
            KeptFixKind.ParentMatch => JudgeParentMatch(fix, row[2] as byte[], row[3] as byte[]),
            KeptFixKind.SeriesPlacement => JudgeSeries(fix, row[7] is long placementLocked && placementLocked == 1, row[8] as byte[]),
            KeptFixKind.EpisodeCoverage => JudgeCoverage(fix, assetId),
            KeptFixKind.EditionMove => JudgeMove(fix, assetId, workId),
            _ => Verdict.Apply,
        };
    }

    /// <summary>A work that holds its own locked match keeps it unless the backup says exactly the same; a work with no lock takes the fix.</summary>
    private static Verdict JudgeMatch(KeptFix fix, string? currentQid, bool currentLocked)
    {
        if (!currentLocked)
        {
            return Verdict.Apply;
        }

        var fixQid = fix.Target is not null && fix.Target.Ids.TryGetValue(KeptFixTarget.WikidataIdType, out var found) ? found : null;
        var sameChoice = fix.Locked && string.Equals(NullIfBlank(currentQid), NullIfBlank(fixQid), StringComparison.Ordinal);
        return sameChoice ? Verdict.AlreadyThere : Verdict.KeepCurrent;
    }

    /// <summary>The show or album a file sits under is the top of its parents; a file with no parent has no show or album to judge, so the fix is queued (it is told plainly if none turns up).</summary>
    private Verdict JudgeParentMatch(KeptFix fix, byte[]? parentId, byte[]? grandparentId)
    {
        var top = grandparentId ?? parentId;
        if (top is null)
        {
            return Verdict.Apply;
        }

        var parent = _reader.Query("SELECT wikidata_qid, wikidata_match_locked FROM works WHERE id = $id", ("$id", top));
        return parent.Count == 0
            ? Verdict.Apply
            : JudgeMatch(fix, TitleRecognitionReader.Text(parent[0][0]), parent[0][1] is long locked && locked == 1);
    }

    private Verdict JudgeSeries(KeptFix fix, bool placementLocked, byte[]? currentShelf)
    {
        if (!placementLocked)
        {
            return Verdict.Apply;
        }

        if (fix.Target is null)
        {
            return currentShelf is null ? Verdict.AlreadyThere : Verdict.KeepCurrent; // the backup chose "not in a Series"
        }

        var currentIds = currentShelf is null ? null : _reader.ReadIdsOfCollection(currentShelf);
        var same = currentIds is not null && fix.Target.Ids.Any(pair => currentIds.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
        return same ? Verdict.AlreadyThere : Verdict.KeepCurrent;
    }

    private Verdict JudgeCoverage(KeptFix fix, byte[] assetId)
    {
        var current = _reader.Query(
            "SELECT work_id, position FROM media_asset_coverage WHERE asset_id = $asset AND source = 'manual' ORDER BY position",
            ("$asset", assetId));
        if (current.Count == 0)
        {
            return Verdict.Apply;
        }

        var wanted = fix.Covers.OrderBy(cover => cover.Position).ToList();
        var same = wanted.Count == current.Count;
        for (var i = 0; same && i < wanted.Count; i++)
        {
            var episode = _finder.FindWork(wanted[i].Episode);
            same = episode is not null
                && current[i][0] is byte[] work
                && work.AsSpan().SequenceEqual(episode)
                && TitleRecognitionReader.Int(current[i][1]) == wanted[i].Position;
        }

        return same ? Verdict.AlreadyThere : Verdict.KeepCurrent;
    }

    /// <summary>A move is the person's own choice only when the editor recorded it: a file merely filed under another title by the Library is not.</summary>
    private Verdict JudgeMove(KeptFix fix, byte[] assetId, byte[] currentWork)
    {
        var destination = fix.Target is null ? null : _finder.FindWork(fix.Target);
        if (destination is not null && destination.AsSpan().SequenceEqual(currentWork))
        {
            return Verdict.AlreadyThere;
        }

        var moved = _reader.Query(
            "SELECT 1 FROM media_editor_commit_items WHERE asset_id = $asset AND target_work_id = $work AND source_work_id <> target_work_id LIMIT 1",
            ("$asset", assetId),
            ("$work", currentWork));
        return moved.Count > 0 ? Verdict.KeepCurrent : Verdict.Apply;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
