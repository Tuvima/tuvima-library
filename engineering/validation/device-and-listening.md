# Shared device and listening acceptance

The [audio implementation](../specs/archive/audio-reliability.md) is built. Use these sessions alongside the existing manual acceptance checklist. Record each observation once under its existing session and reuse it across features. The [local validation batch](batch.md) retains individual regression details.

## Before testing

Record the Engine revision and image digest, client build, device, OS, display or audio chain, network, anonymized profile and fixture ID. Use the same build and fixtures for comparisons. Use disposable libraries and authorized media. Keep private media, paths, credentials, fingerprints and personal listening history out of public reports.

Record one result per route and build. **Pending** means untested. **Pass** needs observed behavior and evidence. **Fail** needs expected and actual behavior, reproduction steps and an issue or capture. **Blocked** names the missing equipment, build or prerequisite. Use **N/A** only for an intentionally unsupported combination and explain why. Repeat failures on the fixed build. A decoder comparison alone cannot certify output at the speaker.

## A · TV, casting and remote control

- **A1–A2** — Reuse TV-01 through TV-05. Verify HDR10 MKV and MP4 controls, Dolby Vision fallback, SDR tone mapping, frame rate and the display's actual mode. Compare cold and warm starts, the second same-language audio track, surround fallback, forced PGS and embedded and external SRT. Check positive and negative subtitle offsets and reset. Run 30 minutes on wired and constrained connections. Log stalls, bitrate, client delivery and receiver output separately.
- **A3–A4** — Use TV-06 and TV-07. Test remote focus through changing episode lists and Up next. Check two-network Watch Together joins, dropped replies, seeks, reconnect, membership removal and sign-out. Stale commands must never restore access or override the host.
- **Casting** — Start a song and a video on each supported receiver. Seek, skip, pause, change the route and return to the phone. Check a single audible stream, correct metadata, position and control ownership. Record unsupported routes separately.

## B · Phones, Dashboard and cars

- **B1** — On Android and iPhone repeat OFF-01 through OFF-04 where supported. Interrupt downloads, check partial bytes and Retry, then cold-launch in airplane mode. Verify completed albums, chapters, lyrics, downloaded subtitle cues and forced captions. Compare a newly prepared caption track with a warm copy. Seek to zero while paused, reopen, then reconnect after a newer second-device edit. Check no duplicate progress or cross-profile leakage.
- **Music and books** — Compare a continuous CUE source with separate lossless and AAC tracks. With gain and EQ off, capture both boundaries, seek and resume. Check missing samples, inserted silence and encoder padding. Use the [capture procedure](../specs/archive/audio-reliability.md#verification-and-promotion) for aligned digital output. Compare album and track gain, relative levels, clipping and EQ reset. Record source, delivery and measured output separately. Mark unknown output as unknown.
- **Queues and offline copies** — Start at both ends of a 1,001-entry queue with repeats. Shuffle, restart, transfer and switch between music and audiobooks. Preserve order, selected occurrence and separate positions. Test Original, Balanced and Small, a changed smart playlist, favorites and shared tracks. Verify Wi-Fi restrictions and that sync keeps shared copies. Preview a managed test album, verify the retained original and confirm linked sources stay untouched.
- **Routes and cars** — Check a call, background playback, lock screen, wired unplug, Bluetooth reconnect, USB and DAC switching. With the vehicle parked, run CarPlay and Android Auto independently. Check queue and artwork, steering controls, clear during loading and reconnect. No stale audio, duplicate playback or lost position.
- **B2–B3** — Keep iOS and Android backup receipts separate from Dashboard upload recovery. Verify limited permissions, retry, ownership, deduplication and server receipt after interruption. Distinguish OS scheduling of new iOS discovery from an already staged transfer. Confirm View organization, search, HDR and profile isolation across devices.

## C · Storage and resource pressure

- **C1** — On disposable SMB and NFS shares separately, interrupt access, present an empty mount and reconnect. Verify the catalogue, resume state, downloads and Vault isolation survive without exposing another profile's content.
- **C2** — On an isolated Windows test host record SDK, process ownership, memory, scratch and GPU use before, during and after conversion. Compare cancellation with a forced exit of the disposable Engine. Check film conversion and reading alignment recovery, no overlapping replacement, orphaned process or abandoned scratch. Leave unrelated build servers and user processes alone.
- **NAS playback** — Compare identical real playback with analysis off and on. Keep route, media, workload and network fixed. Record stalls, CPU, I/O and whether analysis yields under pressure. Run the [pressure probe](../../tools/Measure-MusicDiscovery.mjs) as supporting evidence. Repeat a noisy comparison. Any additional playback stall keeps promotion off.

## D · Listening decision

Use consenting listeners, identical seeds and the same authorized library for both rankings. Compare distinct mixes with the built-in blind comparison. Vary presentation order, listen to both before voting and record the preference or tie before revealing the method. Keep only anonymous counts by seed and order. Check restricted tracks never appear and missing analysis falls back to tags.

Keep sound ranking opt-in unless listeners prefer it and C shows no added NAS stalls. A tie, missing evidence or inconsistent results leave promotion off. Record the decision separately from the test result. Advanced EQ, exclusive DAC modes, multiroom and further scrobblers remain deferred pending demand.

## E · Existing prerequisites

Keep migration exports, OPDS authentication, genuine narration and optional Companion review separate from device passes. For Reading and Listening Sync, verify the edition and original narration before comparing the two resume positions, chapter pauses and passage handoff. A different or unknown edition must leave transfer unavailable even when passages match. Preserve both positions. Synthetic fixtures alone cannot qualify an integration.
