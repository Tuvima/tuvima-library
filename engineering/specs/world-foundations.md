# World foundations · Review before M8B

[Visual walkthrough](../design/mockups/world-foundations.html) · [Decisions](#decisions-for-review) · [Alignment](#world-builder-alignment) · [Implementation sequence](#what-can-ship-when) · [Enrichment](world-drafts-m8a.md) · [Scope examples](world-scope-and-continuity.md)

**Status** · D1–D5 accepted for the isolated F1–F4 rehearsal. [Implementation and limits](#implementation-and-limits) · [Verification gates](#verification). The [World Builder plan](universe-detail-and-phone-companion.md) owns editing, identity, evidence, artwork and publication. This document makes decisions testable before live integration. No new runtime, migration, public API, provider or image service.

[M8B readiness review and implementation sequence](world-builder-m8b.md) · [Verification gates](world-builder-m8b.md#verification-and-stop-points)

## Product walkthrough

### 1. Recognize an entry wherever it appears · F1, F4

Open *Ember’s Oath* → **Explore world**. Iria’s portrait, her role as keeper and the valley behind her give context. Select **Protects → Ember**. The same dragon appears on its own page with **Protected by → Iria**. The picture and the name form a single link. The amber figurine is an object. Dragon is a species, with its own description and no borrowed portrait of Ember. Only supported links appear. No prior knowledge of a graph or AI is required.

**Pass when** the same entry is recognizable in Explore and World map, every link explains itself without a picture, and moving back restores the reader’s place. From Collections open Overview first. A title enters Explore. Preserve the existing title and collection surfaces.

### 2. Pick the right version only when necessary · F2, F4

Open a single film directly. Keep the cast, the characters and any historical subjects distinct. When the same name exists in a comic, show the relevant version first. **Other versions** is available only when there is a visible alternative. A book reader can hide adaptation faces. A performer photo stays labeled as a performer. Choosing an alternate account never changes the original title’s history.

**Pass when** a paperback and its verified unabridged reading share applicable facts, positions stay independent and a movie cannot silently supply the illustration or biography. Try [Ferrari, Shawshank and Marvel](../design/mockups/world-scope.html).

### 3. Follow a connection and understand the evidence · F3, F4

Select **World map**, keep Iria selected and find the amber figurine. A path shows each supported step, with a readable list on a phone. Select an intermediate entry to center on it. Open **How we know** to see the exact claim, source and point of disclosure. Earlier in the story, unavailable connections disappear. A shorter hidden route cannot affect the visible route. Choosing **Family tree** later uses the same eligible relationships restricted to kinship. Omit it when there is no visible family.

**Pass when** map and list agree, a reader can navigate without dragging and rewinding removes the late fact, label, artwork and path. The offline fixture simulates two reading positions. No production spoiler security is implied.

### 4. Make a correction once · F1–F4

In the existing editor, add a named dragon under Characters, choose an optional type and link its Species. Compare scoped candidates before creating a new identity. Select the relationship in plain language, choose a valid target and attach the evidence. Preview both directions and choose the intended audience. A proposed claim and its picture have separate approvals. Use [Add entry](../design/mockups/world-enrichment.html#vale) and [Review suggestions](../design/mockups/world-enrichment.html#review) for the earlier editing studies.

**Pass when** one edit affects both directions, undo leaves unrelated edits intact and a declined suggestion does not reappear on every scan. AI remains optional. No new Settings page. No public contribution follows from a private edit.

## Decisions for review

| Decision | Recommended default | Consequence if we change it |
|---|---|---|
| D1 · Who defines kinds? | Keep the seven editor keys. Allow optional subtypes, private labels and proposed terms. Version shared definitions through WP13 | Arbitrary server-specific kinds need editor, import, translation and compatibility rules for every extension |
| D2 · What counts as the same thing? | One identity per supported version. Reuse verified real people and verified same-work editions. Ask on ambiguous candidates. Link adaptations as counterparts | Unifying all versions under a writable master risks bleeding relationships and spoilers between accounts |
| D3 · What can be accepted automatically? | Default Off. In Fill verified details, only empty, unlocked, non-sensitive fields backed by two independent permitted structured authorities. Require review for identity changes, links, disputed facts and reveals | Allowing a single trusted source would improve coverage and require an explicit source policy and rollback audit |
| D4 · What can supply a face or backdrop? | Use eligible managed pictures first. For books, hide screen faces by default with an explicit preference. Permit labeled, editor-selected illustrations. No automatic image generation | Adopting automatic adaptation art increases coverage while risking incorrect likenesses and spoilers |
| D5 · How much should the map expose? | Begin with one selected entry and its direct links. Offer focused paths and expansion on demand. Keep the same selection and spoiler preference across views | A whole-World canvas requires layout, accessibility and performance work before it can replace focused navigation |

These defaults can drive synthetic tests now. D1–D3 determine interoperable data semantics. D4–D5 determine rendering and user preferences. Verify all five before freezing the live contracts. D3 is a proposed conservative policy for shared automatic enrichment. A manual, cited correction can use one appropriate source. A personal note can remain private and unverified.

## World Builder alignment

| Foundation | Owner and reuse | Gap to close |
|---|---|---|
| F1 · Classification | WP7 editor, WP13 vocabulary, WP14 responses. [EditorUniverseThings](../../src/MediaEngine.Contracts/Editing/EditorUniverseThings.cs) exposes seven keys | [M8A parser](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs) accepts five wire labels and a narrow role set. Ship needs a reviewed mapping, not an eighth group |
| F2 · Identity | WP1 guide anchor, WP2 collection shell, WP7 staged changes, WP13 mappings and redirects. [Scope contract](world-scope-and-continuity.md#technical-design) | [Native Universe read](../../src/MediaEngine.Application/ReadServices/UniverseClientReadService.cs) describes authorized membership. A standalone guide cannot require a rollup QID. Preserve its filtering and avoid deriving lore from shelf membership |
| F3 · Evidence | WP3 shared view, WP5 answers, WP8 bookmarks, WP10 assertions, moments, events and stories, WP13–14 reconciliation | [Draft review](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftReview.cs) is in-memory. Extend the reviewed representation before persistence. [Companion](../../src/MediaEngine.Application/ReadServices/CompanionContextReadService.cs) must consume the same permitted facts |
| F4 · Visuals | WP2 hero and navigation, WP3 Explore, [Family tree](../../src/MediaEngine.Web/Components/Universe/FamilyTreeView.razor), World map, WP11 portrayal and artwork rules | A shared, scoped resolver must choose safe renditions. The study illustrates the design, not provider matching, live permissions or final Dashboard layout |

WP6 and WP12–14 own AI access and approved input. WP9 and WP15–16 own exchange and publication. WP24 owns local assistance. No foundation authorizes an inference call, automatic pack download, speech processing or Social submission.

## Technical design

### F1 · Classify things consistently

| Stable key | Reader term | Example | Guard |
|---|---|---|---|
| characters | Characters | Iria, Ember | An individual can be nonhuman. An actor is a linked credit |
| factions | Groups | Guild | Preserve the wire key. A rank belongs on membership |
| places | Places | Glass Vale | Real filming locations use a different predicate |
| events | Events | A named crossing | Separate occurrence from recurring event and reveal |
| objects | Objects | Amber figurine | Depicting a dragon never makes it a dragon |
| species | Species | Dragon | A specific World’s lore is distinct from a global type label |
| concepts | Concepts | Binding spell | Unknown terms remain unresolved |

**Registry proposal.** Each version carries stable code, parent, primary group, permitted traits and predicates, localized display forms, aliases, lifecycle and successor mapping. Reject cycles, incompatible parents and accidental code reuse. Keep the primary group singular for navigation. An additional capability can qualify a sentient craft as a crew target without creating a second hull identity. Capabilities require evidence. A slash or plural in a name never assigns capabilities.

**Worked classifications.** Classify Dawn under Objects → Vehicle → Watercraft → Sailboat. Canterbury belongs under Objects → Vehicle → Spacecraft with ice hauling as a purpose. An offering vessel belongs under Objects → Container. “Vessel” alone can remain unresolved. A concept for a ship design, a class of ships and an individual ship are different. Match languages and aliases for suggestions only.

**Compatibility.** Map v1 character, place and object directly to known groups, organization to factions with a narrower type, ship to a broad object candidate pending evidence. Retain original semantics privately. Never infer persisted crew eligibility from the word ship alone. Preserve old payloads. Negotiate the new registry version before emitting new codes. Older clients can read a safe parent with preserved detail and must decline a lossy write. Reclassification keeps the ID and requires a preview of invalidated relationships.

### F2 · Resolve identities in context

Keep guide membership, work, part, version, edition, account owner and presentation context separate. Issue an immutable local ID as soon as an editor creates an entry. Authority IDs include namespace, entity type and applicable scope. Never transmit local identifiers. A public identity is an external mapping to a reviewed record. A work-scoped role placeholder can have bookmarks before an external authority exists.

| Match | Result |
|---|---|
| Approved redirect or existing mapping, valid scope and compatible type | Reuse it. A contradictory trusted ID stops automatic resolution |
| Exact compatible scoped authority or reviewed same-work credit | Reuse when unambiguous. Record the evidence. Never zip actors and roles by position |
| Similar name, alias, image resemblance or model guess | Present candidates with work, version and source. Leave unresolved or explicitly create separate |
| Another portrayal, mantle holder, counterpart or crossover | Link the precise relationship. Only a reviewed visitor preserves origin identity across contexts |
| Authority arrives later | Attach to the existing identity. If it collides, recheck both records under one transaction, preview merge or split, retain redirects and history |

A duplicate merge remaps references, rechecks uniqueness and preserves independent citations, pictures, placements and local locks. A split replays unambiguous links and queues uncertain ones. Keep links to the old ID resolvable and private notes with their owners. Replay of one approved operation is idempotent. Two editors resolving the same placeholder concurrently must see a stale comparison or reuse the same winner. A private correction never rewrites a shared identity.

### F3 · Connect facts to evidence and visibility

Use the WP10 assertion and WP13 vocabulary. Each predicate declares permitted endpoints, direction, inverse phrase, symmetry, cardinality, admissible qualifiers and conflict behavior. A displayed inverse is computed from the same record. Traversal in reverse uses the inverse wording. Shared title credits give a path through the work only.

| Subject | Stored predicate | Object | Reverse label | Minimum condition in the study |
|---|---|---|---|---|
| Iria | protects | Ember | Protected by | Reviewed introduction |
| Iria | watches_over | Glass Vale | Watched over by | Reviewed introduction |
| Ember | lives_in | Glass Vale | Home to | Reviewed introduction |
| Ember | member_of_species | Dragon | Known individual | Reviewed field guide |
| Amber figurine | depicts | Ember | Depicted in | Reviewed identification in chapter 6. An image alone cannot identify the individual |

**One example.** A depiction claim has a local assertion ID, endpoints, scope (Ember’s Oath, illustrated account), qualifiers, source reference and revision, earliest safe moment, attribution, method, editor state and audience. The chapter 6 moment has an edition-specific placement. A new translation needs separate locator validation. A later citation adds evidence to this same assertion. A paraphrase of one source remains one authority. Do not infer that Iria owns the figurine because the map connects them.

**Equality and conflicts.** Normalize redirects, predicate direction, typed value, material role, continuity, work and valid period. Compare language for localized text. Keep spoiler gates per authorized expression and placement. A second citation cannot relax them. Recasting, conflicting testimony and changed roles need separate treatment. Preserve source revisions, acceptance history and superseded values. Unreviewed drafts, revoked grants and unverified locators cannot supply a reveal. Reopen a dismissal only on relevant evidence change or explicit reset.

**Visibility order.** Resolve profile, authorized works, account and grants → visible entries and facts at the permitted story boundary → eligible images → inverse links, search, counts, path and answer. A viewer who can see both endpoints may still be unable to see the edge. Unknown progress shows approved introductions only. A reviewer’s full view cannot populate a reader cache. Key caches by audience, context, grant and content revisions, spoiler state and edition boundary. Invalidate on rewind, account switch, revocation and changes to an image or its focal crop.

**Path rule.** Search only the filtered subgraph. Use breadth-first traversal for unweighted supported paths, stable ordering on ties and a visited set. Bound fan-out, visited nodes and depth. If truncated, state that no path was found within the limit. Never expose a hidden shortcut or infer ancestry from layout. The MVP study uses direct links and shortest paths with a step list. WP3 still owns pan, zoom, Fit, relationship filters, family layout, deep links, orientation and real phone verification.

### F4 · A shared visual language

- **Stable identity.** Use the same eligible focal image, crop and name for a given entry in a given context. Pair every image with an explicit name and type. Use portrait crops for individuals, landscapes for locations, centered objects for artifacts, and an emblem or neutral symbol for groups, species and concepts. Never imply that a species has one definitive face. Show real people, actors, characters and adaptations as distinct labeled choices.
- **Selection order.** Apply access, spoiler, content and rights filters before preference. Respect hidden images and manual choices within scope. Prefer verified depictions for the selected version. Permit a labeled illustration in its approved context. A performer headshot belongs to a credit unless explicitly selected. Show alternatives for ambiguous portrayals. A narrator is never a character portrait by default. Removing a preference restores automatic selection.
- **Backdrop.** Use an authorized manual World choice, dedicated World art, relevant linked place, labeled owned cover, then neutral wash. Require a visible relationship for a contextual place. Keep the World’s name and hero stable across tabs. Never imply geographic location merely from co-occurrence.
- **Delivery.** Shared rendition helpers must select bounded thumbnail, preview and hero variants by displayed geometry and density. Use a single accessible link per entry with logical focus order, concise inverse labels, readable list alternatives and no hover-only actions. Resolve availability on the server before sending any image ID, alternative text or URL. No bundled hidden spoilers in production. No images, URLs, local IDs or generation metadata in contributor JSON. Recheck rights at delivery.
- **Study boundary.** [Glass Vale](../design/mockups/world-foundations.html) uses a local sheet of four original generated illustrations and synthetic citations. All artwork and story states are present in the offline file. The show/hide controls test comprehension and layout only. This packaging cannot enforce isolation or production rendition requirements. It grants no product permission to generate artwork.

## What can ship when

| Order | Can implement and verify before M8B in isolation | Requires World Builder or later integration |
|---|---|---|
| F1 | Versioned vocabulary fixture, compatibility adapters, allowed group and capability checks. Test shared example payloads with no registry service | WP7/13 finalize ownership and localization, WP14 negotiates the actual schema |
| F2 | Pure matcher over synthetic snapshots, decision explanations, redirect validation, reversible merge and split rehearsal | WP1/7/13 durable IDs and revisions, migrations, transactional uniqueness, cross-server mappings and permissions |
| F3 | Typed predicate validation, claim equality, source independence and visibility evaluator, inverse projection, bounded path finder and tests using simulated progress | WP3/5/8/10 real bookmark and playback integration, live claims, cache isolation, durable history and safe answers |
| F4 | Pure artwork ranking and fallback tests with fake asset descriptors, responsive studies and keyboard review | WP2/3/11 governed images, Dashboard components, crop variants, live asset permissions, actual phone and assistive technology checks |
| Integration | Replay the existing M8A fake-provider harness against a versioned candidate contract, retain v1 behavior and verify rejection without a fallback | M8B starts with one authorized private work and reversible save. Scheduling, public exchange and model qualification are separate gates |

## Implementation and limits

The isolated [enrichment components](../../src/MediaEngine.Application/Enrichment/WorldDrafts) exercise the four decisions about data and images plus D5 focused paths. The existing browser study still runs standalone. No applications register these types or expose them as live endpoints.

| Area | Executable now | Deliberately deferred |
|---|---|---|
| [Vocabulary](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldVocabulary.cs) | Candidate v2 classification envelope, English and French sample labels, controlled types, parent and replacement validation, v1 input mapping | Published vocabulary, translations beyond the sample, private terms, final provider schema negotiation |
| [Identity](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldIdentities.cs) | Single-account snapshot, typed authority and verified role matching, alias candidates, late IDs, revision-checked redirects and splits | Durable compare-and-swap, multiple accounts, approved counterpart and visitor bridges, remapping user edits made after a merge |
| [Relationships](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldConnections.cs) | Typed sample predicates, role aliases, period qualifiers, independently checked evidence and placement, reverse labels, family subset, bounded paths | Real grants, language-specific claims, synchronized reader progress and live Companion answers |
| [Artwork](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldArtwork.cs) | Selection and width limits over synthetic descriptors with permission, edition, reveal, portrayal, preference and relationship checks | Real image lookup, cropping, asset delivery, authorization, cache invalidation and Dashboard rendering |

The trusted caller supplies authorized entry IDs and eligible context, approved source roots, visibility boundaries and artwork metadata. Recreate the projection when any input changes. A position is comparable only inside one edition. The simulation does not infer a position. Redirects are applied at read time so original references survive splitting. A proposed merge still needs transaction-time conflict review.

[Automatic filling](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftAutomation.cs) now requires two distinct trusted upstream authority roots. Existing inputs default to ineligible. An adapter must separately mark an approved nonsensitive structured field. Provider text cannot select these flags. The fake-provider replay treats a v1 ship as unresolved until a separate type decision makes it a valid crew target. A v2 envelope is an internal fixture only.

Run [foundation tests](../../tests/MediaEngine.Api.Tests/WorldFoundationTests.cs), [policy tests](../../tests/MediaEngine.Api.Tests/WorldFoundationPolicyTests.cs) and [M8A simulations](../../tests/MediaEngine.Api.Tests/WorldDraftProviderTests.cs) after building with `dotnet test tests/MediaEngine.Api.Tests --no-build -m:1 --filter "FullyQualifiedName~WorldFoundation|FullyQualifiedName~WorldDraft"`. No live inference is needed.

## Verification gates

1. Round trip all seven groups, two language labels, unsupported versions and a deprecated code. Reject parent cycles, invalid role endpoints, ambiguous vessel, silent conversion and duplicate IDs. Test a World with no vehicles.
2. Prove same-work reading reuse, adaptation separation, different mantle holders, visitor versus counterpart, same actor in two roles, changed casting, two owners and unrelated namesakes. Rehearse concurrent creation, failed merge, restart, late ID and split with no lost references.
3. Assert one relationship and two readable directions, no duplicate charge or evidence weight, no inferred transitivity. Test a hidden direct edge alongside a longer permitted route, cycles, ties, truncation, withdrawn rights, a disputed date and an uncertain placement.
4. Verify a missing portrait, manually selected and hidden images, book-only mode, spoiler-sensitive cover, expired rights and no alternative. Inspect requests, accessible names, caches and response bytes on real integration. An unauthorized asset must be absent even if CSS would hide it.
5. Exercise Explore → entry → map → intermediate entry → Back, selected context, no family facts, keyboard, narrow widths, long names, reduced motion and missing images. Repeat with a reader and editor. Compare the same allowed facts in Companion after WP5 integration.
6. Keep existing Library AI switches, defaults, payer boundaries, public contributions and Tuvima+ downloads independent. No automatic call, publication or subscription from any foundation test.

## Completion summary

One identity leads to one recognizable entry in its context. One sourced fact powers both ends of a link. Only permitted facts and pictures shape a reader’s page. F1–F4 now run against synthetic snapshots. The live product remains unchanged. Connect one real private title only after World Builder can safely save and undo it.
