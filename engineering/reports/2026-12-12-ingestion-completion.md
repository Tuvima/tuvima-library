# Metadata, artwork and identity verification

12 December 2026 · Tuvima Library · [Implementation](2026-12-12-ingestion-implementation.md) · [Batching and recovery](2026-12-12-ingestion-batching.md) · [Detail storage contract](../proposals/2026-12-12-ingestion-detail-reads.md)

**Follow-up** · [Wikidata investigation and fresh catalogue results](2026-12-12-wikidata-reliability.md) supersede the original replay diagnosis below.

## What someone adding media will see

A new scan reads local files and sidecars first. The Engine checks configured sources automatically and makes titles available while optional credits and connections continue. It shares work when arrivals have the same reliable album, show or issue identity. The scanner can start before every sibling appears. A provider wait pauses the affected lookup, with the caller still able to cancel. A missing account, a provider failure and an authoritative empty answer have different outcomes.

**All 74 catalogue files reached Ready in the full live run.** The last Ready mark came after 11 minutes 48 seconds. The remaining work finished after 21 minutes 9 seconds in total. A subsequent inspection found a wrong TV adaptation even though all 24 initial checks passed. The follow-up checks below cover that mistake, missing episode stills and creator attribution. A Ready mark alone cannot prove the right match or complete metadata.

The only inputs were generated fixtures. The run used 74 catalogue files, four sidecars and 14 private View files in an isolated store. No existing library was rescanned, rematched, migrated or repaired. No real credential was packaged. The Engine removed its temporary credential folders at the end of the full run.

## Full live run

`20261212-214243-provider-live-complete` exited 0. No held files, pending reviews or unfinished operations remained. The checker verified both novel identities, one ordered five-book shelf at positions 1, 2, 3, 5 and 7, distinct anime and live-action show identities, six ordered songs on one album, a shared Eminem credit on music and 8 Mile, sidecar attachment, and YouTube details and thumbnail. All inputs retained their original names, sizes and timestamps.

| Media | Ready | Median seconds | Last seconds | Wikidata ID | Artwork | People | Text tracks |
|---|---:|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8/8 | 78.4 | 108.4 | 5 | 7 | 7 | 0 |
| Books | 19/19 | 100.4 | 356.4 | 10 | 18 | 17 | 0 |
| Comics | 9/9 | 564.4 | 708.4 | 5 | 9 | 4 | 0 |
| Movies | 8/8 | 90.4 | 92.4 | 7 | 7 | 7 | 1 |
| Music | 14/14 | 142.4 | 164.4 | 11 | 13 | 12 | 11 |
| TV | 11/11 | 154.4 | 162.4 | 10 | 6 | 10 | 0 |
| Videos including YouTube | 5/5 | 8.4 | 8.4 | 0 | 1 | 0 | 0 |
| **Total** | **74/74** | **126.4** | **708.4** | **48** | **61** | **57** | **12** |

The 95th percentile was 564.4 seconds. Coverage counts files with at least one such value. The artwork metric requires a stored hash in the file, Work or immediate parent scope. It misses show-level posters above a season. A shared or series ID can appear on multiple files. Six deliberately difficult files had a retail no-match. The Engine registered the 14 private files separately. The synthetic MP4s contain metadata and no playable frames, so these measurements exclude playback and real frame extraction.

The earlier [offline sample](2026-12-12-ingestion-batching.md) had the same 74 Ready files, a 135.3-second median and a last mark at 799.3 seconds. It used incomplete recordings. Differences in provider responses and concurrent machine load prevent attributing timing changes to the code alone. The [six-track cold, warm and restart comparison](2026-12-12-ingestion-batching.md#retest-on-the-corrected-build) measures reuse separately.

The live log counted 6,411 HTTP sends, including ancillary requests and retries. There were 5,532 recorded request identities. TheTVDB, TMDB, Apple, MusicBrainz, Comic Vine, Wikidata, LRCLIB and public YouTube services were contacted. A connection check alone does not establish that a service supplied an item. The movie subtitle was local. The music tracks used both local lyrics and LRCLIB. The run did not exercise a real SubDL download, authenticated YouTube access, a live Fanart.tv request, or every provider outage.

## What changed after the live run

- A provider queue can last longer than a normal lookup. Active retail jobs renew only their own unexpired lease. A shared lookup now pauses each attached stage clock for actual rate-limit delays. Caller cancellation and time spent doing network work still count normally.
- Comic Vine returned people and characters on eight exact issue responses. A validated detail lookup fills missing credits only when issue ID, volume ID and issue number agree. Writers and illustrators belong to the issue. A unique provider person ID can support a credit when Wikidata has no match. Character links require direct evidence, matching identifiers and viewer access. A series match, a shared universe or a name alone is insufficient. A [comic character](https://www.wikidata.org/wiki/Q1114461) cannot be accepted as a [comic issue](https://www.wikidata.org/wiki/Q140727568).
- The show lookup had selected the 1980 adaptation for a 2024 pilot. For a named first episode, the MP4 reader can now use a matching embedded show name and release year as a ranking hint. A unique year and matching translated title can outrank the first name match. A show's folder year takes precedence and later episodes cannot supply a pilot year.
- TheTVDB had no show art for Breaking Bad and lacked four episode pictures in total. For missing artwork the Engine can now use a verified TMDB cross-reference. Both the show and episode links must agree in both directions. It keeps the selected episode order, existing pictures and the source of each managed picture. It shares the verified show response across episodes and the episode mapping with subtitle lookup.
- The YouTube startup probe now uses public oEmbed when there is no API key. The authenticated probe previously returned HTTP 403 despite successful public metadata and thumbnail requests. A failed automatic TV lookup now preserves rejected credentials, outages and retry windows instead of reporting all of them as an empty result.

## Offline comparison

`20261212-220439-provider-verified` used the live recording in another fresh store before the additional TV fixes. All 74 catalogue files reached Ready. The median was 122.4 seconds, the last mark 762.4 seconds, and settlement 1,122.3 seconds. People coverage rose from four to seven of nine comics. The two new checks verified the writer and illustrator evidence on Daredevil 15 and 16 and the direct Spider-Man ID on issue 16 only.

**Incomplete replay, exit 5.** There were 814 unanswered attempts for 753 distinct requests. The replay passed 25 of 26 checks. The Sea of Monsters retained its cover, correct position and common series, but its Wikidata job returned no result. The live run resolved Q901384. The recording contains that entity and the miss list does not name it directly. The subsequent investigation traced the failed type check to a missing label lookup for two adjacent works. The two runs cannot establish repeatable Wikidata coverage. No title-specific assignment, manual correction or weaker acceptance condition was used.

## Focused confirmation

The second live run `20261212-222338-provider-picture` exited 0. **All 13 checks passed.** This fresh store used two comics, three episodes and one YouTube file copied from the original generated input after SHA-256 verification. All six reached Ready and had stored artwork. The YouTube file was Ready at 7 seconds, the episodes by 11 seconds and both issues by 117 seconds. Enrichment finished at 274.3 seconds. No work was held for review.

| Check | Observed result |
|---|---|
| Remake | The same pilot that matched the 1980 series now matched TheTVDB show 392573 and episode 9240063, airing 27 February 2024. Its still and show artwork came from TheTVDB. |
| Missing TV art | Breaking Bad retained TheTVDB episodes 349232 and 349233. Each received a TMDB still. The root show received a TMDB poster and background. The recording contained seven distinct successful TMDB metadata responses and four TMDB image responses. |
| Issue identity | Both issues kept writer and illustration credits. The direct character ID 1443 appeared on issue 16 only. Neither issue needed a Wikidata ID to retain the credits. |
| Public YouTube | Big Buck Bunny retained its title and stored thumbnail. The two public endpoints succeeded without a Google API error. |

The isolated five-book replay `20261212-222832-provider-book-proof` recovered Q901384 from the same recording. **All four series assertions passed** with all five covers, correct positions and one shelf. Median Ready was 21.5 seconds and the last mark 67.5 seconds. It took 180.7 seconds to settle. A release asset and four Wikidata requests were unrecorded, so the replay still exited 5. The full replay encountered recorded HTTP 429 answers that the smaller replay did not. This smaller run alone did not isolate the cause. The series checks in the full live run, full replay and five-book replay all passed independently of that individual QID.

All four runs settled with the copied credential folders removed. Their per-file Markdown, JSON and local diagnostic evidence remain under `.tmp/ingestion-baseline/<run-id>/`. The focused measurements cover a subset and cannot be combined into revised full-run totals.

## Reproduction

The baseline runner needs a development build and locally configured services for a live run. Use a new label and destination for every run. The example assumes a new generated run called `catalogue-live`. The last two commands exercise a live subset and should only be repeated when testing a change. The raw recording belongs in ignored QA storage.

```powershell
./tools/Run-IngestionBaseline.ps1 -Generate -Label catalogue-live
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/catalogue-live.json -IssueCredits -EpisodeYear
./tools/Run-IngestionBaseline.ps1 -Generate -Label catalogue-replay -ReplayFrom catalogue-live -NoBuild
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/catalogue-replay.json -IssueCredits -EpisodeYear
$run = Get-ChildItem .tmp/ingestion-baseline -Directory -Filter '*-catalogue-live' | Sort-Object Name -Descending | Select-Object -First 1
./tools/New-IngestionRegressionSample.ps1 -Samples "$($run.FullName)/samples" -Destination .tmp/books-only -SeriesOnly
./tools/Run-IngestionBaseline.ps1 -SampleRoot .tmp/books-only -ReplayFrom catalogue-live -Label books-only -NoBuild
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/books-only.json -SeriesOnly
./tools/New-IngestionRegressionSample.ps1 -Samples "$($run.FullName)/samples" -Destination .tmp/credit-check -ArtworkAndCredits
./tools/Run-IngestionBaseline.ps1 -SampleRoot .tmp/credit-check -Label credit-check -NoBuild
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/credit-check.json -ArtworkAndCredits
```

## Build and test evidence

- The standard solution build and the isolated factory-default build finished with zero errors and zero warnings. The earlier offline run passed 30,263 tests across 14 suites, with 81 skips. Further checks were added for the pilot date, TV image fallback, per-resource limits and provider failures.
- The last full offline run recorded **30,275 passes, 81 skips and two failures**. Its isolated source copy still contained an obsolete test expecting an HTTP 500 to look like no match. The corrected test asserts a temporary outage and separately tests that missing credentials cause no HTTP request. The other failure was a storage worker wake-up timeout during overlapping test runs.
- Both failed cases passed in separate reruns on the standard build. These included 137 provider tests, 27 storage tests and 17 API checks. The same runs cover a previous storage queue timeout, the new required artwork dependency and 13 source-reading checks that looked for files under the wrong directory with a custom build output. The final full suite was not repeated after these targeted passes. Counts overlap.
- Local test evidence lives in `.tmp/provider-build/` under `green.log`, `green-tests/`, `latest-main.log`, `latest-providers.trx`, `latest-Storage.trx` and `latest-Api.trx`. Live provider tests are excluded from the offline suite. The ingestion comparisons above exercised real external calls separately.
- The documentation site passed 18 tests and validated 261 pages. Static analysis returned four hints, no warnings and no errors. The public documentation checkout contains local updates to setup, artwork, the Universe graph and the provider reference. No publication was performed.

## Release checks

The [provider register](../proposals/2026-12-12-provider-credits.md) lists the credit and permission checks by source. The Dashboard has public Credits, catalogue links for TV and comics and per-item sources. It keeps optional account settings separate from provider selection.

| Capability | Release disposition |
|---|---|
| [TheTVDB](https://www.thetvdb.com/api-information) and [TMDB](https://developer.themoviedb.org/docs/faq) | Keep project key packaging conditional on approved distribution. Preserve visible TheTVDB links and the TMDB notice and logo. A local account working does not confirm project rights. |
| [Fanart.tv](https://api.fanart.tv/) | Follow the owner-supplied terms. Keep project and personal keys distinct, show image provenance, check the project contact address and obtain written permission for commercial use. No public key endpoint or forwarding API. |
| [Comic Vine](https://comicvine.gamespot.com/api/) | Administrator key. Keep the five-per-minute configuration and apply a rolling 200 sends per API resource per hour within the Engine process. A restart resets this in-memory counter. Continue to respect server throttles. |
| [YouTube](https://developers.google.com/youtube/terms/developer-policies) | Public metadata and thumbnail checked. Review branding, retention and refresh rules for any authenticated API rollout. |
| [MusicBrainz](https://musicbrainz.org/doc/About/Data_License), covers, text tracks and other sources | Distinguish core structured data from supplementary content and individual asset rights. Keep account-specific access on the server. The source register covers the remaining notices and release decisions. |

Project values are recoverable from a distributed binary. The Release-only allowlist and synthetic packaging checks are described in the [implementation report](2026-12-12-ingestion-implementation.md#release-and-test-evidence). No provider approval, licence for every image, or permission to redistribute account credentials is claimed.
