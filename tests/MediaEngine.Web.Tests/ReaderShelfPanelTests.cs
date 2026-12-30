using System.Net;
using System.Net.Http.Json;
using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ReaderShelfPanelTests : AsyncBunitContext
{
    [Fact]
    public async Task SelectionIsScopedToOneReaderAndLeavesTheScreenOnProfileChange()
    {
        var reader = new ManagedClientDeviceDto
        {
            Id = Guid.NewGuid(),
            DeviceName = "Desk",
            AccountId = Guid.NewGuid(),
            ProfileId = Guid.NewGuid(),
            ClientName = "OPDS"
        };
        var session = new DashboardSessionAccessor();
        session.Set("first", reader.AccountId, reader.ProfileId, Guid.NewGuid(), null);
        var client = new ShelfClient(reader.Id);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddSingleton<IHttpClientFactory>(client);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(session);
        var cut = Render<ReaderShelfPanel>(parameters => parameters.Add(p => p.Device, reader));
        await cut.Find("[data-shelf-open]").ClickAsync(new());
        Assert.Contains("Example publication", cut.Markup);
        Assert.Contains("reader-catalog/opds?shelf=selected", cut.Markup);
        await cut.Find("[data-shelf-add]").ClickAsync(new());
        Assert.Equal(new ReaderShelfChange(client.Asset, null, true), client.Change);
        await cut.Find("[data-shelf-add]").ClickAsync(new());
        Assert.Equal(new ReaderShelfChange(client.Asset, null, false), client.Change);
        await cut.InvokeAsync(() => session.Set("second", reader.AccountId, Guid.NewGuid(), Guid.NewGuid(), null));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Example publication", cut.Markup));
    }

    private sealed class ShelfClient(Guid device) : HttpMessageHandler, IHttpClientFactory
    {
        public Guid Asset { get; } = Guid.NewGuid();
        public ReaderShelfChange? Change { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal($"/api/v1/pairing/reader/{device:D}/shelf", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                Change = await request.Content!.ReadFromJsonAsync<ReaderShelfChange>(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            var selected = Change?.Selected == true;
            var shelf = new ReaderShelf(false, false, false, null, null, selected ? 1 : 0,
                [new(Asset, "Example publication", null, selected, selected)], [], false);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(shelf) };
        }
    }
}
