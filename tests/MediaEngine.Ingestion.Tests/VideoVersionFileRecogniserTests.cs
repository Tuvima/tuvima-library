using System.Reflection;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Extras;
using MediaEngine.Ingestion.Pipeline;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Ingestion.Videos;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

public sealed class VideoVersionFileRecogniserTests : IDisposable
{
    private static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".mpeg", ".mpg", ".m2ts",
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_versions_{Guid.NewGuid():N}");

    public VideoVersionFileRecogniserTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Touch(string relative)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[4]);
        return path;
    }

    /// <summary>What a scan of the folder leaves for identification: every file the scan filter does not ignore.</summary>
    private (IReadOnlyList<string> Candidates, SpyObserver Observer) Scan(string folder)
    {
        var observer = new SpyObserver();
        var filter = new IngestionScanFilter(
            new ExcludesNothing(),
            new HoldsNothing(),
            new ImportFolderService(new StubConfigurationLoader(), NullLogger<ImportFolderService>.Instance),
            NullLogger<IngestionEngine>.Instance,
            observer);
        var ignore = typeof(IngestionScanFilter).GetMethod("ShouldIgnoreScanFile", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var candidates = Directory.EnumerateFiles(Path.Combine(_root, folder), "*.*", SearchOption.AllDirectories)
            .Where(file => !(bool)ignore.Invoke(filter, [file])!)
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal)
            .ToList();
        return (candidates, observer);
    }

    [Fact]
    public void AFilmBesideItsMobileCopy_YieldsOneFilmCandidate_AndTheCopyIsHandedToTheObserver()
    {
        var film = Touch("Dune (2021)/Dune (2021).mkv");
        var copy = Touch("Dune (2021)/Dune (2021) - Mobile.mp4");

        var (candidates, observer) = Scan("Dune (2021)");

        Assert.Equal(["Dune (2021).mkv"], candidates);
        var seen = Assert.Single(observer.Seen);
        Assert.Equal(copy, seen.Path);
        Assert.Equal(film, seen.BaseFilePath);
        Assert.Equal("Mobile", seen.Label);
    }

    [Fact]
    public void AFilmBesideItsMobileAndHighCopies_YieldsOneFilmCandidate()
    {
        Touch("Dune (2021)/Dune (2021).mkv");
        Touch("Dune (2021)/Dune (2021) - Mobile.mp4");
        Touch("Dune (2021)/Dune (2021) - High.mp4");

        var (candidates, observer) = Scan("Dune (2021)");

        Assert.Equal(["Dune (2021).mkv"], candidates);
        Assert.Equal(["High", "Mobile"], observer.Seen.Select(seen => seen.Label).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Dune (2021) - mobile.mp4", "Mobile")]
    [InlineData("Dune (2021) - HIGH.mkv", "High")]
    [InlineData("DUNE (2021) - Mobile.M4V", "Mobile")]
    [InlineData("Dune (2021) - High.webm", "High")]
    public void TheLabelsAreFixedWords_InAnyLetterCase_WithAnyVideoExtension(string copyName, string label)
    {
        Touch("Films/Dune (2021).mkv");
        var copy = Touch("Films/" + copyName);

        Assert.True(VideoVersionFileRecogniser.TryRecognise(copy, out var version));
        Assert.Equal(label, version.Label);
    }

    [Fact]
    public void AFilmWhoseTitleEndsInMobile_WithNoFilmBesideIt_IsStillAnOrdinaryFilm()
    {
        Touch("Films/Mission - Mobile.mkv");

        var (candidates, observer) = Scan("Films");

        Assert.Equal(["Mission - Mobile.mkv"], candidates);
        Assert.Empty(observer.Seen);
    }

    [Fact]
    public void ACopyNameBesideOnlyAPicture_OrAFilmInAnotherFolder_IsNotRecognised()
    {
        Touch("Films/Dune (2021).jpg");
        var copy = Touch("Films/Dune (2021) - Mobile.mp4");
        Touch("Elsewhere/Dune (2021).mkv");

        Assert.False(VideoVersionFileRecogniser.TryRecognise(copy, out _));
    }

    [Fact]
    public void ADeletedCopy_IsStillRecognisedByItsName_WhileTheFilmIsThere()
    {
        var film = Touch("Films/Dune (2021).mkv");
        var gone = Path.Combine(_root, "Films", "Dune (2021) - Mobile.mp4");

        Assert.True(VideoVersionFileRecogniser.TryRecognise(gone, out var version));
        Assert.Equal(film, version.BaseFilePath);
    }

    [Fact]
    public void TwoFilmsAndAnUnrelatedFile_StayTwoCandidates()
    {
        Touch("Films/Dune (2021).mkv");
        Touch("Films/Dune (2021) - Mobile.mp4");
        Touch("Films/Arrival (2016).mkv");

        var (candidates, _) = Scan("Films");

        Assert.Equal(["Arrival (2016).mkv", "Dune (2021).mkv"], candidates);
    }

    [Fact]
    public void ExtrasPatterns_StillWork_BesideAMobileCopy()
    {
        Touch("Dune (2021)/Dune (2021).mkv");
        Touch("Dune (2021)/Dune (2021) - Mobile.mp4");
        Touch("Dune (2021)/Dune (2021)-trailer.mkv");
        Touch("Dune (2021)/Featurettes/Making of.mkv");

        var (candidates, _) = Scan("Dune (2021)");
        var extras = ExtrasRule.ScanItemFolder(
                new ExtrasLibraryContext("movies", [MediaType.Movies], _root, VideoExtensions),
                Path.Combine(_root, "Dune (2021)"))
            .Select(extra => Path.GetRelativePath(_root, extra.FilePath).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Contains("Dune (2021)/Dune (2021)-trailer.mkv", extras);
        Assert.Contains("Dune (2021)/Featurettes/Making of.mkv", extras);
        Assert.DoesNotContain("Dune (2021)/Dune (2021) - Mobile.mp4", extras);
        Assert.DoesNotContain("Dune (2021) - Mobile.mp4", candidates);
    }

    private sealed class SpyObserver : IVideoVersionFileObserver
    {
        public List<VideoVersionFile> Seen { get; } = [];

        public void VideoVersionFileSeen(VideoVersionFile version) => Seen.Add(version);
    }

    private sealed class ExcludesNothing : IExcludedSourceFileFilter
    {
        public Task<bool> ShouldSkipAsync(string fullPath, CancellationToken ct = default) => Task.FromResult(false);

        public void Invalidate()
        {
        }
    }

    private sealed class HoldsNothing : IIdentificationSourceGate
    {
        public bool IsHeld(string fullPath) => false;
    }
}
