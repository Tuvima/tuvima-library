using System.Text.Json;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Contracts.Tests;

/// <summary>The wire shapes of the player conveniences (spec player-conveniences): the choices of one person for one title, the nudge, the sync answer and the track words.</summary>
public sealed class PlayerConveniencesContractTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void TheConveniencesOfATitle_UseSnakeCaseWireNames()
    {
        var json = JsonSerializer.Serialize(new PlaybackConveniencesDto
        {
            AssetId = Guid.NewGuid(),
            ShowId = Guid.NewGuid(),
            AudioLanguage = "Japanese",
            SubtitleLanguage = "English",
            LanguageSource = PlaybackChoiceSources.Show,
            ShowChoiceSaved = true,
            SubtitleOffsetSeconds = -1.5,
            TrackNames = [new TrackNameDto { Kind = PlaybackTrackKinds.Audio, Key = "a:1", Name = "Director talk" }],
        }, Web);

        foreach (var name in new[]
        {
            "asset_id", "show_id", "audio_language", "subtitle_language", "language_source", "show_choice_saved", "style",
            "style_is_show_only", "subtitle_offset_seconds", "auto_skip", "auto_skip_notice_seconds", "track_names",
        })
        {
            Assert.Contains($"\"{name}\":", json);
        }

        var back = JsonSerializer.Deserialize<PlaybackConveniencesDto>(json, Web)!;
        Assert.Equal("Japanese", back.AudioLanguage);
        Assert.Equal(-1.5, back.SubtitleOffsetSeconds);
        Assert.Equal("a:1", Assert.Single(back.TrackNames).Key);
    }

    [Fact]
    public void ANewPersonsConveniences_AskBeforeSkippingAndGiveATwoSecondNotice()
    {
        var conveniences = new PlaybackConveniencesDto();

        Assert.Equal(PlaybackChoiceSources.File, conveniences.LanguageSource);
        Assert.Equal(AutoSkipModes.Ask, conveniences.AutoSkip.Intro);
        Assert.Equal(AutoSkipModes.Ask, conveniences.AutoSkip.Credits);
        Assert.Equal(AutoSkipModes.Ask, conveniences.AutoSkip.Recap);
        Assert.Equal(AutoSkipModes.Ask, conveniences.AutoSkip.Commercials);
        Assert.Equal(2, conveniences.AutoSkipNoticeSeconds);
    }

    [Fact]
    public void TheShowChoiceRequest_ReadsItsWireNames()
    {
        var request = JsonSerializer.Deserialize<SaveShowPlaybackChoiceRequest>(
            "{\"audio_language\":\"ja\",\"subtitle_language\":\"off\",\"style\":{\"size\":\"Large\",\"color\":\"Yellow\",\"background_color\":\"Black\",\"background_opacity\":40,\"position\":\"Top\"}}", Web)!;

        Assert.Equal("ja", request.AudioLanguage);
        Assert.Equal("off", request.SubtitleLanguage);
        Assert.Equal("Large", request.Style!.Size);
        Assert.Equal(40, request.Style.BackgroundOpacity);
    }

    [Fact]
    public void TheNudgeAndTheSyncAnswer_UseTheirWireNames()
    {
        Assert.Equal("{\"offset_seconds\":0.3}", JsonSerializer.Serialize(new SetSubtitleOffsetRequest { OffsetSeconds = 0.3 }, Web));

        var json = JsonSerializer.Serialize(new SubtitleSyncResultDto { Synced = true, OffsetSeconds = -2, MatchedLines = 31, Message = "ok" }, Web);

        Assert.Contains("\"synced\":true", json);
        Assert.Contains("\"offset_seconds\":-2", json);
        Assert.Contains("\"matched_lines\":31", json);
        Assert.Contains("\"message\":\"ok\"", json);

        var request = JsonSerializer.Deserialize<SubtitleSyncRequest>("{\"track\":\"t:en\",\"reference_track\":\"s:3\"}", Web)!;
        Assert.Equal("t:en", request.Track);
        Assert.Equal("s:3", request.ReferenceTrack);
    }

    [Fact]
    public void ATrackOnTheManifest_CarriesItsKeyPlainWordsAndTheOwnName()
    {
        var track = new PlaybackTrackDto { Index = 1, Language = "en", Role = "commentary", IsExternal = true, Key = "x:Movie.en.ac3", PlainName = "English, Commentary", CustomName = "Mine" };

        var back = JsonSerializer.Deserialize<PlaybackTrackDto>(JsonSerializer.Serialize(track, Web), Web)!;

        Assert.Equal(track, back);
    }

    [Fact]
    public void TheWatchingSettings_AskBeforeSkippingByDefault()
    {
        var watching = new WatchingSettingsDto();

        Assert.Equal(AutoSkipModes.Ask, watching.AutoSkipIntro);
        Assert.Equal(AutoSkipModes.Ask, watching.AutoSkipCredits);
        Assert.Equal(AutoSkipModes.Ask, watching.AutoSkipRecap);
        Assert.Equal(AutoSkipModes.Ask, watching.AutoSkipCommercials);
        Assert.Equal(10, watching.SkipBackSeconds);
        Assert.Equal(30, watching.SkipForwardSeconds);
    }
}
