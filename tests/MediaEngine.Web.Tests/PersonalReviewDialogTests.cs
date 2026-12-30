using System.Net;
using System.Net.Http.Json;
using Bunit;
using MediaEngine.Contracts.Activity;
using MediaEngine.Web.Components.Reader;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class PersonalReviewDialogTests : AsyncBunitContext
{
    [Fact]
    public void NativeKoboProgressRequiresExplicitCompletionAndValidPercent()
    {
        static string Snapshot(int status, double percent) => System.Text.Json.JsonSerializer.Serialize(
            new { format = "tuvima-kobo-1", title = "A book", sha = new string('a', 64), progress = new { status, percent } });
        Assert.Equal(("A book", 99, false), NotebookImport.KoboProgress(Snapshot(1, 99.9)));
        Assert.False(NotebookImport.KoboProgress(Snapshot(1, 100)).Finished);
        Assert.True(NotebookImport.KoboProgress(Snapshot(2, 98)).Finished);
        Assert.Throws<System.Text.Json.JsonException>(() => NotebookImport.KoboProgress(Snapshot(1, 101)));
        Assert.Throws<System.Text.Json.JsonException>(() => NotebookImport.KoboProgress(Snapshot(3, 43)));
    }

    [Fact]
    public async Task ManualUpdateRetainsTheCopyAndRevisionAndAccountChangeRemovesPrivateActivity()
    {
        var client = new ReviewClient();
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
        var cut = Render<PersonalReviewDialog>();
        cut.WaitForAssertion(() => Assert.Contains("My paperback", cut.Markup));
        Assert.Null(client.Saved);
        await cut.Find("[data-personal-update]").ClickAsync(new());
        await cut.Find("[data-personal-save]").ClickAsync(new());
        Assert.Equal(client.Copy, client.Saved);
        await cut.Find("[data-personal-annual]").ClickAsync(new());
        Assert.Equal(29, cut.FindAll("[data-review-day]").Count);
        Assert.Contains("active", cut.Find("[data-review-day='2024-02-29']").ClassList);
        await cut.InvokeAsync(() => session.Set("second", Guid.NewGuid(), profile, Guid.NewGuid(), null));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-review-day]")));
    }

    private sealed class ReviewClient : HttpMessageHandler, IHttpClientFactory
    {
        public ManualCopy Copy { get; } = new(Guid.NewGuid(), Guid.NewGuid(), "My paperback", "Page", 15, 200, false, 12);
        public ManualCopy? Saved { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://engine.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/me/activity-review", request.RequestUri!.AbsolutePath);
            var action = await request.Content!.ReadFromJsonAsync<ReviewAction>(cancellationToken);
            Saved = action!.Save;
            var year = new ReviewYear(2024, [new(new(2024, 2, 29), 1, 0, 0)], [], 1, 0, 0, 0, 0);
            var view = new PersonalReview([new(Copy.WorkId, "Private story", "books")], [Copy], new(true), year);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(view) };
        }
    }
}
