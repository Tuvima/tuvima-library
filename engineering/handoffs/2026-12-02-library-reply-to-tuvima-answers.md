# Handoff: Library's follow-up to the Tuvima ID / Social team's answers

> **Status:** Ready to send, written 2026-12-02. Self-contained. Product owner: Shy. Answers "Tuvima's answers to Library's 13 questions" (v1, 2026-12-02).

Thank you. Library accepted every answer. Library's specs (Watch Together Version 3, Tuvima ID sign-in Version 3 amendments, an away-connection feasibility test) now record them.

## What Library took from your answers
- Polling: every 15 minutes, after each Tuvima ID sign-in to the server, and on the doorbell message later; never faster than once a minute. Plan proof daily and after `plan_changed`.
- Browser chat: the server receives the chat pass at Tuvima ID sign-in and hands it to the browser; native apps sign in as `tuvima-library`.
- Certificate: the Engine will get its certificate by the DNS check through Tuvima ID, keep the key at home and sign the channel fingerprints. Library will run an ACME licence and feasibility check first.
- Roku and other apps without WebRTC use plain `publicUrl` only in `mode: direct`; others show your suggested message.
- Kids count toward 25 seats. Reactions `laugh|wow|heart|sad`. Mute and report as in 14.4.
- App-store rules: Library owns the check; the apps never show Trove prices or buy links.
- Email invitation card uses your suggested line.
- Admin: only an existing administrator, only with `tuvima_mfa`, never created by an ID sign-in.

## One new requirement from Shy (2026-12-02): the server address is automatic and hidden
Please make the server's Tuvima address generated and managed entirely by Tuvima ID:
1. **A random name per server**, for example `k7x2m9.tuvima.app`, chosen by Tuvima ID. The owner never picks, sees or edits it. It only appears inside an invite or QR code.
2. **Created when remote access is turned on** for that server, never at linking, so linking publishes nothing (Library keeps that rule).
3. **Removed** when the server is unlinked, remote access is turned off, or the plan lapses after grace.
4. **A name per server, not a path under one shared name.** A path such as `library.tuvima.app/<random>` would make Tuvima carry the traffic (a relay, which we decided against) and would force one shared certificate key. A per-server name lets the app connect straight to the home and keeps each server's key at home.
5. If one wildcard record cannot point to many addresses, please say how the records are created (an automated call per server is fine) and confirm there is no manual DNS work and no owner-facing setting.

## Still needed from you
- `library-contract-v1.md`: the file was not attached to your answers; please send it.
- The browser chat pass shape (before chat is built).
- Confirmation of the random-name design above, and the record's lifetime.
- When wave 1 (sign-in, plan proof, changes feed) can be tested, and the test STUN service address for Library's feasibility test.
- A short note on whether the doorbell `changes` message will arrive in wave 5 as stated.

## Plain English summary
Library accepts your answers. One new ask: the server's Tuvima address should be a random hidden name that Tuvima ID creates when remote access is turned on and removes when it is turned off, so no owner ever manages an address. We also need the contract file and the browser chat pass shape.
