using System.Text.Json;
using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Domain.Services;

namespace MediaEngine.Contracts.Tests;

public sealed class SmallExtrasContractTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void AHouseholdMessage_UsesTheAgreedSnakeCaseNames_AndRoundTrips()
    {
        var response = new HouseholdMessageListResponse
        {
            Messages = [new HouseholdMessageDto { Id = Id, Body = "Server restarts at 9", SentAt = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero) }],
        };

        var json = JsonSerializer.Serialize(response, MediaEngineJson.Web);

        Assert.Equal(
            "{\"messages\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"body\":\"Server restarts at 9\",\"sent_at\":\"2026-12-07T08:00:00+00:00\"}]}",
            json);
        Assert.Equal("Server restarts at 9", JsonSerializer.Deserialize<HouseholdMessageListResponse>(json, MediaEngineJson.Web)!.Messages.Single().Body);
    }

    [Fact]
    public void SendingAMessage_DefaultsToEveryone_AndReadsChosenProfiles()
    {
        var everyone = JsonSerializer.Deserialize<SendHouseholdMessageRequest>("{\"body\":\"Hi\"}", MediaEngineJson.Web)!;
        var chosen = JsonSerializer.Deserialize<SendHouseholdMessageRequest>(
            "{\"body\":\"Hi\",\"everyone\":false,\"profile_ids\":[\"11111111-1111-1111-1111-111111111111\"]}", MediaEngineJson.Web)!;

        Assert.True(everyone.Everyone);
        Assert.Empty(everyone.ProfileIds);
        Assert.False(chosen.Everyone);
        Assert.Equal(Id, Assert.Single(chosen.ProfileIds));
    }

    [Fact]
    public void ThePersonalSwitches_AreOffByDefault_AndUseTheAgreedNames()
    {
        var settings = new ProfileExtrasSettingsDto();

        Assert.Equal(
            "{\"theme_music_enabled\":false,\"digest_enabled\":false,\"digest_copy_to_profile_id\":null,\"is_kids_profile\":false,\"parent_choices\":[]}",
            JsonSerializer.Serialize(settings, MediaEngineJson.Web));
        Assert.Equal(
            "{\"theme_music_enabled\":true,\"digest_enabled\":false,\"digest_copy_to_profile_id\":null}",
            JsonSerializer.Serialize(new SaveProfileExtrasSettingsRequest { ThemeMusicEnabled = true }, MediaEngineJson.Web));
    }

    [Fact]
    public void ThemeMusic_SaysWhetherItIsOnAndWhetherTheTitleHasATune()
    {
        Assert.Equal(
            "{\"enabled\":true,\"available\":false,\"volume\":0.25}",
            JsonSerializer.Serialize(new ThemeMusicDto { Enabled = true, Volume = 0.25 }, MediaEngineJson.Web));
    }

    [Fact]
    public void AWeeklyDigest_CarriesCountsOnly_UnderTheAgreedNames()
    {
        var digest = new WeeklyDigestDto
        {
            Id = Id,
            ProfileId = Id,
            ProfileName = "Alex",
            IsOwn = true,
            WeekStart = "2026-11-30",
            WeekEnd = "2026-12-06",
            WatchedTitles = 2,
            WatchedMinutes = 140,
            ListenedItems = 30,
            ListenedMinutes = 95,
            ReadTitles = 1,
            ReadMinutes = 60,
            FinishedTitles = 1,
            AddedTitles = 12,
            AddedCapped = false,
            GeneratedAt = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero),
        };

        var json = JsonSerializer.Serialize(new WeeklyDigestListResponse { Digests = [digest] }, MediaEngineJson.Web);

        Assert.Equal(
            "{\"digests\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"profile_id\":\"11111111-1111-1111-1111-111111111111\"," +
            "\"profile_name\":\"Alex\",\"is_own\":true,\"week_start\":\"2026-11-30\",\"week_end\":\"2026-12-06\",\"watched_titles\":2," +
            "\"watched_minutes\":140,\"listened_items\":30,\"listened_minutes\":95,\"read_titles\":1,\"read_minutes\":60,\"finished_titles\":1," +
            "\"added_titles\":12,\"added_capped\":false,\"generated_at\":\"2026-12-07T08:00:00+00:00\"}]}",
            json);
    }
}
