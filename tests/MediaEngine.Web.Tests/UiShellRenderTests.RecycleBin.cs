using Bunit;
using MediaEngine.Contracts.Items;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed partial class UiShellRenderTests
{
    private static readonly Guid BinViewerId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private static ProfileViewModel BinViewer(string role) =>
        new(BinViewerId, "Sam", "#123456", role, DateTimeOffset.UtcNow);

    private List<string?> SetUpBin(Func<Task<List<ProfileViewModel>>> getProfiles, string route)
    {
        var requests = new List<string?>();
        Services.AddSingleton<IEngineApiClient>(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetProfilesAsync), _ => getProfiles());
            stub.SetHandler(nameof(IEngineApiClient.GetRecycleBinSummaryAsync), args =>
            {
                requests.Add((string?)args![0]);
                return Task.FromResult<RecycleBinSummaryDto?>(new() { CanManage = false });
            });
        }));
        Services.GetRequiredService<NavigationManager>().NavigateTo(route);
        return requests;
    }

    [Theory]
    [InlineData("/recycle-bin")]
    [InlineData("/recycle-bin?type=Movies")]
    public void RecycleBin_KidsGoHomeBeforeAnySummaryRequest(string route)
    {
        var requests = SetUpBin(() => Task.FromResult(new List<ProfileViewModel> { BinViewer("RestrictedProfile") }), route);
        var cut = Render<RecycleBinPage>();
        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Empty(cut.FindAll(".recycle-bin-page"));
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecycleBin_WhileCheckingAndWhenAuthorityCannotBeEstablished_DrawsNothing(bool fail)
    {
        var pending = new TaskCompletionSource<List<ProfileViewModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = SetUpBin(() => pending.Task, "/recycle-bin");
        var cut = Render<RecycleBinPage>();
        Assert.Empty(cut.FindAll(".recycle-bin-page"));
        Assert.Empty(requests);

        if (fail)
        {
            pending.SetException(new HttpRequestException("Unavailable"));
        }
        else
        {
            pending.SetResult([]);
        }
        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Empty(cut.FindAll(".recycle-bin-page"));
        Assert.Empty(requests);
    }

    [Fact]
    public async Task RecycleBin_SwitchToKidsHidesTheAdultSummaryEvenIfTheProfileListIsStale()
    {
        var childId = Guid.NewGuid();
        var requests = SetUpBin(() => Task.FromResult(new List<ProfileViewModel>
        {
            BinViewer("Profile"), BinViewer("Profile") with { Id = childId }
        }), "/recycle-bin");
        var cut = Render<RecycleBinPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".recycle-bin")));
        var session = Services.GetRequiredService<DashboardSessionAccessor>();
        var adult = session.Authority!;
        var child = adult.ProfileGrants.Single() with { ProfileId = childId, AdminEnabled = false, IsRestricted = true };
        var switched = adult with
        {
            ActiveProfileId = childId,
            EffectiveAdministrator = false,
            ProfileGrants = [.. adult.ProfileGrants, child]
        };
        await cut.InvokeAsync(() => session.Set(session.SessionToken, session.AccountId, childId, session.SessionId, switched));
        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Empty(cut.FindAll(".recycle-bin-page"));
        Assert.Single(requests);
    }

    [Fact]
    public async Task RecycleBin_AdultKeepsTheFilter_ThenLosingTheActiveGrantHidesTheBin()
    {
        var requests = SetUpBin(() => Task.FromResult(new List<ProfileViewModel> { BinViewer("Profile") }),
            "/recycle-bin?type=Movies");
        var cut = Render<RecycleBinPage>();
        cut.WaitForAssertion(() => Assert.Equal("Movies", Assert.Single(requests)));
        Assert.Single(cut.FindAll(".recycle-bin"));
        var session = Services.GetRequiredService<DashboardSessionAccessor>();
        await cut.InvokeAsync(() => session.Set(session.SessionToken, session.AccountId, Guid.NewGuid(), session.SessionId, session.Authority));
        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Empty(cut.FindAll(".recycle-bin"));
        Assert.Single(requests);
    }
}
