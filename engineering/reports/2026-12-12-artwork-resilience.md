# Artwork and Apple dependency checks · 12 December 2026

**Conclusion.** Removing Apple-linked rows still left a readable, checksum-matched cover candidate for all 95 book works, audiobook works and albums. Only 19 had an independent candidate at least 1,200 pixels on its longest edge. Five of 53 book and audiobook works lacked a non-Apple description. Reliable local recovery and accurate source tracking are the priorities. See the [proposed defaults for each library](../proposals/2026-12-12-metadata-provider-access.md#artwork-for-every-library) and [earlier metadata checks](2026-12-12-provider-checks.md).

## What would remain without Apple?

Read-only sensitivity check on the existing library. Each count represents distinct works or parent albums, so a multi-track book counts once. Look for at least one matching candidate per column. These are currently stored alternatives. Automatic selection after a provider disappears, clean import without Apple and visual correctness have yet to be demonstrated.

| Kind | Cover with all sources | Cover excluding Apple URLs and paths | Independent short edge ≥600 px | Independent long edge ≥1,200 px | Long edge ≥1,200 px with all sources |
|---|---:|---:|---:|---:|---:|
| Books | 25/25 | 25/25 | 15/25 | 10/25 | 24/25 |
| Audiobooks | 28/28 | 28/28 | 14/28 | 9/28 | 28/28 |
| Albums | 42/42 | 42/42 | 40/42 | 0/42 | 34/42 |
| Total | 95/95 | 95/95 | 69/95 | 19/95 | 86/95 |

The two size thresholds are diagnostic measurements. A modest image may look fine on a shelf. Pixel count alone cannot establish quality or edition accuracy. The album results make release-specific music artwork the best place to start.

- **Books.** Local claims included title and author for 25/25 and descriptions for 16/25. Keeping other existing non-Apple sources raised description coverage to 22/25.
- **Audiobooks.** All 28 had local title, author and narrator claims. Local and combined non-Apple description coverage was 26/28. Only 14 had an ASIN. A reliable design needs a path from tags and files alone.
- **Music.** Local title claims existed on all 82 tracks. MusicBrainz supplied title claims on 80. Keep identification separate from selection of album artwork.

### How the counts were checked

1. Read the configured SQLite database with a read-only connection, query-only transactions and the same catalogue exclusions as the earlier report. Use work-level art for books and audiobooks, album parents for songs, root shows for TV artwork, and episode works for stills. Follow the extra parent level for two of the TV groups. Count current, nonempty metadata claims by distinct work. A claim can be incomplete or wrong.
2. Read only referenced image files inside the managed asset root. Decode originals and available small, medium and large copies with Sharp. Check dimensions and variation, including transparency for single-color logos. Compare original bytes to `artwork_assets.content_hash` using SHA-256. Verify the current `entity_assets` separately where the shared index is ambiguous. No source media, Vault images or private View photos or videos were opened. No files or settings were changed on the server.
3. Exclude any shared candidate whose source URL points at the Apple image CDN (mzstatic.com), and exclude any original path shared with those rows. Count the remaining readable, hash-matched candidates. Provider labels alone were insufficient. For example, rows labeled embedded also contained Apple URLs. The [shared asset writer](../../src/MediaEngine.Storage/EntityAssetRepository.cs) can fill a source label and URL independently. Unknown or absent URLs cannot prove origin. “Independent” in the table means separate from the detected Apple links and paths. Some existing metadata may also have been discovered through an earlier Apple match.
4. Leave the running server untouched. Do not treat this as a timed scan, offline restore, guarantee of cache retention or proof that the UI can automatically select every alternate. A service outage and a requirement to remove an image are different scenarios.

## Video results

| Scope | Local result | Recommendation |
|---|---|---|
| Movies | 6/6 had TMDB posters, backgrounds and logos. Each film had a poster candidate at least 1,000 px on its short edge. | Keep local art and permitted TMDB copies. Use a still when a background is missing. |
| TV shows | 3/3 root shows had TVDB covers and backgrounds. Two had logos. | Preserve show-level artwork apart from individual episode pictures. |
| Episodes | 36/36 had current preferred stills, 8 from TVDB and 28 generated locally. One additional generated candidate was not preferred. | Local frame generation already supplies most preferred stills in this sample. |
| Other videos | 91/92 had readable current stills and three preview sizes. One file was awaiting inspection. | Retain the individual stills and verify the index discrepancy below. |

**Shared artwork index discrepancy.** The 91 current video stills had 91 distinct original paths and 91 distinct image hashes. Every hash matched its preferred shared link’s expected hash. However, 87 preferred shared records labelled folder referenced just three original paths for 87 different expected hashes. Their small, medium and large path columns also each held only three distinct values. Reading the original through the shared path gave a different checksum for **84 records**. Four other preferred records used generated still paths and matched. These observations are consistent with path reuse. They do not show that 84 pictures are missing from the Dashboard. Do not delete the working stills or rewrite the live database on this evidence.

**Regression test to add.** In isolation, import two videos with different frames under the same folder artwork, then replace the folder artwork and restart. Compare the hashes returned by the item, picker, group and shared image paths with the selected asset’s hash. All renditions must derive from the selected bytes and a new picture must never overwrite bytes linked to a different hash. Verify the actual Dashboard before any data repair.

## Public artwork checks

Three public samples per source from the [metadata cases](2026-12-12-provider-checks.md#cases-for-repeat-checks), plus three TV titles. Follow approved HTTPS redirects, cap each response at 18 MB, reject images above 45 megapixels, decode in memory and reject tiny or blank images. No account keys, private examples or saved downloads. The images were checked for delivery and dimensions, without grading visual appearance. Public availability does not establish caching, export or redistribution rights.

| Source | Result | What it means |
|---|---|---|
| Open Library, ISBN → edition cover ID → large | 3/3, 320×500, 315×475, 326×500 | Useful shelf images. The associated work records all had expected titles, author links and descriptions over 60 characters. [Usage guidance](https://openlibrary.org/developers/api) and [cover guidance](https://openlibrary.org/dev/docs/api/covers) rule out relying on the public endpoints for bulk harvesting. |
| Audnexus, regional ASIN → image | 3/3, all 2,400×2,400 | Each had expected ASIN and title, author and narrator entries and a summary or description over 60 characters. This tests [known editions](https://audnex.us/), with no guarantee of search coverage or rights. |
| Cover Art Archive, known release group → approved front | 1/3 direct under HTTPS-only policy, then 3/3 at 1,200×1,200 | Two responses supplied HTTP URLs. Retesting the exact known archive host over HTTPS succeeded. One used the original because the 1200 link was absent. Use a verified release before falling back to a group. [Archive API](https://musicbrainz.org/doc/Cover_Art_Archive/API) |
| Apple US ebook, audiobook and album | 9/9 returned images, 75×100 for books and 100×100 for audio | Tested the returned artworkUrl100, without undocumented URL substitutions. The [current Tuvima mapping](../../config/providers/apple_api.json) requests larger images by rewriting URLs. [Apple’s terms](https://performance-partners.apple.com/search-api) restrict promotional use. Treat eligibility for metadata and for pictures separately. |
| YouTube oEmbed | 3/3, all 480×360 | Useful basic thumbnails. Preserve local images separately. Evaluate [YouTube policies](https://developers.google.com/youtube/terms/developer-policies) before retaining online content. |
| TVmaze show search and images | Three title matches delivered posters, backgrounds and S1E1 stills. Only two matched the intended series. | Breaking Bad and Parks and Recreation matched. One Piece resolved to the scripted 2023 show. Selecting the animated 1999 show returned a 1,447×2,048 poster and 1,280×720 background, but S1E1 returned HTTP 404. Respect [TVmaze attribution and ShareAlike provisions](https://www.tvmaze.com/api). Do not infer episode correspondence. |

No new authenticated TMDB, TVDB, Comic Vine or Fanart.tv requests were made. Comics, other reading and other audio lacked comparable real samples. View and Vault require isolated local fixtures. No estimate of long-term uptime follows from this small sample.

## Offline test results and repeat checks

**829 passed, zero skipped on the successful runs** of the existing .NET QA assemblies. The selection includes related UI and contract tests. It is broader than direct image decoding. Initial failures included incorrect repository-relative paths and sandbox file access. With a normal directory depth, five tests still failed in the longer temporary folder. All five passed with the same assemblies and a shorter temporary path under the checkout. Retain a Windows long-path case in QA. No production code was rebuilt or changed.

| Suite | Passed | Suite | Passed |
|---|---:|---|---:|
| Domain | 22 | Processors | 19 |
| Providers | 118 | Ingestion | 19 |
| Storage | 63 | Application | 168 |
| API | 152 | Web | 268 |

For each suite, run `dotnet vstest` with FullyQualifiedName contains filters joined by OR for Artwork, CoverArtWorker, CoverSourceAfterRetry, FolderCover, ImageEnrichmentService, EntityAssetTinyRendition, ImageCacheRepository, EditionCover and CommonsImageResolver.

On subsequent releases, repeat the same public examples separately from offline tests. Pair a clean no-Apple import with an existing-library restart, a simulated 429 and 503, permanent removal and a backup restore. Record coverage by edition and size, checksum mismatches, incorrect matches and time to a usable item. Test a shared folder, a deluxe album, a wrong narrator, a mixed TV order and the same PDF in Books and Documents. Verify permissions and zero external requests for private or files-only libraries. Keep required human action limited to genuine ambiguities or damaged files.
