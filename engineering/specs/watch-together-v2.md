# Spec: Watch Together, Version 2 (announcements, and chat and reactions powered by Tuvima Social)

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 2 (amends Locked Version 1, whose body is not rewritten) · **Last updated:** 2026-12-01 · **Related docs:** watch-together.md (v1) · notifications-and-delivery.md · application webhooks (`/access/applications/{id}/webhooks`) · tuvima-id-sign-in.md · remote-access · Tuvima Social (separate product) · mock-ups [Watch Together](../design/mockups/watch-together.html) and [chat and reactions](../design/mockups/watch-together-chat-and-reactions.html)

Shy, 2026-12-01: typing straight into the app would be good, but it should be powered by Tuvima Social. The webhook can work for Discord if people want, but Library should not let competing products use the chat. Chat is one of the better subscription features. Otherwise it is off, and Watch Together works without chat or reactions.

Locked by Shy on 2026-12-01 ("lock v2"). Version 1 (`watch-together.md`) stays as locked; this version adds to it. Order of work: announcements (WP7, WP8) are built first; chat and reactions (WP9 to WP11) wait for Tuvima ID and Tuvima Social. Build starts after the finishing cycle.

## 1. Goal
Watch Together works fully on its own (v1). With a Tuvima subscription and Tuvima Social, sessions gain live chat and reactions typed inside Library. Sessions can also announce themselves to places like Discord.

## 2. Scope
**In scope:** (a) announcements out through Notifications and application webhooks; (b) chat and reactions inside the player, delivered only by Tuvima Social; (c) the subscription and sign-in checks; (d) per-person and administrator settings.
**Out of scope:** any third-party service sending chat or reactions into a session; Library's own chat servers; moderation tools beyond what Tuvima Social provides; voice and video; building Tuvima Social itself.

## 3. Decisions made (proposed; v1 decisions D1 to D10 still stand)
- **D11. Watch Together never depends on chat.** With no subscription, no Tuvima Social, or chat switched off, sessions work exactly as in v1 and the chat and reaction controls do not appear. Reason: Reliability; the core feature never waits on a hosted service.
- **D12. Chat and reactions are a Tuvima subscription feature powered by Tuvima Social.** Typing box, messages, reactions and who-is-typing all live in Tuvima Social; Library shows and sends them through the Social connection. Reason: Shy's product decision; also keeps one chat system to maintain.
- **D13. Only Tuvima Social can feed a session.** There is no general "chat bridge" for third-party applications. Discord, and any other service, cannot send messages or reactions into Library, and Library does not offer an open interface for it. Reason: Shy's competitive position.
- **D14. Announcements out stay open.** Notifications (a plain line to Discord, ntfy, Slack and the rest) and signed application webhooks carry session events: started, joined, left, playback changed, ended. Anyone who sets up a destination may use them. They carry no chat. Reason: Extensibility; these are facts about the session, not the chat.
- **D15. Privacy and consent.** Announcements: no title and only display names, unless the administrator allows titles after the plain-words approval Library already shows for webhooks. Chat: using Tuvima Social means messages and reactions pass through Tuvima's service, which the administrator and each person are told in plain words before it is turned on (a first-time card). Nothing goes to Tuvima Social unless the person turned chat on and is signed in. Messages are not kept by Library after the session; what Social keeps is Social's own rule, named on that card.
- **D16. Sign-in and subscription (Shy, 2026-12-01, 1C).** The server owner holds the subscription, and it covers everyone using that server, including away friends. Each person who chats still needs a Tuvima ID login, so Tuvima Social knows who is speaking. Without a subscription on the server, or without a Tuvima ID, a person sees Watch Together as in v1 plus a quiet "Chat is part of Tuvima" line in settings (never in the player).
- **D16a. Tuvima Social runs the connection, not Library (Shy, 2026-12-01).** Social is available whenever the server is online with the owner's subscription, and it decides itself what "active" means. It does not list the server as a community. Besides chat it provides seamless sign-in for people away from home without an outside VPN, and advanced Watch Together features. The requirements are in the handoff document ([handoff](../handoffs/2026-12-01-tuvima-social-watch-together.md)). Library's own Remote access routes stay available.
- **D17. Subtle by design** (per the mock-up): a short, fading column on the right edge, four quick reactions that float up, a small typing box that appears only when chat is open, chat on/off in one tap, size and fade time per person.
- **D18. Kid profiles** have chat and reactions off unless a parent turns them on; parents can switch off announcements for a kid's sessions. Moderation, blocking and reporting are Tuvima Social's responsibility and must exist before chat ships to kid profiles.
- **D19. Remote friends** work the same way as at home because Tuvima Social carries the messages, not the host's connection.
- **D21. Library learns from Social who is a Tuvima ID user (Shy, 2026-12-01).** Social tells the server which people are Tuvima ID users, how households are grouped and which premium features the owner's subscription includes (see the handoff, "What Social must tell Library"). Library keeps the last entitlements until they expire so a Social outage never turns features off early.
- **D22. Tuvima ID accounts and local accounts live side by side (Shy, 2026-12-01).** A server owner who has a subscription and a Tuvima ID can convert the server to Tuvima ID enabled. Their sign-in then uses the Tuvima ID email and password (or passkey). Local accounts are kept: the sign-in screen offers "Sign in with Tuvima ID" or the local sign-in. If a local profile's email equals the Tuvima ID's email, the two are one linked account. Other people link the same way: from their profile, or by signing in with Tuvima ID, which links to the profile that has the same email. A Tuvima ID sign-in satisfies the password or passkey that outside access requires; the server owner still opts in, and profiles with no password stay home only. Linking is shown to the person and the server owner, and either can unlink (see Q7).
- **D20. One switch** for the administrator turns every outside connection for Watch Together off (announcements and chat).

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| No subscription or not signed in | Watch Together as v1; no chat controls; settings show one quiet line about Tuvima |
| Subscribed, chat off | A single chat button in the player bar; tap to turn on |
| First time chat is turned on | A short card: "Chat and reactions go through Tuvima Social" with what is sent and a Confirm |
| Chat on | Fading column, typing box when focused, four reaction buttons |
| Social unreachable | A small "Chat is unavailable" note; the film and sync carry on |
| Settings > Playback > Watch together (administrator) | Cards: Announcements (Notifications destinations, applications, titles off by default), Chat (needs Tuvima, who may use it) and Turn all off |
| Profile settings | Show chat, show reactions, size, fade time |
| Phone | Same; typing uses the system keyboard and the chat sits under the picture in portrait |
| TV | Reactions and a short read-only chat; typing is by phone or the on-screen keyboard (Social's job) |

## 5. Data / model changes
New webhook and notification event types; a per-profile set of chat settings; a stored link to the person's Tuvima Social account (from Tuvima ID). Messages are not stored by Library.

## 6. Work packets (proposed; depends on v1 WP1 and, for chat, the Tuvima ID and Tuvima Social specs)
- **WP7 Announcements out: Notifications and application webhooks (Standard).** Depends v1 WP1, WP2.
- **WP8 Settings cards, approval wording, one switch (Standard).** Depends WP7.
- **WP9 Chat and reactions UI in the player: desktop, phone, TV (Complex).** Depends WP12 availability of Social.
- **WP10 Tuvima Social connection, sign-in and subscription check (Complex).** Depends Tuvima ID and Social being available.
- **WP11 Kid-profile rules and failure states (Standard).** Depends WP9.
- **WP12 Docs (Mechanical).**
WP7 and WP8 can ship without Social. WP9 to WP11 wait for it.

## 7. Local checks
- **L5.** A Discord destination gets one plain line when a session starts; no title unless allowed.
- **L6.** A test webhook receiver gets signed events for join, pause and leave.
- **L7.** With no subscription: no chat controls anywhere; sync works.
- **L8.** With a subscription: the first-time card shows; messages and reactions reach everyone including an away friend.
- **L9.** Social offline: playback and sync are unaffected.
- **L10.** A third-party tool cannot post chat or reactions into a session.

## 8. Risks and open questions
- **Risks:** chat adds a hosted dependency and a moderation duty (hence D18); messages from other people are untrusted text and shown as plain text with length limits; Tuvima Social and Tuvima ID must exist first.
- **Answered 2026-12-01:** Q1 C (the server owner's subscription covers everyone on that server; each person still needs a Tuvima ID). Q3 A (reactions are bundled with chat).
- **Answered 2026-12-01:** Q2 A (ship announcements, WP7 and WP8, now; chat later when Social is ready).
- **Answered 2026-12-01:** Q4 ("active") is decided by Tuvima Social; Library treats the features as available whenever the server is online.
- **Answered 2026-12-01:** Q5 A, direct connection only. Social introduces the two sides and never relays video or audio; if no direct path exists Library says so and offers its other Remote access routes. This keeps Tuvima's cost to small messages only.
- **Answered 2026-12-01:** Q6 yes, with the account model in D22.
- **Answered 2026-12-01:** Q7 A (automatic link only when Tuvima ID has verified the email; unverified typed-in emails need a one-time confirmation from the local sign-in; the person and the server owner are told and either can unlink).

## Plain English summary
Watch Together keeps working with no chat at all. Announcing a session to Discord or other services is open to anyone who sets it up. Live chat and reactions typed inside Library are a Tuvima subscription feature powered by Tuvima Social, and only Tuvima Social can supply them, so no outside product can use it. People are told plainly that chat passes through Tuvima's service before they turn it on.
