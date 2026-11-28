using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

/// <summary>Writing Library's own NFO files (spec "Write NFO files"): real temp files and a real temp data store.</summary>
public sealed class NfoSidecarWriterTests : IDisposable
{
    private readonly FolderConversionHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Write_SwitchOnManagedFolderMatchedFilm_WritesFileThatItsOwnReaderReadsBack()
    {
        var path = _harness.Write("Dune (2021).mkv");
        var asset = await MatchedAsync(path, writeNfo: true);

        var result = await Writer().WriteForAssetAsync(asset);

        Assert.Equal(NfoWriteKind.Written, result.Kind);
        var hints = NfoHintReader.Read(path, NfoTitleKind.Film);
        Assert.Equal("438631", hints.BridgeIds[BridgeIdKeys.TmdbId]);
        Assert.True(NfoHintReader.IsWrittenByLibrary(Path.ChangeExtension(path, ".nfo")));
    }

    [Fact]
    public async Task Write_SwitchOff_WritesNothing()
    {
        var path = _harness.Write("Dune (2021).mkv");
        var asset = await MatchedAsync(path, writeNfo: false);

        var result = await Writer().WriteForAssetAsync(asset);

        Assert.Equal(NfoWriteKind.NotApplicable, result.Kind);
        Assert.False(File.Exists(Path.ChangeExtension(path, ".nfo")));
    }

    [Fact]
    public async Task Write_ReadOnlyFolder_WritesNothing()
    {
        var path = _harness.Write("Dune (2021).mkv");
        var asset = await MatchedAsync(path, writeNfo: true, managed: false);

        var result = await Writer().WriteForAssetAsync(asset);

        Assert.Equal(NfoWriteKind.NotApplicable, result.Kind);
        Assert.False(File.Exists(Path.ChangeExtension(path, ".nfo")));
    }

    [Fact]
    public async Task Write_AnotherAppsNfoIsThere_LeavesItUntouched()
    {
        var path = _harness.Write("Dune (2021).mkv");
        var nfo = Path.ChangeExtension(path, ".nfo");
        File.WriteAllText(nfo, "<movie><title>Kodi wrote this</title></movie>");
        var asset = await MatchedAsync(path, writeNfo: true);

        var result = await Writer().WriteForAssetAsync(asset);

        Assert.Equal(NfoWriteKind.LeftAlone, result.Kind);
        Assert.Equal("<movie><title>Kodi wrote this</title></movie>", File.ReadAllText(nfo));
    }

    [Fact]
    public async Task Write_OwnFileAlreadyThere_UpdatesItThenReportsUnchanged()
    {
        var path = _harness.Write("Dune (2021).mkv");
        var asset = await MatchedAsync(path, writeNfo: true);
        await Writer().WriteForAssetAsync(asset);
        await _harness.Canonicals.UpsertBatchAsync([new CanonicalValue { EntityId = asset, Key = "description", Value = "New plot", LastScoredAt = DateTimeOffset.UtcNow }]);

        var updated = await Writer().WriteForAssetAsync(asset);
        var again = await Writer().WriteForAssetAsync(asset);

        Assert.Equal(NfoWriteKind.Updated, updated.Kind);
        Assert.Contains("New plot", File.ReadAllText(Path.ChangeExtension(path, ".nfo")));
        Assert.Equal(NfoWriteKind.Unchanged, again.Kind);
    }

    [Fact]
    public async Task Write_TitleNotMatched_WritesNothing()
    {
        var path = _harness.Write("Dune (2021).mkv");
        var asset = await _harness.RegisterAsync(path, "Dune", "2021");
        SetWriteNfo(true);

        var result = await Writer().WriteForAssetAsync(asset);

        Assert.Equal(NfoWriteKind.NotApplicable, result.Kind);
    }

    [Theory]
    [InlineData("/lib/Show/Season 1", "/lib/Show")]
    [InlineData("/lib/Show", "/lib/Show")]
    [InlineData("/lib/Show/Specials", "/lib/Show")]
    public void ShowFolder_PicksTheFolderAboveASeasonFolder(string episodeFolder, string expected) =>
        Assert.Equal(expected.Replace('/', Path.DirectorySeparatorChar), NfoSidecarWriter.ShowFolder(episodeFolder.Replace('/', Path.DirectorySeparatorChar)));

    private async Task<Guid> MatchedAsync(string path, bool writeNfo, bool managed = true)
    {
        _harness.SetManaged(managed);
        SetWriteNfo(writeNfo);
        var asset = await _harness.RegisterAsync(path, "Dune", "2021");
        await _harness.Canonicals.UpsertBatchAsync(
        [
            new CanonicalValue { EntityId = asset, Key = BridgeIdKeys.TmdbId, Value = "438631", LastScoredAt = DateTimeOffset.UtcNow },
            new CanonicalValue { EntityId = asset, Key = BridgeIdKeys.ImdbId, Value = "tt1160419", LastScoredAt = DateTimeOffset.UtcNow },
        ]);
        return asset;
    }

    private void SetWriteNfo(bool on)
    {
        _harness.Config.Libraries.Libraries[0].OrganizationPolicy.WriteNfo = on;
        _harness.Options.LibraryFolders = _harness.Config.Libraries.Libraries.Select(LibraryFolderEntryFactory.Create).ToList();
    }

    private NfoSidecarWriter Writer() => new(
        _harness.Assets,
        _harness.Canonicals,
        new WorkRepository(_harness.Db.Connection),
        new LibraryFolderResolver(new OptionsMonitorStub<Models.IngestionOptions>(_harness.Options)),
        new SourceMutationPolicyGate(),
        NullLogger<NfoSidecarWriter>.Instance);
}
