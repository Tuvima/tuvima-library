# Cross-media ingestion audit · 12 December 2026

**People can connect titles even when the titles have no Wikidata match.** Existing credit rows demonstrate this for music. The largest missing capability is an equally reliable path from a locally identified issue or episode to a character, with the precise appearance and source preserved. See [the ingestion proposal](../proposals/2026-12-12-metadata-provider-access.md#how-titles-connect).

## Two public examples

### One performer, two roles

I ran small public Wikidata searches for exact external identifiers, then inspected the returned statements excluding deprecated ranks. No private library examples were submitted.

| Search | Result | What the statement establishes |
|---|---|---|
| MusicBrainz release group via P436, `e9585ed4-d148-3711-bbee-55a97b58325a` | [The Eminem Show, Q155339](https://www.wikidata.org/wiki/Q155339) | P175 performer → Q5608. |
| IMDb film via P345, `tt0298203` | [8 Mile, Q196665](https://www.wikidata.org/wiki/Q196665) | P161 cast member → Q5608. Film type Q11424 and TMDB movie ID 65. |
| MusicBrainz artist via P434, `b95ce3ff-3d05-4e87-9e01-c97b66af13d4` | [Eminem, Q5608](https://www.wikidata.org/wiki/Q5608) | Human Q5 with IMDb person ID nm0004896. An independent route to the person when the album lacks an ID. |

Neither work returned an explicit P1434 universe or P8345 franchise in this check. Eminem’s film cast statement had no character qualifier, so it supports the actor credit alone. A matching title also led to a [disambiguation page](https://www.wikidata.org/wiki/Q1164056). The [soundtrack](https://www.wikidata.org/wiki/Q274911) is a separate album. Require type and ID checks before accepting either a match or a relationship.

### A guest character in a specific issue

[Grand Comics Database issue 20048](https://www.comics.org/issue/20048/) identifies Spider-Man in *Daredevil* (1964 series) #16, published in May 1966. The public Wikidata search `haswbstatement:P11308=20048` returned zero results at test time. That is an identifier miss. It cannot establish the absence of an appearance or of an item indexed another way. [Spider-Man Q79037](https://www.wikidata.org/wiki/Q79037) returned 16 non-deprecated P1441 statements in the public sample. A character’s reverse list is not an exhaustive issue catalogue.

- The [active reconciliation configuration](../../config/providers/wikidata_reconciliation.json) labels [P1190](https://www.wikidata.org/wiki/Property:P1190) as `gcd_id`. That is Universal Decimal Classification. [BridgeIdHelper](../../src/MediaEngine.Providers/Helpers/BridgeIdHelper.cs) builds a reverse map from those labels. Use separate [P11308 issue](https://www.wikidata.org/wiki/Property:P11308) and [P3589 series](https://www.wikidata.org/wiki/Property:P3589) mappings in the proposed change. Validate the whole path through request normalization, search and candidate acceptance in both repositories.
- [P5905](https://www.wikidata.org/wiki/Property:P5905) covers several Comic Vine object types. Keep the resource type with the number and test the provider-to-Wikidata representation. The [comic processor](../../src/MediaEngine.Processors/Processors/ComicProcessor.cs) and [Comic Vine configuration](../../config/providers/comicvine.json) supply issue details and creators. I found no equivalent character list extraction there for ComicInfo Characters or Comic Vine character credits. No authenticated Comic Vine response was tested.
- [Current storage](../../src/MediaEngine.Storage/Schema/schema.snapshot.sql) requires `fictional_entities.wikidata_qid` and `fictional_entity_work_links.work_qid`. A series ID cannot stand in for the missing issue. Support a local work and a source-specific character identity before linking either to Wikidata. This example tests the evidence gap, not an implemented comic import. Review redistribution and access terms independently before enabling any new source.

## Recent library

Read-only aggregate queries on the configured server used the same file exclusions as the [provider baseline](2026-12-12-provider-checks.md). Group by owned work for books, audiobooks and movies, and by root show or album for TV and music. Exclude private View items, Vault and orphans. No scan or data changes. The running build predates the latest local ingestion changes.

| Kind | Titles | At least one eligible person | At least one person with QID | Canonical item QID | Narrative root | Character evidence |
|---|---:|---:|---:|---:|---:|---:|
| Movies | 6 | 6 | 6 | 6 | 3 | 1 |
| TV shows | 3 | 3 | 2 | 2 | 0 | 1 |
| Albums | 42 | 40 | 40 | 0 | 0 | 0 |
| Books | 25 | 25 | 25 | 21 | 21 | 9 |
| Audiobooks | 28 | 28 | 28 | 10 | 6 | 4 |
| **Total** | **104** | **102** | **101** | **39** | **30** | **15** |

- A title counts once per column. Join `primary_person_media_credits` by asset and count distinct titles. Person QID measures the linked person record. It does not prove each source credit itself supplied an identifier. Search canonical values across the asset, edition, work and applicable parent for `wikidata_qid` and `narrative_root_qid`. A series, franchise or Universe can be a narrative root. Count a title with character evidence only when its canonical item ID joins to a character through a stored appearance, first appearance or portrayal. These are evidence counts, not verified accuracy or Dashboard visibility.
- **63 titles** with eligible credits lacked a canonical item QID. Across all titles, 144 distinct person records appeared in the credit view, 143 with a QID. Two person records linked different media kinds, both books and audiobooks. Seven character records were shared between those kinds. Six connected at least one pair of different canonical item IDs. These counts cannot establish how many other overlaps should exist. No music–film credit pair was observed in this sample.
- The database contained 306 character records, 356 fictional entity–work links of all kinds, eight performer links and 910 entity relationships. Large graph counts do not measure useful cross-media navigation. Only a subset intersected the owned catalogue through the joins above.
- **Music needs a separate investigation.** 34 of 42 albums had a MusicBrainz release-group ID, but none had a canonical item QID in this query. The [normal bridge](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeResolutionRules.cs) uses MusicAlbum scope. Declaring MusicTrack in configuration does not execute a second track pass. Trace identifier selection, provider outcome, evidence rejection, parent write and readback separately before attributing these misses to Wikidata. Local tags and recording credits remain useful.
- In the credit view eight albums had a narrator role. This is a reason to inspect source-tag mapping, not proof of incorrect credits. TV had no stored episode-credit rows at audit time. Do not infer a guest cast from show-wide credits.
- Other videos were outside the public matching sample. There were no owned comics in the catalogue sample. This audit cannot establish real-world issue coverage.

## Percy Jackson shelf discrepancy

**Confirmed stored split and conflicting matches.** The configured library was queried read-only. The five owned books share one canonical series string, *Percy Jackson and the Olympians*. Two active Books ContentGroups exist. The three-book shelf has the label *Percy Jackson & the Olympians*, series and universe Q213167 and no local rule hash. The two-book shelf has the local rule hash and no series or universe ID. Neither a locked placement nor a hydrated Q213167 manifest was present for this sample. A shared universe field alone cannot verify each book.

[Home](../../src/MediaEngine.Application/Display/DisplayComposerService.cs) builds its series cards [by collection ID](../../src/MediaEngine.Application/Display/DisplayCardBuilder.cs). [Books → Series](../../src/MediaEngine.Web/Components/Browse/BrowseQueryBuilder.cs) selects the series field for [grouped browse](../../src/MediaEngine.Web/Components/Browse/MediaBrowseShell.Loading.cs). The different keys explain the reported counts. [Shelf lookup](../../src/MediaEngine.Providers/Services/CollectionAssignmentService.cs) checks series ID and media family, then a provider key where present. The saved groups share neither key. This explains why both can persist. The original order of writes is unknown. No live browser replay or library change was made.

| Number | Intended book | Saved shelf | Current finding | Candidate work after verification |
|---|---|---|---|---|
| 1 | The Lightning Thief | Linked | Correct work and position pair | [Q501514](https://www.wikidata.org/wiki/Q501514) |
| 2 | The Sea of Monsters | Local | The displayed title is right but the ISBN bridge points to The Demigod Files | [Q901384](https://www.wikidata.org/wiki/Q901384) |
| 3 | The Titan’s Curse | Linked | Correct work and position pair | [Q1140036](https://www.wikidata.org/wiki/Q1140036) |
| 5 | The Last Olympian | Local | No canonical work QID. File and catalogue agree with [Disney](https://books.disney.com/book/percy-jackson-and-the-olympians-book-five-the-last-olympian/) | [Q2077641](https://www.wikidata.org/wiki/Q2077641) |
| 7 | Wrath of the Triple Goddess | Linked | A text match supplied [The Ultimate Guide](https://www.wikidata.org/wiki/Q10348513) as title and ID | [Q124328485](https://www.wikidata.org/wiki/Q124328485) |

For book 2, [Disney’s record](https://books.disney.com/book/percy-jackson-and-the-olympians-book-two-the-sea-of-monsters/) gives 1423103343 and 9781423103349 for *The Sea of Monsters*. The [Wikidata edition](https://www.wikidata.org/wiki/Q126719798) lists the same ISBNs but points via P629 to [The Demigod Files](https://www.wikidata.org/wiki/Q3235370). That work is an **unnumbered** member of the same series. Even a correct author and series plus an exact ISBN can hide a wrong work. Do not count two ISBN representations as two votes.

For book 7 the local title is generic. The Apple title and [independent ISBN record](https://catalog.wake.gov/OverDrive/8570727d-47a5-4075-888a-3af87b65f90a/Home) support *Wrath of the Triple Goddess*, 9781368107648. That book can also be [second in the Senior Year Adventures](https://books.google.com/books/about/Percy_Jackson_and_the_Olympians_Wrath_of.html?id=qMTvEAAAQBAJ). Keep positions paired with their respective series. Only books 1 and 3 had explicit stored series-placement pairs. All five candidates have positioned P179 statements matching the [series P527 list](https://www.wikidata.org/wiki/Q213167) and the [author’s bibliography](https://rickriordan.com/series/percy-jackson-and-the-olympians/). Use these discrepancies to design a fresh-import regression test. The book files were not opened to verify their contents.

**Isolated rehearsal.** An in-memory SQLite model used the five positions, two shelf keys and one label above. Grouping by key yielded 3 + 2, grouping by label yielded 5. The simulated update required independently accepted work IDs and unique main-sequence positions. No changes occurred without those IDs. With the five candidates supplied, three rows changed, one shelf had five books at 1, 2, 3, 5, 7, a repeated update touched zero rows and a sample progress reference survived. A same-name unverified group, locked placement, TV family and unpositioned companion stayed separate. Rollback restored the initial rows. This historical simulation started with chosen identities. It cannot explain the original write sequence or prove that ingestion selected the right works. WP13 requires reproduction through the real ingestion paths from an empty test database. No repair of the existing library is planned.

## Checks and limitations

An in-memory SQLite probe loaded the exact `primary_person_media_credits` view from the schema snapshot over minimal synthetic tables. It gave the album artist and film actor different display names with the same QID. Both pointed to one person with distinct roles. A conflicting explicit QID did not fall back to a name. Two name-only candidates with identical names both received the same ambiguous credit. A metadata claim with `is_current = 0` and no current replacement also produced a credit. These last two cases expose false-link risks in the SQL projection. No duplicate display names were found among the credited people in the sampled library.

Repeat those cases through both the view and [PersonCreditSql](../../src/MediaEngine.Storage/PersonCreditSql.cs) before shipping a fix. Include a verified claim replaced by a correction, a shared pseudonym, a feature artist on only one song, a group member with no independent credit, an episode guest and restricted content. The SQL probe did not exercise the full Dashboard or prove a real false attribution.

**100 selected existing offline tests passed** on the prebuilt QA assemblies. The suites covered Domain (35), Storage (13), Providers (19), Application (3) and API (30), including universe selection, credited people, fictional entities, relationship population and spoiler policy. They do not exercise the newly proposed ingestion changes. The public requests, read-only audit and synthetic SQL checks were separate experiments.
