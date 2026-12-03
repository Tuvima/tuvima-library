using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>"Run now" never outlives switching Mobile versions off (spec mobile-versions-of-films D2, D19).</summary>
public sealed class MobileVersionRunNowSettingsTests : IDisposable
{
    private readonly ExtrasWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task SavingTheSettingsWithMobileVersionsOff_EndsARunNowThatIsStillGoing()
    {
        var service = _world.Status();
        _world.Activity.SetRunNow(true);
        var page = await service.GetSettingsAsync(CancellationToken.None);
        page.Enabled = false;

        var saved = await service.SaveSettingsAsync(page, CancellationToken.None);

        Assert.True(saved.IsSuccess);
        Assert.False(_world.Activity.RunNowActive);
    }

    [Fact]
    public async Task SavingTheSettingsWithMobileVersionsOn_LeavesARunNowAlone()
    {
        var service = _world.Status();
        _world.Activity.SetRunNow(true);
        var page = await service.GetSettingsAsync(CancellationToken.None);
        page.Enabled = true;

        await service.SaveSettingsAsync(page, CancellationToken.None);

        Assert.True(_world.Activity.RunNowActive);
    }

    [Fact]
    public async Task RunNow_IsRefused_WhileMobileVersionsIsOff()
    {
        var service = _world.Status();
        var page = await service.GetSettingsAsync(CancellationToken.None);
        page.Enabled = false;
        await service.SaveSettingsAsync(page, CancellationToken.None);

        var result = await service.RunNowAsync(CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.False(_world.Activity.RunNowActive);
    }
}
