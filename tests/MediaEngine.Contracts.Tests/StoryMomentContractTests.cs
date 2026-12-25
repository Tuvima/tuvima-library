using System.Text.Json;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Contracts.Tests;

public sealed class StoryMomentContractTests
{
    [Fact]
    public void ReadDefaultsToNoSearchAndCompanionCanRoundTripAPassage()
    {
        var options = JsonSerializerOptions.Web;
        var read = JsonSerializer.Deserialize<StoryMomentRequest>(
            """{"profileId":"00000000-0000-0000-0000-000000000001","workId":"00000000-0000-0000-0000-000000000002","positionSeconds":24.5}""",
            options)!;
        Assert.False(read.IncludeChoices);
        Assert.False(read.Suggest);
        Assert.Null(read.Search);
        var mark = new StoryMark(Guid.NewGuid(), Guid.NewGuid(), read.WorkId, "Audio", null, read.PositionSeconds);
        var match = new ReadingSyncMatchDto(Guid.NewGuid(), mark.Asset, mark.Work,
            new ReadingSyncAnchorDto(1, 12, 17, 24000, 26000, 6, 234) { IsSentence = true });
        var result = new StoryMoments([new(mark, [], match)], [], match, []);
        var json = JsonSerializer.Serialize(result, options);
        var saved = Assert.Single(JsonSerializer.Deserialize<StoryMoments>(json, options)!.Saved);
        Assert.Equal(mark, saved.Mark);
        Assert.Equal(match, saved.Passage);
        Assert.Empty(saved.Related);
    }
}
