using Bunit;
using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.System;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The folder step of a restore (backup and restore spec D25): "This folder was D:\Movies. Where is it now?" for each library folder the
/// backup holds that this computer cannot find, answered with the folder picker, in the first-run setup restore and in Settings.
/// </summary>
public sealed class RestoreFolderStepTests : AsyncBunitContext
{
    private static readonly RestoreFolderDto Movies = new(@"D:\Movies", "Movies");
    private static readonly RestoreFolderDto Shows = new(@"D:\Shows", "TV Shows");

    private readonly List<(string File, IReadOnlyList<RestoreFolderMoveDto>? Moves)> _scheduled = [];
    private IReadOnlyList<RestoreFolderDto> _missing = [];

    public RestoreFolderStepTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetBackupsAsync), _ => Task.FromResult<IReadOnlyList<BackupArchiveDto>>([new("tuvima-backup-20261022-080000.zip", DateTimeOffset.UtcNow.AddHours(-3), 3_145_728)]));
            stub.SetHandler(nameof(IEngineApiClient.GetBackupStateAsync), _ => Task.FromResult<BackupStateDto?>(new(0, 90, 0, null)));
            stub.SetHandler(nameof(IEngineApiClient.GetRestoreMissingFoldersAsync), _ => Task.FromResult<IReadOnlyList<RestoreFolderDto>?>(_missing));
            stub.SetHandler(nameof(IEngineApiClient.ScheduleRestoreAsync), args =>
            {
                _scheduled.Add(((string)args![0]!, (IReadOnlyList<RestoreFolderMoveDto>?)args[2]));
                return Task.FromResult<ScheduleRestoreResultDto?>(new ScheduleRestoreResultDto(true, true, "Scheduled."));
            });
        });
        Services.AddSingleton(api);
        Services.AddSingleton(new DeviceContextService(api));
    }

    [Fact]
    public void WhenEveryFolderIsFound_NothingIsAsked()
    {
        var cut = Render<RestoreFolderStep>(parameters => parameters.Add(step => step.Folders, []));

        Assert.Empty(cut.FindAll("[data-testid='restore-folders']"));
    }

    [Fact]
    public void EachMissingFolder_IsAskedByItsOldPath_AndStaysOfflineUntilAnswered()
    {
        var cut = Render<RestoreFolderStep>(parameters => parameters.Add(step => step.Folders, [Movies, Shows]));

        var questions = cut.FindAll("[data-testid='restore-folder-question']").Select(question => question.TextContent).ToList();
        Assert.Equal([@"This folder was D:\Movies. Where is it now?", @"This folder was D:\Shows. Where is it now?"], questions);
        Assert.Equal(2, cut.FindAll("[data-testid='restore-folder-offline']").Count);
        Assert.Equal(2, cut.FindAll("[data-testid='restore-folder-choose']").Count);
        Assert.Empty(cut.FindAll("[data-testid='restore-folder-skip']"));
    }

    [Fact]
    public async Task ChoosingAFolder_OpensTheFolderPickerForThatFolder_AndReportsWhereItIsNow()
    {
        IReadOnlyList<RestoreFolderMoveDto>? reported = null;
        var cut = Render<RestoreFolderStep>(parameters => parameters
            .Add(step => step.Folders, [Movies])
            .Add(step => step.SetupSession, "setup-session")
            .Add(step => step.MovesChanged, moves => reported = moves));
        var dialogs = (AppDialogService)Services.GetRequiredService<IAppDialogService>();

        cut.Find("[data-testid='restore-folder-choose']").Click();

        var picker = Assert.Single(dialogs.Dialogs);
        Assert.Equal(typeof(ServerFolderPicker), picker.ComponentType);
        Assert.Equal("setup-session", picker.Parameters[nameof(ServerFolderPicker.SetupSession)]);
        Assert.Contains(@"D:\Movies", (string)picker.Parameters[nameof(ServerFolderPicker.HelpText)], StringComparison.Ordinal);

        await picker.CloseAsync(AppDialogResult.Ok(new ServerFolderValidationResultDto { Path = @"E:\Media\Movies" }));

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(reported);
            var move = Assert.Single(reported!);
            Assert.Equal((@"D:\Movies", @"E:\Media\Movies"), (move.OldPath, move.NewPath));
        });
    }

    [Fact]
    public void AnAnsweredFolder_ShowsWhereItIsNow_AndCanBeSkippedAgain()
    {
        IReadOnlyList<RestoreFolderMoveDto>? reported = null;
        var cut = Render<RestoreFolderStep>(parameters => parameters
            .Add(step => step.Folders, [Movies, Shows])
            .Add(step => step.Moves, [new RestoreFolderMoveDto(@"D:\Movies", @"E:\Media\Movies")])
            .Add(step => step.MovesChanged, moves => reported = moves));

        Assert.Equal(@"Now: E:\Media\Movies", cut.Find("[data-testid='restore-folder-now']").TextContent);
        Assert.Single(cut.FindAll("[data-testid='restore-folder-offline']"));

        cut.Find("[data-testid='restore-folder-skip']").Click();

        Assert.NotNull(reported);
        Assert.Empty(reported!);
    }

    [Fact]
    public void RestoringFromSettings_AsksWhereEachMissingFolderIs_AndSendsTheAnswersWithTheRestore()
    {
        _missing = [Movies];
        var cut = Render<BackupRecoveryPanel>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".backup-list__row")));

        cut.Find("[data-testid='restore-row-local']").QuerySelectorAll("button").Single(button => button.TextContent.Contains("Restore")).Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='restore-folder-question']")));
        cut.FindAll("button").Single(button => button.TextContent.Contains("Validate and schedule")).Click();

        // Nothing was answered, so nothing is sent: the folder stays offline.
        cut.WaitForAssertion(() => Assert.Single(_scheduled));
        Assert.Null(_scheduled.Single().Moves);
    }
}
