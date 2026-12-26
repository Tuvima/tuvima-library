# Tuvima Library Services · Provider access handoff

The [accepted decision register](https://github.com/Tuvima/tuvima-arch/blob/main/docs/product/decisions/decision-register.md) and [Library Services master plan](https://github.com/Tuvima/tuvima-library-services/blob/main/provider-access.md) supersede the earlier gateway proposal. This public handoff covers [World Builder WP19–20](../specs/universe-detail-and-phone-companion.md#wp20--keep-provider-delivery-separate-from-world-builder-changes-18-and-20). Its local step numbers are independent of the master plan.

## Product walkthrough

1. **Add a movie (P1).** Library uses the configured specialist provider directly. Metadata and artwork availability follow the provider’s rules. No subscription or World connection is needed.
2. **Find subtitles (P2).** Choose a language and edition, search, then choose a download. Opening a World or Lens never requests a subtitle download. With every provider off, local playback, existing bookmarks and imports still work.
3. **Choose a World (P3).** Import a file you already have for free. After hosted launch, a contributor can select any published World with an earned choice. A covered server can receive approved Worlds automatically with AI off. Its owner can pause updates. Each path preserves private edits.
4. **Lose access (P4).** A provider outage affects only that provider. When owner grace expires, automatic World delivery stops. Local work, licensed copies, choices and free manual updates survive.

**Acceptance.** Exercise all four journeys offline or with simulated services. Verify no metadata request passes through Library Services, no household inventory leaves Library and a World update spends no manual choice.

## Technical work packages

### P1 — Direct provider access

Library owns configuration, specialist requests, credentials and local refresh behavior. Apply source-specific permission, attribution, retention, expiry and quota rules at the client. Do not build a centralized provider endpoint, proxy, cross-server metadata cache or pooled quota. No forwarding personal credentials to Services.

### P2 — Independent playback and subtitle actions

Separate discovery, explicit subtitle retrieval and local position analysis. Bind a subtitle cue to its authorized edition, track and offset. Recheck after a switch. Exclude raw subtitles, playback history and private notes from World distribution. Handle ambiguous matches without a jump.

### P3 — Approved World distribution

Worlds in Social handles publication, review, attribution, contributor choices and manual downloads. Tuvima ID verifies identity and linked-owner entitlement. Library Services distributes signed World revisions to covered servers. Reuse approved World packages independently of specialist payloads. Match a lightweight index locally and stagger daily incremental checks. Include approved bookmarks, corrections and removal records. Use the [World Builder contract](../specs/universe-detail-and-phone-companion.md#wp16--operate-the-worlds-app-inside-tuvima-social-changes-1517) for scope and retries.

### P4 — Proof and handback

Before launch, exchange sanitized messages, capability examples, errors, rights and withdrawal fixtures and test results. Verify expiry, profile isolation, separate audiences, offline preservation, server revocation, seven-day grace and renewal with no duplicate transfer. Keep partner terms, operating budgets and rollout controls private. Commercial operations remain disabled.

## Plain-English completion summary

Library continues to contact specialist providers directly. Library Services will deliver approved Worlds to eligible servers. Each can operate independently. This handoff activates no hosted feature.
