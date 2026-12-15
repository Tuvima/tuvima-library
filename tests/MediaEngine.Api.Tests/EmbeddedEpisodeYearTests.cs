using MediaEngine.Api.DevSupport;
using MediaEngine.Processors;
using MediaEngine.Processors.Processors;

namespace MediaEngine.Api.Tests;

public sealed class EmbeddedEpisodeYearTests
{
    [Fact]
    public async Task FoundationKeepsItsYearlessPathAndOnlySuppliesAFirstSeasonHint()
    {
        var root = Directory.CreateTempSubdirectory("tv-samples-");
        try
        {
            var samples = await LocalTestLibrary.GenerateAsync(root.FullName, "all");
            var file = Path.Combine(samples, "tv", "Foundation", "Season 01", "Foundation - S01E03 - The Mathematician's Ghost.mp4");
            var processor = new VideoProcessor(new StubVideoMetadataExtractor());
            var result = await processor.ProcessAsync(file);
            Assert.Contains(result.Claims, c => c.Key == "episode_release_year" && c.Value == "2021");
            Assert.DoesNotContain(result.Claims, c => c.Key is "show_year" or "year");
            var later = Path.Combine(root.FullName, "Orbit S02E03.mp4");
            await File.WriteAllBytesAsync(later, Mp4Builder.Create("Orbit", year: 2025, showName: "Orbit", seasonNumber: 2, episodeNumber: 3));
            Assert.DoesNotContain((await processor.ProcessAsync(later)).Claims, c => c.Key == "episode_release_year");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Orbit", 1, false, true)]
    [InlineData("Orbit", 2, false, true)]
    [InlineData("Another show", 1, false, false)]
    [InlineData("Orbit", 1, true, false)]
    public async Task FirstSeasonReleaseIsOnlyAHintForTheSameShow(string name, int episode, bool truncated, bool expected)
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
