using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the Security query text that moved from the shells in <c>src/MediaEngine.Api/Security</c> into the blueprints in
/// <c>src/MediaEngine.Storage/Security</c>: the arguments each shell hands every blueprint call, and the order in which the access
/// check asks its questions. The checks themselves (who may open what) stay in the shells; the reads are exercised through them by the
/// access, passkey and projection suites.
/// </summary>
public sealed class SecurityBlueprintPinTests
{
    [Theory]
    [InlineData("AccountPasskeyStore.cs", "AccountPasskeyStoreRepository.UpsertPasskey(conn, passkey.CredentialId, user.Id, passkey.Name ?? \"Passkey\", json, passkey.CreatedAt.ToString(\"O\"), DateTimeOffset.UtcNow.ToString(\"O\"), ct)")]
    [InlineData("AccountPasskeyStore.cs", "AccountPasskeyStoreRepository.QueryPasskeyJson(conn, user.Id, ct)")]
    [InlineData("AccountPasskeyStore.cs", "AccountPasskeyStoreRepository.QueryAccountOfPasskey(conn, credentialId, ct)")]
    [InlineData("AccountPasskeyStore.cs", "AccountPasskeyStoreRepository.QueryPasskeyJson(conn, user.Id, credentialId, ct)")]
    [InlineData("AccountPasskeyStore.cs", "AccountPasskeyStoreRepository.DeletePasskey(conn, user.Id, credentialId, ct)")]
    [InlineData("AuthorizedDisplayProjectionReadService.cs", "AuthorizedDisplayProjectionReadRepository.IsWork(connection, id)")]
    [InlineData("AuthorizedDisplayProjectionReadService.cs", "AuthorizedDisplayProjectionReadRepository.QueryAuthorizedAssets(connection, scope.Content.IsUnrestricted, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryArtworkLinkOwner(connection, linkId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryArtworkVariantOwner(connection, variantId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryWorkAssetIds(connection, workId, profileId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryCharacterOfPortrait(connection, portraitId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryWorkIdsOfQid(connection, qid, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryCollectionIdsOfQid(connection, qid, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryPersonIdsOfQid(connection, qid, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryCharacterIdsOfQid(connection, qid, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryAssetResource(connection, assetId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryContentRatings(connection, assetId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryEntityAssetIds(connection, normalized, entityId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryDynamicCollection(connection, collectionId, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.QueryAssetIdsOfWorkTrees(connection, chunk, ct)")]
    [InlineData("CatalogueResourceAuthorization.cs", "CatalogueResourceReadRepository.IsEmptyManualCollection(connection, entityId, ct)")]
    public void TheSecurityShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Security", file));

        Assert.Contains(call, Squash(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AccountPasskeyStore.cs")]
    [InlineData("AuthorizedDisplayProjectionReadService.cs")]
    [InlineData("CatalogueResourceAuthorization.cs")]
    public void TheSecurityShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Security", file));

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    [Fact]
    public void AQidIsLookedUpAmongWorksThenCollectionsThenPeopleThenCharacters_AsBeforeTheMove()
    {
        var source = Squash(File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Security", "CatalogueResourceAuthorization.cs")));

        var order = new[] { "QueryWorkIdsOfQid(", "QueryCollectionIdsOfQid(", "QueryPersonIdsOfQid(", "QueryCharacterIdsOfQid(" }
            .Select(call => source.IndexOf(call, StringComparison.Ordinal)).ToArray();

        Assert.All(order, index => Assert.True(index >= 0));
        Assert.Equal(order.OrderBy(index => index), order);
    }

    [Fact]
    public void AnAssetsVaultMarkIsLookedAtAfterItsLibraryIsRead_AndBeforeAnyGrantOrFeatureIsChecked()
    {
        var source = Squash(File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Security", "CatalogueResourceAuthorization.cs")));
        var start = source.IndexOf("QueryAssetResource(connection, assetId, ct)", StringComparison.Ordinal);
        Assert.True(start >= 0);

        var tail = source[start..];
        var vault = tail.IndexOf("vault.HidesLibrary(resource.LibraryId)", StringComparison.Ordinal);
        var feature = tail.IndexOf("FeatureFor(", StringComparison.Ordinal);

        Assert.True(vault > 0, "The Vault check must follow the library read.");
        Assert.True(feature > vault, "The Vault check must come before the feature check.");
    }

    // The shell's call is split over lines; the pin compares it with the whitespace squeezed out around brackets and commas.
    private static string Squash(string source) =>
        Regex.Replace(Regex.Replace(Regex.Replace(source, @"\s+", " "), @"\(\s+", "("), @"\s+\)", ")");

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
