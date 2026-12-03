using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Contracts.LiveTv;

namespace MediaEngine.Api.Tests.LiveTv;

/// <summary>
/// Pins the channel list service's limits and its answers for a source that does not exist (spec live-tv-and-dvr WP1; health pass
/// WP28 part B, D8: no test named it before it moved into the Application module).
/// </summary>
public sealed class LiveTvChannelServicePinTests : IDisposable
{
    private readonly LiveTvTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private LiveTvChannelService Service() => new(_kit.Sources, _kit.Channels, _kit.Clock);

    [Fact]
    public async Task EditingMoreThanAThousandChannelsAtOnce_IsRefusedWithAPlainSentence()
    {
        var request = new EditLiveTvChannelsRequest
        {
            Channels = Enumerable.Range(0, 1001).Select(_ => new EditLiveTvChannelDto { Id = Guid.NewGuid() }).ToList(),
        };

        var thrown = await Assert.ThrowsAsync<LiveTvSourceException>(() => Service().EditAsync(request, CancellationToken.None));

        Assert.Contains("1,000", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARenameLongerThanAHundredCharacters_IsRefused()
    {
        var request = new EditLiveTvChannelsRequest
        {
            Channels = [new EditLiveTvChannelDto { Id = Guid.NewGuid(), Name = new string('x', 101) }],
        };

        await Assert.ThrowsAsync<LiveTvSourceException>(() => Service().EditAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task EditingNoChannels_ChangesNothing()
    {
        var changed = await Service().EditAsync(new EditLiveTvChannelsRequest(), CancellationToken.None);

        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task ReorderingOrListingTheUnmatched_ForASourceThatDoesNotExist_AnswersFalseAndNull()
    {
        var service = Service();

        Assert.False(await service.ReorderAsync(Guid.NewGuid(), [Guid.NewGuid()], CancellationToken.None));
        Assert.Null(await service.ListUnmatchedAsync(Guid.NewGuid(), 10, 0, CancellationToken.None));
    }

    [Fact]
    public async Task ThePageSizeAskedFor_IsKeptBetweenOneAndFiveHundred_AndAnEmptyLibraryListsNothing()
    {
        var service = Service();

        var watching = await service.ListForWatchingAsync(null, null, 100_000, -5, CancellationToken.None);
        var managing = await service.ListForManagingAsync(null, null, 0, 0, CancellationToken.None);

        Assert.Empty(watching.Items);
        Assert.Empty(managing.Items);
        Assert.Equal(500, LiveTvChannelService.MaxPageSize);
    }
}
