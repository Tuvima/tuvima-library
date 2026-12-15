using System.Text.Json;
using Dapper;
using MediaEngine.Api.DevSupport;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Api.Tests;

public sealed class LocalLibraryLauncherTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tuvima-launch-").FullName;
    private string Config => Path.Combine(_root, "config");
    private string Database => Path.Combine(_root, ".data", "database", "library.db");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reset_KeepsSourceAndConfigurationAndMakesARecoverableCopy(bool fresh)
    {
        var media = Seed();
        var files = Directory.GetFiles(Config, "*", SearchOption.AllDirectories).ToDictionary(name => name, File.ReadAllText);
        LocalLibraryReset.Prepare(Config, fresh);

        Assert.Equal("original", File.ReadAllText(media));
        Assert.All(files, pair => Assert.Equal(pair.Value, File.ReadAllText(pair.Key)));
        var backup = Assert.Single(Directory.GetDirectories(Path.Combine(_root, ".data"), "database-before-*"));
        using var before = Open(Path.Combine(backup, "library.db"));
        Assert.Equal(1, before.ExecuteScalar<int>("SELECT count(*) FROM works"));
        Assert.Equal(!fresh, File.Exists(Database));
        if (!fresh)
        {
            using var after = Open(Database);
            Assert.Equal(0, after.ExecuteScalar<int>("SELECT count(*) FROM works"));
            Assert.Equal(0, after.ExecuteScalar<int>("SELECT count(*) FROM file_hash_cache"));
            Assert.Equal(0, after.ExecuteScalar<int>("SELECT count(*) FROM artwork_assets"));
            Assert.Equal("Keep me", after.ExecuteScalar<string>("SELECT display_name FROM profiles LIMIT 1"));
            Assert.Equal("complete", after.ExecuteScalar<string>("SELECT state FROM onboarding_workflows LIMIT 1"));
            Assert.Empty(after.Query("PRAGMA foreign_key_check"));
        }
    }

    [Fact]
    public void MissingSource_CannotEmptyTheLibrary()
    {
        var media = Seed();
        Directory.Move(Path.GetDirectoryName(media)!, Path.Combine(_root, "disconnected"));
        Assert.Throws<InvalidOperationException>(() => LocalLibraryReset.Prepare(Config, false));
        using var after = Open(Database);
        Assert.Equal(1, after.ExecuteScalar<int>("SELECT count(*) FROM works"));
    }

    [Fact]
    public void InterruptedReset_RollsBackEarlierDeletes()
    {
        Seed();
        using var db = Open(Database);
        db.Execute("CREATE TRIGGER stop_clear BEFORE DELETE ON file_hash_cache BEGIN SELECT RAISE(ABORT, 'stop'); END;");
        Assert.Throws<SqliteException>(() => LocalLibraryReset.ClearCatalogue(db));
        Assert.Equal(1, db.ExecuteScalar<int>("SELECT count(*) FROM works"));
    }

    [Theory]
    [InlineData("all")]
    [InlineData("books")]
    [InlineData("comics")]
    [InlineData("audiobooks")]
    [InlineData("music")]
    [InlineData("tv")]
    [InlineData("movies")]
    [InlineData("videos")]
    [InlineData("youtube")]
    [InlineData("personal_photos")]
    [InlineData("personal_videos")]
    public async Task SampleSelection_ContainsOnlyTheRequestedFolders(string media)
    {
        var root = await LocalTestLibrary.GenerateAsync(_root, media);
        string[] expected = media == "all" ? [.. BaselineSampleGenerator.Folders, "documents", "vault"] : [media];
        Assert.Equal(expected.Order(), Directory.GetDirectories(root).Select(Path.GetFileName).Order());
        Assert.All(expected, folder => Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(root, folder), "*", SearchOption.AllDirectories)));
        if (media == "all")
        {
            var paths = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(path => path != BaselineSampleGenerator.ManifestFile).ToArray();
            var manifest = JsonSerializer.Deserialize<BaselineSampleFile[]>(
                await File.ReadAllTextAsync(Path.Combine(root, BaselineSampleGenerator.ManifestFile)));
            Assert.Equal(BaselineSampleGenerator.Describe(root, paths), manifest);
            Assert.Contains("documents/Travel/Receipt.txt", paths);
            Assert.Contains("documents/Home/Receipt.txt", paths);
            Assert.Contains("videos/Sample Course/Workbook.pdf", paths);
            Assert.Equal(8, paths.Count(path => path.StartsWith("vault/", StringComparison.Ordinal)));
            Assert.Contains("books/Dune.epub", paths);
            Assert.Contains("movies/Dune Part Two (2024) {imdb-tt15239678}.mp4", paths);
            Assert.Contains(paths, path => path.StartsWith("audiobooks/Dune", StringComparison.Ordinal));
        }

        if (media == "movies")
        {
            Assert.True(File.Exists(Path.Combine(root, "movies", "8 Mile (2002).en.srt")));
        }
    }

    private string Seed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "books")).FullName;
        var media = Path.Combine(folder, "Book.epub");
        File.WriteAllText(media, "original");
        Directory.CreateDirectory(Path.Combine(Config, "secrets"));
        File.WriteAllText(Path.Combine(Config, "secrets", "test.json"), "fixture");
        File.WriteAllText(Path.Combine(Config, "core.json"), JsonSerializer.Serialize(new { library_root = _root }));
        File.WriteAllText(Path.Combine(Config, "libraries.json"), JsonSerializer.Serialize(new LibrariesConfiguration
        {
            Libraries = [new LibraryFolderConfig { Sources = [new LibrarySourceConfig { Path = folder }] }],
        }));
        Directory.CreateDirectory(Path.GetDirectoryName(Database)!);
        using (var store = new DatabaseConnection(Database))
        {
            store.InitializeSchema();
            store.RunStartupChecks();
            using var db = store.CreateConnection();
            db.Execute("""
                UPDATE profiles SET display_name = 'Keep me';
                UPDATE onboarding_workflows SET state = 'complete';
                INSERT INTO works (id, media_type) VALUES (randomblob(16), 'Books');
                INSERT INTO artwork_assets (id, content_hash) VALUES (randomblob(16), 'cover');
                INSERT INTO entity_artwork_links (id, entity_id, entity_type, artwork_asset_id, role)
                    SELECT randomblob(16), works.id, 'Work', artwork_assets.id, 'Primary' FROM works, artwork_assets;
                INSERT INTO file_hash_cache VALUES ('book', 8, 'now', 'fixture', 'now');
                """);
        }

        TestTemp.ReleaseSqlitePool(Database);
        return media;
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            ForeignKeys = true,
        }.ToString());
        db.Open();
        return db;
    }

    public void Dispose()
    {
        TestTemp.ReleaseSqlitePool(Database);
        Directory.Delete(_root, true);
    }
}
