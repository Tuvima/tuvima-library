# Spec: Away connection through Tuvima ID, feasibility test

> **Status:** Locked · **Version:** 1 · **Last updated:** 2026-12-02 · **Related docs:** watch-together-v3.md (D27) · tuvima-id-sign-in.md (Version 3) · remote-access.md · native-apps.md

Locked by Shy 2026-12-02 (answer 4A). This is a test, not the feature. No app code ships from it.

## Goal
Find out whether a friend away from home can reach a Library server with no VPN or router setup, with no media relay, well enough to ship, and what Roku can do.

## Questions the test answers
1. Can a .NET Engine be a WebRTC endpoint and carry Library's web requests and a 4K film over a data channel at a usable speed? (Measure: sustained throughput, start time, seeking.)
2. Is the WebRTC library's licence compatible with AGPLv3 (licence check before any use)?
3. Does a plain `<label>.library.tuvima.app` address let a normal web client (the Roku app) reach a home server directly? (Answer comes from the Tuvima team; ask in the reply.)
4. What share of test homes connect directly, with UPnP and IPv6?
5. The mandatory certificate check (answered by Tuvima, 2026-12-02): the Engine gets a Let's Encrypt certificate for its Tuvima address by asking Tuvima ID to publish the DNS check record, keeps the private key at home, and signs both connection fingerprints in the channel; the app checks the chain and hostname. The test confirms an ACME client with an AGPL-compatible licence works in the Engine. This overlaps remote-access's later built-in HTTPS spec.
6. If data channels are too slow, would video as WebRTC media tracks (transcoding to WebRTC codecs) be acceptable?
7. Roku and similar apps use the plain `publicUrl` only when the router lets the connection in (forwarded port, UPnP or NAT-PMP); IPv6 comes later from Tuvima.
8. The address is a random hidden name per server made by Tuvima ID when remote access is turned on (sign-in spec A12); the owner never manages it.

## Notes from Tuvima's contract (2026-12-02)
- Tuvima's own STUN service does not exist until their wave 5, so the test uses an open-source STUN server on a test machine, after a licence check.
- Away connection also needs the Engine to answer a probe over HTTPS on a public port with its own certificate, and to keep one outgoing live connection to Tuvima while remote access is on. That makes the built-in HTTPS spec in remote-access.md a prerequisite, and the remote-access card must say Tuvima can see when the server is online.
- The contract suggests the Certes ACME library (MIT); licence check still required.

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
