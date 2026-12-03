using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Services;

namespace MediaEngine.Contracts.Tests;

/// <summary>The Live TV wire shapes (spec live-tv-and-dvr WP1, WP1b, WP2): agreed snake_case names, and no provider or stream address ever on the wire.</summary>
public sealed class LiveTvContractTests
{
    [Fact]
    public void LiveTvStatus_UsesTheAgreedNames_AndRoundTrips()
    {
        var status = new LiveTvStatusDto { HasSources = true, SourceCount = 2 };

        var json = JsonSerializer.Serialize(status, MediaEngineJson.Web);
        var roundTrip = JsonSerializer.Deserialize<LiveTvStatusDto>(json, MediaEngineJson.Web)!;

        Assert.Equal("{\"has_sources\":true,\"source_count\":2}", json);
        Assert.True(roundTrip.HasSources);
        Assert.Equal(2, roundTrip.SourceCount);
    }

    [Fact]
    public void ALiveTvChannel_UsesTheAgreedNames()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var channel = new LiveTvChannelDto { Id = id, SourceId = id, Number = "7.1", Name = "News", OriginalName = "KABC", GuideMatch = LiveTvGuideMatchNames.Id };

        var json = JsonSerializer.Serialize(channel, MediaEngineJson.Web);

        foreach (var name in new[] { "\"id\":", "\"source_id\":", "\"number\":\"7.1\"", "\"name\":\"News\"", "\"original_name\":\"KABC\"", "\"user_name\":", "\"group\":", "\"sort_order\":", "\"is_hidden\":", "\"guide_match\":\"id\"" })
        {
            Assert.Contains(name, json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ChannelEdits_AndReorders_UseTheAgreedNames()
    {
        var edit = JsonSerializer.Deserialize<EditLiveTvChannelsRequest>(
            "{\"channels\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"Mine\",\"is_hidden\":true}]}", MediaEngineJson.Web)!;
        var order = JsonSerializer.Deserialize<ReorderLiveTvChannelsRequest>(
            "{\"channel_ids\":[\"11111111-1111-1111-1111-111111111111\"]}", MediaEngineJson.Web)!;

        var single = Assert.Single(edit.Channels);
        Assert.Equal("Mine", single.Name);
        Assert.True(single.IsHidden);
        Assert.Single(order.ChannelIds);
    }

    [Fact]
    public void NowAndNext_UsesTheAgreedNames_AndALeavesAnEmptyChannelWithNullPrograms()
    {
        var at = new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);
        var response = new LiveTvNowNextResponse
        {
            At = at,
            Total = 1,
            Items = [new LiveTvNowNextDto { Channel = new LiveTvChannelDto { Name = "News" }, Now = new LiveTvProgramDto { Title = "Evening News", StartsAt = at, EndsAt = at.AddHours(1), Origin = "xmltv", SeasonNumber = 3, EpisodeNumber = 5 } }],
        };

        var json = JsonSerializer.Serialize(response, MediaEngineJson.Web);

        Assert.Contains("\"at\":\"2026-12-01T20:00:00+00:00\"", json, StringComparison.Ordinal);
        Assert.Contains("\"now\":{\"title\":\"Evening News\"", json, StringComparison.Ordinal);
        Assert.Contains("\"next\":null", json, StringComparison.Ordinal);
        Assert.Contains("\"season_number\":3", json, StringComparison.Ordinal);
        Assert.Contains("\"starts_at\":", json, StringComparison.Ordinal);
        Assert.Contains("\"total\":1", json, StringComparison.Ordinal);
    }

    [Fact]
    public void AddingAnIptvSource_ReadsTheAgreedNames_AndTheAddressesAreOnlyEverSentInward()
    {
        var request = JsonSerializer.Deserialize<AddIptvSourceRequest>(
            "{\"name\":\"Provider\",\"playlist_location\":\"https://p.example/list.m3u\",\"playlist_is_file\":false,\"guide_location\":\"C:\\\\g.xml\",\"guide_is_file\":true,\"streams_at_once\":2,\"refresh_interval_minutes\":60}",
            MediaEngineJson.Web)!;

        Assert.Equal("Provider", request.Name);
        Assert.Equal("https://p.example/list.m3u", request.PlaylistLocation);
        Assert.False(request.PlaylistIsFile);
        Assert.True(request.GuideIsFile);
        Assert.Equal(2, request.StreamsAtOnce);
        Assert.Equal(60, request.RefreshIntervalMinutes);
    }

    [Fact]
    public void NothingTheEngineSendsBack_CarriesAnAddressOrAPassword()
    {
        var outbound = new[]
        {
            typeof(LiveTvSourceDto), typeof(LiveTvChannelDto), typeof(LiveTvChannelsResponse), typeof(LiveTvStatusDto),
            typeof(LiveTvProgramDto), typeof(LiveTvNowNextDto), typeof(LiveTvNowNextResponse), typeof(DiscoveredTunerDto),
        };

        var names = outbound
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
            .ToList();

        Assert.DoesNotContain(names, name => name.Contains("url", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, name => name.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, name => name.Contains("playlist_location", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("_kind", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Equals("guide_location", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ALiveStream_UsesTheAgreedNames_AndRoundTrips()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var at = new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
        var stream = new LiveTvStreamDto
        {
            Id = id,
            ChannelId = id,
            ChannelName = "KABC",
            State = LiveTvStreamStates.Live,
            IsLive = true,
            HlsUrl = "/livetv/stream/grant/" + id + "/index.m3u8",
            TunedInAt = at,
            BufferedSeconds = 90,
            MaxRewindSeconds = 7200,
            CanRecord = true,
            IsRecording = false,
        };

        var json = JsonSerializer.Serialize(stream, MediaEngineJson.Web);
        var roundTrip = JsonSerializer.Deserialize<LiveTvStreamDto>(json, MediaEngineJson.Web)!;

        foreach (var name in new[]
        {
            "\"id\":", "\"channel_id\":", "\"channel_name\":\"KABC\"", "\"state\":\"live\"", "\"is_live\":true", "\"hls_url\":", "\"tuned_in_at\":",
            "\"buffered_seconds\":90", "\"max_rewind_seconds\":7200", "\"expires_at\":null", "\"playback_path\":null", "\"now\":null", "\"next\":null",
            "\"can_record\":true", "\"is_recording\":false", "\"ended_reason\":null",
        })
        {
            Assert.Contains(name, json, StringComparison.Ordinal);
        }

        Assert.Equal(7200, roundTrip.MaxRewindSeconds);
        Assert.Equal(at, roundTrip.TunedInAt);
    }

    [Fact]
    public void AStartRequest_ReadsTheAgreedNames_FromAPlayerThatDescribesItsConnection()
    {
        var request = JsonSerializer.Deserialize<StartLiveStreamRequest>(
            "{\"channel_id\":\"11111111-1111-1111-1111-111111111111\",\"client\":\"web\",\"browser\":\"b-1\",\"connection_path\":\"remote\",\"provider\":\"tailscale\",\"bandwidth_mbps\":12.5,\"latency_ms\":30}",
            MediaEngineJson.Web)!;

        Assert.Equal(Guid.Parse("11111111-1111-1111-1111-111111111111"), request.ChannelId);
        Assert.Equal("remote", request.ConnectionPath);
        Assert.Equal(12.5, request.BandwidthMbps);
        Assert.Equal(30, request.LatencyMs);
    }

    [Fact]
    public void ATunersBusyAnswer_NamesTheSourceTheLimitAndWhatUsesIt_WithAFixedCode()
    {
        var busy = new LiveTvBusyResponse
        {
            Message = "Both tuners on HDHomeRun are busy: Alex is watching KABC and News is recording on KNBC. Stop one to continue.",
            SourceName = "HDHomeRun",
            Limit = 2,
            InUse = [new LiveTvTunerUseDto { Kind = "live", ChannelName = "KABC", ProfileName = "Alex", CanStop = true }, new LiveTvTunerUseDto { Kind = "recording", ChannelName = "KNBC", Title = "News" }],
        };

        var json = JsonSerializer.Serialize(busy, MediaEngineJson.Web);

        Assert.Contains("\"code\":\"tuners_busy\"", json, StringComparison.Ordinal);
        Assert.Contains("\"source_name\":\"HDHomeRun\"", json, StringComparison.Ordinal);
        Assert.Contains("\"limit\":2", json, StringComparison.Ordinal);
        Assert.Contains("\"in_use\":[{", json, StringComparison.Ordinal);
        Assert.Contains("\"can_stop\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"profile_name\":\"Alex\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ASchedulingRequest_ReadsTheAgreedNames_AndAnOmittedScopeMeansThisShowingOnly()
    {
        var full = JsonSerializer.Deserialize<ScheduleLiveTvRecordingRequest>(
            "{\"channel_id\":\"11111111-1111-1111-1111-111111111111\",\"program_starts_at\":\"2026-12-02T20:00:00+00:00\",\"scope\":\"series_new\",\"start_early_minutes\":2,\"end_late_minutes\":5,\"keep_last\":3}",
            MediaEngineJson.Web)!;
        var minimal = JsonSerializer.Deserialize<ScheduleLiveTvRecordingRequest>(
            "{\"channel_id\":\"11111111-1111-1111-1111-111111111111\",\"program_starts_at\":\"2026-12-02T20:00:00+00:00\"}", MediaEngineJson.Web)!;

        Assert.Equal(LiveTvRuleScopeNames.SeriesNew, full.Scope);
        Assert.Equal(2, full.StartEarlyMinutes);
        Assert.Equal(5, full.EndLateMinutes);
        Assert.Equal(3, full.KeepLast);
        Assert.Equal(LiveTvRuleScopeNames.Once, minimal.Scope);
        Assert.Null(minimal.KeepLast);
    }

    [Fact]
    public void ARecording_UsesTheAgreedNames_AndNamesTheStatesTheListsFilterOn()
    {
        var at = new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
        var recording = new LiveTvRecordingDto { Title = "Evening News", State = LiveTvRecordingStates.Partial, Note = "Stopped early.", ProgramStartsAt = at, CanManage = true, InLibrary = true };

        var json = JsonSerializer.Serialize(recording, MediaEngineJson.Web);

        foreach (var name in new[] { "\"title\":\"Evening News\"", "\"state\":\"partial\"", "\"note\":\"Stopped early.\"", "\"program_starts_at\":", "\"program_ends_at\":", "\"starts_at\":", "\"ends_at\":", "\"file_bytes\":0", "\"can_manage\":true", "\"in_library\":true", "\"season_number\":null" })
        {
            Assert.Contains(name, json, StringComparison.Ordinal);
        }

        Assert.Equal(
            ["scheduled", "conflict", "recording", "recorded", "partial", "failed", "missed", "cancelled"],
            new[]
            {
                LiveTvRecordingStates.Scheduled, LiveTvRecordingStates.Conflict, LiveTvRecordingStates.Recording, LiveTvRecordingStates.Recorded,
                LiveTvRecordingStates.Partial, LiveTvRecordingStates.Failed, LiveTvRecordingStates.Missed, LiveTvRecordingStates.Cancelled,
            });
    }

    [Fact]
    public void TheRecordingChoices_AreReadAndWrittenWithTheAgreedNames()
    {
        var update = JsonSerializer.Deserialize<UpdateLiveTvRecordingRuleRequest>(
            "{\"scope\":\"series_all\",\"clear_keep_last\":true,\"start_early_minutes\":1,\"status\":\"paused\"}", MediaEngineJson.Web)!;
        var permission = JsonSerializer.Deserialize<SetLiveTvRecordingPermissionRequest>("{\"can_record\":null}", MediaEngineJson.Web)!;
        var settings = JsonSerializer.Deserialize<SetLiveTvRecordingSettingsRequest>("{\"recordings_folder\":\"/tv/recordings\"}", MediaEngineJson.Web)!;
        var summary = JsonSerializer.Serialize(new LiveTvRecordingSummaryDto { RecordingsPaused = true, Warning = "Low." }, MediaEngineJson.Web);

        Assert.Equal("series_all", update.Scope);
        Assert.True(update.ClearKeepLast);
        Assert.Equal(1, update.StartEarlyMinutes);
        Assert.Equal("paused", update.Status);
        Assert.Null(permission.CanRecord);
        Assert.Equal("/tv/recordings", settings.RecordingsFolder);
        foreach (var name in new[] { "\"can_record\":", "\"is_set_up\":", "\"upcoming\":", "\"recording_now\":", "\"needs_attention\":", "\"space_used_bytes\":", "\"free_bytes\":null", "\"recordings_paused\":true", "\"warning\":\"Low.\"" })
        {
            Assert.Contains(name, summary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NothingTheEngineSendsAboutRecordingsOrTuners_CarriesAStreamAddressOrAPassword()
    {
        var outbound = new[]
        {
            typeof(LiveTvRecordingDto), typeof(LiveTvRecordingsResponse), typeof(LiveTvRecordedShowDto), typeof(ScheduleLiveTvRecordingResponse),
            typeof(LiveTvRecordingRuleDto), typeof(LiveTvRecordingSummaryDto), typeof(LiveTvRecordingPermissionDto), typeof(LiveTvBusyResponse),
            typeof(LiveTvTunerUseDto), typeof(LiveTvTunerStatusResponse),
        };

        var names = outbound
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
            .ToList();

        Assert.DoesNotContain(names, name => name.Contains("url", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, name => name.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, name => name.Contains("address", StringComparison.OrdinalIgnoreCase));
        // The file's place on the computer is the administrator's folder setting, never a field of a recording.
        Assert.DoesNotContain(names, name => name.Contains("file_path", StringComparison.OrdinalIgnoreCase));
    }
}
