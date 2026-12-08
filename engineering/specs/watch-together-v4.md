# Spec: Watch Together, Version 4 (chat as built by Tuvima Social; settles D28 and the seat rules)

> **Status:** In progress (Locked by Shy, 2026-12-05 evening; proposed 2026-12-06) · **Version:** 4 (amends [Version 3](watch-together-v3.md), which stays as locked) · **Related docs:** [Tuvima contract](../contracts/self-hosted-apps-contract.md) section 14 · [Tuvima's chat-built note](../handoffs/2026-12-05-tuvima-watch-together-chat-built.md) · [Tuvima's household reply](../handoffs/2026-12-05-tuvima-reply-household-linking.md) · [Sign in without email](archive/sign-in-without-email.md)

Tuvima Social wave 3 is built and the contract's section 14 now says how. This version answers the one open question in Version 3 (D28, the chat pass) and records where Version 3 and the 2026-12-05 pointer are replaced. Nothing here changes what a Locked decision means for people; it fills in how.

## Decisions (proposed)
- **D28 (settled).** A **chat pass** is a 6-hour pass with scope `rooms`. Two ways to get one: (a) when the server signs a person in with Tuvima ID it adds `rooms` to the scope, receives the pass in the token response, hands it to that browser or app and keeps nothing; (b) a native app signs in itself with its own device sign-in (scope `rooms`), which gives no refresh token and no ID token and signs the app in to no server. The first chat sign-in is a normal sign-in, never silent, because Tuvima ID asks once "Chat in Watch Together rooms through Tuvima". A person who is signed in locally is offered "Sign in with Tuvima ID to chat".
- **D30 (new).** The server talks to Social with a **server note** (a short signed note made with the server's existing key; 5 minutes at most, single use). No Tuvima ID token is involved. The server opens a room per Watch Together session, closes it when the session ends, removes a seat when a profile leaves, and lets the owner remove a Tuvima ID from chat and undo it.
- **D31 (new, replaces D18's kid seat and the D29 kid wording).** One seat per profile, under its own profile name, using the household's Tuvima ID. No kid seats and no kid flag. A profile that can access the title, with chat on and the parent's switch rule unchanged, gets a seat ticket (valid 2 minutes, used once, a fresh one for every reconnect). Every seat counts toward 25. The owner's removal is per Tuvima ID, so it covers every profile under it.
- **D32 (new).** Limits shown as quiet notes: 3 open rooms per server, 25 seats per room, 500 characters per message. The room heading is the server's name as the owner set it on Tuvima ID (for example "Faruqi Library"). A late joiner sees no earlier messages. Library never stores chat.
- **D33 (new).** Library handles the new answers: `slow_down` and `unavailable` on server calls ("Chat is unavailable", playback unaffected), and `unavailable` with a reason on the live connection (`server_off`, `full`, `not_allowed`, `try_later`; on `try_later` it fetches a new ticket and retries).
- **D22 (amended).** Linking has two ways, not three: a Tuvima invitation or a one-time local sign-in. The "What's your email on this server?" path is gone (Tuvima's reply, item 2).
- **D16 (amended).** The pass never reaches a profile that cannot access the title, and the owner's removal button gets a matching Undo.

## Open item for the away check
The Watch Together "away ready" check (`WatchTogetherAccessService`, `AwayReady`) counts a person as ready only when their sign-in is secured locally. A non-admin who signs in away with Tuvima ID has no local secret, so they are wrongly shown as not ready. Recommendation: count a Tuvima ID sign-in as ready for any profile, and keep admin powers limited to the linked profile with two-step.

## Work packets (amend Version 3)
WT-WP9 chat screens (block, mute, report, reactions, cap notes). WT-WP10a server side: server note, room lifecycle, seat tickets (one per profile), removal and undo, the Social errors in D33. WT-WP10b each device's pass and Social connection (join frame carries ticket and pass). WT-WP11 is dropped (no kid ticket); the parent wording stays with WT-WP12. WT-WP12 first-use card, lapse card, docs. WT-WP13 (new, Mechanical) the away-ready change above. Test chat at home against Tuvima's local run (Social at `http://localhost:5230/`, `watch_chat` on).

## Local checks added
L16 two profiles under one Tuvima ID each appear in the room under their own names. L17 removing a Tuvima ID from chat removes all its profiles; Undo lets them back. L18 a late joiner sees an empty room. L19 a person who has not agreed to chat is asked once, then chat works.

## Plain English summary
Tuvima's chat is ready, so Library can build it. Every profile chats as itself, with no separate kid seats, and the server's name is the room's heading. Each device gets a six-hour chat pass from Tuvima ID, the room and its messages vanish when the session ends, and one small fix lets away friends who signed in with Tuvima ID count as ready.
