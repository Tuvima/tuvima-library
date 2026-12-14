using System.Data;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage.Details;

namespace MediaEngine.Application.Details.Internals;

internal static class CharacterAppearanceReader
{
    internal static IReadOnlyList<CharacterAppearance> Read(IDbConnection db, Guid workId,
        IReadOnlyList<Guid> assets, ViewerCatalogue viewer, CancellationToken ct, IReadOnlySet<Guid> reached)
    {
        if (!viewer.WorkIds.Contains(workId) || !reached.Contains(workId))
        {
            return [];
        }

        var source = AppearanceEvidenceReader.Read(db, assets.Where(viewer.CanSeeAsset).ToArray(), ct);
        var keys = source.Select(e => e.Identity).OfType<string>().Where(IsIdentity).Distinct().Take(200).ToArray();
        var aliases = AppearanceEvidenceReader.Aliases(db, keys, ct);
        string Resolve(string id) => aliases.GetValueOrDefault(id) is { } qid && IsIdentity(qid) ? qid : id;
        var groups = source.Where(e => !string.IsNullOrWhiteSpace(e.Name))
            .GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Keys: g.Select(e => e.Identity).OfType<string>().Where(IsIdentity).Select(Resolve).Distinct().ToArray()))
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        // Names are display labels only. Never join names, or resolve two conflicting IDs by popularity.
        var ids = groups.Where(g => g.Keys.Length == 1).Select(g => g.Keys[0]).ToArray();
        var searchIds = ids.Concat(aliases.Where(a => ids.Contains(a.Value)).Select(a => a.Key)).Distinct().ToArray();
        var candidates = AppearanceEvidenceReader.Find(db, searchIds, ct);
        var visible = candidates.Where(c => c.WorkId != workId && viewer.CanSeeAsset(c.AssetId)
            && viewer.WorkIds.Contains(c.WorkId) && reached.Contains(c.WorkId)).ToLookup(c => Resolve(c.Identity));
        return groups.Select(g => new CharacterAppearance(g.Name, g.Keys.Length != 1 ? [] :
            visible[g.Keys[0]].OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.WorkId)
                .DistinctBy(c => c.WorkId).Take(8).Select(c => new AppearanceTitle(c.WorkId, c.Title)).ToArray())).ToList();
    }

    private static bool IsIdentity(string key)
    {
        var digits = key.StartsWith("cv:", StringComparison.Ordinal) ? key[3..] : key.StartsWith('Q') ? key[1..] : "";
        return digits.Length is > 0 and <= 19 && digits[0] != '0' && digits.All(char.IsAsciiDigit);
    }
}
