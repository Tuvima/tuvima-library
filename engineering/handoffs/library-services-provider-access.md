# Tuvima Library Services · Provider access handoff

Scope for local specialist metadata and subtitle providers.

## Product walkthrough

1. **Add a movie (P1).** Library uses the configured specialist provider directly. Metadata and artwork availability follow the provider’s rules. No subscription or World connection is needed.
2. **Find subtitles (P2).** Choose a language and edition, search, then choose a download. Opening a World or Lens never requests a subtitle download. With every provider off, local playback, existing bookmarks and imports still work.

**Acceptance.** Test independent failures and verify that credentials and progress stay local.

## Technical work packages

### P1 — Direct provider access

Library owns configuration, specialist requests, credentials and local refresh behavior. Apply source-specific permission, attribution, retention, expiry and quota rules at the client. Do not build a centralized provider endpoint, proxy, cross-server metadata cache or pooled quota. No forwarding personal credentials to Services.

### P2 — Independent playback and subtitle actions

Separate discovery, explicit subtitle retrieval and local position analysis. Bind a subtitle cue to its authorized edition, track and offset. Recheck after a switch. Exclude raw subtitles, playback history and private notes from World distribution. Handle ambiguous matches without a jump.

### P4 — Proof and handback

Test provider availability, timeouts and denied access independently. Verify that playback still works.

## Plain-English completion summary

Library contacts configured providers directly. One provider outage does not stop other lookups.
