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
}
