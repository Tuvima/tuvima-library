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

**Proposed starting rule.** One substantive, independently accepted and released contribution to *The Expanse* earns that persona manual downloads of *The Expanse*, including later releases. A useful correction or new supporting evidence can qualify. Joining, submitting a duplicate, changing punctuation, casting votes or accumulating unrelated Social reputation cannot. Show the decision, reason and appeal action under **My contributions**. Review work earns separate recognition. Start with accepted edits for download eligibility.

Choose **Download JSON** on the World. See revision, language, included continuities, size and attribution. Downloads contain text only. Images and image references are excluded. In Library choose **Collections → Import World**, open the file, review the publisher and choose which local works to link. Match the novel and the corresponding audiobook, keep the TV adaptation separate and skip anything uncertain. Keep an existing personal correction. Preview and confirm. The companion can use the imported facts offline. A role does not establish when someone is on screen.

To update, download a newer file and repeat the comparison. Reimporting the same release changes nothing. Local import neither requires a Social login nor enrolls a server in synchronization. A portable file can be copied after download. The eligibility check controls issuance, and the distribution terms must allow offline copies.

### 5. Connect a Tuvima+ server (W5)

An eligible owner joins Worlds with a persona and sees **Tuvima+ · Connect Library** immediately, even with zero edits. Select a server they administer or link one using the existing ID flow. Confirm the server name on both sides. Enable [lightweight local World AI](../design/mockups/worlds-social/alignment-and-demand.md) for automatic sync, review what matching sends, enable automatic updates and choose whether to include existing titles. The community shows the authorized server privately under **My connections**. Other members see no plan, server or inventory.

Library matches existing and new titles, offers ambiguous matches for confirmation and applies signed revisions while preserving local edits. Local inference is required for sync. Optional contribution review and demand reporting remain separate. After the crew correction, a connected household receives it on refresh. A manual importer can fetch the same revision themselves. Disconnecting, leaving Worlds or losing eligibility ends automated access under the grant rules. Local work and permitted snapshots survive. A subscriber with no accepted contribution still uses direct delivery. The website JSON button follows the contributor rule for everyone.

**Acceptance.** Exercise all five journeys. A new member can read and propose but cannot fetch a file by guessing its URL. A contributor can import offline but cannot automate. A subscriber who never edits can connect only an eligible server. Switch personas, try an unrelated World, replay a stale grant, revoke the server, repeat an import and verify the personal correction survives. No paid status influences review.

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

`tuvima-id` authenticates, evaluates the server owner’s benefit and checks linked-server authority. Give Social only the necessary eligibility result and opaque binding. Social verifies membership and consent and records a revocable connection. Issue a short-lived World delivery grant bound to the authorized server and audience. No user cookies, persona powers, posting rights or moderation scopes on the server. Separate opt-in contribution credentials. Authorize at the Social endpoint, recheck before applying, bound retries and stop on denial. Keep matching requests limited to public work identifiers and known revisions. Revoke on unlink, loss of membership or plan expiry. Test server transfers, reconnects and consent changes.

Use a purpose-built first-party World delivery contract. Never expose a general Social replication feed. The World Builder implementation has no dependency on `tuvima-library-services`. Other potential provider services remain outside this plan.

## Completion summary

Members build an approved World together in Social. Genuine contributors can take it home manually. Tuvima+ automates matching and maintenance for an authorized Library server. The sample hostname, one-edit threshold and per-World scope are proposed choices.
