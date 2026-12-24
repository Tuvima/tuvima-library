# M8B.5–6 · Private World suggestions

**Product review · proposed, no implementation authorized by this document.** [Try eight screens](../design/mockups/world-draft-review.html) · [Simulated-provider verification](world-draft-verification.md) · [Parent plan and Checkpoint A](world-builder-m8b.md#checkpoint-a-implementation) · [World Builder](universe-detail-and-phone-companion.md) · [AI connections](library-ai-connections.md)

## Product walkthrough

Someone who already has a private guide should be able to ask for the missing connection between two entries. Someone starting with one film should be able to propose both entries and their connection at once. **Creating a draft changes nothing in the guide.** Only the person who requested it can review it. A single deliberate acceptance produces the same result as a manual edit.

Try the numbered selector and title switcher above the mockup. They belong to the review, as do the simulated response selector and step button. Library itself would have none of these controls. The prototype resets on reload. It uses made-up evidence, illustrative prices and the existing Glass Vale study art. Open the HTML beside its sibling PNG in a browser.

| Screen | What I do and how I know it worked | Work |
|---|---|---|
| [1 · Settings](../design/mockups/world-draft-review.html#settings-0) | In Settings → Libraries → Books → Lookup, turn on **Allow personal drafts** for my profile in that library. See the effective Library default or choose an override. No scan or AI request starts. | 5.3–4 |
| [2 · Empty World](../design/mockups/world-draft-review.html#empty-2) | On The Shawshank Redemption, choose Edit → Build world. Start manually or request suggestions. If multiple files qualify, pick one using the existing chooser first. Starting a film never creates a franchise. | 5.1–2, 5.10 |
| [3 · Existing World](../design/mockups/world-draft-review.html#existing-0) | In Leviathan Wakes I already know Holden and Canterbury. Ask for missing connections. Existing accepted and locked values remain intact. Resume an unfinished draft here. | 5.2, 5.7–8 |
| [4 · Request preview](../design/mockups/world-draft-review.html#preview-4) | Check the episode, destination, what will leave Library and the cost ceiling. Switch to OpenAI to see a sample paid preview. Expand the content before approving. Back costs nothing. | 5.3–5, 5.9 |
| [5 · Generation](../design/mockups/world-draft-review.html#generation-5) | Leave while checks run, cancel or return to the title. A failure explains whether anything was sent. No provider switch or second request occurs. Try a delayed receipt. | 5.5–6, 5.8–10 |
| [6 · Review](../design/mockups/world-draft-review.html#review-3) | In The Glass Vale inspect Iria → Protects → Ember, the supporting reference and when it can appear. Edit, dismiss, leave for later or resolve a match. An unsubstantiated transformation is excluded. | 6.1–3 |
| [7 · Resolve identity](../design/mockups/world-draft-review.html#identity-0) | Compare “The Canterbury” with Canterbury. Use the existing identity without renaming it, establish a distinct one with evidence, or defer. Matching alone never saves anything. | 5.7, 6.2–4 |
| [8 · Accepted World](../design/mockups/world-draft-review.html#accepted-3) | After **Accept for me**, open Ember to see the inverse, check How we know, then undo from History. Only the accepted citation disappears. | 6.4–6 |

**Try the whole journey.** Select Books, start on screen 3, choose Draft missing details and approve the simulation. Advance through four stages, review and resolve the match. Return later or accept and undo. For an empty guide, start on screen 2 and check that acceptance explains both new entries. On Piano Studies, an eligible track list yields no supported story claims. With no eligible input at all, Library must stop before sending. These are two different outcomes.

### What stays familiar

- Keep the current human server administrator with active profile, metadata permission and authorized owned source. No new household AI entitlement. A different administrator gets a separate private guide. Existing playback, discovery, Collections and manual editing keep working with AI off or unavailable.
- No Features tab. Connections owns endpoints and secrets. AI owns the default, usage, limits and hardware. Use the existing library shell and its save conventions. Add Lookup to eligible libraries that lack it. Keep Vault and Personal Space outside this pilot. Respect any existing read-only Settings surface on phones. The responsive study demonstrates placement, not a new permission. No provider selector for ordinary readers.
- The Lookup control is a proposed personal task preference within a library. Make the audience explicit. Default off even with a Library default set. Changing the route in preview affects only that request and regenerates the quote. Settings changes never start ingestion, auto-fill, backfill or jobs. Later shared policies require separate authorization, funding and review.
- Keep drafts beside the title, outside Needs Review, Collections, search, Companion, exports and shared history. Only accepted visible facts join the existing personal discovery path. No publication, Tuvima+ request, model download, generated art or tool execution.
- Use the existing Library editor chrome, native App controls, localized labels, keyboard focus restoration, reduced motion and phone scrolling. Reuse only visible authorized thumbnails at their drawn size. An unconfirmed match gets initials unless its own art is cleared. Never infer a picture from a cast credit, alias or adaptation.

### Checkpoint B implementation for review

In a disposable **Debug** Engine running in Development, opt in with `TUVIMA_WORLD_DRAFT_SIMULATION=1` and an isolated `world-draft.simulated.json` in its test configuration directory. Use only synthetic profiles, assets, statements and funding. The [fixture](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftSimulation.cs) supplies one administrator, one library, a simulated default, six transport doubles, a synthetic allowance and dated, claim-specific grants. Other libraries cannot use that fixture. A normal installation keeps manual editing and reports drafting unavailable. No real connection or credential is read by the drafting service.

1. Open **Settings → Libraries → the library → Lookup** and enable **Allow personal drafts**. Leave the simulated default selected or choose a library override. Neither action requests suggestions.
2. Open **Build world** in the title editor. Select the exact owned file if asked. Choose **Draft missing details**, review the destination, permitted statements and ceiling, and approve one simulation. A temporary override affects only that request. A preview is valid for up to two minutes.
3. Review one proposed connection at a time. Resolve a matching entry explicitly, check the citation and visibility, then **Accept for me**. Unresolved changes can be dismissed, restored or left until later. A draft expires within seven days and can become unavailable sooner if its capability, file, permissions or progress changes. After accepting, use the ordinary guide and its history to follow or undo the link.

The [journey suite](../../tests/MediaEngine.Api.Tests/WorldDraftJourneyTests.cs) exercises the [checkpoint matrix](world-draft-verification.md). The [service](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftService.cs) stores decisions and simulated holds separately from accepted history. Simulated balances and preferences stay on this machine. The [packet](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftPacket.cs) selects among permitted claims, so model responses cannot create new evidence. Arbitrary new facts or distinct names outside the supplied evidence still require the manual editor. Production grants, live connection qualification, real billing and automated runs remain outside this checkpoint.

### Examples and boundaries

| Source | Eligible example if specifically cleared | Hard boundary |
|---|---|---|
| Ferrari · movie | Portrayed Enzo → Member of → Scuderia Ferrari | Actor, historical person and portrayal have distinct identities. A credit cannot establish team membership. |
| Shawshank · movie | Andy → Lives in → Shawshank | A setting reference must support that relationship. Never invent an escape date. |
| The Expanse · book | Holden → Executive officer aboard → Canterbury | Confirm spacecraft and the identity. A generic “ship” is insufficient. |
| The Glass Vale · recording | Iria → Protects → Ember | Individual dragon, species and figurine are distinct. No copied book timing. |
| The Expanse · TV | Naomi → Crew member of → Rocinante | Restrict evidence to the owned episode. No novel or show-wide overwrite. |
| Spider-Man · comic | Peter → Lives in → New York City | Earth-616 and MCU stay distinct. A series identifier cannot prove an issue claim. |
| Story album · track | The crossing → Takes place at → Glass Vale | A supported event entry does not establish a timestamp. |
| Piano Studies · album | No relationship established | Empty success. Never manufacture a fictional World from a track listing. |

These illustrations exercise one vocabulary. A sailboat and a spacecraft can have crew. A container cannot. Unknown types require review. Use the source file as the strict boundary when no trusted continuity ID exists, without inventing a public ID. Even equivalent editions remain separate pending explicit alignment.

## Technical work packages

### Starting point and ownership

Baseline [9f324940b](https://github.com/Tuvima/tuvima-library/commit/9f324940b24eb9f3138ad360253e5cdb0473ac5a). [PrivateWorldService](../../src/MediaEngine.Application/Enrichment/WorldDrafts/PrivateWorldService.cs), [store](../../src/MediaEngine.Storage/PrivateWorldStore.cs) and [panel](../../src/MediaEngine.Web/Components/Editor/PrivateWorldPanel.razor) already support source-specific manual links. [LibraryShell](../../src/MediaEngine.Web/Components/Settings/Libraries/LibraryShell.razor) conditionally hosts Lookup. [M8A](world-drafts-m8a.md) provides rehearsals. [DraftContract](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs) v1 has a narrow role parser. [DraftRun](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftRun.cs) uses in-memory replay guards alongside existing accounting. [DraftReview](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftReview.cs) is copy-on-write. None proves durable end-to-end review.

WP6 owns identity and continuity. WP12 owns field-level permission and evidence. WP13 owns classification and relationships. WP14 owns drafting. WP21–22 own editing and review. Use those interfaces once. If a real source cannot supply its evidence permissions, use a synthetic source in verification and keep the real route unavailable.

### M8B.5 · Generate a private proposal

| ID | Proposed change and exit condition | Proof |
|---|---|---|
| 5.1 | Define a versioned structured response using [vocabulary](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldVocabulary.cs) and [relationship rules](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldConnections.cs). Derive legal pairs, role requirements and inverse labels from the manual rules. Negotiate the draft version separately from the vocabulary version. | V01–03 |
| 5.2 | Build a minimal snapshot from current authorized media. Bind actor, profile, library, work, file, hash, edition, continuity, language, requested gaps, known visible entries, locks and evidence/policy revisions. Empty eligibility means no dispatch. | V02–05 |
| 5.3 | Resolve task opt-in, scoped override or default, payer, adapter, model, current connection generation and tested capability on the server. Never promote chat support to structured generation. Require independent LAN permission. | V04–06 |
| 5.4 | Issue a short-lived single-use preview from the prepared payload and tariff. Show sanitized content, route, model, recipient class, maximum and remaining allowance. Rebuild and compare before dispatch. | V05–07 |
| 5.5 | Inject simulated transports at the final send boundary. Exercise the real preparation, serialization, parsing and accounting paths. Freeze the resolved destination. No generic URL input, automatic retries, tool calls or live transport. | V06–10 |
| 5.6 | Reject a malformed envelope in full. For a valid envelope check every row against actual field-level evidence and requested scope. Unsupported rows never count as ready. Empty is valid. | V08–11 |
| 5.7 | Compare stable identities in scope before names. Rank possible matches, distinguish existing facts from new citations, detect conflicts, and leave ambiguous endpoints unbound. | V02, V11–12 |
| 5.8 | Store the minimum permitted draft fields and decision state locally. Restore eligible work after restart, purge expired material and invalidate on access loss. Never expose unaccepted rows to ordinary readers. | V13–14 |
| 5.9 | Persist preview consumption, attempt identity and reconciliation across restarts. Reserve the ceiling once before simulated hosted delivery. A later cancellation never erases delivered usage. | V07, V13, V15–16 |
| 5.10 | Integrate Settings, title action, preview, progress, cancellation, empty results, failure explanations and resume. At the B5 boundary show a read-only proposal. No accepted write path. | V01, V10, V17 |
| 5.11 | Publish redacted B5 evidence and compare before/after data. Require zero accepted mutations and zero external attempts. | V18 |

### M8B.6 · Review and apply

| ID | Proposed change and exit condition | Proof |
|---|---|---|
| 6.1 | Convert validated rows to proposed manual changes. Show before/after, evidence, scope, provenance, visibility and dependencies. Count actionable changes separately from matches and excluded claims. | V10–12 |
| 6.2 | Offer use existing, keep separate or defer. Require evidence for a distinct name and explicit type. No irreversible merge. Unresolved references block dependent saves only. | V11–12 |
| 6.3 | Support edit, dismiss, resume and undo dismissal. Invalidate automatic verification after editing. Recheck citation and visibility. A user-supplied change uses manual attribution with its proposal lineage. | V12–14 |
| 6.4 | Submit one reviewed connection and any required new endpoints atomically through the existing manual validation and receipt mechanism. Recheck all dependencies under the write guard. No bulk acceptance. | V12–16 |
| 6.5 | Reopen through the existing filtered reader in both directions. Attach permitted provenance to the acceptance. Undo that receipt without removing independent evidence or stable referenced identities. | V14, V16–17 |
| 6.6 | Repeat the AI-off baseline, full simulated matrix and recovery tests. Present a linked report for explicit review before B7. | V18 |

### Proposed contracts and limits

1. **Evidence.** Each reference identifies a source revision, eligible field, supported subject, predicate, target and qualifier, permitted audience, placement, expiry and separate permissions to process on-device, transmit, display and retain. Treat a LAN host as a separate destination. A grant for display or local computation does not authorize transfer. Require approved public metadata or public statements specifically cleared for this use on every route, including built-in. Keep private-text extraction outside this pilot. Send only cleared statements and opaque, request-local handles. Never send raw media, personal annotations, paths, playback progress, credentials in content, hidden identities or unrestricted prompts. The expandable preview must truthfully describe the prepared payload without exposing transport secrets.
2. **Provider response.** Require the exact schema version and work/continuity handles, bounded typed entry proposals, explicit directed connections with typed endpoint references, optional supported roles, evidence IDs and unresolved items. The server supplies durable IDs, authorization, attribution and reveal position. Reject extra fields, duplicate keys, unknown references, out-of-scope handles, tool directives and invalid syntax. A genuine source that does not support a claim leaves that claim unresolved. Model confidence cannot change eligibility. No v1 fallback for unsupported predicates.
3. **First save unit.** A connection can introduce its missing endpoints in one acceptance. Preserve independent citations. An unattached entry remains review-only until the editor has a standalone save and undo contract. Short introductions and exact timeline placements also need independent storage, display, spoiler and undo contracts. Show unavailable controls with reasons, never turn them into crew rows. A valid relationship involving an event is already possible. The first release can build a guide incrementally without claiming full-book extraction.
4. **Limits.** Start with M8A ceilings of 12,288 input and 2,048 output tokens, at most 16 rows per collection, four citations per row, 500 characters per response text field and a 90-second delivery deadline. Enforce tighter manual name and citation limits before save. Respect model context including output reservation, tariff and configured budgets. Require at least the current 8,192-token capability threshold and reject requests exceeding actual model context. Keep the current 24-hour exact capability freshness rule. Keep M8A’s two-minute preview ceiling and propose seven days for a retained draft, shortened by source permissions. No silent chunking or second call. A non-retainable source cannot support a resumable draft.
5. **Persistence.** Separate ephemeral previews, durable attempt/charge records, mutable private drafts, row decisions and immutable accepted receipts. Reuse existing funding and private stores. Add only the missing durable state and receipt provenance via reviewed additive migrations. Keep accepted history in personal backups. Exclude transient requests, generated drafts, raw responses and credentials. Retain accounting under its existing policy. Never restore a dispatchable attempt. Bind evidence validity to each read and save, including after restore. No prompt text or private content in operational logs.
6. **Races.** A preview binds payload digest, owner, scope, revisions, model, connection generation, payer, pricing and allowance. Atomically consume and reserve before dispatch. Persist a unique attempt before the send. If delivery is uncertain, reconcile by receipt without resending or releasing the hold. Deduplicate concurrent and replayed actions across restarts. A fresh explicit request after a terminal outcome requires a new quote. Save uses its own operation ID bound to the full reviewed content. Identical replay returns the receipt. Different content, changed source, price, route, identity or revision requires fresh review. Revalidating or accepting never runs inference.
7. **Spoilers and conflicts.** Filter entries, images, counts, references and paths before returning bytes. Unknown progress permits only independently approved introductions. Rewind suppresses later content on the next read. If two editors conflict, show only still-authorized differences and require a new decision. Preserve user locks. Never restore hidden links via identity resolution. A discarded or expired suggestion cannot undo a prior acceptance.

### Build order and rollback

Start with failing fixtures for 5.1–3, then 5.4 and 5.9 together, then transport and validation, durable drafts and the UI. Prove B5 independently before wiring B6 acceptance. Keep live AI inaccessible throughout. B6 depends on the manual editor and source rights. Before any real rollout close Checkpoint A's physical-phone and full signed-in integration gaps. B7 qualifies one approved model/task at a time. B8 alone considers library-wide automation.

On rollback disable new previews and acceptance, stop unsent attempts, reconcile any dispatched usage and expire drafts. Preserve existing guides, accepted provenance, receipts, budgets and unrelated edits. Do not downgrade a live database. Future implementation must update route and wire inventories, authorization tests, backup classification, schema fixtures, localization, docs and user-facing guidance.

## Completion summary

This proposal joins a single, optional request to the private editor already in Library. The first checkpoint proves a safe draft with no guide changes. The second proves that one reviewed connection behaves exactly like a manual save. The [verification plan](world-draft-verification.md) defines the evidence required for both. No simulation result qualifies a live model.
