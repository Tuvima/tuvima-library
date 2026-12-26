# Worlds inside Tuvima Social

Product walkthrough and engineering proposal · [World Builder](../specs/universe-detail-and-phone-companion.md) · [Community decisions](world-community-review.md)

## What members experience

One Tuvima Social community hosts the World Builder app. *The Expanse* is a World inside it. Use `worlds.tuvima.com` as an example address pending domain setup. The same reviewed data supports three activities. Members browse and edit together, qualifying contributors can take a JSON snapshot home, and Tuvima+ connects Library directly. Local editing and personal AI remain available offline.

### 1. Join once (W1)

A visitor sees the community introduction, rules, a sample entry and **Join Worlds**. Sign up or sign in through Tuvima ID. Select an existing permitted persona or create one, see what name others will see, accept the community rules and join. Reuse an existing membership on return. Someone with a Library account still chooses a Social persona. A private Library profile never becomes a public byline automatically.

Open **Worlds**, **Discussions**, **Review** or **My contributions**. The first page invites someone to search for a World or pick up a small task. A member with no subscription, contributions or Library server can read approved pages, check sources, follow changes, discuss and propose edits. Selecting **Download JSON** explains eligibility and offers **Find a contribution**. Only qualified members receive review assignments.

### 2. Build the Canterbury (W2)

Select **Worlds → The Expanse → Novels → Leviathan Wakes**. Choose **Ships** and search for Canterbury. If the ship exists, open it. Otherwise select **Add ship**, check possible matches and enter the name, kind, supporting work and public reference. Choose the opening of the novel as the story context. A similarly named TV entry can be related without sharing its crew assignments.

The ship page has **Overview**, **Crew**, **Sources** and **History** with a linked Social discussion. Choose **Edit crew**. Search characters by name or alias. Select an existing match or propose a missing character inline. The temporary ship and all unsaved rows remain available while navigating. Add these example rows in one draft with AI off.

| Person | Proposed detail | What the author should check |
|---|---|---|
| James Holden | Executive officer | Use the novel. An offer in the TV pilot cannot prove the role here |
| Naomi Nagata | Chief engineer | Support both crew membership and the role |
| Alex Kamal | Pilot | Select this ship and period rather than a career-wide title |
| Amos Burton | Crew member | Leave the role blank if the reference only establishes membership |
| Shed Garvey | Medic | Check for a matching character before creating another |

See the [opening chapters summary](https://www.supersummary.com/leviathan-wakes/prologue-chapter-11-summary/) and [pilot account](https://www.syfy.com/the-expanse/photos/dulcinea-season-1-episode-1) for context. These examples grant no content reuse rights. Select an eligible source and section for each claim. Apply one citation across selected rows only where it supports each. Preview the ship and Holden’s reverse relationship. **Submit changes** shows new, unchanged and unsupported facts, attribution, contributor terms and manual and paid distribution. Keep incomplete rows in the draft. Avoid uploading book text, playback positions or files.

### 3. Improve one another’s edits (W3)

A second member follows the ship, opens **History** and selects **Suggest correction** on one field. They can link a discussion about Amos’s role and supply a source. The current approved value stays visible. Discussion reactions never decide what becomes a fact. Show story context before spoilers and keep private moderation notes separate.

Suppose the author attached the TV pilot to Holden’s novel role. A reviewer asks for novel evidence. The author replaces the reference, restarting review for that claim. A reviewer who rewrites it becomes an editor and cannot approve that version. Unaffected crew links can pass independently once the ship and character identities are approved. Two independent qualified approvals, the proposed 24-hour objection window and release checks produce a new revision. Objections, disputes and appeals follow the [review policy](world-community-review.md). Followers receive a change notice according to Social preferences.

**History** now shows what changed, when and why. Open Naomi to see her connection to the ship. The reverse link comes from the same record. A later revert goes through review and produces a new revision. Never overwrite someone else’s draft.

### 4. Bring the World home without Tuvima+ (W4)

**Accepted rule (DEC-501, 502, 504).** Each qualifying acceptance grants the contributing persona three choices of any published Worlds. An accepted Canterbury correction can pay for Tolkien, a racing World and *The Expanse*. The edited World is never picked automatically. Grant once per acceptance for additions, meaningful corrections or new evidence. Duplicates, votes, trivial edits and unrelated reputation earn nothing. Show the decision, reason, appeal, balance and selections. Unused choices accumulate without cap or expiry. Keep them through membership changes.

Choose **Download JSON** on the World. See revision, language, included continuities, size and attribution. Downloads contain text only. Images and image references are excluded. In Library choose **Collections → Import World**, open the file, review the publisher and choose which local works to link. Match the novel and the corresponding audiobook, keep the TV adaptation separate and skip anything uncertain. Keep an existing personal correction. Preview and confirm. The companion can use the imported facts offline. A role does not establish when someone is on screen.

Spend one choice atomically on first selection of a World. Retries and all manual updates to that selection stay free forever, including at zero balance. Include applicable approved bookmarks at no extra cost. Reimporting the same revision changes nothing. Local file import requires no Social login.

### 5. Connect a Tuvima+ server (W5)

After commercial launch the server owner can link Library through Tuvima ID and enable updates for selected libraries. Show what matching sends. No contribution, Social persona or AI setup is required for managed delivery. Authorized guests use the covered server without personal subscriptions.

Library matches a lightweight index locally. Library Services delivers approved releases and staggered daily changes, preserving local edits. Subscription alone never grants manual choices. Automatic updates spend none. Through eligible seven-day grace continue sync, then retain licensed Worlds and bookmarks, manual selections and unused choices. On renewal fetch missing changes only.

**Acceptance.** A guessed URL and pending submission grant no download. Accept one change, select three unrelated Worlds and refresh them at zero balance. A second qualifying change adds three. Test concurrent final-choice requests, persona isolation, offline import, stale grants and owner automation with AI off. No paid status influences review.

## Engineering work

### W1 — Community and identity

Build a first-party app inside `tuvima-social`. Reuse community navigation, personas, membership, permissions, rules, notifications and moderation. Restrict the app to the designated community with explicit provisioning. Social’s built-in add-ons normally start enabled, so the existing switch alone is insufficient. Check community scope at every entry point. Use the normal community address until a verified custom host is available. Keep sign-in at Tuvima ID. No separate site account, repository or World-specific deployment is required.

### W2 — Structured data

Social owns the World UI, dedicated tables and migrations, scoped identifiers, evidence, change sets, audit history, release manifests and background jobs. Keep discussions as Social threads linked by stable record or change IDs. Ordinary posts and reaction counts cannot mutate the graph. Use the same schema and revision checks for Library submissions. Bind each contribution deliberately to the chosen community persona. Avoid account details in portable data. Require explicit consent for public credit. Restrict drafts and review evidence to authorized people.

### W3 — Consensus and recognition

Track accepted contributions and careful reviews separately within Worlds, following Social’s reputation model. Keep reviewer accuracy private and votes equal. Issue one idempotent contribution event per eligible decision. Reject self-approval across personas via a private duplicate check. Hold suspected collusion. Recheck eligibility on download. Remove fraudulent credit through an appealable decision. Good-faith edits later superseded retain credit. No subtraction for downvotes. A disabled or removed member cannot request a fresh file. Participation in another community carries no download rights here.

### W4 — Portable release

Build a signed JSON snapshot once per World, locale and approved revision. Include schema version, World and work IDs, continuity and edition scopes, entities, relationships, allowed references, attribution, redirects, removals, revision and signature. Exclude private data, unsupported rights, images, asset references, prompts and costs. Check every output field and resolve permitted artwork separately at display time. Pair each member feature with [staff controls](../design/mockups/worlds-social/coverage-and-artwork.md) in the same delivery phase. Materialize from reviewed records only. Check membership and qualifying credit server-side before each short-lived download. Keep cached objects private, throttle repeated requests and measure egress. No bulk sync credentials in files.

`tuvima-library` owns the public format, test fixtures, importer, local editor and companion. Verify signature against trusted keys, schema, bounds and references before staging. Explain unknown keys and reject tampered official files. Compare stable IDs, show changed or removed fields, retain local overrides and apply atomically with rollback. Never auto-fetch external links embedded in JSON. Manual users receive corrections on their next import.

### W5 — Paid direct access

Tuvima ID authenticates and verifies owner entitlement and linked-server authority. Library Services validates an audience-bound, short-lived grant for managed distribution. Social handles manual choices independently. No user cookies, persona powers, posting rights or moderation scopes travel with a delivery grant. No inventory upload. Keep automated delivery disabled until launch.

Use the [World Builder distribution contracts](../specs/universe-detail-and-phone-companion.md#wp20--keep-provider-delivery-separate-from-world-builder-changes-18-and-20). Social publishes signed revisions and withdrawal records. Library Services distributes them to eligible servers. Library keeps specialist provider connections direct.

## Completion summary

Members build Worlds in Social. Each qualifying acceptance earns three choices. Tuvima+ will automate matching and daily maintenance for linked servers. The hostname remains illustrative.
