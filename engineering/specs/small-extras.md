# Spec: Small extras (messages to the household, expiring share link, theme music, weekly digest, app icon)

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** notifications-and-delivery · remote-access · users-profiles-households · native-apps · Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9

Locked by Shy on 2026-12-01 ("lock them with all recommendations").

**Settled at lock (Shy, 2026-12-01, all recommendations): Q1 A (share links always need a sign-in or invitation) and Q2 A (digest on Monday morning). The share link needs the security review gate before it is built.** Build starts after the finishing cycle.

## 1. Goal
Five small things people like, each cheap and private.

## 2. Scope
In: (a) a message from an administrator to the household; (b) a link to share one title for a limited time; (c) theme music on film, show and collection pages; (d) a weekly activity digest per profile; (e) a choice of app icon. Out: public links with no sign-in, anything that sends data to outside services other than the destinations the administrator already set up.

## 3. Decisions made (proposed)
- **D1. Household message.** An administrator can send a short message (for example "Server restarts at 9") to everyone or chosen profiles; it arrives as a normal notification (in app, and on the destinations each person set up). Kid profiles see it too. Not stored longer than 30 days.
- **D2. Expiring share link for one title.** An administrator or profile with permission creates a link for one title, with an expiry (1 day to 30 days) and a use count. The person opening it signs in to the Library (or is invited, using the Remote access invitation already built); it never opens the title to anonymous viewers. It only works where the person can reach the server: at home, or by the away route the owner set up. The link shows no other library content. The creator can revoke it any time. Reason: Privacy; matches "no public doors".
- **D3. Theme music.** A file named `theme.mp3` (or similar) next to a title or in its folder plays softly on its page, off by default per profile, never on phones' lock screens, stops when playback starts. Nothing is downloaded.
- **D4. Weekly digest.** A short summary of the week for each profile (what you watched, listened to, read; what was added): shown in the app and optionally sent through the profile's notification destinations. Built from local data only. Off by default; kids' digests go to a parent if the parent chooses.
- **D5. App icon.** Phone and TV apps offer a few alternative icons in Settings > Experience. No effect on the server.

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| Message | Settings > Notifications > Send a message; a text box, who gets it, Send |
| Share | Title menu > Share link, with expiry, uses, Copy and Revoke |
| Link opened without access | A plain page: sign in, or "You need an invitation" |
| Theme music | A mute/unmute speaker on the page |
| Digest | A card on Home on Mondays and an optional notification |
| Icon | A row of choices with preview |

## 5. Data / model changes
Messages (short-lived), share links (token, title, expiry, uses, creator), per-profile digest and theme-music switches, per-device icon choice. No change to media.

## 6. Work packets (proposed)
- **WP1 Household message (Standard).**
- **WP2 Expiring share link (Complex; security review).**
- **WP3 Theme music (Standard).**
- **WP4 Weekly digest (Standard).**
- **WP5 App icon (Mechanical per platform).**

## 7. Local checks
- **L1.** Message reaches a phone and a TV profile.
- **L2.** A share link works once for a signed-in guest and refuses after expiry or revoke; it never shows other titles.
- **L3.** Theme music plays quietly and stops with playback.
- **L4.** Digest shows correct counts for a test profile.
- **L5.** Icon changes on a phone.

## 8. Risks and open questions
- **Risks:** share links are a new door; they need the security review gate, no anonymous access, and rate limits.
- **Q1.** Share link requires sign-in: A) yes (recommended), B) allow a no-sign-in link for home network only.
- **Q2.** Digest day: A) Monday morning (recommended), B) person chooses.

## Plain English summary
Five small touches: tell your household something, share a title for a limited time with someone you invite, play a theme tune on a page, get a weekly recap, and pick an app icon. All of it stays on your server.
