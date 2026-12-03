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
    [InlineData("MusicAlbumManifestHostedService.cs", "MusicAlbumManifestReadRepository.QueryCandidates(connection, BatchSize, blockedLibraryIds, ct)")]
    [InlineData("MusicBrainzEnrichmentHostedService.cs", "MusicBrainzCandidateReadRepository.QueryCandidates(conn, BatchSize, blockedLibraryIds, ct)")]
    [InlineData("MissingUniverseSweepService.cs", "MissingUniverseSweepReadRepository.QueryMissingWorks(conn, MaxItemsPerSweep)")]
    [InlineData("MissingUniverseSweepService.cs", "MissingUniverseSweepReadRepository.QueryAssetIdForWork(conn, workId)")]
    [InlineData("LibraryReconciliationService.cs", "LibraryReconciliationReadRepository.QueryVaultAssetIds(connection)")]
    [InlineData("AssetExportService.cs", "AssetExportReadRepository.QueryWorkExportContext(conn, workId)")]
    public void TheServicesShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        Assert.Contains(call, Squash(Read(file)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AssetExportService.cs")]
    [InlineData("LibraryReconciliationService.cs")]
    [InlineData("MissingUniverseSweepService.cs")]
    [InlineData("MusicAlbumManifestHostedService.cs")]
    [InlineData("MusicBrainzEnrichmentHostedService.cs")]
    public void TheServicesShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = Read(file);

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateCommand", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    [Theory]
    [InlineData("AssetExportService.cs", 1)]
    [InlineData("LibraryReconciliationService.cs", 1)]
    [InlineData("MissingUniverseSweepService.cs", 2)]
    [InlineData("MusicAlbumManifestHostedService.cs", 1)]
    [InlineData("MusicBrainzEnrichmentHostedService.cs", 1)]
    public void TheServicesShells_OpenTheSameNumberOfConnectionsAsBeforeTheMove(string file, int connections)
    {
        Assert.Equal(connections, Regex.Matches(Read(file), @"\.CreateConnection\(\)").Count);
    }

    [Fact]
    public void TheMusicShells_StillLeaveOutBlockedLibrariesBeforeTheyReadAndFilterTheTracksThemselves()
    {
        var manifest = Squash(Read("MusicAlbumManifestHostedService.cs"));
        var musicBrainz = Squash(Read("MusicBrainzEnrichmentHostedService.cs"));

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
