using System.Reflection;
using MediaEngine.Api.Endpoints;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the rules that decide which scopes an item has in the universal editor, what each scope may do, which one opens first and
/// which one is its parent (health pass WP19, decision D2: a move changes nothing). The rules are private routines, so the tests call
/// them through <see cref="Rules"/>, the one place that names where they live.
/// </summary>
public sealed class EditorScopeRulesCharacterizationTests
{
    private static readonly Guid Work = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Root = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Parent = Guid.Parse("00000000-0000-0000-0000-000000000003");

    // ---- what each scope may do ----------------------------------------------------------------------------------------------

    [Theory]
    // media type, scope, can edit artwork, has a file, how the Qid was resolved, then: tabs | content label | retail | canonical | canonical owner | artwork | artwork owner | files | history owner
    [InlineData("TV", "series", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|aggregate|series")]
    [InlineData("TV", "series", true, false, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|aggregate|series")]
    [InlineData("TV", "season", true, true, null, "details,artwork,links,file|-|owned|inherited|series|owned|-|aggregate|series")]
    [InlineData("TV", "episode", true, true, null, "details,artwork,links,file|-|owned|inherited|series|owned|-|item|series")]
    [InlineData("TV", "episode", true, false, null, "details,artwork,links|-|owned|inherited|series|owned|-|none|series")]
    [InlineData("Music", "album", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|aggregate|album")]
    [InlineData("Music", "track", false, true, null, "details,links,file|-|owned|shared|album|inherited|album|item|album")]
    [InlineData("Audiobooks", "series", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|aggregate|series")]
    [InlineData("Books", "series", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|aggregate|series")]
    [InlineData("Comics", "series", true, false, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|aggregate|series")]
    [InlineData("Audiobooks", "audiobook", true, true, null, "details,chapters,artwork,links,file,history|Chapters|owned|shared|-|owned|-|item|audiobook")]
    [InlineData("Audiobooks", "item", true, false, null, "details,chapters,artwork,links,history|Chapters|owned|shared|-|owned|-|none|item")]
    [InlineData("Comics", "issue", true, true, null, "details,artwork,links,file|-|owned|owned|-|owned|-|item|series")]
    [InlineData("Comics", "issue", true, true, "comic_series_rollup", "details,artwork,links,file|-|owned|inherited|series|owned|-|item|series")]
    [InlineData("Comics", "item", true, true, "comic_series_rollup", "details,artwork,links,file,history|-|owned|owned|-|owned|-|item|item")]
    [InlineData("Movies", "item", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|item|item")]
    [InlineData("Videos", "video", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|item|video")]
    [InlineData("Books", "book", true, false, null, "details,artwork,links,history|-|owned|owned|-|owned|-|none|book")]
    [InlineData("Books", "book", false, true, null, "details,links,file,history|-|owned|owned|-|none|-|item|book")]
    [InlineData("Documents", "item", true, true, null, "details,artwork,links,file,history|-|owned|owned|-|owned|-|item|item")]
    public void AScopeOffersTheTabsAndModesItsKindOfItemCalls(
        string mediaType, string scopeId, bool canEditArtwork, bool hasFile, string? qidMethod, string expected)
    {
        var scope = Scope(scopeId, mediaType, canEditArtwork: canEditArtwork, file: hasFile ? "/library/Dune/file.ext" : null);

        var capabilities = Rules.Capabilities(scope, qidMethod);

        Assert.Equal(expected, Describe(capabilities));
    }

    [Theory]
    [InlineData("Books", "book", true, true, "details,artwork,links,file,history")]
    [InlineData("Books", "book", false, true, "details,links,file,history")]
    [InlineData("TV", "episode", true, false, "details,artwork,links")]
    public void TheTabsOfASyntheticScope_FollowTheSameCapabilities(string mediaType, string scopeId, bool canEditArtwork, bool hasFile, string expected)
    {
        var tabs = Rules.AvailableTabs("edit", mediaType, scopeId, canEditArtwork, hasFile ? "/library/file.ext" : null);

        Assert.Equal(expected, string.Join(",", tabs));
    }

    // ---- which scopes an item has ----------------------------------------------------------------------------------------------

    [Fact]
    public void AMovieOnItsOwn_HasTheOneMovieScope_ReadingTheTitleAndDirectorFromItsValues()
    {
        var scopes = Rules.Scopes(Launch("Movies", "standalone"), null, Values(("title", "Alien"), ("year", "1979")), null, Values());

        var scope = Assert.Single(scopes);
        Assert.Equal(("item", "Movie", 0, Work, Work, "Alien", "1979", "movie_identity"), Brief(scope));
        Assert.True(scope.CanEditFields);
        Assert.True(scope.CanEditArtwork);
        Assert.Equal("Movie metadata and artwork live here.", scope.ScopeSummary);
        Assert.Null(scope.ReadOnlyHint);
    }

    [Fact]
    public void AFilmInAFilmSeries_HasTheFilmSeriesScopeThenTheMovie()
    {
        var launch = Launch("Movies", "child", parent: Root, root: Root);

        var scopes = Rules.Scopes(launch, null, Values(("title", "Aliens"), ("year", "1986")), null, Values(("title", "Alien Collection"), ("year", "1979")));

        Assert.Equal(
            [("series", "Film series", 0, Root, Root, "Alien Collection", "1979", "series"), ("item", "Movie", 1, Work, Work, "Aliens", "1986", "movie_identity")],
            scopes.Select(Brief));
        Assert.Equal("Series appearance and ordered movies live here.", scopes[0].ScopeSummary);
    }

    [Fact]
    public void AFilmSeriesOpenedOnItsOwn_HasOnlyTheFilmSeriesScope()
    {
        var scopes = Rules.Scopes(Launch("Movies", "parent"), null, Values(("title", "Alien Collection")), null, Values(("title", "Alien Collection")));

        Assert.Equal(["series"], scopes.Select(scope => scope.ScopeId));
    }

    [Theory]
    [InlineData("Books", "book", "Book", "book_identity", "Book series details and ordered works live here.", "Book metadata and owned artwork live here.")]
    [InlineData("Comics", "issue", "Issue", "issue", "Comic series details and ordered works live here.", "Issue metadata and owned artwork live here.")]
    [InlineData("Audiobooks", "audiobook", "Audiobook", "audiobook_identity", "Audiobook series details and ordered works live here.", "Audiobook metadata and owned artwork live here.")]
    public void ABookComicOrAudiobookInASeries_HasTheSeriesScopeThenItsOwn_NamedForItsKind(
        string mediaType, string leafId, string leafLabel, string targetGroup, string seriesSummary, string leafSummary)
    {
        var launch = Launch(mediaType, "child", parent: Root, root: Root);

        var scopes = Rules.Scopes(launch, null, Values(("title", "Dune Messiah"), ("series", "Dune"), ("year", "1969")), null, Values(("title", "Dune")));

        Assert.Equal(["series", leafId], scopes.Select(scope => scope.ScopeId));
        Assert.Equal(("series", "Series", 0, Root, Root, "Dune", "1969", "series"), Brief(scopes[0]));
        Assert.Equal((leafId, leafLabel, 1, Work, Work, "Dune Messiah", "Dune", targetGroup), Brief(scopes[1]));
        Assert.Equal(seriesSummary, scopes[0].ScopeSummary);
        Assert.Equal(leafSummary, scopes[1].ScopeSummary);
        Assert.Equal("Series-owned information is inherited from Dune.", scopes[1].ReadOnlyHint);
    }

    [Fact]
    public void ABookOnItsOwn_HasOnlyItsOwnScope_WithNoInheritedHint()
    {
        var scopes = Rules.Scopes(Launch("Books", "standalone"), null, Values(("title", "Dune")), null, Values());

        var scope = Assert.Single(scopes);
        Assert.Equal(("book", "Book", 0, Work, Work, "Dune", "Dune", "book_identity"), Brief(scope));
        Assert.Null(scope.ReadOnlyHint);
    }

    [Fact]
    public void ASeriesOfBooksOpenedOnItsOwn_HasOnlyTheSeriesScope()
    {
        var scopes = Rules.Scopes(Launch("Books", "parent"), null, Values(("title", "Dune")), null, Values(("title", "Dune")));

        Assert.Equal(["series"], scopes.Select(scope => scope.ScopeId));
    }

    [Fact]
    public void AnAlbumTrack_HasTheAlbumScopeThenTheTrack_TheTrackWithoutArtwork()
    {
        var launch = Launch("Music", "child", parent: Parent, root: Parent);

        var scopes = Rules.Scopes(launch, null, Values(("title", "Heroes")), null, Values(("album", "Heroes")));

        Assert.Equal(["album", "track"], scopes.Select(scope => scope.ScopeId));
        Assert.Equal(Parent, scopes[0].FieldEntityId);
        Assert.Equal(Work, scopes[1].FieldEntityId);
        Assert.Null(scopes[1].ArtworkOwnerEntityId);
        Assert.False(scopes[1].CanEditArtwork);
        Assert.Equal("Track artwork is inherited from the album.", scopes[1].ReadOnlyHint);
        Assert.Equal("Heroes", scopes[0].DisplayTitle);
    }

    [Fact]
    public void AnAlbumOpenedOnItsOwn_HasOnlyTheAlbumScope()
    {
        var scopes = Rules.Scopes(Launch("Music", "parent"), null, Values(("title", "Heroes")), null, Values(("title", "Heroes")));

        Assert.Equal(["album"], scopes.Select(scope => scope.ScopeId));
    }

    [Fact]
    public void AnythingElse_HasOneItemScope()
    {
        var scopes = Rules.Scopes(Launch("Documents", "standalone"), null, Values(("title", "Manual"), ("series", "Guides")), null, Values());

        var scope = Assert.Single(scopes);
        Assert.Equal(("item", "Item", 0, Work, Work, "Manual", "Guides", "item"), Brief(scope));
        Assert.Equal("Item metadata and artwork live here.", scope.ScopeSummary);
    }

    [Fact]
    public void AnItemWithNoTitleAtAll_IsCalledItem()
    {
        var scopes = Rules.Scopes(Launch("Documents", "standalone"), null, Values(), null, Values());

        Assert.Equal("Item", Assert.Single(scopes).DisplayTitle);
    }

    // ---- which scope opens first -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TV", "child", false, "episode")]
    [InlineData("TV", "parent", true, "season")]
    [InlineData("TV", "parent", false, "series")]
    [InlineData("TV", "standalone", false, "series")]
    [InlineData("Music", "child", false, "track")]
    [InlineData("Music", "parent", false, "album")]
    [InlineData("Comics", "parent", false, "series")]
    [InlineData("Comics", "child", false, "issue")]
    [InlineData("Books", "parent", false, "series")]
    [InlineData("Books", "child", true, "book")]
    [InlineData("Audiobooks", "parent", false, "series")]
    [InlineData("Audiobooks", "standalone", false, "audiobook")]
    [InlineData("Movies", "child", false, "item")]
    [InlineData("Videos", "parent", true, "section")]
    [InlineData("Videos", "parent", false, "series")]
    [InlineData("Videos", "child", true, "video")]
    [InlineData("Documents", "standalone", false, "first")]
    public void TheEditorOpensOnTheScopeThatSuitsHowTheItemWasOpened(string mediaType, string kind, bool hasParent, string expected)
    {
        var scopes = new[] { "first", "series", "season", "episode", "album", "track", "issue", "book", "audiobook", "item", "section", "video" }
            .Select(id => Scope(id, mediaType)).ToList();
        var launch = Launch(mediaType, kind, parent: hasParent ? Parent : null);

        Assert.Equal(expected, Rules.DefaultScope(launch, scopes));
    }

    [Fact]
    public void WhenTheSuitableScopeIsMissing_TheEditorOpensOnTheFirstOne()
    {
        var scopes = new[] { Scope("series", "TV") };

        Assert.Equal("series", Rules.DefaultScope(Launch("TV", "child"), scopes));
    }

    // ---- which scope is the parent ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TV", "episode", "season,series", "season")]
    [InlineData("TV", "episode", "series", "series")]
    [InlineData("TV", "season", "series", "series")]
    [InlineData("TV", "series", "series", null)]
    [InlineData("Music", "track", "album,track", "album")]
    [InlineData("Movies", "item", "series,item", "series")]
    [InlineData("Movies", "item", "item", null)]
    [InlineData("Books", "book", "series,book", "series")]
    [InlineData("Comics", "issue", "series,issue", "series")]
    [InlineData("Audiobooks", "audiobook", "series,audiobook", "series")]
    [InlineData("Documents", "item", "series,item", null)]
    public void AScopeNamesItsParentOnlyWhenTheItemHasOne(string mediaType, string scopeId, string present, string? expected)
    {
        var scopes = present.Split(',').Select(id => Scope(id, mediaType)).ToList();

        Assert.Equal(expected, Rules.ParentScope(mediaType, scopeId, scopes));
    }

    // ---- the words beside the file ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "ok", "No file")]
    [InlineData("", "ok", "No file")]
    [InlineData("/a.epub", "ok", "Synced to canonical")]
    [InlineData("/a.epub", " RETRY ", "Sync retry scheduled")]
    [InlineData("/a.epub", "failed", "Sync failed")]
    [InlineData("/a.epub", null, "Not synced")]
    [InlineData("/a.epub", "pending", "Not synced")]
    public void TheFileSyncStatus_IsPutInWords(string? path, string? writeback, string expected)
    {
        Assert.Equal(expected, Rules.FileSyncStatus(path, writeback));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------

    private static string Describe(object capabilities) => string.Join(
        "|",
        string.Join(",", (IEnumerable<string>)Read(capabilities, "AvailableTabs")!),
        Read(capabilities, "ContentTabLabel") ?? "-",
        Read(capabilities, "RetailIdentityMode"),
        Read(capabilities, "CanonicalIdentityMode"),
        Read(capabilities, "CanonicalIdentityOwnerScopeId") ?? "-",
        Read(capabilities, "ArtworkMode"),
        Read(capabilities, "ArtworkOwnerScopeId") ?? "-",
        Read(capabilities, "FilesMode"),
        Read(capabilities, "HistoryOwnerScopeId") ?? "-");

    private static object? Read(object target, string property) => target.GetType().GetProperty(property)!.GetValue(target);

    private static (string, string, int, Guid, Guid?, string, string?, string) Brief(MetadataEndpoints.EditorScopeResolution scope) =>
        (scope.ScopeId, scope.Label, scope.Order, scope.FieldEntityId, scope.ArtworkOwnerEntityId, scope.DisplayTitle, scope.DisplaySubtitle, scope.CanonicalTargetGroup);

    private static MetadataEditorLaunchContext Launch(string mediaType, string kind, Guid? parent = null, Guid? root = null) =>
        new(Work, "Work", Work, parent, root ?? Guid.Empty, mediaType, kind, null, "/library/Dune/Dune.ext", null);

    private static IReadOnlyDictionary<string, string> Values(params (string Key, string Value)[] values) =>
        values.ToDictionary(value => value.Key, value => value.Value, StringComparer.OrdinalIgnoreCase);

    private static MetadataEndpoints.EditorScopeResolution Scope(string scopeId, string mediaType, bool canEditArtwork = true, string? file = null) =>
        new(scopeId, scopeId, 0, Work, "Work", canEditArtwork ? Work : null, canEditArtwork ? "Work" : null, scopeId, null, scopeId, scopeId, null, null,
            CanEditFields: true, CanEditArtwork: canEditArtwork, MediaType: mediaType, ArtworkFolderPath: null, RepresentativeMediaFilePath: file);

    /// <summary>The one place that names where the scope rules live.</summary>
    private static class Rules
    {
        private static readonly Type Owner = typeof(MetadataEndpoints);

        public static object Capabilities(MetadataEndpoints.EditorScopeResolution scope, string? qidMethod) =>
            Call("BuildEditorScopeCapabilities", scope, qidMethod)!;

        public static IReadOnlyList<string> AvailableTabs(string mode, string mediaType, string scopeId, bool canEditArtwork, string? file) =>
            (IReadOnlyList<string>)Call("BuildEditorAvailableTabs", mode, mediaType, scopeId, canEditArtwork, file)!;

        public static IReadOnlyList<MetadataEndpoints.EditorScopeResolution> Scopes(
            MetadataEditorLaunchContext launch, object? detail, IReadOnlyDictionary<string, string> values, object? rootDetail, IReadOnlyDictionary<string, string> rootValues) =>
            (IReadOnlyList<MetadataEndpoints.EditorScopeResolution>)Call("BuildEditorScopes", launch, detail, values, rootDetail, rootValues)!;

        public static string DefaultScope(MetadataEditorLaunchContext launch, IReadOnlyList<MetadataEndpoints.EditorScopeResolution> scopes) =>
            (string)Call("GetDefaultEditorScope", launch, scopes)!;

        public static string? ParentScope(string mediaType, string scopeId, IReadOnlyList<MetadataEndpoints.EditorScopeResolution> scopes) =>
            (string?)Call("ResolveParentFieldScopeId", mediaType, scopeId, scopes);

        public static string FileSyncStatus(string? path, string? writeback) => (string)Call("BuildFileMetadataSyncStatus", path, writeback)!;

        private static object? Call(string name, params object?[] arguments)
        {
            var method = Owner.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(method);
            return method.Invoke(null, arguments);
        }
    }
}
