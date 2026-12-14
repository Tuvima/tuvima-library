using Dapper;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the playback reads whose query text moved from the shells in <c>Services/Playback</c> into the blueprints in
/// <c>src/MediaEngine.Storage/Playback</c>: what they return from a real temp data store, and the arguments each shell hands them.
/// </summary>
public sealed class PlaybackBlueprintPinTests : IDisposable
{
    private readonly EditorHeaderTestWorld _world = new("Show");

    [Fact]
    public void TheManifestBlueprints_ReadTheMediaTypeTheVaultMarkAndTheNewestSavedPlace_OfAFile()
    {
        var film = _world.Work("Movies", "standalone", "The Film");
        var asset = _world.File(film, "The Film.mkv");
        var profile = Guid.NewGuid();
        using var connection = _world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO user_states (user_id, asset_id, progress_pct, last_accessed, extended_properties) VALUES (@profile, @asset, 41.5, '2026-01-02 03:04:05', '{\"position_seconds\":90}');",
            new { profile, asset });

        Assert.Equal("Movies", PlaybackManifestReadRepository.QueryMediaType(connection, asset));
        Assert.Null(PlaybackManifestReadRepository.QueryMediaType(connection, Guid.NewGuid()));
        Assert.False(PlaybackManifestReadRepository.IsVaultAsset(connection, asset));

        var resume = PlaybackManifestReadRepository.QueryResume(connection, profile, asset);
        Assert.NotNull(resume);
        Assert.Equal(41.5, resume.ProgressPct);
        Assert.Equal("2026-01-02 03:04:05", resume.LastAccessed);
        Assert.Contains("90", resume.ExtendedProperties, StringComparison.Ordinal);
        Assert.Null(PlaybackManifestReadRepository.QueryResume(connection, Guid.NewGuid(), asset));
    }

    [Fact]
    public void ThePlayableWorkBlueprint_ReadsTheFilmWithItsTitleAndSavedPosition_AndNothingForAnotherFile()
    {
        var film = _world.Work("Movies", "standalone", "The Film");
        var asset = _world.File(film, "The Film.mkv");
        var profile = Guid.NewGuid();
        using var connection = _world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO user_states (user_id, asset_id, progress_pct, extended_properties) VALUES (@profile, @asset, 12.5, '{\"position_seconds\":300}');",
            new { profile, asset });

        var row = PlayerPlayableWorkReadRepository.QueryPlayableWork(connection, film, asset, profile);

        Assert.NotNull(row);
        Assert.Equal(film, row.WorkId);
        Assert.Equal(asset, row.AssetId);
        Assert.Equal("The Film", row.Title);
        Assert.Equal(12.5, row.FileProgressPct);
        Assert.Equal(300d, row.FilePositionSeconds);
        Assert.Null(PlayerPlayableWorkReadRepository.QueryPlayableWork(connection, film, Guid.NewGuid(), profile));
    }

    [Fact]
    public void TheSettingsBlueprint_SavesARowInsideATransaction_AndReadsItBack_ReplacingItOnTheNextSave()
    {
        var profile = Guid.NewGuid();
        using var connection = _world.Database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles (id, display_name, role, created_at) VALUES (@profile, 'Reader', 'StandardUser', datetime('now'));",
            new { profile });
        Assert.Null(UserPlaybackSettingsStoreRepository.QuerySettings(connection, null, profile));

        using (var transaction = connection.BeginTransaction())
        {
            UserPlaybackSettingsStoreRepository.UpsertSettings(connection, transaction, profile, "{\"a\":1}", "2026-01-01T00:00:00.0000000+00:00");
            Assert.Equal("{\"a\":1}", UserPlaybackSettingsStoreRepository.QuerySettings(connection, transaction, profile)!.SettingsJson);
            UserPlaybackSettingsStoreRepository.UpsertSettings(connection, transaction, profile, "{\"a\":2}", "2026-01-02T00:00:00.0000000+00:00");
            transaction.Commit();
        }

        var row = UserPlaybackSettingsStoreRepository.QuerySettings(connection, null, profile);
        Assert.NotNull(row);
        Assert.Equal(profile, row.ProfileId);
        Assert.Equal("{\"a\":2}", row.SettingsJson);
        Assert.Equal("2026-01-02T00:00:00.0000000+00:00", row.UpdatedAt);
    }

    [Theory]
    [InlineData("MediaEngine.Application/Playback/AudiobookChapterNamingService.cs", "AudiobookChapterOwnershipReadRepository.OwnsAudiobookAssetAsync(connection, workId, assetId, ct)")]
    [InlineData("MediaEngine.Api/Services/Playback/PlaybackCapabilitiesService.cs", "PlaybackManifestReadRepository.IsVaultAsset(conn, assetId)")]
    [InlineData("MediaEngine.Api/Services/Playback/PlaybackCapabilitiesService.cs", "PlaybackManifestReadRepository.QueryMediaType(conn, asset.Id)")]
    [InlineData("MediaEngine.Api/Services/Playback/PlaybackCapabilitiesService.cs", "PlaybackManifestReadRepository.QueryResume(conn, activeProfileId, assetId)")]
    [InlineData("MediaEngine.Api/Services/Playback/PlayerService.cs", "PlayerPlayableWorkReadRepository.QueryPlayableWork(conn, workId, allowedAsset.Value, profileId)")]
    [InlineData("MediaEngine.Application/Playback/UserPlaybackSettingsService.cs", "UserPlaybackSettingsStoreRepository.QuerySettings(conn, tx, profileId)")]
    [InlineData("MediaEngine.Application/Playback/UserPlaybackSettingsService.cs", "UserPlaybackSettingsStoreRepository.UpsertSettings(conn, tx, profileId, json, normalized.UpdatedAt.ToString(\"O\"))")]
    public void ThePlaybackShells_HandTheMovedReadsTheSameArguments_AsTheQueriesTheyReplaced(string file, string call)
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", file));

        Assert.Contains(call, source, StringComparison.Ordinal);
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
