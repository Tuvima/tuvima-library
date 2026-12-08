using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.TuvimaId;

/// <summary>
/// The wire contract for signing in with Tuvima ID (spec tuvima-id-sign-in, ID-WP2). Only the Dashboard's service credential may call these
/// Engine actions (like the other sign-in actions). Nothing here ever carries the server's key, a Tuvima token, an authorization code the
/// Engine has already used, the person's private Tuvima id (<c>sub</c>) or the server's hidden Tuvima address.
/// </summary>
public static class TuvimaIdSignInRoutes
{
    /// <summary>Engine action: starts a sign-in (never a link) and returns the address to send the browser to.</summary>
    public const string Begin = "/auth/tuvima/begin";

    /// <summary>
    /// Engine action: starts linking Tuvima ID to the signed-in person's profile. It always needs the person's live account session and a recent
    /// sign-in, whatever the request says, and returns the address to send the browser to.
    /// </summary>
    public const string BeginLink = "/auth/tuvima/link/begin";

    /// <summary>
    /// Engine action: starts a Tuvima ID sign-in from an invitation (spec tuvima-id-sign-in, ID-WP4). The invitation was made for one profile and its
    /// code is Library's own proof (contract 7.1), so nothing about the person is looked up. Nothing is used up here.
    /// </summary>
    public const string BeginInvitation = "/auth/tuvima/invitation/begin";

    /// <summary>
    /// Engine action: links the person's Tuvima ID to the invited profile's household, then uses the invitation up and opens their session, from the
    /// one-time ticket an invitation sign-in produced. The request is an <c>ExternalSessionRequest</c>.
    /// </summary>
    public const string AcceptInvitation = "/auth/tuvima/invitation/accept";

    /// <summary>Engine action: finishes a sign-in from what Tuvima ID sent to the callback.</summary>

    public const string Complete = "/auth/tuvima/complete";

    /// <summary>
    /// The fixed return path on this server's own address (contract 3.2). The Dashboard serves it; it is the same for every self-hosted app.
    /// </summary>
    public const string CallbackPath = "/auth/tuvima/callback";

    /// <summary>The provider kind written to the external sign-in record for a Tuvima ID sign-in.</summary>
    public const string Provider = "tuvima_id";
}

/// <summary>What <see cref="BeginTuvimaIdSignInResponse.Outcome"/> can be.</summary>
public static class TuvimaIdSignInBeginOutcomes
{
    /// <summary>Send the browser to <see cref="BeginTuvimaIdSignInResponse.AuthorizationUrl"/>.</summary>
    public const string Started = "started";

    public const string ComingSoon = "coming_soon";
    public const string NotLinked = "not_linked";

    /// <summary>The link record is here but this computer no longer holds the server's key.</summary>
    public const string NeedsLinkAgain = "needs_link_again";

    /// <summary>Tuvima ID let go of this server ("Unlinked from Tuvima ID").</summary>
    public const string UnlinkedByTuvimaId = "unlinked_by_tuvima_id";

    /// <summary>Tuvima ID can't be reached right now. <see cref="BeginTuvimaIdSignInResponse.RetryAfterSeconds"/> says when to try again.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>This computer's clock differs from Tuvima ID's, so Tuvima ID refuses the server's signed request.</summary>
    public const string ClockOff = "clock_off";

    /// <summary>The address the browser used is not one of this server's registered return addresses, so Tuvima ID would refuse it.</summary>
    public const string AddressNotRegistered = "address_not_registered";

    /// <summary>The request was not usable (a bad return path or profile name, or a link without a live session).</summary>
    public const string BadRequest = "bad_request";

    /// <summary>Tuvima ID refused the pushed request (for example the plan is paused or the app is not live).</summary>
    public const string Rejected = "rejected";

    /// <summary>The invitation code is wrong, used or expired (the same plain answer for all three, so a guess learns nothing).</summary>
    public const string InvitationInvalid = "invitation_invalid";
}

/// <summary>
/// Starts a Tuvima ID sign-in (<see cref="TuvimaIdSignInRoutes.Begin"/>) or a link (<see cref="TuvimaIdSignInRoutes.BeginLink"/>). The request
/// carries no purpose: which action it is sent to alone decides, so nothing a caller types can turn a sign-in into a link or skip the link's
/// session checks. The profile name travels to Tuvima ID inside the server's own pushed request, never in a browser address. Library never sends an
/// email to Tuvima ID (spec sign-in-without-email D3): a Tuvima ID covers a household and is linked by a local sign-in, never by an email match.
/// </summary>
public sealed class BeginTuvimaIdSignInRequest
{
    /// <summary>
    /// The origin the browser is using to reach this server, for example <c>http://library.local:5016</c>. The Engine adds the fixed callback path and
    /// requires the result to be one of the return addresses it registered.
    /// </summary>
    [JsonPropertyName("callback_origin")]
    public string CallbackOrigin { get; init; } = string.Empty;

    /// <summary>A path on this server to land on afterwards. Starts with a single slash. Optional.</summary>
    [JsonPropertyName("return_path")]
    public string? ReturnPath { get; init; }

    /// <summary>The Library profile name to show on Tuvima ID for this server, the profile of the person linking the household (1 to 40 characters). Optional.</summary>
    [JsonPropertyName("profile_name")]
    public string? ProfileName { get; init; }
}

public sealed class BeginTuvimaIdSignInResponse
{
    /// <summary>One of <see cref="TuvimaIdSignInBeginOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = TuvimaIdSignInBeginOutcomes.Started;

    /// <summary>Where to send the browser. Only with <c>started</c>; it holds nothing but the server's client id and a one-time request reference.</summary>
    [JsonPropertyName("authorization_url")]
    public string? AuthorizationUrl { get; set; }

    /// <summary>
    /// A secret for this browser only. The Dashboard keeps it in an HTTP-only cookie and gives it back when finishing, so a sign-in that was
    /// started in one browser cannot be finished in another.
    /// </summary>
    [JsonPropertyName("browser_binding")]
    public string? BrowserBinding { get; set; }

    [JsonPropertyName("expires_at")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>With <c>unreachable</c>: how many seconds to wait before trying again.</summary>
    [JsonPropertyName("retry_after_seconds")]
    public int? RetryAfterSeconds { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

/// <summary>
/// Starts a Tuvima ID sign-in from an invitation (<see cref="TuvimaIdSignInRoutes.BeginInvitation"/>). The answer is a <see cref="BeginTuvimaIdSignInResponse"/>.
/// The invited profile's own name is what goes to Tuvima ID (the Engine looks it up); nothing the browser sends can change it.
/// </summary>
public sealed class BeginTuvimaIdInvitationRequest
{
    /// <summary>The invitation code, as the person was given it.</summary>
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("callback_origin")]
    public string CallbackOrigin { get; init; } = string.Empty;

    [JsonPropertyName("return_path")]
    public string? ReturnPath { get; init; }

    /// <summary>
    /// The <c>tuvima_invite</c> reference that came back with an emailed invitation (contract 7.2), when there was one. Tuvima ID checks it inside the
    /// pushed request; the Engine only passes it on and then requires the matching claim in the ID token. Optional.
    /// </summary>
    [JsonPropertyName("invite_ref")]
    public string? InviteRef { get; init; }

    /// <summary>Where the browser's own request came from (home network or not), set by the Dashboard; the Engine turns an outside invitation away while away-from-home access is off.</summary>
    [JsonPropertyName("original_client_ingress")]
    public string OriginalClientIngress { get; init; } = MediaEngine.Contracts.Authentication.ClientIngressValues.Remote;
}

/// <summary>What Tuvima ID sent to the callback, plus this browser's binding secret.</summary>
public sealed class CompleteTuvimaIdSignInRequest
{
    [JsonPropertyName("state")]
    public string State { get; init; } = string.Empty;

    [JsonPropertyName("code")]
    public string? Code { get; init; }

    /// <summary>The <c>error</c> Tuvima ID sent instead of a code (for example <c>access_denied</c>).</summary>
    [JsonPropertyName("error")]
    public string? Error { get; init; }

    [JsonPropertyName("browser_binding")]
    public string BrowserBinding { get; init; } = string.Empty;
}

/// <summary>What <see cref="CompleteTuvimaIdSignInResponse.Outcome"/> can be.</summary>
public static class TuvimaIdSignInCompleteOutcomes
{
    /// <summary>Tuvima ID's answer checked out. Read <see cref="CompleteTuvimaIdSignInResponse.TransactionTicket"/> and <see cref="CompleteTuvimaIdSignInResponse.Person"/>.</summary>
    public const string Verified = "verified";

    /// <summary>The sign-in is unknown, ran out, was already used, or was started in another browser.</summary>
    public const string StateInvalid = "state_invalid";

    /// <summary>Tuvima ID refused (access denied: the plan is paused, the person removed this server, and so on).</summary>
    public const string Denied = "denied";

    /// <summary>Tuvima ID's token did not pass a check (signature, issuer, audience, expiry or nonce).</summary>
    public const string InvalidToken = "invalid_token";

    public const string Unreachable = "unreachable";
    public const string ClockOff = "clock_off";
    public const string NotLinked = "not_linked";
    public const string NeedsLinkAgain = "needs_link_again";
    public const string UnlinkedByTuvimaId = "unlinked_by_tuvima_id";
    public const string ComingSoon = "coming_soon";

    /// <summary>
    /// The sign-in was for an emailed invitation and Tuvima ID did not return the matching <c>tuvima_invite</c> claim: the person signed in with a Tuvima ID
    /// whose verified email is not the one the invitation was sent to (contract 4.5 rule 3). Nothing was linked and the invitation was not used up.
    /// </summary>
    public const string InvitationEmailMismatch = "invitation_email_mismatch";

    /// <summary>
    /// Tuvima ID would not take the request for the chat pass (<c>rooms</c>) on this sign-in (<c>consent_required</c> or <c>access_denied</c>), so the Engine
    /// started the same sign-in once more without <c>rooms</c>: ordinary sign-in never breaks over chat (spec watch-together-v4 D28). Send the browser to
    /// <see cref="CompleteTuvimaIdSignInResponse.AuthorizationUrl"/> with the new <see cref="CompleteTuvimaIdSignInResponse.BrowserBinding"/>. It happens at most once per sign-in.
    /// </summary>
    public const string RetryWithoutChat = "retry_without_chat";
}

/// <summary>
/// The stable <c>code</c> of a refusal at <c>/auth/external-session</c> that is specific to a Tuvima ID sign-in (the problem body also carries
/// plain words in <c>detail</c> that are safe to show to the person).
/// </summary>
public static class TuvimaIdSignInRefusalCodes
{
    /// <summary>An administrator signed in to Tuvima ID without two-step (<c>tuvima_mfa</c> not true), which never opens an administrator's session (spec amendment A2).</summary>
    public const string AdministratorNeedsTwoStep = "administrator_needs_two_step";
}

/// <summary>Whether the signing-in person's private id is already linked to a household on this server (spec sign-in-without-email D3).</summary>
public static class TuvimaIdPersonStates
{
    /// <summary>Already linked to a household: <c>external-session</c> (sign-in) will start a session on that household's linking profile, and the household's profile choice follows.</summary>
    public const string Known = "known";

    /// <summary>Not seen before. Nothing was created; an invitation or a one-time local sign-in has to link it.</summary>
    public const string Unknown = "unknown";
}

public sealed class CompleteTuvimaIdSignInResponse
{
    /// <summary>One of <see cref="TuvimaIdSignInCompleteOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = TuvimaIdSignInCompleteOutcomes.Verified;

    /// <summary>One-time ticket for <c>/auth/external-session</c> (sign in) or <c>/auth/external-link</c> (link). Only with <c>verified</c>.</summary>
    [JsonPropertyName("transaction_ticket")]
    public string? TransactionTicket { get; set; }

    [JsonPropertyName("expires_at")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>The purpose the sign-in was started with.</summary>
    [JsonPropertyName("purpose")]
    public string? Purpose { get; set; }

    /// <summary>One of <see cref="TuvimaIdPersonStates"/>.</summary>
    [JsonPropertyName("person")]
    public string? Person { get; set; }

    /// <summary>True when this sign-in used two-step (a passkey or authenticator). Missing counts as false.</summary>
    [JsonPropertyName("mfa")]
    public bool Mfa { get; set; }

    /// <summary>The path to land on, as given when the sign-in started.</summary>
    [JsonPropertyName("return_path")]
    public string? ReturnPath { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>
    /// The chat pass (contract 14.4): a bearer secret good for a few hours, only with <c>verified</c> and only when the sign-in asked for <c>rooms</c> and Tuvima
    /// ID granted it. The Dashboard keeps it in memory for that browser session alone; it is never stored and never logged anywhere.
    /// </summary>
    [JsonPropertyName("chat_pass")]
    public string? ChatPass { get; set; }

    /// <summary>When <see cref="ChatPass"/> stops working. Only with a pass.</summary>
    [JsonPropertyName("chat_pass_expires_at")]
    public DateTimeOffset? ChatPassExpiresAt { get; set; }

    /// <summary>With <c>retry_without_chat</c>: where to send the browser next. Holds nothing but the server's client id and a one-time request reference.</summary>
    [JsonPropertyName("authorization_url")]
    public string? AuthorizationUrl { get; set; }

    /// <summary>With <c>retry_without_chat</c>: the secret for this browser only, as in <see cref="BeginTuvimaIdSignInResponse.BrowserBinding"/>.</summary>
    [JsonPropertyName("browser_binding")]
    public string? BrowserBinding { get; set; }
}

/// <summary>What <see cref="TuvimaIdInvitationResult.Outcome"/> can be (spec tuvima-id-sign-in amendments A7 and A15, contract 7.2).</summary>
public static class TuvimaIdInvitationOutcomes
{
    /// <summary>Tuvima ID accepted the address to mail the invitation to. Whether that address has a Tuvima ID is never learned.</summary>
    public const string Sent = "sent";

    public const string ComingSoon = "coming_soon";
    public const string NotLinked = "not_linked";
    public const string NeedsLinkAgain = "needs_link_again";
    public const string UnlinkedByTuvimaId = "unlinked_by_tuvima_id";

    /// <summary>Tuvima ID's invitation limits were reached (contract 7.2). <see cref="TuvimaIdInvitationResult.RetryAfterSeconds"/> says when to try again.</summary>
    public const string LimitReached = "limit_reached";

    public const string Unreachable = "unreachable";

    /// <summary>Tuvima ID did not take the request (for example the plan is paused or the server is suspended).</summary>
    public const string Rejected = "rejected";
}

/// <summary>
/// What asking Tuvima ID to email an invitation did. The invitation link and code the administrator was given are the default and stay valid
/// whatever this says. Library keeps no copy of the address; <see cref="MaskedEmail"/> is only for showing next to the invitation.
/// </summary>
public sealed class TuvimaIdInvitationResult
{
    /// <summary>One of <see cref="TuvimaIdInvitationOutcomes"/>.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = TuvimaIdInvitationOutcomes.Sent;

    /// <summary>The address with most of it hidden, for example <c>s***@example.com</c>. Only with <c>sent</c>.</summary>
    [JsonPropertyName("masked_email")]
    public string? MaskedEmail { get; set; }

    /// <summary>When Tuvima ID's copy of the invitation ends (at most 14 days; sooner than Library's own invitation when that lasts longer).</summary>
    [JsonPropertyName("expires_at")]
    public DateTimeOffset? ExpiresAt { get; set; }

    [JsonPropertyName("retry_after_seconds")]
    public int? RetryAfterSeconds { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

/// <summary>What <see cref="TuvimaIdSignInAvailability.Notice"/> can be (spec tuvima-id-sign-in, ID-WP6; contract section 10).</summary>
public static class TuvimaIdAvailabilityNotices
{
    /// <summary>Tuvima ID sign-in is on but the server could not reach Tuvima ID the last time it tried: the button is shown switched off and says so.</summary>
    public const string Unreachable = "unreachable";
}

/// <summary>
/// Whether the "Sign in with Tuvima ID" button should be offered (spec tuvima-id-sign-in, ID-WP6): this server is linked, holds its key, and the plan it last
/// proved allows <c>sign_in</c> (active or in grace). Answered before anyone has signed in, so it carries nothing about the plan, the link or any person, and
/// answering it never calls Tuvima ID. A server that is not linked, whose plan is paused or suspended, or whose plan cannot be checked says
/// <c>available: false</c> and nothing else: the button is simply not there.
/// </summary>
public sealed class TuvimaIdSignInAvailability
{
    [JsonPropertyName("available")]
    public bool Available { get; set; }

    /// <summary>One of <see cref="TuvimaIdAvailabilityNotices"/>, or null when there is nothing to say. Only with <c>available: true</c>.</summary>
    [JsonPropertyName("notice")]
    public string? Notice { get; set; }
}

/// <summary>
/// What the Dashboard's own <c>GET /api/chat/pass</c> answers to the signed-in browser (spec watch-together-v4 D28, contract 14.4): the chat pass from this
/// browser session's Tuvima ID sign-in. The pass is a bearer secret: same-origin, <c>Cache-Control: no-store</c>, never in an address or a log. 204 when there is none.
/// </summary>
public sealed class ChatPassResponse
{
    [JsonPropertyName("pass")]
    public string Pass { get; set; } = string.Empty;

    [JsonPropertyName("expiresAt")]
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// What <c>GET /api/chat/pass/status</c> answers: whether this browser session holds a chat pass, and whether it could be offered "Sign in with Tuvima ID to chat"
/// (signed in with a Library sign-in, no pass yet, Tuvima ID available). It carries no pass and nothing about the person.
/// </summary>
public sealed class ChatPassStatusResponse
{
    [JsonPropertyName("hasPass")]
    public bool HasPass { get; set; }

    [JsonPropertyName("canOffer")]
    public bool CanOffer { get; set; }
}
