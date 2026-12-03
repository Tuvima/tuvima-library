# Spec: Music: similar songs and radio, multi-artist albums, CUE sheets, internet radio

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** music-player-and-queue · listen-playlists (archive) · plugin-architecture (Local AI, ListenBrainz) · Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9

Shy, 2026-12-01: similar songs should help build a radio-type feature.

Locked by Shy on 2026-12-01 ("lock them with all recommendations").

**Settled at lock (Shy, 2026-12-01, all recommendations): Q1 A (small local audio model plus tags; the model's licence must be checked, AGPLv3-compatible only, before it is used), Q2 A (internet radio included, off by default), Q3 A (radio on TV too).** Build starts after the finishing cycle.

## 1. Goal
Start from any song, album, artist or playlist and get an endless run of fitting songs from your own music, with a "Similar songs" list on every song. Phone first.

## 2. Scope
**In:** a local sound-and-tag similarity for songs; "Similar songs" list; radio from a song, artist, album, playlist, genre or mood, that never ends; multiple artists per song and album shown and credited correctly; CUE sheet support for one-file albums; an optional internet radio directory.
**Out:** streaming services, suggestions from other people's listening, sharing playlists, any sending of your listening history anywhere.

## 3. Decisions made (proposed)
- **D1. Similarity is computed on your machine.** For each song the Engine builds a small fingerprint of its sound (using the local Local AI tools and the audio itself) plus its tags (genre, year, mood words), then compares. Nothing leaves the machine. Reason: Privacy; "free sources only".
- **D2. Optional free hints.** MusicBrainz tags and ListenBrainz's public "similar artists" data may refine results if the person has turned on that provider; never required, and no listening history is sent.
- **D3. Analysis runs in the background,** a few songs at a time, at low priority and never during playback; Library activity shows progress ("Analysing your music: 4,210 of 12,800"). The feature works partly as it fills (songs not yet analysed use tags only).
- **D4. Radio is a queue that refills itself.** It starts with the seed, keeps the next 10 songs ready, avoids repeats, and mixes familiar and less-played songs with a "Familiar / Mixed / Adventurous" setting. Thumbs up and down (existing taste signals) steer it. The seed and current mix show in the queue and can be saved as a playlist.
- **D5. Where it appears:** "Start radio" on a song, album, artist and playlist menus; a "Radio" row on Listen; "Similar songs" on the song and now-playing views. Same on phone, desktop, TV and car apps (car: radio stations only, no typing).
- **D6. Multiple artists:** a song can credit several artists (main, featured), shown as "Artist feat. Artist". Album artist is separate. Browsing by artist lists a song under every credited artist. Matching uses what the file and music providers say.
- **D7. CUE sheets:** a `.cue` beside one big audio file (FLAC, APE, WV) shows as separate tracks without altering the file. Gapless playback between them.
- **D8. Internet radio (optional):** a built-in directory of free public stations (from the open Radio Browser community directory), per-profile favourites, plays in the same player. Off until the administrator turns it on, since it contacts an outside directory and the stations themselves; the settings page names that before it is enabled.

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| Song menu | Start radio, Similar songs |
| Similar songs | A list of 20 with a reason chip ("Same mood", "Similar sound") and Play, Add to queue |
| Radio playing | Now playing with a "Radio: from <seed>" label, thumbs, a Familiar to Adventurous slider, Save as playlist |
| Library still analysing | A quiet note on the radio screen with progress; results use tags until ready |
| No analysis tools | Similar songs uses tags only and says so |
| Phone | Everything above; car apps: radio stations list only |

## 5. Data / model changes
A per-song fingerprint (small, stored locally and rebuilt on request), credited-artist links, CUE track mappings, per-profile radio settings and station favourites. Pre-release: reset acceptable.

## 6. Work packets (proposed)
- **WP1 Song fingerprint and tag similarity service (Complex).**
- **WP2 Background analysis job and progress line (Standard).** Depends WP1.
- **WP3 Similar songs endpoint and list UI (Standard).** Depends WP1.
- **WP4 Radio queue (refill, steering, save as playlist) (Complex).** Depends WP3.
- **WP5 Radio entry points on all clients (Standard per platform).** Depends WP4.
- **WP6 Multiple artist credits (Complex; touches identity and browse).**
- **WP7 CUE sheet support (Standard).**
- **WP8 Internet radio directory (Standard).** Depends admin setting.
- **WP9 Docs (Mechanical).**

## 7. Local checks
- **L1.** On a real music library, analysis finishes without slowing playback; Similar songs for a known song is sensible.
- **L2.** Start radio from a song: it keeps going, no repeats within the session.
- **L3.** A song with two credited artists lists under both.
- **L4.** A FLAC plus CUE shows separate tracks and plays gaplessly.
- **L5.** Internet radio plays a free station on phone and desktop.

## 8. Risks and open questions
- **Risks:** quality of local similarity is unproven; analysis time on big libraries; licence of any audio-analysis model must be checked (AGPLv3-compatible only).
- **Q1.** Similarity approach: A) a small local audio model plus tags (recommended), B) tags only to start.
- **Q2.** Internet radio: A) include it, off by default (recommended), B) leave out.
- **Q3.** Radio from a playlist or artist on TV: A) yes (recommended), B) phone and desktop first.

## Plain English summary
Pick a song and Library finds songs from your own collection that sound or feel like it, then keeps playing more, a radio of your music. It all happens on your machine. It also credits songs with several artists properly, handles one-file albums with a CUE sheet, and can optionally tune public internet radio stations.
