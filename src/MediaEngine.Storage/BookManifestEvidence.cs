using System.Data;
using System.Globalization;
using Dapper;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;

namespace MediaEngine.Storage;

/// <summary>
/// Evidence for incoming books only. A title and a collection name are never a join key.
/// A verified, scoped ordinal is required even for a work ID. Without a work ID we also
/// require the exact title, series, and author of a separate verified sibling.
/// </summary>
internal static class BookManifestEvidence
{
    private sealed class Fact
    {
        public Guid WorkId { get; init; }
        public string Key { get; init; } = "";
        public string Value { get; init; } = "";
    }

    private sealed record Book(string? Qid, string? SeriesQid, string? Series, string? Title, string? Author, double Position);

    private static Dictionary<Guid, Book> Read(IDbConnection conn, IDbTransaction tx, IEnumerable<Guid> ids)
    {
        var result = new Dictionary<Guid, Book>();
        foreach (var chunk in ids.Distinct().Chunk(SqliteBatching.MaxParametersPerQuery))
        {
            var facts = conn.Query<Fact>("""
                -- readiness: manifest proof reads only explicit incoming and candidate work IDs before Ready
                WITH books AS (
                    SELECT id, wikidata_qid, external_identifiers
                    FROM works
                    WHERE id IN @ids AND media_type IN ('Books', 'Audiobooks')
                      AND COALESCE(series_placement_locked, 0) = 0 AND COALESCE(is_catalog_only, 0) = 0
                      AND COALESCE(ownership, 'Owned') <> 'Unowned'
                ), entities AS (
                    SELECT id AS work_id, id FROM books
                    UNION ALL
                    SELECT b.id, a.id FROM books b JOIN editions e ON e.work_id=b.id
                    JOIN media_assets a ON a.edition_id=e.id
                )
                SELECT id AS WorkId, 'wikidata_qid' AS Key, wikidata_qid AS Value FROM books
                UNION ALL
                SELECT id, 'wikidata_qid', json_extract(external_identifiers, '$.wikidata_qid') FROM books
                UNION ALL
                SELECT e.work_id, v.key, v.value FROM entities e JOIN canonical_values v ON v.entity_id=e.id
                WHERE v.key IN ('wikidata_qid','series_qid','series','series_position','title','author')
                UNION ALL
                SELECT e.work_id, v.key, v.value FROM entities e JOIN canonical_value_arrays v ON v.entity_id=e.id
                WHERE v.key='author' AND v.ordinal=0
                UNION ALL
                SELECT e.work_id, 'series_qid', v.value_qid FROM entities e JOIN canonical_value_arrays v ON v.entity_id=e.id
                WHERE v.key='series_placement';
                """, new { ids = chunk.Select(GuidSql.ToBlob).ToArray() }, tx);

            foreach (var work in facts.GroupBy(f => f.WorkId))
            {
                var values = work.Where(f => !string.IsNullOrWhiteSpace(f.Value))
                    .GroupBy(f => f.Key)
                    .ToDictionary(g => g.Key, g => g.Select(f => f.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                if (values.Any(pair => pair.Key != "series_position" && pair.Value.Length > 1))
                {
                    continue;
                }

                var numbers = (values.GetValueOrDefault("series_position") ?? [])
                    .Select(value => double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out var position) ? position : double.NaN).Distinct().ToArray();
                if (numbers.Length != 1 || !double.IsFinite(numbers[0]))
                {
                    continue;
                }

                string? Value(string key) => values.GetValueOrDefault(key)?.FirstOrDefault();
                result.Add(work.Key, new Book(Value("wikidata_qid"), Value("series_qid"), Value("series"),
                    Value("title"), Value("author"), numbers[0]));
            }
        }
        return result;
    }

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SeriesMatches(string? a, string? b) =>
        Same(a?.Replace(" & ", " and "), b?.Replace(" & ", " and "));

    private static bool Positioned(SeriesManifestItemRecord row, string seriesQid) =>
        row.MembershipScope == SeriesMembershipScopeNames.MainSequence && !row.IsCollection
        && !row.IsExpandedFromCollection && row.OrderSource == "SeriesOrdinal"
        && SeriesMediaFamily.Same(row.MediaType, SeriesMediaFamily.BookFormats)
        && row.ParsedOrdinal.HasValue && Same(row.SeriesQid, seriesQid) && Same(row.OrdinalScopeQid, seriesQid)
        && UniverseIdentityRule.NormaliseQid(row.ItemQid) is not null;

    private static bool Matches(Book book, SeriesManifestItemRecord item, string? series, IEnumerable<Book> siblings)
    {
        if (book.Position != item.ParsedOrdinal || book.SeriesQid is not null && !Same(book.SeriesQid, item.SeriesQid))
        {
            return false;
        }

        if (book.Qid is not null)
        {
            return Same(book.Qid, item.ItemQid);
        }

        return Same(book.Title, item.ItemLabel) && !SeriesMatches(book.Title, book.Series)
            && SeriesMatches(book.Series, series) && siblings.Any(other => Same(book.Author, other.Author));
    }

    // Check the new manifest before allocating a shelf. Reusing a provisional ID never changes
    // another work's shelf. An unrelated, locked or unverified member prevents promotion.
    internal static Guid? ProvisionalShelf(IDbConnection conn, IDbTransaction tx, string seriesQid,
        string label, BookShelfProof proof)
    {
        var items = proof.Items.Where(item => Positioned(item, seriesQid)).ToArray();
        var members = conn.Query<(Guid Shelf, Guid Work)>("""
            -- readiness: provisional shelf lookup must include its in-flight members before assigning its identity
            SELECT c.id, w.id FROM collections c JOIN works w ON w.collection_id=c.id
            WHERE c.collection_type='ContentGroup' AND c.media_type='Books'
              AND c.rule_hash LIKE 'local:books:%:author:%' AND NULLIF(c.wikidata_qid, '') IS NULL
              AND REPLACE(c.display_name, ' & ', ' and ') = REPLACE(@label, ' & ', ' and ') COLLATE NOCASE;
            """, new { label }, tx).AsList();
        if (members.Count == 0)
        {
            return null;
        }

        var books = Read(conn, tx, members.Select(m => m.Work).Append(proof.WorkId));
        if (!books.TryGetValue(proof.WorkId, out var incoming) || !Same(incoming.Qid, proof.WorkQid)
            || items.Count(item => Matches(incoming, item, label, [])) != 1)
        {
            return null;
        }

        var eligible = members.GroupBy(m => m.Shelf)
            .Where(g => g.All(member => books.TryGetValue(member.Work, out var book)
                && items.Count(item => Matches(book, item, label, [incoming])) == 1))
            .Select(g => g.Key).Take(2).ToArray();
        return eligible.Length == 1 ? eligible[0] : null;
    }

    private sealed class Slot
    {
        public Guid Shelf { get; init; }
        public string Label { get; init; } = "";
        public string Series { get; init; } = "";
        public string Item { get; init; } = "";
        public string Title { get; init; } = "";
        public Guid? Occupant { get; init; }
        public Guid? Sibling { get; init; }
        public string? SiblingQid { get; init; }
        public double? SiblingPosition { get; init; }
    }

    /// <summary>
    /// Fill a unique, still-missing manifest slot, never a work's identifier or shelf. The ordinary
    /// placement rule subsequently decides whether the book is placed on the resulting shelf.
    /// </summary>
    internal static void LinkIncoming(IDbConnection conn, IDbTransaction tx, Guid workId, Guid? expectedShelf = null)
    {
        if (!Read(conn, tx, [workId]).TryGetValue(workId, out var book))
        {
            return;
        }

        var rows = conn.Query<Slot>("""
            SELECT c.id AS Shelf, c.display_name AS Label, m.series_qid AS Series,
                   m.item_qid AS Item, m.item_label AS Title, m.linked_work_id AS Occupant,
                   a.linked_work_id AS Sibling, a.item_qid AS SiblingQid, a.parsed_ordinal AS SiblingPosition
            FROM series_manifest_items m
            JOIN collections c ON c.id=m.collection_id AND c.wikidata_qid=m.series_qid
            JOIN series_manifest_hydrations h ON h.collection_id=c.id AND h.series_qid=m.series_qid
            LEFT JOIN series_manifest_items a ON a.collection_id=c.id AND a.series_qid=m.series_qid
                AND a.ordinal_scope_qid=m.series_qid AND a.membership_scope='MainSequence'
                AND a.order_source='SeriesOrdinal' AND a.is_collection=0 AND a.is_expanded_from_collection=0
                AND a.linked_work_id IS NOT NULL AND a.linked_work_id<>@workId AND a.item_qid<>m.item_qid
            WHERE c.collection_type='ContentGroup' AND c.media_type='Books'
              AND h.manifest_source='Tuvima.Wikidata' AND m.media_type IN ('Books','Audiobooks')
              AND m.membership_scope='MainSequence' AND m.is_collection=0 AND m.is_expanded_from_collection=0
              AND m.ordinal_scope_qid=m.series_qid AND m.order_source='SeriesOrdinal' AND m.parsed_ordinal=@position
              AND ((@qid IS NOT NULL AND m.item_qid=@qid) OR (@qid IS NULL AND m.item_label=@title COLLATE NOCASE));
            """, new { workId, position = book.Position, qid = book.Qid, title = book.Title }, tx).AsList();
        if (rows.Count == 0)
        {
            return;
        }

        var siblings = Read(conn, tx, rows.Select(row => row.Sibling).OfType<Guid>());
        var candidates = rows.Where(row =>
        {
            if (UniverseIdentityRule.NormaliseQid(row.Item) is null)
            {
                return false;
            }

            if (book.SeriesQid is not null && !Same(book.SeriesQid, row.Series))
            {
                return false;
            }

            if (book.Qid is not null)
            {
                return Same(book.Qid, row.Item);
            }

            return SeriesMatches(book.Series, row.Label) && Same(book.Title, row.Title) && !SeriesMatches(book.Title, book.Series)
                && row.Sibling is Guid id && siblings.TryGetValue(id, out var sibling)
                && Same(sibling.Qid, row.SiblingQid) && sibling.Position == row.SiblingPosition
                && Same(sibling.Author, book.Author);
        }).DistinctBy(row => (row.Shelf, row.Item)).Take(2).ToArray();
        if (candidates.Length != 1 || candidates[0].Occupant.HasValue)
        {
            return;
        }

        var match = candidates[0];
        if (expectedShelf.HasValue && match.Shelf != expectedShelf)
        {
            return;
        }

        conn.Execute("""
            UPDATE series_manifest_items SET ownership_state='Owned', linked_work_id=@workId
            WHERE collection_id=@shelf AND item_qid=@item AND linked_work_id IS NULL AND ownership_state='Missing';
            """, new { workId, shelf = match.Shelf, item = match.Item }, tx);
    }
}
