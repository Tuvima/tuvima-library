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
    /// Engine action (ID-WP4): starts a Tuvima ID sign-in from an invitation. The Engine sends the email Library holds for the invited profile
    /// (never one the caller typed); a match is what lets the invitation be used. Nothing is used up here.
    /// </summary>
    public const string BeginInvitation = "/auth/tuvima/invitation/begin";

    /// <summary>
    /// Engine action (ID-WP4): uses up the invitation, links the person's Tuvima ID to the invited profile and opens their session, from the
    /// one-time ticket a matching invitation sign-in produced. The request is an <c>ExternalSessionRequest</c>.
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

    /// <summary>The request was not usable (a bad return path, email or profile name, or a link without a live session).</summary>
    public const string BadRequest = "bad_request";

    /// <summary>Tuvima ID refused the pushed request (for example the plan is paused or the app is not live).</summary>
    public const string Rejected = "rejected";

    /// <summary>The invitation code is wrong, used or expired (the same plain answer for all three, so a guess learns nothing).</summary>
    public const string InvitationInvalid = "invitation_invalid";
}

/// <summary>
/// Starts a Tuvima ID sign-in (<see cref="TuvimaIdSignInRoutes.Begin"/>) or a link (<see cref="TuvimaIdSignInRoutes.BeginLink"/>). The request
/// carries no purpose: which action it is sent to alone decides, so nothing a caller types can turn a sign-in into a link or skip the link's
/// session checks. Both the email and the profile name travel to Tuvima ID inside the server's own pushed request, never in a browser address.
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

    /// <summary>
    /// The email the person typed on the sign-in page ("What's your email on this server?", at most 254 characters). Tuvima ID answers only match
    /// or no match. Only a sign-in uses it; a link or an invitation always sends the email the Engine itself holds for the profile, whatever
    /// this says. Optional.
    /// </summary>
    [JsonPropertyName("email_check")]
    public string? EmailCheck { get; init; }
}

/// <summary>Starts a Tuvima ID sign-in from an invitation (<see cref="TuvimaIdSignInRoutes.BeginInvitation"/>). The answer is a <see cref="BeginTuvimaIdSignInResponse"/>.</summary>
public sealed class BeginTuvimaIdInvitationRequest
{
    /// <summary>The invitation code, as the person was given it.</summary>
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("callback_origin")]
    public string CallbackOrigin { get; init; } = string.Empty;

    [JsonPropertyName("return_path")]
    public string? ReturnPath { get; init; }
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
    /// <summary>Tuvima ID's answer checked out. Read <see cref="CompleteTuvimaIdSignInResponse.TransactionTicket"/>, <see cref="CompleteTuvimaIdSignInResponse.Person"/> and <see cref="CompleteTuvimaIdSignInResponse.EmailMatch"/>.</summary>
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
    /// Nobody was linked or signed in: Tuvima ID could not confirm the email Library holds for this profile (it said no match, or gave no answer),
    /// which is needed for an invitation and to trust a link again after <c>email_match_changed</c>. The invitation is not used up.
    /// </summary>
    public const string EmailNotConfirmed = "email_not_confirmed";

    /// <summary>A person already linked here has to be checked again (Tuvima ID said their verified email changed) and this sign-in did not carry a matching email check.</summary>
    public const string EmailCheckNeeded = "email_check_needed";

    /// <summary>The profile the email names is an administrator's and the sign-in did not use two-step, so nothing was linked (spec amendment A2).</summary>
    public const string AdministratorNeedsTwoStep = "administrator_needs_two_step";

    /// <summary>The invitation was wrong, used or expired by the time the sign-in came back.</summary>
    public const string InvitationInvalid = "invitation_invalid";
}

/// <summary>
/// The stable <c>code</c> of a refusal at <c>/auth/external-session</c> that is specific to a Tuvima ID sign-in (the problem body also carries
/// plain words in <c>detail</c> that are safe to show to the person).
/// </summary>
public static class TuvimaIdSignInRefusalCodes
{
    /// <summary>An administrator signed in to Tuvima ID without two-step (<c>tuvima_mfa</c> not true), which never opens an administrator's session (spec amendment A2).</summary>
    public const string AdministratorNeedsTwoStep = "administrator_needs_two_step";

    /// <summary>
    /// Linking a Tuvima ID whose email Tuvima ID did not confirm needs a one-time sign-in with a Library password or passkey (spec amendment A4):
    /// the session that asked was not opened by one. Sign in that way and try again.
    /// </summary>
    public const string LocalSignInNeeded = "local_sign_in_needed";
}

/// <summary>Whether the signing-in person's private id is already linked to a Library profile.</summary>
public static class TuvimaIdPersonStates
{
    /// <summary>Already linked: <c>external-session</c> (sign-in) will start a session with the ticket.</summary>
    public const string Known = "known";

    /// <summary>Not seen before. Nothing was created; an invitation or a local confirmation has to link it (spec ID-WP4).</summary>
    public const string Unknown = "unknown";
}

/// <summary>What Tuvima ID said about the email the server offered (contract 4.2).</summary>
public static class TuvimaIdEmailMatches
{
    public const string Match = "match";
    public const string NoMatch = "no_match";

    /// <summary>No email was offered, or Tuvima ID gave no answer (its limit was reached or the check could not run): ask locally.</summary>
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

    /// <summary>One of <see cref="TuvimaIdEmailMatches"/>.</summary>
    [JsonPropertyName("email_match")]
    public string? EmailMatch { get; set; }

    /// <summary>
    /// True when this sign-in linked the person to the profile that holds the email they typed (Tuvima ID said it is their own verified email).
    /// <see cref="Person"/> is then <c>known</c> and the ticket signs them in. Only a sign-in can do this; it never makes an account or an administrator.
    /// </summary>
    [JsonPropertyName("linked")]
    public bool Linked { get; set; }

    /// <summary>True when this sign-in used two-step (a passkey or authenticator). Missing counts as false.</summary>
    [JsonPropertyName("mfa")]
    public bool Mfa { get; set; }

    /// <summary>The path to land on, as given when the sign-in started.</summary>
    [JsonPropertyName("return_path")]
    public string? ReturnPath { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

/// <summary>What <see cref="TuvimaIdInvitationResult.Outcome"/> can be (spec tuvima-id-sign-in amendments A7 and A11, contract 7.2).</summary>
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
    /// <summary>Tuvima ID sign-in is on but the server could not reach Tuvima ID the last time it tried: the button is shown switched off and says so ("Tuvima ID can't be reached right now. Use your Library sign-in.").</summary>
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

/// <summary>What <see cref="TuvimaIdLapseNoticeResponse.State"/> can be.</summary>
public static class TuvimaIdLapseStates
{
    /// <summary>The plan ended and the 7 days of grace are running.</summary>
    public const string Grace = "grace";

    /// <summary>Grace is over: Tuvima ID sign-in is paused.</summary>
    public const string Paused = "paused";

    public const string Suspended = "suspended";
}

/// <summary>What to tell this one person, once, about Tuvima ID sign-in ending: they sign in only with Tuvima ID and are offered a local password (spec A9/A11, contract 10).</summary>
public sealed class TuvimaIdLapseNoticeResponse
{
    /// <summary>One of <see cref="TuvimaIdLapseStates"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = TuvimaIdLapseStates.Grace;

    /// <summary>The day Tuvima ID sign-in pauses (or paused), when Tuvima ID gave one.</summary>
    [JsonPropertyName("pauses_on")]
    public DateTimeOffset? PausesOn { get; set; }
}

/// <summary>
/// What the signed-in person's own security page needs about Tuvima ID (ID-WP6): whether Tuvima ID can be used on this server, whether this person is
/// already linked, and the lapse notice when they have to be told. Nothing here is a private id, an email or a key.
/// </summary>
public sealed class TuvimaIdAccountResponse
{
    [JsonPropertyName("sign_in")]
    public TuvimaIdSignInAvailability SignIn { get; set; } = new();

    /// <summary>True when this person already has a Tuvima ID sign-in on this server.</summary>
    [JsonPropertyName("linked")]
    public bool Linked { get; set; }

    /// <summary>Set only when this person signs in only with Tuvima ID, the plan is ending or has ended, and they have not been told yet.</summary>
    [JsonPropertyName("lapse_notice")]
    public TuvimaIdLapseNoticeResponse? LapseNotice { get; set; }
}

