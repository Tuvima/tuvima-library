using System.Text.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Services;

namespace MediaEngine.Contracts.Tests;

public sealed class MobileVersionContractTests
{
    private static readonly Guid Work = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void TheSettings_UseTheAgreedNames_AndTheDefaultsFromTheSpec()
    {
        var json = JsonSerializer.Serialize(new MobileVersionSettingsDto(), MediaEngineJson.Web);

        Assert.Equal(
            "{\"enabled\":true,\"active_hours\":[],\"also_when_idle\":false,\"paused_until\":null,\"paused_until_resumed\":false,\"background_slot_share\":0.5,\"high\":{\"enabled\":false,\"filters\":[]},\"cleanup\":{\"unused_days\":30,\"storage_percent_to_remove\":90,\"warn_percent\":85,\"target_percent\":80,\"warn_days_before\":3}}",
            json);
    }

    [Fact]
    public void TheStatus_UsesTheAgreedNames_AndRoundTrips()
    {
        var status = new MobileVersionStatusDto
        {
            State = "waiting",
            StateText = "Waiting for 1:00 AM",
            DoneCount = 112,
            WaitingCount = 368,
            EstimateMinutes = 540,
            StorageUsedBytes = 78_000_000_000,
            StorageLimitBytes = 500_000_000_000,
            Libraries = [new MobileVersionLibraryDto { LibraryId = "movies", Name = "Movies", Enabled = false, Reason = "folder is read-only" }],
        };

        var json = JsonSerializer.Serialize(status, MediaEngineJson.Web);

        Assert.Contains("\"state_text\":\"Waiting for 1:00 AM\"", json);
        Assert.Contains("\"done_count\":112", json);
        Assert.Contains("\"estimate_minutes\":540", json);
        Assert.Contains("\"storage_limit_bytes\":500000000000", json);
        Assert.Contains("\"libraries\":[{\"library_id\":\"movies\",\"name\":\"Movies\",\"enabled\":false,\"reason\":\"folder is read-only\"}]", json);
        Assert.Contains("\"cleanup_warning\":null", json);
        var back = JsonSerializer.Deserialize<MobileVersionStatusDto>(json, MediaEngineJson.Web)!;
        Assert.Equal((112, 368, 540), (back.DoneCount, back.WaitingCount, back.EstimateMinutes));
    }

    [Fact]
    public void AFilmsVersions_UseTheAgreedNames()
    {
        var versions = new FilmVersionsDto
        {
            WorkId = Work,
            Versions = [new FilmVersionDto { Id = Work, Label = MobileVersionWire.LabelMobile, State = MobileVersionWire.StateReady, SizeBytes = 700, ProgressPct = 100, Audio = "Stereo, English" }],
            ReadOnlyReason = "folder is read-only",
        };

        var json = JsonSerializer.Serialize(versions, MediaEngineJson.Web);

        Assert.Equal(
            "{\"work_id\":\"11111111-1111-1111-1111-111111111111\",\"asset_id\":null,\"versions\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"label\":\"mobile\",\"state\":\"ready\",\"size_bytes\":700,\"progress_pct\":100,\"picture\":null,\"audio\":\"Stereo, English\",\"subtitles\":null,\"audio_language\":null,\"last_used_at\":null,\"keep_for_good\":false,\"removed_on_purpose\":false,\"last_error\":null}],\"read_only_reason\":\"folder is read-only\"}",
            json);
    }

    [Fact]
    public void TheRequests_ReadTheAgreedNames()
    {
        var pause = JsonSerializer.Deserialize<MobileVersionPauseRequest>("{\"hours\":4}", MediaEngineJson.Web)!;
        var pauseForever = JsonSerializer.Deserialize<MobileVersionPauseRequest>("{\"until_resumed\":true}", MediaEngineJson.Web)!;
        var makeNow = JsonSerializer.Deserialize<MakeMobileVersionNowRequest>("{}", MediaEngineJson.Web)!;
        var add = JsonSerializer.Deserialize<AddFilmVersionRequest>("{}", MediaEngineJson.Web)!;
        var keep = JsonSerializer.Deserialize<KeepFilmVersionRequest>("{\"label\":\"high\"}", MediaEngineJson.Web)!;

        Assert.Equal((4, false), (pause.Hours, pause.UntilResumed));
        Assert.Equal((null, true), (pauseForever.Hours, pauseForever.UntilResumed));
        Assert.Null(makeNow.Label);
        Assert.Equal("high", add.Label);
        Assert.Equal(("high", true), (keep.Label, keep.Keep));
    }
}
