# Tuvima ID and Tuvima Social for self-hosted apps: contract for Tuvima Library (v1)

> **Status:** v1, 2026-12-02; updated 2026-12-03 for Tuvima ID wave 2 (email invitations, item 26 of the log) and for cloud backups (section 15, items 27 and 31); updated 2026-12-05 for household linking without emails and the owner's server name (ADR-0431, item 28); updated again 2026-12-05: no kid seats, every profile under a Tuvima ID chats as itself (ADR-0432, item 29); updated 2026-12-05 for Tuvima Social wave 3 as built (section 14, item 32), and for wave 4a, away addresses and certificates (section 8, item 30); updated 2026-12-09: Watch Together chat is self-policed, no reports (ADR-0438, item 33). Consolidates contract v0 (2026-11-20) and reply v1.2 (2026-12-01); this file replaces both for Library. Section numbers 0 to 13 are the same as in v0, so citations such as 3.3, 7, 8, 9.2 and 9.3.3 still point to the same topic. Section 0a (how it stays safe) and section 14 (chat) are new.
>
> **How to read the tags.** Each section starts with a one-line tag saying whether Tuvima ID has built it. "Built (Tuvima ID wave 1)" means it is merged and was checked against the code. "Planned" means the contract is settled but the Tuvima side does not exist yet, so build against a fake.
>
> **Decisions behind it:** ADR-0352 to ADR-0354 (linking, plan, domain), ADR-0356 (original membership), ADR-0451 (Tuvima+ names and offer), ADR-0013 (what Tuvima ID and apps each do), ADR-0422 to ADR-0424 (Watch Together, server personas, kid profiles), ADR-0426 (hidden address), ADR-0428 (Tuvima ID orders the certificate), ADR-0429 (chat sign-in with wave 3), ADR-0430 (admin sign-in), ADR-0431 (household linking, server name), ADR-0432 (every profile chats as itself). Library's own D1 to D11 and P1 to P5 stand.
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
| Address and certificate | A fixed hidden address `<label>.<home-domain>` that points at the home, and a browser-trusted certificate for it that Tuvima ID orders and renews from the server's own signing request. The key never leaves the server. | Tuvima ID, section 8 |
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
| 3 | Tuvima Social: server spaces and rooms, plus the app's own sign-in for chat (scope `rooms`, ADR-0429). Library chat can be tested at home from here. | Built (tuvima-social #182, tuvima-id #85 and the app chat sign-in) |
| 4 | Tuvima ID: `tuvima.app` addresses and certificates (section 8). Away sign-in in a browser works from here for homes with an open port. | Built in code (wave 4a, local run); live DNS zone and certificate account need a separate yes |
| 5 | Tuvima ID: doorbell and introductions, for homes whose router stays closed. | Planned, on hold until Library's home test; needs a spend yes |
| Backups | Tuvima ID: cloud backups (ADR-0427), section 15 | Built (tuvima-id #80); live storage needs a set-up step (15.7) |

## 0a. How it stays safe

*Applies to every section. Library's first-use cards should say points 3 and 4 in plain words.*

1. **No media through Tuvima, ever.** Video, audio and Library's own requests run over the direct connection between the friend's app and the server. Tuvima ID passes only a few setup messages (WebRTC offers, answers and path candidates) and runs an address-check (STUN) service. There is no relay (ADR-0353).
2. **The video is end-to-end encrypted.** A direct WebRTC connection is encrypted between its two ends (DTLS); Tuvima never holds the keys. Tuvima ID does pass the connection fingerprints, so the in-channel check of the server's own certificate is **required** (section 9.3.3). That removes any way for a Tuvima-side attacker to sit in the middle.
3. **Chat is not end-to-end encrypted.** This is Tuvima's standing privacy position. Tuvima's service can read chat while it is kept. Kept means: only while the Watch Together session lasts; the room and its messages are deleted when it ends. No history, and nothing outlives a room: there are no reports and Tuvima staff never review Watch Together chat (ADR-0438). Library's first-use card must say this in plain words.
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
| `{SOCIAL}` | Tuvima Social's public address with a trailing slash (section 14). Local run: `http://localhost:5230/`. |
| App | A product registered with Tuvima ID by Tuvima staff. Library's app client id is `tuvima-library` in the local run (data, not code: Tuvima ID never branches on it); in other environments use the client id shown for Library on Tuvima Developers. Library is registered through the Tuvima Developers portal like any other app, and its feature names (for example `connect`, `watch_chat`, `watch_plus`) are defined there as the app's plan features. |
| Server | One linked installation. Has a `serverId` (UUID) and its own `clientId` (`srv_` + 26 characters). |
| Server key | ES256 (P-256) key pair the server makes at link time. The private key never leaves the server. A server that comes back without it must be linked again as a new server; how Library protects it ("Include keys" with a PIN, or a sealed cloud backup, section 15) is Library's choice. It is never the certificate key (section 8). |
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

*Built (Tuvima ID wave 1). The fixed `<label>.<home-domain>` address in 3.2 works once remote access is on and the outside check passes (section 8, wave 4); for home use keep your own return addresses (3.2).*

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

**Return addresses.** The fixed `https://<label>.<home-domain>/auth/tuvima/callback` address works once the address is live (section 8). When remote access is on with a `directPort` other than 443, Tuvima ID adds `https://<label>.<home-domain>:<directPort>/auth/tuvima/callback` by itself and swaps it when the port changes; it is removed when remote access goes off. `redirectUris` in `GET api/servers/me` shows it. For home use, a server can register up to 5 extra return addresses of its own: in the registration body as `"redirectUris": [...]`, or later with `PATCH api/servers/me` body `{"redirectUris": [...]}`. Each must end in `/auth/tuvima/callback`, with no query, fragment or user info, be at most 300 characters, and use `https`, except that plain `http` is allowed for home-network addresses (`localhost`, loopback, private IP ranges, `.local`, `.lan`, `.home.arpa`). This is safe because a sign-in code is useless without the server's own key.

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
| Move to a new machine | Restore Library's backup with the server key. No call needed for sign-in. The certificate key is never in a backup, so send a new signing request (`POST api/servers/me/certificate`, section 8); it is ordered as a replacement. A server without its server key must be linked again as a new server. |

The owner can also unlink or rename on Tuvima ID's **Your servers** page. A rename reaches the server as a `server_renamed` change. An unlink deletes the server's client at once, so the next server token request fails with `invalid_client`. When that request is correctly signed with the server's last key, the answer also carries `"error_description": "server_unlinked"` (Tuvima ID keeps the unlinked server's public key for this); treat that as "Unlinked from Tuvima ID". Without it, `invalid_client` may also mean a reused or malformed assertion (3.3): fix that and retry once. There is no `server_unlinked` event.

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
| `scope` | `openid profile`; add `rooms` to ask for the chat pass (section 14). Asking for `rooms` shows the consent page once more to a person who agreed to this server before chat (or before this server asked for chat), because the earlier yes does not cover chat. Make the first request for chat a normal sign-in, not a silent one. |
| `code_challenge_method` | `S256` (required) |
| `state`, `nonce` | required |
| `tuvima_email_check` | optional: an email the app holds for the profile being linked (at most 254 characters). Only honoured inside the pushed request. **Library does not send it** (ADR-0431): Library holds no emails and links only by invitation or a one-time local sign-in (4.3). Kept for other apps. |
| `tuvima_profile_name` | optional: the Library profile name, 1 to 40 characters. Only honoured inside the pushed request. Send the account holder's **own** profile name (the profile that linked), never a household name (ADR-0431). Chat names come from seat tickets, one per profile (14.3). This is the person's server persona: Tuvima ID shows it in their Connected apps list under this server and puts it back in the `name` claim. |
| `tuvima_invite` | Optional, the `ref` of an email invitation (section 7.2). Only honoured inside the pushed request. |
| `prompt` | optional `login` to force a fresh sign-in; `none` gets `consent_required` for a person who has not signed in to this server before, and also when `scope` includes `rooms` and the person has not yet agreed to chat on this server |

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

The first time a person signs in to a server, Tuvima ID shows "Sign in to <server name>?" with the owner line, what the server gets (a private id, the name it shows for you, and "matches / doesn't match" for an email it already holds) and what it never gets (your email, personas, communities). (The email line reads "If the server already has an email for you...", so it stays true for Library, which sends none.) After that, sign-in goes straight through. When a request adds scope `rooms`, the page shows one more line ("Chat in Watch Together rooms through Tuvima"), and a person who already agreed to the server before chat, or before this server asked for chat, sees the page once more; a silent `prompt=none` request for chat gets `consent_required` until they have. Library should therefore do a normal (not silent) sign-in the first time it asks for chat, and may use silent sign-ins for chat afterwards.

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

- **Plan:** An eligible Tuvima+ owner can link up to three servers. The existing service uses the latest qualifying end date as the `paidThrough` date. Check the signed permissions for chat, reactions, remote sign-in and advanced Watch Together. Guests need only a free Tuvima ID. ADR-0451 changes the names and personal offer. Support 1 and Support 3 count community choices, never server slots. ADR-0454 includes up to three linked servers, away access, Watch Together, sealed backups and the enhanced TV guide when available on both plans. Neither plan name replaces signed feature checks.
- **Metering:** none against the subscription. Chat has fixed caps per server instead (section 14.6). Caps may change before beta. Tuvima's total running cost stays about $15 to $20 a month.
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

*Built in code (Tuvima ID wave 4a, ADR-0426, ADR-0428): works in the local run with an in-memory DNS stand-in and a throwaway test certificate authority. On a live Tuvima ID the calls answer `503 {"error":"addresses_off"}` until the DNS zone and the certificate account are switched on (each a separate yes). Build against these calls now.*

**The address is automatic and hidden (ADR-0426).** Tuvima ID picks a random name per server under the app's part of tuvima.app (for example `k7x2m9q4tz.library.tuvima.app`); the owner never picks, sees or edits it, and it reaches people only inside invite links and QR codes. It is reserved at linking but has no address record until remote access is on and the outside check passes. Tuvima ID creates, updates and deletes one record per server automatically (60-second lifetime; an IPv6 record too when the server's calls come over IPv6 and the outside check passes over it). The name is kept across switching remote access off and on and across renewal; a name released by unlinking is never reused. **Unlisted, not secret:** every certificate is written in public certificate logs, so the name can be found; every route needs sign-in (9.4).

**The certificate (ADR-0428).** The server makes its own key at home and sends only a signing request (CSR). Tuvima ID checks it, orders the certificate from Let's Encrypt using its own DNS (a short TXT note it writes and removes itself, so nothing calls into the home), and returns the chain. Tuvima ID renews it by itself, even while the home server sleeps, reusing the last signing request (so the same key stays in use until the server sends a new one). The certificate key is never in a backup (Library Q186): after a restore, send a new signing request. The domain's CAA record allows only Tuvima's own certificate accounts.

| Call | Use |
|---|---|
| `PUT api/servers/me/remote-access` body `{ "enabled": true, "directPort": 443 }` | Owner switches remote access on (P1: never automatic) or off (`{"enabled": false}`). `directPort` (1 to 65535) is the outside port the owner opened, or the one Library mapped with the router's automatic port opening (UPnP or NAT-PMP, where available); omit it when the router stays closed (introductions only, wave 5). Answers like `GET address`. Switching off removes the record at once. Switching on needs everything in the "Who may" line below. |
| `GET api/servers/me/address` | `{ "hostname", "publicUrl", "mode": "direct" \| "introductions" \| "off", "checkedAt", "certificate": { "state", "notAfter", "renewAfter" } }` |
| `POST api/servers/me/probe` | A fresh check word: `{ "token": "..." }`. Tuvima ID checks a few seconds later and then every 15 minutes with the latest word. Needs remote access on with a `directPort`. |
| `POST api/servers/me/certificate` body `{ "csr": "<base64url DER, or PEM>" }` | Ask for the certificate. `202` with `GET certificate`'s body (`pending`), or `200` when the same key already has a ready certificate (no new order). |
| `GET api/servers/me/certificate` | `{ "state": "none" \| "pending" \| "ready" \| "failed", "certificate": "<PEM chain, leaf first>" (ready), "notAfter", "renewAfter" (ready), "retryAfter": <seconds> (pending), "reason" (failed) }` |

**Who may:** remote access, the check word and certificate orders need the server linked and not suspended (`403 suspended`), the app live (`403 app_unavailable`), the owner's plan active or in grace (`402 plan_required` with `subscribeUrl`) and the app's `connect` feature in the server's plan (`403 connect_not_in_plan`). The check word and certificate orders also need remote access on (`409 remote_access_off`). Switching remote access off always works.

**The signing request must:** be correctly signed; name exactly the server's own hostname in its subject alternative names and nothing else (no IP addresses, no other names, no wildcard); have an empty subject or `CN=<hostname>`; not ask to be a certificate authority; use a P-256 or P-384 key, or RSA from 2048 to 4096 bits; and not use the server key (section 1). Anything else gets `400 bad_csr`. At most 5 new keys a day per server (`429 certificate_limit` with `retryAfter` in seconds); sending the same key again doesn't count.

**Certificate states.** `ready`: a certificate for the key in the latest signing request, valid until `notAfter`; it stays `ready` while its renewal is under way. `pending`: an order for the latest key is queued or running; ask again after `retryAfter` (usually about a minute). `failed`: the order gave up; `reason` is `plan_required`, `suspended`, `remote_access_off`, `connect_not_in_plan`, `app_unavailable`, `validation_failed`, `authority_error` or `csr_rejected`. Sending the same request again after an hour retries it. `none`: nothing asked for yet.

**Renewal.** Tuvima ID follows the authority's renewal window (ARI, RFC 9773), else renews at a third of the lifetime left, with random spread. `renewAfter` says when. Check `GET certificate` once a day and install a newer certificate when `notAfter` changes; no restart of sign-in is needed. Every order for an address that had a certificate before, including after a restore, is a replacement and doesn't count against the authority's weekly limit. Certificates are the authority's default type (90 days today; 64 days from February 2027 and 45 days from February 2028), never 6-day ones.

How direct is decided:

1. When remote access is on with a `directPort`, Tuvima ID uses the public address it sees the server's calls coming from (IPv4, and IPv6 when calls come over it). Calls from a private or special-use address are ignored. The server asks for a check word: `POST api/servers/me/probe`.
2. The server must answer `GET https://<hostname>:<directPort>/.well-known/tuvima-probe/<token>` with the token as plain text (at most 256 bytes), over the certificate from this section. Keep answering the latest token you were given.
3. Tuvima ID fetches that from outside (the only time Tuvima ID contacts a home), straight to the seen address, checking the certificate as a browser would. Success: the hostname points at the home (60-second record life), `mode` = `direct`, `publicUrl` = `https://<hostname>[:port]` (no port when it is 443), and any browser can reach it. No success yet: no record, `mode` = `introductions`: only apps that support section 9 can connect (wave 5).
4. Tuvima ID re-checks every 15 minutes and at once when the server's calls come from a new address (homes' addresses change; the record follows after a passing check). **A record is removed only after 3 failed checks in a row (about 45 minutes), never because checks didn't run.** Address records live in the DNS service, which keeps answering when Tuvima ID itself is down; they stay as they were, so a home whose address changes during a Tuvima ID outage is followed once Tuvima ID is back.
5. Records go at once when remote access is switched off or the server is unlinked, and at the next check (within 15 minutes) when the plan pauses after grace or the server is suspended. After a renewal the next `GET address` makes the check due at once, so the record is back in about a minute.

Screens the owner should see, from `mode`, `certificate.state` and whether introductions have ever worked: "Getting your secure connection…" (`pending`), "Secure connection ready, renews on <renewAfter>" (`ready`), "Reachable from anywhere" (`direct`), "Reachable from Tuvima apps only" (`introductions`), "Not reachable from outside" (checks keep failing; link to the public help page). Show an amber card when `notAfter` is less than 10 days away.

**Cookies.** Library must set its cookies on these addresses host-only with the `__Host-` prefix (`Secure`, `Path=/`, no `Domain`), so one server can't read or overwrite another server's sign-in cookie. The app's part of tuvima.app will be submitted to the Public Suffix List after beta (ADR-0428 decision 9); until then this is the protection.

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

The friend's app (phone, TV, desktop) signs in to Tuvima ID as the app itself: Library's app client id, public client, code flow with PKCE, scope `openid connect` (wave 5). That token is only for introductions and rooms; it is not a sign-in to any server. For chat this sign-in is built now, with the device flow and scope `rooms` (section 14.4, ADR-0429), so chat doesn't wait for this wave; scope `connect` arrives with this wave.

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

*Applies to every wave. Sign-in, plan and address rows are built (addresses in code, wave 4a); introduction rows apply from wave 5; the chat row from wave 3.*

| Situation | Tuvima does | Library shows and does |
|---|---|---|
| Never linked | Nothing | Today's behaviour, no calls (A1) |
| Linked, all normal | Tuvima ID signs people in; keeps the address record and certificate current while remote access is on | ID button on the sign-in page |
| Tuvima ID down | Address records stay in DNS as they were; renewals wait (certificates have weeks of slack) | Away connections keep working while the home's address doesn't change |
| Tuvima ID unreachable from the server | (nothing it can do) | Existing sessions stay; ID button says "Tuvima ID can't be reached right now. Use your Library sign-in." Retry every 5 minutes. |
| Tuvima Social unreachable | (nothing it can do) | "Chat is unavailable" and carry on. Library never waits on Social (Library D11). |
| Internet down at home | (nothing) | Home network works as today; remote friends cannot connect |
| Plan in grace (`paidThrough` < now < `graceUntil`) | Still signs in, keeps the address and renews certificates | Admin card amber line: "Premium ended on <date>. ID sign-in pauses on <date>." |
| Plan paused (after `graceUntil`) | Refuses ID sign-in, introductions and room access; removes the address record and refuses certificate orders and remote-access changes with `402 plan_required` (the certificate at home simply runs out); keeps the link, ids and the address name; deletes the chat space and its content | Card explains; ID button hidden; linked people told once and offered to set a local password (D2, Library Q191; offered at each sign-in during grace, ADR-0431); nothing local deleted |
| Renewed | Everything resumes with the same ids and the same address name; the record is back after the next passing check (about a minute after `GET address`); send a new signing request if the certificate ran out | Card back to normal |
| Server suspended by staff | Refuses sign-in and introductions; removes the address record; no certificate orders | Admins see the reason |
| Person removed the server, or closed their account | Refuses that person | Ends their ID sessions; local account kept |
| Owner unlinked | Revokes the client, removes the address record at once (the name is never reused), deletes the chat space; no revocation of the certificate (it is short-lived and the name leads nowhere) | Card "not linked" (the next server token request returns `invalid_client` with `server_unlinked`, 3.4); local accounts keep working; linked people need a local sign-in |

### When the owner stops paying

After the 7-day grace: Tuvima ID sign-in to the server stops and people use their local email and password (Library offers linked people a local password before that date); away connection, the tuvima.app address record, new certificates and introductions stop (the name is kept); chat stops and the server space is deleted. Library holds no emails, so it cannot email remote friends a warning: during grace it offers a local password at every Tuvima ID sign-in, and the admin card lists linked people who have not set one. Home use, local accounts and playback keep working. Renewing brings back sign-in, names and the address. When the owner cancels, Tuvima ID lists each linked server and what stops on which date, and reminds them before grace ends. Library's admin card should say the same.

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
| `connect_not_in_plan` | 403 | The server's plan lacks the connection helper (`connect`): remote access, check words and certificates (section 8), introductions (wave 5). |
| `remote_access_off` | 409 | Section 8: switch remote access on first (check words also need a `directPort`). |
| `bad_csr` | 400 | Section 8: the signing request is not one Tuvima ID will order for. |
| `certificate_limit` | 429 | Section 8: more than 5 new keys today. Has `retryAfter` in seconds. |
| `addresses_off` | 503 | Section 8: away addresses are not switched on for this Tuvima ID yet. |
| `unauthorized`, `chat_not_in_plan`, `room_limit`, `slow_down`, `unavailable` | 401, 403, 429, 429, 503 | *Wave 3.* Chat calls to Tuvima Social (section 14.2). |
| `feature_not_in_plan`, `too_large`, `storage_full`, `bad_label`, `empty`, `backups_off` | 403, 413, 409, 400, 400, 503 | Cloud backup calls (section 15.6). |

At the token and PAR endpoints, `invalid_client` (401) means the server is unlinked (with `error_description` `server_unlinked` when the request was signed with the server's last key, 3.4), or a client assertion was reused or malformed (3.3). `5xx`: retry with backoff, never in a tight loop.

## 12. Testing against Tuvima ID locally

*Wave 1 parts are available now; the local doorbell is Planned: wave 5.*

The local run (`tuvima.cmd start`) includes the app registration for the sample Library app (`tuvima-library`, with `watch_chat`, `watch_plus` and `cloud_backup` switched on in its plan for linked servers, and Azurite for cloud backups, section 15.7), a staff page to grant a plan to a sample account, and away addresses under `library.localtest.me` with an in-memory DNS and a throwaway test certificate authority (settings `Addresses:Dns=Local`, `Addresses:Authority=Local`, `Addresses:ProbeNeedsTrustedCertificate=false`, `Addresses:AllowPrivateAddresses=true`): a local server can switch remote access on, get a test certificate (not trusted by browsers) and pass the outside check on the same computer. From wave 5, a local doorbell and address-check service on `home.localtest.me`. Library's tests should use a fake that follows this contract, plus a few end-to-end checks against the local run. Home-network return addresses (3.2) let a local server sign in before the address book exists.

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
| **WP8 Remote access (new)** | Remote-access switch, router port mapping (optional), probe answer, certificate key and signing request (no certificate-ordering code: Tuvima ID orders), daily certificate check and install, `__Host-` cookies, doorbell and WebRTC introductions in the server and in Library's apps (sections 8 and 9), mandatory certificate check (9.3.3), outside-connection rules (9.4). Library's WebRTC library needs a licence check. |
| **WP9 Chat (new)** | Server notes, room calls, seat tickets, asking for the `rooms` chat pass at sign-in (or the app's own chat sign-in) and handing it to the device, the chat client in Library's apps and the first-use privacy card (section 14). |

## 14. Chat through Tuvima Social (wave 3)

*Built (Tuvima Social wave 3, tuvima-social #182; Tuvima ID part tuvima-id #85). Caps may change before beta.*

### 14.1 Shape

Library's server talks to Tuvima Social only to open and close rooms and to remove people. People's apps (and the browser Dashboard) talk to Social directly over one live connection per profile. Social asks Tuvima ID a yes/no question for every seat. Library never carries chat text and never stores chat.

| Who | Proves who it is with | Where |
|---|---|---|
| Library's server | a **server note**: a short JWT it signs with its server key (the same key as section 3.3) | 14.2 |
| A profile taking a seat | a **seat ticket** signed by the server (14.3) plus the person's **chat pass** from Tuvima ID (14.4) | 14.5 |

`{SOCIAL}` is Tuvima Social's public address with a trailing slash. Local run: `http://localhost:5230/`.

### 14.2 Server calls

Every call carries `Authorization: TuvimaServer <server note>` (not `Bearer`). The server note is a JWT:

- header `{"alg":"ES256","typ":"tuvima-server+jwt","kid":"<server key kid>"}`, where `kid` is the RFC 7638 thumbprint of the server's public key (the same `kid` Tuvima ID stores for it);
- claims `iss` = `sub` = the server's `clientId`, `aud` = `{SOCIAL}`, `iat`, `exp` (at most 5 minutes after `iat`), `jti` (random, used once).

Social learns the server's current public key, name and plan from Tuvima ID, so a new key (3.4) works within 5 minutes.

| Call | Answer |
|---|---|
| `GET api/spaces/me` | `{ "name", "status", "openRooms" }`: the space heading people see (the server name the owner chose on Tuvima ID), the plan state, and how many rooms are open |
| `POST api/spaces/me/rooms` `{ "roomKey": "<opaque, server-made, 1-64 characters>", "closeAfterMinutes": 360 }` | `201 { "roomId", "closesAt" }`. The same `roomKey` while that room is still open returns the same room (`200`). `closeAfterMinutes` 1 to 1440, default 360 |
| `DELETE api/spaces/me/rooms/{roomId}` | `204`. Everyone gets `closed`; messages are deleted within 10 minutes. Rooms also close by themselves at `closesAt` |
| `POST api/spaces/me/rooms/{roomId}/removals` `{ "seat" }` | `204`. That profile leaves the room now and can't rejoin that room (for example when it left the session) |
| `POST api/spaces/me/removals` `{ "sub" }` | `204`. The owner removes a Tuvima ID from the whole space: **every profile under it**, in every room, now and later. `404` when no one with that `sub` has signed in to this server |
| `POST api/spaces/me/removals/undo` `{ "sub" }` | `204`. Lets them back |

Errors (JSON `{ "error": "<code>" }`):

| Code | Status | Meaning |
|---|---|---|
| `unauthorized` | 401 | Bad, reused or expired server note, or the server is not linked |
| `chat_not_in_plan` | 403 | The plan has no `watch_chat`, is paused (after `graceUntil`) or the server is suspended. The space and its rooms are deleted |
| `room_limit` | 429 | Already 3 open rooms. Has `limit` |
| `slow_down` | 429 | Too many calls; has a `Retry-After` header in seconds |
| `unavailable` | 503 | Tuvima ID can't be asked right now. Show "Chat is unavailable" and carry on |

### 14.3 Seat tickets (made by the server, never by Tuvima)

A JWT signed with the server key:

- header `{"alg":"ES256","typ":"tuvima-seat+jwt","kid":"<server key kid>"}`;
- claims `iss` = the server's `clientId`, `aud` = `{SOCIAL}`, `room` = `roomId`, `sub` = the private id (section 1) of the Tuvima ID the profile sits under, `name` = the Library profile name (1 to 40 characters), `seat` = random (8 to 64 characters, new for each profile in each room), `iat`, `exp` at most 120 seconds after `iat`.

Each ticket works once; a reconnect needs a fresh ticket. **One seat per profile (ADR-0432):** the server gives a ticket to each profile in the session that can access the title and has chat on. There are no kid seats and no `kid` flag. Only profiles the server vouches for get a ticket. Every seat counts toward 25 per room.

### 14.4 The chat pass (from Tuvima ID)

When the server signs a person in (section 4), it may add `rooms` to the scope: `openid profile rooms`. The token response then also holds an **access token with scope `rooms`, good for 6 hours: the chat pass.** The server hands it to that person's app or browser for chat and does not keep it (Library D28). Tuvima ID shows the person "Chat in Watch Together rooms through Tuvima" on the consent page the first time a server asks for `rooms` (also for someone who already signed in to the server before), so make that first chat sign-in a normal one: `prompt=none` gets `consent_required` until they have agreed.

**Or the app signs in for chat itself (ADR-0429).** A native app that isn't signed in through the server (for example away from home) asks Tuvima ID directly, as Library's app with its own client id, using the device flow (the same sign-in as cloud backups, section 15.1) with scope `rooms` only (no `openid`, so there is no ID token). The person approves at `{ID}link`, which shows the same chat line. The token is the chat pass: 6 hours, no refresh token, and it signs the app in to no server. That one yes covers chat on every server the person has signed in to before; the seat check still refuses a server whose chat is off or that removed them.

A pass only works with tickets from a server the same Tuvima ID has signed in to, for that Tuvima ID, so a stolen pass alone opens nothing.

### 14.5 The room connection

Open `wss://<social host>/v1/rooms` (WebSocket, JSON text frames, at most 4 KB each). The first frame, within 10 seconds:

```json
{ "t": "join", "ticket": "<seat ticket>", "pass": "<chat pass>" }
```

Social checks the ticket, then asks Tuvima ID whether the ticket's `sub` belongs to the account behind the pass. Social never stores the `sub` and never tells Tuvima ID the room. Then:

| From the app | Meaning |
|---|---|
| `{"t":"say","text":"..."}` | A message. Plain text, at most 500 characters, at most one a second |
| `{"t":"react","r":"laugh"}` | `laugh`, `wow`, `heart` or `sad`, at most 5 a second |
| `{"t":"typing"}` | Shown to others at most every 3 seconds |
| `{"t":"mute","who":"<seat>"}`, `{"t":"unmute",...}` | Hide one profile's messages on this connection only. Nobody is told |
| `{"t":"block","who":"<seat>"}`, `{"t":"unblock",...}` | Hide each other both ways, for every profile under both Tuvima IDs, in every room of this server until the space is deleted |
| `{"t":"leave"}` | Leave the room |

| From Social | Meaning |
|---|---|
| `joined` `{ seat, room, space: { name }, here: [ { seat, name, joined } ], caps: { people, chars } }` | You're in. `space.name` is the heading to show ("Faruqi Library"). No earlier messages are sent: there is no history |
| `said` `{ id, seat, name, text, at }`, `reacted` `{ seat, r, at }`, `typing` `{ seat }` | Someone's message, reaction or typing |
| `here` `{ seat, name, joined }`, `left` `{ seat }` | Someone came or went |
| `removed` | You were removed; the connection closes |
| `closed` | The room closed; the connection closes |
| `unavailable` `{ reason }` | `server_off` (no plan, or unlinked), `full` (25 seats), `not_allowed` (removed or the ticket or pass was refused), `try_later` (Tuvima ID or Social busy; get a new ticket and retry) |
| `error` `{ code }` | `slow_down`, `too_long`, `empty`, `bad_frame` (also for any frame type not listed above) |
| `ok` `{ for }` | A block, unblock, mute or unmute was done |

Text is plain text: Social strips control and formatting characters, and links are only text. Show them as text and never open them automatically. If Social can't be reached, show "Chat is unavailable" and carry on (Library D11).

### 14.6 Caps, keeping and moderation

- **Fixed caps per server:** 3 open rooms, 25 seats per room, 500 characters per message, 1 message a second per seat, 5 reactions a second per seat. The same for every self-hosted app. Caps may change before beta.
- **What Social keeps:** the hidden space (the server's id and name, and the plan end), open rooms, the seat list (seat, profile name and Social's own member code for the Tuvima ID, which is different for every server and is not the `sub`) and messages **until the room closes; they are deleted within 10 minutes after**. Blocks and removals are kept until the space is deleted. Chat is not end-to-end encrypted (0a, point 3).
- **No reports (ADR-0438).** Watch Together chat is self-policed: there is no Report action, Tuvima staff never review it, and no message is kept after a room closes. Don't show a Report button in Watch Together chat.
- **Moderation:** the owner runs their space through the server calls above (one profile from a room, or a whole Tuvima ID from the space). Everyone can mute and block, and tells the owner if someone misbehaves. The owner is the only moderator.
- **Hidden space:** a server's chat space is never listed, searchable or shown in Tuvima's feeds. It exists while the server is linked and its plan is active or in grace. It is deleted, with its blocks and removals, when the plan pauses or the server is unlinked.
- **Children:** a child's profile can chat like any other (ADR-0432). Tuvima will have a lawyer check children's privacy rules, and chat without staff review, before beta (ADR-0424, ADR-0438); keep child-related wording easy to change.

## 15. Cloud backups

*Built (Tuvima ID cloud backup build, ADR-0427 / DEC-443).*

Library seals a small backup of the server's settings and personal state on the owner's computer, with a passphrase the owner chooses, and keeps it in the owner's Tuvima ID account. Tuvima ID never receives the passphrase and cannot open, recover or scan a backup. What it can read: the date, the size and a short label. Tuvima Social never learns a backup exists. Media is out of scope: backups hold settings only (ADR-0353 still applies to media).

### 15.1 The backup sign-in

The Library app signs in **as itself** (Library's app client id, the same public client as linking in 3.1), for the person, with the device flow. It works before any server is linked and is **not** a server link: it never uses one of the 3 server places.

1. `POST {device_authorization_endpoint}` with `client_id=<Library's app client id>&scope=backup offline_access`.
2. Show the code exactly as in 3.1. On `{ID}link` the owner sees "Allow cloud backups": what the app can do (keep up to 5 backups of up to 10 MB, list, download and delete them), that Tuvima can't open them, and that no server place is used. A person without Tuvima+ can still approve (so a lapsed owner can restore); the page says backups need Tuvima+. Asking for `backup` together with `servers:link` is refused: ask for one at a time.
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
- About 30 backup calls an hour per account, every call and every app together, including calls refused with 402 or 403: `429 too_many_calls` with `retryAfter` (seconds) and a `Retry-After` header. A normal run makes two or three calls.
- Tuvima ID adds no limit on wrong-passphrase tries: they happen on the owner's computer.

### 15.4 Plan and lapse

- Library's **plan for linked servers** on Tuvima Developers must switch on a feature with the key `cloud_backup` (separate from the owner’s personal eligibility). Without it every call answers `403 feature_not_in_plan`. Tuvima ID checks it on every call. Like the app's other features, it also appears in a linked server's plan proof (`features`), which Library can use for its screens.
- **While Tuvima+ is paid, and for the 7-day grace after**: everything works, `status: "active"`.
- **After the grace**: uploads answer `402 plan_required` with `subscribeUrl` and `restoreUntil`. List, download and delete keep working until `restoreUntil` (90 days after the grace ended), with `status: "restore_only"`. Show restore as available during those 90 days.
- **After `restoreUntil`**: every call answers `402 plan_required`, and Tuvima ID's daily clean-up deletes the backups. Renewing Tuvima+ before then brings uploads back with the backups intact.
- **No Tuvima+ at all**: `402 plan_required` when the account has no backups. If it still has backups from before (for example the Tuvima+ record is gone), they can be restored for 90 days after the newest one was made, with `status: "restore_only"`, as above.
- **Account deleted**: its backups are deleted by the daily clean-up.
- The owner can also delete every backup at once under Tuvima ID's **Your servers** page ("Cloud backups", "Delete all cloud backups"). The backup sign-in keeps working, so the next scheduled run makes a new backup.
- The owner can **stop backups from one app** on the same page ("Stop backups from this app"). That ends the app's backup sign-in at once: the access token gets `401 unauthorized` and the refresh token `invalid_grant`. The backups stay and can be restored after the owner allows backups again, until they are deleted or expire as above. Show "Backups were stopped from your Tuvima ID account. Allow backups again to continue." Library's own "turn off cloud backup" should also drop its tokens.

### 15.5 What Library must do

1. Seal everything on the owner's computer; never send the passphrase. Warn at setup that Tuvima can't recover it.
2. Use a device name as the label, never titles, paths or names of people.
3. Store the refresh token sealed (it is as sensitive as the server key) and replace it after each refresh.
4. Settings and personal state only, never media files.
5. Back off on `5xx`, `503` and `429` (wait at least `retryAfter`); never retry in a tight loop.

### 15.6 Errors

JSON `{ "error": "<code>", ... }`.

| Code | Status | Meaning |
|---|---|---|
| `unauthorized` | 401 | The token's account is closed or unknown, or the owner stopped backups from this app. |
| `app_unavailable` | 403 | The app is not live or not switched on for backups. |
| `feature_not_in_plan` | 403 | The app's plan for linked servers lacks `cloud_backup`. |
| `plan_required` | 402 | No Tuvima+, or past the grace (uploads) or past `restoreUntil` (everything). Has `subscribeUrl`, and `restoreUntil` when restore still works. |
| `too_large` | 413 | Over 10 MB. Has `limit`. |
| `storage_full` | 409 | The account would go over 50 MB. Has `usedBytes`, `limit`. |
| `bad_label`, `empty` | 400 | Label over 40 characters or not usable; empty body. |
| `not_found` | 404 | No such backup for this person and app. |
| `too_many_calls` | 429 | Over about 30 calls an hour for this account. Has `retryAfter` (seconds). |
| `backups_off` | 503 | Cloud backups are switched off on this Tuvima ID (see 15.7). |

A missing or wrong token gets a plain `401` with no body; a token without scope `backup` gets `403`.

### 15.7 Local run and live set-up

- **Local run:** `tuvima.cmd start` runs Azurite, Microsoft's free storage stand-in, and switches backups on for the sample `tuvima-library` app, whose plan for linked servers has `cloud_backup` on. Use the sample accounts with Tuvima+.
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
16. Section 6: example gets `jti`, `watch_chat` and `watch_plus`; `exp` is capped at `graceUntil`; `403 suspended` added; features and limits rules explained; original membership price, 3-server limit, no metering and "active" definition added (reply section 3). The original implementation accepted all four former levels. Both replacement plans include this benefit under ADR-0454.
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
30. 2026-12-05, Tuvima ID wave 4a (built 2026-12-03) built in code (ADR-0426, ADR-0428 to ADR-0430): section 8 rewritten: Tuvima ID orders and renews the certificate from the server's signing request (`POST`/`GET api/servers/me/certificate`), the `acme-challenge` calls are removed, certificate status on `GET address`, records removed only after 3 failed checks, records stay through a Tuvima ID outage, `__Host-` cookies; 3.2 return address with a non-443 port added automatically; 3.4 `server_unlinked` description and restore wording; section 1 server-key wording (Library point 6a); 9.2 and 14.4 app chat sign-in with wave 3 (ADR-0429); section 0 build-order table; section 10 lapse, outage, suspension and unlink rows; section 11 new codes `remote_access_off`, `bad_csr`, `certificate_limit`, `addresses_off` and the wider `connect_not_in_plan`; section 12 local run; WP8.
31. 2026-12-05, cloud backups: "Stop backups from this app" on the owner's account page, and about 30 calls an hour per account (`429 too_many_calls`) (Shy 2026-12-03); 15.3, 15.4, 15.5 and 15.6 updated.
32. 2026-12-05, wave 3 built (Tuvima Social #182, Tuvima ID #85 and the app chat sign-in): section 14 rewritten as built. The server calls Social with its own signed **server note** (`Authorization: TuvimaServer`, same key as 3.3), not a Tuvima ID token for Social; people join with the seat ticket plus a **chat pass**, from the server sign-in (scope `rooms`, 6 hours, consent line asked once) or from the app's own device-flow sign-in with scope `rooms` (ADR-0429); the live connection's first frame is `join` with both; whole-space removal undo, `ok` and `error` frames, report codes, `slow_down` and `unavailable` errors added; no earlier messages on join. Sections 0, 1, 9.2, 11 and WP9 updated.
33. 2026-12-09, self-policed chat (ADR-0438): the `report` frame, the `report_limit` error and staff removals are gone; the server owner is the only moderator and nothing outlives a room (0a point 3, 14.2, 14.5, 14.6).

## Plain English summary

Library talks to Tuvima ID for linking a server, signing friends in, checking the owner's plan and (later) finding the home server from away, and to Tuvima Social only for chat during a Watch Together session. Video always goes straight between the friend and the home and is encrypted end to end, while chat passes through Tuvima, is not end-to-end encrypted, and is deleted when the session ends. Tuvima ID's linking, sign-in, plan, changes-feed, email-invitation and cloud-backup parts are already built and match this file, the away address and its padlock certificate (which Tuvima ID orders and renews while the key stays in the home) are built in code and run in the local run, so Library can build against them now and use fakes for the later waves. Cloud backups are sealed on the owner's computer, so Tuvima can see only their date, size and label.
