# Wikidata identity reliability and fresh ingestion

12–13 December 2026 · Tuvima Library · [Previous full test](2026-12-12-ingestion-completion.md)

## What changed for a library owner

**All 74 files reached Ready and matched the first live scan's Wikidata results, file by file.** The final build passed all 27 catalogue checks and the new full identity comparison. *The Sea of Monsters* retained its own identity in all three live scans and in the offline replay. The five novels stayed together on one shelf at positions 1, 2, 3, 5 and 7. The ebook and audiobook of *Neuromancer* both linked to Q662029 on the final scan.

The first and final scans agreed on 49 files with a resolved ID and 25 without one. This includes show, album and series identities. Only 28 files had a direct work QID. Shared IDs do not imply that every episode or song has its own Wikidata page. The run still allows local media and unmatched items to be available.

The test ran against new isolated databases. Each inventory had the same 92 relative paths and SHA-256 values across 74 catalogue files, four sidecars and 14 private View files. The 14 View files were counted separately. The runner found no input changes and removed its temporary credential folders after each run. No existing library data, credentials or configuration were changed.

## Fresh live measurements

| Run | Ready | Last Ready | Background work finished | Files with an ID | Matching identity results vs first |
|---|---:|---:|---:|---:|---:|
| First · `20261212-224107-wd-live` | 74/74 | 14 min 13 s | 21 min 40 s | 49 | Reference |
| Repeat · `20261212-234823-wd-confirm` | 74/74 | 12 min 45 s | 23 min 02 s | 48 | 73/74 |
| Final · `20261213-001137-wd-stable` | 74/74 | 12 min 24 s | 21 min 21 s | 49 | 74/74 |

All live runs exited 0 and passed the original 27 checks. The repeat exposed an ordering bug and preceded the final code change. The first and last runs used different builds. These are measurements under changing provider and machine load. They do not establish a performance gain or guarantee every future match.

### Final results by media type

| Media | Ready | Median seconds | P95 seconds | Last seconds | Linked | Artwork | People | Text tracks |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8/8 | 77.6 | 95.6 | 95.6 | 5 | 7 | 7 | 0 |
| Books | 19/19 | 73.6 | 311.6 | 311.6 | 10 | 18 | 17 | 0 |
| Comics | 9/9 | 551.6 | 743.6 | 743.6 | 6 | 9 | 8 | 0 |
| Movies | 8/8 | 83.6 | 83.6 | 83.6 | 7 | 7 | 7 | 1 |
| Music | 14/14 | 125.6 | 163.6 | 163.6 | 11 | 13 | 12 | 11 |
| TV | 11/11 | 159.6 | 165.6 | 165.6 | 10 | 10 | 10 | 0 |
| Videos including YouTube | 5/5 | 7.6 | 7.6 | 7.6 | 0 | 1 | 0 | 0 |
| **All** | **74/74** | **119.6** | **551.6** | **743.6** | **49** | **65** | **61** | **12** |

The final run made 6,406 recorded HTTP sends, including 2,923 to Wikidata. No files were held, no pending reviews remained and no operations were outstanding. The generated videos have no frames. The runner disabled preview generation for those fixtures.

**Where results varied.** The detailed comparison between the first and final runs detected 156 field differences. Fifteen files had different artwork hashes, including shared album covers, two movie backgrounds and three TV images. Four files had different people lists. A track used a different apostrophe and one album label lost a remaster suffix. File-level artwork, people and text-track coverage stayed the same. See `.tmp/provider-build/wd-live-comparison.md` and `.tmp/provider-build/wd-stable-pair.log` for the separate field and identity comparisons.

## Why matching two formats could depend on arrival order

The second live run finalized the *Neuromancer* audiobook at 23:53:28, one second before the book's confirmed match was saved. Both had been processed together. The book's ID was unavailable at the audiobook's last check. This was the only file with a changed ID in that live comparison.

[BridgeBatchFinisher](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeBatchFinisher.cs) now saves confirmed results before finalizing unmatched books or audiobooks that can use the other owned format. The existing repository check still tests ownership, title and creator, and the finalizer still respects rejected links. It never copies an uncommitted candidate. This addresses variants in the same batch. It does not backfill previously settled jobs.

[Both arrival orders](../../tests/MediaEngine.Providers.Tests/WikidataBridgeWorkerPinTests.cs) were exercised with generated records. One failed on the previous code and both passed after the fix. In the final scan the ebook's ID was saved at 00:16:25 and the audiobook inherited it at 00:16:50.

## Why the novel lost its identity

The old live scan connected *The Sea of Monsters* to Wikidata. When the same catalogue was ingested from recorded responses, the book kept its cover and second place on the shelf but lost the link to Q901384. The recording still contained its book type, Q7725634. The failure was in how Tuvima checked that evidence.

The previous replay (`20261212-220439-provider-verified`, 22:07:54) logged a 404 while fetching labels and then a failed P31 type check. The client had requested English and multilingual labels for Q1140036 and Q501514 together. These are references on the series statement. The recorder had the full entities but lacked that specific labels response. The old validation path discarded the book's statements when the extra lookup failed. It interpreted missing evidence as an incompatible type.

## Changes and regression tests

- [BridgeEvidenceReader](../../src/MediaEngine.Providers/Adapters/Internals/BridgeEvidenceReader.cs) reads the underlying claims through the existing Wikidata batcher and cache. Type checks use IDs and ordering uses the statements themselves. Names are requested only for authors, composers, performers and series. When a mixed label request returns 404, the reader can check smaller independent groups.
- [Bridge resolution](../../src/MediaEngine.Providers/Adapters/Internals/ReconciliationAdapter.BridgeResolution.cs) keeps the outcome of each item in a batch separate. Temporary errors and throttles retain their retry information. Cancellation still stops the operation. Conflicting media types and named authors remain grounds for rejection. [Provider tests](../../tests/MediaEngine.Providers.Tests/ReconciliationAdapterBookIdentityTests.cs) exercise these boundaries and adjacent-work qualifiers.
- [Offline replay](../../src/MediaEngine.Api/DevSupport/ProviderAnswerStore.cs) can return requested labels from unrestricted entities recorded with compatible options. It does not infer new claims, supply unrecorded IDs or substitute an answer for different fallback settings. [Recording tests](../../tests/MediaEngine.Api.Tests/ProviderAnswerStoreTests.cs) exercise those limits. The exact pair of IDs that previously failed returned HTTP 200 and both English labels from the **original** recording, with no claims or network calls.

The fix applies to incoming media. It requires no data repair, migration, provider limit change or title-specific rule.

## What the offline replay proved

`20261212-230300-wd-replay-fresh` read only the first live recording. It made zero external HTTP sends. All book, audiobook, film, TV and video IDs matched the live baseline. The original five-book regression passed, including Q901384 at position 2. The replay reproduced the stored artwork hashes on all 74 files.

**Incomplete replay** — exit 2 after 45 minutes 13 seconds. It reached 73/74 Ready, passed 26/27 fixture checks and failed the additional catalogue-wide identity comparison. There were 511 unanswered HTTP attempts for 351 distinct requests, including 90 Wikidata entity batches. The recorder refuses to invent entities when it cannot reconstruct an entire response.

- *Akira Vol 1* retained its Comic Vine grouping but lost the series-level link to Q91486. The recording contains that entity. Some lookups for types of other candidates in this search were grouped with entities without recorded full responses. The evidence does not identify a single definitive cause for this difference.
- *Cleanin' Out My Closet* reached Ready without the album ID after exhausting the available matches. *Square Dance* remained queued. The replay had an HTTP 503 for the latter and lacked alternative MusicBrainz and Apple queries. These files accounted for the other two changed Wikidata results. The album still grouped all six tracks in order.
- The replay had 46 linked files, 65 with artwork, 61 with people and 10 with text tracks. The built-in comparison found 113 differences across all fields. The detailed comparison is in `.tmp/provider-build/wd-comparison.md`. Partial replay cannot establish identical provider coverage.

## Reproduction

Run from the repository root after building the Debug Engine. Each invocation below creates its own empty data store, generates the sample set and leaves the source library alone. The two live runs require configured providers. Use distinct labels for future measurements.

```powershell
./tools/Run-IngestionBaseline.ps1 -Generate -Label wd-live -NoBuild -BudgetMinutes 45 -PollSeconds 5
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/wd-live.json -IssueCredits -EpisodeYear
./tools/Run-IngestionBaseline.ps1 -Generate -Label wd-replay-fresh -ReplayFrom wd-live -NoBuild -BudgetMinutes 45 -PollSeconds 5
./tools/Run-IngestionBaseline.ps1 -Generate -Label wd-stable -NoBuild -BudgetMinutes 45 -PollSeconds 5
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/wd-stable.json -CompareWikidataWith .tmp/ingestion-baseline/wd-live.json -IssueCredits -EpisodeYear
```

[The comparison switch](../../tools/Test-IngestionCatalogue.ps1) checks each relative path, media type, job, catalogue and work QID including empty IDs. It reports missing and extra files and rejects duplicate paths. It caught the earlier replay's changes and detects the three new differences above. The runner's exit status and the fixture checks remain separate.

## Build and tests

- The final solution build completed with zero warnings and zero errors. All 1,686 offline provider cases run on the updated build passed, with 30 skips. Earlier focused checks passed for 89 provider cases and 28 replay and isolation cases.
- One factory configuration run on the updated code passed 30,282 tests with 81 skips. Documentation path discovery in the ignored copy and a timed Dashboard notification failed. The actual repository passed all six documentation checks. A sequential repeat passed both affected projects and had three file-move undo failures, with 30,281 passes and 81 skips. A separate run of the 63 file-move tests failed once and passed all 63 with temporary files on the workspace drive. No unrelated file-move or UI code was changed. The counts overlap.
- With the alternate scratch location and no running Engine, all 14 projects together passed 30,268 tests, skipped 81 and failed 16 artwork and text-track tests. All 143 tests in the affected classes passed on the same binaries in the normal temporary directory (20 API, 52 Application, 71 Providers). See `wd-recheck-*.log`. The specific reason for the temporary-directory sensitivity is unconfirmed. No single solution-wide invocation passed every non-skipped test.
- Logs are in `.tmp/provider-build/` under `wd-final-solution.log`, `wd-sibling-before.log`, `wd-sibling-after.log`, `wd-regression.log`, `wd-realpaths.log`, `wd-clean.log`, `wd-file-scratch.log` and `wd-acceptance.log`. Each timestamped folder in `.tmp/ingestion-baseline/` retains an `ingestion-report.md` and `baseline-record.json`. Provider recordings stay local.
