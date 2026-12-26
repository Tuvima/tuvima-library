using System.Text.Json;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public void UnknownTracksNeedSustainedEnglishEvidence()
    {
        Assert.False(AdaptationRepository.LooksEnglish(["The boat is ready"]));
        Assert.False(AdaptationRepository.LooksEnglish(Enumerable.Repeat("Ce bateau arrive au port avec deux marins.", 40)));
        Assert.True(AdaptationRepository.LooksEnglish(Enumerable.Repeat("What have you done with the boat and who was there?", 15)));
    }

    private sealed class RequestBodyFeature : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private async Task<(int Status, byte[] Body)> CompareRouteAsync(Guid account, Guid screen,
        object request, AdaptationAlignmentService alignment, AdaptationRepository store)
    {
        var review = request is AdaptationReview;
        var suffix = request switch
        {
            AdaptationSearch => "/books",
            PassageRequest => "/passage",
            AdaptationReview => "/review",
            _ => ""
        };
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        var app = builder.Build();
        _routeApps.Add(app);
        PlayerEndpoints.MapAdaptationEndpoints(app.MapGroup("/api/v1/player"));
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>().Single(e => e.RoutePattern.RawText == "/api/v1/player/adaptations/{assetId:guid}" + suffix);
        var context = VaultContext(account, NewVaultSession(account));
        context.RequestServices = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRequestAuthorityResolver>(new RequestAuthorityResolver(_accounts, _applications))
            .AddSingleton(CreateService(context, RealReaders()))
            .AddSingleton(CreateResourceService(context))
            .AddSingleton(new PlayerCatalogueScope(new HttpContextAccessor { HttpContext = context }))
            .AddSingleton(alignment)
            .AddSingleton(store)
            .BuildServiceProvider();
        context.Request.RouteValues["assetId"] = screen.ToString("D");
        context.Request.Method = review ? HttpMethods.Put : HttpMethods.Post;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(request));
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestBodyFeature());
        context.Response.Body = new MemoryStream();
        await endpoint.RequestDelegate!(context);
        return (context.Response.StatusCode, ((MemoryStream)context.Response.Body).ToArray());
    }

    [Theory]
    [InlineData(true, 200, true)]
    [InlineData(true, 200, false)]
    [InlineData(false, 404, true)]
    [InlineData(false, 404, false)]
    public async Task AdaptationRoutesRequireAdministratorAndBothVisibleAssets(bool administrator, int expected, bool assisted)
    {
        var shape = await SeedVaultAsync(administrator, false);
        var screen = shape.Normal.AssetId;
        MakeVideo(screen);
        var book = (await InsertOwnedWorkWithIdAsync(shape.NormalLibrary, "Book")).AssetId;
        var hidden = (await InsertOwnedWorkWithIdAsync(shape.VaultLibrary, "Hidden")).AssetId;
        var store = new AdaptationRepository(_database);
        var subtitles = new SubtitleIndexRepository(_database);
        var track = new SubtitleTrackSource(Guid.NewGuid(), screen, SubtitleSourceKind.Embedded, null, 1, "eng", "v1", null);
        await subtitles.SaveIndexedTrackAsync(track, [new(1, 100, 200, "test")], [], "", DateTimeOffset.UtcNow);
        var service = new AdaptationAlignmentService(store, subtitles, null!, null!);
        var search = await CompareRouteAsync(shape.Account, screen, new AdaptationSearch(VaultProfile, "Hidden"), service, store);
        Assert.Equal(expected, search.Status);
        if (administrator)
        {
            Assert.Empty(JsonSerializer.Deserialize<AdaptationBook[]>(search.Body, JsonSerializerOptions.Web)!);
            var visible = await CompareRouteAsync(shape.Account, screen, new AdaptationSearch(VaultProfile, "Book"), service, store);
            Assert.Equal(book, Assert.Single(JsonSerializer.Deserialize<AdaptationBook[]>(visible.Body, JsonSerializerOptions.Web)!).AssetId);
        }
        foreach (var id in new[] { book, hidden })
        {
            var source = store.Resolve(screen, id, null, false, assisted)!;
            Assert.True(await store.SaveAsync(source, [new(0, new(PlacementKind.Time, 100, 200),
                new(PlacementKind.Passage, 1, 3, 0, 1), AlignmentEvidence.Phrase, 8, 8, .7)], default));
            var response = await CompareRouteAsync(shape.Account, screen, new AdaptationRequest(VaultProfile, id, UseLocalAi: assisted), service, store);
            Assert.Equal(id == hidden ? 404 : expected, response.Status);
            var review = new AdaptationReview(VaultProfile, id, source.Revision, 0, AlignmentDecision.Keep, 0, UseLocalAi: assisted);
            var invalid = review with { Replacement = new(PlacementKind.Page, 0) };
            var refused = await CompareRouteAsync(shape.Account, screen, invalid, service, store);
            Assert.Equal(administrator && id == book ? 409 : 404, refused.Status);
            var saved = await CompareRouteAsync(shape.Account, screen, review, service, store);
            Assert.Equal(administrator && id == book ? 204 : 404, saved.Status);
        }
    }
}
