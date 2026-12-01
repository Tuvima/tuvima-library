using Dapper;
using MediaEngine.Storage.EditSession;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the editor reads whose query text moved from the shells in <c>Services/EditSession</c> into the blueprints in
/// <c>src/MediaEngine.Storage/EditSession</c>: what each blueprint returns from a real temp data store, and the arguments each shell hands it.
/// </summary>
public sealed class EditSessionBlueprintPinTests : IDisposable
{
    private readonly EditorHeaderTestWorld _world = new("Show");

    [Fact]
    public void TheHeaderBlueprints_ReadOrdinalsFilesLengthsProgressTitlesAndTheTree_ForARealShow()
    {
        var show = _world.Work("TV", "parent", "The Show");
        var episode = _world.Work("TV", "child", "Pilot", parent: show, ordinal: 3);
        var asset = _world.File(episode, "Season 1/Pilot.mkv", durationSeconds: 1320);
        var profile = Guid.NewGuid();
        using var connection = _world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO user_states (user_id, asset_id, progress_pct) VALUES (@profile, @asset, 92.5);",
            new { profile, asset });

        Assert.Equal("child", EditorHeaderReadRepository.QueryWorkKind(connection, episode));
        Assert.Equal("Pilot", EditorHeaderReadRepository.QueryTitle(connection, episode));
        Assert.Null(EditorHeaderReadRepository.QueryWorkKind(connection, Guid.NewGuid()));
        Assert.Equal([(episode, (long?)3)], EditorHeaderReadRepository.QueryOrdinals(connection, [episode]).ToList());
        Assert.Equal([(episode, asset)], EditorHeaderReadRepository.QueryRepresentativeAssets(connection, [episode]).ToList());
        Assert.Equal([(asset, 1320d)], EditorHeaderReadRepository.QueryDurations(connection, [asset]).ToList());
        Assert.Equal([(asset, 92.5)], EditorHeaderReadRepository.QueryProgress(connection, profile, [asset]).ToList());
        Assert.Empty(EditorHeaderReadRepository.QueryProgress(connection, Guid.NewGuid(), [asset]));

        var tree = EditorHeaderReadRepository.QueryTreePaths(connection, show).ToList();
        var row = Assert.Single(tree);
        Assert.Equal(episode, row.WorkId);
        Assert.Equal(show, row.ParentWorkId);
        Assert.EndsWith("Pilot.mkv", row.FilePath, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHeaderBlueprint_ReadsTheLargestStoredValueOfEachWantedKey()
    {
        var episode = _world.Work("TV", "child", "Pilot");
        _world.Canonical(episode, "season_number", "2");
        _world.Canonical(episode, "runtime", "44");
        _world.Canonical(episode, "unwanted", "x");
        using var connection = _world.Database.CreateConnection();

        var values = EditorHeaderReadRepository.QueryKeyValues(connection, [episode], ["season_number", "runtime"])
            .OrderBy(row => row.Key, StringComparer.Ordinal)
            .ToList();

        Assert.Equal([(episode, "runtime", (string?)"44"), (episode, "season_number", (string?)"2")], values);
    }

    [Theory]
    [InlineData("EditorFolderTreeService.cs", "EditorFolderTreeReadRepository.QueryMediaFiles(connection, chunk)", "paths.Chunk(PathsPerQuery)")]
    [InlineData("EditorSeriesGuard.cs", "EditorSeriesReadRepository.QueryMediaType(connection, workId)", null)]
    [InlineData("EditorSeriesReadService.cs", "EditorSeriesReadRepository.QueryWorkIds(connection, collectionId, catalogOnly)", "new[] { false, true }")]
    [InlineData("EditorSeriesReadService.cs", "EditorSeriesReadRepository.QueryWorkKinds(connection, owned.Select(work => work.Id))", null)]
    [InlineData("EditorProviderMatchReader.cs", "EditorProviderMatchReadRepository.QueryFirstFiles(connection, hexes)", "item.WorkId.ToString(\"N\")")]
    [InlineData("EditorProviderMatchReader.cs", "EditorProviderMatchReadRepository.QueryKeyValues(connection, entityHexes, keys)", null)]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QueryWorkKind(connection, family.Current.EntityId)", "EditorHeaderReadRepository.QueryWorkKind(connection, family.Root.EntityId)")]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QueryOrdinals(connection, ids)", "EditorHeaderReadRepository.QueryRepresentativeAssets(connection, ids)")]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QueryDurations(connection, assetIds)", "EditorHeaderReadRepository.QueryProgress(connection, profile, assetIds)")]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QueryTreePaths(connection, rootId)", "EditorHeaderReadRepository.QueryTitle(connection, workId)")]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QuerySharedCover(connection, picked.AssetId)", "EditorHeaderReadRepository.QueryLinkedCover(connection, rootId)")]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QueryStoredCover(connection, workId)", "FindStoredCover(connection, rootId) ?? (currentId == rootId ? null : FindStoredCover(connection, currentId")]
    [InlineData("EditorHeaderReadService.cs", "ReadKeyValues(connection, ids, WorkValueKeys)", "ReadKeyValues(connection, assetIds, AssetValueKeys)")]
    [InlineData("EditorProviderMatchReader.cs", ".Append(rootWorkId.ToString(\"N\"))", "ReadKeyValues(connection, hexes, keys)")]
    [InlineData("EditorHeaderReadService.cs", "EditorHeaderReadRepository.QueryKeyValues(connection, entityIds, keys)", null)]
    [InlineData("EditorProviderMatchReader.cs", "ReadKeyValues(connection, firstFile.Values.Select(id => id.ToString(\"N\")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), keys)", null)]
    public void TheEditorShells_HandTheMovedReadsTheSameArguments_AsTheQueriesTheyReplaced(string file, string call, string? alsoPinned)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Api", "Services", "EditSession", file));

        Assert.Contains(call, source, StringComparison.Ordinal);
        if (alsoPinned is not null)
        {
            Assert.Contains(alsoPinned, source, StringComparison.Ordinal);
        }
    }

    public void Dispose() => _world.Dispose();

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
