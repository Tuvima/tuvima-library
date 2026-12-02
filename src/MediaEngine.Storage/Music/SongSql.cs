namespace MediaEngine.Storage.Music;

/// <summary>The one definition of "a song the Library can play", as SQL, for the similar songs and radio reads.</summary>
public static class SongSql
{
    /// <summary>
    /// A Ready leaf Work of the Music library type that has at least one file outside a Vault library. It uses the shared Ready rule, so it
    /// never shows a song Home would not.
    /// </summary>
    public static string PlayableSongPredicate(string workAlias) => $"""
        {workAlias}.media_type = 'Music'
        AND {workAlias}.work_kind <> 'parent'
        AND {WorkReadinessSql.ReadyWorkPredicate(workAlias)}
        AND EXISTS (
            SELECT 1 FROM editions song_e
            INNER JOIN media_assets song_ma ON song_ma.edition_id = song_e.id
            WHERE song_e.work_id = {workAlias}.id AND {VaultSql.NotVaultAsset("song_ma.id")})
        """;
}
