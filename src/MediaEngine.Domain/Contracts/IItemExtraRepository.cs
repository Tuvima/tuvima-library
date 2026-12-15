using MediaEngine.Domain.Models;

namespace MediaEngine.Domain.Contracts;

/// <summary>
/// The Extras found beside titles (Extras spec). Rows are keyed by file path and belong to an item folder. Every call uses a
/// short-lived connection. Paths compare without regard to case, as on Windows.
/// </summary>
public interface IItemExtraRepository
{
    /// <summary>Only documents and the requesting profile's own labels, before parent authorization.</summary>
    Task<IReadOnlyList<ItemExtra>> ListDocumentsAsync(Guid profileId, CancellationToken ct = default);

    Task SetDocumentTagAsync(Guid profileId, Guid extraId, string name, bool present, CancellationToken ct = default);

    /// <summary>Every Extra a person has not moved to an episode, in the given item folders, in display order.</summary>
    Task<IReadOnlyList<ItemExtra>> ListByItemFoldersAsync(IReadOnlyCollection<string> itemFolders, CancellationToken ct = default);

    /// <summary>Every row (Extras and moved-to-episode markers) in one item folder.</summary>
    Task<IReadOnlyList<ItemExtra>> ListAllInItemFolderAsync(string itemFolder, CancellationToken ct = default);

    /// <summary>The Extra with this id, or null (also null for a file a person moved to an episode).</summary>
    Task<ItemExtra?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>The row at this file path (any origin), or null.</summary>
    Task<ItemExtra?> GetByPathAsync(string filePath, CancellationToken ct = default);

    /// <summary>
    /// Makes the rule's Extras of one item folder match <paramref name="found"/>: new files are added, known files keep their id,
    /// and the values read from the folder and file names (inferred role, group, scope, shown-alongside, the title read from the file
    /// name, sizes and facts) are recomputed. Everything a person owns (own title and description, role, scope, shown-alongside, a group
    /// they chose, tags) is never changed by a pass. A group read from a folder is created here when the title has none of that name.
    /// Rule rows that are no longer found are removed, unless their file is in <paramref name="goneFiles"/> (no longer on disk): those
    /// keep their record as "File missing" (<see cref="ItemExtra.MissingSince"/>) and are dropped only once they have been missing since
    /// before <paramref name="purgeMissingBefore"/> (null never drops them). Rows a person decided (<see cref="ItemExtraOrigins.UserExtra"/>,
    /// <see cref="ItemExtraOrigins.UserEpisode"/>) are never added over, and follow the same missing rule when their file is gone.
    /// </summary>
    Task SyncItemFolderAsync(
        string itemFolder,
        IReadOnlyList<ItemExtra> found,
        IReadOnlyCollection<string> goneFiles,
        DateTimeOffset? purgeMissingBefore = null,
        CancellationToken ct = default);

    /// <summary>The groups of one root title, in their order, with how many files each holds.</summary>
    Task<IReadOnlyList<ExtraGroup>> ListGroupsAsync(string itemFolder, CancellationToken ct = default);

    /// <summary>The group of this name under the root title (ignoring case), created at the end of the order when there is none.</summary>
    Task<ExtraGroup> EnsureGroupAsync(string itemFolder, string name, CancellationToken ct = default);

    /// <summary>
    /// Renames a group. Returns false when the group does not exist or the root title already has another group of that name.
    /// </summary>
    Task<bool> RenameGroupAsync(Guid groupId, string newName, CancellationToken ct = default);

    /// <summary>Deletes a group; its files become ungrouped (a file whose folder names a group gets it back on the next pass). Returns false when there is no such group.</summary>
    Task<bool> DeleteGroupAsync(Guid groupId, CancellationToken ct = default);

    /// <summary>Sets the order of a root title's groups to the order of <paramref name="orderedGroupIds"/>; groups not listed follow in their old order.</summary>
    Task ReorderGroupsAsync(string itemFolder, IReadOnlyList<Guid> orderedGroupIds, CancellationToken ct = default);

    /// <summary>
    /// Changes the values a person owns on one supporting file. Returns the row as it now reads, or null when there is no such file.
    /// A role is stored as given: the caller checks it against the role list of the file's kind (<c>config/extras.json</c>).
    /// </summary>
    Task<ItemExtra?> UpdateOwnedAsync(Guid id, ExtraOwnedUpdate update, CancellationToken ct = default);

    /// <summary>The same change applied to many files in one step (the browser's bulk actions). Returns how many files exist and were changed.</summary>
    Task<int> UpdateOwnedManyAsync(IReadOnlyCollection<Guid> ids, ExtraOwnedUpdate update, CancellationToken ct = default);

    /// <summary>Adds or replaces the row at a file path with a person's decision (see <see cref="ItemExtraOrigins"/>).</summary>
    Task SetDecisionAsync(ItemExtra extra, CancellationToken ct = default);

    /// <summary>Removes the row at this file path. Returns true when a row was removed.</summary>
    Task<bool> RemoveByPathAsync(string filePath, CancellationToken ct = default);

    /// <summary>
    /// The supporting files whose title shown, description or file name contains every one of <paramref name="words"/> (ignoring case, for
    /// every letter, not only A to Z), A to Z by title, <paramref name="limit"/> at a time after skipping <paramref name="offset"/>. The
    /// caller applies the visibility of the title each file belongs to and asks for the next page when too few were visible.
    /// </summary>
    Task<IReadOnlyList<ItemExtra>> SearchAsync(IReadOnlyList<string> words, int limit, int offset = 0, CancellationToken ct = default);

    /// <summary>Removes the rows with these ids (and their tag links), whatever decided them. Ids that are not there are skipped. Returns how many were removed.</summary>
    Task<int> RemoveManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>
    /// Points a row at the new place of its file after the file was moved (a Belongs to change in a Managed folder). Everything a person
    /// set stays with the row. Returns false when there is no such row.
    /// <para>
    /// <paramref name="nowSitsIn"/> is the place the file now sits in on disk. When it is given the row becomes one a person decided
    /// (<see cref="ItemExtraOrigins.UserExtra"/>), so a rescan keeps it and the ingestion pipeline keeps claiming the file at its new
    /// place as an Extra even where the folder rules alone would not, and the place read from the folder is that place.
    /// </para>
    /// </summary>
    Task<bool> RelocateFileAsync(Guid id, string newFilePath, ExtraScope? nowSitsIn = null, CancellationToken ct = default);

    /// <summary>
    /// Puts rows back exactly as the snapshots show: the file path, origin, everything a person set (title, description, role, place,
    /// shown-alongside, group, tags) and the place read from the folder. Used to undo a staged save that failed after these rows changed.
    /// Rows that no longer exist are skipped. Returns how many were restored.
    /// </summary>
    Task<int> RestoreAsync(IReadOnlyCollection<ItemExtra> snapshots, CancellationToken ct = default);

    /// <summary>Removes every row whose item folder is this folder or inside it. Returns how many.</summary>
    Task<int> RemoveUnderFolderAsync(string folder, CancellationToken ct = default);

    /// <summary>Every item folder that has rows, for a full re-check.</summary>
    Task<IReadOnlyList<string>> ListItemFoldersAsync(CancellationToken ct = default);
}
