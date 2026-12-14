using MediaEngine.Domain;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Adapters;

public sealed partial class ReconciliationAdapter
{
    internal static bool IsExactOngoingRun(WikidataResolveRequest input, IReadOnlyList<string> types,
        IReadOnlyDictionary<string, string> ids) =>
        input is { MediaType: MediaType.Comics, IsComicRunLookup: true, IssueNumber: null, ComicVolume: { } volume }
            && volume.StartsWith("4050-", StringComparison.Ordinal)
            && types.Contains("Q7093850") && ids.GetValueOrDefault(BridgeIdKeys.ComicVineId) == volume;

    private async Task<bool> VerifyComicRunAsync(WikidataResolveRequest input, string qid, CancellationToken ct)
    {
        var statements = await BridgeEvidenceReader.ReadAsync(_reconciler!, qid, ["P5905", "P571", "P580", "P123", "P50"],
            input.FileLanguage ?? "en", ct).ConfigureAwait(false);
        if (statements is null)
        {
            return false;
        }

        var publishers = statements.GetValueOrDefault("P123") ?? [];
        var labels = publishers.Select(p => p.Value?.EntityLabel).OfType<string>().ToList();
        // Comic catalogues sometimes name the publishing house where Wikidata names the imprint.
        // Only follow explicit parent/owner relationships, one hop, on a publisher disagreement.
        if (input.ComicPublisher is { Length: > 0 } publisher && labels.Count > 0
            && !labels.Any(label => SamePublisher(publisher, label)))
        {
            var ids = publishers.Select(p => p.Value?.EntityId).OfType<string>().Distinct().Take(8).ToArray();
            var entities = await _reconciler!.GetEntitiesAsync(ids, false, input.FileLanguage ?? "en", ct);
            var parents = entities.Values.SelectMany(entity => entity.Claims
                    .Where(pair => pair.Key is "P749" or "P127").SelectMany(pair => pair.Value))
                .Select(c => c.Value?.EntityId).OfType<string>().Distinct().Take(16).ToArray();
            if (parents.Length > 0)
            {
                var owners = await _reconciler.Labels.GetBatchAsync(parents, input.FileLanguage ?? "en", cancellationToken: ct);
                labels.AddRange(owners.Values.OfType<string>());
            }
        }
        var sameWriter = !string.IsNullOrWhiteSpace(input.ComicWriter)
            && (statements.GetValueOrDefault("P50") ?? []).Any(c =>
                input.ComicWriter.Equals(c.Value?.EntityLabel, StringComparison.OrdinalIgnoreCase));
        return CompatibleRun(input.ComicVolume!, input.ComicStartYear, input.ComicPublisher,
            (statements.GetValueOrDefault("P5905") ?? []).Select(c => c.Value?.RawValue),
            (statements.GetValueOrDefault("P571") ?? []).Concat(statements.GetValueOrDefault("P580") ?? [])
                .Select(c => c.Value?.RawValue),
            labels, sameWriter);
    }

    // Inception and series start dates describe a run. Publication dates can describe later translations.
    internal static bool CompatibleRun(string volume, string? year, string? publisher,
        IEnumerable<string?> ids, IEnumerable<string?> starts, IEnumerable<string?> publishers, bool sameWriter = false)
    {
        var volumes = ids.Where(id => id?.StartsWith("4050-", StringComparison.Ordinal) == true).ToList();
        if (volumes.Count > 0 && !volumes.Contains(volume))
        {
            return false;
        }

        var years = starts.OfType<string>().Select(v => v.TrimStart('+').Split('-')[0])
            .Where(v => v.Length == 4 && v.All(char.IsAsciiDigit)).ToList();
        var labels = publishers.OfType<string>().Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        var publisherMatch = !string.IsNullOrWhiteSpace(publisher) && labels.Any(v => SamePublisher(v, publisher));
        if (year?.Length == 4 && years.Count > 0 && !years.Contains(year))
        {
            // A cover year can follow the on-sale year. Require both publisher and writer for that exception.
            return publisherMatch && sameWriter && int.TryParse(year, out var cover)
                && years.Any(v => int.TryParse(v, out var start) && start == cover - 1);
        }
        return string.IsNullOrWhiteSpace(publisher) || labels.Count == 0 || publisherMatch;
    }

    private static bool SamePublisher(string left, string right)
    {
        static string PublisherKey(string name) =>
            System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"\s+(comics|publishing)$", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return PublisherKey(left).Equals(PublisherKey(right), StringComparison.OrdinalIgnoreCase);
    }
}
