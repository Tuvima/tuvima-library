using System.Net.Http.Json;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;

namespace MediaEngine.Web.Services.Integration;

public sealed partial class EngineApiClient
{
    public Task<IReadOnlyList<MediaDocumentDto>?> GetMediaDocumentsAsync(ViewScopeKind scope, string? search, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<MediaDocumentDto>>("GET /view/documents/attachments", "/view/documents/attachments",
            new Dictionary<string, string?> { ["scope"] = ScopeValue(scope), ["q"] = search?.Trim() }, ct: ct);

    public Task<bool> SetMediaDocumentTagAsync(ViewScopeKind scope, Guid extraId, MediaDocumentTagRequest request, CancellationToken ct = default) =>
        PutAsync("PUT /view/documents/attachments/{id}/tag", $"/view/documents/attachments/{extraId:D}/tag?scope={ScopeValue(scope)}", request, ct: ct);

    public Task<ViewDocumentCatalogueDto?> GetViewCatalogueAsync(
        ViewScopeKind? scope = null, Guid? scopeProfileId = null, IReadOnlyList<string>? kinds = null, CancellationToken ct = default)
    {
        var query = new List<string>();
        AddQuery(query, "scope", scope.HasValue ? ScopeValue(scope.Value) : null);
        AddQuery(query, "scopeProfileId", scope is { } scopeKind && scopeKind.CarriesProfileId() ? scopeProfileId?.ToString("D") : null);
        foreach (var kind in kinds ?? [])
        {
            AddQuery(query, "kind", kind);
        }

        var path = query.Count == 0 ? "/view/catalogue" : $"/view/catalogue?{string.Join('&', query)}";
        return GetAsync<ViewDocumentCatalogueDto>("GET /view/catalogue", path, ct: ct);
    }

    public Task<LocalAssetDocumentInfoDto?> GetViewDocumentDetailsAsync(
        Guid itemId, ViewScopeKind scope, Guid? scopeProfileId = null, CancellationToken ct = default) =>
        GetAsync<LocalAssetDocumentInfoDto>("GET /view/items/{id}/document-details", $"/view/items/{itemId:D}/document-details", new Dictionary<string, string?>
        {
            ["scope"] = ScopeValue(scope),
            ["scopeProfileId"] = scope.CarriesProfileId() ? scopeProfileId?.ToString("D") : null,
        }, ct: ct);

    public Task<ViewCatalogueResult<LocalAssetDocumentInfoDto>> UpdateViewDocumentDetailsAsync(
        Guid itemId, UpdateViewDocumentDetailsRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<LocalAssetDocumentInfoDto>(HttpMethod.Put, "PUT /view/items/{id}/document-details", $"/view/items/{itemId:D}/document-details", request, ct);

    public Task<ViewCatalogueResult<ViewTagDto>> CreateViewTagAsync(ViewCatalogueEntryRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewTagDto>(HttpMethod.Post, "POST /view/tags", "/view/tags", request, ct);
    public Task<ViewCatalogueResult<ViewTagDto>> UpdateViewTagAsync(Guid id, ViewCatalogueEntryRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewTagDto>(HttpMethod.Put, "PUT /view/tags/{id}", $"/view/tags/{id:D}", request, ct);
    public Task<ViewCatalogueResult<bool>> DeleteViewTagAsync(Guid id, CancellationToken ct = default) =>
        DeleteCatalogueAsync("DELETE /view/tags/{id}", $"/view/tags/{id:D}", ct);

    public Task<ViewCatalogueResult<ViewCorrespondentDto>> CreateViewCorrespondentAsync(ViewCatalogueEntryRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewCorrespondentDto>(HttpMethod.Post, "POST /view/correspondents", "/view/correspondents", request, ct);
    public Task<ViewCatalogueResult<ViewCorrespondentDto>> UpdateViewCorrespondentAsync(Guid id, ViewCatalogueEntryRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewCorrespondentDto>(HttpMethod.Put, "PUT /view/correspondents/{id}", $"/view/correspondents/{id:D}", request, ct);
    public Task<ViewCatalogueResult<bool>> DeleteViewCorrespondentAsync(Guid id, CancellationToken ct = default) =>
        DeleteCatalogueAsync("DELETE /view/correspondents/{id}", $"/view/correspondents/{id:D}", ct);

    public Task<ViewCatalogueResult<ViewDocumentTypeDto>> CreateViewDocumentTypeAsync(ViewCatalogueEntryRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewDocumentTypeDto>(HttpMethod.Post, "POST /view/document-types", "/view/document-types", request, ct);
    public Task<ViewCatalogueResult<ViewDocumentTypeDto>> UpdateViewDocumentTypeAsync(Guid id, ViewCatalogueEntryRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewDocumentTypeDto>(HttpMethod.Put, "PUT /view/document-types/{id}", $"/view/document-types/{id:D}", request, ct);
    public Task<ViewCatalogueResult<bool>> DeleteViewDocumentTypeAsync(Guid id, CancellationToken ct = default) =>
        DeleteCatalogueAsync("DELETE /view/document-types/{id}", $"/view/document-types/{id:D}", ct);

    public Task<ViewCatalogueResult<ViewDocumentFieldDto>> CreateViewDocumentFieldAsync(ViewDocumentFieldRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewDocumentFieldDto>(HttpMethod.Post, "POST /view/document-fields", "/view/document-fields", request, ct);
    public Task<ViewCatalogueResult<ViewDocumentFieldDto>> UpdateViewDocumentFieldAsync(Guid id, ViewDocumentFieldRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewDocumentFieldDto>(HttpMethod.Put, "PUT /view/document-fields/{id}", $"/view/document-fields/{id:D}", request, ct);
    public Task<ViewCatalogueResult<bool>> DeleteViewDocumentFieldAsync(Guid id, CancellationToken ct = default) =>
        DeleteCatalogueAsync("DELETE /view/document-fields/{id}", $"/view/document-fields/{id:D}", ct);

    public Task<ViewCatalogueResult<ViewItemsEditResultDto>> EditViewItemsAsync(ViewItemsEditSetRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewItemsEditResultDto>(HttpMethod.Post, "POST /view/items/edit", "/view/items/edit", request, ct);

    public Task<ViewCatalogueResult<ViewDocumentBulkResultDto>> BulkEditViewDocumentsAsync(
        ViewDocumentBulkRequest request, CancellationToken ct = default) =>
        SendCatalogueAsync<ViewDocumentBulkResultDto>(HttpMethod.Post, "POST /view/documents/bulk", "/view/documents/bulk", request, ct);

    public async Task<ViewDocumentExportResult> ExportViewDocumentsAsync(ViewAssetQueryOptions options, CancellationToken ct = default)
    {
        const string endpoint = "GET /view/documents/export";
        var query = new List<string>();
        AddQuery(query, "scope", ScopeValue(options.Scope));
        AddQuery(query, "scopeProfileId", options.Scope.CarriesProfileId() ? options.ScopeProfileId?.ToString("D") : null);
        AddQuery(query, "q", options.Search?.Trim());
        AddQuery(query, "lifecycle", options.Lifecycle);
        AddQuery(query, "galleryId", options.GalleryId?.ToString("D"));
        AddDocumentFilterQuery(query, options.Documents);
        AddAddedByQuery(query, options.AddedBy);
        AddSourceQuery(query, options.Sources);
        var path = query.Count == 0 ? "/view/documents/export" : $"/view/documents/export?{string.Join('&', query)}";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadViewErrorAsync(response, ct);
                await RecordHttpFailureAsync(endpoint, response, ct);
                return new ViewDocumentExportResult(null, string.Empty, false, error ?? "The list could not be exported.");
            }

            ClearFailure(endpoint);
            var truncated = response.Headers.TryGetValues("X-Tuvima-Export-Truncated", out var values)
                && values.Any(value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
            var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                ?? "documents.csv";
            return new ViewDocumentExportResult(await response.Content.ReadAsByteArrayAsync(ct), fileName, truncated);
        }
        catch (OperationCanceledException) { return new ViewDocumentExportResult(null, string.Empty, false, "The request was canceled."); }
        catch (Exception ex)
        {
            RecordExceptionFailure(endpoint, ex, true);
            return new ViewDocumentExportResult(null, string.Empty, false, "The Dashboard could not reach the Engine.");
        }
    }

    public async Task<string?> GetViewDocumentsSortAsync(CancellationToken ct = default) =>
        (await GetAsync<ViewDocumentsSortDto>("GET /view/preferences/documents-sort", "/view/preferences/documents-sort", ct: ct))?.Sort;

    public async Task<bool> SetViewDocumentsSortAsync(string? sort, CancellationToken ct = default)
    {
        const string endpoint = "PUT /view/preferences/documents-sort";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/view/preferences/documents-sort")
            {
                Content = JsonContent.Create(new ViewDocumentsSortDto(sort)),
            };
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) { await RecordHttpFailureAsync(endpoint, response, ct); return false; }
            ClearFailure(endpoint);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { RecordExceptionFailure(endpoint, ex, true); return false; }
    }

    public async Task<bool> GetViewDocumentsPicturesToPhotosAsync(CancellationToken ct = default) =>
        (await GetAsync<ViewDocumentsPicturesDto>("GET /view/preferences/documents-pictures", "/view/preferences/documents-pictures", ct: ct))?.ToPhotos ?? false;

    public async Task<bool> SetViewDocumentsPicturesToPhotosAsync(bool toPhotos, CancellationToken ct = default)
    {
        const string endpoint = "PUT /view/preferences/documents-pictures";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/view/preferences/documents-pictures")
            {
                Content = JsonContent.Create(new ViewDocumentsPicturesDto(toPhotos)),
            };
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) { await RecordHttpFailureAsync(endpoint, response, ct); return false; }
            ClearFailure(endpoint);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { RecordExceptionFailure(endpoint, ex, true); return false; }
    }

    /// <summary>Sends a change and returns the new value, or the Engine's own reason (such as "a tag named X already exists").</summary>
    private async Task<ViewCatalogueResult<T>> SendCatalogueAsync<T>(
        HttpMethod method, string endpoint, string path, object body, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadViewErrorAsync(response, ct);
                await RecordHttpFailureAsync(endpoint, response, ct);
                return new ViewCatalogueResult<T>(default, error);
            }

            ClearFailure(endpoint);
            var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
            return value is null
                ? new ViewCatalogueResult<T>(default, "The Engine returned nothing.")
                : new ViewCatalogueResult<T>(value);
        }
        catch (OperationCanceledException) { return new ViewCatalogueResult<T>(default, "The request was canceled."); }
        catch (Exception ex)
        {
            RecordExceptionFailure(endpoint, ex, true);
            return new ViewCatalogueResult<T>(default, "The Dashboard could not reach the Engine.");
        }
    }

    private async Task<ViewCatalogueResult<bool>> DeleteCatalogueAsync(string endpoint, string path, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, path);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadViewErrorAsync(response, ct);
                await RecordHttpFailureAsync(endpoint, response, ct);
                return new ViewCatalogueResult<bool>(false, error);
            }

            ClearFailure(endpoint);
            return new ViewCatalogueResult<bool>(true);
        }
        catch (OperationCanceledException) { return new ViewCatalogueResult<bool>(false, "The request was canceled."); }
        catch (Exception ex)
        {
            RecordExceptionFailure(endpoint, ex, true);
            return new ViewCatalogueResult<bool>(false, "The Dashboard could not reach the Engine.");
        }
    }

    public async Task<bool> GetViewMapBuiltInOnlyAsync(CancellationToken ct = default) =>
        (await GetAsync<ViewMapPreferenceDto>("GET /view/preferences/map", "/view/preferences/map", ct: ct))?.BuiltInOnly ?? false;

    public async Task<bool> SetViewMapBuiltInOnlyAsync(bool builtInOnly, CancellationToken ct = default)
    {
        const string endpoint = "PUT /view/preferences/map";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/view/preferences/map")
            {
                Content = JsonContent.Create(new ViewMapPreferenceDto(builtInOnly)),
            };
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) { await RecordHttpFailureAsync(endpoint, response, ct); return false; }
            ClearFailure(endpoint);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { RecordExceptionFailure(endpoint, ex, true); return false; }
    }

    public async Task<bool> GetViewReadWordsInPhotosAsync(CancellationToken ct = default) =>
        (await GetAsync<ViewPhotoWordsPreferenceDto>("GET /view/preferences/photo-words", "/view/preferences/photo-words", ct: ct))?.ReadWords ?? false;

    public async Task<bool> SetViewReadWordsInPhotosAsync(bool readWords, CancellationToken ct = default)
    {
        const string endpoint = "PUT /view/preferences/photo-words";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/view/preferences/photo-words")
            {
                Content = JsonContent.Create(new ViewPhotoWordsPreferenceDto(readWords)),
            };
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) { await RecordHttpFailureAsync(endpoint, response, ct); return false; }
            ClearFailure(endpoint);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { RecordExceptionFailure(endpoint, ex, true); return false; }
    }
}
