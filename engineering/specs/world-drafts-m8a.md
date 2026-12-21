# M8A · Private World drafts and library enrichment

**M8A · Simulation foundation, 21 December 2026.** The [draft core](../../src/MediaEngine.Application/Enrichment/WorldDrafts) runs behind automated fixtures only. The walkthrough and mockups describe the intended future experience. No Dashboard command, live model qualification, production worker, World migration or paid dispatch is enabled. M8B remains pending.

**Which app am I reviewing?** These screens belong to the self-hosted **Library**. “Review” means accepting changes in a private World. “Settings” controls one local library. For the community experience use the [Worlds member and staff mockups](../design/mockups/worlds-social/README.md) and [Social app handoff](../handoffs/world-social-app.md). Public proposals, persona selection, community review, moderation and release history live inside Tuvima Social. Only a separate contribution flow can move eligible facts from Library into that review process. The shared vocabulary and delivery contract connect the two products. Worlds requires no separate repository or deployment and has no dependency on `tuvima-library-services`.

[AI connections roadmap](library-ai-connections.md#build-sequence) · [World Builder](universe-detail-and-phone-companion.md#wp12--populate-titles-with-ai-off-changes-1315) · [Dependencies](#delivery-map) · [Verification](#verification) · [Handoff](#completion-summary)

Open the [standalone study](../design/mockups/world-drafts-m8a.html) locally in a browser. The tabs above the example switch review scenes. **Reset** restores fictional data. The review starts with an existing draft if opened directly. All prices and capability results are illustrative. The simulated editor, saved changes and settings disappear on refresh. The bar containing the scene links and test conditions belongs only to this study.

## Product walkthrough

Today a user can configure AI and look up credits. Populating a World still needs careful decisions about sources, adaptations and duplicate names. The proposal puts those decisions beside the title. Most readers simply enjoy the results and never have to choose a model. Library keeps working when drafting is off.

### 1. Start with one book · M8.1–3

Open *The Expanse* in World Builder, select *Leviathan Wakes* and choose [Draft missing details](../design/mockups/world-drafts-m8a.html#draft). The novel is selected explicitly. Its audiobook can supply a separately confirmed location later. The TV series stays separate. Choose people and roles, places and objects, relationships, events or introductions. Show only gaps and eligible source counts. Existing edits stay protected.

**Pass when** opening the screen costs nothing. Selecting no fields or having no permitted evidence prevents generation. A person without edit rights can still browse everything they could previously see.

### 2. Know where the request goes · M8.1, M8.3–4

Under **AI options** choose Off, the Library default, built-in processing, a tested local service such as Unsloth, or an eligible hosted connection. Off is the initial state. “For my World drafts” remembers the choice across titles for this profile only. [Preview](../design/mockups/world-drafts-m8a.html#preview) shows the title, scope, permitted inputs, destination, payer, estimated cost and maximum charge. Generate once explicitly. A connection that only supports chat explains what is missing.

**Pass when** a changed default needs fresh approval. An unsupported service, missing model, expired permission or insufficient allowance leaves the book available and makes no request. There is no automatic download, cloud switch, second payer or paid retry.

### 3. Decide what belongs in the World · M8.2, M8.5–7

[Review the Canterbury draft](../design/mockups/world-drafts-m8a.html#review). Library already has a ship with that name. Inspect the matching book evidence, reuse the ship or leave the match unresolved. Accept Holden’s role as executive officer, edit the introduction and dismiss the unsupported event. The text is independently reviewable. A relationship cannot be applied to an unresolved ship. Saving to a private World has no effect on the shared library.

**Pass when** one accepted relationship appears on both Holden and the ship. Repeat generation with unchanged evidence yields no second link or renewed charge. The show stays untouched. [History](../design/mockups/world-drafts-m8a.html#history) explains the origin and lets the owner undo a change without deleting the pre-existing ship. A concurrent edit prompts a fresh comparison.

### 4. Let the administrator automate a library · M8.4, M8.8

In [Settings → Libraries → Books → World enrichment](../design/mockups/world-drafts-m8a.html#settings), start **Off**. Choose **Create drafts** for new titles or **Fill verified details**. The latter fills only independently verified empty fields. Prose, inferred relationships, conflicts, uncertain identities and spoiler decisions always wait for the editor. Advanced settings cover the schedule, request ceiling and a separate bounded preview of existing titles. Save shows exactly which library, connection and payer are being authorized. Stop prevents further work.

**Pass when** a private choice never starts library work. A library job cannot use a personal key. Users can see added, skipped, outstanding and spent amounts. No extra Features tab, duplicate provider form or general AI permission for the household. Plugins and Companion keep their own choices.

### 5. Find the moment privately · M8.9–10

In [Find evidence](../design/mockups/world-drafts-m8a.html#evidence), search existing permitted text and timings first. If needed, explicitly enable the installed local speech pack for a short selected audiobook window. Listen back in the future editor and confirm a position or leave it unresolved. A mention of the ship proves neither who was aboard nor when that fact should be revealed.

**Pass when** missing speech support leaves manual placement available. No audio reaches an external service, including one on the same machine. No position transfers automatically to another recording, television cut or Companion.

### 6. Keep ownership clear · M8.7, M8.11–12

A private draft stays with its owner. An authorized editor can separately apply eligible changes to a shared World. Accepted local facts remain usable offline. Neither action submits anything to Tuvima. Contribution, manual imports and Tuvima+ alignment have separate eligibility and consent.

**Pass when** an unlinked server completes the local example, sharing stays off, and disabling all AI leaves accepted details readable and editable.

## Delivery map

“Now” describes the simulated implementation. Every real World operation in the study remains simulated. M8A delivers no live World entry point or persistent parallel editor.

| Packet | M8A can build and verify now | M8B needs from World Builder |
|---|---|---|
| M8.1 · Connections | Separate private and library task definitions, capability probes, reasons for exclusion and selection tests | Authorized entry points, real scope and owner from WP12–14 |
| M8.2 · Response | Typed, versioned WP14 contract, parser, rejection cases, synthetic examples | Agreed vocabulary and supported predicates from WP13–14 |
| M8.3 · Inputs | Deny-by-default source filter, temporary references, preview and redaction tests | Real source rights, identity and revision snapshots from WP12–14 |
| M8.4 · Limits | Simulated cost quotes, holds, cancellation, duplicate prevention and expiry using M6 | Actual work scheduling and grant checks on editor jobs |
| M8.5 · Matching | Deterministic comparison of fixture IDs, aliases and scoped relationships | WP13 canonical identities, transactions, redirects, merges and splits |
| M8.6 · Review | Comparison model, offline screens, fixture review state and accessibility checks | WP14 editor, evidence inspection and title navigation |
| M8.7 · Apply | Simulate accept, edit, dismiss, stale save and undo in memory | WP14 revision checks, history, persistent rejection memory and atomic writes |
| M8.8 · Automation | Simulate per-library policies, batch estimates and stop behaviour | WP12 gaps after ingestion, WP14 queue and editor permissions |
| M8.9 · Local discovery | Synthetic timing and cleanup tests with a fake speech service | WP24 licensed extraction, selected recording and window, actual local search and manual confirmation |
| M8.10 · Companion | Prove drafts and unconfirmed anchors are invisible to answers | WP5–6 and WP24 reviewed evidence, position, spoiler and access checks |
| M8.11 · Exchange | Assert zero upload, sync, catalog discovery or entitlement side effects | Separate WP15–16 and WP23–26 services if enabled later. No dependency for private use |
| M8.12 · Qualification | Run fixture matrix, record adapter gaps, check browser and failure states | End-to-end verification on real editor, assets, devices and approved connections |

## Technical implementation

### Ownership and sequence

The [AI plan](library-ai-connections.md#e-world-builder-integration-changes-35) owns routing, costs and request handling. [WP14](universe-detail-and-phone-companion.md#wp14--structured-world-enrichment-through-a-selected-connection-changes-14-and-16) owns World edits. Share a single versioned contract and a single editor. Resolve the earlier Settings wording in favour of the feature-owned controls in walkthrough 2 and 4. Settings → Connections manages credentials. Settings → AI manages the default, usage, limits and hardware. Both can link back to the owner of the choice.

1. Freeze synthetic inputs and error cases first (1–3, 11). Define a read-only World snapshot and a proposed change set. The fixture supplies scope, revisions, rights, allowed fields, known entries and source references. No migration, public endpoint, real queue subscription or live dispatch in M8A.
2. Implement provider simulations and spending tests (1–4). Add scoped matching and review comparisons (5–7). Prove library boundaries, local-only discovery and Companion exclusion (8–11). Run M8.12 before connecting any real input.
3. In M8B ship one private title first. Verify reversible writes, then add separately authorized background work. Qualify built-in and external models individually. Actual hosted work requires approved pricing and explicit permission. Add WP24 separately. A delay in Social, Tuvima+ or Companion cannot block a private draft.

### M8.1 and M8.4 · Routing and funding

Extend [task routing](../../src/MediaEngine.Storage/AiRoutingRepository.Tasks.cs) with separate private and library draft capabilities. Exercise the [local runtime](../../src/MediaEngine.Application/LocalAi/LocalAiEngineRoom.cs), [existing local connection adapter](../../src/MediaEngine.AI/Connections/LmStudioClient.cs) and [hosted adapters](../../src/MediaEngine.AI/Connections/HostedAiClient.cs) through synthetic transports. Built-in uses existing installed resources. An external-only selection downloads nothing. Qualify the selected model, endpoint, adapter version, schema version and context limit using invented records, including empty output and forbidden properties. Store dated capability results and reasons. Invalidate after a binding change. A generic JSON claim or a successful chat sample is insufficient. No presumption of compatibility for Unsloth, OpenClaw, Onyx Studio or any gateway. Never grant tools or browsing.

Reuse [M6 cost enforcement](../../src/MediaEngine.Application/Enrichment/CloudInference.cs) and [ledger](../../src/MediaEngine.Storage/AiRoutingRepository.Cloud.cs). Add task-specific admission and price bounds. Never borrow a Companion permit or assume the existing short response allowance covers drafts. Suggested initial ceilings are 12,288 input tokens including schema, 2,048 output tokens and 90 seconds, further limited by the model. Trim complete evidence units only. Start with one active background request per connection, a bounded queue, playback priority and cancellation.

Private drafts require personal approval. Recommend personal keys only for private paid work in the first release. A shared cloud default is unavailable there. A future administrator exception would require a dedicated World grant. Shared library jobs require an administrator-authorized server payer. Verify the actor, ownership, actual destination, revision, expiry, grant, evidence, price and daily/monthly limits at preview, dispatch and receipt. Bind the expiring single-use preview to the exact request. Reserve atomically before send. Release unsent holds. Account for reported usage even if content is rejected. Hold unknown costs after a timeout until reconciled. No silent retry or automatic alternate route. Show only redacted status, counts, estimates, actual costs and outstanding holds.

### M8.2–3 · Evidence and response

WP12 supplies verified gaps after normal enrichment and any independently enabled imports. A failed import never starts paid work. Bind each request to one work, edition, continuity, requested gap set, language, schema, policy and evidence revision. The Engine resolves rights separately for display, local use, external inference, storage, expiry and redistribution. Exclude unknown rights. For all external destinations send only explicitly cleared public fields and temporary handles. Exclude raw pages, captions, audio, archives, file paths, personal writing, bookmarks, user history, account data, persistent IDs and secrets. No arbitrary URLs or unrestricted retrieval. Keep payloads and model prose out of logs, telemetry, error details and durable jobs.

Use the [WP14 example](universe-detail-and-phone-companion.md#wp14--structured-world-enrichment-through-a-selected-connection-changes-14-and-16) as the starting fixture. Require workRef, continuityRef, entries, assertions, introductions, events and unresolved. Arrays may be empty. Limit each to 16 records, text to 500 characters and citations to four supplied handles per positive assertion. Validate strict JSON locally, including duplicate keys, type and reference integrity, supported language, entity kind, predicate and scope. Enforce one unique temporary handle per item. Reject the entire response on an invented source, extra property, cross-work link, oversized or truncated result, refusal or tool request. Never repair with another model call. A valid source reference can still fail to substantiate a claim. Leave such claims unresolved and ineligible for application. Model text never establishes public identity, source rights, permissions, reveal times or eligibility for publication.

### M8.5–8 · Matching, review and persistence

Use known redirects, compatible typed IDs and independently supported work-scoped evidence in that order. A matching name suggests a candidate. Keep a temporary local identity for a genuinely new entity. Reuse the book ship only after matching. Attach a later authoritative identifier in place. Keep novel and screen versions apart unless an explicit adaptation link exists. Support reviewed merge, split and bookmark repair in WP13.

In the Canterbury fixture source A supports Holden’s assignment, B supports the introduction and C offers a mention only. Resolve the ship first. Normalize a single directional crew_member_of assertion with executive_officer as the role. Its inverse is a display projection. Compare subject, predicate, object or value, qualifiers, scope, language and spoiler class independently of citations. Preserve independent sources. Repeating the same model or citation adds no weight.

Show prior value, suggestion, source revision, rights, method, model, scope, conflicts and locked edits in the existing editor. An edited statement becomes user-authored and loses automatic verification. Require explicit review. A fixture save is in memory. Real saves require authorization and expected revisions for both the World and affected entries, dependency validation, transactional uniqueness, history and an inverse change. Reject a stale comparison without partial writes. Undo must preserve intervening edits, independent sources and referenced entities. Keep dismissals scoped to the owner and evidence revision. Reconsider only after relevant evidence changes or explicit reset.

Deduplicate jobs across workers by owner, grant, library, work, edition, continuity, missing fields, evidence versions, language, schema, policy and binding. Reuse the existing enrichment scheduler when available, including titles without public IDs. Suppress unchanged work before reserving funds. Limit automatic filling to exact, independently corroborated structured facts on empty eligible fields. Never overwrite locked values. Existing-title batches require separate scope, count, total maximum, approval and stop. Disabling cancels queued work, blocks late application and retains reviewed edits. Keep ingestion independent and ordinary gaps out of Needs Review.

### M8.9–11 · Local processing and isolation

[WP24](universe-detail-and-phone-companion.md#wp24--native-local-assistance-change-24) compares permitted local headings, aliases, text and existing cues before using the [speech interface](../../src/MediaEngine.AI/Whisper/IAudioTranscriptionService.cs). Use a fake decoder and clock now. Later bind explicit consent to a recording, edition, range, offset and installed built-in pack. Cancel on changed binding. Clear temporary audio and text on success, cancellation, failure and restart. Keep only permitted references and confirmed placements. Manual correction or a separately chosen wider window handles ambiguity, front matter, abridgement or an absent match. No external fallback.

Only WP5–6 can decide what [Companion](companion-answers-m7.md) may reveal. Verify a separate timeline per asset. A draft, a model answer and an unconfirmed cue never qualify. No public export, catalog lookup, paid download, contribution, sharing or hosted entitlement follows from private processing. Test all switches independently with an unlinked server.

## Verification

M8.12 records the fixture, expected result, observed result, request count, payer delta and failure reason for each supported combination. The middle column covers the simulation. The last column remains a separate release gate. An interactive screen demonstrates intent only.

| Check | M8A simulation and expected outcome | Additional release proof in M8B |
|---|---|---|
| 1 · Capabilities | Built-in, Unsloth-style local, OpenAI, Claude and Gemini doubles. Exercise unsupported schemas, context limits, unavailable model and changed default. No other connection or download | Qualify each actual model independently with authorized synthetic inputs |
| 2 · Structure | Empty response arrays accepted. Malformed JSON, invalid handles, injected instructions, refusal and partial output rejected without writes | Real WP14 editor accepts only the same validated format |
| 3 · Privacy | Seed unique private markers. Inspect request bytes, errors, logs, telemetry, backup fixtures and storage. Zero leakage. LAN gets the same filter as cloud | Verify real rights expiry, revocation, cache removal and logging end to end |
| 4 · Spending | Two profiles race for the last allowance. One reservation succeeds. Exercise 401, 429, cancellation, price change, key removal, restart and uncertain delivery. No paid retry | Verify durable reservations, actual queue stop and receipt reconciliation |
| 5–7 · Draft | Repeat Canterbury, reuse existing ship, reject TV credit, attach later ID, split, undo, replay stale save. One relationship, two views, zero unwanted writes | Confirm transactional apply, persistence after restart, linked navigation and undo |
| 8 · Automation | Off by default. New titles only. Dry-run a capped backlog. Preserve edits and isolate two libraries, roles and payers | Real ingestion completes even when provider is offline |
| 9–10 · Timing | Synthetic 90-second window, wrong track, missing pack, cancellation and rewind. No audio egress or provisional Companion result | Confirm a real window, interrupted cleanup and spoiler boundary on two editions |
| 11 · Exchange | Toggle Companion, plugin work, contribution and downloads independently. No cross-enablement or uploads | Repeat offline with accepted facts and independent hosted access |
| 12 · Experience | Phone, tablet, 1920×1080, zoom, keyboard, focus, reduced motion, long names and empty states. Record screenshots and failed paths | Verify compiled Dashboard, assistive technology and actual device playback |

## Simulation handoff

1. [DraftContract](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs) projects the permitted field set with short-lived handles. The v1 rehearsal supports five entry kinds, crew roles, introductions, events and unresolved questions. It uses exact structured support supplied by the fixture. It cannot derive truth or rights from arbitrary text.
2. [DraftRun](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftRun.cs) keeps the approval, capability and connection scope separate. [Provider tests](../../tests/MediaEngine.Api.Tests/WorldDraftProviderTests.cs) use a scripted Engine, loopback-only local server and in-memory hosted transports with a temporary M6 database. Ordinary feature routes keep their existing limits. Simulated prices do not qualify any real model. Profile-paid drafts require that profile’s account. Shared runs require an administrator and a shared payer. Simulated grant and authorization inputs must come from the server in M8B.
3. [DraftReview](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftReview.cs) rehearses acceptance, provenance, history and reversing the latest merge in memory. [DraftAutomation](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftAutomation.cs) plans bounded runs without scheduling work. [EvidenceWindow](../../src/MediaEngine.Application/Enrichment/WorldDrafts/EvidenceWindow.cs) accepts a temporary decoder and speech double. The draft assembly has no Companion publication or exchange action.
4. [Contract and review tests](../../tests/MediaEngine.Api.Tests/WorldDraftTests.cs) and [boundary tests](../../tests/MediaEngine.Api.Tests/WorldDraftBoundaryTests.cs) cover rejection, duplicate prevention, selection, cancellation and placement. Run from the root after building with `dotnet test tests/MediaEngine.Api.Tests --no-build -m:1 --filter FullyQualifiedName~WorldDraft`. Do not use these fixtures to certify a live destination.

## Completion summary

M8A provides a private and shared draft rehearsal for engineering review. People using Library still see the existing product. M8B must integrate the World Builder editor, authorized data, durable scheduling, confirmed local placements and real qualification before these controls can ship.
