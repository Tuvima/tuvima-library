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
            Reason = WatchTogetherChatReasons.Hidden,
            Heading = "Faruqi Library",
        };

        var json = JsonSerializer.Serialize(status);
        var back = JsonSerializer.Deserialize<WatchTogetherChatStatusDto>(json)!;

        Assert.Equal(status.SessionId, back.SessionId);
        Assert.True(back.Available);
        Assert.False(back.On);
        Assert.Equal("hidden", back.Reason);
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
        Assert.Equal(["not_in_plan", "unavailable", "hidden", "off"],
            new[] { WatchTogetherChatReasons.NotInPlan, WatchTogetherChatReasons.Unavailable, WatchTogetherChatReasons.Hidden, WatchTogetherChatReasons.Off });
        Assert.Equal(["chat_not_in_plan", "chat_unavailable", "chat_room_limit", "chat_hidden", "chat_off"],
            new[] { WatchTogetherChatErrors.NotInPlan, WatchTogetherChatErrors.Unavailable, WatchTogetherChatErrors.RoomLimit, WatchTogetherChatErrors.Hidden, WatchTogetherChatErrors.ChatOff });
    }

    [Fact]
    public void SwitchAndRemovalRequests_UseTheirWireNames()
    {
        Assert.Equal("""{"on":true}""", JsonSerializer.Serialize(new WatchTogetherChatSwitchDto { On = true }));
        var profile = Guid.NewGuid();
        Assert.Equal($$"""{"profileId":"{{profile}}"}""", JsonSerializer.Serialize(new WatchTogetherChatRemovalDto { ProfileId = profile }));
    }

    [Fact]
    public void TheChatCard_UsesItsWireNames_AndTheRoute()
    {
        var card = new WatchTogetherChatCardDto { Title = "Before you chat", Points = ["One.", "Two."], Accept = "Chat", Decline = "Not now", Agreed = true };

        var json = JsonSerializer.Serialize(card);
        var back = JsonSerializer.Deserialize<WatchTogetherChatCardDto>(json)!;

        Assert.Equal("""{"title":"Before you chat","points":["One.","Two."],"accept":"Chat","decline":"Not now","agreed":true}""", json);
        Assert.Equal(["One.", "Two."], back.Points);
        Assert.True(back.Agreed);
        Assert.Equal("""{"agreed":false}""", JsonSerializer.Serialize(new WatchTogetherChatCardAnswerDto { Agreed = false }));
        Assert.Equal("/chat/card", WatchTogetherChatRoutes.Card);
    }
}
