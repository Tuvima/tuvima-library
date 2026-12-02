using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Documents are private to the Documents page: their words never feed Home, global Search or Recommendations,
/// and every route that serves a document file asks the Documents permission first.
/// </summary>
public sealed class ViewDocumentsGuardrailTests
{
    private static readonly string[] LocalItemTokens =
    [
        "local_items", "local_item_search", "local_item_metadata", "ILocalAssetRepository", "LocalAssetRepository",
    ];

    // Words in a path that mark the surfaces that must never read View documents.
    private static readonly string[] ForbiddenSurfaces = ["Search", "Recommend", "Home", "Recent", "Spotlight", "Suggest"];

    [Fact]
    public void GlobalSearchHomeAndRecommendationsNeverReadLocalItems()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
                     .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".razor", StringComparison.Ordinal))
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            if (!LocalItemTokens.Any(token => text.Contains(token, StringComparison.Ordinal)))
            {
                continue;
            }

            var name = Path.GetFileName(file);
            if (ForbiddenSurfaces.Any(surface => name.Contains(surface, StringComparison.Ordinal)))
            {
                offenders.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.True(offenders.Count == 0, "These Search, Home or Recommendation files read View items: " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheGlobalSearchIndexNeverIndexesViewItems()
    {
        var root = FindRepoRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src", "MediaEngine.Storage"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => (path, text: File.ReadAllText(path)))
            .Where(file => Regex.IsMatch(file.text, @"\bsearch_index\b") && file.text.Contains("local_item", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file.path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void EveryRouteThatServesADocumentFileChecksTheDocumentsPermission()
    {
        // The routes call the item service; the service asks the permission (health pass WP19 file 4 moved the checks, not their order).
        var endpoint = ViewSurfaceSource.Read("Endpoints/ViewEndpoints.cs");
        var items = ViewSurfaceSource.Read("Services/View/ViewItemReadService.cs");

        foreach (var (route, call, member) in new[]
                 {
                     ("group.MapGet(\"/items/{id:guid}\"", "items.GetItemAsync(", "public async Task<ViewOutcome<LocalAssetDto>> GetItemAsync("),
                     ("group.MapGet(\"/items/{id:guid}/text\"", "items.GetTextAsync(", "public async Task<ViewOutcome<ViewDocumentTextDto>> GetTextAsync("),
                     ("group.MapGet(\"/items/{id:guid}/content\"", "items.GetContentAsync(", "public async Task<ViewOutcome<ViewFileAnswer>> GetContentAsync("),
                     ("group.MapGet(\"/items/{id:guid}/thumbnail\"", "items.GetThumbnailAsync(", "private async Task<ViewOutcome<ViewFileAnswer>> GetDerivativeAsync("),
                     ("group.MapGet(\"/items/{id:guid}/preview\"", "items.GetPreviewAsync(", "private async Task<ViewOutcome<ViewFileAnswer>> GetDerivativeAsync("),
                 })
        {
            Assert.Contains(call, ViewSurfaceSource.Route(endpoint, route), StringComparison.Ordinal);
            Assert.Contains("DocumentsBlockedAsync", ViewSurfaceSource.Member(items, member), StringComparison.Ordinal);
        }

        Assert.Contains("GetDerivativeAsync(", ViewSurfaceSource.Member(items, "public Task<ViewOutcome<ViewFileAnswer>> GetThumbnailAsync("), StringComparison.Ordinal);
        Assert.Contains("GetDerivativeAsync(", ViewSurfaceSource.Member(items, "public Task<ViewOutcome<ViewFileAnswer>> GetPreviewAsync("), StringComparison.Ordinal);

        var listing = ViewSurfaceSource.Read("Services/View/ViewAssetListingService.cs");
        Assert.Contains("listing.ListAsync(", ViewSurfaceSource.Route(endpoint, "group.MapGet(\"/assets\""), StringComparison.Ordinal);
        Assert.Contains("KindsWithoutBlockedDocumentsAsync", ViewSurfaceSource.Member(listing, "public async Task<ViewOutcome<ViewAssetTimelinePageDto>> ListAsync("), StringComparison.Ordinal);

        // The timeline index searches and counts the same rows as the list.
        Assert.Contains("listing.TimelineIndexAsync(", ViewSurfaceSource.Route(endpoint, "group.MapGet(\"/assets/timeline-index\""), StringComparison.Ordinal);
        Assert.Contains("KindsWithoutBlockedDocumentsAsync", ViewSurfaceSource.Member(listing, "public async Task<ViewOutcome<ViewTimelineIndexDto>> TimelineIndexAsync("), StringComparison.Ordinal);
    }

    [Fact]
    public void ItemActionsGalleryItemRoutesAndContributionsAskThePermissionToo()
    {
        var root = FindRepoRoot();
        var endpoint = ViewSurfaceSource.Read("Endpoints/ViewEndpoints.cs");
        var galleryRoutes = ViewSurfaceSource.Read("Endpoints/ViewEndpoints.Galleries.cs");

        // Favourite, hide, archive, trash and restore move a document in or out of the Documents page.
        var states = ViewSurfaceSource.Read("Services/View/ViewItemStateService.cs");
        Assert.Contains("states.SetLifecycleAsync(", ViewSurfaceSource.Member(endpoint, "private static void MapLifecycle("), StringComparison.Ordinal);
        Assert.Contains("operation(states", ViewSurfaceSource.Member(endpoint, "private static void MapFlag("), StringComparison.Ordinal);
        foreach (var member in new[] { "private async Task<ViewOutcome<ViewDone>> SetFlagAsync(", "public async Task<ViewOutcome<ViewDone>> SetLifecycleAsync(" })
        {
            Assert.Contains("DocumentsBlockedAsync", ViewSurfaceSource.Member(states, member), StringComparison.Ordinal);
        }

        // A Gallery's items, counts and covers are narrowed for a profile without Documents.
        var galleries = ViewSurfaceSource.Read("Services/View/ViewGalleryService.cs");
        foreach (var (route, call, member, permission) in new[]
                 {
                     ("group.MapGet(\"/galleries/{id:guid}/items\"", "galleries.GetItemsAsync(", "public async Task<ViewOutcome<ViewGalleryItemPageDto>> GetItemsAsync(", "MayUseDocumentsAsync"),
                     // The add route gates by every View kind the profile may not use (documents included), not by Documents alone.
                     ("group.MapPost(\"/galleries/{id:guid}/items\"", "galleries.AddItemsAsync(", "public async Task<ViewOutcome<AddViewGalleryItemsResponseDto>> AddItemsAsync(", "BlockedKindsAsync"),
                     ("group.MapDelete(\"/galleries/{id:guid}/items\"", "galleries.RemoveItemsAsync(", "public async Task<ViewOutcome<ViewItemsRemovedResponse>> RemoveItemsAsync(", "MayUseDocumentsAsync"),
                 })
        {
            Assert.Contains(call, ViewSurfaceSource.Route(galleryRoutes, route), StringComparison.Ordinal);
            Assert.Contains(permission, ViewSurfaceSource.Member(galleries, member), StringComparison.Ordinal);
        }

        // The contribution list and detail read items through one place that leaves documents out.
        var contributions = File.ReadAllText(Path.Combine(root, "src", "MediaEngine.Api", "Services", "View", "ViewSharedContributionService.cs"));
        // The list's query text lives in the contribution blueprint; the service still hands it the profile's blocked kinds.
        var contributionStore = File.ReadAllText(Path.Combine(root, "src", "MediaEngine.Storage", "View", "ViewSharedContributionStoreRepository.cs"));
        Assert.Contains("media_kind <> 'document'", contributionStore, StringComparison.Ordinal);
        Assert.Contains("includeDocuments", contributions, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeRecentlyAddedAsksViewForPhotosAndVideosOnly()
    {
        var composer = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "Display", "DisplayRecentComposerService.cs"));

        Assert.Contains("MediaKinds: HomeMediaKinds", composer, StringComparison.Ordinal);
        Assert.Contains("[LocalAssetMediaKinds.Image, LocalAssetMediaKinds.Video]", composer, StringComparison.Ordinal);
        Assert.DoesNotContain("LocalAssetMediaKinds.Document", composer, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}
