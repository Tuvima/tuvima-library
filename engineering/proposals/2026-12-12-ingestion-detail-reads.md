# Keeping album, series and collection details current

**Proposed ingestion follow-up · 12 December 2026**

Owner for storage and write paths is the metadata workstream. The detail workstream owns requests, shared previews and rendering. This is a design handoff. No runtime changes, migration, rematching or backfill are authorized by this document.

Implementation evidence is in the [batching and recovery report](../reports/2026-12-12-ingestion-batching.md). It distinguishes the checks completed on fresh data from remaining lifecycle and performance checks.

## Product walkthrough

People should be able to open an album or collection without waiting for Library to work out the same relationships again. Pages should still reflect the latest corrections, the order someone chose and the titles their profile is allowed to see. Setup, source access, playback, progress and the existing Ready criteria stay the same. There is no new settings page or maintenance step.

| Change | What someone can verify | Technical owner |
|---|---|---|
| 1. Add music in stages | Add one track today and the rest of two discs tomorrow. One verified release opens in disc and track order. A compilation stays together. A separate pressing with the same title stays distinct. | A, E |
| 2. Follow an artist | Open an album and see other releases by its credited artist. A guest appearance and a different person with the same name do not add albums. A restricted profile cannot infer a credit from a hidden track, even when another track is visible. | B, D, E |
| 3. Open a series or collection | Books keep their published positions, including gaps. A manually ordered collection keeps its own order. A rule-based collection updates when an item starts meeting its rule. | C, D, E |
| 4. Correct an item | Change a title, cover, artist or series. The next open reflects the correction. Moving the last track to another release removes its former card. A late provider answer cannot undo a manual choice. | A–E |
| 5. Reopen after interruption | After a restart the same visible files, credits, order and artwork appear. If a shortcut is unavailable, the existing authorized read still works. No recovery scan of an existing library is required. | D, E, F |

The [detail measurements](../reports/2026-12-12-detail-performance.md#where-the-shelf-time-goes) found a 0.07 ms indexed text lookup for six candidate IDs, 40.1 ms resolving artist credits and 22.0 ms constructing five cards in an 8,000-work fixture. These are separate warm medians. Text matches alone cannot prove identity or access. Scoped album reads and deferred More by rendering already exist. This proposal covers how to supply them with current evidence.

## Technical work packages

### A. Album membership · changes 1 and 4 · metadata WP9

Use the existing [schema](../../src/MediaEngine.Storage/Schema/schema.snapshot.sql) and preserve the difference between a release, a track and a physical file. The storage reader should accept an owned root ID and return **one candidate per track and supporting asset** with release identity, physical root work ID, track work ID, edition ID, asset ID, library ID, disc, track, ordinal and decimal sort key. Use typed internal IDs. Keep routes on existing work IDs.

- Read the physical relationship from `works.parent_work_id`, falling back to the track work itself for a standalone track. Follow `work_owned_assets` to files, including covered works. Reuse `idx_works_parent_work_id` and the applicable partial `ux_works_child_parent_ordinal_sort`. Use a stable work ID to break ties. Preserve original disc and track values.
- An album in the UI can span physical roots. [ReadAlbumMembers](../../src/MediaEngine.Storage/ReadServices/CollectionBrowseReadRepository.cs) currently gathers matching album names and artist keys. [Display grouping](../../src/MediaEngine.Application/Display/DisplayComposerService.cs) also has a fallback for standalone files. Treat those as candidate discovery. Never write a permanent merge from names, a shared artist, a release-group ID or a common universe alone.
- Retain existing authoritative manual placement. A verified release-level ID may join split roots when edition evidence agrees. Reject conflicting release IDs. Keep ambiguous roots separate in persistent storage. Preserve compilation identity despite differing track artists. A later verified ID can update grouping without rewriting source files, changing track IDs or repurposing a collection ID.
- First measure bounded root and exact-release reads. If multi-root membership has no stable indexed representation, separately propose a release-to-root mapping with evidence and reverse lookup by root. No new ID scheme or mapping table is assumed here.

### B. Primary artist evidence · changes 2 and 4 · metadata WP10 and WP12

For a local person ID return **candidate release ID, root work ID, track work ID, supporting asset ID, credited person ID, credit key and billing order**. Preserve multiple proofs until authorization. A root ID by itself is insufficient. The reverse lookup by asset must be possible for removal and reclassification.

Use [PersonCreditSql](../../src/MediaEngine.Storage/PersonCreditSql.cs) and `primary_person_media_credits` as the authority for primary credits, including current claims, overrides, pseudonyms and unambiguous person resolution. Use the canonical array indexes on `(key, value_qid, entity_id)` and `(key, value, entity_id)` for candidate selection. Reuse the [scoped credit query](../../src/MediaEngine.Storage/Details/DetailCollectionReadRepository.cs) for verification. The canonical view is computed. The existing `person_media_links` indexes support discovery but include supplementary links. Neither a name hit nor a generic relationship may grant a primary credit.

Retain the current primary `artist` rule for More by. Album artist tags can inform grouping. Guest, performer-only, composer and supplementary relationships do not promote a release. Where a source cannot disambiguate a guest from a primary artist, retain the original credit and require affirmative evidence before promoting it. Person merges must redirect old and new evidence together. A name or QID edit can affect other previously unique names and must invalidate those candidates too.

If the measured canonical computation remains expensive, separately propose a derived per-asset credit relation with indexes beginning with `(person_id, credit_key)` and `(asset_id, credit_key)`. Include track and root identity in the result and preserve distinct eligible proofs. Require parity with canonical reads before enabling it. A cached album-to-person pair cannot meet the visibility requirement.

### C. Ordered membership · changes 3 and 4 · metadata WP12 and WP13

| Question | Existing source and index | Returned facts |
|---|---|---|
| Which owned titles belong to this immediate shelf? | `works.collection_id`, `idx_works_collection_ordinal_sort` | Shelf ID, member work ID, original ordinal, ordinal sort, stable tie-break ID and file evidence |
| Which published positions exist? | `series_manifest_items` indexed by collection, series QID and linked work | Source container and member identity, membership scope, source ordinal, sort order, optional linked work ID. Missing entries never count as owned. |
| Which titles were explicitly stored? | `collection_items`, `idx_collection_items_collection_sort` and `idx_collection_items_work` | Collection ID, item ID, original work ID, sort order and membership origin. Preserve explicit order, then item ID for ties. |

Keep [collection assignment](../../src/MediaEngine.Storage/CollectionRepository.cs) and [book evidence](../../src/MediaEngine.Storage/BookManifestEvidence.cs) authoritative. Preserve independent local shelves without a Wikidata ID. Use manifest links only with verified series evidence, preserve supplementary scopes and never fill gaps by renumbering. Structural shelves, curated collections and universe relationships remain separate.

For materialized collections, follow [the existing collection policy](../../src/MediaEngine.Application/ReadServices/CollectionCatalogReadService.cs). Check ownership and visibility, fold eligible variants to roots and keep the first eligible occurrence before applying presentation policy. Page through candidates until the authorized page is full or exhausted. Dynamic rules and date-sensitive arrangements remain request-side evaluations. A stored list of previous results cannot substitute for rule evaluation.

### D. Card fields and access · changes 2–5 · detail and metadata boundary

The storage reader takes bounded sets of member IDs. It returns typed identity, root and member IDs, source asset and library IDs, effective title, canonical year, selected managed artwork reference with owner and role, and the fields required by the existing access policy. Use `canonical_values(entity_id, key)`, work display overrides, existing date resolution, preferred `entity_artwork_links` and `artwork_assets` with existing managed fallbacks. Preserve artwork attribution. Resolve presentation URLs and image sizes on the detail side. Never persist a profile’s final card, progress, signed URL or precomputed visible count as shared metadata.

The detail side authorizes the requested container, source album, proving asset and candidate member **on every read**. Intersect the proof set with the current authorized asset set before folding to roots, excluding the current release, counting or selecting a cover. Apply Ready, ownership, library, Vault, profile and audience rules. A permitted track cannot make its hidden sibling’s credit, artwork or title available. An unauthorized source yields no shelf. Empty authorized results reveal no hidden counts, positions or placeholders.

### E. Write lifecycle · changes 1–5 · metadata WP9–13

| Write | Required maintenance |
|---|---|
| File registration, disc addition or late identity | Resolve the affected track, both old and new root, release evidence, shelf and artwork candidates. Preserve manual locks and original track ordering. |
| Canonical change, person edit, merge or split | Re-evaluate impacted proofs on both sides, including ambiguous names, the old artist and the new artist. Update card fields derived from changed sources. |
| Shelf move, collection reorder or removal | Update affected membership and old and new positions in the owning write. Preserve curated order when series order changes. |
| Preferred cover replacement or removal | Refresh only affected owners and inherited references. Resolve the next permitted fallback through the shared artwork policy. |
| File deletion, orphaning or loss of ownership | Withdraw that file’s proofs immediately. Retain a release while other eligible proofs remain. Never infer ownership from an external catalogue row. |

Use indexed reads of canonical tables first. They reflect committed writes without a second synchronization mechanism. If a derived relation is introduced, update it in the same SQLite transaction as its evidence or atomically record affected IDs and a revision for durable recomputation. Invalidate both sides of moves. A later revision wins over stale work. Reads must fall back to the scoped canonical query on a missing, stale or incomplete result. Batch by changed IDs with bounded SQL parameters and coalesce repeated updates. No provider calls on page open, no additional Ready dependency and no automatic rewrite of historical records.

### F. Verification and scope · change 5 and regression checks for 1–4

Run against fresh synthetic databases only. Compare the authorized reference and scoped readers after each mutation, a duplicate delivery, an interrupted write and restart. Cover two discs, compilations, two pressings, indistinguishable artist names, a guest-only track, hidden proof with a visible sibling, last-proof removal, reassignment, decimal order, missing entries, reordered manual items, a dynamic rule change and a cover override followed by a late provider response.

Repeat the 8,000-work diagnostic with identical candidate sets. Record cold and warm latency, rows examined, query count and query plans, ingestion duration, writes and database growth. Require exact visible IDs, ordering, counts and art parity. Verify candidate selection and card reads scale with the requested members. Measure stored and dynamic collection paths independently. Set a performance target only after the comparable measurements.

**Additional scope requiring a separate decision** includes persisted cross-root release identity, a materialized primary credit index, a denormalized card store, any schema upgrade or historical population. First demonstrate which cost survives scoped reads. Any proposed schema change must include lifecycle, upgrade, rollback and storage-cost evidence. Historical population and rematching remain outside this handoff.

## Completion summary

The existing database can supply physical album membership, series order, saved collection order and managed card data. The detail side can start with those narrow reads and require visible evidence for artist recommendations. Stable cross-root release grouping and faster primary-credit resolution need targeted measurement. This follow-up records the contract and checks for that work. It changes no library records.
