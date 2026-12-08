using System.Text.Json;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Contracts.Tests;

public sealed class WatchTogetherChatContractTests
{
    [Fact]
    public void ChatStatusRoundTrip_KeepsTheWordsAnAppSwitchesOn_AndTheFixedCaps()
    {
        var status = new WatchTogetherChatStatusDto
        {
            SessionId = Guid.NewGuid(),
            Available = true,
            On = false,
            Reason = WatchTogetherChatReasons.NeedsTuvimaId,
            Heading = "Faruqi Library",
        };

        var json = JsonSerializer.Serialize(status);
        var back = JsonSerializer.Deserialize<WatchTogetherChatStatusDto>(json)!;

        Assert.Equal(status.SessionId, back.SessionId);
        Assert.True(back.Available);
        Assert.False(back.On);
        Assert.Equal("needs_tuvima_id", back.Reason);
        Assert.Equal("Faruqi Library", back.Heading);
        Assert.Equal((25, 500, 3), (back.Caps.People, back.Caps.Chars, back.Caps.Rooms));
        foreach (var name in new[] { "sessionId", "available", "on", "reason", "heading", "caps" })
        {
            Assert.Contains($"\"{name}\":", json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SeatRoundTrip_KeepsTheTicketAddressHeadingSeatAndExpiry_AndHasNoPrivateId()
    {
        var seat = new WatchTogetherChatSeatDto
        {
            Ticket = "a.b.c",
            Address = "wss://social.example.test/v1/rooms",
            Heading = "Faruqi Library",
            Seat = "seat-1234567890",
            ExpiresAtUtc = new DateTimeOffset(2026, 12, 8, 20, 2, 0, TimeSpan.Zero),
        };

        var json = JsonSerializer.Serialize(seat);
        var back = JsonSerializer.Deserialize<WatchTogetherChatSeatDto>(json)!;

        Assert.Equal(seat, back with { Caps = seat.Caps });
        foreach (var name in new[] { "ticket", "address", "heading", "seat", "expiresAtUtc", "caps" })
        {
            Assert.Contains($"\"{name}\":", json, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("sub", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!.Keys);
    }

    [Fact]
    public void TheReasonAndErrorWords_AreStable()
    {
        Assert.Equal(["not_in_plan", "unavailable", "needs_tuvima_id", "off"],
            new[] { WatchTogetherChatReasons.NotInPlan, WatchTogetherChatReasons.Unavailable, WatchTogetherChatReasons.NeedsTuvimaId, WatchTogetherChatReasons.Off });
        Assert.Equal(["chat_not_in_plan", "chat_unavailable", "chat_room_limit", "needs_tuvima_id", "chat_off"],
            new[] { WatchTogetherChatErrors.NotInPlan, WatchTogetherChatErrors.Unavailable, WatchTogetherChatErrors.RoomLimit, WatchTogetherChatErrors.NeedsTuvimaId, WatchTogetherChatErrors.ChatOff });
    }

    [Fact]
    public void SwitchAndRemovalRequests_UseTheirWireNames()
    {
        Assert.Equal("""{"on":true}""", JsonSerializer.Serialize(new WatchTogetherChatSwitchDto { On = true }));
        var profile = Guid.NewGuid();
        Assert.Equal($$"""{"profileId":"{{profile}}"}""", JsonSerializer.Serialize(new WatchTogetherChatRemovalDto { ProfileId = profile }));
    }
}
