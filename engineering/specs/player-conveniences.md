# Spec: Player conveniences (per-show language, subtitle style and timing, auto-skip, skip lengths, audio tracks)

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** [Product overview](../product/overview.md) · Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9 · unified-player-v2 (archive) · player-controls-v3 · playback-path · plugin-architecture (Skip markers) · native-apps (player contract)

Shy, 2026-12-01 (B): draft everything left from the Plex review.

Locked by Shy on 2026-12-01 ("lock them with all recommendations").

**Settled at lock (Shy, 2026-12-01, all recommendations): Q1 A (auto-skip default is Ask; Auto is a per-person choice) and Q2 A (subtitle style can also be set per show).** Build starts after the finishing cycle.

## 1. Goal
Small player choices that Plex users ask for, kept in one place and the same on every device: what language a show uses, how subtitles look and line up, skipping that needs no tap, and clear audio and subtitle names.

## 2. Scope
**In:** per-show audio and subtitle language; subtitle style (size, colour, background, position) changeable while playing; subtitle timing nudge and automatic sync; auto-skip for intro, credits and recap; custom skip-back and skip-forward lengths; named audio and subtitle tracks; external audio files next to a video.
**Out:** new skip detection (the Skip markers plugin owns that); a subtitle editor; downloading subtitles from new sources (existing providers stay).

## 3. Decisions made (proposed)
- **D1.** Order of choice for audio and subtitle language: this show's choice, then the profile's preference, then the file's default. Setting it is one tap in the Audio and subtitles panel: "Use for this show" (a remembered choice per profile, follows the person across devices, as with other per-profile settings).
- **D2.** Subtitle style lives in the same panel as a small "Style" page, reachable while playing and without leaving the film, with live preview on the picture. One style per profile, with an optional "this show only". TV apps show the same page with big controls.
- **D3.** Subtitle timing: a nudge control (earlier or later in 0.1 second steps), remembered per file. Automatic sync is offered when a second subtitle or the audio gives a reliable anchor; if it cannot sync it says so plainly. It never changes the original subtitle file.
- **D4.** Auto-skip is a per-profile choice for each marker kind (intro, credits, recap, commercials): Off, Ask (the existing button, default), or Auto. Auto shows a two-second "Skipping intro" with an Undo before it jumps. Reason: fewer taps without surprise.
- **D5.** Skip lengths: back 5, 10, 15, 30 seconds and forward 10, 15, 30, 60 seconds, per profile, on every device. The existing 10 and 30 stay the defaults.
- **D6.** Track names: audio and subtitle tracks show language, format and role in plain words ("English, 5.1, Commentary"), from the file, with the person able to rename a track on the title (a local override, never written into the file unless file write-back is on).
- **D7.** External audio: an audio file with the same name as the video (for example `Movie.en.ac3`) appears as an extra audio track, like external subtitles already do.
- **D8.** One list of playback options is served by the Engine and drawn by every client (existing rule from playback-path D15), so these settings appear everywhere without per-app work.

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| Open Audio and subtitles | Language rows, a "Use for this show" switch, a Style button, a Timing nudge |
| Style | Size, colour, background, position with a live preview; Reset |
| Auto-skip on | A brief "Skipping intro" banner with Undo |
| Skip lengths | Settings > Profile > Playback, one row each |
| No second subtitle to sync with | "Can't sync automatically, use the nudge" |
| Phone | Same panel as a bottom sheet; TV same controls with focus |

## 5. Data / model changes
Per-profile settings (marker modes, skip lengths, subtitle style, per-show language choices), per-file subtitle offset, optional track-name overrides. No change to media files. Pre-release: no conversion.

## 6. Work packets (proposed)
- **WP1 Settings model and Engine-served options (Standard).**
- **WP2 Per-show language choice (Standard).** Depends WP1.
- **WP3 Subtitle style page, all clients (Standard per platform).** Depends WP1.
- **WP4 Subtitle timing nudge and auto-sync (Complex).** Depends WP1.
- **WP5 Auto-skip modes and Undo (Standard).** Depends WP1.
- **WP6 Skip lengths (Mechanical).** Depends WP1.
- **WP7 Track naming and external audio (Standard).** Depends WP1.
- **WP8 Docs (Mechanical).**

## 7. Local checks
- **L1.** Choose Japanese audio with English subtitles on one show: the next episode and another device use it; another show is unaffected.
- **L2.** Change subtitle size and background while playing on desktop, phone and a TV.
- **L3.** Nudge a late subtitle; reload; it stays.
- **L4.** Auto-skip on: intro skips with Undo working.
- **L5.** A `.ac3` file beside a video shows as an audio track.

## 8. Risks and open questions
- **Risks:** auto-sync can be wrong, so it must be labelled and reversible; auto-skip depends on marker accuracy.
- **Q1.** Auto-skip default: A) Ask (recommended), B) Auto for intros.
- **Q2.** Subtitle style per show as well as per profile: A) yes (recommended), B) per profile only.

## Plain English summary
Pick your language once per show and it sticks on every device. Change how subtitles look or line up while the film plays. Let intros and credits skip themselves if you want. Choose how far the skip buttons jump.
