using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Storage.Tests;

public sealed class PlayerConvenienceRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly PlayerConvenienceRepository _repository;

    public PlayerConvenienceRepositoryTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_player_conveniences_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _repository = new PlayerConvenienceRepository(_database);
    }

    [Fact]
    public async Task AShowChoice_IsKeptPerProfile_AndAnotherShowOrPersonIsUnaffected()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        var show = SeedWork();
        var otherShow = SeedWork();

        await _repository.SaveShowChoiceAsync(alex, new ShowPlaybackChoice(show, "Japanese", "English", null), Now);

        var saved = await _repository.GetShowChoiceAsync(alex, show);
        Assert.Equal("Japanese", saved!.AudioLanguage);
        Assert.Equal("English", saved.SubtitleLanguage);
        Assert.Null(await _repository.GetShowChoiceAsync(alex, otherShow));
        Assert.Null(await _repository.GetShowChoiceAsync(bea, show));
    }

    [Fact]
    public async Task SavingAShowChoiceAgain_ReplacesTheEarlierOne()
    {
        var alex = SeedProfile("Alex");
        var show = SeedWork();
        await _repository.SaveShowChoiceAsync(alex, new ShowPlaybackChoice(show, "Japanese", "English", null), Now);

        await _repository.SaveShowChoiceAsync(alex, new ShowPlaybackChoice(show, null, "off", "{\"size\":\"Large\"}"), Now);

        var saved = await _repository.GetShowChoiceAsync(alex, show);
        Assert.Null(saved!.AudioLanguage);
        Assert.Equal("off", saved.SubtitleLanguage);
        Assert.Equal("{\"size\":\"Large\"}", saved.StyleJson);
        Assert.Equal(1, Count("profile_show_playback_choices"));
    }

    [Fact]
    public async Task ClearingAShowChoice_RemovesItAndSaysWhetherThereWasOne()
    {
        var alex = SeedProfile("Alex");
        var show = SeedWork();
        await _repository.SaveShowChoiceAsync(alex, new ShowPlaybackChoice(show, "Japanese", null, null), Now);

        Assert.True(await _repository.ClearShowChoiceAsync(alex, show));
        Assert.False(await _repository.ClearShowChoiceAsync(alex, show));
        Assert.Null(await _repository.GetShowChoiceAsync(alex, show));
    }

    [Fact]
    public async Task ASubtitleNudge_IsKeptPerFileAndPerProfile_AndZeroRemovesIt()
    {
        var alex = SeedProfile("Alex");
        var bea = SeedProfile("Bea");
        var asset = SeedAsset();

        Assert.Equal(0, await _repository.GetSubtitleOffsetMillisecondsAsync(alex, asset));
        await _repository.SaveSubtitleOffsetMillisecondsAsync(alex, asset, -1500, Now);

        Assert.Equal(-1500, await _repository.GetSubtitleOffsetMillisecondsAsync(alex, asset));
        Assert.Equal(0, await _repository.GetSubtitleOffsetMillisecondsAsync(bea, asset));

        await _repository.SaveSubtitleOffsetMillisecondsAsync(alex, asset, 0, Now);
        Assert.Equal(0, Count("profile_subtitle_offsets"));
    }

    [Fact]
    public async Task ATrackName_IsKeptPerFile_ReplacedOnRename_AndRemovedWhenBlank()
    {
        var alex = SeedProfile("Alex");
        var asset = SeedAsset();
        var track = new TrackOverrideArgs("audio", "a:1");

        await _repository.SaveTrackNameAsync(alex, asset, new TrackNameOverride(track.Kind, track.Key, "Director's cut"), Now);
        await _repository.SaveTrackNameAsync(alex, asset, new TrackNameOverride(track.Kind, track.Key, "Commentary"), Now);

        var names = await _repository.ListTrackNamesAsync(alex, asset);
        Assert.Equal("Commentary", Assert.Single(names).Name);

        await _repository.SaveTrackNameAsync(alex, asset, new TrackNameOverride(track.Kind, track.Key, "  "), Now);
        Assert.Empty(await _repository.ListTrackNamesAsync(alex, asset));
    }

    [Fact]
    public async Task DeletingAProfile_TakesItsPlayerChoicesWithIt()
    {
        var alex = SeedProfile("Alex");
        var show = SeedWork();
        var asset = SeedAsset();
        await _repository.SaveShowChoiceAsync(alex, new ShowPlaybackChoice(show, "Japanese", null, null), Now);
        await _repository.SaveSubtitleOffsetMillisecondsAsync(alex, asset, 500, Now);
        await _repository.SaveTrackNameAsync(alex, asset, new TrackNameOverride("subtitle", "s:2", "Songs only"), Now);

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM profiles WHERE id = @alex;", new { alex });
        }

        Assert.Equal(0, Count("profile_show_playback_choices") + Count("profile_subtitle_offsets") + Count("profile_track_names"));
    }

    [Fact]
    public async Task ATrackNameOfAnUnknownKind_IsRefusedByTheDataStore()
    {
        var alex = SeedProfile("Alex");
        var asset = SeedAsset();

        await Assert.ThrowsAnyAsync<Exception>(() => _repository.SaveTrackNameAsync(alex, asset, new TrackNameOverride("video", "v:0", "Nope"), Now));
    }

    private sealed record TrackOverrideArgs(string Kind, string Key);

    private int Count(string table)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table};");
    }

    private Guid SeedProfile(string name)
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id, display_name, role, created_at) VALUES (@id, @name, 'StandardUser', @createdAt);",
            new { id, name, createdAt = DateTimeOffset.UtcNow.ToString("O") });
        return id;
    }

    private Guid SeedWork()
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type) VALUES (@id, 'TV');", new { id });
        return id;
    }

    private Guid SeedAsset()
    {
        var work = SeedWork();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO editions(id, work_id, format_label) VALUES (@edition, @work, '1080p');", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, '/media/episode.mkv');",
            new { asset, edition, hash = Guid.NewGuid().ToString("N") });
        return asset;
    }

    public void Dispose()
    {
        _database.Dispose();
        try { File.Delete(_databasePath); }
        catch (IOException) { }
    }
}
