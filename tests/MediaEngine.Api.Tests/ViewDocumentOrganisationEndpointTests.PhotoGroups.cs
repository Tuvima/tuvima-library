using System.Net;
using System.Net.Http.Json;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using SkiaSharp;

namespace MediaEngine.Api.Tests;

public sealed partial class ViewDocumentOrganisationEndpointTests
{
    [Fact]
    public async Task PhotoGroups_SuggestMatchingThumbnails_AndRespectKeepBothWithoutChangingTheOriginals()
    {
        const string route = "/view/photo-groups";
        var owner = await CreatePerson("StandardUser");
        var first = await AddItem(owner, '1', LocalAssetMediaKinds.Image, "First");
        var second = await AddItem(owner, '2', LocalAssetMediaKinds.Image, "Second");
        _actor.Current = owner.Authority;
        Assert.Empty((await _client.GetFromJsonAsync<ViewPhotoGroupDto[]>(route + "?duplicates=true"))!);
        var paths = new AssetPathService(_thumbnailRoot);
        using var bitmap = new SKBitmap(9, 8);
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                bitmap.SetPixel(x, y, (x + y) % 2 == 0 ? SKColors.White : SKColors.Black);
            }
        }
        using var bytes = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        foreach (var id in new[] { first, second })
        {
            var file = paths.GetCentralDerivedPath("local-item", id, "thumbnail", "thumbnail-640.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, bytes.ToArray());
        }
        var pair = Assert.Single((await _client.GetFromJsonAsync<ViewPhotoGroupDto[]>(route + "?duplicates=true"))!);
        Assert.False(pair.SameOriginal);
        Assert.Equal(new[] { first, second }.Order(), pair.Members.Select(m => m.Id).Order());
        using var keep = await _client.PostAsJsonAsync(route, new ViewPhotoGroupChange("keep", [first, second]));
        Assert.Equal(HttpStatusCode.NoContent, keep.StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<ViewPhotoGroupDto[]>(route + "?duplicates=true"))!);
        Assert.Null(_assets.Find(first)!.TrashedAt);
        Assert.Null(_assets.Find(second)!.TrashedAt);
        using var undo = await _client.PostAsJsonAsync(route, new ViewPhotoGroupChange("reopen", [first, second]));
        Assert.Equal(HttpStatusCode.NoContent, undo.StatusCode);
        Assert.Single((await _client.GetFromJsonAsync<ViewPhotoGroupDto[]>(route + "?duplicates=true"))!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PhotoGroups_RequireAnOwnedPhotoForEveryMember(bool documentsEnabled)
    {
        const string route = "/view/photo-groups";
        var owner = documentsEnabled ? await CreatePerson("StandardUser") : await CreatePersonWithoutDocuments();
        var other = await CreatePerson("StandardUser");
        var first = await AddItem(owner, 'a', LocalAssetMediaKinds.Image, "First");
        var second = await AddItem(owner, 'b', LocalAssetMediaKinds.Image, "Second");
        var foreign = await AddItem(other, 'c', LocalAssetMediaKinds.Image, "Private");
        var document = await AddDocument(owner, 'd');
        _actor.Current = owner.Authority;
        using var guessed = await _client.PostAsJsonAsync(route, new ViewPhotoGroupChange("create", [first, foreign]));
        Assert.Equal(HttpStatusCode.NotFound, guessed.StatusCode);
        using var wrongType = await _client.PostAsJsonAsync(route, new ViewPhotoGroupChange("create", [first, document]));
        Assert.False(wrongType.IsSuccessStatusCode);
        using var created = await _client.PostAsJsonAsync(route, new ViewPhotoGroupChange("create", [second, first]));
        Assert.Equal(HttpStatusCode.NoContent, created.StatusCode);
        var stack = Assert.Single((await _client.GetFromJsonAsync<ViewPhotoGroupDto[]>(route))!);
        Assert.Equal(new[] { second, first }, stack.Members.Select(m => m.Id));
        _actor.Current = other.Authority;
        Assert.Empty((await _client.GetFromJsonAsync<ViewPhotoGroupDto[]>($"{route}?stackId={stack.StackId}"))!);
        using var forbidden = await _client.PostAsJsonAsync(route, new ViewPhotoGroupChange("unstack", [second, first], stack.StackId));
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
    }
}
