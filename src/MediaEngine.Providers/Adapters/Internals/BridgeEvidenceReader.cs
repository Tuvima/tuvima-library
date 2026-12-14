using Tuvima.Wikidata;

namespace MediaEngine.Providers.Adapters;

/// <summary>Read the statements used to verify a candidate independently of the names of linked items.</summary>
internal static class BridgeEvidenceReader
{
    internal static async Task<IReadOnlyDictionary<string, IReadOnlyList<WikidataClaim>>?> ReadAsync(
        WikidataReconciler reconciler, string qid, IReadOnlyList<string> properties, string language, CancellationToken ct)
    {
        // Use the reconciler's shared entity cache and batcher. GetPropertiesAsync also resolves every
        // class and qualifier label, and can lose the entire result if that secondary request fails.
        var entities = await reconciler.GetEntitiesAsync([qid], resolveEntityLabels: false, language, ct)
            .ConfigureAwait(false);
        if (!entities.TryGetValue(qid, out var entity))
        {
            return null;
        }

        var selected = entity.Claims.Where(p => properties.Contains(p.Key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        // P31 and the qualifiers used for ordering are compared by ID or ordinal. Only names that
        // can actually be consumed as credits or series labels belong in the label request.
        var names = selected.Where(p => p.Key is "P50" or "P86" or "P175" or "P179" or "P123")
            .SelectMany(p => p.Value).Select(c => c.Value)
            .OfType<WikidataValue>().Where(v => !string.IsNullOrWhiteSpace(v.EntityId)).ToArray();
        if (names.Length == 0)
        {
            return selected;
        }

        if (!await ResolveNamesAsync(names).ConfigureAwait(false))
        {
            // Retry only smaller, independent groups after a missing batch. No fan-out on
            // throttles, outages or cancellation. An unavailable series name must not
            // prevent us from checking a writer's name.
            foreach (var (property, claims) in selected)
            {
                if (property is not ("P50" or "P86" or "P175" or "P179" or "P123"))
                {
                    continue;
                }

                var group = claims.Select(c => c.Value).OfType<WikidataValue>()
                    .Where(v => !string.IsNullOrWhiteSpace(v.EntityId)).ToArray();
                if (group.Length > 0 && group.Length < names.Length)
                {
                    await ResolveNamesAsync(group).ConfigureAwait(false);
                }
            }
        }
        return selected;

        async Task<bool> ResolveNamesAsync(WikidataValue[] group)
        {
            var ids = group.Select(v => v.EntityId!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            try
            {
                var labels = await reconciler.Labels.GetBatchAsync(ids, language, cancellationToken: ct).ConfigureAwait(false);
                foreach (var value in group)
                {
                    value.EntityLabel = labels.GetValueOrDefault(value.EntityId!);
                }

                return true;
            }
            catch (WikidataProviderException ex) when (ex.Kind == WikidataFailureKind.NotFound)
            {
                return false;
            }
        }
    }
}
