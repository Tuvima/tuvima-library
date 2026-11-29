# Spec: Safe intake and recovery

> **Status:** In progress · **Version:** 1 · **Last updated:** 2026-11-29 · **Related docs:** [Product overview](../product/overview.md) · [Look up people as a group](look-up-people-as-a-group.md) · outside review of ingestion at main `abd2918b8` (checked against main `29fb42e`, 2026-11-29)

## 1. Goal

A restart, a disconnected drive or a moved file must never cost someone a file or the history Library holds for it, and a file that was changed or was waiting for a metadata source must be picked up by itself. Today four narrow paths break that promise; this spec closes them without changing any screen.

## 2. Scope

**In scope**
- Finishing an interrupted move out of the Import folder after a restart.
- What happens to a title's record when its file is not where Library last saw it and the same file turns up somewhere else.
- Noticing a file that was replaced or edited at the same place, while the Engine was running or stopped.
- Picking up a film, TV or comic file that arrived while no source could identify it, once a source works again.
- Activity: a file waiting for a late retry is shown as waiting, not as failed.
- The test tool that decides "the run has finished" accounts for every file it was given.

**Out of scope**
- Starting to process a large folder before the whole folder has been listed (the review's WP5). Measured first, on the next run on Shy's PC; built only if the numbers justify it.
- Two different large files that look the same to the quick fingerprint (same size and same sampled parts). Nothing is deleted in that case today; the second file is only left out. Too rare in real media to build for now; recorded under Risks.
- People lookups (own spec: Look up people as a group).
- The private View index for photos and personal videos.
- Any Dashboard change. Activity keeps its current layout and words.

## 3. Decisions made

- **D1. Nothing is removed on a guess.** After a restart, the leftover original in the Import folder is removed only when Library has read both files in full and they are the same. If the file now at that place is a different one (someone put a new file there under the same name), it stays and is taken in as a new arrival. Reason: Reliability; the normal move already works this way and recovery should not be weaker.
- **D2. An unfinished move stays unfinished until it can be checked.** When the destination drive is offline or unreadable at restart, the note about the unfinished move is kept and tried again on later starts and sweeps, instead of being thrown away. Reason: Reliability.
- **D3. A file that moved keeps its record.** (Shy, 2026-11-29, question 233A.) When the file a record points at is gone and the same file is found in another watched place, the record is pointed at the new place and keeps its match, edits, locks, artwork and history. It is not deleted and started again.
- **D4. An unreachable drive is not a missing file.** When the record's folder or drive cannot be reached, nothing about the record changes. The file that turned up is kept on disk and waits; it is looked at again when the drive is back, and then handled by the folder's existing duplicate rule. Reason: the same protection the startup tidy-up already has.
- **D5. Read-only folders stay untouched.** Tidying up after a missing file never removes a cover picture or anything else from a folder Library is not allowed to change.
- **D6. A changed file is read again once.** A finished earlier job for a place on disk only stops Library from repeating work for the same version of the file (same size and same changed-time). A different version is read again: one refresh for a changed file, none for an untouched one. Library's own write-back to a file does not count as a change (as today).
- **D7. A held file is not forgotten.** A file that was set aside because no source could identify it is offered again on the next sweep after a source works, without a restart.
- **D8. Waiting is not failing.** A file whose retry is overdue is shown as waiting and is retried; it is shown as failed only when Library has actually given up on it.
- **D9. No data-structure change and no reset.** Existing libraries carry on as they are.

## 4. UI behaviour

No screen changes. The differences are in what existing screens report.

| Situation | What the person sees |
|---|---|
| Normal | Nothing new. A retagged or replaced file updates by itself within a sweep (about five minutes) or at the next start. |
| Empty (nothing to show yet) | Unchanged. |
| Loading | Unchanged. |
| Error (drive offline) | The title stays in the Library exactly as it was, marked unavailable as today. A copy found elsewhere waits and is not shown twice. |
| Partly ready (retry overdue, source down) | Activity shows the file as waiting, not failed. A held film, TV or comic file appears by itself once its source works. |

Phone, tablet, desktop and TV: no difference.

## 5. Data / model changes

None to the data store. The small note Library keeps beside the Import folder for a move in progress gains two facts: where the file actually landed and that the full check passed. Notes written by the current version are still understood and are treated cautiously (checked in full before anything is removed).

## 6. Work packets

### WP1 — Safe finish of an interrupted Import move
- **What it does:** Recovery checks the current original in full against the landed copy before removing it (D1); a different file at that place is left and taken in normally. The note is kept when the destination cannot be reached or read, and when removal fails (D2). The landed place and "checked in full" are written to the note.
- **Files likely touched:** `src/MediaEngine.Ingestion/Services/ImportFolderFiler.cs`, `ImportFileMover.cs`, `ImportFilingJournal.cs`, `AutoOrganizeService.cs` (where the note is written), `tests/MediaEngine.Ingestion.Tests/ImportFolderFilingTests.cs`
- **Depends on:** none
- **Size:** Standard
- **Done when:** new tests pass for: a different file now at the original place survives a restart (bytes compared); destination offline keeps the note and the record; a numbered sibling is adopted only after a full compare; removal failure keeps the note; two restarts in a row file the title once.

### WP2 — Moved files keep their record; unreachable drives change nothing
- **What it does:** Replaces "record's file is missing, so delete the record and start again" with three outcomes (D3, D4, D5): reachable and truly gone means the record is pointed at the new place; unreachable or a move in progress means leave the record alone and let the arrival wait; cover and folder tidy-up go through the folder's change permission. Uses the same reachability and move-in-progress checks as the startup tidy-up, shared rather than copied.
- **Files likely touched:** `src/MediaEngine.Ingestion/Services/DuplicateResolver.cs`, `IngestionEngine.Pipeline.cs`, `IngestionEngine.Simulation.cs` (staged clean-up), `src/MediaEngine.Api/Services/LibraryReconciliationService.cs` (extract the shared check; exact home to be confirmed), `tests/MediaEngine.Ingestion.Tests/DuplicateResolverTests.cs`
- **Depends on:** none
- **Size:** Complex
- **Done when:** tests pass for: file moved between two watched folders keeps its asset id, user locks and artwork; drive offline plus a copy elsewhere leaves the original record unchanged and creates no second title; after the drive returns the folder's duplicate rule applies; a cover in a read-only folder is still on disk.

### WP3 — One intake decision; changed and held files are picked up
- **What it does:** One shared decision used by the start-up scan, live folder events, the sweep and Scan now (D6): a finished job suppresses only the same version of the file; older jobs for the same place are used only to resume unfinished work. Clears the remembered "already offered" mark when a file is set aside for a missing source or a brief read failure (D7). Stops lower-casing places on disk where the storage tells capital letters apart, while still recognising existing job keys. Replaces the source-text guardrail with behaviour tests.
- **Files likely touched:** `src/MediaEngine.Ingestion/IngestionEngine.Operations.cs`, `IngestionEngine.Watching.cs`, `tests/MediaEngine.Ingestion.Tests/IngestionLifecycleGuardrailTests.cs`, `LiveLibraryFolderWatchingTests.cs`, `WriteBackFingerprintTests.cs`
- **Depends on:** none (different files from WP1 and WP2 except `IngestionEngine.Pipeline.cs`; run after WP2 if both touch it)
- **Size:** Complex
- **Done when:** the same cases pass through all four ways in, on real temporary files and a real temporary data store: edited while stopped gets one refresh; replaced while running gets one refresh; untouched gets none; Library's own write-back gets none; a held file is taken in after its source returns with no restart.

### WP4 — Activity tells waiting from failed
- **What it does:** A retry that is overdue stays listed and shows as waiting (D8); only a recorded give-up shows as failed. Confirms an overdue retry is actually picked up again by the sweep, and fixes it if not.
- **Files likely touched:** `src/MediaEngine.Domain/Ingestion/IngestionFileStepMapper.cs`, `src/MediaEngine.Storage/IngestionQueueProgressRepository.cs`, their tests
- **Depends on:** none
- **Size:** Standard
- **Done when:** a test with a retry six minutes overdue shows it as waiting and in the list; after it runs it shows its real outcome.

### WP5 — The test tool accounts for every file
- **What it does:** "Finished" in the baseline tool means every file it was given has a title, or a named reason (duplicate, left out on purpose, Needs Review). A file with no outcome fails the run and is listed.
- **Files likely touched:** `src/MediaEngine.Api/DevSupport/BaselineWait.cs`, `tools/synthetic-library/Analyze-Run.py`, tests beside them
- **Depends on:** none
- **Size:** Standard
- **Done when:** a run with one file deliberately left out fails and names it; a run with a real duplicate passes and records it as a duplicate.

## 7. Local checks

- **L1.** Import folder on one drive, library folder on another: start filing a large film, stop Library part-way, start it again. The film is filed once, plays, and the Import folder is empty. Failure: two copies, or a missing file.
- **L2.** Move a matched film with a hand-edited title from one library folder to another in Explorer. Its page keeps the edit and artwork. Failure: it comes back as a fresh, unedited title.
- **L3.** Unplug (or disconnect) a drive holding a matched title, copy the same file into another library folder, wait for a sweep, reconnect the drive. The original title is unchanged throughout. Failure: the title loses its match, edits or artwork.
- **L4.** With Library running, retag an album track in another app; with Library stopped, replace a film file with a different cut under the same name. Each updates once by itself. Failure: old details stay until a manual refresh.

## 8. Risks and open questions

- **Risks:** WP3 could cause extra refreshes if a tool touches files without changing them (antivirus, sync tools); the "one refresh for a changed file, none for an untouched one" tests and the bytes-read count guard this. Full checks in WP1 read large files twice on restart, only for moves that were actually interrupted. Not built: two different large files with the same quick fingerprint; if it is ever seen, the second file is left out, not deleted.
- **Open questions:** none. (232A: this spec covers all five packets. 233A: D3. 235A: start-up speed is measured first, as a row in the batch list, and is out of scope here.)

## 9. Gaps and drift

- **Checked on main `29fb42e` (2026-11-29), by reading the code, not by running it:** every failure this spec fixes is present today. The reviewed commit and main do not differ in ingestion code.
