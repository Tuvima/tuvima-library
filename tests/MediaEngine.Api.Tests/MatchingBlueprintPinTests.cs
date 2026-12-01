using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the Matching query text that moved from the shells in <c>src/MediaEngine.Api/Services/Matching</c> into the blueprints in
/// <c>src/MediaEngine.Storage/Matching</c>: the arguments each shell hands every blueprint call, and that the shells still refuse an
/// unsupported scope before they read. The pairing rules themselves (what counts as unambiguous, what fails closed) stay in the shells;
/// the reads are exercised through them by the pairing and artwork route suites.
/// </summary>
public sealed class MatchingBlueprintPinTests
{
    [Theory]
    [InlineData("EpisodeStillReviewReadService.cs", "EpisodeStillReviewReadRepository.QueryArtworkLinkIds(connection, artworkAssetId, ct)")]
    [InlineData("EpisodeStillReviewReadService.cs", "EpisodeStillReviewReadRepository.QueryManagedVariant(connection, artworkAssetId)")]
    [InlineData("EpisodeStillReviewReadService.cs", "EpisodeStillReviewReadRepository.HasOwnedAssetUnder(connection, ownerWorkId, scope)")]
    [InlineData("EpisodeStillReviewReadService.cs", "EpisodeStillReviewReadRepository.QueryArtworkImpact(connection, ownerWorkId)")]
    [InlineData("EpisodeStillReviewReadService.cs", "EpisodeStillReviewReadRepository.QuerySharedImpact(connection, ownerWorkId, scope == \"TvShow\")")]
    [InlineData("PairingAssetReadService.cs", "PairingAssetReadRepository.QueryPairingAssets(connection, batch, ct)")]
    [InlineData("TvPairingLocalTargetReadService.cs", "TvPairingLocalTargetReadRepository.QueryShowsBySeriesId(connection, tvdbSeriesId, ct)")]
    [InlineData("TvPairingLocalTargetReadService.cs", "TvPairingLocalTargetReadRepository.QueryLocalTargets(connection, showWorkId, tvdbSeriesId, ids, ct)")]
    public void TheMatchingShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "Matching", file));

        Assert.Contains(call, Squash(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EpisodeStillReviewReadService.cs")]
    [InlineData("PairingAssetReadService.cs")]
    [InlineData("TvPairingLocalTargetReadService.cs")]
    public void TheMatchingShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "Matching", file));

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    [Theory]
    [InlineData("if (scope is not (\"TvShow\" or \"TvSeason\")) { return false; } using var connection = db.CreateConnection(); return EpisodeStillReviewReadRepository.HasOwnedAssetUnder(")]
    [InlineData("if (scope is not (\"TvShow\" or \"TvSeason\")) { return null; } using var connection = db.CreateConnection(); var existing = EpisodeStillReviewReadRepository.QuerySharedImpact(")]
    public void AnUnsupportedScopeIsRefusedBeforeTheShellReads_AsBeforeTheMove(string guardedRead)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "Matching", "EpisodeStillReviewReadService.cs"));

        Assert.Contains(guardedRead, Squash(source), StringComparison.Ordinal);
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
