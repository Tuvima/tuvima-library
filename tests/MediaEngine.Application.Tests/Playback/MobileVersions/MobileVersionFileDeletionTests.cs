using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// Remove and Cancel delete the copy's files (spec mobile-versions-of-films D15, D16), and only ever a file that is exactly the copy Library made
/// beside its film, in a folder that is still Managed. An original is never deleted.
/// </summary>
public sealed class MobileVersionFileDeletionTests : IDisposable
{
    private const long Megabyte = 1024L * 1024;

    private readonly ExtrasWorld _world = new();

    public void Dispose() => _world.Dispose();

    // A film with its real file, and a ready High copy of it with a subtitle file beside it.
    private async Task<(Guid WorkId, Guid AssetId, string Film, string Copy, string Subtitle)> ReadyHighAsync(bool managed = true, string? copyName = null, string? recordedPath = null)
    {
        var film = _world.SeedFilm("Dune", managed, createFile: true);
        var folder = Path.GetDirectoryName(film.Path)!;
        var copy = Path.Combine(folder, copyName ?? "Dune (2020) - High.mp4");
        var subtitle = Path.Combine(folder, "Dune (2020) - High.en.vtt");
        File.WriteAllText(copy, "copy");
        File.WriteAllText(subtitle, "WEBVTT");
        var row = ExtrasWorld.Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with
        {
            Path = recordedPath ?? copy,
            SizeBytes = 450 * Megabyte,
        };
        await _world.Versions.UpsertAsync(row);
        return (film.WorkId, film.AssetId, film.Path, copy, subtitle);
    }

    private Task<MobileVersionResult<FilmVersionsDto>> RemoveAsync(Guid workId) =>
        _world.Status().RemoveAsync(workId, new RemoveFilmVersionRequest { Label = "high" }, CancellationToken.None);

    [Fact]
    public async Task Remove_DeletesTheCopyAndItsSubtitleFiles_KeepsTheOriginal_AndFreesTheSpaceInTheStorageCount()
    {
        var made = await ReadyHighAsync();
        var reader = new MobileVersionCleanupReader(_world.Versions, _world.Configuration);
        Assert.Equal(450 * Megabyte, (await reader.ReadUsageAsync(CancellationToken.None)).UsedBytes);

        var result = await RemoveAsync(made.WorkId);

        Assert.True(result.IsSuccess);
        Assert.False(File.Exists(made.Copy));
        Assert.False(File.Exists(made.Subtitle));
        Assert.True(File.Exists(made.Film));
        var row = (await _world.Versions.GetAsync(made.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Removed, true, null, 0L), (row.State, row.RemovedOnPurpose, row.Path, row.SizeBytes));
        Assert.Equal(0, (await reader.ReadUsageAsync(CancellationToken.None)).UsedBytes);
    }

    [Fact]
    public async Task Remove_LeavesAFileThatIsNotNamedLikeTheCopyLibraryMade_ButTheVersionIsStillRemoved()
    {
        var other = Path.Combine(_world.Root, "films", "My own rip of Dune.mp4");
        var made = await ReadyHighAsync(recordedPath: other);
        File.WriteAllText(other, "a person's own file");

        var result = await RemoveAsync(made.WorkId);

        Assert.True(result.IsSuccess);
        Assert.True(File.Exists(other));
        Assert.Equal(MediaVersionStates.Removed, (await _world.Versions.GetAsync(made.AssetId, MediaVersionLabels.High))!.State);
    }

    [Fact]
    public async Task Remove_NeverDeletesAnOriginalFilm_EvenWhenTheVersionPointsAtIt()
    {
        var film = _world.SeedFilm("Heat", createFile: true);
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with { Path = film.Path, SizeBytes = 5 });

        await RemoveAsync(film.WorkId);

        Assert.True(File.Exists(film.Path));
    }

    [Fact]
    public async Task Remove_NeverDeletesAVersionNamedFileThatIsNotAnMp4()
    {
        var mkv = Path.Combine(_world.Root, "films", "Dune (2020) - High.mkv");
        var made = await ReadyHighAsync(recordedPath: mkv);
        File.WriteAllText(mkv, "a person's own file");

        await RemoveAsync(made.WorkId);

        Assert.True(File.Exists(mkv));
    }

    [Fact]
    public async Task Remove_InAReadOnlyFolder_DeletesNothing()
    {
        var made = await ReadyHighAsync(managed: false);

        var result = await RemoveAsync(made.WorkId);

        Assert.True(result.IsSuccess);
        Assert.True(File.Exists(made.Copy));
        Assert.True(File.Exists(made.Subtitle));
        Assert.True(File.Exists(made.Film));
    }

    [Fact]
    public async Task Remove_StopsACopyThatIsBeingMade_BeforeDeletingItsFiles()
    {
        var made = await ReadyHighAsync();
        await _world.Versions.SetStateAsync(made.AssetId, MediaVersionLabels.High, MediaVersionStates.Preparing, 40, null);
        var jobs = new SpyJobControl();

        await _world.Status(jobs).RemoveAsync(made.WorkId, new RemoveFilmVersionRequest { Label = "high" }, CancellationToken.None);

        Assert.Equal([(made.AssetId, MediaVersionLabels.High)], jobs.Cancelled);
        Assert.False(File.Exists(made.Copy));
    }

    [Fact]
    public async Task Cancel_DeletesTheHalfWrittenCopyBesideTheFilm_ButNotAFileItDoesNotOwn()
    {
        var film = _world.SeedFilm("Dune", createFile: true);
        var folder = Path.GetDirectoryName(film.Path)!;
        var partial = Path.Combine(folder, "Dune (2020) - Mobile.mp4.partial");
        var persons = Path.Combine(folder, "Dune (2020) - Mobile.mkv");
        File.WriteAllText(partial, "half");
        File.WriteAllText(persons, "a person's own file");
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Preparing) with { Path = null });

        var result = await _world.Status().CancelAsync(film.WorkId, new CancelFilmVersionRequest { Label = "mobile" }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(File.Exists(partial));
        Assert.True(File.Exists(persons));
        Assert.True(File.Exists(film.Path));
        Assert.Equal(MediaVersionStates.Removed, (await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile))!.State);
    }

    [Theory]
    [InlineData("Dune (2020).mkv", "Dune (2020) - High.mp4", VersionLabel.High, true)]
    [InlineData("Dune (2020).mkv", "dune (2020) - high.MP4", VersionLabel.High, true)]
    [InlineData("Dune (2020).mkv", "Dune (2020) - Mobile.mp4", VersionLabel.Mobile, true)]
    [InlineData("Dune (2020).mkv", "Dune (2020) - Mobile.mp4", VersionLabel.High, false)]
    [InlineData("Dune (2020).mkv", "Dune (2020) - High.mkv", VersionLabel.High, false)]
    [InlineData("Dune (2020).mkv", "Dune (2020).mkv", VersionLabel.High, false)]
    [InlineData("Dune (2020).mkv", "Dune (2021) - High.mp4", VersionLabel.High, false)]
    [InlineData("Dune (2020).mkv", "Other/Dune (2020) - High.mp4", VersionLabel.High, false)]
    public void ACopyIsLibrarysOwn_OnlyWhenItIsNamedExactlyForItsFilmAndSitsBesideIt(string film, string copy, VersionLabel label, bool expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "films");

        Assert.Equal(expected, MobileVersionFileRemover.IsLibraryCopy(Path.Combine(root, film), Path.Combine(root, copy), label));
    }
}
