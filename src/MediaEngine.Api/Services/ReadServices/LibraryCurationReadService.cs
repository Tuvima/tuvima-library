using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

/// <summary>
/// Typed read boundary for library curation. It owns GUID-BLOB SQL shape and
/// batches selected items so endpoint handlers do not perform N+1 lookups.
/// </summary>
public sealed class LibraryCurationReadService(IDatabaseConnection db) : ILibraryCurationReadService
{
    private readonly LibraryCurationReadRepository _reads = new(db);

    // Where each kind of title keeps its name (an episode or movie "title", a show's "show_name", and so on), best first.
    private static readonly string[] TitleKeys = ["title", "show_name", "season_title", "album", "series"];

    public async Task<IReadOnlyDictionary<Guid, BatchEditItemRead>> LoadBatchEditItemsAsync(
        IReadOnlyCollection<Guid> entityIds,
        IReadOnlyCollection<string> fieldKeys,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityIds);
        ArgumentNullException.ThrowIfNull(fieldKeys);
        ct.ThrowIfCancellationRequested();

        var ids = entityIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var keys = fieldKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, BatchEditItemRead>();
        }

        // 1. The selected id is a work or a media asset; either way the batch edits the work's presentation overrides.
        var selected = await _reads.FindSelectedWorksAsync(ids, ct).ConfigureAwait(false);
        if (selected.Count == 0)
        {
            return new Dictionary<Guid, BatchEditItemRead>();
        }

        var selectedWorkIds = selected.Select(row => row.WorkId).Distinct().ToArray();

        // 2. The chain above each work, nearest first, for values a work shows from its show, season or album.
        var ancestors = await _reads.FindAncestorsAsync(selectedWorkIds, ct).ConfigureAwait(false);

        var allWorkIds = selectedWorkIds.Concat(ancestors.Select(row => row.AncestorId)).Distinct().ToArray();

        // 3. Every record that can carry a value for a work: the work, its editions and their files.
        var owners = await _reads.FindOwnersAsync(allWorkIds, ct).ConfigureAwait(false);

        // 4. Stored presentation overrides. SQLite reads the JSON, so a malformed document simply has no entries.
        var overrides = new Dictionary<Guid, Dictionary<string, string>>();
        foreach (var row in await _reads.ReadOverridesAsync(allWorkIds, ct).ConfigureAwait(false))
        {
            if (!overrides.TryGetValue(row.WorkId, out var perWork))
            {
                perWork = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                overrides[row.WorkId] = perWork;
            }

            perWork[row.Key] = row.Value;
        }

        // 5. Provider data on those records for the requested fields (and the title, to name items).
        var ownerIds = owners.Select(row => row.OwnerId).Distinct().ToArray();
        var wantedKeys = keys.Concat(TitleKeys).Distinct(StringComparer.Ordinal).ToArray();
        var arrayRows = await _reads.ReadArrayValuesAsync(ownerIds, wantedKeys, ct).ConfigureAwait(false);
        var scalarRows = await _reads.ReadScalarValuesAsync(ownerIds, wantedKeys, ct).ConfigureAwait(false);

        var ownersByWork = owners
            .GroupBy(row => row.WorkId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(row => row.Rank).ThenBy(row => row.OwnerId).Select(row => row.OwnerId).ToList());
        var arraysByOwnerAndKey = arrayRows
            .GroupBy(row => (row.OwnerId, Key: row.Key.ToLowerInvariant()))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group.OrderBy(row => row.Ordinal).Select(row => row.Value.Trim()).ToList());
        var scalarsByOwnerAndKey = scalarRows
            .GroupBy(row => (row.OwnerId, Key: row.Key.ToLowerInvariant()))
            .ToDictionary(group => group.Key, group => group.First().Value.Trim());
        var ancestorsByWork = ancestors
            .GroupBy(row => row.WorkId)
            .ToDictionary(group => group.Key, group => group.OrderBy(row => row.Depth).Select(row => row.AncestorId).ToList());

        // What a work's own provider data says for a key: the first record (work, then edition, then file) that has any.
        IReadOnlyList<string> OwnValues(Guid workId, string key)
        {
            if (!ownersByWork.TryGetValue(workId, out var workOwners))
            {
                return [];
            }

            foreach (var ownerId in workOwners)
            {
                if (arraysByOwnerAndKey.TryGetValue((ownerId, key), out var array))
                {
                    return array;
                }

                if (scalarsByOwnerAndKey.TryGetValue((ownerId, key), out var scalar))
                {
                    return BatchEditFieldCatalog.TryGet(key, out var field) && field.Kind == BatchEditFieldKind.List
                        ? BatchEditFieldCatalog.ParseList(scalar)
                        : [scalar];
                }
            }

            return [];
        }

        string? OverrideOf(Guid workId, string key) =>
            overrides.TryGetValue(workId, out var perWork) && perWork.TryGetValue(key, out var value) ? value : null;

        IReadOnlyList<string> InheritedValues(Guid workId, string key)
        {
            if (!ancestorsByWork.TryGetValue(workId, out var chain))
            {
                return [];
            }

            foreach (var ancestorId in chain)
            {
                var stored = OverrideOf(ancestorId, key);
                if (!string.IsNullOrWhiteSpace(stored))
                {
                    return BatchEditFieldCatalog.TryGet(key, out var field) && field.Kind == BatchEditFieldKind.List
                        ? BatchEditFieldCatalog.ParseList(stored)
                        : [stored.Trim()];
                }

                var own = OwnValues(ancestorId, key);
                if (own.Count > 0)
                {
                    return own;
                }
            }

            return [];
        }

        var result = new Dictionary<Guid, BatchEditItemRead>();
        foreach (var row in selected)
        {
            var fields = new Dictionary<string, BatchEditFieldRead>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in keys)
            {
                fields[key] = new BatchEditFieldRead(
                    OverrideOf(row.WorkId, key),
                    OwnValues(row.WorkId, key),
                    InheritedValues(row.WorkId, key));
            }

            var title = OverrideOf(row.WorkId, "title");
            if (string.IsNullOrWhiteSpace(title))
            {
                title = TitleKeys.Select(key => OwnValues(row.WorkId, key).FirstOrDefault())
                    .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));
            }

            result[row.RequestedEntityId] = new BatchEditItemRead(
                row.RequestedEntityId,
                row.WorkId,
                row.MediaType,
                row.WorkKind,
                row.ParentWorkId is not null,
                title,
                fields);
        }

        return result;
    }

    public async Task<IReadOnlySet<Guid>> FindNonTitleIdsAsync(
        IReadOnlyCollection<Guid> entityIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityIds);
        ct.ThrowIfCancellationRequested();

        var ids = entityIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new HashSet<Guid>();
        }

        var found = await _reads.FindNonTitleIdsAsync(ids, ct).ConfigureAwait(false);
        return found.Select(row => row.Id).ToHashSet();
    }
}
