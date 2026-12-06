# From Tuvima: Watch Together chat is built on Tuvima's side

**From:** the Tuvima team (Tuvima Social and Tuvima ID) · **Date:** 2026-12-05 · **For:** Library's Watch Together v3 work packets WT-WP9, WT-WP10a, WT-WP10b and WT-WP12

Tuvima Social's server spaces and session rooms (wave 3) and the Tuvima ID parts they need are built. The full, current contract is in [2026-12-05-tuvima-contract-v1-chat-built.md](2026-12-05-tuvima-contract-v1-chat-built.md); it replaces every earlier contract copy in this folder, including `2026-12-05-tuvima-contract-v1.md`. The household linking reply from earlier today, [2026-12-05-tuvima-reply-household-linking.md](2026-12-05-tuvima-reply-household-linking.md), is included in this change too, so this one change carries everything Tuvima has sent. Section 14 is the chat part, and log item 32 lists what changed.

## What changed from the draft you planned against

1. **How the server talks to Social (14.2).** Not a Tuvima ID token for Social. The server signs a short **server note** with the same key it already uses for Tuvima ID (contract 3.3) and sends it as `Authorization: TuvimaServer <note>`. Social learns the server's key, name and plan from Tuvima ID.
2. **The chat pass (14.4).** Your D28 asked for its shape:
   - **Browser and any device signed in through the server.** When the server signs a person in, it adds `rooms` to the scope (`openid profile rooms`). The token response then also holds a 6-hour access token, the chat pass. The server hands it to that device and keeps nothing.
   - **First request for chat.** Tuvima ID asks the person once with the line "Chat in Watch Together rooms through Tuvima". Make that first chat sign-in a normal one: `prompt=none` gets `consent_required` until they agree.
   - **Native apps (ADR-0429).** An app that isn't signed in through the server can get its own pass. It uses Library's app client id, the device flow and scope `rooms`, the same sign-in as cloud backups. That pass works for every server the person has signed in to.
3. **Joining a room (14.5).** The first frame on `wss://<social host>/v1/rooms` is `{"t":"join","ticket":"<seat ticket>","pass":"<chat pass>"}`.
4. **Seat tickets (14.3).** Seat tickets need `typ: tuvima-seat+jwt` and a `kid` (the key's RFC 7638 thumbprint). Each ticket works once.
5. **No earlier messages on join.** A late joiner sees nothing from before: there is no history.
6. **New answers to handle:**
   - `slow_down` (429, with Retry-After) and `unavailable` (503) on server calls.
   - `unavailable` with `reason` (`server_off`, `full`, `not_allowed`, `try_later`) on the live connection.
   - `error` and `ok` frames.
   - `POST api/spaces/me/removals/undo`.
7. **Unchanged:**
   - The caps: 3 rooms, 25 seats, 500 characters, 1 message and 5 reactions a second.
   - One seat per profile, with each profile's own name (ADR-0432).
   - Messages deleted within 10 minutes of closing.
   - Reports copy the message and up to five before it to Tuvima staff.

## Testing at home

The Tuvima local run (`tuvima.cmd start`) has Social on `http://localhost:5230/` (`{SOCIAL}`) and Tuvima ID with the sample `tuvima-library` app, `watch_chat` switched on. Library chat can be tested end to end there now.

## What Library still owns

Library's side is still Library's to build:

- the chat screens;
- the first-use card (chat is not end-to-end encrypted, it is kept only while the session lasts, and reports go to Tuvima staff);
- sending seat tickets;
- handing the chat pass to devices;
- the owner's remove and undo buttons.

The public page for people is at docs.tuvima.com, Tuvima > Guides > Watch Together chat.

## Plain English summary

Chat during Watch Together now works on Tuvima's side. Library's server opens a room for each session and gives each profile a two-minute ticket. Each device joins with that ticket plus a six-hour chat pass from Tuvima ID, and the room and its messages vanish when the session ends. The contract file in this folder has every detail Library needs to build its screens.
