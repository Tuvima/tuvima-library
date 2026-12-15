# Ingestion, lookup sharing and restart checks

12 December 2026 · Local development build · [Previous run](2026-12-12-ingestion-implementation.md) · [Detail storage contract](../proposals/2026-12-12-ingestion-detail-reads.md)

[Latest live and replay results](2026-12-12-ingestion-completion.md) include the subsequent Dashboard and provider checks.

## What happens when files arrive

Library starts with local evidence as files arrive. It can work on the first song while later tracks are still being discovered. An exact MusicBrainz release tag identifies a specific pressing across discs and compilation artists. Two tagged pressings with the same name and artist get separate parents on new intake. Without an exact tag, the existing local album and artist rules still apply. An album name or release group alone cannot prove which pressing someone owns.

When a usable release list is available, each song has to agree with its own track position, title, credited artist, identifiers and duration where available. Missing or conflicting evidence can still need a separate query. The default pipeline starts with MusicBrainz. An Apple-first configuration can also share complete song lists by collection and locale for 30 minutes. The Engine still evaluates individual songs. It does not wait for an entire folder or promise one request for an unidentified album.

A new import of the five book fixtures produced one shelf and five linked members at their original positions 1, 2, 3, 5 and 7. This exercises the general intake and series rules. No title-specific code, database upgrade, rescan, historical rematch or repair of the user's library was performed.

## Full generated catalogue

The `provider-batch` run started with a new database and 92 inputs. It replayed the same pool of 6,523 recorded responses as `provider-final`. No live provider quota was used. The 14 personal View files and four sidecars are separate from the 74 catalogue files. Source inventory was unchanged and copied credential directories were removed. The local per-file evidence is in `.tmp/ingestion-baseline/20261212-194000-provider-batch/ingestion-report.md` and `baseline-record.json`.

**All 74 files retained Ready marks, up from 69. All 24 catalogue checks passed.** Checks include anime versus its adaptation, novel and comic identity, album order, the shared music and film credit, attached subtitle and lyric files, and YouTube title and thumbnail. At settlement, there were zero active operations, held files or pending reviews. The six retail no-match outcomes illustrate why Ready alone cannot establish metadata quality.

| Type | Ready / files | Median s | P95 s | Last s | Wikidata IDs | Stored art | People | Text tracks |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8 / 8 | 85.3 | 109.3 | 109.3 | 4 | 7 | 7 | 0 |
| Books | 19 / 19 | 75.3 | 327.3 | 327.3 | 10 | 18 | 17 | 0 |
| Comics | 9 / 9 | 643.3 | 799.3 | 799.3 | 5 | 9 | 2 | 0 |
| Movies | 8 / 8 | 103.3 | 103.3 | 103.3 | 7 | 7 | 7 | 1 |
| Music | 14 / 14 | 147.3 | 181.3 | 181.3 | 6 | 13 | 12 | 6 |
| TV | 11 / 11 | 179.3 | 183.3 | 183.3 | 10 | 9 | 10 | 0 |
| Videos | 5 / 5 | 11.3 | 11.3 | 11.3 | 0 | 1 | 0 | 0 |
| **Overall** | **74 / 74** | **135.3** | **691.3** | **799.3** | **42** | **64** | **55** | **7** |

Times run from startup to the stored Ready mark. Percentiles use nearest rank. Coverage columns count files with at least one such fact. Compared with the earlier replay, the median fell from 143.4 to 135.3 seconds while P95 rose from 511.4 to 691.3 seconds. Comics account for the slowest results. Music retained all five previously lost Ready marks. Artwork coverage stayed at 64, people coverage rose from 49 to 55, and Wikidata coverage fell from 44 to 42. Audiobooks and comics each lost one ID. The earlier timing sample lacked the five failed tracks.

The last Ready mark was at 13 min 19 s. Total time including remaining credit work and settling was 1,333.8 s, compared with 1,329.3 s previously. Background work continued for about 8 min 55 s after the last Ready mark. The final operations involved secondary cast and contributor enrichment. Both runs shared the machine with other tests. This single comparison does not establish a speedup.

**Recording incomplete, exit 5.** The offline handler could not supply 1,342 distinct requests across 1,454 attempts. These included 913 Wikidata, 514 TMDB and TMDB image, 10 TVDB and TVDB image, 16 Commons and Wikipedia requests and one release asset. The previous replay missed 1,365 distinct requests across 1,490 attempts. Missing recordings prevent a clean reliability comparison. The full replay began before the last tagged pressing, Apple-first list reuse, cancellation and benchmark instrumentation changes. The later build was checked separately below.

## What the checks exercise

- Identical in-flight requests share one operation. Every caller can stop waiting independently. After the last caller leaves, the shared transport receives cancellation. An abandoned result cannot overwrite a newer entry in the shared lookup cache. Unusable responses and exceptions remain retryable. Configured response caching respects expiry and credentials. A test opens a new SQLite-backed reader and then rotates a header credential to check both reuse and isolation.
- The six-caller tests use controlled HTTP handlers. They cover release lookups with retention disabled, one track followed by five after reopening the release cache, distinct per-track artist credits, invalid or partial manifests, album sharing and cancellation. The TV tests include overlapping episode lookups and a credential change during an active request.
- The configured adapter and typed provider client observe HTTP 420 and 429 and a 503 with a retry header. A queued call checks the pause again before sending. The configured adapter reports the actual throttle once. Retail matching carries the retry deadline forward when waiting for a provider. Missing setup, a temporary failure, a rejected request and a definitive empty result have different handling.
- The scanner, provider rate limits and Ready rules keep their existing roles. Background jobs may run after a file first becomes available. A missing replay response represents a gap in the recording. It cannot prove a real provider had no result.

## Six-song comparison

The six generated tracks share an album and have one local lyric sidecar. Each trial used a fresh store. The test runner checked source file names, sizes and modification times. Its request counts include service health checks, software assets and missing recorded responses. The per-host report separates Apple searches from album list requests. Counts measure calls reaching the offline handler. A repeated request can be a retry.

In the first comparison, a cold run took 27.2 s and a new library seeded with 20 unexpired provider answers took 33.8 s. Replayed requests fell from 60 to 45. MusicBrainz requests fell from eight to one. Each run used one Apple list request. Other Apple searches increased from eight to eleven. All six files had matching identities, track order, parent work, external IDs, credits, artwork and text-track records across the two runs. The median Ready time fell from 20.4 s to 17.3 s, while the last file went from 22.4 s to 23.3 s. Reusing responses reduced calls without consistently reducing elapsed time.

The first forced restart interrupted six jobs 9.6 s after startup. Five finished. The sixth had an embedded straight apostrophe and a partially saved MusicBrainz title with a curved apostrophe. Reusing the display spelling changed the provider requests. The recording lacked those variants, and the job scheduled a retry beyond the seven-minute budget. The new search rule keeps the original file spelling when a provider has only changed quotation marks. It preserves the scored display title and respects different edition names, superseded evidence, locks and user changes. The report now includes queued identity retries between operations.

### Retest on the corrected build

| Fresh store | Ready | Median s | Last s | Settled s | Replay requests | Distinct requests | MusicBrainz | Apple search / list | Wikidata | Distinct misses |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Cold | 6 / 6 | 7.3 | 11.3 | 21.6 | 54 | 49 | 8 | 2 / 1 | 16 | 2 |
| Warm, 20 responses seeded | 6 / 6 | 5.3 | 5.3 | 17.8 | 36 | 31 | 1 | 2 / 1 | 7 | 2 |
| Interrupted cold | 6 / 6 | 13.8 | 17.8 | 26.4 | 72 | 56 | 11 | 9 / 1 | 17 | 9 |

At 10.6 s the runner stopped the isolated Engine while six identity jobs and two operations were active. All six recovered. The three final JSON exports agree on every file's identity, work and ordinal, parent work, external IDs, credits, artwork and text tracks. No tasks or reviews remained pending. All six tracks retained retail metadata without a work-level Wikidata ID. The previous missing search variants for track four did not recur.

The warm run used one third fewer replay requests than the cold run and settled 3.8 s sooner. The earlier comparison moved in the opposite direction for elapsed time, so further repetitions are needed. All three retests reported exit 5. Both uninterrupted runs lacked the same Wikidata request and a software asset. The restart also encountered unrecorded Apple and MusicBrainz searches. The replays include startup checks and cannot predict how many live calls a particular album will require.

Local reports under `.tmp/ingestion-baseline/` use run IDs `20261212-201107-provider-recheck-cold`, `20261212-201130-provider-recheck-warm` and `20261212-201040-provider-recheck-restart`. The earlier trials used labels `provider-album-cold`, `provider-album-warm` and `provider-album-restart`. All seven baseline runs in this follow-up finished with the copied credential folders removed.

## Relationships and detail reads

Album cards, previews and scoped membership use the same release evidence within an album title. They prefer uncontested MusicBrainz release IDs, then Apple collection IDs, then album-artist identity and finally the existing artist-name fallback. The artist lookup limits SQL candidates and credit resolution to primary artist evidence. A recommendation requires an authorized matching work **and** the supporting asset. A visible sibling or another edition cannot expose a private credit. The tests change release evidence after intake and check that membership updates. Stored collection order has an item-ID tie breaker.

These reads use existing indexed rows. No new card cache, membership table, persisted viewer result or population job was added. Saved collections still respect stored order, dynamic rules still run when read, and the detail workstream owns rendering. A complete lifecycle comparison for every move, deletion, merge and override remains open.

The isolated detail measurement used a fresh projection cache on each call. Times are median milliseconds across five runs after one warm-up. The 8,000-work fixture took 62.8 ms for the album, 47.2 ms for its separate artist shelf and 103.4 ms for the combined request. The 4,000-work fixture took 48.3, 27.2 and 69.4 ms respectively. These are separate backend measurements under concurrent load. They exclude browser rendering. The previously reported six-ID SQL query measured a smaller operation, so it cannot serve as a direct baseline. The measurement log is in `.tmp/provider-build/factory/.tmp/b29-detail-measure.md`.

## Reproduction

Run the [baseline tool](../../tools/Run-IngestionBaseline.ps1) with a local recording and synthetic samples only. The examples assume the same local recording directory and a six-track sample folder with a music subfolder. The first line builds the Engine. The warm test requires the exact completed cold run ID. The restart test stops only the child process started by that run, after it has registered an asset and still has active work.

```powershell
$recording = '.tmp/provider-build/recorded'
$sample = '.tmp/provider-build/album-probe'
./tools/Run-IngestionBaseline.ps1 -Generate -ReplayFrom $recording -Label full-check -PollSeconds 5
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/full-check.json
./tools/Run-IngestionBaseline.ps1 -SampleRoot $sample -ReplayFrom $recording -Label album-cold -PollSeconds 2 -NoBuild
$cold = (Get-ChildItem .tmp/ingestion-baseline -Directory -Filter '*-album-cold' | Sort-Object Name -Descending | Select-Object -First 1).Name
./tools/Run-IngestionBaseline.ps1 -SampleRoot $sample -ReplayFrom $recording -Label album-warm -WarmCacheFrom $cold -PollSeconds 2 -NoBuild
./tools/Run-IngestionBaseline.ps1 -SampleRoot $sample -ReplayFrom $recording -Label album-restart -RestartAfterSeconds 4 -PollSeconds 2 -NoBuild
```

The warm option copies only unexpired, valid JSON response rows from a settled replay into a new store. It preserves original expiry. Always use the same recording and provider configuration. Restart timing includes startup and recovery. Exit 5 means an incomplete recording. Exit 8 means no active work was observed at the requested interruption. Each run writes a Markdown report and a separate JSON record in its own timestamped folder. New replays also log counts by host, coarse operation and hashed request identity. No request URLs, tokens or titles are written to the count log.

## Verification boundaries

The standard solution build completed with no warnings or errors. The isolated factory-default run of all 14 offline suites initially recorded 30,218 passes, 80 skips and five failures. Two tests expected HTTP 420 and 429 to be generic outages. The updated checks require a retry delay and exactly one failure report for the actual response. The complete provider suite then passed 1,657 tests with 30 skips. After the search spelling and report changes, 656 targeted checks passed across providers (167), API (291), application (122) and storage (76). These runs overlap and their counts must not be added.

Three Dashboard checks failed in concurrent detail-page changes. They cover the startup file length, obsolete unreachable CSS entries and new deep selectors in the detail loading skeleton. Those files and limits were left to the detail workstream. The full solution is not verified green. Local logs are in `.tmp/provider-build/batch-all.log`, `batch-providers.log` and `cont9*.log`. Live provider tests were excluded.

These runs cannot establish current live availability, production throughput or licences for distribution. Additional acceptance work includes complete recording coverage, broader sibling discovery across media, checks for alternate TV orders and subtitle cuts, wider cross-media character and universe coverage, and source-specific review of artwork terms and bundled project permissions. Real playback and video preview extraction need playable media.
