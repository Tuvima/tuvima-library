using Bunit;
using MediaEngine.Contracts.Setup;
using MediaEngine.Web.Components.Setup;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>Restore at setup (spec tuvima-cloud-backup D7 to D9): the chooser and the Tuvima Cloud panel as the person sees them.</summary>
public sealed class SetupCloudRestoreTests : AsyncBunitContext
{
    private static readonly SetupBackupInspectionDto Inspection = new(
        Guid.NewGuid(), "tuvima-backup.zip", DateTimeOffset.UtcNow, "1", "epoch", 10, 20, 3, 1, string.Empty);

    private readonly List<(string SignInId, string Name, string Passphrase)> _opens = [];
    private SetupCloudSignInStatusDto? _signIn = new(SetupCloudSignInStatuses.SignedIn, null);
    private SetupCloudBackupListDto? _list = new(
        SetupCloudBackupListStates.Ready, null,
        [new("tuvima-backup-2026-11-30.tuvseal", new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), 12 * 1024 * 1024)]);
    private SetupCloudOpenResultDto? _open = new(SetupCloudOpenOutcomes.Opened, null, 0, Inspection);
    private bool _signInReachable = true;

    public SetupCloudRestoreTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddNativeUiServices();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.BeginSetupCloudSignInAsync), _ =>
                Task.FromResult<SetupCloudSignInDto?>(_signInReachable ? new SetupCloudSignInDto("sign-in-1", null, null, DateTimeOffset.UtcNow.AddMinutes(10)) : null));
            stub.SetHandler(nameof(IEngineApiClient.CheckSetupCloudSignInAsync), _ => Task.FromResult(_signIn));
            stub.SetHandler(nameof(IEngineApiClient.ListSetupCloudBackupsAsync), _ => Task.FromResult(_list));
            stub.SetHandler(nameof(IEngineApiClient.OpenSetupCloudBackupAsync), args =>
            {
                _opens.Add(((string)args![0]!, (string)args[1]!, (string)args[2]!));
                return Task.FromResult(_open);
            });
        }));
    }

    [Fact]
    public void TheChooser_OffersALocalBackupAndTuvimaCloud_AndSaysTheLibraryIsRebuilt()
    {
        var cut = Render<SetupRestoreChooser>();

        Assert.NotEmpty(cut.FindAll("[data-testid='setup-restore-local']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='setup-restore-cloud']"));
        Assert.Contains("rebuilt", cut.Find("[data-testid='setup-restore-rebuilt-note']").TextContent);
    }

    [Fact]
    public void ChoosingEachCard_RaisesOnlyItsOwnCallback()
    {
        var local = 0;
        var cloud = 0;
        var cut = Render<SetupRestoreChooser>(p => p
            .Add(c => c.Local, EventCallback.Factory.Create(this, () => local++))
            .Add(c => c.Cloud, EventCallback.Factory.Create(this, () => cloud++)));

        cut.Find("[data-testid='setup-restore-cloud'] button").Click();

        Assert.Equal(0, local);
        Assert.Equal(1, cloud);
    }

    [Fact]
    public void AfterSigningIn_TheBackupsShowDateAndSizeOnly()
    {
        var cut = SignedIn();

        var text = cut.Find("[data-testid='setup-cloud-backups']").TextContent;
        Assert.Contains("12.0 MB", text);
        Assert.DoesNotContain(".tuvseal", text);
    }

    [Fact]
    public void WithoutAPassphrase_TheOpenButtonStaysOff()
    {
        var cut = SignedIn();

        Assert.True(cut.Find("[data-testid='setup-cloud-open']").HasAttribute("disabled"));
    }

    [Fact]
    public void ARightPassphrase_HandsTheOpenedBackupToTheSetup()
    {
        SetupBackupInspectionDto? opened = null;
        var cut = SignedIn(p => p.Add(c => c.Opened, EventCallback.Factory.Create<SetupBackupInspectionDto>(this, value => opened = value)));

        TypePassphrase(cut, "correct horse battery");
        cut.Find("[data-testid='setup-cloud-open']").Click();

        cut.WaitForAssertion(() => Assert.Same(Inspection, opened));
        Assert.Equal(("sign-in-1", "tuvima-backup-2026-11-30.tuvseal", "correct horse battery"), Assert.Single(_opens));
    }

    [Fact]
    public void AWrongPassphrase_SaysSoPlainly_AndHoldsTheButtonForTheWait()
    {
        _open = new(SetupCloudOpenOutcomes.WrongPassphrase, "That passphrase didn't open this backup. Try again.", 5, null);
        SetupBackupInspectionDto? opened = null;
        var cut = SignedIn(p => p.Add(c => c.Opened, EventCallback.Factory.Create<SetupBackupInspectionDto>(this, value => opened = value)));

        TypePassphrase(cut, "not it");
        cut.Find("[data-testid='setup-cloud-open']").Click();

        cut.WaitForAssertion(() => Assert.Contains("That passphrase didn't open this backup. Try again.", cut.Find("[data-testid='setup-cloud-problem']").TextContent));
        Assert.True(cut.Find("[data-testid='setup-cloud-open']").HasAttribute("disabled"));
        Assert.Null(opened);
    }

    [Theory]
    [InlineData(SetupCloudBackupListStates.NoPlan, "Your plan doesn't include Tuvima Cloud backup.")]
    [InlineData(SetupCloudBackupListStates.NoBackups, "There are no backups in your Tuvima Cloud yet.")]
    [InlineData(SetupCloudBackupListStates.Unreachable, "Tuvima Cloud can't be reached right now.")]
    public void WithoutAPlanOrABackup_OrWhenCloudIsOut_TheNoteAndTheLocalWayAreOffered(string state, string message)
    {
        _list = new(state, message, []);
        var cut = SignedIn();

        Assert.Contains(message, cut.Find("[data-testid='setup-cloud-unavailable']").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-testid='setup-cloud-use-local']"));
    }

    [Fact]
    public void WhenSignInCannotStart_TheCantBeReachedNoteAndTheLocalWayAreOffered()
    {
        _signInReachable = false;
        var cut = Render<SetupCloudRestorePanel>(p => p.Add(c => c.SetupSession, "session"));

        cut.Find("[data-testid='setup-cloud-sign-in']").Click();

        cut.WaitForElement("[data-testid='setup-cloud-unavailable']");
        Assert.Contains("can't be reached", cut.Find("[data-testid='setup-cloud-unavailable']").TextContent);
        Assert.NotEmpty(cut.FindAll("[data-testid='setup-cloud-use-local']"));
    }

    [Fact]
    public void UseALocalBackupInstead_RaisesTheCallback()
    {
        _list = new(SetupCloudBackupListStates.NoBackups, "There are no backups in your Tuvima Cloud yet.", []);
        var used = 0;
        var cut = SignedIn(p => p.Add(c => c.UseLocal, EventCallback.Factory.Create(this, () => used++)));

        cut.Find("[data-testid='setup-cloud-use-local']").Click();

        Assert.Equal(1, used);
    }

    private IRenderedComponent<SetupCloudRestorePanel> SignedIn(Action<ComponentParameterCollectionBuilder<SetupCloudRestorePanel>>? more = null)
    {
        var cut = Render<SetupCloudRestorePanel>(p =>
        {
            p.Add(c => c.SetupSession, "session");
            more?.Invoke(p);
        });
        cut.Find("[data-testid='setup-cloud-sign-in']").Click();
        cut.WaitForAssertion(() => Assert.True(
            cut.FindAll("[data-testid='setup-cloud-backups']").Count > 0 || cut.FindAll("[data-testid='setup-cloud-unavailable']").Count > 0));
        return cut;
    }

    private static void TypePassphrase(IRenderedComponent<SetupCloudRestorePanel> cut, string value) =>
        cut.Find("input[type='password']").Input(value);
}
