using MediaEngine.Api.DevSupport;

namespace MediaEngine.Api.Tests;

public sealed class BaselineReportTests
{
    [Fact]
    public void PreviewChangesAreConfinedToGeneratedRunsAndReportIncludesRetryBacklog()
    {
        var run = Directory.CreateTempSubdirectory("baseline-preview-");
        try
        {
            var config = run.CreateSubdirectory("config").FullName;
            var path = Path.Combine(config, "transcoding.json");
            File.WriteAllText(path, """{"scrub_previews":{"enabled":true,"rows":4}}""");
            Assert.Throws<InvalidOperationException>(() => BaselinePrepare.ConfigureGeneratedMedia(config));
            File.WriteAllText(Path.Combine(run.FullName, BaselinePrepare.RunMarkerFile), "test");
            BaselinePrepare.ConfigureGeneratedMedia(config);
            var preview = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["scrub_previews"]!;
            Assert.False(preview["enabled"]!.GetValue<bool>());
            Assert.Equal(4, preview["rows"]!.GetValue<int>());
            var report = BaselineReport.Render(new(), 2, false, true,
                [new("enrichment.people", "retry_waiting", "TemporaryFailure", 2, "2026-12-12T23:30:00Z")], true);
            Assert.Contains("Outstanding work (2)", report);
            Assert.Contains("TemporaryFailure", report);
            Assert.Contains("2026-12-12T23:30:00Z", report);
            Assert.Contains("no frames", report);
        }
        finally { run.Delete(true); }
    }

    [Fact]
    public void RecordingCoverageDoesNotCreateAnExtraJob()
    {
        var record = new BaselineRecord();
        record.Items.Add(new() { Path = "part2.mp3", MediaType = "Audiobooks", Identity = new() { RecordingQid = "Q123", WikidataQid = "Q123" } });
        Assert.Contains("| Audiobooks | 0 | 1 |", BaselineReport.Render(record, 0, false, true));
    }

    [Fact]
    public void PicturesAndPortraitsCountFilesOncePerPurpose()
    {
        var record = new BaselineRecord();
        var item = new BaselineItem { Path = "episode.mp4", MediaType = "TV" };
        item.People.Add(new() { HasPortrait = true });
        item.People.Add(new() { HasPortrait = true, Qid = "Q10" });
        item.Artwork["work/Primary"] = new() { ContentHash = "abc" };
        item.Artwork["parent/Primary"] = new() { ContentHash = "def" };
        item.Values["work"] = new() { Scalars = { ["episode_still"] = new() { Value = "image" } } };
        record.Items.Add(item);
        Assert.Contains("| TV | 0 | 0 | 1 | 0 | 0 | 1 | 1 | 1 |", BaselineReport.Render(record, 0, false, true));
    }

    [Fact]
    public void IncompleteRunShowsOnlyActualReadyTimesAndEscapesCatalogueText()
    {
        var record = new BaselineRecord();
        record.Items.Add(new() { Path = "books/one.epub", MediaType = "Books", Identity = new() { Title = "<tag>|[unsafe](target)" } });
        record.Items.Add(new() { Path = "books/two.epub", MediaType = "Books" });
        record.Timings.StartToReady["books/one.epub"] = 1.47;
        var report = BaselineReport.Render(record, 3, replay: true, unchanged: false);
        Assert.Contains("Recorded answers", report);
        Assert.Contains("exit 3", report);
        Assert.Contains("1.5", report);
        Assert.Contains("books/two.epub | — | — | — | —", report);
        Assert.DoesNotContain("<tag>", report);
        Assert.DoesNotContain("[unsafe]", report);
        Assert.Contains("&#124;", report);
    }
}
