using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Contracts.TuvimaId;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// What the Engine knows when it starts a Tuvima ID sign-in. The profile name goes only into the pushed request and is not kept. No email is ever sent
/// (spec sign-in-without-email D3). <see cref="InvitationCode"/> is held in memory for an invitation sign-in and goes into its one-time ticket, never
/// anywhere else. <see cref="InviteRef"/> is the reference of an emailed invitation (contract 7.2): it goes into the pushed request and the ID token
/// must answer with the same one.
/// </summary>
public sealed record TuvimaIdSignInStart(
    string Purpose,
    string CallbackOrigin,
    string? ReturnPath,
    string? ProfileName,
    Guid? AccountId,
    Guid? SessionId,
    string? InvitationCode = null,
    string? InviteRef = null,
    bool RequestChatPass = false);

/// <summary>
/// A person Tuvima ID vouched for. <see cref="Subject"/> is the person's private id for this server (never log it or show it); the issuer is
/// Tuvima ID's own. The id stands for a household, not a profile (spec sign-in-without-email D3).
/// </summary>
public sealed record TuvimaIdVerifiedSignIn(
    string Purpose,
    Guid? AccountId,
    Guid? SessionId,
    string Issuer,
    string Subject,
    string? DisplayName,
    bool Mfa,
    string? ReturnPath,
    string? InvitationCode = null);

/// <summary>
/// The chat pass from a sign-in that asked for <c>rooms</c> (contract 14.4, spec watch-together-v4 D28): a bearer secret held only in memory on its way to the
/// browser session it belongs to. Printing it (a log line, a failed assertion, a debugger string) shows nothing of the secret.
/// </summary>
public sealed record TuvimaIdChatPass(string Pass, DateTimeOffset ExpiresAt)
{
    public override string ToString() => "TuvimaIdChatPass { Pass = (hidden) }";
}

/// <summary>
/// The result of finishing a sign-in. <see cref="Verified"/> is set only with <see cref="TuvimaIdSignInCompleteOutcomes.Verified"/>, and <see cref="ChatPass"/>
/// only with it too. <see cref="Retry"/> is set only with <see cref="TuvimaIdSignInCompleteOutcomes.RetryWithoutChat"/>: the same sign-in begun again without <c>rooms</c>.
/// </summary>
public sealed record TuvimaIdSignInCompletion(
    string Outcome,
    string? Message = null,
    TuvimaIdVerifiedSignIn? Verified = null,
    TuvimaIdChatPass? ChatPass = null,
    BeginTuvimaIdSignInResponse? Retry = null);

public sealed class TuvimaIdSignInService : ITuvimaIdSignInService
{
    private const int MaxPending = 200;
    private const int MaxProfileNameLength = 40;
    private const int MaxReturnPathLength = 300;
    private static readonly TimeSpan PendingLife = TimeSpan.FromMinutes(10);

    /// <summary>The chat pass lives 6 hours (contract 14.4); a longer answer is cut to this, a shorter one is believed.</summary>
    private static readonly TimeSpan ChatPassLife = TimeSpan.FromHours(6);

    private const int MaxChatPassLength = 4096;

    /// <summary>
    /// After Tuvima ID could not be reached, a new sign-in waits this long before asking again, so a person pressing the button (or a script
    /// doing it for them) never makes a tight loop. Contract 10's "retry every 5 minutes" is the pace for background retries (the changes feed
    /// and plan checks); nothing in this service retries in the background. A sign-in the person starts themselves is allowed to try again
    /// at once in the contract's terms, so this short wait is only a courtesy to Tuvima ID's servers and is deliberately well under 5 minutes.
    /// </summary>
    private static readonly TimeSpan UnreachableWait = TimeSpan.FromSeconds(30);

    private readonly IHttpClientFactory _httpClients;
    private readonly TuvimaIdConfigurationProvider _configuration;
    private readonly ITuvimaIdDiscovery _discovery;
    private readonly TuvimaIdLocalLink _store;
    private readonly ITuvimaIdServerClient _serverClient;
    private readonly ITuvimaIdReturnAddressService _returnAddresses;
    private readonly TuvimaIdIdTokenValidator _validator;
    private readonly TimeProvider _clock;
    private readonly ILogger<TuvimaIdSignInService> _logger;

    private readonly ConcurrentDictionary<string, PendingSignIn> _pending = new(StringComparer.Ordinal);
    private long _unreachableUntilTicks;

    public TuvimaIdSignInService(
        IHttpClientFactory httpClients,
        TuvimaIdConfigurationProvider configuration,
        ITuvimaIdDiscovery discovery,
        TuvimaIdLocalLink store,
        ITuvimaIdServerClient serverClient,
        ITuvimaIdReturnAddressService returnAddresses,
        TimeProvider clock,
        ILogger<TuvimaIdSignInService> logger)
    {
        _httpClients = httpClients;
        _configuration = configuration;
        _discovery = discovery;
        _store = store;
        _serverClient = serverClient;
        _returnAddresses = returnAddresses;
        _clock = clock;
        _logger = logger;
        _validator = new TuvimaIdIdTokenValidator(httpClients, clock, logger);
    }

    private sealed record PendingSignIn(
        string Purpose,
        Guid? AccountId,
        Guid? SessionId,
        string ClientId,
        string RedirectUri,
        string CodeVerifier,
        string Nonce,
        byte[] BindingHash,
        string? ReturnPath,
        DateTimeOffset ExpiresAt,
        string? InvitationCode,
        string? InviteRef,
        TuvimaIdSignInStart? ChatStart);

    public bool IsAvailable => _configuration.Current.IsEnabled;

    public async Task<bool> AcceptsIdentityAsync(string provider, string issuer, bool verifiedByEngine, CancellationToken ct = default)
    {
        var settings = _configuration.Current;
        if (!verifiedByEngine || !settings.IsEnabled || provider != TuvimaIdSignInRoutes.Provider || settings.IssuerOrNull() is not { } configured
            || configured.AbsoluteUri != issuer)
        {
            return false;
        }

        using var local = await _store.ReadAsync(ct).ConfigureAwait(false);
        return local.Record is { IsLinked: true } && local.Key is not null;
    }

    // ---- begin ------------------------------------------------------------------------------------------------------------------------

    public async Task<BeginTuvimaIdSignInResponse> BeginAsync(TuvimaIdSignInStart start, CancellationToken ct = default)
    {
        var settings = _configuration.Current;
        if (!settings.IsEnabled)
        {
            return Begin(TuvimaIdSignInBeginOutcomes.ComingSoon, "Tuvima ID is coming soon.");
        }

        if (Validate(start) is { } badRequest)
        {
            return Begin(TuvimaIdSignInBeginOutcomes.BadRequest, badRequest);
        }

        using (var local = await _store.ReadAsync(ct).ConfigureAwait(false))
        {
            if (local.Record is null || (!local.Record.IsLinked && local.Record.DroppedByTuvimaIdAt is null))
            {
                return Begin(TuvimaIdSignInBeginOutcomes.NotLinked, "This server isn't linked to Tuvima ID.");
            }

            if (local.Record.DroppedByTuvimaIdAt is not null)
            {
                return Begin(TuvimaIdSignInBeginOutcomes.UnlinkedByTuvimaId, "This server was unlinked from Tuvima ID.");
            }

            if (local.Key is null)
            {
                return Begin(TuvimaIdSignInBeginOutcomes.NeedsLinkAgain, "This server needs to be linked to Tuvima ID again.");
            }
        }

        if (WaitRemaining() is { } wait)
        {
            return Unreachable(wait);
        }

        var found = await _discovery.GetAsync(ct).ConfigureAwait(false);
        if (found.Endpoints is not { PushedAuthorizationRequest: { } parAddress, Authorization: { } authorizationAddress } endpoints)
        {
            return NoteUnreachable();
        }

        var choice = await _returnAddresses.ChooseAsync(start.CallbackOrigin, ct).ConfigureAwait(false);
        if (choice.Address is not { } redirectUri)
        {
            return choice.Failure is { } failure
                ? FromReturnAddressFailure(failure)
                : Begin(
                    TuvimaIdSignInBeginOutcomes.AddressNotRegistered,
                    "Tuvima ID doesn't know the address you are using. Open Library at its home network address to sign in with Tuvima ID.");
        }

        var state = RandomToken(32);
        var nonce = RandomToken(32);
        var verifier = RandomToken(32);
        var binding = RandomToken(32);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            // Contract 4.1: `rooms` asks for the chat pass and shows the person one more consent line the first time. The caller decides (the plan
            // names watch_chat, the server is linked); a caller that asks for no chat never sees it.
            ["scope"] = start.RequestChatPass ? "openid profile rooms" : "openid profile",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["nonce"] = nonce,
        };

        // The profile name is honoured only inside the server's own pushed, signed request (contract 4.1). It goes nowhere else and is not kept.
        // Library never sends an email to Tuvima ID: a household is linked by a local sign-in, not by an email match.
        // What the name holds stays the linked profile's own name (the person's persona, not the household's); the Tuvima reply of 2026-12-04
        // recommended it and nothing else is built (contract "Library side" note, point 6).
        if (Clean(start.ProfileName) is { } profileName)
        {
            fields["tuvima_profile_name"] = profileName;
        }

        // Contract 4.1: the reference of an emailed invitation, only inside the pushed request.
        if (start.InviteRef is { } inviteRef)
        {
            fields["tuvima_invite"] = inviteRef;
        }

        var posted = await PostSignedAsync(parAddress, fields, endpoints, ct).ConfigureAwait(false);
        if (posted.Failure is { } postFailure)
        {
            return FromSharedFailure(postFailure);
        }

        var call = posted.Call!;
        if (call.StatusCode >= 500)
        {
            return NoteUnreachable();
        }

        if (call.StatusCode is not (200 or 201) || TuvimaIdJson.String(call.Body, "request_uri") is not { Length: > 0 and <= 512 } requestUri)
        {
            _logger.LogWarning("Tuvima ID did not accept the pushed sign-in request ({Status}, {Code}).", call.StatusCode, call.ErrorCode);
            return Begin(TuvimaIdSignInBeginOutcomes.Rejected, "Tuvima ID did not accept this sign-in. Try again in a moment, or use your Library sign-in.");
        }

        var clientId = (await ReadClientIdAsync(ct).ConfigureAwait(false)) ?? string.Empty;
        var now = _clock.GetUtcNow();
        Purge(now);
        var expiresAt = now + PendingLife;
        _pending[Hash(state)] = new PendingSignIn(
            start.Purpose, start.AccountId, start.SessionId, clientId, redirectUri, verifier, nonce,
            SHA256.HashData(Encoding.UTF8.GetBytes(binding)), start.ReturnPath, expiresAt, start.InvitationCode, start.InviteRef,
            // Kept in memory for these few minutes only, and only for a sign-in that asked for chat, so one retry without `rooms` can be made.
            start.RequestChatPass ? start : null);

        return new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.Started,
            AuthorizationUrl = $"{authorizationAddress.GetLeftPart(UriPartial.Path)}?client_id={Uri.EscapeDataString(clientId)}&request_uri={Uri.EscapeDataString(requestUri)}",
            BrowserBinding = binding,
            ExpiresAt = expiresAt,
        };
    }

    // ---- complete ---------------------------------------------------------------------------------------------------------------------

    public async Task<TuvimaIdSignInCompletion> CompleteAsync(string state, string? code, string? error, string browserBinding, CancellationToken ct = default)
    {
        if (!_configuration.Current.IsEnabled)
        {
            return Done(TuvimaIdSignInCompleteOutcomes.ComingSoon, "Tuvima ID is coming soon.");
        }

        // The state works once: it is taken out before anything else is looked at, so a replay (or a guess) finds nothing.
        if (string.IsNullOrWhiteSpace(state) || state.Length > 256 || !_pending.TryRemove(Hash(state), out var pending) || pending.ExpiresAt <= _clock.GetUtcNow())
        {
            return Done(TuvimaIdSignInCompleteOutcomes.StateInvalid, "That sign-in ran out or was already used. Start again.");
        }

        if (string.IsNullOrEmpty(browserBinding)
            || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(browserBinding)), pending.BindingHash))
        {
            _logger.LogWarning("A Tuvima ID sign-in came back from a different browser than the one that started it.");
            return Done(TuvimaIdSignInCompleteOutcomes.StateInvalid, "That sign-in was started in another browser. Start again.");
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            // Tuvima ID would not take `rooms` (the person has not agreed to chat, or chat is off for them): ordinary sign-in must not break over chat, so the
            // same sign-in is begun once more without it. The retry asks for no chat, so it can never loop.
            if (pending.ChatStart is { } chatStart && error is "consent_required" or "access_denied")
            {
                var again = await BeginAsync(chatStart with { RequestChatPass = false }, ct).ConfigureAwait(false);
                if (again is { Outcome: TuvimaIdSignInBeginOutcomes.Started, AuthorizationUrl: not null, BrowserBinding: not null })
                {
                    return new TuvimaIdSignInCompletion(TuvimaIdSignInCompleteOutcomes.RetryWithoutChat, null, Retry: again);
                }
            }

            return CompletionForCallbackError(error);
        }

        if (string.IsNullOrEmpty(code) || code.Length > 2048)
        {
            return Done(TuvimaIdSignInCompleteOutcomes.StateInvalid, "Tuvima ID's answer could not be used. Start again.");
        }

        string clientId;
        using (var local = await _store.ReadAsync(ct).ConfigureAwait(false))
        {
            if (local.Record is null || (!local.Record.IsLinked && local.Record.DroppedByTuvimaIdAt is null))
            {
                return Done(TuvimaIdSignInCompleteOutcomes.NotLinked, "This server isn't linked to Tuvima ID.");
            }

            if (local.Record.DroppedByTuvimaIdAt is not null)
            {
                return Done(TuvimaIdSignInCompleteOutcomes.UnlinkedByTuvimaId, "This server was unlinked from Tuvima ID.");
            }

            if (local.Key is null)
            {
                return Done(TuvimaIdSignInCompleteOutcomes.NeedsLinkAgain, "This server needs to be linked to Tuvima ID again.");
            }

            clientId = local.Record.ClientId!;
        }

        if (clientId != pending.ClientId)
        {
            return Done(TuvimaIdSignInCompleteOutcomes.StateInvalid, "This server was linked again since that sign-in began. Start again.");
        }

        var found = await _discovery.GetAsync(ct).ConfigureAwait(false);
        if (found.Endpoints is not { } endpoints)
        {
            return Done(TuvimaIdSignInCompleteOutcomes.Unreachable, UnreachableMessage);
        }

        var posted = await PostSignedAsync(
            endpoints.Token,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = pending.RedirectUri,
                ["code_verifier"] = pending.CodeVerifier,
            },
            endpoints,
            ct).ConfigureAwait(false);
        if (posted.Failure is { } failure)
        {
            return Done(failure, MessageFor(failure));
        }

        var call = posted.Call!;
        if (call.StatusCode >= 500)
        {
            return Done(TuvimaIdSignInCompleteOutcomes.Unreachable, UnreachableMessage);
        }

        if (call.StatusCode != 200 || TuvimaIdJson.String(call.Body, "id_token") is not { Length: > 0 } idToken)
        {
            // The same plan, link and person checks run again when the code is exchanged (contract 4.6); a refusal here reads as a refusal.
            _logger.LogWarning("Tuvima ID did not exchange the sign-in code ({Status}, {Code}).", call.StatusCode, call.ErrorCode);
            return Done(TuvimaIdSignInCompleteOutcomes.Denied, DeniedMessage);
        }

        // Only the ID token is read, and, when this sign-in asked for `rooms`, the chat pass (contract 14.4). Any other access token and any refresh
        // token in the answer is ignored and never kept (contract 4.5, rule 6). The pass is handed on in memory and never stored or logged.
        var check = await _validator.ValidateAsync(idToken, endpoints, clientId, pending.Nonce, ct).ConfigureAwait(false);
        if (check.Claims is not { } claims)
        {
            _logger.LogWarning("A Tuvima ID token failed a check ({Reason}).", check.Reason);
            return check.Reason == "jwks_unreachable"
                ? Done(TuvimaIdSignInCompleteOutcomes.Unreachable, UnreachableMessage)
                : Done(TuvimaIdSignInCompleteOutcomes.InvalidToken, "Tuvima ID's answer could not be checked, so nobody was signed in. Try again, or use your Library sign-in.");
        }

        // An emailed invitation (contract 4.5 rule 3): Tuvima ID answers with the same reference only when the signed-in person's verified email is the one it
        // was sent to. Without it nothing is linked and the invitation is not used up. A link or QR invitation carries no reference and needs none.
        if (pending.InviteRef is { } sentRef
            && !string.Equals(sentRef, claims.InviteRef, StringComparison.Ordinal))
        {
            return Done(
                TuvimaIdSignInCompleteOutcomes.InvitationEmailMismatch,
                "This invitation was sent to a different email address. Sign in with that Tuvima ID, or ask the owner for a new invitation.");
        }

        return new TuvimaIdSignInCompletion(
            TuvimaIdSignInCompleteOutcomes.Verified,
            null,
            new TuvimaIdVerifiedSignIn(
                pending.Purpose, pending.AccountId, pending.SessionId, endpoints.Issuer.AbsoluteUri, claims.Subject,
                claims.Name, claims.Mfa, pending.ReturnPath, pending.InvitationCode),
            pending.ChatStart is null ? null : ReadChatPass(call.Body));
    }

    /// <summary>
    /// The chat pass out of the token answer, only when it is an access token whose scope names <c>rooms</c> and that still has time left. Anything else
    /// (no token, another scope, a token with no usable life, an odd shape) is no pass: sign-in goes on without chat.
    /// </summary>
    private TuvimaIdChatPass? ReadChatPass(string? body)
    {
        if (TuvimaIdJson.String(body, "access_token") is not { Length: > 0 and <= MaxChatPassLength } token
            || token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            || TuvimaIdJson.String(body, "scope") is not { } scope
            || !scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("rooms", StringComparer.Ordinal))
        {
            return null;
        }

        var life = TuvimaIdJson.Int(body, "expires_in") is { } seconds ? TimeSpan.FromSeconds(seconds) : ChatPassLife;
        if (life <= TimeSpan.Zero)
        {
            return null;
        }

        return new TuvimaIdChatPass(token, _clock.GetUtcNow() + (life > ChatPassLife ? ChatPassLife : life));
    }

    // ---- shared pieces ----------------------------------------------------------------------------------------------------------------

    private readonly record struct SignedPost(TuvimaIdCallResult? Call, string? Failure);

    /// <summary>
    /// Posts a form signed with the server's key to the pushed-request or token endpoint, with a new assertion (a new <c>jti</c>) for every call.
    /// When Tuvima ID answers <c>invalid_client</c>, the server's own token path (which knows about an unfinished key rotation, a clock that is
    /// off, and an unlink) is asked once what is wrong, and the call is made once more only when that path finds nothing wrong.
    /// </summary>
    private async Task<SignedPost> PostSignedAsync(Uri endpoint, Dictionary<string, string> fields, TuvimaIdEndpoints endpoints, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            string clientId;
            string assertion;
            using (var local = await _store.ReadAsync(ct).ConfigureAwait(false))
            {
                if (local.Record is not { IsLinked: true } record)
                {
                    return new SignedPost(null, TuvimaIdSignInBeginOutcomes.NotLinked);
                }

                if (local.Key is null)
                {
                    return new SignedPost(null, TuvimaIdSignInBeginOutcomes.NeedsLinkAgain);
                }

                clientId = record.ClientId!;
                assertion = TuvimaIdJose.CreateClientAssertion(local.Key, clientId, endpoints.Issuer.AbsoluteUri, _clock.GetUtcNow());
            }

            var form = new Dictionary<string, string>(fields, StringComparer.Ordinal)
            {
                ["client_id"] = clientId,
                ["client_assertion_type"] = TuvimaIdJose.AssertionType,
                ["client_assertion"] = assertion,
            };
            var call = await PostFormAsync(endpoint, form, ct).ConfigureAwait(false);
            if (call.Outcome != TuvimaIdCallOutcome.Completed)
            {
                return new SignedPost(null, TuvimaIdSignInBeginOutcomes.Unreachable);
            }

            if (call.StatusCode != 401 || call.ErrorCode != "invalid_client" || attempt == 1)
            {
                return new SignedPost(call, null);
            }

            var settled = await _serverClient.GetAsync("me", ct).ConfigureAwait(false);
            var failure = settled.Outcome switch
            {
                TuvimaIdCallOutcome.Completed => null,
                TuvimaIdCallOutcome.UnlinkedByTuvimaId => TuvimaIdSignInBeginOutcomes.UnlinkedByTuvimaId,
                TuvimaIdCallOutcome.ClockOff => TuvimaIdSignInBeginOutcomes.ClockOff,
                TuvimaIdCallOutcome.NotLinked => TuvimaIdSignInBeginOutcomes.NotLinked,
                TuvimaIdCallOutcome.NeedsLinkAgain => TuvimaIdSignInBeginOutcomes.NeedsLinkAgain,
                _ => TuvimaIdSignInBeginOutcomes.Unreachable,
            };
            if (failure is not null)
            {
                return new SignedPost(null, failure);
            }
        }

        return new SignedPost(null, TuvimaIdSignInBeginOutcomes.Unreachable);
    }

    private async Task<TuvimaIdCallResult> PostFormAsync(Uri target, IReadOnlyDictionary<string, string> form, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new FormUrlEncodedContent(form) };
            var client = _httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, (int)response.StatusCode, string.IsNullOrEmpty(text) ? null : text, response.Headers.Date);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("A sign-in call to Tuvima ID failed ({Reason}).", ex.HttpRequestError);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("A sign-in call to Tuvima ID timed out.");
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
    }

    private async Task<string?> ReadClientIdAsync(CancellationToken ct)
    {
        using var local = await _store.ReadAsync(ct).ConfigureAwait(false);
        return local.Record?.ClientId;
    }

    private static string? Validate(TuvimaIdSignInStart start)
    {
        if (start.Purpose is not ("sign_in" or "link" or "invitation"))
        {
            return "The sign-in kind is not valid.";
        }

        if (start.Purpose == "invitation" && (string.IsNullOrWhiteSpace(start.InvitationCode) || start.InvitationCode.Length > 64))
        {
            return "The invitation is not valid.";
        }

        if (start.InviteRef is { } reference && (start.Purpose != "invitation" || !IsPlainReference(reference)))
        {
            return "The invitation is not valid.";
        }

        if (start.Purpose == "link" && (start.AccountId is null || start.SessionId is null))
        {
            return "Linking needs you to be signed in.";
        }

        if (start.ReturnPath is { } path
            && (path.Length is 0 or > MaxReturnPathLength || path[0] != '/' || path.StartsWith("//", StringComparison.Ordinal)
                || path.StartsWith("/\\", StringComparison.Ordinal) || path.Any(char.IsControl)))
        {
            return "The page to return to is not valid.";
        }

        if (Clean(start.ProfileName) is { } name && (name.Length > MaxProfileNameLength || name.Any(char.IsControl)))
        {
            return "The profile name must be 1 to 40 characters.";
        }

        return null;
    }

    // A reference is plain url-safe text (for example inv_ and letters or digits), so nothing odd is ever put in the signed request.
    private static bool IsPlainReference(string value) =>
        value.Length is > 0 and <= 100 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static TuvimaIdSignInCompletion CompletionForCallbackError(string error) => error switch
    {
        "temporarily_unavailable" or "server_error" => Done(TuvimaIdSignInCompleteOutcomes.Unreachable, UnreachableMessage),
        _ => Done(TuvimaIdSignInCompleteOutcomes.Denied, DeniedMessage),
    };

    private const string UnreachableMessage = "Tuvima ID can't be reached right now. Your Library sign-in still works.";

    private const string DeniedMessage = "Tuvima ID didn't let this sign-in through. Use your Library sign-in, or ask the owner of this server.";

    private static string MessageFor(string outcome) => outcome switch
    {
        TuvimaIdSignInCompleteOutcomes.NotLinked => "This server isn't linked to Tuvima ID.",
        TuvimaIdSignInCompleteOutcomes.NeedsLinkAgain => "This server needs to be linked to Tuvima ID again.",
        TuvimaIdSignInCompleteOutcomes.UnlinkedByTuvimaId => "This server was unlinked from Tuvima ID.",
        TuvimaIdSignInCompleteOutcomes.ClockOff => "This computer's clock is off, so Tuvima ID can't check this server. Fix the date and time on this computer, then try again.",
        _ => UnreachableMessage,
    };

    private static TuvimaIdSignInCompletion Done(string outcome, string? message) => new(outcome, message);

    private static BeginTuvimaIdSignInResponse Begin(string outcome, string? message) => new() { Outcome = outcome, Message = message };

    private BeginTuvimaIdSignInResponse FromSharedFailure(string failure) =>
        failure == TuvimaIdSignInBeginOutcomes.Unreachable ? NoteUnreachable() : Begin(failure, MessageFor(failure));

    private BeginTuvimaIdSignInResponse FromReturnAddressFailure(TuvimaIdReturnAddressOutcome failure) => failure switch
    {
        TuvimaIdReturnAddressOutcome.ComingSoon => Begin(TuvimaIdSignInBeginOutcomes.ComingSoon, "Tuvima ID is coming soon."),
        TuvimaIdReturnAddressOutcome.NotLinked => FromSharedFailure(TuvimaIdSignInBeginOutcomes.NotLinked),
        TuvimaIdReturnAddressOutcome.NeedsLinkAgain => FromSharedFailure(TuvimaIdSignInBeginOutcomes.NeedsLinkAgain),
        TuvimaIdReturnAddressOutcome.UnlinkedByTuvimaId => FromSharedFailure(TuvimaIdSignInBeginOutcomes.UnlinkedByTuvimaId),
        TuvimaIdReturnAddressOutcome.ClockOff => FromSharedFailure(TuvimaIdSignInBeginOutcomes.ClockOff),
        TuvimaIdReturnAddressOutcome.Rejected => Begin(TuvimaIdSignInBeginOutcomes.Rejected, "Tuvima ID did not accept this server's addresses. Try again in a moment."),
        _ => NoteUnreachable(),
    };

    private BeginTuvimaIdSignInResponse NoteUnreachable()
    {
        Interlocked.Exchange(ref _unreachableUntilTicks, (_clock.GetUtcNow() + UnreachableWait).UtcTicks);
        return Unreachable(UnreachableWait);
    }

    private TimeSpan? WaitRemaining()
    {
        var until = new DateTimeOffset(Interlocked.Read(ref _unreachableUntilTicks), TimeSpan.Zero);
        var left = until - _clock.GetUtcNow();
        return left > TimeSpan.Zero && Interlocked.Read(ref _unreachableUntilTicks) != 0 ? left : null;
    }

    private static BeginTuvimaIdSignInResponse Unreachable(TimeSpan wait) => new()
    {
        Outcome = TuvimaIdSignInBeginOutcomes.Unreachable,
        Message = UnreachableMessage,
        RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)),
    };

    private void Purge(DateTimeOffset now)
    {
        foreach (var expired in _pending.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToList())
        {
            _pending.TryRemove(expired, out _);
        }

        // A flood of started sign-ins cannot grow this without bound: the oldest are let go first.
        // Another request may empty the list between the count and the pick, so the pick works on a snapshot and may find nothing.
        while (_pending.Count >= MaxPending)
        {
            var oldest = _pending.ToArray().OrderBy(pair => pair.Value.ExpiresAt).Select(pair => pair.Key).FirstOrDefault();
            if (oldest is null)
            {
                break;
            }

            _pending.TryRemove(oldest, out _);
        }
    }

    private static string RandomToken(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
