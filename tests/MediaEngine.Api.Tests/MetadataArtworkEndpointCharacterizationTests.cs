using System.Net;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what the metadata artwork Engine actions answer, write and announce today (health pass WP19, decision D2: a move changes
/// nothing). Each test runs a real route handler over a real temp data store, so it holds wherever the handler's logic lives. Written
/// before the logic moved out of <c>MetadataEndpoints.cs</c> and unchanged after.
/// </summary>
public sealed class MetadataArtworkEndpointCharacterizationTests : IDisposable
{
    private const string Prefix = MetadataEndpointHost.MetadataPrefix;
    private readonly MetadataEndpointHost _host = new();

    public void Dispose() => _host.Dispose();

    // ---- GET /metadata/{entityId}/artwork -------------------------------------------------------------------------------------

    [Fact]
    public async Task ArtworkEditor_ListsCoverBackgroundAndLogo_PreferredFirst_AndShowsTheCanonicalCoverWhenNoVariantHoldsIt()
    {
        var (workId, _) = _host.AddBook();
        var older = await SeedVariantAsync(workId, "CoverArt", "https://img/old.jpg", preferred: false, provider: "apple_books", created: DateTimeOffset.UtcNow.AddDays(-2));
        var newer = await SeedVariantAsync(workId, "CoverArt", "https://img/new.jpg", preferred: false, provider: "user_upload", created: DateTimeOffset.UtcNow.AddDays(-1));
        var preferred = await SeedVariantAsync(workId, "CoverArt", "https://img/chosen.jpg", preferred: true, provider: "tmdb", created: DateTimeOffset.UtcNow.AddDays(-3));
        await SeedCanonicalAsync(workId, MetadataFieldConstants.CoverUrl, "https://img/canonical.jpg");
        await SeedCanonicalAsync(workId, MetadataFieldConstants.CoverSource, "manual");

        var response = await _host.SendAsync("GET", $"{Prefix}/{{entityId:guid}}/artwork", new { entityId = workId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(workId, body.RootElement.GetProperty("entity_id").GetGuid());
        var slots = body.RootElement.GetProperty("slots").EnumerateArray().ToList();
        Assert.Equal(["CoverArt", "Background", "Logo"], slots.Select(slot => slot.GetProperty("asset_type").GetString()));
        var covers = slots[0].GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(
            [Guid.Empty, preferred, newer, older],
            covers.Select(variant => variant.GetProperty("id").GetGuid()));
        Assert.True(covers[0].GetProperty("is_preferred").GetBoolean());
        Assert.False(covers[0].GetProperty("can_delete").GetBoolean());
        Assert.Equal("Uploaded", covers[0].GetProperty("origin").GetString());
        Assert.Equal("https://img/canonical.jpg", covers[0].GetProperty("image_url").GetString());
        Assert.Equal($"/stream/artwork/{preferred}", covers[1].GetProperty("image_url").GetString());
        Assert.Equal("TMDB", covers[1].GetProperty("provider_name").GetString());
        Assert.Equal("Library Upload", covers[2].GetProperty("provider_name").GetString());
        Assert.Equal("Uploaded", covers[2].GetProperty("origin").GetString());
        Assert.Equal("Apple Books", covers[3].GetProperty("provider_name").GetString());
        Assert.Equal("Provider", covers[3].GetProperty("origin").GetString());
        Assert.Empty(slots[1].GetProperty("variants").EnumerateArray());
        Assert.Empty(slots[2].GetProperty("variants").EnumerateArray());
    }

    // ---- GET /metadata/{entityId}/artwork/{scopeId} ---------------------------------------------------------------------------

    [Fact]
    public async Task ScopedArtwork_ReturnsTheOwnersSlots_ForAScopeOfTheItem()
    {
        var (workId, _) = _host.AddBook();
        var variant = await SeedVariantAsync(workId, "CoverArt", "https://img/a.jpg", preferred: true, provider: "apple_books");

        var response = await _host.SendAsync("GET", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}", new { entityId = workId, scopeId = "BOOK" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(workId, body.RootElement.GetProperty("entity_id").GetGuid());
        var slots = body.RootElement.GetProperty("slots").EnumerateArray().ToList();
        Assert.Equal(["CoverArt", "Background", "Logo"], slots.Select(slot => slot.GetProperty("asset_type").GetString()));
        Assert.Equal(variant, Assert.Single(slots[0].GetProperty("variants").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ScopedArtwork_AnswersNotFound_ForAScopeTheItemDoesNotHave()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("GET", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}", new { entityId = workId, scopeId = "season" });

        Assert.Equal(404, response.Status);
        Assert.Equal($"Scope 'season' was not found for {workId}.", response.Detail);
    }

    // ---- POST /metadata/{entityId}/cover --------------------------------------------------------------------------------------

    [Fact]
    public async Task CoverUpload_RefusesARequestThatIsNotAForm()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("POST", $"{Prefix}/{{entityId:guid}}/cover", new { entityId = workId });

        Assert.Equal(400, response.Status);
        Assert.Equal("Expected multipart form data.", response.Detail);
    }

    [Theory]
    [InlineData(false, "image/png", 0, "No file provided.")]
    [InlineData(true, "image/png", 20 * 1024 * 1024 + 1, "Artwork files must be 20 MB or smaller.")]
    [InlineData(true, "image/gif", 0, "Only JPEG and PNG images are accepted.")]
    public async Task CoverUpload_RefusesAMissingOversizedOrWrongKindOfFile_WithThePlainReason(bool hasFile, string contentType, long length, string detail)
    {
        var (workId, _) = _host.AddBook();
        var file = hasFile ? MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), contentType, length == 0 ? null : length) : null;

        var response = await _host.SendAsync("POST", $"{Prefix}/{{entityId:guid}}/cover", new { entityId = workId }, file: file, multipart: true);

        Assert.Equal(400, response.Status);
        Assert.Equal(detail, response.Detail);
        Assert.Empty(_host.Exports.Calls);
    }

    [Fact]
    public async Task CoverUpload_StoresThePictureAsThePreferredCoverOfTheWork_SyncsTheCanonicalCover_AndLogsIt()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/cover", new { entityId = workId },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/png"), multipart: true);

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var variantId = body.RootElement.GetProperty("variant_id").GetGuid();
        Assert.Equal(workId, body.RootElement.GetProperty("entity_id").GetGuid());
        Assert.Equal("CoverArt", body.RootElement.GetProperty("asset_type").GetString());
        Assert.Equal($"/stream/artwork/{variantId}", body.RootElement.GetProperty("image_url").GetString());
        var stored = Assert.IsType<EntityAsset>(await new EntityAssetRepository(_host.Database).FindByIdAsync(variantId));
        Assert.Equal(workId.ToString(), stored.EntityId, ignoreCase: true);
        Assert.Equal("Work", stored.EntityType);
        Assert.Equal("CoverArt", stored.AssetTypeValue);
        Assert.Equal("user_upload", stored.SourceProvider);
        Assert.Equal("Work", stored.OwnerScope);
        Assert.True(stored.IsPreferred);
        Assert.True(stored.IsUserOverride);
        Assert.StartsWith(_host.LibraryRoot, stored.LocalImagePath, StringComparison.Ordinal);
        Assert.EndsWith(".png", stored.LocalImagePath, StringComparison.Ordinal);
        Assert.Equal(MetadataEndpointHost.TinyPng(), await File.ReadAllBytesAsync(stored.LocalImagePath!));
        Assert.Equal([$"reconcile Work {workId} CoverArt"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
        Assert.Equal($"/stream/artwork/{variantId}", await CanonicalAsync(workId, MetadataFieldConstants.CoverUrl));
        using var connection = _host.Database.CreateConnection();
        Assert.Equal(
            ("Cover art uploaded manually", "MediaAsset"),
            connection.QuerySingle<(string Detail, string EntityType)>(
                "SELECT detail, entity_type FROM system_activity WHERE entity_id = @workId;", new { workId }));
    }

    // ---- POST /metadata/{entityId}/artwork/{assetType} ------------------------------------------------------------------------

    [Fact]
    public async Task EntityArtworkUpload_RefusesAnUnknownKindOfPicture()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("POST", $"{Prefix}/{{entityId:guid}}/artwork/{{assetType}}", new { entityId = workId, assetType = "poster-x" });

        Assert.Equal(400, response.Status);
        Assert.Equal("Artwork type must be CoverArt, Background, or Logo.", response.Detail);
    }

    [Fact]
    public async Task EntityArtworkUpload_RefusesALogoThatIsNotPng()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{assetType}}", new { entityId = workId, assetType = "logo" },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/jpeg"), multipart: true);

        Assert.Equal(400, response.Status);
        Assert.Equal("Logo uploads must be PNG images.", response.Detail);
    }

    [Fact]
    public async Task EntityArtworkUpload_StoresABackgroundAsTheWorksPreferredBackground()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{assetType}}", new { entityId = workId, assetType = "background" },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/jpeg"), multipart: true);

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal("Background", body.RootElement.GetProperty("asset_type").GetString());
        var variantId = body.RootElement.GetProperty("variant_id").GetGuid();
        var stored = Assert.IsType<EntityAsset>(await new EntityAssetRepository(_host.Database).FindByIdAsync(variantId));
        Assert.Equal("Background", stored.AssetTypeValue);
        Assert.EndsWith(".jpg", stored.LocalImagePath, StringComparison.Ordinal);
        Assert.True(stored.IsPreferred);
        Assert.Equal($"/stream/artwork/{variantId}", await CanonicalAsync(workId, "background"));
        Assert.Equal([$"reconcile Work {workId} Background"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
    }

    // ---- POST /metadata/{entityId}/artwork/{scopeId}/{assetType} --------------------------------------------------------------

    [Fact]
    public async Task ScopedUpload_RefusesAnUnsupportedKindOfPicture_BeforeLookingAtTheScope()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}", new { entityId = workId, scopeId = "nope", assetType = "nonsense" });

        Assert.Equal(400, response.Status);
        Assert.Equal("Artwork type is not supported for scoped upload.", response.Detail);
    }

    [Fact]
    public async Task ScopedUpload_RefusesAScopeTheItemDoesNotHave()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}", new { entityId = workId, scopeId = "episode", assetType = "cover" });

        Assert.Equal(404, response.Status);
        Assert.Equal($"Scope 'episode' was not found for {workId}.", response.Detail);
    }

    [Fact]
    public async Task ScopedUpload_RefusesARequestThatIsNotAForm_AndASlotTheScopeDoesNotHave()
    {
        var (workId, _) = _host.AddBook();
        var pattern = $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}";

        var notAForm = await _host.SendAsync("POST", pattern, new { entityId = workId, scopeId = "book", assetType = "cover" });
        var wrongSlot = await _host.SendAsync(
            "POST", pattern, new { entityId = workId, scopeId = "book", assetType = "SeasonPoster" },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/png"), multipart: true);

        Assert.Equal("Expected multipart form data.", notAForm.Detail);
        Assert.Equal(400, wrongSlot.Status);
        Assert.Equal("SeasonPoster is not valid for the Book scope.", wrongSlot.Detail);
    }

    [Theory]
    [InlineData(false, "cover", "image/png", 0, "No file provided.")]
    [InlineData(true, "cover", "image/png", 20 * 1024 * 1024 + 1, "Artwork files must be 20 MB or smaller.")]
    [InlineData(true, "cover", "image/gif", 0, "Only JPEG and PNG images are accepted.")]
    [InlineData(true, "logo", "image/jpeg", 0, "Logo uploads must be PNG images.")]
    public async Task ScopedUpload_RefusesAMissingOversizedOrWrongKindOfFile_WithThePlainReason(
        bool hasFile, string assetType, string contentType, long length, string detail)
    {
        var (workId, _) = _host.AddBook();
        var file = hasFile ? MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), contentType, length == 0 ? null : length) : null;

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}", new { entityId = workId, scopeId = "book", assetType },
            file: file, multipart: true);

        Assert.Equal(400, response.Status);
        Assert.Equal(detail, response.Detail);
    }

    [Fact]
    public async Task ScopedUpload_StoresThePictureForTheScopesArtworkOwner_NamedByTheScopesLabel()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}", new { entityId = workId, scopeId = "Book", assetType = "Logo" },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/png"), multipart: true);

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(workId, body.RootElement.GetProperty("entity_id").GetGuid());
        Assert.Equal("book", body.RootElement.GetProperty("scope_id").GetString());
        Assert.Equal(workId, body.RootElement.GetProperty("owner_entity_id").GetGuid());
        Assert.Equal("Logo", body.RootElement.GetProperty("asset_type").GetString());
        var stored = Assert.IsType<EntityAsset>(await new EntityAssetRepository(_host.Database).FindByIdAsync(body.RootElement.GetProperty("variant_id").GetGuid()));
        Assert.Equal("Work", stored.EntityType);
        Assert.Equal("Book", stored.OwnerScope);
        Assert.Equal("user_upload", stored.SourceProvider);
        Assert.True(stored.IsPreferred);
        Assert.True(File.Exists(stored.LocalImagePath));
        Assert.Equal([$"reconcile Work {workId} Logo"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
        Assert.Equal($"/stream/artwork/{stored.Id}", await CanonicalAsync(workId, "logo"));
    }

    // ---- POST /metadata/{entityId}/artwork/{scopeId}/{assetType}/from-url -----------------------------------------------------

    [Fact]
    public async Task ScopedDownload_RefusesAnEmptyAddress_AndAnUnsupportedKind_AndASlotTheScopeDoesNotHave()
    {
        var (workId, _) = _host.AddBook();
        var pattern = $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}/from-url";

        var unsupported = await _host.SendAsync("POST", pattern, new { entityId = workId, scopeId = "book", assetType = "nonsense" }, json: new { image_url = "https://img/a.png" });
        var noAddress = await _host.SendAsync("POST", pattern, new { entityId = workId, scopeId = "book", assetType = "cover" }, json: new { image_url = " " });
        var wrongSlot = await _host.SendAsync("POST", pattern, new { entityId = workId, scopeId = "book", assetType = "EpisodeStill" }, json: new { image_url = "https://img/a.png" });

        Assert.Equal("Artwork type is not supported for scoped download.", unsupported.Detail);
        Assert.Equal("image_url is required.", noAddress.Detail);
        Assert.Equal("EpisodeStill is not valid for the Book scope.", wrongSlot.Detail);
        Assert.Empty(_host.Downloaded);
    }

    [Fact]
    public async Task ScopedDownload_ReportsADownloadThatFailed_AnEmptyPicture_AndAPictureOfTheWrongKind()
    {
        var (workId, _) = _host.AddBook();
        var pattern = $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}/from-url";
        var route = new { entityId = workId, scopeId = "book", assetType = "cover" };

        _host.Download = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        var failed = await _host.SendAsync("POST", pattern, route, json: new { image_url = "https://img/a.png" });
        _host.Download = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        var empty = await _host.SendAsync("POST", pattern, route, json: new { image_url = "https://img/a.png" });
        _host.Download = _ => Picture("image/gif");
        var wrongKind = await _host.SendAsync("POST", pattern, route, json: new { image_url = "https://img/a.png" });

        Assert.Equal(400, failed.Status);
        Assert.Equal("Failed to download image: 404 Not Found", failed.Detail);
        Assert.Equal("Downloaded image is empty.", empty.Detail);
        Assert.Equal("Only JPEG and PNG images are accepted.", wrongKind.Detail);
        Assert.Empty(_host.Exports.Calls);
    }

    [Fact]
    public async Task ScopedDownload_StoresTheDownloadedPictureAsThePreferredOneOfTheScopesOwner()
    {
        var (workId, _) = _host.AddBook();
        _host.Download = _ => Picture("image/png");

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}/from-url",
            new { entityId = workId, scopeId = "book", assetType = "background" }, json: new { image_url = "https://img/a.png" });

        Assert.Equal(200, response.Status);
        Assert.Equal(["https://img/a.png"], _host.Downloaded);
        using var body = response.Json();
        Assert.Equal("Background", body.RootElement.GetProperty("asset_type").GetString());
        var stored = Assert.IsType<EntityAsset>(await new EntityAssetRepository(_host.Database).FindByIdAsync(body.RootElement.GetProperty("variant_id").GetGuid()));
        Assert.Equal("Book", stored.OwnerScope);
        Assert.Equal("user_upload", stored.SourceProvider);
        Assert.True(stored.IsPreferred);
        Assert.Equal(MetadataEndpointHost.TinyPng(), await File.ReadAllBytesAsync(stored.LocalImagePath!));
        Assert.Equal([$"reconcile Work {workId} Background"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
    }

    // ---- POST /metadata/{entityId}/cover-from-url -----------------------------------------------------------------------------

    [Fact]
    public async Task CoverFromUrl_RefusesAnEmptyAddress_AndAFileThatIsNotKnown()
    {
        var (workId, assetId) = _host.AddBook();
        var pattern = $"{Prefix}/{{entityId:guid}}/cover-from-url";

        var noAddress = await _host.SendAsync("POST", pattern, new { entityId = assetId }, json: new { image_url = "" });
        var unknown = await _host.SendAsync("POST", pattern, new { entityId = workId }, json: new { image_url = "https://img/a.png" });

        Assert.Equal(400, noAddress.Status);
        Assert.Equal("image_url is required.", noAddress.Detail);
        Assert.Equal(404, unknown.Status);
        Assert.Equal($"Media asset {workId} not found.", unknown.Detail);
    }

    [Fact]
    public async Task CoverFromUrl_ReportsADownloadThatFailed_AnEmptyPicture_AndAPictureOfTheWrongKind()
    {
        var (_, assetId) = _host.AddBook();
        var pattern = $"{Prefix}/{{entityId:guid}}/cover-from-url";

        _host.Download = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        var failed = await _host.SendAsync("POST", pattern, new { entityId = assetId }, json: new { image_url = "https://img/a.png" });
        _host.Download = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        var empty = await _host.SendAsync("POST", pattern, new { entityId = assetId }, json: new { image_url = "https://img/a.png" });
        _host.Download = _ => Picture("image/gif");
        var wrongKind = await _host.SendAsync("POST", pattern, new { entityId = assetId }, json: new { image_url = "https://img/a.png" });

        Assert.Equal(400, failed.Status);
        Assert.StartsWith("Failed to download image: ", failed.Detail, StringComparison.Ordinal);
        Assert.Equal("Downloaded image is empty.", empty.Detail);
        Assert.Equal("Only JPEG and PNG images are accepted.", wrongKind.Detail);
        Assert.Empty(_host.Exports.Calls);
    }

    [Fact]
    public async Task CoverFromUrl_StoresThePictureAsThePreferredCover_WithItsMeasuredColoursAndSizes()
    {
        var (workId, assetId) = _host.AddBook();
        _host.Download = _ => Picture("image/png");

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/cover-from-url", new { entityId = assetId }, json: new { image_url = "https://img/a.png" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(assetId, body.RootElement.GetProperty("entity_id").GetGuid());
        var variantId = body.RootElement.GetProperty("variant_id").GetGuid();
        var stored = Assert.IsType<EntityAsset>(await new EntityAssetRepository(_host.Database).FindByIdAsync(variantId));
        Assert.Equal(stored.LocalImagePath, body.RootElement.GetProperty("cover_path").GetString());
        Assert.Equal(stored.PrimaryHex, body.RootElement.GetProperty("primary_hex").GetString());
        Assert.Equal(stored.AccentHex, body.RootElement.GetProperty("accent_hex").GetString());
        Assert.Equal(workId.ToString(), stored.EntityId, ignoreCase: true);
        Assert.Equal("Work", stored.EntityType);
        Assert.Equal("user_upload", stored.SourceProvider);
        Assert.True(stored.IsPreferred);
        Assert.True(File.Exists(stored.LocalImagePath));
        Assert.Equal([$"reconcile Work {workId} CoverArt"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
        Assert.Equal($"/stream/artwork/{variantId}", await CanonicalAsync(workId, MetadataFieldConstants.CoverUrl));
    }

    // ---- PUT /metadata/artwork/{variantId}/preferred --------------------------------------------------------------------------

    [Fact]
    public async Task PreferredArtwork_MakesTheChosenVariantTheOne_AndSyncsTheCanonicalCoverAndTheExport()
    {
        var (workId, _) = _host.AddBook();
        var first = await SeedVariantAsync(workId, "CoverArt", "https://img/1.jpg", preferred: true, provider: "tmdb");
        var second = await SeedVariantAsync(workId, "CoverArt", "https://img/2.jpg", preferred: false, provider: "apple_books");

        var response = await _host.SendAsync("PUT", $"{Prefix}/artwork/{{variantId:guid}}/preferred", new { variantId = second });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(second, body.RootElement.GetProperty("variant_id").GetGuid());
        Assert.Equal("CoverArt", body.RootElement.GetProperty("asset_type").GetString());
        Assert.Equal("https://img/2.jpg", body.RootElement.GetProperty("image_url").GetString());
        var repo = new EntityAssetRepository(_host.Database);
        Assert.True((await repo.FindByIdAsync(second))!.IsPreferred);
        Assert.True((await repo.FindByIdAsync(second))!.IsUserOverride);
        Assert.False((await repo.FindByIdAsync(first))!.IsPreferred);
        Assert.Equal($"/stream/artwork/{second}", await CanonicalAsync(workId, MetadataFieldConstants.CoverUrl));
        Assert.Equal([$"reconcile Work {workId} CoverArt"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
    }

    // ---- DELETE /metadata/artwork/{variantId} ---------------------------------------------------------------------------------

    [Fact]
    public async Task DeleteArtwork_RemovesTheVariantAndItsOwnFile_AndPromotesTheNextOneWhenThePreferredWasDeleted()
    {
        var (workId, _) = _host.AddBook();
        var local = Path.Combine(_host.LibraryRoot, "upload.png");
        await File.WriteAllBytesAsync(local, MetadataEndpointHost.TinyPng());
        var preferred = await SeedVariantAsync(workId, "CoverArt", "https://img/1.jpg", preferred: true, provider: "user_upload", localPath: local, created: DateTimeOffset.UtcNow);
        var next = await SeedVariantAsync(workId, "CoverArt", "https://img/2.jpg", preferred: false, provider: "tmdb", created: DateTimeOffset.UtcNow.AddDays(-1));
        await SeedVariantAsync(workId, "CoverArt", "https://img/3.jpg", preferred: false, provider: "tmdb", created: DateTimeOffset.UtcNow.AddDays(-2));

        var response = await _host.SendAsync("DELETE", $"{Prefix}/artwork/{{variantId:guid}}", new { variantId = preferred });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(preferred, body.RootElement.GetProperty("variant_id").GetGuid());
        Assert.Equal("CoverArt", body.RootElement.GetProperty("asset_type").GetString());
        Assert.Equal(next, body.RootElement.GetProperty("preferred_variant_id").GetGuid());
        Assert.False(File.Exists(local));
        var repo = new EntityAssetRepository(_host.Database);
        Assert.Null(await repo.FindByIdAsync(preferred));
        Assert.True((await repo.FindByIdAsync(next))!.IsPreferred);
        Assert.Equal($"/stream/artwork/{next}", await CanonicalAsync(workId, MetadataFieldConstants.CoverUrl));
        Assert.Equal([$"reconcile Work {workId} CoverArt"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DeleteArtwork_OfTheLastVariant_ClearsTheCanonicalCoverAndTheExport()
    {
        var (workId, _) = _host.AddBook();
        var only = await SeedVariantAsync(workId, "CoverArt", "https://img/1.jpg", preferred: true, provider: "tmdb");
        await SeedCanonicalAsync(workId, MetadataFieldConstants.CoverUrl, "https://img/1.jpg");

        var response = await _host.SendAsync("DELETE", $"{Prefix}/artwork/{{variantId:guid}}", new { variantId = only });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("preferred_variant_id").ValueKind);
        Assert.Null(await CanonicalAsync(workId, MetadataFieldConstants.CoverUrl));
        Assert.Equal([$"clear Work {workId} CoverArt"], _host.Exports.Calls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DeleteArtwork_KeepsAProvidersFileOnDisk_AndLeavesTheOtherPreferredAloneWhenAnUnpreferredOneGoes()
    {
        var (workId, _) = _host.AddBook();
        var local = Path.Combine(_host.LibraryRoot, "provider.png");
        await File.WriteAllBytesAsync(local, MetadataEndpointHost.TinyPng());
        var preferred = await SeedVariantAsync(workId, "CoverArt", "https://img/1.jpg", preferred: true, provider: "tmdb");
        var other = await SeedVariantAsync(workId, "CoverArt", "https://img/2.jpg", preferred: false, provider: "tmdb", localPath: local);

        var response = await _host.SendAsync("DELETE", $"{Prefix}/artwork/{{variantId:guid}}", new { variantId = other });

        Assert.Equal(200, response.Status);
        Assert.True(File.Exists(local));
        using var body = response.Json();
        Assert.Equal(preferred, body.RootElement.GetProperty("preferred_variant_id").GetGuid());
        Assert.True((await new EntityAssetRepository(_host.Database).FindByIdAsync(preferred))!.IsPreferred);
    }

    // ---- POST /metadata/{entityId}/artwork/{scopeId}/refresh-provider ---------------------------------------------------------

    [Fact]
    public async Task RefreshProviderArtwork_SkipsAScopeThatHasNoProviderPicture()
    {
        var workId = _host.World.Work("Videos", "standalone", "Holiday clip");
        _host.AddFile(workId, "clip.mp4");

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "video" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal("Skipped", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("unsupported_scope", body.RootElement.GetProperty("skipped_reason").GetString());
        Assert.Equal("Provider artwork refresh is not available for this artwork scope.", body.RootElement.GetProperty("message").GetString());
        Assert.Equal("Videos", body.RootElement.GetProperty("media_type").GetString());
        Assert.Empty(_host.Images.Refreshed);
    }

    [Fact]
    public async Task RefreshProviderArtwork_SkipsAnItemWithNoCoverAddressFromItsProvider()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "book" });

        using var body = response.Json();
        Assert.Equal("missing_cover_url", body.RootElement.GetProperty("skipped_reason").GetString());
        Assert.Equal("retail_provider", body.RootElement.GetProperty("provider").GetString());
        Assert.Empty(_host.Images.Refreshed);
    }

    [Fact]
    public async Task RefreshProviderArtwork_AnswersNotFound_ForAScopeTheItemDoesNotHave_AndWhenTheResourceCheckRefuses()
    {
        var (workId, _) = _host.AddBook();
        var pattern = $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider";

        var noScope = await _host.SendAsync("POST", pattern, new { entityId = workId, scopeId = "season" });
        _host.Evaluator.AllowOnlyTheFirst = 1; // the route's own entry check passes, the action's own scope check refuses
        var refused = await _host.SendAsync("POST", pattern, new { entityId = workId, scopeId = "book" });

        Assert.Equal(404, noScope.Status);
        Assert.Equal($"Scope 'season' was not found for {workId}.", noScope.Detail);
        Assert.Equal(404, refused.Status);
        Assert.Equal("Artwork scope was not found.", refused.Detail);
        Assert.Empty(_host.Images.Refreshed);
    }

    // ---- the resource checks that refuse part-way through: the same answer as the checks made before the move ----------------------

    [Fact]
    public async Task RefreshProviderArtwork_AnswersNotFound_WhenTheScopeCheckPassesButTheFileCheckRefuses()
    {
        var workId = _host.World.Work("Movies", "standalone", "Alien");
        var assetId = _host.AddFile(workId, "alien.mkv");
        await SeedCanonicalAsync(workId, BridgeIdKeys.TmdbId, "348");
        await SeedCanonicalAsync(assetId, "wikidata_qid", "Q103569");
        _host.Evaluator.AllowOnlyTheFirst = 2; // the route's own entry check and the action's scope check pass; the file check refuses

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "item" });

        Assert.Equal(3, _host.Evaluator.Calls);
        Assert.Equal(404, response.Status);
        Assert.Equal("Artwork scope was not found.", response.Detail);
        Assert.Empty(_host.Images.Refreshed);
    }

    [Fact]
    public async Task ScopedArtworkRead_AnswersNotFound_WhenTheResourceCheckRefuses()
    {
        var (workId, _) = _host.AddBook();
        _host.Evaluator.AllowOnlyTheFirst = 1; // the route's own entry check passes, the action's own scope check refuses

        var response = await _host.SendAsync("GET", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}", new { entityId = workId, scopeId = "book" });

        Assert.Equal(404, response.Status);
        Assert.Equal("Artwork scope was not found.", response.Detail);
    }

    [Fact]
    public async Task ScopedUpload_AnswersNotFound_WhenTheResourceCheckRefuses_AndSavesNothing()
    {
        var (workId, _) = _host.AddBook();
        _host.Evaluator.AllowOnlyTheFirst = 1; // the route's own entry check passes, the action's own scope check refuses

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}", new { entityId = workId, scopeId = "book", assetType = "cover" },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/png"), multipart: true);

        Assert.Equal(404, response.Status);
        Assert.Equal("Artwork scope was not found.", response.Detail);
        Assert.Empty(_host.Exports.Calls);
    }

    [Fact]
    public async Task ScopedDownload_AnswersNotFound_WhenTheResourceCheckRefuses_AndFetchesNothing()
    {
        var (workId, _) = _host.AddBook();
        _host.Evaluator.AllowOnlyTheFirst = 1; // the route's own entry check passes, the action's own scope check refuses

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}/from-url", new { entityId = workId, scopeId = "book", assetType = "cover" },
            json: new { image_url = "https://img/a.png" });

        Assert.Equal(404, response.Status);
        Assert.Equal("Artwork scope was not found.", response.Detail);
        Assert.Empty(_host.Downloaded);
        Assert.Empty(_host.Exports.Calls);
    }

    // ---- scopes that take no picture of their own, pictures that are too big, and the rest of the refusals -------------------------

    [Fact]
    public async Task ScopedUpload_AndDownload_RefuseAScopeThatTakesNoPictureOfItsOwn()
    {
        var album = _host.World.Work("Music", "parent", "Heroes");
        var track = _host.World.Work("Music", "child", "Sound and Vision", parent: album, ordinal: 1);
        _host.AddFile(track, "02.flac");

        var upload = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}", new { entityId = track, scopeId = "track", assetType = "cover" },
            file: MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), "image/png"), multipart: true);
        var download = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}/from-url", new { entityId = track, scopeId = "track", assetType = "cover" },
            json: new { image_url = "https://img/a.png" });

        Assert.Equal(400, upload.Status);
        Assert.Equal("Scope 'Track' does not accept artwork uploads.", upload.Detail);
        Assert.Equal(400, download.Status);
        Assert.Equal("Scope 'Track' does not accept artwork downloads.", download.Detail);
        Assert.Empty(_host.Downloaded);
    }

    [Fact]
    public async Task ScopedDownload_AndCoverFromUrl_RefuseAPictureThatIsTooBig_WithThePlainReason()
    {
        var (workId, assetId) = _host.AddBook();
        _host.Download = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new BigContent("image/png") };

        var scoped = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/{{assetType}}/from-url", new { entityId = workId, scopeId = "book", assetType = "cover" },
            json: new { image_url = "https://img/a.png" });
        var cover = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/cover-from-url", new { entityId = assetId }, json: new { image_url = "https://img/a.png" });

        Assert.Equal(400, scoped.Status);
        Assert.Equal("Remote image exceeds the 20 MB limit.", scoped.Detail);
        Assert.Equal(400, cover.Status);
        Assert.Equal("Failed to download image: Remote image exceeds the 20 MB limit.", cover.Detail);
        Assert.Empty(_host.Exports.Calls);
    }

    [Theory]
    [InlineData(false, "image/png", 0, "No file provided.")]
    [InlineData(true, "image/png", 20 * 1024 * 1024 + 1, "Artwork files must be 20 MB or smaller.")]
    [InlineData(true, "image/gif", 0, "Only JPEG and PNG images are accepted.")]
    public async Task EntityArtworkUpload_RefusesAMissingOversizedOrWrongKindOfFile_WithThePlainReason(bool hasFile, string contentType, long length, string detail)
    {
        var (workId, _) = _host.AddBook();
        var file = hasFile ? MetadataEndpointHost.Upload(MetadataEndpointHost.TinyPng(), contentType, length == 0 ? null : length) : null;

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{assetType}}", new { entityId = workId, assetType = "cover" }, file: file, multipart: true);

        Assert.Equal(400, response.Status);
        Assert.Equal(detail, response.Detail);
    }

    [Fact]
    public async Task EntityArtworkUpload_RefusesARequestThatIsNotAForm()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("POST", $"{Prefix}/{{entityId:guid}}/artwork/{{assetType}}", new { entityId = workId, assetType = "cover" });

        Assert.Equal(400, response.Status);
        Assert.Equal("Expected multipart form data.", response.Detail);
    }

    // ---- refresh from the provider: the part after the lookup of the target ---------------------------------------------------

    [Fact]
    public async Task RefreshProviderArtwork_OfAFilmWithAProviderId_AsksTheImageServiceForTheWork_AndReportsWhatItSaid()
    {
        var workId = _host.World.Work("Movies", "standalone", "Alien");
        var assetId = _host.AddFile(workId, "alien.mkv");
        await SeedCanonicalAsync(workId, BridgeIdKeys.TmdbId, "348");
        await SeedCanonicalAsync(assetId, "wikidata_qid", "Q103569");
        _host.Images.Result = new ImageEnrichmentResult
        {
            Status = "Completed",
            Message = "Done.",
            MediaType = "Movies",
            DownloadedCount = 2,
            UpdatedPreferredCount = 1,
        };

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "item" });

        Assert.Equal(200, response.Status);
        Assert.Equal([(assetId, "Q103569")], _host.Images.Refreshed);
        using var body = response.Json();
        Assert.Equal("Completed", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("Done.", body.RootElement.GetProperty("message").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("downloaded_count").GetInt32());
        Assert.Equal(1, body.RootElement.GetProperty("updated_preferred_count").GetInt32());
        Assert.Equal("TMDB", body.RootElement.GetProperty("provider_name").GetString());
    }

    [Fact]
    public async Task RefreshProviderArtwork_OfAFilmWithNoProviderId_SkipsWithThePlainReason()
    {
        var workId = _host.World.Work("Movies", "standalone", "Alien");
        _host.AddFile(workId, "alien.mkv");

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "item" });

        using var body = response.Json();
        Assert.Equal("missing_bridge_id", body.RootElement.GetProperty("skipped_reason").GetString());
        Assert.Empty(_host.Images.Refreshed);
    }

    [Fact]
    public async Task RefreshProviderArtwork_RejectsASinglePixelBookCover()
    {
        var (workId, _) = _host.AddBook();
        await SeedCanonicalAsync(workId, MetadataFieldConstants.CoverUrl, "https://img.example/dune.png");
        _host.Download = _ => Picture("image/png");

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "book" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal("NoImages", body.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, body.RootElement.GetProperty("stored_variant_counts").GetProperty("CoverArt").GetInt32());
    }

    [Fact]
    public async Task RefreshProviderArtwork_OfABookWithACoverAddress_DownloadsItIntoManagedArtwork_AndCountsTheCovers()
    {
        var (workId, _) = _host.AddBook();
        await SeedCanonicalAsync(workId, MetadataFieldConstants.CoverUrl, "https://img.example/dune.png");
        using var jacket = new SkiaSharp.SKBitmap(120, 180);
        jacket.Erase(SkiaSharp.SKColors.DarkOrange);
        using var png = jacket.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        _host.Download = _ => Picture("image/png", png.ToArray());

        var response = await _host.SendAsync(
            "POST", $"{Prefix}/{{entityId:guid}}/artwork/{{scopeId}}/refresh-provider", new { entityId = workId, scopeId = "book" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var root = body.RootElement;
        Assert.Equal("Completed", root.GetProperty("status").GetString());
        Assert.Equal("The provider cover is available in managed artwork.", root.GetProperty("message").GetString());
        Assert.Equal(0, root.GetProperty("downloaded_count").GetInt32());
        Assert.Equal(0, root.GetProperty("updated_preferred_count").GetInt32());
        Assert.Equal("retail_provider", root.GetProperty("provider").GetString());
        Assert.Equal("Metadata provider", root.GetProperty("provider_name").GetString());
        Assert.Equal(1, root.GetProperty("stored_variant_counts").GetProperty("CoverArt").GetInt32());
        Assert.Empty(_host.Images.Refreshed);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------------------

    private sealed class BigContent : HttpContent
    {
        public BigContent(string contentType) => Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 25L * 1024 * 1024;
            return true;
        }
    }

    private static HttpResponseMessage Picture(string contentType, byte[]? bytes = null)
    {
        var content = new ByteArrayContent(bytes ?? MetadataEndpointHost.TinyPng());
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private async Task<Guid> SeedVariantAsync(
        Guid workId, string assetType, string imageUrl, bool preferred, string? provider, DateTimeOffset? created = null, string? localPath = null)
    {
        var asset = new EntityAsset
        {
            Id = Guid.NewGuid(),
            EntityId = workId.ToString(),
            EntityType = "Work",
            AssetTypeValue = assetType,
            ImageUrl = imageUrl,
            LocalImagePath = localPath,
            SourceProvider = provider,
            AssetClassValue = "Artwork",
            StorageLocationValue = "Central",
            OwnerScope = "Work",
            IsPreferred = preferred,
            CreatedAt = created ?? DateTimeOffset.UtcNow,
        };
        await new EntityAssetRepository(_host.Database).UpsertAsync(asset);
        return asset.Id;
    }

    private Task SeedCanonicalAsync(Guid entityId, string key, string value) =>
        new CanonicalValueRepository(_host.Database).UpsertBatchAsync(
            [new CanonicalValue { EntityId = entityId, Key = key, Value = value, LastScoredAt = DateTimeOffset.UtcNow }]);

    private async Task<string?> CanonicalAsync(Guid entityId, string key) =>
        (await new CanonicalValueRepository(_host.Database).GetByEntityAsync(entityId))
            .FirstOrDefault(value => string.Equals(value.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;
}
