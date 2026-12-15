namespace MediaEngine.Storage.Backup;

/// <summary>
/// The kind of catalogue row a column points at. A restore swaps such a column for recognition data (external ids,
/// running time, edition, file fingerprint) because catalogue row ids do not survive a rescan.
/// </summary>
public enum CatalogueTarget
{
    Work,
    Edition,
    MediaAsset,
    Collection,
    Person,
    LocalItem,

    /// <summary>A fictional thing (character, place) from Wikidata, recognised by its Wikidata id.</summary>
    FictionalEntity,

    /// <summary>
    /// An artwork asset a provider supplied, recognised by its outside identity (provider, source address, provider
    /// reference). An uploaded asset, or one with no source address and no provider reference, has no such identity.
    /// </summary>
    ArtworkAsset,

    /// <summary>A catalogue row whose kind depends on another column (for example an entity kind and id pair).</summary>
    Other,

    /// <summary>A supporting document identified relative to the original media alongside it.</summary>
    DocumentExtra,
}

/// <summary>A column of a kept table that holds the id of a catalogue row.</summary>
/// <param name="Column">The column name.</param>
/// <param name="Target">The kind of catalogue row it points at.</param>
public sealed record CatalogueReference(string Column, CatalogueTarget Target);

/// <summary>A JSON property removed, at any depth, from the JSON text in one column of a kept table.</summary>
/// <param name="Column">The column holding JSON text.</param>
/// <param name="Property">The property name to remove wherever it appears.</param>
public sealed record ExcludedJsonProperty(string Column, string Property);

/// <summary>
/// How a backup treats one data store table. Tables that mix kinds are split by column
/// (<see cref="CatalogueReferences"/>, <see cref="ExcludedColumns"/>) and by row (<see cref="KeepWhere"/>).
/// </summary>
/// <param name="Table">The table name.</param>
/// <param name="Kind">What the table holds.</param>
/// <param name="Reason">One plain sentence saying why the table has this kind.</param>
/// <param name="CatalogueReferences">
/// Columns of a Configuration or PersonalState table that point at catalogue rows. A Catalogue table may name them
/// only when it has a <see cref="CorrectionWhere"/> or the column is one of its <see cref="ChoiceColumns"/>. Empty for Transient.
/// </param>
/// <param name="ExcludedColumns">
/// Secret or machine-bound columns left out of a backup. A nullable column without a default is written as NULL; any
/// other is left out of the column list. A Catalogue table may name them only when it has a <see cref="CorrectionWhere"/>.
/// Empty for Transient.
/// </param>
/// <param name="OwnerColumn">
/// For PersonalState tables, the column that says whose state the row is (a profile or user id), so one profile's
/// state can be exported on its own. Null when the table has no owner column of its own, and for every other kind.
/// </param>
/// <param name="ChoiceColumns">
/// Columns where a person's own choice sits on a catalogue row (for example a favourite flag on a View item). The row
/// itself is rebuilt by a rescan; these columns are kept, for rows where a choice differs from its default, as a
/// reference to the row plus the choice values. Allowed on Catalogue tables, and on a Configuration table that has a
/// <see cref="KeepWhere"/>, where they apply to the rows the keep condition does NOT keep (for example collections the
/// Library built). Empty for every other kind.
/// </param>
/// <param name="CorrectionWhere">
/// Only on Catalogue tables: SQL predicate for rows a person made themselves (a title field they locked, a chapter
/// they renamed). Matching rows are kept whole, with their catalogue references turned into title references.
/// Null means the table keeps no corrections.
/// </param>
/// <param name="ChoiceGatedBy">
/// Choice columns that count only while a sibling flag column is set: the value is written only when the flag is
/// non-zero, otherwise as NULL (a value the Engine read itself is not a choice). Both columns must be in <see cref="ChoiceColumns"/>.
/// </param>
/// <param name="ChoiceRowReference">
/// For rules with <see cref="ChoiceColumns"/>: the column whose catalogue row the choice belongs to, when that is not
/// the row's own id (for example the choices on a View item's metadata row belong to the item named by <c>item_id</c>).
/// Null means the row's own <c>id</c>, with the table's own target.
/// </param>
/// <param name="KeepWhere">
/// Optional SQL predicate (over the table's own columns) for tables whose rows mix kinds; only matching rows are kept.
/// Null means every row is kept. Always null for Catalogue and Transient.
/// </param>
/// <param name="ExcludedJsonProperties">
/// JSON properties removed, at any depth, from JSON text columns of a kept table (for example a machine-encrypted
/// login inside a settings value). Empty for Catalogue and Transient.
/// </param>
/// <param name="PortableColumns">
/// Only on Configuration tables: columns protected with this computer's Data Protection key. The export writes them
/// readable (through <see cref="IBackupPortableValueCodec"/>) so any computer can use them after a restore.
/// </param>
public sealed record BackupTableRule(
    string Table,
    BackupDataKind Kind,
    string Reason,
    IReadOnlyList<CatalogueReference> CatalogueReferences,
    IReadOnlyList<string> ExcludedColumns,
    string? OwnerColumn,
    IReadOnlyList<string> ChoiceColumns,
    string? CorrectionWhere,
    IReadOnlyList<(string Column, string Flag)> ChoiceGatedBy,
    CatalogueReference? ChoiceRowReference,
    string? KeepWhere,
    IReadOnlyList<ExcludedJsonProperty> ExcludedJsonProperties,
    IReadOnlyList<string> PortableColumns);
