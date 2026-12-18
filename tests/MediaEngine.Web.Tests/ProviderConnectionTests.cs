using Bunit;
using MediaEngine.Contracts.Settings;
using MediaEngine.Web.Components.Artwork;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class ProviderConnectionTests : AsyncBunitContext
{
    private IReadOnlyList<ProviderCatalogueDto> _catalogue = [];

    public ProviderConnectionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddNativeUiServices();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetProviderCatalogueAsync), _ => Task.FromResult(_catalogue));
        }));
    }

    private static ProviderCatalogueDto Service(string name, bool saved, bool enabled = true) =>
        new()
        {
            Name = name,
            Enabled = enabled,
            DisplayName = name,
            RequiresKey = true,
            Onboarding = new ProviderOnboardingDto
            {
                Credentials = [new() { Required = true, Key = "api_key", Configured = saved }],
            },
        };

    [Fact]
    public void AdministratorSeesOnlyAccountsAndNoProviderSwitches()
    {
        var project = Service("fanart_tv", true);
        project.Onboarding!.Credentials[0].Ownership = "application_managed";
        project.Onboarding.Credentials.Add(new() { Key = "client_key", Required = false });
        var internalService = Service("managed", true);
        internalService.Onboarding!.Credentials[0].Ownership = "application_managed";
        _catalogue = [Service("subdl", true), project, internalService, new() { Name = "lrclib", Enabled = true }];

        var cut = Render<MetadataSettingsPage>();
        Assert.Single(cut.FindAll("button"), b => b.TextContent.Trim() == "Manage");
        Assert.Single(cut.FindAll("button"), b => b.TextContent.Trim() == "Connect");
        Assert.DoesNotContain("managed", cut.Markup);
        Assert.Empty(cut.FindAll("input, [role=switch], select"));
        Assert.Contains("LRCLIB", cut.Markup);
    }

    [Fact]
    public void MissingProjectAccessDoesNotInviteEnteringAPersonalFanartKey()
    {
        var project = Service("fanart_tv", false);
        project.Onboarding!.Credentials[0].Ownership = "application_managed";
        project.Onboarding.Credentials.Add(new() { Key = "client_key", Required = false });
        _catalogue = [project];
        Assert.Empty(Render<MetadataSettingsPage>().FindAll("[data-testid=provider-connections] button"));
    }

    [Fact]
    public void MissingCatalogueCanBeRetriedWithoutShowingKeyInputs()
    {
        var cut = Render<MetadataSettingsPage>();
        _catalogue = [Service("subdl", true)];
        cut.FindAll("button").Single(button => button.TextContent.Contains("Try again", StringComparison.OrdinalIgnoreCase)).Click();
        cut.WaitForAssertion(() => Assert.Contains("Manage", cut.Markup));
    }

    [Fact]
    public void AnOptionalKeyOrAnInactiveSourceCannotUnlockOtherKinds()
    {
        var tv = Service("tvdb", false);
        tv.Onboarding!.Credentials.Add(new() { Key = "pin", Configured = true });
        var held = LibraryFolderHealth.HeldKinds([Service("subdl", true), Service("tmdb", true, false), tv]);
        Assert.Contains("tv", held);
        Assert.Contains("movies", held);
        Assert.Contains("comics", held);
        Assert.Empty(LibraryFolderHealth.HeldKinds([]));
    }

    [Fact]
    public void CreditsAreReadableWithoutAdminCatalogueData()
    {
        var cut = Render<ProviderCredits>();
        Assert.NotNull(cut.Find("#Software a[href='/third-party-notices.txt']"));
        Assert.Contains("Dapper", cut.Find("#Software").TextContent);
        Assert.Contains("Inter", cut.Find("#Fonts").TextContent);
        var links = cut.FindAll("nav a");
        Assert.Equal(7, links.Count);
        foreach (var link in links)
        {
            var href = link.GetAttribute("href")!;
            Assert.StartsWith("/about/credits#", href);
            Assert.NotNull(cut.Find("section" + href["/about/credits".Length..]));
        }

        Assert.Contains("This product uses the TMDB API but is not endorsed or certified by TMDB.", cut.Markup);
        Assert.NotNull(cut.Find("a[href='https://thetvdb.com/']"));
        Assert.NotNull(cut.Find("a[href='https://fanart.tv/']"));
        Assert.Empty(cut.FindAll("input, button"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/watch/tv?browse=shows")]
    [InlineData("/read/comics")]
    [InlineData("/read/books")]
    [InlineData("/listen/music")]
    [InlineData("/watch/movies")]
    [InlineData("/details/tvshow/123")]
    [InlineData("/view")]
    [InlineData("/vault")]
    public void MainPagesLinkToCreditsAndTuvima(string path)
    {
        var cut = Render<MediaEngine.Web.Components.Shared.CatalogueCredits>(p => p.Add(c => c.Path, path));
        Assert.Equal(path == "/vault" ? 0 : 2, cut.FindAll("a").Count);
        Assert.Equal(path != "/vault", cut.FindAll("a[href='/about/credits']").Count > 0);
        Assert.Equal(path != "/vault", cut.FindAll("a[href='https://tuvima.com/']").Count > 0);
    }

    [Fact]
    public void ArtworkCreditFollowsTheImageSource()
    {
        var cut = Render<ProviderCreditLink>(p => p.Add(x => x.Source, "fanart_tv"));
        Assert.Equal("https://fanart.tv/", cut.Find("a").GetAttribute("href"));
        cut.Render(p => p.Add(x => x.Source, "user_upload"));
        Assert.Empty(cut.FindAll("a"));
    }
}
