using System.IO;
using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

public sealed class ItemEndpointRouteTests
{
    [Fact]
    public void LibraryItemEndpoints_UseLibraryItemsRootWithoutDuplicateItemsSegment()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/LibraryItemEndpoints.cs"));

        Assert.Contains("var group = app.MapGroup(\"/library/items\")", source, StringComparison.Ordinal);
        Assert.Contains("group.MapGet(\"/{entityId}/detail\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapGet(\"/{entityId:guid}/history\", async (", source, StringComparison.Ordinal);
        Assert.DoesNotContain("group.MapGet(\"/items\", async (", source, StringComparison.Ordinal);
        Assert.DoesNotContain("group.MapGet(\"/items/{entityId}/detail\", async (", source, StringComparison.Ordinal);
        Assert.DoesNotContain("group.MapGet(\"/items/{entityId:guid}/history\", async (", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Program_MapsLibraryItemEndpointsOnly()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/DependencyInjection/ApiEndpointRouteBuilderExtensions.cs"));
        var oldSurface = "Reg" + "istry";

        Assert.Contains("MapLibraryItemEndpoints", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Map" + oldSurface + "Endpoints", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TrackedSource_DoesNotContainRemovedLibraryItemSurfaceNames()
    {
        var root = GetRepoFilePath("");
        var offenders = FindRemovedLibraryItemSurfaceOffenders(root);

        Assert.Empty(offenders);
    }

    [Fact]
    public void TrackedSource_FindsRetiredRootRoutesAndImplementationSymbols()
    {
        Assert.True(ContainsRemovedLibraryItemSurface("[Old route](/" + "registry)"));
        Assert.True(ContainsRemovedLibraryItemSurface("Href=\"/" + "registry\""));
        Assert.True(ContainsRemovedLibraryItemSurface("public static class Reg" + "istryEndpoints"));
        Assert.True(ContainsRemovedLibraryItemSurface("app.MapReg" + "istryEndpoints()"));
    }

    [Fact]
    public void TrackedSource_IgnoresGeneratedSiteFilesAndBenignSlashSeparatedProse()
    {
        Assert.True(IsIgnoredGeneratedSiteFile(Path.Combine("site", "search", "search_index.json")));
        var root = GetRepoFilePath("");
        Assert.True(IsIgnoredDirectory(Path.Combine(root, "scripts", "visual-qa", "series", "node_modules"), root));
        Assert.False(IsIgnoredDirectory(Path.Combine(root, "scripts", "visual-qa", "series"), root));
        Assert.False(ContainsRemovedLibraryItemSurface("gateway/registry integration"));
    }

    [Fact]
    public void ItemCanonicalEndpoints_AreGenericItemEndpointsUnderLibraryItems()
    {
        var source = ConnectionPointSource();

        Assert.Contains("public static partial class ItemCanonicalEndpoints", source, StringComparison.Ordinal);
        Assert.Contains("MapItemCanonicalEndpoints", source, StringComparison.Ordinal);
        Assert.Contains(".WithTags(\"Items\")", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPut(\"/{entityId:guid}/preferences\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapGet(\"/{entityId:guid}/editor-preferences/{profileId:guid}\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPut(\"/{entityId:guid}/editor-preferences/{profileId:guid}\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPost(\"/{entityId:guid}/canonical-search\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPost(\"/{entityId:guid}/canonical-apply\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPost(\"/{entityId:guid}/retail-match-preview\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPost(\"/{entityId:guid}/retail-match\", async (", source, StringComparison.Ordinal);
        Assert.Contains("group.MapPost(\"/{entityId:guid}/wikidata-match\", async (", source, StringComparison.Ordinal);
        Assert.Contains("expected_identity_revision", File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Contracts/Matching/MatchingDtos.cs")), StringComparison.Ordinal);
        Assert.Contains("IsGenericTvChildPolicy(policy)", File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/Matching/RetailMatchWriter.Core.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void ARetailMatchTheEditorSaves_PinsTheAssetTheIdentityTargetAndTheWorkItSavedTo()
    {
        // A scan reads the pin on whichever of these it looks at, so a match a person applied is kept on all of them (universal editor v5, D8).
        var route = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/Matching/RetailMatchWriter.Core.cs"));

        Assert.Contains("new[] { identityTarget, context.AssetId, lineage.TargetForSelfScope }", route, StringComparison.Ordinal);
        Assert.Contains("ClaimKey = MetadataFieldConstants.MatchPinned", route, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemEditorEndpoints_ResolveCurrentMediaAssetOrWorkTargets()
    {
        var canonical = ServiceSource();
        var canonicalData = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Storage/ItemCanonicalRepository.cs"));

        Assert.Contains("ResolveWorkAssetContextAsync", canonical, StringComparison.Ordinal);
        Assert.Contains("No current media asset or work target found", canonical, StringComparison.Ordinal);
        Assert.Contains("GuidSql.ToBlob(entityId)", canonicalData, StringComparison.Ordinal);
        Assert.DoesNotContain("No media asset found for work", canonical, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemCanonicalEndpoints_RouteManualWritesByLineageScope()
    {
        var source = ServiceSource();
        var canonicalData = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Storage/ItemCanonicalRepository.cs"));

        Assert.Contains("IWorkRepository workRepo", source, StringComparison.Ordinal);
        Assert.Contains("ResolveScopedTarget(context.AssetId, lineage, key)", source, StringComparison.Ordinal);
        Assert.Contains("ResolveScopedTarget(context.AssetId, lineage, kv.Key)", source, StringComparison.Ordinal);
        Assert.Contains("ClaimScopeCatalog.IsParentScoped(key, lineage.MediaType)", source, StringComparison.Ordinal);
        Assert.Contains("COALESCE(ma.id, child_ma.id, grandchild_ma.id)", canonicalData, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemCanonicalEndpoints_UseTypedDataServiceInsteadOfDirectDatabaseAccess()
    {
        var source = ServiceSource();
        var endpoints = ConnectionPointSource();

        // ClearStaleIdsAsync (the caller of itemCanonicalData.DeleteIdentityArtifactsAsync) was
        // extracted into CanonicalCandidateBuilder as part of Stage 5A wave 2 (packet f2, Job 3
        // helper extraction) alongside the rest of the candidate-scoring / field-bag cluster.
        // The endpoint file still injects and calls the typed data service directly for its own
        // work (ResolveWorkAssetContextAsync); the identity-artifact deletion call now lives in
        // the extracted service, so it is asserted there instead.
        var candidateBuilder = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Application/Canonical/CanonicalCandidateBuilder.cs"));

        Assert.Contains("IItemCanonicalRepository itemCanonicalData", source, StringComparison.Ordinal);
        Assert.Contains("itemCanonicalData.ResolveWorkAssetContextAsync", source, StringComparison.Ordinal);
        Assert.Contains("itemCanonicalData.DeleteIdentityArtifactsAsync", candidateBuilder, StringComparison.Ordinal);
        Assert.DoesNotContain("IDatabaseConnection", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateConnection", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GuidSql", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IDatabaseConnection", endpoints, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateConnection", endpoints, StringComparison.Ordinal);
        Assert.DoesNotContain("GuidSql", endpoints, StringComparison.Ordinal);
        Assert.DoesNotContain("IDatabaseConnection", candidateBuilder, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateConnection", candidateBuilder, StringComparison.Ordinal);
        Assert.DoesNotContain("GuidSql", candidateBuilder, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemCanonicalEndpoints_SupportRetailAndWikidataSearchModes()
    {
        var source = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Application/ItemCanonical/ItemCanonicalSearchService.cs"));
        var models = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Contracts/Matching/MatchingDtos.cs"));

        Assert.Contains("SearchMode", models, StringComparison.Ordinal);
        Assert.Contains("\"retail_only\"", source, StringComparison.Ordinal);
        Assert.Contains("\"wikidata_only\"", source, StringComparison.Ordinal);
        Assert.Contains("\"combined\"", source, StringComparison.Ordinal);
        Assert.Contains("shouldSearchRetail", source, StringComparison.Ordinal);
        Assert.Contains("shouldSearchUniverse", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemCanonicalEndpoints_ManualWikidataReplacementQueuesAssetEnrichment()
    {
        var source = ServiceSource();

        Assert.DoesNotContain("pipeline.RunSynchronousAsync(new HarvestRequest", source, StringComparison.Ordinal);
        Assert.Contains("await pipeline.EnqueueAsync(new HarvestRequest", source, StringComparison.Ordinal);
        Assert.Contains("EntityId = context.AssetId", source, StringComparison.Ordinal);
        Assert.Contains("MediaType = MediaTypeParser.Parse(context.MediaType)", source, StringComparison.Ordinal);
        Assert.Contains("IsUserResolution = true", source, StringComparison.Ordinal);
        Assert.Contains("This file was queued for the full enrichment cycle.", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemCanonicalEndpoints_WikidataReplacementAppliesAcceptedCanonicalCandidateFields()
    {
        // The Wikidata match action lives in ItemWikidataMatchService; the connection point only calls it.
        var contracts = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Contracts/Matching/MatchingDtos.cs"));
        var route = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Application/ItemCanonical/ItemWikidataMatchService.cs"));

        Assert.Contains("AcceptedSuggestedKeys", contracts, StringComparison.Ordinal);
        Assert.Contains("SuggestedFields", contracts, StringComparison.Ordinal);
        Assert.Contains("policy.RequiredFieldKeys", route, StringComparison.Ordinal);
        Assert.Contains(".Concat(policy.SuggestedFieldKeys)", route, StringComparison.Ordinal);
        Assert.Contains("request.SuggestedFields.TryGetValue", route, StringComparison.Ordinal);
        Assert.Contains("EntityId = ResolvePolicyWorkTarget(lineage, policy, pair.Key)", route, StringComparison.Ordinal);
        Assert.Contains("IsUserLocked = true", route, StringComparison.Ordinal);
        Assert.Contains("fieldsApplied = 1 + acceptedCandidateFields.Count", route, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemCanonicalEndpoints_RetailReplacementQueuesBeforeOptionalProviderSideEffects()
    {
        // The retail-match write (shared by the route and the edit session) lives in its own file.
        var retailRoute = File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/Services/Matching/RetailMatchWriter.Core.cs"));

        var enqueueIndex = retailRoute.IndexOf("await pipeline.EnqueueAsync", StringComparison.Ordinal);
        var artworkIndex = retailRoute.IndexOf("ReplaceProviderArtworkAsync", StringComparison.Ordinal);
        var manifestIndex = retailRoute.IndexOf("EnsureAlbumTrackManifestAsync", StringComparison.Ordinal);

        Assert.True(enqueueIndex >= 0);
        Assert.True(enqueueIndex < artworkIndex);
        Assert.True(enqueueIndex < manifestIndex);
        Assert.Contains("IdentityRevision", retailRoute, StringComparison.Ordinal);
    }

    // The item connection point is three files (ItemCanonicalEndpoints*.cs); its work is in the item services (health pass WP19 file 3).
    private static string ConnectionPointSource() => string.Join(
        "\n",
        Directory.GetFiles(Path.GetDirectoryName(GetRepoFilePath(@"src/MediaEngine.Api/Endpoints/ItemCanonicalEndpoints.cs"))!, "ItemCanonicalEndpoints*.cs")
            .Select(File.ReadAllText));

    // The item services, the one retail-match write path and the scope rules they use.
    private static string ServiceSource() => string.Join(
        "\n",
        Directory.GetFiles(Path.GetDirectoryName(GetRepoFilePath(@"src/MediaEngine.Application/ItemCanonical/ItemCanonicalOutcome.cs"))!, "*.cs")
            .Concat(Directory.GetFiles(Path.GetDirectoryName(GetRepoFilePath(@"src/MediaEngine.Api/Services/Matching/RetailMatchWriter.cs"))!, "RetailMatchWriter*.cs"))
            .Append(GetRepoFilePath(@"src/MediaEngine.Application/Canonical/CanonicalTargetPolicies.cs"))
            .Select(File.ReadAllText));

    private static string GetRepoFilePath(
        string relativePath,
        [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var directory = !string.IsNullOrWhiteSpace(sourceFile)
            ? new DirectoryInfo(Path.GetDirectoryName(sourceFile)!)
            : new DirectoryInfo(Directory.GetCurrentDirectory());

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        if (directory is not null)
        {
            return Path.GetFullPath(Path.Combine(directory.FullName, relativePath));
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", relativePath));
    }

    private static readonly Regex RemovedRootRoute = new(
        "(?<![\\w-])/reg" + "istry(?=[/\\s\\\"'`?#)\\]]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly string RemovedImplementationSymbol = "Reg" + "istryEndpoints";

    private static string[] FindRemovedLibraryItemSurfaceOffenders(string root) =>
        EnumerateTrackedFiles(root)
            .Where(path => TextExtensions.Contains(Path.GetExtension(path)))
            .Where(path => !Path.GetFileName(path).Equals("api.log", StringComparison.OrdinalIgnoreCase))
            .Where(path =>
            {
                var relative = Path.GetRelativePath(root, path);
                return !relative.StartsWith(@"src/MediaEngine.Contracts/Details/", StringComparison.OrdinalIgnoreCase)
                    && !relative.StartsWith(@"src/MediaEngine.Application/Details/", StringComparison.OrdinalIgnoreCase)
                    && !relative.StartsWith(@"src/MediaEngine.Web/Components/Details/", StringComparison.OrdinalIgnoreCase)
                    && !relative.StartsWith(@"src/MediaEngine.Domain/Capabilities/", StringComparison.OrdinalIgnoreCase)
                    && !relative.Equals(@"src/MediaEngine.Api/Program.cs", StringComparison.OrdinalIgnoreCase)
                    && !relative.Equals(@"src/MediaEngine.Api/DependencyInjection/TuvimaStorageServiceCollectionExtensions.cs", StringComparison.OrdinalIgnoreCase)
                    && !relative.Equals(@"tests\MediaEngine.Web.Tests\UnifiedDetailComponentTests.cs", StringComparison.OrdinalIgnoreCase);
            })
            .Where(path => ContainsRemovedLibraryItemSurface(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path))
            .Take(20)
            .ToArray();

    private static IEnumerable<string> EnumerateTrackedFiles(string root)
    {
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);

        while (pendingDirectories.Count > 0)
        {
            var directory = pendingDirectories.Pop();
            foreach (var childDirectory in Directory.EnumerateDirectories(directory))
            {
                if (!IsIgnoredDirectory(childDirectory, root))
                {
                    pendingDirectories.Push(childDirectory);
                }
            }

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                yield return file;
            }
        }
    }

    private static bool ContainsRemovedLibraryItemSurface(string text) =>
        RemovedRootRoute.IsMatch(text)
        || text.Contains(RemovedImplementationSymbol, StringComparison.OrdinalIgnoreCase);

    private static bool IsIgnoredGeneratedSiteFile(string relativePath) =>
        relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .StartsWith($"site{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static bool IsIgnoredDirectory(string path, string root) =>
        IsIgnoredPath(Path.Combine(path, "__ignored_directory_probe__"), root);

    private static bool IsIgnoredPath(string path, string root)
    {
        var separator = Path.DirectorySeparatorChar;
        // A checkout itself can live under .tmp. Only ignore generated folders inside that checkout.
        path = separator + Path.GetRelativePath(root, path);
        return IsIgnoredGeneratedSiteFile(path[1..])
            || path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}node_modules{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}.data{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}logs{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}artifacts{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}.git{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}.claude{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}.tmp{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}TestResults{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}wwwroot{separator}lib{separator}", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".razor", ".css", ".js", ".json", ".md", ".xml", ".iss", ".ps1", ".bat", ".sql", ".yml", ".yaml", ".txt"
    };
}
