using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the query text that moved from five loose services at the top of <c>src/MediaEngine.Api/Services</c> into the blueprints in
/// <c>src/MediaEngine.Storage/Enrichment</c>, <c>Pipeline</c> and <c>Upkeep</c>: the arguments each shell hands every blueprint call,
/// that each shell still opens the same connections, and that the rules around the reads (the libraries a lookup leaves out, the
/// batch sizes, the sweep limit, the filter on usable tracks) stay in the shells. The reads themselves are exercised by
/// <c>MusicSweepPlainKindTests</c>, <c>MusicSweepActiveIdentityTests</c> and <c>ServicesReadBlueprintCharacterizationTests</c>.
/// </summary>
public sealed class ServicesBlueprintPinTests
{
    [Theory]
    [InlineData("../../MediaEngine.Application/Enrichment/MusicAlbumManifestHostedService.cs", "MusicAlbumManifestReadRepository.QueryCandidates(connection, BatchSize, blockedLibraryIds, ct)")]
    [InlineData("../../MediaEngine.Application/Enrichment/MusicBrainzEnrichmentHostedService.cs", "MusicBrainzCandidateReadRepository.QueryCandidates(conn, BatchSize, blockedLibraryIds, ct)")]
    [InlineData("../../MediaEngine.Application/Enrichment/MissingUniverseSweepService.cs", "MissingUniverseSweepReadRepository.QueryMissingWorks(conn, MaxItemsPerSweep)")]
    [InlineData("../../MediaEngine.Application/Enrichment/MissingUniverseSweepService.cs", "MissingUniverseSweepReadRepository.QueryAssetIdForWork(conn, workId)")]
    [InlineData("../../MediaEngine.Application/Pipeline/LibraryReconciliationService.cs", "LibraryReconciliationReadRepository.QueryVaultAssetIds(connection)")]
    [InlineData("../../MediaEngine.Application/Upkeep/AssetExportService.cs", "AssetExportReadRepository.QueryWorkExportContext(conn, workId)")]
    public void TheServicesShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        Assert.Contains(call, Squash(Read(file)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../../MediaEngine.Application/Upkeep/AssetExportService.cs")]
    [InlineData("../../MediaEngine.Application/Pipeline/LibraryReconciliationService.cs")]
    [InlineData("../../MediaEngine.Application/Enrichment/MissingUniverseSweepService.cs")]
    [InlineData("../../MediaEngine.Application/Enrichment/MusicAlbumManifestHostedService.cs")]
    [InlineData("../../MediaEngine.Application/Enrichment/MusicBrainzEnrichmentHostedService.cs")]
    public void TheServicesShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = Read(file);

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateCommand", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    [Theory]
    [InlineData("../../MediaEngine.Application/Upkeep/AssetExportService.cs", 1)]
    [InlineData("../../MediaEngine.Application/Pipeline/LibraryReconciliationService.cs", 1)]
    [InlineData("../../MediaEngine.Application/Enrichment/MissingUniverseSweepService.cs", 2)]
    [InlineData("../../MediaEngine.Application/Enrichment/MusicAlbumManifestHostedService.cs", 1)]
    [InlineData("../../MediaEngine.Application/Enrichment/MusicBrainzEnrichmentHostedService.cs", 1)]
    public void TheServicesShells_OpenTheSameNumberOfConnectionsAsBeforeTheMove(string file, int connections)
    {
        Assert.Equal(connections, Regex.Matches(Read(file), @"\.CreateConnection\(\)").Count);
    }

    [Fact]
    public void TheMusicShells_StillLeaveOutBlockedLibrariesBeforeTheyReadAndFilterTheTracksThemselves()
    {
        var manifest = Squash(Read("../../MediaEngine.Application/Enrichment/MusicAlbumManifestHostedService.cs"));
        var musicBrainz = Squash(Read("../../MediaEngine.Application/Enrichment/MusicBrainzEnrichmentHostedService.cs"));

        Assert.Contains("ct.ThrowIfCancellationRequested(); // Albums whose files sit in a library that never looks anything up", manifest, StringComparison.Ordinal);
        Assert.Contains("var blockedLibraryIds = lookupGuard?.GetBlockedLibraryIds().Select(id => id.ToLowerInvariant()).ToArray() ?? []; using var connection = db.CreateConnection();", manifest, StringComparison.Ordinal);
        Assert.Contains("var blockedLibraryIds = _lookupGuard?.GetBlockedLibraryIds().Select(id => id.ToLowerInvariant()).ToArray() ?? []; using var conn = _db.CreateConnection();", musicBrainz, StringComparison.Ordinal);
        Assert.Contains(".Where(row => !string.IsNullOrWhiteSpace(row.Title))", musicBrainz, StringComparison.Ordinal);
    }

    // The shell's call is split over lines; the pin compares it with the whitespace squeezed out around brackets and commas.
    private static string Squash(string source) =>
        Regex.Replace(Regex.Replace(Regex.Replace(source, @"\s+", " "), @"\(\s+", "("), @"\s+\)", ")");

    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", file));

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
