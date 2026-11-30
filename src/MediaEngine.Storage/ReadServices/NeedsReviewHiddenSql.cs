namespace MediaEngine.Storage.ReadServices;

/// <summary>The condition the Needs Review list and its counts share to keep hidden review rows out.</summary>
internal static class NeedsReviewHiddenSql
{
    /// <summary>
    /// The SQL condition (for a <c>review_queue</c> row aliased <paramref name="alias"/>) that keeps a row out of the list: a Wikidata-only
    /// trigger on anything but a book or audiobook. Needs the query parameters <c>@hidden</c> and <c>@canonicalTypes</c>.
    /// </summary>
    public static string NotHiddenSql(string alias) => $"""
        ({alias}.trigger NOT IN @hidden OR EXISTS (
            SELECT 1 FROM works wcm -- readiness: media type lookup for a review row, not a display query
            WHERE wcm.media_type IN @canonicalTypes
              AND (wcm.id = {alias}.entity_id
                   OR wcm.id IN (SELECT e.work_id FROM media_assets mac JOIN editions e ON e.id = mac.edition_id WHERE mac.id = {alias}.entity_id))))
        """;
}
