# Where the catalogue lacks links and credits

13 December 2026 · [Ingestion verification](2026-12-12-wikidata-reliability.md) · Final live scan `20261213-001137-wd-stable`

[Follow-up results](2026-12-13-ingestion-coverage-results.md) compare this reference with a new catalogue after the matching and retry changes.

## What the counts mean

All 74 files were usable. **49 files had a Wikidata ID, representing 34 distinct IDs.** An ID may belong to an album, show, comic run or written work. Of those 49 files, 28 had a direct work QID. The other 21 were music and TV files with a resolved identity. The 14 private View files and four sidecars are outside these counts.

The table counts files. Provider metadata means a saved catalog identifier from Apple Books, MusicBrainz, Comic Vine, TMDB or TheTVDB, or a recorded successful YouTube lookup. It does not require every descriptive field. A local filename ID alone does not count. Artwork means any stored image with a content hash, including a parent cover. Credits means at least one entry in the exported people list. A person QID is a separate check on whether any of those credits links to Wikidata.

| Type | Files | Provider metadata | Wikidata | Artwork | Credits | At least one person QID |
|---|---:|---:|---:|---:|---:|---:|
| Audiobooks | 8 | 7 | 5 | 7 | 7 | 7 |
| Books | 19 | 18 | 10 | 18 | 17 | 17 |
| Comics | 9 | 8 | 6 | 9 | 8 | 2 |
| Movies | 8 | 7 | 7 | 7 | 7 | 7 |
| Music | 14 | 13 | 11 | 13 | 12 | 12 |
| TV | 11 | 10 | 10 | 10 | 10 | 10 |
| YouTube library | 1 | 1 | 0 | 1 | 0 | 0 |
| Local videos | 4 | 0 | 0 | 0 | 0 | 0 |
| **Total** | **74** | **64** | **49** | **65** | **61** | **55** |

## Accounting for all 25 absent results

- **Six intentional misses.** The [test definitions](../../src/MediaEngine.Api/DevSupport/DevSeedEndpoints.cs) include the Hartwell-Smythe book, the Clockmaker audiobook, Captain Semaphore #404, Chronicles of the Titanium Orchard, Nebula Teacup Waltz and Department of Clockwork Rain. All six had no provider match or linked people. Only Captain Semaphore retained artwork. Keep these as tests against false positives.
- **Five videos.** The course has three local lessons. Sample Talk has an ID in its filename but lives in the local Videos library, which [does not request YouTube data](../../src/MediaEngine.Ingestion/Pipeline/Parts/VideoHints.cs). Big Buck Bunny had a successful YouTube lookup, a title and a thumbnail. None of the five ran a Wikidata job. Support local artwork, frame extraction on real videos, and sidecar descriptions. Capture the uploader as a channel when available, without assuming they created the work. The generated MP4s have no usable frames.
- **Two audiobook parts.** All three parts of Project Hail Mary share a work in the test database. Only part one has an identity job and Q106852836. Resolve the display and reporting link through the recording for the other parts, preserving the original job count. Avoid two extra calls.
- **Eight books.** 1Q84, Alice’s Adventures in Wonderland, Dune, Good Omens, Le Petit Prince, The Hobbit, The Lightning Thief and The Titan’s Curse all have Apple Books IDs and artwork. Each logged an ambiguous retail match and failed its Wikidata lookup. Seven have locally extracted ISBNs with valid checksums. Alice is the exception. [Text fallback](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeResolutionSettings.cs) and [sibling reuse](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeJobRules.cs) currently require a confirmed retail match. An ambiguous edition can therefore block an otherwise identifiable novel. Validate the ISBN against edition data, follow the edition to its work and verify the original title or aliases, creator and type. Check independently confirmed audio variants for Dune and The Hobbit and the series manifest and position for the two Percy Jackson books. Preserve the existing block on conflicting evidence. An ISBN checksum alone is insufficient.
- **Two comics.** Daredevil (1964) #15 and #16 have Comic Vine issue and volume IDs, art, credited creators and issue-specific characters. The candidate Q97380216 was Daredevil: Yellow. The run correctly rejected it. The lookup used a series-name key despite the parent having the volume ID. Carry that ID, start year and publisher into the run lookup. Use a run-scoped link only when verified. Preserve individual issue art, titles and appearances.
- **Two songs.** Stan and Lose Yourself both had recording IDs and passed MusicBrainz matching. Both album candidates failed [artist or release validation](../../src/MediaEngine.Providers/Helpers/MusicAlbumIdentityEvidence.cs). The archived Wikidata P436 release-group IDs matched the local ones exactly. The Marshall Mathers LP (Q153607) credits Eminem while Stan carries two track artists. The 8 Mile soundtrack (Q274911) credits Various Artists while Lose Yourself credits Eminem. Separate track performers from release credits and check the recording's membership in that release group. Keep checks for conflicting release IDs. A verified album link does not prove a song-level Wikidata match.

After excluding the controls, videos and duplicate audiobook parts there are **61 independently processed files with provider matches, 49 linked and 12 unresolved**. The 61 are not distinct creative works.

## What would improve the library most

1. **Resolve the eight books and two albums using evidence already available.** Test same-title works, translations, conflicting ISBNs, remasters and compilations. Preserve ambiguity whenever independent evidence conflicts.
2. **Make credits navigable.** Good Omens already contains Neil Gaiman and Terry Pratchett separately at file level but has a combined work byline and zero people. Stan has two MusicBrainz artist IDs and a combined artist field but zero people. Keep structured contributors separate through import, including primary versus guest roles. Reuse provider creator IDs for comic credits. Six real comics have named people without any person QID. Try to link those people independently of the issue's Wikidata result.
3. **Track completeness at the right level.** All 63 real files in the six main media categories had some artwork. Check the desired image type separately for posters, backdrops, episode stills, album covers and portraits. The live comparison changed artwork hashes for 15 files. Validate image selection and stability as well as presence. Check role coverage and unique credits, and count media, recording and series links separately.

## Evidence

The read-only analysis used the final run's `baseline-record.json`, `ingestion-report.md`, `engine-console.log`, captured provider responses and isolated SQLite store under `.tmp/ingestion-baseline/20261213-001137-wd-stable/`. No live library changes or additional provider calls were made.
