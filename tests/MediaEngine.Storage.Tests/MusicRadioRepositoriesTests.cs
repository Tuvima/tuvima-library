using Dapper;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Music;

namespace MediaEngine.Storage.Tests;

/// <summary>The data store side of similar songs and radio (spec music-similar-songs-and-radio): fingerprints, each person's radio choice and the internet radio switch and favourites.</summary>
public sealed class MusicRadioRepositoriesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_music_radio_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;

    public MusicRadioRepositoriesTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
    }

    [Fact]
    public async Task AFingerprint_IsSavedAndRead_AndSavingAgainReplacesIt()
    {
        var work = SeedSong();
        var fingerprints = new SongFingerprintRepository(_database);

        await fingerprints.SaveAsync(new SongFingerprintRow(work, 1, "{\"genres\":[\"rock\"]}", null, null, Now));
        await fingerprints.SaveAsync(new SongFingerprintRow(work, 1, "{\"genres\":[\"jazz\"]}", [1, 2, 3, 4], "fake", Now.AddMinutes(1)));

        var stored = Assert.Single(await fingerprints.ListAllAsync());
        Assert.Equal("{\"genres\":[\"jazz\"]}", stored.TagsJson);
        Assert.Equal([1, 2, 3, 4], stored.SoundVector);
        Assert.Equal("fake", stored.SoundAnalyser);
        Assert.Equal(Now.AddMinutes(1), stored.AnalysedAt);
    }

    [Fact]
    public async Task AFingerprintForASongThatNoLongerExists_IsSimplyNotKept()
    {
        var fingerprints = new SongFingerprintRepository(_database);

        await fingerprints.SaveAsync(new SongFingerprintRow(Guid.NewGuid(), 1, "{}", null, null, Now));

        Assert.Empty(await fingerprints.ListAllAsync());
    }

    [Fact]
    public async Task TheStamp_ChangesWhenTheStoredFingerprintsChange_SoACacheKnowsToReload()
    {
        var fingerprints = new SongFingerprintRepository(_database);
        var first = SeedSong();
        var empty = await fingerprints.GetStampAsync();
        await fingerprints.SaveAsync(new SongFingerprintRow(first, 1, "{}", null, null, Now));
        var one = await fingerprints.GetStampAsync();
        await fingerprints.SaveAsync(new SongFingerprintRow(first, 1, "{}", null, null, Now.AddSeconds(5)));
        var updated = await fingerprints.GetStampAsync();

        Assert.NotEqual(empty, one);
        Assert.NotEqual(one, updated);
    }

    [Fact]
    public async Task DeletingASong_RemovesItsFingerprint()
    {
        var work = SeedSong();
        var fingerprints = new SongFingerprintRepository(_database);
        await fingerprints.SaveAsync(new SongFingerprintRow(work, 1, "{}", null, null, Now));

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM works WHERE id = @work;", new { work });
        }

        Assert.Empty(await fingerprints.ListAllAsync());
    }

    [Fact]
    public async Task TheRadioChoice_DefaultsToMixed_IsKeptPerPerson_AndNothingElseIsAccepted()
    {
        var mary = SeedProfile("Mary");
        var tom = SeedProfile("Tom");
        var settings = new RadioSettingsRepository(_database);

        Assert.Equal("Mixed", await settings.GetVarietyAsync(mary));
        await settings.SaveVarietyAsync(mary, "Familiar", Now);
        await settings.SaveVarietyAsync(mary, "Adventurous", Now.AddMinutes(1));

        Assert.Equal("Adventurous", await settings.GetVarietyAsync(mary));
        Assert.Equal("Mixed", await settings.GetVarietyAsync(tom));
        await Assert.ThrowsAsync<ArgumentException>(() => settings.SaveVarietyAsync(mary, "Chaos", Now));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => settings.SaveVarietyAsync(Guid.NewGuid(), "Mixed", Now));
    }

    [Fact]
    public async Task TheRadioChoice_IsRemovedWithThePerson()
    {
        var mary = SeedProfile("Mary");
        var settings = new RadioSettingsRepository(_database);
        await settings.SaveVarietyAsync(mary, "Familiar", Now);

        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM profiles WHERE id = @mary;", new { mary });
            Assert.Equal(0, connection.ExecuteScalar<long>("SELECT COUNT(1) FROM profile_radio_settings;"));
        }
    }

    [Fact]
    public async Task InternetRadio_IsOffUntilAnAdministratorTurnsItOn()
    {
        var radio = new InternetRadioRepository(_database);

        Assert.False(await radio.IsEnabledAsync());
        await radio.SetEnabledAsync(true, Now);
        Assert.True(await radio.IsEnabledAsync());
        await radio.SetEnabledAsync(false, Now.AddMinutes(1));
        Assert.False(await radio.IsEnabledAsync());
    }

    [Fact]
    public async Task Favourites_AreKeptPerPerson_NewestFirst_AndGoWithThePerson()
    {
        var mary = SeedProfile("Mary");
        var tom = SeedProfile("Tom");
        var radio = new InternetRadioRepository(_database);

        await radio.AddFavouriteAsync(mary, Station("a", "Alpha"), Now);
        await radio.AddFavouriteAsync(mary, Station("b", "Beta"), Now.AddMinutes(1));
        await radio.AddFavouriteAsync(tom, Station("a", "Alpha"), Now);

        Assert.Equal(["b", "a"], (await radio.ListFavouritesAsync(mary)).Select(station => station.StationUuid).ToArray());
        Assert.Single(await radio.ListFavouritesAsync(tom));
        Assert.True(await radio.RemoveFavouriteAsync(mary, "a"));
        Assert.False(await radio.RemoveFavouriteAsync(mary, "a"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => radio.AddFavouriteAsync(Guid.NewGuid(), Station("c", "Gamma"), Now));

        using var connection = _database.CreateConnection();
        connection.Execute("DELETE FROM profiles WHERE id = @tom;", new { tom });
        Assert.Equal(1, connection.ExecuteScalar<long>("SELECT COUNT(1) FROM internet_radio_favourites;"));
    }

    [Fact]
    public void TheNewTables_AreClassifiedForBackup()
    {
        var tables = MediaEngine.Storage.Backup.BackupTableClassification.Rules.ToDictionary(rule => rule.Key, rule => rule.Value.Kind);

        Assert.Equal(MediaEngine.Storage.Backup.BackupDataKind.Transient, tables["song_fingerprints"]);
        Assert.Equal(MediaEngine.Storage.Backup.BackupDataKind.Configuration, tables["profile_radio_settings"]);
        Assert.Equal(MediaEngine.Storage.Backup.BackupDataKind.Configuration, tables["internet_radio_settings"]);
        Assert.Equal(MediaEngine.Storage.Backup.BackupDataKind.PersonalState, tables["internet_radio_favourites"]);
    }

    private static InternetRadioStation Station(string id, string name) =>
        new(id, name, $"https://stream.example/{id}", null, null, "UK", "jazz", "MP3", 128);

    private Guid SeedSong()
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@id, 'Music', 'child');", new { id });
        return id;
    }

    private Guid SeedProfile(string name)
    {
        var id = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id, display_name, role, created_at) VALUES (@id, @name, 'StandardUser', @at);",
            new { id, name, at = Now.ToString("O") });
        return id;
    }

    public void Dispose()
    {
        _database.Dispose();
        try { File.Delete(_databasePath); }
        catch (IOException) { }
    }
}
