# Spec: Automatic mobile versions of films

> **Status:** Locked · **Version:** 3 · **Last updated:** 2026-12-02 · **Related docs:** [Playback path](playback-path.md) · [Native apps](native-apps.md) · [Videos](videos.md) · [Mock-ups](../design/mockups/mobile-versions-of-films.html)

## 0. Product walkthrough (plain English)

**Today.** A phone or tablet gets an offline copy only when someone asks for it, and that request is made on the spot. The copy is made by the computer's processor only, picture only (8-bit H.264, 540p "small" or 720p "standard"), first audio track only. One picture conversion holds its slot for the whole film, and how many run at once is a setting, not something the Engine has measured for the conversion job itself.

**Proposed.**
1. **The Engine measures this computer first.** A short test encode on the real encoder (graphics card if it works, processor otherwise) tells the Engine how many times faster than the film's running time it can convert, for each quality. Until a computer has been measured, no conversion starts and nothing is guessed from core counts. If someone asks for a copy before the first measurement, the app shows "Checking this computer" once (about a minute or two), then continues.
2. **Every film gets a mobile version automatically.** After a film is identified, the version is queued at low priority. It runs in the overnight window and at any other time the Engine is idle (nobody playing, no ingestion running). Newest films first.
3. **Anyone can ask for a copy now.** "Make mobile version now" (Dashboard, phone, tablet) jumps the queue. There is one mobile size only (Shy 12-02), so there is no quality choice anywhere.
4. **Conversions run on a schedule and on demand, both visible.** Settings > Playback shows the measured speed, the schedule (window plus "also when idle"), how many films are done, how many are waiting, and a time estimate based on the measurement. Pause, Run now and Measure again buttons.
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
- A6. Android, iPhone/iPad and the Dashboard on a phone all show the same state and size text.

## 1. Goal

Films are ready to take on a phone before anyone asks, at sizes close to what streaming services download, without slowing down playback at home and without guessing what the computer can handle.

## 2. Scope

**In scope**
- Measuring conversion speed per quality and encoder, stored with date and hardware, re-run on demand and when hardware changes.
- One mobile size for films, built automatically and on demand.
- A queue with schedule (window plus idle), priority (on demand first, then newest films), pause, run now, estimates.
- What is kept and cut inside a copy (audio, subtitles, picture, colour).
- Storage cap and clean-up rules for automatic copies.
- The same status and quality choice in the Dashboard (phone/tablet/desktop) and the Android, Apple apps (Roku/TV apps have no offline downloads).

**Out of scope**
- Laptop "smaller copy" through the future desktop app (backlog, Shy 12-02).
- TV episodes, music, audiobooks, photos and videos in folders (later, same machinery).
- Changing live playback conversion (Playback path spec).
- HEVC/AV1 offline copies (see Q4).

## 3. Decisions made

- **D1.** Measure first, never guess (Shy 12-02). One measurement per computer and encoder; it decides how many conversions run together and the time estimates.
- **D2.** Conversions run on demand and on a schedule (Shy 12-02). Films get a mobile version automatically (Shy 12-02).
- **D3.** Size target mirrors Netflix's Standard offline download (Shy 12-02), checked against what Netflix publishes and what reviewers measured (section 4).
- **D4.** Only one smaller size (Shy 12-02). Today's mobile-small, mobile-standard choice goes away for films.
- **D5.** All films get the mobile version automatically, newest first, overnight and whenever the Engine is idle (Q2A).
- **D6.** One audio track, stereo, profile language else original; text subtitles kept as side files; picture subtitles dropped, burned in only for foreign-language films with no text subtitle (Q3a A, Q3b A).
- **D7.** H.264 now; HEVC maybe later (Q4A).
- **D8.** Storage cap 500 GB (existing setting), stop and tell when full; automatic copies kept until the film is removed (Q5A).
- **D9.** Pause and resume mid-film is part of the first build (Shy 12-02: a server shared with other things must be able to stop background work). A film is converted in pieces of about 10 minutes, so a pause, a closed window or a viewer needing the slot stops it at the next piece and it later resumes without starting over (Q6A, moved up).
- **D12.** (Version 2, Shy 12-02) Active hours are a weekly grid of hours switched on or off by click or drag, not typed start and end times.
- **D13.** (Version 3, Shy 12-02) The film page only shows the state in the "..." menu; the controls live in an editor tab (Mobile version) whose buttons act at once like artwork.
- **D11.** Settings for when conversion may run (Shy 12-02): see section 6b. They govern background and automatic conversions. A person watching is never blocked: live playback conversion is unaffected by the window, only by the slot limit.
- **D10.** A request before the first measurement measures first, one-time wait (Q7A).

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
| Settings > Playback > Mobile versions (administrator, desktop/tablet/phone) | Measured speed per quality and date, Measure again; schedule (window, also when idle); counts and estimate; Pause/Run now; storage used vs cap|
| Phone app download settings | No quality choice; the Wi-Fi only switch already exists |

Phones, tablets, desktop show the same wording. TV apps do not download.

### 6b. Settings: when and how much (Settings > Playback > Mobile versions)

| Setting | Behaviour |
|---|---|
| Active hours | A weekly grid of hours (7 days by 24 hours): click or drag to mark hours active or inactive, like the active-hours controls in other apps; shortcuts for common patterns and Clear. Default: every night 1 AM to 5 AM active. Replaces the single maintenance window for this job. Outside active hours nothing background starts and a running piece finishes, then stops. On a phone: pick a day, tap hours. |
| Also when idle | On/off, default on. Runs outside windows only while nobody is playing and no ingestion is running. |
| Pause | One button: "Pause all conversions" (until I resume, or for 1/4/8 hours). Takes effect at the next piece, normally within minutes. |
| How much of this computer | Background conversions use at most N of the measured slots (default half) and run at low processor priority, so other things on a shared server stay responsive. |
| Per-film | "Make now" ignores windows and the idle rule but not Pause; "Cancel" for one film. |
| What the page shows | Current state in words ("Running until 05:00", "Waiting for 01:00", "Paused until 3 PM", "Paused: someone is watching"), films done and waiting, estimate. |

Phone and desktop show the same Settings page (admin only).

## 7. Data / model changes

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

### WP5 — Dashboard and Settings
- **What it does:** "..." menu row, editor Mobile version tab (CLAUDE.md's editor tab list and the editor specs gain this tab), Settings > Playback > Mobile versions card, estimates; phone and desktop identical.
- **Files likely touched:** `src/MediaEngine.Web` playback settings and details components (to be confirmed)
- **Depends on:** WP1, WP3 · **Size:** Standard
- **Done when:** component tests and the visual checks at 1024, 1280, 1440 and phone width.

### WP6 — Apps aligned
- **What it does:** Android and Apple apps show the same states and size, and drop their small/standard picker; contract fixtures updated.
- **Files likely touched:** `clients/android`, `clients/apple`, Contracts, wire fixtures
- **Depends on:** WP2, WP3 · **Size:** Standard
- **Done when:** app unit tests pass and contract snapshots are refreshed.

### WP7 — Docs
- **What it does:** Public docs and the playback guide.
- **Depends on:** WP5 · **Size:** Mechanical · **Done when:** docs build passes.

## 9. Local checks

- **L1.** On the real PC, run Measure; the speed and slot count look believable (graphics card used when working).
- **L2.** Convert five real films (one HDR 4K, one with commentary first, one foreign-language, one with picture subtitles, one 5.1): sizes land in range, right audio, subtitles work on a real phone.
- **L3.** Let a night run; morning shows how many films finished, and a film started during the evening was not slowed while someone watched.
- **L4.** Real iPhone and Android phone: same states and sizes as the Dashboard on a phone.

## 10. Risks and open questions

**Risks.**
- **Time.** At 3× real time, a 2-hour film takes 40 minutes; a four-hour night window finishes about 6 films. A 500-film library would take months in the window alone, which is why "also when idle" and the graphics card matter. The measurement turns this into an honest estimate shown to Shy.
- **Heat, noise, power.** Long conversions load the computer. Mitigation: window, idle-only, Pause.
- **Disk.** 500 films at 0.7 GB ≈ 350 GB. Cap and clear message.
- **Quality of H.264 at 480p, 700 kbps** is acceptable on a phone but visibly soft on a tablet; If it looks too soft on a tablet we raise the one size later.
- Netflix sizes above come from search snippets of their help page and reviewers, not Netflix download tests; the final numbers are measured in L2.

**Open questions.** None. Q1–Q8 were answered by Shy on 2026-12-02 (Q1 one size; Q2–Q7 as recommended; Q8 withdrawn). Locked by Shy 2026-12-02.

## Plain English summary

The Engine first times itself on a short test, then uses that number to decide how many films it can convert and how long they'll take. Every film gets a small phone version made quietly overnight and whenever the computer is idle; you can also make one right now. Each copy keeps one language, stereo sound and text subtitles, and drops surround, extra languages and picture subtitles, which lands near Netflix's Standard download: about 0.7 GB for a two-hour film. Phones, tablets and the browser all show the same "ready, preparing or queued" status. Nothing is built until you lock this and say build it.
