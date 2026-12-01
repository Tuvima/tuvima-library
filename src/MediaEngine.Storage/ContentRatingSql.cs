namespace MediaEngine.Storage;

/// <summary>The SQL that finds an item's rating the same way the display projection does: the work, then its show or album, then the file.</summary>
public static class ContentRatingSql
{
    /// <summary>
    /// A scalar expression for the rating of a work, given the SQL for its own id, its root work's id (the show for an
    /// episode, the work itself otherwise) and its media asset's id. Only built for profiles that have a limit.
    /// When an item carries both a rating and a certification, both come back ("PG|R") and the higher rank counts.
    /// Each lookup is an index seek on (entity_id, key), and the later levels only run when the earlier ones are empty.
    /// </summary>
    public static string Expression(string work, string root, string asset)
    {
        static string One(string id) =>
            $"(SELECT GROUP_CONCAT(NULLIF(TRIM(value), ''), '|') FROM canonical_values WHERE entity_id = {id} AND key IN ('content_rating', 'certification'))";
        return WithExplicit(work, root, asset, $"COALESCE({One(work)}, {One(root)}, {One(asset)})");
    }

    /// <summary>
    /// An item or series a person marked Explicit counts as adults-only, so no limit below "Everything" lets it through.
    /// Wraps a rating expression so every reader that feeds a content-limit check agrees on that.
    /// </summary>
    public static string WithExplicit(string work, string root, string asset, string rating)
    {
        static string Marked(string id) =>
            $"EXISTS (SELECT 1 FROM canonical_values WHERE entity_id = {id} AND key = 'explicit' AND value = 'true')";
        return $"CASE WHEN {Marked(work)} OR {Marked(root)} OR {Marked(asset)} THEN 'NC-17' ELSE {rating} END";
    }
}
