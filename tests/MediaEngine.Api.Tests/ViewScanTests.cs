using Dapper;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Contracts.LocalAssets;
using static MediaEngine.Application.LocalAssets.ViewLibraryService;

namespace MediaEngine.Api.Tests;

public sealed class ViewScanTests
{
    [Fact]
    public void PhoneCompanion_PreservesExistingRawPairAndIgnoresOrphans()
    {
        using var fixture = new ViewLibraryServiceTests.ViewFixture();
        foreach (var name in new[] { "shot.jpg", "shot.dng", "shot.jpg.tvpart-0123456789abcdef.xmp", "other.jpg.tvpart-0123456789abcdef.mov" })
        {
            fixture.WritePersonal(name, [1]);
        }
        var candidates = Directory.GetFiles(fixture.PersonalRoot)
            .Select(TryCreateCandidate).OfType<FileCandidate>().ToList();
        var group = Assert.Single(BuildGroups(candidates));
        Assert.Equal("shot.jpg", Path.GetFileName(group.Primary.Path));
        Assert.Equal(3, group.Files.Count);
    }

    [Fact]
    public void SpilledRuns_PreserveCompoundKeysAndMembersAcrossDirectoryAndRunBoundaries()
    {
        using var fixture = new ViewLibraryServiceTests.ViewFixture();
        var root = fixture.PersonalRoot;
        var nested = Directory.CreateDirectory(Path.Combine(root, "album")).FullName;
        var alternate = Directory.CreateDirectory(Path.Combine(root, "ALBUM")).FullName;
        foreach (var name in new[] { "album.jpg", "album.jpg.mov", "album-1.jpg", "Album0.jpg", "unused.xmp", "ignored.bin" })
        {
            fixture.WritePersonal(name, [1]);
        }
        for (var i = 0; i < 90; i++)
        {
            File.WriteAllBytes(Path.Combine(nested, $"shot{i}.jpg"), [1]);
        }
        File.WriteAllBytes(Path.Combine(alternate, "SHOT0.mov"), [2]);
        File.WriteAllBytes(Path.Combine(alternate, "Shot8.dng"), [3]);
        File.WriteAllBytes(Path.Combine(nested, "shot8.xmp"), [4]);

        var candidates = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(TryCreateCandidate).OfType<FileCandidate>().ToList();
        var expected = BuildGroups(candidates);
        var walk = new ViewScanWalk(true, exception => throw exception, runSize: 2);
        var actual = walk.Read(root, default).ToList();
        Assert.Equal(expected.Select(Signature), actual.Select(Signature));
        Assert.Equal(candidates.Count, walk.FilesSeen);
        Assert.Equal(0, walk.IncompleteDirectories);
        Assert.Equal(4, new ViewScanWalk(false, exception => throw exception).Read(root, default).Count());

        static string Signature(AssetGroup group) =>
            group.Primary.Path + "|" + string.Join("|", group.Files.Select(member => $"{member.Role}:{member.Candidate.Path}"));
    }

    [Fact]
    public void InterruptedDirectory_DiscardsItsPartialGroupsAndContinuesWithReadableSiblings()
    {
        using var fixture = new ViewLibraryServiceTests.ViewFixture();
        var root = fixture.PersonalRoot;
        var denied = Directory.CreateDirectory(Path.Combine(root, "denied")).FullName;
        var healthy = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var failures = new List<Exception>();
        var walk = new ViewScanWalk(true, failures.Add, 1, Enumerate);
        Assert.Equal(Path.Combine(healthy, "photo.jpg"), Assert.Single(walk.Read(root, default)).Primary.Path);
        Assert.IsType<UnauthorizedAccessException>(Assert.Single(failures));
        Assert.Equal(1, walk.IncompleteDirectories);
        Assert.Equal(1, walk.FilesSeen);

        IEnumerable<(string, FileAttributes)> Enumerate(string path)
        {
            if (path == root)
            {
                yield return (denied, FileAttributes.Directory);
                yield return (healthy, FileAttributes.Directory);
                yield return (Path.Combine(root, "link.jpg"), FileAttributes.ReparsePoint);
                yield return (Path.Combine(root, ".tuvima-write-temp.jpg"), FileAttributes.Normal);
                yield break;
            }
            yield return (Path.Combine(path, "photo.jpg"), FileAttributes.Normal);
            if (path == denied)
            {
                yield return (Path.Combine(path, "photo.mov"), FileAttributes.Normal);
                throw new UnauthorizedAccessException();
            }
        }
    }

    [Fact]
    public void CancellationDuringWideDirectoryEnumeration_StopsBeforeIndexingAndAllowsRestart()
    {
        using var fixture = new ViewLibraryServiceTests.ViewFixture();
        using var stop = new CancellationTokenSource();
        var walk = new ViewScanWalk(true, exception => throw exception, 3, Enumerate);
        Assert.Throws<OperationCanceledException>(() => walk.Read(fixture.PersonalRoot, stop.Token).ToList());
        Assert.Equal(0, walk.FilesSeen);
        Assert.Equal(100, walk.Read(fixture.PersonalRoot, default).Count());

        IEnumerable<(string, FileAttributes)> Enumerate(string root)
        {
            for (var index = 0; index < 100; index++)
            {
                if (index == 50)
                {
                    stop.Cancel();
                }
                yield return (Path.Combine(root, $"{index}.jpg"), FileAttributes.Normal);
            }
        }
    }

    [Fact]
    public async Task Rescan_ReusesOnlyCurrentExtractionAndDetectsChangesWithIdenticalSizeAndTimestamp()
    {
        using var fixture = new ViewLibraryServiceTests.ViewFixture();
        var path = fixture.WritePersonal("original.jpg", [1, 2, 3]);
        var timestamp = File.GetLastWriteTimeUtc(path);
        var library = fixture.PersonalLibraryId;
        Assert.Equal(1, (await fixture.Service.ScanAsync(library))!.ItemsAdded);
        using var db = fixture.Database.CreateConnection();
        db.Execute("UPDATE local_file_sources SET indexed_at = '2020-01-01T01:00:00Z';");
        Assert.Equal(0, (await fixture.Service.ScanAsync(library))!.Errors);
        Assert.Equal("2020-01-01T01:00:00Z", db.ExecuteScalar<string>("SELECT indexed_at FROM local_file_sources;"));

        db.Execute("UPDATE local_item_metadata SET range_version = 0;");
        Assert.Equal(0, (await fixture.Service.ScanAsync(library))!.ItemsAdded);
        Assert.Equal(PhotoRangeFacts.DetectorVersion, db.ExecuteScalar<int>("SELECT range_version FROM local_item_metadata;"));
        db.Execute("UPDATE local_item_metadata SET scan_version = 0;");
        Assert.Equal(0, (await fixture.Service.ScanAsync(library))!.ItemsAdded);
        Assert.True(db.ExecuteScalar<int>("SELECT scan_version FROM local_item_metadata;") > 0);

        File.WriteAllBytes(path, [4, 5, 6]);
        File.SetLastWriteTimeUtc(path, timestamp);
        var changed = await fixture.Service.ScanAsync(library);
        Assert.Equal(1, changed!.FilesAdded);
        Assert.Equal(0, changed.ItemsAdded);
        Assert.Equal(await HashAsync(path, default), db.ExecuteScalar<string>(
            "SELECT content_hash FROM local_files f JOIN local_file_sources s ON s.file_id = f.id;"));

        File.Move(path, Path.Combine(fixture.PersonalRoot, "renamed.jpg"));
        var renamed = await fixture.Service.ScanAsync(library);
        Assert.Equal(1, renamed!.SourcesAdded);
        Assert.Equal(0, renamed.ItemsAdded);
        Assert.Equal(1, fixture.ItemCount());
    }
}
