# Spec: HDR and surround sound that just work

> **Status:** Built, awaiting Local checks (2026-12-02; parked items listed in the batch notes) · **Version:** 1 · **Last updated:** 2026-12-01 · **Related docs:** Plex gap review https://claude.ai/artifact/TE9LPhwo81Pw1p4DZKD4z9 · playback-path (HDR tone-mapping listed as out of scope there; this spec reopens it) · native-apps

Shy, 2026-12-01 (4A): let the device play HDR; tone-map on the Engine only when needed.

Locked by Shy on 2026-12-01 ("lock them").
**Settled at lock (Shy, 2026-12-01).** Build starts after the finishing cycle.

## 1. Goal
Good TVs get the real HDR picture and surround sound untouched; screens that cannot show HDR get a correct SDR picture instead of washed-out colour; sound that a device cannot play is converted, not lost.

## 2. Scope
**In:** HDR10, HLG and Dolby Vision detection; Atmos, DTS:X, DTS-HD, TrueHD, EAC3 labels; per-device ability from measured capabilities; Engine tone-mapping to SDR when the screen needs it; keeping surround when only the box needs changing; frame-rate and resolution matching on TV apps that support it.
**Out:** Engine-side Dolby Vision profile conversion at first; HDR for photos.

## 3. Decisions made (proposed)
- **D1.** The decision ladder asks each device what it can show (existing "players are measured"). HDR-capable devices get direct play or repackage with HDR intact.
- **D2.** If the screen cannot show the HDR type, the Engine tone-maps to SDR using the hardware encoder when one exists, else the processor, with a plain label ("Converting colours for this screen"). Reason: Reliability.
- **D3.** Surround is never downmixed when the device can play it. When it cannot play a codec, convert the sound only to the best format it accepts (EAC3 or AC3 before stereo).
- **D4.** Library shows the real labels (Dolby Vision, HDR10, Atmos, DTS:X) in the title info and the Devices page.
- **D5.** TV apps offer "Match frame rate and resolution" (off by default; on where the platform supports it and tests are clean).
- **D6.** Tone-mapping cost is shown on Playing now and in the playback log line so slow starts can be explained.

## 4. UI behaviour
| Situation | What the person sees |
|---|---|
| HDR TV, HDR file | HDR badge, plays directly |
| SDR phone, HDR file | Normal colours, small "Colour converted" note in info |
| Weak server | Start takes longer, with a "Preparing" label; a hint to use a hardware encoder |
| Surround on stereo device | Plays with converted sound, label shows it |
| Settings | One toggle per TV app for frame-rate matching |

## 5. Data / model changes
Stored technical facts gain HDR type and audio object-format fields where missing; re-scan fills them. No other changes.

## 6. Work packets (proposed)
- **WP1 Detect and store HDR and audio formats (Standard).**
- **WP2 Capability reporting for HDR on each client (Standard per platform).**
- **WP3 Tone-map to SDR in the playback ladder (Complex).** Depends WP1, WP2.
- **WP4 Keep surround / convert sound only (Standard).** Depends WP1.
- **WP5 Frame-rate matching on TV apps (Standard per platform).** Depends WP2.
- **WP6 Labels in UI and docs (Mechanical).**

## 7. Local checks
- **L1.** HDR10 and Dolby Vision files on a real HDR TV: colours correct, no unnecessary encode.
- **L2.** Same files on an SDR phone and a plain monitor: natural colours.
- **L3.** DTS and TrueHD files on devices that cannot play them: sound present, quality unchanged.
- **L4.** Frame-rate matching on a real Shield or Fire TV: 24p content switches and returns.

## 8. Risks and open questions
- **Risks:** tone-mapping is heavy without a good GPU; Dolby Vision profiles vary; needs real HDR hardware to prove.
- **Answered 2026-12-01:** Q1 A (use the HDR10 layer when the file has one).
- **Answered 2026-12-01:** Q2 A (with no graphics card, allow processor conversion with a warning).

## Plain English summary
Good TVs show the real HDR picture and surround sound without Library touching it. Phones and plain screens get correct colours instead of washed-out ones. If a device can't play a sound format, only the sound is converted, so you don't lose surround for no reason.
