using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.TuvimaId;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// The server's calls to Tuvima Social (spec watch-together-v4 WT-WP10a; contract 14.2 and 14.3): the signed server note, the paths and bodies, every
/// answer turned into a typed result that never throws, and the seat ticket. Tuvima Social is a hand-written fake handler; the server key and link are real.
/// </summary>
public sealed class TuvimaSocialClientTests : IDisposable
{
    private static readonly Uri Social = new("http://localhost:5230/");
    private readonly TuvimaIdWorld _world = new();
    private readonly SocialHandler _handler = new();
    private readonly CapturingLogger<TuvimaSocialClient> _log = new();

    public void Dispose() => _world.Dispose();

    private async Task<TuvimaSocialClient> LinkedClientAsync(bool linked = true, string socialUrl = "http://localhost:5230/")
    {
        if (linked)
        {
            await _world.LinkWithSignedProofsAsync();
        }

        var path = Path.Combine(_world.ConfigDirectory, "tuvima-id.json");
        File.WriteAllText(
            path,
            $$"""{ "issuer_url": "{{FakeTuvimaId.Issuer.AbsoluteUri}}", "client_id": "{{FakeTuvimaId.AppClientId}}", "social_url": "{{socialUrl}}" }""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        return new TuvimaSocialClient(new HandlerHttpClientFactory(_handler), _world.Configuration, _world.Store, _world.Clock, _log);
    }

    private static JsonElement Part(string jwt, int index)
    {
        var text = jwt.Split('.')[index];
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return JsonDocument.Parse(Convert.FromBase64String(padded)).RootElement.Clone();
    }

    private async Task<bool> SignatureVerifiesAsync(string jwt)
    {
        using var key = await _world.Keys.LoadAsync();
        var parts = jwt.Split('.');
        var signature = System.Buffers.Text.Base64Url.DecodeFromChars(parts[2]);
        return key!.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), signature, HashAlgorithmName.SHA256);
    }

    // ---- the server note -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheServerNote_HasTheContractHeaderAndClaims_AndASignatureTheServerKeyVerifies()
    {
        var client = await LinkedClientAsync();
        _handler.Answer = _ => Json(HttpStatusCode.OK, """{"name":"Faruqi Library","status":"active","openRooms":1}""");

        var space = await client.GetSpaceAsync();

        Assert.True(space.IsOk);
        var request = Assert.Single(_handler.Requests);
        Assert.Equal("TuvimaServer", request.Scheme);
        var header = Part(request.Parameter, 0);
        var claims = Part(request.Parameter, 1);
        Assert.Equal("ES256", header.GetProperty("alg").GetString());
        Assert.Equal("tuvima-server+jwt", header.GetProperty("typ").GetString());
        Assert.Equal(await _world.LocalKeyThumbprintAsync(), header.GetProperty("kid").GetString());
        var clientId = await _world.ClientIdAsync();
        Assert.Equal(clientId, claims.GetProperty("iss").GetString());
        Assert.Equal(clientId, claims.GetProperty("sub").GetString());
        Assert.Equal(Social.AbsoluteUri, claims.GetProperty("aud").GetString());
        Assert.Equal(_world.Clock.GetUtcNow().ToUnixTimeSeconds(), claims.GetProperty("iat").GetInt64());
        Assert.InRange(claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64(), 1, 300);
        Assert.False(string.IsNullOrWhiteSpace(claims.GetProperty("jti").GetString()));
        Assert.True(await SignatureVerifiesAsync(request.Parameter));
        Assert.Equal("Faruqi Library", space.Value!.Name);
        Assert.Equal(1, space.Value.OpenRooms);
    }

    [Fact]
    public async Task EveryCall_CarriesANewServerNote()
    {
        var client = await LinkedClientAsync();
        _handler.Answer = _ => Json(HttpStatusCode.OK, """{"name":"Faruqi Library","status":"active","openRooms":0}""");

        await client.GetSpaceAsync();
        await client.GetSpaceAsync();

        var ids = _handler.Requests.Select(request => Part(request.Parameter, 1).GetProperty("jti").GetString()).ToArray();
        Assert.Equal(2, ids.Distinct().Count());
    }

    [Fact]
    public async Task TheCalls_UseTheContractPathsAndBodies()
    {
        var client = await LinkedClientAsync();
        _handler.Answer = request => request.Path.EndsWith("/rooms", StringComparison.Ordinal) && request.Method == "POST"
            ? Json(HttpStatusCode.Created, """{"roomId":"room 1","closesAt":"2026-12-02T18:00:00Z"}""")
            : new HttpResponseMessage(HttpStatusCode.NoContent);

        var room = await client.OpenRoomAsync("abc", 360);
        await client.RemoveSeatAsync("room 1", "seat-1");
        await client.RemovePersonAsync("sub-1");
        await client.UndoRemovePersonAsync("sub-1");
        await client.CloseRoomAsync("room 1");

        Assert.Equal("room 1", room.Value!.RoomId);
        Assert.Collection(
            _handler.Requests,
            open => Assert.Equal(("POST", "/api/spaces/me/rooms", """{"roomKey":"abc","closeAfterMinutes":360}"""), (open.Method, open.Path, open.Body)),
            seat => Assert.Equal(("POST", "/api/spaces/me/rooms/room%201/removals", """{"seat":"seat-1"}"""), (seat.Method, seat.RawPath, seat.Body)),
            remove => Assert.Equal(("POST", "/api/spaces/me/removals", """{"sub":"sub-1"}"""), (remove.Method, remove.Path, remove.Body)),
            undo => Assert.Equal(("POST", "/api/spaces/me/removals/undo", """{"sub":"sub-1"}"""), (undo.Method, undo.Path, undo.Body)),
            close => Assert.Equal(("DELETE", "/api/spaces/me/rooms/room%201"), (close.Method, close.RawPath)));
    }

    // ---- errors never throw -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(401, """{"error":"unauthorized"}""", TuvimaSocialOutcome.Unauthorized)]
    [InlineData(403, """{"error":"chat_not_in_plan"}""", TuvimaSocialOutcome.NotInPlan)]
    [InlineData(404, """{"error":"not_found"}""", TuvimaSocialOutcome.NotFound)]
    [InlineData(503, """{"error":"unavailable"}""", TuvimaSocialOutcome.Unavailable)]
    [InlineData(500, "<html>oops</html>", TuvimaSocialOutcome.Unavailable)]
    public async Task ASocialError_BecomesATypedResult_AndNeverThrows(int status, string body, TuvimaSocialOutcome expected)
    {
        var client = await LinkedClientAsync();
        _handler.Answer = _ => Json((HttpStatusCode)status, body);

        var result = await client.OpenRoomAsync("abc");

        Assert.Equal(expected, result.Outcome);
        Assert.False(result.IsOk);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task RoomLimit_CarriesTheLimit_AndSlowDown_CarriesRetryAfter()
    {
        var client = await LinkedClientAsync();
        _handler.Answer = _ => Json((HttpStatusCode)429, """{"error":"room_limit","limit":3}""");
        var limited = await client.OpenRoomAsync("abc");
        _handler.Answer = _ =>
        {
            var response = Json((HttpStatusCode)429, """{"error":"slow_down"}""");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        };
        var slow = await client.CloseRoomAsync("room");

        Assert.Equal(TuvimaSocialOutcome.RoomLimit, limited.Outcome);
        Assert.Equal(3, limited.Limit);
        Assert.Equal(TuvimaSocialOutcome.SlowDown, slow.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(7), slow.RetryAfter);
    }

    [Fact]
    public async Task ABrokenConnectionOrAnUnusableAnswer_IsUnavailable_AndNeverThrows()
    {
        var client = await LinkedClientAsync();
        _handler.Answer = _ => throw new HttpRequestException("boom");
        var broken = await client.GetSpaceAsync();
        _handler.Answer = _ => Json(HttpStatusCode.OK, "not json");
        var garbage = await client.GetSpaceAsync();
        _handler.Answer = _ => throw new InvalidOperationException("unexpected");
        var unexpected = await client.OpenRoomAsync("abc");

        Assert.Equal(TuvimaSocialOutcome.Unavailable, broken.Outcome);
        Assert.Equal(TuvimaSocialOutcome.Unavailable, garbage.Outcome);
        Assert.Equal(TuvimaSocialOutcome.Unavailable, unexpected.Outcome);
    }

    [Fact]
    public async Task WithNoSocialAddress_OrNotLinked_NothingIsSent()
    {
        var noAddress = await LinkedClientAsync(socialUrl: "");
        var first = await noAddress.OpenRoomAsync("abc");
        Assert.False(noAddress.IsConfigured);
        Assert.Null(noAddress.RoomsAddress);

        using var other = new TuvimaIdWorld();
        var path = Path.Combine(other.ConfigDirectory, "tuvima-id.json");
        File.WriteAllText(path, $$"""{ "issuer_url": "{{FakeTuvimaId.Issuer.AbsoluteUri}}", "client_id": "x", "social_url": "http://localhost:5230/" }""");
        var unlinked = new TuvimaSocialClient(new HandlerHttpClientFactory(_handler), other.Configuration, other.Store, other.Clock, NullLogger<TuvimaSocialClient>.Instance);
        var second = await unlinked.OpenRoomAsync("abc");
        var ticket = await unlinked.MakeSeatTicketAsync("room", "sub", "Name", "seat");

        Assert.Equal(TuvimaSocialOutcome.NotConfigured, first.Outcome);
        Assert.Equal(TuvimaSocialOutcome.NotConfigured, second.Outcome);
        Assert.Equal(TuvimaSocialOutcome.NotConfigured, ticket.Outcome);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task TheRoomsAddress_IsTheSocialAddressAsAWebSocket()
    {
        var local = await LinkedClientAsync(linked: false);
        Assert.Equal("ws://localhost:5230/v1/rooms", local.RoomsAddress!.AbsoluteUri);

        var secure = await LinkedClientAsync(linked: false, socialUrl: "https://social.tuvima.com/");
        Assert.Equal("wss://social.tuvima.com/v1/rooms", secure.RoomsAddress!.AbsoluteUri);
    }

    [Fact]
    public async Task TheLog_NeverHoldsANoteATicketOrAPersonsId()
    {
        var client = await LinkedClientAsync();
        _handler.Answer = _ => Json(HttpStatusCode.ServiceUnavailable, """{"error":"unavailable"}""");

        await client.OpenRoomAsync("room-key-secret");
        await client.RemovePersonAsync("private-sub-secret");
        var ticket = await client.MakeSeatTicketAsync("room", "private-sub-secret", "Name", "seat");

        var everything = string.Join('\n', _log.Lines);
        Assert.DoesNotContain("private-sub-secret", everything, StringComparison.Ordinal);
        Assert.DoesNotContain(ticket.Value!, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(_handler.Requests[0].Parameter, everything, StringComparison.Ordinal);
    }

    // ---- the seat ticket ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASeatTicket_HasTheContractHeaderAndClaims_ExpiresInTwoMinutes_AndIsSignedWithTheServerKey()
    {
        var client = await LinkedClientAsync();

        var made = await client.MakeSeatTicketAsync("room-7", "private-sub", "Alex", "seat-abc");

        Assert.True(made.IsOk);
        var ticket = made.Value!;
        var header = Part(ticket, 0);
        var claims = Part(ticket, 1);
        Assert.Equal("ES256", header.GetProperty("alg").GetString());
        Assert.Equal("tuvima-seat+jwt", header.GetProperty("typ").GetString());
        Assert.Equal(await _world.LocalKeyThumbprintAsync(), header.GetProperty("kid").GetString());
        Assert.Equal(await _world.ClientIdAsync(), claims.GetProperty("iss").GetString());
        Assert.Equal(Social.AbsoluteUri, claims.GetProperty("aud").GetString());
        Assert.Equal("room-7", claims.GetProperty("room").GetString());
        Assert.Equal("private-sub", claims.GetProperty("sub").GetString());
        Assert.Equal("Alex", claims.GetProperty("name").GetString());
        Assert.Equal("seat-abc", claims.GetProperty("seat").GetString());
        Assert.Equal(_world.Clock.GetUtcNow().ToUnixTimeSeconds(), claims.GetProperty("iat").GetInt64());
        Assert.Equal(120, claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64());
        Assert.True(await SignatureVerifiesAsync(ticket));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task EverySeatTicket_IsNew_EvenForTheSameSeat()
    {
        var client = await LinkedClientAsync();

        var first = await client.MakeSeatTicketAsync("room-7", "sub", "Alex", "seat-abc");
        var second = await client.MakeSeatTicketAsync("room-7", "sub", "Alex", "seat-abc");

        Assert.NotEqual(first.Value, second.Value);
        Assert.NotEqual(Part(first.Value!, 1).GetProperty("jti").GetString(), Part(second.Value!, 1).GetProperty("jti").GetString());
    }

    // ---- doubles ------------------------------------------------------------------------------------------------------

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record Seen(string Method, string Path, string RawPath, string Body, string Scheme, string Parameter);

    private sealed class SocialHandler : HttpMessageHandler
    {
        public List<Seen> Requests { get; } = [];

        public Func<Seen, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NoContent);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var seen = new Seen(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.RequestUri.AbsolutePath,
                body,
                request.Headers.Authorization?.Scheme ?? string.Empty,
                request.Headers.Authorization?.Parameter ?? string.Empty);
            Requests.Add(seen);
            return Answer(seen);
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Lines.Add(formatter(state, exception));
            if (exception is not null)
            {
                Lines.Add(exception.ToString());
            }
        }
    }
}
