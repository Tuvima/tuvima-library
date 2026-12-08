using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>The one named HTTP client every call to Tuvima Social goes through.</summary>
public static class TuvimaSocialHttp
{
    public const string ClientName = "tuvima_social";
}

/// <summary>What a call to Tuvima Social came to (contract 14.2). Nothing here ever throws to the caller: every failure is one of these.</summary>
public enum TuvimaSocialOutcome
{
    Ok = 0,

    /// <summary>Chat is not set up here: no Tuvima Social address, Tuvima ID not configured, the server not linked, or its key unreadable. Nothing was sent.</summary>
    NotConfigured,

    /// <summary><c>unauthorized</c> (401): the server note was refused or this server is not linked on Tuvima's side.</summary>
    Unauthorized,

    /// <summary><c>chat_not_in_plan</c> (403): the plan has no chat, is paused, or the server is suspended.</summary>
    NotInPlan,

    /// <summary><c>room_limit</c> (429): the server already has the most rooms open. <see cref="TuvimaSocialResult.Limit"/> says how many.</summary>
    RoomLimit,

    /// <summary><c>slow_down</c> (429): too many calls. <see cref="TuvimaSocialResult.RetryAfter"/> says when to try again.</summary>
    SlowDown,

    /// <summary>404: for example no one with that private id has signed in to this server.</summary>
    NotFound,

    /// <summary><c>unavailable</c> (503), Tuvima Social could not be reached, or an answer that cannot be used. Show "Chat is unavailable" and carry on.</summary>
    Unavailable,
}

public record TuvimaSocialResult(TuvimaSocialOutcome Outcome, int? Limit = null, TimeSpan? RetryAfter = null)
{
    public bool IsOk => Outcome == TuvimaSocialOutcome.Ok;
}

public sealed record TuvimaSocialResult<T>(TuvimaSocialOutcome Outcome, T? Value = default, int? Limit = null, TimeSpan? RetryAfter = null)
    : TuvimaSocialResult(Outcome, Limit, RetryAfter);

/// <summary>The space a server has on Tuvima Social: <see cref="Name"/> is the heading people see (the server name the owner chose on Tuvima ID).</summary>
public sealed record TuvimaSocialSpace(string Name, string Status, int OpenRooms);

/// <summary>A room on Tuvima Social. <see cref="RoomId"/> goes into seat tickets; it says nothing about what is being watched.</summary>
public sealed record TuvimaSocialRoom(string RoomId, DateTimeOffset? ClosesAt);

/// <summary>
/// Library's server talking to Tuvima Social (contract section 14): it opens and closes rooms, removes a seat and removes a Tuvima ID from the
/// server's chat, and signs the seat tickets people carry to the room. It carries no chat text and stores nothing.
/// </summary>
public interface ITuvimaSocialClient
{
    /// <summary>Whether a Tuvima Social address is set (and usable) in <c>config/tuvima-id.json</c>. Reads the file only; nothing is sent.</summary>
    bool IsConfigured { get; }

    /// <summary>The address people's apps open the room connection on: Tuvima Social's address with <c>ws</c> or <c>wss</c> and <c>v1/rooms</c>. Null when no address is set.</summary>
    Uri? RoomsAddress { get; }

    Task<TuvimaSocialResult<TuvimaSocialSpace>> GetSpaceAsync(CancellationToken ct = default);

    /// <summary>Opens a room for <paramref name="roomKey"/> (opaque, 1 to 64 characters). The same key while that room is open returns the same room.</summary>
    Task<TuvimaSocialResult<TuvimaSocialRoom>> OpenRoomAsync(string roomKey, int closeAfterMinutes = 360, CancellationToken ct = default);

    Task<TuvimaSocialResult> CloseRoomAsync(string roomId, CancellationToken ct = default);

    /// <summary>That seat leaves the room now and cannot rejoin it.</summary>
    Task<TuvimaSocialResult> RemoveSeatAsync(string roomId, string seat, CancellationToken ct = default);

    /// <summary>Removes a Tuvima ID (by its private id) from the whole space: every profile under it, in every room.</summary>
    Task<TuvimaSocialResult> RemovePersonAsync(string sub, CancellationToken ct = default);

    Task<TuvimaSocialResult> UndoRemovePersonAsync(string sub, CancellationToken ct = default);

    /// <summary>A seat ticket (contract 14.3), signed with the server key, for one profile in one room. Valid for two minutes and used once.</summary>
    Task<TuvimaSocialResult<string>> MakeSeatTicketAsync(string roomId, string sub, string name, string seat, CancellationToken ct = default);
}

public sealed class TuvimaSocialClient(
    IHttpClientFactory httpClients,
    TuvimaIdConfigurationProvider configuration,
    TuvimaIdLocalLink store,
    TimeProvider clock,
    ILogger<TuvimaSocialClient> logger) : ITuvimaSocialClient
{
    /// <summary>How long a server note lives: the contract allows five minutes, a shorter life leaves room for clocks that differ and a note works once anyway.</summary>
    public static readonly TimeSpan NoteLifetime = TimeSpan.FromMinutes(2);

    /// <summary>How long a seat ticket lives (contract 14.3: at most 120 seconds).</summary>
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(120);

    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(30);

    public bool IsConfigured => configuration.Current is { IsEnabled: true } settings && settings.SocialOrNull() is not null;

    public Uri? RoomsAddress
    {
        get
        {
            if (configuration.Current.SocialOrNull() is not { } social)
            {
                return null;
            }

            var builder = new UriBuilder(social) { Scheme = social.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" };
            return new Uri(builder.Uri, "v1/rooms");
        }
    }

    public async Task<TuvimaSocialResult<TuvimaSocialSpace>> GetSpaceAsync(CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Get, "api/spaces/me", null, ct).ConfigureAwait(false);
        if (!answer.IsOk)
        {
            return new TuvimaSocialResult<TuvimaSocialSpace>(answer.Outcome, null, answer.Limit, answer.RetryAfter);
        }

        var name = TuvimaIdJson.String(answer.Body, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            return new TuvimaSocialResult<TuvimaSocialSpace>(TuvimaSocialOutcome.Unavailable);
        }

        return new TuvimaSocialResult<TuvimaSocialSpace>(
            TuvimaSocialOutcome.Ok,
            new TuvimaSocialSpace(name, TuvimaIdJson.String(answer.Body, "status") ?? string.Empty, TuvimaIdJson.Int(answer.Body, "openRooms") ?? 0));
    }

    public async Task<TuvimaSocialResult<TuvimaSocialRoom>> OpenRoomAsync(string roomKey, int closeAfterMinutes = 360, CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Post, "api/spaces/me/rooms", new { roomKey, closeAfterMinutes }, ct).ConfigureAwait(false);
        if (!answer.IsOk)
        {
            return new TuvimaSocialResult<TuvimaSocialRoom>(answer.Outcome, null, answer.Limit, answer.RetryAfter);
        }

        var roomId = TuvimaIdJson.String(answer.Body, "roomId");
        if (string.IsNullOrWhiteSpace(roomId))
        {
            return new TuvimaSocialResult<TuvimaSocialRoom>(TuvimaSocialOutcome.Unavailable);
        }

        DateTimeOffset? closesAt = DateTimeOffset.TryParse(TuvimaIdJson.String(answer.Body, "closesAt"), out var parsed) ? parsed : null;
        return new TuvimaSocialResult<TuvimaSocialRoom>(TuvimaSocialOutcome.Ok, new TuvimaSocialRoom(roomId, closesAt));
    }

    public async Task<TuvimaSocialResult> CloseRoomAsync(string roomId, CancellationToken ct = default) =>
        Plain(await SendAsync(HttpMethod.Delete, $"api/spaces/me/rooms/{Uri.EscapeDataString(roomId)}", null, ct).ConfigureAwait(false));

    public async Task<TuvimaSocialResult> RemoveSeatAsync(string roomId, string seat, CancellationToken ct = default) =>
        Plain(await SendAsync(HttpMethod.Post, $"api/spaces/me/rooms/{Uri.EscapeDataString(roomId)}/removals", new { seat }, ct).ConfigureAwait(false));

    public async Task<TuvimaSocialResult> RemovePersonAsync(string sub, CancellationToken ct = default) =>
        Plain(await SendAsync(HttpMethod.Post, "api/spaces/me/removals", new { sub }, ct).ConfigureAwait(false));

    public async Task<TuvimaSocialResult> UndoRemovePersonAsync(string sub, CancellationToken ct = default) =>
        Plain(await SendAsync(HttpMethod.Post, "api/spaces/me/removals/undo", new { sub }, ct).ConfigureAwait(false));

    public async Task<TuvimaSocialResult<string>> MakeSeatTicketAsync(string roomId, string sub, string name, string seat, CancellationToken ct = default)
    {
        try
        {
            var settings = configuration.Current;
            if (!settings.IsEnabled || settings.SocialOrNull() is not { } social)
            {
                return new TuvimaSocialResult<string>(TuvimaSocialOutcome.NotConfigured);
            }

            using var local = await store.ReadAsync(ct).ConfigureAwait(false);
            if (local.Record is not { IsLinked: true } record || local.Key is not { } key)
            {
                return new TuvimaSocialResult<string>(TuvimaSocialOutcome.NotConfigured);
            }

            var now = clock.GetUtcNow();
            var ticket = TuvimaIdJose.CreateSignedJwt(key, TuvimaIdJose.SeatTicketHeaderType, new JsonObject
            {
                ["iss"] = record.ClientId,
                ["aud"] = social.AbsoluteUri,
                ["room"] = roomId,
                ["sub"] = sub,
                ["name"] = name,
                ["seat"] = seat,
                ["iat"] = now.ToUnixTimeSeconds(),
                ["exp"] = (now + TicketLifetime).ToUnixTimeSeconds(),
                ["jti"] = TuvimaIdJose.NewRandomId(),
            });
            return new TuvimaSocialResult<string>(TuvimaSocialOutcome.Ok, ticket);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never the ticket, the key or the person's id in the log: only that making one failed.
            logger.LogWarning("A Watch Together seat ticket could not be made ({Error}).", ex.GetType().Name);
            return new TuvimaSocialResult<string>(TuvimaSocialOutcome.Unavailable);
        }
    }

    private static TuvimaSocialResult Plain(RawAnswer answer) => new(answer.Outcome, answer.Limit, answer.RetryAfter);

    private sealed record RawAnswer(TuvimaSocialOutcome Outcome, string? Body = null, int? Limit = null, TimeSpan? RetryAfter = null)
    {
        public bool IsOk => Outcome == TuvimaSocialOutcome.Ok;
    }

    private async Task<RawAnswer> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        try
        {
            var settings = configuration.Current;
            if (!settings.IsEnabled || settings.SocialOrNull() is not { } social)
            {
                return new RawAnswer(TuvimaSocialOutcome.NotConfigured);
            }

            string note;
            using (var local = await store.ReadAsync(ct).ConfigureAwait(false))
            {
                if (local.Record is not { IsLinked: true } record || local.Key is not { } key)
                {
                    return new RawAnswer(TuvimaSocialOutcome.NotConfigured);
                }

                note = MakeServerNote(key, record.ClientId!, social);
            }

            using var request = new HttpRequestMessage(method, new Uri(social, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("TuvimaServer", note);
            if (body is not null)
            {
                request.Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), Encoding.UTF8, "application/json");
            }

            var client = httpClients.CreateClient(TuvimaSocialHttp.ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return Read(method, response, text);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("A call to Tuvima Social failed ({Reason}).", ex.HttpRequestError);
            return new RawAnswer(TuvimaSocialOutcome.Unavailable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("A call to Tuvima Social timed out.");
            return new RawAnswer(TuvimaSocialOutcome.Unavailable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Nothing in the message: it could hold an address. The kind of failure is enough to find the cause.
            logger.LogWarning("A call to Tuvima Social could not be made ({Error}).", ex.GetType().Name);
            return new RawAnswer(TuvimaSocialOutcome.Unavailable);
        }
    }

    /// <summary>The server note (contract 14.2): short life, a new <c>jti</c> every call, signed with the server key.</summary>
    private string MakeServerNote(System.Security.Cryptography.ECDsa key, string clientId, Uri social)
    {
        var now = clock.GetUtcNow();
        return TuvimaIdJose.CreateSignedJwt(key, TuvimaIdJose.ServerNoteHeaderType, new JsonObject
        {
            ["iss"] = clientId,
            ["sub"] = clientId,
            ["aud"] = social.AbsoluteUri,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = (now + NoteLifetime).ToUnixTimeSeconds(),
            ["jti"] = TuvimaIdJose.NewRandomId(),
        });
    }

    private RawAnswer Read(HttpMethod method, HttpResponseMessage response, string text)
    {
        var status = (int)response.StatusCode;
        if (status is >= 200 and < 300)
        {
            return new RawAnswer(TuvimaSocialOutcome.Ok, string.IsNullOrEmpty(text) ? null : text);
        }

        var code = TuvimaIdJson.String(text, "error");
        var outcome = (status, code) switch
        {
            (401, _) => TuvimaSocialOutcome.Unauthorized,
            (403, "chat_not_in_plan") => TuvimaSocialOutcome.NotInPlan,
            (429, "room_limit") => TuvimaSocialOutcome.RoomLimit,
            (429, _) => TuvimaSocialOutcome.SlowDown,
            (404, _) => TuvimaSocialOutcome.NotFound,
            _ => TuvimaSocialOutcome.Unavailable,
        };
        logger.LogInformation("Tuvima Social answered {Method} with {Status} ({Code}).", method.Method, status, code);

        TimeSpan? retry = outcome == TuvimaSocialOutcome.SlowDown ? RetryAfterOf(response) : null;
        int? limit = outcome == TuvimaSocialOutcome.RoomLimit ? TuvimaIdJson.Int(text, "limit") : null;
        return new RawAnswer(outcome, null, limit, retry);
    }

    private TimeSpan RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        TimeSpan? dated = header?.Date is { } date ? date - clock.GetUtcNow() : null;
        var wait = header?.Delta ?? dated ?? DefaultRetryAfter;
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : wait;
    }
}
