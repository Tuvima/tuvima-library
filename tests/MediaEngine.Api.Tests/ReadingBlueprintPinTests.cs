using System.Text.RegularExpressions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the Reading query text that moved from the shells in <c>src/MediaEngine.Api/Services/Reading</c> into the blueprints in
/// <c>src/MediaEngine.Storage/Reading</c>: the arguments each shell hands every blueprint call, that each shell still opens one
/// connection per read as before, and that the Series order, the access check and the top-line wording stay in the shells. The reads
/// themselves are exercised through the reader routes by <c>ReadBookFileEndpointTests</c>.
/// </summary>
public sealed class ReadingBlueprintPinTests
{
    [Theory]
    [InlineData("MediaEngine.Application/Reading/ReaderTitleService.cs", "ReaderTitleReadRepository.QueryTopLineFacts(connection, assetId, ct)")]
    [InlineData("MediaEngine.Api/Services/Reading/ReaderNextIssueService.cs", "ReaderNextIssueReadRepository.QueryOwningWork(connection, assetId, ct)")]
    [InlineData("MediaEngine.Api/Services/Reading/ReaderNextIssueService.cs", "ReaderNextIssueReadRepository.QueryOwnedMembers(connection, collectionId, ct)")]
    public void TheReadingShells_HandTheMovedQueriesTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", file));

        Assert.Contains(call, Squash(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MediaEngine.Application/Reading/ReaderTitleService.cs")]
    [InlineData("MediaEngine.Api/Services/Reading/ReaderNextIssueService.cs")]
    public void TheReadingShells_HoldNoQueryText_AndDoNotUseDapperDirectly(string file)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", file));

        Assert.DoesNotContain("using Dapper;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandDefinition", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(SELECT|INSERT|UPDATE|DELETE)\b[^\n]*\b(FROM|INTO|SET)\b", source);
    }

    [Fact]
    public void TheNextIssueShell_OpensOneConnectionPerRead_AsBeforeTheMove()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "Reading", "ReaderNextIssueService.cs"));

        Assert.Equal(2, Regex.Matches(source, @"database\.CreateConnection\(\)").Count);
        Assert.Contains("using (var connection = database.CreateConnection()) { current = ReaderNextIssueReadRepository.QueryOwningWork(", Squash(source), StringComparison.Ordinal);
        Assert.Contains("using (var connection = database.CreateConnection()) { members = ReaderNextIssueReadRepository.QueryOwnedMembers(", Squash(source), StringComparison.Ordinal);
    }

    [Fact]
    public void TheTitleShell_OpensOneConnectionAndPicksTheTopLineWordsItself_AsBeforeTheMove()
    {
        var source = Squash(File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Application", "Reading", "ReaderTitleService.cs")));

        Assert.Contains("using var connection = database.CreateConnection(); var rows = ReaderTitleReadRepository.QueryTopLineFacts(", source, StringComparison.Ordinal);
        Assert.Contains("rows.FirstOrDefault(r => r.Key == key && !string.IsNullOrWhiteSpace(r.Value)).Value?.Trim()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNextIssueShell_StillOrdersTheSeriesAndChecksAccessItself_AsBeforeTheMove()
    {
        var source = Squash(File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "Reading", "ReaderNextIssueService.cs")));

        Assert.Contains("SeriesOrdering.Order(", source, StringComparison.Ordinal);
        Assert.Contains("SeriesPositionPairs.SortValueOf(member.PlacementPosition) ?? member.WorkOrdinalSort", source, StringComparison.Ordinal);
        Assert.Contains("authorization.GetAuthorizedAssetIdsForWorkAsync(context, workId, profileId, ApplicationPermissionIds.LibraryRead, ct)", source, StringComparison.Ordinal);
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
