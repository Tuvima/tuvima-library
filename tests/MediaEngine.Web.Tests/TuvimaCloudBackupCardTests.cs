using Bunit;
using MediaEngine.Contracts.Backups;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>The Tuvima Cloud backup card on Settings > Backup (spec tuvima-cloud-backup section 4) as the person sees it.</summary>
public sealed class TuvimaCloudBackupCardTests : AsyncBunitContext
{
    private readonly List<SetTuvimaCloudPassphraseRequest> _passphrases = [];
    private readonly List<bool> _switched = [];
    private int _runs;
    private bool _engineAnswers = true;
    private string? _refusal;
    private BackupRunResponse _run = new() { AllOk = true, Destinations = [new() { Id = BackupDestinationIds.TuvimaCloud, Name = "Tuvima Cloud", Outcome = "copied" }] };
    private TuvimaCloudBackupStatusResponse _status = new()
    {
        PlanAvailable = true,
        PassphraseState = TuvimaCloudPassphraseStates.NotSet,
        State = "off",
        StateLabel = "Off",
        KeepLast = 5,
        MaxBackupBytes = 10 * 1024 * 1024,
        MaxAccountBytes = 50 * 1024 * 1024,
    };

    public TuvimaCloudBackupCardTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetTuvimaCloudBackupAsync), _ => Task.FromResult(_engineAnswers ? _status : null));
            stub.SetHandler(nameof(IEngineApiClient.SetTuvimaCloudBackupEnabledAsync), args =>
            {
                _switched.Add((bool)args![0]!);
                if (_refusal is not null)
                {
                    return Task.FromResult(new TuvimaCloudCall<TuvimaCloudBackupStatusResponse>(null, _refusal));
                }

                _status.Enabled = (bool)args[0]!;
                return Task.FromResult(new TuvimaCloudCall<TuvimaCloudBackupStatusResponse>(_status, null));
            });
            stub.SetHandler(nameof(IEngineApiClient.SetTuvimaCloudBackupPassphraseAsync), args =>
            {
                _passphrases.Add((SetTuvimaCloudPassphraseRequest)args![0]!);
                if (_refusal is not null)
                {
                    return Task.FromResult(new TuvimaCloudCall<TuvimaCloudBackupStatusResponse>(null, _refusal));
                }

                _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
                return Task.FromResult(new TuvimaCloudCall<TuvimaCloudBackupStatusResponse>(_status, null));
            });
            stub.SetHandler(nameof(IEngineApiClient.CheckTuvimaCloudBackupPassphraseAsync), args =>
            {
                var text = (string)args![0]!;
                return Task.FromResult<TuvimaCloudPassphraseStrengthResponse?>(new()
                {
                    Level = text.Length < 8 ? "too_short" : "strong",
                    Hint = text.Length < 8 ? "Use at least 8 characters." : "Strong. Keep it somewhere safe: Tuvima cannot recover it for you.",
                    MeetsMinimum = text.Length >= 8,
                });
            });
            stub.SetHandler(nameof(IEngineApiClient.RunTuvimaCloudBackupNowAsync), _ =>
            {
                _runs++;
                return Task.FromResult(_refusal is not null ? new TuvimaCloudCall<BackupRunResponse>(null, _refusal) : new TuvimaCloudCall<BackupRunResponse>(_run, null));
            });
        }));
    }

    [Fact]
    public void WithoutAPlanThatIncludesIt_TheCardSaysSo_AndOffersNothingElse()
    {
        _status.PlanAvailable = false;

        var cut = Render<TuvimaCloudBackupCard>();

        cut.WaitForElement("[data-cloud-needs-plan]");
        Assert.Empty(cut.FindAll("[data-cloud-back-up-now]"));
        Assert.Empty(cut.FindAll("[data-cloud-edit-passphrase]"));
        Assert.Empty(cut.FindAll("[data-cloud-switch]"));
    }

    [Fact]
    public void WhenTheEngineCannotBeAsked_TheCardSaysSo_InsteadOfDisappearing()
    {
        _engineAnswers = false;

        var cut = Render<TuvimaCloudBackupCard>();

        cut.WaitForElement("[data-cloud-unavailable]");
        Assert.Contains("can't be checked right now", cut.Find("[data-cloud-unavailable]").TextContent);
        Assert.Empty(cut.FindAll("[data-cloud-back-up-now]"));
    }

    [Fact]
    public void WhenTheEngineRefusesTheSwitch_TheCardShowsTheEnginesOwnSentence()
    {
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        _refusal = "Tuvima Cloud backup needs a Trove plan.";
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");

        cut.Find("[data-cloud-switch] input").Change(true);

        cut.WaitForAssertion(() => Assert.Equal("Tuvima Cloud backup needs a Trove plan.", cut.Find("[data-cloud-failure]").TextContent.Trim()));
    }

    [Fact]
    public void WhenTheEngineWillNotStartABackup_TheCardShowsItsSentence_NotAGenericOne()
    {
        _status.PlanAvailable = true;
        _status.Enabled = true;
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        _refusal = "Type your Tuvima Cloud passphrase again to keep backing up.";
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");

        cut.Find("[data-cloud-back-up-now]").Click();

        cut.WaitForAssertion(() => Assert.Contains("passphrase again", cut.Find("[data-cloud-failure]").TextContent));
    }

    [Fact]
    public void TheCard_ShowsTheOneLineNoRecoveryWarning_AndStartsOffUntilAPassphraseIsSet()
    {
        var cut = Render<TuvimaCloudBackupCard>();

        cut.WaitForElement("[data-testid='cloud-backup']");
        Assert.Contains("can't be opened", cut.Find("[data-cloud-no-recovery]").TextContent);
        Assert.Contains("Tuvima can't reset it", cut.Find("[data-cloud-no-recovery]").TextContent);
        Assert.NotNull(cut.Find("[data-cloud-needs-passphrase]"));
        Assert.True(cut.Find("[data-cloud-switch] input").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-cloud-back-up-now]").HasAttribute("disabled"));
        Assert.Equal("No backup yet", cut.Find("[data-cloud-last]").TextContent);
    }

    [Fact]
    public void ThePassphrase_CannotBeSaved_UntilItIsLongEnoughAndTheNoRecoveryLineIsConfirmed()
    {
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");
        cut.Find("[data-cloud-edit-passphrase]").Click();

        var box = cut.Find("[data-testid='cloud-passphrase-form'] input[type='password']");
        box.Change("short");
        cut.WaitForAssertion(() => Assert.Contains("at least 8", cut.Find("[data-cloud-strength]").TextContent));
        Assert.True(cut.Find("[data-cloud-save-passphrase]").HasAttribute("disabled"));

        box.Change("plum seventeen harbor lantern");
        cut.WaitForAssertion(() => Assert.Contains("Strong", cut.Find("[data-cloud-strength]").TextContent));
        Assert.True(cut.Find("[data-cloud-save-passphrase]").HasAttribute("disabled"));

        cut.Find("[data-cloud-confirm]").Change(true);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-cloud-save-passphrase]").HasAttribute("disabled")));
    }

    [Fact]
    public void SavingThePassphrase_SendsItOnce_ConfirmsNoRecovery_AndKeepsNothingOnThePage()
    {
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");
        cut.Find("[data-cloud-edit-passphrase]").Click();
        cut.Find("[data-testid='cloud-passphrase-form'] input[type='password']").Change("plum seventeen harbor lantern");
        cut.WaitForAssertion(() => Assert.Contains("Strong", cut.Find("[data-cloud-strength]").TextContent));
        cut.Find("[data-cloud-confirm]").Change(true);

        cut.Find("[data-cloud-save-passphrase]").Click();

        cut.WaitForAssertion(() => Assert.Single(_passphrases));
        Assert.Equal(("plum seventeen harbor lantern", true), (_passphrases[0].Passphrase, _passphrases[0].UnderstandsNoRecovery));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='cloud-passphrase-form']")));
        Assert.DoesNotContain("plum seventeen", cut.Markup);
        Assert.False(cut.Find("[data-cloud-switch] input").HasAttribute("disabled"));
    }

    [Fact]
    public void WithAPassphraseSet_TheOwnerCanTurnTuvimaCloudOn()
    {
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");

        cut.Find("[data-cloud-switch] input").Change(true);

        cut.WaitForAssertion(() => Assert.Equal([true], _switched));
    }

    [Fact]
    public void TheLastBackup_ShowsItsTimeSizeAndHowManyAreKept()
    {
        _status.Enabled = true;
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        _status.State = "ok";
        _status.LastBackupAt = new DateTimeOffset(2026, 12, 2, 15, 12, 0, TimeSpan.Zero);
        _status.LastBackupSizeBytes = (long)(2.4 * 1024 * 1024);
        _status.Backups = [.. Enumerable.Range(0, 5).Select(i => new TuvimaCloudBackupEntryDto { CreatedAt = _status.LastBackupAt.Value.AddDays(-7 * i), SizeBytes = 2_000_000 })];

        var cut = Render<TuvimaCloudBackupCard>();

        cut.WaitForAssertion(() => Assert.Contains("2.4 MB", cut.Find("[data-cloud-last]").TextContent));
        Assert.Contains("5 kept", cut.Find("[data-cloud-last]").TextContent);
    }

    [Fact]
    public void BackUpNow_AsksTheEngineOnce_AndSaysItWorked()
    {
        _status.Enabled = true;
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");

        cut.Find("[data-cloud-back-up-now]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Backed up to Tuvima Cloud", cut.Find("[data-cloud-run-result]").TextContent));
        Assert.Equal(1, _runs);
    }

    [Fact]
    public void WhenTuvimaCloudCannotBeReached_ThePlainMessageShows_AndTheRestOfThePageIsUntouched()
    {
        _status.Enabled = true;
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        _run = new()
        {
            AllOk = false,
            Destinations = [new() { Id = BackupDestinationIds.TuvimaCloud, Name = "Tuvima Cloud", Outcome = "failed", Message = "Tuvima Cloud can't be reached right now." }],
        };
        var cut = Render<TuvimaCloudBackupCard>();
        cut.WaitForElement("[data-testid='cloud-backup']");

        cut.Find("[data-cloud-back-up-now]").Click();

        cut.WaitForAssertion(() => Assert.Equal("Tuvima Cloud can't be reached right now.", cut.Find("[data-cloud-run-result]").TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-cloud-failure]"));
        Assert.False(cut.Find("[data-cloud-back-up-now]").HasAttribute("disabled"));
    }

    [Fact]
    public void WhenTheStatusSaysItCannotBeReached_ThePlainMessageShowsBesideTheLastBackup()
    {
        _status.Enabled = true;
        _status.PassphraseState = TuvimaCloudPassphraseStates.Set;
        _status.Reachable = false;
        _status.Message = "Tuvima Cloud can't be reached right now.";

        var cut = Render<TuvimaCloudBackupCard>();

        cut.WaitForAssertion(() => Assert.Contains("can't be reached right now", cut.Find("[data-cloud-unreachable]").TextContent));
    }

    [Fact]
    public void WhenThisComputerCannotOpenTheSavedKey_TheOwnerIsToldToTypeThePassphraseAgain()
    {
        _status.Enabled = true;
        _status.PassphraseState = TuvimaCloudPassphraseStates.NeedsAgain;

        var cut = Render<TuvimaCloudBackupCard>();

        cut.WaitForAssertion(() => Assert.Contains("Type your passphrase again", cut.Find("[data-cloud-passphrase-again]").TextContent));
        Assert.True(cut.Find("[data-cloud-back-up-now]").HasAttribute("disabled"));
    }

    [Fact]
    public void TheCard_IsOneColumnOnAPhone()
    {
        var css = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "MediaEngine.Web", "Components", "Settings", "TuvimaCloudBackupCard.razor.css"));

        Assert.Contains("@media (max-width: 840px)", css);
        Assert.Contains("flex-direction: column", css);
    }

    [Fact]
    public void ThePlainDestinationsList_LeavesTuvimaCloudToItsOwnCard()
    {
        var settings = new BackupSettingsResponse
        {
            Destinations =
            [
                new() { Id = BackupDestinationIds.Local, Name = "This computer", StateLabel = "Working", IsConfigured = true, Enabled = true },
                new() { Id = BackupDestinationIds.TuvimaCloud, Name = "Tuvima Cloud", LeavesMachine = true, StateLabel = "On", IsConfigured = true, Enabled = true },
            ],
        };
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetBackupSettingsAsync), _ => Task.FromResult<BackupSettingsResponse?>(settings))));

        var cut = Render<BackupDestinationsSection>();

        cut.WaitForElement("[data-testid='destination-local']");
        Assert.Empty(cut.FindAll("[data-testid='destination-tuvima-cloud']"));
        Assert.DoesNotContain("passphrase", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
