using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Models;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// The values the collection rule editor offers for a field (autocomplete). Moved out of <c>CollectionEndpoints</c> unchanged
/// (health pass WP19).
/// </summary>
internal sealed class CollectionFieldValueService(
    ICollectionBrowseReadService browseReadService,
    IOptionsMonitor<IngestionOptions> ingestionOptions)
{
    public async Task<IReadOnlyList<string>> GetFieldValuesAsync(string field, string? q, int? limit, string? mediaTypes, CancellationToken ct)
    {
        var page = PagedRequest.From(null, limit, defaultLimit: 50);
        var values = await browseReadService.GetFieldValuesAsync(field, q, page.Limit, SplitMediaTypes(mediaTypes), ct);
        return values;
    }

    public async Task<CollectionOutcome<IReadOnlyList<CollectionRuleValueDto>>> GetEntityFieldValuesAsync(
        string field,
        string? q,
        int? limit,
        string? mediaTypes,
        CancellationToken ct)
    {
        var isGenericEntityField = StructuredDiscoveryFieldCatalog.IsEntityBacked(field);
        if (!isGenericEntityField
            && field is not ("person_qid" or "wikidata_franchise" or "library" or "in_collection"))
        {
            return CollectionOutcome.BadRequest("The requested collection field is not entity-backed.");
        }

        var page = PagedRequest.From(null, limit, defaultLimit: 100);
        if (field == "library")
        {
            // Library folders live in configuration, not the data store: offer each configured library by name.
            return CollectionOutcome.Ok<IReadOnlyList<CollectionRuleValueDto>>(ingestionOptions.CurrentValue.LibraryFolders
                .Where(library => !string.IsNullOrWhiteSpace(library.Id)
                    && (string.IsNullOrWhiteSpace(q) || library.Name.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)))
                .OrderBy(library => library.Name, StringComparer.OrdinalIgnoreCase)
                .Take(page.Limit)
                .Select(library => new CollectionRuleValueDto(library.Id, string.IsNullOrWhiteSpace(library.Name) ? library.Id : library.Name, 0, "Cross-media"))
                .ToList());
        }

        return CollectionOutcome.Ok(await browseReadService.GetEntityFieldValuesAsync(field, q, page.Limit, SplitMediaTypes(mediaTypes), ct));
    }

    /// <summary>The comma-separated media types a rule editor asks about, or null for every type.</summary>
    private static IReadOnlyList<string>? SplitMediaTypes(string? mediaTypes) =>
        string.IsNullOrWhiteSpace(mediaTypes) ? null : mediaTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
