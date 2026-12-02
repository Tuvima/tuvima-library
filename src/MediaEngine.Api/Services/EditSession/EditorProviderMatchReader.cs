using System.Data;
using MediaEngine.Application.EditSession;
using MediaEngine.Domain;
using MediaEngine.Storage;
using MediaEngine.Storage.EditSession;

namespace MediaEngine.Api.Services.EditSession;

/// <summary>
/// Reads whether items are matched to a provider by the Match tab's own rule (<see cref="EditorMatchRule.FindProviderSource"/>) without the Match
/// tab's lookups, so the editor's header can say the same thing before the Match tab is ever opened: a provider id on the item itself (its Work,
/// then its first file, <see cref="EditorFirstFileRule"/>), plus the show's id for a season or show, never for an episode. A Wikidata id alone does
/// not count, and nothing an episode could inherit from its show does. This is a separate answer from the family dropdown's mark.
/// </summary>
internal static class EditorProviderMatchReader
{
    /// <summary>One item to read: its Work id and its kind (<c>works.work_kind</c>).</summary>
    public readonly record struct Item(Guid WorkId, string WorkKind);

    /// <summary>The ids of the given items that are matched to a provider. <paramref name="rootWorkId"/> is the top of their tree (the show); a season or show borrows its id.</summary>
    public static HashSet<Guid> Read(IDbConnection connection, string mediaType, Guid rootWorkId, IReadOnlyCollection<Item> items) =>
        [.. ReadSources(connection, mediaType, rootWorkId, items).Where(pair => pair.Value.Source is not null).Select(pair => pair.Key)];

    /// <summary>What an item is matched to: the provider source by the Match tab's rule, and the Wikidata id the item (or, for a show's child, its show) carries.</summary>
    public readonly record struct MatchedTo(EditorMatchRule.ProviderSource? Source, string? WikidataQid);

    /// <summary>Per item, the provider source it is matched to (null when none) and its Wikidata id: what the header's links are built from.</summary>
    public static Dictionary<Guid, MatchedTo> ReadSources(IDbConnection connection, string mediaType, Guid rootWorkId, IReadOnlyCollection<Item> items)
    {
        var matched = new Dictionary<Guid, MatchedTo>();
        var hexes = items.Select(item => item.WorkId.ToString("N")).Append(rootWorkId.ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (items.Count == 0)
        {
            return matched;
        }

        var keys = EditorMatchRule.ProviderMatchKeys.Append(BridgeIdKeys.WikidataQid).ToArray();
        var workValues = ReadKeyValues(connection, hexes, keys);
        var firstFile = EditorProviderMatchReadRepository.QueryFirstFiles(connection, hexes).ToDictionary(row => row.WorkId, row => row.AssetId);
        var assetValues = ReadKeyValues(connection, firstFile.Values.Select(id => id.ToString("N")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), keys);

        var empty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var root = workValues.GetValueOrDefault(rootWorkId) ?? empty;
        var isTv = string.Equals(mediaType, "TV", StringComparison.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var work = workValues.GetValueOrDefault(item.WorkId) ?? empty;
            var asset = !EditorMatchRule.IsContainer(item.WorkKind) && firstFile.TryGetValue(item.WorkId, out var assetId) ? assetValues.GetValueOrDefault(assetId) : null;
            var own = EditorMatchRule.OwnValues(work, asset, item.WorkKind);
            var isEpisode = string.Equals(item.WorkKind, "child", StringComparison.OrdinalIgnoreCase);
            var qid = EditorMatchRule.Value(own, BridgeIdKeys.WikidataQid) ?? EditorMatchRule.Value(root, BridgeIdKeys.WikidataQid);
            matched[item.WorkId] = new MatchedTo(EditorMatchRule.FindProviderSource(mediaType, isTv, isEpisode, own, root), qid);
        }

        return matched;
    }

    // The newest non-empty value of each wanted key, per entity (the newest scoring wins, as in the Match tab's read).
    private static Dictionary<Guid, Dictionary<string, string>> ReadKeyValues(IDbConnection connection, string[] entityHexes, IReadOnlyList<string> keys)
    {
        var result = new Dictionary<Guid, Dictionary<string, string>>();
        if (entityHexes.Length == 0)
        {
            return result;
        }

        foreach (var row in EditorProviderMatchReadRepository.QueryKeyValues(connection, entityHexes, keys))
        {
            if (!result.TryGetValue(row.EntityId, out var map))
            {
                result[row.EntityId] = map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            map[row.Key] = row.Value;
        }

        return result;
    }
}
