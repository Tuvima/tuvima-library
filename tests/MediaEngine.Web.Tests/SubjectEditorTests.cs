using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Persons;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The universal editor on a person, a Series, a curated collection and a Universe (spec D17, D17a): which tools the window offers for each
/// (Artwork only where there are pictures; people can be matched by identifier), the Details fields and read-only facts, staging instead of saving, the
/// wording of the way back to the canonical value, and the rows Review changes shows for each. The Engine is a hand-written stub.
/// </summary>
public sealed class SubjectEditorTests : AsyncBunitContext
{
    private static readonly Guid SubjectId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private readonly DashboardSessionAccessor _dashboard = new();
    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());
    private readonly List<EditSessionRequest> _requests = [];
    private EditorSubjectDto _subject = Person();

    public SubjectEditorTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(_device);
        Services.AddSingleton(_dashboard);
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetEditorSubjectAsync), _ => Task.FromResult<EditorSubjectDto?>(_subject));
            stub.SetHandler(nameof(IEngineApiClient.GetItemEditorSuggestionsAsync), _ => Task.FromResult<IReadOnlyList<string>>([]));
            stub.SetHandler(nameof(IEngineApiClient.RunEditSessionAsync), args =>
            {
                var request = (EditSessionRequest)args![0]!;
                _requests.Add(request);
                return Task.FromResult(LibraryBatchEditOutcome<EditSessionResult>.Ok(new EditSessionResult
                {
                    PreviewOnly = request.PreviewOnly,
                    Valid = true,
                    DataSaved = !request.PreviewOnly,
                    Changes = request.Changes.Select(change => new EditSessionChangeResult
                    {
                        Id = change.Id,
                        Kind = change.Kind,
                        EntityId = change.EntityId,
                        Status = EditSessionChangeStatuses.Ok,
                    }).ToList(),
                }));
            });
        }));
        Render<AppPopoverHost>();
    }

    private sealed record Editor(EditingModeContext Mode, EditSessionState Session, EditSessionFlow Flow);

    private async Task<Editor> StartAsync(EditorSubjectDto subject)
    {
        _subject = subject;
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var api = Services.GetRequiredService<IEngineApiClient>();
        var fields = new ItemFieldEditSession(api);
        var mode = new EditingModeContext(_device, fields) { HasPermission = true };
        mode.Loader = () => fields.LoadSubjectAsync(SubjectId);
        var session = new EditSessionState(new PendingEditList());
        var flow = new EditSessionFlow(
            session,
            mode,
            new EditSessionSaver(api),
            () => [new EditTrailItem(SubjectId, subject.Title, subject.Kind)],
            () => Task.FromResult(false));
        Assert.True(await mode.EnterAsync());
        return new Editor(mode, session, flow);
    }

    // The window as the pop-over draws it: the Details tool open.
    private IRenderedComponent<CascadingValue<EditingModeContext>> RenderBar(Editor editor)
    {
        editor.Flow.SelectToolAsync(EditTool.Details).GetAwaiter().GetResult();
        return RenderPanel(editor);
    }

    private IRenderedComponent<CascadingValue<EditingModeContext>> RenderPanel(Editor editor) =>
        Render<CascadingValue<EditingModeContext>>(parameters => parameters
            .Add(host => host.Value, editor.Mode)
            .Add(host => host.ChildContent, builder =>
            {
                builder.OpenComponent<EditorPanelHost>(0);
                builder.AddComponentParameter(1, nameof(EditorPanelHost.Mode), editor.Mode);
                builder.AddComponentParameter(2, nameof(EditorPanelHost.Flow), editor.Flow);
                builder.AddComponentParameter(3, nameof(EditorPanelHost.ChildContent), (RenderFragment<EditTool>)(tool => inner =>
                {
                    if (tool == EditTool.Details)
                    {
                        inner.OpenComponent<EditorDetailsPanel>(0);
                        inner.AddComponentParameter(1, nameof(EditorDetailsPanel.Mode), editor.Mode);
                        inner.AddComponentParameter(2, nameof(EditorDetailsPanel.Session), editor.Session);
                        inner.CloseComponent();
                    }
                }));
                builder.CloseComponent();
            }));

    // -- Which tools each kind offers -----------------------------------------------------------

    [Fact]
    public void PersonMatch_RequiresPreviewAgainAfterCancelOrInputChange()
    {
        var candidate = new PersonMatchPreview("Sample", "Actor", "Q1", "Sample", "Actor",
            "en", "https://www.wikidata.org/wiki/Q1", null);
        var requests = new List<PersonMatchRequest>();
        var api = (EngineApiClientStub)Services.GetRequiredService<IEngineApiClient>();
        api.SetHandler(nameof(IEngineApiClient.MatchPersonAsync), args =>
        {
            var request = (PersonMatchRequest)args![1]!;
            requests.Add(request);
            return Task.FromResult<PersonMatchResult?>(request.Confirmation is null
                ? new PersonMatchResult("Preview", candidate)
                : new PersonMatchResult("Saved", Saved: true));
        });
        var panel = Render<EditorPersonMatchPanel>(parameters => parameters.Add(p => p.PersonId, SubjectId));
        panel.Find("input").Input("Q1");
        panel.Find("button").Click();
        Assert.Contains("Sample (Q1)", panel.Markup);
        panel.FindAll("button").Single(b => b.TextContent.Trim() == "Cancel").Click();
        Assert.Null(Assert.Single(requests).Confirmation);
        panel.Find("input").Input("Q1");
        panel.Find("button").Click();
        panel.Find("input").Input("Q2");
        Assert.DoesNotContain("Save person match", panel.Markup);
        panel.Find("input").Input("Q1");
        panel.Find("button").Click();
        panel.FindAll("button").Single(b => b.TextContent.Trim() == "Save person match").Click();
        Assert.Equal(candidate, requests.Last().Confirmation);
        Assert.Contains("Saved", panel.Markup);
    }

    [Fact]
    public async Task APerson_HidesMatchWithoutAdministratorAuthority()
    {
        var bar = RenderBar(await StartAsync(Person()));
        Assert.Equal(["Details", "Artwork"], bar.FindAll(".tl-editor-window__tabs [role='tab']").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public async Task APerson_OffersDetailsArtworkAndMatchToAnAdministrator()
    {
        var profile = Guid.NewGuid();
        _dashboard.Set("token", Guid.NewGuid(), profile, Guid.NewGuid(),
            new DashboardAuthorityResponse(profile, profile, true, true, 1, 1, true, true, null, 1, [], [], ["metadata.manage"]));
        var editor = await StartAsync(Person());

        var bar = RenderBar(editor);

        Assert.Equal(["Details", "Artwork", "Match"], bar.FindAll(".tl-editor-window__tabs [role='tab']").Select(button => button.TextContent.Trim()));
        Assert.True(editor.Mode.Fields.CanMatch);
        Assert.False(editor.Mode.Fields.ProvidersAvailable);
        Assert.Equal(EditorSubjectKinds.Person, editor.Mode.Fields.SubjectKind);

    }

    [Fact]
    public async Task ACuratedCollection_OffersDetailsAndArtwork_ButNoMatch()
    {
        var editor = await StartAsync(Grouping(EditorSubjectKinds.Collection));

        var bar = RenderBar(editor);

        Assert.Equal(["Details", "Artwork"], bar.FindAll(".tl-editor-window__tabs [role='tab']").Select(button => button.TextContent.Trim()));
        Assert.False(editor.Mode.Fields.CanMatch);
    }

    [Fact]
    public async Task AUniverse_OffersDetailsPicturesAndAReadOnlyMatch()
    {
        var editor = await StartAsync(Grouping(EditorSubjectKinds.Universe));

        var bar = RenderBar(editor);

        Assert.Equal(["Details", "Pictures", "Match"], bar.FindAll(".tl-editor-window__tabs [role='tab']").Select(button => button.TextContent.Trim()));
        Assert.False(editor.Mode.Fields.CanMatch);
    }

    [Fact]
    public async Task ASubjectWithNoPictureSlots_HasNoArtworkTool()
    {
        var editor = await StartAsync(new EditorSubjectDto
        {
            Id = SubjectId,
            Kind = EditorSubjectKinds.Collection,
            Title = "Road trip",
            ArtworkSlots = [],
            Fields = [new EditorSubjectFieldDto { Key = "title", Label = "Name", Value = "Road trip" }],
        });

        var bar = RenderBar(editor);

        Assert.Equal(["Details"], bar.FindAll(".tl-editor-window__tabs [role='tab']").Select(button => button.TextContent.Trim()));
    }

    [Theory]
    [InlineData(EditorSubjectKinds.Series, "Cover")]
    [InlineData(EditorSubjectKinds.Collection, "Cover")]
    [InlineData(EditorSubjectKinds.Universe, "Cover")]
    [InlineData(EditorSubjectKinds.Person, "Photo")]
    public void ThePictureTabsAreNamedForWhatTheyAre(string kind, string label)
    {
        var slot = kind == EditorSubjectKinds.Person ? "Headshot" : "CoverArt";

        Assert.Equal(label, Assert.Single(ArtworkPickerRules.TabsFor([slot], kind)).Label);
    }

    // -- Details --------------------------------------------------------------------------------

    [Fact]
    public async Task APersonsDetails_ListOnlyTheEditableFields()
    {
        var editor = await StartAsync(Person());
        var cut = RenderPanel(editor);
        await cut.InvokeAsync(() => editor.Flow.SelectToolAsync(EditTool.Details));

        cut.WaitForElement(".tl-editor-details");

        Assert.Single(cut.FindAll(".tl-editor-field[data-field-key='name'] input"));
        Assert.Single(cut.FindAll(".tl-editor-field[data-field-key='biography'] textarea"));
        // Provider facts are not repeated here: the header and Quick Facts carry them (editor v4.1 D1).
        Assert.Empty(cut.FindAll(".tl-editor-field--locked[data-field-key='occupation']"));
    }

    [Fact]
    public async Task TypingIntoAField_StagesIt_AndSavesNothing()
    {
        var editor = await StartAsync(Person());
        var cut = RenderPanel(editor);
        await cut.InvokeAsync(() => editor.Flow.SelectToolAsync(EditTool.Details));

        cut.UnlockField("name");
        cut.Find(".tl-editor-field[data-field-key='name'] input").Input("Timothy Chalamet");

        cut.WaitForAssertion(() =>
        {
            Assert.True(editor.Session.Pending.TryGetField(SubjectId, "name", out var staged));
            Assert.Equal("Timothy Chalamet", staged);
        });
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task APersonsProviderFields_OpenLocked_ButTheirSortNameAndTagsDoNot()
    {
        var subject = Person();
        subject.Fields.Add(new EditorSubjectFieldDto { Key = "sort_name", Label = "Sort name", Value = "Chalamet, Timothee" });
        subject.Fields.Add(new EditorSubjectFieldDto { Key = "custom_tags", Label = "Library tags", InputKind = EditorSubjectInputKinds.Chips, Value = "actor" });
        var editor = await StartAsync(subject);
        var cut = RenderPanel(editor);
        await cut.InvokeAsync(() => editor.Flow.SelectToolAsync(EditTool.Details));
        cut.WaitForElement(".tl-editor-details");

        Assert.Equal("locked", cut.LockStateOf("name"));
        Assert.Equal("locked", cut.LockStateOf("biography"));
        foreach (var own in new[] { "sort_name", "custom_tags" })
        {
            var field = cut.Find($".tl-editor-field[data-field-key='{own}']");
            Assert.Equal("false", field.GetAttribute("data-locked"));
            Assert.Empty(field.QuerySelectorAll("[data-lock-state]"));
        }
    }

    [Fact]
    public async Task ACuratedCollectionsFields_AreItsOwn_AndNeverLocked()
    {
        var editor = await StartAsync(Grouping(EditorSubjectKinds.Collection));
        var cut = RenderPanel(editor);
        await cut.InvokeAsync(() => editor.Flow.SelectToolAsync(EditTool.Details));
        cut.WaitForElement(".tl-editor-details");

        Assert.Empty(cut.FindAll("[data-lock-state]"));
        Assert.Empty(cut.FindAll(".tl-editor-field[data-locked='true']"));
        Assert.False(cut.Find(".tl-editor-field[data-field-key='title'] input").HasAttribute("disabled"));
    }

    [Fact]
    public async Task AUniverseThingsNameDescriptionAndAliases_OpenLocked_ButWhereItBelongsAndVisibilityDoNot()
    {
        var editor = await StartAsync(new EditorSubjectDto
        {
            Id = SubjectId,
            Kind = EditorSubjectKinds.FictionalEntity,
            Title = "Paul Atreides",
            ArtworkSlots = [],
            Fields =
            [
                new EditorSubjectFieldDto { Key = "name", Label = "Name", Value = "Paul Atreides", CanonicalValue = "Paul Atreides" },
                new EditorSubjectFieldDto { Key = "description", Label = "Description", InputKind = EditorSubjectInputKinds.TextArea, Value = "A duke's son." },
                new EditorSubjectFieldDto { Key = "aliases", Label = "Also known as (one per line)", InputKind = EditorSubjectInputKinds.TextArea, Value = "Muad'Dib" },
                new EditorSubjectFieldDto
                {
                    Key = "belongs_to",
                    Label = "Belongs to",
                    InputKind = EditorSubjectInputKinds.Choice,
                    Value = "none",
                    Options = [new EditorSubjectOptionDto { Value = "none", Label = "Nothing" }, new EditorSubjectOptionDto { Value = "house", Label = "House Atreides" }],
                },
                new EditorSubjectFieldDto
                {
                    Key = "visibility",
                    Label = "Visibility",
                    InputKind = EditorSubjectInputKinds.Choice,
                    Value = "shown",
                    Options = [new EditorSubjectOptionDto { Value = "shown", Label = "Shown" }, new EditorSubjectOptionDto { Value = "hidden", Label = "Hidden" }],
                },
            ],
        });
        var cut = RenderPanel(editor);
        await cut.InvokeAsync(() => editor.Flow.SelectToolAsync(EditTool.Details));
        cut.WaitForElement(".tl-editor-details");

        foreach (var provider in new[] { "name", "description", "aliases" })
        {
            Assert.Equal("locked", cut.LockStateOf(provider));
        }

        foreach (var own in new[] { "belongs_to", "visibility" })
        {
            var field = cut.Find($".tl-editor-field[data-field-key='{own}']");
            Assert.Equal("false", field.GetAttribute("data-locked"));
            Assert.Empty(field.QuerySelectorAll("[data-lock-state]"));
        }
    }

    [Fact]
    public async Task AUniverseOverride_OffersTheCanonicalValueBack()
    {
        var editor = await StartAsync(Grouping(EditorSubjectKinds.Universe, overridden: true));
        var cut = RenderPanel(editor);
        await cut.InvokeAsync(() => editor.Flow.SelectToolAsync(EditTool.Details));
        var title = cut.WaitForElement(".tl-editor-field[data-field-key='title']");

        title.QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == "Reset to canonical value").Click();

        cut.WaitForAssertion(() => Assert.Contains("canonical value", cut.Find(".tl-editor-field__note[data-note-for='title']").TextContent));
    }

    // -- Review changes and saving --------------------------------------------------------------

    [Theory]
    [InlineData(EditorSubjectKinds.Person, "name", "Name", "Timothée Chalamet", "Timothy Chalamet")]
    [InlineData(EditorSubjectKinds.Collection, "title", "Name", "Road trip", "Road trip 2")]
    [InlineData(EditorSubjectKinds.Universe, "title", "Name", "Dune", "Arrakis")]
    public async Task ReviewChanges_ShowsOneRowForTheStagedField_AndSaveSendsItForTheSubject(
        string kind, string key, string label, string before, string after)
    {
        var editor = await StartAsync(kind == EditorSubjectKinds.Person ? Person() : Grouping(kind, title: before));
        editor.Session.Pending.SetField(SubjectId, key, after);
        var bar = RenderBar(editor);

        bar.Find("button.tl-editor-window__save").Click();

        bar.WaitForElement(".review-changes");
        bar.WaitForAssertion(() =>
        {
            var row = Assert.Single(bar.FindAll(".review-changes__row"));
            Assert.Contains(label, row.TextContent);
            Assert.Contains(before, row.TextContent);
            Assert.Contains(after, row.TextContent);
        });
        bar.WaitForAssertion(() => Assert.False(bar.Find(".review-changes__footer button:last-child").HasAttribute("disabled")));
        bar.Find(".review-changes__footer button:last-child").Click();

        bar.WaitForAssertion(() => Assert.Contains(_requests, request => !request.PreviewOnly));
        var saved = _requests.Last(request => !request.PreviewOnly).Changes.Single();
        Assert.Equal(SubjectId, saved.EntityId);
        Assert.Equal(EditSessionChangeKinds.Details, saved.Kind);
        var field = Assert.Single(saved.Fields);
        Assert.Equal(key, field.Key);
        Assert.Equal(after, field.Value);
    }

    // -- Subjects -------------------------------------------------------------------------------

    private static EditorSubjectDto Person() => new()
    {
        Id = SubjectId,
        Kind = EditorSubjectKinds.Person,
        Title = "Timothée Chalamet",
        ArtworkEntityKind = "Person",
        ArtworkSlots = ["Headshot"],
        Fields =
        [
            new EditorSubjectFieldDto { Key = "name", Label = "Name", Value = "Timothée Chalamet" },
            new EditorSubjectFieldDto { Key = "biography", Label = "Biography", InputKind = EditorSubjectInputKinds.TextArea, Value = "An actor." },
        ],
        Facts = [new EditorSubjectFactDto { Label = "Occupation", Value = "Actor", SourceLabel = "Wikidata" }],
    };

    private static EditorSubjectDto Grouping(string kind, bool overridden = false, string title = "Dune") => new()
    {
        Id = SubjectId,
        Kind = kind,
        Title = title,
        ArtworkEntityKind = "Collection",
        ArtworkSlots = ["CoverArt", "Background"],
        Fields =
        [
            new EditorSubjectFieldDto { Key = "title", Label = "Name", Value = title, CanonicalValue = "Dune", IsOverridden = overridden, SourceLabel = "Provider" },
            new EditorSubjectFieldDto { Key = "description", Label = "Description", InputKind = EditorSubjectInputKinds.TextArea, Value = "A desert world." },
        ],
    };
}
