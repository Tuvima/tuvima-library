using System.Net;
using System.Net.Http.Json;
using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ReaderPairingSectionTests : AsyncBunitContext
{
    private readonly DashboardSessionAccessor _session = new();
    private readonly ReaderClient _reader = new();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _profile = Guid.NewGuid();
    private readonly Guid _sessionId = Guid.NewGuid();

    public ReaderPairingSectionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddSingleton<NavigationManager>(new HttpsNavigation());
        Services.AddSingleton<IHttpClientFactory>(_reader);
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddSingleton(_session);
        Services.AddScoped<IItsYouConfirmer>(_ => new ConfirmedActionRunnerTests.SpyConfirmer(confirmed: false));
        Services.AddScoped<ConfirmedActionRunner>();
        _session.Set("first", _account, _profile, _sessionId, null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadestNotesRequiresExplicitConsent(bool deletions)
    {
        var cut = Render<ReaderPairingSection>();
        cut.Find("input[data-reader-name]").Input("Readest");
        Assert.Empty(cut.FindAll("input[data-reader-delete]"));
        cut.Find("input[data-reader-notes]").Change(true);
        if (deletions)
        {
            cut.Find("input[data-reader-delete]").Change(true);
        }
        Assert.True(cut.Find("input[data-reader-sync]").HasAttribute("disabled"));
        Assert.True(cut.Find("input[data-reader-kobo]").HasAttribute("disabled"));
        Assert.True(cut.Find("input[data-reader-enrich]").HasAttribute("disabled"));
        _reader.Complete();
        await cut.Find("button[data-reader-pair]").ClickAsync(new());
        Assert.True(_reader.Request!.ReadestNotes);
        Assert.Equal(deletions, _reader.Request.ReadestDeletions);
        Assert.Contains("https://library.test/reader-catalog/readest", cut.Markup);
        Assert.Contains("https://library.test/reader-catalog/kosync", cut.Markup);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KoReaderNotesRequiresConsent(bool deletions)
    {
        var cut = Render<ReaderPairingSection>();
        cut.Find("input[data-reader-name]").Input("KOReader");
        Assert.Empty(cut.FindAll("input[data-ko-notes]"));
        cut.Find("input[data-reader-sync]").Change(true);
        Assert.Empty(cut.FindAll("input[data-ko-delete]"));
        cut.Find("input[data-ko-notes]").Change(true);
        if (deletions)
        {
            cut.Find("input[data-ko-delete]").Change(true);
        }
        _reader.Complete();
        await cut.Find("button[data-reader-pair]").ClickAsync(new());
        Assert.True(_reader.Request!.KoReaderProgress);
        Assert.True(_reader.Request.KoReaderNotes);
        Assert.False(_reader.Request.ReadestNotes);
        Assert.Equal(deletions, _reader.Request.KoReaderDeletions);
        Assert.Contains("tuvimanotes.koplugin", cut.Markup);
    }

    [Fact]
    public async Task ReadestUsesOnlyTheOptionalProgressGrant()
    {
        var cut = Render<ReaderPairingSection>();
        cut.Find("input[data-reader-name]").Input("Readest");
        cut.Find("input[data-reader-sync]").Change(true);
        Assert.True(cut.Find("input[data-reader-kobo]").HasAttribute("disabled"));
        _reader.Complete();
        await cut.Find("button[data-reader-pair]").ClickAsync(new());
        Assert.True(_reader.Request!.KoReaderProgress);
        Assert.False(_reader.Request.ReadestNotes);
        Assert.False(_reader.Request.KoboSync);
        Assert.Contains("https://library.test/reader-catalog/kosync", cut.Markup);
        Assert.Contains("File Content", cut.Markup);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NativeKoboRequiresASeparateOptIn(bool deletions, bool highlights)
    {
        var cut = Render<ReaderPairingSection>();
        cut.Find("input[data-reader-name]").Input("My Kobo");
        Assert.Empty(cut.FindAll("input[data-kobo-delete]"));
        Assert.Empty(cut.FindAll("input[data-kobo-highlights]"));
        cut.Find("input[data-reader-kobo]").Change(true);
        if (highlights)
        {
            cut.Find("input[data-kobo-highlights]").Change(true);
        }
        if (deletions)
        {
            cut.Find("input[data-kobo-delete]").Change(true);
        }
        Assert.True(cut.Find("input[data-reader-enrich]").HasAttribute("disabled"));
        _reader.Complete();
        await cut.Find("button[data-reader-pair]").ClickAsync(new());
        Assert.True(_reader.Request!.KoboSync);
        Assert.Equal(highlights, _reader.Request.KoboHighlights);
        Assert.Equal(deletions, _reader.Request.KoboDeletions);
        Assert.False(_reader.Request.ReadestDeletions);
        Assert.False(_reader.Request.KoReaderProgress);
        Assert.False(_reader.Request.EnrichedEpub);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnrichedEpubIsOptionalAndDoesNotGrantProgress(bool selected)
    {
        var cut = Render<ReaderPairingSection>();
        cut.Find("input[data-reader-name]").Input("Reader");
        if (selected)
        {
            cut.Find("input[data-reader-enrich]").Change(true);
        }
        _reader.Complete();
        await cut.Find("button[data-reader-pair]").ClickAsync(new());
        Assert.Equal(selected, _reader.Request!.EnrichedEpub);
        Assert.False(_reader.Request.KoReaderProgress);
    }

    [Theory]
    [InlineData("account", true)]
    [InlineData("session", true)]
    [InlineData("token", true)]
    [InlineData("account", false)]
    [InlineData("session", false)]
    [InlineData("token", false)]
    public async Task ReplacingSignInOnSameProfileClearsDisplayedAndPendingCredentials(string change, bool pending)
    {
        var paired = 0;
        var cut = Render<ReaderPairingSection>(parameters => parameters
            .Add(section => section.Paired, () => { paired++; }));
        cut.Find("input[data-reader-name]").Input("Reader");
        var click = cut.Find("button[data-reader-pair]").ClickAsync(new());
        await _reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (!pending)
        {
            _reader.Complete();
            await click;
            cut.WaitForElement("[data-reader-dismiss]");
            Assert.Contains("fixture-password", cut.Markup);
        }

        await cut.InvokeAsync(() => _session.Set(change == "token" ? "replacement" : "first",
            change == "account" ? Guid.NewGuid() : _account, _profile,
            change == "session" ? Guid.NewGuid() : _sessionId, null));
        if (pending)
        {
            _reader.Complete();
            await click;
        }

        cut.WaitForElement("[data-reader-name]");
        Assert.DoesNotContain("fixture-password", cut.Markup);
        Assert.Equal(pending ? 0 : 1, paired);
    }

    private sealed class HttpsNavigation : NavigationManager
    {
        public HttpsNavigation() => Initialize("https://library.test/", "https://library.test/settings");
    }

    private sealed class ReaderClient : HttpMessageHandler, IHttpClientFactory
    {
        private readonly TaskCompletionSource<HttpResponseMessage> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        public void Complete() => _response.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new ReaderPairingResponse { Password = "fixture-password" }),
        });

        public ReaderPairingRequest? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/pairing/reader", request.RequestUri!.AbsolutePath);
            Request = await request.Content!.ReadFromJsonAsync<ReaderPairingRequest>(cancellationToken);
            Started.TrySetResult(true);
            return await _response.Task;
        }
    }
}
