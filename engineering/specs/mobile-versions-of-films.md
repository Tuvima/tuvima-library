# Spec: Automatic mobile versions of films

> **Status:** Locked · **Version:** 11 · **Last updated:** 2026-12-02 · **Related docs:** [Playback path](playback-path.md) · [Native apps](native-apps.md) · [Videos](videos.md) · [Mock-ups](../design/mockups/mobile-versions-of-films.html)

## 0. Product walkthrough (plain English)

**Today.** A phone or tablet gets an offline copy only when someone asks for it, and that request is made on the spot. The copy is made by the computer's processor only, picture only (8-bit H.264, 540p "small" or 720p "standard"), first audio track only. One picture conversion holds its slot for the whole film, and how many run at once is a setting, not something the Engine has measured for the conversion job itself.

**Proposed.**
1. **The Engine measures this computer first.** A short test encode on the real encoder (graphics card if it works, processor otherwise) tells the Engine how many times faster than the film's running time it can convert, for each quality. Until a computer has been measured, no conversion starts and nothing is guessed from core counts. If someone asks for a copy before the first measurement, the app shows "Checking this computer" once (about a minute or two), then continues.
2. **Every film gets a mobile version automatically.** After a film is identified, the version is queued at low priority. It runs only in the active hours, 1 AM to 5 AM every night unless changed. An optional "also when idle" switch, off by default, lets it run at other quiet times too. Newest films first.
3. **Anyone can ask for a copy now.** "Make mobile version now" (Dashboard, phone, tablet) jumps the queue. There is one mobile size only (Shy 12-02), so there is no quality choice anywhere.
4. **Conversions run on a schedule and on demand, both visible.** Settings > Tools > Mobile versions shows the measured speed, the schedule (window plus "also when idle"), how many films are done, how many are waiting, and a time estimate based on the measurement. Pause, Run now and Measure again buttons.
5. **Sizes aim at Netflix's offline downloads.** The one size mirrors Netflix Standard: ≈ 0.35 GB per hour (a two-hour film ≈ 0.7 GB). To get there we keep one audio track in stereo, keep text subtitles as tiny side files, drop picture subtitles and surround sound, and turn HDR into normal colour.
6. **The phone apps and the browser all show the same thing:** "Ready to download · 0.7 GB" or "Preparing · about 40 minutes", Phone equals desktop. No quality picker.

**What stays the same:** your original files are never touched; Series episodes, music and audiobooks keep today's behaviour (films only for now); the laptop "smaller copy" belongs to the future desktop app and is on the backlog, not here.

**Acceptance criteria**
- A1. On a computer with no measurement, nothing converts until the measurement has run; the result is shown in Settings with the date.
- A2. Two hour test film: the copy is 0.6–0.9 GB.
- A3. The copy has one stereo audio track in the profile's language (else the film's original language) and no picture subtitles; text subtitles for the same languages play from side files.
- A4. A new film appears in the queue within a minute of being identified and is made inside the window or while idle, never while someone is playing at the cost of that playback.
- A7. Outside the active hours, or while paused, no background conversion starts, a running film stops within one piece and later resumes from where it was; live playback still works.
- A5. "Make now" on a film starts it ahead of the automatic queue; the phone shows Preparing, then Ready.
- A8. A film gets `- Mobile` beside it in a Managed folder, never in a Read-only folder, and is never imported as a second film.
- A9. An extra rule for 4K films makes High only for them, after all Mobile versions, and a film already at 1080p or lower in a format every device plays gets no High.
- A10. Nothing is removed while storage is under 90%; an extra unused for 30 days is removed only at 90% or more, after the warning, and Keep stops it.
- A11. A device that cannot play the original (or is on a weak connection or data saver) is given Mobile with no live conversion; with Mobile and High both ready, a slow connection moves down and later up with no restart and no change in sound.
- A6. Android, iPhone/iPad and the Dashboard on a phone all show the same state and size text.

## 1. Goal

Films are ready to take on a phone before anyone asks, at sizes close to what streaming services download, without slowing down playback at home and without guessing what the computer can handle.

## 2. Scope

**In scope**
- Measuring conversion speed per quality and encoder, stored with date and hardware, re-run on demand and when hardware changes.
- One default mobile size for films (Mobile), built automatically, plus one optional extra, High (1080p), made on demand or by Settings rules, and only where it adds something.
- Where the copies live and what they are called (beside the film, Plex/Jellyfin style), and how Library's own scanner recognises them.
- Automatic clean-up of unused extra versions, with warnings first.
- Choosing a ready version when streaming to phones and tablets, and switching between versions during playback as the connection changes.
- A queue with schedule (window plus idle), priority (on demand first, then newest films), pause, run now, estimates.
- What is kept and cut inside a copy (audio, subtitles, picture, colour).
- Storage cap and clean-up rules for automatic copies.
- The same status and quality choice in the Dashboard (phone/tablet/desktop) and the Android, Apple apps (Roku/TV apps have no offline downloads).

**Out of scope**
- Laptop "smaller copy" through the future desktop app (backlog, Shy 12-02).
- TV episodes, music, audiobooks, photos and videos in folders (later, same machinery).
- Changing how live playback conversion itself works (Playback path spec). This spec only adds choosing a ready version before any live conversion is needed.
- HEVC/AV1 offline copies (see Q4).

## 3. Decisions made

- **D1.** Measure first, never guess (Shy 12-02). One measurement per computer and encoder; it decides how many conversions run together and the time estimates.
- **D2.** Conversions run on demand and on a schedule (Shy 12-02). Films get a mobile version automatically (Shy 12-02).
- **D3.** Size target mirrors Netflix's Standard offline download (Shy 12-02), checked against what Netflix publishes and what reviewers measured (section 4).
- **D4.** Only one smaller size (Shy 12-02). Today's mobile-small, mobile-standard choice goes away for films.
- **D5.** All films get the mobile version automatically, newest first, in the active hours: 1 AM to 5 AM every night by default (Shy 12-02, after hours; confirmed after a 6 AM suggestion). "Also when idle" exists but is off by default.
- **D6.** One audio track, stereo, profile language else original; text subtitles kept as side files; picture subtitles dropped, burned in only for foreign-language films with no text subtitle (Q3a A, Q3b A).
- **D7.** H.264 now; HEVC maybe later (Q4A).
- **D8.** Storage cap 500 GB (existing setting), stop and tell when full. Amended by D16 for extra versions; the Mobile version is never removed automatically.
- **D9.** Pause and resume mid-film is part of the first build (Shy 12-02: a server shared with other things must be able to stop background work). A film is converted in pieces of about 10 minutes, so a pause, a closed window or a viewer needing the slot stops it at the next piece and it later resumes without starting over (Q6A, moved up).
- **D12.** (Version 2, Shy 12-02) Active hours are a weekly grid of hours switched on or off by click or drag, not typed start and end times.
- **D13.** (Version 3, Shy 12-02) The film page only shows the state in the "..." menu; the controls live in an editor tab (Mobile version) whose buttons act at once like artwork.
- **D11.** Settings for when conversion may run (Shy 12-02): see section 6b. They govern background and automatic conversions. A person watching is never blocked: live playback conversion is unaffected by the window, only by the slot limit.
- **D14.** (Version 5, Shy 12-02) Mobile stays the default and is always made first, for every film. The only extra is **High** (1080p, about 2.5 GB per hour; stereo like Mobile, the original's surround stays with the original and is chosen separately, see D18). There is no Medium: it added a rung nobody needed. High is made on demand from the editor's Versions tab and by Settings rules ("Also make High for films that match…": library or folder, genre, tag, rating, added in the last N days, on My List; resolution above 1080p), built with the Collections rule builder, with an estimate before saving. Library skips a High that would add nothing: when the original is already 1080p or lower and plays on every device Library knows about, High is not offered and rules do not make it. A newly added film's High goes ahead of older films', but after every Mobile version. This amends D4.
- **D15.** Copies live beside the film in Managed folders, named `Title (Year) - Mobile.mp4` and `Title (Year) - High.mp4` (the Plex and Jellyfin version pattern; the labels are fixed words). (Version 6, Shy 12-02) Mobile versions need a folder Library manages: in a Read-only folder, or when File write-back is off, Library never writes anything, so no mobile versions are made for those films. It is a plain on/off: managed means on, read-only means off. There is no separate Versions folder and no cache copy. Library's own scanner recognises these names as versions of the film, not new films. After a move or rebuild Library finds existing copies by name, checks them against the film and only remakes missing or non-matching ones. So a film backup covers them.
- **D16.** Clean-up: an extra version (High) is removed only when it has been unused for 30 days (not streamed, not downloaded, not listed as downloaded by a connected device) AND storage is at 90% of the limit or more. Plenty of space means nothing is removed. The oldest unused High goes first, until usage is under 80%. The Mobile version is never removed automatically. Warnings come first: at 85% a banner in Settings and a notification say what will go and how much space that frees; the planned removals are listed for 3 days, each with Keep, and the editor's Versions tab has Keep for good per film. Every removal is a line in Library activity. A removed extra is not remade by rules; it returns only by Make again. Thresholds, the 3 days and the 30 days are settings with these defaults.
- **D17.** (Version 5) Streaming picks a version from what the player really reports, not from the device's name. Library already learns each device's maximum resolution, codecs, HDR and sound channels (Playback path D15, D12) and the person's Video quality, mobile-data and Data saver choices. Rules: (1) a device that can play the original directly at the connection it has does so, at home on Wi-Fi a recent iPhone or iPad plays 1080p and 4K files itself, so Mobile is not forced on phones; (2) Mobile is used when the original cannot play directly (HDR or codecs the device does not handle, which would otherwise need live conversion), when the connection is weak or cellular, or when Data saver is on; (3) High is used for a device that can show 1080p but needs less than the original (a 4K film), (4) never above the device's reported maximum resolution; (5) an Original quality choice always wins; (6) casting follows the screen being cast to. Where more than one version can serve a device, playback moves down and up among them during a film as the connection changes, and never restarts. If no ready version suits, the existing live conversion applies.
- **D18.** (Version 5) Sound never changes when the picture quality changes. Picture versions are switched by the connection, sound is chosen once by the device: the player is given the original's sound (including surround when the device and receiver can use it, per the per-device Surround sound setting) or a stereo track when it cannot, as a separate sound track alongside the picture versions. Every picture version is made for streaming too: a bitrate ceiling, and keyframes at the same moments as the original's (so the original, High and Mobile can be switched cleanly), measured on real films in a Local check. If an original's keyframes are too irregular to line up, the original is chosen only at the start and High and Mobile still switch with each other.
- **D19.** (Version 10, Shy 12-02) Setup and Settings use the same card, so there is one place to learn and one to change. The card is "Mobile versions" with the on/off switch (on by default), the line "Nightly, 1:00 AM to 5:00 AM" and a Change hours link that opens the same weekly active-hours grid. In first-run setup it sits on the Tools step under the graphics hardware row (it never blocks Continue); in Settings it is the top of Tools > Mobile versions. Same wording, same component, and the setup choice is exactly the Settings value. Off stops automatic conversion (on-demand copies still work); the speed measurement still runs. The row is hidden until there is a Managed film library. (Version 11, Shy 12-02) Mobile versions is a tool, so it lives under Settings > Tools, never under Playback: the Tools page lists it as one more row beside FFmpeg, ExifTool, Tesseract and Graphics hardware (name, one-line description, status such as "On · 112 of 480 films done", and a Manage action that opens the full page: this card, measured speed, High, clean-up, where copies are made). The first-run Tools step shows the same row.
- **D10.** A request before the first measurement measures first, one-time wait (Q7A). (Version 7, Shy 12-02) The graphics-card check from setup (does encoding work, Playback path) is reused, not repeated: the measurement only adds how fast, per quality, using the encoder that check found. The speed measurement also runs once at the end of first-run setup, so the one-time wait is rare.

## 4. Netflix research and the size targets

Netflix does not publish exact download sizes, only streaming data rates per quality, and downloads use the same bit rates. Published/measured figures:
- Netflix Help: Low about 0.3 GB/hour, Medium (standard definition) about 0.7 GB/hour, High about 3 GB/hour for HD and 7 GB/hour for 4K (https://help.netflix.com/en/node/87).
- Reviewer tests of real downloads: a 75-minute documentary took 290 MB in Standard and 1.25 GB in Higher; a 2 hour film took about 567 MB Standard and about 1.85 GB/hour Higher (search results from reviewed.com and similar sites; not official).
- So a Netflix Standard download is roughly **0.25–0.4 GB per hour** and Higher roughly **1–1.9 GB per hour**. Netflix gets there with HEVC/AV1 and per-title encoding; we start with H.264 (Q4).

| | Netflix Standard | Today: mobile-small | Today: mobile-standard | **Proposed (the one size)** |
|---|---|---|---|---|
| Picture | ~480p | 540p, 1.2 Mbps cap | 720p, 2.5 Mbps cap | 480p, 700 kbps |
| Audio | stereo | 128k | 160k | 96k stereo |
| GB per hour | 0.25–0.4 | ~0.6 | ~1.2 | **~0.36** |
| Two-hour film | 0.5–0.8 GB | ~1.2 GB | ~2.4 GB | **~0.7 GB** |

Today's "small" is about twice Netflix's Standard; the new single size replaces both.

## 5. What gets cut to stay small (recommended)

| Part of the film | In the copy | Why |
|---|---|---|
| Picture | One picture, 8-bit H.264, 480p; 4K and 1080p scaled down | The biggest lever by far |
| HDR / Dolby Vision | Turned into normal colour (already done since issue 1490) | Phones' players differ, and HDR costs bits |
| Audio tracks | **One** track: the profile's language, else the film's original language. Today the code takes whichever track is first, which may be a commentary or the wrong language | Each extra language ≈ 40–60 MB per hour at 96–128k |
| Surround (5.1/7.1) | Mixed down to stereo, AAC | A phone has two speakers or earbuds |
| Text subtitles | Kept as small side files for the profile's language and the original language | Costs kilobytes; keeps the subtitle choice |
| Picture subtitles (PGS/DVD) | Dropped. Exception (Q3b): burned into the picture only when the film's single spoken language is foreign to the profile and no text subtitle exists | Can't be shrunk or restyled; burning in is permanent |
| Chapters, extra video, cover | Chapters kept (tiny); extras dropped | |

## 6. UI behaviour

| Situation | What the person sees |
|---|---|
| Film details page | The page is unchanged. The hero's "..." menu (Restart, Mark as watched, Edit, Delete) gets one row, Mobile version, between Mark as watched and Edit, that only states where things stand: Ready · 0.9 GB, Preparing · 35%, Queued, Paused, Not enough space, Trying again. Choosing it opens the editor on its Mobile version tab |
| Editor, Mobile version tab (films only, people who may edit; after History) | While being made: percentage, time left, Make now, Pause. What the copy holds (picture, audio, subtitles, size). When ready: Make again, Remove. These buttons act at once, like artwork, and are not part of Save changes (Review changes never lists them). A phone shows it as one more tab in the full-screen editor |
| Phone or tablet app | Download is one more icon in the film page's icon row (home-detail-and-tiles D19); its sheet shows size, what it holds and a Download button |
| Copy being made | "Preparing · about 40 minutes" (estimate from the measurement), with Make now |
| Waiting for the window | "Queued for tonight" |
| Computer not measured yet | "Checking this computer" once, then the normal states |
| No room | "Not enough space for mobile versions" with Settings link |
| Failed | Plain reason, a retry button; after two failures the film lists under Needs Review > Playback |
| Settings > Tools > Mobile versions (administrator, desktop/tablet/phone) | Measured speed per quality and date, Measure again; schedule (window, also when idle); counts and estimate; Pause/Run now; storage used vs cap|
| Phone app download settings | No quality choice; the Wi-Fi only switch already exists |

Phones, tablets, desktop show the same wording. TV apps do not download.

### 6c. Extra versions, clean-up and choosing a version

| Situation | What the person sees |
|---|---|
| Settings > Tools > Mobile versions > Extra versions (administrator) | High has a switch and its rules ("Films that match: Genre is Action and Added in the last 60 days"), the estimate before saving, and the Collections-style rule builder. Also the 30-day and 90% clean-up settings |
| Settings, warning | At 85% a banner: "Library will start removing unused extra versions in 3 days. 37 versions, 62 GB." with Review and Keep all |
| Editor, Versions tab (films) | A list: Mobile (always first), then each extra with size, state and last used; Add a version (High, with its size estimate); Make again; Remove; Keep for good |
| Phone or tablet download sheet | Shows only the versions that exist, with sizes, only when a film has more than one; otherwise the single Download button |
| A film in a Read-only folder (or write-back off) | The "..." menu row says "Not available · folder is read-only"; the editor's Versions tab says why in one line. Settings lists each library with On or Off for mobile versions, and no work is queued for Off ones. Streaming falls back to the existing live conversion |
| Playback | No new screens; the player shows nothing new. The Playing now list names which version is being streamed |

### 6d. Which version plays

1. If the person chose Original quality, play the original (existing path).
2. Otherwise take the versions that exist and hold the person's audio language.
3. Take the device's reported abilities (maximum resolution, codecs, HDR, sound channels). If the original plays directly and the connection is good, use it. Otherwise use the best ready version the device can show and the connection can carry, with a safety margin; on data saver, one step lower. Sound is chosen separately, once, from the device's sound abilities.
4. During playback, move to a smaller version when the connection falls behind and back up when it recovers; the film never restarts.
5. If nothing qualifies, use the existing playback ladder (direct play, repackage, convert sound, encode picture).

### 6b. Settings: when and how much (Settings > Tools > Mobile versions)

| Setting | Behaviour |
|---|---|
| Active hours | A weekly grid of hours (7 days by 24 hours): click or drag to mark hours active or inactive, like the active-hours controls in other apps; shortcuts for common patterns and Clear. Default: every night 1 AM to 5 AM active. Replaces the single maintenance window for this job. Outside active hours nothing background starts and a running piece finishes, then stops. On a phone: pick a day, tap hours. |
| Also when idle | On/off, default OFF (Shy 12-02: keep it to after hours unless the administrator chooses otherwise). Runs outside windows only while nobody is playing and no ingestion is running. |
| Pause | One button: "Pause all conversions" (until I resume, or for 1/4/8 hours). Takes effect at the next piece, normally within minutes. |
| How much of this computer | Background conversions use at most N of the measured slots (default half) and run at low processor priority, so other things on a shared server stay responsive. |
| Per-film | "Make now" ignores windows and the idle rule but not Pause; "Cancel" for one film. |
| What the page shows | Current state in words ("Running until 5:00 AM", "Waiting for 1:00 AM", "Paused until 3 PM", "Paused: someone is watching"), films done and waiting, estimate. |

Phone and desktop show the same Settings page (admin only).

## 7. Data / model changes

- Per version: label (Mobile, High), file location, state, size, what it holds, when last streamed or downloaded, "removed on purpose" and "keep for good" flags.
- Rules for extra versions (filters and which extra), clean-up settings (days unused, space thresholds, warning delay).

- Conversion speed measurements, per computer, encoder and quality, with date (extends the capacity measurement kept next to the data store).
- Mobile versions become a first-class "automatic" kind with state (waiting, preparing, ready, failed), size, quality and which audio and subtitles it holds; film variants list gains size and kept languages for the apps (contract and fixtures update together).
- New settings: automatic switch, active hours (a weekly grid of hours), "also when idle", pause (with optional end time), share of the measured slots, storage cap (reuse the existing shadow storage limit), profile default quality.
- Pre-release: existing offline copies may be dropped and rebuilt.

## 8. Work packets (draft; sizes assume Q1–Q8 go as recommended)

### WP1 — Measure conversion speed
- **What it does:** Short test encode per quality on the encoder Library would use, records times-real-time, stores with date and hardware; "Measure again"; re-runs when the encoder changes. Replaces the "per four cores" default for conversion slots.
- **Files likely touched:** `Services/Playback/PlaybackCapacityBenchmark.cs`, `TranscodingSettingsEndpoints.cs`, Contracts playback DTOs (to be confirmed)
- **Depends on:** none · **Size:** Standard
- **Done when:** a test shows an unmeasured Engine refuses to start automatic conversions and a measured one reports speed and slot count.

### WP2 — Quality profiles and what is kept
- **What it does:** One mobile profile (section 4), audio choice by profile language, stereo downmix, text subtitles as side files, picture subtitles dropped, size self-check.
- **Files likely touched:** `Services/Playback/EncodeQueueService.cs`, `config/transcoding.json`, tests
- **Depends on:** none · **Size:** Standard
- **Done when:** tests prove one audio track in the right language, no picture subtitle stream, side subtitle files, and a generated 10-minute sample lands near target size.

### WP3 — Automatic queue and schedule settings
- **What it does:** Queue the mobile version when a film is identified; priority (on demand, then newest); active hours per weekday, idle rule, Pause, share of slots and low priority (section 6b); storage cap; automatic copies exempt from the 30-day clean-up.
- **Files likely touched:** `EncodeQueueService.cs`, ingestion hand-off, maintenance window code, repositories for variants (to be confirmed)
- **Depends on:** WP1, WP2 · **Size:** Complex
- **Done when:** tests show a new film queues itself, nothing runs outside the window unless idle, and on-demand jumps the queue.

### WP4 — Pause and resume in pieces (first build)
- **What it does:** A background conversion works in about 10-minute pieces, so it can pause for the schedule, the Pause button or a viewer's live conversion and resume without starting over (fixes the known limit).
- **Files likely touched:** `EncodeQueueService.cs`, `AdaptiveHlsService.cs` slot gate (to be confirmed)
- **Depends on:** WP3 (built in the same wave) · **Size:** Complex
- **Done when:** a test shows Pause and a closing window stop work at the next piece and resume later, and a live viewer takes a slot within one piece and the film then finishes with no restart.

### WP8 — Where copies live and how they are recognised
- **What it does:** Writes copies beside the film in Managed folders (nothing in Read-only folders or with write-back off; those films show "needs a managed folder") with the `- Mobile` and `- High` names; scanner and ingestion recognise them as versions and never as new films; restore finds and checks existing copies.
- **Files likely touched:** ingestion/scanner file recogniser, `EncodeQueueService.cs`, write-back rules, variant repository (to be confirmed)
- **Depends on:** WP2 · **Size:** Complex
- **Done when:** a test with a folder holding `Dune (2021).mkv` and `Dune (2021) - Mobile.mp4` yields one film with one version; a Read-only folder gets nothing written and no version is queued; a rebuilt data store re-attaches existing copies without converting.

### WP9 — Extra versions and rules
- **What it does:** The High preset (with the skip-if-no-gain check), the editor's Versions tab (Add a version, Make again, Remove), Settings rules built with the Collections rule builder, estimates before saving, ordering (all Mobile first, then new films' extras, then older).
- **Files likely touched:** `EncodeQueueService.cs`, queue/scheduler, collection rule builder reuse, Dashboard components (to be confirmed)
- **Depends on:** WP3, WP5 · **Size:** Complex
- **Done when:** a rule for Action films makes only those extras after every Mobile version is done, and the estimate matches the queue.

### WP10 — Clean-up and warnings
- **What it does:** Last-used tracking, the 30-day and 90% rule, 85% warning banner and notification, 3-day planned-removals list with Keep, Keep for good, removed-on-purpose flag, Library activity lines.
- **Files likely touched:** variant repository, `AdaptiveHlsCleanupService.cs`, notifications, Settings components (to be confirmed)
- **Depends on:** WP9 · **Size:** Complex
- **Done when:** tests show nothing is removed with plenty of space, an unused High goes only after 30 days and 90%, Keep stops it, Mobile is never removed.

### WP11 — Choose and switch versions while streaming
- **What it does:** The rule in 6d: pick by device, connection and audio language; build one playlist across the versions (same keyframe moments) so players switch smoothly; fall back to the existing ladder.
- **Files likely touched:** `PlaybackLadder.cs`, `PlayerService.cs`, `AdaptiveHlsService.cs`, client playback preferences (to be confirmed)
- **Depends on:** WP2, WP8 · **Size:** Complex
- **Done when:** a phone profile streams Mobile with no live conversion; with two versions a throttled connection steps down and back without restarting; Original quality still plays the original.

### WP5 — Dashboard and Settings
- **What it does:** "..." menu row, editor Mobile version tab (CLAUDE.md's editor tab list and the editor specs gain this tab), Settings > Tools > Mobile versions card, estimates; phone and desktop identical.
- **Files likely touched:** `src/MediaEngine.Web` playback settings and details components (to be confirmed)
- **Depends on:** WP1, WP3 · **Size:** Standard
- **Done when:** component tests and the visual checks at 1024, 1280, 1440 and phone width.

### WP6 — Apps aligned
- **What it does:** Android and Apple apps show the same states and size, and drop their small/standard picker; contract fixtures updated.
- **Files likely touched:** `clients/android`, `clients/apple`, Contracts, wire fixtures
- **Depends on:** WP2, WP3 · **Size:** Standard
- **Done when:** app unit tests pass and contract snapshots are refreshed.

### WP12 — Setup row
- **What it does:** The shared Mobile versions card (switch, summary line, Change hours with the grid) used by both the Tools step and Settings, the stored value, and the end-of-setup speed measurement.
- **Files likely touched:** first-run setup components and setup state (to be confirmed)
- **Depends on:** WP1, WP3 · **Size:** Standard
- **Done when:** a setup test shows the row on by default, the switch persists, Continue is never blocked, and turning it off stops automatic conversions.

### WP7 — Docs
- **What it does:** Public docs and the playback guide.
- **Depends on:** WP5 · **Size:** Mechanical · **Done when:** docs build passes.

## 9. Local checks

- **L1.** On the real PC, run Measure; the speed and slot count look believable (graphics card used when working).
- **L2.** Convert five real films (one HDR 4K, one with commentary first, one foreign-language, one with picture subtitles, one 5.1): sizes land in range, right audio, subtitles work on a real phone.
- **L3.** Let a night run; morning shows how many films finished, and a film started during the evening was not slowed while someone watched.
- **L4.** Real iPhone and Android phone: same states and sizes as the Dashboard on a phone.

- **L5.** On the real library, add the three versions to a few films and confirm Plex or Jellyfin (if installed) show them as versions of one film, and that Library does not list them as separate films.
- **L6.** Fill storage near the limit with test files; see the warning, the 3-day list, Keep, and that nothing is removed with space free.
- **L7.** Stream on a real phone over home Wi-Fi and over a throttled connection; no restarts when quality changes.

## 10. Risks and open questions

**Risks.**
- **Time.** At 3× real time, a 2-hour film takes 40 minutes; a four-hour night window finishes about 6 films. A 500-film library would take months in the window alone, which is why "also when idle" and the graphics card matter. The measurement turns this into an honest estimate shown to Shy.
- **Heat, noise, power.** Long conversions load the computer. Mitigation: window, idle-only, Pause.
- **Disk.** 500 films at 0.7 GB ≈ 350 GB. Cap and clear message.
- **Quality of H.264 at 480p, 700 kbps** is acceptable on a phone but visibly soft on a tablet; If it looks too soft on a tablet we raise the one size later.
- Netflix sizes above come from search snippets of their help page and reviewers, not Netflix download tests; the final numbers are measured in L2.

- **Assumptions to confirm on reading (my defaults, easy to change):** the 85% warning and 80% target, the 3-day delay before removal, and that High is stereo while the original's surround is chosen per device.
- **Players:** switching needs HLS support, which browsers and the native apps have; an older player falls back to the existing path.
- **Other servers:** Plex or Jellyfin pointed at the same folders will show the copies as versions of the film.

**Open questions.** None. Everything was answered by Shy on 2026-12-02. Locked 2026-12-02; Versions 2 to 4 are Shy's changes of the same day.

## Plain English summary

The Engine first times itself on a short test, then uses that number to decide how many films it can convert and how long they'll take. Every film gets a small phone version made quietly overnight and whenever the computer is idle; you can also make one right now. Each copy keeps one language, stereo sound and text subtitles, and drops surround, extra languages and picture subtitles, which lands near Netflix's Standard download: about 0.7 GB for a two-hour film. Phones, tablets and the browser all show the same "ready, preparing or queued" status. Nothing is built until you lock this and say build it.
