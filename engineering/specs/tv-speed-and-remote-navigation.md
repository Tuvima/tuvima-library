# Spec: TV speed budget and remote navigation

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9 · native-apps (TV web, Android TV, Roku, Apple TV) · playback stress test issues 1475 to 1491

Shy, 2026-12-01 (3A): a speed budget on the weakest supported TV is a launch gate.

Locked by Shy on 2026-12-01 ("lock them").
**Settled at lock (Shy, 2026-12-01).** Build starts after the finishing cycle.

## 1. Goal
Library feels quick and predictable with a remote on cheap TV hardware, so nobody ends up where Plex users are: laggy rows, lost focus, Back closing the app.

## 2. Scope
**In:** a written budget, a "weakest supported device" list, measurement, and a remote-navigation rule set applied to every TV app (TV web for Samsung and LG, Android TV and Fire TV, Roku, Apple TV). **Out:** new features; phone speed (covered by phone standards work).

## 3. Decisions made (proposed)
- **D1.** One device list: for each TV platform, the weakest device we claim to support (decided with Shy; Shy owns a real Roku TV, Samsung and LG are simulators plus any borrowed set). Reason: Reliability.
- **D2.** Budget numbers (starting proposal, tuned after first measurements): first usable Home screen in 4 s, a focus move on screen in 100 ms, opening a title page in 1 s from cache, playback start in 5 s for direct play. Reason: users judge feel, not features.
- **D3.** Release gate: no TV app ships to a store if it misses the budget on its weakest device.
- **D4.** "Reduce animation" setting on every TV app; on by default on devices below a speed threshold.
- **D5.** Remote rules (all TV apps): Back always goes up one level and never closes the app except from Home with a confirmation; focus never jumps when content finishes loading; long season rows wrap or have a jump control; PIN entry works with the number keys and a keyboard; Play on a focused tile plays it; the player has Previous and Next.
- **D6.** Posters and rows: a density setting (bigger or more rows) and optional ratings under tiles.
- **D7.** The Engine sends smaller pages of rows to TVs (fewer items per row on first paint, the rest on demand). Reason: Performance.

## 4. UI behaviour
Same screens as today; no new screens except the density and reduce-animation settings. Slow states show a quiet placeholder in the shape of the content, never a blank screen.

## 5. Data / model changes
Per-device settings only (density, reduce animation). None in the Engine's data store beyond that.

## 6. Work packets (proposed)
- **WP1 Device list and measurement harness (Standard).** Scripted timings on simulators and the Roku. Done when: one report shows each number per platform.
- **WP2 Remote rule audit and fixes, per platform (Standard x4).** Depends WP1.
- **WP3 Row paging and placeholder shapes (Standard).** Engine and apps. Depends WP1.
- **WP4 Settings: density, reduce animation (Mechanical to Standard).**
- **WP5 Gate in release checklist (Mechanical).**

## 7. Local checks
- **L1.** On a real low-end Android TV or Fire TV stick, the budget numbers pass.
- **L2.** On the real Roku: Back and focus rules hold; no lost focus after load.
- **L3.** Samsung and LG simulators: same rules; note that simulators run faster than real sets.

## 8. Risks and open questions
- **Risk:** no real Samsung or LG set, so numbers there are estimates.
- **Answered 2026-12-01:** Q1 B (a wider device list: several Android TV and Fire TV models, Roku models, older and newer Apple TV, plus Samsung and LG); Q2 A (borrow a Samsung or LG set for a day).
- **Answered 2026-12-01:** Q3 A (three tiers per platform: weakest, typical, newest; the gate applies to weakest and typical).

## Plain English summary
We set a stopwatch for how fast the TV app must feel on the cheapest TV we support, and the app doesn't ship if it misses it. We also apply one set of remote-control rules everywhere so Back, focus and PIN entry behave the same on every TV.
