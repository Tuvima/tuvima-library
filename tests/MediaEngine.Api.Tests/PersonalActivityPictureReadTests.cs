using Dapper;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using SkiaSharp;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The small copy of a cover kept with an activity entry is still served to its owner after the item (and its cover file) are
/// deleted. The copy itself is checked in the Application tests; this half needs the scope rules only the shell has.
/// </summary>
public sealed class PersonalActivityPictureReadTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tuvima-activity-art-{Guid.NewGuid():N}");
    private PersonalActivityWorld _world = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        _world = PersonalActivityWorld.Create();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _world.DisposeAsync();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task ThePicture_SurvivesDeletingTheAssetTheWorkAndTheCoverFile()
    {
        var cover = WriteCover("gone.png", 600, 900);
        var (work, asset) = await SeedMovieAsync(cover);
        var service = PersonalActivityTestKit.CreateArtwork(_world.Database);
        var key = await service.CaptureAsync(asset, default);
        await _world.AddAsync(_world.MemberA, "watch", "Tremors", DateTimeOffset.UtcNow, artwork: key, work: work);

        using (var connection = _world.Database.CreateConnection())
        {
            connection.Execute("DELETE FROM entity_assets;");
            connection.Execute("DELETE FROM media_assets WHERE id = @asset;", new { asset });
            connection.Execute("DELETE FROM editions WHERE work_id = @work;", new { work });
            connection.Execute("DELETE FROM works WHERE id = @work;", new { work });
        }

        File.Delete(cover);

        var picture = await _world.Service.ArtworkAsync(_world.MemberOfA, key!, null, default);
        Assert.True(picture.IsSuccess);
        Assert.NotEmpty(picture.Value!.Image);
    }

    private string WriteCover(string name, int width, int height)
    {
        var path = Path.Combine(_directory, name);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private async Task<(Guid Work, Guid Asset)> SeedMovieAsync(string coverPath)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using (var connection = _world.Database.CreateConnection())
        {
            connection.Execute("""
                INSERT INTO works(id,media_type,work_kind,is_catalog_only,ownership) VALUES(@work,'Movies','standalone',0,'Owned');
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,library_id) VALUES(@asset,@edition,@hash,@path,@library);
                """, new
            {
                work,
                edition,
                asset,
                hash = asset.ToString("N"),
                path = $"C:/fixtures/{asset:N}.media",
                library = Guid.NewGuid().ToString("D"),
            });
        }

        await new EntityAssetRepository(_world.Database).UpsertAsync(new EntityAsset
        {
            EntityId = work.ToString("D"),
            EntityType = "Work",
            AssetTypeValue = "CoverArt",
            LocalImagePath = coverPath,
            IsPreferred = true,
        });

        return (work, asset);
    }
}
