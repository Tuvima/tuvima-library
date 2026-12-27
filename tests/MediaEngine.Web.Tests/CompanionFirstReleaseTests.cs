using Bunit;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Companion;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class CompanionFirstReleaseTests : AsyncBunitContext
{
    private readonly Guid _profile = Guid.NewGuid();
    private readonly Guid _work = Guid.NewGuid();
    private readonly List<CompanionQuestion> _lookups = [];
    private readonly List<CompanionPreferenceChange> _saves = [];
    private readonly List<CompanionFundingChange> _grants = [];
    private string _route = "off";
    private bool _confirm = true;
    private CompanionPreview? _preview;

    public CompanionFirstReleaseTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.LookupCompanionAsync), args =>
            {
                var request = Assert.Single(args!.OfType<CompanionQuestion>());
                _lookups.Add(request);
                if (_preview != null)
                {
                    return Task.FromResult<CompanionAnswer?>(request.WorldApproval == _preview.Approval
                        ? new(_work, "World", _preview.Facts[0], Source: "Reviewed chapter")
                        : new(_work, "unidentified") { WorldPreview = _preview });
                }
                return Task.FromResult<CompanionAnswer?>(request.Question == "Who is this?"
                    ? new(_work, "unidentified", Choices: ["Steven Strait"])
                    : new(_work, "credit", "James Holden", "Steven Strait", "Episode credits"));
            });
            stub.SetHandler(nameof(IEngineApiClient.ReadCompanionPreferencesAsync), _ =>
                Task.FromResult<CompanionPreferences?>(new(_profile, 1, _route, _confirm, false, [
                    new("inherit", "Unsloth", false, false), new("local", "Home server", false, false),
                    new("shared", "Claude", true, false), new("personal", "OpenAI", true, true)], "version")));
            stub.SetHandler(nameof(IEngineApiClient.SaveCompanionPreferencesAsync), args =>
            {
                var change = Assert.Single(args!.OfType<CompanionPreferenceChange>());
                _saves.Add(change);
                _confirm = change.ConfirmCloud;
                _route = change.Choice;
                return Task.FromResult(true);
            });
            stub.SetHandler(nameof(IEngineApiClient.ReadCompanionFundingAsync), _ =>
                Task.FromResult<CompanionFunding[]?>([new(_profile, "Mira", 1, _grants.Count > 0)]));
            stub.SetHandler(nameof(IEngineApiClient.SaveCompanionFundingAsync), args =>
            {
                _grants.Add(Assert.Single(args!.OfType<CompanionFundingChange>()));
                return Task.FromResult(true);
            });
        }));
    }

    [Fact]
    public void ReviewedFactsRequireExplicitOneTimeConfirmation()
    {
        _preview = new(Guid.NewGuid(), "Home", "Synthetic", "Who is this?", ["Ira captains Dawn."],
            DateTimeOffset.UtcNow.AddSeconds(60).ToUnixTimeSeconds());
        var context = new CompanionContextDto { WorkId = _work, Kind = CompanionKinds.Episode, Title = "Test" };
        var panel = Render<CompanionScreen>(p => p.Add(x => x.Context, context).Add(x => x.Viewer, _profile));
        panel.FindAll("button").Single(x => x.TextContent.Trim() == "Who is this?").Click();
        Assert.Null(Assert.Single(_lookups).WorldApproval);
        Assert.Contains("Synthetic", panel.Markup);
        Assert.Contains("Ira captains Dawn.", panel.Markup);
        panel.FindAll("button").Single(x => x.TextContent.Trim() == "Send once to local model").Click();
        Assert.Equal(_preview.Approval, _lookups[1].WorldApproval);
        Assert.Equal(_preview.Question, _lookups[1].Question);
        Assert.Contains("Reviewed chapter", panel.Markup);
        Assert.DoesNotContain("Send once", panel.Markup);
        panel.Render(p => p.Add(x => x.Context, context).Add(x => x.Viewer, _profile).Add(x => x.Boundary, 1));
        Assert.DoesNotContain("Ira captains Dawn.", panel.Markup);
        Assert.Equal(2, _lookups.Count);
    }

    private static void Capture(string name, string html)
    {
        if (Environment.GetEnvironmentVariable("TUVIMA_AI_PREVIEW") is { Length: > 0 } directory)
        {
            File.WriteAllText(Path.Combine(directory, "m7-" + name + ".html"), html);
        }
    }

    [Fact]
    public void CompanionLookupIsExplicitAndClearable()
    {
        var context = new CompanionContextDto { WorkId = _work, Kind = CompanionKinds.Episode, Title = "The Expanse", PositionLabel = "Season 2 · Episode 4" };
        var panel = Render<CompanionScreen>(p => p.Add(x => x.Context, context).Add(x => x.Viewer, _profile));
        Assert.Empty(_lookups);
        Capture("live", panel.Markup);
        panel.Find("[data-companion-questions] input").Input("Who plays Holden?");
        panel.FindAll("button").Single(x => x.TextContent.Trim() == "Ask").Click();
        Assert.Equal(_profile, Assert.Single(_lookups).ProfileId);
        Assert.Contains("Steven Strait plays James Holden.", panel.Markup);
        Capture("credit", panel.Markup);
        panel.FindAll("button").Single(x => x.TextContent.Trim() == "Clear question").Click();
        Assert.DoesNotContain("Steven Strait", panel.Markup);
        panel.FindAll("button").Single(x => x.TextContent.Trim() == "Who is this?").Click();
        Assert.Contains("cannot identify", panel.Markup);
        Capture("unknown", panel.Markup);
        panel.Render(p => p.Add(x => x.Context, context).Add(x => x.Viewer, _profile).Add(x => x.Boundary, 1));
        Assert.DoesNotContain("Steven Strait", panel.Markup);
    }

    [Theory]
    [InlineData("off", "off")]
    [InlineData("personal", "personal")]
    [InlineData("shared", "shared")]
    [InlineData("inherit", "inherit")]
    public void CompanionPreferencesShowOnlyRelevantControls(string selection, string screen)
    {
        _route = selection;
        var panel = Render<CompanionOptions>(p => p.Add(x => x.ProfileId, _profile));
        Assert.Empty(_saves);
        Capture(screen, panel.Markup);
        if (selection is "personal" or "shared")
        {
            var box = panel.Find("input[type=checkbox]");
            Assert.True(box.HasAttribute("checked"));
            box.Change(false);
            Assert.Contains("without a second prompt", panel.Markup);
            Capture("confirm-off", panel.Markup);
            panel.FindAll("button").Single(x => x.TextContent.Contains("Save changes")).Click();
            Assert.False(Assert.Single(_saves).ConfirmCloud);
        }
        else
        {
            Assert.Empty(panel.FindAll("input[type=checkbox]"));
        }
    }

    [Fact]
    public void CompanionFundingIsCollapsedAndIndependent()
    {
        var panel = Render<CompanionFundingPanel>();
        Assert.DoesNotContain("Mira", panel.Markup);
        panel.Find("button").Click();
        Assert.Empty(_grants);
        Assert.Contains("does not affect plugins", panel.Markup);
        Capture("funding", panel.Markup);
        panel.FindAll("button").Single(x => x.TextContent.Contains("Allow for Mira")).Click();
        Assert.Equal(_profile, Assert.Single(_grants).ProfileId);
        Assert.Empty(_saves);
        Capture("granted", panel.Markup);
    }
}
