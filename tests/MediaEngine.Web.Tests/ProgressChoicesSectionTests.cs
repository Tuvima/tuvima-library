using System.Net;
using System.Net.Http.Json;
using Bunit;
using MediaEngine.Contracts.Progress;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ProgressChoicesSectionTests : AsyncBunitContext
{
    [Fact]
    public async Task ReviewReloadsOnConflictAndClearsOnSessionReplacement()
    {
        var client = new ChoicesClient();
        var session = new DashboardSessionAccessor();
        var profile = Guid.NewGuid();
        var account = Guid.NewGuid();
        session.Set("first", account, profile, Guid.NewGuid(), null);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddSingleton<IHttpClientFactory>(client);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(session);

        var cut = Render<ProgressChoicesSection>();
        await cut.Find("[data-progress-review]").ClickAsync(new());
        Assert.Contains("Offline fixture", cut.Markup);
        Assert.Contains("Desk reader", cut.Markup);
        Assert.Contains("Pocket reader", cut.Markup);
        Assert.Contains("/4/2:21", cut.Markup);
        await cut.Find("[data-progress-use]").ClickAsync(new());
        Assert.Equal(new ProgressChoice(8, true), client.Choice);
        Assert.Equal(2, client.Loads);
        Assert.Contains("Offline fixture", cut.Markup);
        await cut.InvokeAsync(() => session.Set("second", account, profile, Guid.NewGuid(), null));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Offline fixture", cut.Markup));
    }

    private sealed class ChoicesClient : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Guid _id = Guid.NewGuid();
        private readonly Guid _asset = Guid.NewGuid();
        public int Loads { get; private set; }
        public ProgressChoice? Choice { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/progress/conflicts", request.RequestUri!.AbsolutePath);
                var now = DateTimeOffset.UtcNow;
                var item = new ProgressConflict(_id, _asset, "Offline fixture", 7 + ++Loads, "Pocket reader",
                    new ProgressPoint(40, now, null, 4, null), new ProgressPoint(20, now, null, null, 2, "/4/2:21"),
                    true, "Desk reader");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { item }) };
            }

            Assert.Equal($"/api/v1/progress/{_asset:D}/conflicts/{_id:D}", request.RequestUri!.AbsolutePath);
            Choice = await request.Content!.ReadFromJsonAsync<ProgressChoice>(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { }) };
        }
    }
}
