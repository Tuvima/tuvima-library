using System.Text.Json;
using MediaEngine.Contracts.Music;
using MediaEngine.Domain.Services;

namespace MediaEngine.Contracts.Tests;

public sealed class MusicRadioContractTests
{
    private static readonly Guid Work = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Asset = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void ASimilarSongsAnswer_UsesTheAgreedSnakeCaseNames_AndRoundTrips()
    {
        var response = new SimilarSongsResponse
        {
            Items = [new MusicSongDto { WorkId = Work, AssetId = Asset, Title = "Song", Artist = "A feat. B", Reasons = ["same-mood", "similar-sound"], Score = 0.5 }],
            TagsOnly = true,
            Analysis = new MusicAnalysisProgressDto { TotalSongs = 12800, Analysed = 4210, SoundAnalysisAvailable = false },
        };

        var json = JsonSerializer.Serialize(response, MediaEngineJson.Web);

        Assert.Equal(
            "{\"items\":[{\"work_id\":\"11111111-1111-1111-1111-111111111111\",\"asset_id\":\"22222222-2222-2222-2222-222222222222\",\"album_id\":null,\"title\":\"Song\",\"artist\":\"A feat. B\",\"album\":null,\"cover_url\":null,\"reasons\":[\"same-mood\",\"similar-sound\"],\"score\":0.5}],\"tags_only\":true,\"analysis\":{\"total_songs\":12800,\"analysed\":4210,\"sound_analysis_available\":false,\"is_complete\":false}}",
            json);
        var back = JsonSerializer.Deserialize<SimilarSongsResponse>(json, MediaEngineJson.Web)!;
        Assert.Equal(["same-mood", "similar-sound"], back.Items.Single().Reasons);
        Assert.Equal(4210, back.Analysis.Analysed);
    }

    [Fact]
    public void StartingARadio_ReadsASongByIdOrAnArtistByName()
    {
        var song = JsonSerializer.Deserialize<StartRadioRequest>("{\"kind\":\"song\",\"id\":\"11111111-1111-1111-1111-111111111111\"}", MediaEngineJson.Web)!;
        var artist = JsonSerializer.Deserialize<StartRadioRequest>("{\"kind\":\"artist\",\"text\":\"Daft Punk\"}", MediaEngineJson.Web)!;

        Assert.Equal(("song", Work, null), (song.Kind, song.Id, song.Text));
        Assert.Equal(("artist", (Guid?)null, "Daft Punk"), (artist.Kind, artist.Id, artist.Text));
    }

    [Fact]
    public void ARadioBatch_UsesTheAgreedNames_AndTheRadioChoiceDefaultsToMixed()
    {
        var json = JsonSerializer.Serialize(new RadioBatchResponse { SessionId = Work, SeedKind = "song", SeedLabel = "Song" }, MediaEngineJson.Web);

        Assert.Equal(
            "{\"session_id\":\"11111111-1111-1111-1111-111111111111\",\"seed_kind\":\"song\",\"seed_label\":\"Song\",\"variety\":\"Mixed\",\"items\":[],\"analysis\":{\"total_songs\":0,\"analysed\":0,\"sound_analysis_available\":false,\"is_complete\":false}}",
            json);
        Assert.Equal("{\"variety\":\"Mixed\"}", JsonSerializer.Serialize(new RadioSettingsDto(), MediaEngineJson.Web));
        Assert.Equal("Adventurous", JsonSerializer.Deserialize<SaveRadioSettingsRequest>("{\"variety\":\"Adventurous\"}", MediaEngineJson.Web)!.Variety);
    }

    [Fact]
    public void ACueSheetAnswer_UsesTheAgreedNames()
    {
        var json = JsonSerializer.Serialize(
            new CueTracksResponse { WorkId = Work, AssetId = Asset, Tracks = [new CueTrackDto { Number = 1, Title = "One", Artist = "A", StartSeconds = 0.5 }] },
            MediaEngineJson.Web);

        Assert.Equal(
            "{\"work_id\":\"11111111-1111-1111-1111-111111111111\",\"asset_id\":\"22222222-2222-2222-2222-222222222222\",\"album_title\":null,\"year\":null,\"tracks\":[{\"number\":1,\"title\":\"One\",\"artist\":\"A\",\"start_seconds\":0.5,\"duration_seconds\":null}]}",
            json);
    }

    [Fact]
    public void InternetRadio_IsOffByDefault_AndAStationUsesTheAgreedNames()
    {
        Assert.Equal("{\"enabled\":false}", JsonSerializer.Serialize(new InternetRadioStatusDto(), MediaEngineJson.Web));
        Assert.False(JsonSerializer.Deserialize<SetInternetRadioEnabledRequest>("{}", MediaEngineJson.Web)!.Enabled);

        var json = JsonSerializer.Serialize(
            new InternetRadioStationDto { StationId = "s-1", Name = "Jazz FM", StreamUrl = "https://s.example/j", BitrateKbps = 128 }, MediaEngineJson.Web);

        Assert.Equal(
            "{\"station_id\":\"s-1\",\"name\":\"Jazz FM\",\"stream_url\":\"https://s.example/j\",\"homepage_url\":null,\"favicon_url\":null,\"country\":null,\"tags\":null,\"codec\":null,\"bitrate_kbps\":128}",
            json);
    }
}
