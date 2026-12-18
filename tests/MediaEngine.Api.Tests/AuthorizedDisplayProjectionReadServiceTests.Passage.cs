using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Progress;
using MediaEngine.Domain.Authorization;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

// Exercise the existing progress and resource checks separately. No handoff route is registered.
public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task PassagePreview_ReadingAndListeningSurviveReopenPerProfileAndAsset()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var features = new HashSet<AccountFeatureId> { AccountFeatureId.Read, AccountFeatureId.Listen };
        await CreateHumanAsync(first, features, new HashSet<Guid>());
        await CreateHumanAsync(second, features, new HashSet<Guid>());
        var reader = ProfileOf(first);
        var other = ProfileOf(second);
        Assert.NotEqual(reader, other);
        var text = await InsertOwnedWorkAsync(Guid.NewGuid(), "Frankenstein", "Book");
        var audio = await InsertOwnedWorkAsync(Guid.NewGuid(), "Frankenstein", "Audiobook");
        var states = new UserStateRepository(_database);
        var assets = new MediaAssetRepository(_database);
        // Selection produced by the generated EPUB in reader-check.mjs, only meaningful for that fixture.
        const string cfi = "epubcfi(/6/4!/4/86[v2p1],/1:0,/1:41)";

        async Task SaveAsync(Guid profile, Guid asset, double percent, Dictionary<string, string> properties)
        {
            var result = await ProgressEndpoints.PutProgressAsync(asset, new ProgressUpdateRequest(null, percent, properties),
                profile, DateTimeOffset.UtcNow, false, null, states, assets, default);
            Assert.Equal(StatusCodes.Status200OK, ((IStatusCodeHttpResult)result).StatusCode);
        }

        await SaveAsync(reader, text, 55, new() { ["reader"] = "foliate", ["cfi"] = cfi });
        await SaveAsync(reader, audio, 12, new() { ["position_seconds"] = "120.5" });
        await SaveAsync(other, audio, 34, new() { ["position_seconds"] = "340.5" });

        using var reopened = new DatabaseConnection(_databasePath);
        var restored = new UserStateRepository(reopened);
        var reading = await restored.GetAsync(reader, text);
        var listening = await restored.GetAsync(reader, audio);
        Assert.NotNull(reading);
        Assert.NotNull(listening);
        Assert.Equal(cfi, reading.ExtendedProperties["cfi"]);
        Assert.Equal("120.5", listening.ExtendedProperties["position_seconds"]);
        Assert.DoesNotContain("cfi", listening.ExtendedProperties.Keys);
        Assert.Equal(1, reading.Revision);
        Assert.Equal(1, listening.Revision);
        Assert.Null(await restored.GetAsync(other, text));
        Assert.Equal("340.5", (await restored.GetAsync(other, audio))!.ExtendedProperties["position_seconds"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PassagePreview_FreshRequestDetectsRevocationOfEitherLibrary(bool hideAudio)
    {
        var account = Guid.NewGuid();
        var books = Guid.NewGuid();
        var recordings = Guid.NewGuid();
        await CreateHumanAsync(account, new HashSet<AccountFeatureId> { AccountFeatureId.Read, AccountFeatureId.Listen },
            new HashSet<Guid>());
        var text = await InsertOwnedWorkAsync(books, "Frankenstein", "Book");
        var audio = await InsertOwnedWorkAsync(recordings, "Frankenstein", "Audiobook");

        async Task CheckAccessAsync(Guid asset, CatalogueResourceAccess expected)
        {
            var context = HumanContext(account, ProfileOf(account));
            var resources = CreateResourceService(context);
            Assert.Equal(expected, await resources.EvaluateAssetAsync(context, asset, ApplicationPermissionIds.ProgressRead));
            Assert.Equal(expected, await resources.EvaluateAssetAsync(context, asset, ApplicationPermissionIds.PlaybackRead));
        }

        await CheckAccessAsync(text, CatalogueResourceAccess.Allowed);
        await CheckAccessAsync(audio, CatalogueResourceAccess.Allowed);
        await HideLibraryFromAsync(account, hideAudio ? recordings : books);
        await CheckAccessAsync(hideAudio ? audio : text, CatalogueResourceAccess.Denied);
        await CheckAccessAsync(hideAudio ? text : audio, CatalogueResourceAccess.Allowed);
    }
}
