# Book metadata quality and provider eligibility

**Status:** Current · **Reviewed:** 2026-12-30 · [Reading across devices, WP4–6](../specs/reading-across-devices.md) · [Existing provider plan](../proposals/2026-12-12-metadata-provider-access.md)

## What the sample tells us

Keep the existing identification chain while measuring its gaps. A correct work link does not tell us which edition a reader owns. Cover selection, page count, duration and the reader-facing synopsis each need their own evidence. A provider that finds the author does not thereby earn priority for the jacket.

The unchanged Engine at `17d5c03df` ingested 13 generated items. A fresh replay with the same responses and locally available tools settled with all 13 Ready, no pending reviews and zero unrecorded requests. The recorded run took 244.7 s with 135.1 s to the 95th percentile Ready mark. The local replay took 215.4 s and 98.9 s respectively. These runs differ in network and tool setup, so the times do not measure an optimization. The original recording logged 848 HTTP sends across the whole run. A separate replay missed a tool download and was excluded. Read build identity from the executable used, since the baseline exporter also observes the checkout at export time.

| Field | Observed control | Decision for this sample |
|---|---|---|
| Work identity | 4 correct of 4 labeled positives, 5 correct abstentions for invented works, 3 unverified links and 1 missing link | Preserve both adjacent volume identities. No new work link may be inferred from the series. |
| Edition identity | No edition QID on any of 13 | A work QID or a matching jacket is insufficient for edition-specific claims. |
| ISBN | 1 of 3 labeled positives present, 3 of 3 expected abstentions | Check the two publication-page cases against the candidate. Never count an identifier in a list of unrelated books as a match. |
| Covers | 8 primary images with stored hashes. Canonical URL winners were Apple on six, Comic Vine on one and TMDB on one. The stored image source on the seven reading/listening items was generic. | Separate URL attribution from proof of the downloaded image's provenance. Five synthetic titles lacked artwork. |
| Genres | 5 files with terms. Four included an expected broad subject. One needs review and eight lacked a term. | Treat a plausible subject as a screening result only. The export lacks per-term provenance. |
| Length | One page-count value on the comic. Neither one-page PDF had a count. Neither timed fixture establishes the length of the real commercial edition. | Require one page per generated PDF. Compare actual recording duration against the matching narration or cut with consistent units. |
| Synopsis | 7 present, 6 missing. Six winning descriptions came through Wikidata reconciliation and one through Apple. | One in-body bestseller mention needs context. No standalone ranking or purchase prompt was detected. These paragraphs are not verified spoiler-safe summaries. |

For visual review, match stored artwork to the exported primary hash. Seven reading/listening images were inspected at 175 pixels wide. Their visible titles or issue numbers agreed with the intended work. The two series jackets emphasized the series over the volume name. One novel had a film promotion on the jacket. Five portrait book images ranged from 1,425 to 3,075 pixels wide. The square audiobook cover was 2,475 pixels wide, the comic 400. Dimensions alone do not prove clarity at detail size, exact edition, language or narrator. Keep the existing embedded and folder artwork precedence. Review the full-size crop, language, printing, narration and edition before changing a preferred cover. The abridgement and cut are filename controls, not actual recordings of those versions.

## Paired evidence replay

The two builds needed different searches. The initial candidate replay missed four requests. A fresh recording then missed four control requests. Neither incomplete replay counts. For the comparison, use the fresh recording plus any requests present only in the control recording. The resulting 1,008 entries contain real provider responses. No missing answers were synthesized. Run each binary against that same read-only set, then reverse the order. The archived binaries came from `17d5c03df` and `c42514ca0` before the later first-import source fix. The baseline command reports the checkout at launch, which moved while these copies ran.

| Measure | Control, first and repeat | Candidate, first and repeat |
|---|---|---|
| Ready, pending reviews, replay misses | 13/13, 0, 0 both times | 13/13, 0, 0 both times |
| Correct ISBN, expected abstentions | 1/3, 3/3 | 3/3, 3/3 |
| Correct labeled PDF page counts | 0/2 | 2/2 |
| Work links, expected abstentions, series positions | 4/4, 5/5, 3/3 | 4/4, 5/5, 3/3 |
| Apple requests | 18, 18 | 22, 22 |
| Total seconds | 208.2, 206.3 | 229.1, 234.5 |
| 95th percentile Ready seconds | 108.4, 93.2 | 122.7, 121.1 |

Both focused comparators passed in both orders. The full comparison reported eight expected additions on repeat. Two recovered ISBNs appear both as values and identifiers. The other additions are an edition label, an original title and two page counts. The scanned fixture only establishes its size, with no OCR. Neither build established any of the 13 edition QIDs. Cover, genre and synopsis counts did not improve. Presence is still unverified quality.

The first full comparison also flagged the parent subject and identifier on two adjacent volumes. All four stores had the same underlying Wikidata subject claims. Only the first control marked those claims superseded. The repeated control retained them too. Investigate parent refresh ordering separately. Do not infer a title-specific encounter from a series subject.

Both candidate runs took longer. Individual items moved in both directions and concurrent local builds affected these timings. Profile the four additional Apple requests and queue delays on an idle host before claiming performance parity. Keep the current providers.

The standalone replay after the source fix took 204.6 seconds, with 91.8 seconds to the 95th percentile. It settled all 13 without review or misses. Both ISBNs, the original title and edition now attribute the winning value to the local processor. The same series difference recurred in reverse. The two volume refreshes were replacing the same parent subject snapshot, so whichever ran last could erase the other’s evidence. Route book and audiobook subjects and their companion identifiers to the individual work along with existing narrative locations. This affects future scoring. It does not delete historical series data or turn a topic into a character appearance.

Two independent replays after the subject fix used the same 1,008 recorded answers. Both reached 13 of 13 Ready with no missed requests, pending reviews or comparable differences. They took 198.5 and 204.5 seconds, with Ready at the 95th percentile in 96.6 and 90.7 seconds. Both retained all three subject labels and corresponding IDs on the intended volume alone. The neighboring volume inherited none. This checks isolation on the sample. It does not measure broader subject accuracy.

## Reproduce a comparison

1. Follow [the focused generator](../../tools/New-EditionQualitySample.ps1) using fresh generated files and isolated stores. Validate the unchanged build before rebuilding. Keep the generated sample identical for both replays. Record its hashes privately. Use locally verified tool binaries to avoid unrelated downloads.
2. Run `node tools/edition-quality.mjs <before-run> <after-run>` and `node tools/book-provider-quality.mjs <before-run> <after-run>` on two settled replays of one recording. The first checks known labels and coverage. The second lists changed fields and their winning sources for manual review. Check the baseline comparison and each private ingestion report for full value changes, requests, reviews and timing. Retain only sanitized results. Any missed request makes a comparison incomplete. Refresh permitted fixtures and rerun both builds before drawing conclusions.
3. On the same 13 cases, record correct, wrong, missing and unresolved counts per field and source. Include source eligibility, storefront, format and version. Keep unknown cases visible. For each changed image compare both tile and detail views. Compare changed synopsis text for subject, language, sales claims, endorsements and purchase prompts. Keep source text and manual overrides intact. Never publish raw provider text, responses, local paths or artwork with the report.
4. Run the existing full-catalogue gates separately. Exercise the provider adapter tests for edition and storefront evidence, timeouts, quota backoff and missing credentials, and the priority cascade tests for promotional copy. The focused sample alone cannot pass a release.

## Public edition spot check, 30 December 2026

Manual review of ten public listings across three print targets. These are bibliographic observations, separate from the generated ingestion fixtures. The two [Disney paperback ISBNs](https://books.disney.com/content/uploads/2014/11/Magnus-Chase-Bk1-DG-%C6%92.pdf#page=16) identify adjacent volumes for this check only. No store API was enabled. The Apple label in this file names the control family and refers to its public storefront. No provider responses, covers or excerpts are included.

| Print target | Google Books | Open Library | Interpretation |
|---|---|---|---|
| [Dune, 9780441013593](https://www.penguinrandomhouseretail.com/book/?isbn=9780441013593) | [704](https://books.google.com/books/about/Dune.html?id=saONEAAAQBAJ) | [617](https://openlibrary.org/books/OL23126473M/Dune) | Publisher lists 704. Review the discrepancy. Counted pages can differ from numbered pages. |
| The Lightning Thief, 9780786838653 | [400](https://books.google.com/books/about/The_Percy_Jackson_and_the_Olympians_Book.html?id=tQnv0QEACAAJ) | [416](https://openlibrary.org/books/OL42476783M/The_Lightning_Thief) | Both list the expected ISBN. No independent length label. |
| The Sea of Monsters, 9781423103349 | [304](https://books.google.com/books/about/The_Percy_Jackson_and_the_Olympians_Book.html?id=Y39JAQAAIAAJ) | [279](https://openlibrary.org/books/OL8493330M/The_Sea_of_Monsters) | Hold length. Google's fantasy and mythology subjects appear alongside a confectionery classification. |

**How to use the evidence**

Each field uses all three targets as its denominator. Accepted means the field passed that specific screen. A plausible subject is a screening result only. Rejected means a conflict or a failed content check. A missing value was checked and absent. Uncertain values lack sufficient evidence. Unobserved means the source was never assessed for that target. No result here changes provider approval.

- Reproduce the comparison with `node tools/compare-book-editions.mjs engineering/validation/book-edition-observations.json`. Google and Open Library each expose all three targeted ISBNs in this hand-selected sample. They disagree on every length. Only one has a publisher label. This cannot measure search recall. The print format follows the publisher's ISBN allocation.
- [Hardcover's series listing](https://hardcover.app/series/camp-half-blood-chronicles) places both Percy Jackson volumes correctly. Use it as a candidate for ordering. The work summaries do not identify these printings. [Apple's ebook](https://books.apple.com/us/book/dune/id597944491) and [Hardcover's work page](https://hardcover.app/books/dune) both display 528 pages. Neither supplies the print length. Both promote the novel in their opening copy. Google's film promotion also needs review before using it in a movie-style teaser.
- [Wikidata Q190192](https://www.wikidata.org/wiki/Q190192) contains multiple Open Library work identifiers. Keep work links separate from edition identifiers. No independent edition bridge or verified jacket was established in this comparison. Keep the existing artwork priority. A thumbnail URL earns no quality credit.
- For future authorized observations, record the source and sample ID once per run. Use checked ISBN-13, format, optional verified work QID, volume number and length. Mark jackets reviewed only after comparing the exact printing and inspecting the title at 175 pixels. Record intrinsic dimensions separately. A synopsis needs both an editorial and a spoiler check. Missing evidence remains unverified. Use separate runs for regions, translations and narrators.

## Local checks added after the spot review

Provider order and external access stay unchanged. These checks run on ordinary scoring and enrichment. No library-wide refresh or automatic rewrite of existing manual choices is required.

- **Jackets.** A series is insufficient evidence for a book, recording or issue jacket. Check both a child with no cover and one with its own image. For newly retrieved jackets, decode before caching. Test incomplete downloads, tiny pixels, extreme banners, square audio jackets and landscape books. On an ordinary refresh prefer the sharper of two sizes of the same Apple image and crop. An explicit rematch follows its existing selection rules. Earlier stored images are not rescanned.
- **Descriptions.** Score the provider text separately from the original evidence. Check promotion-only, wrapped HTML, mixed story and sales copy, narrative uses of marketing words and user or file descriptions. The cleanup recognizes selected English patterns. It cannot certify spoiler safety or infer a summary.
- **Wikidata.** Check generic and typed ISBNs, stale retained rows, conflicting local evidence, equivalent ISBN-10 and ISBN-13, deprecated claims and ambiguous candidates. For books with a valid ISBN the existing linked-edition lookup can check up to 25 distinct live records in a batch. Skip larger lists. Require complete results, a single typed match, consistent identifiers and no contradictory parent link before using its edition ID or borrowed identifiers. Keep the work ID separate. Other media retain their previous limits.
- **Replay.** Run `node --test tests/build/book-provider-quality.test.mjs tests/build/edition-quality.test.mjs` before comparing generated runs. The offline report flags repeated primary hashes across the fixture, upscaling at 175 pixels and extreme shapes. A flag calls for inspection. It proves neither a bad cover nor an edition identity. Changes in secondary descriptions and edition claims remain visible even when the primary description and work ID stay fixed.

## Published ebook checks

Use `./tools/New-EditionQualitySample.ps1 -PublishedEditions -Destination .tmp/published-books` on a fresh path. Follow the recording and comparison steps above with that folder as the sample root. Both reports recognize the exact ten-file inventory. They reject mixed samples, changed input inventories and incomplete replays. Keep keys, answers and generated books private.

The [labels and publisher references](../../tools/published-editions.json) describe US English ebooks. The files contain generated metadata and no book text. Five embed an ISBN. Five put a print ISBN before the ebook ISBN on a copyright page. The sample includes adjacent volumes, English translations of Japanese novels, a collection, names shared with films or music and two titles by each of several authors. The earlier 13 fixtures regenerate byte for byte.

Check each work against its Wikidata item. For a labeled edition, verify the edition type, ISBN and parent work independently against the publisher listing and Wikidata. For example, [the novel](https://www.wikidata.org/wiki/Q106852836) and [the ebook](https://www.wikidata.org/wiki/Q107545754) for Project Hail Mary have separate identities. Thirteen edition links put the book beyond the previous limit. Five of the ten ebooks have verified edition labels. Across the other five works, a separate check of 33 linked records found no matching ISBN-13. Leave those cases open to new evidence.

The ten work IDs and ebook ISBNs matched on the control and candidate captures. Edition matches rose from four to five. Six jobs reached Ready and four reached ReadyWithoutUniverse. A correct work ID alone does not certify Lens coverage. The stored covers were distinct and at least 175 pixels wide. No visual check established the exact printing. All ten had genres and descriptions. Two descriptions triggered the sales language screen. The follow-up targets complete sentences about copies sold and time on bestseller lists. Verify the source claim survives and review spoiler safety separately.

No page count won on these EPUBs. Of the five exact Wikidata editions with page counts, three agreed with the publisher and two differed. Preserve measured local lengths and keep these observations out of automatic scoring. Reflowable pagination can vary. The comparison tool accepts normalized Wikidata observations only for edition-level length credit when the work, edition, ISBN and format agree.

An early fixture lacked a copyright label and the runner reported an inventory change. Exclude that run. Two preliminary comparisons missed Wikidata batches. The missing public responses were recorded with the existing answer store. The final comparison used one fixed set of 600 answers, with the candidate recording first and additional requests from the control and supplemental batches. Never substitute fabricated answers or compare across recordings.

Both final offline replays settled with ten unchanged inputs, zero missed requests, zero pending reviews and the same six Ready and four ReadyWithoutUniverse outcomes. The preserved control binary came from `bd546835a`. The candidate used the runtime changes in `b8878574e`. Both reports display the checkout revision at export. Elapsed times were 243.2 and 231.1 seconds respectively, with concurrent local checks. These are not performance benchmarks.

Both focused comparisons passed. The full Engine comparison correctly reported four changes. Project Hail Mary gained its edition ID in the winning value and external identifiers. Its description and the Children of Dune description lost sales statistics. Sales flags dropped from two to zero. No other comparable field changed. This sample cannot predict coverage for other languages, regional editions, narration or books without identifiers.

## Ebook ISBNs and Wikidata editions

In the 30 December check, all ten files supplied the expected ebook ISBN. All ten had an accepted retail match with ISBN and title evidence. Apple can answer an ISBN lookup without repeating the ISBN in the payload. That lookup does not establish a Wikidata edition identifier.

Five books had an exact Wikidata edition link in the winning file metadata. The other five also matched their works. For those five, the union of the work's edition list (P747) and the reverse edition-of search (P629) gave the following results.

| Work | Linked records | With an ISBN | Matching ebook number |
| --- | ---: | ---: | ---: |
| Dune Messiah | 11 | 9 | 0 |
| Children of Dune | 5 | 5 | 0 |
| Norwegian Wood | 7 | 7 | 0 |
| Kafka on the Shore | 8 | 7 | 0 |
| The Left Hand of Darkness | 4 | 3 | 0 |

The reverse search added two records for Kafka on the Shore. Direct statement searches for ISBN-13 (P212) and ISBN-10 (P957) used individual queries with compact and hyphenated numbers. They recovered the five known edition IDs and no additional matches. Check a known positive with every search method. A combined search missed even the controls and was discarded. Future catalog updates or different identifier punctuation may change the result.

The published sample's `editionCoverage` in `tools/edition-quality.mjs` distinguishes a correct work and ISBN, a verified Wikidata link, a lost known link, a fixture without a reference ID and a new candidate needing verification. Keep the raw edition counts for comparison. Review new candidates against the actual work, ISBN and format before updating labels. Preserve the local edition and its references when an external link is absent.

## Standalone titles and Lens

The four books that finished without Universe enrichment all matched the intended work. The file started the job, but the character and setting lists lived on the individual work. The previous worker also required a parent narrative world. Check both the work's own lists and the links created for that work when repeating the published ebook comparison.

| Title | Direct evidence in the recording | Expected result |
| --- | --- | --- |
| Project Hail Mary | Seven characters, seven settings, five subjects | Ready with direct links |
| Kafka on the Shore | One setting | Ready with a direct link |
| Beloved | One subject | ReadyWithoutUniverse |
| Norwegian Wood | One subject and an adaptation link | ReadyWithoutUniverse |

Count distinct item identifiers per relationship on the work. Reverse statements and related titles can add more rows during harvesting. A subject or an adaptation alone cannot establish an appearance. No title needs an invented parent universe.

For an accessible, matched copy outside Vault, check the unrestricted Lens view for the title's labeled characters, settings and subjects. Confirm that these facts have no placement, create no encounter or recap event and stay out of protected views. A work identity change, review flag or edition-only match must suppress uncertain context. The checks in PrivateWorldTests and FictionalEntityWorkerTests use local fixtures and require no live service.

### Additional Lens context

For a profile allowing all spoilers, also check the title's explicit period, genre, fictional universe, franchise, series, source work and derivative works. Use the direction recorded on the title. A derivative work does not prove a scene alignment. A series name without its matching Wikidata identifier and label is insufficient. Review flags, conflicts and mixed providers must suppress scalar pairs.

On the ten published fixtures, the title query returned 78 direct references across the sample, up from 41 before adding those relationships. Count a link once, excluding the inverse. Norwegian Wood gained a derivative work and genres. Beloved gained genres. Neither title had evidence of characters or settings on the work. Both correctly remained ReadyWithoutUniverse. Check this separately from successful ingestion and from spoiler-safe encounters.

## Verifying ebook page counts

Run `node tools/verify-ebook-pages.mjs <completed-run> [provider-answers-folder]` on the published sample. For a replay, pass the recording used by that replay. The tool reads the local Wikidata responses offline and reports only fixture identifiers, publisher page counts and comparison outcomes. It neither adds a provider nor changes a file or the catalog.

Check the ebook ISBN in each [publisher listing](../../tools/published-editions.json) before accepting an updated reference. Other formats on the same page can have different lengths. Compare the edition's work (P629), ISBNs (P212 and P957), distribution format (P437) and unqualified page count (P1104). A work-level number cannot verify an unidentified edition.

| Result | Evidence from the published ebook sample |
| --- | --- |
| Agrees | Foundation (320), The Martian (400) and Project Hail Mary (496) |
| Check format | [I, Robot](https://www.wikidata.org/wiki/Q137531283) carries the ebook ISBN but specifies [paperback](https://www.wikidata.org/wiki/Q193934). Withhold the count. |
| Conflict | [Beloved](https://www.wikidata.org/wiki/Q139898705) specifies [ebook](https://www.wikidata.org/wiki/Q128093) and 291 pages. The [publisher](https://www.penguinrandomhouse.com/books/117647/beloved-pulitzer-prize-winner-by-toni-morrison/9780307388629/) gives 352 for that ISBN. Leave the count unresolved. |
| No reference | Five verified ebook ISBNs lack an independently labeled Wikidata edition. Keep those publisher counts as test references only. |

Agreement concerns the published edition. An EPUB's displayed page count still depends on layout. Preserve measured pagination, progress and device locations.

## Provider review

Apply DEC-497 separately to access, cost, attribution, caching, editing, redistribution, device copies and hosted use. This is an engineering eligibility screen. It grants no access, confirms no commercial license and changes no provider settings. A key held by an individual cannot establish project permission. The comparison above measures the existing chain. No live Hardcover, Google Books, Kobo or Audnexus comparison was authorized, so their field scores remain **unmeasured**.

| Source | Feasibility and evidence required |
|---|---|
| Apple Books | Retain as the existing comparison source. [Search API guidance](https://developer.apple.com/library/archive/documentation/AudioVideo/Conceptual/iTuneSearchAPI/) ties promotional materials to promotional display and store links. Obtain explicit scope for book covers, synopsis edits, retention and delivery before extending use. An accessible image URL is insufficient. |
| Wikidata | Continue work relationships and identifiers. [Licensing](https://www.wikidata.org/wiki/Wikidata:Licensing) distinguishes structured data from other text. Check linked article and artwork licenses independently. |
| Hardcover | First candidate for series, editions and upcoming volumes. [API guidance](https://docs.hardcover.app/api/getting-started/) describes personal credentials and backend restrictions. No evidence here authorizes a shared token, redistribution or persistent commercial catalog use. Confirm scope, terms and capacity first. |
| Google Books | First candidate for ISBN gaps. [Identification](https://developers.google.com/books/docs/v1/using), [Books terms](https://developers.google.com/books/terms), [general content restrictions](https://developers.google.com/terms) and [branding](https://developers.google.com/books/branding) raise separate questions for paid use, permanent records, caching, modification and attribution. Hold until these uses are cleared. |
| Open Library | Current configuration supports lists. [API policy](https://openlibrary.org/developers/api) favors limited interactive discovery over bulk backends. Assess permitted dumps or an explicit arrangement for editions. [Licensing](https://openlibrary.org/developers/licensing) flags possible third-party rights. |
| Kobo | Evaluate an authorized feed only. [Service terms](https://authorize.kobo.com/terms/termsofuse) restrict automated collection and database reuse. Library-to-reader synchronization gives no storefront permission. |
| Audnexus | Keep disabled. [Project documentation](https://github.com/laxamentumtech/audnexus/blob/develop/README.md) describes upstream Audible data and regional variation. Verify upstream rights to narration metadata and images separately from software licensing. |

When a source is eligible, compare it alone against the control, then combine eligible sources. Use the existing field priorities and claim evidence. Hold a change with unexplained identity drift, lost local data, increased false matches or unresolved permissions. No new default follows from this report.
