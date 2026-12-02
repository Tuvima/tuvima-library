# Spec: Away connection through Tuvima ID, feasibility test

> **Status:** Locked · **Version:** 1 · **Last updated:** 2026-12-02 · **Related docs:** watch-together-v3.md (D27) · tuvima-id-sign-in.md (Version 3) · remote-access.md · native-apps.md

Locked by Shy 2026-12-02 (answer 4A). This is a test, not the feature. No app code ships from it.

## Goal
Find out whether a friend away from home can reach a Library server with no VPN or router setup, with no media relay, well enough to ship, and what Roku can do.

## Questions the test answers
1. Can a .NET Engine be a WebRTC endpoint and carry Library's web requests and a 4K film over a data channel at a usable speed? (Measure: sustained throughput, start time, seeking.)
2. Is the WebRTC library's licence compatible with AGPLv3 (licence check before any use)?
3. Does a plain `<label>.tuvima.app` address let a normal web client (the Roku app) reach a home server directly? (Answer comes from the Tuvima team; ask in the reply.)
4. What share of test homes connect directly, with UPnP and IPv6?
5. The mandatory certificate check: which certificate, and how an app learns its fingerprint (needs the Tuvima contract).

## Out of scope
Building the feature, Roku WebRTC, relays.

## Result and next step
A short report with numbers and a yes or no per question. If yes, a full spec ("Away connection") is written. If no, Library keeps Tailscale, tunnels and router routes. Roku connects only by a plain address (Shy's rule: Android TV and Apple TV get the full path).

## Work packets
- **SP1 Licence and library check (Mechanical).** Done when: a one-page licence note.
- **SP2 Throughput test on a small generated library, two machines (Standard).** Done when: numbers for 1080p and 4K over a data channel. Needs Tuvima's test STUN service.
- **SP3 Report (Mechanical).**

## Local checks
- **L1.** Run SP2 between SHY-DESKTOP and one machine on mobile data; record whether the connection was direct.

## Plain English summary
A short test before any big build: can a friend's app reach your server through Tuvima's introduction alone, and is video fast enough over it? The answer decides whether we write the full feature.
