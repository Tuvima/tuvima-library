using System.Net;
using System.Net.Http.Json;
using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Reading;
using MediaEngine.Web.Components.Reader;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class NotebookPlacementTests : AsyncBunitContext
{
    [Fact]
    public async Task MovedChapterIsOfferedBeforeSavingAndPreservesTheOriginal()
    {
        var account = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var source = new NotebookEdition(Guid.NewGuid(), Guid.NewGuid(), "Harbour", "first", "Books");
        var target = source with { AssetId = Guid.NewGuid(), ContentHash = "second", Title = "Harbour, revised" };
        const string cfi = "epubcfi(/6/2!/4/2,/1:4,/1:8)";
        var item = new NotebookItem(Guid.NewGuid(), "highlight", source.AssetId, source.Title, source.MediaType,
            source.WorkId, source.ContentHash, "", new("text", new(Cfi: cfi), Excerpt: "ship"), new(), null, "r", []);
        var placement = new NotebookPlacement(target.AssetId, target.ContentHash, new(Cfi: "epubcfi(/6/4!/4/2,/1:4,/1:8)"));
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddNativeUiServices();
        Services.AddSingleton<IHttpClientFactory>(new Client(placement));
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddScoped<DashboardSessionAccessor>();
        Services.AddScoped<MediaEngine.Web.Services.Navigation.AccountNoticeState>();
        Services.GetRequiredService<DashboardSessionAccessor>().Set("session", account, profile, Guid.NewGuid(),
            new DashboardAuthorityResponse(account, profile, true, true, 1, 1, false, false, null, 1, [], [], []));
        NotebookSave? saved = null;
        var cut = Render<NotebookEditor>(p => p.Add(x => x.Edition, source).Add(x => x.Editions, new[] { source, target })
            .Add(x => x.Item, item).Add(x => x.Save, (NotebookSave save) => { saved = save; }));
        await cut.InvokeAsync(() => cut.FindComponent<AppCheckbox>().Instance.ValueChanged.InvokeAsync(true));
        await cut.InvokeAsync(() => cut.FindComponents<AppSelect>().First().Instance.ValueChanged.InvokeAsync(target.AssetId.ToString()));
        await cut.FindAll("button").Single(b => b.TextContent.Contains("Find the same EPUB passage", StringComparison.Ordinal))
            .ClickAsync(new());
        Assert.Contains("Save to use this placement", cut.Markup);
        Assert.Null(saved);
        await cut.Find("[data-notebook-save]").ClickAsync(new());
        Assert.Equal(placement, saved?.Details?.Correction);
        Assert.Equal(cfi, item.Original.Position!.Cfi);
    }

    private sealed class Client(NotebookPlacement placement) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("http://localhost") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(placement) });
    }
}
