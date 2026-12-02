# Spec: Watch Together (home and away)

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9 · remote-access (D13, D15) · playback-path · unified-player-v2 · users-profiles-households

Shy, 2026-12-01 (2): plan it for home networks AND remote networks; the point is to watch together with friends on the same server, wherever they are.

Locked by Shy on 2026-12-01 ("lock them").
**Settled at lock (Shy, 2026-12-01):** Q3 A (music and audiobook sessions come later, not in this spec). Build starts after the finishing cycle.

## 1. Goal
Two or more people who can use the same Library start the same film or episode together, in sync, with shared pause, play and seek, from any phone, tablet, TV or the Dashboard, at home or away.

## 2. Scope
**In scope:** a shared session in the player; invite from inside the player; sync of play, pause, seek, speed and the chosen episode; a small "who's here" strip; works for friends who joined through Remote access invites; TV shows with Up next kept together; leaving and rejoining.
**Out of scope:** video or voice chat (use any chat app), text chat at first, public sessions, sessions with people who have no profile on the server, music listening parties (later), screen sharing.

## 3. Decisions made (proposed)
- **D1.** Everyone streams from the host's Engine, each at the quality their own connection and device need (existing playback ladder). Nothing goes through a Tuvima server. Reason: Privacy.
- **D2.** Only people who already have a profile on this Library with access to that title can join. Friends away from home must already be set up through Remote access (password, invite QR). Reason: respects the standing rule that outside access is opt-in and needs a password.
- **D3.** Watch Together is not casting. The "casting is home-only" rule is unchanged: a friend never gets a cast link. They play in their own app.
- **D4.** The session is a lightweight "room" the Engine keeps while people are in it. It holds only: title, position, play state, who is in. It is not stored after the last person leaves. Reason: Privacy, Maintenance.
- **D5.** Sync model: the Engine is the clock. Each player reports its position; players that drift more than about 1.5 seconds quietly catch up (small speed nudge, then a jump). Any member may pause; the pause is shown with who did it. Host-only control is a setting on the session. Reason: fewer controls, fewer arguments.
- **D6.** Starting: "Watch together" button in the player and on the title page opens a window: invite list (people with access to the title who are online or have the app), one "Start". Invitees get a notification and a button to join. Reason: Ease of use.
- **D7.** Kid profiles can join only when the parent profile allows it.
- **D8.** Subtitles and audio track are each person's own choice. Reason: friends often differ.
- **D9.** If a joiner's connection cannot keep up, they get a plain note and a lower-quality stream; they never hold back the others (the room does not wait longer than 10 seconds).
- **D10.** Remote friends' bandwidth comes from the host's upload. Library shows the host a plain estimate before inviting remote friends ("About 4 Mbps per person at 1080p").

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| Start | Button in the player menu and title page; list of people; Start |
| Invited | Notification (existing delivery), tap opens the title already joined |
| In a session | Small strip of avatars, a "Together" badge, normal controls; who paused is shown for 3 seconds |
| Someone leaves | Their avatar fades; session continues |
| Host leaves | Session continues if another member holds control; otherwise it ends with a plain note |
| Drift | Quiet catch-up; a "Catching up" label only if over 3 seconds |
| Away friend not set up | The window says "Not set up for away" with a link to Remote access invite (admin only) |
| Phone | Full: start, join, leave, who's here. TV: join from notification or Up next; remote-friendly |

## 5. Data / model changes
No stored data except an optional per-profile setting ("allow invites"). Session state lives in memory in the Engine. Uses the existing live connection channel (SignalR).

## 6. Work packets (proposed)
- **WP1 Session service and sync protocol (Complex).** Rooms, membership, clock, drift rules. Done when: tests with fake players stay within 1.5 s.
- **WP2 Permissions and invites (Standard).** Access check, notifications, kid-profile rule. Depends WP1.
- **WP3 Dashboard player UI (Standard).** Depends WP1.
- **WP4 Native apps: Android, Apple, Roku, TV web (Complex per platform).** Depends WP1 and the player contract.
- **WP5 Remote readiness and bandwidth estimate (Standard).** Depends WP2.
- **WP6 Docs and notification text (Mechanical).**

## 7. Local checks
- **L1.** Two devices on the home network stay in sync through pause, seek and episode change.
- **L2.** One away friend (phone on mobile data) joins through the Remote access route and stays in sync.
- **L3.** A friend with no profile cannot join; a friend without remote setup sees the plain note.
- **L4.** A weak connection drops quality without stalling the others.

## 8. Risks and open questions
- **Risks:** host upload is the limit for several remote friends; subtle sync problems on TV apps; access rules must be tight so a session link never leaks content.
- **Answered 2026-12-01:** Q1 A (anyone may pause or seek); Q2 A (no chat at first).
- **Q3.** Music and audiobooks: A) later (recommended), B) same spec.

## Plain English summary
Pick a film, tap Watch together, choose friends who already have a profile on your server. Everyone watches in step, pause and seek together, on a phone, TV or computer, at home or away. Away friends must already be set up with a password through Remote access. Everyone streams from your server, nothing goes through anyone else's.
