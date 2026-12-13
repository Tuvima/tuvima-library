# Faster detail pages in Tuvima Library

12 December 2026 · Tuvima Library

## Album opens during ingestion and on small screens

**An album stayed responsive while Library was adding files.** With an existing connection, Play appeared in a median of 44 ms during ingestion and 38.5 ms while idle. The slowest measured open reached Play in 71 ms. Each tap opened the intended album, and the button passed a hit test after the sheet settled. No intermediate cover appeared.

| 390 × 844 touch emulation at 3× | Opens | Median Play | 95th percentile Play | Median tracks | 95th percentile tracks |
|---|---:|---:|---:|---:|---:|
| Idle | 10 | 38.5 ms | 45 ms | 44 ms | 53 ms |
| During ingestion | 20 | 44 ms | 57 ms | 49.5 ms | 62 ms |

The [individual observations](2026-12-12-album-timings.json) came from headless Edge and Release builds on the same machine. After the idle samples, the test fed 41 generated files covering books, music, movies, episodes and audiobooks into five watched folders in a disposable library. Read-only queue checks roughly every 200 ms found work before and after each measured open. Between two and twelve file operations were open at each tap. The asset count rose from 122 to 163. Identity work was still underway when the test ended. This measured UI responsiveness during a short import. It did not measure time to finish ingestion, media playback startup, remote networks or physical phone performance.

**Phone layout and artwork.** Before this pass the title crossed the album cover at 320, 390 and 430 CSS pixels, and the Play label was clipped at 320. The title now wraps beside the cover and the buttons retain a full row. The blurred background uses at most the medium rendition. The sharp cover chooses its size independently. On the 390 px, 3× test the two images shared one 178,967-byte rendition, down from 664,265 bytes across two distinct sizes. These are response body sizes for the sample artwork.

The live test caught a short landscape layout where the Play button slipped below the sheet. After adjusting the space reserved for the cover, a separate offline Edge check rendered the compiled Blazor components and styles at 320 × 568, 375 × 667, 390 × 844, 430 × 932, 720 × 390, 1366 × 690 and 1920 × 1080. All seven showed a reachable Play button, readable label and no title overlap. Direct-entry placeholders had nonzero dimensions at all seven sizes.

**First open.** In one fresh desktop run per version, Play went from 337 to 283 ms and tracks from 512 to 468 ms. The Engine skips building series navigation for albums and avoids sorting the track list again. Those timings vary between launches. In three fresh processes per version on 8,000 works, median first album composition went from 160.5 to 150.9 ms. SQLite executed about 324,000 instructions on both initial and repeat opens. The .NET runtime recorded a median 86.1 ms of compilation during the first composition after this change. Compilation counters cover the process and can overlap other work. They explain part of the cold-start gap. Do not add them to elapsed time.

To repeat that measurement, set `TUVIMA_RUN_MEASUREMENTS=1` and run `dotnet test tests/MediaEngine.Performance.Tests -c Release --filter FullyQualifiedName~AlbumFirstOpen_ReportsCompilationAndRepeatCost --logger "console;verbosity=detailed"` alone in a fresh process. The focused checks passed for the Dashboard (887), application (122), API (47 in Debug) and the page equivalence and SQLite budget test. The API test project references developer tools excluded by Release.

## Earlier check with local cover images

**Home now makes one main request per visit.** The first album opened with an enabled Play button in 348 ms, down from 446 ms in the paired local run. Three more desktop opens took 49, 48 and 47 ms. The album appeared without a temporary cover in all twelve opens across the two runs.

| What was measured | Before this pass | After this pass |
|---|---:|---:|
| Main Home requests on sign-in, then two fresh visits | 3, 2, 2 | 1, 1, 1 |
| First album, click to Play | 446 ms | 348 ms |
| First album, click to track list | 636 ms | 514 ms |
| Home, navigation to first tile | 581, 624 ms | 394, 313 ms |
| Movies, navigation to first tile | 326, 375 ms | 267, 202 ms |
| Global search, entry to matching text | 270, 235 ms | 279, 222 ms |

The Engine and Dashboard now prepare the JSON description of the detail model in the background after each host starts listening. They read no titles or profile data to do this. The Engine took 199 ms before and 212 ms after to assemble the first album. The Dashboard received response headers at 266 and 236 ms and finished reading at 357 and 264 ms respectively. These times overlap. The gap between Engine assembly and the finished Dashboard read shrank from 158 to 52 ms. First-use Engine composition still accounted for 164 ms of the 212 ms.

Home used the state of a separate collections cache to decide whether to refresh. While that cache was empty, even a progress notification could cause another request. Home now listens for library changes and reconnects after initial connection. Additions, removals, metadata changes, profile switches and playback updates still have refresh paths. Recently Added made one separate request on each of the three visits. On details, [the body](../../src/MediaEngine.Web/Components/Details/DetailBody.razor) renders after the hero. A [component test](../../tests/MediaEngine.Web.Tests/DetailAddressStateTests.cs) verifies the hero renders once as the body appears.

**Scope of the measurements.** Each pass used fresh Release processes on loopback and a disposable smoke library with 100 additional movies, a ten-track album, six TV episodes and eight local JPEGs reused as artwork. Edge opened the album four times at 1920 × 1080, then twice at 390 × 844. The phone-width Play times were 58 and 56 ms before, 47 and 43 ms after. The desktop navigation checks used fresh documents with an existing login. Search includes the 180 ms typing delay. These are individual observations, with one cold start per pass. Machine load, image caching and concurrent changes to the shared checkout can affect the numbers.

Home and Movies requested small tile covers. The Movies grid rendered 72 tiles and loaded 30 cover images initially in the first visit of each pass. A scripted 2,340 px scroll in headless Edge had a worst frame interval of 6 and 71 ms before, 5 and 4 ms after. The browser ran faster than a physical display, so this cannot establish phone smoothness. Search timings were similar. There was no concurrent ingestion run.

The phone-width cover was 146 CSS pixels wide and used a medium rendition. The title reached slightly over its left edge in both screenshots. This observation prompted the small-screen follow-up above.

**Checks for this pass.** The Engine and Dashboard built in Release. All 1,027 focused Dashboard tests and 13 contract checks passed in Release. The contract snapshots include the shared startup helper and the separate album shelf client method. All 189 shell tests passed in Debug. The six developer-tool checks that initially failed now verify the [Release build](../../src/MediaEngine.Web/MediaEngine.Web.csproj#L25) shows its fallback and the Debug build renders the tools. The counts overlap. The two local sign-in tests that initially failed in the sandbox passed with normal local profile access.

## Earlier check in Blazor and Edge

**The intermediate cover is gone.** A click from a shelf leaves that shelf visible and dimmed with a thin progress line. Close and Escape still dismiss the overlay. The full hero appears as soon as the response arrives. A direct address has no previous page to keep, so it reserves space and reveals neutral placeholders after 250 ms if still waiting. Opening another title inside the overlay keeps the old one inert until the replacement is ready.

### Click to Play or Watch

| Home tile | Desktop before | Desktop after | Phone width before | Phone width after |
|---|---:|---:|---:|---:|
| Album | 46 ms | 41 ms | 41 ms | 41 ms |
| Movie | 49 ms | 46 ms | 48 ms | 45 ms |
| TV show | 50 ms | 51 ms | 46 ms | 48 ms |

These are rounded medians from a browser click to the first animation frame with a laid-out, enabled primary action. The desktop album track list arrived in 50 ms on repeat visits. The phone sheet also slides into view. A separate hit test during the second pass found its action under the pointer in 68–76 ms on repeat visits. Rendering time and time to reach the button can differ.

The browser test used the Release Engine and Dashboard on loopback, headless Edge at 1920 × 1080 and 390 × 844 and a disposable [smoke library](../../tests/smoke/README.md) with a ten-track album and six episodes. Each pass opened each title six times on desktop and three times at phone width, closing with Escape. The table omits the first click per title and size in each pass. There was one baseline pass and two final passes. The old preview appeared in 26 of 27 baseline opens and included an image in 17. No preview appeared in 54 final opens. A separate direct link opened successfully. The small differences in repeat timings are within normal run variation. This test used placeholder artwork and measured local interaction, without physical phone hardware, remote network delays, real media decoding or concurrent ingestion.

**First open remains slower.** In single first-album samples after startup the earlier cover appeared at 82 ms and Play at 403 ms. After the change Play appeared at 396 ms and the tracks at 600 ms. The Engine logged 180 ms for the initial request, and the Dashboard logged 325 ms waiting for it. Those durations overlap. Removing the temporary layout fixes the visible switch while leaving first-use overhead to investigate separately.

### Engine measurements after the final changes

| Request | 4,000 titles | 8,000 titles |
|---|---:|---:|
| Album main page | 31 ms | 29 ms |
| Separate artist shelf, no other albums | 21 ms | 28 ms |
| TV season opening its show | 55 ms | 50 ms |
| Generated collection | 39 ms | 51 ms |
| Universe detail | 35 ms | 40 ms |

The Release [measurement fixture](../../tests/MediaEngine.Performance.Tests/DetailOpenMeasurementTests.cs) adds the five-run medians of the Engine stages after one warm-up and starts each projection with an empty cache. Collection and Universe readers used the same stored member set. The test compares the serialized page against a full-library reference and enforces SQLite instruction budgets. In a separate 8,000-title run with five related albums, the album took 34 ms and the independent shelf took 67 ms, down from 61 and 124 ms in the preceding pass. The shelf runs after the tracks render.

- [Album reads](../../src/MediaEngine.Application/Details/Internals/DetailCompositionOrchestrator.Collections.cs) reuse authorized tracks. The shelf checks the source album's primary credit directly and reads track credits only if needed. Stored collection-backed albums retain their separate membership checks.
- [Page reads](../../src/MediaEngine.Application/Display/IDisplayProjectionReadService.cs) follow merged season IDs and narrow Universe and collection file reads to structural and catalogue-resolved members. Collection rules are resolved once for the profile. The Engine still checks each viewer's access.
- [Collection grouping](../../src/MediaEngine.Application/ReadServices/CollectionCatalogReadService.cs) uses definitions, relationships and audience rules without loading every collection's member metadata. The requested collection's order takes precedence when adding sibling groups. At 4,000 titles the initial collection read dropped from about 787,000 SQLite instructions in the first scoped implementation to 54,000.

The earlier review and measurements below record intermediate behavior. Ingestion-side indexing and refresh work was handed to the metadata thread. Browser timings, test logs and screenshots are local under `.tmp/detail-review/`, including `pre-clicks.json`, `post-clicks.json`, `postwarm-clicks.json`, `rest-release.trx` and `rest-filled.log`.

## First Engine changes and follow-up measurements

With 300 works, preparing a TV show fell from 123 ms to 47 ms. The same title, episodes, artwork references, progress and actions came back. The Dashboard still used its temporary preview at this stage.

### Single viewer, 300 works

| Page | Before | After |
|---|---:|---:|
| Movie | 87 ms | 38 ms |
| Book in a series | 83 ms | 35 ms |
| Audiobook | 78 ms | 38 ms |
| TV show | 123 ms | 47 ms |
| TV episode | 105 ms | 68 ms |
| Music album | 124 ms | 41 ms |
| Book series | 110 ms | 33 ms |
| Person | 908 ms | 47 ms |

This additional run used a local copy of the same fixture reduced to 300 works. All 48 paired comparisons matched. It models browsing a smaller library, with synthetic media and credits. The timings are in `.tmp/detail-review/small.log`.

### Single viewer, larger libraries

| Page | 4,000 works before | After | 8,000 works before | After | Reduction at 8,000 |
|---|---:|---:|---:|---:|---:|
| Movie | 141 ms | 54 ms | 200 ms | 61 ms | 70% |
| Book in a series | 153 ms | 60 ms | 202 ms | 87 ms | 57% |
| Audiobook | 164 ms | 84 ms | 213 ms | 90 ms | 58% |
| TV show | 749 ms | 63 ms | 1,760 ms | 92 ms | 95% |
| TV episode | 159 ms | 90 ms | 252 ms | 135 ms | 47% |
| Music album | 1,085 ms | 183 ms | 1,889 ms | 353 ms | 81% |
| Book series | 748 ms | 66 ms | 1,628 ms | 99 ms | 94% |
| Person | 1,131 ms | 115 ms | 1,153 ms | 135 ms | 88% |

**How measured.** Single requests in a local Release build, using the [detail measurement fixture](../../tests/MediaEngine.Performance.Tests/DetailOpenMeasurementTests.cs). I ran the standard measurements before and after, then repeated the comparison within one process for the table. The two paths alternated order on the same generated databases. Both used the current composer, with the previous projection choice and previous person credits query for the baseline. Each pair used a fresh display cache. After one warm-up per path I summed the medians of five runs for initial reads, asset lookup, composition and contributor readiness. All 96 pairs, including warm-ups, matched as serialized page models. Percentages use unrounded timings. Local working files and logs are under `.tmp/detail-review/`, including `paired.log`, `before.md` and `after.md`.

The paired numbers are most useful for judging a first open after cache expiry. A warm group could already reuse the old shared list. These tests omit HTTP, some request-specific authorization and enrichment, the Dashboard, image decoding and browser rendering. They do not measure the delay during live ingestion. Other local jobs can affect elapsed times.

**What changed**

- [Detail reads](../../src/MediaEngine.Storage/Display/DisplayWorkProjectionReadRepository.cs) reuse the same readiness, file ranking, rating and artwork rules as browse. They select candidate files before looking up dates and load only the fields needed for access and member artwork. On the synthetic TV show the initial read went from about 35 million SQLite instructions at 4,000 works and 70 million at 8,000 to about 17,000 at either size.
- [The request filter](../../src/MediaEngine.Api/Security/AuthorizedDisplayProjectionReadService.cs) still checks the active profile, hidden libraries, Vault, rating and unmatched items. The activity recorder still has full display rows. There is no new cache of personal data.
- [Person credits](../../src/MediaEngine.Storage/ReadServices/PersonCreditReadRepository.cs) now use two smaller queries in one read transaction. The first keeps file, person and role together, including co-credits. The second applies group membership, pseudonym and year rules. This cuts the cost of preparing the large combined SQL statement.
- The test suite compares composed pages against the full projection and limits the database work per page type. To repeat the current measurement, set `TUVIMA_RUN_MEASUREMENTS=1` and run `dotnet test tests/MediaEngine.Performance.Tests -c Release -m:1 --filter FullyQualifiedName~DetailOpenMeasurementTests`.

**Verification.** 791 targeted tests passed. These included 718 API tests in an isolated Debug build and 30 application, 25 storage and 18 performance tests in Release. The Release Engine build passed. The separate Release API test project still references development-only test helpers excluded from that configuration, so API verification used Debug. The checks cover hidden libraries, explicit items, Vault access, unmatched films and episodes, credit rules and native contracts.

**Remaining limits after the first pass.** Virtual albums still considered the music library and were the slowest case at 8,000 works. The second pass below addresses albums. Season addresses, general collections and universes retain the existing full-list path.

### Music albums after the second pass

Opening an album now prepares its tracks, credits, Play and Shuffle first. Blazor asks for **More by** after rendering the tracks. A failed shelf request leaves the album usable. Moving to another album cancels the previous request. Clients that omit the optional `albumPart` parameter still receive the combined page.

| Library size | Prior combined page | New main page | Separate shelf request | New combined page |
|---|---:|---:|---:|---:|
| 300 works | 41 ms | 41 ms | 43 ms | 49 ms |
| 4,000 works | 183 ms | 27 ms | 36 ms | 42 ms |
| 8,000 works | 353 ms | 58 ms | 76 ms | 82 ms |

These are separate Release runs on generated libraries, with the same five-run stage medians as above. The initial comparison used the prior combined response. The new combined column keeps that scope. The split requests check access and identify the source album twice, so the split can use more total Engine time while letting someone play sooner. The standard artist has no other albums. A second 8,000-work run assigned six albums to a single artist. The main page took 61 ms and the follow-up returned five other albums in 124 ms. These measurements exclude the network, browser, live ingestion and parts of request authorization.

The previous album path prepared all music groups and previews and calculated credits across the library. [Album membership](../../src/MediaEngine.Storage/ReadServices/CollectionBrowseReadRepository.cs) now matches the album name and per-root artist key from browse. Only matching tracks go through the page projection. [Artist lookup](../../src/MediaEngine.Storage/Details/DetailCollectionReadRepository.cs) checks canonical credits on candidate files. The [composer](../../src/MediaEngine.Application/Details/Internals/DetailCompositionOrchestrator.Collections.cs) excludes every disc of the current album and requires visibility of the credited work. The optional [shelf](../../src/MediaEngine.Web/Components/Details/MusicAlbumSeriesRail.razor) accepts a reply only for the same album and artist.

Verification covered split discs, compilations, names shared across artists, hidden works, guest credits, navigation and failure handling. The rendered shelf was checked with sample titles at 1920 × 1080 and 390 × 844 in offline Edge. The shared cover preview still exists. This check did not time a click in the running Dashboard.

### Where the shelf time goes

In a separate diagnostic on that six-album fixture, exact text matching on `canonical_value_arrays` used the covering index on key, value and entity ID. It returned all six IDs in **0.07 ms**. Text alone cannot tell apart people with the same name or prove the viewer has access to the credit. The current request repeats some of the main page's work. The following are independent warm medians, 11 samples per operation, so they should not be added to predict one request.

| Operation | Time |
|---|---:|
| Find the source album's ten tracks and prepare access fields | 10.7 ms |
| Resolve the album group again during composition | 26.9 ms |
| Read track information | 1.6 ms |
| Resolve canonical artist credits and exclude the current release | 40.1 ms |
| Prepare access fields for 50 candidate tracks | 7.8 ms |
| Group those tracks into five cards | 22.0 ms |

At this stage the general collection detail route still requested the full display list. [Stored membership](../../src/MediaEngine.Application/ReadServices/CollectionCatalogReadService.cs#L542) already had an index on collection and position. Dynamic collections can instead evaluate stored rules. The final pass above removed the full-list step.

Keeping stable album-to-artist IDs and ordered collection membership up to date when metadata is written is a separate ingestion opportunity. Profile access still needs to be checked at request time. Local diagnostics are under `.tmp/detail-review/` in `album-serial.trx`, `smallserial.log`, `filledserial.log` and `shelfcost.log`.

## Original review

The following sections describe the original behavior and initial recommendations. The measurements above cover the implemented fixes.

The Dashboard originally drew a temporary cover while the Engine prepared the full page. Some requests took seconds. The review examined both the transition and the time to a usable page.

## What someone opening a title should see

1. **Open from a shelf.** Today a book can appear as a small cover and a title or logo, then appear again in a different layout. A movie can briefly show a poster before switching to a landscape scene. Aim for one continuous view. A fast open should go straight to the finished view. On a slow open the title and available artwork should appear in their final positions, with a clear indication that more is coming. No jump when the description arrives. See A.
2. **Start watching, reading or listening.** Show the correct action as soon as the Library has verified access, progress and the right file or episode. A returning viewer should get Resume for their own episode without waiting for file facts or other secondary information. Never guess the action from the tile. See B and C.
3. **Move between titles and back.** Keep the previous item's controls inactive while changing items, preserve the shelf position and player, and avoid refreshing hidden shelves repeatedly. A direct link without a tile must still open safely. Changing profile or losing access must clear stale content. See A and D.

The initial review covered opening details and the Home activity during that transition. The follow-up also measured search and browsing.

## What the running apps recorded

The 12 December local development session recorded 16 detail loads for 11 distinct route IDs. Median Dashboard wait was **307 ms**, ranging from **43 ms to 5,479 ms**. Three exceeded a second. The Engine accounted for **11.18 of 13.43 seconds** of combined waiting time (83%). The median paired difference was 2 ms. Neither figure measures what happened in the browser.

| Selected visits | Initial reads | Composition | Add-ons | Engine total | Dashboard wait |
|---|---:|---:|---:|---:|---:|
| Title A, first recorded visit | 905 | 1,679 | 952 | 3,536 | 5,479 |
| Title A, later visit | 54 | 58 | 7 | 119 | 121 |
| Title A, next visit | 187 | 420 | 120 | 727 | 734 |
| TV show, first recorded visit | 4 | 1,988 | 562 | 2,554 | 2,671 |
| Same show, 24 seconds later | 1 | 445 | 240 | 686 | 793 |
| Another individual title | 528 | 430 | 276 | 1,234 | 1,275 |
| Person | 69 | 728 | 0 | 798 | 805 |
| Book series | 273 | 55 | 0 | 328 | 330 |
| Same series, 15 seconds later | 1 | 40 | 0 | 41 | 43 |

All values are milliseconds, independently rounded. The two totals overlap. The [Engine timer](../../src/MediaEngine.Api/Endpoints/DetailEndpoints.cs#L46) starts inside the endpoint and ends before response serialization. Initial reads include type resolution, request authority and data loading. Composition includes asset and action checks. Add-ons cover contributor readiness, unmatched status, extras and file information. The [Dashboard timer](../../src/MediaEngine.Web/Components/Details/DetailRouteHost.razor#L159) surrounds the server-to-server call, including reading the response. It stops before the finished page renders. **1,943 ms on the slowest visit remains outside the Engine timer.** Queueing, middleware, serialization, transfer, deserialization and scheduling need separate measurements. This gap cannot be attributed to browser rendering.

Method for the local sample — match the 16 outgoing detail requests, 16 Dashboard “loaded in” lines and 16 Engine “DetailPerformance” events in order, checking types and grouping repeated request IDs. The logs have no common per-click identifier. The pairing is inferred. The first four requests overlapped active metadata work and had a median wait of 1,973 ms. The remaining twelve had a median of 143 ms. Startup, cache state, page mix and competing work all varied. This is evidence to test contention, not proof of a cause. No private titles or identifiers are reproduced.

## Technical findings and priorities

### A. Remove the visual switch (1, 3)

[MediaTile](../../src/MediaEngine.Web/Components/MediaTiles/MediaTile.razor#L522) hands off a title, cover, logo and backdrop. [DetailRouteHost](../../src/MediaEngine.Web/Components/Details/DetailRouteHost.razor#L38) immediately mounts [DetailHeroSkeleton](../../src/MediaEngine.Web/Components/Details/DetailHeroSkeleton.razor#L11) on first open. The preview ignores the backdrop, requests a 320-pixel cover rendition and substitutes a logo for the text heading when present. It is a separate layout from [DetailHero](../../src/MediaEngine.Web/Components/Details/DetailHero.razor#L8). The final background image gets high fetch priority [when mounted](../../src/MediaEngine.Web/Components/Details/HeroBackdrop.razor#L6). A cached cover can be visible while the logo and final art are still absent.

**Verified styling defect.** Rendering the Release component with a synthetic title, cover and backdrop produced a cover and heading with the component's CSS scope attribute. The eight child [AppSkeleton](../../src/MediaEngine.Web/Components/Shared/AppSkeleton.razor#L3) elements lacked it. The compiled [size and 250 ms reveal selectors](../../src/MediaEngine.Web/Components/Details/DetailHeroSkeleton.razor.css#L169) require that attribute. They miss those children, leaving generic skeleton styles. The cover itself is immediate by design. There is no 250 ms delay on the API call.

Use the shared hero layout for the preview with the right aspect ratio and a bounded rendition. Keep a readable title until the logo is available. Target child placeholders through a scoped wrapper and verify computed styles, including reduced motion. Avoid a mandatory delay. Check a fast response and an artificially delayed one on desktop and phone. The [existing deferred lower section](../../src/MediaEngine.Web/Components/Details/DetailPage.razor.cs#L127) already waits one render after the hero. Moving it again would leave the initial data wait unchanged.

### B. Reduce the cost of opening a group (2)

The [endpoint](../../src/MediaEngine.Api/Endpoints/DetailEndpoints.cs#L52) asks for focused rows for individual titles and people. Shows, music albums, series and collections use [the full library list](../../src/MediaEngine.Application/Display/DisplayProjectionReadService.cs#L40). Its [shared cache](../../src/MediaEngine.Application/Display/SharedListCache.cs#L17) refreshes on access after 20 seconds and expires at 30. A quick revisit can hide the cost.

| Synthetic page | 4,000 works | 8,000 works | Of which initial read at 8,000 |
|---|---:|---:|---:|
| Movie | 116 ms | 257 ms | 172 ms |
| Book in a series | 110 ms | 210 ms | 143 ms |
| Audiobook | 141 ms | 195 ms | 113 ms |
| TV episode | 191 ms | 196 ms | 101 ms |
| TV show | 998 ms | 1,693 ms | 1,536 ms |
| Music album | 1,005 ms | 1,552 ms | 1,212 ms |
| Book series | 710 ms | 1,502 ms | 1,305 ms |
| Person | 938 ms | 926 ms | 163 ms |

The [measurement harness](../../tests/MediaEngine.Performance.Tests/DetailOpenMeasurementTests.cs#L164) uses a fresh projection cache each run. Totals sum stage medians over five runs after warm-up. It omits HTTP, some permission checks, several add-ons and browser work. It uses a different sequence request from the Dashboard. Treat timings as comparisons within this test. The three group reads each grew from 34.6 million to 69.1 million SQLite instructions. The movie composition guardrail passed because it checks a different step.

Start with a show-specific read for the visible show, seasons and owned episodes. Compare its result against today's authorized result, including restricted profiles, progress and the next playable episode. Extend to albums and series with their own membership rules. Check both cold and warm visits and add a guardrail for initial reads. A longer shared cache alone would still leave cold opens slow.

### C. Measure what blocks the primary action (2)

The slow TV request spent only 4 ms on initial reads. Its 1,988 ms of composition and 562 ms of add-ons need a different fix. Break out permission checks, personal state, episode or track assembly, credits and each add-on. For [people](../../src/MediaEngine.Application/Details/Internals/DetailCompositionOrchestrator.Entities.cs#L80), time credits and relationship reads separately. Only move secondary data off the initial response when measurements justify it. Preserve authorization on every read, cancel superseded loads and avoid speculative full-detail requests for every tile.

### D. Check competing work and browser timing (3)

The [overlay keeps the previous page alive](../../src/MediaEngine.Web/Components/Details/DetailsOverlayRouteView.razor#L10). [Home listens for media and progress changes](../../src/MediaEngine.Web/Components/Pages/LibraryBrowsePage.razor#L350). During the longest wait the Dashboard log shows two Home and two Recently Added requests starting. During Title A's 734 ms wait it shows 37 artwork requests starting. These are overlapping requests across the Dashboard and could include other clients. Test coalescing nonessential hidden-page refreshes until close while keeping permission changes immediate.

Record one trace per navigation from click through first visible title, correct enabled action, decoded hero art and lower content. Link the Dashboard and Engine spans with a request ID. Compare repeat opens and opens after cache expiry, idle and ingesting, direct links and tile clicks, local desktop and a phone over Wi-Fi. Report median and 95th percentile separately for each path. Existing logs cannot measure the browser-to-Dashboard trip, rendering or image decode. The initial investigation used logs. The follow-up included live browser runs.

## Verification and conclusion

Used the existing 12 December Release binaries, separate from the development logs. Ran the two detail measurement and budget tests with `TUVIMA_RUN_MEASUREMENTS=1` and 52 Dashboard tests selected by `DetailPreviewTests`, `DetailRouteHostLoadingTests` and `DetailsOverlayRouteViewTests`. All 54 passed. The markup probe used .NET HtmlRenderer and the compiled isolated stylesheet. Local evidence is in ignored `.tmp/detail-review/` and `.tmp/b29-detail-measure.md`. No rebuild of concurrent changes or live library restart was needed.

**Outcome.** Opening a title now keeps the previous view visible until the real details arrive. The Engine reads the relevant records, and the Dashboard shows the main action before loading secondary content such as the artist’s other albums.
