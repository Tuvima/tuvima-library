using Bunit;
using MediaEngine.Contracts.Review;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class LibraryHealthReviewTests : AsyncBunitContext
{
    [Fact]
    public async Task PreviewContainsOnlyChosenEvidenceAndSessionReplacementClearsHistory()
    {
        var session = new DashboardSessionAccessor();
        var profile = Guid.NewGuid();
        var account = Guid.NewGuid();
        session.Set("first", account, profile, Guid.NewGuid(), null);
        var evidence = new HealthEvidence(Guid.NewGuid(), "Publisher", "New detail");
        var field = new HealthField(Guid.NewGuid(), "Book", "Books", null, "description", "Prior", "Catalog",
            false, "original", [evidence]);
        var locked = field with { EntityId = Guid.NewGuid(), Title = "Protected film", Protected = true };
        var receipt = new HealthReceipt(Guid.NewGuid(), field.EntityId, field.Title, field.Key, field.Current, evidence.Value);
        HealthBatch? submitted = null;
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.ReviewHealthAsync), _ =>
                Task.FromResult(submitted is null ? new HealthReview([field, locked], false, [], false)
                    : new HealthReview([], false, [receipt], false)));
            stub.SetHandler(nameof(IEngineApiClient.ApplyRepairsAsync), args =>
            {
                submitted = (HealthBatch)args![0]!;
                return Task.FromResult(new[] { receipt });
            });
        });
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddSingleton(api);
        Services.AddSingleton(session);
        var cut = Render<LibraryHealthReview>();
        await cut.Find("[data-health-open]").ClickAsync(new());
        Assert.Contains("Protected film", cut.Markup);
        await Assert.Single(cut.FindAll("[data-health-select]")).ClickAsync(new());
        await cut.Find("[data-health-preview]").ClickAsync(new());
        Assert.DoesNotContain("Protected film", cut.Markup);
        Assert.Contains("Publisher", cut.Markup);
        Assert.Contains("Prior", cut.Markup);
        Assert.Null(submitted);
        await cut.Find("[data-health-apply]").ClickAsync(new());
        Assert.Equal(new HealthChange(field.EntityId, field.Key, evidence.ClaimId, "original", true),
            Assert.Single(submitted!.Changes));
        Assert.Single(cut.FindAll("[data-health-item]"));
        Assert.Single(cut.FindAll("[data-health-batch]"));
        await cut.InvokeAsync(() => session.Set("new", account, profile, Guid.NewGuid(), null));
        cut.WaitForAssertion(() => Assert.DoesNotContain("New detail", cut.Markup));
    }
}
