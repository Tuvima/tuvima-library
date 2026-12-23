# M8B · From a private World to a reviewed AI draft

**Proposal for review. No M8B implementation yet.** Audited Library main at [1ce15b5](https://github.com/Tuvima/tuvima-library/commit/1ce15b5f2d3929ceee661a853e1f27fd9e47401c) against [World Builder v17](universe-detail-and-phone-companion.md), [M8A](world-drafts-m8a.md), [F1–F4](world-foundations.md), [continuity rules](world-scope-and-continuity.md) and [AI connections](library-ai-connections.md). [Code audit](#what-actually-exists) · [Build sequence](#technical-work-packages) · [Proof required](#verification-and-stop-points)

## Product walkthrough

**Recommendation.** Start with one private guide, one title and one fact that survives a restart. The first review proves World Builder can safely keep a person's work with AI off. The second proves Library can offer a suggestion that follows the same rules. Broader automation can wait. The existing mockups illustrate the destination and use sample data.

**Proposed review decisions**

- **First deliverable.** Approve B1 as a read-only proof using one owned novel and one standalone film. Follow with B2–B4 in the shared World Builder editor. No parallel World database or AI-only editor.
- **First audience.** Keep the first save personal to the active authorized author. That can be an administrator using their own profile. Personal ownership never grants general AI access or authority over another profile. Defer shared changes to a deliberate copy with fresh permission.
- **First write.** Support one manually confirmed crew link and its citation. No bulk intake, automatic matching across versions or full map redesign on this path. Reuse the accepted D1–D5 defaults.
- **First AI demonstration.** Use only test doubles after the manual proof. Do not commit to a live model or paid call as a condition for passing M8B’s first two reviews.

### 1. Open a title and start small · B1–B2

An authorized editor opens *Leviathan Wakes* and chooses **Build world** in the existing editor. Select **Just this title** unless a verified guide already applies. Start from available permitted credits and facts. If no reliable link exists, start empty. A person with just *The Shawshank Redemption* can do the same. No invented franchise, series, public identifier, account link, subscription or AI connection is necessary. Ordinary playback and catalog editing stay as they are.

**Pass when** the owner can leave and reopen the same guide. Adding a book edition or later discovering a public identifier preserves the local guide. The reader sees **Explore world** only when a guide is accessible. The original title remains usable with the feature off. [Try the single-film example](../design/mockups/world-scope.html#shawshank).

### 2. Make one correction and see it from both sides · B2–B4

With AI off, select James Holden, choose **Crew member of**, find the Canterbury and select **Executive officer**. If the ship already exists, use that entry after comparing the evidence. If needed, create an object and explicitly confirm Spacecraft. Attach a permitted source for this book. An unsupported idea can remain a private note. **Save for me** shows the affected entries first. The book, its file, shared guide and TV adaptation stay unchanged.

Reopen after restarting Library. Holden now links to the ship and the ship lists Holden. **How we know** shows the supporting reference. Undo from history removes this change without deleting an existing ship. A second device with stale information must compare the newer edit before saving. [See the Canterbury editor study](../design/mockups/world-builder/README.md).

**Pass when** one save means one relationship, two directions, a durable receipt and a reversible history. A second profile, including another administrator, cannot retrieve the personal change by guessing an identifier.

### 3. See the right information at the right point · B4

From the title, **Explore world** opens the relevant story. From Collections, the same World starts on Overview. Keep the novel and television accounts distinct. A book reader can hide adaptation faces. In [The Glass Vale](../design/mockups/world-foundations.html#map/i/f), follow Iria to Ember and the amber figurine. Move back to chapter one. The later step and its picture disappear. Even the counts give no hint of the withheld connection. The first release may use a direct link and a list. Full map controls, Family tree and Companion rollout can follow.

**Pass when** both the displayed page and the data sent to it contain only allowed facts and pictures. Where a safe position is unknown, use approved introductions only. Credit information, chapter labels and matching playback positions cannot independently establish a scene or reveal.

### 4. Ask for help on this title · B5–B6

An authorized editor may opt into **Draft missing details**. Show the effective AI connection, what may leave the server, destination, audience and price before sending. Use the existing default or a permitted override. An unavailable route stops here. Continue editing manually. The first demonstration uses only a simulated provider.

[Review suggestions](../design/mockups/world-drafts-m8a.html#review) beside the title. Resolve an uncertain match, accept the supported role, edit or decline the introduction and leave an unsupported departure time out. The draft is personal. Accepting changes uses the exact save, history, access and undo behavior from step 2. No automatic submission or shared update occurs.

**Pass when** generation alone never changes an accepted entry. A changed source, permission, connection, price or revision prevents stale application. The same request cannot silently run or charge twice. Manual editing remains available after refusal, cancellation or outage.

### 5. Let an administrator opt in later · B7–B8

Only after private editing and draft review pass, enable separately authorized household use. [Settings → Libraries → Books → Lookup](../design/mockups/world-enrichment.html#settings) retains **Off**, **Create drafts** and **Fill verified details**. Scope the policy to one library. Existing titles require their own batch preview, limit and confirmation. No household member needs to configure AI just to read. Connections owns credentials. AI owns default, limits, usage and hardware. No extra Features tab.

Automatic filling requires two independent, permitted upstream authorities supporting the same eligible, empty, unlocked, non-sensitive structured field. Model text, repeated mirrors, roles, identity merges and reveal positions require human review. Disabling work stops pending application and keeps accepted edits. The [reader experience](../design/mockups/world-enrichment.html#expanse) remains useful offline.

**Pass when** no personal draft or key is reused for a library job. Changing automation never enables Companion inference, speech, Tuvima+ downloads, community contributions or public publication. Buying hosted access is unnecessary for the local route.

## What actually exists

**Evidence boundary.** “Present” means a checked-in path on the audited commit. “Rehearsed” means an isolated component or fixture without an end-user path. “Missing” means the specified integration was not established by the source and tests reviewed. A page mockup, class name or passing fixture alone does not establish readiness. The separate shared checkout has in-progress Universe identity, artwork, enrichment and read changes. Reconcile these before assigning overlapping work. They were neither modified nor counted as shipped.

| Area | Verified starting point | Missing for M8B |
|---|---|---|
| WP1–3 · title and guide | [Dashboard Universe route](../../src/MediaEngine.Web/Components/Pages/UniversePage.razor) takes a QID. [Title navigation](../../src/MediaEngine.Web/Components/Details/UniverseGalaxyLink.razor) depends on an existing link. [Page read](../../src/MediaEngine.Application/ReadServices/UniversePageReadService.cs) uses authorized shelves, standalone rows in a Universe, characters, cast and adaptations. [Native read](../../src/MediaEngine.Application/ReadServices/UniverseClientReadService.cs) projects membership | Displaying standalone works inside an existing Universe does not create a guide for an arbitrary title. Add local guide identity, audience and an authorized work-to-guide lookup independent of QIDs |
| WP7, WP21–22 · editor | [Editor shell](../../src/MediaEngine.Web/Components/Editor/EditorPopover.razor), [Universe rail](../../src/MediaEngine.Web/Components/Editor/EditorUniverseRail.razor), [access checks](../../src/MediaEngine.Api/Services/EditSession/EditSessionAccessService.cs) and [manual creation](../../src/MediaEngine.Application/EditSession/ThingAddEditSessionChangeHandler.cs) exist. An entry can be local while its containing Universe still requires a QID | One profile-owned draft across navigation, scoped dependencies, reversible atomic writes and private history. [Relationship change](../../src/MediaEngine.Application/EditSession/RelationshipEditSessionChangeHandler.cs) moves media between parents. It cannot store a crew assignment |
| WP10, WP13 · F1/F2 | [Current SQLite schema](../../src/MediaEngine.Storage/Schema/schema.snapshot.sql) already supports seven fictional entity subtypes, overrides, appearances, qualified relationships and time bounds. Its existing relationship endpoints use QIDs. [Editor keys](../../src/MediaEngine.Contracts/Editing/EditorUniverseThings.cs) also number seven. [Vocabulary](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldVocabulary.cs) and [identities](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldIdentities.cs) rehearse v2 types, scoped matches and redirects | Reconcile keys, storage labels and provider labels explicitly. Durable local IDs, per-owner revisions, uniqueness under concurrent saves, split recovery and placement review remain open. Reuse existing catalog identities as references |
| WP3, WP5, WP8, WP10–11 · F3/F4 | [Graph queries](../../src/MediaEngine.Providers/Services/UniverseGraphQueryService.cs), [character spoiler rules](../../src/MediaEngine.Application/ReadServices/CharacterSpoilerService.cs) and [Companion context](../../src/MediaEngine.Application/ReadServices/CompanionContextReadService.cs) exist. [Connections](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldConnections.cs) and [artwork](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldArtwork.cs) exercise paths, gates and descriptor ranking in isolation | Reader grants, visible IDs and safe boundaries must come from real server state. Apply them before counts, paths, reverse edges, caches and image delivery. Sharing an implementation between the offline JavaScript study and the C# projection has not been demonstrated |
| WP12 · inputs | [Enrichment scheduler](../../src/MediaEngine.Api/Services/UniverseEnrichmentService.cs) and [entity repository](../../src/MediaEngine.Storage/FictionalEntityRepository.cs) can supply data. Existing maintenance uses work QIDs | Authorized snapshot of one work and edition, source rights by operation, independent source lineage, gaps, access changes and a route for titles without external IDs. A stored synopsis is not permission to send it |
| WP6, WP14 · M8A | [DraftContract](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs), [DraftRun](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftRun.cs), [review](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftReview.cs) and [batch planning](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftAutomation.cs) run under fixtures. [Funding](../../src/MediaEngine.Storage/AiRoutingRepository.Drafts.cs) and [cloud ledger](../../src/MediaEngine.Storage/AiRoutingRepository.Cloud.cs) support task-specific reservations | No end-user World draft action wired through those components. The request trusts supplied grants and capabilities. Busy and finished sets and review history are in memory. Persist attempts and outcomes and bind the real actor, grant, capability, rights and payer at each boundary |
| WP24, WP27 · timing | [Reading Sync](../../src/MediaEngine.Application/Playback/ReadingSyncService.cs) transfers positions. [EvidenceWindow](../../src/MediaEngine.Application/Enrichment/WorldDrafts/EvidenceWindow.cs) rehearses bounded local discovery | A transferable position is not proof of an appearance. Keep search, evidence approval, edition placement and Companion disclosure distinct. Real decoder cleanup and redacted speech logs require separate qualification |

## Technical work packages

**Ownership rule.** B1–B4 are the minimum local World Builder work required by M8B. Implement those changes once in their owning packages. B5–B6 consume them. Coordinate with the other Universe work before changing schema, endpoints or editor routes. No separate AI graph, competing overlay or second permissions service.

| Order and owner | Deliverable | Exit condition |
|---|---|---|
| **B1 · Start now after review** · WP1/7/13/22 | Agree one Engine snapshot for active actor, owner, audience, library, work or part, edition, continuity, revisions, rights, locks and grants. Add a read-only adapter over authorized title data. Exercise a standalone film and an existing Universe | A denied title, guessed profile, invalid edition or expired dependency returns no data. No writes, egress, new queue or schema migration |
| **B2 · Build after B1** · WP7/10/13/21 | Add durable local guide anchor, memberships, scoped entry mappings, assertion and citation references, draft revisions, operation receipt and reversible change history. Reuse existing IDs and immutable source records. Classify private data for backup, export, retention and deletion | Dry-run migrations on synthetic legacy data. Create a guide offline without a QID. Restart, restore backup and remove an override without changing source rows |
| **B3 · After B2** · WP7/10/21/22 | Extend the existing editor and API with a World-specific staged change. First support a typed character, a confirmed craft and one qualified relationship. Include field-level differences, dependent rows, evidence and **Save for me**. Enforce permissions inside the transaction | One request saves both or neither, retry returns its receipt, stale revision fails cleanly, undo preserves unrelated work |
| **B4 · Prototype alongside B2, finish after B3** · WP2/3/5/8/11 | Route one private read through a shared authorized projection. Resolve reverse links, allowed sources, picture renditions and the first safe path. Present a direct list and **How we know**. Compare against Companion access without enabling new answers | Owner sees both directions after restart. Another profile, a revoked owner and early reader cannot infer withheld facts through responses or assets. **Stop for private guide review** |
| **B5 · Fixture work can start after B1** · WP6/12/14, M8.1–5 | Adapt real permitted inputs to a bounded request using simulated transports only. Resolve grant, capability, exact connection generation and payer on the server. Persist preview consumption, attempt identity and receipt reconciliation. No new provider settings | Zero cost at preview. Simulated sends stay within one approved scope. Replayed and interrupted attempts never send twice. No auto-apply |
| **B6 · After B4 and B5** · WP13–14/21–22, M8.5–7 | Convert suggestions to the same proposed changes and conflict checks used by B3. Revalidate retained evidence, grants and scope on resume. Offer accept, edit, dismiss and undo. Store only permitted local draft fields | Replay Canterbury including an unsupported event and competing edit. No write before explicit acceptance, no duplicate, no TV mutation. **Stop for simulated draft review** |
| **B7 · Separate qualification** · WP6/14/23 | Qualify one installed local model at a time with explicit approval and synthetic input. Independently check provider terms, model compatibility, current pricing and key handling before any optional hosted qualification | Unsupported combinations stay unavailable. No paid or real endpoint access is part of the proposed proof runs |
| **B8 · Optional later rollout** · WP12/14/22/24/27, M8.8–12 | Stage household copy and authorization before library automation. Then prove scheduler durability, pause and stop, caps, separate backfill, restore behavior and visibility. Address evidence search, real playback and Companion separately | No personal key or draft inheritance, duplicate charge, playback regression, automatic publication, pack download or other cross-enablement |

### Specific contracts to settle before code

1. **Owner and acting profile.** F2’s [StoryAccount](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldIdentities.cs) derives its owner from the M8A profile. This works for the private proof. For a shared library, separate the stable library audience from the acting editor and the billing account. A different administrator must not create a duplicate World by editing it. Require fresh authorization on every dependency for every read and save.
2. **Guide and identity.** Start with a local guide ID anchored to an authorized work. Allow explicit links to existing Universe records without re-keying them. Preserve versions separately. The existing seven storage types map to the seven editor keys. V1 draft labels are a restricted subset. Translate a legacy ship to an unresolved object. A person must confirm a supported craft type before admitting a crew link. F1’s v2 type envelope is not a v2 model response or public format. Negotiate each independently.
3. **Source rights and uncertainty.** Bind each claim to its own source handle, revision and permitted uses. Missing evidence permits manual work only. Fail closed on invented references, unknown schema, injected commands, invalid scopes or extra fields. In a structurally valid result, keep unsubstantiated claims unresolved and ineligible to save as facts. An editor may annotate privately. The model supplies no permission, trusted authority root, automatic eligibility, timing or grant. Recompute eligibility after revocation and immediately before saving.
4. **Durability.** Distinguish draft ID, base revisions, approved attempt, charge receipt and save operation. Use an idempotent save key bound to content and scope. Reject reuse with different content. Keep duplicate detection across restarts separate from the one-use preview. Reconcile a delivered charge even when the draft is cancelled or invalid. A lost receipt holds funds without retry. Never store prompts, private text or secrets in the ledger. Do not automatically replay queued work after restore.
5. **Privacy and recovery.** Keep provider facts read-only underneath audience-specific edits. Prohibit private discovery through admin tools, search, backup previews, diagnostics and device APIs. Apply applicable retention and restoration rules to local edits, transient drafts and accounting separately. Rollback disables entry points and pending jobs, preserves accepted changes, permits recovery and never deletes unrelated user data. Require explicit migration review before touching a real library.

## Verification and stop points

### Current baseline

At the audited commit, **221 targeted tests passed, zero failed, zero skipped** on Windows. Ran one project at a time using the installed SDK and synthetic providers. This was a focused readiness check. It does not test an implemented M8B workflow or qualify real providers.

| Project | Passed | Evidence |
|---|---:|---|
| Application | 37 | [Universe editing](../../tests/MediaEngine.Application.Tests/EditSession/EditorUniverseEditSessionTests.cs), artwork changes and [Reading Sync](../../tests/MediaEngine.Application.Tests/Playback/ReadingSyncTests.cs) |
| API | 93 | Includes 37 [World draft cases](../../tests/MediaEngine.Api.Tests/WorldDraftProviderTests.cs), 20 [foundation and policy cases](../../tests/MediaEngine.Api.Tests/WorldFoundationTests.cs) and 36 related graph, page and Companion cases |
| Web | 91 | [Universe page](../../tests/MediaEngine.Web.Tests/UniversePageTests.cs), client, editor, navigation and sync settings |

To reproduce on an isolated checkout, use `dotnet test tests/MediaEngine.<project>.Tests -m:1 --filter "(<selectors>)&Category!=LiveProvider"` for each row in order. Replace each selector below with `FullyQualifiedName~<name>` and join with `|`. Never point these runs at a live library or paid model.

- Application — `EditorUniverseEditSessionTests | ReadingSyncTests | ArtworkEditSessionChangeHandlerTests`
- Api — `WorldFoundation | WorldDraft | CompanionContextReadServiceTests | CompanionContextEndpointTests | UniversePage | UniverseGraphEndpointTests`
- Web — `UniversePage | ReadingSyncPanelTests | EditorUniverse`

### Gate A · One private World, AI off

- **Setup.** Isolated Engine and Dashboard with disposable SQLite data, two libraries, two personal profiles, an administrator and a restricted reader. Use a title without external IDs, an existing Universe, an equivalent recording and an adaptation. Seed a locked field and an independent citation. Block outbound traffic and record attempts. Use synthetic assets only.
- **Create and reopen.** Open a single title with no guide, start a private guide and accept one manually supported crew link. Inspect database and API for one assertion, two projections, stored attribution and no file, catalog or shared changes. Restart both processes and compare stable IDs. Repeat with AI disabled and the network unavailable.
- **Recovery.** Interrupt after staging, mid-save and after commit before acknowledgment. Replay, race two sessions, split a mistaken identity, undo with a later independent edit, restore a backup, withdraw access and reopen. Require all-or-nothing writes, no duplicate, no orphaned bookmark, no lost independent evidence and explicit handling of ambiguous references.
- **Privacy.** Inspect response bytes, counts, map paths, search suggestions, image requests, accessible text, history and device endpoints for other profiles, guessed IDs, hidden artwork, source expiry and rewind. No excluded fact, asset reference, alternate text or indirect shortcut. Verify an allowed credit does not unlock a scene. No model traffic, downloads or reservations.
- **Experience.** Exercise actual compiled Dashboard at 1440×900 and 390×844 with 1× and 2× density, 320 CSS pixels, keyboard, reduced motion, zoom and a physical phone. Compare normal title and collection layouts. Inspect bounded renditions, readable fallbacks, Back and restored focus.
- **Evidence for review.** Show redacted request traces, database deltas before and after restart and undo, failure injection results, screenshots for each audience, migration and rollback evidence, skipped checks and remaining blockers. Stop before turning on draft actions.

### Gate B · The same title through simulated AI

- Replay built-in, local loopback, OpenAI, Claude and Gemini doubles with the same cleared references. Add unsupported model, unsupported schema, malformed JSON, truncation, prompt injection, refusal, fabricated citation, wrong adaptation and empty result. Ensure no extra call, downloaded model or fallback. Reject incompatible envelopes and keep unsupported rows out of committed data.
- Seed unique private markers in names, paths, notes, history, bookmarks, media text and credentials. Inspect captured request bytes, error paths, logs, telemetry, saved draft fields, backup and export. Compare what each destination may receive. No private marker in external traffic or diagnostic surfaces. Verify grant expiry while a response is in flight.
- Race the last allowance, cancel before and after delivery, rotate the credential, change the default or price, restart after dispatch, simulate 401, 429, timeout and delayed receipt. Verify actual ledger deltas, at most one dispatch per approved attempt, no automatic retry, correct held costs and no cross-payer activity.
- Apply the supported row and compare resulting IDs, scope, projections and undo against Gate A. Change only attribution where warranted. Confirm a user edit loses automatic verification. Rerun the architecture, migration, authorization, Engine and wire contracts, Dashboard, full offline regression and container checks. Report failures and skips separately. Stop before live qualification or shared automation.

### Independent later gates

Keep qualification per model and task. Run the mixed-media and continuity [scenario matrix](world-scope-and-continuity.md#verification) before broadening rollout. Repeat paid-limit behavior with doubles before considering any authorized provider request. Require real shared access and scheduling tests before enabling automation, a real edition and device before playback integration, and separate release evidence for Social contributions or Tuvima+ delivery. None blocks the first private manual proof.

## Completion summary

The practical starting point is authorized title data and a private, reversible World edit. The editor, catalog, AI connections and isolated rules give us a head start. The unproven part is carrying real permissions, source rights, revisions and visibility through a durable save and back to a reader. Demonstrate that first. Then route simulated AI suggestions through the same editor. Keep production providers, library automation and publishing off until their separate reviews.
