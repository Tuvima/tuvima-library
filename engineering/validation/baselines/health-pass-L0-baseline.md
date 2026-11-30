# Health pass L0: the "before" baseline

Local check L0 of `engineering/specs/engine-and-dashboard-health-pass.md`. WP30 compares waves 4 to 6 against these numbers.

## Run

| Item | Value |
|---|---|
| Baseline save point | `09421b98cc4cee8056542f7a5a1bca792089c7a5` (merge of PR 1462) |
| Date | 2026-11-30 |
| Machine | SHY-DESKTOP: Windows 11 Pro 10.0.26200, AMD Ryzen 7 9800X3D (16 threads), 31 GB RAM, NVIDIA RTX 5080 |
| Tools | .NET SDK 10.0.401, FFmpeg 9.0.2 (system), hardware encoder NVIDIA NVENC |
| Media | `Z:\Development\testing\media\real_media`, read only. The run confirmed names, sizes and times were the same before and after |

`main` moved on during the run (PR 1463, which removes 16 Engine actions that only tests called). That change is not in this baseline.

## How the ingestion was run, and where it differs from the brief

The run used the repository's own tool, not `Launch-Library.bat` on the everyday data store. A wiped everyday store waits at first-run setup, which needs an administrator sign-in, so nothing would be ingested unattended. The tool starts from an empty data store of its own, marks setup as done, and leaves the everyday library untouched.

```powershell
pwsh -File tools/Run-IngestionBaseline.ps1 -SampleRoot 'Z:\Development\testing\media\real_media' -Label health-pass-L0 -NoBuild -BudgetMinutes 240
```

Settings of this run that WP30 must match:

- Config is the committed `config/` of the save point, with this computer's saved provider keys (Comic Vine, Stash-box, SubDL, TMDB, TVDB; all readable). Copied keys were removed afterwards.
- Five libraries (Books, Audiobooks, Movies, TV, Music), all read only, plus two View folders (personal photos, personal videos).
- No AI models were present in the run folder, so local AI did not run. Night-time scheduled tasks were held.
- Providers were reached live and every answer recorded (4,906 answers, 0 missing).

## Build and tests on Windows

| Step | Result | Time |
|---|---|---|
| Restore | Passed | 13 s |
| CI-strength build (`--no-restore --warnaserror --no-incremental`) | 0 warnings, 0 errors | 87 s |
| Tests (`--no-build --filter "Category!=LiveProvider"`) | **26,207 passed, 6 failed, 61 skipped** (26,274 total) | 454 s (7 min 34 s) |

| Test project | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Api | 8,542 | 4 | 21 |
| Web | 10,853 | 0 | 0 |
| Storage | 2,271 | 0 | 4 |
| Providers | 1,553 | 0 | 30 |
| Domain | 1,227 | 0 | 0 |
| Ingestion | 786 | 2 | 2 |
| Contracts | 328 | 0 | 0 |
| Identity | 202 | 0 | 0 |
| Processors | 157 | 0 | 0 |
| Intelligence | 123 | 0 | 0 |
| AI | 110 | 0 | 0 |
| Performance | 38 | 0 | 4 |
| Admin | 17 | 0 | 0 |

Windows baseline failures (recorded, not fixed, cause not investigated):

| Test | What it reported |
|---|---|
| `Ingestion.Tests.ExtrasRuleTests.ABooksPdf_IsTheBookItself_UnlessItsNameSaysGuide` | Expected one extra file, got none |
| `Ingestion.Tests.ExtrasRuleTests.AnAlbumsBookletPdf_IsAnExtra_ButItsCoverIsNot` | Expected two extra files, got none |
| `Api.Tests.EditorFolderTreeServiceTests.AnUnmatchedFileKeptAsItIs_IsPlaced` | Expected `main`, got `unsorted` |
| `Api.Tests.EditorFolderTreeServiceTests.ANfoFile_IsMarkedHidden_AndTheTitlesOwnFilesAreMarkedMainAndSupporting` | Expected `main`, got `unsorted` |
| `Api.Tests.EditorFolderTreeServiceTests.FilesLibraryCouldNotPlace_AreListedFirst_ThenFolders_ThenThePlacedFiles` | Order differs |
| `Api.Tests.EditorFolderTreeServiceTests.AMediaFileNeedsReviewStillHolds_IsUnplaced_CarriesItsFileIdAndNoItem` | Expected a file id, got none |

## Ingestion timings

| Measure | Value |
|---|---|
| Engine start-up (process start to listening) | about 6 s (empty data store; log times are whole seconds) |
| All 442 catalog files registered | 1 min 15 s |
| All 236 View items indexed | about 10 min |
| First time no identity job was waiting | 15 min 46 s |
| Typical item, registered to identified (179 timed) | median 12 min 23 s, 90th percentile 14 min 26 s, slowest 14 min 30 s |
| Counts first held still (one background task still open) | about 19 min |
| Late follow-up pass (2 items, a few new facts) | about 60 min |
| Last change, no jobs or background tasks left | 70 min 49 s |
| **Settled (the tool's verdict, first scan to settled)** | **75 min 34 s** |
| Whole tool run | 76 min (4,563 s) |
| Peak Engine memory (sampled every 5 s) | working set 1,142 MB, private 957 MB |

Compare WP30 on both "settled" (75 min 34 s) and "first time no identity job was waiting" (15 min 46 s). Most of the time between them was one open background task, so the settled figure alone can hide or exaggerate a change. Use a live (recording) run for timings. A replay (`-ReplayFrom 20261130-104219-health-pass-L0`) answers from the recording and is the better check for counts.

## Counts

Files accounted for: 445 of 445 (0 recorded as duplicates, 1 left out on purpose). Media assets: **442**. View items: **236** (22 images, 214 videos), matching the 144 photo-folder files and 92 videos on disk. Works: **235** by the tool's count; the `works` table holds the same 235 rows, split below.

| Measure | Books | Audiobooks | Movies | TV | Music | Total |
|---|---:|---:|---:|---:|---:|---:|
| Media assets | 26 | 292 | 6 | 36 | 82 | 442 |
| Works (all rows) | 27 | 36 | 6 | 42 | 124 | 235 |
| of which standalone | 5 | 20 | 6 | 0 | 0 | 31 |
| of which parent | 2 | 8 | 0 | 5 | 42 | 57 |
| of which child | 20 | 8 | 0 | 37 | 82 | 147 |
| Editions | 26 | 292 | 6 | 36 | 82 | 442 |
| Works that have an Edition | 25 | 28 | 6 | 36 | 82 | 177 |
| Series records (`ContentGroup` holding Works of this type) | 2 | 7 | 1 | 3 | 42 | 54 distinct (one holds two types) |
| People linked to the type's files | 6 | 13 | 368 | 15 | 11 | see below |
| Identity jobs | 26 | 29 | 6 | 38 | 82 | 181 |
| Matched at a retail provider | 26 | 29 | 6 | 36 | 82 | 179 |
| Matched at Wikidata (job has an id) | 22 | 22 | 6 | 22 | 0 | 72 |
| Jobs ending `Ready` | 14 | 13 | 1 | 0 | 0 | 28 |
| Jobs ending `ReadyWithoutUniverse` | 12 | 16 | 5 | 38 | 82 | 153 |
| Needs Review, open | 0 | 0 | 0 | 0 | 0 | 0 |
| Needs Review, raised then resolved | 2 | 4 | 0 | 0 | 2 | 8 |
| Items with artwork (tool's count) | 26 | 292 | 6 | 36 | 82 | 442 |
| Items with a Wikidata id (tool's count) | 22 | 22 | 6 | 0 | 0 | 50 |

The two "Wikidata" rows count different things (identity jobs, and the tool's per-item figure); compare each with itself. They differ for TV.

Library-wide:

| Measure | Count |
|---|---:|
| Series and group records (`collections`) | 56: 55 `ContentGroup` (5 with a Wikidata id, 54 holding Works) and 1 Universe (holds no Works directly) |
| Universes (Universe collection) | 1 |
| Wikidata story groupings (`narrative_roots`) | 9: 2 Universe, 3 Franchise, 4 Series |
| Series lists fetched | 6 |
| People | 423 (244 with a Wikidata id, 7 groups) |
| Characters / organizations / places / events | 1,155 / 193 / 99 / 66 |
| Artwork assets | 804 |

## Engine log: errors and warnings

17 error lines and 543 warning lines.

| What | Count | Note |
|---|---:|---|
| MusicBrainz answered 503 (busy) | 17 errors, 375 MusicBrainz warnings | Errors are the last retry attempt; searches then tried another strategy |
| Wikidata album match rejected for weak artist or release evidence | 33 | No Music item has a Wikidata match |
| Person left unmatched or rejected (shared name, weak role evidence) | 57 | |
| "A photo could not be looked at for faces" (photo could not be read) | 12 | Worth a follow-up |
| Universe step linked no characters, left to retry | 8 | |
| Video scrub previews not made (too few sprite sheets) | 3 | |
| Corrupt file quarantined | 1 | A Percy Jackson book 4 EPUB that the reader cannot parse |
| Headshot over the 20 MB limit | 1 | |
| h264_qsv and h264_vaapi encoder tests failed | 2 | Expected on this computer; NVENC was chosen |

## Evidence kept on SHY-DESKTOP (not committed)

In the main checkout, `.tmp/ingestion-baseline/20261130-104219-health-pass-L0/`: `baseline-record.json`, the data store, the Engine log, the recorded provider answers, and `l0-evidence/` (test results, tool output, memory samples). The folder is about 2.5 GB. Keep it until WP30 is done.

To compare in WP30:

```powershell
dotnet src/MediaEngine.Api/bin/Debug/net10.0/MediaEngine.Api.dll --compare-baseline '<L0 baseline-record.json>' '<after baseline-record.json>' report.md
```
