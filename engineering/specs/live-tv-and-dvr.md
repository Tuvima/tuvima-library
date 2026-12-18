# Spec: Live TV and recording (DVR)

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** [Product overview](../product/overview.md) · Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9 · developer-tools (Live TV "only has to remain possible", WP22) · playback-path · native-apps · remote-access

Shy answered "write the spec now, build after the finishing cycle" (2026-12-01, 1A). 

Locked by Shy on 2026-12-01 ("lock them").
**Settled at lock (Shy, 2026-12-01):** Q3 A (commercial skip reuses the Skip markers plugin) and Q4 A (the Engine records with no screen open) were taken as recommended. Q6 (which guide provider sits behind the subscription, with cost, licensing and regions) stays open and gates only the paid-guide packet; the free guide, tuners, IPTV and VPN work do not wait for it. The WireGuard licence check (AGPLv3-compatible) must pass before the VPN packet starts. Build starts after the finishing cycle.

## 1. Goal
Watch live over-the-air TV in Library and record shows to keep, on phone, tablet, desktop and TV, with no Tuvima account needed (an optional paid guide comes with either Tuvima+ plan when available). Recordings land in the Library like any other TV, so they get artwork, resume, My List and profiles.

## 2. Scope
**In scope**
- IPTV as a source of channels (Shy, 2026-12-01): a playlist file or address (M3U) from the person's own provider, with its guide as an XMLTV file or address, treated the same as a tuner. Also provider-style "Xtream" sign-in if it is only a login to the same playlist and guide. Library supplies no channels or providers.
- Reaching external sources through a VPN (Shy, 2026-12-01): see D13.
- Network tuners (HDHomeRun style) and USB tuners (Shy, 1B, 2026-12-01). USB tuners need driver and OS support, so the spec lists which are supported per operating system.
- A channel list, a guide, live watching, pause/rewind while live, one-off and series recording, a recordings page, "record what I am watching".
- Guide data: free by default (the broadcast's own on-air guide from the tuner, plus an optional XMLTV file or address the person supplies). An optional richer paid guide, offered as part of either Tuvima+ plan when available (Shy, 2B, 2026-12-01).
- Phone and TV parity (section 4).
**Out of scope**
- Third-party paid guide services other than Tuvima's own. Cable or streaming "TV Everywhere" logins. Cloud DVR. Transcoding for remote viewing beyond what the playback path already does. Internet radio. Sports-specific features.
- Tuner setup on a phone (setup stays on the desktop, like library setup).

## 3. Decisions made (proposed)
- **D1.** Live TV is a new library kind (Live TV) with its own page under Watch, shown only once a tuner is added. Reason: Ease of use; nothing new appears for people who never use it.
- **D2.** Tuner discovery on the home network is automatic; the person confirms. Reason: Privacy and ease; no outside calls.
- **D3.** Guide data: use the tuner's on-air guide first (free, no account). A person may add an XMLTV file or address. The richer paid guide is part of either Tuvima+ plan when available and is strictly optional: Live TV works fully without it, no account is needed for the free path, and nothing contacts a guide service unless the person turns the subscription guide on. What the subscription guide sends (region and channel list only, never viewing history) is named before it is turned on. Reason: Privacy; keeps the no-account promise for everyone not subscribing.
- **D4.** Live viewing goes through the existing playback decision ladder (direct, repackage, convert sound, encode) so every device gets a stream it can play. Reason: Reliability; one playback path.
- **D5.** Recordings are saved as ordinary files into a folder the administrator picks and are ingested as TV (matched to TheTVDB, Needs Review when unsure). Reason: Maintenance; no second storage system.
- **D6.** Series recording rules: new episodes only or all, keep last N, start early / end late. One rule list, no separate "priority" screen at first. Reason: fewer controls.
- **D7.** Tuner capacity: Library tells you how many shows can record or play at once and refuses with a plain sentence when the tuners are busy; it never silently drops a recording.
- **D8.** Profiles: guide and live viewing follow library access; recording needs a permission the administrator gives per profile (kids off by default).
- **D9.** Remote viewing uses the same remote-access rules as video (opt-in, password). Casting follows the existing home-network-only rule.
- **D11.** IPTV sources. Adding a source asks for a playlist address or file, and optionally a guide address or file; Library matches guide to channel by the playlist's own channel id, then by name, and shows what it could not match. Big playlists (thousands of channels) open with every group hidden except the ones the person ticks, with search. Provider addresses often contain a password, so they are stored encrypted like plugin keys and never shown in logs. Refresh runs on a schedule the person sets, and a failed refresh keeps the last good list with a plain note. Video on demand from a provider is out of scope.
- **D12.** Connection limits. An IPTV provider allows a set number of simultaneous streams; each source has a "streams at once" number the person sets, and tuner-busy messages (D7) use it. Recording from IPTV counts like a tuner.
- **D13.** VPN to external sources. Library does not bundle or sell a VPN. Each source can be set to "Go through this VPN" using one the person already runs (a VPN connection on the server computer or a WireGuard configuration they paste in). Only Live TV traffic to that source uses it, never the rest of the Library, and Library says plainly when the VPN is down and the source is paused rather than falling back to an open connection. Reason: Privacy; nothing leaks around the VPN. See Q7.
- **D10.** Parental ratings from the broadcast guide are honoured by the same content-limit settings.

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| No tuner | Live TV does not appear in Watch. Settings > Libraries offers "Add a tuner" |
| Normal | Guide grid (time across, channels down) on desktop and TV; on phone a list of channels with "now and next" and a time scrubber; tap a show to watch or record |
| Watching live | Standard player with live badge, pause and rewind to when you tuned, "Record this" button |
| Scheduling | One window: this show / all new episodes, start early, end late, keep how many |
| Recordings | Page of Upcoming, Recording now, Recorded (grouped by show), with space used |
| Tuners busy | Plain sentence naming what is using them and the choice to stop one |
| Guide missing | Channels still play; guide row says "No guide data" with a button to add a guide source |
| Disk nearly full | Warning on Recordings and a notification; new recordings pause, never delete old ones |
| TV | Same screens; remote-friendly grid with focus that never jumps; Back steps out one level |
| Phone | Everything except tuner setup |

## 5. Data / model changes
New stored items: tuners, channels (with user names, order, hidden), guide entries (rolling window), recording rules, scheduled and finished recordings. Recorded files enter the normal library data. Pre-release: a reset is acceptable.

## 6. Work packets (proposed, sizes to be confirmed)
- **WP1 Tuner discovery and channel list (Complex).** Find network tuners, import channels, rename and reorder. Done when: a fake tuner in tests yields a channel list the page shows.
- **WP1b IPTV sources (Standard).** Playlist and guide import, scheduled refresh, encrypted address storage, stream-count limit, group filtering. Depends WP1.
- **WP1c VPN routing per source (Complex).** Depends WP1b and Q7.
- **WP2 Guide data (Standard).** On-air guide plus optional XMLTV; rolling window; "now and next" read. Depends WP1.
- **WP3 Live streaming through the playback ladder (Complex).** Start, pause, rewind-while-live, end. Depends WP1.
- **WP4 Recording engine (Complex).** Rules, scheduler, tuner conflicts, start early/end late, disk guard, durable job rows. Depends WP2, WP3.
- **WP5 Ingest recordings as TV (Standard).** Naming, TheTVDB matching, Needs Review. Depends WP4.
- **WP6 Dashboard pages incl. phone layout (Complex).** Guide, scheduling window, recordings. Depends WP2, WP4.
- **WP7 TV and phone apps (Complex, one per platform).** Android, Apple, Roku, TV web. Depends WP6 and the player contract.
- **WP8 Permissions, notifications, docs (Standard).**

## 7. Local checks
- **L1.** With a real network tuner and antenna: channels appear, a live channel plays on desktop, phone and a TV.
- **L2.** Schedule a show, watch it appear in Recordings and in TV; failure: missing end, wrong show, duplicate.
- **L3.** Two recordings plus live viewing on a two-tuner box: the third is refused with a plain sentence.
- **L4.** Recording while the computer sleeps or the Engine restarts resumes or reports honestly.

## 8. Risks and open questions
- **Risks:** needs real hardware to prove; guide quality varies by region; recordings can fill disks; legal wording about recording differs by country (Library only records what the person's own tuner receives).
- **Answered 2026-12-01:** Q1 B (network and USB tuners); Q2 B (a paid guide, as part of either Tuvima+ plan when available).
- **Answered 2026-12-01:** Q5 A (ship the free guide first; add the subscription guide when the premium tier exists).
- **Answered 2026-12-01:** Q7 A (WireGuard configuration pasted in, only Live TV traffic, kill-switch; WireGuard needs a licence check before build). Q8 A (docs say use a provider you are entitled to; no acknowledgement screen).
- **Q6.** Which guide provider sits behind the subscription (licensing and cost, region coverage) is unresolved; needs a terms and cost check before any build.
- **Q3.** Commercial skip on recordings: A) reuse the existing Skip markers plugin (recommended), B) later.
- **Q4.** Does a phone alone need to start a recording when no desktop is open? The Engine already runs on the server, so yes (recommended, no extra work).

## Plain English summary
Library gets a Live TV guide and recording. You plug in a network antenna box, Library finds it, shows the channels, and you can watch live or record shows on any phone, tablet or TV. Recordings become normal TV in your Library. It uses only free guide data and nothing leaves your network unless you add a guide address yourself.
