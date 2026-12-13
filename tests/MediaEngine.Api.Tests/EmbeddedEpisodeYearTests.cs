using MediaEngine.Api.DevSupport;
using MediaEngine.Processors;
using MediaEngine.Processors.Processors;

namespace MediaEngine.Api.Tests;

public sealed class EmbeddedEpisodeYearTests
{
    [Theory]
    [InlineData("Orbit", 1, false, true)]
    [InlineData("Orbit", 2, false, false)]
    [InlineData("Another show", 1, false, false)]
    [InlineData("Orbit", 1, true, false)]
    public async Task OnlyTheSameShowsFirstEpisodeSuppliesAPilotHint(string name, int episode, bool truncated, bool expected)
    {
        var directory = Directory.CreateTempSubdirectory("pilot-year-");
        try
        {
            var file = Path.Combine(directory.FullName, $"Orbit S01E{episode:D2}.mp4");
            var data = Mp4Builder.Create("Orbit", year: 2024, showName: name, seasonNumber: 1, episodeNumber: episode);
            await File.WriteAllBytesAsync(file, truncated ? data[..^20] : data);
            var result = await new VideoProcessor(new StubVideoMetadataExtractor()).ProcessAsync(file);
            Assert.Equal(expected, result.Claims.Any(c => c.Key == "episode_release_year" && c.Value == "2024"));
            Assert.DoesNotContain(result.Claims, c => c.Key == "show_year");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
