# Reading across devices and exploring across media

> **Status:** In progress · **Version:** 1 · **Locked:** 2026-12-30 by the product owner · **Last updated:** 2026-12-30 · **Related docs:** [Product overview](../product/overview.md) · [OPDS](../contracts/opds.md) · [Reading and listening](reading-listening-alignment.md) · [Companion answers](companion-answers-m7.md) · [Local delivery](world-delivery.md)

## 1. Goal

Let someone pick up the right edition on another device, remember where they left off and explore the story without losing notes or learning what happens next. Start by proving that Library can identify the copy and return to the right place. Both are prerequisites for trustworthy Lens links.

## Product walkthrough

Each row is a demonstration for the product owner. The work packets below describe how to build it.

| Change | What someone can do and what to check | Work |
|---|---|---|
| 1. Take a book along | Pair a reader to a local profile. Search for a title on KOReader, download it, read a chapter and continue in Library. Read back a few pages and return to the reader. Both directions land at the intended passage. Downloading alone never marks it read. | WP1–3 |
| 2. Recognize the right copy | Import a translation with several ISBNs. See the right jacket, language, translator, genre and length, plus a short description of the story without sales claims. Open a related film through the shared work. The film keeps its own cast, runtime and progress. | WP4–6 |
| 3. Correct a mistake once | Inspect why two volumes were confused. Preview fixes, omit a title and undo the rest. Reimport preserves a manual correction. Original files never change. | WP5–7 |
| 4. Choose what travels | Send a collection to a Kobo and opt into the next owned volume. A Kindle shows delivery only. Check the last successful sync, then revoke one device. Other devices continue working. | WP1, WP3, WP7 |
| 5. Keep a private Notebook | Find a PDF highlight, comic panel, song timestamp and movie scene by one tag in Library. An imported quote without a location is still readable. Attach it manually and export selected notes without copying the film. No online account is required. | WP8 |
| 6. Read offline | Disconnect with a downloaded comic. Mark a panel and reread an earlier page while another device advances. Reconnect and choose between the two places. Keep the note regardless of the choice. | WP2, WP8–9 |
| 7. Remember a character | Select a name in a book or caption. See the introduction and last verified encounter. Return after a break and dismiss the recap without moving progress. A child partway through the episode sees no future reveals, even if an adult finished it. | WP10 |
| 8. Change format | Preview the recorded narration or corresponding scene. A changed scene can be compared when evidence exists. An uncertain match leaves both places untouched. On a phone, distinguish a live session, yesterday’s reader sync and a manually selected paper chapter. | WP10–11 |
| 9. Follow the next release | Follow an author or series. A delayed audiobook changes date once. Distinguish an announcement from a missing volume and from one available to this profile. Save a wish or request a copy. Nothing buys or downloads an outside title. | WP12 |
| 10. Make reading personal | Hear a difficult word, save its meaning, hear synthetic speech or follow highlighted recorded narration. Check time left, log a paper book as finished and review private activity across media. A temporary chapter lookup never marks it read. | WP11, WP13 |

## 2. Scope

Keep watched folders, immediate reading, existing readers and players, manual corrections, household permissions and free handoff working throughout. Direct reader connections are free. Library owns Notebook. Beacon can follow permitted Lens positions without gaining a Notebook interface. No ID, Social, paid service or hosted encyclopedia is required for local use. Cross-server Notebook sync, external acquisition, hosted analysis and new provider entitlements are outside this plan.

## 3. Decisions made

LENS-01 (DEC-551–577) sets product scope. The sequence within each phase, implementation techniques and proposed test gates below are planning recommendations. No client or provider gains a compatibility claim from this document.

| Phase | Decisions | Exit demonstration |
|---|---|---|
| 1. Device sync and metadata quality | DEC-559–561, 564–567, 577 | Run 1–4 on matched copies. Prove KOReader first and native Kobo next. Qualify later clients individually. |
| 2. Notebook and Lens | DEC-551–558, 562–563 | Run 5–8 with two profiles, offline and with AI disabled. |
| 3. Discovery and reader tools | DEC-568–576 | Run 9–10 on a series with regional editions and a related screen title. |

Start WP1 and WP4 independently. Combine the first successful KOReader round trip with the first measured metadata comparison before expanding device delivery. A provider that fails review can be left off. A delivery-only client cannot satisfy the progress demonstration. Keep unfinished integrations unavailable while proven capabilities proceed.

### Decision coverage

| Decisions | Accountable packets |
|---|---|
| DEC-551 encounters, DEC-552 recaps, DEC-553 comparisons, DEC-554 language tools | WP10, WP11 and WP13 |
| DEC-555 Library-only Notebook, DEC-556 organization, DEC-557 references, DEC-558 export | WP8 with WP7 imports |
| DEC-559 clients and delivery, DEC-560 pairing, DEC-561 conflicting positions | WP1–3 and WP7 |
| DEC-562 Lens sources, DEC-563 offline reading | WP11 and WP9 |
| DEC-564 local evidence, DEC-565 provider quality, DEC-566 repairs, DEC-567 copies | WP4–7 |
| DEC-568 follows, DEC-569 timeline, DEC-570 alerts, DEC-571 wishes | WP12 |
| DEC-572 time estimates, DEC-573 narration, DEC-574 activity, DEC-575 manual progress, DEC-576 vocabulary | WP13 |
| DEC-577 order of delivery | All phase exits |

## 4. UI behaviour

- Extend the existing Devices list with supported actions, profile, last success, pending changes and revocation. Show both device names, locations and times when resolving a conflict. Do not silently choose the furthest point.
- Use the existing editor for source, alternative and lock controls. Library Health explains why a repair is suggested and previews the exact affected titles. A missing description is preferable to an invented synopsis.
- Keep Quick view, Explore this moment and Universe Explorer. Offer only relevant actions at a selection, pause or saved moment. Show sources and distinguish a mention from an appearance. Keep manual context visible until the source changes.
- Preserve private Personal, explicitly Shared and administrator Library bookmarks as separate audiences. A saved reference conveys no access. Check the same flows at phone width and with keyboard navigation.

## 5. Data / model changes

| Existing information | Proposed extension and invariant |
|---|---|
| Work, edition, asset and managed artwork | Track which original and which delivered version a device received. A work identifier can group editions but cannot authorize a jump. Keep previous mappings through file replacement. |
| Profile, paired device and asset progress | Retain the last acknowledged revision, incoming position, source, precision, observed time and retry identity. Keep both candidates until divergence is resolved. A page, chapter, EPUB location and timed offset have different precision. |
| Field claims, locks and review | Keep source, version scope and prior value per changed field. Record the selected repair set and changes needed for undo. Protect later edits from stale undo. |
| Bookmarks, highlights and notes | Link original anchors to optional verified replacements. Preserve unplaced and legacy records. A private annotation and a shared bookmark can occupy the same location. |
| Session and progress | Keep temporary Lens context separate from durable progress, the other adaptation’s progress and history. Recheck access and spoilers at use time. |

## 6. Work packets

Baseline inspected at `b451b4a76`. Paths below identify starting points. Recheck current contracts before changing them. Deliver each packet in independently reviewable changes, with tests beside the affected component.

**First two changes to open.** Start WP1 with a failing client journey using generated fixtures and a capability table for the existing feed. Start WP4 with labeled expectations, an unchanged-build scorecard and replay checks. Keep production behavior unchanged in both baselines. Follow with pairing and local evidence recovery in separate changes so a failure can be traced to one cause.

### Phase 1A — Direct devices

**WP1 · Pair and acquire (complex, start here, changes 1 and 4).** Extend [the catalog contract](../contracts/opds.md), `OpdsEndpoints.cs`, the authorized display projection and `DevicesTab.razor`. Today the feed is a bearer-only, paged, primary-file acquisition list. The existing KOReader parser probe succeeded but stock sign-in did not. Reproduce that failure before choosing a client-compatible pairing adapter. Scope grants per profile and device, separate catalog reads from progress writes and keep general account credentials out of device URLs. Test search, paging, HEAD behavior, actual acquisition links and range requests. Keep existing bearer callers working.

**Exit.** Extend `AuthorizedDisplayProjectionReadServiceTests.Opds.cs` and `tools/Test-OpdsCatalog.py`. Verify a real client can sign in and open an EPUB. Check a child profile, hidden library, Vault and mixed Vault content, service-only caller, revoked grant and second device. Revocation stops new access. It cannot recall an exported file.

**WP2 · Reconcile progress (complex, starts with WP1 fixtures, changes 1 and 6).** Trace both `ProgressEndpoints.cs` and `PlayerEndpoints.cs` through `PlayerService.cs`, `OfflineProgressSyncPolicy.cs` and `ViewerProgressRepository.cs`. Current offline replay can choose a later timestamp on a stale revision. Preserve paired-caller checks, clock clamping and history deduplication. Introduce a common comparison used by both write paths.

1. Match profile, asset version and a comparable locator. Use `ReaderLocation` for same-file EPUB points only. Keep ranges and foreign locations intact. Never map percentages between editions.
2. Ignore acknowledged retries. Apply a single trustworthy change, including moving backwards. When both sides changed independently, retain both and ask in Library. Verify the revision again when saving that choice.
3. For clients without a revision, use the last confirmed exchange if reliable. Preserve ambiguous evidence for review. Test older clients and ordinary online heartbeats before replacing the existing stale-write behavior.

**Exit.** Extend `OfflineProgressSyncTests.cs` with reversed delivery order, clock skew, duplicate writes, reset after completion, intentional rereading, concurrent resolution and a replayed audio or video segment. Neither arrival order nor a retry may erase the other position or duplicate history.

**WP3 · KOReader round trip (complex, WP1–2, change 1).** Add a KOReader progress adapter separate from OPDS. Correlate the reader’s document identity to the delivered file. Translate supported positions in both directions, retaining source precision. Handle unknown files, changed markup and ambiguous matches without silently applying a position. Keep unsupported annotation actions hidden.

**Exit.** On stock KOReader, record client version, format, directions, expected passage and actual result for acquire → read → Library → reread → device. Repeat after disconnect and revocation. Use generated books with repeated text and different editions. Add PDF and comic evidence separately. A parsed catalog or an HTTP success alone cannot pass.

### Phase 1B — Ingestion and quality

**WP4 · Establish the comparison (standard, start alongside WP1, change 2).** Use [the baseline runner](../../tools/Run-IngestionBaseline.ps1), [catalogue assertions](../../tools/Test-IngestionCatalogue.ps1) and [coverage comparison](../../tools/Compare-IngestionCoverage.ps1) for their supported samples. Add a focused, labeled set for edition quality. Include a clean EPUB, missing identifiers, print and digital ISBNs on one page, a translation, omnibus, adjacent volumes, abridged narration, text and scanned PDFs, comic issue and film cut. Include conflicting and unknown examples. Keep expected identities out of production matching.

Run the unchanged build first. Replay the same permitted provider responses before and after each change. Count unrecorded requests separately and refresh fixtures deliberately. Keep permitted live probes separate from ordinary CI. Report aggregate counts by format and provider, reviewed exceptions, Ready time, completion time, request volume and review load. Retain sanitized comparisons, clean isolated runs and never infer correctness from Ready alone.

**WP5 · Recover evidence before enrichment (complex, WP4, changes 2–3).** Extend `EpubProcessor`, `PdfProcessor` and `BookCompanionMetadata` alongside existing embedded and Calibre claims. Bound local extraction to likely text pages for missing ISBNs, original title, imprint, edition and contributors. Validate numbers with existing ISBN helpers. Distinguish print, ebook and related-work references. Leave image-only pages unresolved when no reliable text exists. Reuse available tags, credits and companion records in other lanes.

Keep Stage 1 retail identification, Stage 2 Wikidata bridge, quick hydration and later enrichment. Pass candidates through `WikidataBridge/BookEvidence.cs` and existing reconciliation checks. Preserve locks, rejections, multi-file consistency, review and retry behavior. A missing QID retains retail data. A series link alone proves no appearance in a specific title.

**Exit.** Replay WP4. Require no unexplained identity changes, mistaken volume merges, lost corrections or regressions in other media. Demonstrate verified recovery and safe abstention. Repeat ingestion to check stability.

**WP6 · Compare providers field by field (complex, WP4–5, changes 2–3).** Keep current Apple Books results as a control. Evaluate Hardcover for editions, series and announcements and Google Books for ISBN gaps separately, then together. Inspect Open Library’s existing list-only configuration before expanding it. Assess Kobo and disabled Audnexus only for measured gaps. Check permitted access, cost, credential handling, caching, artwork and reuse rights independently before enabling any source. Use existing provider configuration, claim scoring, bridge and `CoverSelectionStep`. Avoid an extra blocking lookup on every import.

| Score on the same labeled items | What counts as correct |
|---|---|
| Covers | Review edition, language and volume, then clarity at tile and detail sizes, crop and aspect. Count wrong, missing and poor-quality images separately. |
| Genre and length | Compare normalized genres against reviewed labels. Score page counts by edition and durations against the actual recording or cut. Never substitute one format’s length for another. |
| Wikidata | Count correct work and edition links separately, wrong links, unresolved cases and manual interventions. Trace which identifier enabled each accepted match. |
| Synopsis | Review the reader-facing text alongside a movie description. Prefer a concise plot or subject teaser in the correct language. Reject sales rankings, review quotes and purchase prompts. Test a genuine title containing “bestseller” and a blurb containing only praise. Preserve original claims and manual text. |

**Exit.** For each field show correct, wrong, missing and uncertain counts over the same denominator, with before/after examples permitted for review. Enable only demonstrated improvements without unexplained false matches or lost coverage. Simulate timeout, quota exhaustion and missing permission. Keep the working source or send uncertainty to review. Do not silently replace a cover or invent a plot.

**WP7 · Repair and deliver (complex, WP3 and WP5–6, changes 3–4).** Split into three changes.

1. Extend `EditorFieldLocks`, `ItemCanonicalApplyService`, canonical repositories and existing review flows. Show evidence and alternatives, fill gaps by default, preview selected repairs and support explicit replacement with per-item or batch undo. Test concurrent edits and interrupted batches.
2. Create compatible delivery copies from authorized originals. Track derivation and locator mappings across metadata changes and format conversion. Compare original bytes and recheck WP3 with changed device identifiers. Keep existing device positions recoverable when a match fails.
3. Qualify native Kobo next, including collection changes, progress and notes in both directions. Store imports through existing highlight and bookmark services before adding Notebook views. Then test Readest separately, Kindle delivery only and compatible OPDS or email clients. Record client, firmware, format and supported operations. Verify opt-in next-volume delivery respects availability, profile access and duplicate suppression.

**Phase 1 exit.** Present the client matrix and field comparison with unresolved cases visible. Revoke a device during transfer, restore a manual correction, and repeat a round trip after a cover update. Do not release an unsupported combination. Each adapter and new provider must be independently disableable while retaining original assets, existing access rules and saved positions.

### Phase 2 — Personal context

**WP8 · Library Notebook (complex, WP2 and WP7 import model, changes 5–6).** Extend `ReaderHighlightRepository`, `ReaderBookmarkRepository`, existing timed bookmarks and the BookReader and PageReader panels. First index existing profile saves without duplication. Then add text ranges, PDF regions, comic panels, audio/video ranges, music points and Lens references. Retain source and legacy offsets. Merge only proven duplicates. Allow manual placement and locally corrected equivalents under DEC-519. Add notes, colors, tags, personal collections and search by text, title, identified people and topics. Export selected or bulk personal notes, permitted excerpts and references as Markdown, CSV and JSON.

**Exit.** Repeat an import, replace an edition and restore a backup. Keep identical quotes at distinct positions separate. Verify private results, exports and source access with two profiles on an unlinked server. No media clips or automatic shares.

**WP9 · Offline reading (complex, WP2, WP7–8, change 6).** Audit format support in Android `OfflineDownloads.kt`, Apple `OfflineDownloadManager.swift` and existing offline settings. Apple’s download manager explicitly excludes books today. Prove books and comics in a supported client before extending the rules to supported audio and video. Bundle only authorized, spoiler-filtered local context. Queue note and progress changes independently. Keep external reader capabilities separate from Library client downloads.

**Exit.** Test airplane mode, restart, sign-out, profile change, access loss on reconnect and duplicate retries. Check no other profile can read cached notes. Hold rollout until retention and removal behavior is documented per client.

**WP10 · Lens reminders and recap (complex, WP2 and WP8, changes 7–8).** Extend `LocalLens.razor`, `CompanionScreen.razor`, `SpoilerRule` and `CharacterSpoilerService` using the title-specific evidence and local guides already in place. Pass selection or current location from readers, subtitles, saved passages and players. Filter evidence in the Engine before deriving first/latest encounters, counts or linked history. Distinguish a subtitle mention from a speaker or appearance. Compose an on-demand, sourced timeline from permitted events, bookmarks and earlier passages. Offer a dismissible prompt after a break. Use listening history and saved moments where relevant for music.

**Exit.** Run Strict, Balanced and Unrestricted under existing access checks, including child defaults, one-detail reveals and a profile switch. Verify no future information in counts, labels or cached answers. Without precise evidence label general context. Keep AI disabled for the demonstration. No new visual analysis, generated recaps or hosted guide dependency.

**WP11 · Compare and follow positions (complex, WP3 and WP10, changes 8 and 10).** Reuse `ReadingSyncService`, `ReadingSyncTransfer`, `AdaptationAlignmentService` and the [local alignment rules](reading-listening-alignment.md). Show verified passage, recording or cut previews and supported differences side by side. Require positive evidence for an omission. Let Library and existing Beacon Lens select the last confirmed external position with source and age, or a manual chapter, page or episode. Clear stale evidence on source change.

**Exit.** Preview both ways, cancel, then deliberately continue. Test missing mappings, shifted cuts, different narrators and a finished book with an unfinished adaptation. Confirm a manual lookup and a cancelled preview write no progress. Preserve existing AI qualification gates and free handoff.

### Phase 3 — Discovery and personal tools

**WP12 · Following and releases (complex, WP6 and WP10, change 9).** Extend existing series relationships, profile filtering and `LibraryEvents` notifications. Support explicit follows for series, franchises, universes, authors, narrators, artists, actors and directors. Offer dismissible local suggestions. Separate source, region, format and date certainty from availability and progress. Offer supported release, chronological and recommended orders with optional stories and adaptations labeled. Add wishes and existing request actions.

**Exit.** Merge duplicate announcements, surface a changed date and respect immediate followed-content and daily favorite-creator defaults, weekly digest choice, quiet hours, external opt-in and existing managed delivery terms. A restricted addition triggers no availability leak. A wish never starts acquisition.

**WP13 · Reader tools (standard changes delivered separately, WP8–11, change 10).** Extend reader controls, `ReaderStatisticsRepository` and existing playback speed and alignment features. Ship independently testable slices for (a) optional credible chapter and title estimates, (b) labeled synthetic speech and verified narration highlighting, (c) supported definitions, pronunciation and translation for selectable text including transcripts and captions, with word, meaning and source saved in Notebook, and (d) explicit manual progress and completion plus optional private local statistics, calendar, goals and year in review across media.

**Exit.** Withhold estimates on scant data, recompute for playback speed and stop highlighting at the edge of verified narration. Test unavailable language tools, profile opt-out and separate completion of a physical copy. No silent external text processing.

## 7. Local checks

See [reader and Lens qualification](../validation/reader-and-lens.md) for the current evidence, supported paths and outstanding device tests. The plan remains open until the relevant qualification checks pass.

For each phase run its numbered walkthroughs and repeat affected earlier ones. Track build, device and client version, sample edition, expected and observed results, unsupported actions and remaining risk in the [device acceptance record](../validation/device-and-listening.md) or linked packet evidence. Separate automated checks, physical observations and pending tests. Use disposable media and profiles.

For code changes, update relevant contracts, migrations, fixtures and client compatibility notes together. Run affected test projects one at a time and the repository build and CI checks. Test upgrades from existing progress and highlight rows, restart interrupted operations and prove that disabling an integration leaves older clients usable. Update public support claims only after verification.

## 8. Risks and open questions

- **Client compatibility.** Test stock sign-in, locator fidelity, annotations and deletion semantics per device. If a device cannot preserve access rules, withhold that capability. Do not weaken the existing catalog.
- **Quality and rights.** No provider ranking or purchase is preapproved. Keep field decisions reversible. Report inconclusive samples and missing regional coverage instead of inferring a winner.
- **Unspecified details.** Measure the recap invitation interval, supported language coverage and offline storage needs during their packets. Escalate choices affecting privacy, costs or user promises before implementation.
- **Scope drift.** This extends local Lens and existing evidence. Older references to hosted Worlds or a fourth bookmark audience do not apply. Managed Notebook sync remains outside these phases.
