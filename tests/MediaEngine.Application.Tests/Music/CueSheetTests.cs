using MediaEngine.Application.Music;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Services;

namespace MediaEngine.Application.Tests.Music;

/// <summary>CUE sheets for one-file albums (spec music-similar-songs-and-radio D7): the sheet is read, the audio file is never touched.</summary>
public sealed class CueSheetTests
{
    private const string Sheet = """
        REM GENRE Electronic
        REM DATE 2001
        PERFORMER "Daft Punk"
        TITLE "Discovery"
        FILE "discovery.flac" WAVE
          TRACK 01 AUDIO
            TITLE "One More Time"
            PERFORMER "Daft Punk feat. Romanthony"
            INDEX 00 00:00:00
            INDEX 01 00:00:32
          TRACK 02 AUDIO
            TITLE "Aerodynamic"
            INDEX 01 05:20:37
          TRACK 03 AUDIO
            TITLE "Digital Love"
            INDEX 01 08:43:00
        """;

    [Fact]
    public void ASheet_GivesEachTrackItsStartAndEnd_AndTheLastTrackRunsToTheEndOfTheFile()
    {
        var sheet = CueSheetParser.Parse(Sheet)!;

        Assert.Equal("Discovery", sheet.AlbumTitle);
        Assert.Equal("Electronic", sheet.Genre);
        Assert.Equal(2001, sheet.Year);
        Assert.Equal(["discovery.flac"], sheet.Files);
        Assert.Equal(3, sheet.Tracks.Count);
        Assert.Equal(32d / 75d, sheet.Tracks[0].StartSeconds, 3);
        Assert.Equal(5 * 60 + 20 + 37d / 75d, sheet.Tracks[0].EndSeconds!.Value, 3);
        Assert.Equal(sheet.Tracks[1].StartSeconds, sheet.Tracks[0].EndSeconds);
        Assert.Null(sheet.Tracks[2].EndSeconds);
        Assert.Null(sheet.Tracks[2].DurationSeconds);
    }

    [Fact]
    public void ATrackWithNoPerformer_TakesTheAlbumsPerformer_AndOneWithNoTitleGetsANumber()
    {
        var sheet = CueSheetParser.Parse(Sheet + "\n  TRACK 04 AUDIO\n    INDEX 01 10:00:00\n")!;

        Assert.Equal("Daft Punk", sheet.Tracks[1].Performer);
        Assert.Equal("Daft Punk feat. Romanthony", sheet.Tracks[0].Performer);
        Assert.Equal("Track 4", sheet.Tracks[3].Title);
    }

    [Theory]
    [InlineData("00:00:00", 0d)]
    [InlineData("01:00:00", 60d)]
    [InlineData("00:01:37", 1 + 37d / 75d)]
    public void TimesAreMinutesSecondsAndSeventyFifthsOfASecond(string text, double seconds)
    {
        Assert.True(CueSheetParser.TryParseTime(text, out var parsed));
        Assert.Equal(seconds, parsed, 6);
    }

    [Theory]
    [InlineData("1:2")]
    [InlineData("aa:bb:cc")]
    [InlineData("00:60:00")]
    [InlineData("00:00:75")]
    public void ABadTime_IsNotAccepted(string text) => Assert.False(CueSheetParser.TryParseTime(text, out _));

    [Fact]
    public void ASheetWithNoTrackStart_IsNoSheet()
    {
        Assert.Null(CueSheetParser.Parse("TITLE \"Nothing\"\nFILE \"a.flac\" WAVE\n  TRACK 01 AUDIO\n    TITLE \"x\"\n"));
        Assert.Null(CueSheetParser.Parse(string.Empty));
    }

    [Fact]
    public void AnUnquotedFileName_AndWindowsLineEndings_AreRead()
    {
        var sheet = CueSheetParser.Parse("﻿FILE album.flac WAVE\r\n  TRACK 01 AUDIO\r\n    TITLE \"A\"\r\n    INDEX 01 00:00:00\r\n")!;

        Assert.Equal(["album.flac"], sheet.Files);
        Assert.Equal("A", sheet.Tracks.Single().Title);
    }

    [Fact]
    public async Task ASongInAOneFileAlbum_ListsTheTracksOfTheSheetBesideIt_AndTheFileIsNotChanged()
    {
        using var world = new MusicWorld();
        var folder = Path.Combine(world.Root, "music", "Discovery");
        Directory.CreateDirectory(folder);
        var audio = Path.Combine(folder, "discovery.flac");
        await File.WriteAllBytesAsync(audio, [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(folder, "discovery.cue"), Sheet);
        var song = world.AddSong("Discovery (whole album)", path: audio);
        var before = File.GetLastWriteTimeUtc(audio);
        var inspection = await CueSidecar.WithTracksAsync(audio, new MediaProbeResult { Duration = TimeSpan.FromMinutes(12) }, default);
        Assert.Equal(3, inspection.Chapters.Count);
        Assert.Equal(320 + 37d / 75, inspection.Chapters[1].StartSeconds, 10);
        Assert.Equal(inspection.Chapters[1].StartSeconds, inspection.Chapters[0].EndSeconds);
        Assert.Equal(720d, inspection.Chapters[^1].EndSeconds);
        Assert.Same(inspection, await CueSidecar.WithTracksAsync(audio, inspection, default));

        var result = (await new CueSheetService(world.Facts).ReadAsync(song, null, default))!;

        Assert.Equal("Discovery", result.AlbumTitle);
        Assert.Equal(["One More Time", "Aerodynamic", "Digital Love"], result.Tracks.Select(track => track.Title).ToArray());
        Assert.Equal("Daft Punk feat. Romanthony", result.Tracks[0].Artist);
        Assert.Equal(before, File.GetLastWriteTimeUtc(audio));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(audio));
    }

    [Fact]
    public async Task ASheetWithADifferentName_IsFound_WhenItNamesTheAudioFile()
    {
        using var world = new MusicWorld();
        var folder = Path.Combine(world.Root, "music");
        Directory.CreateDirectory(folder);
        var audio = Path.Combine(folder, "disc.wv");
        await File.WriteAllBytesAsync(audio, [0]);
        await File.WriteAllTextAsync(Path.Combine(folder, "other name.cue"), Sheet.Replace("discovery.flac", "disc.wv"));
        await File.WriteAllTextAsync(Path.Combine(folder, "unrelated.cue"), Sheet);
        var song = world.AddSong("Disc", path: audio);

        var result = await new CueSheetService(world.Facts).ReadAsync(song, null, default);

        Assert.Equal(3, result!.Tracks.Count);
    }

    [Fact]
    public async Task NoSheet_AnOrdinaryFormat_OrAHiddenSong_GivesNothing()
    {
        using var world = new MusicWorld();
        var folder = Path.Combine(world.Root, "music");
        Directory.CreateDirectory(folder);
        var flac = Path.Combine(folder, "lonely.flac");
        await File.WriteAllBytesAsync(flac, [0]);
        var mp3 = Path.Combine(folder, "song.mp3");
        await File.WriteAllBytesAsync(mp3, [0]);
        await File.WriteAllTextAsync(Path.Combine(folder, "song.cue"), Sheet.Replace("discovery.flac", "song.mp3"));
        var withoutSheet = world.AddSong("Lonely", path: flac);
        var ordinary = world.AddSong("Song", path: mp3);
        var service = new CueSheetService(world.Facts);

        Assert.Null(await service.ReadAsync(withoutSheet, null, default));
        Assert.Null(await service.ReadAsync(ordinary, null, default));
        Assert.Null(await service.ReadAsync(withoutSheet, new HashSet<Guid>(), default));
        Assert.Null(await service.ReadAsync(Guid.NewGuid(), null, default));
    }

    [Fact]
    public async Task ALatin1Sheet_IsReadToo()
    {
        using var world = new MusicWorld();
        var folder = Path.Combine(world.Root, "music");
        Directory.CreateDirectory(folder);
        var audio = Path.Combine(folder, "cafe.flac");
        await File.WriteAllBytesAsync(audio, [0]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "cafe.cue"),
            System.Text.Encoding.Latin1.GetBytes("FILE \"cafe.flac\" WAVE\n TRACK 01 AUDIO\n  TITLE \"Café\"\n  INDEX 01 00:00:00\n"));
        var song = world.AddSong("Cafe", path: audio);

        Assert.Equal("Café", (await new CueSheetService(world.Facts).ReadAsync(song, null, default))!.Tracks.Single().Title);
    }
}
