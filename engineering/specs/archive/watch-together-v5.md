# Spec: Watch Together, Version 5 (chat in the phone and TV apps, a first-use card that really shows once, and chat shown only to people signed in with Tuvima ID)

> **Status:** Built (Locked by Shy, 2026-12-10; built 2026-12-10, Local checks L20 to L29 in the batch list) · **Version:** 5 (amends [Version 4](watch-together-v4.md), which stays as locked) · **Last updated:** 2026-12-09 · **Related docs:** [Watch Together v3](watch-together-v3.md) · [Watch Together v4](watch-together-v4.md) · [Tuvima contract](../contracts/self-hosted-apps-contract.md) section 14 · [Sign in without email](archive/sign-in-without-email.md) · [Reply to Tuvima on chat](../handoffs/2026-12-06-library-reply-chat-built.md)

## 1. Goal

Chat works today only in the Dashboard (browser). This version finishes it: people on the Android, Apple and TV web apps can chat too, the privacy card is shown once per profile (not again on every visit), and chat appears only for people signed in with Tuvima ID. A person signed in locally never sees chat controls, a button or a dead-end sentence.

## 2. What exists today (checked on main, 2026-12-09)

- **Dashboard chat** is built (PR 1628): Chat button, room, block, mute, report, reactions, the Engine side (server note, seat tickets, removal and Undo), and the away-ready fix.
- **First-use card** is built in the Dashboard, but it is remembered only until the page is closed. The code says so: the profile settings have no place for it yet. So today it comes back on every visit, on every device.
- **Local sign-ins** currently still see the Chat button and a dead-end sentence ("To chat, sign in to Library with Tuvima ID.") when they have no chat pass. The code also holds an unused "offer sign-in" flag.
- **Native apps have no Watch Together at all.** Version 1's native packet (WP4) is not in the Android, Apple or TV web code. So "chat in the apps" first needs the apps to be able to join a session. This is the biggest piece of work here.

## 3. Scope

**In scope**
- Watch Together sessions (invitation card, join, play in step, leave) on Android phone and tablet, Android TV, iPhone, iPad, Apple TV and TV web. Without these, there is no room to chat in.
- Chat on every one of those that is not a TV: the same panel, switch, block, mute, report, reactions and caps notes as the Dashboard.
- TVs: read-only chat and reactions, only when the TV app is signed in to Tuvima ID by pairing; otherwise reactions and "Chat on your phone" (v3 D25). Roku: no chat.
- One first-use card, kept on the Engine per profile, used by every app.
- Hiding every chat control from anyone not signed in with Tuvima ID (Dashboard and apps).

**Out of scope**
- Roku chat. Chat history. Anything that sends chat through Library's server. Relaying video through Tuvima (never).
- A "Sign in with Tuvima ID to chat" button (Shy, 2026-12-09: no button). Letting each profile link its own Tuvima ID.

## 4. Decisions

Carried over unchanged: one seat per profile under its own name, no kid seats or flag, any profile with access can chat, chat only through Tuvima Social, 3 rooms, 25 seats, 500 characters, no history, Library never stores chat.

- **D34 (new).** The first-use card's wording and the "this profile has agreed" answer both live on the Engine, and every app and the Dashboard read them from there. One text, one answer per profile. Agreeing on the phone means the TV and the browser do not ask again. Reason: Maintenance (one wording for the lawyer's review before beta) and Privacy (the person is told once, clearly, and the Engine keeps one yes or no, never chat).
- **D35 (new).** A person can take back their yes. Settings, Watching, shows "Chat card seen" with "Show it again"; this clears the answer. Reason: Reliability of consent.
- **D36 (replaces the earlier button idea, Shy 2026-12-09 and 2026-12-10).** Chat is a Tuvima service: it needs the server's plan and a person signed in with Tuvima ID. Watching together never depends on either. A person without both sees no Chat button, no panel, no reaction row, no card and no sentence about Tuvima ID. The household's own Tuvima ID is the only one that chats (Q1). Nothing about who the person is signed in as changes.
- **D37 (new).** A chat pass lasts 6 hours with no renewal. When it ends mid-film, the chat shows one quiet line, "Sign in again to keep chatting", for a person who is signed in with Tuvima ID. The film is never interrupted. If Tuvima confirms quiet renewal (our question 2 to Tuvima), the browser renews itself and this line appears only on the apps.
- **D38 (new).** Native apps get the pass through the server when the person signed in with Tuvima ID; when the app was signed in with Tuvima ID but holds no pass, it uses the app's own device sign-in (a short code approved at Tuvima ID). The code is large enough to read from the sofa on a TV. A locally signed-in app never offers it.

## 5. UI behaviour

| Situation | What the person sees |
|---|---|
| First time a profile opens chat, any device | The card "Before you chat" (six lines, Chat / Not now). After Chat, never again for that profile, on any device. |
| No Trove plan on the server, or the person is not signed in with Tuvima ID (at home or away) | Watching together as normal, with no chat controls, no card and no message about chat. |
| Signed in with Tuvima ID, a different ID than the household's | Not possible: only the household's ID signs in. |
| Pass ended after 6 hours | A quiet "Sign in again to keep chatting" line. Playback unaffected. |
| Phone | Chat panel is a sheet over the player (same as the Dashboard on a phone). Reactions in a row above the keyboard. |
| Tablet | Panel docked at the side, same as desktop. |
| TV (paired to Tuvima ID) | Read-only chat strip and reaction buttons on the remote. Message "Chat on your phone" to write. |
| TV (not paired) | Reactions only and "Chat on your phone". |
| Chat unavailable / plan paused | "Chat is unavailable" or "Chat is paused", as today. Playback unaffected. |

## 6. Data and model changes

- Engine: one per-profile flag, "agreed to the chat card" (profile settings), plus a read-only route that returns the card wording and the flag, and a route to set or clear it. Pre-release: no upgrade path needed (reset is fine).
- Engine: the chat status says "hidden" for a local sign-in, so no app draws chat for them.
- Contracts: new wire types for the card and the flag, with fixtures and snapshots updated.
- Apps: no storage of chat. The pass is held in memory only.

## 7. Work packets

**Wave 1 (shared, goes first)**
- **WT5-WP1 Engine: chat card and per-profile "agreed" answer (Standard).** Routes and settings key; Dashboard switches from the session-only store to the Engine. *Done when:* agreeing in one browser means a second browser (same profile) shows no card; a test covers it.
- **WT5-WP2 Engine and Dashboard: hide chat from local sign-ins (Standard).** Depends on WP1. *Done when:* a locally signed-in profile gets no Chat button, panel or note at desktop and phone widths; a Tuvima ID sign-in still does; tests cover both. The unused sign-in-offer flag and pass-status offer are removed.

**Wave 2 (native sessions, one packet per platform, at most 2 at once)**
- **WT5-WP4 Android phone/tablet: join and play in step (Complex).**
- **WT5-WP5 Android TV: join and play in step (Complex).**
- **WT5-WP6 Apple (iPhone, iPad, Apple TV): join and play in step (Complex).**
- **WT5-WP7 TV web: join and play in step (Standard).**
  Each uses the existing session routes and live events; no new Engine work. *Done when:* a session started in the Dashboard shows an invitation in the app and stays in step through pause, seek and episode change (test against a stand-in Engine).

**Wave 3 (chat in the apps; each depends on its wave 2 packet and on WP1 to WP2)**
- **WT5-WP8 Chat panel, Android phone/tablet (Complex).** Seat ticket, join frame, block/mute/report, reactions, caps notes, device sign-in code.
- **WT5-WP9 Chat panel, iPhone/iPad (Complex).**
- **WT5-WP10 Read-only chat and reactions, Android TV, Apple TV, TV web (Standard each).**
- **WT5-WP11 Docs: public chat page, wording, Roku note (Standard).** Docs repository PR paired with the app PRs.

Test chat against Tuvima's local run (Social at `http://localhost:5230/`, `watch_chat` on). Local checks are added to `engineering/validation/batch.md` by the build thread.

## 8. Local checks

- **L20.** Agree to the card on the phone; open chat on the Dashboard and the TV app as the same profile: no card. "Show it again" in Settings brings it back. Failure: asked again on another device, or never again after "Show it again".
- **L21.** Sign in locally (no Tuvima ID) and start or join a Watch Together session: no Chat button, panel, card or sentence about Tuvima ID anywhere. Sign in with Tuvima ID: chat appears. Failure: any chat control or Tuvima ID wording for the local person.
- **L22.** Household with no linked Tuvima ID: nobody sees chat. Link it: the person who signs in with it sees chat. Failure: a dead-end sentence or a chat control for a local sign-in.
- **L23.** Android phone, iPhone, iPad, Android TV, Apple TV, TV web join a Dashboard session and stay in step with it. Failure: drift over 2 seconds, or a device that cannot leave.
- **L24.** Two phones and the Dashboard chat in one room under their own profile names; a message appears everywhere; a late joiner sees an empty room. Failure: old messages or one shared name.
- **L25.** TV paired to Tuvima ID shows read-only chat; unpaired TV shows reactions and "Chat on your phone"; Roku shows no chat. Read it from the sofa: the device code is readable.
- **L26.** Leave a film running past 6 hours (or shorten the pass on Tuvima's local run): the quiet "Sign in again" line appears and the film keeps playing.

## 9. Risks and open questions

- **Risks.**
  - Wave 2 is the largest piece (native sessions were never built). Sizeable, but it only reuses existing Engine routes. *Reliability* risk is drift between devices; L23 checks it.
  - Two questions I put to Tuvima on 2026-12-06 (whether the device pass works for a server the person was only invited to, and whether quiet renewal after 6 hours is allowed) have no recorded answer. The spec assumes "no" and "browser yes, device no". If Tuvima answers differently, D37 and D38 shrink; nothing grows.
  - Children's privacy wording will be reviewed by Tuvima's lawyer before beta. The card text stays in one place (D34) so changing it is a one-line change on the Engine.
- **Q1 (answered, Shy 2026-12-09).** A locally signed-in profile chats only under the household's linked Tuvima ID. Each-profile linking is not built here.
- **Q2 (assumed, tell me if you disagree).** Native sessions are built in this same spec, in waves, not split into a separate spec. Reason: chat in the apps cannot exist without them.
- **Q4 (answered, Shy 2026-12-10).** Watch Together is a Library function and works for local and away people exactly as Version 1 and 4 built it, set up by the owner, with no Tuvima ID and no Trove plan needed. Chat is a Tuvima service: it needs the owner's Trove plan (`watch_chat`) and a person signed in with Tuvima ID. Without either, the room simply has no chat. Nobody is offered a chat button, a sign-in prompt or a Tuvima ID sentence.
- **Q3 (assumed).** The first-use card's "agreed" answer is kept on the Engine per profile, with "Show it again" in Settings.

## 10. Plain English summary

Chat already works in the browser. This version brings it to the phones, tablets and TVs, but those apps cannot join a Watch Together session yet, so they get that first. The privacy card will show once for each profile and then never again on any device, with a way to see it again. And chat shows only for people signed in with Tuvima ID: anyone signed in locally sees no chat at all, with no button and no dead-end message. Nothing about chat, video or who can watch changes: chat still goes only through Tuvima, and video never does.
