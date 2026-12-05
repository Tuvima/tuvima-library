# Tuvima ID and Tuvima Social for self-hosted apps: contract for Tuvima Library (v1)

> **Status:** v1, 2026-12-02; updated 2026-12-03 for Tuvima ID wave 2 (email invitations, item 26 of the log) and for cloud backups (section 15, item 27); updated 2026-12-05 for household linking without emails and the owner's server name (ADR-0431, item 28); updated again 2026-12-05: no kid seats, every profile under a Tuvima ID chats as itself (ADR-0432, item 29). Consolidates contract v0 (2026-11-20) and reply v1.2 (2026-12-01); this file replaces both for Library. Section numbers 0 to 13 are the same as in v0, so citations such as 3.3, 7, 8, 9.2 and 9.3.3 still point to the same topic. Section 0a (how it stays safe) and section 14 (chat) are new.
>
> **How to read the tags.** Each section starts with a one-line tag saying whether Tuvima ID has built it. "Built (Tuvima ID wave 1)" means it is merged and was checked against the code. "Planned" means the contract is settled but the Tuvima side does not exist yet, so build against a fake.
>
> **Decisions behind it:** ADR-0352 to ADR-0354 (linking, plan, domain), ADR-0356 (Trove plans), ADR-0013 (what Tuvima ID and apps each do), ADR-0422 to ADR-0424 (Watch Together, server personas, kid profiles), ADR-0430 (admin sign-in), ADR-0431 (household linking, server name), ADR-0432 (every profile chats as itself). Library's own D1 to D11 and P1 to P5 stand.
>
> **Where it will live:** once accepted, this file moves to `docs/contracts/self-hosted-apps-contract.md` in Tuvima/tuvima-id, with a copy in Tuvima/tuvima-library, and both change together.

## 0. What Tuvima ID and Tuvima Social give any self-hosted app

*Overview. Each row says when it exists in the tag of the section that describes it.*

| Feature | What the app gets | Where |
|---|---|---|
| Linking | The owner links a server by approving a short code on Tuvima ID. The server becomes its own sign-in client with its own key. | Tuvima ID, section 3 |
| Sign-in | Standard OpenID Connect. Each server gets a different private id for the same person, plus the profile name the server itself sends. No email: the server may offer an email it already holds and Tuvima ID only answers "matches" or "doesn't match". | Tuvima ID, section 4 |
| Plan proof | A signed note saying which features this server has and until when. Tuvima ID also enforces it itself. | Tuvima ID, section 6 |
| Invitations | Tuvima ID can send an invitation email for the server. QR and link invitations stay entirely inside the app. | Tuvima ID, section 7 |
| Address and certificate | A fixed address `<label>.<home-domain>` and help getting the server's own certificate. | Tuvima ID, section 8 |
| Connection helper | Tuvima ID tells a friend's device where the server is and, when the home router is closed, passes a few introduction messages so the two connect directly. Tuvima never carries the stream. | Tuvima ID, section 9 |
| Chat | Chat, reactions, typing, who is here and safety tools for a Watch Together session, in a hidden server space and temporary session rooms. | Tuvima Social, section 14 |
| Cloud backups | The app keeps up to 5 sealed backups of its settings in the owner's Tuvima ID, before or without any linked server. Tuvima can't open them. | Tuvima ID, section 15 |

**Ground rules (both sides):**

1. Nothing in Tuvima ID or Tuvima Social is specific to Library. Library is registered as an app of type `self-hosted`; any other app would use the same calls.
2. The server never sends titles, paths, file names, pictures, listening or watching history, library sizes, or what is playing to Tuvima ID or Tuvima Social. Only: the server name the owner typed, software version, its public key, the profile names it shows, an opaque room id it makes, and the calls below.
3. An unlinked server makes **no** network calls to Tuvima (Library A1).
4. Tuvima ID never calls into the home except the one outside reachability check in section 8. Everything else is the server dialling out (polling, or the doorbell connection).
5. Library's local sign-in, home-network profiles and offline use are unchanged (DEC-004).
6. No content ever passes through Tuvima. Streams always run directly between the friend's device and the server.
7. Tuvima ID has no households and stays app-neutral. Library keeps its own households; Tuvima ID sends nothing about families. (Library's D21 wording should change accordingly.)
8. Two services, two jobs (ADR-0013). Tuvima ID handles linking, sign-in, plans, the changes feed, invitations and connections. Tuvima Social handles chat only. Tuvima ID never carries chat; Social never handles sign-in, plans or connections.

**What exists when (Tuvima side build order):**

| Wave | What | Status |
|---|---|---|
| 1 | Tuvima ID: linking, sign-in, plan proof, changes feed | Built, merged |
| 2 | Tuvima ID: email invitations | Built, merged |
| 3 | Tuvima Social: server spaces and rooms. Library chat can be tested at home from here. | Planned, draft |
| 4 | Tuvima ID: `tuvima.app` addresses | Planned, needs a spend yes |
| 5 | Tuvima ID: doorbell and introductions. Away sign-in works from here. | Planned, needs a spend yes |
| Backups | Tuvima ID: cloud backups (ADR-0427), section 15 | Built (tuvima-id #80); live storage needs a set-up step (15.7) |

## 0a. How it stays safe

*Applies to every section. Library's first-use cards should say points 3 and 4 in plain words.*

1. **No media through Tuvima, ever.** Video, audio and Library's own requests run over the direct connection between the friend's app and the server. Tuvima ID passes only a few setup messages (WebRTC offers, answers and path candidates) and runs an address-check (STUN) service. There is no relay (ADR-0353).
2. **The video is end-to-end encrypted.** A direct WebRTC connection is encrypted between its two ends (DTLS); Tuvima never holds the keys. Tuvima ID does pass the connection fingerprints, so the in-channel check of the server's own certificate is **required** (section 9.3.3). That removes any way for a Tuvima-side attacker to sit in the middle.
3. **Chat is not end-to-end encrypted.** This is Tuvima's standing privacy position. Tuvima's service can read chat while it is kept. Kept means: only while the Watch Together session lasts; the room and its messages are deleted when it ends. No history. The only copy that outlives a room is what someone reports to Tuvima staff. Library's first-use card must say this in plain words.
4. **The server never sends content facts.** No titles, files, history, library size, or what is playing, to either service. A room is named by an opaque id the server makes.
5. **The server vouches, Tuvima ID confirms, Social seats.** Social sees the person's private id for the server only while checking a seat, uses it for one yes/no question to Tuvima ID, and never stores it; it never learns their account. Tuvima ID never learns who sat in which room (ADR-0425).
6. **Tuvima ID enforces the plan itself.** A lapsed plan, unlinked or suspended server, removed person or closed account is refused at sign-in, introductions and room access, whatever the server's clock says.
7. **Local sign-in always works.** Tokens are standard signed OpenID Connect tokens checked against published keys, so an outage never locks anyone out of an existing session; admins keep a local password or passkey (D5).

**Privacy line, in short.** Video and audio: end-to-end encrypted, never on Tuvima's servers. Tuvima ID sees: who asked to connect, which server, when, and whether it worked. Chat: not end-to-end encrypted (point 3).

## 1. Names used here

*Reference. Values marked built match Tuvima ID wave 1.*

| Term | Meaning |
|---|---|
| `{ID}` | Tuvima ID issuer URL, exactly as `issuer` in discovery (ends with `/`). Local run: from `tuvima.cmd`. |
| `{SOCIAL}` | Tuvima Social base URL (section 14). Its address will be published with wave 3. |
| App | A product registered with Tuvima ID by Tuvima staff. Library's app client id is `tuvima-library` in the local run (data, not code: Tuvima ID never branches on it); in other environments use the client id shown for Library on Tuvima Developers. Library is registered through the Tuvima Developers portal like any other app, and its feature names (for example `connect`, `watch_chat`, `watch_plus`) are defined there as the app's plan features. |
| Server | One linked installation. Has a `serverId` (UUID) and its own `clientId` (`srv_` + 26 characters). |
| Server key | ES256 (P-256) key pair the server makes at link time. The private key never leaves the server and must be in Library's backup. |
| `sub` | The person's private id for this server: base64url, 43 characters. Different on every server for the same person. Stable while the server stays linked. |
| Profile name | The Library profile name the server sends for a person (1 to 40 characters). Tuvima ID lists it as the person's server persona for that server (ADR-0423). |
| Plan proof | Signed JWT described in section 6. |
| `<home-domain>` | The app's part of tuvima.app, the domain for every app published on Tuvima ID: `library.tuvima.app` (ADR-0353, ADR-0354). Server addresses are `<label>.library.tuvima.app`. Local runs use `library.localtest.me`. The label is 10 characters, never reused. |

## 2. Discovery and endpoints

*Built (Tuvima ID wave 1).*

Everything is read from `{ID}.well-known/openid-configuration`; do not hard-code paths. Expected values:

| Item | Value |
|---|---|
| `authorization_endpoint` | `{ID}connect/authorize` |
| `pushed_authorization_request_endpoint` | `{ID}connect/par` (servers must use it, section 4) |
| `token_endpoint` | `{ID}connect/token` |
| `device_authorization_endpoint` | `{ID}connect/device` (linking; the owner approves the code at `{ID}link`) |
| `end_session_endpoint` | `{ID}connect/logout` |
| `jwks_uri` | ID token signing keys |
| `tuvima_plan_proof_keys_uri` | `{ID}.well-known/plan-proof-keys` (separate key list, same rotation rule as persona passes: re-fetch on an unknown `kid`) |
| `tuvima_servers_api` | `{ID}api/servers/` |
| Supported | `code` flow with PKCE `S256` only; pushed authorization requests for servers; `private_key_jwt` client authentication for servers; client credentials for server tokens; device flow for linking (and TVs later) |

## 3. Linking a server

*Built (Tuvima ID wave 1). The fixed `<label>.<home-domain>` address in 3.2 goes live with wave 4; until then use your own return addresses (3.2).*

### 3.1 Get the owner's approval (device flow, RFC 8628)

1. Server makes its key pair if it has none.
2. `POST {device_authorization_endpoint}` with `client_id=<Library's app client id>&scope=servers:link`.
3. Response has `user_code` (for example `KQ7M-4TXD`; eight characters, no vowels), `verification_uri` (`{ID}link`), `verification_uri_complete`, `expires_in` (600), `interval` (5).
4. The Settings > Security card shows the code, a button that opens `verification_uri_complete` in the browser, and the QR of it for a phone.
5. Server polls `token_endpoint` with `grant_type=urn:ietf:params:oauth:grant-type:device_code`. Standard answers: `authorization_pending`, `slow_down`, `access_denied`, `expired_token`. Success gives a one-time linking token (5 minutes, scope `servers:link`, works for one registration only).

On the Tuvima ID page the owner approves with the app named, not the server (the server name arrives in step 3.2), so the approval page says "Link a new server to your Tuvima ID? You have used 1 of 3." and, if the account has no plan, a Subscribe button instead (ADR-0352, ADR-0356).

**The server's name is the owner's (ADR-0431).** *Planned: small Tuvima ID change.* After the server registers (3.2), Tuvima ID's page asks the owner to name the server, filled in with the `name` the server sent (for example "Faruqi Library"). The owner can rename it later on **Your servers**. Whatever the owner picks reaches the server as a `server_renamed` change (section 5). This is the name people see everywhere the server appears: the sign-in and consent page, invitation emails, their Connected apps list and the chat room heading, the way they see a community's name. Library shows the same name on its card.

### 3.2 Register the server

`POST {ID}api/servers` with `Authorization: Bearer <link token>`:

```json
{
  "name": "Shy's Library",
  "appVersion": "1.4.0",
  "publicKey": { "kty": "EC", "crv": "P-256", "x": "...", "y": "...", "use": "sig", "alg": "ES256" },
  "showOwnerName": true,
  "redirectUris": ["http://library.local:8096/auth/tuvima/callback"]
}
```

`name` is 1 to 60 characters, `appVersion` at most 32. `redirectUris` is optional (see "Return addresses" below).

`201`:

```json
{
  "serverId": "0f8c...",
  "clientId": "srv_01JD...",
  "address": { "hostname": "k7f2q9wd3m.<home-domain>", "publicUrl": null, "mode": "off" },
  "planProof": "<jwt>",
  "redirectUris": [
    "https://k7f2q9wd3m.<home-domain>/auth/tuvima/callback",
    "http://library.local:8096/auth/tuvima/callback"
  ]
}
```

Errors: `402 {"error":"plan_required","subscribeUrl":"..."}`, `409 {"error":"server_limit","limit":3}` (D6), `400` with `bad_key`, `bad_name`, `bad_redirect` or `bad_request`, `403 {"error":"app_unavailable"}` (the app is not live on Tuvima Developers), `401 {"error":"unauthorized"}` (link token missing, used or expired). A request with a bad key, name or return address is refused **before** the linking token is used up, so the owner does not have to start linking again. The redirect path `/auth/tuvima/callback` is fixed for all self-hosted apps.

`showOwnerName`: when true, consent screens and invitation emails say "Owner: <owner's global persona name>"; when false, "the owner of Shy's Library". Changeable later.

**Return addresses.** The fixed `https://<label>.<home-domain>/auth/tuvima/callback` address goes live with the address book (wave 4). Until then, and for home use afterwards, a server can register up to 5 extra return addresses of its own: in the registration body as `"redirectUris": [...]`, or later with `PATCH api/servers/me` body `{"redirectUris": [...]}`. Each must end in `/auth/tuvima/callback`, with no query, fragment or user info, be at most 300 characters, and use `https`, except that plain `http` is allowed for home-network addresses (`localhost`, loopback, private IP ranges, `.local`, `.lan`, `.home.arpa`). This is safe because a sign-in code is useless without the server's own key.

### 3.3 How the server proves who it is

Every call after registration uses a server access token from `token_endpoint`:

```
grant_type=client_credentials
client_id=srv_01JD...
scope=server
client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
client_assertion=<JWT signed with the server key>
```

Every call a linked server makes to `connect/par` and `connect/token` carries a `private_key_jwt` client assertion signed with the server's key (ES256, the key sent at linking or rotated through `POST api/servers/me/keys`). Tuvima ID checks these exactly:

- Header `typ` = `client-authentication+jwt`.
- `aud` = the issuer from discovery, with its trailing slash (for example `https://id.tuvima.com/`). It is **not** the token endpoint address.
- `iss` = `sub` = the server's `clientId`.
- `iat` required; `nbf` optional; `exp` no more than 5 minutes after `iat` and no more than 5 minutes from now. Longer-lived assertions are refused.
- `jti` is required and works **once**. Sending the same assertion twice gets `invalid_client` (HTTP 401). Make a new one for every call.

Tokens last 15 minutes and carry nothing but scope `server`. All `{ID}api/servers/me/...` calls take `Authorization: Bearer <server token>`. The token endpoint answers `invalid_client` when the server has been unlinked (see 3.4 and 5).

### 3.4 Keys, rename, unlink, move

| Call | Use |
|---|---|
| `GET api/servers/me` | The server's own record: `serverId`, `clientId`, `name`, `showOwnerName`, `status` (`linked` or `suspended`), `suspendedReason`, `address`, `redirectUris`. |
| `POST api/servers/me/keys` body `{publicKey}` | Rotate the key (the request is authenticated with the old one). Old key stops working at once. `204`, or `400 bad_key`. |
| `PATCH api/servers/me` body `{name?, showOwnerName?, redirectUris?}` | Rename, change owner-name display, replace the extra return addresses. `204`. A rename by the server itself creates no change event: the server already knows. |
| `PUT api/servers/me/people/{sub}` body `{"name": "..."}` | Tell Tuvima ID the server's current profile name for a person (1 to 40 characters), for example after the profile is renamed in Library. `204`, `400 bad_name`, or `404 not_found` for an unknown `sub`. |
| `DELETE api/servers/me` | Unlink from the server side. Revokes the client, frees the address, ends introductions. Friends' ids for this server are gone for good. |
| Move to a new machine | Restore Library's backup (includes the key). No call needed. A server without its key must be linked again as a new server. |

The owner can also unlink or rename on Tuvima ID's **Your servers** page. A rename reaches the server as a `server_renamed` change. An unlink deletes the server's client at once, so the next server token request fails with `invalid_client`: treat that as "Unlinked from Tuvima ID". There is no `server_unlinked` event.

## 4. Signing people in

*Built (Tuvima ID wave 1); the invitation parameter and claim built in wave 2.*

Standard authorization code flow with PKCE, with the request **pushed** and **signed** by the server.

### 4.1 The request

A linked server **must** use a pushed authorization request (PAR, RFC 9126): `POST {pushed_authorization_request_endpoint}` (`{ID}connect/par`) with the sign-in parameters below and the server's `private_key_jwt` client assertion (3.3). It gets back a `request_uri`, then sends the browser to `{authorization_endpoint}?client_id=<clientId>&request_uri=<request_uri>`. A plain browser-built sign-in link is refused for server clients. This is what makes the email and the profile name "signed by the server": they travel in the server's own authenticated call, never in the browser's address bar.

| Parameter | Value |
|---|---|
| `client_id` | the server's `clientId` |
| client authentication at PAR and token endpoints | `private_key_jwt` as in 3.3 |
| `redirect_uri` | `https://<hostname or custom owner domain>/auth/tuvima/callback` (must be registered, see 3.2) |
| `scope` | `openid profile` |
| `code_challenge_method` | `S256` (required) |
| `state`, `nonce` | required |
| `tuvima_email_check` | optional: an email the app holds for the profile being linked (at most 254 characters). Only honoured inside the pushed request. **Library does not send it** (ADR-0431): Library holds no emails and links only by invitation or a one-time local sign-in (4.3). Kept for other apps. |
| `tuvima_profile_name` | optional: the Library profile name, 1 to 40 characters. Only honoured inside the pushed request. Send the account holder's **own** profile name (the profile that linked), never a household name (ADR-0431). Chat names come from seat tickets, one per profile (14.3). This is the person's server persona: Tuvima ID shows it in their Connected apps list under this server and puts it back in the `name` claim. |
| `tuvima_invite` | Optional, the `ref` of an email invitation (section 7.2). Only honoured inside the pushed request. |
| `prompt` | optional `login` to force a fresh sign-in; `none` gets `consent_required` for a person who has not signed in to this server before |

### 4.2 The ID token

| Claim | Value |
|---|---|
| `iss`, `aud` (= `clientId`), `iat`, `exp`, `nonce`, `auth_time` | standard |
| `sub` | private id for this server (section 1) |
| `name` | the last `tuvima_profile_name` the server sent for this person, if any |
| `tuvima_email_match` | present only when `tuvima_email_check` was sent: `true` only when it equals the account's **verified** Tuvima ID email (case and spaces ignored), otherwise `false`. Missing when the check limit was reached or the check could not run: treat missing as "ask locally". |
| `tuvima_mfa` | `true` when this sign-in used two-step (passkey or authenticator). Grant admin only when present (ADR-0423). |
| `tuvima_invite` | Present only when `tuvima_invite` was sent, the invitation is this server's and still open, and the signed-in account's verified email matches it. The invitation is used up when the server collects its code, so a second sign-in with the same ref gets no claim. |

There is never an `email` claim. Tuvima ID never sends its own email to the server. Limit: 5 email checks per person per server per day, so a server cannot use the check to test other people's emails. An invitation check (`tuvima_invite`) uses one of the same 5; over the limit the claim is simply missing. Tuvima ID does not keep the email it was sent.

### 4.3 How a Tuvima ID gets linked to a Library profile

Library holds no emails (ADR-0431), so it never sends `tuvima_email_check` and never gets `tuvima_email_match` or `email_match_changed`. A Tuvima ID is linked in one of two ways:

1. **From an invitation.** The invitation was made for one profile. A QR or link invitation (7.1) is Library's own proof; an email invitation (7.2) also needs the `tuvima_invite` claim (4.5 rule 3).
2. **With a one-time local sign-in.** The person is already signed in locally and presses "Link Tuvima ID" on their profile, or the sign-in page offers "Sign in with your Library password once to link" after a Tuvima ID sign-in Library doesn't recognise. Otherwise it shows "Ask the owner for an invitation."

Once linked, later sign-ins skip all of this: the server recognises the person by `sub`.

**Households (ADR-0431).** Library may map one `sub` to a household and show its own profile picker after sign-in; Tuvima ID never sees households. Library must record the *linked profile*: the profile whose invitation or local sign-in did the linking, which belongs to the person who owns that Tuvima ID. The profiles under that Tuvima ID each chat as themselves with their own profile name (14.3, ADR-0432). Admin is still only through the linked profile (4.5 rule 5).

### 4.4 First sign-in consent page

The first time a person signs in to a server, Tuvima ID shows "Sign in to <server name>?" with the owner line, what the server gets (a private id, the name it shows for you, and "matches / doesn't match" for an email it already holds) and what it never gets (your email, personas, communities). (The email line reads "If the server already has an email for you...", so it stays true for Library, which sends none.) After that, sign-in goes straight through.

### 4.5 Library rules for sign-in

1. First sign-in with a `sub` Library has not seen: create nothing unless the flow started from a valid Library invitation (D19) or the person confirms once with a local sign-in (4.3). Without either, show "Ask the owner for an invitation."
2. Library sends no email check, so there is no automatic email link (ADR-0431).
3. Email-bound invitations (7.2) need `tuvima_invite` in the ID token matching the stored ref. If it is missing, show "This invitation was sent to a different email address. Sign in with that Tuvima ID, or ask the owner for a new invitation." Do not consume the invitation.
4. Store `sub` against the local account (or the household, with its linked profile) in the existing external logins table, with `iss`. Do not show `sub` anywhere or put it in logs.
5. A Tuvima ID sign-in grants admin only through the linked profile, only when that profile is already an admin on the server (ADR-0430), and only when `tuvima_mfa: true` is present. Picking another profile from a household after a Tuvima ID sign-in never grants admin. Admins still keep a local password or passkey (D5).
6. After the callback Library issues its own session as for any sign-in. Library does not keep Tuvima tokens and does not get refresh tokens.
7. Signing out of Library may call `end_session_endpoint`; it is optional.

### 4.6 When Tuvima ID refuses a sign-in

Tuvima ID shows its own page and Library gets `access_denied` on the callback when: the server is unlinked; the server is suspended; the app is not live on Tuvima Developers; the owner's plan is paused (after `graceUntil`); or the person removed this server. A person who has never signed in to this server is sent to the consent page (4.4) first. The same checks run again when the code is exchanged, because a plan or link may have ended in between.

## 5. Changes feed

*Built (Tuvima ID wave 1). The doorbell prompt to poll arrives with wave 5.*

`GET api/servers/me/changes?after=<cursor>` returns `{ "cursor": "...", "changes": [ ... ], "more": false }`. Poll on start-up, at least every 24 hours, and (from wave 5) when the doorbell sends `{"t":"changes"}`.

| `type` | Fields | Library does |
|---|---|---|
| `person_removed` | `sub` | The person removed this server in Tuvima ID. End sessions that came from that `sub`; keep the local account and its data; unlink the external login. |
| `account_closed` | `sub` | The person's Tuvima ID account was closed. Same as `person_removed`. |
| `email_match_changed` | `sub` | The verified email this server matched has changed (noticed at the person's next Tuvima ID sign-in). Ask for a fresh check or a local confirmation before trusting the email link again. |
| `plan_changed` | none | Fetch a new plan proof. |
| `server_renamed` | `name` | The owner renamed the server on Tuvima ID's Your servers page. Update the card. |
| `server_suspended` | `reason` (plain text for the owner) | Show the reason to admins; ID sign-in and introductions stop. |
| `server_restored` | none | Suspension lifted. |

- Up to 100 changes a call; `"more": true` means call again straight away with the new cursor.
- Changes appear in the feed about 10 seconds after they happen, so none is ever skipped.
- Cursors are opaque and kept 30 days; an expired or unreadable cursor returns `410 {"error":"cursor_expired"}`, after which the server calls without `after` and gets a full snapshot of removed people (as `person_removed` entries) and a fresh cursor.
- **Unlinking:** there is no `server_unlinked` event. When the owner unlinks the server, its client is deleted at once and the next server token request fails with `invalid_client`. Treat that as "Unlinked from Tuvima ID": delete the key, address and plan proof; local accounts keep working.
- There is no `name_changed` event. The server sends names (4.1, 3.4), so Tuvima ID has no name changes to report.

## 6. Plan proof

*Built (Tuvima ID wave 1).*

`GET api/servers/me/plan-proof` returns `{ "planProof": "<jwt>" }`, or `403 {"error":"suspended","reason":"..."}` for a suspended server. Fetch at registration, every 24 hours, and on `plan_changed`.

Header: `{"alg":"ES256","typ":"tuvima-plan+jwt","kid":"..."}`, keys from `tuvima_plan_proof_keys_uri`.

```json
{
  "iss": "{ID}",
  "aud": "srv_01JD...",
  "sub": "0f8c...",
  "v": 1,
  "iat": 1795132800,
  "exp": 1795824000,
  "jti": "7b0e...",
  "status": "active",
  "features": ["sign_in", "connect", "watch_chat", "watch_plus"],
  "limits": { "servers": 3 },
  "paidThrough": "2026-12-20T00:00:00Z",
  "graceUntil": "2026-12-27T00:00:00Z"
}
```

- `sub` is the server's `serverId` and `aud` its `clientId`, so a proof cannot be moved to another server.
- `exp` is 8 days after `iat`, or `graceUntil` if that comes sooner (the proof never outlives the grace). `status` is `active`, `grace` (after `paidThrough`, before `graceUntil`) or `paused`. `paidThrough` and `graceUntil` are left out when the plan has no end date.
- `graceUntil` = `paidThrough` + 7 days (D2, D10).
- `features` always holds `sign_in`. It holds `connect` when the app asked for the connection helper on Tuvima Developers, and the app's own feature keys switched on in its **plan for linked servers** on Tuvima Developers. For Library that plan switches on `watch_chat` (chat and reactions, bundled per Library Q3 A) and `watch_plus` (advanced Watch Together, defined by Library). `limits` holds `servers: 3` plus any numeric limits the app defines. A proof with `status: paused` has an empty `features` list.
- The proof is for the server's screens and its own session rules. **Tuvima ID enforces the same rules at sign-in, introductions and room access**, so a wrong server clock cannot extend anything. Library should still reject a proof whose signature, `aud` or `exp` fails, and then treat the plan as unknown (card: "Can't check your plan right now").
- Library keeps the last good proof until its `exp`, so a Tuvima outage never switches features off early.
- Until payments exist, Tuvima staff grant plans by hand; the proof looks the same.
- This is the one signed note for every paid benefit on Tuvima ID: payments checkout fills it, the developer portal names the features, and the note is the licence (no separate licence keys).

### Subscription and entitlements

- **Plan:** Tuvima Trove Bronze ($2.99 a month or $29 a year, ADR-0356) already includes self-hosted apps for up to 3 servers. Watch Together chat, reactions, away sign-in and advanced Watch Together join Bronze. No new tier. As built, any Trove level the owner holds counts, and the latest end date of those levels is the `paidThrough` date. Everyone using the server needs only a free Tuvima ID.
- **Metering:** none against the subscription. Chat has fixed caps per server instead (section 14.5). Caps may change before beta. Tuvima's total running cost stays about $15 to $20 a month.
- **"Active":** a server's chat space exists while the server is linked and its plan is `active` or `grace`. There is no 10-minute check-in. When the plan pauses or the server is unlinked, the space and all its content are deleted.

## 7. Invitations

*7.1 needs nothing from Tuvima. 7.2 is Built (Tuvima ID wave 2).*

Library's own invitations (profiles, access, expiry, single use) stay the source of truth. Tuvima ID only helps deliver them.

### 7.1 QR code or link (no Tuvima involvement)

`https://<hostname>/invite/<code>`, where `<code>` is at least 128 random bits, single use, Library's usual expiry. Tuvima ID never sees it. Shown as a QR in the Add person flow and as a "Copy link" button. Without remote access on, the link only works on the home network; the Add person screen says so.

### 7.2 By email

*Built (Tuvima ID wave 2). Real sending waits for Tuvima's live email set-up; in the local run the email is written to the log.*

`POST api/servers/me/invitations`:

```json
{ "email": "sam@example.com", "returnPath": "/invite/<code>", "expiresAt": "2026-12-09T21:00:00Z" }
```

- Always `202 {"ref":"inv_...","expiresAt":"..."}`, the same answer and timing whether or not that email has a Tuvima ID. Library must not try to infer anything from it.
- Tuvima ID emails "<owner or 'The owner of Shy's Library'> invited you to Shy's Library" with a button to `{ID}invite/<ref>`. That page shows the server name and owner, lets the person sign in or create an account, then sends them to `https://<hostname><returnPath>?tuvima_invite=<ref>`. Library passes the ref on as the `tuvima_invite` sign-in parameter (4.1), and checks the `tuvima_invite` claim (4.2, 4.5 rule 3).
- Expiry: at most 14 days; `expiresAt` is optional (default and maximum 14 days, a later date is cut to 14 days, anything under 10 minutes away is `400 bad_request`). Tuvima ID keeps the address only until the email has gone (normally about a minute), then only a keyed fingerprint that can't be turned back into it, for the limits below and the sign-in check. The fingerprint goes 30 days after the invitation was made, or when it expires if later.
- `returnPath` must start with a single `/` and have no `#`, spaces or characters outside plain ASCII, at most 300 characters. Bad `email` or `returnPath`: `400 bad_request`.
- The invitation page (`{ID}invite/<ref>`) tells a signed-in person whose verified email is a different address, and offers to sign out and switch. A used, cancelled or expired invitation, or one whose server can't sign people in, shows one "can't be used" page.
- Limits: 20 in any 24 hours and 100 open per server; one per email address per server per 30 days, even if it was cancelled. Over the limit: `429 {"error":"invite_limit","retryAfter":<seconds>}`. Other errors as for every server call: `402 plan_required` (past grace), `403 suspended`, `403 app_unavailable`.
- `DELETE api/servers/me/invitations/{ref}` cancels: `204`, also for an invitation already ended; `404 not_found` for a ref that isn't this server's.
- Library should not store the email after the call returns. The Add person screen may show it masked (`s***@example.com`) next to the invitation.
- Every email has "Don't send me invitations from this server" and "from any server" links; Library never learns who used them (the call still answers `202`).

## 8. Address, direct connection and certificate

*Planned: wave 4 (needs spend approval). Until then the registration answer and `GET api/servers/me` show `"publicUrl": null` and `"mode": "off"`, and servers use their own return addresses (3.2).*

**The address is automatic and hidden (ADR-0426).** Tuvima ID picks a random name per server under the app's part of tuvima.app (for example `k7x2m9q4tz.library.tuvima.app`); the owner never picks, sees or edits it, and it reaches people only inside invite links and QR codes. It is reserved at linking but has no address record until remote access is on and the outside check passes. Tuvima ID creates, updates and deletes one record per server automatically (60-second lifetime; IPv6 too once the outside check passes over it). Records are deleted when remote access is turned off, the plan pauses after grace, or the server is unlinked. The name is kept across switching remote access off and on and across renewal; a name released by unlinking is never reused.

| Call | Use |
|---|---|
| `PUT api/servers/me/remote-access` body `{ "enabled": true, "directPort": 443 }` | Owner switches remote access on (P1: never automatic). `directPort` is the outside port the owner opened, or the one Library mapped with the router's automatic port opening (UPnP or NAT-PMP, where available); omit it when the router stays closed (introductions only). |
| `GET api/servers/me/address` | `{ "hostname", "publicUrl", "mode": "direct" \| "introductions" \| "off", "checkedAt" }` |
| `PUT api/servers/me/acme-challenge` body `{ "value": "..." }` | Tuvima ID publishes the TXT record `_acme-challenge.<hostname>` for 10 minutes so the server can get its certificate by the DNS check. |
| `DELETE api/servers/me/acme-challenge` | Remove it after use. |

How direct is decided:

1. When remote access is on with a `directPort`, Tuvima ID uses the public address it sees the server's calls coming from and asks the server for a fresh check word: `POST api/servers/me/probe` returns `{ "token": "..." }`.
2. The server must answer `GET https://<hostname>:<directPort>/.well-known/tuvima-probe/<token>` with the token as plain text, over its own certificate.
3. Tuvima ID fetches that from outside (the only time Tuvima ID contacts a home). Success: the hostname points at the home address (60-second record life), `mode` = `direct`, `publicUrl` = `https://<hostname>[:port]`, and any browser can reach it. Failure: the hostname has no address record, `mode` = `introductions`: only apps that support section 9 can connect.
4. Tuvima ID re-checks every 15 minutes and when the server's outside address changes (homes' addresses change; this keeps the name pointing at the right place).

Certificates: the server gets its own certificate from Let's Encrypt through the DNS check above, keeps the private key locally, and renews when a third of the lifetime is left. (Library-side ACME client needs its own licence check; Certes is MIT.)

Screens the owner should see, from `mode` and whether introductions have ever worked: "Reachable from anywhere" (`direct`), "Reachable from Tuvima apps only" (`introductions`), "Not reachable from outside" (introductions keep failing; link to the public help page).

## 9. Doorbell and introductions

*Planned: wave 5 (needs spend approval). Away sign-in works from this wave.*

Tuvima ID never carries a stream. When the router is closed, it passes a few messages so the friend's app and the server can open a direct, encrypted WebRTC connection (the open standard video-call apps use: ICE to find a path through both routers, DTLS for encryption, a data channel for the app's own traffic). There is no TURN relay: if no direct path is found, the connection fails and both sides say so.

**Expected success.** Tuvima uses WebRTC ICE with its own STUN service and no TURN. Library's server should also use IPv6 and automatic router port opening (UPnP / NAT-PMP) when available. Expected success is an estimate, not a measurement: published figures for relay-free WebRTC are commonly around 80 to 90% of home connections; shared-address providers fail. Tuvima measures it in beta.

### 9.1 Server side: the doorbell

1. `POST api/servers/me/doorbell-pass` returns `{ "pass": "<jwt, 10 min>", "doorbellUrl": "wss://<ID host>/v1/doorbell" }`. `403 {"error":"connect_not_in_plan"}` or `{"error":"suspended"}` when not allowed.
2. Open a WebSocket to `doorbellUrl`, subprotocol `tuvima-doorbell.v1`, header `Authorization: Bearer <pass>`. Keep it open while remote access is on. WebSocket ping every 30 seconds. On close, reconnect with a new pass: wait 1 s, doubling to at most 5 minutes, with random jitter.
3. Messages (JSON text frames):

| Direction | Message | Meaning |
|---|---|---|
| server → ID | `{"t":"hello","v":1,"app":"tuvima-library","appVersion":"1.4.0"}` | First message. |
| ID → server | `{"t":"ready","iceServers":[{"urls":["stun:stun.<home-domain>:3478"]}]}` | Connected. Use only these address-check servers. |
| ID → server | `{"t":"ring","id":"<intro id>","sub":"<friend's id for this server or null>","inviteRef":"inv_... or null","offer":{"type":"offer","sdp":"..."},"expiresInMs":30000}` | A friend's app wants to connect. `sub` is set when the person has signed in to this server before; `inviteRef` when they came from an email invite; both null when they came from a QR or link invite. |
| server → ID | `{"t":"answer","id":"...","answer":{"type":"answer","sdp":"..."}}` | Accept. |
| server → ID | `{"t":"decline","id":"...","reason":"busy\|not_allowed"}` | Refuse. Declining an unknown `sub` is allowed and recommended for removed people. |
| both | `{"t":"candidate","id":"...","candidate":{...}}` | Extra path details as they are found (trickle ICE). |
| ID → server | `{"t":"changes"}` | Poll the changes feed now. |
| ID → server | `{"t":"drain","reconnectAfterMs":2000}` | Tuvima ID restarting; reconnect. |
| ID → server | `{"t":"suspended","reason":"..."}` | Stop; show the reason to admins. |

### 9.2 Friend side: asking for an introduction

The friend's app (phone, TV, desktop) signs in to Tuvima ID as the app itself: Library's app client id, public client, code flow with PKCE, scope `openid connect` (add `rooms` for chat, section 14). That token is only for introductions and rooms; it is not a sign-in to any server. In wave 1 the app's public client can only ask for linking codes (3.1); the friend-side sign-in arrives with this wave.

| Call | Use |
|---|---|
| `GET {ID}api/connect/servers` | Servers this person has joined: `[{ "serverId", "name", "hostname", "mode" }]`. Shown only to the person, so the app can offer "Your servers". |
| WebSocket `wss://<ID host>/v1/connect`, subprotocol `tuvima-connect.v1`, bearer = that token | Send `{"t":"introduce","hostname":"...","inviteRef":null,"offer":{...}}`; receive `{"t":"answer",...}` or `{"t":"declined","reason":"..."}` or `{"t":"unavailable"}` (server offline, paused or suspended); exchange `candidate` messages as in 9.1. |

Who may ask: a person who has joined the server, holds an email invite to it, or presents the server's hostname from an invite link. Limits: 10 introductions a minute per person, 60 a minute per server. Tuvima ID logs only who asked, which server, when, and whether it connected.

### 9.3 After the connection opens

1. The app and the server talk over a WebRTC data channel. How Library carries its own requests over it is Library's choice.
2. The person still signs in to the server as usual (section 4); the ring's `sub` only decides whether to accept the connection.
3. The connection is encrypted end to end. Tuvima ID passes the connection fingerprints during the introduction, so Library **must** check the server's own certificate inside the channel (required, not optional). This removes any way for a Tuvima-side attacker to sit in the middle. If the check fails, close the channel and show a connection error.
4. Plain web browsers use `publicUrl` when `mode` is `direct`. When it is `introductions`, the Tuvima ID invitation page and the server's address tell browser users to open the Library app.

### 9.4 What the server must do with any outside connection (direct or introduced)

- Treat it as **internet** traffic: home-network no-password profiles and PIN-only profiles are never offered; every route needs sign-in. A Tuvima ID sign-in satisfies the standing rule that outside access needs a password or passkey; the owner still opts in; no-password profiles stay home only.
- Use the friend's address for its own rate limits and sign-in logs.
- Send nothing about content to Tuvima ID. Nothing in sections 8 and 9 carries titles, files or streams.

## 10. Offline and lapse behaviour

*Applies to every wave. Sign-in and plan rows are built; address and introduction rows apply from waves 4 and 5; the chat row from wave 3.*

| Situation | Tuvima does | Library shows and does |
|---|---|---|
| Never linked | Nothing | Today's behaviour, no calls (A1) |
| Linked, all normal | Tuvima ID signs people in; introductions if remote access is on | ID button on the sign-in page |
| Tuvima ID unreachable from the server | (nothing it can do) | Existing sessions stay; ID button says "Tuvima ID can't be reached right now. Use your Library sign-in." Retry every 5 minutes. |
| Tuvima Social unreachable | (nothing it can do) | "Chat is unavailable" and carry on. Library never waits on Social (Library D11). |
| Internet down at home | (nothing) | Home network works as today; remote friends cannot connect |
| Plan in grace (`paidThrough` < now < `graceUntil`) | Still signs in and introduces | Admin card amber line: "Premium ended on <date>. ID sign-in pauses on <date>." |
| Plan paused (after `graceUntil`) | Refuses ID sign-in, introductions and room access; keeps the link, ids and address; deletes the chat space and its content | Card explains; ID button hidden; linked people told once and offered to set a local password (D2, Library Q191; offered at each sign-in during grace, ADR-0431); nothing local deleted |
| Renewed | Everything resumes with the same ids and address | Card back to normal |
| Server suspended by staff | Refuses sign-in and introductions | Admins see the reason |
| Person removed the server, or closed their account | Refuses that person | Ends their ID sessions; local account kept |
| Owner unlinked | Revokes the client, frees the address, deletes the chat space | Card "not linked" (the next server token request returns `invalid_client`); local accounts keep working; linked people need a local sign-in |

### When the owner stops paying

After the 7-day grace: Tuvima ID sign-in to the server stops and people use their local email and password (Library offers linked people a local password before that date); away connection, the tuvima.app address and introductions stop; chat stops and the server space is deleted. Library holds no emails, so it cannot email remote friends a warning: during grace it offers a local password at every Tuvima ID sign-in, and the admin card lists linked people who have not set one. Home use, local accounts and playback keep working. Renewing brings back sign-in, names and the address. When the owner cancels, Tuvima ID lists each linked server and what stops on which date, and reminds them before grace ends. Library's admin card should say the same.

## 11. Errors (all `api/servers/...` calls)

*Built (Tuvima ID wave 1), plus the codes of later waves.*

JSON `{ "error": "<code>", ... }`.

| Code | Status | Meaning |
|---|---|---|
| `plan_required` | 402 | The owner has no plan, or it is past grace. Has `subscribeUrl`. |
| `server_limit` | 409 | The owner already has 3 servers. Has `limit`. |
| `bad_key`, `bad_name`, `bad_redirect`, `bad_request` | 400 | The request body was not usable. Nothing was changed, and a linking token is not used up. |
| `app_unavailable` | 403 | The app is not live on Tuvima Developers. |
| `suspended` | 403 | The server is suspended. Has `reason`. |
| `not_found` | 404 | For example `PUT people/{sub}` with an unknown `sub`. |
| `cursor_expired` | 410 | Changes cursor too old (section 5). |
| `unauthorized` | 401 | Bad, used or expired token. Get a new server token once, then stop. |
| `invite_limit` | 429 | Invitation limits (7.2). Has `retryAfter` in seconds. |
| `connect_not_in_plan` | 403 | *Wave 5.* The server's plan lacks the connection helper. |
| `chat_not_in_plan`, `room_limit` | 403, 429 | *Wave 3.* Chat calls (section 14). |
| `feature_not_in_plan`, `too_large`, `storage_full`, `bad_label`, `empty`, `backups_off` | 403, 413, 409, 400, 400, 503 | Cloud backup calls (section 15.6). |

At the token and PAR endpoints, `invalid_client` (401) means the server is unlinked, or a client assertion was reused or malformed (3.3). `5xx`: retry with backoff, never in a tight loop.

## 12. Testing against Tuvima ID locally

*Wave 1 parts are available now; the local doorbell is Planned: wave 5.*

The local run (`tuvima.cmd start`) includes the app registration for the sample Library app (`tuvima-library`, with `watch_chat`, `watch_plus` and `cloud_backup` switched on in its plan for linked servers, and Azurite for cloud backups, section 15.7), a staff page to grant a plan to a sample account, and from wave 5 a local doorbell and address-check service on `home.localtest.me`. Library's tests should use a fake that follows this contract, plus a few end-to-end checks against the local run. Home-network return addresses (3.2) let a local server sign in before the address book exists.

## 13. Library work packets, updated

*Applies to Library's plan. Packets for later waves are written against the fake until that wave exists.*

| Packet | Change from the draft |
|---|---|
| WP1 Installation identity | Becomes the server key (section 1) and registration (3.2); include the key in backup. |
| WP2 Tuvima ID preset | Discovery-driven; the preset fills `{ID}`, the fixed callback path, pushed requests (PAR) and `private_key_jwt` with one-time `jti` (3.3, 4.1). |
| WP3 Link card | Device-code linking (3.1) instead of a browser redirect, so it works before the server has an address. |
| WP4 Invitation with ID | Email matching and the three ways of linking a profile (4.3); adds the email invitation path (7.2) and the `tuvima_invite` check in wave 2. |
| WP5 Plan proof | Simpler: Tuvima ID enforces, so the proof drives screens and session rules only (section 6). |
| WP6 Sign-in button and offline | Section 10. |
| WP7 TV and native pairing | Device flow on the server's own client, later. |
| **WP8 Remote access (new)** | Remote-access switch, router port mapping (optional), probe answer, certificate, doorbell and WebRTC introductions in the server and in Library's apps (sections 8 and 9), mandatory certificate check (9.3.3), outside-connection rules (9.4). Library's WebRTC library needs a licence check. |
| **WP9 Chat (new, draft)** | Seat tickets, room calls, the chat client in Library's apps and the first-use privacy card (section 14). |

## 14. Chat through Tuvima Social (wave 3, draft)

*Planned: wave 3, draft. Details can change when Tuvima Social is built; this is what Library should plan against.*

### 14.1 Shape

Social endpoints live under `{SOCIAL}api/spaces/` and a live connection `wss://<social host>/v1/rooms`. The server authenticates with a Tuvima ID server token whose audience is Social (scope `server rooms`, same `private_key_jwt` as 3.3). Social checks the token's `watch_chat` feature (section 6). Library therefore keeps two connections: one to Tuvima ID, one to Tuvima Social, only for chat.

### 14.2 Server calls

| Call | Use |
|---|---|
| `POST api/spaces/me/rooms` body `{ "roomKey": "<opaque, server-made>", "closeAfterMinutes": 360 }` | Open a room for a session. Returns `{ "roomId" }`. `403 {"error":"chat_not_in_plan"}` when not allowed; `429 {"error":"room_limit"}` over the cap. |
| `DELETE api/spaces/me/rooms/{roomId}` | Close the room. Messages are deleted within 10 minutes. Rooms also close by themselves at `closeAfterMinutes` (max 24 hours). |
| `POST api/spaces/me/rooms/{roomId}/removals` body `{ "seat": "<seat id>" }` | Remove a person from the room now (for example their profile left the session). |
| `POST api/spaces/me/removals` body `{ "sub": "<server's private id>" }` | Owner removes a person from the whole space. Social asks Tuvima ID to translate; the person can't rejoin any room on this server until the owner undoes it. |

### 14.3 Seat tickets (made by the server, never by Tuvima)

A JWT signed with the server key: `{ "iss": "<clientId>", "aud": "{SOCIAL}", "room": "<roomId>", "sub": "<the Tuvima ID's private id for this server>", "name": "<Library profile name>", "seat": "<random>", "exp": iat+120 }`.

**One seat per profile (ADR-0432).** A Tuvima ID can hold several Library profiles on a server (for example "Shy", "Mary", "Bob"). The server gives a seat ticket to each profile in the session that can access the title and has chat on, carrying the `sub` of the Tuvima ID the profile sits under and the profile's own `name`, which Social shows in the room (ADR-0423). There are no kid seats and no `kid` flag: if a profile can access the title, it can chat; Library decides what each profile can access. Only profiles the server vouches for get a seat ticket: a Tuvima ID with no profile on the server gets none (Library Watch Together v1 D2).

### 14.4 App side

1. The app signs in to Tuvima ID as Library's app (9.2) with scope `openid connect rooms`.
2. It opens `wss://<social host>/v1/rooms` with that token and sends `{"t":"join","ticket":"<seat ticket>"}`.
3. Social asks Tuvima ID one question: does this ticket's `sub` for this server belong to the signed-in account? Tuvima ID answers yes or no. Every seat gets this check. Social never stores the `sub`, and the question never includes the room. Every profile in a room counts toward the 25 people per room. Library's browser Dashboard does not sign in as `tuvima-library`: it gets a short-lived chat pass through the person's Tuvima ID sign-in to their server (shape to follow in the wave 3 design, ADR-0425).
4. Messages, both directions: `{"t":"say","text":"..."}`, `{"t":"react","r":"laugh|wow|heart|sad"}` (four reactions, final names follow Library's mock-up), `{"t":"typing"}`, `{"t":"block","who":"<seat>"}`, `{"t":"mute","who":"<seat>"}`, `{"t":"report","messageId":"...","reason":"..."}`. Social sends `said`, `reacted`, `typing`, `here` (who is here: seat, name, joined), `left`, `removed`, `closed`, `unavailable`.
5. Text is plain text only. Social strips formatting; links are shown as text and never open automatically.
6. If Social cannot be reached, Library shows "Chat is unavailable" and carries on. Library never waits on Social (Library D11).

### 14.5 Caps, keeping and moderation

- **Fixed caps per server:** 3 open rooms, 25 people per room, 500 characters per message, 1 message a second per person, reactions limited to 5 a second per person. Caps may change before beta.
- **What Social keeps:** the room, the seat list (space persona, name, seat), and messages until the room closes. Reports copy the reported messages and a few before them to Tuvima's staff report store. Chat is not end-to-end encrypted (0a, point 3).
- **Names:** the chat name is the person's Library profile name on each server, not one identity across servers. Tuvima ID lists it as their server persona for that Tuvima Library server (not a community).
- **Moderation:** the owner runs their space. Removing from one room is per seat (one profile); removing from the whole space is per `sub`, so it removes every profile under that Tuvima ID. Reports and blocks name the profile and reach the Tuvima ID behind it (ADR-0432); everyone can block and mute; threats and illegal content go to Tuvima staff, as for private messages.
- **Hidden space:** a server's chat space is never listed, searchable or shown in Tuvima's feeds. It replaces the earlier "temporary community" idea.
- **Children:** a child's profile can chat like any other (ADR-0432). Tuvima will have a lawyer check children's privacy rules before beta (ADR-0424); Library should keep any child-related wording easy to change.

## 15. Cloud backups

*Built (Tuvima ID cloud backup build, ADR-0427 / DEC-443).*

Library seals a small backup of the server's settings and personal state on the owner's computer, with a passphrase the owner chooses, and keeps it in the owner's Tuvima ID account. Tuvima ID never receives the passphrase and cannot open, recover or scan a backup. What it can read: the date, the size and a short label. Tuvima Social never learns a backup exists. Media is out of scope: backups hold settings only (ADR-0353 still applies to media).

### 15.1 The backup sign-in

The Library app signs in **as itself** (Library's app client id, the same public client as linking in 3.1), for the person, with the device flow. It works before any server is linked and is **not** a server link: it never uses one of the 3 server places.

1. `POST {device_authorization_endpoint}` with `client_id=<Library's app client id>&scope=backup offline_access`.
2. Show the code exactly as in 3.1. On `{ID}link` the owner sees "Allow cloud backups": what the app can do (keep up to 5 backups of up to 10 MB, list, download and delete them), that Tuvima can't open them, and that no server place is used. A person without Trove can still approve (so a lapsed owner can restore); the page says backups need Trove. Asking for `backup` together with `servers:link` is refused: ask for one at a time.
3. Poll `token_endpoint` with the device-code grant as in 3.1. Success gives `access_token` (15 minutes, scope `backup offline_access`) and `refresh_token`.
4. Keep the refresh token on the server, sealed like the server key, and use `grant_type=refresh_token&refresh_token=<token>&client_id=<app client id>` for each backup run. Every refresh returns a **new** refresh token: store it before using the access token, and drop the old one. A refresh token stops working after 90 days without use; a re-sent old refresh token is accepted for about 30 seconds (so a lost answer can be retried). After that, re-sending an old one is treated as a stolen token: it is refused **and every refresh token from that sign-in stops working**, so the owner must sign in again. `invalid_grant` means the backup sign-in has ended (the account closed, the app is no longer switched on for backups, or it lapsed from disuse): show "Sign in to Tuvima ID again to keep backing up".
5. The person's id in this token (`sub`) is the app's private id for them, different from every server's `sub`. Library doesn't need to store it.

The backup token works only for the calls in 15.2. It can't register a server or call `api/servers/...`.

### 15.2 Calls

All take `Authorization: Bearer <backup access token>`.

| Call | Body and answer |
|---|---|
| `POST {ID}api/backups?label=<label>` | Body: the sealed bytes, `Content-Type: application/octet-stream`, 1 byte to 10 MB (10,485,760 bytes). `label` is optional, 1 to 40 characters after spaces are tidied (default "Backup"); use a device name such as "Living room PC", never library contents. `201` with `{ "id", "createdAt", "size", "label" }`. When the app already has 5 backups, the oldest is deleted as part of this upload. |
| `GET {ID}api/backups` | `200` with `{ "status": "active" \| "restore_only", "restoreUntil": "<ISO date>" \| null, "usedBytes": <account total, every app>, "limits": { "backupBytes": 10485760, "accountBytes": 52428800, "kept": 5, "labelLength": 40 }, "backups": [ { "id", "createdAt", "size", "label" } ] }`, newest first, this app's backups only. |
| `GET {ID}api/backups/{id}` | `200` with the sealed bytes exactly as uploaded (`application/octet-stream`, `Cache-Control: no-store`), or `404 not_found`. |
| `DELETE {ID}api/backups/{id}` | `204`, or `404 not_found`. |

`createdAt` is when Tuvima ID received the backup (ISO 8601, UTC). `id` is a UUID.

### 15.3 Limits

- 10 MB per backup (`413 too_large`, with `limit`).
- 50 MB per account, across every app (`409 storage_full`, with `usedBytes` and `limit`). The check counts the oldest backup that this upload would replace as already gone.
- The newest 5 per app; the sixth replaces the oldest.
- Empty body: `400 empty`. Unusable label: `400 bad_label`.
- Tuvima ID adds no limit on wrong-passphrase tries: they happen on the owner's computer.

### 15.4 Plan and lapse

- Library's **plan for linked servers** on Tuvima Developers must switch on a feature with the key `cloud_backup` (every Trove level, from Bronze). Without it every call answers `403 feature_not_in_plan`. Tuvima ID checks it on every call. Like the app's other features, it also appears in a linked server's plan proof (`features`), which Library can use for its screens.
- **While Trove is paid, and for the 7-day grace after**: everything works, `status: "active"`.
- **After the grace**: uploads answer `402 plan_required` with `subscribeUrl` and `restoreUntil`. List, download and delete keep working until `restoreUntil` (90 days after the grace ended), with `status: "restore_only"`. Show restore as available during those 90 days.
- **After `restoreUntil`**: every call answers `402 plan_required`, and Tuvima ID's daily clean-up deletes the backups. Renewing Trove before then brings uploads back with the backups intact.
- **No Trove at all**: `402 plan_required` when the account has no backups. If it still has backups from before (for example the Trove record is gone), they can be restored for 90 days after the newest one was made, with `status: "restore_only"`, as above.
- **Account deleted**: its backups are deleted by the daily clean-up.
- The owner can also delete every backup at once under Tuvima ID's **Your servers** page ("Cloud backups", "Delete all cloud backups"). The backup sign-in keeps working, so the next scheduled run makes a new backup; Library's "turn off cloud backup" is how the owner stops them.

### 15.5 What Library must do

1. Seal everything on the owner's computer; never send the passphrase. Warn at setup that Tuvima can't recover it.
2. Use a device name as the label, never titles, paths or names of people.
3. Store the refresh token sealed (it is as sensitive as the server key) and replace it after each refresh.
4. Settings and personal state only, never media files.
5. Back off on `5xx` and `503`; never retry in a tight loop.

### 15.6 Errors

JSON `{ "error": "<code>", ... }`.

| Code | Status | Meaning |
|---|---|---|
| `unauthorized` | 401 | The token's account is closed or unknown. |
| `app_unavailable` | 403 | The app is not live or not switched on for backups. |
| `feature_not_in_plan` | 403 | The app's plan for linked servers lacks `cloud_backup`. |
| `plan_required` | 402 | No Trove, or past the grace (uploads) or past `restoreUntil` (everything). Has `subscribeUrl`, and `restoreUntil` when restore still works. |
| `too_large` | 413 | Over 10 MB. Has `limit`. |
| `storage_full` | 409 | The account would go over 50 MB. Has `usedBytes`, `limit`. |
| `bad_label`, `empty` | 400 | Label over 40 characters or not usable; empty body. |
| `not_found` | 404 | No such backup for this person and app. |
| `backups_off` | 503 | Cloud backups are switched off on this Tuvima ID (see 15.7). |

A missing or wrong token gets a plain `401` with no body; a token without scope `backup` gets `403`.

### 15.7 Local run and live set-up

- **Local run:** `tuvima.cmd start` runs Azurite, Microsoft's free storage stand-in, and switches backups on for the sample `tuvima-library` app, whose plan for linked servers has `cloud_backup` on. Use the sample accounts with Trove.
- **Tuvima's dev and production:** backups stay off (`503 backups_off`) until the storage is set up (infra `enableBackups`). Production storage is a separate yes from Shy.

## Amendments log (v1 compared with v0)

Sources: v0 means contract v0 (2026-11-20); reply means reply v1.2 (2026-12-01); code means Tuvima ID wave 1 as merged.

1. Status line and header: now v1, replaces v0 and the reply for Library; adds build-state tags to every section.
2. New section 0a "How it stays safe" (reply section 2), with the in-channel certificate check made required.
3. Section 0: added chat row, ground rule 7 (no households in Tuvima ID) and rule 8 (two services); ground rules renumbered 1 to 8 in order (v0 listed 6 before 5); sign-in row no longer says the person picks a per-server name.
4. Section 0: added the build-order table (reply section 8).
5. Section 1: added `{SOCIAL}` and "Profile name"; Library's client id described as shown on Tuvima Developers (`tuvima-library` in the local run).
6. Section 2: added `pushed_authorization_request_endpoint` and the `{ID}link` approval page; PAR added to "Supported" (code).
7. 3.1: scope `servers:link` kept; linking token works once; owner sees the app, not the server, at approval.
8. 3.2: added optional `redirectUris` (up to 5, home-network `http` allowed), name limit 60, new errors `bad_name`, `bad_redirect`, `bad_request`, `app_unavailable`, `unauthorized`; bad bodies refused before the linking token is used up (reply 5a, code).
9. 3.3: client assertion `aud` is the issuer with its trailing slash, not the token endpoint (reply 5a, code); added `typ` `client-authentication+jwt`, `exp` at most 5 minutes from `iat` and from now, one-time `jti`, replay gives `invalid_client`.
10. 3.4: added `GET api/servers/me`, `PUT api/servers/me/people/{sub}` and `redirectUris` on `PATCH`; unlink by the owner is seen as `invalid_client`, not an event.
11. Section 4: rewritten. PAR is required; parameters `tuvima_email_check` and `tuvima_profile_name` added; `name` claim is the server-sent profile name, not a person-chosen name; claims `tuvima_email_match` and `tuvima_mfa` added; first-sign-in consent page described; three ways of linking a profile added (4.3).
12. 4.5: admin via Tuvima ID only with `tuvima_mfa: true`; first sign-in may be linked by a matching email; `prompt=none` gets `consent_required`.
13. 4.6: refusal reasons now match the code (unlinked, suspended, app not live, plan paused, person removed); v0's "account is suspended" is dropped because the code has no such check, and closed accounts are reported through `account_closed`.
14. `tuvima_invite` parameter and claim kept from v0 but tagged Planned: wave 2, because the reply and wave 1 do not include them. (2026-12-03: built in wave 2.)
15. Section 5: added `account_closed`, `email_match_changed`, `server_restored`, `more` and the `cursor_expired` error name; removed `name_changed` and `server_unlinked`; settle time (about 10 seconds) added.
16. Section 6: example gets `jti`, `watch_chat` and `watch_plus`; `exp` is capped at `graceUntil`; `403 suspended` added; features and limits rules explained; Trove Bronze price, 3-server limit, no metering and "active" definition added (reply section 3). As built, any Trove level counts, which is wider than the reply's "Bronze".
17. Section 7: Library's invitations no longer mention households; 7.2 tagged Planned: wave 2; example expiry date updated.
18. Section 8: tagged Planned: wave 4 and states what servers see until then; automatic router port opening named.
19. Section 9: tagged Planned: wave 5; 9.3.3 changed from "may" to **must**; added the success-rate note and the Tuvima ID sign-in rule for outside access (reply section 6); friend-side scope gains `rooms`.
20. Section 10: added Social unreachable row, chat deletion on lapse and unlink, closed accounts, and the "When the owner stops paying" text (reply section 7).
21. Section 11: errors table now lists every code with its status, including `bad_name`, `bad_redirect`, `app_unavailable`, `cursor_expired`, `chat_not_in_plan`, `room_limit`; `invalid_client` at the token endpoint explained.
22. Section 12: local sample app has `watch_chat` and `watch_plus` on; home-network return addresses noted.
23. Section 13: WP2 and WP4 updated (PAR, email matching); WP8 mentions the mandatory certificate check; WP9 Chat added.
24. New section 14 "Chat through Tuvima Social" (reply sections 4 and 6), including kid seats, caps, moderation and the hidden space.
25. Households: v0's household wording is gone; Tuvima ID has no households and Library's D21 wording should change (reply section 6).
26. 2026-12-03, Tuvima ID wave 2 built: section 7.2 and the invitation rows of 4.1, 4.2, 4.5 and 11 now Built. Added: optional `expiresAt` and its bounds, `returnPath` rules, what is kept and for how long, the 24-hour window for the daily limit, cancelled invitations still count for the 30-day rule, cancel answers, the invitation page's wrong-address notice, that the invitation is used up when the server collects its code, and that an invitation check uses one of the 5 daily email checks.
27. 2026-12-03, cloud backups built (ADR-0427): new section 15; rows added to the overview, build-order and error tables.
28. 2026-12-05, household linking without emails (ADR-0431): Library drops `tuvima_email_check` (4.1); 4.3 rewritten to two paths (invitation, one-time local sign-in) plus households and the linked profile; 4.5 rules 1, 2, 4 and 5; `tuvima_profile_name` is the person's own name; 14.3 one normal seat per Tuvima ID; section 10 grace wording; 3.1 the owner names the server on Tuvima ID and people see that name (planned). No call, claim or limit changed.
29. 2026-12-05, no kid seats (ADR-0432): 14.3 rewritten to one seat per profile carrying the Tuvima ID's `sub` and the profile's `name`, no `kid` flag; 14.4 every seat gets the yes/no check; 14.5 removal and report scope, children note; 4.1 and 4.3 household wording. Replaces the kid-seat parts of item 24 and the household seat rule of item 28.

## Plain English summary

Library talks to Tuvima ID for linking a server, signing friends in, checking the owner's plan and (later) finding the home server from away, and to Tuvima Social only for chat during a Watch Together session. Video always goes straight between the friend and the home and is encrypted end to end, while chat passes through Tuvima, is not end-to-end encrypted, and is deleted when the session ends. Tuvima ID's linking, sign-in, plan, changes-feed, email-invitation and cloud-backup parts are already built and match this file, so Library can build against them now and use fakes for the later waves. Cloud backups are sealed on the owner's computer, so Tuvima can see only their date, size and label.
