using MediaEngine.Api.Services;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Api.Services.Metadata.EditorScopeRules;
using ArtworkEditorEnvelope = MediaEngine.Contracts.Metadata.ArtworkEditorDto;
using ArtworkSlotEnvelope = MediaEngine.Contracts.Metadata.ArtworkSlotDto;
using ArtworkVariantEnvelope = MediaEngine.Contracts.Metadata.ArtworkVariantDto;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// Looks up the Wikidata label and aliases for a QID; an edition answers with its work's names. Moved out of
/// <c>MetadataEndpoints.cs</c> unchanged (health pass WP19).
/// </summary>
internal sealed class WikidataAliasService(Tuvima.Wikidata.WikidataReconciler? reconciler = null)
{
    public async Task<MetadataOutcome<WikidataAliasesResponse>> GetAsync(string qid, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(qid) || !qid.StartsWith("Q", StringComparison.OrdinalIgnoreCase))
        {
            return MetadataOutcome.BadRequest("qid must be a valid Wikidata QID starting with 'Q'.");
        }

        if (reconciler is null)
        {
            return new WikidataAliasesResponse(qid, null, Array.Empty<string>());
        }

        try
        {
            var entities = await reconciler.GetEntitiesAsync([qid], "en", ct);

            if (!entities.TryGetValue(qid, out var entity))
            {
                return new WikidataAliasesResponse(qid, null, Array.Empty<string>());
            }

            var resultLabel = entity.Label;
            var resultAliases = (IReadOnlyList<string>)(entity.Aliases ?? []);

            // Edition detection: if this QID is an edition/translation (has P629),
            // resolve the parent work and return the work's aliases instead.
            // Edition entities have sparse aliases; work entities carry the popular
            // names (e.g. "1984" is an alias on Q208460 the novel, not on the
            // audiobook edition entity).
            var props = await reconciler.GetPropertiesAsync(
                [qid], ["P629"], "en", ct);
            if (props.TryGetValue(qid, out var qidProps)
                && qidProps.TryGetValue("P629", out var p629Values)
                && p629Values.Count > 0)
            {
                // P629 value is an entity reference — extract the parent work QID.
                var p629Val = p629Values[0].Value;
                var workQid = p629Val?.EntityId ?? p629Val?.RawValue;
                if (workQid is not null)
                {
                    // Strip entity URI prefix if present.
                    var slashIdx = workQid.LastIndexOf('/');
                    if (slashIdx >= 0)
                    {
                        workQid = workQid[(slashIdx + 1)..];
                    }

                    if (workQid.StartsWith("Q", StringComparison.OrdinalIgnoreCase))
                    {
                        var workEntities = await reconciler.GetEntitiesAsync(
                            [workQid], "en", ct);
                        if (workEntities.TryGetValue(workQid, out var workEntity))
                        {
                            resultLabel = workEntity.Label;
                            resultAliases = (IReadOnlyList<string>)(workEntity.Aliases ?? []);
                        }
                    }
                }
            }

            return new WikidataAliasesResponse(
                qid,
                resultLabel,
                resultAliases);
        }
        catch (Exception)
        {
            return new WikidataAliasesResponse(qid, null, Array.Empty<string>());
        }
    }
}
