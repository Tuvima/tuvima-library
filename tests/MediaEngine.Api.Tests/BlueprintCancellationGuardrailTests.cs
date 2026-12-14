using System.Data;
using System.Text.RegularExpressions;
using MediaEngine.Storage.Artwork;
using MediaEngine.Storage.Details;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Enrichment;
using MediaEngine.Storage.Matching;
using MediaEngine.Storage.Playback;
using MediaEngine.Storage.Reading;
using MediaEngine.Storage.ReadServices;
using MediaEngine.Storage.Security;
using MediaEngine.Storage.View;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The read blueprints run Dapper synchronously, which ignores the token inside a command, so each public blueprint
/// method that takes a token must check it before it reads (a request cancelled before a read starts must not run it).
/// </summary>
public sealed class BlueprintCancellationGuardrailTests
{
    private static readonly string[] BlueprintFolders = ["Display", "Details", "EditSession", "ReadServices", "View", "Security", "Matching", "Reading", "Enrichment", "Pipeline", "Upkeep", "Artwork"];

    // The Playback folder also holds older repositories (with their own connections and queues), so its blueprints are named.
    private static readonly string[] BlueprintFiles =
    [
        "Playback/AudiobookChapterOwnershipReadRepository.cs",
        "Playback/PlaybackManifestReadRepository.cs",
        "Playback/PlayerPlayableWorkReadRepository.cs",
        "Playback/UserPlaybackSettingsStoreRepository.cs",
    ];

    private static readonly Regex MethodStart = new(
        @"^[ \t]*(?:public|internal)\s+(?:static\s+|async\s+)*[^=;(\n]*?\b(?<name>\w+)\s*(?:<[^>]*>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex TokenParameter = new(@"CancellationToken\s+(?<name>\w+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void EveryPublicBlueprintMethodThatTakesAToken_ChecksItBeforeItReads()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        var checkedMethods = 0;
        var files = BlueprintFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, "src", "MediaEngine.Storage", folder), "*.cs"))
            .Concat(BlueprintFiles.Select(file => Path.Combine(root, "src", "MediaEngine.Storage", file)));
        foreach (var path in files)
        {
            var source = File.ReadAllText(path);
            checkedMethods += CountMethodsWithToken(source);
            foreach (var name in MethodsThatNeverCheckTheirToken(source))
            {
                offenders.Add($"{Path.GetRelativePath(root, path).Replace('\\', '/')}: {name}");
            }
        }

        Assert.True(checkedMethods > 100, "The scan should see every blueprint method that takes a token; it saw " + checkedMethods);
        Assert.True(
            offenders.Count == 0,
            "Blueprints run Dapper synchronously, so each public method that takes a CancellationToken must call ThrowIfCancellationRequested before it reads:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheScanner_FlagsABlueprintMethodThatTakesATokenAndNeverChecksIt()
    {
        const string source = """
            public static class Violators
            {
                public static List<int> BlockBody(IDbConnection conn, CancellationToken ct)
                {
                    return conn.Query<int>(new CommandDefinition("SELECT 1", cancellationToken: ct)).AsList();
                }

                public static List<int> ExpressionBody(
                    IDbConnection conn, CancellationToken token) =>
                    conn.Query<int>(new CommandDefinition("SELECT 1", cancellationToken: token)).AsList();

                public static List<int> Checked(IDbConnection conn, CancellationToken ct)
                {
                    ct.ThrowIfCancellationRequested();
                    return [];
                }

                public static List<int> TakesNoToken(IDbConnection conn)
                {
                    return [];
                }
            }
            """;

        var offenders = MethodsThatNeverCheckTheirToken(source);

        Assert.Equal(["BlockBody", "ExpressionBody"], offenders.OrderBy(name => name, StringComparer.Ordinal));
    }

    public static IEnumerable<object[]> BlueprintReads()
    {
        yield return Read("DisplayFormatReadRepository.QueryOwnedFiles", (conn, ct) => DisplayFormatReadRepository.QueryOwnedFiles(conn, ct));
        yield return Read("ContributorShelfReadRepository.QueryContributorCredits", (conn, ct) => ContributorShelfReadRepository.QueryContributorCredits(conn, ct));
        yield return Read("DisplayVisibleWorkReadRepository.QueryVisibleWorksAsync", (conn, ct) => DisplayVisibleWorkReadRepository.QueryVisibleWorksAsync(conn, ct));
        yield return Read("DetailMediaGroupReadRepository.QueryAudiobookAssetRowsAsync", (conn, ct) => DetailMediaGroupReadRepository.QueryAudiobookAssetRowsAsync(conn, Guid.NewGuid(), ct));
        yield return Read("ArtworkLibraryReadRepository.ReadBaseRows", (conn, ct) => ArtworkLibraryReadRepository.ReadBaseRows(conn, null, null, ct));
        yield return Read("CollectionCatalogReadRepository.CountSongsAsync", (conn, ct) => CollectionCatalogReadRepository.CountSongsAsync(conn, Guid.NewGuid(), ct));
        yield return Read("AudiobookChapterOwnershipReadRepository.OwnsAudiobookAssetAsync", (conn, ct) => AudiobookChapterOwnershipReadRepository.OwnsAudiobookAssetAsync(conn, Guid.NewGuid(), Guid.NewGuid(), ct));
        yield return Read("EpisodeStillReviewReadRepository.QueryArtworkLinkIds", (conn, ct) => EpisodeStillReviewReadRepository.QueryArtworkLinkIds(conn, Guid.NewGuid(), ct));
        yield return Read("PairingAssetReadRepository.QueryPairingAssets", (conn, ct) => PairingAssetReadRepository.QueryPairingAssets(conn, [Guid.NewGuid()], ct));
        yield return Read("TvPairingLocalTargetReadRepository.QueryShowsBySeriesId", (conn, ct) => TvPairingLocalTargetReadRepository.QueryShowsBySeriesId(conn, "1", ct));
        yield return Read("TvPairingLocalTargetReadRepository.QueryLocalTargets", (conn, ct) => TvPairingLocalTargetReadRepository.QueryLocalTargets(conn, Guid.NewGuid(), "1", ["2"], ct));
        yield return Read("ArtworkWritebackRepository.QueryMusicAssetIdsAfter", (conn, ct) => ArtworkWritebackRepository.QueryMusicAssetIdsAfter(conn, null, 40, ct));
        yield return Read("MusicAlbumManifestReadRepository.QueryCandidates", (conn, ct) => MusicAlbumManifestReadRepository.QueryCandidates(conn, 100, ["blocked"], ct));
        yield return Read("MusicBrainzCandidateReadRepository.QueryCandidates", (conn, ct) => MusicBrainzCandidateReadRepository.QueryCandidates(conn, 25, ["blocked"], ct));
        yield return Read("ReaderTitleReadRepository.QueryTopLineFacts", (conn, ct) => ReaderTitleReadRepository.QueryTopLineFacts(conn, Guid.NewGuid(), ct));
        yield return Read("ReaderNextIssueReadRepository.QueryOwningWork", (conn, ct) => ReaderNextIssueReadRepository.QueryOwningWork(conn, Guid.NewGuid(), ct));
        yield return Read("ReaderNextIssueReadRepository.QueryOwnedMembers", (conn, ct) => ReaderNextIssueReadRepository.QueryOwnedMembers(conn, Guid.NewGuid(), ct));
        yield return Read("AccountPasskeyStoreRepository.QueryPasskeyJson", (conn, ct) => AccountPasskeyStoreRepository.QueryPasskeyJson(conn, Guid.NewGuid(), ct));
        yield return Read("AuthorizedDisplayProjectionReadRepository.QueryAuthorizedAssets", (conn, ct) => AuthorizedDisplayProjectionReadRepository.QueryAuthorizedAssets(conn, false, ct));
        yield return Read("CatalogueResourceReadRepository.QueryAssetResource", (conn, ct) => CatalogueResourceReadRepository.QueryAssetResource(conn, Guid.NewGuid(), ct));
        yield return Read("CatalogueResourceReadRepository.QueryEntityAssetIds", (conn, ct) => CatalogueResourceReadRepository.QueryEntityAssetIds(conn, "unknown", Guid.NewGuid(), ct));
        yield return Read("ViewOtherPeopleReadRepository.QueryOtherPeople", (conn, ct) => ViewOtherPeopleReadRepository.QueryOtherPeople(conn, null, ct));
        yield return Read("ViewPersistenceReadRepository.QueryAuthorizedContent", (conn, ct) => ViewPersistenceReadRepository.QueryAuthorizedContent(conn, Guid.NewGuid(), "primary", Guid.NewGuid(), ct));
        yield return Read("ViewSharedContributionStoreRepository.QueryContribution", (conn, ct) => ViewSharedContributionStoreRepository.QueryContribution(conn, Guid.NewGuid(), ct));
        yield return Read("ViewSharedTransferStoreRepository.QueryTransferFiles", (conn, ct) => ViewSharedTransferStoreRepository.QueryTransferFiles(conn, Guid.NewGuid(), ct));
    }

    [Theory]
    [MemberData(nameof(BlueprintReads))]
    public void ABlueprintReadWhoseTokenIsAlreadyCancelled_Throws_AndNeverTouchesTheConnection(string name, Action<IDbConnection, CancellationToken> read)
    {
        var connection = new TouchCountingConnection();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => read(connection, cancelled.Token));

        Assert.True(connection.Touches == 0, $"{name} ran against the connection ({connection.Touches} calls) although its token was already cancelled.");
    }

    private static object[] Read(string name, Action<IDbConnection, CancellationToken> read) => [name, read];

    private static int CountMethodsWithToken(string source) => TokenMethods(source).Count();

    private static List<string> MethodsThatNeverCheckTheirToken(string source) =>
        TokenMethods(source).Where(method => !method.Body.Contains("ThrowIfCancellationRequested", StringComparison.Ordinal))
            .Select(method => method.Name).ToList();

    private static IEnumerable<(string Name, string Body)> TokenMethods(string rawSource)
    {
        var source = rawSource.Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (Match match in MethodStart.Matches(source))
        {
            if (Regex.IsMatch(match.Value, @"\b(class|record|struct)\b"))
            {
                continue;
            }

            var open = match.Index + match.Length - 1;
            var close = MatchingClose(source, open, '(', ')');
            if (close < 0 || !TokenParameter.IsMatch(source.AsSpan(open, close - open + 1).ToString()))
            {
                continue;
            }

            var start = close + 1;
            while (start < source.Length && char.IsWhiteSpace(source[start]))
            {
                start++;
            }

            string body;
            if (start < source.Length && source[start] == '{')
            {
                var end = MatchingClose(source, start, '{', '}');
                body = end < 0 ? source[start..] : source[start..(end + 1)];
            }
            else
            {
                // Expression body: it runs to the end of the statement.
                var end = source.IndexOf(";\n", start, StringComparison.Ordinal);
                body = end < 0 ? source[start..] : source[start..(end + 1)];
            }

            yield return (match.Groups["name"].Value, body);
        }
    }

    private static int MatchingClose(string source, int open, char opening, char closing)
    {
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == opening)
            {
                depth++;
            }
            else if (source[i] == closing && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    /// <summary>A connection that counts every use, so a test can show a read never reached it.</summary>
    private sealed class TouchCountingConnection : IDbConnection
    {
        public int Touches { get; private set; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public string ConnectionString { get => Touch(string.Empty); set => Touch(0); }
        public int ConnectionTimeout => Touch(0);
        public string Database => Touch(string.Empty);
        public ConnectionState State => Touch(ConnectionState.Closed);

        public IDbTransaction BeginTransaction() => throw new InvalidOperationException("not used");
        public IDbTransaction BeginTransaction(IsolationLevel il) => throw new InvalidOperationException("not used");
        public void ChangeDatabase(string databaseName) => Touch(0);
        public void Close() => Touch(0);
        public IDbCommand CreateCommand() => throw new InvalidOperationException("not used");
        public void Open() => Touch(0);
        public void Dispose()
        {
        }

        private T Touch<T>(T value)
        {
            Touches++;
            return value;
        }
    }
}
