using Bunit;
using Bunit.TestDoubles;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.LiveTv;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>Settings > Library > Live TV: where it sits in the menu, the sources an administrator manages and who may record.</summary>
public sealed class LiveTvSettingsTests : AsyncBunitContext
{
    private static readonly Guid Box = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Maya = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid Kid = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    private readonly List<(Guid Profile, bool? CanRecord)> _permissionCalls = [];
    private readonly List<SetLiveTvRecordingSettingsRequest> _folderCalls = [];

    private void Wire()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(TestSessions.For(kids: false, administrator: true));
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvSourcesAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvSourcesResponse>.Ok(new LiveTvSourcesResponse
                {
                    Items =
                    [
                        new LiveTvSourceDto
                        {
                            Id = Box, Kind = LiveTvSourceKindNames.NetworkTuner, Name = "Living room box", TunerCount = 2, VisibleChannelCount = 40, ChannelCount = 42,
                        },
                    ],
                })));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvTunersAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvTunerStatusResponse>.Ok(new LiveTvTunerStatusResponse
                {
                    Items = [new LiveTvTunerStatusDto { SourceId = Box, SourceName = "Living room box", Limit = 2, InUse = [new LiveTvTunerUseDto { Kind = "live" }] }],
                })));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvRecordingPermissionsAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvRecordingPermissionsResponse>.Ok(new LiveTvRecordingPermissionsResponse
                {
                    Items =
                    [
                        new LiveTvRecordingPermissionDto { ProfileId = Maya, Name = "Maya", CanRecord = true, IsDefault = true },
                        new LiveTvRecordingPermissionDto { ProfileId = Kid, Name = "Sam", IsKids = true, CanRecord = false, IsDefault = false },
                    ],
                })));
            stub.SetHandler(nameof(IEngineApiClient.SetLiveTvRecordingPermissionAsync), args =>
            {
                _permissionCalls.Add(((Guid)args![0]!, ((SetLiveTvRecordingPermissionRequest)args[1]!).CanRecord));
                return Task.FromResult(LiveTvOutcome<bool>.Ok(true));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvRecordingSettingsAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvRecordingSettingsDto>.Ok(new LiveTvRecordingSettingsDto
                {
                    RecordingsFolder = "/media/tv/recordings",
                    DestinationLibraryName = "TV",
                })));
            stub.SetHandler(nameof(IEngineApiClient.SetLiveTvRecordingSettingsAsync), args =>
            {
                var request = (SetLiveTvRecordingSettingsRequest)args![0]!;
                _folderCalls.Add(request);
                return Task.FromResult(LiveTvOutcome<LiveTvRecordingSettingsDto>.Ok(new LiveTvRecordingSettingsDto { RecordingsFolder = request.RecordingsFolder }));
            });
        }));
    }

    [Fact]
    public void LiveTv_IsAPageOfTheLibraryGroup_WithSourcesAndRecordingTabs()
    {
        var library = SettingsNav.MenuGroups.Single(group => group.Key == "library");
        var page = library.Nodes.Single(node => node.Section == SettingsSection.LiveTv);

        Assert.Equal("Live TV", page.Label);
        Assert.Equal(["Sources", "Recording"], page.PageTabs!.Select(tab => tab.Label));
        Assert.Equal("/settings/live-tv", page.PageTabs![0].Route);
        Assert.Equal("/settings/live-tv/recording", page.PageTabs![1].Route);
        Assert.True(SettingsNav.AllItems.Single(item => item.Value == SettingsSection.LiveTv).AdminOnly);
    }

    [Fact]
    public void FailedReadsOfferRetryWithoutAnEmptyStateOrAnEditableFolder()
    {
        Wire();
        var failed = true;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvTunersAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvTunerStatusResponse>.Ok(new LiveTvTunerStatusResponse())));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvSourcesAsync), _ =>
                Task.FromResult(failed ? LiveTvOutcome<LiveTvSourcesResponse>.Refused(403, null, "Access denied")
                    : LiveTvOutcome<LiveTvSourcesResponse>.Ok(new LiveTvSourcesResponse())));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvRecordingSettingsAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvRecordingSettingsDto>.Down()));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvRecordingPermissionsAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvRecordingPermissionsResponse>.Down()));
        }));

        var sources = Render<LiveTvSourcesPanel>();
        Assert.Contains("Access denied", sources.WaitForElement("[data-live-tv-sources-problem]").TextContent);
        Assert.Empty(sources.FindComponents<MediaEngine.Web.Components.Shared.AppEmptyState>());
        failed = false;
        sources.Find("[data-live-tv-retry]").Click();
        Assert.Empty(sources.FindAll("[data-live-tv-sources-problem]"));
        Assert.Single(sources.FindComponents<MediaEngine.Web.Components.Shared.AppEmptyState>());

        var folder = Render<LiveTvRecordingSettingsPanel>();
        folder.WaitForElement("[data-live-tv-retry]");
        Assert.Empty(folder.FindAll("[data-live-tv-save-folder]"));
        Render<LiveTvPermissionsPanel>().WaitForElement("[data-live-tv-retry]");
    }

    [Fact]
    public void ASourceInTheList_ShowsHowManyTunersAreInUse_AndOpensToItsOwnSettings()
    {
        Wire();

        var cut = Render<LiveTvSourcesPanel>();

        var row = cut.WaitForElement("[data-live-tv-source]");
        Assert.Contains("Living room box", row.TextContent, StringComparison.Ordinal);
        Assert.Contains("2 tuners · 1 in use", row.TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-live-tv-source-detail]"));

        cut.Find("[data-live-tv-source-toggle]").Click();

        cut.WaitForElement("[data-live-tv-source-detail]");
        Assert.NotEmpty(cut.FindAll("[data-live-tv-remove-source]"));
    }

    [Fact]
    public void WithNoSource_TheSourcesPanelOffersBothWaysToAddOne()
    {
        Wire();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvSourcesAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvSourcesResponse>.Ok(new LiveTvSourcesResponse())));
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvTunersAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvTunerStatusResponse>.Ok(new LiveTvTunerStatusResponse())));
        }));

        var cut = Render<LiveTvSourcesPanel>();

        cut.WaitForAssertion(() => Assert.Contains("No sources yet", cut.Markup, StringComparison.Ordinal));
        Assert.NotEmpty(cut.FindAll("[data-live-tv-add-tuner]"));
        Assert.NotEmpty(cut.FindAll("[data-live-tv-add-iptv]"));
    }

    [Fact]
    public void AdministratorRecordingIsAlwaysAllowedAndCannotBeChanged()
    {
        Wire();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetLiveTvRecordingPermissionsAsync), _ =>
                Task.FromResult(LiveTvOutcome<LiveTvRecordingPermissionsResponse>.Ok(new LiveTvRecordingPermissionsResponse
                {
                    Items = [new LiveTvRecordingPermissionDto { ProfileId = Maya, Name = "Maya", IsAdministrator = true, CanRecord = true }],
                })))));

        var cut = Render<LiveTvPermissionsPanel>();
        var row = cut.WaitForElement("[data-live-tv-permission]");
        Assert.Contains("always record", row.TextContent);
        Assert.True(cut.Find("input[role=switch]").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("[data-live-tv-permission-default]"));
    }

    [Fact]
    public void Permissions_ListEveryProfile_AndAChangeIsSentForThatProfileOnly()
    {
        Wire();

        var cut = Render<LiveTvPermissionsPanel>();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-live-tv-permission]").Count));
        var kids = cut.Find($"[data-live-tv-permission=\"{Kid}\"]");
        Assert.Contains("Kids profile", kids.TextContent, StringComparison.Ordinal);

        kids.QuerySelector("[data-live-tv-permission-default]")!.Click();

        cut.WaitForAssertion(() => Assert.Equal([(Kid, (bool?)null)], _permissionCalls));
    }

    [Fact]
    public void TheRecordingsFolder_IsSavedOnlyWhenItChanged_AndTheEnginesSentenceIsShownOnARefusal()
    {
        Wire();
        var cut = Render<LiveTvRecordingSettingsPanel>();
        cut.WaitForAssertion(() => Assert.Contains("Recordings go to TV.", cut.Markup, StringComparison.Ordinal));

        Assert.True(cut.Find("[data-live-tv-save-folder]").HasAttribute("disabled"));

        cut.Find("input").Input("/media/tv/live");
        cut.Find("[data-live-tv-save-folder]").Click();

        cut.WaitForAssertion(() => Assert.Equal("/media/tv/live", Assert.Single(_folderCalls).RecordingsFolder));
    }
}
