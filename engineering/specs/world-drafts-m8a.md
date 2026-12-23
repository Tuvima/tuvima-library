# M8A · World enrichment across Library

**M8A · Simulation foundation, 21 December 2026.** The [draft core](../../src/MediaEngine.Application/Enrichment/WorldDrafts) runs behind automated fixtures only. The walkthrough and mockups describe the intended future experience. No Dashboard command, live model qualification, production worker, World migration or paid dispatch is enabled. M8B remains pending.

[Foundation decisions](world-foundations.md) · [Connected artwork study](../design/mockups/world-foundations.html) · [Start in Library](../design/mockups/world-enrichment.html#settings) · [Browse The Expanse](../design/mockups/world-enrichment.html#expanse) · [Review](../design/mockups/world-enrichment.html#review) · [Entry rules](#shared-world-model) · [Standalone titles and continuities](world-scope-and-continuity.md) · [Try Ferrari, Shawshank and Marvel](../design/mockups/world-scope.html) · [AI roadmap](library-ai-connections.md#build-sequence) · [Delivery map](#delivery-map) · [Verification](#verification)

[M8B readiness review and implementation sequence](world-builder-m8b.md) · [Verification gates](world-builder-m8b.md#verification-and-stop-points)

## Product walkthrough

A reader should be able to follow a character to a ship, a creature to its species, or a musician to an ensemble without knowing how the information arrived. Today the [M8A core](../../src/MediaEngine.Application/Enrichment/WorldDrafts) runs only in tests. This is the proposed Library experience for review before M8B. Open the HTML locally. It uses illustrative records, simulates an administrator and forgets edits on reload. No request, scan, sign-in, billing or real save occurs.

### 1. Use the same guide everywhere · WP10, WP13, M8.2, M8.5

Ask three questions. What is this thing? Which particular one is it? How does it relate to something else? The Canterbury is an object, more specifically a spacecraft. The ship called Dawn in another story might be a sailboat. “Ship” by itself cannot decide between them. A named dragon goes under Characters and links to Dragon under Species. A dragon figurine belongs under Objects. A story with no vehicles has no vehicle filter. Try [the sea story](../design/mockups/world-enrichment.html#tide) and [the fantasy story](../design/mockups/world-enrichment.html#vale).

**Pass when** the same editor can add each example without a new tab or code for a specific title. A book and its reading can share facts. The TV version can disagree without changing either.

### 2. Configure one library · WP12, M8.1, M8.3–4, M8.8

An administrator opens **Settings → Libraries → Read → Books → Lookup**. Use the existing [library tabs](../../src/MediaEngine.Web/Components/Settings/Libraries/LibraryShell.razor). World enrichment starts **Off**. Choose **Create drafts** for editor approval of every change or **Fill verified details** for independently confirmed empty fields only. Choose Library default (Unsloth here) or an eligible override. Explain the selected destination, audience and effect inline. Advanced holds scheduling and run limits. Existing titles always require a separate batch estimate and confirmation. A hosted route needs a separate explicit spending grant before saving.

**Pass when** a single Save covers future eligible titles in this library. Disabled processing leaves accepted entries intact. Saving never backfills The Expanse. The mock opens an already populated example. Connections still owns credentials, AI owns defaults, hardware and usage, and plugins retain their overrides. No second Features screen or household AI setup.

### 3. Explore a World · WP6–7, WP10, M8.5–7

Open **Collections → Worlds → The Expanse** or follow a linked work. Start on the novels. Browse populated groups, narrow Objects by type and open the Canterbury. A reader sees accepted facts within the allowed spoiler range. A librarian can also review suggestions. Changing format within a work preserves its identity. Switching adaptations changes the guide context. Keep the title, artwork, credits and playback actions on the original media page.

**Pass when** a reader can explore without an AI connection or review controls. Hidden, provisional, restricted and future items do not leak through totals, filters, search or inverse links. An empty guide offers authorized manual creation and no invented facts.

### 4. Review exceptions in place · WP7, WP14, M8.5–7, M8.11

In [Review suggestions](../design/mockups/world-enrichment.html#review), compare the book evidence with the existing Canterbury. Accept the proposed crew assignment only after confirming the match, leave it for later or dismiss it. Review wording independently. Keep speculative events out of the actionable count. Expand source details only when needed. Return to the ship, follow Holden, then undo. The change belongs to the Books library World. Personal editing uses a separate private save. Public proposals and moderation stay inside [Tuvima Social](../handoffs/world-social-app.md).

**Pass when** one action updates both ends, the count falls, no second ship appears, and undo preserves the original ship. A stale comparison prompts a reload. A reader cannot submit an edit, even through a direct link. World suggestions stay with the World, separate from ingestion failures.

### 5. Leave specialist tools within reach · M8.1–4, M8.9–12

The existing editor can still offer [one private draft](../design/mockups/world-drafts-m8a.html#draft), [inspect the exact request](../design/mockups/world-drafts-m8a.html#preview), and [place evidence on one recording](../design/mockups/world-drafts-m8a.html#evidence). The earlier scene bar and failure selector belong to the engineering rehearsal. They are never part of the reader journey.

**Pass when** changing an approved destination pauses work, no silent fallback occurs and a missing speech pack leaves manual placement available. Personal inference, Companion, downloads and public contributions each require their own enablement.

## Shared World model

**Decision before M8B.** Use [WP10 and WP13](universe-detail-and-phone-companion.md#wp13--one-vocabulary-and-stable-identities-everywhere) for identity and relationships. Manual edits, imports, generated drafts, exchange and reading share one versioned vocabulary. The following types and predicates are proposals. The [editor keys](../../src/MediaEngine.Contracts/Editing/EditorUniverseThings.cs) and [narrow v1 parser](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs) exist today.

### What gets its own entry?

| Existing key | Reader group | Meaning and boundary |
|---|---|---|
| characters | Characters | One individual, including a named animal, mythical being or sentient machine. Keep actors and narrators as separate people |
| factions | Groups | One crew, family, order, government or organization. Preserve the key and map organization to a narrower type |
| places | Places | A port, planet, room or realm. An event aboard a mobile object need not create a duplicate place |
| objects | Objects | A specific tool, artifact, vehicle, instrument or container. Its purpose and material can change independently |
| events | Events | One crossing, battle or performance. Source dates and participants separately. Story order and playback time differ |
| species | Species | Dragon as a kind of being with its own lore in one World. An allegiance belongs under Groups |
| concepts | Concepts | A named spell, belief, technique or fictional law. Never use this as a catch-all for uncertain inputs |

A **type** describes many things. An **entry** has a stable identity that can be cited and linked. A **role** describes a relationship in context. An **alias** names the same entry in a language, period and continuity. Free tags aid local discovery only.

- Choose one primary group and the narrowest supported type. Keep stable codes separate from localized singular, plural, synonyms, parent code, allowed group, capabilities, status and registry version. Inherit parent filters without double counting. Reject cycles and invalid parents. Model independent traits separately. A sentient ship can be a Character with a documented craft capability. A separate pilot and hull get two identities.
- Objects → Vehicle → Watercraft → Sailboat and Objects → Vehicle → Spacecraft share Vehicle. Ice hauling describes a purpose. “Vessel” might also mean a container, a spirit host or a blood vessel. Context and evidence suggest candidates. Keep only a proven parent or leave unclassified for review. Never infer spacecraft from ship. A figurine of a dragon is an object even if the Dragon species also appears.
- **Add entry** asks for name and group, then an optional searchable type. Compare scoped matches before creating. Offer use existing, create separate with a reason, or decide later. Store proposed terms privately under a safe parent. Shared additions and translations require vocabulary review. Reclassification keeps the ID, previews affected links and blocks incompatible ones pending review. Deprecate codes with explicit mappings. Preserve ambiguous legacy input for reconciliation. Older readers show a known parent without discarding details.
- Generate groups and useful type filters from visible content in editor order. Enforce access, continuity, work and spoiler rules before computing counts. Keep authorized inventory separate. A media lane or model prompt must never require Ships, Dragons or any minimum set of groups.

### How links work

A predicate specifies eligible source and target groups or capabilities, inverse wording, direction, qualifiers, cardinality, conflict policy and evidence requirements. Offer only valid targets. Validate again on the server.

| Canonical example | Reverse display | Constraint |
|---|---|---|
| Holden → crew_member_of → Canterbury, role executive officer | Crew on Canterbury | Individual to crewed craft. Normalize XO only with an approved mapping. A ceramic vessel is ineligible |
| Ember → member_of_species → Dragon | Known individuals | Character to species. Traits require independent evidence |
| Mara → member_of → Tide Guild | Members | Individual to group, role and period. A new captain closes an earlier term only with evidence |
| Crossing → takes_place_at → Dawn | Events aboard Dawn | Event to place or eligible object. A port and vessel can both provide context |
| Musician → performs_on → recording | Performers | Real person to recording via the canonical credit service. Keep attribution outside the fictional graph |

Store one directional assertion, derive the inverse and normalize symmetric pairs. Resolve redirects before comparing subject, predicate, target or typed value, continuity, work, time span and material qualifiers. Keep citations separately. Localized text has a language and revision. A later role can coexist. Conflicting exclusive roles in the same period need review. Never infer transitive membership, merge on a name or link entries just because they occur together.

### How formats share facts

| Surface | Reuse | What stays specific |
|---|---|---|
| Books and audiobooks | Verified same work and continuity share approved facts | Edition, translation, narrator, chapter and recording time. Recheck abridgments |
| Comics | Same groups across issues | Run, issue, page, panel and continuity. Link reboots by an explicit counterpart |
| Film and television | Same vocabulary | Adaptation, episode, cut, portrayal and timecode. Link actor to role separately |
| Music and spoken recordings | Real people, groups, places and credits | Composition, lineup, performance, album, recording and track. A soundtrack never creates a character |
| Documentary and nonfiction | Reference verified people, groups, places and events when eligible | Preserve person IDs, rights and privacy. No implicit enrollment of personal View media |

Map each work to a reviewed World and continuity. Resolve editions to a work first. Prefer immutable mappings, compatible scoped authority IDs, then verified work credits. Names and translations only suggest matches. Bind temporary handles to one request. Apply WP13 reversible merges, redirects and late IDs. Return ambiguous bookmarks to review after splits. Placement can narrow a reveal for one edition only. Adapters declare permitted evidence, fields, predicates, chronology units and rights. Unsupported media and unlinked titles retain normal processing.

### Contract gate before live integration

1. Agree registry ownership and migration fixtures with World Builder and Social. V1 accepts character, place, organization, object and ship plus limited crew assertions. Map ship conservatively to an object with unresolved craft type unless evidence narrows it. Preserve legacy values privately. Refuse incompatible writes.
2. Negotiate schema and vocabulary revisions together. Project allowed codes and temporary references only. Recheck types, endpoints, qualifiers, scope and rights at generation, review and transactional save. Reject invented codes and references. Hold ambiguous claims. Models cannot extend the vocabulary.
3. Require round trips through manual entry, import, simulated draft, review, reading, export and reimport. Check stable IDs, no duplicate counts, multilingual aliases, two Dragon populations, vessel versus cup, orchestra, invalid crew targets, reassignment, stale vocabulary, merge reversal and incompatible reclassification.
4. Verify shared novel and audiobook roles with separate timing. Confirm cast, adaptation and soundtrack never inherit the role. Test restricted counts, mixed libraries, disabled connections and changed grants during queued work. Require these results before expanding beyond one private title.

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

The [AI plan](library-ai-connections.md#e-world-builder-integration-changes-35) owns routing, costs and request handling. [WP14](universe-detail-and-phone-companion.md#wp14--structured-world-enrichment-through-a-selected-connection-changes-14-and-16) owns World edits. Share a single versioned contract and a single editor. Resolve the earlier Settings wording in favour of the feature-owned controls in walkthrough 2 and 5. Settings → Connections manages credentials. Settings → AI manages the default, usage, limits and hardware. Both can link back to the owner of the choice.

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

One library setting controls enrichment. Readers explore populated groups and editors handle exceptions at the entry. Review the vocabulary and migration gates before enabling any real World changes.

M8A provides a private and shared draft rehearsal for engineering review. People using Library still see the existing product. M8B must integrate the World Builder editor, authorized data, durable scheduling, confirmed local placements and real qualification before these controls can ship.
