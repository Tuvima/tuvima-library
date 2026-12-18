using System.Net.Http.Json;
using MediaEngine.Contracts.Collections;
using MediaEngine.Web.Models.ViewDTOs;

namespace MediaEngine.Web.Services.Integration;

/// <summary>
/// Managed-collection catalogue operations exposed through <see cref="IEngineApiClient"/>.
/// Kept as a feature-focused partial so the established client contract remains stable.
/// </summary>
public sealed partial class EngineApiClient
{
    private static string AppendCollectionProfileQuery(string url, Guid? profileId)
    {
        if (!profileId.HasValue)
        {
            return url;
        }

        var separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return $"{url}{separator}profileId={profileId.Value:D}";
    }

    public async Task<List<ManagedCollectionViewModel>> GetManagedCollectionsAsync(
        Guid? profileId = null,
        CancellationToken ct = default)
    {
        try
        {
            var url = AppendCollectionProfileQuery("/collections/managed", profileId);
            var contracts = await _http.GetFromJsonAsync<List<ManagedCollectionDto>>(url, ct) ?? [];
            var collections = contracts.Select(ManagedCollectionViewModel.FromContract).ToList();
            foreach (var collection in collections)
            {
                if (collection.CoverArtworkUrl is not null)
                {
                    collection.CoverArtworkUrl = AbsoluteUrl(collection.CoverArtworkUrl);
                }

                if (collection.BackgroundArtworkUrl is not null)
                {
                    collection.BackgroundArtworkUrl = AbsoluteUrl(collection.BackgroundArtworkUrl);
                }

                if (collection.BannerArtworkUrl is not null)
                {
                    collection.BannerArtworkUrl = AbsoluteUrl(collection.BannerArtworkUrl);
                }

                if (collection.LogoArtworkUrl is not null)
                {
                    collection.LogoArtworkUrl = AbsoluteUrl(collection.LogoArtworkUrl);
                }
            }

            return collections;
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /collections/managed failed");
            LastError = ex.Message;
            return [];
        }
    }

    public async Task<bool> ChangeCollectionPresentationAsync(Guid id, CollectionPresentationChange change, CancellationToken ct = default)
    {
        using var response = await _http.PutAsJsonAsync($"/collections/{id:D}/presentation", change, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<Guid[]> GetHomeExclusionsAsync(CancellationToken ct = default) =>
        await GetAsync<Guid[]>("Removed from Home", "/collections/home/exclusions", ct: ct) ?? [];

    public async Task<bool> SetHomeExclusionAsync(Guid id, bool remove, CancellationToken ct = default)
    {
        using var response = await _http.PutAsync($"/collections/home/{id:D}?remove={remove}", null, ct);
        return response.IsSuccessStatusCode;
    }

    public Task<List<CollectionManagementCatalogViewModel>> GetCollectionCatalogAsync(Guid? profileId = null, CancellationToken ct = default) => ReadCatalogAsync(profileId, false, ct);

    public Task<List<CollectionManagementCatalogViewModel>> GetVisibilityCatalogAsync(Guid? profileId = null, CancellationToken ct = default) => ReadCatalogAsync(profileId, true, ct);

    private async Task<List<CollectionManagementCatalogViewModel>> ReadCatalogAsync(Guid? profileId, bool includeHidden, CancellationToken ct)
    {
        try
        {
            var url = AppendCollectionProfileQuery("/collections/catalog", profileId);
            if (includeHidden)
            {
                url += (url.Contains('?') ? "&" : "?") + "includeHidden=true";
            }

            var contracts = await _http.GetFromJsonAsync<List<CollectionManagementCatalogDto>>(url, ct) ?? [];
            var collections = contracts.Select(CollectionManagementCatalogViewModel.FromContract).ToList();
            foreach (var collection in collections)
            {
                NormalizeManagedCollectionArtwork(collection);
            }

            return collections;
        }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /collections/catalog failed");
            LastError = ex.Message;
            return [];
        }
    }

    public async Task<CollectionManagementCatalogViewModel?> GetCollectionSummaryAsync(
        Guid collectionId,
        Guid? profileId = null,
        CancellationToken ct = default)
    {
        try
        {
            var url = AppendCollectionProfileQuery($"/collections/{collectionId}/summary", profileId);
            var contract = await _http.GetFromJsonAsync<CollectionManagementCatalogDto>(url, ct);
            var collection = contract is null ? null : CollectionManagementCatalogViewModel.FromContract(contract);
            if (collection is not null)
            {
                NormalizeManagedCollectionArtwork(collection);
            }

            return collection;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET /collections/{CollectionId}/summary failed", collectionId);
            LastError = ex.Message;
            return null;
        }
    }

    private void NormalizeManagedCollectionArtwork(CollectionManagementCatalogViewModel collection)
    {
        if (collection.CoverArtworkUrl is not null)
        {
            collection.CoverArtworkUrl = AbsoluteUrl(collection.CoverArtworkUrl);
        }

        if (collection.BackgroundArtworkUrl is not null)
        {
            collection.BackgroundArtworkUrl = AbsoluteUrl(collection.BackgroundArtworkUrl);
        }

        if (collection.LogoArtworkUrl is not null)
        {
            collection.LogoArtworkUrl = AbsoluteUrl(collection.LogoArtworkUrl);
        }

        if (collection.Person?.HeadshotUrl is not null)
        {
            collection.Person.HeadshotUrl = AbsoluteUrl(collection.Person.HeadshotUrl);
        }

        foreach (var artworkItem in collection.ArtworkItems)
        {
            if (artworkItem.CoverUrl is not null)
            {
                artworkItem.CoverUrl = AbsoluteUrl(artworkItem.CoverUrl);
            }
        }
    }
}
