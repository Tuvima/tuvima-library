using System.Text.Json;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Contracts.Tests;

public sealed class WatchTogetherContractTests
{
    [Fact]
    public void SessionRoundTrip_KeepsEveryFieldTheAppsNeedToStayInStep()
    {
        var session = new WatchTogetherSessionDto
        {
            SessionId = Guid.NewGuid(),
            AssetId = Guid.NewGuid(),
            State = WatchTogetherPlayStates.Waiting,
            PositionSeconds = 12.5,
            Rate = 1.25,
            ServerTimeUtc = new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero),
            Version = 7,
            HostOnlyControl = true,
            WaitingForProfileId = Guid.NewGuid(),
            Members =
            [
                new WatchTogetherMemberDto { ProfileId = Guid.NewGuid(), DisplayName = "Alex", AvatarColor = "#7C4DFF", IsHost = true, IsBuffering = true, IsBehind = true },
            ],
            LastAction = new WatchTogetherLastActionDto
            {
                ProfileId = Guid.NewGuid(),
                DisplayName = "Alex",
                Action = WatchTogetherControlActions.Pause,
                AtUtc = new DateTimeOffset(2026, 12, 1, 20, 0, 1, TimeSpan.Zero),
            },
        };

        var json = JsonSerializer.Serialize(session);
        var back = JsonSerializer.Deserialize<WatchTogetherSessionDto>(json)!;

        Assert.Equal(session.SessionId, back.SessionId);
        Assert.Equal(session.AssetId, back.AssetId);
        Assert.Equal("waiting", back.State);
        Assert.Equal(12.5, back.PositionSeconds);
        Assert.Equal(1.25, back.Rate);
        Assert.Equal(session.ServerTimeUtc, back.ServerTimeUtc);
        Assert.Equal(7, back.Version);
        Assert.True(back.HostOnlyControl);
        Assert.Equal(session.WaitingForProfileId, back.WaitingForProfileId);
        var member = Assert.Single(back.Members);
        Assert.True(member.IsHost && member.IsBuffering && member.IsBehind);
        Assert.Equal("pause", back.LastAction!.Action);
        foreach (var name in new[] { "sessionId", "assetId", "state", "positionSeconds", "rate", "serverTimeUtc", "version", "hostOnlyControl", "waitingForProfileId", "members", "lastAction" })
        {
            Assert.Contains($"\"{name}\":", json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SyncAdviceRoundTrip_KeepsTheInstructionAndTheQualityNote()
    {
        var advice = new WatchTogetherSyncAdviceDto
        {
            Action = WatchTogetherAdviceKinds.Nudge,
            TargetPositionSeconds = 100,
            SpeedFactor = 1.15,
            DriftSeconds = -2,
            ShowCatchingUp = false,
            SuggestLowerQuality = true,
            State = WatchTogetherPlayStates.Playing,
            Rate = 1,
            Version = 3,
        };

        var json = JsonSerializer.Serialize(advice);
        var back = JsonSerializer.Deserialize<WatchTogetherSyncAdviceDto>(json)!;

        Assert.Equal("nudge", back.Action);
        Assert.Equal(1.15, back.SpeedFactor);
        Assert.Equal(-2, back.DriftSeconds);
        Assert.True(back.SuggestLowerQuality);
        Assert.Contains("\"showCatchingUp\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"suggestLowerQuality\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void RequestsRoundTrip_WithTheirWireNames()
    {
        var control = JsonSerializer.Deserialize<WatchTogetherControlRequestDto>(
            """{"action":"seek","positionSeconds":42.5,"rate":null,"assetId":null}""")!;
        var report = JsonSerializer.Deserialize<WatchTogetherReportDto>("""{"positionSeconds":3.5,"isBuffering":true}""")!;
        var start = JsonSerializer.Deserialize<WatchTogetherStartRequestDto>(
            $$"""{"assetId":"{{Guid.Empty}}","hostOnlyControl":true,"inviteProfileIds":["{{Guid.NewGuid()}}"]}""")!;

        Assert.Equal(WatchTogetherControlActions.Seek, control.Action);
        Assert.Equal(42.5, control.PositionSeconds);
        Assert.Null(control.Rate);
        Assert.Equal(3.5, report.PositionSeconds);
        Assert.True(report.IsBuffering);
        Assert.True(start.HostOnlyControl);
        Assert.Single(start.InviteProfileIds);
    }

    [Fact]
    public void SettingsAndEstimate_UseTheirWireNames()
    {
        var settings = JsonSerializer.Serialize(new WatchTogetherSettingsDto { ProfileId = Guid.NewGuid(), AllowInvites = false, KidsMayJoin = true, IsKidsProfile = true });
        var update = JsonSerializer.Deserialize<WatchTogetherSettingsUpdateDto>("""{"allowInvites":false}""")!;
        var estimate = JsonSerializer.Serialize(new WatchTogetherBandwidthEstimateDto { People = 2, Height = 1080, PerPersonMbps = 4, TotalMbps = 8, PerPersonText = "About 4 Mbps per person at 1080p" });

        Assert.Contains("\"allowInvites\":false", settings, StringComparison.Ordinal);
        Assert.Contains("\"kidsMayJoin\":true", settings, StringComparison.Ordinal);
        Assert.Contains("\"isKidsProfile\":true", settings, StringComparison.Ordinal);
        Assert.False(update.AllowInvites);
        Assert.Null(update.KidsMayJoin);
        Assert.Null(update.AnnounceSessions);
        Assert.True(new WatchTogetherSettingsDto().AnnounceSessions);
        Assert.Contains("\"announceSessions\":true", settings, StringComparison.Ordinal);
        Assert.Contains("\"perPersonText\":\"About 4 Mbps per person at 1080p\"", estimate, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLiveChannelAndRouteNames_AreTheOnesTheAppsCall()
    {
        Assert.Equal("/api/v1/watch-together", WatchTogetherRoutes.Base);
        Assert.Equal("WatchTogetherSubscribe", WatchTogetherClientMethods.Subscribe);
        Assert.Equal("WatchTogetherUnsubscribe", WatchTogetherClientMethods.Unsubscribe);
        Assert.Equal("WatchTogetherSessionChanged", WatchTogetherClientMethods.SessionChanged);
        Assert.Equal("WatchTogetherSessionEnded", WatchTogetherClientMethods.SessionEnded);
        Assert.Equal("WatchTogetherInvited", WatchTogetherClientMethods.Invited);
        Assert.Equal(["playing", "paused", "waiting"], [WatchTogetherPlayStates.Playing, WatchTogetherPlayStates.Paused, WatchTogetherPlayStates.Waiting]);
        Assert.Equal(["play", "pause", "seek", "speed", "changeTitle"],
            [WatchTogetherControlActions.Play, WatchTogetherControlActions.Pause, WatchTogetherControlActions.Seek, WatchTogetherControlActions.Speed, WatchTogetherControlActions.ChangeTitle]);
        Assert.Equal(["none", "nudge", "seek", "hold"],
            [WatchTogetherAdviceKinds.None, WatchTogetherAdviceKinds.Nudge, WatchTogetherAdviceKinds.Seek, WatchTogetherAdviceKinds.Hold]);
    }

    [Fact]
    public void TheAnnouncementEvents_AreTheFiveSessionFactsAndNothingAboutChat()
    {
        Assert.Equal(
            ["watch_together.started", "watch_together.joined", "watch_together.left", "watch_together.playback_changed", "watch_together.ended"],
            WatchTogetherAnnouncementEvents.All);
        Assert.All(WatchTogetherAnnouncementEvents.All, id => Assert.StartsWith(WatchTogetherAnnouncementEvents.Prefix, id, StringComparison.Ordinal));
        Assert.DoesNotContain(WatchTogetherAnnouncementEvents.All, id => id.Contains("chat", StringComparison.OrdinalIgnoreCase) || id.Contains("reaction", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("watch-together-session", WatchTogetherAnnouncementEvents.SubjectType);
    }

    [Fact]
    public void TheAnnouncementPayload_UsesSnakeCaseNames_OmitsTheTitleWhenNull_AndHasNoChatField()
    {
        var withoutTitle = JsonSerializer.Serialize(new WatchTogetherAnnouncementPayload { SessionId = Guid.Empty, Actor = "Alex", Action = "pause", Members = ["Alex", "Sam"], MemberCount = 2 });
        var withTitle = JsonSerializer.Serialize(new WatchTogetherAnnouncementPayload { Title = "Dune" });

        Assert.Contains("\"session_id\":", withoutTitle, StringComparison.Ordinal);
        Assert.Contains("\"actor\":\"Alex\"", withoutTitle, StringComparison.Ordinal);
        Assert.Contains("\"action\":\"pause\"", withoutTitle, StringComparison.Ordinal);
        Assert.Contains("\"members\":[\"Alex\",\"Sam\"]", withoutTitle, StringComparison.Ordinal);
        Assert.Contains("\"member_count\":2", withoutTitle, StringComparison.Ordinal);
        Assert.DoesNotContain("title", withoutTitle, StringComparison.Ordinal);
        Assert.Contains("\"title\":\"Dune\"", withTitle, StringComparison.Ordinal);
        Assert.DoesNotContain(typeof(WatchTogetherAnnouncementPayload).GetProperties(), property =>
            property.Name.Contains("Chat", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("Message", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("Reaction", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheAnnouncementSettings_UseTheirWireNames_AndTitlesAreOffUntilSaidOtherwise()
    {
        var defaults = new WatchTogetherAnnouncementSettingsDto();
        var json = JsonSerializer.Serialize(new WatchTogetherAnnouncementSettingsDto { AllOff = true, WebhookCount = 2 });
        var update = JsonSerializer.Deserialize<WatchTogetherAnnouncementSettingsUpdateDto>("""{"allowTitles":true,"approvalHash":"abc"}""")!;

        Assert.False(defaults.AllOff);
        Assert.False(defaults.AllowTitles);
        Assert.Contains("\"allOff\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"allowTitles\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"webhookCount\":2", json, StringComparison.Ordinal);
        Assert.True(update.AllowTitles);
        Assert.Equal("abc", update.ApprovalHash);
        Assert.Null(update.AllOff);
    }
}
