using System.Net;
using System.Net.Http.Json;
using Bunit;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Web.Components.Reader;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ReleasePanelTests : AsyncBunitContext
{
    [Fact]
    public async Task SuggestionsRequireExplicitActionAndPrivateTimelineClearsWhenTheAccountChanges()
    {
        var client = new ReleaseClient();
        var session = new DashboardSessionAccessor();
        var profile = Guid.NewGuid();
        session.Set("first", Guid.NewGuid(), profile, Guid.NewGuid(), null);
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/app-dialog.js").Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddNativeUiServices();
        Services.AddSingleton<IHttpClientFactory>(client);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(session);
        var cut = Render<ReleasePanel>();
        cut.WaitForAssertion(() => Assert.Contains("Summary", client.Operations));
        var identity = Services.GetRequiredService<DashboardIdentityClient>();
        client.Alert = true;
        await cut.InvokeAsync(() => identity.CheckReleasesAsync(session, default));
        cut.WaitForAssertion(() => Assert.Equal("Releases (1)", cut.Find("[data-release-open]").TextContent.Trim()));
        client.Alert = false;
        await cut.InvokeAsync(() => identity.CheckReleasesAsync(session, default));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Releases (1)", cut.Markup));
        await cut.Find("[data-release-open]").ClickAsync(new());
        Assert.Contains("Series suggestion", cut.Markup);
        Assert.DoesNotContain("Follow", client.Operations);
        await cut.Find("[data-release-follow]").ClickAsync(new());
        Assert.Contains("Follow", client.Operations);
        await cut.Find("[data-release-tab='Timeline']").ClickAsync(new());
        Assert.Contains("Future story", cut.Markup);
        await cut.InvokeAsync(() => session.Set("second", Guid.NewGuid(), profile, Guid.NewGuid(), null));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Future story", cut.Markup));
        Assert.DoesNotContain("Releases (1)", cut.Markup);
        client.Alert = true;
        await cut.InvokeAsync(() => identity.CheckReleasesAsync(session, default));
        cut.WaitForAssertion(() => Assert.Equal("Releases (1)", cut.Find("[data-release-open]").TextContent.Trim()));
    }

    private sealed class ReleaseClient : HttpMessageHandler, IHttpClientFactory
    {
        public bool Alert { get; set; }
        public List<string> Operations { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/me/releases", request.RequestUri!.AbsolutePath);
            var action = await request.Content!.ReadFromJsonAsync<ReleaseAction>(cancellationToken);
            Operations.Add(action!.Operation);
            var topic = new ReleaseTopic("series", "Series", "Series suggestion", [], Operations.Contains("Follow"), true, false);
            var item = new ReleaseItem("key", "Future story", "books", "Manifest", null, "2029", true, "Dated",
                null, "NotStarted", [topic.Key], Alert: Alert ? "Released" : null);
            var feed = new ReleaseFeed([topic], [item], new("Immediate", "Daily", "Immediate"));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(feed) };
        }
    }
}
