# Health pass final verification (WP30, Gate D)

Run on SHY-DESKTOP by a local Claude session, night of 2026-12-02 to 2026-12-03 (local times). Spec: `engineering/specs/engine-and-dashboard-health-pass.md`. This report does not change the spec's Status.

## Verdict

**Gate D is not passed. The spec should stay "In progress".** Ingestion and restart checks pass. One Local check fails (L4: a manual save is not announced and a second window stays out of date) and several checks were not run.

Fix briefs (what failed or was found):

1. **Saving in the editor tells nothing and nobody (WP3, L4).** Two saves from the editor's Save changes produced no recorded event. The one made after a webhook existed produced no delivery, although a test delivery to the same webhook arrived. Code reading: the editor's save path (`Application/EditSession`) sends no live message at all. Also, no `metadata.updated` event had ever been recorded in this store (445 files ingested, 179 `library.item_added` recorded). Likely cause for the other manual paths: their message carries the Work's id, while the event lookup (`ApplicationEventResourceResolver`) only finds file ids, so the event is dropped without a log line. The likely cause is from reading the code and was not proven by a test.
2. **A second window does not refresh (L4).** The same book open in two windows: after saving in one, the other still showed the old title after more than 50 seconds; a reload showed the new one. The book list in the second window also stayed old after the next save. The item page does not subscribe to live updates, so fixing item 1 alone may not be enough.
3. **New collection, step "Name and show it": the cover preview is huge** (about 437 x 655 pixels at 1280 x 800) and covers the name and artwork controls.
4. **Renaming a collection in its editor leaves the list showing the old name** until the page is reloaded.
5. **A video conversion program stays running when the Engine is killed.** It was still running at least 40 seconds after the Engine stopped, beside the new one. It was gone about 4 minutes later; why it ended was not established.

## Save points tested

| Step | Main save point | What it holds |
|---|---|---|
| Build, whole test suite, ingestion run 1, restart test A | `af0ad774a` | main at the start |
| Rerun of failed tests, restart test B | `6da1f6421` | adds the Windows test fixes, cloud restore, and the stranded-task fix |
| Restart test C, Local checks | `0e78ec1e2` | adds the fix for temporary series groups after a restart |

## Build and tests

- CI-strength build: 0 errors, 0 warnings on all three save points.
- Whole test suite on Windows (`Category!=LiveProvider`) on `af0ad774a`: 12 failures. All six Windows-only failures recorded at L0 now pass.
- The 12 failing tests, rerun alone on `6da1f6421`: all pass. The whole suite was not run again on the newer save points.

| # | Test (af0ad774a) | Message | Alone on af0ad774a |
|---|---|---|---|
| 1 | Api `RestoreImportGateAndFolderTests.ARestore_RepointsTheLibraryFolders_AndKeepsTheFolderIdsAndPauses` | file in use by another process (`DatabaseBackupService.PutDataStoreAside`) | failed |
| 2 | Api `RestoreImportGateAndFolderTests.AFolderThatIsSkipped_KeepsItsOldPath_AndIsCountedAsOffline` | same | failed |
| 3 | Api `LiveTvSourceTests.AnIptvSourceThatCannotWork_IsRefused…` (`/home/me/list.exe`) | expected "must be one of", got "needs its full path" | failed |
| 4 | Application `DocumentedPathsGuardrailTests.EveryAllowlistEntry_IsStillNeeded_AndHasAReason` | stale entry `config/.keys` (this PC has that folder) | failed |
| 5 | Storage `WorkSignalTests.RaisingEverything_WakesAWaiterOfAnyKind` | timed out | passed |
| 6 | Storage `WriteQueueMeasurementTests.AWriteQueuedBehindAnother_RecordsAWait…` | wait 4.767 s, hold 4.821 s | passed |
| 7 | Web `VaultExperienceTests.RecentSearches_AreRemembered_WhileLocked…` | typed text still in the search box markup | passed |
| 8 | Web `SubtitleFindViewTests.ASearchThatTakesLong_SaysStillSearching…` | expected "Searching…", got "Still searching…" | passed |
| 9 | Web `LibraryActivityMatchesMockupTests.ACoverOnTheDashboardsOwnOrigin…` | expected 2, got 1 | passed |
| 10 | Api `ViewThumbnailServiceTests.GetOrCreateAsync_DrawsTheFirstPageOfAPdfOnce…` | thumbnail file in use during cleanup | passed |
| 11 | Api `ServicePluginTests.SwitchingThePluginOff_StopsTheProgram_AndEndsItsKey` | discovery error in `PythonAvailable()` | passed |
| 12 | Api `ServicePluginTests.TheProgram_DoesNotInheritTheEnginesEnvironment` | same | passed |

## Gates A to C (as recorded by earlier waves)

| Gate | What this run saw |
|---|---|
| A (build, tests) | Build clean on all three save points. Whole suite on Windows: 12 failures on the first, all 12 pass alone on the second. Whole suite not rerun on later points; format check and test counts not checked on this PC (CI covers them). |
| B (snapshots, start-up check) | The snapshot and start-up composition tests are part of the Windows suite and were not among the failures. Move reviews are as recorded in the spec's work notes. |
| C (end of wave) | The spec records Gate C ledgers for waves 3 and 4. I found no separate Gate C entry in the spec for waves 1, 2 or 5. The earlier desktop wave 4 report (`baselines/health-pass-wave4-gate-c.md`, on `claude/project-thread-mxncq4`) has two errors: its photo archive "FAIL" was my testing mistake, and "provider variance" was the wrong explanation for the differences that repeat. |
| D (this run) | Not passed: see the verdict. |

## Ingestion run 1 against L0 (live providers, `af0ad774a`)

| Measure | L0 (`09421b98c`) | WP30 run 1 | Change | Result |
|---|---|---|---|---|
| Settled | 75 min 34 s | 73 min 20 s | -3% | PASS (limit +10%) |
| Whole tool run | 4,563 s | 4,422 s | -3% | PASS |
| Engine start-up to listening | about 6 s | about 4 s | faster | PASS |
| First time no identity job waiting | 15 min 46 s | 14 min 46 s | -6% | PASS |
| Typical item, registered to identified (median / 90th) | 12:23 / 14:26 | 11:56 / 12:51 | faster | PASS |
| Peak memory (working set / private) | 1,142 / 957 MB | 1,153 / 1,002 MB | +1% / +5% | recorded |
| Engine log errors / warnings | 17 errors | 0 errors / 208 warnings | | recorded |
| Files accounted for | 445 of 445 | 445 of 445 | | PASS |
| Media folder unchanged | yes | yes | | PASS |

Counts per media type (Assets / Works / with Wikidata ID / with artwork / review pending) are identical: Audiobooks 292/36/22/292/0, Books 26/27/22/26/0, Movies 6/6/6/6/0, Music 82/124/0/82/0, TV 36/42/0/36/0. View items 236 (22 photos, 214 videos). Series records 55 plus 1 Universe on both. Distinct people 409 to 410 (one more film credit, two more music credits). Music review items already closed: 2 to 0.

The comparer lists 409 differences (picture version tags are now ignored). Most are live-provider variance: different MusicBrainz recordings and ISRCs, a different artwork source chosen for some albums, changed award lists on 15 James S. A. Corey books, TV episode stand-in dates, one album renamed ("City of Angels"). The 13 differences that had repeated earlier are below.

### Write queue (WP21a, from the run 1 Engine log)

14 five-minute summaries, 29,109 writes from 65 callers. Longest single wait 269 ms. Waits over one second: 0. Longest hold 213 ms.

| Caller | Writes | Total hold | Longest hold | Average wait | Longest wait |
|---|---:|---:|---:|---:|---:|
| `CanonicalValueRepository.UpsertBatchAsync` | 4,281 | 4.4 s | 170 ms | 0.6 ms | 184 ms |
| `MetadataClaimRepository.InsertBatchAsync` | 1,614 | 3.0 s | 213 ms | 2.0 ms | 269 ms |
| `ApplicationEventProducer.PublishAsync` | 957 | 1.8 s | 94 ms | 4.5 ms | 169 ms |
| `EntityRelationshipRepository.CreateAsync` | 2,674 | 1.1 s | 39 ms | 0.2 ms | 32 ms |
| `IdentityJobRepository.CreateAsync` | 444 | 1.0 s | 134 ms | 9.0 ms | 149 ms |
| `EntityTimelineRepository.InsertEventAsync` | 1,076 | 0.8 s | 62 ms | 3.6 ms | 221 ms |
| `EntityAssetRepository.SetPreferredAsync` | 1,506 | 0.8 s | 125 ms | 1.0 ms | 146 ms |
| `CanonicalValueArrayRepository.SetValuesAsync` | 4,855 | 0.8 s | 46 ms | 0.0 ms | 59 ms |
| `LocalAssetRepository.UpsertAsync` | 236 | 0.7 s | 43 ms | 1.7 ms | 121 ms |
| `ImageCacheRepository.InsertAsync` | 671 | 0.5 s | 74 ms | 0.2 ms | 92 ms |

## The 13 repeating differences: L0 value against WP30 run 1

"Gate C" and "replay" are the two earlier runs on `ed3e3ef`; the replay answered every provider from the L0 recording.

| # | Item and field | L0 | Gate C | Replay | WP30 run 1 | Reading |
|---|---|---|---|---|---|---|
| 1 | Totals: identity jobs Ready (ReadyWithoutUniverse) | 28 (153) | 33 (148) | 33 (147, 1 RetailNoMatch) | 33 (148) | repeats |
| 2 | Series "The Expanse" (Q19610143): member files | 27 | 26 (no The Vital Abyss audiobook) | 25 (also no Gods of Risk audiobook) | 25 (same two missing) | repeats; looks order dependent, see below |
| 3 | `00.1 - Drive.m4b`: `stage3_enriched_at` (also `08 - Tiamat's Wrath.m4b`, and the epubs of Abaddon's Gate, Drive, The Churn, Tiamat's Wrath) | absent | set | set | set | repeats |
| 4 | `00.1 - Drive.m4b`: identity job state (same six items) | ReadyWithoutUniverse | Ready | Ready | Ready | repeats |
| 5 | `02.5 - Gods of Risk.m4b`: identity job state | Ready | ReadyWithoutUniverse | ReadyWithoutUniverse | ReadyWithoutUniverse | repeats |
| 6 | `02.5 - Gods of Risk.m4b`: `narrative_root_label` | The Expanse | absent | absent | absent | repeats |
| 7 | `02.5 - Gods of Risk.m4b`: `narrative_root_qid` | Q19610143 | absent | absent | absent | repeats |
| 8 | Percy Jackson "Lightning Thief" epub: external id `country_of_origin_qid` | Q30::United States | absent | absent | Q30::United States | no longer differs |
| 9 | Same: external id `publisher_qid` | Q7888605::Disney Publishing Worldwide | absent | absent | same as L0 | no longer differs |
| 10 | Same: parent list `country_of_origin` | United States [Q30] | absent | absent | same as L0 | no longer differs |
| 11 | Same: parent list `publisher` | Disney Publishing Worldwide [Q7888605] | absent | absent | same as L0 | no longer differs |
| 12 | Egypt Central, `Backfire.m4a`: asset list `enrichment_providers` | absent | apple_api | apple_api | apple_api | repeats |
| 13 | Same: parent work `external_identifiers` (apple_music_collection_id 431000093, apple_artist_id 65552244, musicbrainz_release_id 78a6ea77-e329-4e8a-9dc3-81a39a73dbb2, release group a691cd89-4653-4e9a-8f9e-dde463f98b72) | Apple keys listed first | MusicBrainz keys first | MusicBrainz keys first | MusicBrainz keys first | repeats; same values, only the order differs |

Pointer for items 2 to 7: in restart test A (same recorded answers as run 1) the two missing Expanse audiobooks came back into the series with their narrative root and a Ready state. So the outcome depends on the order work is done in, not on the provider answers.

## Restart in the middle of a second ingestion (L5)

Method: the second ingestion replayed run 1's recorded provider answers. About 8 minutes in, the Engine was killed abruptly and started again on the same data. Replay answers "not found" to anything run 1 never asked, so item-level differences after a restart include that effect.

| Test | Save point | Open at the kill | Back up | Stranded tasks | Collections (run 1: 56) | Result |
|---|---|---|---|---|---|---|
| A | `af0ad774a` | 117 identity jobs | about 25 s | 1 scrub-preview task left running with no worker (2-hour lease); 1 Wikidata bridge task left interrupted for good | 70 (12 extra empty series) | FAIL |
| B | `6da1f6421` | 134 identity jobs | about 25 s | none | 70 (same 12 extra empty series) | FAIL |
| C | `0e78ec1e2` | 130 identity jobs | about 25 s | none | 59 (3 extra) | PASS, with the caveat below |

Test C in detail:

- On start the Engine put 53 interrupted identity jobs and 52 background tasks back in line. No task stayed running or interrupted without a worker (a few bridge tasks showed "interrupted" for up to about 10 minutes and were then picked up).
- No temporary "CollectionAssignment" groups appeared (none about 45 seconds after the restart, none at the end).
- Collections 59 against 56. Two empty series (Memory's Legion, Tolkien's legendarium) appear in a normal run too. The 3 extra are albums split in two (Chemicals: "Landslide" on its own; Consciousness: "Faceless"; Feeding the Wolves (Deluxe): "Don't Fight It / Fix Me"). Their searches are among the 119 requests the recording did not hold (81 Apple, 29 Wikidata, 9 MusicBrainz), so this is most likely an effect of replaying. A live restart run would be needed to prove it.
- Per type, files, Works, Wikidata IDs, artwork and pending review are identical to run 1. One music item ("O'lord") ended as no store match (its search was also missing from the recording). Gods of Risk and The Vital Abyss came back into The Expanse. Job states: Ready 34, ready without Universe 146, no store match 1 (run 1: 33 / 148 / 0). 517 differences listed.
- No errors in the restarted Engine's log. Closed at 71 minutes; the only open item was one scrub preview waiting to retry (The Continental S01E01, which also fails for good in run 1).

## Local checks (section 7)

Run on a copy of run 1's finished store (made on `af0ad774a`), opened with `0e78ec1e2`, in the built-in browser at 1280 x 800.

| Check | Result | What was seen |
|---|---|---|
| L0 baseline | done earlier | `baselines/health-pass-L0-baseline.md` |
| L1 abandoned document task | NOT RUN | The test library holds no documents. Covered only by automated tests. |
| L2 restart during a conversion | PASS | Film converting, Engine killed, restarted (answering in 3 s), same film played again with nothing cleared. See fix brief 5. |
| L3 before and after pictures | NOT RUN | A "before" build needs a second copy of the code, which this run was not to create. |
| L4 two windows | FAIL | Fix briefs 1 and 2. |
| L4 ingestion with three tabs | NOT RUN | Needs a full ingestion, which does not fit a check turn. |
| L5 full ingestion and restart | PASS, with a caveat | Run 1 and restart test C above. |
| L6 browse Read, Watch, Listen, View, Collections | PASS | Covers take several seconds to appear on a first visit. |
| L6 details; play film, episode, song, audiobook; read a book | PASS | |
| L6 resume | PASS | Film, episode and book offered to resume. |
| L6 comic | NOT RUN | No comics in this library. |
| L6 edit and save through Review changes | PASS (saving) | Change saved, reverted the same way. |
| L6 rematch | NOT RUN | |
| L6 create a collection | PASS | Fix briefs 3 and 4. |
| L6 Vault move and back | NOT RUN | Vault was left off at setup. |
| L6 backup and restore | PASS as far as checked | Backup made, checked, restore applied on restart: 68 settings and rows put back; the collection returned with its name from before the backup. A restored library is empty until setup is finished again and the folders are rescanned (Home says "Finish setup to start scanning"); that rescan was not run. |
| L6 plugin event | NOT RUN | |
| L6 test webhook | PASS | The local receiver got `webhook.test`; the app showed HTTP 200. A real save sent nothing (fix brief 1). |
| L6 phone app, TV app, cast | NOT RUN | Needs Shy or emulators. |
| L7 open an existing store | PASS as far as checked | Opened and browsed. There were no new upgrade steps between the two save points, so upgrading an older store was not exercised. Backup and restore as above. |

Smaller observations: searching Photos for a title containing " - " (`Aug 08 - 11.19.32IMG`) found nothing, while the part after the dash found it; straight after a restore, Settings > Libraries showed "Folder offline" beside "Up to date" before setup was finished.

## Photo archive check (#1562)

**PASS.** One photo ticked, Archive, "Archive this item?" confirmed: message "Archived selected items.", the photo left the timeline, the record was marked archived, and the Archive tab showed it. The earlier failure was my testing mistake (the Archive tab was clicked while the confirm box was still open). Small follow-up worth a card: the photo page appears able to report success with nothing selected (read in the code, not reproduced).

## Could not be verified

- L1, L3, L4 ingestion with three tabs, L6 comic, rematch, Vault, plugin event, phone, TV and cast.
- Upgrading an older store (the L0 store's folders point at a removed copy of the code).
- The refill of a library after a restore.
- A restart during a live (not replayed) ingestion, to confirm the 3 split albums are a replay effect.
- The whole test suite on the final save point on Windows.

## Evidence

Run folders under `.tmp/ingestion-baseline/` in the main checkout (ignored by git): `20261203-000854-health-pass-wp30` (run 1), `20261203-012325-health-pass-wp30-restart` (A), `20261203-024041-health-pass-wp30-restart2` (B), `20261203-035423-health-pass-wp30-restart3` (C), and the L0, Gate C and replay folders. Each holds the baseline record and Engine logs. A leftover test copy (`dashboard-copy` inside the run 1 folder, about 3.4 GB) still exists.

## Plain English summary

A fresh full ingestion of the real library now matches the old baseline in size and counts and is slightly faster, and restarting the Engine in the middle of one no longer leaves tasks stuck or creates odd temporary series. Playing, reading, resuming, collections, backup and photo archiving worked in the checks run. The main thing that does not work: saving an edit is not announced, so other open windows, webhooks and plugins never hear about it. Until that is fixed and the unrun checks are done, the health pass should not be called finished.

## Re-check of L4 after PR 1610 (2026-12-03, main a4944bd31)

Restore and strict build: 0 errors, 0 warnings. Throwaway copy of ingestion run 1 outside the code folder, non-default ports, one Engine.

| Check | Result | What was seen |
|---|---|---|
| Second window updates after Save changes | Pass | The book renamed in one window appeared in the other within about a second, with no reload and no toast |
| Book list updates | Pass | The Books list showed the new name within about 1 to 2 seconds |
| Test webhook | Pass | metadata.updated and library.item_updated arrived about 4 seconds after each of two book saves |
| Window with the editor open | Pass | Neither the editor nor the page behind it changed while another window saved; both showed the new name about a second after the editor closed |
| Save a person (display name) | Pass | Saved; the page and its title showed the new name |
| Save a Series (sort title; its name is locked by design) | Pass | Saved and still there when the editor was reopened |
| Rename a curated collection | Saves, list stale | The rename saved, but the Curated list in the same window and in a second window kept the old name until reloaded |

Observations:
- The collection list staying stale (fix brief 4) and the New collection cover preview covering the fields (fix brief 3) are both still present. PR 1610 did not set out to fix them.
- The webhook received nothing for the person, Series or collection saves, only for the two book saves.
- The Engine log showed no failures or unexpected errors during the re-check.

Verdict change: L4's editor-save refresh and webhook parts now pass (fix briefs 1 and 2 are resolved). The three-tab ingestion part of L4 was not re-run. Gate D stays not passed for the remaining items.
