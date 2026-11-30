using System.IO;

namespace MediaEngine.Api.Tests;

public sealed class LibraryEndpointRouteTests
{
    [Fact]
    public void LibraryEndpoints_ExposeWorkFeedForHomePage()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/LibraryEndpoints.cs"));

        Assert.Contains("group.MapGet(\"/works\", async (", source, StringComparison.Ordinal);
        Assert.Contains(".WithName(\"GetLibraryWorks\")", source, StringComparison.Ordinal);
        Assert.Contains(".Produces<PagedResponse<LibraryWorkListItemDto>>(StatusCodes.Status200OK)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryOverview_DelegatesOperationalAggregatesToReadService()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/LibraryEndpoints.cs"));
        var serviceSource = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/ReadServices/LibraryOverviewReadService.cs")) + File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Storage/ReadServices/LibraryOverviewReadRepository.cs"));

        Assert.Contains("ILibraryOverviewReadService overviewReadService", source, StringComparison.Ordinal);
        Assert.Contains("overviewReadService.GetOverviewAggregatesAsync(ct)", source, StringComparison.Ordinal);
        Assert.Contains("CountWorksAddedSinceAsync", serviceSource, StringComparison.Ordinal);
        Assert.Contains("FROM identity_jobs", serviceSource, StringComparison.Ordinal);
        Assert.Contains("PipelineSuccessRate = overview.PipelineSuccessRate", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryEndpoints_HomeFeedUsesSharedVisibilityPredicateAndRichArtworkFields()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/LibraryEndpoints.cs"));
        var serviceSource = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/ReadServices/LibraryWorkFeedReadService.cs")) + File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Storage/ReadServices/LibraryWorkFeedReadRepository.cs"));

        Assert.Contains("ILibraryWorkFeedReadService workFeedReadService", source, StringComparison.Ordinal);
        Assert.Contains("workFeedReadService.GetWorksAsync(page, ct, allowedWorkIds)", source, StringComparison.Ordinal);
        Assert.Contains("display.LoadVisibleWorkIdsAsync(ct)", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".RequireAdminOrStandardUser()", source, StringComparison.Ordinal);
        Assert.DoesNotContain(".RequireAnyRole()", source, StringComparison.Ordinal);
        Assert.Contains("WorkReadinessSql.ReadyWorkPredicate(\"w\")", serviceSource, StringComparison.Ordinal);
        Assert.Contains("HomeVisibilitySql.VisibleAssetPathPredicate(\"ad.file_path_root\")", serviceSource, StringComparison.Ordinal);
        Assert.Contains("w.collection_id AS collection_id", serviceSource, StringComparison.Ordinal);
        Assert.Contains("w.work_kind AS work_kind", serviceSource, StringComparison.Ordinal);
        Assert.Contains("root_work_id AS RootWorkId", serviceSource, StringComparison.Ordinal);
        Assert.Contains("CoverUrl = ResolveArtworkUrl", serviceSource, StringComparison.Ordinal);
        Assert.Contains("BackgroundUrl = ResolveArtworkUrl", serviceSource, StringComparison.Ordinal);
        Assert.Contains("BannerUrl = ResolveArtworkUrl", serviceSource, StringComparison.Ordinal);
        Assert.Contains("HeroUrl = null", serviceSource, StringComparison.Ordinal);
        Assert.Contains("LogoUrl = ResolveArtworkUrl", serviceSource, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryEndpoints_BatchEditDelegatesToTheServiceAndChecksEachItem()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/LibraryEndpoints.cs"));
        var serviceSource = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/BatchEdit/LibraryBatchEditService.cs"));
        var readSource = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/ReadServices/LibraryCurationReadService.cs")) + File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Storage/ReadServices/LibraryCurationReadRepository.cs"));

        Assert.Contains("batchEdit.ApplyAsync(request.EntityIds, changes, refusals, ct)", source, StringComparison.Ordinal);
        Assert.Contains("batchEdit.PreviewAsync(request.EntityIds, fieldKeys, refusals, ct)", source, StringComparison.Ordinal);
        Assert.Contains("access.FindRefusalsAsync(http, request.EntityIds, ct)", source, StringComparison.Ordinal);
        Assert.Contains("BatchEditFieldCatalog.TryValidateChange(", source, StringComparison.Ordinal);
        Assert.Contains("curationReadService.LoadBatchEditItemsAsync(", serviceSource, StringComparison.Ordinal);
        Assert.Contains("DetailDisplayOverrideCatalog.ApplyChanges(current, updates)", serviceSource, StringComparison.Ordinal);
        Assert.Contains("MaxParametersPerQuery", readSource, StringComparison.Ordinal);
        Assert.DoesNotContain("claimRepo", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryEndpoints_DelegateDatabaseAccessToTypedServices()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/LibraryEndpoints.cs"));

        Assert.DoesNotContain("IDatabaseConnection", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateConnection", source, StringComparison.Ordinal);
        Assert.DoesNotContain("QueryAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT ", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("catch {", source, StringComparison.Ordinal);
    }

    private static string GetRepoFilePath(string relativePath) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", relativePath));
}
