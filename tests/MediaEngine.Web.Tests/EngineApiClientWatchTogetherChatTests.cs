using System.Net;
using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard's five Watch Together chat calls (watch-together spec v4, WT-WP9): the addresses and bodies the Engine maps, the answers read as
/// Watch Together outcomes (a refusal carries the Engine's code, an unreachable chat service is "the Engine is down"), and no chat text anywhere.
/// </summary>
public sealed class EngineApiClientWatchTogetherChatTests
{
    private static readonly Guid Room = Guid.Parse("00000000-0000-0000-0000-00000000c001");
    private static readonly Guid Maya = Guid.Parse("00000000-0000-0000-0000-0000000000bb");

    private static (EngineApiClient Client, List<(HttpMethod Method, string Path, string Body)> Seen) Build(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var seen = new List<(HttpMethod, string, string)>();
        var http = new HttpClient(new Handler(request =>
        {
            var body = request.Content is null ? string.Empty : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            seen.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            return responder(request);
        }))
        {
            BaseAddress = new Uri("http://localhost:61495"),
        };
        return (new EngineApiClient(http, NullLogger<EngineApiClient>.Instance), seen);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task TheStatusCall_ReadsTheSessionsChatStatus()
    {
        var (client, seen) = Build(_ => Json(HttpStatusCode.OK, """{"sessionId":"00000000-0000-0000-0000-00000000c001","available":true,"on":true,"reason":null,"heading":"Faruqi Library","caps":{"people":25,"chars":500,"rooms":3}}"""));

        var outcome = await client.GetWatchTogetherChatStatusAsync(Room);

        Assert.True(outcome.IsOk);
        Assert.Equal("Faruqi Library", outcome.Value!.Heading);
        Assert.True(outcome.Value.On);
        Assert.Equal(HttpMethod.Get, seen.Single().Method);
        Assert.Equal($"/api/v1/watch-together/sessions/{Room:D}/chat", seen.Single().Path);
    }

    [Fact]
    public async Task TheSwitchCall_PostsOnOrOffAndNothingElse()
    {
        var (client, seen) = Build(_ => Json(HttpStatusCode.OK, """{"sessionId":"00000000-0000-0000-0000-00000000c001","available":true,"on":false}"""));

        var outcome = await client.SetWatchTogetherChatAsync(Room, on: false);

        Assert.True(outcome.IsOk);
        Assert.Equal(HttpMethod.Post, seen.Single().Method);
        Assert.Equal($"/api/v1/watch-together/sessions/{Room:D}/chat", seen.Single().Path);
        using var body = JsonDocument.Parse(seen.Single().Body);
        Assert.False(body.RootElement.GetProperty("on").GetBoolean());
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Fact]
    public async Task TheCardCalls_ReadTheWordingAndTheAnswer_AndPutOnlyTheAnswer()
    {
        var (client, seen) = Build(_ => Json(HttpStatusCode.OK, """{"title":"Before you chat","points":["One.","Two."],"accept":"Chat","decline":"Not now","agreed":true}"""));

        var read = await client.GetWatchTogetherChatCardAsync();
        var set = await client.SetWatchTogetherChatCardAsync(false);

        Assert.True(read.IsOk);
        Assert.Equal(["One.", "Two."], read.Value!.Points);
        Assert.True(read.Value.Agreed);
        Assert.True(set.IsOk);
        Assert.Equal([HttpMethod.Get, HttpMethod.Put], seen.Select(call => call.Method));
        Assert.All(seen, call => Assert.Equal("/api/v1/watch-together/chat/card", call.Path));
        using var body = JsonDocument.Parse(seen[1].Body);
        Assert.False(body.RootElement.GetProperty("agreed").GetBoolean());
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Fact]
    public async Task TheSeatCall_PostsNoBody_AndReadsTheTicketAndAddress()
    {
        var (client, seen) = Build(_ => Json(HttpStatusCode.OK, """{"ticket":"t1","address":"wss://social.example/v1/rooms","heading":"Faruqi Library","seat":"s1","expiresAtUtc":"2026-12-06T10:00:00+00:00","caps":{"people":25,"chars":500,"rooms":3}}"""));

        var outcome = await client.GetWatchTogetherChatSeatAsync(Room);

        Assert.True(outcome.IsOk);
        Assert.Equal("t1", outcome.Value!.Ticket);
        Assert.Equal("wss://social.example/v1/rooms", outcome.Value.Address);
        Assert.Equal($"/api/v1/watch-together/sessions/{Room:D}/chat/seat", seen.Single().Path);
        Assert.Equal(string.Empty, seen.Single().Body);
    }

    [Fact]
    public async Task TheRemovalAndUndoCalls_NameTheProfileOnly()
    {
        var (client, seen) = Build(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var removed = await client.RemoveWatchTogetherChatPersonAsync(Maya);
        var undone = await client.UndoRemoveWatchTogetherChatPersonAsync(Maya);

        Assert.True(removed.IsOk);
        Assert.True(undone.IsOk);
        Assert.Equal(["/api/v1/watch-together/chat/removals", "/api/v1/watch-together/chat/removals/undo"], seen.Select(call => call.Path));
        foreach (var call in seen)
        {
            using var body = JsonDocument.Parse(call.Body);
            Assert.Equal(Maya, body.RootElement.GetProperty("profileId").GetGuid());
            Assert.Single(body.RootElement.EnumerateObject());
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, WatchTogetherChatErrors.NotInPlan)]
    [InlineData(HttpStatusCode.Forbidden, WatchTogetherChatErrors.Hidden)]
    [InlineData(HttpStatusCode.Conflict, WatchTogetherChatErrors.RoomLimit)]
    [InlineData(HttpStatusCode.Conflict, WatchTogetherChatErrors.ChatOff)]
    public async Task ARefusal_CarriesTheEnginesCodeAndSentence(HttpStatusCode status, string code)
    {
        var (client, _) = Build(_ => Json(status, $$"""{"code":"{{code}}","detail":"The Engine's sentence."}"""));

        var outcome = await client.GetWatchTogetherChatSeatAsync(Room);

        Assert.False(outcome.IsOk);
        Assert.False(outcome.Unreachable);
        Assert.Equal(code, outcome.Code);
        Assert.Equal("The Engine's sentence.", outcome.Message);
    }

    [Fact]
    public async Task ChatUnavailable503_IsTheEngineBeingDown_SoTheScreenSaysChatIsUnavailable()
    {
        var (client, _) = Build(_ => Json(HttpStatusCode.ServiceUnavailable, """{"code":"chat_unavailable","detail":"Chat is unavailable."}"""));

        var outcome = await client.SetWatchTogetherChatAsync(Room, on: true);

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Unreachable);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
