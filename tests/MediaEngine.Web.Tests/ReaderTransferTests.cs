using System.Net;
using System.Text;
using Bunit;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ReaderTransferTests : AsyncBunitContext
{
    [Fact]
    public async Task TransferUsesLocalAssetRouteAndIgnoresFeedLinksAndUnsupportedArchives()
    {
        var session = new DashboardSessionAccessor();
        session.Set("fixture", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null);
        var client = new FeedClient();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddSingleton<IHttpClientFactory>(client);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(session);
        var cut = Render<ReaderTransferSection>();
        await cut.Find("[data-transfer-search]").ClickAsync(new());
        var link = Assert.Single(cut.FindAll("a[download]"));
        Assert.Equal($"/engine-reader-copy/{client.Asset:D}/file.epub", link.GetAttribute("href"));
        Assert.DoesNotContain("external.example", cut.Markup);
        Assert.DoesNotContain("../", link.GetAttribute("download")!);
        Assert.Equal(1, client.Requests);
    }

    [Fact]
    public async Task FeedWithExternalEntityIsRefused()
    {
        var client = new FeedClient { Invalid = true };
        Assert.Null(await new DashboardIdentityClient(client).ReaderTransfersAsync("", null));
        Assert.Equal(1, client.Requests);
    }

    private sealed class FeedClient : HttpMessageHandler, IHttpClientFactory
    {
        public Guid Asset { get; } = Guid.NewGuid();
        public bool Invalid { get; init; }
        public int Requests { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Assert.Equal("engine.test", request.RequestUri!.Host);
            Assert.Equal("/read/opds", request.RequestUri.AbsolutePath);
            var xml = Invalid ? "<!DOCTYPE feed SYSTEM 'https://external.example/test'><feed/>" : $"""
                <feed xmlns="http://www.w3.org/2005/Atom">
                  <entry><id>urn:uuid:{Asset:D}</id><title>../Sample</title>
                    <link rel="http://opds-spec.org/acquisition" type="application/epub+zip" href="https://external.example/file"/>
                  </entry>
                  <entry><id>urn:uuid:{Guid.NewGuid():D}</id><title>Comic</title>
                    <link rel="http://opds-spec.org/acquisition" type="application/vnd.comicbook+zip" href="other"/>
                  </entry>
                </feed>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(xml, Encoding.UTF8, "application/atom+xml"),
            });
        }
    }
}
