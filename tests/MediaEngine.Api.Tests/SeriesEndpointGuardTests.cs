namespace MediaEngine.Api.Tests;

/// <summary>
/// Every write action that could change a Series' fields, match or picture asks the Series guard (or the collection type) first and
/// answers with the plain reason (universal editor v5 D7, D24). These read the route sources, so a new write route that forgets the
/// check shows up here.
/// </summary>
public sealed class SeriesEndpointGuardTests
{
    private static string Route(string file, string marker)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src/MediaEngine.Api/Endpoints", file));
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{marker} not found in {file}");
        var next = source.IndexOf("group.Map", start + marker.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    // The collection routes are thin: the check a route makes sits in the collection service it calls (health pass WP19 file 2). The method
    // runs from its signature to the next public method of the service.
    private static string ServiceMethod(string file, string marker)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src/MediaEngine.Api/Services/Collections", file));
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{marker} not found in {file}");
        var next = source.IndexOf("    public async Task", start + marker.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    [Fact]
    public void TheCollectionDisplayOverridesRoute_RefusesASeries_WithThePlainReason()
    {
        var route = Route("CollectionEndpoints.cs", "group.MapPut(\"/{id:guid}/display-overrides\"");
        var method = ServiceMethod("CollectionManagementService.cs", "SaveDisplayOverridesAsync(");

        Assert.Contains("management.SaveDisplayOverridesAsync(", route, StringComparison.Ordinal);
        Assert.Contains("CollectionType.Series or CollectionType.ContentGroup", method, StringComparison.Ordinal);
        Assert.Contains("SeriesIsReadOnly", method, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../../MediaEngine.Application/ItemCanonical/ItemDisplayPreferenceService.cs", "public async Task<ItemCanonicalOutcome<ItemDisplayOverridesResponse>> SaveDisplayOverridesAsync(", "IsSeriesAsync(entityId, ct)", "SeriesIsReadOnly")]
    public void AWriteRoute_RefusesASeries_WithThePlainReason(string file, string marker, string check, string reason)
    {
        // The item display-overrides action moved into ItemDisplayPreferenceService (health pass WP19 file 3); the route calls it.
        var route = Route(file, marker);

        Assert.Contains(check, route, StringComparison.Ordinal);
        Assert.Contains(reason, route, StringComparison.Ordinal);
    }

    [Fact]
    public void TheItemDisplayOverridesRoute_CallsTheServiceThatRefusesASeries()
    {
        var route = Route("ItemCanonicalEndpoints.cs", "group.MapPut(\"/{entityId:guid}/display-overrides\"");

        Assert.Contains("displayPreferences.SaveDisplayOverridesAsync(", route, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MetadataEndpoints.cs", "group.MapPost(\"/{entityId:guid}/cover\"")]
    [InlineData("MetadataEndpoints.cs", "group.MapPost(\"/{entityId:guid}/artwork/{assetType}\"")]
    [InlineData("CollectionArtworkEndpoints.cs", "group.MapPost(\"/{id:guid}/artwork/{slot}\"")]
    [InlineData("CollectionArtworkEndpoints.cs", "group.MapDelete(\"/{id:guid}/artwork/{slot}\"")]
    public void APictureRoute_DoesNotRefuseASeries_BecauseItsPicturesAreTheOwners(string file, string marker)
    {
        var route = Route(file, marker);

        Assert.DoesNotContain("SeriesHasNoArtwork", route, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UploadAsync(")]
    [InlineData("DeleteAsync(")]
    public void ACollectionPictureAction_DoesNotRefuseASeries_BecauseItsPicturesAreTheOwners(string marker)
    {
        var method = ServiceMethod("CollectionArtworkService.cs", marker);

        Assert.DoesNotContain("SeriesHasNoArtwork", method, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find repository root.");
    }
}
