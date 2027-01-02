using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Components.View;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Empty Trash in the Dashboard (spec view-personal-file-deletion, WP4): the Trash header and who sees its button, the confirmation
/// dialog and each way it can end, the note on a tile that could not be deleted, and Move to Trash for items in a read-only folder.
/// The Engine is a hand-written stub or handler; nothing is deleted anywhere.
/// </summary>
public sealed class ViewEmptyTrashTests : AsyncBunitContext
{
    private const long FourPointTwoGb = 4_509_715_661; // 4.2 GB in binary units, as the Dashboard formats sizes

    private static readonly Guid LibraryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());

    private Func<Task<ViewTrashOutcome<ViewTrashSummaryDto>>> _summary;
    private Func<Task<ViewTrashOutcome<ViewTrashEmptyPreviewDto>>> _preview;
    private Func<Task<ViewTrashOutcome<ViewTrashEmptyResultDto>>> _empty;
    private readonly List<string> _emptyFingerprints = [];
    private readonly List<string> _calls = [];
    private int _previewCalls;

    public ViewEmptyTrashTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Ok(Summary(128)));
        _preview = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyPreviewDto>.Ok(Preview()));
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Ok(new ViewTrashEmptyResultDto(128, FourPointTwoGb, 0, [])));
        Services.AddSingleton(_device);
        Services.AddSingleton<ViewWorkspaceService>();
        Services.AddSingleton<IEngineApiClient>(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetViewTrashSummaryAsync), _ =>
            {
                _calls.Add("summary");
                return _summary();
            });
            stub.SetHandler(nameof(IEngineApiClient.GetViewTrashEmptyPreviewAsync), _ =>
            {
                _calls.Add("preview");
                _previewCalls++;
                return _preview();
            });
            stub.SetHandler(nameof(IEngineApiClient.EmptyViewTrashAsync), args =>
            {
                _calls.Add("empty");
                _emptyFingerprints.Add((string)args![0]!);
                return _empty();
            });
        }));
    }

    private Task UseAsync(string formFactor, bool touch) =>
        _device.InitialiseAsync(new DeviceContextSnapshot(
            formFactor == "phone" ? "mobile" : "web", formFactor, touch, FinePointer: formFactor == "desktop" && !touch, Hover: formFactor == "desktop" && !touch));

    // -- Builders ------------------------------------------------------------------------------

    private static ViewTrashSummaryDto Summary(int items, long bytes = FourPointTwoGb) => new(items, items, 0, 0, 0, bytes);

    private static ViewTrashEmptyPreviewDto Preview(
        int photos = 112,
        int videos = 9,
        int documents = 7,
        int other = 0,
        long bytes = FourPointTwoGb,
        IEnumerable<ViewTrashPreviewGalleryDto>? galleries = null,
        IEnumerable<ViewTrashPreviewSkippedDto>? skipped = null,
        bool compound = false,
        string fingerprint = "fp-1",
        int? galleryItems = null)
    {
        var list = galleries?.ToList() ?? [];
        return new([], list, galleryItems ?? (list.Count == 0 ? 0 : list.Max(gallery => gallery.ItemCount)), photos + videos + documents + other, photos, videos, documents, other,
            skipped?.ToList() ?? [], bytes, compound, fingerprint);
    }

    private static ViewTrashPreviewGalleryDto Gallery(string name, int items = 1) => new(Guid.NewGuid(), name, items);

    private static ViewTrashPreviewSkippedDto Skipped(string code, int count, string reason = "") => new(code, reason, count);

    private static ViewTrashPreviewSkippedDto AllSkipped(int count) => Skipped(ViewTrashOutcomes.SkipContributionPending, count);

    private static ViewTrashOutcome<ViewTrashEmptyPreviewDto> Ok(ViewTrashEmptyPreviewDto preview) => ViewTrashOutcome<ViewTrashEmptyPreviewDto>.Ok(preview);

    // -- The text -------------------------------------------------------------------------------

    [Fact]
    public void SizeLine_SaysHowManyItemsAndHowMuchSpace()
    {
        Assert.Equal("128 items · 4.2 GB", EmptyTrashText.SizeLine(Summary(128)));
        Assert.Equal("1 item · 4.2 GB", EmptyTrashText.SizeLine(Summary(1)));
        Assert.Equal("3 items", EmptyTrashText.SizeLine(Summary(3, bytes: 0)));
    }

    [Fact]
    public void KindsLine_LeavesOutKindsWithNothingInThemAndUsesSingularForms()
    {
        Assert.Equal("112 photos, 9 videos, 7 documents · 4.2 GB", EmptyTrashText.KindsLine(Preview()));
        Assert.Equal("1 photo, 1 document · 4.2 GB", EmptyTrashText.KindsLine(Preview(photos: 1, videos: 0, documents: 1)));
        Assert.Equal("2 videos, 1 other file", EmptyTrashText.KindsLine(Preview(photos: 0, videos: 2, documents: 0, other: 1, bytes: 0)));
    }

    [Theory]
    [InlineData(128, 4_509_715_661L, 0, "Deleted 128 items. 4.2 GB freed.", false)]
    [InlineData(1, 0L, 0, "Deleted 1 item.", false)]
    [InlineData(126, 4_509_715_661L, 2, "126 deleted, 2 couldn't be deleted and are still in Trash.", true)]
    [InlineData(127, 100L, 1, "127 deleted, 1 couldn't be deleted and is still in Trash.", true)]
    [InlineData(0, 0L, 3, "3 items couldn't be deleted and are still in Trash.", true)]
    [InlineData(0, 0L, 0, "Nothing was deleted.", false)]
    public void Outcome_SaysWhatWentAndWhatStayedInTrash(int deleted, long bytes, int failed, string expected, bool warning)
    {
        var result = new ViewTrashEmptyResultDto(deleted, bytes, 0,
            Enumerable.Range(0, failed).Select(_ => new ViewTrashEmptyFailureDto(Guid.NewGuid(), "The file is in use.")).ToList());

        var (message, isWarning) = EmptyTrashText.Outcome(result);

        Assert.Equal(expected, message);
        Assert.Equal(warning, isWarning);
    }

    [Theory]
    [InlineData("Couldn't delete: the file is in use.", "Couldn't delete: the file is in use.")]
    [InlineData("This file changed since you opened this.", "Couldn't delete: this file changed since you opened this.")]
    [InlineData("In a read-only folder.", "Couldn't delete: in a read-only folder.")]
    public void FailureNote_ReadsAsCouldntDeleteWhateverTheEnginesSentenceStartsWith(string reason, string expected) =>
        Assert.Equal(expected, EmptyTrashText.FailureNote(reason));

    [Fact]
    public void ReadOnlyNote_CountsTheItemsLeftInPlace()
    {
        Assert.Null(EmptyTrashText.ReadOnlyNote(0));
        Assert.Equal("1 item is in a read-only folder and wasn't moved to Trash.", EmptyTrashText.ReadOnlyNote(1));
        Assert.Equal("3 items are in a read-only folder and weren't moved to Trash.", EmptyTrashText.ReadOnlyNote(3));
    }

    // -- The Trash header ----------------------------------------------------------------------

    private IRenderedComponent<ViewTrashHeader> RenderHeader(bool isMine = true, int version = 0, Action? changed = null) =>
        Render<ViewTrashHeader>(parameters => parameters
            .Add(header => header.IsMine, isMine)
            .Add(header => header.Version, version)
            .Add(header => header.OnChanged, EventCallback.Factory.Create(this, () => changed?.Invoke())));

    private static string Text(IRenderedComponent<ViewTrashHeader> cut) =>
        Regex.Replace(cut.Find(".view-trash-header").TextContent, "\\s+", " ").Trim();

    [Fact]
    public async Task Header_OnADesktopShowsTheExplanationTheSizeAndTheRedEmptyTrashButton()
    {
        await UseAsync("desktop", touch: false);

        var cut = RenderHeader();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        Assert.Equal("Items in Trash stay on your disk until you empty Trash.", cut.Find(".view-trash-header__lead").TextContent.Trim());
        Assert.Equal("128 items · 4.2 GB", cut.Find(".view-trash-header__size").TextContent.Trim());
        Assert.Single(cut.FindAll(".view-trash-header button"), button => button.TextContent.Trim() == "Empty Trash…");
        Assert.DoesNotContain("on a computer", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Header_OnAPhoneShowsTheSizeAndTheEmptyTrashButton()
    {
        await UseAsync("phone", touch: true);

        var cut = RenderHeader();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        Assert.Equal("Items in Trash stay on your disk until you empty Trash.", cut.Find(".view-trash-header__lead").TextContent.Trim());
        Assert.Equal("128 items · 4.2 GB", cut.Find(".view-trash-header__size").TextContent.Trim());
        Assert.Single(cut.FindAll(".view-trash-header button"), button => button.TextContent.Trim() == "Empty Trash…");
        Assert.DoesNotContain("on a computer", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Header_OnATabletHasTheButtonToo()
    {
        await UseAsync("tablet", touch: true);

        var cut = RenderHeader();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        Assert.Single(cut.FindAll(".view-trash-header button"), button => button.TextContent.Trim() == "Empty Trash…");
    }

    [Fact]
    public async Task Header_OnATvHasNoButton()
    {
        await UseAsync("tv", touch: false);

        var cut = RenderHeader();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        Assert.Empty(cut.FindAll(".view-trash-header button"));
        Assert.Contains("Emptying Trash is not available on this device.", Text(cut), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Header_InAnotherScopeShowsNothingAndNeverAsksTheEngine()
    {
        await UseAsync("desktop", touch: false);

        var cut = RenderHeader(isMine: false);

        Assert.Empty(cut.FindAll(".view-trash-header"));
        Assert.Empty(cut.FindAll("button"));
        Assert.DoesNotContain("summary", _calls);
    }

    [Fact]
    public async Task Header_OnAnEmptyTrashSaysSoAndOffersNoButton()
    {
        await UseAsync("desktop", touch: false);
        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Ok(new ViewTrashSummaryDto(0, 0, 0, 0, 0, 0)));

        var cut = RenderHeader();

        cut.WaitForAssertion(() => Assert.Equal("Trash is empty.", Text(cut)));
        Assert.Empty(cut.FindAll(".view-trash-header button"));
    }

    [Fact]
    public async Task Header_WhenTheEngineRefusesTheSummaryShowsNothing()
    {
        await UseAsync("desktop", touch: false);
        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Failed(ViewTrashOutcomeStatus.Forbidden));

        var cut = RenderHeader();

        cut.WaitForState(() => _calls.Contains("summary"));
        Assert.Empty(cut.FindAll(".view-trash-header"));
    }

    [Fact]
    public async Task Header_ReadsTheSizeAgainWhenThePageSaysTheListChanged()
    {
        await UseAsync("desktop", touch: false);
        var cut = RenderHeader();
        cut.WaitForAssertion(() => Assert.Contains("128 items", Text(cut), StringComparison.Ordinal));

        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Ok(Summary(127)));
        cut.Render(parameters => parameters.Add(header => header.IsMine, true).Add(header => header.Version, 1));

        cut.WaitForAssertion(() => Assert.Contains("127 items", Text(cut), StringComparison.Ordinal));
        Assert.Equal(2, _calls.Count(call => call == "summary"));
    }

    [Fact]
    public async Task Header_HandlerRefusesOnATvEvenWhenSomethingElseCallsIt()
    {
        await UseAsync("tv", touch: false);
        var host = Render<AppDialogHost>();
        var cut = RenderHeader();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));

        await cut.InvokeAsync(() => cut.Instance.EmptyTrashAsync());

        Assert.DoesNotContain("preview", _calls);
        Assert.Empty(Services.GetRequiredService<AppDialogService>().Dialogs);
        // The header itself already says emptying Trash is not available on this device; nothing pops up or lands in the ribbon.
        Assert.Contains("Emptying Trash is not available on this device.", cut.Find(".view-trash-header__computer").TextContent, StringComparison.Ordinal);
        Assert.Null(Services.GetRequiredService<MediaEngine.Web.Services.Editing.ViewRibbonState>().Message);
        Assert.Empty(host.FindAll(".empty-trash"));
    }

    [Fact]
    public async Task Header_HandlerRefusesOutsideTheOwnersSpaceEvenOnADesktop()
    {
        await UseAsync("desktop", touch: false);
        Render<AppDialogHost>();
        var cut = RenderHeader(isMine: false);

        await cut.InvokeAsync(() => cut.Instance.EmptyTrashAsync());

        Assert.DoesNotContain("preview", _calls);
        Assert.Empty(Services.GetRequiredService<AppDialogService>().Dialogs);
    }

    [Fact]
    public async Task Header_EmptyingWithLeftOversWarnsInPlaceKeepsTheFailureNotesAndTellsThePageToReload()
    {
        await UseAsync("desktop", touch: false);
        var stuck = Guid.NewGuid();
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Ok(
            new ViewTrashEmptyResultDto(126, FourPointTwoGb, 0, [new ViewTrashEmptyFailureDto(stuck, "Couldn't delete: the file is in use.")])));
        var host = Render<AppDialogHost>();
        var changed = 0;
        var cut = RenderHeader(changed: () => changed++);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header button")));

        await cut.InvokeAsync(() => cut.Find(".view-trash-header button").Click());
        host.WaitForElement(".empty-trash__lead");
        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Ok(Summary(2)));
        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        cut.WaitForAssertion(() => Assert.Equal(1, changed));
        cut.WaitForAssertion(() => Assert.Equal("126 deleted, 1 couldn't be deleted and is still in Trash.", cut.Find("[data-trash-left-over]").TextContent.Trim()));
        Assert.Null(Services.GetRequiredService<MediaEngine.Web.Services.Editing.ViewRibbonState>().Message);
        Assert.Equal("Couldn't delete: the file is in use.", Services.GetRequiredService<ViewWorkspaceService>().TrashFailureReason(stuck));
        cut.WaitForAssertion(() => Assert.Contains("2 items", Text(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Header_EmptyingCleanlyShowsNoNoticeAndTheHeaderSaysTrashIsEmpty()
    {
        await UseAsync("desktop", touch: false);
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Ok(new ViewTrashEmptyResultDto(128, FourPointTwoGb, 0, [])));
        var host = Render<AppDialogHost>();
        var changed = 0;
        var cut = RenderHeader(changed: () => changed++);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header button")));

        await cut.InvokeAsync(() => cut.Find(".view-trash-header button").Click());
        host.WaitForElement(".empty-trash__lead");
        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Ok(Summary(0)));
        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        cut.WaitForAssertion(() => Assert.Equal(1, changed));
        Assert.Empty(cut.FindAll("[data-trash-left-over]"));
        Assert.Null(Services.GetRequiredService<MediaEngine.Web.Services.Editing.ViewRibbonState>().Message);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header__empty")));
    }

    [Fact]
    public async Task Header_CancellingTheDialogDeletesNothingAndLeavesThePageAlone()
    {
        await UseAsync("desktop", touch: false);
        var host = Render<AppDialogHost>();
        var changed = 0;
        var cut = RenderHeader(changed: () => changed++);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header button")));

        await cut.InvokeAsync(() => cut.Find(".view-trash-header button").Click());
        host.WaitForElement(".empty-trash__lead");
        await host.InvokeAsync(() => FooterButton(host, "Cancel").Click());

        cut.WaitForAssertion(() => Assert.Empty(Services.GetRequiredService<AppDialogService>().Dialogs));
        Assert.DoesNotContain("empty", _calls);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task Header_AnUnconfirmedAnswerStillSendsThePageToLookAtTrashAgainWhenItChanged()
    {
        await UseAsync("desktop", touch: false);
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Failed(ViewTrashOutcomeStatus.Unconfirmed));
        var host = Render<AppDialogHost>();
        var changed = 0;
        var cut = RenderHeader(changed: () => changed++);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header button")));

        await cut.InvokeAsync(() => cut.Find(".view-trash-header button").Click());
        host.WaitForElement(".empty-trash__lead");
        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());
        host.WaitForAssertion(() => Assert.Contains("didn't answer in time", host.Markup, StringComparison.Ordinal));
        _summary = () => Task.FromResult(ViewTrashOutcome<ViewTrashSummaryDto>.Ok(Summary(0)));
        await host.InvokeAsync(() => FooterButton(host, "Close").Click());

        cut.WaitForAssertion(() => Assert.Equal(1, changed));
    }

    // -- The dialog -----------------------------------------------------------------------------

    private async Task<(IRenderedComponent<AppDialogHost> Host, IAppDialogReference Dialog)> OpenAsync()
    {
        await UseAsync("desktop", touch: false);
        var host = Render<AppDialogHost>();
        var dialog = await host.InvokeAsync(() => Services.GetRequiredService<IAppDialogService>().ShowAsync<EmptyTrashDialog>(
            string.Empty,
            new AppDialogParameters<EmptyTrashDialog>(),
            new AppDialogOptions { MaxWidth = AppMaxWidth.Medium, FullWidth = true, NoHeader = true, CloseButton = false, CloseOnEscapeKey = true }));
        return (host, dialog);
    }

    private static string Body(IRenderedComponent<AppDialogHost> host) =>
        Regex.Replace(host.Find(".empty-trash").TextContent, "\\s+", " ").Trim();

    private static IElement FooterButton(IRenderedComponent<AppDialogHost> host, string label) =>
        host.FindAll("footer button").Single(button => button.TextContent.Trim() == label);

    private static IRenderedComponent<AppDialogHost> Ready(IRenderedComponent<AppDialogHost> host)
    {
        host.WaitForElement(".empty-trash__lead");
        return host;
    }

    [Fact]
    public async Task Dialog_ShowsCheckingWhatsInTrashWhileTheSummaryLoads()
    {
        var gate = new TaskCompletionSource<ViewTrashOutcome<ViewTrashEmptyPreviewDto>>();
        _preview = () => gate.Task;

        var (host, _) = await OpenAsync();

        host.WaitForAssertion(() => Assert.Contains("Checking what's in Trash…", host.Markup, StringComparison.Ordinal));
        Assert.Equal("Empty Trash?", host.Find(".app-dialog-shell__title").TextContent.Trim());
        Assert.DoesNotContain(host.FindAll("footer button"), button => button.TextContent.Contains("Delete"));

        gate.SetResult(Ok(Preview()));
        Ready(host);
        Assert.DoesNotContain("Checking what's in Trash", host.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dialog_SaysHowManyItemsWillGoByKindAndHowMuchSpaceComesBack()
    {
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Contains("128 items will be deleted from your disk for good: 112 photos, 9 videos, 7 documents · 4.2 GB", Body(host), StringComparison.Ordinal);
        Assert.Equal("Empty Trash?", host.Find(".app-dialog-shell__title").TextContent.Trim());
        Assert.Contains("Photos and documents deleted from your disk can't be recovered. Library has no other copy.", Body(host), StringComparison.Ordinal);
        Assert.DoesNotContain("Tuvima", host.Markup, StringComparison.Ordinal);
        Assert.Equal("Delete 128 items from disk", FooterButton(host, "Delete 128 items from disk").TextContent.Trim());
    }

    [Fact]
    public async Task Dialog_LeavesOutKindsWithNothingInThem()
    {
        _preview = () => Task.FromResult(Ok(Preview(photos: 1, videos: 0, documents: 0, bytes: 2048)));
        var (host, _) = await OpenAsync();
        Ready(host);

        var lead = Regex.Replace(host.Find(".empty-trash__lead").TextContent, "\\s+", " ").Trim();
        Assert.Equal("1 item will be deleted from your disk for good: 1 photo · 2 KB", lead);
        Assert.Empty(host.FindAll("section[aria-label='Galleries']"));
        Assert.Empty(host.FindAll("section[aria-label='Skipped']"));
        Assert.Empty(host.FindAll(".empty-trash__compound"));
    }

    [Fact]
    public async Task Dialog_NamesTheGalleriesTheItemsLeaveAToZ()
    {
        _preview = () => Task.FromResult(Ok(Preview(galleries: [Gallery("Receipts", 4), Gallery("Beach 2025", 9), Gallery("Grandma's 80th", 1)], galleryItems: 14)));
        var (host, _) = await OpenAsync();
        Ready(host);

        var galleries = Regex.Replace(host.Find("section[aria-label='Galleries']").TextContent, "\\s+", " ").Trim();
        Assert.Equal(
            "Galleries 14 of these were in 3 of your Galleries: Beach 2025, Grandma's 80th, Receipts. They'll be taken out for good.",
            galleries);
        Assert.Equal(["Beach 2025", "Grandma's 80th", "Receipts"], host.FindAll("section[aria-label='Galleries'] strong").Select(name => name.TextContent));
    }

    [Fact]
    public async Task Dialog_ASingleGalleryIsNamedPlainly()
    {
        _preview = () => Task.FromResult(Ok(Preview(galleries: [Gallery("Beach 2025", 14)], galleryItems: 14)));
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Contains("14 of these were in your Gallery Beach 2025. They'll be taken out for good.",
            Regex.Replace(host.Find("section[aria-label='Galleries']").TextContent, "\\s+", " "), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1, "1 of these was in your Gallery ")]
    [InlineData(14, 1, "14 of these were in your Gallery ")]
    [InlineData(14, 3, "14 of these were in 3 of your Galleries: ")]
    [InlineData(1, 3, "1 of these was in 3 of your Galleries: ")]
    public void GalleriesLead_CountsDistinctItemsAndUsesSingularForms(int items, int galleries, string expected) =>
        Assert.Equal(expected, EmptyTrashText.GalleriesLead(items, galleries));

    [Fact]
    public async Task Dialog_AnItemInSeveralGalleriesIsCountedOnceNotPerGallery()
    {
        _preview = () => Task.FromResult(Ok(Preview(galleries: [Gallery("A", 2), Gallery("B", 2)], galleryItems: 2)));
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Contains("2 of these were in 2 of your Galleries: A, B.",
            Regex.Replace(host.Find("section[aria-label='Galleries']").TextContent, "\\s+", " "), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dialog_AfterFiveGalleriesTheRestAreAndNMoreUntilExpanded()
    {
        _preview = () => Task.FromResult(Ok(Preview(galleries: Enumerable.Range(1, 8).Select(index => Gallery($"Gallery {index}")))));
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Equal(["Gallery 1", "Gallery 2", "Gallery 3", "Gallery 4", "Gallery 5"],
            host.FindAll("section[aria-label='Galleries'] p strong").Select(name => name.TextContent));
        var more = host.Find(".empty-trash__more button");
        Assert.Equal("and 3 more", more.TextContent.Trim());

        await host.InvokeAsync(() => more.Click());

        Assert.Equal(8, host.FindAll("section[aria-label='Galleries'] p strong").Count);
        Assert.Empty(host.FindAll(".empty-trash__more"));
    }

    [Fact]
    public async Task Dialog_SaysWhichItemsStayInTrashAndWhy()
    {
        _preview = () => Task.FromResult(Ok(Preview(skipped:
        [
            Skipped(ViewTrashOutcomes.SkipContributionPending, 2),
            Skipped(ViewTrashOutcomes.SkipReadOnly, 3),
            Skipped(ViewTrashOutcomes.SkipRefused, 1, "Library isn't allowed to change this file."),
        ])));
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Equal(
            [
                "2 items are waiting to be added to the Shared Library. They stay in Trash.",
                "3 items are in a read-only folder. They stay in Trash.",
                "1 item can't be deleted. Library isn't allowed to change this file. It stays in Trash.",
            ],
            host.FindAll(".empty-trash__skipped").Select(line => line.TextContent.Trim()));
    }

    [Fact]
    public async Task Dialog_SaysLivePhotosAndRawSetsGoWithAllTheirFilesOnlyWhenThereAreSome()
    {
        _preview = () => Task.FromResult(Ok(Preview(compound: true)));
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Equal("Live Photos and RAW sets count as one item and all their files go together.", host.Find(".empty-trash__compound").TextContent.Trim());
    }

    [Fact]
    public async Task Dialog_WhenEveryItemWouldBeSkippedExplainsWhyAndOffersOnlyClose()
    {
        _preview = () => Task.FromResult(Ok(Preview(photos: 0, videos: 0, documents: 0, bytes: 0, skipped: [AllSkipped(5)])));
        var (host, _) = await OpenAsync();
        Ready(host);

        Assert.Contains("Nothing in Trash can be deleted right now.", Body(host), StringComparison.Ordinal);
        Assert.Contains("5 items are waiting to be added to the Shared Library. They stay in Trash.", Body(host), StringComparison.Ordinal);
        Assert.Equal(["Close"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));
        Assert.DoesNotContain("can't be recovered", Body(host), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dialog_CancelIsTheOneFocusedButtonOnOpenAndWhileLoading()
    {
        var gate = new TaskCompletionSource<ViewTrashOutcome<ViewTrashEmptyPreviewDto>>();
        _preview = () => gate.Task;
        var (host, _) = await OpenAsync();

        Assert.Equal("Cancel", Assert.Single(host.FindAll("[autofocus]")).TextContent.Trim());
        var cancelWhileLoading = host.FindComponents<AppButton>().First().Instance;

        gate.SetResult(Ok(Preview(galleries: Enumerable.Range(1, 8).Select(index => Gallery($"Gallery {index}")))));
        Ready(host);

        // The body holds an "and 3 more" button before the footer; autofocus keeps the focus on Cancel regardless.
        Assert.Equal("Cancel", Assert.Single(host.FindAll("[autofocus]")).TextContent.Trim());
        // The same Cancel button carries on once the summary arrives; a new one would drop the focus the browser gave the first.
        Assert.Same(cancelWhileLoading, host.FindComponents<AppButton>().Single(button => button.Instance.Label == "Cancel").Instance);
        Assert.Equal(["Cancel", "Delete 128 items from disk"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public async Task Dialog_EscapeAndCancelBothEndWithoutDeleting()
    {
        var (host, dialog) = await OpenAsync();
        Ready(host);
        var entry = Services.GetRequiredService<AppDialogService>().Dialogs.Single();

        // app-dialog.js reports Escape and a click on the backdrop through the frame's RequestCancel.
        await host.InvokeAsync(() => host.FindComponent<AppDialogFrame>().Instance.RequestCancel());

        Assert.True((await dialog.Result)!.Canceled);
        Assert.True(entry.Options.CloseOnEscapeKey);
        Assert.DoesNotContain("empty", _calls);
    }

    [Fact]
    public async Task Dialog_ConfirmingSendsTheFingerprintItShowedAndClosesWithWhatTheEngineDid()
    {
        var (host, dialog) = await OpenAsync();
        Ready(host);

        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        var result = await dialog.Result;
        Assert.False(result!.Canceled);
        Assert.Equal(128, Assert.IsType<ViewTrashEmptyResultDto>(result.Data).DeletedCount);
        Assert.Equal(["fp-1"], _emptyFingerprints);
    }

    [Fact]
    public async Task Dialog_WhileDeletingShowsAnIndeterminateDeletingAndCannotBeCancelled()
    {
        var gate = new TaskCompletionSource<ViewTrashOutcome<ViewTrashEmptyResultDto>>();
        _empty = () => gate.Task;
        var (host, dialog) = await OpenAsync();
        Ready(host);

        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        host.WaitForAssertion(() => Assert.Contains("Deleting…", host.Find(".empty-trash__progress").TextContent, StringComparison.Ordinal));
        Assert.Single(host.FindAll(".empty-trash__progress [role=progressbar]"));
        Assert.DoesNotMatch("\\d+ of \\d+", host.Find(".empty-trash__progress").TextContent);
        Assert.True(FooterButton(host, "Deleting…").HasAttribute("disabled"));
        Assert.True(FooterButton(host, "Cancel").HasAttribute("disabled"));

        // Escape and the backdrop are blocked while the Engine is working.
        await host.InvokeAsync(() => host.FindComponent<AppDialogFrame>().Instance.RequestCancel());
        Assert.False(dialog.Result.IsCompleted);

        gate.SetResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Ok(new ViewTrashEmptyResultDto(128, 0, 0, [])));
        Assert.False((await dialog.Result)!.Canceled);
    }

    [Fact]
    public async Task Dialog_WhenSomethingChangedShowsTheUpdatedListAndDeletesNothing()
    {
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Conflict(
            Preview(photos: 100, videos: 0, documents: 7, bytes: 1024, fingerprint: "fp-2"), "Trash changed."));
        var (host, dialog) = await OpenAsync();
        Ready(host);

        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        host.WaitForAssertion(() => Assert.Contains("Something changed since you opened this. Here's the updated list.", Body(host), StringComparison.Ordinal));
        Assert.Contains("107 items will be deleted from your disk for good: 100 photos, 7 documents · 1 KB", Body(host), StringComparison.Ordinal);
        Assert.False(dialog.Result.IsCompleted);
        Assert.Equal(1, _previewCalls);

        // Confirming again sends the new summary's fingerprint.
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Ok(new ViewTrashEmptyResultDto(107, 1024, 0, [])));
        await host.InvokeAsync(() => FooterButton(host, "Delete 107 items from disk").Click());
        await dialog.Result;
        Assert.Equal(["fp-1", "fp-2"], _emptyFingerprints);
    }

    [Fact]
    public async Task Dialog_WhenTheEngineCantBeReachedSaysNothingWasDeletedAndOffersTryAgain()
    {
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Failed(ViewTrashOutcomeStatus.Unavailable));
        var (host, _) = await OpenAsync();
        Ready(host);

        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        host.WaitForAssertion(() => Assert.Contains("Couldn't reach the Engine. Nothing was deleted.", Body(host), StringComparison.Ordinal));
        Assert.Equal(["Close", "Try again"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));

        // Try again asks for a fresh summary, so the person confirms what is true now.
        await host.InvokeAsync(() => FooterButton(host, "Try again").Click());
        Ready(host);
        Assert.Equal(2, _previewCalls);
    }

    [Fact]
    public async Task Dialog_WhenThePreviewCantBeLoadedOffersTryAgain()
    {
        _preview = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyPreviewDto>.Failed(ViewTrashOutcomeStatus.Unavailable));
        var (host, _) = await OpenAsync();

        host.WaitForAssertion(() => Assert.Contains("Couldn't reach the Engine. Nothing was deleted.", Body(host), StringComparison.Ordinal));
        Assert.Equal(["Close", "Try again"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public async Task Dialog_WhenOnlyTheSummaryTimesOutOffersTryAgainBecauseNothingCouldHaveChanged()
    {
        _preview = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyPreviewDto>.Failed(ViewTrashOutcomeStatus.Unconfirmed));
        var (host, _) = await OpenAsync();

        host.WaitForAssertion(() => Assert.Contains("didn't answer in time", Body(host), StringComparison.Ordinal));
        Assert.Equal(["Close", "Try again"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public async Task Dialog_WhenTheAnswerNeverComesDoesNotClaimNothingWasDeletedAndOffersNoRetry()
    {
        _empty = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyResultDto>.Failed(ViewTrashOutcomeStatus.Unconfirmed));
        var (host, _) = await OpenAsync();
        Ready(host);

        await host.InvokeAsync(() => FooterButton(host, "Delete 128 items from disk").Click());

        host.WaitForAssertion(() => Assert.Contains("The Engine didn't answer in time. Check your Trash before trying again.", Body(host), StringComparison.Ordinal));
        Assert.DoesNotContain("Nothing was deleted", host.Markup, StringComparison.Ordinal);
        Assert.Equal(["Close"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public async Task Dialog_WhenNotAllowedSaysSoPlainly()
    {
        _preview = () => Task.FromResult(ViewTrashOutcome<ViewTrashEmptyPreviewDto>.Failed(ViewTrashOutcomeStatus.Forbidden));
        var (host, _) = await OpenAsync();

        host.WaitForAssertion(() => Assert.Contains("You can't empty this Trash.", Body(host), StringComparison.Ordinal));
        Assert.Equal(["Close"], host.FindAll("footer button").Select(button => button.TextContent.Trim()));
    }

    // -- Photos: read-only items and the Trash view ---------------------------------------------

    private static string PhotoJson(Guid id, string name, bool canTrash = true) =>
        "{\"id\":\"" + id + "\",\"library_id\":\"" + LibraryId + "\",\"media_kind\":\"image\",\"title\":\"" + name
        + "\",\"file_name\":\"" + name + ".jpg\",\"mime_type\":\"image/jpeg\",\"created_at\":\"2026-10-01T10:00:00+00:00\",\"captured_at\":\"2026-10-01T10:00:00+00:00\","
        + "\"width\":1600,\"height\":1200,\"source_count\":1,\"files\":[],\"tags\":[],\"thumbnail_url\":\"/t\",\"content_url\":\"/c\",\"favorite\":false,\"hidden\":false,"
        + "\"can_trash\":" + (canTrash ? "true" : "false") + "}";

    private static readonly Guid GalleryOwner = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private sealed class GalleryAuthentication : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tuvima:active_profile_id", GalleryOwner.ToString("D"))], "test"))));
    }

    [Theory]
    [InlineData("desktop", false)]
    [InlineData("phone", true)]
    public async Task GalleryFiltersAndDetailsRespectMembership(string device, bool touch)
    {
        await UseAsync(device, touch);
        var handler = RegisterPhotosPage(Enumerable.Range(0, 24).Select(i => Photo($"Photo-{i}")).ToArray());
        var now = DateTimeOffset.UtcNow;
        var manual = new ViewGalleryDto(Guid.NewGuid(), GalleryOwner, Guid.NewGuid(), "Amalfi Coast", null,
            ViewGalleryKind.Manual, null, null, 0, 24, now, now);
        var smart = manual with { Id = Guid.NewGuid(), Name = "Summer", Kind = ViewGalleryKind.Smart };
        var shared = manual with { Id = Guid.NewGuid(), Name = "Family", OwnerProfileId = Guid.NewGuid() };
        handler.Galleries = new ViewGalleryListResponse([manual, smart], [shared]);

        var landing = Render<ViewGalleriesPage>();
        landing.WaitForAssertion(() => Assert.Equal(3, landing.FindAll(".view-gallery-card").Count));
        foreach (var cover in landing.FindComponents<ViewGalleryCover>())
        {
            await landing.InvokeAsync(cover.Instance.LoadMoreFromObserverAsync);
        }
        Assert.Equal(3, landing.FindAll(".gallery-cover img").Count);
        landing.FindAll(".gallery-tabs button").First(b => b.TextContent.Contains("Smart")).Click();
        Assert.Contains("Summer", Assert.Single(landing.FindAll(".view-gallery-card")).TextContent);
        landing.FindAll(".gallery-tabs button").First(b => b.TextContent.Contains("Shared")).Click();
        Assert.Contains("Family", Assert.Single(landing.FindAll(".view-gallery-card")).TextContent);

        var detail = Render<ViewGalleryDetailPage>(parameters => parameters.Add(p => p.GalleryId, manual.Id));
        detail.WaitForAssertion(() => Assert.Contains("Amalfi Coast", detail.Find(".gallery-hero").TextContent));
        Assert.Contains("Add photos", detail.Find(".gallery-buttons").TextContent);
        detail.FindAll(".gallery-tabs button").First(b => b.TextContent.Contains("Details")).Click();
        Assert.NotNull(detail.Find(".gallery-details"));
    }

    [Theory]
    [InlineData("desktop", false)]
    [InlineData("phone", true)]
    public async Task PlacesBrowsePreviewTimelineAndUnmapped(string device, bool touch)
    {
        await UseAsync(device, touch);
        Services.AddSingleton<IUserPlaybackPreferencesAccessor, NoPlaybackPreferences>();
        Services.AddSingleton(provider => new PlaybackSessionController(
            null!, null!, preferences: provider.GetRequiredService<IUserPlaybackPreferencesAccessor>()));
        var handler = RegisterPhotosPage(Photo("Harbor"), Photo("Street"));
        handler.Places = true;
        var page = Render<ViewPlacesPage>();
        page.WaitForAssertion(() => Assert.Contains("Venice", page.Find(".atlas-tray").TextContent));
        await page.FindAll(".view-atlas__compass button").Last().ClickAsync(new());
        Assert.Contains("1 · Venice", page.Find(".atlas-tray").TextContent);
        page.FindAll(".atlas-tabs button").Last().Click();
        page.Find(".atlas-grid .atlas-card").Click();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".place-story__thumbnail").Count));
        page.FindAll(".place-story button").Single(button => button.TextContent.Contains("View all", StringComparison.Ordinal)).Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".atlas-detail .view-date-group")));
        Assert.True(page.Find(".atlas-browser").HasAttribute("hidden"));
        page.Find(".atlas-detail button").Click();
        page.Find(".place-story__header button").Click();
        page.FindAll(".atlas-grid button").Single(button => button.TextContent.Contains("Without location", StringComparison.OrdinalIgnoreCase)).Click();
        page.WaitForAssertion(() => Assert.Contains("Without location", page.Find(".atlas-hero").TextContent, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(page.FindAll(".atlas-hero img"));
    }

    [Theory]
    [InlineData("desktop", false)]
    [InlineData("phone", true)]
    public async Task PeopleNamingReviewPreviewAndUndo(string device, bool touch)
    {
        await UseAsync(device, touch);
        Services.AddSingleton<IUserPlaybackPreferencesAccessor, NoPlaybackPreferences>();
        Services.AddSingleton(provider => new PlaybackSessionController(
            null!, null!, preferences: provider.GetRequiredService<IUserPlaybackPreferencesAccessor>()));
        var handler = RegisterPhotosPage(Enumerable.Range(0, 12).Select(i => Photo($"Photo-{i}")).ToArray());
        handler.People = true;
        var page = Render<ViewPeoplePage>();
        page.WaitForAssertion(() => Assert.Equal(12, page.FindAll(".people-card").Count));
        page.Find(".people-top .app-overflow-menu__trigger").Click();
        await page.FindAll("[role=menuitemcheckbox]").First().ClickAsync(new());
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".view-people-settings")));
        page.Find(".people-top .app-overflow-menu__trigger").Click();
        await page.FindAll("[role=menuitemcheckbox]").First().ClickAsync(new());
        page.FindAll(".people-tabs button")[1].Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".people-samples img")));
        var input = page.Find(".people-task input");
        input.Input("Ju");
        Assert.Contains("June", page.Find(".people-suggestion").TextContent);
        input.Input("Anna");
        page.Find(".people-naming").KeyDown("Escape");
        page.Find(".people-task input").Input("Anna");
        page.Find(".people-task input").KeyDown("Enter");
        page.WaitForAssertion(() => Assert.Contains("Anna", page.Find(".people-confirm h2").TextContent));
        page.Find(".people-confirm button.people-check").Click();
        page.Find(".people-confirm .people-actions button").Click();
        page.Find(".people-tabs button").Click();
        page.Find(".people-card").Click();
        page.WaitForAssertion(() => Assert.Contains("Sofia", page.Find(".people-person").TextContent));
        page.FindAll(".people-tabs button")[1].Click();
        page.WaitForAssertion(() => Assert.Equal(12, page.FindAll(".people-check").Count));
        page.FindAll(".people-check")[2].Click();
        page.Find(".people-review").KeyDown("Escape");
        Assert.Empty(page.FindAll(".people-bar"));
        page.FindAll(".people-check")[2].Click();
        page.FindAll(".people-check")[9].Click();
        page.Find(".people-preview").Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".media-viewer")));
        await page.InvokeAsync(() => page.FindComponent<ViewImmersiveViewer>().Instance.OnClose.InvokeAsync());
        Assert.Equal(2, page.FindAll(".people-check[aria-pressed=true]").Count);
        page.Find(".people-bar .app-overflow-menu__trigger").Click();
        await page.FindAll("[role=menuitem]").Single(b => b.TextContent.Contains("June")).ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("June", page.Find(".people-bar .app-overflow-menu__trigger").TextContent));
        Assert.False(page.Find(".people-bar .people-actions button:last-child").HasAttribute("disabled"));
        await page.Find(".people-bar .people-actions button:last-child").ClickAsync(new());
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".people-notice")));
        page.Find(".people-notice button").Click();
        page.WaitForAssertion(() => Assert.Equal(2, handler.Moves.Count));
        Assert.Contains("undo=False", handler.Moves[0]);
        Assert.Equal(handler.Moves[0].Replace("undo=False", "undo=True", StringComparison.Ordinal), handler.Moves[1]);
    }

    [Theory]
    [InlineData("desktop", false, ViewFaceStates.Off)]
    [InlineData("phone", true, ViewFaceStates.Off)]
    [InlineData("desktop", false, ViewFaceStates.Looking)]
    [InlineData("phone", true, ViewFaceStates.Looking)]
    [InlineData("desktop", false, ViewFaceStates.Done)]
    [InlineData("phone", true, ViewFaceStates.Done)]
    public async Task PeopleEmptyStatesRespectRecognition(string device, bool touch, string state)
    {
        await UseAsync(device, touch);
        var handler = RegisterPhotosPage();
        handler.People = true;
        handler.Progress = state;
        var page = Render<ViewPeoplePage>();
        if (state == ViewFaceStates.Off)
        {
            page.WaitForAssertion(() => Assert.Contains(ViewPeopleText.OffTitle, page.Markup));
            Assert.Single(page.FindAll(".people-tabs .app-row-button"));
        }
        else if (state == ViewFaceStates.Looking)
        {
            page.WaitForAssertion(() => Assert.Contains(ViewPeopleText.EmptyTitle, page.Markup));
        }
        else
        {
            page.FindAll(".people-tabs .app-row-button")[1].Click();
            Assert.Contains("No more faces to name", page.Markup);
        }

        Assert.Empty(page.FindAll(".people-card,.people-samples"));
    }

    private static LocalAssetDto Photo(string name, bool canTrash = true) => JsonSerializer.Deserialize<LocalAssetDto>(PhotoJson(Guid.NewGuid(), name, canTrash))!;

    private PhotosHandler RegisterPhotosPage(params LocalAssetDto[] photos)
    {
        var handler = new PhotosHandler(photos);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var api = new EngineApiClient(http, NullLogger<EngineApiClient>.Instance);
        Services.AddSingleton<IEngineApiClient>(api);
        Services.AddScoped<ActiveProfileAccessor>();
        var session = new ActiveProfileSessionService(JSInterop.JSRuntime, api, authenticationStateProvider: new GalleryAuthentication());
        Services.AddSingleton(session);
        Services.AddSingleton(new UIOrchestratorService(api, new UniverseStateContainer(), session, new ConfigurationBuilder().Build(), NullLogger<UIOrchestratorService>.Instance));
        Services.AddSingleton<ViewAssetDragService>();
        Services.AddSingleton(new ViewMediaGrantService(new byte[32], TimeSpan.FromMinutes(1)));
        Services.AddScoped<GalleryEditorLauncherService>();
        return handler;
    }

    private static Task SelectAsync(IRenderedComponent<ViewPage> cut, int index) =>
        cut.InvokeAsync(() => cut.FindAll(".view-tile__select-control")[index].Click());

    private static Task ClickToolbarAsync(IRenderedComponent<ViewPage> cut, string label) =>
        cut.InvokeAsync(() => cut.FindAll(".view-selection-toolbar__action").Single(button => button.TextContent.Trim() == label).Click());

    private static Task OpenTrashFilterAsync(IRenderedComponent<ViewPage> cut) =>
        cut.InvokeAsync(() =>
        {
            cut.Find("button[aria-label='More photo filters']").Click();
            cut.FindAll(".app-discovery-filter__tab").Single(button => button.TextContent.Trim() == "Trash").Click();
        });

    [Fact]
    public async Task Photos_AMixedSelectionTrashesTheOthersAndSaysHowManyAreInAReadOnlyFolder()
    {
        await UseAsync("desktop", touch: false);
        var photos = new[] { Photo("one"), Photo("two", canTrash: false), Photo("three"), Photo("four", canTrash: false) };
        var handler = RegisterPhotosPage(photos);
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll("article.view-tile").Count));
        for (var index = 0; index < 4; index++)
        {
            await SelectAsync(cut, index);
        }

        var host = Render<AppDialogHost>();
        await ClickToolbarAsync(cut, "Trash");
        // Spec view-section WP1: Trash asks once first; only the 2 trashable photos are counted.
        host.WaitForAssertion(() => Assert.Contains("Move 2 items to Trash?", host.Markup, StringComparison.Ordinal));
        await host.InvokeAsync(() => FooterButton(host, "Move to Trash").Click());

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Trashed.Count));
        Assert.Equal(photos.Where(photo => photo.CanTrash).Select(photo => photo.Id).Order(), handler.Trashed.Order());
        // The result is said in the slim ribbon (spec photos-documents-editor D6), never as a toast.
        Assert.Contains("read-only folder", Services.GetRequiredService<MediaEngine.Web.Services.Editing.ViewRibbonState>().Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Photos_ArchivingASelectionAsksOnceThenSendsAnArchiveForEveryPickedPhoto()
    {
        await UseAsync("desktop", touch: false);
        var photos = new[] { Photo("one"), Photo("two"), Photo("three") };
        var handler = RegisterPhotosPage(photos);
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("article.view-tile").Count));
        await SelectAsync(cut, 0);
        await SelectAsync(cut, 2);

        var host = Render<AppDialogHost>();
        await ClickToolbarAsync(cut, "Archive");
        host.WaitForAssertion(() => Assert.Contains("Archive 2 items?", host.Markup, StringComparison.Ordinal));
        await host.InvokeAsync(() => FooterButton(host, "Archive").Click());

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Archived.Count));
        Assert.Equal(new[] { photos[0].Id, photos[2].Id }.Order(), handler.Archived.Order());
    }

    [Fact]
    public async Task Photos_WhenEveryPickedItemIsReadOnlyThereIsNoTrashButtonAndNothingIsSent()
    {
        await UseAsync("desktop", touch: false);
        var handler = RegisterPhotosPage(Photo("one", canTrash: false), Photo("two", canTrash: false), Photo("three"));
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("article.view-tile").Count));

        await SelectAsync(cut, 0);
        await SelectAsync(cut, 1);

        var actions = cut.FindAll(".view-selection-toolbar__action").Select(button => button.TextContent.Trim()).ToList();
        Assert.DoesNotContain("Trash", actions);
        Assert.Contains("Archive", actions);
        Assert.Contains("Favorite", actions);
        Assert.Empty(handler.Trashed);

        // Adding a photo that can be trashed brings the button back.
        await SelectAsync(cut, 2);
        Assert.Contains("Trash", cut.FindAll(".view-selection-toolbar__action").Select(button => button.TextContent.Trim()));
    }

    [Theory]
    [InlineData("phone", true)]
    [InlineData("desktop", false)]
    public async Task PhotoViewerKeepsTheSelectionInTheStripAndInfoReadOnly(string device, bool touch)
    {
        await UseAsync(device, touch);
        Services.AddSingleton<IUserPlaybackPreferencesAccessor, NoPlaybackPreferences>();
        Services.AddSingleton(provider => new PlaybackSessionController(
            null!, null!, preferences: provider.GetRequiredService<IUserPlaybackPreferencesAccessor>()));
        var items = Enumerable.Range(0, 12).Select(i => Photo($"Photo-{i}")).ToArray();
        items[5] = items[5] with
        {
            Description = "Lunch above the beach in Positano.",
            LocationName = "Positano, Italy",
            Latitude = 40.63,
            Longitude = 14.48,
            Rating = 4,
            DeviceModel = "iPhone 15 Pro",
            Tags = ["Summer", "Food"]
        };
        LocalAssetDto? picked = null;
        var viewer = Render<ViewImmersiveViewer>(parameters => parameters
            .Add(v => v.Item, items[5])
            .Add(v => v.CanManage, true)
            .Add(v => v.CanEdit, true)
            .Add(v => v.ContentUrl, "/preview")
            .Add(v => v.OriginalUrl, "/original")
            .Add(v => v.ThumbnailUrl, "/thumb")
            .Add(v => v.ThumbnailFor, item => "/" + item.FileName)
            .Add(v => v.Neighbors, items)
            .Add(v => v.ActiveIndex, 5)
            .Add(v => v.PositionLabel, "6 of 12")
            .Add(v => v.HasNext, true)
            .Add(v => v.HasPrevious, true)
            .Add(v => v.OnCreateGallery, () => { })
            .Add(v => v.OnPick, item => { picked = item; }));

        var strip = viewer.FindAll(".photo-strip button");
        Assert.Equal(9, strip.Count);
        Assert.Equal("true", strip[4].GetAttribute("aria-current"));
        strip[6].Click();
        Assert.Equal(items[7], picked);
        if (!viewer.FindAll(".media-viewer__info").Any())
        {
            viewer.Find(".photo-actions button[aria-pressed]").Click();
        }
        var info = viewer.Find(".media-viewer__info");
        var map = viewer.FindComponent<ViewMap>().Instance;
        Assert.True(map.Interactive);
        Assert.True(map.ShowNavigation);
        Assert.Equal(items[5].Latitude, map.Latitude);
        Assert.Equal(items[5].Longitude, map.Longitude);
        Assert.Contains("Lunch above the beach", info.TextContent);
        Assert.Contains("★★★★☆", info.TextContent);
        Assert.Contains("Summer", info.TextContent);
        Assert.Empty(info.QuerySelectorAll("textarea,input"));
        Assert.Contains("Edit", info.TextContent);
        viewer.Find(".media-viewer__info header button[aria-label=Close]").Click();
        Assert.Empty(viewer.FindAll(".media-viewer__info"));
    }

    [Fact]
    public async Task Photos_TheViewerOffersNoMoveToTrashForAnItemInAReadOnlyFolderButKeepsRestore()
    {
        await UseAsync("desktop", touch: false);
        Services.AddSingleton<IUserPlaybackPreferencesAccessor, NoPlaybackPreferences>();
        Services.AddSingleton(provider => new PlaybackSessionController(
            null!, null!, preferences: provider.GetRequiredService<IUserPlaybackPreferencesAccessor>()));

        IRenderedComponent<ViewImmersiveViewer> Viewer(LocalAssetDto item) => Render<ViewImmersiveViewer>(parameters => parameters
            .Add(viewer => viewer.Item, item)
            .Add(viewer => viewer.CanManage, true)
            .Add(viewer => viewer.CanEdit, true)
            .Add(viewer => viewer.ContentUrl, "/preview")
            .Add(viewer => viewer.OriginalUrl, "/original")
            .Add(viewer => viewer.ThumbnailUrl, "/thumb"));

        var managed = Viewer(Photo("managed"));
        Assert.Single(managed.FindAll("button[aria-label='Move item to Trash']"));

        var readOnly = Viewer(Photo("linked", canTrash: false));
        Assert.Empty(readOnly.FindAll("button[aria-label='Move item to Trash']"));
        Assert.Single(readOnly.FindAll("button[aria-label='Archive item']"));

        var trashedReadOnly = Viewer(JsonSerializer.Deserialize<LocalAssetDto>(
            PhotoJson(Guid.NewGuid(), "linked", canTrash: false).Replace("\"hidden\":false", "\"hidden\":false,\"trashed_at\":\"2026-10-02T10:00:00+00:00\""))!);
        Assert.Empty(trashedReadOnly.FindAll("button[aria-label='Move item to Trash']"));
        Assert.Single(trashedReadOnly.FindAll("button[aria-label='Restore item']"));
    }

    private Task UseTvAsync() =>
        _device.InitialiseAsync(new DeviceContextSnapshot("television", "tv", false, FinePointer: true, Hover: true));

    [Fact]
    public async Task Photos_OnATvThereIsNoTrashInTheTileMenuOrTheSelectionBar()
    {
        await UseTvAsync();
        var handler = RegisterPhotosPage(Photo("one"), Photo("two"));
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.view-tile").Count));

        cut.Find("[aria-label='More for one']").Click();
        var menu = cut.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim()).ToList();
        Assert.DoesNotContain("Trash", menu);
        Assert.Contains("Archive", menu);

        await SelectAsync(cut, 0);
        var actions = cut.FindAll(".view-selection-toolbar__action").Select(button => button.TextContent.Trim()).ToList();
        Assert.DoesNotContain("Trash", actions);
        Assert.Contains("Archive", actions);
        Assert.Empty(handler.Trashed);
    }

    [Fact]
    public async Task Photos_OnATvInvokingAnyTrashHandlerNeverAsksNorCallsTheEngine()
    {
        await UseTvAsync();
        var photo = Photo("one");
        var handler = RegisterPhotosPage(photo);
        var dialogs = Render<AppDialogHost>();
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));
        await SelectAsync(cut, 0);

        await cut.InvokeAsync(() => Invoke(cut.Instance, "TrashItemAsync", photo));
        await cut.InvokeAsync(() => Invoke(cut.Instance, "TrashSelectionAsync"));
        await cut.InvokeAsync(() => Invoke(cut.Instance, "TrashActiveAsync"));

        Assert.Empty(handler.Trashed);
        Assert.DoesNotContain("to Trash?", dialogs.Markup, StringComparison.Ordinal);
        Assert.Equal(EditorDeviceRule.ItemMessage, Services.GetRequiredService<ViewRibbonState>().Message);
    }

    [Fact]
    public async Task Photos_OnADesktopTheTrashHandlerStillAsksAndMovesThePhoto()
    {
        await UseAsync("desktop", touch: false);
        var photo = Photo("one");
        var handler = RegisterPhotosPage(photo);
        var dialogs = Render<AppDialogHost>();
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.view-tile")));

        var pending = cut.InvokeAsync(() => Invoke(cut.Instance, "TrashItemAsync", photo));
        dialogs.WaitForAssertion(() => Assert.Contains("Move this item to Trash?", dialogs.Markup, StringComparison.Ordinal));
        await dialogs.InvokeAsync(() => FooterButton(dialogs, "Move to Trash").Click());
        await pending;

        Assert.Equal([photo.Id], handler.Trashed);
    }

    [Fact]
    public async Task Photos_OnATvTheViewerOffersNoMoveToTrash()
    {
        await UseTvAsync();
        Services.AddSingleton<IUserPlaybackPreferencesAccessor, NoPlaybackPreferences>();
        Services.AddSingleton(provider => new PlaybackSessionController(
            null!, null!, preferences: provider.GetRequiredService<IUserPlaybackPreferencesAccessor>()));

        var viewer = Render<ViewImmersiveViewer>(parameters => parameters
            .Add(component => component.Item, Photo("managed"))
            .Add(component => component.CanManage, true)
            .Add(component => component.CanEdit, true)
            .Add(component => component.ContentUrl, "/preview")
            .Add(component => component.OriginalUrl, "/original")
            .Add(component => component.ThumbnailUrl, "/thumb"));

        Assert.Empty(viewer.FindAll("button[aria-label='Move item to Trash']"));
        Assert.Single(viewer.FindAll("button[aria-label='Archive item']"));
    }

    // The Trash handlers of the People page, Places page and Gallery page: on a TV they neither ask nor call the Engine; on a desktop (the control) the same setup asks and moves the photo.
    private async Task RunTrashHandlerAsync<TPage>(bool tv, string handlerName, Action<ComponentParameterCollectionBuilder<TPage>>? parameters = null)
        where TPage : IComponent
    {
        await (tv ? UseTvAsync() : UseAsync("desktop", touch: false));
        var photo = Photo("one");
        var handler = RegisterPhotosPage(photo);
        var dialogs = Render<AppDialogHost>();
        var cut = parameters is null ? Render<TPage>() : Render<TPage>(parameters);
        // Wait for the page to finish its own loading before the photo is put in front of the handler.
        cut.WaitForAssertion(() => Assert.All(["_initializing", "_loading"], name =>
            Assert.NotEqual(true, typeof(TPage).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(cut.Instance))));
        typeof(TPage).GetField("_active", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(cut.Instance, photo);

        var pending = cut.InvokeAsync(() => Invoke(cut.Instance, handlerName));
        if (tv)
        {
            await pending;
            Assert.Empty(handler.Trashed);
            Assert.DoesNotContain("to Trash?", dialogs.Markup, StringComparison.Ordinal);
            Assert.Equal(EditorDeviceRule.ItemMessage, Services.GetRequiredService<ViewRibbonState>().Message);
            return;
        }

        dialogs.WaitForAssertion(() => Assert.Contains("Move this item to Trash?", dialogs.Markup, StringComparison.Ordinal));
        await dialogs.InvokeAsync(() => FooterButton(dialogs, "Move to Trash").Click());
        await pending;
        Assert.Equal([photo.Id], handler.Trashed);
    }

    [Fact]
    public Task People_OnATvTheTrashHandlerNeverAsksNorCallsTheEngine() => RunTrashHandlerAsync<ViewPeoplePage>(tv: true, "TrashActiveAsync");

    [Fact]
    public Task People_OnADesktopTheTrashHandlerStillAsksAndMovesThePhoto() => RunTrashHandlerAsync<ViewPeoplePage>(tv: false, "TrashActiveAsync");

    [Fact]
    public Task Places_OnATvTheTrashHandlerNeverAsksNorCallsTheEngine() => RunTrashHandlerAsync<ViewPlacesPage>(tv: true, "TrashAsync");

    [Fact]
    public Task Places_OnADesktopTheTrashHandlerStillAsksAndMovesThePhoto() => RunTrashHandlerAsync<ViewPlacesPage>(tv: false, "TrashAsync");

    [Fact]
    public Task Gallery_OnATvTheTrashHandlerNeverAsksNorCallsTheEngine() =>
        RunTrashHandlerAsync<ViewGalleryDetailPage>(tv: true, "TrashAsync", parameters => parameters.Add(page => page.GalleryId, Guid.NewGuid()));

    [Fact]
    public Task Gallery_OnADesktopTheTrashHandlerStillAsksAndMovesThePhoto() =>
        RunTrashHandlerAsync<ViewGalleryDetailPage>(tv: false, "TrashAsync", parameters => parameters.Add(page => page.GalleryId, Guid.NewGuid()));

    private static Task Invoke(object page, string method, params object[] arguments) =>
        (Task)page.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(page, arguments)!;

    [Fact]
    public async Task Photos_TheTrashFilterShowsTheHeaderAndTheNoteOnATileThatCouldNotBeDeleted()
    {
        await UseAsync("desktop", touch: false);
        var photos = new[] { Photo("one"), Photo("two") };
        RegisterPhotosPage(photos);
        Services.GetRequiredService<ViewWorkspaceService>().ReplaceTrashFailures(
            [new ViewTrashEmptyFailureDto(photos[1].Id, "Couldn't delete: the file is in use.")]);
        var cut = Render<ViewPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.view-tile").Count));
        Assert.Empty(cut.FindAll(".view-trash-header"));
        Assert.Empty(cut.FindAll(".view-tile__note"));

        await OpenTrashFilterAsync(cut);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".view-trash-header")));
        Assert.Contains("128 items · 4.2 GB", cut.Find(".view-trash-header").TextContent, StringComparison.Ordinal);
        Assert.Contains("Empty Trash…", cut.Find(".view-trash-header").TextContent, StringComparison.Ordinal);
        Assert.Equal("Couldn't delete: the file is in use.", Assert.Single(cut.FindAll(".view-tile__note")).TextContent.Trim());
    }

    private sealed class NoPlaybackPreferences : IUserPlaybackPreferencesAccessor
    {
        public Task<UserPlaybackSettingsDto?> GetAsync(CancellationToken ct = default) => Task.FromResult<UserPlaybackSettingsDto?>(null);
        public void UpdateCache(UserPlaybackSettingsDto settings) { }
        public void Invalidate() { }
    }

    private sealed class PhotosHandler(IReadOnlyList<LocalAssetDto> photos) : HttpMessageHandler
    {
        public bool Places { get; set; }
        public bool People { get; set; }
        public string? Progress { get; set; }
        public List<string> Moves { get; } = [];
        private readonly ViewFaceGroupDto[] _named = new[] { "Sofia", "Marco", "Jasmine", "Nonno", "Mina", "Leo", "Claire", "Ravi", "Nonna", "Mateo", "Lucy", "June" }
            .Select((name, i) => new ViewFaceGroupDto(Guid.NewGuid(), name, false, 342 - i * 29, 342 - i * 29, Guid.NewGuid(), [])).ToArray();
        private readonly ViewFaceGroupDto[] _unknown = new[] { 27, 18, 12, 6 }
            .Select(count => new ViewFaceGroupDto(Guid.NewGuid(), null, false, count, count, Guid.NewGuid(), [])).ToArray();
        private readonly ViewFaceBoxDto[] _faces = photos.Select(p => new ViewFaceBoxDto(Guid.NewGuid(), p.Id, null, null, .1, .1, .3, .3)).ToArray();

        private object PeopleResult(string path, string query)
        {
            if (path.EndsWith("/reassign", StringComparison.Ordinal))
            {
                Moves.Add(query);
                return new { };
            }

            return path switch
            {
                "/view/people" when Progress is not null => new ViewPeoplePageDto([], null, false, new("empty", false, false, "", [])),
                "/view/faces/progress" when Progress is not null => new ViewFaceProgressDto(Progress, 170, 400, 0, 0, 0),
                "/view/faces/groups" when Progress is not null => new ViewFaceGroupsDto([]),
                "/view/people" => new ViewPeoplePageDto(_named.Select((p, i) => new ViewPersonDto(p.Name!, p.Name!, p.PhotoCount,
                    photos[i].LibraryId, photos[i].Id, [], [], i % 3 != 2)).ToList(), null, false, new("ready", true, true, "", [])),
                "/view/faces/progress" => new ViewFaceProgressDto("done", 400, 400, 300, 12, 4),
                "/view/faces/groups" => new ViewFaceGroupsDto(query.Contains("named=false") ? _unknown : _named),
                _ when path.EndsWith("/name", StringComparison.Ordinal) => new ViewNamePersonResultDto(_unknown[1].PersonId, false),
                _ when path.EndsWith("/suggestions", StringComparison.Ordinal) => new ViewFaceSuggestionsDto([new(_unknown[0], _faces.Take(4).ToArray())]),
                _ when path.StartsWith("/view/items/", StringComparison.Ordinal) => photos[0],
                _ => new ViewFaceBoxesDto(_faces)
            };
        }

        public ViewGalleryListResponse? Galleries { get; set; }

        public List<Guid> Trashed { get; } = [];

        public List<Guid> Archived { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/archive", StringComparison.Ordinal) && path.StartsWith("/view/items/", StringComparison.Ordinal))
            {
                var archivedId = Guid.Parse(path["/view/items/".Length..^"/archive".Length]);
                lock (Archived)
                {
                    Archived.Add(archivedId);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/trash", StringComparison.Ordinal) && path.StartsWith("/view/items/", StringComparison.Ordinal))
            {
                var id = Guid.Parse(path["/view/items/".Length..^"/trash".Length]);
                lock (Trashed)
                {
                    Trashed.Add(id);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            var json = path switch
            {
                _ when People && (path == "/view/people" || path.StartsWith("/view/faces/", StringComparison.Ordinal) || path.StartsWith("/view/items/", StringComparison.Ordinal)) => JsonSerializer.Serialize(PeopleResult(path, request.RequestUri.Query)),
                "/profiles" when People || Galleries is not null => JsonSerializer.Serialize(new[] { new { id = GalleryOwner, display_name = "Owner", role = "Admin" } }),
                "/view/galleries" when Galleries is not null => JsonSerializer.Serialize(Galleries),
                _ when path == $"/view/galleries/{Galleries?.Owned[0].Id}" => JsonSerializer.Serialize(Galleries?.Owned[0]),
                _ when path.EndsWith("/shares", StringComparison.Ordinal) || path == "/view/share-targets" => "[]",
                "/profiles" => "[]",
                "/view/preferences" => "{\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"scope\":1,\"scope_profile_id\":null,\"timeline_density\":1,\"viewer_info_open\":true,\"updated_at\":null}",
                "/view/scopes" => "{\"scope\":{\"kind\":1,\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"was_fallback\":false},\"available_scopes\":[{\"kind\":1,\"profile_id\":\"00000000-0000-0000-0000-000000000001\",\"label\":\"Mine\",\"avatar_color\":null,\"avatar_url\":null}],\"can_browse_other_people\":false,\"can_view_documents\":true}",
                "/view/assets" => JsonSerializer.Serialize(new ViewAssetTimelinePageDto(photos, null, false)),
                "/view/assets/timeline-index" => "{\"buckets\":[]}",
                "/view/trash/summary" => JsonSerializer.Serialize(Summary(128)),
                "/view/people" => "{\"items\":[],\"next_cursor\":null,\"has_more\":false,\"capability\":{\"state\":\"empty\",\"has_indexed_data\":false,\"automatic_processing_available\":false,\"message\":\"\",\"evidence_kinds\":[]}}",
                "/view/places/atlas" when Places => JsonSerializer.Serialize(new ViewAtlasPageDto(
                    [new("spot", "Venice", 45, 12, photos.Count, photos.Count, 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, photos[0].LibraryId, photos[0].Id)],
                    [1970], photos.Count, 2, new("available", true, false, "", []))),
                "/view/places/media" when Places => JsonSerializer.Serialize(new ViewPlaceMediaPageDto("spot", "Venice", photos, photos.Count, false)),
                "/view/places/atlas" => "{\"hotspots\":[],\"available_years\":[],\"mapped_asset_count\":0,\"unmapped_asset_count\":0,\"capability\":{\"state\":\"empty\",\"has_indexed_data\":false,\"automatic_processing_available\":false,\"message\":\"\",\"evidence_kinds\":[]}}",
                "/view/galleries" => "{\"owned\":[],\"shared_with_you\":[]}",
                _ => "{\"owned\":[],\"shared_with_you\":[]}",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
