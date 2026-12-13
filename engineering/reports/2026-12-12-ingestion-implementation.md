# Metadata and artwork ingestion verification

12 December 2026 · Tuvima Library · local development build · [Latest live and replay results](2026-12-12-ingestion-completion.md)

[Implementation scope](../proposals/2026-12-12-metadata-provider-access.md) · [Provider notices and release conditions](../proposals/2026-12-12-provider-credits.md)

The [batching and recovery follow-up](2026-12-12-ingestion-batching.md) records the subsequent full-catalogue replay, six-track comparisons and detail-read tests. The timings below describe earlier builds.

## What changed for someone adding media

1. Setup leads to the library. Administrators can connect services separately. Routine metadata sources are managed by the Engine. Existing settings remain usable. Approved project credentials can be packaged separately from personal connections. No hosted service is required.
2. Scanning checks local evidence, including video sidecars, file tags, subtitles and lyrics. In-place libraries can register local evidence when credentials are missing. Managed moves that require a verified identity still wait. A temporary provider failure can be retried. An uncertain answer must not force a match.
3. Shared release and series information can be reused. Individual tracks, episodes, issues and editions retain their own facts. The reading order can connect books even if some lack Wikidata IDs. People, appearances and related titles still require evidence and viewer access.
4. A public credits page identifies sources. The artwork selected for a title can contribute a source link. Distribution rights, key approvals, artwork licensing and individual accounts still need separate checks.

## Fresh ingestion measurements

Each run used its own empty database, writable working area and isolated copy of the Engine configuration. Only synthetic media was scanned. The user’s library was never used as a test target. The test inputs were checked for modification. The raw recordings and local configuration are excluded from source control. Durations include startup. A Ready mark measures a file’s owning work. Several files can share a work. Identity jobs and background activity can continue after that mark.

| Live run | Catalogue files | View files | Ready marks | Median s | P95 s | Last mark s | HTTP sends | Elapsed s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| provider-before | 74 | 14 | 61 | 161.6 | 617.6 | 809.6 | 4,855 | 1,089.3 |
| provider-after | 74 | 14 | 62 | 139.0 | 593.0 | 749.0 | 4,674 | 1,529.2 |
| provider-series | 5 | 0 | 5 | 15.3 | 59.3 | 59.3 | 244 | 158.4 |

The first two runs ended before all work settled. The second was stopped after three comics stayed in universe enrichment. The book-only run settled. The initial catalogue counted one lyric file as music. The second correctly treated it as a sidecar and added a separate public YouTube fixture, bringing the input inventory to 92 files including 14 personal files and four sidecars. Provider responses, load, retry timing and work remaining differed. These are observations from one run per version. They do not establish a speedup.

### Full live run by media type

Counts measure files with stored evidence. QIDs may describe a series. Artwork requires a stored content hash. A credited person can lack a QID. These columns measure coverage, not accuracy. The timing percentiles exclude files without Ready marks.

| Type | Files | Ready | Median s | P95 s | QID | Art | People | Local tracks |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8 | 0 | — | — | 5 | 7 | 7 | 0 |
| Books | 19 | 19 | 79 | 227 | 8 | 18 | 17 | 0 |
| Comics | 9 | 9 | 509 | 749 | 8 | 9 | 8 | 0 |
| Movies | 8 | 8 | 97 | 97 | 7 | 7 | 7 | 1 |
| Music | 14 | 14 | 157 | 187 | 0 | 13 | 12 | 1 |
| TV | 11 | 11 | 177 | 183 | 10 | 9 | 10 | 0 |
| Local video and YouTube | 5 | 1 | 9 | 9 | 0 | 1 | 0 | 0 |

The live run had no files held for unavailable sources. Six jobs ended in retail no-match, including deliberate negative controls. Three still had work in progress. Eight inspection reviews traced to a single-frame synthetic MP3. The generator now writes 80 frames. Four other videos exhausted the local artwork options without completing the search. Plain libraries now record the outcome after local options are exhausted. The shared Ready rule is unchanged.

### Checks for specific failures

- **Books.** The full live run still split five books across two shelves. A fresh live import after the change produced one shelf in Home and Read. Trusted series evidence and ordered manifest entries connected positions 1, 2, 3, 5 and 7. Three books had direct QIDs. The seventh identified the novel instead of a guide. The recorded full run linked all five owned entries. No title-specific rule, historical rewrite or manual merge was used.
- **Music and films.** The live run linked the actor in 8 Mile and the recording artist to Q5608. Credit queries were tightened to prevent additional unrelated roles. An isolated test fetched one exact MusicBrainz release, reopened the SQLite cache and matched five later tracks with their own credits using the original response. Apple album sharing and conflicting release checks have separate tests. Files without a trustworthy release may still need individual searches.
- **Comics.** The two Daredevil issues exercise issue-specific appearances. Tests require current evidence on both visible works and exclude series-only character lists. A similarly named limited series could overwrite issue metadata. The resolver now checks the run and limits the kinds of facts accepted from a series.
- **TV and movies.** Tests exercise alternate numbering, local evidence, season reuse and provider failure handling. The movie subtitle and a music lyric file were stored in the live run. Later local rescans preserve the preferred track. Account-backed SubDL lookups are restricted to administrators. The release check still needs a permitted account and download scenarios.
- **Video and personal media.** The public YouTube fixture received a title and thumbnail. A simulated keyed batch with 51 distinct IDs and a duplicate required two requests. Four ordinary videos and fourteen personal items exercise separate paths. The View count is registration only.
- **Artwork.** A fake service verified project and optional personal headers and concurrent reuse for Fanart.tv. The live run did not exercise a distributed project credential. Stored artwork alone cannot prove that the preferred edition, image, credit and licence are correct.

## Replay and final focused live sample

The full recorded run used 6,211 stored answers. It registered 74 catalogue files and 14 View files. Seventy files reached Ready, including all eight audiobook files. No inspections required review. Identity work finished, but 36 other operations remained at the 18-minute cutoff. The run needed 1,185 distinct requests missing from the recordings (1,209 sends). It cannot serve as an exact comparison. The checker found 22 of 24 expected outcomes, identifying the four ordinary videos and the limited-series error. This run predates both fixes.

The final live sample used a fresh database and 19 files plus three sidecars. It included the five books, six tracks from The Eminem Show, 8 Mile, Daredevil issues 15 and 16, the Neuromancer audiobook, and all four ordinary videos. The focused test was selected to reproduce failures. It is not a random sample.

All 19 files reached Ready. The first mark was at 9.2 seconds, median 31.2 seconds and last mark 181.2 seconds. All 19 catalogue assertions passed. The run made 850 HTTP sends. Fifteen files had artwork, thirteen had person credits and none had pending review. The six tracks shared Q155339 and kept their individual titles. Five lyrics came from LRCLIB and one from the local LRC. The SRT stayed attached to 8 Mile. Issue 15 kept its own title and issue 16 kept *Enter Spider-Man!* Only issue 16 carried the Spider-Man character name in the local data. Both issues lacked a verified work QID and person credits. Neuromancer had artwork and credits but no verified QID on this run.

The focused run ended at its eight-minute budget (493.9 seconds including startup). No identity or enrichment jobs remained. Four playback preview jobs reported no result and one was waiting for FFmpeg. The test MP4 files have empty video tracks. Future generated runs skip that playback-only task in the isolated configuration. The earlier live run retained its measured outcome.

### In-place import with no provider accounts

A separate factory-default run registered the eight synthetic items but initially left only the four plain videos visible. The access decision in the Ready service now follows the same in-place policy as intake. When no online source is configured the local artwork search can finish, while a temporary failure can still be retried. Managed destinations retain the identity gate.

The fresh no-account rerun reached Ready for **8 of 8** in 6.7 seconds and settled in 17.0 seconds with zero outstanding operations. It covered a movie with an English SRT, one TV episode, two comics with embedded art and four local videos. All 74 metadata claims came from the local processor. Startup still made HTTP requests, including service availability checks and software downloads. This was a no-account test with network access. The four items waiting for optional online matching retained a durable marker. An integration test then exercised a missing account, an unchanged rescan, reconnection and another scan with a disposable database. The original bytes were unchanged and one asset and one identity job remained.

### Final full replay and five-track retest

The updated 92-file replay (`provider-final`) used 6,523 previously recorded answers. The isolated Engine registered 74 catalogue files and 14 View files. The other four inputs were sidecars. At one point all 74 catalogue files had Ready marks. After 1,329.3 seconds, background work finished with five failed music jobs. There were 1,365 distinct missing requests (1,490 sends) and no pending reviews. The runner reported incomplete replay, exit 5. **23 of 24 catalogue checks passed**. The missing music Ready marks were the one failed check.

| Type | Final Ready / files | Median s | P95 s | QIDs | Stored art | People | Text tracks |
|---|---:|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8 / 8 | 73.4 | 89.4 | 5 | 7 | 7 | 0 |
| Books | 19 / 19 | 163.4 | 425.4 | 10 | 18 | 17 | 0 |
| Comics | 9 / 9 | 427.4 | 739.4 | 6 | 9 | 1 | 0 |
| Movies | 8 / 8 | 83.4 | 83.4 | 7 | 7 | 7 | 1 |
| Music | 9 / 14 | 137.4 | 161.4 | 6 | 13 | 7 | 6 |
| TV | 11 / 11 | 157.4 | 163.4 | 10 | 9 | 10 | 0 |
| Videos | 5 / 5 | 5.4 | 7.4 | 0 | 1 | 0 | 0 |
| **Overall** | **69 / 74** | **143.4** | **511.4** | **44** | **64** | **49** | **7** |

An absent optional Wikidata resource was treated as a permanent content failure after repeated retries. This removed the Ready mark from Five Years, BLOOD., Bohemian Rhapsody, Come Together and Something. The corrected result handling retains the retail match on a reported missing resource. Invalid requests, network failures and explicit retry deadlines remain separate. The checker does not count a missing recording as proof of a real provider no-match.

A fresh run of just those five files (`provider-music`) had one missing Wikidata response per file and one unrecorded software download. **5 of 5** retained their titles, artwork, people and Ready marks without a Wikidata identity. Median time was 12.7 seconds, the last Ready mark was at 18.7 seconds and the run finished in 43.8 seconds. Its exit code was still 5 because of the replay misses. The [next full run](2026-12-12-ingestion-batching.md) tests this correction across all media.

## Release and test evidence

- The last complete offline test invocation on a clean configuration covered 14 suites. It recorded 30,195 passes, 80 skips and six failures. All six subsequently passed in targeted checks. The checks covered album credits, source dependencies, query placement, cancellation, scanner construction and event dispatch. The four affected suites were rerun. API passed 7,691 tests, storage passed 2,535 and ingestion passed 855. Two application dependency checks required moving the internal album request alongside its reader. The repeated application suite then passed 3,678 tests. Some tests depend on external software or platform features. Results across runs are not additive.
- The test catalogue and application were exercised while separate work on the album detail page was changing the shared checkout. QA used independent build outputs and factory defaults where appropriate. A database cleanup race occurred in one additional event-dispatcher test under parallel load. The final standard solution build completed with zero errors and zero warnings. All 222 targeted API checks and 42 provider checks passed on that build. The targeted results and the complete suite run are separate measurements.
- The documentation site built and validated 261 pages, with 18 tests passing. The static check reported four hints and no errors or warnings. Desktop verification covered setup, Connections, Plugins, Credits and navigation to the series from both Home and Read. Mobile verification covered Connections and Credits.
- Regular builds use no embedded credential. Only supply `TuvimaApprovedProviderKeys` to an approved Release job with a dedicated file outside the checkout. The file must be a single flat JSON object with only the approved subset of `tmdb`, `tvdb` and `fanart_tv`. Values are recoverable from the package. The build rejects other names, duplicate entries, comments and Debug packaging. A Release assembly built with synthetic values contained exactly the expected resource. Rebuilding without the input removed it. These checks cannot establish that an account belongs to the project or that distribution is authorized. No actual credentials were bundled.

## How to reproduce

From the Library checkout, start with an available Engine slot. Keep the run directories private. New generated runs disable scrub previews only in the copied test configuration because synthetic MP4 files contain metadata but no video frames. Real sample folders keep the configured playback settings. A timeout or replay miss remains a failed run even when individual catalogue checks pass.

```powershell
pwsh -File tools/Run-IngestionBaseline.ps1 -Generate -Label catalogue-live
pwsh -File tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/catalogue-live.json
pwsh -File tools/Run-IngestionBaseline.ps1 -Generate -ReplayFrom catalogue-live -Label catalogue-replay
pwsh -File tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/catalogue-replay.json
```

Create the 19-file subset with `pwsh -File tools/New-IngestionRegressionSample.ps1 -Samples <generated-run>/samples -Destination .tmp/metadata-focus`. The helper verifies the SHA-256 of every selected input. Run it with `-SampleRoot .tmp/metadata-focus` in place of `-Generate`, choose a new label and pass `-Focused` to the catalogue checker. Every export includes a per-file Markdown report and a normalized JSON record. New reports include counts of outstanding operations, categories and earliest retry deadlines. Per-run folders live under `.tmp/ingestion-baseline/<timestamp>-<label>/`. Older per-file reports reflect the build used at the time. Run labels for this investigation are `provider-before`, `provider-after`, `provider-series`, `provider-replay`, `provider-confirm`, `provider-nokey`, `provider-local`, `provider-final` and `provider-music`.

## Remaining work before release

The [detail-read follow-up](../proposals/2026-12-12-ingestion-detail-reads.md) tracks the ingestion side of album membership, primary-artist evidence, ordered series and collections, and current card fields. The [follow-up measurements](2026-12-12-ingestion-batching.md) cover initial performance and selected lifecycle cases. The ingestion timings above do not measure detail-page latency.

The core series and matching fixes apply to new ingestion. No migration to relink existing libraries is included. Additional acceptance work includes a full rerun with complete provider coverage after the last fallback correction, repeated cold, warm and restart runs across all media, recovery after an external outage, and quality checks across regions and languages. Playback and frame extraction require real media. The same evidence does not yet exist for each fallback if Apple, TVDB or another service is unavailable.

Shared exact-release lookups, episode catalogues and YouTube batches are implemented. The scanner still streams inputs. It does not wait for an entire collection before starting lookups. Further work includes a bounded sibling inventory across all media, exhaustive episode-order and subtitle-cut checks, expanded story relationships across sources, a full review of licences for individual assets and a distribution agreement check for each bundled service. Administrative account setup and automated provider defaults remain separate. No hosted credential endpoint or provider proxy was introduced.
