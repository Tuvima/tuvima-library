using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Api.Tests;

/// <summary>
/// A track title can be set only on a file that belongs to the audiobook the person is editing. A real temp data store, with an
/// audiobook, a film and the files of each.
/// </summary>
public sealed class AudiobookChapterNamingServiceTests : IDisposable
{
    private readonly EditorHeaderTestWorld _world = new("Books");

    private MediaEngine.Application.Playback.AudiobookChapterNamingService Service() =>
        new(_world.Database, new AudiobookChapterTitleOverrideRepository(_world.Database));

    [Fact]
    public async Task AFileOfTheAudiobook_TakesATrackTitle_AndIsListedWithIt()
    {
        var book = _world.Work("Audiobooks", "standalone", "The Book");
        var asset = _world.File(book, "The Book.m4b");

        var saved = await Service().UpsertOverrideAsync(
            book, new UpsertAudiobookChapterTitleOverrideRequestDto { AssetId = asset, ChapterIndex = 2, Title = "Chapter Two" });

        Assert.Equal("Chapter Two", saved.Title);
        var listed = await Service().GetOverridesAsync(book, asset);
        Assert.Equal("Chapter Two", Assert.Single(listed).Title);
    }

    [Fact]
    public async Task AFileOfAnotherWork_IsRefused_AsNotFoundForThisAudiobook()
    {
        var book = _world.Work("Audiobooks", "standalone", "The Book");
        var other = _world.Work("Audiobooks", "standalone", "Another Book");
        var otherAsset = _world.File(other, "Another Book.m4b");

        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service().UpsertOverrideAsync(
            book, new UpsertAudiobookChapterTitleOverrideRequestDto { AssetId = otherAsset, ChapterIndex = 0, Title = "Nope" }));
    }

    [Fact]
    public async Task AFilmsFile_IsRefused_BecauseOnlyAudiobooksTakeTrackTitles()
    {
        var film = _world.Work("Movies", "standalone", "The Film");
        var asset = _world.File(film, "The Film.mkv");

        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service().UpsertOverrideAsync(
            film, new UpsertAudiobookChapterTitleOverrideRequestDto { AssetId = asset, ChapterIndex = 0, Title = "Nope" }));
    }

    public void Dispose() => _world.Dispose();
}
