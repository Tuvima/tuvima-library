# Ingestion coverage after the matching changes

13 December 2026 · [Original gap analysis](2026-12-13-ingestion-coverage.md)

**74 of 74 files reached Ready.** All 49 existing Wikidata links survived, 14 files gained the expected link, and the six deliberately invented examples stayed unmatched. No primary artwork hashes changed between the reference and the final run. The final run took longer to finish background work, including 25 contributor operations that recovered from temporary provider failures.

## What a library owner would see

The five Percy Jackson books stay together in their original positions. The *Dune* ebook now joins both audiobook files and both films in the Dune universe. *Good Omens* links to both authors. Eminem has one verified identity across *8 Mile* and eight tracks. Dido is credited on *Stan* without becoming an album artist. The original *Cowboy Bebop* and its live-action adaptation remain separate shows.

These results come from a new store. The configured library, its settings and its saved matches were left alone. There was no migration, rematch or title-specific repair.

## File coverage

Each cell shows before → after. The runs had identical file paths and SHA-256 values for 92 inputs. The 74 catalogue files, four sidecars and 14 private View inputs (12 images and two videos) are counted separately.

| Type | Files | External metadata | Wikidata link | Stored art | Named credit | Linked credit |
|---|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8 | 7 → 7 | 5 → 7 | 7 → 7 | 7 → 7 | 7 → 7 |
| Books | 19 | 18 → 18 | 10 → 18 | 18 → 18 | 17 → 18 | 17 → 18 |
| Comics | 9 | 8 → 8 | 6 → 8 | 9 → 9 | 8 → 8 | 2 → 8 |
| Movies | 8 | 7 → 7 | 7 → 7 | 7 → 7 | 7 → 7 | 7 → 7 |
| Music | 14 | 13 → 13 | 11 → 13 | 13 → 13 | 12 → 13 | 12 → 13 |
| TV | 11 | 10 → 10 | 10 → 10 | 10 → 10 | 10 → 10 | 10 → 10 |
| YouTube | 1 | 1 → 1 | 0 → 0 | 1 → 1 | 0 → 0 | 0 → 0 |
| Local videos | 4 | 0 → 0 | 0 → 0 | 0 → 0 | 0 → 0 | 0 → 0 |
| **Total** | **74** | **64 → 64** | **49 → 63** | **65 → 65** | **61 → 63** | **55 → 63** |

External metadata requires a stored catalogue identifier or a successful YouTube lookup. Art requires a stored content hash. A linked credit requires at least one primary contributor with a Wikidata ID. The channel on Big Buck Bunny is Blender. Channels are kept separate from people. The four local videos use local sources. The fictional Captain Semaphore issue has local art.

**Link scope matters.** Independent lookups with a link increased from 49 to 61. Two more *Project Hail Mary* parts share the first part's link. The 63 file links represent **43 distinct Wikidata IDs**, up from 34. The total includes 13 tracks linked to seven albums, 10 episodes linked to six shows and eight comics linked to five series. The general field comparison counts stored identity values separately from resolved album and show IDs. The coverage comparison uses both, counting each file once.

The eight added book links were [1Q84](https://www.wikidata.org/wiki/Q208971), [Alice’s Adventures in Wonderland](https://www.wikidata.org/wiki/Q92640), [Dune](https://www.wikidata.org/wiki/Q190192), [Good Omens](https://www.wikidata.org/wiki/Q1052459), [The Little Prince](https://www.wikidata.org/wiki/Q25338), [The Hobbit](https://www.wikidata.org/wiki/Q74287), [The Lightning Thief](https://www.wikidata.org/wiki/Q501514) and [The Titan’s Curse](https://www.wikidata.org/wiki/Q1140036).

## Credit and artwork detail

| Media | Distinct primary people before → after | With ID | With local portrait reference | Final role and image coverage by file |
|---|---:|---:|---:|---|
| Audiobooks | 6 → 6 | 6 → 6 | 5 → 5 | 7 authors, 4 narrators, 7 covers |
| Books | 11 → 13 | 11 → 13 | 11 → 13 | 18 authors, 2 illustrators, 18 covers |
| Comics | 11 → 11 | 2 → 7 | 2 → 6 | 8 writers and 8 illustrators, 9 covers |
| Movies | 150 → 150 | 140 → 140 | 140 → 140 | 7 each with cast, director, poster, background and logo |
| Music | 6 → 7 | 6 → 7 | 5 → 6 | 13 artists, 13 album covers, 13 lyric tracks versus 11 before |
| TV | 128 → 132 | 125 → 129 | 87 → 87 | 10 with cast, 7 directors, 10 primary images and 10 still references |

Distinct counts use stored person IDs within each type. The same person may be present in several types. The portrait measure checks the saved headshot path. It does not validate the face in the image. The movie subtitle sidecar and music lyric sidecar were attached correctly. The two video libraries have one YouTube thumbnail between them.

55 of the 63 credited files have IDs for **every exported credit**, up from 51. Eight still have some unlinked credits across *Daredevil*, *Saga*, *The Sandman*, *Spirited Away* and the *Cowboy Bebop* anime. John Romita and Fiona Staples are examples. The export also retains an existing duplicate narrator row for Ray Porter on two secondary audiobook parts. Distinct people and file counts avoid counting it twice. These checks cannot certify every individual cast role or edition.

## Speed and recovery

| Metric | Reference | Final |
|---|---:|---:|
| Median time to Ready | 119.6 s | 106.9 s |
| 95th percentile | 551.6 s | 592.8 s |
| Last file Ready | 743.6 s | 712.9 s |
| All work settled | 1,281.2 s | 1,500.4 s |
| HTTP sends across all hosts | 6,406 | 7,236 |
| Sends to www.wikidata.org | 2,923 | 3,481 |

One pair of live runs cannot establish a speed trend. The last file was ready 30.7 seconds earlier. Completing background work took 219.2 seconds longer. All 232 operations succeeded. Nine review records closed automatically, with none left pending. There were zero holds and zero outstanding operations. A Ready timestamp and a complete universe are separate outcomes. The 67 identity jobs ended with 29 Ready, 32 ReadyWithoutUniverse and six intentional RetailNoMatch results.

## What changed

- Book matching checks valid ISBN-10/13 identifiers and verifies a proposed work against its type, title or alias, author and available series position. A conflicting file or user decision still vetoes the match. When equally titled editions compete, an exact byline wins over a partial one. An identified work does not establish a specific printing.
- Album matching separates MusicBrainz release artists from recording performers. A compilation retains its album attribution without adding a fictitious person. The two music targets were *The Marshall Mathers LP* (Q153607) and the *8 Mile* soundtrack (Q274911). The audit checks the album and track credits separately.
- Comic lookups carry the [Comic Vine identifier](https://www.wikidata.org/wiki/Property:P5905) with its type. The run, issue and creator have different identifiers. A run lookup checks volume, year and publisher evidence. An imprint can be verified through a parent company. Accepting a cover year one year later than the start also requires a matching writer and publisher. The 1964 *Daredevil* run is Q128797955, volume 4050-2190. Issues 15 and 16 retain their own identifiers and the Spider-Man appearance belongs to issue 16.
- Secondary audiobook files can inherit a single confirmed link within the same work and recording. The work feed prefers the first part and the report distinguishes an inherited link from a lookup job.
- Local videos can use bounded description sidecars and skip unreadable thumbnail candidates. The YouTube channel stays separate from creator credits. The generated MP4s have no usable video frames. Frame extraction is covered by separate tests.
- Equally ranked images use a stable tie-breaker. The run report breaks out primary images, backgrounds, logos, episode stills, portraits, recording links and contributor links.
- A short provider pause delays the already configured return to a provider after a fallback succeeds. A longer pause leaves the fallback in place. Wikidata throttles during contributor searches defer the queued operation until its retry time without spending the failure budget.

## What the intermediate scans caught

| Scan | Result | Finding |
|---|---|---|
| `coverage-v1` | 74 Ready, 60 linked, 27/27 standard checks | The extended checks caught a lost *Sandman* link, two missed *Daredevil* links, a compilation placeholder listed as a person and a changed *Fellowship of the Ring* byline. |
| `coverage-final` | 74 Ready, 62 linked, 26/27 standard checks | The comic runs were correct. MusicBrainz paused during *BLOOD.* and Wikidata paused during contributor work. A second, unlinked record for Eminem made the canonical name ambiguous and suppressed credits. This scan predated the compilation, byline and retry fixes. |

The comparison tool also rejected an intentionally wrong *Good Omens* ID and a forced match for Captain Semaphore in a disposable export. No catalogue record was edited for that test.

## Verification and local evidence

The final real-provider scan passed 27 of 27 catalogue checks and the strict coverage comparison. All 43 distinct linked items were present in the captured Wikidata responses. The review checked the returned identities and types, provider identifiers, title stability, credit roles, expected additions and intentional non-matches. No existing linked contributor and role pair was lost. The detailed field diff reports 585 changes including additional metadata, group membership and credit fields.

The final solution build had zero errors and warnings. The offline run passed 30,323 tests, skipped 81 and failed one intermittent video file move undo test. The entire API project rerun on the same build passed 7,711 tests with 38 skipped. The live scan began before a further correction to the retry limit for malformed contributor jobs. That failure path did not occur during ingestion and was covered by the offline tests.

Local evidence is under `.tmp/ingestion-baseline/` for `20261213-001137-wd-stable` and `20261213-141804-coverage-accepted`. Each contains `ingestion-report.md`, `baseline-record.json` and the generated inventory. The full field diff is in `.tmp/provider-build/coverage-comparison.md`. These folders remain outside version control.

Run the checks from the repository root against the two saved exports.

```powershell
./tools/Test-IngestionCatalogue.ps1 -Record .tmp/ingestion-baseline/coverage-accepted.json -IssueCredits -EpisodeYear
./tools/Compare-IngestionCoverage.ps1 -Before .tmp/ingestion-baseline/wd-stable.json -After .tmp/ingestion-baseline/coverage-accepted.json -RequireExpandedCoverage
```
